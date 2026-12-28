using System;
using System.Collections.Generic;
using System.Globalization;

namespace Journeys;

/// <summary>A way from one place of the game into another, as its level files have it.</summary>
/// <param name="Exit">the name of the spot you arrive at</param>
/// <param name="Zone">it has an area in front that you walk into; a door has none</param>
/// <param name="Open">nothing in the level files keeps it shut. The story may have changed that since</param>
internal readonly record struct Way(string From, string To, string Exit, bool Zone, float X, float Y, float Z, float DoorX, float DoorY, float DoorZ, float ToX, float ToY, float ToZ, bool Open);

/// <summary>
/// How the regions of the Story hang together, and the best order of them from one place to another. Read from the
/// level files; the same table is in the project's regions folder. It knows nothing of the game, so it can be tested without it.
/// </summary>
internal static class Regions
{
    /// <summary>A road winds: this many metres for one metre as the crow flies. Only for a first guess.</summary>
    public const float Winding = 1.3f;

    private const string WayTable =
        "BlackrockPrisonZone|BlackrockRegion|PrisonGateExitPoint1||||-186.12|226.6|5.86|-184.46|225.75|6.23|0.979|0.203|open|\n" +
        "BlackrockRegion|BlackrockPrisonZone|BlackrockPrisonEnterPoint1||||-186.06|226.78|5.82|-186.66|225.75|5.45|-0.906|-0.423|open|switched by game mode\n" +
        "CrashMountainRegion|RuralRegion|CrashMountainExitPoint|193.79|233.08|295.32|191.0|233.08|305.79|174.55|272.73|2497.89|0.504|-0.864|open|\n" +
        "Dam|DamTransitionZone|DamTransitionMysteryDoor||||21.25|-4.51|-47.35|-54.98|-0.12|-3.44|0.265|-0.964|open|\n" +
        "Dam|LakeRegion|DamAExitPoint||||1.58|1.9|3.9|1676.41|41.78|1383.97|-0.175|-0.985|open|story object Dam_MainDoor\n" +
        "DamCaveTransitionZone|DamRiverTransitionZoneB|DamRiverEnterPoint1|-74.65|2.23|-42.95|-74.56|2.23|-44.3|770.72|13.64|661.28|-0.895|-0.446|open|\n" +
        "DamCaveTransitionZone|RuralRegion|DamCaveExitPoint|-78.57|20.57|139.77|-79.57|20.57|139.76|2669.12|152.81|696.29|-0.977|0.213|open|\n" +
        "DamRiverTransitionZoneB|DamCaveTransitionZone|DamCaveEnterPoint2|773.19|17.36|662.78|777.14|17.32|664.78|-75.38|0.29|-38.9|-0.011|1.0|open|\n" +
        "DamRiverTransitionZoneB|DamTransitionZone|DamWindowEnterPoint||||507.89|99.03|233.44|-10.03|0.22|-7.03|0.932|0.363|closed|arrival spot starts switched off\n" +
        "DamTransitionZone|Dam|DamMysteryDoor||||-54.39|0.98|-2.82|21.34|-5.61|-46.43|-0.169|0.986|open|\n" +
        "DamTransitionZone|DamRiverTransitionZoneB|DamRiverEnterPoint2||||-74.63|-4.7|-17.17|606.71|89.68|269.82|-0.605|0.796|locked|story object DamExitDoor\n" +
        "DamTransitionZone|DamRiverTransitionZoneB|DamRiverEnterPoint3||||-8.5|4.75|-10.73|504.39|95.86|234.66|-0.605|0.796|closed|starts switched off: BrokenWindow\n" +
        "HighwayMineTransitionZone|RuralRegion|MineExitPoint|1.64|-18.04|-14.09||||2646.96|199.58|2764.59|-0.731|-0.682|closed|starts switched off: TransitionZone\n" +
        "LakeRegion|Dam|DamInteriorEnterPoint||||1676.85|43.0|1386.49|1.17|0.19|2.88|-0.006|-1.0|open|story object DamDoor_ExteriorML\n" +
        "LakeRegion|MarshRegion|LakeRegionExitPoint|764.82|45.17|-148.06|766.18|45.17|-152.11|1759.23|-131.06|1102.91|-0.995|0.099|open|\n" +
        "LakeRegion|MountainTownCaveB|MountainTownCaveBEnterPoint2|139.22|42.41|-93.51|139.34|42.36|-95.95|90.33|27.22|123.36|-0.28|-0.96|open|\n" +
        "LakeRegion|RavineTransitionZone|LakeRegionExitPoint|1789.96|45.17|1291.63|1798.12|45.17|1296.49|-1162.97|134.67|-115.7|0.995|-0.095|open|\n" +
        "MarshRegion|LakeRegion|MarshExitPoint|1765.6|-130.14|1102.9|1773.27|-130.14|1102.37|765.33|37.9|-141.64|0.485|0.875|open|\n" +
        "MarshRegion|MountainTownRegion|MarshMTExitPoint|271.78|0.56|1571.65|277.46|0.56|1576.65|421.08|6.86|333.28|0.738|0.675|closed|no way on foot: the Story has rocks between the marsh and this ledge\n" +
        "MarshRegion|TracksRegion|MarshExitPoint|-80.98|-126.54|843.8|-88.67|-126.54|843.8|667.61|234.12|1657.44|0.018|-1.0|open|\n" +
        "MineTransitionZone|RuralRegion|MineExitPoint|-92.22|-3.28|-63.44|-91.85|-3.28|-64.23|2646.96|199.58|2764.59|-0.731|-0.682|open|\n" +
        "MountainTownCaveB|LakeRegion|MountainTownCaveBExitPoint|92.29|28.89|125.71|92.84|28.89|126.55|130.11|35.73|-87.8|-0.261|0.965|open|\n" +
        "MountainTownCaveB|MountainTownRegion|MountainTownCaveBExitPoint3|-113.01|21.43|76.68|-114.01|21.43|76.72|1769.66|350.35|997.21|-0.989|0.149|open|\n" +
        "MountainTownRegion|MarshRegion|MiltonRegionExitPoint|410.91|14.43|327.36|396.16|14.43|308.74|264.68|-7.01|1571.82|-0.331|-0.944|closed|no way on foot: the Story has rocks between the marsh and this ledge\n" +
        "MountainTownRegion|MountainTownCaveB|MountainTownCaveBEnterPoint3|1779.07|356.97|995.43|1785.04|356.86|994.43|-109.94|19.81|76.25|1.0|0.024|open|\n" +
        "RavineTransitionZone|LakeRegion|RavineExitPoint|-1178.84|142.04|-113.77|-1188.23|142.04|-112.33|1775.82|37.82|1284.18|-0.869|-0.494|open|\n" +
        "RuralRegion|CrashMountainRegion|CrashMountainEnterPoint|167.1|276.6|2506.71|161.38|276.6|2511.06|192.05|224.51|278.11|0.248|-0.969|open|\n" +
        "RuralRegion|DamCaveTransitionZone|DamCaveEnterPoint1|2679.81|153.31|694.16|2684.09|153.31|693.03|-73.9|18.7|139.4|0.997|-0.078|open|\n" +
        "RuralRegion|MineTransitionZone|RuralExitPoint|2648.85|199.5|2767.01|2650.01|199.06|2767.79|-92.96|-4.96|-62.14|-0.475|0.88|open|\n" +
        "TracksRegion|MarshRegion|TracksExitPoint|668.56|241.2|1665.18|668.6|241.2|1670.02|-66.17|-131.79|841.68|1.0|-0.031|open|\n" +
        "";

