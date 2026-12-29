using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ModsPage;

/// <summary>The keys of one mod, for the list of hotkeys.</summary>
public sealed class KeyGroup
{
    internal KeyGroup(string title, IReadOnlyList<KeyLine> lines)
    {
        Title = title;
        Lines = lines;
    }

    public string Title { get; }

    /// <summary>Never empty: a mod without keys isn't listed.</summary>
    public IReadOnlyList<KeyLine> Lines { get; }
}

/// <summary>One hotkey: what to press, and what it opens or does.</summary>
public sealed class KeyLine
{
    internal KeyLine(IReadOnlyList<string> keys, string where, string text)
    {
        Keys = keys;
        Where = where;
        Text = text;
    }

    /// <summary>One name, or two that are pressed together: "Ctrl", "End".</summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>Where the key works, such as "On the map". Empty when it works anywhere.</summary>
    public string Where { get; }

    /// <summary>What it opens or does, a few words without a full stop.</summary>
    public string Text { get; }
}

/// <summary>A key as the list knows it. Setting: the row that holds the key. Fixed: a key or click that can't be changed.</summary>
internal sealed record Hotkey(string Mod, string Text)
{
    public string Setting { get; init; } = "";
    public string Fixed { get; init; } = "";

    /// <summary>A key of the game's own: the name of its action, and the key it has from the start.</summary>
    public string Action { get; init; } = "";
    public KeyCode Usual { get; init; }

    public string With { get; init; } = "";
    public string Where { get; init; } = "";

    /// <summary>Switches that must be on, or the key does nothing.</summary>
    public string[] While { get; init; } = Array.Empty<string>();

    /// <summary>Another mod without which the key does nothing.</summary>
    public string Needs { get; init; } = "";
}

/// <summary>
/// Every hotkey of the mods that are installed, with the keys as they are set right now. A key that is switched off, or
/// whose feature is, isn't listed. The keys of mods the page doesn't know are listed with their own words.
/// </summary>
internal static class Hotkeys
{
    private const string OnMap = "On the map";

    private static readonly Hotkey[] Table =
    {
        new("Scavenging", "Switches the loot outlines on or off") { Setting = "ItemOutlinesStory/OnOffKey" },
        new("Scavenging", "Outlines everything near you for 10 seconds") { Setting = "ItemOutlinesStory/OnOffKey", With = "Ctrl" },
        new("Map Markers", "Sets your marker and shows the road to it") { Fixed = "Middle click", Where = OnMap, While = new[] { "MapMarkers2/Enabled", "MapMarkers2/Roads" } },
        new("Map Markers", "Switches between loot and your own things") { Fixed = "Shift", Where = OnMap, While = new[] { "MapMarkers2/Enabled" } },
        new("Home Storage", "Stores what you carry of kinds it already holds") { Setting = "HomeStorage/StackKey", Where = "At your storage", While = new[] { "HomeStorage/QuickStack" } },
        new("Home Storage", "Puts in what is asked for") { Setting = "HomeStorage/GiveKey", Where = "At a box that asks for supplies", While = new[] { "HomeStorage/Autofill" } },
        new("Story Tweaks", "Starts or stops walking by itself") { Action = "AutoWalk", Usual = KeyCode.Z, While = new[] { "StoryTweaks/AutoWalkKey" } },
        new("Faster Actions", "Makes long actions go faster") { Setting = "FasterActions/FasterKey", With = "Ctrl", While = new[] { "FasterActions/Enabled" } },
        new("Faster Actions", "Makes long actions go slower") { Setting = "FasterActions/SlowerKey", With = "Ctrl", While = new[] { "FasterActions/Enabled" } },
        new("Journeys", "Travels to your marker") { Setting = "Journeys/TravelKey", Where = OnMap, While = new[] { "Journeys/Enabled", "MapMarkers2/Enabled", "MapMarkers2/Roads" }, Needs = "Map Markers" },
        new("Journeys", "Ends the trip where you are") { Fixed = "Right click", Where = "On a trip", While = new[] { "Journeys/Enabled", "MapMarkers2/Enabled", "MapMarkers2/Roads" }, Needs = "Map Markers" },
        new("Cheats", "Opens the cheats menu") { Setting = "Cheats/MenuKey" },
        new("Reports", "Saves a picture and notes for a bug report") { Setting = "Reports/Key" },
    };

    public static IReadOnlyList<KeyGroup> From(IReadOnlyList<Group> groups, IReadOnlyCollection<string> mods, IWorld world)
    {
        Dictionary<string, Row> rows = new(StringComparer.OrdinalIgnoreCase);
        foreach (Row row in groups.SelectMany(g => g.Rows))
            rows[row.Id] = row;
        bool Runs(string mod) => mods.Any(m => Words.SameName(m, mod));

        List<(string Mod, KeyLine Line)> found = new();
        HashSet<string> told = new(StringComparer.OrdinalIgnoreCase);
        foreach (Hotkey hotkey in Table)
        {
            if (hotkey.Setting != "")
                told.Add(hotkey.Setting);
            if (!Runs(hotkey.Mod) || (hotkey.Needs != "" && !Runs(hotkey.Needs)))
                continue;
            // a switch that an older version of the mod doesn't have counts as on
            if (hotkey.While.Any(w => rows.TryGetValue(w, out Row? wanted) && wanted.Kind == RowKind.Switch && !wanted.On))
                continue;
            string key = hotkey.Fixed;
            if (hotkey.Setting != "")
                key = rows.TryGetValue(hotkey.Setting, out Row? row) && row.KeyNow() != KeyCode.None ? Words.Key(row.KeyNow()) : "";
            else if (hotkey.Action != "")
                key = GameKey(hotkey, world);
            if (key != "")
                found.Add((hotkey.Mod, new KeyLine(hotkey.With == "" ? new[] { key } : new[] { hotkey.With, key }, hotkey.Where, hotkey.Text)));
        }
        foreach (Row row in groups.SelectMany(g => g.Rows))
        {
            if (row.Kind == RowKind.Key && !told.Contains(row.Id) && row.KeyNow() != KeyCode.None)
                found.Add((row.Mod, new KeyLine(new[] { Words.Key(row.KeyNow()) }, "", Words.Short(row.Tip != "" ? row.Tip : row.Label, 90))));
        }

        // the same order as on the page
        List<string> order = groups.Select(g => g.Title).ToList();
        int Place(string mod) => order.FindIndex(t => Words.SameName(t, mod)) is >= 0 and var at ? at : int.MaxValue;
        return found.GroupBy(f => f.Mod, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => Place(g.Key))
            .Select(g => new KeyGroup(g.Key, g.Select(f => f.Line).ToList()))
            .ToList();
    }

    /// <summary>The key the game has for an action. Without one, the usual key if nothing else has it: the mod gives it back.</summary>
    private static string GameKey(Hotkey hotkey, IWorld world)
    {
        string now = world.KeyFor(hotkey.Action);
        return now != "" ? now : world.GameUses(hotkey.Usual).Count == 0 ? Words.Key(hotkey.Usual) : "";
    }
}
