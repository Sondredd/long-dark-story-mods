using System;
using System.Collections.Generic;
using System.Diagnostics;
using Il2Cpp;
using MapMarkers;
using UnityEngine;

namespace Journeys;

/// <summary>
/// Gets a road ready to be walked: the ground under each step, checked with the same rules it was found with, and how
/// close wolves live to it. Done a little in each frame while you look at the map.
/// </summary>
internal sealed class Plan
{
    private readonly List<Spot> corners;
    private readonly RoadGround ground;
    private readonly List<Bounds> thinIce = new();
    private readonly Stopwatch watch = new();
    private readonly float radius, height, step;
    private readonly int solid;
    private int corner = 1, part;
    private float y;
    private bool walked;

    public readonly object Source;
    public readonly Trail Trail = new();
    public readonly List<HuntingGround> Grounds;
    public readonly List<float> Closeness = new(); // for each piece of road
    public readonly Vector2 Goal;
    public readonly float ShortBy;
    public float Radius => radius;
    public int Solid => solid;
    public bool Ready { get; private set; }
    public bool Ice { get; private set; }     // the road is cut off at thin ice
    public bool Story { get; private set; }   // the road is cut off before a place the story watches
    private readonly List<Journeys.Story.Watch> watched;
    public string Trouble { get; private set; } = "";
    public bool AnyWolves => Grounds.Count > 0;
    public string Scene { get; }

    public Plan(object source, List<Spot> corners, Vector2 goal, float shortBy)
    {
        (Source, this.corners, Goal, ShortBy, Scene) = (source, corners, goal, shortBy, GameManager.m_ActiveScene);
        GameObject you = GameManager.GetPlayerObject();
        CharacterController body = you.GetComponent<CharacterController>() ?? throw new InvalidOperationException("No body to move.");
        // the same numbers as in Road.cs of Map Markers
        radius = Mathf.Max(0.27f, body.radius * 0.9f);
        height = Mathf.Max(1.2f, body.height);
        step = Mathf.Clamp(body.stepOffset, 0.2f, 0.6f);
        float steep = Mathf.Clamp(body.slopeLimit, 20f, 50f); // as Map Markers 2.14.7 has it: the game's own limit and not a degree more
        float kerb = Mathf.Clamp(body.stepOffset, 0.05f, step);
        int own = you.layer;
        for (int i = 0; i < 32; i++)
        {
            if (i != own && i != vp_Layer.Player && i != vp_Layer.NPC && i != vp_Layer.Gear && !Physics.GetIgnoreLayerCollision(own, i))
                solid |= 1 << i;
        }
        var fragile = GameManager.GetIceCrackingManager()?.m_IceFallTriggers;
        for (int i = 0; fragile != null && i < fragile.Count; i++)
        {
            Collider? area = fragile[i] != null && fragile[i].isActiveAndEnabled ? fragile[i].GetComponent<Collider>() : null;
            if (area != null)
                thinIce.Add(area.bounds);
        }
        ground = new RoadGround(corners[0].X, corners[0].Z, step, steep, Look, Blocked, radius) { Narrow = Thin, Kerb = kerb }; // as Map Markers 2.14.7 has it
        y = corners[0].Y;
        Trail.Add(corners[0]);
        watched = Journeys.Story.Ahead(you.transform.position, new Vector3(corners[0].X, corners[0].Y, corners[0].Z));
        Grounds = Wolves.Grounds();
    }

    public bool Look(float x, float top, float z, float deep, out float y, out float flat)
    {
        bool any = Physics.Raycast(new Vector3(x, top, z), Vector3.down, out RaycastHit hit, deep, solid, QueryTriggerInteraction.Ignore);
        y = any ? hit.point.y : 0f;
        flat = any ? hit.normal.y : 0f;
        return any;
    }

    private bool Blocked(float x, float y, float z)
    {
        float low = y + step + radius, high = Mathf.Max(low + 0.05f, y + height - radius);
        return Physics.CheckCapsule(new Vector3(x, low, z), new Vector3(x, high, z), radius, solid, QueryTriggerInteraction.Ignore);
    }

