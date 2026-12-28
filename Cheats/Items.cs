using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;

namespace Cheats;

/// <summary>One thing the window can give.</summary>
/// <param name="Cell">Unused since the pictures come from the game; the window still asks for it.</param>
/// <param name="Unit">What the amount counts: nothing for pieces, "L" for liters.</param>
internal sealed record Thing(string Name, string Group, Rect Cell, string Unit, float Start, float Step, float Max, bool HasCondition, float Kg, string Note, Color Ink, string Text)
{
    public string Gear { get; init; } = "";

    private Texture? picture;
    private bool none;

    /// <summary>A picture that was handed over, for things the game has no own call for.</summary>
    public Texture? Own { get; init; }

    /// <summary>The game's own picture of it, fetched from the game the first time it's shown.</summary>
    public Texture? Picture
    {
        get
        {
            if (Own != null)
                return Own;
            if (picture == null && !none)
            {
                picture = Items.Icon(Gear);
                none = picture == null;
            }
            return picture;
        }
    }
    public How How { get; init; }
    public int Tier { get; init; }

    /// <summary>What the game keeps about it, by the short names of <see cref="Items"/>. Only what applies.</summary>
    public Dictionary<string, float> Stats { get; init; } = new();
}

/// <summary>One way to sort the list. Value is null for things that don't have it, and for every thing when it's the name.</summary>
internal sealed record Sort(string Name, Func<Thing, float?> Value, Func<Thing, string> Show, bool HighFirst);

/// <summary>One: every piece is its own item. Stack: the game counts them in one item. Fuel: a filled container. Water: part of the one supply.</summary>
internal enum How { One, Stack, Fuel, Water }

/// <summary>
/// Puts items in the backpack the way the game itself does it. The list (data/give.tsv, made from the game's own items)
/// holds only ordinary things: nothing a quest looks for, no keys, notes or collectibles, no carcasses. It carries no
/// words or pictures of the game: names and descriptions are asked from the game in the player's language, and the
/// pictures are the game's own, fetched when a thing is first shown.
/// </summary>
internal static class Items
{
    private const int PerFrame = 2, MostPieces = 50, MostInStack = 500;
    private const float MostWater = 50f;

    public static readonly string[] Groups = { "Food and drink", "First aid", "Fire starting", "Clothing", "Tools", "Weapons", "Materials", "Books" };

    /// <summary>What Home Storage adds, if it's there.</summary>
    private static readonly (string gear, string picture, string name, string group, int tier)[] Extra =
    {
        ("GEAR_HideRack", "ico_GearItem__HideRack", "Hide Rack", "Tools", 3),
        ("GEAR_MeatRack", "ico_GearItem__MeatRack", "Drying Rack", "Tools", 3),
        ("GEAR_DriedCohoSalmon", "ico_GearItem__DriedCohoSalmon", "Coho Salmon (Dried)", "Food and drink", 3),
        ("GEAR_DriedLakeWhiteFish", "ico_GearItem__DriedLakeWhiteFish", "Lake Whitefish (Dried)", "Food and drink", 2),
        ("GEAR_DriedRainbowTrout", "ico_GearItem__DriedRainbowTrout", "Rainbow Trout (Dried)", "Food and drink", 2),
        ("GEAR_DriedSmallMouthBass", "ico_GearItem__DriedSmallMouthBass", "Smallmouth Bass (Dried)", "Food and drink", 3),
    };

    private static readonly string[] Rarities = { "Common", "Useful", "Good", "Rare", "Legendary" };

    private static readonly Sort ByName = new("Name", _ => null, _ => "", false);
    private static readonly Sort ByRarity = new("Rarity", t => t.Tier, t => Rarities[Math.Clamp(t.Tier, 1, Rarities.Length) - 1], true);
    private static readonly Sort ByWeight = new("Weight", t => t.Kg, t => Say(t.Kg) + " kg", false);

