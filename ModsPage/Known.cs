using System;
using System.Collections.Generic;
using UnityEngine;

namespace ModsPage;

/// <summary>What the page knows about one setting beyond what the settings file says. Everything may be left out.</summary>
internal sealed class Hint
{
    public static readonly Hint None = new();

    public string? Label, Tip, Unit;
    public float? Min, Max, Step;
    public When? When;
    public bool Hide;
    public bool? CanBeEmpty, Key;

    /// <summary>Another mod this setting does nothing without.</summary>
    public string? Needs;
    public string[]? Choices;
}

/// <summary>
/// The settings of the mods as they were when this was written: plain names, limits, and whether the mod acts on a
/// change at once. A setting that isn't here is still shown, with a name made from the one in the file.
/// </summary>
internal static class Known
{
    /// <summary>Sections of the settings file by the mod they belong to, where the two names differ.</summary>
    private static readonly Dictionary<string, string> ModOf = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ItemOutlinesStory"] = "Scavenging",
        ["MapMarkers2"] = "Map Markers",
        ["SnareMap"] = "Map Markers",
    };

    /// <summary>Sections that come after the mod's main one on the page.</summary>
    public static readonly string[] Second = { "SnareMap" };

    /// <summary>The order on the page: what you use all the time first, helpers last.</summary>
    public static readonly string[] Order =
    {
        "Scavenging", "Map Markers", "Home Storage", "Story Tweaks", "Faster Actions", "Sleep Preview", "Journeys", "Save Snapshots", "Cheats", "Reports",
    };

    /// <summary>
    /// What each mod does, for someone who has just installed it: two or three plain sentences, at most about 260
    /// characters, and nothing that gives the story away.
    /// </summary>
    private static readonly Dictionary<string, string> Abouts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Scavenging"] = "Draws a soft outline around things you can take, coloured by how rare they are. The more you loot, the further away you notice them. It also colours item names by rarity, adds ways to sort the backpack, and a skills page on the status screen.",
        ["MapMarkers"] = "Redraws the region maps and marks places, loot, plants and animals on them. Point at a place to see what is left to take there. A middle click sets a marker and draws the road to it.",
        ["HomeStorage"] = "Indoors, where you keep your things, all containers of the building open as one storage, and the stove, the workbench and crafting use what is in it. It also adds Quick Stack, gear presets, longer fires and racks for drying hides, meat and fish.",
        ["StoryTweaks"] = "Small comforts: no cabin fever, a clock, how fast each need changes on the status page, calories and water on the backpack screen, a slightly warmer torch, and auto walk that goes on behind the map and follows the road to your marker.",
        ["FasterActions"] = "Long actions such as crafting, harvesting, repairing and sleeping go by several times faster for you. The game's clock runs along with them, so they cost the same hours, food and warmth as before.",
        ["SleepPreview"] = "The sleep menu shows how much rest the chosen hours give, when you get up, and about how warm, fed and thirsty you will be by then.",
        ["Journeys"] = "Travel on the map instead of walking every metre: set a marker, press the travel key and you go along the road in fast motion. It costs food, water and energy, wolves can ambush you, and small events ask for a choice.",
        ["SaveSnapshots"] = "Copies all your saves into a dated folder each time the game starts, and keeps the newest copies. It only reads the saves. Going back to a copy is done by hand, and a note in the folder says how.",
        ["Cheats"] = "A menu of cheats that are all off when the game starts: no weight limit, endless stamina, fast walking, fast travel from the map, and a window that gives you any ordinary item. Switching one off puts the game's own numbers back.",
        ["Reports"] = "A helper for finding bugs. One key saves a picture of the screen together with where you are and what the game and every mod were doing at that moment.",
    };

    public static string AboutFor(string mod) => Abouts.TryGetValue((mod ?? "").Replace(" ", ""), out string? about) ? about : "";

    /// <summary>Not mods with settings of their own: this page, and the helper that moves new files in at the start.</summary>
    public static readonly string[] NotListed = { "Mods Page", "Quick Start" };

    /// <summary>Keys a mod uses without a setting for them. Faster Actions has settings for these since 1.1.0; the list counts only for older ones.</summary>
    public static readonly (KeyCode Key, string Mod, string What)[] Fixed =
    {
        (KeyCode.PageUp, "Faster Actions", "Ctrl + Page Up makes actions faster"),
        (KeyCode.PageDown, "Faster Actions", "Ctrl + Page Down makes actions slower"),
    };

    private static readonly Dictionary<string, Hint> Hints = new(StringComparer.OrdinalIgnoreCase)
    {
        // Scavenging
        ["ItemOutlinesStory/Enabled"] = new() { Label = "Loot outlines", Tip = "Outlines around things you can take, coloured by their rarity", When = When.AtOnce },
        ["ItemOutlinesStory/Brightness"] = new() { Label = "Outline brightness", Tip = "How bright the outlines are", Min = 0.25f, Max = 2f, Step = 0.05f, Unit = "share", When = When.AtOnce },
        ["ItemOutlinesStory/RangeScale"] = new() { Label = "Outline distance", Tip = "How far away outlines show, compared with the usual distance", Min = 0.5f, Max = 2f, Step = 0.1f, Unit = "share", When = When.AtOnce },
        ["ItemOutlinesStory/OnOffKey"] = new() { Label = "Outlines key", Tip = "Switches the outlines on and off. With Ctrl it shows everything near you for 10 seconds", When = When.AtOnce, CanBeEmpty = true },
        ["ItemOutlinesStory/ItemColors"] = new() { Label = "Rarity colours", Tip = "Colours item names by their rarity", When = When.AtOnce },
        ["ItemOutlinesStory/MoreSorts"] = new() { Label = "More sorting", Tip = "More ways to sort the backpack and storage: rarity, calories, calories per kg, eat first", When = When.NextStart },

        // Map Markers
        ["MapMarkers2/Enabled"] = new() { Label = "Map icons", Tip = "The mod's icons, roads and windows on the map", When = When.AtOnce },
        ["MapMarkers2/RevealMap"] = new() { Label = "Reveal all maps", Tip = "Opens the maps of all regions and clears their unexplored parts. What it opened stays open in that save", When = When.AtOnce },
        ["MapMarkers2/PlacesOnMap"] = new() { Label = "Places on the map", Tip = "Puts ordinary places on the game's map before you find them", When = When.AtOnce },
        ["MapMarkers2/Strength"] = new() { Label = "Icon strength", Tip = "How visible the icons are", Min = 0.1f, Max = 1f, Step = 0.05f, Unit = "share", When = When.AtOnce },
        ["MapMarkers2/StoryStrength"] = new() { Label = "Later icons strength", Tip = "How visible the icons are for what the story opens later", Min = 0.05f, Max = 1f, Step = 0.05f, Unit = "share", When = When.AtOnce },
        ["MapMarkers2/Size"] = new() { Label = "Icon size", Tip = "Size of the icons", Min = 0.5f, Max = 2f, Step = 0.1f, Unit = "share", When = When.AtOnce },
        ["MapMarkers2/HiddenGroups"] = new() { Hide = true }, // switched on the map itself
        ["MapMarkers2/LeftOut"] = new() { Hide = true },
        ["SnareMap/Enabled"] = new() { Label = "Snare marks", Tip = "Marks on the map where your snares are", When = When.AtOnce },
        ["SnareMap/Strength"] = new() { Label = "Snare mark strength", Tip = "How visible the snare marks are", Min = 0.1f, Max = 1f, Step = 0.05f, Unit = "share", When = When.AtOnce },
        ["SnareMap/Size"] = new() { Label = "Snare mark size", Tip = "Size of the snare marks, compared with the game's own small icons", Min = 0.3f, Max = 3f, Step = 0.05f, Unit = "share", When = When.AtOnce },

        // Home Storage
        ["HomeStorage/ShareStorage"] = new() { Label = "Shared storage", Tip = "Indoors, where you keep your things, any container you've searched opens what's in all of them", When = When.AtOnce },
        ["HomeStorage/UseStorage"] = new() { Label = "Use storage at home", Tip = "At home, what's in your storage counts at the stove, the workbench and in crafting", When = When.AtOnce },
        ["HomeStorage/JoinMatches"] = new() { Label = "Matches on one pile", Tip = "All matches of one kind lie on one pile, with the average condition", When = When.AtOnce },
        ["HomeStorage/Preset"] = new() { Hide = true }, // written by the Save Preset button
        ["HomeStorage/PresetChoice"] = new() { Label = "Gear preset", Tip = "Which set of gear the Use Preset button at your storage takes out", Choices = new[] { "Your own", "Gather", "Hunt", "Fish" }, When = When.AtOnce },
        ["HomeStorage/LongerFires"] = new() { Label = "Longer fires at home", Tip = "How much longer fuel burns at home. 0% switches it off", Min = 0f, Max = 100f, Step = 5f, Unit = "%", When = When.AtOnce },
        ["HomeStorage/GiveKey"] = new() { Label = "Autofill key", Tip = "At a box that collects supplies for someone: picks what to give", When = When.AtOnce, CanBeEmpty = true },
        ["HomeStorage/StackKey"] = new() { Label = "Quick Stack key", Tip = "At a container of your storage: stores everything from your backpack that the storage already holds", When = When.AtOnce, CanBeEmpty = true },

        // Story Tweaks
        ["StoryTweaks/NoCabinFever"] = new() { Label = "No cabin fever", Tip = "Staying indoors never gives you cabin fever", When = When.AtOnce },
        ["StoryTweaks/Clock"] = new() { Label = "Clock", Tip = "A small clock with the time in the game", When = When.AtOnce },
        ["StoryTweaks/ClockSize"] = new() { Label = "Clock size", Tip = "Size of the clock's letters", Min = 10f, Max = 24f, Step = 1f, When = When.AtOnce },
        ["StoryTweaks/CenterDot"] = new() { Label = "Center dot", Tip = "The dot in the middle of the screen: never, near things you can use, or always", Choices = new[] { "Off", "Near things", "Always" }, When = When.AtOnce },
        ["StoryTweaks/TorchWarmth"] = new() { Label = "Torch warmth", Tip = "What a lit torch in your hand adds to the warmth you feel", Min = 0f, Max = 5f, Step = 0.5f, Unit = "warmth", When = When.AtOnce },
        ["StoryTweaks/AutoWalkFollowsRoad"] = new() { Label = "Auto walk follows the road", Tip = "Auto walk follows the road to your marker on the map, when you stand on it", When = When.AtOnce, Needs = "Map Markers" },
        ["StoryTweaks/AutoWalkBehindScreens"] = new() { Label = "Auto walk behind screens", Tip = "Auto walk goes on while the map or the backpack is open", When = When.AtOnce },

        // Faster Actions
        ["FasterActions/Speed"] = new() { Label = "Action speed", Tip = "How many times faster waiting for an action goes. Ctrl + Page Up and Page Down change it too", Min = 1f, Max = 5f, Step = 0.5f, Unit = "x", When = When.AtOnce },

        // Journeys
        ["Journeys/Enabled"] = new() { Label = "Journeys", Tip = "Travel along the road to your marker from the map", When = When.AtOnce, Needs = "Map Markers" },
        ["Journeys/TravelKey"] = new() { Label = "Travel key", Tip = "Starts a journey on the open map, once your marker has a road", When = When.NextStart, Key = true, CanBeEmpty = false, Needs = "Map Markers" },
        ["Journeys/TripSpeed"] = new() { Label = "Trip speed on screen", Tip = "How fast a trip goes on the map; 2x is twice as fast to watch. The hours in the game stay the same", Min = 0.25f, Max = 4f, Step = 0.25f, Unit = "x", When = When.NextStart },
        ["Journeys/Cost"] = new() { Label = "Trip cost", Tip = "What a trip takes of your food, water and energy; 1x is the same as on foot. Warmth goes up half as much", Min = 1f, Max = 5f, Step = 0.25f, Unit = "x", When = When.NextStart },
        ["Journeys/Danger"] = new() { Label = "Wolf danger", Tip = "How often wolves find you on a trip; 2x is twice as often", Min = 0.25f, Max = 4f, Step = 0.25f, Unit = "x" },
        ["Journeys/WalkingSpeed"] = new() { Hide = true }, // measured by the mod

        // Save Snapshots: it does its work when the game starts
        ["SaveSnapshots/On"] = new() { Label = "Copy saves at game start", Tip = "Copies your saves to a dated folder each time the game starts. It only reads them", When = When.NextStart },
        ["SaveSnapshots/Keep"] = new() { Label = "Newest copies kept", Tip = "This many of the newest copies always stay", Min = 3f, Max = 50f, Step = 1f, When = When.NextStart },
        ["SaveSnapshots/Days"] = new() { Label = "Days kept", Tip = "The first copy of each of the last days you played stays too", Min = 0f, Max = 60f, Step = 1f, When = When.NextStart },
        ["SaveSnapshots/Folder"] = new() { Hide = true },

        // Cheats
        ["Cheats/MenuKey"] = new() { Label = "Menu key", Tip = "Opens the cheats menu", When = When.NextStart, Key = true, CanBeEmpty = false },
        ["Cheats/Speed"] = new() { Label = "Fast walking speed", Tip = "How many times faster you walk with Fast walking on", Min = 2f, Max = 6f, Step = 1f, Unit = "x", When = When.NextStart },
        ["Cheats/BiggerLocker"] = new() { Label = "Bigger locker", Tip = "One storage locker of the story holds more than its usual 30 kg. Nothing is lost when this is off", When = When.AtOnce },
        ["Cheats/LockerKg"] = new() { Label = "Bigger locker size", Tip = "How much the bigger locker holds", Min = 50f, Max = 1000f, Step = 50f, Unit = "kg", When = When.AtOnce },

        // Reports
        ["Reports/Key"] = new() { Label = "Report key", Tip = "Saves a report: a picture of the screen, where you are and what the mods were doing", When = When.NextStart, Key = true, CanBeEmpty = false },
        ["Reports/Folder"] = new() { Hide = true },
    };

    public static Hint? HintFor(string section, string name) => Hints.TryGetValue(section + "/" + name, out Hint? hint) ? hint : null;

    public static string? ModFor(string section) => ModOf.TryGetValue(section, out string? mod) ? mod : null;
}
