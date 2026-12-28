using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// Reads the road to your marker from the Map Markers mod, through the public class it keeps for other mods
/// (MapMarkers.MapRoad). It's found by name, so this mod also runs without Map Markers: then there is no road and auto
/// walk goes straight on as always.
/// </summary>
internal static class RoadLink
{
    private static Func<Vector3[]>? points;
    private static Func<string>? sceneOf, regionOf;
    private static Func<bool>? searching;
    private static Func<float>? shortBy;
    private static bool looked, ready;

    /// <summary>Goes up each time the road is another one.</summary>
    public static int Version { get; private set; }

    /// <summary>The corners of the finished road in the place you're in. Empty while there's none.</summary>
    public static List<(float X, float Y, float Z)> Corners { get; } = new();

    /// <summary>Metres between the end of the road and the marker, when it can't go all the way.</summary>
    public static float ShortBy { get; private set; }

    public static void Read(MelonLogger.Instance log)
    {
        if (!looked)
            Connect(log);
        if (!ready)
            return;
        bool sameScene = sceneOf!() == GameManager.m_ActiveScene;
        Vector3[] found = sameScene && regionOf!().Length > 0 ? points!() : Array.Empty<Vector3>();
        if (found.Length < 2)
        {
            // a new road is being looked for: the old one holds until it's there
            if (Corners.Count == 0 || (sameScene && searching!()))
                return;
            Corners.Clear();
            Version++;
            return;
        }
        if (Same(found))
            return;
        Corners.Clear();
        foreach (Vector3 corner in found)
            Corners.Add((corner.x, corner.y, corner.z));
        ShortBy = shortBy!();
        Version++;
    }

    private static bool Same(Vector3[] found)
    {
        if (found.Length != Corners.Count)
            return false;
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i].x != Corners[i].X || found[i].y != Corners[i].Y || found[i].z != Corners[i].Z)
                return false;
        }
        return true;
    }

    private static void Connect(MelonLogger.Instance log)
    {
        looked = true;
        MelonBase? map = MelonBase.RegisteredMelons.FirstOrDefault(m => m.Info.Name == "Map Markers");
        Type? road = map?.GetType().Assembly.GetType("MapMarkers.MapRoad");
        points = Part<Func<Vector3[]>>(road?.GetMethod("Points", Type.EmptyTypes));
        sceneOf = Part<Func<string>>(road?.GetProperty("Scene")?.GetMethod);
        regionOf = Part<Func<string>>(road?.GetProperty("Region")?.GetMethod);
        searching = Part<Func<bool>>(road?.GetProperty("Searching")?.GetMethod);
        shortBy = Part<Func<float>>(road?.GetProperty("ShortBy")?.GetMethod);
        ready = points != null && sceneOf != null && regionOf != null && searching != null && shortBy != null;
        if (ready)
            log.Msg($"Auto walk can follow the road of Map Markers {map!.Info.Version}.");
        else
            log.Msg(map == null ? "No Map Markers mod, so auto walk goes straight on." : "Auto walk needs Map Markers 2.13.0 or newer to follow its road, so it goes straight on.");
    }

    private static T? Part<T>(MethodInfo? method) where T : Delegate => method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
}
