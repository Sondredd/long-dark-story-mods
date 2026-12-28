using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Journeys;

/// <summary>
/// Reads the road to your marker from Map Markers, and asks it for the clicks that land on this mod's own strip.
/// Map Markers knows nothing of it. Without Map Markers, or with one that looks different inside, there are no journeys.
/// </summary>
internal static class Link
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static object? layer;
    private static FieldInfo? roadOf, regionOf, goalOf, foundOf, shortOf, searchOf, clicks;
    private static PropertyInfo? shownOf, x, y, z;
    private static MethodInfo? to;

    // Map Markers 2.13 and newer: its public MapRoad, whose names stay. Older ones are read by their inner names.
    private static PropertyInfo? apiRegion, apiGoal, apiSearching, apiShort;
    private static MethodInfo? apiPoints, apiTo, apiToClosest; // the last one since Map Markers 2.14.1
    private static MethodInfo? apiHurry; // if this Map Markers has it: lets the search that runs now use more of each frame
    private static MethodInfo? apiStop;  // if this Map Markers has it: ends the search that runs now and keeps the marker
    private static bool api;
    private static Vector3[]? kept; // the road as it was last handed out, so the same road is the same thing
    private static bool looked;
    private static Func<string, float, float, bool, bool>? own, others;

    public static bool Ready { get; private set; }

    /// <summary>Whether the mouse is on the strip.</summary>
    public static Func<bool> Mine = () => false;

    public static void Connect(MelonLogger.Instance log)
    {
        if (looked)
            return;
        looked = true;
        MelonBase? map = MelonBase.RegisteredMelons.FirstOrDefault(m => m.Info.Name == "Map Markers");
        Assembly? code = map?.GetType().Assembly;
        layer = map?.GetType().GetField("layer", Any)?.GetValue(map);
        Type? layers = layer?.GetType(), roads = code?.GetType("MapMarkers.Road"), step = code?.GetType("MapMarkers.Step3");
        roadOf = layers?.GetField("road", Any);
        shownOf = layers?.GetProperty("Region", Any);
        (regionOf, goalOf, foundOf, shortOf, searchOf) = (roads?.GetField("region", Any), roads?.GetField("goal", Any), roads?.GetField("found", Any), roads?.GetField("shortBy", Any), roads?.GetField("search", Any));
        (x, y, z) = (step?.GetProperty("X"), step?.GetProperty("Y"), step?.GetProperty("Z"));
        to = roads?.GetMethod("To", Any, null, new[] { typeof(string), typeof(float), typeof(float), typeof(float) }, null);
        clicks = code?.GetType("MapMarkers.MarkerClick")?.GetField("Taken", BindingFlags.Public | BindingFlags.Static);
        Type? stable = code?.GetType("MapMarkers.MapRoad");
        const BindingFlags Open = BindingFlags.Public | BindingFlags.Static;
        (apiRegion, apiGoal, apiSearching, apiShort) = (stable?.GetProperty("Region", Open), stable?.GetProperty("Goal", Open), stable?.GetProperty("Searching", Open), stable?.GetProperty("ShortBy", Open));
        (apiPoints, apiTo) = (stable?.GetMethod("Points", Open, null, Type.EmptyTypes, null), stable?.GetMethod("To", Open, null, new[] { typeof(string), typeof(float), typeof(float), typeof(float) }, null));
        apiToClosest = stable?.GetMethod("ToClosest", Open, null, new[] { typeof(string), typeof(float), typeof(float), typeof(float) }, null);
        apiHurry = stable?.GetMethod("Hurry", Open, null, new[] { typeof(float) }, null);
        apiStop = stable?.GetMethod("Stop", Open, null, Type.EmptyTypes, null);
        api = apiRegion != null && apiGoal != null && apiSearching != null && apiShort != null && apiPoints != null && apiTo != null;
        if (api)
        {
            Ready = true;
            log.Msg($"Connected to Map Markers {map!.Info.Version}, by its MapRoad.");
            return;
        }
        Ready = roadOf != null && shownOf != null && regionOf != null && goalOf != null && foundOf != null && shortOf != null && searchOf != null && x != null && y != null && z != null;
        if (Ready)
            log.Msg($"Connected to Map Markers {map!.Info.Version}.");
        else
            log.Warning("Journeys need Map Markers 2.10.1 or newer, so there are none.");
    }

    /// <summary>In front of whoever wants the clicks on markers; Cheats does, for its own travel, and gets all the others.</summary>
    public static void TakeClicks()
    {
        if (clicks?.GetValue(null) is not Func<string, float, float, bool, bool> now)
        {
            if (clicks != null)
                clicks.SetValue(null, own ??= Clicked);
            return;
        }
        if (now == own)
            return;
        others = now;
        clicks.SetValue(null, own ??= Clicked);
    }

    private static bool Clicked(string region, float x, float z, bool later) => Mine() || others != null && others(region, x, z, later);

    /// <summary>The finished road on the map that is open, as Map Markers keeps it. Null while there's none.</summary>
    public static IList? Found(out Vector2 goal, out float shortBy)
    {
        (goal, shortBy) = (default, 0f);
        if (api)
        {
            string where = apiRegion!.GetValue(null) as string ?? "";
            if (where == "" || (bool)apiSearching!.GetValue(null)! || Shown() != where || apiPoints!.Invoke(null, null) is not Vector3[] points || points.Length < 2)
                return null;
            (goal, shortBy) = ((Vector2)apiGoal!.GetValue(null)!, (float)apiShort!.GetValue(null)!);
            if (kept == null || kept.Length != points.Length || kept[0] != points[0] || kept[^1] != points[^1] || kept[points.Length / 2] != points[points.Length / 2])
                kept = points;
            return kept;
        }
        object? road = roadOf!.GetValue(layer);
        if (road == null || searchOf!.GetValue(road) != null || foundOf!.GetValue(road) is not IList found || found.Count < 2)
            return null;
        if (regionOf!.GetValue(road) is not string region || region == "" || shownOf!.GetValue(layer) as string != region)
            return null;
        (goal, shortBy) = ((Vector2)goalOf!.GetValue(road)!, (float)shortOf!.GetValue(road)!);
        return found;
    }

    /// <summary>The marker the road is for, on whichever region's map it is. False while there's none.</summary>
    public static bool Marker(out string region, out Vector2 goal)
    {
        (region, goal) = ("", default);
        if (api)
        {
            region = apiRegion!.GetValue(null) as string ?? "";
            goal = region == "" ? default : (Vector2)apiGoal!.GetValue(null)!;
            return region != "";
        }
        object? road = roadOf!.GetValue(layer);
        if (road == null || regionOf!.GetValue(road) is not string where || where == "")
            return false;
        (region, goal) = (where, (Vector2)goalOf!.GetValue(road)!);
        return true;
    }

    /// <summary>The region whose map Map Markers has drawn on. Empty while the map is closed or still being made.</summary>
    public static string Shown()
    {
        if (!api)
            return shownOf!.GetValue(layer) as string ?? "";
        // the game's own answer, read the way Map Markers reads it
        if (!InterfaceManager.TryGetPanel(out Panel_Map map) || map == null || !map.IsEnabled())
            return "";
        var names = map.m_UnlockedRegionNames;
        int index = map.m_RegionSelectedIndex;
        return names != null && index >= 0 && index < names.Count ? names[index] ?? "" : "";
    }

    /// <summary>Whether a road is being looked for right now.</summary>
    public static bool Searching()
    {
        if (api)
            return (bool)apiSearching!.GetValue(null)!;
        object? road = roadOf!.GetValue(layer);
        return road != null && searchOf!.GetValue(road) != null;
    }

    private const float HurryBy = 25f; // milliseconds of each frame for the search while a journey waits for its road

    /// <summary>
    /// On: a journey waits for the road that's being looked for, after the key, with nothing else to do on the map, so slow
    /// frames don't matter and the wait does. Off: you're only looking at the map, and it has to stay smooth.
    /// </summary>
    public static void Hurry(bool on)
    {
        if (api)
            apiHurry?.Invoke(null, new object[] { on ? HurryBy : 0f });
    }

    /// <summary>
    /// The road that's being looked for can't be: a rope lies in between. Ends the search and keeps the marker, if this
    /// Map Markers can do that; otherwise it goes on looking in its usual small share of each frame.
    /// </summary>
    public static bool Stop()
    {
        if (!api || apiStop == null)
            return false;
        apiStop.Invoke(null, null);
        return true;
    }

    /// <summary>Journeys across regions set the marker themselves, one stretch after the other.</summary>
    public static bool CanSet => api || to != null && roadOf?.GetValue(layer) != null;

    /// <summary>
    /// False when Map Markers doesn't take it: its roads are switched off. With closest, a goal that can't be reached
    /// gets a road to the nearest spot that can, if this Map Markers knows how.
    /// </summary>
    public static bool Set(string region, float x, float z, float reach, bool closest = false)
    {
        kept = null;
        if (api)
        {
            return (bool)(closest && apiToClosest != null ? apiToClosest : apiTo!).Invoke(null, new object[] { region, x, z, reach })!;
        }
        to!.Invoke(roadOf!.GetValue(layer), new object[] { region, x, z, reach });
        return true;
    }

    /// <summary>A copy of the corners: a new marker empties the list they come from.</summary>
    public static List<Spot> Corners(IList found)
    {
        List<Spot> corners = new(found.Count);
        if (found is Vector3[] points)
        {
            foreach (Vector3 point in points)
                corners.Add(new Spot(point.x, point.y, point.z));
            return corners;
        }
        foreach (object at in found)
            corners.Add(new Spot((float)x!.GetValue(at)!, (float)y!.GetValue(at)!, (float)z!.GetValue(at)!));
        return corners;
    }
}
