using System;
using UnityEngine;

namespace MapMarkers;

/// <summary>
/// For other mods: the marker you put on the map with a middle click, and the road to it. These names and meanings stay
/// the same from version to version; everything else in this mod may change. All of it is to be used from the game's
/// own thread (an Update), and all of it is safe to call at any time: with no marker, or with the road switched off in
/// the settings, there is simply nothing.
/// </summary>
public static class MapRoad
{
    /// <summary>Counts up when this part gets something new, so another mod can ask for what it needs.</summary>
    public const int Level = 4; // 2: ToClosest, 3: Hurry, 4: Stop

    /// <summary>The map (region) the marker is on, as the game names it, or "" when there's no marker.</summary>
    public static string Region => MapMarkersMod.RoadNow?.Region ?? "";

    /// <summary>The marker in the world: x and z.</summary>
    public static Vector2 Goal => MapMarkersMod.RoadNow?.Goal ?? default;

    /// <summary>The scene the road was looked for in, or "".</summary>
    public static string Scene => MapMarkersMod.RoadNow?.Scene ?? "";

    /// <summary>True while the road is still being looked for; Points is then the road from before, if there was one for this marker.</summary>
    public static bool Searching => MapMarkersMod.RoadNow?.Looking ?? false;

    /// <summary>Metres between the end of the road and the marker, when it can't go all the way; otherwise 0.</summary>
    public static float ShortBy => MapMarkersMod.RoadNow?.ShortBy ?? 0f;

    /// <summary>
    /// The road from where you stood to the marker, corner by corner, in the world. A new array each time, so it's yours
    /// to keep; empty when there's no road (yet, or at all, or you're in another region or indoors).
    /// </summary>
    public static Vector3[] Points()
    {
        var found = MapMarkersMod.RoadNow?.Found;
        if (found == null || found.Count == 0)
            return Array.Empty<Vector3>();
        Vector3[] points = new Vector3[found.Count];
        for (int i = 0; i < points.Length; i++)
            points[i] = new Vector3(found[i].X, found[i].Y, found[i].Z);
        return points;
    }

    /// <summary>
    /// Puts the marker at x and z on a region's map and looks for the road from where the player is; "reach" is how
    /// near the road has to get, in metres. A long road can take a while (Searching), up to about 15 seconds where
    /// there's none; the map stays smooth meanwhile. False when the road is switched off or the map hasn't been opened yet in
    /// this game. On another region's map the marker is kept, without a road.
    /// </summary>
    public static bool To(string region, float x, float z, float reach)
    {
        Road? road = MapMarkersMod.RoadNow;
        if (road == null)
            return false;
        road.To(region, x, z, reach, true);
        return true;
    }

    /// <summary>
    /// The same as To, but when the marker can't be reached the road leads to the closest spot that can, as the crow
    /// flies, however far that is. ShortBy then says how much is missing; Points is empty when nothing brings you nearer.
    /// </summary>
    public static bool ToClosest(string region, float x, float z, float reach)
    {
        Road? road = MapMarkersMod.RoadNow;
        if (road == null)
            return false;
        road.To(region, x, z, reach, true, true);
        return true;
    }

    /// <summary>
    /// For a mod that waits for the road and shows the player nothing else meanwhile: the road that's being looked for now
    /// may use this many milliseconds of each frame (40 at most) until it's found or given up, also with the map closed.
    /// Frames get that much longer. Call it after To or ToClosest; the next To, ToClosest or Remove ends it.
    /// </summary>
    public static void Hurry(float millisecondsAFrame) => MapMarkersMod.RoadNow?.Hurry(millisecondsAFrame);

    /// <summary>
    /// For a mod that knows no road leads to the marker on foot: ends the search that runs now. The marker stays (Region
    /// and Goal as they are), Searching is false, Points is empty, and the map doesn't say "no way". Nothing is looked
    /// for again until the marker is set anew with To or ToClosest. Does nothing when no search runs.
    /// </summary>
    public static void Stop() => MapMarkersMod.RoadNow?.Stop();

    /// <summary>Takes the marker and its road away.</summary>
    public static void Remove() => MapMarkersMod.RoadNow?.Remove();
}
