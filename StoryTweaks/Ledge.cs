using System;

namespace StoryTweaks;

/// <summary>
/// Whether the ground in front of you breaks off so far that you'd fall and get hurt. It goes along the ground in small
/// steps, so a slope is a slope however far it looks ahead: only what goes down steeper than a slide counts as a fall.
/// Used on a road of Map Markers, whose own rules let you walk up to 45 degrees, go down up to 60 and step off low
/// ledges (0.9 m in half a metre). All of that is let through here.
/// </summary>
internal static class Ledge
{
    /// <summary>The ground below a point, not further down than "deep".</summary>
    public delegate bool Below(float along, float top, float deep, out float ground);

    /// <summary>Whether something stands in the way between two points at the same height.</summary>
    public delegate bool Wall(float along, float height, float length);

    public const float Part = 0.25f;   // metres between two looks at the ground
    private const float Slide = 1.75f; // metres down for each metre ahead: a bit over 60 degrees, where Map Markers' roads end
    private const float Chest = 0.7f;  // what's higher than this above the ground is a wall

    /// <param name="feet">the height you stand at</param>
    /// <param name="far">how many metres ahead to look</param>
    /// <param name="hurts">how deep a fall may be</param>
    public static bool Ahead(float feet, float far, float hurts, Below below, Wall wall)
    {
        if (!below(0f, feet + Chest, Chest + hurts, out float ground))
            return true;
        float fallen = 0f;
        for (float at = Part; at <= far + 0.01f; at += Part)
        {
            // a little past the next look, so that one never starts inside a wall, where it would find no ground
            if (wall(at - Part, ground + Chest, Part + 0.1f))
                return false; // you don't get any further than this
            if (!below(at, ground + Chest, Chest + hurts, out float next))
                return true;
            float down = ground - next;
            fallen = down > Slide * Part ? fallen + down : 0f;
            if (fallen >= hurts)
                return true;
            ground = next;
        }
        return false;
    }
}
