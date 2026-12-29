using System;
using System.Collections;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace Journeys;

/// <summary>
/// A journey to a marker on another region's map. It's a chain of ordinary trips: the road to the way out of this
/// region, the game's own change of region, and on from where you come in, until the last road ends at the marker.
/// Whatever stops one of the trips stops the journey, and the marker goes back to where you set it.
/// </summary>
public sealed partial class JourneysMod
{
    private enum Step { Map, Road, Plan, Walk, Load, Land }

    /// <summary>A marker in another region, and how to get there from where you stand.</summary>
    private sealed class Offer
    {
        public string Map = "", Scene = "", Name = "", From = "";
        public float X, Z;
        public List<Way>? Route;   // null: no open way known
        public int Ways;           // how many of them the journey takes by itself; the rest leads through places without a map
        public float Made;
        public bool Told;
        public Regions.Stop? Rope; // where the first stretch ends already, because you have to climb there
        public List<Regions.Stop> Ropes = new(); // all the ropes in this region on the way
        public string Why = "";    // why there's no way, if it isn't only that none is known
        public bool Whole => Rope == null && Route != null && Ways == Route.Count;
    }

    private sealed class Far
    {
        public Offer To = null!;
        public int Leg;            // the way it's heading for; past the last one, the marker itself
        public Step Step;
        public float Since, Calm, NextTry, Rest;
        public float Hurried;      // the "Since" of the wait whose road search was told to hurry
        public float HurryAgain;   // Map Markers ends a hurry by itself after 12 s
        public int Tries;
        public const float Short = 45f; // metres missing at the end of a road that you're told about
        public bool Loaded;
        public bool Near;          // this stretch's road ends in front of the way
        public Regions.Stop? Rope; // this stretch only goes to a rope, and you climb it yourself
        public bool Ridge;         // this stretch only goes back along a known way to where roads begin
        public bool Back;          // that was done once on this journey
        public Plan? Plan;
        public bool Last => Leg >= To.Route!.Count;
        public bool Crossing => Leg < To.Ways;
    }

    private bool toldStory;
    private Offer? offer;
    private Far? far;
    private (string Map, float X, float Z)? pending; // the marker to put back after a journey that didn't get there
    private (string Map, float X, float Z) lastSet;   // what the journey set the marker to itself
    private Dictionary<string, string>? sceneOf;      // by the name of its map
    private readonly List<LoadScene> doors = new();
    private float doorsAt = -10f;
    private string doorsIn = "";

    private (string Map, float X, float Z, string From, string Text) early = ("", 0f, 0f, "", ""); // a road that ends too soon, once you've been told
    private Vector3 earlyAt;
    private float noneSince;
    private float shutAt = -10f; // when the journey closed the map itself
    private (string Map, float X, float Z, string From, string Text) refused = ("", 0f, 0f, "", ""); // why the last journey ended on the open map
    private Vector3 refusedAt;
    private float refusedSince;
    private const float Close = 10f; // metres from the end of a road to the way out, at most

    private static string Here()
    {
        string scene = GameManager.m_ActiveScene ?? "";
        return scene.EndsWith("_Opt", StringComparison.OrdinalIgnoreCase) ? scene[..^4] : scene;
    }

