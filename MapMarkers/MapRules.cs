using System;

namespace MapMarkers;

/// <summary>Decides which places may be put on the map before you find them yourself.</summary>
public static class MapRules
{
    // the kinds of icon the game uses for places; another kind marks loot, plants and animals
    private const int BigIcon = 0;
    private const int SmallIcon = 1;
    private const int AreaName = 2;

    /// <summary>Parts of the game's own names that mean hidden places, loot, collectibles, or things the story shows you later.</summary>
    private static readonly string[] Hidden =
    {
        "cave", "hatch", "cache", "secret", "hideout", "vista", "polaroid", "mission", "waypoint", "container",
        "talltales", "steamtunnel", "prison", "corpse", "vehicle", "gameplay_climb", "rope"
    };

    public static bool IsPlainPlace(int iconType, string? name, string? sprite, bool needsInteraction)
    {
        if (iconType is not (BigIcon or SmallIcon or AreaName) || needsInteraction || string.IsNullOrEmpty(name))
            return false;

        foreach (string part in Hidden)
        {
            if (name.Contains(part, StringComparison.OrdinalIgnoreCase) || (sprite ?? "").Contains(part, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }
}
