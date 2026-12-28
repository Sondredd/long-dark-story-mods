using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

[assembly: AssemblyTitle("Map Markers")]
[assembly: AssemblyVersion("2.14.4")]
[assembly: AssemblyFileVersion("2.14.4")]
[assembly: MelonInfo(typeof(MapMarkers.MapMarkersMod), "Map Markers", "2.14.4", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace MapMarkers;

/// <summary>
/// A detailed map: everything in the region with its own chalk icon, and a card that shows what's left inside each
/// house, by category and tier. What the story opens is faint and names its quest.
/// Your snares and the ordinary places are on it too. The pins exist only while the map is open; the cleared fog is the game's own and stays in your save.
/// </summary>
public sealed class MapMarkersMod : MelonMod
{
    private MelonPreferences_Entry<bool> enabled = null!, revealMap = null!, placesOnMap = null!;
    private MelonPreferences_Entry<float> strength = null!, storyStrength = null!, size = null!;
    private MelonPreferences_Entry<string> hidden = null!, leftOut = null!;

    private Atlas atlas = null!;
    private readonly Layer layer = new();
    private Backdrop backdrop = null!;
    private Journal journal = null!;
    private SnareMap.SnarePart snares = null!;
    private Places places = null!;
    private bool journalFailed, journalOn = true;
    private int prepared;
    private float nextPrepare;
    private bool failed, revealFailed, opened;
    private float readyAt;

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("MapMarkers2", "Map Markers");
        enabled = category.CreateEntry("Enabled", true);
        // these two change what the game itself saves, so they're off until you switch them on (a settings file that has them keeps its choice)
        revealMap = category.CreateEntry("RevealMap", false, description: "Open the maps of all regions and clear their unexplored parts");
        placesOnMap = category.CreateEntry("PlacesOnMap", false, description: "Put ordinary places on the game's map before you find them");
        strength = category.CreateEntry("Strength", 0.78f, description: "How visible the icons are, 0.1 to 1");
        storyStrength = category.CreateEntry("StoryStrength", 0.6f, description: "The same for what the story opens later");
        if (Math.Abs(storyStrength.Value - 0.22f) < 0.001f)
            storyStrength.Value = 0.6f; // what it was before 2.10, too faint to see
        size = category.CreateEntry("Size", 1f, description: "Size of the icons, 0.5 to 2");
        hidden = category.CreateEntry("HiddenGroups", "Possible limbs", description: "Groups switched off on the map, separated by commas");
        Switches.Create(category);
        Switches.Roads.OnEntryValueChanged.Subscribe((_, on) =>
        {
            if (!on)
                layer.DropRoad(); // at once, since other mods walk along it
        });

        leftOut = category.CreateEntry("LeftOut", "", description: "Parts of the map that stopped the game once and are left out since; empty it to try them again");
        string bad = Steps.Begin(leftOut.Value);
        if (bad != "")
        {
            leftOut.Value = Steps.LeftOut;
            LoggerInstance.Warning($"The game stopped last time while making this part of the map: {bad}. It's left out from now on.");
        }

        atlas = Atlas.Load();
        GameItems.Log = LoggerInstance;
        LootState.Names = atlas.Ranks;
        backdrop = new Backdrop(atlas);
        journal = new Journal(atlas, Atlas.Text("journal.tsv"), LoggerInstance);
        backdrop.Set(Switches.Painted.Value && !hidden.Value.Contains(Layer.Painted));
        LoggerInstance.Msg($"{atlas.Markers.Count} markers, {atlas.Doors.Count} ways in, {atlas.Interiors.Count} insides, {atlas.Ranks.Count} items with a tier, {journal.Count} journal links.");
        snares = new SnareMap.SnarePart(LoggerInstance);
        places = new Places(LoggerInstance);

        shown = layer;
        try
        {
            HarmonyInstance.Patch(AccessTools.Method(typeof(Panel_Map), nameof(Panel_Map.ForceUpdateRegion)),
                new HarmonyMethod(AccessTools.Method(typeof(MapMarkersMod), nameof(BeforeReload))),
                new HarmonyMethod(AccessTools.Method(typeof(MapMarkersMod), nameof(AfterReload))));
        }
        catch (Exception ex)
        {
            LoggerInstance.Error($"The game's own icons can come back on top of ours: {ex}");
        }
    }

    private static Layer? shown;
    internal static Road? RoadNow => shown?.RoadOrNull;
    private static void BeforeReload() => shown?.BeforeReload();
    private static void AfterReload(Panel_Map __instance) => shown?.AfterReload(__instance);

    /// <summary>Snares are part of this mod now. The old mod for them would draw each one twice, so it stands down.</summary>
    public override void OnLateInitializeMelon()
    {
        foreach (MelonMod other in RegisteredMelons.ToList())
        {
            if (other.Info.Name == "Snare Map")
                other.Unregister("Map Markers shows your snares now. SnareMap.dll can be deleted.");
        }
    }

    public override void OnUpdate()
    {
        if (enabled.Value && !failed)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                failed = true;
                LoggerInstance.Error($"The map stopped until the next launch after an unexpected problem: {ex}");
                try { layer.Clear(); } catch { /* already gone */ }
            }
        }
        if (placesOnMap.Value)
            places.Update(IsPlaying());
        snares.Update(); // last, so its marks lie on top
    }

    public override void OnLateUpdate()
    {
        if (enabled.Value && !failed)
        {
            try
            {
                if (InterfaceManager.TryGetPanel(out Panel_Map map) && map != null && map.IsEnabled() && IsPlaying())
                    Show(map); // when the map was opened or changed later in this same frame
                layer.Zoom(); // after the game has placed the map for this frame
            }
            catch (Exception ex)
            {
                failed = true;
                LoggerInstance.Error($"The map stopped until the next launch after an unexpected problem: {ex}");
                try { layer.Clear(); } catch { /* already gone */ }
            }
        }
    }

    private void Tick()
    {
        if (!IsPlaying())
        {
            layer.Clear();
            Loot.Forget();
            prepared = 0;
            opened = false;
            readyAt = Time.unscaledTime + 5f; // give a new place time to finish loading
            return;
        }
        if (!InterfaceManager.TryGetPanel(out Panel_Map map) || map == null)
            return;

        if (revealMap.Value && !revealFailed && !opened && Time.unscaledTime >= readyAt && GameManager.m_ActiveSceneIsRegion && !map.IsEnabled())
        {
            opened = true;
            Reveal(map);
        }

        if (!map.IsEnabled())
        {
            layer.Close();
            layer.KeepLooking();
            Prepare(map);
            if (Switches.Journal.Value)
                LinkJournal(map);
            else if (journalOn)
                try { journal.Clear(); } catch { /* already gone */ }
            journalOn = Switches.Journal.Value;
            if (map.IsEnabled())
                Show(map); // the journal has just opened it
            return;
        }
        Show(map);
        if (layer.Region != "" && layer.Update(map))
        {
            hidden.Value = string.Join(",", layer.Off);
            MelonPreferences.Save();
        }
    }

    /// <summary>Notes and quest steps that lead to the map. On its own, so a problem there leaves the map alone.</summary>
    private void LinkJournal(Panel_Map map)
    {
        if (journalFailed)
            return;
        try
        {
            journal.Tick(map);
        }
        catch (Exception ex)
        {
            journalFailed = true;
            LoggerInstance.Error($"The journal's links are off until the next launch: {ex}");
            try { journal.Clear(); } catch { /* already gone */ }
        }
    }

    /// <summary>
    /// Gets everything ready while the map is closed, one thing at a time, right after your save has loaded. Opening
    /// the map then only has to put it on the screen.
    /// </summary>
    private void Prepare(Panel_Map map)
    {
        if (Time.unscaledTime < nextPrepare)
            return;
        string home = HomeRegion(map);
        switch (prepared)
        {
            case 0:
                if (home == "" || !atlas.Regions.Contains(home))
                {
                    nextPrepare = Time.unscaledTime + 1f;
                    return;
                }
                if (Switches.Painted.Value)
                    Steps.Do("drawing", () => backdrop.Prepare(map, home, home));
                break;
            case 1:
                atlas.Sheet();
                atlas.SolidSheet();
                atlas.PlayerSheet();
                atlas.PinSheet();
                Steps.Do("road", Road.WarmUp);
                Steps.Do("frost", () => Frost.Load(LoggerInstance));
                break;
            case 2:
                LootState.Get(home); // reads what's left everywhere, in the background
                break;
            default:
                // another region, or you looked at another map: have the right one waiting again
                nextPrepare = Time.unscaledTime + 1f;
                backdrop.Hide(false);
                if (Switches.Painted.Value && home != "" && atlas.Regions.Contains(home))
                    Steps.Do("drawing", () => backdrop.Prepare(map, home, home));
                LootState.Get(home);
                return;
        }
        prepared++;
    }

    /// <summary>The region the map will show when you open it.</summary>
    private static string HomeRegion(Panel_Map map)
    {
        try
        {
            var names = map.m_UnlockedRegionNames;
            int index = names != null && names.Count > 0 ? map.GetIndexOfCurrentScene() : -1;
            return index >= 0 && index < names!.Count ? names[index] ?? "" : "";
        }
        catch
        {
            return ""; // the place isn't known yet
        }
    }

    /// <summary>Puts the right region on the screen. Called twice a frame, so a change never shows the old map.</summary>
    private void Show(Panel_Map map)
    {
        string region = ShownRegion(map);
        bool world = map.m_WorldMapObject?.m_RegionMapObject?.activeInHierarchy == true;
        backdrop.Hide(world || !atlas.Regions.Contains(region));
        if (region == "" || world || !atlas.Regions.Contains(region))
        {
            layer.Close();
            return;
        }
        if (layer.Region != region)
        {
            if (Switches.Painted.Value)
                Steps.Do("drawing", () => backdrop.Prepare(map, region, HomeRegion(map)));
            layer.Begin(map, region, atlas, backdrop, new Look(
                Math.Clamp(strength.Value, 0.1f, 1f), Math.Clamp(storyStrength.Value, 0.05f, 1f), Math.Clamp(size.Value, 0.5f, 2f)),
                hidden.Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToHashSet(), LoggerInstance);
        }
        if (journal.Goal is Goal goal)
        {
            journal.Goal = null;
            if (goal.Region == region)
                layer.Show(goal);
        }
    }

    /// <summary>The region whose map is on the screen. (Story mode never fills in the game's own "loaded region" name.)</summary>
    private static string ShownRegion(Panel_Map map)
    {
        var names = map.m_UnlockedRegionNames;
        int index = map.m_RegionSelectedIndex;
        return names != null && index >= 0 && index < names.Count ? names[index] ?? "" : "";
    }

    /// <summary>
    /// Opens every region's map and clears its fog, the way the game's own "unlock all maps" step does. On its own,
    /// so a problem here can't stop the rest.
    /// </summary>
    private void Reveal(Panel_Map map)
    {
        try
        {
            int count = 0;
            foreach (string region in atlas.Regions)
            {
                if (!map.SceneCanBeMapped(region))
                    continue;
                map.UnlockRegionMap(region); // does nothing when it's open already
                if (IsRevealed(map, region))
                    continue;
                map.RevealFogForScene(region);
                count++;
            }
            LoggerInstance.Msg($"Maps opened; {count} newly cleared.");
        }
        catch (Exception ex)
        {
            revealFailed = true;
            LoggerInstance.Error($"The maps couldn't be opened: {ex}");
        }
    }

    /// <summary>Clearing adds an entry to the save each time, so it's only done once per region.</summary>
    private static bool IsRevealed(Panel_Map map, string region)
    {
        var all = map.m_DetailSurveyPositions;
        if (all == null || !all.ContainsKey(region))
            return false;
        var surveys = all[region];
        for (int i = 0; surveys != null && i < surveys.Count; i++)
        {
            if (surveys[i].r >= 10000)
                return true;
        }
        return false;
    }

    private static bool IsPlaying()
    {
        if (GameManager.m_Instance == null || GameManager.IsMainMenuActive() || GameManager.IsEmptySceneActive())
            return false;
        string scene = GameManager.m_ActiveScene ?? "";
        if (scene == "" || scene.StartsWith("Boot", StringComparison.OrdinalIgnoreCase))
            return false;
        TimeOfDay? time = GameManager.GetTimeOfDayComponent();
        return time != null && time.IsInitializedForScene() && GameManager.GetPlayerTransform() != null;
    }
}