    private static bool Same(string? a, string? b)
    {
        static string Bare(string? name) => name == null ? "" : name.EndsWith("_Opt", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return string.Equals(Bare(a), Bare(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Outdoors, with a map and roads. The game knows; the table is only asked when it doesn't answer.</summary>
    private static bool HasMap(string scene)
    {
        try
        {
            return RegionManager.SceneIsRegion(scene);
        }
        catch
        {
            return Regions.HasMap(scene);
        }
    }

    private static string NameOf(string scene)
    {
        string key = Regions.Scenes.TryGetValue(scene, out var known) ? known.Name : "";
        string name = key != "" ? Localization.Get(key) ?? "" : "";
        return name == "" || name == key || name.StartsWith("SCENENAME", StringComparison.OrdinalIgnoreCase) ? "" : name;
    }

    private string SceneOf(Panel_Map map, string region)
    {
        if (sceneOf == null)
        {
            sceneOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string scene in Regions.Scenes.Keys)
            {
                string name = "";
                try
                {
                    name = map.GetMapNameOfScene(scene) ?? "";
                }
                catch
                {
                    // then it goes by its own name
                }
                sceneOf.TryAdd(name != "" ? name : scene, scene);
            }
        }
        return sceneOf.TryGetValue(region, out string? found) ? found : Regions.Scenes.ContainsKey(region) ? region : "";
    }

    /// <summary>The ways out of the place you're in, as the game has them right now.</summary>
    private List<LoadScene> Doors()
    {
        string here = Here();
        if (doorsIn == here && Time.unscaledTime - doorsAt < 3f)
            return doors;
        (doorsIn, doorsAt) = (here, Time.unscaledTime);
        doors.Clear();
        var all = LoadScene.m_LoadScenesList;
        for (int i = 0; all != null && i < all.Count; i++)
        {
            if (all[i] != null)
                doors.Add(all[i]);
        }
        if (doors.Count == 0)
        {
            // the game's own list should have them; if it doesn't, they're looked for in the place itself
            foreach (LoadScene door in UnityEngine.Object.FindObjectsOfType<LoadScene>())
                doors.Add(door);
        }
        return doors;
    }

    /// <summary>The way as it stands in the world, if you can take it now: there, switched on and not locked.</summary>
    private LoadScene? Live(Way way)
    {
        LoadScene? best = null;
        float bestAway = 60f;
        foreach (LoadScene door in Doors())
        {
            if (door == null || !door.gameObject.activeInHierarchy || !door.m_Active || !Same(door.GetSceneToLoad(), way.To))
                continue;
            if (!string.Equals(door.m_ExitPointName ?? "", way.Exit, StringComparison.OrdinalIgnoreCase))
                continue;
            Vector3 at = door.transform.position;
            float away = new Vector2(at.x - way.DoorX, at.z - way.DoorZ).magnitude;
            if (away < bestAway)
                (best, bestAway) = (door, away);
        }
        return best != null && !best.IsLocked() ? best : null;
    }

    private bool Usable(Way way)
    {
        try
        {
            return Live(way) != null;
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning($"Journey: couldn't look at the way to {way.To}: {ex.Message}");
            return false;
        }
    }

    /// <summary>On the open map, with no road in this region: is the marker in another one, and is there a way.</summary>
    private void LookFar(Panel_Map map)
    {
        string here = GameManager.m_ActiveSceneIsRegion ? map.GetMapNameOfCurrentScene() ?? "" : "";
        if (here != "" && Switches.Regions && !GameManager.IsStoryMode())
        {
            // the ways between regions were read from the Story's places; elsewhere they may not be the same
            if (!toldStory)
                LoggerInstance.Msg("Journey: travel to other regions is for the Story only, so it's off in this game.");
            (toldStory, here) = (true, "");
        }
        if (here == "" || !Switches.Regions || !Link.CanSet || !Link.Marker(out string region, out Vector2 goal))
        {
            offer = null;
            return;
        }
        string from = Here();
        Vector3 you = GameManager.GetPlayerTransform().position;
        if (string.Equals(region, here, StringComparison.OrdinalIgnoreCase))
        {
            LookUp(region, goal, from, you);
            return;
        }
        if (offer != null && offer.Map == region && offer.X == goal.x && offer.Z == goal.y && offer.From == from && Time.unscaledTime - offer.Made < 2f)
            return;
        bool told = offer != null && offer.Map == region && offer.X == goal.x && offer.Z == goal.y && offer.From == from && offer.Told;
        string scene = SceneOf(map, region);
        Offer now = new() { Map = region, Scene = scene, X = goal.x, Z = goal.y, From = from, Made = Time.unscaledTime, Told = told };
        now.Name = scene != "" ? NameOf(scene) : "";
        if (now.Name == "")
            now.Name = "the marker";
        now.Route = scene == "" ? null : Regions.Route(from, you.x, you.z, scene, goal.x, goal.y, Usable);
        if (now.Route != null && now.Route.Count == 0)
            now.Route = null; // the same place under another name: nothing to plan
        now.Ways = now.Route == null ? 0 : Regions.Outdoors(now.Route, HasMap);
        if (now.Route != null)
            now.Ropes = Regions.Ropes(from, you.x, you.y, you.z, now.Route[0].X, now.Route[0].Z, true);
        now.Rope = now.Ropes.Count > 0 ? now.Ropes[0] : null;
        if (Closed(now.Ropes))
            (now.Route, now.Why) = (null, NoRope); // never down a rope into a place with no way on
        if (offer == null || offer.Map != region || offer.X != goal.x || offer.Z != goal.y || (offer.Route == null) != (now.Route == null))
        {
            LoggerInstance.Msg(now.Route == null
                ? $"Journey: no open way known from {from} to {region} ({scene}){(now.Why != "" ? ": a rope on it isn't hanging" : "")}."
                : $"Journey: to {region} by {string.Join(", ", now.Route.ConvertAll(w => w.To))}; {now.Ways} of {now.Route.Count} ways outdoors.");
            detail = "";
        }
        offer = now;
    }

    /// <summary>A rope is known between you and the marker, which is in the region you're in. A road can't lead there then, however far one goes.</summary>
    private bool Roped(Panel_Map map)
    {
        if (!Switches.Regions || !GameManager.m_ActiveSceneIsRegion || !Link.Marker(out string region, out Vector2 goal))
            return false;
        if (!string.Equals(region, map.GetMapNameOfCurrentScene() ?? "", StringComparison.OrdinalIgnoreCase))
            return false;
        Vector3 you = GameManager.GetPlayerTransform().position;
        return Regions.Ropes(Here(), you.x, you.y, you.z, goal.x, goal.y, false).Count > 0;
    }

    /// <summary>The marker is in this region and no road leads there. If a rope is in between, the journey can go that far.</summary>
    private float nextStop;
    private (string Map, float X, float Z)? stopped; // the marker whose road search was ended here, because a rope is in between

    private void LookUp(string region, Vector2 goal, string from, Vector3 you)
    {
        // not waited for Map Markers here: it looks for a long time for a road that can't be, where only a rope leads on
        List<Regions.Stop> ropes = Regions.Ropes(from, you.x, you.y, you.z, goal.x, goal.y, false);
        if (ropes.Count == 0)
        {
            if (stopped is (string map, float x, float z) && map == region && x == goal.x && z == goal.y)
            {
                // its search was ended while a rope was in between; now there's none, so its road is looked for again, once
                stopped = null;
                if (!Link.Searching())
                {
                    LoggerInstance.Msg("Journey: no rope is in between any more, so the marker's road is looked for again.");
                    Link.Set(region, goal.x, goal.y, 2.5f);
                    return;
                }
            }
            NoRoad(region, goal, from, you);
            return;
        }
        Regions.Stop stop = ropes[0];
        noneSince = 0f;
        if (Link.Searching() && Time.unscaledTime >= nextStop)
        {
            // the marker's own road can't be found, however long it's looked for
            nextStop = Time.unscaledTime + 1f;
            if (Link.Stop())
            {
                stopped = (region, goal.x, goal.y);
                LoggerInstance.Msg("Journey: a rope is in between, so the search for the marker's own road is ended.");
            }
        }
        bool closed = Closed(ropes); // looked at again and again: a rope may have been hung since
        if (offer != null && offer.Map == region && offer.X == goal.x && offer.Z == goal.y && offer.From == from && offer.Rope != null && offer.Why == (closed ? NoRope : ""))
            return;
        LoggerInstance.Msg($"Journey: {stop.What} at {stop.X:0}, {stop.Z:0} is between you and the marker, {ropes.Count} in all{(closed ? "; one that leads up isn't hanging, so there's no way" : "")}.");
        offer = new Offer { Map = region, Scene = from, X = goal.x, Z = goal.y, From = from, Made = Time.unscaledTime, Name = stop.What, Route = closed ? null : new List<Way>(), Rope = stop, Ropes = ropes, Why = closed ? NoRope : "" };
        detail = "";
    }

    /// <summary>Map Markers found no road to a marker in this region: the strip says so, and the key isn't pressed for nothing.</summary>
    private void NoRoad(string region, Vector2 goal, string from, Vector3 you)
    {
        if (Link.Searching() || new Vector2(you.x - goal.x, you.z - goal.y).magnitude < 60f)
        {
            (offer, noneSince) = (null, 0f);
            return;
        }
        if (noneSince == 0f)
            noneSince = Time.unscaledTime;
        if (Time.unscaledTime - noneSince < 1.2f)
        {
            offer = null; // Map Markers may only just be starting to look
            return;
        }
        if (offer != null && offer.Route == null && offer.Map == region && offer.X == goal.x && offer.Z == goal.y && offer.From == from)
            return;
        LoggerInstance.Msg($"Journey: no road from {you.x:0}, {you.y:0}, {you.z:0} to the marker at {goal.x:0}, {goal.y:0}.");
        offer = new Offer { Map = region, Scene = from, X = goal.x, Z = goal.y, From = from, Made = Time.unscaledTime, Name = "your marker" };
        detail = "";
    }

    /// <summary>What the whole way would cost, as far as it can be known from here. The roads in the other regions aren't known yet.</summary>
    private void ForecastFar(Offer to)
    {
        nextWords = Time.unscaledTime + 1f;
        Vector3 you = GameManager.GetPlayerTransform().position;
        List<Way> route = to.Route!;
        float metres = to.Rope is Regions.Stop rope ? Regions.Metres(rope, you.x, you.z) : Regions.Metres(route, you.x, you.z, 0, to.Whole ? route.Count : to.Ways + 1, to.Whole, to.X, to.Z);
        float hours = Trip.HoursFor(metres, stride.Now());
        Need[] needs = Costs.Now();
        Fill(needs, hours);
        string through = "";
        for (int i = 0; to.Rope == null && i < to.Ways && i < route.Count - 1; i++)
        {
            string name = NameOf(route[i].To);
            if (name != "")
                through += (through == "" ? "" : ", ") + name;
        }
        detail = $"Roughly {Pace.Metres(metres)}, about {Pace.Hours(hours)}";
        if (to.Whole)
            detail += through == "" ? "" : $", through {through}";
        else if (to.Rope != null && route.Count > 0)
            detail += $", as far as {to.Rope.Value.What}";
        else if (to.Rope == null)
            detail += $", as far as {Passage(route[to.Ways].To)}";
        int first = Need.First(needs, hours);
        warning = first >= 0 ? $"{needs[first].Trouble} after roughly {Pace.Metres(metres * needs[first].Lasts / hours)}" : Rest(to);
        if (Told(to))
            warning = early.Text + (first >= 0 ? ". " + warning : "");
        else if (Refused(to))
            warning = refused.Text + (first >= 0 ? ". " + warning : "");
    }

    /// <summary>Whether you were told, about here, that the road to this place ends too soon.</summary>
    private bool Told(Offer to) => early.Text != "" && early.Map == to.Map && early.X == to.X && early.Z == to.Z && early.From == Here()
        && Vector3.Distance(earlyAt, GameManager.GetPlayerTransform().position) < 30f;

    /// <summary>Whether a journey to this place ended here on the open map a little while ago, with a reason that's still worth reading.</summary>
    private bool Refused(Offer to) => refused.Text != "" && refused.Map == to.Map && refused.X == to.X && refused.Z == to.Z && refused.From == Here()
        && Time.unscaledTime - refusedSince < 90f && Vector3.Distance(refusedAt, GameManager.GetPlayerTransform().position) < 30f;

    /// <summary>What's left to do yourself after the journey, so that it's known before it starts.</summary>
    private string Rest(Offer to)
    {
        List<Way> route = to.Route!;
        if (to.Rope is Regions.Stop first)
        {
            bool cave = route.Count > 0 && Regions.IsCave(route[0].To);
            string rest = to.Ropes.Count >= 2 ? cave ? "Then two ropes and a cave, on foot" : "Then two ropes, on foot" : cave ? "Then a rope and a cave, on foot" : "Then you climb";
            return first.AtTop && Hangs(first) == false ? rest + ". No rope hangs there: bring one" : rest;
        }
        if (to.Whole)
            return "";
        Way next = route[to.Ways];
        if (!Regions.IsCave(next.To))
            return "From there you walk on yourself";
        if (to.Ways + 1 < route.Count)
        {
            Way on = route[to.Ways + 1];
            bool goal = to.Ways + 2 >= route.Count;
            List<Regions.Stop> ropes = Regions.Ropes(on.To, on.ToX, on.ToY, on.ToZ, goal ? to.X : route[to.Ways + 2].X, goal ? to.Z : route[to.Ways + 2].Z, !goal);
            // that place isn't loaded, so nobody can look whether a rope that leads up hangs: it's said instead
            int up = ropes.FindIndex(rope => !rope.AtTop && !rope.Fixed);
            if (ropes.Count >= 2)
                return "Then a cave and two ropes, on foot" + (up == 0 ? ". The first must already hang" : up > 0 ? ". The second must already hang" : "");
            if (ropes.Count == 1)
                return "Then a cave and a rope, on foot" + (up == 0 ? ". It must already hang" : "");
        }
        return "Then a cave, on foot";
    }

    private const string NoRope = "A rope on the way isn't hanging, so it's closed";
    private readonly Dictionary<(float, float), (float At, bool? Hangs)> ropesSeen = new();

    /// <summary>Whether a rope hangs, as the game has it right now. Null where that can't be told.</summary>
    private bool? Hangs(Regions.Stop rope)
    {
        var key = (rope.TopX, rope.TopZ);
        if (ropesSeen.TryGetValue(key, out var seen) && Time.unscaledTime - seen.At < 2f && Time.unscaledTime >= seen.At)
            return seen.Hangs;
        bool? hangs = null;
        try
        {
            var all = RopeAnchorPoint.m_RopeAnchorPoints;
            for (int i = 0; all != null && i < all.Count; i++)
            {
                RopeAnchorPoint tied = all[i];
                if (tied == null)
                    continue;
                Vector3 at = tied.transform.position;
                if (new Vector2(at.x - rope.TopX, at.z - rope.TopZ).magnitude < 12f)
                {
                    hangs = tied.m_RopeDeployed;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning($"Journey: couldn't look at the rope at {rope.TopX:0}, {rope.TopZ:0}: {ex.Message}");
        }
        if (!ropesSeen.TryGetValue(key, out var before) || before.Hangs != hangs)
            LoggerInstance.Msg($"Journey: the rope tied at {rope.TopX:0}, {rope.TopZ:0} {(hangs == null ? "wasn't found here" : hangs.Value ? "hangs" : "doesn't hang")}.");
        ropesSeen[key] = (Time.unscaledTime, hangs);
        return hangs;
    }

    /// <summary>A rope on the way that you'd come to from below doesn't hang. It can only be hung from its top.</summary>
    private bool Closed(List<Regions.Stop> ropes)
    {
        foreach (Regions.Stop rope in ropes)
        {
            if (!rope.AtTop && Hangs(rope) == false)
                return true;
        }
        return false;
    }

    private static string Passage(string scene)
    {
        if (Regions.IsCave(scene))
            return "the cave";
        string name = NameOf(scene);
        return name != "" ? name : "the passage";
    }

    /// <summary>After a journey that didn't get there, the marker goes back to where you set it, unless you've set another since.</summary>
    private void Restore()
    {
        if (pending is not (string map, float x, float z))
            return;
        pending = null;
        if (!Link.CanSet || !Link.Marker(out string region, out Vector2 goal) || region != lastSet.Map || goal.x != lastSet.X || goal.y != lastSet.Z)
            return;
        Link.Set(map, x, z, 2.5f);
        LoggerInstance.Msg($"Journey: the marker is back in {map}.");
    }

    private void StartFar(Offer to)
    {
        string no = Unfit();
        if (no == "" && GameManager.m_BlockSceneTransition)
            no = "You can't leave this place right now";
        if (no != "")
        {
            LoggerInstance.Msg($"Journey: {no}.");
            Show(() => Bar.Say(LoggerInstance, no));
            quietUntil = Time.unscaledTime + 3f;
            return;
        }
        far = new Far { To = to, Step = Step.Map, Since = Time.unscaledTime };
        (pending, lastSet) = (null, default);
        LoggerInstance.Msg($"Journey: sets out for {to.Map}, {to.X:0}, {to.Z:0}, by {to.Route!.Count} ways.");
        offer = null;
        (plan, seen) = (null, null);
    }

    private void Go(Far now, Step next) => (now.Step, now.Since, now.Calm, now.NextTry, now.Tries) = (next, Time.unscaledTime, Time.unscaledTime, 0f, 0);

    /// <summary>The journey is over, wherever it got to. Says so in the game's own way if there's something to say.</summary>
    private void EndFar(string why, string say, bool keep)
    {
        Far? now = far;
        far = null;
        if (now == null)
            return;
        LoggerInstance.Msg($"Journey: ends in {Here()} on stretch {now.Leg + 1} of {now.To.Route!.Count + 1}, {why}.");
        if (keep && lastSet != (now.To.Map, now.To.X, now.To.Z))
            pending = (now.To.Map, now.To.X, now.To.Z);
        string[] lines = say.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length > 0 && Time.unscaledTime - shutAt > 0.3f && InterfaceManager.TryGetPanel(out Panel_Map map) && map != null && map.IsEnabled())
        {
            // the game's own messages don't show over the open map, so the strip says it
            // for a moment by itself, and after that as the warning of the offer, for as long as you stand there
            string first = lines[0];
            detail = "";
            Show(() => Bar.Say(LoggerInstance, first));
            (shown, quietUntil) = (true, Time.unscaledTime + 3.2f);
            refused = (now.To.Map, now.To.X, now.To.Z, Here(), first);
            (refusedAt, refusedSince) = (GameManager.GetPlayerTransform().position, Time.unscaledTime);
            LoggerInstance.Msg($"Journey: the strip says \"{first}\".");
            return;
        }
        foreach (string line in lines)
            Try(() => HUDMessage.AddMessage(line, Reading(line), false, false));
    }

    /// <summary>Seconds a line stays on the screen: long enough to read it and take in what to do.</summary>
    private static float Reading(string line) => Mathf.Clamp(2f + 0.5f * line.Split(' ').Length, 4f, 9f);

    /// <summary>
    /// The turns of a stop's known way that lie ahead of a spot, towards the stop or back from it. Null if the spot isn't
    /// at that way. The road search ends somewhere near its start; where exactly can change with the search.
    /// </summary>
    private static List<Spot>? Turns(Spot at, Regions.Stop stop, bool back)
    {
        if (stop.Path is not float[] path)
            return null;
        int nearest = -1, step = back ? -3 : 3;
        float best = 16f;
        for (int i = 0; i + 2 < path.Length; i += 3)
        {
            float away = new Vector2(at.X - path[i], at.Z - path[i + 2]).magnitude;
            if (away < best && Mathf.Abs(at.Y - path[i + 1]) <= 6f)
                (nearest, best) = (i, away);
        }
        if (nearest < 0)
            return null;
        List<Spot> turns = new();
        for (int i = best < 3f ? nearest + step : nearest; i >= 0 && i + 2 < path.Length; i += step) // within 3 m you're on that turn already
            turns.Add(new Spot(path[i], path[i + 1], path[i + 2]));
        return turns.Count > 0 ? turns : null;
    }

    /// <summary>The last metres to a stop, where the road ends before it and the way on is known. Each step of it is looked at first.</summary>
    private void Ridge(Plan road, Regions.Stop stop)
    {
        if (road.Extended || road.Trail.Count == 0 || stop.Path == null)
            return;
        Spot end = road.Trail[road.Trail.Count - 1];
        if (Turns(end, stop, false) is not List<Spot> turns)
        {
            LoggerInstance.Msg($"Journey: the road ends at {end.X:0}, {end.Y:0}, {end.Z:0}, which isn't at the known way to {stop.What}.");
            return;
        }
        float before = road.Trail.Length;
        LoggerInstance.Msg(road.Extend(turns, out string why)
            ? $"Journey: goes on along the known way to {stop.What}, {road.Trail.Length - before:0} m from {end.X:0}, {end.Y:0}, {end.Z:0}."
            : $"Journey: the known way to {stop.What} isn't taken from {end.X:0}, {end.Y:0}, {end.Z:0}: {why}.");
    }

    private void Light() => Try(() => CameraFade.StartAlphaFade(Color.black, true, 0.5f, 0f, null));

    /// <summary>A place is loading. A journey that asked for it waits; any other is over.</summary>
    private void WhileLoading()
    {
        if (far == null)
            return;
        bool menu = false;
        try
        {
            menu = GameManager.m_Instance != null && GameManager.IsMainMenuActive();
        }
        catch
        {
            // not there yet
        }
        if (menu)
        {
            (far, pending) = (null, null);
            return;
        }
        if (far.Step == Step.Load || far.Step == Step.Walk && !far.Last)
            (far.Step, far.Loaded) = (Step.Load, true); // also when the trip walked right into the way
        else if (far.Step == Step.Land)
            far.Calm = Time.unscaledTime;
        else
            EndFar("another place loaded", "", true);
    }

    /// <summary>Between two trips of a journey. True while it has the map and the strip to itself.</summary>
    private bool Onward()
    {
        Far now = far!;
        float time = Time.unscaledTime;
        InterfaceManager.TryGetPanel(out Panel_Map map);
        bool open = map != null && map.IsEnabled();
        List<Way> route = now.To.Route!;
        switch (now.Step)
        {
            case Step.Load:
                if (now.Loaded || !Same(Here(), route[now.Leg].From))
                {
                    if (!Same(Here(), route[now.Leg].To))
                    {
                        EndFar($"you came out in {Here()} and not in {route[now.Leg].To}", "", true);
                        return false;
                    }
                    now.Leg++;
                    Go(now, Step.Land);
                }
                else if (time - now.Since > 15f)
                {
                    Light();
                    EndFar("the way didn't take you along", "", true);
                    return false;
                }
                return true;

            case Step.Land:
                PlayerManager you = GameManager.GetPlayerManagerComponent();
                if (you.GetControlMode() != PlayerControlMode.Normal || GameManager.m_IsPaused || InterfaceManager.IsOverlayActiveCached() || CameraFade.IsFadingOut() || CameraFade.IsFadingIn())
                    now.Calm = time;
                if (time - now.Since > 40f)
                {
                    EndFar("the game needed you after the way in", "", true);
                    return false;
                }
                if (time - now.Calm < 2.5f)
                    return true;
                if (!GameManager.m_ActiveSceneIsRegion)
                {
                    EndFar("there's no map here", "You walk on yourself from here", true);
                    return false;
                }
                string no = Unfit();
                if (no != "")
                {
                    EndFar(no, no, true);
                    return false;
                }
                Go(now, Step.Map);
                return true;

            case Step.Map:
                if (time - now.Since > 12f)
                {
                    EndFar("the map didn't open on this region", "", true);
                    return false;
                }
                string here = map != null ? map.GetMapNameOfCurrentScene() ?? "" : "";
                if (!open)
                {
                    if (map != null && map.NoMapsUnlocked())
                    {
                        EndFar("you have no map yet", "", true);
                        return false;
                    }
                    if (time >= now.NextTry && now.Tries < 3)
                    {
                        (now.NextTry, now.Tries) = (time + 1.5f, now.Tries + 1);
                        InputManager.ExecuteOpenMapAction();
                    }
                    return true;
                }
                string shownNow = Link.Shown();
                if (shownNow == "" || here == "")
                    return true; // still being drawn
                if (!string.Equals(shownNow, here, StringComparison.OrdinalIgnoreCase))
                {
                    if (time >= now.NextTry)
                    {
                        now.NextTry = time + 0.5f;
                        map!.OnCancel(); // it shows another region; opened again, it shows this one
                        Hide();
                    }
                    return true;
                }
                return SetOut(now, map!, here);

            case Step.Road:
                if (Stopped(now, open))
                    return false;
                Waiting(now);
                IList? found = Link.Found(out Vector2 goal, out float shortBy);
                if (found == null)
                {
                    if ((now.Hurried != now.Since || time >= now.HurryAgain) && Link.Searching())
                    {
                        // only here, after the key: before it the same search would make the map stutter
                        (now.Hurried, now.HurryAgain) = (now.Since, time + 5f);
                        Link.Hurry(true);
                    }
                    if (!Link.Searching() && time - now.Since > 1.5f || time - now.Since > 60f)
                    {
                        EndFar("no road was found", now.Rope != null ? "No road to the rope from here" : now.Last ? "No road to your marker from here" : $"No road to the way to {Passage(route[now.Leg].To)} from here", true);
                        return false;
                    }
                    return true;
                }
                Story.Scan(LoggerInstance, 3f);
                now.Plan = new Plan(found, Link.Corners(found), goal, shortBy);
                Go(now, Step.Plan);
                return true;

            case Step.Plan:
                if (Stopped(now, open))
                    return false;
                Waiting(now);
                now.Plan!.Work(7f); // nothing else happens on the map meanwhile, and at 3 ms a long road took seconds
                if (!now.Plan.Ready)
                    return true;
                return Leave(now, map!);

            default:
                EndFar("its trip is gone", "", true); // walking is the trip's business, and there's none
                return false;
        }
    }

    /// <summary>You closed the map or clicked right while the next road was being looked for.</summary>
    private bool Stopped(Far now, bool open)
    {
        if (!Link.Marker(out string region, out Vector2 goal) || region != lastSet.Map || goal.x != lastSet.X || goal.y != lastSet.Z)
        {
            EndFar("you set another marker", "", false);
            return true;
        }
        bool click = Input.GetMouseButtonDown(1);
        if (open && !click)
            return false;
        EndFar(open ? "you stopped it" : "you closed the map", "", true);
        if (open)
            Hide();
        return true;
    }

    private void Waiting(Far now)
    {
        Bar.Work();
        if (Time.unscaledTime >= nextCosts)
        {
            nextCosts = Time.unscaledTime + 0.5f;
            Fill(Costs.Now(), now.Rest);
        }
        string title = $"To {now.To.Name}";
        Show(() => Bar.Going(LoggerInstance, title, "Looking for the road", 0f, costs));
        shown = true;
    }

    /// <summary>The map shows the region you're in: the marker goes to the next way out, or to where you wanted to go.</summary>
    private bool SetOut(Far now, Panel_Map map, string here)
    {
        List<Way> route = now.To.Route!;
        Vector3 you = GameManager.GetPlayerTransform().position;
        List<Regions.Stop> ropes = now.Last ? Regions.Ropes(Here(), you.x, you.y, you.z, now.To.X, now.To.Z, false)
            : Regions.Ropes(Here(), you.x, you.y, you.z, route[now.Leg].X, route[now.Leg].Z, true);
        now.Rope = ropes.Count > 0 ? ropes[0] : null;
        if (Closed(ropes))
        {
            EndFar("a rope on the way isn't hanging", NoRope, true);
            return false;
        }
        if (now.Rope is Regions.Stop rope)
            return ToRope(now, map, here, you, rope);
        Spot feet = new(you.x, you.y, you.z);
        if (!now.Back && (!now.Last || string.Equals(here, now.To.Map, StringComparison.OrdinalIgnoreCase))
            && Regions.Ledge(Here(), you.x, you.y, you.z) is Regions.Stop top && Turns(feet, top, true) is List<Spot> back)
        {
            // you stand at the rope's top, where the road search finds no way out: the known way is walked back first,
            // to where roads begin
            now.Back = true;
            Plan own = new(new object(), new List<Spot> { feet }, new Vector2(back[^1].X, back[^1].Z), 0f);
            own.Work(20f);
            string where = now.Last ? now.To.Map : here;
            float toX = now.Last ? now.To.X : route[now.Leg].X, toZ = now.Last ? now.To.Z : route[now.Leg].Z;
            if (!own.Extend(back, out string why))
                LoggerInstance.Msg($"Journey: the known way back from {top.What} isn't taken from {you.x:0}, {you.y:0}, {you.z:0}: {why}.");
            else if (Link.Set(where, toX, toZ, 3f, true))
            {
                lastSet = (where, toX, toZ);
                (now.Ridge, now.Plan, now.Rest) = (true, own, 0f);
                LoggerInstance.Msg($"Journey: first {own.Trail.Length:0} m back along the known way from {top.What}, to {back[^1].X:0}, {back[^1].Z:0}.");
                Go(now, Step.Plan);
                return true;
            }
        }
        if (now.Last)
        {
            if (!string.Equals(here, now.To.Map, StringComparison.OrdinalIgnoreCase))
            {
                EndFar($"this is {here} and not {now.To.Map}", "", false);
                return false;
            }
            now.Rest = 0f;
            if (new Vector2(you.x - now.To.X, you.z - now.To.Z).magnitude < 8f)
            {
                EndFar("you're there", "", false);
                return false;
            }
            if (!Link.Set(now.To.Map, now.To.X, now.To.Z, 2.5f, true))
                return NoRoads();
            lastSet = (now.To.Map, now.To.X, now.To.Z);
            Go(now, Step.Road);
            return true;
        }
        Way way = route[now.Leg];
        if (!Same(Here(), way.From))
        {
            EndFar($"this is {Here()} and not {way.From}", "", true);
            return false;
        }
        if (Live(way) == null)
        {
            EndFar($"the way to {way.To} is closed", $"The way to {Passage(way.To)} is closed", true);
            return false;
        }
        int more = (now.To.Whole ? route.Count : now.To.Ways + 1) - now.Leg - 1;
        now.Rest = Trip.HoursFor(Regions.Metres(route, way.ToX, way.ToZ, now.Leg + 1, Math.Max(0, more), now.To.Whole, now.To.X, now.To.Z), stride.Now());
        if (!now.Crossing)
            now.Rest = 0f;
        if (new Vector2(you.x - way.X, you.z - way.Z).magnitude < 6f)
        {
            // you stand in front of it already
            map.OnCancel();
            Hide();
            shutAt = Time.unscaledTime;
            if (now.Crossing)
                return Cross(now, false);
            EndFar("the rest is on foot", OnFoot(way), true);
            return false;
        }
        if (!Link.Set(here, way.X, way.Z, 3f, true))
            return NoRoads();
        lastSet = (here, way.X, way.Z);
        Go(now, Step.Road);
        return true;
    }

    /// <summary>What you do yourself where the ways without a map begin. The far marker stays for the other side.</summary>
    private static string OnFoot(Way way) => Regions.IsCave(way.To) ? "Go through the cave, then set out again" : "From here you walk on yourself";

    /// <summary>The road can't climb, so the journey brings you to the rope. The far marker stays for the other end of it.</summary>
    private bool ToRope(Far now, Panel_Map map, string here, Vector3 you, Regions.Stop rope)
    {
        now.Rest = 0f;
        if (new Vector2(you.x - rope.X, you.z - rope.Z).magnitude < 12f)
        {
            map.OnCancel();
            Hide();
            shutAt = Time.unscaledTime;
            EndFar("you're at the rope", rope.AtTop && Hangs(rope) == false ? "No rope hangs here. Hang one, climb down, then set out again" : rope.Say, true);
            return false;
        }
        if (!Link.Set(here, rope.X, rope.Z, 3f, true))
            return NoRoads();
        lastSet = (here, rope.X, rope.Z);
        LoggerInstance.Msg($"Journey: the way on leads over the rope at {rope.X:0}, {rope.Z:0}.");
        Spot feet = new(you.x, you.y, you.z);
        if (Turns(feet, rope, false) != null)
        {
            // you stand where the road search ends, so there's no road to wait for: the known way starts here
            Plan own = new(new object(), new List<Spot> { feet }, new Vector2(rope.X, rope.Z), 0f);
            own.Work(20f);
            Ridge(own, rope);
            if (own.Extended)
            {
                now.Plan = own;
                Go(now, Step.Plan);
                return true;
            }
        }
        Go(now, Step.Road);
        return true;
    }

    private bool NoRoads()
    {
        EndFar("Map Markers took no marker", "Roads are switched off in Map Markers", true);
        return false;
    }

    /// <summary>The road of this stretch is ready.</summary>
    private bool Leave(Far now, Panel_Map map)
    {
        Plan road = now.Plan!;
        string no = Refusal(road, out float from);
        if (no != "")
        {
            EndFar(no, no, true);
            return false;
        }
        if (now.Ridge)
        {
            now.Step = Step.Walk;
            trip = new Trip(LoggerInstance, road, from, stride.Now());
            return true;
        }
        bool close = true;
        float left = 0f;
        string where = "";
        if (now.Rope is Regions.Stop rope)
        {
            Ridge(road, rope);
            Spot end = road.Trail[road.Trail.Count - 1];
            left = new Vector2(end.X - rope.X, end.Z - rope.Z).magnitude;
            (close, where) = (left <= rope.Reach, rope.What);
            LoggerInstance.Msg($"Journey: the road ends {left:0} m from the rope, at {end.X:0}, {end.Y:0}, {end.Z:0}.");
        }
        else if (now.Last)
            (close, left, where) = (road.ShortBy <= Far.Short, road.ShortBy, "your marker");
        else
        {
            Way way = now.To.Route![now.Leg];
            Spot end = road.Trail[road.Trail.Count - 1];
            (left, where) = (new Vector2(end.X - way.X, end.Z - way.Z).magnitude, $"the way to {Passage(way.To)}");
            close = Mathf.Min(new Vector2(end.X - way.X, end.Z - way.Z).magnitude, new Vector2(end.X - way.DoorX, end.Z - way.DoorZ).magnitude) <= Close && Mathf.Abs(end.Y - way.DoorY) <= 15f;
            if (!close)
                LoggerInstance.Msg($"Journey: the road ends {left:0} m short of the way to {way.To}, at {end.X:0}, {end.Y:0}, {end.Z:0}.");
        }
        now.Near = close;
        string place = Here();
        if (!close && road.Trail.Length - from >= 3f && !Told(now.To))
        {
            // never send you off on a road that doesn't get there without having said so
            string say = left > 20f ? $"The road ends {Pace.Metres(left)} short of {where}" : $"The road ends below or above {where}";
            early = (now.To.Map, now.To.X, now.To.Z, place, say);
            earlyAt = GameManager.GetPlayerTransform().position;
            EndFar($"{say}, and you're asked first", "", true);
            detail = "";
            Show(() => Bar.Say(LoggerInstance, say));
            (shown, quietUntil) = (true, Time.unscaledTime + 3.5f);
            return false;
        }
        if (road.Trail.Length - from < 3f)
        {
            map.OnCancel();
            Hide();
            shutAt = Time.unscaledTime;
            if (now.Last && now.Rope == null)
            {
                EndFar(road.ShortBy > Far.Short ? "the road goes no further" : "you're there", road.ShortBy > Far.Short ? "The road ends here" : "", road.ShortBy > Far.Short);
                return false;
            }
            now.Near = close && road.Trouble == "" && !road.Ice;
            return After(now, false);
        }
        now.Step = Step.Walk;
        trip = new Trip(LoggerInstance, road, from, stride.Now()) { StayDark = now.Crossing && close && now.Rope == null };
        return true;
    }

    /// <summary>A trip of the journey is over.</summary>
    private void LegOver(Trip done)
    {
        Far? now = far;
        if (now == null || now.Step != Step.Walk)
            return;
        if (now.Ridge)
        {
            // back where roads begin: the journey looks for its road from here
            now.Ridge = false;
            if (done.Reached)
                Go(now, Step.Land);
            else
                EndFar("the trip ended on the way", "", true);
            return;
        }
        if (now.Last && now.Rope == null)
        {
            bool brief = done.Reached && now.Plan!.ShortBy > Far.Short;
            EndFar(brief ? "the road goes no further" : done.Reached ? "you're there" : "the last road ended early", brief ? "The road ends here" : "", brief);
            return;
        }
        if (now.Rope != null)
        {
            if (done.Reached)
                After(now, done.Dark);
            else
                EndFar("the trip ended on the way", "", true);
            return;
        }
        if (!done.Reached)
        {
            Way way = now.To.Route![now.Leg];
            LoadScene? door = Same(Here(), way.From) && Usable(way) ? Live(way) : null;
            if (!Same(Here(), way.From) || door != null && door.m_FadeOutStarted)
            {
                Go(now, Step.Load); // you walked into it
                return;
            }
            EndFar("the trip ended on the way", "", true);
            return;
        }
        After(now, done.Dark);
    }

    /// <summary>You stand at the end of this stretch's road.</summary>
    private bool After(Far now, bool dark)
    {
        if (now.Rope is Regions.Stop rope)
        {
            if (dark)
                Light();
            Vector3 you = GameManager.GetPlayerTransform().position;
            float left = new Vector2(you.x - rope.X, you.z - rope.Z).magnitude;
            // the road may end a little before it: then you're told how far it still is
            // from its top a rope that doesn't hang can be hung, if you carry one
            string climb = rope.AtTop && Hangs(rope) == false ? "No rope hangs here. Hang one, climb down, then set out again" : rope.Say;
            string say = !now.Near ? "The way to the rope goes on from here on foot" : left > 20f ? $"The rope is about {Pace.Metres(left)} from here{(rope.Mind != "" ? ". " + rope.Mind : "")}\n{climb}" : climb;
            EndFar(now.Near ? $"you're {left:0} m from the rope" : "the road doesn't go all the way to the rope", say, true);
            return false;
        }
        Way way = now.To.Route![now.Leg];
        if (!now.Near)
        {
            if (dark)
                Light();
            EndFar("the road doesn't go all the way", $"The way to {Passage(way.To)} goes on from here on foot", true);
            return false;
        }
        if (!now.Crossing)
        {
            if (dark)
                Light();
            EndFar("the rest is on foot", OnFoot(way), true);
            return false;
        }
        return Cross(now, dark);
    }

    /// <summary>Into the next region, the way the game does it when you choose to travel at such a place.</summary>
    private bool Cross(Far now, bool dark)
    {
        Way way = now.To.Route![now.Leg];
        string no = Unfit();
        LoadScene? door = null;
        if (no == "" && GameManager.m_BlockSceneTransition)
            no = "You can't leave this place right now";
        if (no == "")
        {
            doorsAt = -10f; // look again, now
            door = Usable(way) ? Live(way) : null;
            if (door == null)
                no = $"The way to {Passage(way.To)} is closed";
        }
        if (no == "")
        {
            LoadingZone? zone = door!.m_PartnerLoadingZone;
            LoggerInstance.Msg($"Journey: takes the way to {way.To} at {door.transform.position.x:0}, {door.transform.position.z:0}{(zone != null ? "" : ", which has no area in front")}.");
            if (zone != null && zone.gameObject.activeInHierarchy)
                zone.Activate();
            else
                door.Activate();
            if (!door.m_FadeOutStarted && !(zone != null && zone.m_FadeOutStarted) && !CameraFade.IsFadingOut())
                no = $"The way to {Passage(way.To)} is closed";
        }
        if (no != "")
        {
            if (dark)
                Light();
            EndFar(no, no, true);
            return false;
        }
        now.Loaded = false;
        Go(now, Step.Load);
        return true;
    }
}
