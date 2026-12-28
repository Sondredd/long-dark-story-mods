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
    private const int Patience = 4;            // one turn in this many goes to the spots between the wide steps
    private const int Afterwards = 80000;      // once the goal is known to be closed in: only ground close to it is left to find
    private const int BigPlace = 10000;        // spots; a closed-in place smaller than this is a roof or a ledge, not where the goal is
    private const float SameGround = 0.8f;     // metres up or down; the corners of a wide step this close are the ground you're on

    /// <summary>
    /// A spot. Spots know each other by number, 0 is none. As objects of their own, a few hundred thousand of them
    /// stopped a frame for 30 ms and more whenever .NET cleaned up its memory.
    /// </summary>
    private struct Node
    {
        public Step3 At;
        public int Column, Line, Small;
        public float Cost;
        public int From;
        public int Other; // another floor at the same place
        public bool Done;
        public readonly bool Big => (Column & (Coarse - 1)) == 0 && (Line & (Coarse - 1)) == 0;
    }

    /// <summary>All spots of a search. They never move, so a reference to one stays good.</summary>
    private sealed class Store
    {
        private const int Bits = 10; // small pieces: big ones are cleaned up in another, slower way
        private readonly List<Node[]> pieces = new();
        private int count = 1;

        public ref Node this[int number] => ref pieces[number >> Bits][number & ((1 << Bits) - 1)];

        public int Add(in Node node)
        {
            if (count >> Bits == pieces.Count)
                pieces.Add(new Node[1 << Bits]);
            this[count] = node;
            return count++;
        }
    }

    /// <summary>What has been seen from one end.</summary>
    private sealed class Side
    {
        private readonly Store all;
        private readonly Dictionary<long, int>[] parts = new Dictionary<long, int>[64]; // see RoadGround
        // Two lists. A wide step that doesn't fit is tried in small ones, and those are sixteen to a wide one: taken as
        // they come, they fill a whole valley before the way out of it is seen. So the wide ones go first, and the small
        // ones get one turn in a few, or all of them when no wide one is left.
        private PriorityQueue<int, float> wide = new(), tight = new();
        private int turn;
        public int Waiting => wide.Count + tight.Count;
        public float AimX, AimZ;
        public int Looked;

        public Side(Store all) => this.all = all;

        public float Left(Step3 at) => MathF.Sqrt((at.X - AimX) * (at.X - AimX) + (at.Z - AimZ) * (at.Z - AimZ));

        private static int Part(int column, int line) => ((column >> 5) * 7 + (line >> 5) * 13) & 63;

        /// <summary>The floors seen at a place, linked by Other.</summary>
        public int First(int column, int line) => parts[Part(column, line)]?.GetValueOrDefault(RoadGround.Key(column, line)) ?? 0;

        public int At(int column, int line, float y)
        {
            int node = First(column, line);
            while (node != 0 && MathF.Abs(all[node].At.Y - y) >= Floor)
                node = all[node].Other;
            return node;
        }

        /// <summary>Whether a floor has been seen at a place, no further up or down than "within".</summary>
        public bool Near(int column, int line, float y, float within)
        {
            for (int node = First(column, line); node != 0; node = all[node].Other)
            {
                if (MathF.Abs(all[node].At.Y - y) < within)
                    return true;
            }
            return false;
        }

        /// <summary>The same, but only where the look has already been.</summary>
        public int Been(int column, int line, float y)
        {
            int node = At(column, line, y);
            return node != 0 && all[node].Done ? node : 0;
        }

        public int Add(int column, int line, Step3 at, float cost, int from = 0, int small = 0)
        {
            Dictionary<long, int> part = parts[Part(column, line)] ??= new Dictionary<long, int>();
            long key = RoadGround.Key(column, line);
            part.TryGetValue(key, out int other);
            return part[key] = all.Add(new Node { Column = column, Line = line, At = at, Cost = cost, From = from, Small = small, Other = other });
        }

        public void Put(int number, float priority)
        {
            ref Node node = ref all[number];
            (node.Big ? wide : tight).Enqueue(number, priority);
        }

        public bool Take(out int number)
        {
            bool small = tight.Count > 0 && (wide.Count == 0 || ++turn % Patience == 0);
            return (small ? tight : wide).TryDequeue(out number, out _);
        }

        public void Clear()
        {
            wide.Clear();
            tight.Clear();
        }

        public void Aim(float x, float z)
        {
            (AimX, AimZ) = (x, z);
            if (Waiting > 3000)
                return; // sorting them anew takes too long for one frame, and the order still does: it's a move of a few metres
            wide = Again(wide);
            tight = Again(tight);
        }

        private PriorityQueue<int, float> Again(PriorityQueue<int, float> old)
        {
            PriorityQueue<int, float> again = new();
            foreach ((int number, float _) in old.UnorderedItems)
            {
                ref Node node = ref all[number];
                if (!node.Done)
                    again.Enqueue(number, node.Cost + Left(node.At) * Greed);
            }
            return again;
        }
    }

    private static readonly (int x, int z, float length)[] Ways =
        { (1, 0, 1f), (-1, 0, 1f), (0, 1, 1f), (0, -1, 1f), (1, 1, 1.4142f), (1, -1, 1.4142f), (-1, 1, 1.4142f), (-1, -1, 1.4142f) };

    private readonly Walk walk;
    private readonly Func<Step3, float> slow; // 1 is good ground, more is ground to avoid
    private readonly Func<float, float, IReadOnlyList<float>> grounds; // heights you could stand at, the highest first
    private readonly Step3 start;
    private readonly float goalX, goalZ, near;
    private readonly Store all = new();
    private readonly Side you, goal;
    private readonly Queue<(int column, int line)> spots = new(); // around the goal, the closest first
    private readonly Queue<(int column, int line, Step3 at)> floors = new();
    private const float Reach = 0.75f * Cell; // this close to the marker, on any floor, is there: the nearest wide spot always is
    private int target, best;
    private readonly List<int> roots = new(); // every floor of the goal that's looked from now
    private int turn, misfits, most = Most, rootBegan;
    private bool joined, stood;
    private int unstuck;
    private int here, ahead; // walking the goal's half: where you are, and the next spot
    private int trying;
    private List<Step3>? raw;
    private int corner;
    private readonly List<Step3> road = new();

    public int Looked => you.Looked + goal.Looked;
    public bool Finished { get; private set; }

    /// <summary>Settles for the closest spot however far from the goal it is, as long as it brings you nearer.</summary>
    public bool Anyhow { get; init; }

    /// <summary>The same question as Walk, asked from the far end of a piece. Where up and down differ, the look from the goal needs it.</summary>
    public Walk? Back { get; init; }

    /// <summary>In a few words what happened, for the log.</summary>
    public string Story { get; private set; } = "";

    /// <summary>How far, in a straight line, the closest spot found so far is from the goal.</summary>
    public float ToGo => best == 0 ? 0f : Away(all[best].At);

    /// <summary>How far from you the road begins, when it couldn't begin where you stand; for the log.</summary>
    public float Begins => road.Count == 0 ? 0f : MathF.Sqrt((road[0].X - start.X) * (road[0].X - start.X) + (road[0].Z - start.Z) * (road[0].Z - start.Z));

    /// <summary>How often the search had to begin beside you instead: 0, 1 (right around you) or 2 (a little further).</summary>
    public int Beside => unstuck;

    /// <summary>How the work was shared between the two ends, for the log.</summary>
    public string Ends => $"your end {you.Looked}, the goal's end {goal.Looked}, met {misfits} times";

    /// <summary>The spot closest to the goal that was reached, for the log.</summary>
    public Step3 Closest => best == 0 ? start : all[best].At;

    /// <summary>The corners of the road, from you to the goal; empty when there's no way.</summary>
    public IReadOnlyList<Step3> Road => road;

    /// <summary>Where the road ends, from the goal. More than Near when only a spot close to it can be reached.</summary>
    public float Short => road.Count == 0 ? 0f : Away(road[^1]);

    /// <summary>The road ends as close to the goal as you can come, not at it.</summary>
    public bool Partly => road.Count > 0 && Short > MathF.Max(near, Cell);

    public RoadSearch(Step3 start, float goalX, float goalZ, float near, Walk walk, Func<Step3, float> slow, Func<float, float, IReadOnlyList<float>> grounds)
    {
        (this.start, this.goalX, this.goalZ, this.near, this.walk, this.slow, this.grounds) = (start, goalX, goalZ, near, walk, slow, grounds);
        (you, goal) = (new Side(all), new Side(all));
        (you.AimX, you.AimZ) = (goalX, goalZ);
        (goal.AimX, goal.AimZ) = (start.X, start.Z);
        best = you.Add(0, 0, start, 0f);
        you.Put(best, 0f);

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

    /// <summary>Whether the ground there is too steep to stand on: you'd slide down it. Asked by the search's owner.</summary>
    public Func<Step3, bool>? Slides { get; init; }

    private const float Slip = 20f;    // a metre lost on ground too steep to stand on counts like this many metres walked
    private const float Looser = 1.5f; // a straight line may lose this much more height on risky ground than the bends it replaces // a metre slid down counts like this many metres walked: taken only where nothing else leads on

    /// <summary>
    /// How risky the ground is at a spot, from 0 (easy) to 1 (too steep to stand on). The game makes you faster downhill and
    /// risks your ankles long before a slope is too steep to climb, so height lost on such ground costs, the more the steeper.
    /// It goes by the ground and not by the line you walk, so that small zigzags don't look better than they are.
    /// </summary>
    public Func<Step3, float>? Risk { get; init; }

    /// <summary>The way as it was found, spot by spot, before corners were left out.</summary>
    public IReadOnlyList<Step3>? Walked => raw;

    /// <summary>How many metres you'd slide down between two spots, the way you'd really walk it.</summary>
    private float Slid(Step3 from, Step3 to)
    {
        float drop = from.Y - to.Y;
        if (drop < 0.3f)
            return 0f;
        float x = to.X - from.X, z = to.Z - from.Z, run = MathF.Sqrt(x * x + z * z);
        if (Slides != null && (drop > run || Slides(to) || Slides(from)))
            return drop;
        if (Risk == null)
            return 0f;
        float part = Math.Clamp(MathF.Max(Risk(from), Risk(to)), 0f, 1f);
        return drop * part * part;
    }

    private float Away(Step3 at) => MathF.Sqrt((at.X - goalX) * (at.X - goalX) + (at.Z - goalZ) * (at.Z - goalZ));

    /// <summary>Works until told to stop. Call it again until Finished.</summary>
    public void Work(Func<bool> stop)
    {
        while (!Finished && !stop())
        {
            if (raw != null)
                Straighten();
            else if (ahead != 0)
                Follow();
            else if (target == 0)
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
                Settle(stood ? "the ground near the goal is closed in" : "nothing to stand on near the goal");
                return;
            }
            float x = start.X + spot.column * Small, z = start.Z + spot.line * Small;
            foreach (float y in grounds(x, z))
            {
                if (walk(new Step3(x, y, z), x, z, out float settled))
                {
                    floors.Enqueue((spot.column, spot.line, new Step3(x, settled, z)));
                    stood = true;
                }
            }
            return;
        }
        bool first = true;
        do
        {
            if (goal.At(next.column, next.line, next.at.Y) != 0)
                continue; // part of a place that's closed in
            if (first)
            {
                rootBegan = goal.Looked;
                goal.Clear();
                roots.Clear();
                joined = false;
                you.Aim(next.at.X, next.at.Z);
                first = false;
            }
            target = goal.Add(next.column, next.line, next.at, 0f);
            goal.Put(target, 0f);
            roots.Add(target);
            int there = you.Been(next.column, next.line, next.at.Y);
            if (there != 0)
            {
                Arrive(there, "");
                return;
            }
        }
        while (first && floors.TryDequeue(out next));
    }

    private void Look()
    {
        // yours first, then both; the end with less left to look at gets more, so a closed-in goal is noticed early
        turn++;
        bool fewer = goal.Waiting < you.Waiting;
        if (!joined && you.Looked >= Alone && (fewer ? turn % 4 != 0 : turn % 2 == 0))
        {
            int seen = Next(goal);
            if (seen == 0)
            {
                target = 0; // closed in, and you aren't in there
                // Only a big closed-in place says that the goal itself can't be reached. A marker at a house has the
                // roof as its highest floor, a marker by a cliff a ledge: closed in after a few hundred spots, and the
                // limit that followed ended long roads that were there, at 80,000 spots and something.
                if (!Anyhow && goal.Looked - rootBegan >= BigPlace)
                    most = Math.Min(most, Looked + Afterwards);
                return;
            }
            ref Node from = ref all[seen];
            int met = you.Been(from.Column, from.Line, from.At.Y);
            if (met != 0)
                Join(met, seen);
            else
                Spread(goal, seen);
            return;
        }
        int number = Next(you);
        if (number == 0)
        {
            if (unstuck < 2 && you.Looked < 60)
                Unstick();
            else
                Settle("no way on from where you are");
            return;
        }
        if (Looked >= most)
        {
            Settle(most < Most ? "closed in" : "too many spots");
            return;
        }
        ref Node node = ref all[number];
        if (Away(node.At) < ToGo)
            best = number;
        // A marker is a point on the map, and a place can have more than one floor: the top of a cliff and its foot, a
        // ledge between them. The goal's end looks from one floor at a time, and it may begin with the wrong one. So
        // whichever floor you reach right at the marker, you're there. Before, the look went on until the goal's end had
        // tried every other floor, and all the ground each of them leads to.
        bool there = Away(node.At) <= Reach;
        foreach (int root in roots)
            there |= node.Column == all[root].Column && node.Line == all[root].Line && MathF.Abs(node.At.Y - all[root].At.Y) < Floor;
        if (there)
            Arrive(number, "");
        else
        {
            Spread(you, number);
            int other = joined ? 0 : goal.Been(node.Column, node.Line, node.At.Y);
            if (other != 0 && Leads(other))
                Join(number, other);
        }
    }

    /// <summary>Whether a spot seen from the goal's end belongs to the goal of now, not to one that was closed in.</summary>
    private bool Leads(int node)
    {
        while (all[node].From != 0)
            node = all[node].From;
        return roots.Contains(node);
    }

    private void Join(int yours, int goals)
    {
        if (++misfits > Tries)
            joined = true; // no more of this: your own look goes on until it's there
        (here, ahead) = (yours, all[goals].From);
        if (ahead == 0)
            Arrive(yours, "");
    }

    /// <summary>
    /// One spot further along the half that was found from the goal. It was looked at the other way round, and down a
    /// ledge isn't up a ledge, so it has to hold in your direction too. Where it doesn't, your own look goes on from there.
    /// </summary>
    private void Follow()
    {
        ref Node from = ref all[here], to = ref all[ahead];
        if (!walk(from.At, to.At.X, to.At.Z, out float y) || MathF.Abs(y - to.At.Y) >= Floor)
        {
            here = ahead = 0;
            return;
        }
        Step3 at = new(to.At.X, y, to.At.Z);
        int same = you.At(to.Column, to.Line, y);
        if (same == 0)
        {
            float x = at.X - from.At.X, z = at.Z - from.At.Z, length = MathF.Max(0.1f, MathF.Sqrt(x * x + z * z));
            float cost = from.Cost + length * (1f + MathF.Abs(y - from.At.Y) / length * 0.8f) * MathF.Max(1f, slow(at)) + Slip * Slid(from.At, at);
            same = you.Add(to.Column, to.Line, at, cost, here, to.Big ? 0 : Along);
            you.Put(same, cost + you.Left(at) * Greed);
        }
        here = same;
        ahead = to.From;
        if (ahead == 0)
            Arrive(same, "");
    }

    private int Next(Side side)
    {
        while (side.Take(out int number))
        {
            ref Node node = ref all[number];
            if (node.Done)
                continue;
            node.Done = true;
            side.Looked++;
            return number;
        }
        return 0;
    }

    /// <summary>
    /// You stand somewhere tight, against a wall or on a step: starts from the ground right around you instead. If there's
    /// none, you stand on a slope too steep to walk, and the search starts where you'd slide or scramble down to: the
    /// walkable ground within four metres that's no more than a small scramble below you. Further or deeper would be a
    /// road that begins where you can't get to.
    /// </summary>
    private void Unstick()
    {
        bool far = unstuck++ > 0;
        int reach = far ? 2 * Coarse : Coarse, apart = 1;
        for (int x = -reach; x <= reach; x += apart)
        {
            for (int z = -reach; z <= reach; z += apart)
            {
                float atX = start.X + x * Small, atZ = start.Z + z * Small, off = MathF.Sqrt(x * x + z * z) * Small;
                if (off > reach * Small || off < 0.1f)
                    continue;
                foreach (float y in grounds(atX, atZ))
                {
                    if (y - start.Y > 1f || start.Y - y > (far ? 1f + off * 0.5f : 1f) || !walk(new Step3(atX, y, atZ), atX, atZ, out float settled) || you.At(x, z, settled) != 0)
                        continue;
                    Step3 at = new(atX, settled, atZ);
                    you.Put(you.Add(x, z, at, off * 2f, 0, Along), off * 2f + you.Left(at) * Greed);
                }
            }
        }
    }

    private void Spread(Side side, int number)
    {
        ref Node node = ref all[number];
        foreach ((int dx, int dz, float length) in Ways)
        {
            if (node.Big)
            {
                if (!Step(side, number, dx * Coarse, dz * Coarse, length * Cell, 0f, 0))
                    Step(side, number, dx, dz, length * Small, Squeeze, Along);
            }
            else if (node.Small > 0)
                Step(side, number, dx, dz, length * Small, 0f, node.Small - 1);
        }
    }

    private bool Step(Side side, int number, int dx, int dz, float length, float extra, int small)
    {
        ref Node node = ref all[number];
        int column = node.Column + dx, line = node.Line + dz;
        for (int n = side.First(column, line); n != 0; n = all[n].Other)
        {
            if (all[n].Done && MathF.Abs(all[n].At.Y - node.At.Y) < 2f)
                return true; // been there; about half of all steps, and each one saved is a dozen questions to the game
        }
        // A small step into a wide step's square whose four corners have all been seen at this height leads nowhere new:
        // the wide steps are there already. Small steps are for what wide ones can't pass, and most of them went back over
        // open ground beside it, which was most of the work of a search that finds no way.
        if (length < Cell * 0.5f && ((column & (Coarse - 1)) != 0 || (line & (Coarse - 1)) != 0))
        {
            int left = column & ~(Coarse - 1), low = line & ~(Coarse - 1);
            float y0 = node.At.Y;
            if (side.Near(left, low, y0, SameGround) && side.Near(left + Coarse, low, y0, SameGround)
                && side.Near(left, low + Coarse, y0, SameGround) && side.Near(left + Coarse, low + Coarse, y0, SameGround))
                return true;
        }
        Walk way = side == goal && Back != null ? Back : walk;
        if (!way(node.At, start.X + column * Small, start.Z + line * Small, out float y))
            return false;
        Step3 at = new(start.X + column * Small, y, start.Z + line * Small);
        float cost = node.Cost + extra + length * (1f + MathF.Abs(y - node.At.Y) / length * 0.8f) * MathF.Max(1f, slow(at))
            + Slip * (side == goal ? Slid(at, node.At) : Slid(node.At, at)); // the goal's end looks at each piece from its end
        int there = side.At(column, line, y);
        if (there == 0)
            there = side.Add(column, line, at, float.MaxValue);
        ref Node same = ref all[there];
        if (same.Done || cost >= same.Cost)
            return true;
        same.At = at; // the height belongs to the way you come from
        same.Cost = cost;
        same.From = number;
        same.Small = small;
        side.Put(there, cost + side.Left(at) * Greed);
        return true;
    }

    /// <summary>The goal itself can't be reached: the closest spot will do, if it's really close.</summary>
    private void Settle(string why)
    {
        if (best != 0 && all[best].From != 0 && (Anyhow || ToGo <= Widest * Cell) && ToGo < 0.7f * Away(start))
            Arrive(best, why);
        else
        {
            Story = why;
            Finished = true;
        }
    }

    private void Arrive(int end, string why)
    {
        Story = why;
        raw = new List<Step3>();
        for (int n = end; n != 0; n = all[n].From)
            raw.Add(all[n].At);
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
        float before = 1f, slid = 0f, now = 0f; // a straight line mustn't slide down more than the way with its bends did
        for (int i = from; i <= to; i++)
        {
            before = MathF.Max(before, slow(raw[i]));
            if (i > from)
                slid += Slid(raw[i - 1], raw[i]);
        }
        for (int i = 1; i <= parts; i++)
        {
            float x = raw[from].X + dx * i / parts, z = raw[from].Z + dz * i / parts;
            if (!walk(at, x, z, out float y))
                return false;
            Step3 next = new(x, y, z);
            now += Slid(at, next);
            at = next;
            if (slow(at) > MathF.Max(before * 1.2f, before + 0.5f) || now > slid * Looser + 0.5f)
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