internal sealed record Look(float Strength, float Story, float Size);

/// <summary>
/// One switch for each part of the map, so everybody can have the map they want. All are on unless you turn them off
/// (the Mods page in the game's options shows them). Each is read when it's used, so a change counts the next time
/// the map opens.
/// </summary>
internal static class Switches
{
    public static MelonPreferences_Entry<bool> Painted = null!, Roads = null!, Counts = null!, Locked = null!, Later = null!, Windows = null!, Journal = null!, Arrow = null!;

    public static void Create(MelonPreferences_Category category)
    {
        Painted = category.CreateEntry("PaintedMap", true, "Detailed map drawing",
            "Lay the redrawn map, with hills, roads and buildings, over the game's own map. [live]");
        Roads = category.CreateEntry("Roads", true, "Road to your marker",
            "A middle click on the map puts down a marker and shows a walkable road to it; Journeys, Cheats and auto walk in Story Tweaks use this marker and road, so their travel to it stops too. [live]");
        Counts = category.CreateEntry("ItemCounts", true, "Numbers and ticks on places",
            "Show on each place how many things are left to find there, and a tick once you've emptied it. [live]");
        Locked = category.CreateEntry("LockedHints", true, "Locked contents",
            "Show that something in a place is behind a lock, with a question mark or the key or tool that opens it. [live]");
        Later = category.CreateEntry("LaterItems", true, "Things for later",
            "Show, faintly, places and things you can't get to yet. [live]");
        Windows = category.CreateEntry("Windows", true, "Windows on the map",
            "Point at a place or a thing on the map to see what it is and what's there. [live]");
        Journal = category.CreateEntry("JournalLinks", true, "Journal links",
            "Notes and quests in the journal can show their place on the map, and quest things on the map open their quest. [live]");
        Arrow = category.CreateEntry("PlayerArrow", true, "Own player arrow",
            "Draw the mod's own arrow for where you are, in place of the game's. [live]");
    }
}

