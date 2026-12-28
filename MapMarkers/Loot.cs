using System;
using System.Collections.Generic;
using System.Linq;

namespace MapMarkers;

/// <summary>Brings together what the level files say and what's really left in your game.</summary>
internal static class Loot
{
    public static void Forget() => LootState.Clear();

    /// <summary>The pins of a region as it is now. Without having been there, everything counts as still there.</summary>
    public static List<Pin> Pins(string region, Atlas atlas)
    {
        SceneLoot? now = LootState.Get(region);
        List<Marker> here = atlas.Markers.Where(m => m.Region == region).ToList();
        Dictionary<string, string> quests = new(StringComparer.OrdinalIgnoreCase);
        foreach (Marker m in here.Where(m => m.Gear != "" && m.Quest != ""))
            quests[m.Gear] = m.Quest;

        List<Marker> left = new();
        Dictionary<Marker, ContainerLeft> open = new();
        foreach (Marker m in now == null ? here : Unpicked(here, now))
        {
            QuestState quest = QuestState.NotStarted;
            if (m.Story && m.Quest != "")
                LootState.TryGetQuest(m.Quest, out quest);
            if (m.Story && m.When == "during" && quest == QuestState.Done)
                continue; // only there while that quest lasted
            Marker at = m.Story && quest == QuestState.Done ? m with { Story = false, Group = Plain(m) } : m;
            if (now == null)
            {
                left.Add(at);
                continue;
            }
            if (m.Kind is "gear" or "key" or "note")
            {
                bool there = now.Items.Any(i => i.Container == "" && Near(i.X, i.Z, m, 3f) && string.Equals(i.Gear, m.Gear, StringComparison.OrdinalIgnoreCase));
                if (!there && m.Story && quest == QuestState.NotStarted && !(m.Gear != "" && LootState.Carried(m.Gear, false)))
                    left.Add(at); // the story hasn't put it there yet; once its quest runs, you've taken it
                continue; // what's there gets its pin from the real thing
            }
            if (m.Kind is "container" or "corpse" or "safe" or "cache" or "locked")
            {
                ContainerLeft? box = now.Containers.Where(c => Near(c.X, c.Z, m, 3f)).OrderBy(c => Math.Abs(c.X - m.X) + Math.Abs(c.Z - m.Z)).FirstOrDefault();
                if (box != null)
                {
                    if (box.Searched && !now.Items.Any(i => i.Container == box.Guid && !i.Mine))
                        continue; // empty, or only your own things
                    if (!box.Locked && at.Note.StartsWith("Locked", StringComparison.Ordinal))
                        at = at with { Note = "" }; // it has been opened
                    open[at] = box;
                }
            }
            left.Add(at);
        }

        List<Pin> pins = AtlasRules.Pins(region, left, atlas.Doors);
        foreach (Pin pin in pins)
        {
            string needs = pin.Scenes.Count == 0 && pin.Group is "Containers" or "Story-locked" ? AtlasRules.Needs(pin.Note) : "";
            if (needs == "")
                continue;
            pin.Bolt = BoltOf(needs, pin.Story ? pin.Quest : "", atlas);
        }
        if (now == null)
        {
            ShowBolts(pins);
            return pins;
        }

        foreach ((Marker m, ContainerLeft box) in open)
        {
            Pin? pin = pins.FirstOrDefault(p => p.Icon == m.Icon && p.Name == m.Name && AtlasRules.Away(p, m.X, m.Z) < 13f);
            if (pin == null)
                continue;
            if (box.Searched)
            {
                pin.Things.AddRange(now.Items.Where(i => i.Container == box.Guid && !i.Mine).Select(i => (i.Gear, i.Units)));
            }
            else if (box.Locked)
            {
                pin.Bolt ??= BoltOf(box.Needs, "", atlas);
                pin.Shut.AddRange(now.Items.Where(i => i.Container == box.Guid && !i.Mine).Select(i => (i.Gear, i.Units)));
            }
            else if (pin.Note == "")
                pin.Note = "Not searched yet";
        }
        pins.AddRange(AtlasRules.Loose(now.Items.Where(i => i.Container == "" && !i.Mine).Select(i => (i.Gear, i.Units, i.X, i.Y, i.Z)), atlas.Ranks,
            gear => quests.TryGetValue(gear, out string? q) ? q : ""));
        ShowBolts(pins);
        pins.AddRange(Yours(now, atlas));
        return pins;
    }

    /// <summary>A locked box shows what opens it instead of what it is. What's switched off is left out here, for every kind of pin.</summary>
    private static void ShowBolts(List<Pin> pins)
    {
        if (!AtlasRules.ShowLater)
            pins.RemoveAll(p => p.Story && !(p.Quest != "" && LootState.TryGetQuest(p.Quest, out QuestState s) && s == QuestState.Active)); // a quest you're on is no secret
        if (!AtlasRules.ShowLocked)
        {
            // a locked box looks like any other
            foreach (Pin pin in pins.Where(p => p.Scenes.Count == 0))
                pin.Bolt = null;
            return;
        }
        foreach (Pin pin in pins.Where(p => p.Scenes.Count == 0 && p.Bolt != null && p.Bolt.Kind != AtlasRules.Unknown))
            pin.Icon = pin.Bolt!.Kind;
    }

