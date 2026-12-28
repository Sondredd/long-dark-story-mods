using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace MapMarkers;

/// <summary>
/// Middle click on the map: a marker, and a road to it from where you stand. Every step is tried with the game's own
/// collisions and your own size, slope and step height, in the world that's loaded, so the road only goes where you can
/// walk. When there's no such way, it goes as close as you can come, or says so. A search always ends.
/// The game goes on while it looks, so it only takes a small part of each frame, and everything it draws is made ahead.
/// </summary>
internal sealed class Road
{
    private const int MostDots = 260;
    // Seconds of work before it settles for the closest spot. How much of each frame that takes is up to RoadShare, so more
    // seconds mean a longer wait and not a slower map. Another mod that's on its way somewhere can wait longer than you.
    private const float Longest = 7f, LongestForMods = 10f; // seconds of work; long roads round a hillside need more than five
    private const float Share = 0.15f; // of a frame, for looking; RoadShare takes more where the frames have room
    private readonly RoadShare share = new();
    private RoadSearch? shared; // the search the share was started for
    private const int Ahead = 5, AtOnce = 16; // dots made in one frame before the road is known, and after
    private const float Moved = 6f;    // metres; less, and a road from before still holds

    private readonly MelonLogger.Instance log;
    private readonly RoadIce thinIce = new();
    private bool patient; // another mod put the marker there
    private bool closest; // and it wants a road to the closest spot when there's none to the marker
    private readonly Stopwatch watch = new();
    private string region = "";
    private Vector2 goal;           // x and z in the world
    private float near;
    private RoadSearch? search;
    private List<Step3> found = new();
    private float shortBy;          // metres between the end of the road and the marker, when it can't go all the way
    private Vector3 from;           // where the last search started
    private string scene = "";
    private float shownToGo;
    private RoadGround? ground;
    private readonly Pace pace = new();
    private bool none, ice, stopped;
    private string problem = "";
    private float radius, height, step, spent, slope;
    private int solid, mine;

    // on the map
    private GameObject? root, holder;
    private Panel_Map? map;
    private Ui.Maker? make;
    private Atlas? atlas;
    private UITexture? mark, wave;
    private UILabel? text;
    private readonly List<UITexture> dots = new();
    private int depth;
    private float drawnAt, spacedAt; // the zoom the dots have their size, and their distances, from
    private int used;                // dots in use
    private List<(float x, float y)> spots = new(); // where the dots belong, from you on
    private bool dirty;

    public Road(MelonLogger.Instance log) => this.log = log;

    public bool Set => region != "";
    public string Region => region;
    internal bool Looking => search != null;
    internal float ShortBy => shortBy;
    internal string Scene => scene;
    internal IReadOnlyList<Step3> Found => found;
    public Vector2 Goal => goal; // x and z in the world

    // ---- the search ----

    public void To(string where, float x, float z, float reach, bool forMod = false, bool orClosest = false)
    {
        if (!Switches.Roads.Value)
            return; // switched off in the settings
        hurry = 0f;
        stopped = false;
        region = where;
        goal = new Vector2(x, z);
        near = reach;
        patient = forMod;
        closest = orClosest;
        found.Clear();
        Start();
    }

    /// <summary>Another mod waits for this road and shows nothing else meanwhile: the look may take this much of each frame until it ends.</summary>
    public void Hurry(float milliseconds)
    {
        hurry = Mathf.Clamp(milliseconds, 0f, 40f);
        hurryUntil = Time.realtimeSinceStartup + HurryLasts;
    }

    private const float HurryLasts = 12f; // seconds

    /// <summary>
    /// Another mod knows that no road leads there on foot (a rope is in between, say): ends the look that runs now. The
    /// marker stays, without a road and without the "no way" note, and no new look begins until the marker is set again.
    /// </summary>
    public void Stop()
    {
        if (search == null)
            return;
        log.Msg($"Road: stopped by another mod after {search.Looked} spots.");
        search = null;
        ground = null;
        hurry = given = 0f;
        found.Clear();
        none = false;
        shortBy = 0f;
        stopped = true;
        dirty = true;
    }