/// <summary>Everything that comes with the mod: the lists and the pictures.</summary>
internal sealed class Atlas
{
    public List<Marker> Markers = new();
    public List<(string region, float x, float y, float z, string scene)> Doors = new();
    public Dictionary<string, List<Placed>> Interiors = new();
    public Dictionary<string, Rank> Ranks = new();
    public Dictionary<string, Rect> Icons = new();
    public List<string> Regions = new();
    public Dictionary<string, (Rect cell, Vector2 middle)> Solids = new(); // building shapes with room for a number
    private Texture2D? picture, solids, player, pin;
    private readonly Dictionary<string, Texture2D> drawings = new();

    public static Atlas Load()
    {
        Atlas a = new()
        {
            Markers = AtlasRules.ReadMarkers(Text("markers.tsv")),
            Doors = AtlasRules.ReadDoors(Text("doors.tsv")),
            Interiors = AtlasRules.ReadInteriors(Text("interiors.tsv")),
            Ranks = AtlasRules.ReadRanks(Text("tiers.tsv")),
        };
        a.Regions = a.Markers.Select(m => m.Region).Distinct().ToList();
        foreach (string[] p in AtlasRules.Rows(Text("icons.tsv"), 5))
            a.Icons[p[0]] = new Rect(AtlasRules.Number(p[1]), AtlasRules.Number(p[2]), AtlasRules.Number(p[3]), AtlasRules.Number(p[4]));
        foreach (string[] p in AtlasRules.Rows(Text("solid.tsv"), 8))
        {
            Rect cell = new(AtlasRules.Number(p[1]), AtlasRules.Number(p[2]), AtlasRules.Number(p[3]), AtlasRules.Number(p[4]));
            a.Solids[p[0]] = (cell, new Vector2(AtlasRules.Number(p[5]) / cell.width - 0.5f, 0.5f - AtlasRules.Number(p[6]) / cell.height));
        }
        return a;
    }

