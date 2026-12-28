using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MapMarkers;

/// <summary>One thing out of the game's level files. Quest is set when the story decides when you can get to it.</summary>
internal sealed record Marker(string Region, string Kind, string Icon, string Group, string Name, string Note, float X, float Y, float Z, bool Story, string Quest, int Count, string Gear, string When);

/// <summary>What an item is worth compared with others of its category. Tier 0 is for keys, notes and the like.</summary>
internal sealed record Rank(string Category, int Tier, string Name, string Special);

/// <summary>A thing that lies in a place, by the level files (Chance below 1: not always there).</summary>
internal sealed record Placed(string Kind, string Gear, float Count, float Chance, string Quest, bool Locked = false, string Needs = "");

/// <summary>How a locked thing opens. Kind is the icon that shows it: "key", "prybar" or "?". Have = it's in your backpack; Line = what a click says.</summary>
internal sealed record Bolt(string Kind, bool Have, string Line)
{
    public static readonly Bolt Unknown = new(AtlasRules.Unknown, false, "Locked");
}

/// <summary>What's to find somewhere.</summary>
internal sealed class Haul
{
    public sealed class Thing
    {
        public string Gear = "";
        public Rank Rank = null!;
        public float Count;
        public string Quest = "";
        public bool Now = true;
        public Bolt? Bolt; // the lock it's behind, while that is shut
        public bool Locked => Bolt != null;
    }

    public readonly List<Thing> Things = new();
    public bool Visited;
    public bool Whole;  // you've been in every part of it
    public int Unsearched, Yours;
    public Haul? Own; // your own things there
    public int Lost; // your things a quest has kept; only for the log

    public static int Round(float n) => (int)MathF.Round(n, MidpointRounding.AwayFromZero);

    /// <summary>How many things you'd find, as near as it can be told.</summary>
    public int Total => Round(Things.Where(t => t.Now && !t.Locked).Sum(t => t.Rank.Tier == 0 ? 1f : t.Count));
    public bool Special => Things.Any(t => t.Rank.Tier == 0 && t.Now && !t.Locked);
    public bool HasLocked => Things.Any(t => t.Locked);
    public bool Empty => Total == 0 && Unsearched == 0 && Things.All(t => (t.Now || !AtlasRules.ShowLater) && !t.Locked);

    /// <summary>
    /// Nothing left that you could take now: you've been everywhere in it, searched everything, and nothing waits behind
    /// a lock. What the story brings later doesn't count, so the tick neither waits for it nor gives it away.
    /// </summary>
    public bool Done => Whole && Total == 0 && Unsearched == 0 && !Things.Any(t => t.Now && t.Locked);

    /// <summary>The best tier you can count on finding here.</summary>
    public int Top => Things.Where(t => t.Rank.Tier > 0).GroupBy(t => t.Rank.Tier).Where(g => g.Sum(t => t.Count) >= 0.5f).Select(g => g.Key).DefaultIfEmpty(0).Max();

    public void Add(Rank? rank, string gear, float count, string quest = "", bool now = true, Bolt? bolt = null)
    {
        if (count <= 0f || rank == null)
            return; // not something you'd pick up
        Thing? known = Things.FirstOrDefault(t => t.Rank.Name == rank.Name && t.Rank.Tier == rank.Tier && t.Now == now && t.Bolt == bolt && (bolt == null || t.Quest == quest));
        if (known == null)
            Things.Add(new Thing { Gear = gear, Rank = rank, Count = count, Quest = quest, Now = now, Bolt = bolt });
        else
            known.Count += count;
    }
}

/// <summary>A place on the map: its icon, and what its card says.</summary>
internal sealed class Pin
{
    public string Icon = "dot", Group = "Places", Name = "", Note = "", Quest = "", When = "";
    public float X, Y, Z;
    public bool Story, Now, Lift;    // Lift: the game writes the name here, so the icon goes above it
   // Now: a quest item, key or note you can take right away
    public int Count = 1;
    public List<(string scene, float x, float z)> Scenes = new(); // the insides, and the door to each: the inside of a building or cave
    public List<(string gear, int units)> Things = new(); // what lies here
    public List<(string gear, int units)> Shut = new();   // what a locked box holds
    public Bolt? Bolt;       // how that box opens
    public bool Own;         // your own things, only shown when you ask for them
}