    /// <summary>What a group can be sorted by besides name, rarity and weight. The direction is the useful end first.</summary>
    private static readonly Dictionary<string, Sort[]> Special = new()
    {
        ["Clothing"] = new[]
        {
            By("Warmth", "warm", v => Signed(v) + " °C"), By("Windproof", "wind", v => Signed(v) + " °C"), By("Protection", "guard", v => Say(v) + "%"),
            By("Waterproof", "water", v => Say(v) + "%"), By("Mobility", "move", v => Say(v) + "%"),
        },
        ["Food and drink"] = new[] { By("Calories", "cal", v => $"{v:0} cal"), By("Calories per kg", "calkg", v => $"{v:0} cal/kg"), By("Thirst", "drink", v => Signed(v)) },
        ["Fire starting"] = new[] { By("Burn time", "burn", Minutes), By("Heat", "heat", v => Signed(v) + " °C"), By("Fire chance", "fire", v => Signed(v) + "%") },
        ["Tools"] = new[]
        {
            By("Cutting meat", "meat", v => Say(v) + " min/kg", false), By("Breaking down", "down", v => Say(v) + "% time", false), By("Crafting", "mend", v => Signed(v) + "%"),
            By("Warmth", "warm", v => Signed(v) + " °C"), By("Wear", "wear", v => Say(v) + "% a use", false),
        },
        ["Weapons"] = new[] { By("Range", "range", v => Say(v) + " m"), By("Rounds", "clip", v => Say(v)), By("Wear", "wear", v => Say(v) + "% a use", false) },
    };

    private static readonly Dictionary<string, Sort[]> sorts = new();
    private static readonly List<Thing> all = new(), extras = new();
    private static readonly List<Row> rows = new();
    private static string? wordsOf; // the language the list was last put into words for

    /// <summary>A line of the list as it's kept: which words of the game to ask for, not the words.</summary>
    private sealed record Row(string Gear, string NameKey, string Group, int Tier, string OwnName, How How, float Units, float Kg, string Note, Dictionary<string, float> Stats, string TextKey);
    private static readonly Queue<(Thing what, float condition)> waiting = new();
    private static MelonLogger.Instance log = null!;
    private static int extrasAsked;

