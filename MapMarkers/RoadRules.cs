using System;
using System.Collections.Generic;

namespace MapMarkers;

internal readonly record struct Step3(float X, float Y, float Z);

/// <summary>
/// Looks for a walkable road, a small piece at a time. It knows nothing of the game: Walk says whether you can get from
/// one spot to a spot next to it and at what height you arrive, so a cave under a hill or a bridge over a river are
/// simply other heights at the same place.
///
/// It looks from both ends. The look from the goal notices early when the goal is closed in (a roof, a ledge, the inside
/// of a rock) and moves the goal to the nearest ground that isn't. Where the two looks meet, the second half is walked
/// once more in your direction, and that's the road. Both go in steps of two metres, and in steps of half a metre where
/// something is in the way, so a gate or a gap between two trees isn't missed.
/// </summary>
internal sealed class RoadSearch
{
    public delegate bool Walk(Step3 from, float toX, float toZ, out float y);

    public const float Cell = 2f;
    private const int Coarse = 4;              // small steps in a big one
    private const float Small = Cell / Coarse;
    private const float Floor = 1.6f;          // spots closer than this above each other are the same floor
    private const float Greed = 2f;            // much faster; the road is made straight afterwards
    private const float Squeeze = 25f;         // metres of detour that are tried before a narrow gap
    private const int Along = 8;               // small steps next to something in the way
    private const int Alone = 400;             // spots you look at before the goal's end joins in; enough for most roads
    private const int Tries = 6;               // how often the two halves may turn out not to fit
    private const int Widest = 20;             // big steps from the goal to look for better ground
    private const int Most = 400000;

    private sealed class Node
    {
        public Step3 At;
        public int Column, Line, Small;
        public float Cost;
        public Node? From;
        public Node? Other; // another floor at the same place
        public bool Done;
        public bool Big => (Column & (Coarse - 1)) == 0 && (Line & (Coarse - 1)) == 0;
    }

    /// <summary>What has been seen from one end.</summary>
    private sealed class Side
    {
        private readonly Dictionary<long, Node>[] parts = new Dictionary<long, Node>[64]; // see RoadGround
        public PriorityQueue<Node, float> Open = new();
        public float AimX, AimZ;
        public int Looked;

        public float Left(Step3 at) => MathF.Sqrt((at.X - AimX) * (at.X - AimX) + (at.Z - AimZ) * (at.Z - AimZ));

        private static int Part(int column, int line) => ((column >> 5) * 7 + (line >> 5) * 13) & 63;

        /// <summary>The floors seen at a place, linked by Other.</summary>
        public Node? First(int column, int line) => parts[Part(column, line)]?.GetValueOrDefault(RoadGround.Key(column, line));

        public Node? At(int column, int line, float y)
        {
            Node? node = First(column, line);
            while (node != null && MathF.Abs(node.At.Y - y) >= Floor)
                node = node.Other;
            return node;
        }

        public Node Add(int column, int line, Step3 at, float cost)
        {
            Node node = new() { Column = column, Line = line, At = at, Cost = cost };
            Dictionary<long, Node> part = parts[Part(column, line)] ??= new Dictionary<long, Node>();
            part.TryGetValue(RoadGround.Key(column, line), out node.Other);
            part[RoadGround.Key(column, line)] = node;
            return node;
        }

        public void Aim(float x, float z)
        {
            (AimX, AimZ) = (x, z);
            if (Open.Count > 3000)
                return; // sorting them anew takes too long for one frame, and the order still does: it's a move of a few metres
            PriorityQueue<Node, float> again = new();
            foreach ((Node node, float _) in Open.UnorderedItems)
            {
                if (!node.Done)
                    again.Enqueue(node, node.Cost + Left(node.At) * Greed);
            }
            Open = again;
        }
    }

    private static readonly (int x, int z, float length)[] Ways =
        { (1, 0, 1f), (-1, 0, 1f), (0, 1, 1f), (0, -1, 1f), (1, 1, 1.4142f), (1, -1, 1.4142f), (-1, 1, 1.4142f), (-1, -1, 1.4142f) };