/// <summary>One picture on a card: an item (Gear) or, for things that are only likely, the icon of their category.</summary>
internal sealed record Tile(string Gear, string Icon, int Tier, int Count, bool Faint, string Name = "", string Category = "", string Quest = "", Bolt? Bolt = null);

/// <summary>What a card shows: a title, what stands in the way, the things as pictures, and what's still closed.</summary>
internal sealed record Card(string Title, string Lines, IReadOnlyList<Tile> Tiles, int Unsearched, int Yours, string Quest = "");

/// <summary>The parts that don't need the game.</summary>
internal static class AtlasRules
{
    public static readonly string[] Categories = { "Food and drink", "First aid", "Fire starting", "Clothing", "Tools", "Materials" };
    public static readonly string[] TierNames = { "", "Common", "Useful", "Good", "Rare", "Legendary" };
    /// <summary>Muted, like the rest of the game: grey-brown, green, blue, purple, gold.</summary>
    public static readonly string[] TierColors = { "B9B4AA", "9C9184", "8FA581", "84A3BD", "AB8FBD", "D8B566" };

    /// <summary>Quest things, keys and notes, the same pale green as their outlines.</summary>
    public const string QuestColor = "A9CBB8";

    public static readonly string[] Groups =
    {
        "Places", "Caves and ropes", "Loose items", "Keys and notes", "Quest items", "Containers", "Camps and benches",
        "Plants", "Wood and coal", "Animals", "Vehicles", "Story-locked", "Possible limbs",
    };

    public static string Tint(int tier, string text) => $"[{TierColors[Math.Clamp(tier, 0, 5)]}]{text}[-]";
    public static string Dull(string text) => $"[7A7A7A]{text}[-]";

    // ---- reading the lists ----

    public static IEnumerable<string[]> Rows(string text, int columns)
    {
        foreach (string line in text.Split('\n'))
        {
            string row = line.TrimEnd('\r');
            if (row == "" || row[0] == '#')
                continue;
            string[] p = row.Split('\t');
            if (p.Length < columns)
                Array.Resize(ref p, columns);
            yield return p.Select(s => s ?? "").ToArray();
        }
    }

    public static float Number(string s, float otherwise = 0f) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : otherwise;

    public static List<Marker> ReadMarkers(string text) => Rows(text, 14)
        .Select(p => new Marker(p[0], p[1], p[2], p[3], p[4], p[5], Number(p[6]), Number(p[7]), Number(p[8]), p[9] == "1", p[10], Math.Max(1, (int)Number(p[11], 1f)), p[12], p[13]))
        .ToList();

    public static Dictionary<string, Rank> ReadRanks(string text)
    {
        Dictionary<string, Rank> ranks = new(StringComparer.OrdinalIgnoreCase);
        foreach (string[] p in Rows(text, 5))
            ranks[p[0]] = new Rank(p[1], (int)Number(p[2]), p[3], p[4]);
        return ranks;
    }

