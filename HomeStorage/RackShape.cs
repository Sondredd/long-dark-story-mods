using System;
using System.Collections.Generic;
using System.Numerics;

namespace HomeStorage;

/// <summary>A place on a rack where one thing can hang.</summary>
internal sealed record RackSlot(Vector3 At, float Width, bool Low);

/// <summary>One part of a rack, all in one material. Plain numbers only, so the shape can be drawn outside the game too.</summary>
internal sealed class RackPart
{
    public readonly List<Vector3> Points = new();
    public readonly List<Vector3> Normals = new();
    public readonly List<Vector2> Uv = new();
    public readonly List<int> Triangles = new();
}

/// <summary>
/// Where a pole that lies across the rack runs, bends included. Things that hang on it follow it.
/// </summary>
internal sealed class RackRail
{
    private readonly List<(Vector3 at, float thick)> spots;

    public RackRail(List<(Vector3 at, float thick)> spots) => this.spots = spots;

    public (Vector3 at, float thick) At(float x)
    {
        int i = 1;
        while (i < spots.Count - 1 && spots[i].at.X < x)
            i++;
        (Vector3 a, float ta) = spots[i - 1];
        (Vector3 b, float tb) = spots[i];
        float t = Math.Clamp((x - a.X) / (b.X - a.X), 0f, 1f);
        return (Vector3.Lerp(a, b, t), ta + (tb - ta) * t);
    }
}

/// <summary>
/// Builds the racks out of poles and lashings. The pictures come from the game's own bow and cured leather, so
/// nothing of the game is carried along here: these are only the spots on those pictures.
/// </summary>
internal sealed class RackShape
{
    // Spots on the picture of the game's bow, which is a sapling with its bark still on and shaved flat on one side.
    // Left, bottom, right, top. The bark goes once around the pole and the shaved strip runs along it.
    private static readonly Vector4[] Bark = { new(0.004f, 0.02f, 0.200f, 0.97f), new(0.722f, 0.03f, 0.940f, 0.94f) };
    private static readonly Vector4 Rings = new(0.4656f, 0.3556f, 0.029f, 0.029f); // the cut end: middle and size
    private static readonly Vector4 Strap = new(0.015f, 0.69f, 0.115f, 0.83f); // light spot on the game's cured leather

    // The places for meat are written out, because a saved game knows what hangs by exactly these.
    private static readonly float[] TopLoops = { -0.35556f, 0.01736f, 0.35839f };
    private static readonly float[] FrontLoops = { -0.3694f, -0.01277f, 0.34166f };
    private static readonly float[] BackLoops = { -0.34194f, 0.00062f, 0.35529f };

    public readonly RackPart Wood = new();
    public readonly RackPart Ties = new();
    public readonly List<RackSlot> Slots = new();

    /// <summary>For each place, the pole it hangs on.</summary>
    public readonly List<RackRail> Rails = new();
    private readonly Random dice;

    private RackShape(int seed) => dice = new Random(seed);

    private float Roll(float size) => ((float)dice.NextDouble() * 2f - 1f) * size;

    /// <summary>Two pairs of crossed poles with one long pole on top, and a low rail in front for guts.</summary>
    public static RackShape HidePoles()
    {
        const float wide = 1.9f, high = 1.55f, spread = 0.42f, up = 0.36f;
        RackShape s = new(11);
        RackRail top = s.Trestle(wide, high, spread, up);
        Vector3 rail = OnLeg(high, spread, up, 1);
        RackRail low = s.Rail(new Vector3(-1.05f, rail.Y - 0.004f, rail.Z), new Vector3(1.02f, rail.Y + 0.008f, rail.Z), 0.021f, 0.014f, wide, 0.02f, 0.93f);
        s.TieLegs(wide, high, spread, up, 1);
        foreach (float x in new[] { -0.44f, 0.44f })
            s.AddSlot(new RackSlot(new Vector3(x, 1.625f, 0f), 0.84f, false), top);
        for (int i = 0; i < 4; i++)
            s.AddSlot(new RackSlot(new Vector3(-0.6f + 0.4f * i, 0.576f, rail.Z), 0.26f, true), low);
        return s;
    }