    public void Remove()
    {
        hurry = 0f;
        stopped = false;
        region = "";
        search = null;
        found.Clear();
        none = false;
        shortBy = 0f;
        problem = "";
        dirty = true;
    }

    private static bool Same(string scene) => scene == GameManager.m_ActiveScene;

    /// <summary>From where you are now. The old road stays until the new one is ready.</summary>
    private void Start()
    {
        search = null;
        none = ice = false;
        dirty = true;
        spent = shownToGo = 0f;
        if (!Measure(out GameObject you, out Vector3 feet, out float steep))
        {
            found.Clear();
            return;
        }
        thinIce.Clear();
        // the game keeps a list of these; looking for them in the whole region would stop it for a moment
        var fragile = GameManager.GetIceCrackingManager()?.m_IceFallTriggers;
        for (int i = 0; fragile != null && i < fragile.Count; i++)
        {
            Collider? area = fragile[i] != null && fragile[i].isActiveAndEnabled ? fragile[i].GetComponent<Collider>() : null;
            if (area == null)
                continue;
            Bounds b = area.bounds; // read once: each question to the game's own box costs as much as the rest of a spot
            Vector3 least = b.min, most = b.max;
            thinIce.Add(least.x, most.x, least.y, most.y, least.z, most.z);
        }
        from = you.transform.position;
        scene = GameManager.m_ActiveScene;
        risk = Mathf.Min(33f, steep - 6f);
        try
        {
            Sprains? sprains = GameManager.GetSprainsComponent();
            if (sprains != null && sprains.m_MinSlopeDegreesForSprain > 5f)
                risk = Mathf.Clamp(sprains.m_MinSlopeDegreesForSprain, 25f, steep - 6f);
        }
        catch (Exception)
        {
            // the game's own number isn't there: the usual one will do
        }
        ground = new RoadGround(feet.x, feet.z, step, steep, Look, Blocked, radius) { Narrow = Thin, RiskFrom = risk, Kerb = kerb };
        Around(feet);
        search = new RoadSearch(new Step3(feet.x, feet.y, feet.z), goal.x, goal.y, near, ground.Walk, Slow, Grounds) { Anyhow = closest, Back = ground.WalkBack, Slides = ground.Steep, Risk = ground.Risk };
        log.Msg($"Road: from {feet.x:0}, {feet.y:0}, {feet.z:0} to {goal.x:0}, {goal.y:0}; you're {radius:0.00} wide, {height:0.00} high, step {step:0.00} (up {kerb:0.00}), slope {steep:0}, the ground under you {slope:0}, sprain risk from {risk:0}; {thinIce.Count} thin ice.");
    }

    /// <summary>Where you stand and what you can walk over. False, with the reason in "problem", when there's no road to look for here.</summary>
    private bool Measure(out GameObject you, out Vector3 feet, out float steep)
    {
        problem = "";
        feet = default;
        steep = 0f;
        you = GameManager.GetPlayerObject();
        CharacterController? body = you != null ? you.GetComponent<CharacterController>() : null;
        if (!GameManager.m_ActiveSceneIsRegion || map == null || map.GetMapNameOfCurrentScene() != region)
            problem = GameManager.m_ActiveSceneIsRegion ? "You're in another region" : "Go outside to see the road";
        else if (body == null)
            problem = "No road right now";
        if (problem != "")
            return false;

        radius = Mathf.Max(0.27f, body!.radius * 0.9f); // you slide along what you only just touch
        height = Mathf.Max(1.2f, body.height);
        step = Mathf.Clamp(body.stepOffset, 0.2f, 0.6f);
        // The game's own limit and not a degree more: Mountain Town has road barriers whose collision shape is a roof of
        // 45.9 degrees, there to keep you out, and with one degree to spare the road went over them.
        steep = Mathf.Clamp(body.slopeLimit, 20f, 50f);
        kerb = Mathf.Clamp(body.stepOffset, 0.05f, step); // the game's real step is a few centimetres; "step" is what the body check leaves free
        solid = 0;
        int own = mine = you!.layer;
        for (int i = 0; i < 32; i++)
        {
            if (i != own && i != vp_Layer.Player && i != vp_Layer.NPC && i != vp_Layer.Gear && !Physics.GetIgnoreLayerCollision(own, i))
                solid |= 1 << i;
        }
        feet = you.transform.position;
        slope = 0f;
        if (Physics.Raycast(feet + Vector3.up * 1f, Vector3.down, out RaycastHit under, 4f, solid, QueryTriggerInteraction.Ignore))
        {
            feet = under.point;
            slope = Vector3.Angle(under.normal, Vector3.up);
        }
        return true;
    }