    public static Dictionary<string, List<Placed>> ReadInteriors(string text) => Rows(text, 7)
        .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.Select(p => new Placed(p[1], p[2], Number(p[3], 1f), Number(p[4], 1f), p[5], IsLock(p[6]), Needs(p[6]))).ToList());

    /// <summary>"locked, needs a key", "safe, crack the dial"; not the ones that are only sometimes locked.</summary>
    private static bool IsLock(string note) => note.Contains("locked,", StringComparison.Ordinal) || note.Contains("safe, crack", StringComparison.Ordinal);

    /// <summary>"Locked, needs Prybar" gives "Prybar", a safe "Safe", anything else "".</summary>
    public static string Needs(string note)
    {
        if (note.Contains("safe, crack", StringComparison.Ordinal))
            return "Safe";
        int at = note.IndexOf("needs ", StringComparison.Ordinal);
        if (at < 0 || !note.Contains("ocked", StringComparison.Ordinal))
            return "";
        string needs = note[(at + 6)..];
        int end = needs.IndexOf(';');
        return (end < 0 ? needs : needs[..end]).Trim();
    }

    public static List<(string region, float x, float y, float z, string scene)> ReadDoors(string text) =>
        Rows(text, 5).Select(p => (p[0], Number(p[1]), Number(p[2]), Number(p[3]), p[4])).ToList();

    // ---- pins ----

    public static float Reach(string group) => group switch
    {
        "Plants" or "Wood and coal" or "Possible limbs" => 35f,
        "Animals" => 40f,
        "Containers" => 12f,
        _ => 5f,
    };

    /// <summary>
    /// The pins of a region from the level files. Equal things close together share one. Keep decides about things
    /// that may be gone by now (null: everything is still there).
    /// </summary>
    public static List<Pin> Pins(string region, IEnumerable<Marker> markers, IEnumerable<(string region, float x, float y, float z, string scene)> doors, Func<Marker, bool>? keep = null)
    {
        List<Pin> pins = new();
        foreach (var same in markers.Where(m => m.Region == region && (keep == null || keep(m))).GroupBy(m => (m.Group, m.Icon, m.Name, m.Note, m.Story, m.Quest, m.Gear, m.When)))
        {
            float r = Reach(same.Key.Group);
            List<List<Marker>> groups = new();
            foreach (Marker m in same.OrderBy(m => m.X).ThenBy(m => m.Z))
            {
                List<Marker>? near = groups.FirstOrDefault(g => Math.Abs(g[0].X - m.X) <= r && Math.Abs(g[0].Z - m.Z) <= r);
                if (near == null)
                    groups.Add(new List<Marker> { m });
                else
                    near.Add(m);
            }
            foreach (List<Marker> g in groups)
            {
                Pin pin = new()
                {
                    Icon = g[0].Icon, Group = g[0].Group, Name = g[0].Name, Note = g[0].Note, Quest = g[0].Quest, When = g[0].When, Story = g[0].Story,
                    X = g.Average(m => m.X), Y = g.Average(m => m.Y), Z = g.Average(m => m.Z), Count = g.Sum(m => m.Count), Lift = g[0].Kind == "location",
                };
                if (g[0].Gear != "")
                {
                    pin.Things.Add((g[0].Gear, pin.Count));
                    pin.Icon = GearIcon(g[0].Gear) ?? pin.Icon;
                }
                pins.Add(pin);
            }
        }

        // every inside belongs to the nearest building or cave
        List<Pin> ways = pins.Where(p => p.Group is "Places" or "Caves and ropes" or "Story-locked").ToList();
        foreach (var door in doors.Where(d => d.region == region))
        {
            Pin? at = ways.Where(p => Away(p, door.x, door.z) < 14f).OrderBy(p => Away(p, door.x, door.z)).FirstOrDefault();
            if (at == null)
            {
                at = new Pin { Icon = "house", Name = "Building", X = door.x, Y = door.y, Z = door.z };
                pins.Add(at);
                ways.Add(at);
            }
            // a building with several doors is one place
            Pin? already = ways.FirstOrDefault(p => p != at && Away(p, door.x, door.z) < 45f && p.Scenes.Any(s => s.scene == door.scene));
            if (already != null)
            {
                if (at.Scenes.Count == 0)
                {
                    pins.Remove(at);
                    ways.Remove(at);
                }
            }
            else if (!at.Scenes.Any(s => s.scene == door.scene))
                at.Scenes.Add((door.scene, door.x, door.z));
        }
        return pins;
    }

    public static float Away(Pin p, float x, float z) => MathF.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z));

    /// <summary>
    /// Things lying outside, as they are now. What lies within a few steps shares one pin; keys, notes and quest
    /// items always get their own.
    /// </summary>
    public static List<Pin> Loose(IEnumerable<(string gear, int units, float x, float y, float z)> things, IReadOnlyDictionary<string, Rank> ranks, Func<string, string> questOf)
    {
        List<Pin> pins = new();
        foreach (var t in things)
        {
            if (!ranks.TryGetValue(t.gear, out Rank? rank) || t.gear.Equals("GEAR_Stone", StringComparison.OrdinalIgnoreCase))
                continue;
            if (t.gear.Equals("GEAR_Stick", StringComparison.OrdinalIgnoreCase))
            {
                Pin? pile = pins.FirstOrDefault(p => p.Group == "Wood and coal" && Away(p, t.x, t.z) < 30f);
                if (pile == null)
                    pins.Add(pile = new Pin { Icon = "limb", Group = "Wood and coal", Name = rank.Name, X = t.x, Y = t.y, Z = t.z, Count = 0 });
                pile.Count += Math.Max(1, t.units);
                continue;
            }
            if (rank.Special != "" || rank.Tier == 0)
            {
                pins.Add(new Pin
                {
                    Icon = SpecialIcon(rank.Special), Group = rank.Special == "quest" ? "Quest items" : "Keys and notes", Name = rank.Name,
                    Quest = questOf(t.gear), Now = true, X = t.x, Y = t.y, Z = t.z, Things = { (t.gear, t.units) },
                });
                continue;
            }
            Pin? near = pins.FirstOrDefault(p => p.Group == "Loose items" && Away(p, t.x, t.z) < 6f);
            if (near == null)
                pins.Add(near = new Pin { Group = "Loose items", X = t.x, Y = t.y, Z = t.z });
            near.Things.Add((t.gear, t.units));
        }
        foreach (Pin pin in pins.Where(p => p.Group == "Loose items"))
        {
            Rank best = pin.Things.Select(t => ranks[t.gear]).OrderByDescending(r => r.Tier).First();
            string top = pin.Things.First(t => ranks[t.gear] == best).gear;
            pin.Icon = GearIcon(top) ?? CategoryIcon(best.Category);
            pin.Name = pin.Things.Count == 1 ? best.Name : $"{pin.Things.Count} things lying here";
        }
        return pins;
    }

    public static string SpecialIcon(string special) => special switch { "key" => "key", "note" => "note", "collectible" => "collectible", _ => "quest" };

    /// <summary>Things that have an icon of their own.</summary>
    public static string? GearIcon(string gear)
    {
        string g = gear.ToLowerInvariant();
        foreach ((string part, string icon) in new[]
        {
            ("riflecleaning", "tool"), ("rifleammo", "ammobench"), ("revolverammo", "ammobench"), ("rifle", "rifle"), ("revolver", "revolver"), ("distresspistol", "revolver"),
            ("flaregun", "revolver"), ("flare", "flare"), ("flashlight", "flare"), ("bowstring", "material"), ("gear_bow", "bow"), ("arrow", "bow"), ("knife", "knife"), ("hatchet", "hatchet"),
            ("prybar", "prybar"), ("snare", "snare"), ("bedroll", "bed"), ("rope", "rope"), ("backpack", "backpack"), ("match", "matches"), ("soda", "drink"), ("water", "drink"),
            ("coffee", "drink"), ("tea", "drink"), ("coal", "coal"), ("cattail", "cattail"), ("rosehip", "rosehip"), ("reishi", "mushroom"), ("oldmansbeard", "lichen"),
        })
        {
            if (g.Contains(part))
                return icon;
        }
        return null;
    }

    public static string CategoryIcon(string category) => category switch
    {
        "Food and drink" => "food", "First aid" => "firstaid", "Fire starting" => "matches", "Clothing" => "clothing", "Tools" => "tool", _ => "material",
    };

    // ---- what's inside ----

    /// <summary>What the level files say about a place you haven't been to. Random things count by their chance.</summary>
    public static void AddEstimate(Haul haul, IEnumerable<Placed> placed, IReadOnlyDictionary<string, Rank> ranks, Func<string, bool> open, Func<string, string, Bolt> boltOf, Bolt? door = null)
    {
        foreach (Placed p in placed)
        {
            if (p.Kind == "container")
            {
                haul.Unsearched += (int)MathF.Round(p.Count);
                continue;
            }
            ranks.TryGetValue(p.Gear, out Rank? rank);
            if (p.Locked || door != null)
            {
                haul.Add(rank, p.Gear, p.Count * p.Chance, p.Quest, true, door ?? boltOf(p.Needs, p.Quest));
                continue;
            }
            bool now = p.Quest == "" || open(p.Quest);
            if (!now && rank is { Special: "" })
                continue; // not there yet
            haul.Add(rank, p.Gear, p.Count * p.Chance, p.Quest, now);
        }
    }

    public static Card Describe(Pin pin, Haul? haul, IReadOnlyDictionary<string, Rank> ranks)
    {
        StringBuilder lines = new();
        void Line(string text) => lines.Append(lines.Length > 0 ? "\n" : "").Append(text);

        string title = pin.Count > 1 && pin.Things.Count == 0 ? $"{pin.Name}  x{pin.Count}" : pin.Name;
        // once you've been inside, how it was locked no longer matters
        if (pin.Note != "" && !(pin.Note.StartsWith("Locked", StringComparison.Ordinal) && (!ShowLocked || haul?.Visited == true || pin.Scenes.Count > 0 && !pin.Story)))
            Line(Dull(pin.Note));
        if (pin.Quest != "" && (pin.Now || pin.Story))
            Line(Dull((pin.Now ? "For: " : "Story: ") + pin.Quest));
        else if (pin.Story)
            Line(Dull("Opens with the story"));

        List<Tile> tiles = new();
        if (haul == null && pin.Things.Count + pin.Shut.Count > 0)
        {
            haul = Pile(pin, ranks)!;
            tiles.AddRange(Tiles(haul));
        }
        else if (haul != null)
        {
            tiles.AddRange(Tiles(haul));
            if (!haul.Visited)
                Line(Dull("Not visited"));
            else if (tiles.Count == 0)
                Line(Dull("Nothing left"));
        }
        return new Card(title, lines.ToString(), tiles, pin.Scenes.Count > 0 ? haul?.Unsearched ?? 0 : 0, haul?.Yours ?? 0, pin.Story || pin.Now ? pin.Quest : "");
    }

    /// <summary>
    /// Best things first. What's certain gets its own picture; what's only likely (somewhere you haven't been) is put
    /// together by category and tier.
    /// </summary>
    public const string Unknown = "?";

    /// <summary>Switches: what's behind a lock, and what comes later, can be left out of everything that's shown.</summary>
    public static bool ShowLocked = true, ShowLater = true;

    public static List<Tile> Tiles(Haul haul)
    {
        List<Tile> tiles = haul.Things.Where(t => t.Rank.Tier == 0 && !t.Locked && (t.Now || ShowLater)).OrderByDescending(t => t.Now).Select(t => new Tile(t.Gear, SpecialIcon(t.Rank.Special), 0, 1, !t.Now, t.Rank.Name, Word(t.Rank.Special), t.Quest)).ToList();
        List<Haul.Thing> sure = haul.Things.Where(t => t.Rank.Tier > 0 && !t.Locked && (t.Now || ShowLater) && t.Count >= 0.6f).ToList();
        var likely = haul.Things.Where(t => t.Rank.Tier > 0 && !t.Locked && (t.Now || ShowLater) && t.Count < 0.6f).GroupBy(t => (t.Rank.Category, t.Rank.Tier))
            .Select(g => (g.Key.Category, g.Key.Tier, n: Haul.Round(g.Sum(t => t.Count)))).Where(g => g.n > 0);
        tiles.AddRange(sure.Select(t => new Tile(t.Gear, CategoryIcon(t.Rank.Category), t.Rank.Tier, Math.Max(1, Haul.Round(t.Count)), false, t.Rank.Name, t.Rank.Category, t.Quest))
            .Concat(likely.Select(g => new Tile("", CategoryIcon(g.Category), g.Tier, g.n, true, g.Category, "Likely")))
            .OrderByDescending(t => t.Tier).ThenBy(t => t.Icon).ThenBy(t => t.Faint));
        // behind a lock: only how good it is and how it opens, one square for each tier
        tiles.AddRange(haul.Things.Where(t => t.Locked && ShowLocked && (t.Now || ShowLater)).GroupBy(t => (t.Rank.Tier, Bolt: t.Bolt!, Quest: t.Bolt!.Kind == Unknown ? t.Quest : "")).Where(g => g.Sum(t => t.Count) >= 0.5f)
            .OrderByDescending(g => g.Key.Tier == 0 ? 6 : g.Key.Tier).ThenByDescending(g => g.Key.Bolt.Have).ThenBy(g => g.Key.Bolt.Kind)
            .Select(g => new Tile("", g.Key.Bolt.Kind, g.Key.Tier, 1, false, "Locked away", g.Key.Tier == 0 ? "Something special" : "", g.Key.Quest, g.Key.Bolt)));
        return tiles;
    }

    public static string Word(string special) => special switch { "key" => "Key", "note" => "Note", "collectible" => "Collectible", _ => "Quest item" };

    /// <summary>What a tile is, in one coloured line: its rarity, or for keys and notes what kind of thing it is.</summary>
    public static string Kind(Tile tile) => tile.Tier == 0 ? $"[{QuestColor}]{tile.Category}[-]"
        : Tint(tile.Tier, TierNames[tile.Tier]) + (tile.Category == "" ? "" : Dull("  " + tile.Category));

    public static string Text(Tile tile, string known) => tile.Bolt != null ? tile.Bolt.Line
        : tile.Gear == "" ? "Likely here"
        : known != "" ? known
        : tile.Category switch { "Note" or "Collectible" => "Not read yet", "Key" => "It opens a lock somewhere.", _ => "" };

    // ---- blocks ----

    /// <summary>What may join into one block: everything worth looting, and nature and story things among themselves.</summary>
    public static string Kind(Pin pin) => pin.Story ? "Story" : pin.Group switch
    {
        "Plants" or "Animals" or "Wood and coal" or "Possible limbs" => pin.Group,
        _ => "Loot",
    };

    /// <summary>
    /// Puts neighbours together, the most important first, so every block forms around something that matters. Reach is
    /// in map units, so it shrinks as you come closer. Two that would be drawn over each other always join, however close
    /// you are: halfX and halfY say how much room each takes, in map units too.
    /// </summary>
    public static List<List<int>> Bunch(IReadOnlyList<(float x, float y, string kind, float weight, float halfX, float halfY)> spots, float reach)
    {
        List<List<int>> blocks = new();
        bool[] used = new bool[spots.Count];
        foreach (int i in Enumerable.Range(0, spots.Count).OrderByDescending(i => spots[i].weight).ThenBy(i => i))
        {
            if (used[i])
                continue;
            used[i] = true;
            List<int> block = new() { i };
            float r = spots[i].kind == "Loot" ? reach : reach * 1.35f;
            for (int j = 0; j < spots.Count; j++)
            {
                float dx = spots[j].x - spots[i].x, dy = spots[j].y - spots[i].y;
                bool over = Math.Abs(dx) < spots[i].halfX + spots[j].halfX && Math.Abs(dy) < spots[i].halfY + spots[j].halfY;
                if (used[j] || spots[j].kind != spots[i].kind || !over && dx * dx + dy * dy > r * r)
                    continue;
                used[j] = true;
                block.Add(j);
            }
            blocks.Add(block);
        }
        return blocks;
    }

    /// <summary>How far apart things may be on the screen to join. Close = 1 is the game's own distance; near the closest only what lies over each other joins.</summary>
    public static float Together(float close) => close <= 1f ? 26f + 12f * (1f - close) : close < 2f ? 26f : 26f * Math.Clamp((3f - close) / 1f, 0f, 1f);

    /// <summary>How many squares fit in a row so the last row is as full as possible: the usual number, or one or two fewer or one more.</summary>
    public static int InRow(int count, int usual)
    {
        if (count <= usual + 1)
            return Math.Max(1, count);
        int from = count > usual * 4 ? usual : usual - 2;
        return Enumerable.Range(from, usual + 2 - from).OrderBy(n => (n - count % n) % n + Math.Max(0, (count + n - 1) / n - n) * 2 + Math.Abs(n - usual) * 0.1f).First();
    }

    /// <summary>One haul for a whole block.</summary>
    public static Haul Sum(IEnumerable<Haul> hauls)
    {
        Haul sum = new() { Whole = true };
        foreach (Haul h in hauls)
        {
            sum.Visited |= h.Visited;
            sum.Whole &= h.Whole;
            sum.Unsearched += h.Unsearched;
            sum.Yours += h.Yours;
            foreach (Haul.Thing t in h.Things)
                sum.Add(t.Rank, t.Gear, t.Count, t.Quest, t.Now, t.Bolt);
        }
        return sum;
    }

    /// <summary>The lock to show on the map for a place where everything left is locked: one you can open first, then the best.</summary>
    public static Bolt BestBolt(Haul haul) =>
        haul.Things.Where(t => t.Locked).OrderByDescending(t => t.Bolt!.Have).ThenByDescending(t => t.Rank.Tier == 0 ? 6 : t.Rank.Tier).Select(t => t.Bolt!).FirstOrDefault() ?? Bolt.Unknown;

    /// <summary>The card of a place while the map shows your own things.</summary>
    public static Card DescribeOwn(Pin pin, Haul? own)
    {
        List<Tile> tiles = own == null ? new List<Tile>() : Tiles(own);
        return new Card(pin.Name, tiles.Count > 0 ? Dull("Your things") : Dull("Nothing of yours"), tiles, 0, 0);
    }

    /// <summary>What lies in a pile or a searched box, as a haul.</summary>
    public static Haul? Pile(Pin pin, IReadOnlyDictionary<string, Rank> ranks)
    {
        if (pin.Things.Count + pin.Shut.Count == 0)
            return null;
        Haul haul = new() { Visited = true };
        foreach ((string gear, int units) in pin.Things)
        {
            ranks.TryGetValue(gear, out Rank? rank);
            haul.Add(rank, gear, units, pin.Quest);
        }
        foreach ((string gear, int units) in pin.Shut)
        {
            ranks.TryGetValue(gear, out Rank? rank);
            haul.Add(rank, gear, units, pin.Quest, true, pin.Bolt ?? Bolt.Unknown);
        }
        return haul;
    }

    /// <summary>The pin that stands for a block. The first member is the most important one.</summary>
    public static Pin Block(IReadOnlyList<Pin> members)
    {
        Pin first = members[0];
        Pin block = new() { Icon = first.Icon, Group = first.Group, Story = first.Story, Now = members.Any(m => m.Now), Count = 1 };
        List<Pin> places = members.Where(m => m.Scenes.Count > 0).ToList();
        block.Scenes = places.SelectMany(m => m.Scenes).ToList();
        if (Kind(first) == "Loot" && !first.Story)
        {
            block.Name = places.Count > 1 ? $"{places.Count} places" : $"{first.Name} and around";
            block.Now = false;
            return block;
        }
        block.Name = first.Story ? "Later in the story" : first.Group;
        block.Story = false; // the card names each quest itself
        var names = members.GroupBy(m => m.Story && m.Quest != "" ? $"{m.Name}: {m.Quest}" : m.Name).Select(g => (g.Key, n: g.Sum(m => m.Count))).OrderByDescending(g => g.n).ToList();
        block.Note = string.Join("\n", names.Take(8).Select(g => g.n > 1 ? $"{g.Key}  x{g.n}" : g.Key)) + (names.Count > 8 ? $"\nand {names.Count - 8} more" : "");
        return block;
    }
}