    public static string Text(string name)
    {
        using Stream? file = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (file == null)
            return "";
        using StreamReader reader = new(file);
        return reader.ReadToEnd();
    }

    public static Texture2D? Picture(string name, bool small)
    {
        using Stream? file = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (file == null)
            return null;
        using MemoryStream bytes = new();
        file.CopyTo(bytes);
        Texture2D made = new(2, 2, TextureFormat.RGBA32, small) { name = "MapMarkers " + name, hideFlags = HideFlags.HideAndDontSave };
        if (!ImageConversion.LoadImage(made, bytes.ToArray(), true))
        {
            UnityEngine.Object.Destroy(made);
            return null;
        }
        made.wrapMode = TextureWrapMode.Clamp;
        made.filterMode = small ? FilterMode.Trilinear : FilterMode.Bilinear;
        return made;
    }

    public Texture2D Sheet() => Kept(ref picture, "icons.png");
    public Texture2D PlayerSheet() => Kept(ref player, "player.png");
    public Texture2D PinSheet() => Kept(ref pin, "pin.png");
    public Texture2D SolidSheet() => Kept(ref solids, "solid.png");

    private static Texture2D Kept(ref Texture2D? kept, string name) =>
        kept != null ? kept : kept = Picture(name, true) ?? throw new InvalidOperationException(name + " can't be read.");

    /// <summary>The detailed drawing of a region. It takes a moment to unpack, so the one of the region you're in is kept.</summary>
    public Texture2D? Drawing(string region, string home)
    {
        if (drawings.TryGetValue(region, out Texture2D? kept) && kept != null)
            return kept;
        foreach (string other in drawings.Keys.Where(k => k != home).ToList())
        {
            if (drawings[other] != null)
                UnityEngine.Object.Destroy(drawings[other]);
            drawings.Remove(other);
        }
        Texture2D? made = Picture(region + ".jpg", true);
        if (made != null)
            drawings[region] = made;
        return made;
    }

    /// <summary>Where an icon is on the sheet, the way textures count: from the bottom left, 0 to 1.</summary>
    public Rect Cell(string icon) => On(Sheet(), Icons.TryGetValue(icon, out Rect r) ? r : Icons["dot"]);

    public static Rect On(Texture2D sheet, Rect r)
    {
        float w = sheet.width, h = sheet.height;
        return new Rect(r.x / w, 1f - (r.y + r.height) / h, r.width / w, r.height / h);
    }
}