    private const float Beside = 5f; // metres from the road, and you're still on it

    /// <summary>
    /// You've walked along the road since it was found: what lies behind you is cut off, and nothing is looked for again.
    /// False when you've left it, or can't walk straight back onto it.
    /// </summary>
    private bool Shorten()
    {
        if (search != null || found.Count < 2 || !Same(scene))
            return false;
        if (!Measure(out GameObject you, out Vector3 feet, out float steep))
            return false;
        int next = -1;
        float closest = Beside;
        Step3 on = default;
        for (int i = 1; i < found.Count; i++)
        {
            Step3 a = found[i - 1], b = found[i];
            float dx = b.X - a.X, dz = b.Z - a.Z, whole = dx * dx + dz * dz;
            float t = whole < 0.0001f ? 0f : Mathf.Clamp01(((feet.x - a.X) * dx + (feet.z - a.Z) * dz) / whole);
            Step3 p = new(a.X + dx * t, a.Y + (b.Y - a.Y) * t, a.Z + dz * t);
            float away = Mathf.Sqrt((p.X - feet.x) * (p.X - feet.x) + (p.Z - feet.z) * (p.Z - feet.z));
            if (away <= closest && Mathf.Abs(p.Y - feet.y) < 2.5f) // the last that's this close: the furthest along
            {
                (closest, next, on) = (away, i, p);
            }
        }
        if (next < 0)
            return false;
        Step3 here = new(feet.x, feet.y, feet.z);
        List<Step3> rest = new() { here };
        if (closest > 0.4f)
        {
            RoadGround check = new(feet.x, feet.z, step, steep, Look, Blocked, radius) { Narrow = Thin, Kerb = kerb };
            if (!check.Walk(here, on.X, on.Z, out float y) || Mathf.Abs(y - on.Y) > 1f)
                return false;
            rest.Add(on);
        }
        for (int i = next; i < found.Count; i++)
        {
            if (i > next || Mathf.Abs(found[i].X - rest[^1].X) + Mathf.Abs(found[i].Z - rest[^1].Z) > 0.2f)
                rest.Add(found[i]);
        }
        if (rest.Count < 2)
            rest.Add(found[^1]);
        found = rest;
        from = you.transform.position;
        ice = found.Any(OnIce);
        dirty = true;
        log.Msg($"Road: kept, you're {closest:0.0} m from it; {RoadSearch.Length(found):0} m left.");
        return true;
    }

    private bool OnIce(Step3 at) => thinIce.On(at.X, at.Y, at.Z);

    // Steep ground counts double, so a road takes it only where the way round is much longer. Not more: the search looks
    // at everything cheaper first, and at five times a short road down a steep bank cost a search of the whole valley.
    private const float Risky = 5f;

    private float kerb = 0.05f, hurry, hurryUntil, given;
    private float risk = 33f; // degrees: too steep to climb, and where the game begins to risk your ankles

    /// <summary>How much longer a metre counts there: thin ice most, then ground too steep to climb, then ground the game calls risky.</summary>
    private float Slow(Step3 at)
    {
        if (OnIce(at))
            return 8f;
        if (ground == null)
            return 1f;
        float risky = ground.Risk(at);
        return risky >= 1f ? Risky : 1f + (Risky - 1f) * Gentle * risky;
    }

    private const float Gentle = 0.3f; // how much of the cost of too steep ground the steepest ground below it gets