    /// <summary>Your own things outside, on the ground and in boxes. What lies within a few steps shares one pin.</summary>
    private static List<Pin> Yours(SceneLoot now, Atlas atlas)
    {
        List<Pin> pins = new();
        foreach (ItemLeft item in now.Items.Where(i => i.Mine && atlas.Ranks.ContainsKey(i.Gear)))
        {
            Pin? near = pins.FirstOrDefault(p => AtlasRules.Away(p, item.X, item.Z) < 8f);
            if (near == null)
                pins.Add(near = new Pin { Own = true, Group = "Yours", Icon = "backpack", Name = "Left outside", X = item.X, Y = item.Y, Z = item.Z });
            near.Things.Add((item.Gear, Math.Max(1, item.Units)));
        }
        return pins;
    }

    /// <summary>
    /// How something opens. A key counts when it's in your backpack. What the story opens later, codes and tools you
    /// can't show with a key or a prybar stay "?".
    /// </summary>
    public static Bolt BoltOf(string needs, string quest, Atlas atlas)
    {
        if (needs == "Prybar")
        {
            bool have = LootState.Carried("GEAR_Prybar", true);
            return new Bolt("prybar", have, have ? "Your prybar opens it" : "Needs a prybar");
        }
        List<string> keys = atlas.Ranks.Where(r => r.Value.Special == "key" && r.Value.Name == needs && !needs.EndsWith("Code", StringComparison.Ordinal)).Select(r => r.Key).ToList();
        if (keys.Count > 0 && keys.Any(k => LootState.Carried(k, false)))
            return new Bolt("key", true, "You have the key");
        bool later = quest != "" && !(LootState.TryGetQuest(quest, out QuestState state) && state != QuestState.NotStarted);
        if (later)
            return new Bolt(AtlasRules.Unknown, false, "Not there yet");
        if (keys.Count > 0)
            return new Bolt("key", false, "Needs a key");
        return needs switch
        {
            "Safe" => new Bolt(AtlasRules.Unknown, false, "Locked safe"),
            "Hacksaw" => new Bolt(AtlasRules.Unknown, false, "Needs a hacksaw"),
            "Bolt Cutters" => new Bolt(AtlasRules.Unknown, false, "Needs bolt cutters"),
            _ => needs.EndsWith("Code", StringComparison.Ordinal) ? new Bolt(AtlasRules.Unknown, false, "Needs a code") : Bolt.Unknown,
        };
    }

    /// <summary>
    /// What a locked box inside a place needs. Certain when you've stood near it since the game started; otherwise the
    /// level files decide, by what's in it or because only one thing opens boxes there. Never a guess: "" when unclear.
    /// </summary>
    private static (string needs, string quest) NeedsOf(ContainerLeft box, SceneLoot now, List<Placed>? placed)
    {
        HashSet<string> inside = now.Items.Where(i => i.Container == box.Guid && !i.Mine).Select(i => i.Gear).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Placed> shut = (placed ?? new List<Placed>()).Where(p => p.Needs != "").ToList();
        if (box.Needs != "")
            return (box.Needs, shut.FirstOrDefault(p => p.Needs == box.Needs && p.Quest != "")?.Quest ?? "");
        var fits = shut.GroupBy(p => (p.Needs, p.Quest)).Select(g => (g.Key.Needs, g.Key.Quest, n: g.Count(p => p.Kind != "container" && inside.Contains(p.Gear)))).OrderByDescending(g => g.n).ToList();
        if (fits.Count == 1 || fits.Count > 1 && fits[0].n > fits[1].n)
            return (fits[0].Needs, fits[0].Quest);
        return ("", "");
    }

    private static string Plain(Marker m) => m.Kind switch
    {
        "gear" => "Loose items",
        "key" or "note" => "Keys and notes",
        "container" or "corpse" or "safe" or "cache" or "locked" => "Containers",
        "wolf" or "timberwolf" or "deer" or "rabbit" or "bear" or "moose" or "carcass" => "Animals",
        "cave" or "rope" => "Caves and ropes",
        "campfire" or "bed" or "fire" or "workbench" or "forge" or "fishing" => "Camps and benches",
        "vehicle" => "Vehicles",
        _ => "Places",
    };

    private static bool Near(float x, float z, Marker m, float within) => Math.Abs(x - m.X) <= within && Math.Abs(z - m.Z) <= within;

