using System;
using System.Collections.Generic;

namespace Journeys;

/// <summary>A place on the road, in metres.</summary>
internal readonly record struct Spot(float X, float Y, float Z);

/// <summary>Ground where wolves live: a circle they roam in, and the spots of the paths they walk.</summary>
internal sealed class HuntingGround
{
    public int Id;
    public float X, Z, Radius;
    public readonly List<(float x, float z)> Paths = new();
}

/// <summary>
/// How likely wolves find you, along a road. It knows nothing of the game, so it can be tested without it. The chance
/// belongs to each metre you walk: a road that only touches a hunting ground is safer than one through its middle, and
/// stopping and going on again changes nothing.
/// </summary>
internal static class Hazards
{
    public const float Piece = 10f;            // metres of road that are looked at in one go
    public const float Near = 120f;            // this far from their ground they may still notice you
    private const float OnPath = 25f;          // this close to a path of theirs is on it
    private const float Inside = 1f / 450f;    // a metre, in the middle of their ground
    private const float Elsewhere = 1f / 6000f; // a metre, in a region that has wolves somewhere
    public static float Danger = 1f;           // the setting: 2 is twice as likely, 0.5 half
    private const float Calm = 60f;            // the first metres of a trip

    /// <summary>0 far from the ground, 1 in it or on a path of theirs, and between when near.</summary>
    public static float Closeness(HuntingGround ground, float x, float z)
    {
        float away = MathF.Max(0f, Flat(ground.X - x, ground.Z - z) - ground.Radius);
        foreach ((float px, float pz) in ground.Paths)
        {
            if (away <= 0f)
                break;
            away = MathF.Min(away, MathF.Max(0f, Flat(px - x, pz - z) - OnPath));
        }
        return away <= 0f ? 1f : away >= Near ? 0f : 0.5f * (1f - away / Near);
    }

    private static float Flat(float x, float z) => MathF.Sqrt(x * x + z * z);

    /// <summary>The closest ground at a spot and how close it is, or nothing.</summary>
    public static HuntingGround? Closest(IReadOnlyList<HuntingGround> grounds, float x, float z, out float closeness)
    {
        HuntingGround? best = null;
        float nearest = float.MaxValue;
        closeness = 0f;
        foreach (HuntingGround ground in grounds)
        {
            float c = Closeness(ground, x, z), away = Flat(ground.X - x, ground.Z - z) - ground.Radius;
            if (c > closeness || c == closeness && away < nearest)
                (best, closeness, nearest) = (ground, c, away);
        }
        return best;
    }

    /// <summary>The chance that wolves find you on this many metres.</summary>
    /// <param name="keen">1 usually; more at night, or when you smell of meat</param>
    public static float Chance(float closeness, float metres, float walked, float keen, bool anyWolves)
    {
        if (!anyWolves || walked < Calm)
            return 0f;
        float rate = (closeness * Inside + Elsewhere) * keen * Danger;
        return 1f - MathF.Exp(-rate * metres);
    }

    /// <summary>The chance over a whole road, for the log and the warning.</summary>
    public static float Whole(IReadOnlyList<float> closeness, float keen, bool anyWolves)
    {
        float safe = 1f;
        for (int i = 0; i < closeness.Count; i++)
            safe *= 1f - Chance(closeness[i], Piece, i * Piece, keen, anyWolves);
        return 1f - safe;
    }
}

/// <summary>A road with the ground under every step of it. Built from the corners a piece at a time.</summary>
internal sealed class Trail
{
    private readonly List<Spot> steps = new();
    private readonly List<float> along = new(); // metres from the start

    public int Count => steps.Count;
    public float Length => along.Count == 0 ? 0f : along[^1];
    public Spot this[int i] => steps[i];
    public float Along(int i) => along[i];

    public void Add(Spot at)
    {
        float before = Length;
        if (steps.Count > 0)
        {
            Spot last = steps[^1];
            before += MathF.Sqrt((at.X - last.X) * (at.X - last.X) + (at.Z - last.Z) * (at.Z - last.Z));
        }
        steps.Add(at);
        along.Add(before);
    }

    /// <summary>Where you are after this many metres, and the step before it.</summary>
    public Spot At(float metres, ref int from)
    {
        if (steps.Count == 0)
            return default;
        from = Math.Clamp(from, 0, steps.Count - 1);
        while (from > 0 && along[from] > metres)
            from--;
        while (from + 1 < steps.Count && along[from + 1] <= metres)
            from++;
        if (from + 1 >= steps.Count)
            return steps[^1];
        float whole = along[from + 1] - along[from], part = whole <= 0.0001f ? 0f : Math.Clamp((metres - along[from]) / whole, 0f, 1f);
        Spot a = steps[from], b = steps[from + 1];
        return new Spot(a.X + (b.X - a.X) * part, a.Y + (b.Y - a.Y) * part, a.Z + (b.Z - a.Z) * part);
    }
}

/// <summary>How long a trip takes, in the game and in front of the screen.</summary>
internal static class Pace
{
    public const float MostTimes = 60f; // how much faster than walking it goes at most; about what waiting does
    public static float Setting = 1f;    // 2 is twice as fast to watch, 0.5 half as fast; the game's time stays the same
    private const float Fastest = 90f;  // metres a second; faster, and you could jump over a spot the story watches

    /// <summary>How many times faster than walking: slow enough to follow the arrow, and a long road about half a minute.</summary>
    public static float Times(float metres, float speed)
    {
        float walking = metres / MathF.Max(0.2f, speed);
        float wanted = Math.Clamp(2f + metres / 66f, 3.3f, 30f) / Setting;
        return Math.Clamp(walking / wanted, 1f, MathF.Min(MostTimes, Fastest / MathF.Max(0.2f, speed)));
    }

    public static string Hours(float hours)
    {
        int minutes = Math.Max(5, (int)MathF.Round(hours * 60f / 5f) * 5);
        if (minutes >= 60)
            minutes = (int)MathF.Round(minutes / 10f) * 10;
        int whole = minutes / 60, rest = minutes % 60;
        return whole == 0 ? $"{rest} min" : rest == 0 ? $"{whole} h" : $"{whole} h {rest} min";
    }

    public static string Metres(float metres) => metres < 1000f ? $"{MathF.Max(10f, MathF.Round(metres / 10f) * 10f):0} m" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{metres / 1000f:0.0} km");
}