    /// <summary>Every height at a place that has ground, the highest first: a bridge, then the river under it.</summary>
    private IReadOnlyList<float> Grounds(float x, float z)
    {
        List<float> heights = new();
        float top = 2000f;
        while (heights.Count < 8 && Physics.Raycast(new Vector3(x, top, z), Vector3.down, out RaycastHit hit, top + 1000f, solid, QueryTriggerInteraction.Ignore))
        {
            heights.Add(hit.point.y);
            top = hit.point.y - 0.5f;
        }
        return heights;
    }

    private bool Look(float x, float top, float z, float deep, out float y, out float flat)
    {
        bool any = Physics.Raycast(new Vector3(x, top, z), Vector3.down, out RaycastHit hit, deep, solid, QueryTriggerInteraction.Ignore);
        y = any ? hit.point.y : 0f;
        flat = any ? hit.normal.y : 0f;
        return any;
    }

    private bool Blocked(float x, float y, float z)
    {
        // the lowest part is left free: you step over what's lower than a step
        float low = y + step + radius, high = Mathf.Max(low + 0.05f, y + height - radius);
        return Physics.CheckCapsule(new Vector3(x, low, z), new Vector3(x, high, z), radius, solid, QueryTriggerInteraction.Ignore);
    }

    private bool Thin(float x, float y, float z, float thin)
    {
        float low = y + step + thin, high = Mathf.Max(low + 0.05f, y + height - thin);
        return Physics.CheckCapsule(new Vector3(x, low, z), new Vector3(x, high, z), thin, solid, QueryTriggerInteraction.Ignore);
    }

    /// <summary>For the log: what stands within two metres of you, and whether the search counts it as in the way.</summary>
    private void Around(Vector3 feet)
    {
        try
        {
            var near = Physics.OverlapSphere(feet + Vector3.up, 3f, ~0, QueryTriggerInteraction.Collide);
            List<string> seen = new();
            for (int i = 0; near != null && i < near.Length && seen.Count < 20; i++)
            {
                Collider c = near[i];
                if (c == null || c.gameObject == null)
                    continue;
                int layer = c.gameObject.layer;
                Bounds b = c.bounds;
                string what = $"{c.gameObject.name} (layer {layer} {LayerMask.LayerToName(layer)}, {((solid & 1 << layer) != 0 ? "counts" : "doesn't count")}{(c.isTrigger ? ", trigger" : "")}, {b.min.y - feet.y:0.0} to {b.max.y - feet.y:0.0} m)";
                if (!seen.Contains(what))
                    seen.Add(what);
            }
            log.Msg($"Road: around you (your layer {mine} {LayerMask.LayerToName(mine)}): {string.Join("; ", seen)}.");
        }
        catch (Exception ex)
        {
            log.Msg($"Road: what's around you couldn't be listed: {ex.Message}");
        }
    }

    /// <summary>For the log: what the found way passes through at knee, hip and chest height, though the search let it by.</summary>
    private void Crossed(IReadOnlyList<Step3>? way)
    {
        if (way == null || way.Count < 2)
            return;
        try
        {
            List<string> seen = new();
            HashSet<string> names = new();
            float down = 0f, worst = 0f;
            Step3 where = way[0];
            for (int i = 1; i < way.Count; i++)
            {
                Step3 a = way[i - 1], b = way[i];
                float run = Mathf.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                if (a.Y - b.Y > 0.3f && (a.Y - b.Y > run || ground!.Steep(a) || ground.Steep(b)))
                {
                    down += a.Y - b.Y;
                    if (a.Y - b.Y > worst)
                        (worst, where) = (a.Y - b.Y, a);
                }
                foreach (float up in Heights)
                {
                    if (seen.Count >= 10 || !Physics.Linecast(new Vector3(a.X, a.Y + up, a.Z), new Vector3(b.X, b.Y + up, b.Z), out RaycastHit hit, ~(1 << mine), QueryTriggerInteraction.Ignore) || hit.collider == null)
                        continue;
                    GameObject thing = hit.collider.gameObject;
                    if (!names.Add($"{thing.name} {thing.layer}"))
                        continue;
                    Bounds box = hit.collider.bounds;
                    seen.Add($"{thing.name} (layer {thing.layer} {LayerMask.LayerToName(thing.layer)}, {((solid & 1 << thing.layer) != 0 ? "counts" : "doesn't count")}, {up:0.0} m up at {hit.point.x:0.0}, {hit.point.y:0.0}, {hit.point.z:0.0}, it's {box.size.x:0.0} x {box.size.y:0.0} x {box.size.z:0.0} m, from {box.min.y - hit.point.y + up:0.0} to {box.max.y - hit.point.y + up:0.0} m above the ground)");
                }
            }
            log.Msg($"Road: the way slides down {down:0.0} m in all{(worst > 0f ? $", most at {where.X:0}, {where.Y:0}, {where.Z:0}" : "")}; it passes through: {(seen.Count == 0 ? "nothing" : string.Join("; ", seen))}.");
        }
        catch (Exception ex)
        {
            log.Msg($"Road: the way couldn't be looked over: {ex.Message}");
        }
    }

