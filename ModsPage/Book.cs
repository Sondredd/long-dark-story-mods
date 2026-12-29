using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ModsPage;

/// <summary>One value in the settings file, however it's stored.</summary>
internal interface ISetting
{
    /// <summary>The section in the file, such as "StoryTweaks".</summary>
    string Section { get; }

    /// <summary>The section's readable name, if the mod gave one.</summary>
    string SectionTitle { get; }

    string Name { get; }

    /// <summary>A readable name, if the mod gave one.</summary>
    string Title { get; }

    string About { get; }

    Type Type { get; }

    object Value { get; set; }

    object Default { get; }

    /// <summary>The limits the mod itself set, if any.</summary>
    object? Least { get; }

    object? Most { get; }

    bool Hidden { get; }

    /// <summary>The mod asked to be told when the value changes.</summary>
    bool Listened { get; }
}

/// <summary>A mod that runs.</summary>
internal readonly record struct Loaded(string Name, string Version, string Author);

/// <summary>What the page needs from the game and the mod loader.</summary>
internal interface IWorld
{
    IEnumerable<ISetting> Settings();

    IEnumerable<Loaded> Mods();

    /// <summary>What the game itself does with a key, in its own words. Empty when the key is free.</summary>
    IReadOnlyList<string> GameUses(KeyCode key);

    KeyCode Pressed();

    /// <summary>The name of the key or mouse button the game has for one of its actions right now, or nothing.</summary>
    string KeyFor(string action);

    void Save(IEnumerable<string> sections);

    void Say(string line);

    void Warn(string line);
}

/// <summary>
/// What belongs to one opening of the page: its rows, the rules for keys, what changed and has to be written to the file.
/// </summary>
internal sealed class Book
{
    public const string NextStart = "From the next game start", Maybe = "May need a game restart";

    private readonly IWorld world;
    private readonly List<Row> rows = new();
    private readonly HashSet<string> unsaved = new(), reported = new();
    private readonly List<Row> written = new();
    private readonly Dictionary<string, string> before = new();
    private HashSet<string>? running;

    public Book(IWorld world) => this.world = world;

    public IReadOnlyList<Group> Groups { get; private set; } = Array.Empty<Group>();

    /// <summary>Reads everything anew and sorts it into mods.</summary>
    public void Fill()
    {
        List<Loaded> mods = world.Mods().Where(m => !Known.NotListed.Any(n => Words.SameName(n, m.Name))).ToList();
        running = mods.Select(m => m.Name.Replace(" ", "").ToLowerInvariant()).ToHashSet();
        List<(string Title, List<Row> Rows)> found = new();
        Dictionary<string, int> late = new();

        foreach (ISetting setting in world.Settings())
        {
            try
            {
                Hint? known = Known.HintFor(setting.Section, setting.Name);
                Hint hint = known ?? Hint.None;
                if (setting.Hidden || hint.Hide || !Row.Fits(setting, hint))
                    continue;
                string title = Known.ModFor(setting.Section)
                    ?? mods.Select(m => m.Name).FirstOrDefault(n => Words.SameName(n, setting.Section) || Words.SameName(n, setting.SectionTitle))
                    ?? (setting.SectionTitle != "" && setting.SectionTitle != setting.Section ? setting.SectionTitle : Words.Plain(setting.Section));
                if (Known.NotListed.Any(n => Words.SameName(n, title)))
                    continue;
                Row row = new(setting, hint, this, title);
                if (row.Kind == RowKind.Text && (known != null || row.Text == ""))
                    continue; // a text the page can't change is only worth a line when it's news
                int at = found.FindIndex(g => g.Title == title);
                if (at < 0)
                {
                    found.Add((title, new List<Row>()));
                    at = found.Count - 1;
                }
                List<Row> list = found[at].Rows;
                bool second = Known.Second.Contains(setting.Section, StringComparer.OrdinalIgnoreCase);
                list.Insert(second ? list.Count : list.Count - late.GetValueOrDefault(title), row);
                if (second)
                    late[title] = late.GetValueOrDefault(title) + 1;
                rows.Add(row);
                before[row.Id] = row.Shown;
            }
            catch (Exception ex)
            {
                Problem(setting.Section + "/" + setting.Name, ex);
            }
        }

        // the mods this page was made with are listed even without settings, so it shows what's installed
        foreach (Loaded mod in mods)
        {
            if (Known.Order.Any(n => Words.SameName(n, mod.Name)) && !found.Any(g => Words.SameName(g.Title, mod.Name)))
                found.Add((mod.Name, new List<Row>()));
        }

        // in the page's own order first, then every other mod by name
        Groups = found
            .Select((g, i) => (g, i, Place: Array.FindIndex(Known.Order, n => Words.SameName(n, g.Title))))
            .OrderBy(x => x.Place >= 0 ? x.Place : int.MaxValue).ThenBy(x => x.Place >= 0 ? "" : x.g.Title, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.i)
            .Select(x => new Group(x.g.Title, mods.FirstOrDefault(m => Words.SameName(m.Name, x.g.Title)).Version ?? "", Known.AboutFor(x.g.Title), x.g.Rows))
            .ToList();
    }

    // ---- when a change counts ----