    private readonly Walk walk;
    private readonly Func<Step3, float> slow; // 1 is good ground, more is ground to avoid
    private readonly Func<float, float, IReadOnlyList<float>> grounds; // heights you could stand at, the highest first
    private readonly Step3 start;
    private readonly float goalX, goalZ, near;
    private readonly Side you = new(), goal = new();
    private readonly Queue<(int column, int line)> spots = new(); // around the goal, the closest first
    private readonly Queue<(int column, int line, Step3 at)> floors = new();
    private Node? target, best;
    private int turn, misfits;
    private bool joined, unstuck;
    private Node? here, ahead; // walking the goal's half: where you are, and the next spot
    private int trying;
    private List<Step3>? raw;
    private int corner;
    private readonly List<Step3> road = new();

    public int Looked => you.Looked + goal.Looked;
    public bool Finished { get; private set; }

    /// <summary>Settles for the closest spot however far from the goal it is, as long as it brings you nearer.</summary>
    public bool Anyhow { get; init; }

    /// <summary>In a few words what happened, for the log.</summary>
    public string Story { get; private set; } = "";

    /// <summary>How far, in a straight line, the closest spot found so far is from the goal.</summary>
    public float ToGo => best == null ? 0f : Away(best.At);

    /// <summary>The corners of the road, from you to the goal; empty when there's no way.</summary>
    public IReadOnlyList<Step3> Road => road;

    /// <summary>Where the road ends, from the goal. More than Near when only a spot close to it can be reached.</summary>
    public float Short => road.Count == 0 ? 0f : Away(road[^1]);

    /// <summary>The road ends as close to the goal as you can come, not at it.</summary>
    public bool Partly => road.Count > 0 && Short > MathF.Max(near, Cell);

    public RoadSearch(Step3 start, float goalX, float goalZ, float near, Walk walk, Func<Step3, float> slow, Func<float, float, IReadOnlyList<float>> grounds)
    {
        (this.start, this.goalX, this.goalZ, this.near, this.walk, this.slow, this.grounds) = (start, goalX, goalZ, near, walk, slow, grounds);
        (you.AimX, you.AimZ) = (goalX, goalZ);
        (goal.AimX, goal.AimZ) = (start.X, start.Z);
        Node first = you.Add(0, 0, start, 0f);
        best = first;
        you.Open.Enqueue(first, 0f);

        int middleX = (int)MathF.Round((goalX - start.X) / Cell), middleZ = (int)MathF.Round((goalZ - start.Z) / Cell);
        List<(int, int, float)> around = new();
        for (int x = -Widest; x <= Widest; x++)
        {
            for (int z = -Widest; z <= Widest; z++)
            {
                float d = Away(new Step3(start.X + (middleX + x) * Cell, 0f, start.Z + (middleZ + z) * Cell));
                if (d <= Widest * Cell)
                    around.Add(((middleX + x) * Coarse, (middleZ + z) * Coarse, d));
            }
        }
        around.Sort((a, b) => a.Item3.CompareTo(b.Item3));
        foreach ((int column, int line, float _) in around)
            spots.Enqueue((column, line));
    }

    private float Away(Step3 at) => MathF.Sqrt((at.X - goalX) * (at.X - goalX) + (at.Z - goalZ) * (at.Z - goalZ));

    /// <summary>Works until told to stop. Call it again until Finished.</summary>
    public void Work(Func<bool> stop)
    {
        while (!Finished && !stop())
        {
            if (raw != null)
                Straighten();
            else if (ahead != null)
                Follow();
            else if (target == null)
                PickTarget();
            else
                Look();
        }
    }

    /// <summary>Time's up: settles for the closest spot.</summary>
    public void GiveUp()
    {
        if (!Finished && raw == null)
            Settle("took too long");
    }

    /// <summary>The next ground near the goal that hasn't been seen to be closed in.</summary>
    private void PickTarget()
    {
        if (!floors.TryDequeue(out (int column, int line, Step3 at) next))
        {
            if (!spots.TryDequeue(out (int column, int line) spot))
            {
                Settle("nothing to stand on near the goal");
                return;
            }
            float x = start.X + spot.column * Small, z = start.Z + spot.line * Small;
            foreach (float y in grounds(x, z))
            {
                if (walk(new Step3(x, y, z), x, z, out float settled))
                    floors.Enqueue((spot.column, spot.line, new Step3(x, settled, z)));
            }
            return;
        }
        if (goal.At(next.column, next.line, next.at.Y) != null)
            return; // part of a place that's closed in
        goal.Open.Clear();
        target = goal.Add(next.column, next.line, next.at, 0f);
        goal.Open.Enqueue(target, 0f);
        joined = false;
        you.Aim(next.at.X, next.at.Z);
        Node? there = you.At(target.Column, target.Line, target.At.Y);
        if (there is { Done: true })
            Arrive(there, "");
    }