    private static readonly float[] Heights = { 0.35f, 0.7f, 1.2f };

    private void Search(float milliseconds)
    {
        if (search == null)
            return;
        watch.Restart();
        if (hurry > 0f && Time.realtimeSinceStartup > hurryUntil)
            hurry = 0f; // left on: a mod that hurries waits for seconds, not longer
        milliseconds = Mathf.Max(milliseconds, hurry);
        given = Mathf.Max(given, milliseconds);
        long until = (long)(milliseconds * Stopwatch.Frequency / 1000f);
        search.Work(() => watch.ElapsedTicks >= until);
        spent += (float)watch.Elapsed.TotalSeconds;
        pace.Worked((float)watch.Elapsed.TotalMilliseconds);
        if (!search.Finished && spent >= (patient ? LongestForMods : Longest))
            search.GiveUp(); // what's left is quick: making the road straight
        if (!search.Finished)
            return;
        found = search.Road.ToList();
        hurry = 0f;
        Crossed(search.Walked);
        none = found.Count == 0;
        ice = found.Any(OnIce);
        shortBy = search.Partly ? search.Short : 0f;
        log.Msg($"Road: {(none ? "no way" : $"{RoadSearch.Length(found):0} m, {found.Count} corners")}, looked at {search.Looked} spots in {spent:0.00} s, up to {given:0.0} ms a frame{(shortBy > 0f ? $", ends {shortBy:0} m from the marker" : "")}{(search.Story != "" ? $" ({search.Story})" : "")}{(none || shortBy > 0f ? $", got as far as {search.Closest.X:0}, {search.Closest.Y:0}, {search.Closest.Z:0}" : "")}{(search.Beside > 0 ? $", began beside you (try {search.Beside}, {search.Begins:0.0} m off)" : "")}; {search.Ends}; {ground!.Asked} questions; stopped by no ground {ground.NoGround}, steep {ground.TooSteep}, high {ground.TooHigh}, no room {ground.NoRoom}.{Outdoors()}");
        given = 0f;
        ground = null;
        search = null;
        dirty = true;
    }

    // ---- on the map ----

    /// <summary>The map has been opened, or shows another region.</summary>
    public void Open(Panel_Map panel, GameObject parent, string shown, Atlas from, Ui.Maker maker, int at)
    {
        Close();
        (map, root, atlas, make, depth) = (panel, parent, from, maker, at);
        if (region != "" && region == shown && !Holds() && !Shorten())
            Start(); // you've moved since
        dirty = true;
        Make();
    }

    public void Close()
    {
        root = holder = null; // these go with the map's own things
        mark = wave = null;
        text = null;
        dots.Clear();
        used = 0;
        spots.Clear();
        pace.Stop(log, "map closed");
    }

    /// <summary>What was found, or is being looked for, still starts where you are.</summary>
    private bool Holds()
    {
        GameObject you = GameManager.GetPlayerObject();
        return problem == "" && (search != null || found.Count > 0 || none || stopped) && you != null && Same(scene) && Vector3.Distance(you.transform.position, from) < Moved;
    }

