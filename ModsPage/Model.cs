using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ModsPage;

/// <summary>What a row lets you change.</summary>
public enum RowKind
{
    Switch,
    Choice,
    Number,
    Key,
    Text,
}

/// <summary>One mod on the page: its name, its version if it's known, and its settings.</summary>
public sealed class Group
{
    internal Group(string title, string version, string about, IReadOnlyList<Row> rows)
    {
        Title = title;
        Version = version;
        About = about ?? "";
        Rows = rows;
    }

    public string Title { get; }

    /// <summary>What the mod does, in two or three plain sentences. Empty for a mod the page knows nothing about.</summary>
    public string About { get; }

    /// <summary>Empty when the mod behind the settings isn't known.</summary>
    public string Version { get; }

    /// <summary>May be empty: a mod without settings is still listed.</summary>
    public IReadOnlyList<Row> Rows { get; }
}

/// <summary>
/// One setting. A change is handed to the mod at once; whether the mod also acts on it at once is what
/// <see cref="Note"/> tells. Nothing here throws: a setting that can't be read or written keeps its last value.
/// </summary>
public sealed class Row
{
    private readonly ISetting setting;
    private readonly Hint hint;
    private readonly Book book;
    private readonly Type type;
    private readonly string[] choiceNames = Array.Empty<string>();
    private readonly object[] choiceValues = Array.Empty<object>();
    private string clash = "";
    private long clashReadAt;
    private bool clashRead;

    internal Row(ISetting setting, Hint hint, Book book, string mod)
    {
        this.setting = setting;
        this.hint = hint;
        this.book = book;
        Mod = mod;
        type = setting.Type;
        Kind = KindOf(setting, hint);
        // the name the mod gave it comes first, then the page's own, then one made from the name in the file
        Label = setting.Title != "" && setting.Title != setting.Name ? setting.Title : hint.Label ?? Words.Plain(setting.Name);
        Tip = hint.Tip ?? Words.WithoutMarks(setting.About);

        if (Kind == RowKind.Choice && !type.IsEnum)
        {
            // a number that stands for one of a few named things
            choiceNames = hint.Choices!;
            choiceValues = choiceNames.Select((_, i) => Ranges.As(type, i)).ToArray();
        }
        else if (Kind == RowKind.Choice)
        {
            choiceValues = Enum.GetValues(type).Cast<object>().ToArray();
            choiceNames = choiceValues.Select((v, i) => hint.Choices != null && i < hint.Choices.Length ? hint.Choices[i] : Words.Plain(v.ToString() ?? "")).ToArray();
        }
        if (Kind == RowKind.Number)
            (Min, Max, Step) = Ranges.For(setting, hint, Now());
    }

    /// <summary>The mod's name, for sentences about another row.</summary>
    internal string Mod { get; }

    internal string Id => setting.Section + "/" + setting.Name;

    /// <summary>
    /// Two keys of one mod that start out the same are meant to be one key: the mod uses them in different places.
    /// </summary>
    internal bool SharesWith(Row other) => other.Kind == RowKind.Key && Kind == RowKind.Key
        && string.Equals(setting.Section, other.setting.Section, StringComparison.OrdinalIgnoreCase)
        && KeyOf(setting.Default) != KeyCode.None && KeyOf(setting.Default) == KeyOf(other.setting.Default);

    public RowKind Kind { get; }

    public string Label { get; }

    /// <summary>One sentence about the setting, or empty.</summary>
    public string Tip { get; }

    /// <summary>
    /// Short, and may change while the page is open: a key that's now used twice, or that the mod only looks at the
    /// setting when the game starts. Empty when there's nothing to say.
    /// </summary>
    public string Note
    {
        get
        {
            if (Kind == RowKind.Key)
            {
                long now = Environment.TickCount64;
                if (!clashRead || now - clashReadAt > 1000 || now < clashReadAt)
                {
                    clashRead = true;
                    clashReadAt = now;
                    clash = Safe(() => book.ClashOf(this), "");
                }
                if (clash != "")
                    return clash;
            }
            return Kind == RowKind.Text ? "" : Safe(() => book.WhenOf(setting, hint), "");
        }
    }

    /// <summary>Differs from what the mod starts with.</summary>
    public bool Changed => Safe(() => !Same(setting.Value, setting.Default), false);

    public void Reset()
    {
        if (Kind != RowKind.Text)
            Write(() => setting.Default);
    }

    // ---- switch ----

    public bool On
    {
        get => Kind == RowKind.Switch && Safe(() => setting.Value is true, false);
        set
        {
            if (Kind == RowKind.Switch)
                Write(() => value);
        }
    }

    // ---- choice ----

    public IReadOnlyList<string> Choices => choiceNames;

    public int Choice
    {
        get => Kind != RowKind.Choice ? 0 : Math.Max(0, Array.IndexOf(choiceValues, Now()));
        set
        {
            if (Kind == RowKind.Choice && choiceValues.Length > 0)
                Write(() => choiceValues[Math.Clamp(value, 0, choiceValues.Length - 1)]);
        }
    }

