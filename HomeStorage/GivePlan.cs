using System;
using System.Collections.Generic;
using System.Linq;

namespace HomeStorage;

/// <summary>One thing that could be given: how much it counts per piece, and how much you'd miss a piece of it.</summary>
internal sealed record Offer(string Name, float Amount, float Loss, int Pieces, object? Source = null);

/// <summary>Finds the set that reaches the goal and costs you the least.</summary>
internal static class GivePlan
{
    /// <summary>What you'd miss: light, filling and fresh food is worth the most on the road. So the oldest and heaviest goes first.</summary>
    public static float FoodLoss(float calories, float kg, float condition)
    {
        float density = calories / Math.Max(kg, 0.02f);
        return calories * (density / (density + 2000f)) * (0.25f + 0.75f * Math.Clamp(condition, 0f, 1f)) + 1f;
    }

    /// <summary>Hours of fire per kilo matter most. Tinder and books go first, coal last because it burns hottest.</summary>
    public static float FuelLoss(float hours, float kg, bool tinder, float heat)
    {
        float density = hours / Math.Max(kg, 0.02f);
        return hours * (density / (density + 2f)) * (tinder ? 0.5f : 1f) * (1f + Math.Clamp(heat, 0f, 40f) / 20f) + 0.01f;
    }

    /// <summary>
    /// How many pieces of each offer to give, or null when everything together isn't enough. A classic knapsack:
    /// for every amount up to the goal, remember the cheapest way to get there.
    /// </summary>
    public static int[]? Choose(IReadOnlyList<Offer> offers, float need, float step)
    {
        int goal = (int)MathF.Ceiling(need / step);
        if (goal <= 0)
            return new int[offers.Count];
        if (offers.Sum(o => (long)MathF.Floor(o.Amount / step) * o.Pieces) < goal)
            return null;

        // pieces of a stack in lots of 1, 2, 4..., which can make up any number of them
        List<(int offer, int count, int amount, float loss)> lots = new();
        for (int i = 0; i < offers.Count; i++)
        {
            int amount = (int)MathF.Floor(offers[i].Amount / step);
            if (amount <= 0)
                continue;
            for (int left = offers[i].Pieces, lot = 1; left > 0; lot *= 2)
            {
                int count = Math.Min(lot, left);
                left -= count;
                lots.Add((i, count, amount * count, offers[i].Loss * count));
            }
        }

        float[] best = new float[goal + 1];
        Array.Fill(best, float.PositiveInfinity);
        best[0] = 0f;
        bool[][] taken = new bool[lots.Count][];
        for (int l = 0; l < lots.Count; l++)
        {
            taken[l] = new bool[goal + 1];
            for (int a = goal; a >= 1; a--)
            {
                float with = best[Math.Max(0, a - lots[l].amount)] + lots[l].loss;
                if (with < best[a])
                {
                    best[a] = with;
                    taken[l][a] = true;
                }
            }
        }
        if (float.IsInfinity(best[goal]))
            return null;

        int[] give = new int[offers.Count];
        for (int l = lots.Count - 1, a = goal; l >= 0 && a > 0; l--)
        {
            if (!taken[l][a])
                continue;
            give[lots[l].offer] += lots[l].count;
            a = Math.Max(0, a - lots[l].amount);
        }
        return give;
    }

    /// <summary>"6 Candy Bar, 9 Orange Soda, ..." with equal things added up.</summary>
    public static string List(IReadOnlyList<Offer> offers, int[] give) => string.Join(", ", offers
        .Select((o, i) => (o.Name, Count: give[i])).Where(x => x.Count > 0).GroupBy(x => x.Name)
        .Select(g => $"{g.Sum(x => x.Count)} {g.Key}"));
}
