using System;
using System.Collections.Generic;

namespace StoryTweaks;

internal enum Heading
{
    On,      // keep walking this way
    Arrived, // the road is over
    Lost,    // you're too far from it
}

/// <summary>
/// A road as a line of corners, and the way along it from wherever you stand: towards a spot a little ahead of the
/// nearest place on the line. It keeps its place on the road, so where a road doubles back or crosses itself you stay on
/// your own stretch. Knows nothing of the game, so it can be tested without it.
/// </summary>
internal sealed class RoadPath
{
    public const float Reach = 8f;   // how close you have to be to take the road
    public const float Stray = 6f;   // further from it, and you've left it
    private const float Height = 4f; // a stretch this far above or below isn't where you are
    private const float End = 1.2f;

    private readonly float[] x, y, z, along;
    private float at; // metres along the road

    public float Length => along[^1];
    public float At => at;

    public RoadPath(IReadOnlyList<(float X, float Y, float Z)> corners)
    {
        int n = corners.Count;
        (x, y, z, along) = (new float[n], new float[n], new float[n], new float[n]);
        for (int i = 0; i < n; i++)
        {
            (x[i], y[i], z[i]) = corners[i];
            along[i] = i == 0 ? 0f : along[i - 1] + MathF.Sqrt(Sq(x[i] - x[i - 1]) + Sq(z[i] - z[i - 1]));
        }
    }

    private static float Sq(float v) => v * v;

    /// <summary>Take the road at the place nearest to you. False when that is too far.</summary>
    public bool Join(float px, float py, float pz)
    {
        if (x.Length < 2 || !Nearest(px, py, pz, 0f, Length, out float where, out float away) || away > Reach)
            return false;
        at = where;
        return true;
    }

    /// <summary>The way to walk from here, flat and of length 1.</summary>
    /// <param name="look">how far ahead on the road to aim, in metres</param>
    public Heading Next(float px, float py, float pz, float look, out float dx, out float dz)
    {
        (dx, dz) = (0f, 0f);
        // not the whole road: only the stretch around where you were a moment ago
        if (!Nearest(px, py, pz, at - 3f, at + MathF.Max(10f, 3f * look), out float where, out float away) || away > Stray)
            return Heading.Lost;
        at = where;
        Spot(Length, out float ex, out _, out float ez);
        if (Length - at < End + look && MathF.Sqrt(Sq(ex - px) + Sq(ez - pz)) < End)
            return Heading.Arrived;
        Spot(MathF.Min(Length, at + look), out float tx, out _, out float tz);
        float far = MathF.Sqrt(Sq(tx - px) + Sq(tz - pz));
        if (far < 0.05f)
            return Heading.Arrived;
        (dx, dz) = ((tx - px) / far, (tz - pz) / far);
        return Heading.On;
    }

    public void Spot(float where, out float sx, out float sy, out float sz)
    {
        int i = Array.BinarySearch(along, where);
        if (i < 0)
            i = ~i - 1;
        i = Math.Clamp(i, 0, x.Length - 2);
        float piece = along[i + 1] - along[i], t = piece <= 0f ? 0f : Math.Clamp((where - along[i]) / piece, 0f, 1f);
        (sx, sy, sz) = (x[i] + (x[i + 1] - x[i]) * t, y[i] + (y[i + 1] - y[i]) * t, z[i] + (z[i + 1] - z[i]) * t);
    }

    private bool Nearest(float px, float py, float pz, float from, float to, out float where, out float away)
    {
        (where, away) = (0f, float.MaxValue);
        for (int i = 0; i + 1 < x.Length; i++)
        {
            if (along[i + 1] < from || along[i] > to)
                continue;
            float ax = x[i + 1] - x[i], az = z[i + 1] - z[i], len = ax * ax + az * az;
            float t = len <= 0f ? 0f : Math.Clamp(((px - x[i]) * ax + (pz - z[i]) * az) / len, 0f, 1f);
            float s = Math.Clamp(along[i] + (along[i + 1] - along[i]) * t, MathF.Max(0f, from), MathF.Min(Length, to));
            t = along[i + 1] > along[i] ? (s - along[i]) / (along[i + 1] - along[i]) : 0f;
            if (MathF.Abs(y[i] + (y[i + 1] - y[i]) * t - py) > Height)
                continue;
            float d = MathF.Sqrt(Sq(x[i] + ax * t - px) + Sq(z[i] + az * t - pz));
            if (d < away)
                (where, away) = (s, d);
        }
        return away < float.MaxValue;
    }
}
