using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MapMarkers;

/// <summary>
/// Whether you can walk from one spot to another, with the questions to the game's collisions kept to a minimum. Most of
/// a search goes over the same spots from several sides, and the ground at a spot doesn't change, so every spot on the
/// search's own grid is asked about once. The answers are the same as asking each time.
/// </summary>
internal sealed class RoadGround
{
    /// <summary>The first ground below a height, not further down than Deep.</summary>
    public delegate bool Ray(float x, float top, float z, float deep, out float y, out float flat);

    /// <summary>Whether something is in your way when you stand there.</summary>
    public delegate bool Body(float x, float y, float z);

    private const float Part = 0.5f; // metres between two checks; less than you're wide, so no fence slips through
    private const float Grid = 0.25f;
    private const float Above = 0.9f, Below = 1.4f;
    private const float Drop = 0.9f;   // how far down you step or scramble in one check; no more than Above, see WalkBack
    private const float Level = 0.06f; // on ground too steep to climb you still stand, cross and go down: no higher than this
    private const float Scramble = 60f; // degrees; steeper than this is a rock face

    private struct Spot
    {
        public float Top, Y, Flat; // looked down from Top and hit Y first
        public byte Room;          // 0 not asked, 1 free, 2 blocked
    }

    private readonly Dictionary<long, Spot>[] pieces = NewPieces(); // many small ones: growing one big one would stop a frame
    private readonly Ray ray;
    private readonly Body blocked;
    private readonly float startX, startZ, step, lift, flattest, sheer;

    public int NoGround, TooSteep, TooHigh, NoRoom, Asked;

    /// <param name="step">how high a step you can take</param>
    /// <param name="steep">the steepest slope you walk up, in degrees</param>
    public RoadGround(float startX, float startZ, float step, float steep, Ray ray, Body blocked)
    {
        (this.startX, this.startZ, this.step, this.ray, this.blocked) = (startX, startZ, step, ray, blocked);
        lift = MathF.Tan(steep * MathF.PI / 180f);
        flattest = MathF.Cos(steep * MathF.PI / 180f);
        sheer = MathF.Cos(MathF.Max(steep, Scramble) * MathF.PI / 180f);
    }

    private static Dictionary<long, Spot>[] NewPieces()
    {
        var all = new Dictionary<long, Spot>[64];
        for (int i = 0; i < all.Length; i++)
            all[i] = new Dictionary<long, Spot>(256);
        return all;
    }

    /// <summary>
    /// A number for each place. Multiplied, because a dictionary mixes the two halves of a long with xor: without it,
    /// places along a diagonal all land in the same drawer and a long search spends most of its time in there.
    /// </summary>
    internal static long Key(int column, int line) => unchecked(((long)column << 32 | (uint)line) * -7046029254386353131L);

    private Dictionary<long, Spot> Known(int column, int line) => pieces[((column >> 4) * 7 + (line >> 4) * 13) & 63];

    /// <summary>How much a slope rises for each metre, from how flat it is (1 is level).</summary>
    private static float Climb(float flat) => flat <= 0.01f ? 100f : MathF.Sqrt(MathF.Max(0f, 1f - flat * flat)) / flat;

    /// <summary>How flat the ground is at a spot you stand on. Level if nothing is found, which is the careful answer.</summary>
    private float FlatAt(float x, float y, float z)
    {
        float gridX = (x - startX) / Grid, gridZ = (z - startZ) / Grid;
        int column = (int)MathF.Round(gridX), line = (int)MathF.Round(gridZ);
        if (MathF.Abs(gridX - column) < 0.02f && MathF.Abs(gridZ - line) < 0.02f && Known(column, line).TryGetValue(Key(column, line), out Spot spot)
            && spot.Top != float.MinValue && MathF.Abs(spot.Y - y) < 0.05f)
            return spot.Flat;
        Asked++;
        return ray(x, y + Above, z, Above + Below, out float ground, out float flat) && MathF.Abs(ground - y) < 0.05f ? flat : 1f;
    }

