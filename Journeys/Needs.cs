using System;
using System.Globalization;

namespace Journeys;

/// <summary>
/// One of your needs, and what a trip takes of it. Full is what you have at most and Left what you have now. It knows
/// nothing of the game, so it can be tested without it.
/// </summary>
/// <param name="Least">below this you're starving, dried out, exhausted or freezing, and the trip ends</param>
/// <param name="PerHour">what an hour on the road takes, all included</param>
internal readonly record struct Need(string Name, string Trouble, float Full, float Left, float Least, float PerHour, bool Calories)
{
    public float Now => Part(Left);

    public float After(float hours) => Part(Left - PerHour * hours);

    private float Part(float left) => Full <= 0f ? 0f : Math.Clamp(left / Full, 0f, 1f);

    /// <summary>Hours until the trip would have to end because of this one. Without end when it lasts, or when it's used up already.</summary>
    public float Lasts => PerHour <= 0f || Left <= Least ? float.PositiveInfinity : (Left - Least) / PerHour;

    public bool Short(float hours) => Left <= Least || Lasts < hours;

    /// <summary>What it takes, in words: "-420 kcal" or "-12%".</summary>
    public string Words(float hours)
    {
        float cost = MathF.Max(0f, PerHour * hours);
        if (Calories)
            return cost < 5f ? "0 kcal" : string.Create(CultureInfo.InvariantCulture, $"-{MathF.Round(cost / 10f) * 10f:0} kcal");
        float percent = Full <= 0f ? 0f : cost / Full * 100f;
        return percent < 0.5f ? "0%" : string.Create(CultureInfo.InvariantCulture, $"-{MathF.Min(100f, percent):0}%");
    }

    /// <summary>The need that ends a trip of this many hours first, or -1 when all of them last.</summary>
    public static int First(Need[] needs, float hours)
    {
        int first = -1;
        for (int i = 0; i < needs.Length; i++)
        {
            if (needs[i].Lasts < hours && (first < 0 || needs[i].Lasts < needs[first].Lasts))
                first = i;
        }
        return first;
    }
}
