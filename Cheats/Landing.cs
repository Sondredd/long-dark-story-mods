using System.Collections.Generic;
using System.Linq;
using MapMarkers;

namespace Cheats;

/// <summary>
/// Whether a spot is a good one to arrive at. The road on the map may cross steep ground and drop off ledges, because you
/// can too. But it's one thing to climb down somewhere yourself and another to be put there, so you only arrive where you
/// can stand and get away from again.
/// </summary>
internal static class Landing
{
    /// <summary>Not too steep to stand on, and part of open country or at the end of a road that can be walked back.</summary>
    public static bool Safe(RoadGround ground, IReadOnlyList<Step3> road) =>
        road.Count > 0 && !ground.Steep(road[^1]) && (Wide(ground, road[^1]) || WayBack(ground, road));

    /// <summary>Can you walk around here, there and back again, over at least 150 spots two metres apart?</summary>
    public static bool Wide(RoadGround ground, Step3 from)
    {
        if (ground.Steep(from))
            return false;
        Queue<(int column, int line, float y)> next = new();
        HashSet<(int, int)> seen = new() { (0, 0) };
        next.Enqueue((0, 0, from.Y));
        while (next.Count > 0)
        {
            (int column, int line, float y) = next.Dequeue();
            if (seen.Count >= 150)
                return true;
            Step3 at = new(from.X + column * 2f, y, from.Z + line * 2f);
            foreach ((int c, int l) in new[] { (column + 1, line), (column - 1, line), (column, line + 1), (column, line - 1) })
            {
                if (!seen.Contains((c, l)) && Both(ground, at, from.X + c * 2f, from.Z + l * 2f, out Step3 there) && !ground.Steep(there))
                {
                    seen.Add((c, l));
                    next.Enqueue((c, l, there.Y));
                }
            }
        }
        return seen.Count >= 150;
    }

    private static bool WayBack(RoadGround ground, IReadOnlyList<Step3> road)
    {
        Step3 at = road[^1];
        foreach (Step3 corner in road.Reverse().Skip(1))
        {
            if (!ground.Walk(at, corner.X, corner.Z, out float y) || System.MathF.Abs(y - corner.Y) > 0.5f)
                return false;
            at = corner;
        }
        return true;
    }

    private static bool Both(RoadGround ground, Step3 from, float x, float z, out Step3 there)
    {
        bool goes = ground.Walk(from, x, z, out float y);
        there = new Step3(x, y, z);
        return goes && ground.Walk(there, from.X, from.Z, out float again) && System.MathF.Abs(again - from.Y) < 0.5f;
    }
}