    // ---- with the map closed ----

    private const float Quiet = 1.5f; // milliseconds of a frame that aren't felt while you play; more only where frames have room
    private readonly RoadShare outside = new();
    private RoadSearch? outsideFor;
    private readonly float[] calm = new float[32], ordered = new float[32]; // frames while you play and nothing is looked for
    private int calmNext, calmCount, outFrames, outSlow;
    private float outUsual, outSum, outWorst;

    /// <summary>
    /// The map is closed: goes on looking, a little each frame. It begins with a share that isn't felt and takes more only
    /// while the frames stay as long as they were before, the same rule as on the map. At a fixed millisecond and a half a
    /// frame, a search of three seconds took half a minute on a computer that draws sixty frames a second.
    /// </summary>
    public void KeepLooking()
    {
        float frame = Time.unscaledDeltaTime * 1000f;
        if (search == null)
        {
            if (frame < 100f) // not a loading screen
            {
                calm[calmNext] = frame;
                calmNext = (calmNext + 1) % calm.Length;
                calmCount = Math.Min(calmCount + 1, calm.Length);
            }
            return;
        }
        if (!Same(scene))
        {
            search = null;
            return;
        }
        if (search != outsideFor)
        {
            outsideFor = search;
            outUsual = 0f; // not known: the share stays where it's safe
            if (calmCount >= 8)
            {
                Array.Copy(calm, ordered, calmCount);
                Array.Sort(ordered, 0, calmCount);
                outUsual = ordered[calmCount / 2];
            }
            outside.Begin(outUsual, Quiet);
            outFrames = outSlow = 0;
            outSum = outWorst = 0f;
        }
        else
        {
            if (outUsual > 0f)
                outside.Frame(frame);
            outFrames++;
            outSum += frame;
            outWorst = Mathf.Max(outWorst, frame);
            if (frame > outUsual * 1.5f + 2f)
                outSlow++;
        }
        Search(outUsual > 0f ? outside.Now : Quiet);
    }

    /// <summary>For the log: how the frames were while the look went on with the map closed.</summary>
    private string Outdoors()
    {
        if (search != outsideFor || outFrames == 0)
            return "";
        string text = $" Map closed for {outFrames} frames: {(outUsual > 0f ? $"{outUsual:0.0} ms a frame before" : "frames before not known")}, {outSum / outFrames:0.0} while looking (longest {outWorst:0.0}, {outSlow} noticeably longer), our part up to {(outUsual > 0f ? outside.Reached : Quiet):0.0} ms.";
        outFrames = 0;
        return text;
    }

    public bool At(Vector2 spot, float zoom) => Set && holder != null && Vector2.Distance(spot, Flat(goal.x, goal.y)) * zoom < 14f;

    private Vector2 Flat(float x, float z)
    {
        Vector3 at = map!.WorldPositionToMapPosition(region, new Vector3(x, 0f, z));
        return new Vector2(at.x, at.y);
    }

    public void Work(string shown, float zoom, float grow)
    {
        if (root == null || map == null)
            return;
        bool here = region != "" && region == shown;
        pace.Frame(Time.unscaledDeltaTime, here && search != null, log);
        if (here && search != null)
        {
            if (search != shared)
            {
                shared = search;
                share.Begin(pace.Usual, Mathf.Clamp(pace.Usual * Share, 1f, 3f));
            }
            else
            {
                share.Frame(Time.unscaledDeltaTime * 1000f);
            }
            Search(share.Now);
        }
        if (holder == null)
            return;
        if (holder.activeSelf != here)
            holder.SetActive(here);
        if (!here)
            return;
        if (search != null && spent > 0.08f && found.Count == 0 && Mathf.Abs(search.ToGo - shownToGo) >= 10f)
        {
            shownToGo = search.ToGo;
            dirty = true;
        }
        // the dots are made while it looks, a few in each frame; what's missing joins the road from your end on
        for (int i = 0; i < Ahead && dots.Count < (spots.Count > 0 ? 0 : MostDots); i++)
            AddDot();
        long before = Stopwatch.GetTimestamp();
        if (dirty)
            Draw();
        if (mark == null || wave == null || text == null)
            return;
        mark.transform.localScale = text.transform.localScale = new Vector3(grow, grow, 1f);
        Vector2 at = Flat(goal.x, goal.y);
        text.transform.localPosition = new Vector3(at.x, at.y - 15f * grow, 0f);
        float beat = search != null ? Mathf.Repeat(Time.unscaledTime, 1.1f) / 1.1f : 0f; // it breathes while it looks
        wave.enabled = search != null;
        wave.transform.localScale = new Vector3(grow * (1f + beat), grow * (1f + beat), 1f);
        wave.alpha = 0.6f * (1f - beat);
        if (dirty || Mathf.Abs(zoom - drawnAt) > 0.001f)
            Lay(zoom, grow);
        dirty = false;
        Lengthen(grow);
        pace.Drew((Stopwatch.GetTimestamp() - before) * 1000f / Stopwatch.Frequency);
    }