    private const string SceneTable =
        "BlackrockPrisonZone|SCENENAME_BlackrockPrisonZone|0\n" +
        "BlackrockRegion|SCENENAME_BlackrockRegion|1\n" +
        "CrashMountainRegion|SCENENAME_CrashMountainRegion|1\n" +
        "Dam|SCENENAME_CarterHydroDam|0\n" +
        "DamCaveTransitionZone|SCENENAME_DamCaveTransitionZone|0\n" +
        "DamRiverTransitionZoneB|SCENENAME_DamRiver|1\n" +
        "DamTransitionZone|SCENENAME_DamTransitionZone|0\n" +
        "HighwayMineTransitionZone|SCENENAME_HighwayMineTransitionZone|0\n" +
        "LakeRegion|SCENENAME_MysteryLake|1\n" +
        "MarshRegion|SCENENAME_Marsh|1\n" +
        "MineTransitionZone|SCENENAME_Mine|0\n" +
        "MountainTownCaveB|SCENENAME_Cave|0\n" +
        "MountainTownRegion|SCENENAME_MountainTownRegion|1\n" +
        "RavineTransitionZone|SCENENAME_Ravine|1\n" +
        "RuralRegion|SCENENAME_RuralRegion|1\n" +
        "TracksRegion|SCENENAME_TracksRegionStory|1\n" +
        "";