    private void Look()
    {
        // yours first, then both
        turn++;
        if (!joined && you.Looked >= Alone && turn % 2 == 0)
        {
            Node? seen = Next(goal);
            if (seen == null)
            {
                target = null; // closed in, and you aren't in there
                return;
            }
            if (you.At(seen.Column, seen.Line, seen.At.Y) is { Done: true } met)
                Join(met, seen);
            else
                Spread(goal, seen);
            return;
        }
        Node? node = Next(you);
        if (node == null)
        {
            if (!unstuck && you.Looked < 60)
                Unstick();
            else
                Settle("no way on from where you are");
            return;
        }
        if (Looked >= Most)
        {
            Settle("too many spots");
            return;
        }
        if (Away(node.At) < ToGo)
            best = node;
        if (node.Column == target!.Column && node.Line == target.Line && MathF.Abs(node.At.Y - target.At.Y) < Floor)
            Arrive(node, "");
        else
        {
            Spread(you, node);
            if (!joined && goal.At(node.Column, node.Line, node.At.Y) is { Done: true } other && Leads(other))
                Join(node, other);
        }
    }

    /// <summary>Whether a spot seen from the goal's end belongs to the goal of now, not to one that was closed in.</summary>
    private bool Leads(Node node)
    {
        Node? n = node;
        while (n.From != null)
            n = n.From;
        return n == target;
    }

    private void Join(Node yours, Node goals)
    {
        if (++misfits > Tries)
            joined = true; // no more of this: your own look goes on until it's there
        (here, ahead) = (yours, goals.From);
        if (ahead == null)
            Arrive(yours, "");
    }

    /// <summary>
    /// One spot further along the half that was found from the goal. It was looked at the other way round, and down a
    /// ledge isn't up a ledge, so it has to hold in your direction too. Where it doesn't, your own look goes on from there.
    /// </summary>
    private void Follow()
    {
        Node from = here!, to = ahead!;
        if (!walk(from.At, to.At.X, to.At.Z, out float y) || MathF.Abs(y - to.At.Y) >= Floor)
        {
            here = ahead = null;
            return;
        }
        Step3 at = new(to.At.X, y, to.At.Z);
        Node? same = you.At(to.Column, to.Line, y);
        if (same == null)
        {
            float x = at.X - from.At.X, z = at.Z - from.At.Z, length = MathF.Max(0.1f, MathF.Sqrt(x * x + z * z));
            same = you.Add(to.Column, to.Line, at, from.Cost + length * (1f + MathF.Abs(y - from.At.Y) / length * 0.8f) * MathF.Max(1f, slow(at)));
            same.From = from;
            same.Small = same.Big ? 0 : Along;
            you.Open.Enqueue(same, same.Cost + you.Left(at) * Greed);
        }
        here = same;
        ahead = to.From;
        if (ahead == null)
            Arrive(same, "");
    }

    private static Node? Next(Side side)
    {
        while (side.Open.TryDequeue(out Node? node, out _))
        {
            if (node.Done)
                continue;
            node.Done = true;
            side.Looked++;
            return node;
        }
        return null;
    }

    /// <summary>You stand somewhere tight, against a wall or on a step: starts from the ground right around you instead.</summary>
    private void Unstick()
    {
        unstuck = true;
        for (int x = -Coarse; x <= Coarse; x++)
        {
            for (int z = -Coarse; z <= Coarse; z++)
            {
                float atX = start.X + x * Small, atZ = start.Z + z * Small, off = MathF.Sqrt(x * x + z * z) * Small;
                if (off > Cell || off < 0.1f)
                    continue;
                foreach (float y in grounds(atX, atZ))
                {
                    if (MathF.Abs(y - start.Y) > 1f || !walk(new Step3(atX, y, atZ), atX, atZ, out float settled) || you.At(x, z, settled) != null)
                        continue;
                    Node node = you.Add(x, z, new Step3(atX, settled, atZ), off * 2f);
                    node.Small = Along;
                    you.Open.Enqueue(node, node.Cost + you.Left(node.At) * Greed);
                }
            }
        }
    }

