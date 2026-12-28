using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MelonLoader.Utils;

namespace MapMarkers;

/// <summary>
/// Remembers on disk which part of the map is being made for the first time since the game started. If the game stops
/// in the middle of one, the note is still there at the next start and that part is left out.
/// </summary>
internal static class Steps
{
    private static readonly HashSet<string> fine = new(), out_ = new();
    private static string Note => Path.Combine(MelonEnvironment.UserDataDirectory, "MapMarkers.step");

    /// <summary>Reads what happened last time. Returns the part that stopped the game, or "".</summary>
    public static string Begin(string leftOut)
    {
        foreach (string s in leftOut.Split(',', StringSplitOptions.RemoveEmptyEntries))
            out_.Add(s.Trim());
        if (!File.Exists(Note))
            return "";
        string step = File.ReadAllText(Note).Trim();
        File.Delete(Note);
        if (step != "")
            out_.Add(step);
        return step;
    }

    public static string LeftOut => string.Join(",", out_.OrderBy(s => s));

    /// <summary>Does a part of the work, unless it stopped the game before.</summary>
    public static void Do(string step, Action work)
    {
        if (out_.Contains(step))
            return;
        bool first = fine.Add(step);
        if (first)
            File.WriteAllText(Note, step);
        work();
        if (first)
            File.Delete(Note);
    }
}