    public string WhenOf(ISetting setting, Hint hint)
    {
        if (hint.Needs is { } other && !Runs(other))
            return $"Needs {other}";
        if (setting.Listened)
            return "";
        When? when = Words.MarkOf(setting.About) ?? hint.When;
        return when switch
        {
            When.AtOnce => "",
            When.NextStart => NextStart,
            _ => Maybe,
        };
    }

    // ---- keys ----

    /// <summary>Why a row can't have this key, or nothing when it can.</summary>
    /// <summary>A mod that shows its keys as settings no longer has fixed ones.</summary>
    private bool HasKeys(string mod) => rows.Any(r => r.Mod == mod && r.Kind == RowKind.Key);

    public string? WhyNot(Row row, KeyCode key)
    {
        if (KeyRules.Never(key) is { } never)
            return never;
        string name = Words.Key(key);
        IReadOnlyList<string> game = world.GameUses(key);
        if (game.Count > 0)
            return $"The game uses {name} for {game[0]}";
        if (rows.FirstOrDefault(r => r != row && r.Kind == RowKind.Key && r.KeyNow() == key && !r.SharesWith(row)) is { } other)
            return $"{other.Mod} already uses {name}: {other.Label}";
        foreach ((KeyCode taken, string mod, string what) in Known.Fixed)
        {
            if (taken == key && Runs(mod) && !HasKeys(mod))
                return $"{mod} already uses {name}: {what}";
        }
        return null;
    }

    /// <summary>What else the row's key does right now, as a short remark. Keys can clash after a change in the game's own key page.</summary>
    public string ClashOf(Row row)
    {
        KeyCode key = row.KeyNow();
        if (key == KeyCode.None)
            return "";
        IReadOnlyList<string> game = world.GameUses(key);
        if (game.Count > 0)
            return $"Also the game's key for {game[0]}";
        if (rows.FirstOrDefault(r => r != row && r.Kind == RowKind.Key && r.KeyNow() == key && !r.SharesWith(row)) is { } other)
            return $"Also {other.Mod}: {other.Label}";
        foreach ((KeyCode taken, string mod, string _) in Known.Fixed)
        {
            if (taken == key && Runs(mod) && !HasKeys(mod))
                return $"Also used by {mod}";
        }
        return "";
    }

    public void KeysChanged()
    {
        foreach (Row row in rows)
            row.ForgetClash();
    }

    private bool Runs(string mod) => running != null && running.Contains(mod.Replace(" ", "").ToLowerInvariant());

    // ---- writing ----

    public void Wrote(Row row, string section)
    {
        unsaved.Add(section);
        if (!written.Contains(row))
            written.Add(row);
    }

    /// <summary>Writes what changed to the settings file, and one line per changed setting to the log.</summary>
    public void Save()
    {
        if (unsaved.Count == 0)
            return;
        string[] sections = unsaved.ToArray();
        unsaved.Clear();
        try
        {
            world.Save(sections);
        }
        catch (Exception ex)
        {
            world.Warn($"The settings weren't written to the file, so they last until the game closes: {ex.Message}");
        }

        foreach (Row row in written)
        {
            string now = row.Shown;
            if (before.TryGetValue(row.Id, out string? was) && was == now)
                continue;
            before[row.Id] = now;
            string when = row.Note is Book.NextStart or Book.Maybe ? $" ({row.Note.ToLowerInvariant()})" : "";
            world.Say($"{row.Mod}, {row.Label}: {now}{when}");
        }
        written.Clear();
    }

    public void Problem(string what, Exception ex)
    {
        if (reported.Add(what))
            world.Warn($"{what} is left as it is: {ex.GetType().Name}: {ex.Message}");
    }
}

/// <summary>Keys no mod gets, whatever uses them now.</summary>
internal static class KeyRules
{
    public static string? Never(KeyCode key)
    {
        if (key >= KeyCode.JoystickButton0)
            return "Only keys of the keyboard can be chosen";
        if (key is >= KeyCode.Mouse0 and <= KeyCode.Mouse6)
            return "Mouse buttons can't be chosen";
        switch (key)
        {
            case KeyCode.Escape:
                return "Esc closes the game's windows";
            case KeyCode.Return:
            case KeyCode.KeypadEnter:
                return "Enter confirms in the game's windows";
            case KeyCode.LeftShift:
            case KeyCode.RightShift:
            case KeyCode.LeftControl:
            case KeyCode.RightControl:
            case KeyCode.LeftAlt:
            case KeyCode.RightAlt:
            case KeyCode.AltGr:
                return "Shift, Ctrl and Alt are used together with other keys";
            case KeyCode.LeftWindows:
            case KeyCode.RightWindows:
            case KeyCode.LeftCommand:
            case KeyCode.RightCommand:
            case KeyCode.Menu:
            case KeyCode.Print:
            case KeyCode.SysReq:
            case KeyCode.Pause:
            case KeyCode.Break:
            case KeyCode.Help:
                return "Windows uses that key itself";
            case KeyCode.CapsLock:
            case KeyCode.Numlock:
            case KeyCode.ScrollLock:
                return "That key switches something in Windows";
            case KeyCode.F8:
            case KeyCode.F9:
            case KeyCode.F10:
                return "The game takes screenshots with F8 to F10";
            case KeyCode.F12:
                return "Steam takes screenshots with F12";
            default:
                return null;
        }
    }
}