    /// <summary>Everything but the dots, when the map opens: making it at the click would be felt.</summary>
    private void Make()
    {
        Color ink = new(0.97f, 0.95f, 0.88f, 0.95f);
        holder = NGUITools.AddChild(root!);
        holder.name = "Road";
        mark = make!(holder, "Marker", atlas!.PinSheet(), new Rect(0f, 0f, 1f, 1f), 26f, 26f, depth + 34, ink);
        wave = make(holder, "Wave", atlas.Sheet(), atlas.Cell("ring"), 26f, 26f, depth + 33, ink);
        text = Ui.Label(holder, map!, depth + 35, 12, UIWidget.Pivot.Top);
        Ui.Shaded(text);
        holder.SetActive(false);
    }

    private void AddDot()
    {
        UITexture dot = make!(holder!, "Step", atlas!.Sheet(), atlas.Cell("dot"), 8f, 8f, depth - 2, new Color(0.97f, 0.95f, 0.88f, 0.85f));
        dot.gameObject.SetActive(false);
        dots.Add(dot);
    }

    private void Draw()
    {
        Vector2 at = Flat(goal.x, goal.y);
        mark!.transform.localPosition = wave!.transform.localPosition = new Vector3(at.x, at.y, 0f);
        string length = $"{Mathf.RoundToInt(RoadSearch.Length(found) / 10f) * 10} m";
        if (problem != "")
            text!.text = problem;
        else if (search != null && found.Count == 0)
            text!.text = shownToGo > 0f ? $"Looking for a way, {Mathf.RoundToInt(shownToGo / 10f) * 10} m left" : "Looking for a way";
        else if (none)
            text!.text = "No way found on foot";
        else
            text!.text = length + (shortBy > 0f ? $", ends {Mathf.RoundToInt(shortBy)} m away" : "") + (ice ? ", maybe over thin ice" : "");
        Ui.Finish(text);
    }

    private void Lay(float zoom, float grow)
    {
        drawnAt = zoom;
        if (!dirty && used > 0 && Mathf.Abs(Mathf.Log(zoom / spacedAt)) < 0.15f)
        {
            // while you zoom the dots stay where they are and only keep their size
            Vector3 size = new(grow, grow, 1f);
            for (int i = 0; i < used; i++)
                dots[i].transform.localScale = size;
            return;
        }
        spacedAt = zoom;
        List<(float x, float y)> line = found.Select(p => Flat(p.X, p.Z)).Select(p => (p.x, p.y)).ToList();
        float whole = 0f;
        for (int i = 1; i < line.Count; i++)
            whole += Vector2.Distance(new Vector2(line[i].x, line[i].y), new Vector2(line[i - 1].x, line[i - 1].y));
        spots = RoadSearch.Dots(line, Mathf.Max(6.5f * grow, whole / MostDots), MostDots);
        for (int i = 0; i < used; i++)
        {
            if (i < spots.Count)
                Put(i, grow);
            else
                dots[i].gameObject.SetActive(false);
        }
        used = Math.Min(used, spots.Count);
    }

