using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace ItemOutlines;

/// <summary>
/// Rarity colours for item names on the game's other screens: crafting, repair, cooking, harvesting, breaking down,
/// fire, first aid and the like. These screens show names in many places (lists, headings, materials, tools), so
/// instead of knowing every text of every screen, the texts of an open screen are read, and one that is exactly the
/// name of an item (with or without a count in front or behind) gets that item's colour.
///
/// A text the game has dimmed stays as dim, so a blueprint that can't be made still looks greyed, and a text the game
/// has coloured itself (red for something missing) keeps the game's colour. Texts get the game's colour back after.
/// </summary>
internal static class ScreenNames
{
    private const float ScanEvery = 0.4f;   // seconds between looking for new texts on an open screen
    private const float UsualBright = 0.9f; // the game's plain text is about this bright; darker means dimmed
    private const float Grey = 0.13f;       // a colour whose channels differ less than this is the game's plain or dimmed text
    private const int MaxLength = 48;       // names are short; descriptions aren't looked up

    private static readonly Dictionary<string, int> tiers = new(StringComparer.OrdinalIgnoreCase);
    private static List<(string Key, int Tier)> keys = new();
    private static string tableLanguage = "\n";
    private static MelonLogger.Instance log = null!;
    private static Screen[] screens = Array.Empty<Screen>();
    private static bool stopped;
    private static int problems;

    public static void Init(List<(string Key, int Tier)> nameKeys, MelonLogger.Instance to)
    {
        keys = nameKeys;
        log = to;
        screens = new Screen[]
        {
            new Of<Panel_Crafting>(), new Of<Panel_Repair>(), new Of<Panel_Cooking>(), new Of<Panel_Harvest>(), new Of<Panel_BreakDown>(),
            new Of<Panel_Inventory_Examine>(), new Of<Panel_Milling>(), new Of<Panel_FeedFire>(), new Of<Panel_FireStart>(), new Of<Panel_Affliction>(),
            new Of<Panel_GearSelect>(), new Of<Panel_PickUnits>(), new Of<Panel_CanOpening>(), new Of<Panel_IceFishing>(), new Of<Panel_TorchLight>(),
            new Of<Panel_BodyHarvest>(), new Of<Panel_ActionsRadial>(), new Of<Panel_WeaponPicker>(), new Of<Panel_FirstAid>(),
        };
    }

    /// <summary>Call every frame, after the game has written its own colours.</summary>
    public static void Tick(bool wanted)
    {
        if (stopped)
            return;
        float now = Time.unscaledTime;
        foreach (Screen screen in screens)
        {
            try
            {
                screen.Tick(wanted, now);
            }
            catch (Exception ex)
            {
                screen.Forget(); // most likely the game threw a text away; the screen is read again
                if (++problems < 4)
                    continue;
                stopped = true;
                log.Error($"Item colours on the crafting and other screens are off until the next launch: {ex}");
                foreach (Screen one in screens)
                    one.Forget();
                return;
            }
        }
    }

    /// <summary>The tier of the item this text names, or 0.</summary>
    private static int Lookup(string text)
    {
        if (text.Length < 3 || text.Length > MaxLength || text.IndexOf('\n') >= 0 || text.IndexOf('[') >= 0)
            return 0;
        string t = text.Trim();
        if (tiers.TryGetValue(t, out int tier))
            return tier;
        // "2/2 CURED DEER HIDE", "x3 STICK", "0.5 L LAMP OIL": up to two leading words with a digit or a unit
        string rest = t;
        for (int i = 0; i < 2; i++)
        {
            int space = rest.IndexOf(' ');
            if (space <= 0 || space > 9 || !(HasDigit(rest, 0, space) || (i == 1 && space <= 2)))
                break;
            rest = rest.Substring(space + 1).TrimStart();
            if (tiers.TryGetValue(rest, out tier))
                return tier;
        }
        // "Gamey Venison (Raw)": the game puts a word for the condition in front
        int first = t.IndexOf(' ');
        if (first > 2 && first < 12 && !HasDigit(t, 0, first) && tiers.TryGetValue(t.Substring(first + 1).TrimStart(), out tier))
            return tier;
        // "STICK (3)", "STICK x3"
        int last = t.LastIndexOf(' ');
        if (last > 2 && HasDigit(t, last + 1, t.Length) && tiers.TryGetValue(t.Substring(0, last).TrimEnd(), out tier))
            return tier;
        return 0;
    }