    // ---- number ----

    public float Min { get; }

    public float Max { get; }

    public float Step { get; } = 1f;

    public float Number
    {
        get => Kind != RowKind.Number ? 0f : Math.Clamp(Ranges.Float(Now()), Min, Max);
        set
        {
            if (Kind != RowKind.Number || float.IsNaN(value))
                return;
            float snapped = Ranges.Snap(value, Min, Max, Step);
            Write(() => Ranges.As(type, snapped));
        }
    }

    /// <summary>Any number of this row's range in the page's words, for lists of the settings.</summary>
    internal string Shows(float value) => Words.Number(value, Step, hint.Unit);

    /// <summary>The number as the page shows it, with its unit.</summary>
    public string NumberText => Kind != RowKind.Number ? "" : Words.Number(Number, Step, hint.Unit);

    // ---- key ----

    public string KeyText => Kind != RowKind.Key ? "" : Words.Key(KeyNow());

    /// <summary>Whether the mod works without a key.</summary>
    public bool CanBeEmpty => Kind == RowKind.Key && (hint.CanBeEmpty ?? type == typeof(KeyCode));

    /// <summary>Takes the key and answers with nothing, or leaves everything as it is and answers with the reason.</summary>
    public string TryKey(KeyCode key)
    {
        if (Kind != RowKind.Key)
            return "";
        try
        {
            if (key == KeyNow())
                return "";
            if (key == KeyCode.None)
            {
                if (!CanBeEmpty)
                    return $"{Label} needs a key";
            }
            else if (book.WhyNot(this, key) is { Length: > 0 } reason)
            {
                return reason;
            }
            WriteKey(key);
            return "";
        }
        catch (Exception ex)
        {
            book.Problem(Id, ex);
            return "That didn't work";
        }
    }

    public void ClearKey()
    {
        if (CanBeEmpty)
            TryKey(KeyCode.None);
    }

    internal KeyCode KeyNow() => KeyOf(Now());

    private static KeyCode KeyOf(object value)
    {
        if (value is KeyCode key)
            return key;
        return value is string name && Enum.TryParse(name.Trim(), true, out KeyCode parsed) ? parsed : KeyCode.None;
    }

    private void WriteKey(KeyCode key)
    {
        Write(() => type == typeof(KeyCode) ? key : key.ToString());
        book.KeysChanged();
    }

    internal void ForgetClash() => clashRead = false;

    // ---- text ----

    public string Text => Kind != RowKind.Text ? "" : Words.Short(Convert.ToString(Now(), CultureInfo.InvariantCulture) ?? "", 48);

    // ---- shared ----

    /// <summary>For the log: what the row holds now, in the page's words.</summary>
    internal string Shown => Kind switch
    {
        RowKind.Switch => On ? "on" : "off",
        RowKind.Choice => choiceNames.Length > 0 ? choiceNames[Choice] : "",
        RowKind.Number => NumberText,
        RowKind.Key => KeyText,
        _ => Text,
    };

    private object Now() => Safe(() => setting.Value, setting.Default);

    private void Write(Func<object> value)
    {
        try
        {
            object wanted = value();
            if (Same(setting.Value, wanted))
                return;
            setting.Value = wanted;
            book.Wrote(this, setting.Section);
        }
        catch (Exception ex)
        {
            book.Problem(Id, ex);
        }
    }

    private T Safe<T>(Func<T> read, T otherwise)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            book.Problem(Id, ex);
            return otherwise;
        }
    }

    private static bool Same(object a, object b)
    {
        if (Ranges.IsNumber(a?.GetType()) && Ranges.IsNumber(b?.GetType()))
            return Math.Abs(Ranges.Float(a!) - Ranges.Float(b!)) < 0.0005f;
        if (a is string x && b is string y)
            return string.Equals(x.Trim(), y.Trim(), StringComparison.OrdinalIgnoreCase);
        return Equals(a, b);
    }

    /// <summary>What kind of row a stored value gets, or nothing when the page can't show it.</summary>
    internal static bool Fits(ISetting setting, Hint hint) => KindOrNone(setting, hint) != null;

    private static RowKind KindOf(ISetting setting, Hint hint) => KindOrNone(setting, hint) ?? RowKind.Text;

    private static RowKind? KindOrNone(ISetting setting, Hint hint)
    {
        Type type = setting.Type;
        if (type == typeof(bool))
            return RowKind.Switch;
        if (type == typeof(KeyCode))
            return RowKind.Key;
        if (type.IsEnum)
            return RowKind.Choice;
        if (Ranges.IsNumber(type))
            return hint.Choices is { Length: > 1 } && Ranges.IsWhole(type) ? RowKind.Choice : RowKind.Number;
        if (type != typeof(string))
            return null;
        if (hint.Key ?? Words.LooksLikeKey(setting.Name, setting.Default as string))
            return RowKind.Key;
        return RowKind.Text;
    }
}
