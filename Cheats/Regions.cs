using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Cheats;

/// <summary>One way from a scene into the next one, in one direction.</summary>
/// <param name="ExitPoint">The game's name for the spot where you arrive.</param>
/// <param name="WalkIn">It has a walk-in area outdoors, the kind with the name of the next region on it. The others are doors.</param>
/// <param name="Open">Not locked and not switched off when the story starts. The story may have changed that since.</param>
internal sealed record Way(string From, string To, string ExitPoint, bool WalkIn, bool Open);

/// <summary>
/// How the regions of the Story connect: data/ways.tsv and data/scenes.tsv, which the Journeys mod's thread read from the
/// game's level files. No game code in here.
/// </summary>
internal static class Regions
{
    private static readonly List<Way> ways = new();
    private static readonly Dictionary<string, (string word, bool outdoors)> scenes = new(StringComparer.OrdinalIgnoreCase);

    public static bool Loaded => ways.Count > 0;

    /// <summary>Scenes that are a region with a map of its own.</summary>
    public static IEnumerable<string> Outdoors => scenes.Where(s => s.Value.outdoors).Select(s => s.Key);

    public static void Load()
    {
        foreach (string[] f in Rows("scenes.tsv"))
            scenes[f[0]] = (f[1], f[2] == "1");
        foreach (string[] f in Rows("ways.tsv"))
            ways.Add(new Way(f[0], f[1], f[2], f[3] != "", f[14] == "open"));
    }

    private static IEnumerable<string[]> Rows(string name)
    {
        using Stream file = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
        using StreamReader reader = new(file);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && line[0] != '#')
                yield return line.Split('\t');
        }
    }

    /// <summary>The same scene, whatever the game added to its name.</summary>
    public static bool Same(string? one, string? other) => one != null && other != null && Plain(one).Equals(Plain(other), StringComparison.OrdinalIgnoreCase);

    private static string Plain(string scene) => scene.EndsWith("_Opt", StringComparison.OrdinalIgnoreCase) ? scene[..^4] : scene;

    /// <summary>The table's name for a scene, or null if it isn't in it.</summary>
    public static string? Known(string? scene) => scene == null ? null : scenes.Keys.FirstOrDefault(s => Same(s, scene));

    /// <summary>The key of the scene's name in the game's word list.</summary>
    public static string Word(string scene) => scenes.TryGetValue(scene, out var known) ? known.word : "";

    /// <summary>
    /// The fewest region changes from one region to another, over open walk-in ways between regions only. Null if there's
    /// none; indoors then says whether a way exists that leads through a building, a cave or a mine.
    /// </summary>
    public static List<Way>? Route(string from, string to, out bool indoors)
    {
        indoors = false;
        List<Way>? found = Search(from, to, w => w.WalkIn && scenes.TryGetValue(w.To, out var next) && next.outdoors);
        if (found == null)
            indoors = Search(from, to, _ => true) != null;
        return found;
    }

    private static List<Way>? Search(string from, string to, Func<Way, bool> allowed)
    {
        Dictionary<string, Way?> cameBy = new(StringComparer.OrdinalIgnoreCase) { [from] = null };
        Queue<string> open = new();
        open.Enqueue(from);
        while (open.Count > 0)
        {
            string at = open.Dequeue();
            if (Same(at, to))
            {
                List<Way> route = new();
                for (Way? way = cameBy[at]; way != null; way = cameBy[way.From])
                    route.Insert(0, way);
                return route;
            }
            foreach (Way way in ways)
            {
                if (way.Open && Same(way.From, at) && !cameBy.ContainsKey(way.To) && allowed(way))
                {
                    cameBy[way.To] = way;
                    open.Enqueue(way.To);
                }
            }
        }
        return null;
    }
}