    /// <summary>The same question for a thinner body right on the ground, as in Road.cs of Map Markers: on a slope a rail or a log could pass under the whole body.</summary>
    private bool Thin(float x, float y, float z, float thin)
    {
        float low = y + step + thin, high = Mathf.Max(low + 0.05f, y + height - thin);
        return Physics.CheckCapsule(new Vector3(x, low, z), new Vector3(x, high, z), thin, solid, QueryTriggerInteraction.Ignore);
    }

    private bool OnIce(float x, float y, float z)
    {
        foreach (Bounds b in thinIce)
        {
            if (x >= b.min.x - 1f && x <= b.max.x + 1f && z >= b.min.z - 1f && z <= b.max.z + 1f && y >= b.min.y - 1f && y <= b.max.y + 1f)
                return true;
        }
        return false;
    }

    public void Work(float milliseconds)
    {
        if (Ready)
            return;
        watch.Restart();
        long until = (long)(milliseconds * Stopwatch.Frequency / 1000f);
        while (!Ready && watch.ElapsedTicks < until)
        {
            if (!walked)
                Walk();
            else if (Closeness.Count * Hazards.Piece < Trail.Length)
            {
                int near = 0;
                Spot at = Trail.At((Closeness.Count + 0.5f) * Hazards.Piece, ref near);
                Hazards.Closest(Grounds, at.X, at.Z, out float close);
                Closeness.Add(close);
            }
            else
                Ready = true;
        }
    }

    /// <summary>One step of half a metre at most, the way the road was tried when it was found.</summary>
    private void Walk()
    {
        if (corner >= corners.Count)
        {
            walked = true;
            return;
        }
        Spot a = corners[corner - 1], b = corners[corner];
        float dx = b.X - a.X, dz = b.Z - a.Z, length = MathF.Sqrt(dx * dx + dz * dz);
        int parts = Math.Max(1, (int)MathF.Ceiling(length / 0.5f - 0.001f));
        part++;
        float x = a.X + dx * part / parts, z = a.Z + dz * part / parts;
        Spot from = Trail[Trail.Count - 1];
        if (!ground.Walk(new Step3(from.X, y, from.Z), x, z, out float next) && !Around(from, dx / MathF.Max(length, 0.001f), dz / MathF.Max(length, 0.001f), ref x, ref z, out next))
        {
            Trouble = $"the road stops being walkable at {x:0.0}, {y:0.0}, {z:0.0} (no ground {ground.NoGround}, steep {ground.TooSteep}, high {ground.TooHigh}, no room {ground.NoRoom}; there: {Standing(x, y, z)})";
            walked = true;
            return;
        }
        if (OnIce(x, next, z))
        {
            (Ice, walked) = (true, true);
            return;
        }
        if (Journeys.Story.Near(watched, x, next, z))
        {
            (Story, walked) = (true, true);
            return;
        }
        y = next;
        Trail.Add(new Spot(x, y, z));
        if (part >= parts)
            (corner, part) = (corner + 1, 0);
    }

    /// <summary>Past something that stands in the way, by a step to the side. The same rules hold for that step.</summary>
    private bool Around(Spot from, float dx, float dz, ref float x, ref float z, out float next)
    {
        foreach (float side in Sides)
        {
            float toX = x - dz * side, toZ = z + dx * side;
            if (!ground.Walk(new Step3(from.X, y, from.Z), toX, toZ, out next))
                continue;
            (x, z) = (toX, toZ);
            Sidesteps++;
            return true;
        }
        next = 0f;
        return false;
    }

    private static readonly float[] Sides = { 0.2f, -0.2f, 0.45f, -0.45f, 0.8f, -0.8f };
    private static readonly float[] Wide = { 0f, 0.45f, -0.45f, 0.9f, -0.9f };

    /// <summary>A stretch that was added by hand at the end.</summary>
    public bool Extended { get; private set; }