    /// <summary>The list in the game's language, by name. Made again when the language changes or a thing joins.</summary>
    public static IReadOnlyList<Thing> All
    {
        get
        {
            string now = Localization.Language ?? "";
            if (wordsOf != now)
            {
                all.Clear();
                foreach (Row r in rows)
                {
                    string name = r.OwnName != "" ? r.OwnName : Word(r.NameKey) ?? Plain(r.Gear);
                    all.Add(Make(r.Gear, name, r.Group, r.Tier, default, null, r.How, r.Units, r.Kg, r.Note, r.Stats, About(r)));
                }
                all.AddRange(extras);
                all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.InvariantCultureIgnoreCase));
                wordsOf = now;
                log.Msg($"Give items: {all.Count} things, named in {(now == "" ? "the game's language" : now)}.");
            }
            return all;
        }
    }

    /// <summary>The game's description, or a line of this mod's own for the few things the game says nothing about.</summary>
    private static string About(Row r) =>
        (r.TextKey != r.NameKey ? Word(r.TextKey) : null) ?? (OwnTexts.TryGetValue(r.Gear, out string? own) ? own : "");

    private static readonly Dictionary<string, string> OwnTexts = new()
    {
        ["GEAR_ClothSheet"] = "A whole sheet of cloth, not yet cut up.",
        ["GEAR_Nylon"] = "A piece of synthetic cloth, light and tough.",
        ["GEAR_NewsprintBootStuffing"] = "Old newspaper to stuff your boots with. It adds a little warmth.",
        ["GEAR_NewsprintInsulation"] = "Old newspaper to put under your clothes. It adds a little warmth.",
        ["GEAR_AccelerantGunpowder"] = "Loose gunpowder that helps a fire catch.",
        ["GEAR_BasicShoes"] = "Light running shoes, made for dry roads and not for snow.",
    };

    private static string? Word(string key)
    {
        if (key == "")
            return null;
        string got = Localization.Get(key);
        return string.IsNullOrWhiteSpace(got) || got == key ? null : got.Trim();
    }

    /// <summary>"GEAR_WoolSocks" as "Wool Socks", for a thing the game has no name for.</summary>
    private static string Plain(string gear) =>
        System.Text.RegularExpressions.Regex.Replace(gear.StartsWith("GEAR_", StringComparison.Ordinal) ? gear[5..] : gear, "(?<=[a-z])(?=[A-Z0-9])", " ");

    private static readonly HashSet<string> noPicture = new();

    /// <summary>Things the game has no picture of their own for, and the thing whose picture they show instead. The same ones as in Map Markers.</summary>
    private static readonly Dictionary<string, string> StandIns = new()
    {
        ["GEAR_BookA"] = "KnowledgePVbook1", ["GEAR_CompressionBandage"] = "HeavyBandage", ["GEAR_AccelerantGunpowder"] = "Accelerant",
        ["GEAR_NewsprintBootStuffing"] = "Newsprint", ["GEAR_OldMansBeardHarvested"] = "OldMansBeard",
    };

    /// <summary>The picture the game itself shows for it in the backpack.</summary>
    public static Texture? Icon(string gear)
    {
        try
        {
            // the game's own picture of the insulation is only a purple stand-in for one that was never made
            Texture2D? got = gear == "" ? null
                : gear == "GEAR_NewsprintInsulation" ? Utils.GetInventoryGridIconTexture("ico_GearItem__Newsprint")
                : Utils.GetInventoryIconTextureFromPrefabName(gear, false);
            if (got == null && StandIns.TryGetValue(gear, out string? other))
                got = Utils.GetInventoryGridIconTexture("ico_GearItem__" + other);
            if (got == null && noPicture.Add(gear))
                log.Msg($"Give items: the game has no picture for {gear}.");
            return got;
        }
        catch (Exception ex)
        {
            if (noPicture.Add(gear))
                log.Warning($"Give items: no picture for {gear}: {ex.Message}");
            return null;
        }
    }
    public static Texture2D? Sheet { get; private set; }

    /// <summary>The ways to sort a group. Always the same objects, so a choice can be kept.</summary>
    public static IReadOnlyList<Sort> SortsFor(string group)
    {
        if (!sorts.TryGetValue(group, out Sort[]? known))
            sorts[group] = known = new[] { ByName, ByRarity, ByWeight }.Concat(Special.TryGetValue(group, out Sort[]? own) ? own : Array.Empty<Sort>()).ToArray();
        return known;
    }

    private static Sort By(string name, string stat, Func<float, string> show, bool highFirst = true) =>
        new(name, t => t.Stats.TryGetValue(stat, out float v) ? v : null, t => t.Stats.TryGetValue(stat, out float v) ? show(v) : "", highFirst);

    private static string Say(float value)
    {
        string text = value.ToString(Math.Abs(value) < 0.1f ? "0.###" : "0.##", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }
    private static string Signed(float value) => (value > 0f ? "+" : "") + Say(value);
    private static string Minutes(float value) => value < 60f ? $"{Math.Max(1f, value):0} min" : Say(value / 60f) + " h";

    /// <summary>The rarity colours of the style guide, the same numbers as in Scavenging.</summary>
    private static Color Ink(int tier) => tier switch
    {
        1 => new Color(0.612f, 0.569f, 0.518f),
        2 => new Color(0.561f, 0.647f, 0.506f),
        3 => new Color(0.518f, 0.639f, 0.741f),
        4 => new Color(0.671f, 0.561f, 0.741f),
        5 => new Color(0.847f, 0.710f, 0.400f),
        _ => new Color(0.93f, 0.92f, 0.89f),
    };

    /// <summary>Reads the list. Called while the game starts, so that opening the window costs little.</summary>
    public static void Load(MelonLogger.Instance logger)
    {
        log = logger;
        using (StreamReader reader = new(Open("give.tsv")))
        {
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] f = line.Split('\t');
                How how = f[5] switch { "water" => How.Water, "fuel" => How.Fuel, "stack" => How.Stack, _ => How.One };
                rows.Add(new Row(f[0], f[1], f[2], (int)Number(f[3]), f[4], how, Number(f[6]), Number(f[7]), f[8], Stats(f[9]), f[10]));
            }
        }
        // The window wants a sheet to fall back on. It's empty: a thing without a picture shows none.
        Texture2D sheet = new(2, 2, TextureFormat.RGBA32, false) { name = "Cheats items", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        for (int i = 0; i < 4; i++)
            sheet.SetPixel(i % 2, i / 2, Color.clear);
        sheet.Apply(false, true);
        Sheet = sheet;
        wordsOf = null;
    }

    private static Stream Open(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);

    /// <summary>"warm=4;wind=2" as numbers.</summary>
    private static Dictionary<string, float> Stats(string text) =>
        text.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')).ToDictionary(p => p[0], p => Number(p[1]));

    private static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);

    private static Thing Make(string gear, string name, string group, int tier, Rect cell, Texture? picture, How how, float units, float kg, string note, Dictionary<string, float> stats, string text)
    {
        // a bottle's or a box's worth at once: 20 matches, 6 painkillers
        (string unit, float start, float step, float most) = how switch
        {
            How.Water => ("L", 1f, 0.5f, MostWater),
            How.Stack => ("", Math.Max(units, 1f), 1f, MostInStack),
            _ => ("", 1f, 1f, MostPieces),
        };
        return new Thing(name, group, cell, unit, start, step, most, how is How.One or How.Stack, how == How.Water ? 1f : kg, note, Ink(tier), text) { Gear = gear, How = how, Tier = tier, Stats = stats, Own = picture };
    }

    /// <summary>One frame while a save is loaded.</summary>
    public static void Tick()
    {
        // one per frame, since Home Storage may still have to make them
        if (extrasAsked < Extra.Length)
            AskForExtra(Extra[extrasAsked++]);
        for (int i = 0; i < PerFrame && waiting.Count > 0; i++)
        {
            (Thing what, float condition) = waiting.Dequeue();
            if (Add(what, 1, condition))
                continue;
            log.Warning($"{what.Name}: the rest couldn't be added.");
            waiting.Clear();
        }
    }

    private static void AskForExtra((string gear, string picture, string name, string group, int tier) extra)
    {
        try
        {
            GameObject? made = Resources.Load(extra.gear, Il2CppType.Of<GameObject>())?.TryCast<GameObject>();
            GearItem? gear = made != null ? made.GetComponent<GearItem>() : null;
            Texture2D? picture = gear != null ? Utils.GetInventoryGridIconTexture(extra.picture) : null;
            if (picture == null)
                return; // Home Storage isn't there
            float kg = gear!.m_WeightKG;
            Dictionary<string, float> stats = new();
            if (gear.m_FoodItem != null && kg > 0f)
                (stats["cal"], stats["calkg"], stats["drink"]) = (gear.m_FoodItem.m_CaloriesTotal, gear.m_FoodItem.m_CaloriesTotal / kg, gear.m_FoodItem.m_ReduceThirst);
            // Home Storage gives them no rarity; they count as what they're made from
            Thing thing = Make(extra.gear, extra.name, extra.group, extra.tier, default, picture, How.One, 1f, kg, "From Home Storage", stats, gear.m_Description ?? "");
            extras.Add(thing);
            wordsOf = null; // the list is put together again the next time it's asked for
        }
        catch (Exception ex)
        {
            log.Warning($"{extra.name} is left out of the list: {ex.Message}");
        }
    }

    /// <summary>The save is being left; what hasn't been added yet doesn't belong in the next one.</summary>
    public static void Forget() => waiting.Clear();

    /// <summary>Puts it in the backpack and returns the line to show.</summary>
    public static string Give(Thing what, float amount, int condition)
    {
        amount = Mathf.Clamp(amount, what.Step, what.Max);
        float part = what.HasCondition ? Mathf.Clamp(condition, 1, 100) / 100f : 1f;
        try
        {
            if (waiting.Count > 0)
                return "Still adding the last ones";
            bool done;
            if (what.How == How.Water)
            {
                done = GameManager.GetInventoryComponent().AddToWaterSupply(amount, LiquidQuality.Potable);
            }
            else
            {
                int pieces = Mathf.RoundToInt(amount);
                done = Add(what, what.How == How.Stack ? pieces : 1, part);
                for (int i = 1; done && i < pieces && what.How != How.Stack; i++)
                    waiting.Enqueue((what, part));
            }
            string count = what.Unit == "" ? $"{Mathf.RoundToInt(amount)} x " : $"{amount.ToString("0.#", CultureInfo.InvariantCulture)} {what.Unit} ";
            log.Msg($"Give {count}{what.Gear} at {part * 100f:0}%: {(done ? "done" : "the game didn't make it")}.");
            return done ? $"Added {count}{what.Name}" : $"{what.Name} can't be added here";
        }
        catch (Exception ex)
        {
            waiting.Clear();
            log.Error($"{what.Gear}: {ex}");
            return $"{what.Name} can't be added here";
        }
    }

    private static bool Add(Thing what, int units, float condition)
    {
        // the game's own call: it joins a stack of the same condition and tells the rest of the game about it
        GearItem? gear = GameManager.GetPlayerManagerComponent().InstantiateItemInPlayerInventoryWithCondition(what.Gear, units, condition, false);
        if (gear == null)
            return false;
        if (what.How == How.Fuel && gear.m_LiquidItem != null)
            gear.m_LiquidItem.m_LiquidLiters = gear.m_LiquidItem.m_LiquidCapacityLiters; // some come half empty
        return true;
    }
}