    /// <summary>Takes what you've picked off the plants and wood: each picked one counts for the nearest group.</summary>
    private static IEnumerable<Marker> Unpicked(List<Marker> here, SceneLoot now)
    {
        List<Marker> growing = here.Where(m => m.Group is "Plants" or "Wood and coal" && m.Kind != "coal").ToList();
        Dictionary<Marker, int> picked = new();
        foreach ((float x, float _, float z) in now.Harvested)
        {
            Marker? from = growing.Where(m => Near(x, z, m, 14f)).OrderBy(m => Math.Abs(m.X - x) + Math.Abs(m.Z - z)).FirstOrDefault();
            if (from != null)
                picked[from] = picked.GetValueOrDefault(from) + 1;
        }
        foreach (Marker m in here)
        {
            int left = m.Count - picked.GetValueOrDefault(m);
            if (left > 0)
                yield return left == m.Count ? m : m with { Count = left };
        }
    }

    /// <summary>What's inside a building or cave. Null while it's still being read.</summary>
    public static Haul? Inside(Pin pin, string region, Atlas atlas)
    {
        Haul haul = new() { Whole = pin.Scenes.Count > 0 };
        if (!LootState.Ready(region) || pin.Scenes.Any(s => !LootState.Ready(s.scene)))
            return null;
        foreach ((string scene, float x, float z) in pin.Scenes)
        {
            atlas.Interiors.TryGetValue(scene, out List<Placed>? placed);
            SceneLoot? now = LootState.Behind(region, x, z, scene);
            Bolt? shut = now == null && IsShut(pin, region, x, z) ? BoltOf(AtlasRules.Needs(pin.Note), pin.Story ? pin.Quest : "", atlas) : null;
            if (now == null)
            {
                haul.Whole = false;
                if (placed != null)
                    AtlasRules.AddEstimate(haul, placed, atlas.Ranks, quest => LootState.TryGetQuest(quest, out QuestState s) && s != QuestState.NotStarted, (needs, quest) => BoltOf(needs, quest, atlas), shut);
                continue;
            }
            haul.Visited = true;
            haul.Lost += now.Lost;
            Dictionary<string, (Bolt bolt, string quest)> locked = new();
            foreach (ContainerLeft box in now.Containers.Where(c => c.Locked && !c.Searched))
            {
                (string needs, string quest) = NeedsOf(box, now, placed);
                locked[box.Guid] = (BoltOf(needs, quest, atlas), quest);
            }
            foreach (ItemLeft item in now.Items)
            {
                atlas.Ranks.TryGetValue(item.Gear, out Rank? rank);
                if (item.Mine)
                {
                    haul.Yours += Math.Max(1, item.Units);
                    haul.Own ??= new Haul { Visited = true };
                    haul.Own.Add(rank, item.Gear, Math.Max(1, item.Units));
                    continue;
                }
                if (item.Container != "" && locked.TryGetValue(item.Container, out (Bolt bolt, string quest) box))
                    haul.Add(rank, item.Gear, Math.Max(1, item.Units), box.quest, true, box.bolt);
                else
                    haul.Add(rank, item.Gear, Math.Max(1, item.Units), placed?.FirstOrDefault(p => p.Quest != "" && p.Gear == item.Gear)?.Quest ?? "");
            }
            haul.Unsearched += now.Containers.Count(c => !c.Searched);
            foreach (Placed p in placed ?? new List<Placed>())
            {
                // quest things that the story still has to put there
                if (p.Kind == "item" && p.Quest != "" && atlas.Ranks.TryGetValue(p.Gear, out Rank? rank) && rank.Tier == 0
                    && !p.Locked && !now.Items.Any(i => i.Gear == p.Gear) && !(LootState.TryGetQuest(p.Quest, out QuestState s) && s != QuestState.NotStarted))
                    haul.Add(rank, p.Gear, 1f, p.Quest, false);
            }
        }
        return haul;
    }

    /// <summary>Whether the way in is still locked: by the door itself where you've been, by the level files elsewhere.</summary>
    private static bool IsShut(Pin pin, string region, float x, float z)
    {
        DoorLeft? door = LootState.Get(region)?.Doors.Where(d => Math.Abs(d.X - x) < 8f && Math.Abs(d.Z - z) < 8f)
            .OrderBy(d => Math.Abs(d.X - x) + Math.Abs(d.Z - z)).FirstOrDefault();
        return door != null ? door.Locked && !door.Used : pin.Note.StartsWith("Locked", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> Living = new() { "wolf", "timberwolf", "deer", "rabbit", "bear", "moose", "carcass", "lichen", "cattail", "mushroom", "rosehip", "burdock", "birch", "maple", "limb" };

    public static float Strength(Pin pin, Look look)
    {
        if (!pin.Story)
            return pin.Group == "Possible limbs" ? look.Strength * 0.6f : look.Strength;
        float story = pin.Quest != "" && LootState.TryGetQuest(pin.Quest, out QuestState s) && s == QuestState.Active ? (look.Story + look.Strength) / 2f : look.Story;
        return Living.Contains(pin.Icon) ? story * 0.6f : story; // there are many of these, and less depends on them
    }
}
