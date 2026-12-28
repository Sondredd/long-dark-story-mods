using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SnareMap;

/// <summary>What the map needs to know about one snare. States are the game's own: 0 not set, 1 set, 2 broken, 3 with rabbit.</summary>
internal sealed record Snare(string Region, float X, float Y, float Z, int State, float LastRoll, float RollEvery);

/// <summary>The parts that don't need the game: which snares share a mark, what it says, and the notes file.</summary>
internal static class SnareRules
{
    public const int Loose = 0, Set = 1, Broken = 2, WithRabbit = 3;

    /// <summary>Snares this close together, in metres, share one mark. Two marks would cover each other on the map.</summary>
    public const float ShareWithin = 25f;

    public static List<List<Snare>> Group(IEnumerable<Snare> snares)
    {
        List<List<Snare>> groups = new();
        foreach (Snare snare in snares)
        {
            List<Snare>? near = groups.FirstOrDefault(g => g.Any(o => Distance(o, snare) <= ShareWithin));
            if (near == null)
                groups.Add(new List<Snare> { snare });
            else
                near.Add(snare);
        }
        return groups;
    }

    private static float Distance(Snare a, Snare b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>The text you see when you point at the mark.</summary>
    public static string Describe(IReadOnlyList<Snare> group, float hoursNow, bool fromMemory)
    {
        List<string> lines = new() { group.Count == 1 ? "Snare" : $"{group.Count} snares" };
        foreach ((int state, string words) in new[]
                 {
                     (WithRabbit, "caught a rabbit"), (Broken, "broken"), (Set, "set, nothing caught"), (Loose, "not set"),
                 })
        {
            int count = group.Count(s => s.State == state);
            if (count == 0)
                continue;
            lines.Add(group.Count == 1 ? char.ToUpperInvariant(words[0]) + words[1..]
                : count == group.Count && state != WithRabbit ? (count == 2 ? "Both " : "All ") + words
                : $"{count} {words}");
        }

        List<Snare> waiting = group.Where(s => s.State == Set).ToList();
        if (waiting.Count > 0)
        {
            float left = waiting.Min(s => s.LastRoll + s.RollEvery - hoursNow);
            lines.Add(left > 0.05f ? $"Next chance in {Duration(left)}"
                : fromMemory ? "May have caught something by now" : "Next chance once you walk away");
        }
        if (fromMemory)
            lines.Add("As you last left it");
        return string.Join("\n", lines);
    }

    private static string Duration(float hours) =>
        hours < 1f ? $"{Math.Max(5, (int)MathF.Round(hours * 12f) * 5)} min" : $"about {Math.Max(1, (int)MathF.Round(hours))} h";

    // ---- notes for when you're indoors: the game only knows the snares of the place you're in ----

    public static string Write(int game, float hours, IEnumerable<Snare> snares)
    {
        CultureInfo c = CultureInfo.InvariantCulture;
        return string.Join("\n", new[] { string.Join("|", "v1", game.ToString(c), hours.ToString("R", c)) }.Concat(
            snares.Select(s => string.Join("|", s.Region, s.X.ToString("R", c), s.Y.ToString("R", c), s.Z.ToString("R", c),
                s.State.ToString(c), s.LastRoll.ToString("R", c), s.RollEvery.ToString("R", c)))));
    }

    /// <summary>Read the notes back, unless they belong to another game or to a later point than the save you loaded.</summary>
    public static List<Snare>? Read(string text, int game, float hoursNow)
    {
        CultureInfo c = CultureInfo.InvariantCulture;
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] head = lines.Length > 0 ? lines[0].Trim().Split('|') : Array.Empty<string>();
        if (head.Length != 3 || head[0] != "v1" || head[1] != game.ToString(c)
            || !float.TryParse(head[2], NumberStyles.Float, c, out float hours) || hours > hoursNow + 0.02f)
            return null;

        List<Snare> snares = new();
        foreach (string line in lines.Skip(1))
        {
            string[] p = line.Trim().Split('|');
            float[] n = new float[6];
            bool ok = p.Length == 7;
            for (int i = 0; ok && i < 6; i++)
                ok = float.TryParse(p[i + 1], NumberStyles.Float, c, out n[i]);
            if (ok)
                snares.Add(new Snare(p[0], n[0], n[1], n[2], (int)n[3], n[4], n[5]));
        }
        return snares;
    }
}