    /// <summary>The same trestle, smaller, with three rails and loops for meat.</summary>
    public static RackShape MeatPoles()
    {
        const float wide = 1.25f, high = 1.42f, spread = 0.40f, up = 0.55f;
        RackShape s = new(5);
        s.Loops(s.Trestle(wide, high, spread, up), TopLoops, 1.4f, 0f);
        foreach (int side in new[] { 1, -1 })
        {
            Vector3 rail = OnLeg(high, spread, up, side);
            RackRail low = s.Rail(new Vector3(-0.72f, rail.Y, rail.Z), new Vector3(0.70f, rail.Y - 0.008f, rail.Z), 0.020f, 0.013f, wide, side * 0.02f, side > 0 ? 0.06f : 0.95f);
            s.TieLegs(wide, high, spread, up, side);
            s.Loops(low, side > 0 ? FrontLoops : BackLoops, 0.706f, rail.Z);
        }
        return s;
    }

    private void AddSlot(RackSlot slot, RackRail rail)
    {
        Slots.Add(slot);
        Rails.Add(rail);
    }

    private RackRail Trestle(float wide, float high, float spread, float tied)
    {
        foreach (int end in new[] { -1, 1 })
        {
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 foot = new(end * wide / 2f + side * 0.02f + Roll(0.02f), 0f, side * spread);
                Vector3 cross = new(end * wide / 2f + side * 0.02f, high, 0f);
                float over = 0.10f + Roll(0.025f), joint = 1f / (1f + over);
                // straight where it's tied, crooked in between
                Pole(foot, cross + (cross - foot) * over, 0.029f, 0.018f, 0.020f, new[] { tied * joint, joint }, 0.62f + Roll(0.15f), 0.18f + Roll(0.08f));
            }
            Tie(new Vector3(end * wide / 2f, high + 0.01f, 0f), Vector3.UnitX, 0.054f);
        }
        float top = high + 0.055f;
        return Rail(new Vector3(-wide / 2f - 0.19f, top, 0.004f), new Vector3(wide / 2f + 0.17f, top + 0.006f, -0.004f), 0.028f, 0.020f, wide, 0f, 0.035f, 0.965f);
    }

    /// <summary>A pole from left to right that is tied to the legs at both ends.</summary>
    private RackRail Rail(Vector3 from, Vector3 to, float thick, float thin, float wide, float shift, params float[] stubs)
    {
        float length = to.X - from.X;
        return new RackRail(Pole(from, to, thick, thin, 0.011f, new[] { (-wide / 2f + shift - from.X) / length, (wide / 2f + shift - from.X) / length }, stubs));
    }

    /// <summary>The spot on the outside of a leg, that far up.</summary>
    private static Vector3 OnLeg(float high, float spread, float up, int side) =>
        new(0f, high * up, side * (spread * (1f - up) + 0.036f));

    private void TieLegs(float wide, float high, float spread, float up, int side)
    {
        Vector3 at = OnLeg(high, spread, up, side);
        foreach (int end in new[] { -1, 1 })
            Tie(new Vector3(end * wide / 2f + side * 0.02f, at.Y, at.Z - side * 0.018f), Vector3.UnitX, 0.043f);
    }

    /// <summary>Three leather loops on a rail, each with a place for meat under it.</summary>
    private void Loops(RackRail rail, float[] places, float y, float z)
    {
        foreach (float x in places)
        {
            Vector3 at = rail.At(x).at;
            Vector3 axis = Vector3.Normalize(new Vector3(1f, Roll(0.12f), Roll(0.35f)));
            Ring(new Vector3(x, at.Y - 0.030f, at.Z), axis, 0.027f, 0.058f, 0.0048f);
            Ring(new Vector3(x + 0.009f, at.Y - 0.002f, at.Z), Vector3.Normalize(Vector3.UnitX + new Vector3(0f, Roll(0.2f), Roll(0.2f))), 0.027f, 0.027f, 0.0048f); // once more around the pole
            AddSlot(new RackSlot(new Vector3(x, y, z), 0.3f, false), rail);
        }
    }

    /// <summary>A leather strap wound around a joint by hand: a few turns one way, a few the other, and two loose ends.</summary>
    private void Tie(Vector3 at, Vector3 along, float size)
    {
        for (int i = 0; i < 7; i++)
        {
            Vector3 tilt = Vector3.Normalize(along + new Vector3(0f, (i % 2 == 0 ? 0.75f : -0.75f) + Roll(0.16f), Roll(0.22f)));
            Ring(at + along * ((i - 3f) * 0.0085f + Roll(0.003f)), tilt, size + Roll(0.004f), size + Roll(0.004f), 0.0066f);
        }
        for (int i = 0; i < 2; i++)
        {
            Vector3 start = at + along * (i == 0 ? -0.018f : 0.02f) + new Vector3(0f, -size * 0.55f, size * 0.85f);
            Vector3 fall = new(Roll(0.025f), -0.055f - MathF.Abs(Roll(0.035f)), 0.008f + Roll(0.008f));
            List<Vector3> line = new();
            for (int j = 0; j <= 5; j++)
            {
                float t = j / 5f;
                line.Add(start + fall * t + new Vector3(MathF.Sin(t * 4f) * 0.006f, 0f, MathF.Sin(t * MathF.PI) * 0.008f));
            }
            Twine(line, new Vector3(0f, 0f, 1f), 0.0050f, false);
        }
    }

    private void Ring(Vector3 at, Vector3 axis, float side, float up, float thick)
    {
        Vector3 v = Vector3.Normalize(Vector3.UnitY - axis * Vector3.Dot(axis, Vector3.UnitY)), u = Vector3.Cross(v, axis);
        const int around = 18;
        float lean = Roll(0.0025f), turn = Roll(3f);
        List<Vector3> line = new();
        for (int i = 0; i < around; i++)
        {
            float a = i * MathF.Tau / around, loose = 1f + 0.035f * MathF.Sin(2f * a + turn) + Roll(0.012f);
            line.Add(at + u * (MathF.Cos(a) * side * loose) + v * (MathF.Sin(a) * up * loose) + axis * (lean * MathF.Sin(3f * a + turn)));
        }
        line.Add(line[0]);
        Twine(line, axis, thick, true);
    }

    /// <summary>A flat strap along a line, wider here and narrower there. It lies flat across the given direction.</summary>
    private void Twine(List<Vector3> line, Vector3 aside, float thick, bool closed)
    {
        const int edge = 8;
        int first = Ties.Points.Count, last = line.Count - 1;
        float before = 0f, start = 0.5f + Roll(0.5f), firstThick = 0f;
        for (int i = 0; i <= last; i++)
        {
            Vector3 way = Vector3.Normalize(line[closed ? (i + 1) % last : Math.Min(i + 1, last)] - line[closed ? (i + last - 1) % last : Math.Max(i - 1, 0)]);
            Vector3 u = Vector3.Normalize(Vector3.Cross(way, aside)), v = Vector3.Cross(u, way);
            float here = thick * (1f + Roll(0.16f));
            if (i == 0)
                firstThick = here;
            else if (i == last)
                here = closed ? firstThick : thick * 0.55f;
            if (i > 0)
                before += Vector3.Distance(line[i], line[i - 1]);
            for (int j = 0; j <= edge; j++)
            {
                float b = j * MathF.Tau / edge;
                Vector3 n = u * MathF.Cos(b) + v * MathF.Sin(b) * 0.42f; // flat, so it mostly faces out
                Vector3 edgeAt = (u * MathF.Cos(b) * 0.42f + v * MathF.Sin(b)) * here;
                Add(Ties, line[i] + edgeAt, n, Strap, MathF.Abs((float)j / edge * 2f - 1f), Fold(start + before * 3.2f + MathF.Abs((float)j / edge * 2f - 1f) * 0.05f));
            }
        }
        Join(Ties, first, last, edge);
    }

    /// <summary>Back and forth between 0 and 1, so that a long line stays on its part of the picture.</summary>
    private static float Fold(float t)
    {
        t -= MathF.Floor(t / 2f) * 2f;
        return t > 1f ? 2f - t : t;
    }

    /// <summary>
    /// A cut branch: thinner at one end, crooked, with knots and the stubs of cut twigs. It's straight at the given
    /// joints (0 to 1 along it), so that the lashings sit right. Returns its middle line.
    /// </summary>
    private List<(Vector3 at, float thick)> Pole(Vector3 from, Vector3 to, float thick, float thin, float bend, float[] joints, params float[] stubs)
    {
        float length = Vector3.Distance(from, to);
        Vector3 axis = Vector3.Normalize(to - from);
        Vector3 u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) > 0.7f ? Vector3.UnitX : Vector3.UnitY)), v = Vector3.Cross(axis, u);
        const int around = 9, rings = 26, bends = 6;
        float turn = Roll(MathF.PI), shift = MathF.Abs(Roll(1f));
        Vector4 bark = Bark[dice.Next(Bark.Length)];
        Vector2[] off = new Vector2[bends + 3];
        for (int k = 0; k < off.Length; k++)
        {
            float t = (k - 1f) / bends, near = 1f;
            foreach (float joint in joints)
                near = MathF.Min(near, MathF.Abs(t - joint) / 0.2f);
            // now to one side, now to the other: a branch, not a wave
            float a = Roll(MathF.PI);
            off[k] = new Vector2(MathF.Cos(a), MathF.Sin(a)) * bend * (0.55f + 0.45f * MathF.Abs(Roll(1f))) * near;
        }
        (float t, float a, float size)[] knots = new (float, float, float)[4];
        for (int k = 0; k < knots.Length; k++)
            knots[k] = ((k + 0.5f + Roll(0.35f)) / knots.Length, Roll(MathF.PI), 0.10f + MathF.Abs(Roll(0.14f)));
        float[] flutes = new float[around], swell = new float[bends + 3];
        for (int j = 0; j < around; j++)
            flutes[j] = 1f + Roll(0.07f);
        for (int k = 0; k < swell.Length; k++)
            swell[k] = 1f + Roll(0.13f);

        List<(Vector3 at, float thick)> line = new();
        int first = Wood.Points.Count;
        float Size(float t) => (thick + (thin - thick) * t) * Smooth(swell, t * bends);
        Vector3 Middle(float t) => from + (to - from) * t + u * Smooth(off, t * bends, false) + v * Smooth(off, t * bends, true);
        for (int i = 0; i <= rings; i++)
        {
            float t = (float)i / rings, size = Size(t);
            Vector3 middle = Middle(t);
            line.Add((middle, size));
            for (int j = 0; j <= around; j++)
            {
                float a = (j % around) * MathF.Tau / around + turn, bump = 0f;
                foreach ((float kt, float ka, float ks) in knots)
                {
                    float dt = (t - kt) / 0.028f, da = MathF.IEEERemainder(a - ka, MathF.Tau) / 0.9f;
                    bump += ks * 1.6f * MathF.Exp(-dt * dt - da * da) + ks * 0.5f * MathF.Exp(-dt * dt);
                }
                Vector3 n = u * MathF.Cos(a) + v * MathF.Sin(a);
                Add(Wood, middle + n * size * (flutes[j % around] + bump), n, bark, (float)j / around, Fold(shift + t * length * 0.75f));
            }
        }
        Join(Wood, first, rings, around);
        End(line[0].at, -axis, u, v, line[0].thick, turn, around, flutes);
        End(line[rings].at, axis, u, v, line[rings].thick, turn, around, flutes);
        foreach (float t in stubs)
            Stub(Middle(t), axis, u, v, Size(t));
        return line;
    }

    /// <summary>What's left of a twig that was cut off, leaning towards the thin end.</summary>
    private void Stub(Vector3 at, Vector3 axis, Vector3 u, Vector3 v, float size)
    {
        float a = Roll(MathF.PI), length = 0.026f + MathF.Abs(Roll(0.022f)), thick = size * 0.46f;
        Vector3 aside = u * MathF.Cos(a) + v * MathF.Sin(a), way = Vector3.Normalize(aside + axis * 0.75f);
        Vector3 su = Vector3.Normalize(Vector3.Cross(way, axis)), sv = Vector3.Cross(way, su);
        const int around = 7;
        float[] flutes = new float[around];
        for (int j = 0; j < around; j++)
            flutes[j] = 1f + Roll(0.08f);
        int first = Wood.Points.Count;
        Vector3 from = at + aside * size * 0.3f, to = at + aside * size * 0.8f + way * length;
        for (int i = 0; i <= 2; i++)
        {
            float t = i / 2f, wide = thick * (i == 0 ? 1.5f : i == 1 ? 1.05f : 0.9f);
            for (int j = 0; j <= around; j++)
            {
                float b = (j % around) * MathF.Tau / around;
                Vector3 n = su * MathF.Cos(b) + sv * MathF.Sin(b);
                Add(Wood, Vector3.Lerp(from, to, t) + n * wide * flutes[j % around], n, Bark[0], 0.05f + 0.2f * MathF.Abs((float)j / around * 2f - 1f), 0.8f + t * 0.06f);
            }
        }
        Join(Wood, first, 2, around);
        End(to, way, su, sv, thick * 0.9f, 0f, around, flutes);
    }

    /// <summary>A soft curve through values one step apart. The first value lies one step before 0.</summary>
    private static float Smooth(float[] values, float t)
    {
        int i = Math.Clamp((int)t, 0, values.Length - 4);
        float f = t - i, a = values[i], b = values[i + 1], c = values[i + 2], d = values[i + 3];
        return b + 0.5f * f * (c - a + f * (2f * a - 5f * b + 4f * c - d + f * (3f * (b - c) + d - a)));
    }

    private static float Smooth(Vector2[] values, float t, bool second)
    {
        float[] one = new float[values.Length];
        for (int i = 0; i < one.Length; i++)
            one[i] = second ? values[i].Y : values[i].X;
        return Smooth(one, t);
    }

    private void End(Vector3 at, Vector3 facing, Vector3 u, Vector3 v, float size, float turn, int around, float[] knots)
    {
        int first = Wood.Points.Count;
        Add(Wood, at, facing, Vector4.Zero, 0f, 0f);
        Wood.Uv[first] = new Vector2(Rings.X, Rings.Y);
        for (int j = 0; j <= around; j++)
        {
            float a = (j % around) * MathF.Tau / around + turn;
            Vector2 way = new(MathF.Cos(a), MathF.Sin(a));
            Add(Wood, at + (u * way.X + v * way.Y) * size * knots[j % around], facing, Vector4.Zero, 0f, 0f);
            Wood.Uv[^1] = new Vector2(Rings.X + Rings.Z * way.X, Rings.Y + Rings.W * way.Y);
        }
        for (int j = 1; j <= around; j++)
            Triangle(Wood, first, first + j, first + j + 1);
    }

    private static void Add(RackPart part, Vector3 at, Vector3 normal, Vector4 picture, float u, float v)
    {
        part.Points.Add(at);
        part.Normals.Add(Vector3.Normalize(normal));
        part.Uv.Add(new Vector2(picture.X + (picture.Z - picture.X) * u, picture.Y + (picture.W - picture.Y) * v));
    }

    private static void Join(RackPart part, int first, int rows, int columns)
    {
        for (int i = 0; i < rows; i++)
        {
            for (int j = 0; j < columns; j++)
            {
                int a = first + i * (columns + 1) + j, b = a + columns + 1;
                Triangle(part, a, a + 1, b);
                Triangle(part, a + 1, b + 1, b);
            }
        }
    }

    /// <summary>Turned so that it faces the way its corners do. The game shows the side on which the corners run clockwise.</summary>
    private static void Triangle(RackPart part, int a, int b, int c)
    {
        Vector3 face = Vector3.Cross(part.Points[b] - part.Points[a], part.Points[c] - part.Points[a]);
        bool outward = Vector3.Dot(face, part.Normals[a] + part.Normals[b] + part.Normals[c]) >= 0f;
        part.Triangles.Add(a);
        part.Triangles.Add(outward ? b : c);
        part.Triangles.Add(outward ? c : b);
    }

    /// <summary>
    /// Cuts every triangle into four. The game's hides are made of large ones, which would go straight through the pole.
    /// </summary>
    private static void Refine(List<Vector3> points, List<Vector2> uv, List<int> triangles)
    {
        Dictionary<(int, int), int> middles = new();
        int Middle(int a, int b)
        {
            (int, int) edge = a < b ? (a, b) : (b, a);
            if (middles.TryGetValue(edge, out int known))
                return known;
            points.Add((points[a] + points[b]) / 2f);
            uv.Add((uv[a] + uv[b]) / 2f);
            return middles[edge] = points.Count - 1;
        }

        int[] old = triangles.ToArray();
        triangles.Clear();
        for (int i = 0; i < old.Length; i += 3)
        {
            int a = old[i], b = old[i + 1], c = old[i + 2], ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
            triangles.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
        }
    }

    private const int Creases = 5; // on each side of the pole's top

    /// <summary>
    /// Bends a flat hide or gut over the pole at a place. Flat: x across, y up, z along. The result is measured from
    /// the place. The far end of the flat thing hangs in front.
    /// </summary>
    public List<Vector3> Hang(List<Vector3> points, List<Vector2> uv, List<int> triangles, int slot, float middle, float scale, bool wide)
    {
        Refine(points, uv, triangles);
        Refine(points, uv, triangles);
        // extra corners in straight lines along the pole, or the fold would be a row of bumps
        float quarter = 0.030f * MathF.PI / 2f / scale;
        for (int i = -Creases - 1; i <= Creases + 1; i++)
            Cut(points, uv, triangles, middle + quarter * i / Creases);

        Vector3 place = wide ? new Vector3(0f, Slots[slot].At.Y, Slots[slot].At.Z) : Slots[slot].At;
        List<Vector3> hanging = new(points.Count);
        foreach (Vector3 p in points)
            hanging.Add(Drape(p, middle, scale, Rails[slot], place));
        return hanging;
    }

    /// <summary>Splits every triangle that a straight line along the pole runs through.</summary>
    private static void Cut(List<Vector3> points, List<Vector2> uv, List<int> triangles, float at)
    {
        const float close = 0.0008f;
        Dictionary<(int, int), int> cuts = new();
        int Between(int a, int b)
        {
            (int, int) edge = a < b ? (a, b) : (b, a);
            if (cuts.TryGetValue(edge, out int known))
                return known;
            float t = (at - points[edge.Item1].Z) / (points[edge.Item2].Z - points[edge.Item1].Z);
            points.Add(Vector3.Lerp(points[edge.Item1], points[edge.Item2], t));
            uv.Add(Vector2.Lerp(uv[edge.Item1], uv[edge.Item2], t));
            return cuts[edge] = points.Count - 1;
        }
        int Side(int i) => points[i].Z > at + close ? 1 : points[i].Z < at - close ? -1 : 0;

        int[] old = triangles.ToArray();
        triangles.Clear();
        for (int i = 0; i < old.Length; i += 3)
        {
            int a = old[i], b = old[i + 1], c = old[i + 2];
            int sa = Side(a), sb = Side(b), sc = Side(c);
            if (sa * sb >= 0 && sb * sc >= 0 && sc * sa >= 0)
            {
                triangles.AddRange(new[] { a, b, c });
                continue;
            }
            // turn it so that the corner alone on its side, or the one on the line, comes first
            for (int turn = 0; turn < 2 && !(sa == 0 || (sa != sb && sa != sc && sb != 0 && sc != 0)); turn++)
                (a, b, c, sa, sb, sc) = (b, c, a, sb, sc, sa);
            if (sa == 0)
            {
                int bc = Between(b, c);
                triangles.AddRange(new[] { a, b, bc, a, bc, c });
            }
            else
            {
                int ab = Between(a, b), ca = Between(c, a);
                triangles.AddRange(new[] { a, ab, ca, ab, b, c, ab, c, ca });
            }
        }
    }

    private static Vector3 Drape(Vector3 flat, float middle, float scale, RackRail rail, Vector3 place)
    {
        float along = (middle - flat.Z) * scale, across = -flat.X * scale, side = along < 0f ? -1f : 1f, way = MathF.Abs(along);
        (Vector3 pole, float thick) = rail.At(place.X + across);
        float round = MathF.Max(thick * 1.10f, 0.017f), quarter = round * MathF.PI / 2f;
        float fur = Math.Clamp(flat.Y * scale * 0.5f, 0f, 0.03f);
        // stretched thin over the pole, and its own thickness again further down
        float off = 0.004f + fur * (0.12f + 0.88f * Math.Clamp((way - quarter) / 0.12f, 0f, 1f)) + (flat.Y > 0.004f ? 0.002f : 0f);
        Vector3 at = new Vector3(place.X + across, pole.Y, pole.Z) - place;
        if (way <= quarter)
        {
            float a = way / round;
            return at + new Vector3(0f, (round + off) * MathF.Cos(a), side * (round + off) * MathF.Sin(a));
        }
        float down = way - quarter, ripple = 0.014f * MathF.Sin(across * 9f + side) * MathF.Min(1f, down * 3f);
        return at + new Vector3(-across * 0.06f * MathF.Min(1f, down), -down, side * (round + off + ripple + down * 0.03f));
    }
}