    public static readonly Way[] Ways = ReadWays();

    /// <summary>For each place: the key of its name in the game's texts, and whether it's outdoors with a map of its own.</summary>
    public static readonly Dictionary<string, (string Name, bool Map)> Scenes = ReadScenes();

    private static float F(string text) => text == "" ? 0f : float.Parse(text, CultureInfo.InvariantCulture);

    private static Way[] ReadWays()
    {
        List<Way> ways = new();
        foreach (string line in WayTable.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] p = line.Split('|');
            bool zone = p[3] != "";
            ways.Add(new Way(p[0], p[1], p[2], zone, F(zone ? p[3] : p[6]), F(zone ? p[4] : p[7]), F(zone ? p[5] : p[8]), F(p[6]), F(p[7]), F(p[8]), F(p[9]), F(p[10]), F(p[11]), p[14] == "open"));
        }
        return ways.ToArray();
    }

    private static Dictionary<string, (string, bool)> ReadScenes()
    {
        Dictionary<string, (string, bool)> scenes = new(StringComparer.OrdinalIgnoreCase);
        foreach (string line in SceneTable.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] p = line.Split('|');
            scenes[p[0]] = (p[1], p[2] == "1");
        }
        return scenes;
    }

    public static bool HasMap(string scene) => Scenes.TryGetValue(scene, out var known) && known.Map;

    private static float Flat(float x, float z, float toX, float toZ) => MathF.Sqrt((toX - x) * (toX - x) + (toZ - z) * (toZ - z));

    /// <summary>
    /// The ways to take, in order, from a spot in one place to a spot in another, so that the walking in between is
    /// shortest. Null when no open way is known; empty when both are the same place. A way out of the place you're in
    /// counts only if usable says so, since that one can be looked at.
    /// </summary>
    public static List<Way>? Route(string from, float x, float z, string to, float toX, float toZ, Func<Way, bool>? usable = null)
    {
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            return new List<Way>();
        int count = Ways.Length;
        float[] cost = new float[count]; // metres until you stand in front of this way
        int[] before = new int[count];
        bool[] done = new bool[count], open = new bool[count];
        for (int i = 0; i < count; i++)
        {
            (cost[i], before[i]) = (float.PositiveInfinity, -1);
            Way way = Ways[i];
            bool here = string.Equals(way.From, from, StringComparison.OrdinalIgnoreCase);
            open[i] = way.Open && (!here || usable == null || usable(way));
            if (open[i] && here)
                cost[i] = Flat(x, z, way.X, way.Z) * Winding;
        }
        int last = -1;
        float best = float.PositiveInfinity;
        while (true)
        {
            int next = -1;
            for (int i = 0; i < count; i++)
            {
                if (!done[i] && cost[i] < best && (next < 0 || cost[i] < cost[next]))
                    next = i;
            }
            if (next < 0)
                break;
            done[next] = true;
            Way way = Ways[next];
            if (string.Equals(way.To, to, StringComparison.OrdinalIgnoreCase))
            {
                float whole = cost[next] + Flat(way.ToX, way.ToZ, toX, toZ) * Winding;
                if (whole < best)
                    (best, last) = (whole, next);
                continue;
            }
            for (int i = 0; i < count; i++)
            {
                Way on = Ways[i];
                if (done[i] || !open[i] || !string.Equals(on.From, way.To, StringComparison.OrdinalIgnoreCase))
                    continue;
                float there = cost[next] + Flat(way.ToX, way.ToZ, on.X, on.Z) * Winding;
                if (there < cost[i])
                    (cost[i], before[i]) = (there, next);
            }
        }
        if (last < 0)
            return null;
        List<Way> route = new();
        for (int i = last; i >= 0; i = before[i])
            route.Insert(0, Ways[i]);
        return route;
    }

    /// <summary>
    /// Roughly how many metres of walking from a spot: to the way numbered first, on between the next ones, count of them
    /// in all, and after the last of them on to the goal if toGoal says so.
    /// </summary>
    public static float Metres(IReadOnlyList<Way> route, float x, float z, int first, int count, bool toGoal, float toX, float toZ)
    {
        float metres = 0f;
        for (int i = first; i < route.Count && i < first + count; i++)
        {
            metres += Flat(x, z, route[i].X, route[i].Z) * Winding;
            (x, z) = (route[i].ToX, route[i].ToZ);
        }
        return toGoal ? metres + Flat(x, z, toX, toZ) * Winding : metres;
    }

    /// <summary>How many of the ways a journey can take by itself: up to the first that leads indoors, where there's no map and no road.</summary>
    public static int Outdoors(IReadOnlyList<Way> route, Func<string, bool> hasMap)
    {
        int count = 0;
        while (count < route.Count && hasMap(route[count].To))
            count++;
        return count;
    }

    /// <summary>A place where a journey has to stop, because you go on by hand and foot from there: one end of a rope.</summary>
    /// <param name="Reach">how many metres away from it still counts as being there</param>
    /// <param name="Mind">what to look out for on the last metres, if the journey can't take you all the way</param>
    /// <param name="Path">a way to it that the road search doesn't find though it can be walked: x, y, z of each turn</param>
    /// <param name="TopX">where the rope is tied, at its top; by this the rope is found in the game</param>
    /// <param name="AtTop">this is the top end: a rope that doesn't hang can be hung from here, not from below</param>
    /// <param name="Fixed">the rope belongs to the place and always hangs</param>
    public readonly record struct Stop(float X, float Z, float Reach, string What, string Say, string Mind = "", float[]? Path = null,
        float TopX = 0f, float TopZ = 0f, bool AtTop = false, bool Fixed = false);

    /// <summary>A part of a region that only ropes lead to or from. Of a marker only x and z are known; you have a height too.</summary>
    private readonly record struct Area(float MinX, float MinZ, float MaxX, float MaxZ, float MinY, float MaxY)
    {
        public bool Holds(float x, float z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
        public bool Holds(float x, float y, float z) => Holds(x, z) && y >= MinY && y <= MaxY;
    }

    /// <summary>
    /// Parts of a region in a row, each joined to the next by one rope and by nothing else. The rest of the region comes
    /// after the last part. Ropes[i] joins part i and what comes after it: Near is its end in part i, Far the other end.
    /// </summary>
    private sealed record Chain(string Scene, Area[] Parts, (Stop Near, Stop Far)[] Ropes);

    private static readonly Chain[] Chains =
    {
        // Milton, from the cave to Mystery Lake to the town. Seen in the tests in the game on 2026-12-28.
        // Part 0, the ledge at the cave. Its rope always hangs. The road along the top ended at 1327, 306, 820, 75 m
        // before the rope. Straight on from there the ground drops 4 to 6 m at once, and there are holes of about 20 m
        // at 1318, 829 and 1325, 831. The way that was walked in the test goes a little to the west first and then along
        // the ridge; its turns are below, from where the road ended to 9 m before the rope.
        // Part 1, the basin below it. It's closed on foot: the only way on to the town is a second rope, up, 350 m to
        // the west. That one hangs only if somebody hung it from the top, which is on the town's side.
        new("MountainTownRegion",
            new Area[] { new(1240f, 780f, 1830f, 1080f, 285f, 9999f), new(880f, 850f, 1310f, 1130f, -9999f, 290f) },
            new[]
            {
                (new Stop(1265.7f, 863.5f, 95f, "the rope", "Climb down the rope, then set out again",
                    "Keep to the ridge: straight towards it the ground drops away",
                    new[] { 1327f, 306f, 820f, 1317f, 302f, 819f, 1312f, 305f, 825f, 1303f, 307f, 832f, 1292f, 307f, 842f, 1280f, 307f, 852f, 1272.2f, 307f, 858.3f }, 1265.7f, 863.5f, true, true),
                 new Stop(1263f, 873f, 15f, "the rope", "Climb up the rope, then set out again", TopX: 1265.7f, TopZ: 863.5f, Fixed: true)),
                (new Stop(945f, 1119f, 15f, "the rope", "Climb up the rope, then set out again", TopX: 949f, TopZ: 1134f),
                 new Stop(949f, 1134f, 25f, "the rope", "Climb down the rope, then set out again", TopX: 949f, TopZ: 1134f, AtTop: true)),
            }),
    };

    private static int Part(Chain chain, float x, float y, float z)
    {
        for (int i = 0; i < chain.Parts.Length; i++)
        {
            if (chain.Parts[i].Holds(x, y, z))
                return i;
        }
        return chain.Parts.Length;
    }

    private static readonly List<Stop> None = new();

    /// <summary>
    /// The ropes between you and the goal, in the order you come to them, each as the end you come to. Of a marker only the
    /// place on the map is known (sure is false). Where one part hangs over another, a marker there can be on either: if
    /// you're on one of the two it's tried directly, and from elsewhere the journey goes as far as the nearer one.
    /// </summary>
    public static List<Stop> Ropes(string scene, float x, float y, float z, float goalX, float goalZ, bool sure)
    {
        foreach (Chain chain in Chains)
        {
            if (!string.Equals(chain.Scene, scene, StringComparison.OrdinalIgnoreCase))
                continue;
            int from = Part(chain, x, y, z), to = chain.Parts.Length;
            bool several = false;
            for (int i = 0; i < chain.Parts.Length; i++)
            {
                if (!chain.Parts[i].Holds(goalX, goalZ))
                    continue;
                if (to == chain.Parts.Length)
                    to = i;
                else if (!sure)
                {
                    several = true;
                    if (i == from || to == from)
                        return None;
                    if (Math.Abs(i - from) < Math.Abs(to - from))
                        to = i;
                }
            }
            if (from == to || several && to == from)
                return None;
            List<Stop> ropes = new();
            for (int i = from; i < to; i++)
                ropes.Add(chain.Ropes[i].Near);
            for (int i = from - 1; i >= to; i--)
                ropes.Add(chain.Ropes[i].Far);
            return ropes;
        }
        return None;
    }

    /// <summary>The first rope between you and the goal, if there is one.</summary>
    public static Stop? Rope(string scene, float x, float y, float z, float goalX, float goalZ, bool sure)
    {
        List<Stop> ropes = Ropes(scene, x, y, z, goalX, goalZ, sure);
        return ropes.Count > 0 ? ropes[0] : null;
    }

    /// <summary>The rope's end on the part you're on that has a known way to it, which is also the way back from it.</summary>
    public static Stop? Ledge(string scene, float x, float y, float z)
    {
        foreach (Chain chain in Chains)
        {
            if (!string.Equals(chain.Scene, scene, StringComparison.OrdinalIgnoreCase))
                continue;
            int part = Part(chain, x, y, z);
            if (part < chain.Ropes.Length && chain.Ropes[part].Near.Path != null)
                return chain.Ropes[part].Near;
            if (part > 0 && chain.Ropes[part - 1].Far.Path != null)
                return chain.Ropes[part - 1].Far;
        }
        return null;
    }

    /// <summary>Metres to a stop, as the first guess goes. These stretches are short and were 3 to 15% longer than the straight line in the tests.</summary>
    public static float Metres(Stop stop, float x, float z) => Flat(x, z, stop.X, stop.Z) * (stop.Path != null ? 1.12f : 1.04f); // as the trips in the game came out

    public static bool IsCave(string scene) => Scenes.TryGetValue(scene, out var known) && known.Name == "SCENENAME_Cave";
}