    private void Put(int i, float grow)
    {
        dots[i].transform.localPosition = new Vector3(spots[i].x, spots[i].y, 0f);
        dots[i].transform.localScale = new Vector3(grow, grow, 1f);
    }

    /// <summary>The road appears from you towards the marker; that takes a few frames instead of one long one.</summary>
    private void Lengthen(float grow)
    {
        for (int fresh = 0; used < spots.Count; used++)
        {
            if (used >= dots.Count)
            {
                if (fresh++ >= AtOnce)
                    return;
                AddDot();
            }
            Put(used, grow);
            dots[used].gameObject.SetActive(true);
        }
    }

    /// <summary>Goes through a tiny made-up search once, so the first real one doesn't wait for its code to get ready.</summary>
    public static void WarmUp()
    {
        bool Ray(float x, float top, float z, float deep, out float y, out float flat)
        {
            y = 0f;
            flat = 1f;
            return top <= deep;
        }
        RoadGround flat = new(0f, 0f, 0.2f, 40f, Ray, (x, _, z) => MathF.Abs(x - 6f) < 0.6f && MathF.Abs(z) < 30f);
        RoadSearch made = new(new Step3(0f, 0f, 0f), 12f, 0f, 2.5f, flat.Walk, _ => 1f, (_, _) => new[] { 0f });
        made.Work(() => made.Looked > 3000);
        made.GiveUp();
        RoadSearch.Dots(new[] { (0f, 0f), (1f, 1f) }, 0.5f, 5);
    }
}

/// <summary>
/// Times the frames around a road search, so the log shows whether you'd have noticed it: before the marker, while it
/// looked, and the second after.
/// </summary>
internal sealed class Pace
{
    private readonly float[] last = new float[40]; // frames with the map open and nothing to look for, milliseconds
    private readonly float[] sorted = new float[40];
    private int next, count, frames, slow, tail;
    private float sum, worst, work, draw, usual, tailWorst, tailLeft;
    private bool looking, worked;

    /// <summary>What a frame usually takes with the map open.</summary>
    public float Usual
    {
        get
        {
            if (count == 0)
                return 12f;
            Array.Copy(last, sorted, count);
            Array.Sort(sorted, 0, count);
            return sorted[count / 2];
        }
    }

    public void Worked(float ms)
    {
        work = Mathf.Max(work, ms);
        worked = true;
    }

    public void Drew(float ms) => draw = Mathf.Max(draw, ms);

    /// <summary>Once a frame while the map is open. The time belongs to the frame before.</summary>
    public void Frame(float seconds, bool searching, MelonLogger.Instance log)
    {
        float ms = seconds * 1000f;
        if (searching && !looking)
        {
            // a new search; what's still open from the one before is done with
            Stop(log, "new marker");
            looking = true;
            usual = Usual;
            draw = 0f;
            return;
        }
        if (looking)
        {
            frames++;
            sum += ms;
            worst = Mathf.Max(worst, ms);
            if (ms > usual * 1.5f + 2f)
                slow++;
            if (!searching)
            {
                looking = false;
                tailLeft = 1f;
            }
            return;
        }
        if (tailLeft > 0f)
        {
            tail++;
            tailLeft -= seconds;
            tailWorst = Mathf.Max(tailWorst, ms);
            if (tailLeft <= 0f)
                Stop(log, "");
            return;
        }
        last[next] = ms;
        next = (next + 1) % last.Length;
        count = Math.Min(count + 1, last.Length);
    }

    public void Stop(MelonLogger.Instance log, string why)
    {
        if (frames > 0 || worked && looking)
            log.Msg($"Road pace: a frame took {usual:0.0} ms before; while looking {sum / Math.Max(1, frames):0.0} (longest {worst:0.0}, {slow} of {frames} noticeably longer); in the second after, longest {tailWorst:0.0} ({tail} frames). Our own part of a frame: looking up to {work:0.0}, drawing up to {draw:0.0}.{(why != "" ? $" Cut short: {why}." : "")}");
        frames = slow = tail = 0;
        sum = worst = work = draw = tailWorst = tailLeft = 0f;
        looking = worked = false;
    }
}