    private static bool HasDigit(string text, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            if (text[i] >= '0' && text[i] <= '9')
                return true;
        }
        return false;
    }

    /// <summary>The names in the language the game is set to. Read once, and again after the language changes.</summary>
    private static void ReadNames()
    {
        string language = Localization.Language ?? "";
        if (language == tableLanguage)
            return;
        tableLanguage = language;
        tiers.Clear();
        foreach ((string key, int tier) in keys)
        {
            string name = Localization.Get(key);
            if (string.IsNullOrWhiteSpace(name) || name == key)
                continue;
            name = name.Trim();
            if (!tiers.ContainsKey(name)) // two items with one name: the first in the list is the usual one
                tiers[name] = tier;
        }
        log.Msg($"Item colours: {tiers.Count} item names known for the crafting and other screens.");
    }

    private sealed class Entry
    {
        public UILabel Label = null!;
        public string Text = "";
        public int Tier;
        public Color Own, Mine;
        public bool Active;
    }

    private abstract class Screen
    {
        private readonly List<Entry> entries = new();
        private readonly Dictionary<IntPtr, Entry> known = new();
        private float nextScan;
        private bool open;

        protected abstract Panel_Base? Get(float now);

        public void Tick(bool wanted, float now)
        {
            Panel_Base? panel = wanted ? Get(now) : null;
            if (panel == null || !panel.IsEnabled())
            {
                if (open)
                    Close();
                return;
            }
            if (!open)
            {
                open = true;
                nextScan = 0f;
                ReadNames();
            }
            if (now >= nextScan)
            {
                nextScan = now + ScanEvery;
                Scan(panel);
            }
            foreach (Entry entry in entries)
                Keep(entry);
        }

        /// <summary>The texts of the screen as it is now. What was known about a text stays.</summary>
        private void Scan(Panel_Base panel)
        {
            entries.Clear();
            foreach (UILabel label in panel.gameObject.GetComponentsInChildren<UILabel>(true))
            {
                if (label == null)
                    continue;
                if (!known.TryGetValue(label.Pointer, out Entry? entry))
                    known[label.Pointer] = entry = new Entry { Label = label };
                entries.Add(entry);
            }
            if (known.Count > entries.Count + 200) // texts the game has thrown away
            {
                known.Clear();
                foreach (Entry entry in entries)
                    known[entry.Label.Pointer] = entry;
            }
        }

        private static void Keep(Entry entry)
        {
            UILabel label = entry.Label;
            string text = label.text ?? "";
            if (text != entry.Text)
            {
                Restore(entry); // the text is about something else now
                entry.Text = text;
                entry.Tier = Lookup(text);
            }
            if (entry.Tier == 0)
                return;
            Color now = label.color;
            if (entry.Active && Same(now, entry.Mine))
                return;
            // the game wrote a colour of its own
            entry.Active = false;
            float high = Math.Max(now.r, Math.Max(now.g, now.b)), low = Math.Min(now.r, Math.Min(now.g, now.b));
            if (high - low > Grey)
                return; // a colour that says something, such as red for missing
            Color tint = TierColors.Of(entry.Tier);
            float share = Math.Min(1f, high / UsualBright); // as dim as the game made it
            Color want = new(tint.r * share, tint.g * share, tint.b * share, now.a);
            entry.Own = now;
            entry.Mine = want;
            entry.Active = true;
            label.color = want;
        }

        private static void Restore(Entry entry)
        {
            if (!entry.Active)
                return;
            entry.Active = false;
            Color now = entry.Label.color;
            if (Same(now, entry.Mine))
                entry.Label.color = new Color(entry.Own.r, entry.Own.g, entry.Own.b, now.a);
        }

        private void Close()
        {
            open = false;
            try
            {
                foreach (Entry entry in entries)
                    Restore(entry);
            }
            finally
            {
                entries.Clear();
                known.Clear();
            }
        }

        public void Forget()
        {
            open = false;
            entries.Clear();
            known.Clear();
        }
    }

    private sealed class Of<T> : Screen where T : Panel_Base
    {
        private T? panel;
        private float nextTry;

        protected override Panel_Base? Get(float now)
        {
            if (panel != null)
                return panel;
            if (now < nextTry)
                return null;
            nextTry = now + 1f;
            panel = InterfaceManager.TryGetPanel(out T found) ? found : null;
            return panel;
        }
    }

    private static bool Same(Color a, Color b) => Math.Abs(a.r - b.r) < 0.004f && Math.Abs(a.g - b.g) < 0.004f && Math.Abs(a.b - b.b) < 0.004f;
}