    /// <summary>Whether the ground you stand on there is too steep to climb. You'd cross it or go down it, at some risk.</summary>
    public bool Steep(Step3 at) => FlatAt(at.X, at.Y, at.Z) < flattest;

    /// <summary>
    /// One piece of the way, as you'd walk it: ground all along, and room for you. Up is only walked where the ground
    /// isn't too steep. Level and down also go over steeper ground and off a ledge, as the game lets you, so a way that
    /// can be walked one way can't always be walked back.
    /// </summary>
    public bool Walk(Step3 from, float toX, float toZ, out float y) => Go(from, toX, toZ, out y, false);

    /// <summary>The same piece looked at from its end: whether you could come from there to here.</summary>
    public bool WalkBack(Step3 from, float toX, float toZ, out float y) => Go(from, toX, toZ, out y, true);

    private bool Go(Step3 from, float toX, float toZ, out float y, bool back)
    {
        y = from.Y;
        float dx = toX - from.X, dz = toZ - from.Z, length = MathF.Sqrt(dx * dx + dz * dz);
        int parts = Math.Max(1, (int)MathF.Ceiling(length / Part - 0.001f));
        float highest = MathF.Max(step, lift * length / parts);
        float before = -1f; // how flat the ground was at the spot before; not asked until it matters
        for (int i = 1; i <= parts; i++)
        {
            float last = y;
            float x = from.X + dx * i / parts, z = from.Z + dz * i / parts;
            float gridX = (x - startX) / Grid, gridZ = (z - startZ) / Grid;
            int column = (int)MathF.Round(gridX), line = (int)MathF.Round(gridZ);
            bool on = MathF.Abs(gridX - column) < 0.02f && MathF.Abs(gridZ - line) < 0.02f;
            Spot own = default;
            bool there = false;
            ref Spot spot = ref own;
            if (on)
            {
                spot = ref CollectionsMarshal.GetValueRefOrAddDefault(Known(column, line), Key(column, line), out there);
                if (!there)
                    spot.Top = float.MinValue;
            }
            else
                spot.Top = float.MinValue;

            float top = y + Above;
            if (top > spot.Top || spot.Y > top) // looking from lower down, but still above what was hit, hits the same
            {
                Asked++;
                if (!ray(x, top, z, Above + Below, out float ground, out float flat))
                {
                    NoGround++;
                    return false;
                }
                if (ground != spot.Y || spot.Top == float.MinValue)
                    spot.Room = 0;
                (spot.Top, spot.Y, spot.Flat) = (top, ground, flat);
            }
            else if (spot.Y < y - Below)
            {
                NoGround++;
                return false;
            }
            if (spot.Flat < sheer)
            {
                TooSteep++;
                return false;
            }
            float up = back ? y - spot.Y : spot.Y - y; // the way you'd really walk it
            if (up > highest || up < -Drop)
            {
                TooHigh++;
                return false;
            }
            float flatHere = spot.Flat;
            if (up > Level)
            {
                if (before < 0f)
                    before = FlatAt(from.X + dx * (i - 1) / parts, last, from.Z + dz * (i - 1) / parts);
                if (MathF.Min(before, flatHere) < flattest)
                {
                    TooSteep++;
                    return false;
                }
                // More than a step is only walked up on a slope. Flat ground above and below means a ledge: a deck, a kerb,
                // a crate, a flat rock.
                if (up > step && up > Climb(MathF.Min(before, flatHere)) * (length / parts) * 1.2f + 0.03f)
                {
                    TooHigh++;
                    return false;
                }
            }
            before = flatHere;
            y = spot.Y;
            if (spot.Room == 0)
            {
                Asked++;
                spot.Room = blocked(x, y, z) ? (byte)2 : (byte)1;
            }
            if (spot.Room == 2)
            {
                NoRoom++;
                return false;
            }
        }
        return true;
    }
}