    private void Spread(Side side, Node node)
    {
        foreach ((int dx, int dz, float length) in Ways)
        {
            if (node.Big)
            {
                if (!Step(side, node, dx * Coarse, dz * Coarse, length * Cell, 0f, 0))
                    Step(side, node, dx, dz, length * Small, Squeeze, Along);
            }
            else if (node.Small > 0)
                Step(side, node, dx, dz, length * Small, 0f, node.Small - 1);
        }
    }

    private bool Step(Side side, Node node, int dx, int dz, float length, float extra, int small)
    {
        int column = node.Column + dx, line = node.Line + dz;
        for (Node? n = side.First(column, line); n != null; n = n.Other)
        {
            if (n.Done && MathF.Abs(n.At.Y - node.At.Y) < 2f)
                return true; // been there; about half of all steps, and each one saved is a dozen questions to the game
        }
        if (!walk(node.At, start.X + column * Small, start.Z + line * Small, out float y))
            return false;
        Step3 at = new(start.X + column * Small, y, start.Z + line * Small);
        float cost = node.Cost + extra + length * (1f + MathF.Abs(y - node.At.Y) / length * 0.8f) * MathF.Max(1f, slow(at));
        Node same = side.At(column, line, y) ?? side.Add(column, line, at, float.MaxValue);
        if (same.Done || cost >= same.Cost)
            return true;
        same.At = at; // the height belongs to the way you come from
        same.Cost = cost;
        same.From = node;
        same.Small = small;
        side.Open.Enqueue(same, cost + side.Left(at) * Greed);
        return true;
    }

    /// <summary>The goal itself can't be reached: the closest spot will do, if it's really close.</summary>
    private void Settle(string why)
    {
        if (best != null && best.From != null && (Anyhow || ToGo <= Widest * Cell) && ToGo < 0.7f * Away(start))
            Arrive(best, why);
        else
        {
            Story = why;
            Finished = true;
        }
    }

    private void Arrive(Node end, string why)
    {
        Story = why;
        raw = new List<Step3>();
        for (Node? n = end; n != null; n = n.From)
            raw.Add(n.At);
        raw.Reverse();
        road.Add(raw[0]);
    }

    /// <summary>Leaves out corners where you can also walk straight on, checked the same way. One try at a time.</summary>
    private void Straighten()
    {
        if (trying == 0)
            trying = Math.Min(raw!.Count - 1, corner + 16);
        if (trying > corner + 1 && !Straight(corner, trying))
        {
            trying--;
            return;
        }
        if (trying > corner)
        {
            road.Add(raw![trying]);
            corner = trying;
        }
        trying = 0;
        Finished = corner >= raw!.Count - 1;
    }

    private bool Straight(int from, int to)
    {
        Step3 at = raw![from], goal = raw[to];
        float dx = goal.X - at.X, dz = goal.Z - at.Z;
        int parts = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(dx * dx + dz * dz) / Cell));
        float before = 1f;
        for (int i = from; i <= to; i++)
            before = MathF.Max(before, slow(raw[i]));
        for (int i = 1; i <= parts; i++)
        {
            float x = raw[from].X + dx * i / parts, z = raw[from].Z + dz * i / parts;
            if (!walk(at, x, z, out float y))
                return false;
            at = new Step3(x, y, z);
            if (slow(at) > before)
                return false;
        }
        return MathF.Abs(at.Y - goal.Y) < Floor;
    }

    public static float Length(IReadOnlyList<Step3> road)
    {
        float sum = 0f;
        for (int i = 1; i < road.Count; i++)
        {
            float x = road[i].X - road[i - 1].X, y = road[i].Y - road[i - 1].Y, z = road[i].Z - road[i - 1].Z;
            sum += MathF.Sqrt(x * x + y * y + z * z);
        }
        return sum;
    }

    /// <summary>Points at even distances along a line, for the dots on the map.</summary>
    public static List<(float x, float y)> Dots(IReadOnlyList<(float x, float y)> line, float apart, int most)
    {
        List<(float, float)> dots = new();
        float left = apart;
        for (int i = 1; i < line.Count && dots.Count < most; i++)
        {
            float dx = line[i].x - line[i - 1].x, dy = line[i].y - line[i - 1].y, length = MathF.Sqrt(dx * dx + dy * dy), at = left;
            for (; at <= length && dots.Count < most; at += apart)
                dots.Add((line[i - 1].x + dx * at / length, line[i - 1].y + dy * at / length));
            left = at - length;
        }
        return dots;
    }
}