    /// <summary>
    /// Adds a stretch that is known to be walkable although the road search doesn't find it, such as a ridge with short
    /// drops. The turns come with their heights, and every half metre is looked at first: there must be ground within
    /// 4 m of the height that's expected, no more than 2.4 m above or below the step before, with room to stand. If
    /// one step fails, nothing is added.
    /// </summary>
    public bool Extend(IReadOnlyList<Spot> turns, out string why)
    {
        why = "";
        if (!Ready || Ice || Story || Trouble != "" || Extended || Trail.Count == 0)
        {
            why = "the road before it isn't whole";
            return false;
        }
        List<Spot> more = new();
        Spot from = Trail[Trail.Count - 1];
        float last = from.Y;
        foreach (Spot to in turns)
        {
            float dx = to.X - from.X, dz = to.Z - from.Z, length = MathF.Sqrt(dx * dx + dz * dz);
            int parts = Math.Max(1, (int)MathF.Ceiling(length / 0.5f - 0.001f));
            float nx = dx / MathF.Max(length, 0.001f), nz = dz / MathF.Max(length, 0.001f);
            for (int i = 1; i <= parts; i++)
            {
                float part = (float)i / parts, x = from.X + dx * part, z = from.Z + dz * part, expected = from.Y + (to.Y - from.Y) * part;
                bool stands = false;
                foreach (float side in Wide)
                {
                    float sx = x - nz * side, sz = z + nx * side;
                    if (!Look(sx, expected + 4f, sz, 8f, out float y, out float flat) || MathF.Abs(y - last) > 2.4f)
                        continue;
                    // on a slope you stand a little above the ground under your middle, as in Map Markers' RoadGround.Raise
                    float raise = MathF.Max(0f, (radius + 0.1f) / MathF.Max(flat, 0.3f) - radius - step);
                    if (Blocked(sx, y + raise, sz) || raise > 0f && Thin(sx, y, sz, Math.Clamp((step * flat - 0.05f) / MathF.Max(0.01f, 1f - flat), 0.15f, radius)))
                        continue;
                    (x, z, last, stands) = (sx, sz, y, true);
                    break;
                }
                if (!stands)
                {
                    why = $"no safe step at {x:0.0}, {expected:0.0}, {z:0.0}, after {more.Count} of them";
                    return false;
                }
                if (OnIce(x, last, z))
                {
                    why = "thin ice on it";
                    return false;
                }
                if (Journeys.Story.Near(watched, x, last, z))
                {
                    why = "a place the story watches on it";
                    return false;
                }
                more.Add(new Spot(x, last, z));
            }
            from = to;
        }
        foreach (Spot at in more)
            Trail.Add(at);
        while (Closeness.Count * Hazards.Piece < Trail.Length)
        {
            int near = 0;
            Spot at = Trail.At((Closeness.Count + 0.5f) * Hazards.Piece, ref near);
            Hazards.Closest(Grounds, at.X, at.Z, out float close);
            Closeness.Add(close);
        }
        Extended = true;
        return true;
    }
    public int Sidesteps { get; private set; }

    /// <summary>What stands at a spot, for the log.</summary>
    private string Standing(float x, float y, float z)
    {
        float low = y + step + radius, high = Mathf.Max(low + 0.05f, y + height - radius);
        var there = Physics.OverlapCapsule(new Vector3(x, low, z), new Vector3(x, high, z), radius, solid, QueryTriggerInteraction.Ignore);
        return there == null || there.Length == 0 ? "nothing" : $"{there[0].name}, layer {there[0].gameObject.layer}";
    }

    /// <summary>The place on the road that is next to you and that you can step to, or less than 0.</summary>
    public float Join(Vector3 feet)
    {
        for (int i = 0; i < Trail.Count && Trail.Along(i) < 12f; i++)
        {
            Spot at = Trail[i];
            float away = new Vector2(at.X - feet.x, at.Z - feet.z).magnitude;
            if (away < 0.3f || ground.Walk(new Step3(feet.x, feet.y, feet.z), at.X, at.Z, out float there) && MathF.Abs(there - at.Y) < 0.6f)
                return Trail.Along(i);
        }
        // where you stand on ground too steep to walk, Map Markers (2.14.3) starts the road at the nearest ground that
        // can be walked, within 8 m and not above you
        Spot start = Trail[0];
        if (new Vector2(start.X - feet.x, start.Z - feet.z).magnitude <= 8.5f && start.Y <= feet.y + 0.5f && start.Y >= feet.y - 6f)
            return 0f;
        return -1f;
    }
}
