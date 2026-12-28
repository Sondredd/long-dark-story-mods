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
        public bool Whole => Route != null && Ways == Route.Count;
    }

    private sealed class Far
    {
        public Offer To = null!;
        public int Leg;            // the way it's heading for; past the last one, the marker itself
        public Step Step;
        public float Since, Calm, NextTry, Rest;
        public int Tries;
        public const float Short = 45f; // metres missing at the end of a road that you're told about
        public bool Loaded;
        public bool Near;          // this stretch's road ends in front of the way
        public (float X, float Z)? Cave; // this stretch only goes to a cave, and you walk through it yourself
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
        if (here == "" || !Switches.Regions || !Link.CanSet || !Link.Marker(out string region, out Vector2 goal) || string.Equals(region, here, StringComparison.OrdinalIgnoreCase))
        {
            offer = null;
            return;
        }
        string from = Here();
        if (offer != null && offer.Map == region && offer.X == goal.x && offer.Z == goal.y && offer.From == from && Time.unscaledTime - offer.Made < 2f)
            return;
        bool told = offer != null && offer.Map == region && offer.X == goal.x && offer.Z == goal.y && offer.From == from && offer.Told;
        string scene = SceneOf(map, region);
        Vector3 you = GameManager.GetPlayerTransform().position;
        Offer now = new() { Map = region, Scene = scene, X = goal.x, Z = goal.y, From = from, Made = Time.unscaledTime, Told = told };
        now.Name = scene != "" ? NameOf(scene) : "";
        if (now.Name == "")
            now.Name = "the marker";
        now.Route = scene == "" ? null : Regions.Route(from, you.x, you.z, scene, goal.x, goal.y, Usable);
        if (now.Route != null && now.Route.Count == 0)
            now.Route = null; // the same place under another name: nothing to plan
        now.Ways = now.Route == null ? 0 : Regions.Outdoors(now.Route, HasMap);
        if (offer == null || offer.Map != region || offer.X != goal.x || offer.Z != goal.y || (offer.Route == null) != (now.Route == null))
        {
            LoggerInstance.Msg(now.Route == null
                ? $"Journey: no open way known from {from} to {region} ({scene})."
                : $"Journey: to {region} by {string.Join(", ", now.Route.ConvertAll(w => w.To))}; {now.Ways} of {now.Route.Count} ways outdoors.");
            detail = "";
        }
        offer = now;
    }

    /// <summary>What the whole way would cost, as far as it can be known from here. The roads in the other regions aren't known yet.</summary>
    private void ForecastFar(Offer to)
    {
        nextWords = Time.unscaledTime + 1f;
        Vector3 you = GameManager.GetPlayerTransform().position;
        List<Way> route = to.Route!;
        float metres = Regions.Metres(route, you.x, you.z, 0, to.Whole ? route.Count : to.Ways + 1, to.Whole, to.X, to.Z);
        float hours = Trip.HoursFor(metres, stride.Now());
        Need[] needs = Costs.Now();
        Fill(needs, hours);
        string through = "";
        for (int i = 0; i < to.Ways && i < route.Count - 1; i++)
        {
            string name = NameOf(route[i].To);
            if (name != "")
                through += (through == "" ? "" : ", ") + name;
        }
        detail = $"Roughly {Pace.Metres(metres)}, about {Pace.Hours(hours)}";
        if (to.Whole)
            detail += through == "" ? "" : $", through {through}";
        else
            detail += $", as far as {Passage(route[to.Ways].To)}";
        int first = Need.First(needs, hours);
        warning = first >= 0 ? $"{needs[first].Trouble} after roughly {Pace.Metres(metres * needs[first].Lasts / hours)}" : to.Whole ? Regions.Caves(route, to.Ways, true, Here(), you.x, you.y, you.z, to.X, to.Z) ? "Leads through a cave, on foot" : "" : "From there you walk on yourself";
    }

    private static string Passage(string scene)
    {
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
        if (say != "")
            Try(() => HUDMessage.AddMessage(say, false, false));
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
                    if (!Link.Searching() && time - now.Since > 1.5f || time - now.Since > 60f)
                    {
                        EndFar("no road was found", now.Cave != null ? "No road to the cave from here" : now.Last ? "No road to your marker from here" : $"No road to the way to {Passage(route[now.Leg].To)} from here", true);
                        return false;
                    }
                    return true;
                }
                now.Plan = new Plan(found, Link.Corners(found), goal, shortBy);
                Go(now, Step.Plan);
                return true;

            case Step.Plan:
                if (Stopped(now, open))
                    return false;
                Waiting(now);
                now.Plan!.Work(3f);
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
        now.Cave = null;
        if (now.Last ? Regions.Cave(Here(), you.x, you.y, you.z, now.To.X, now.To.Z, false, out float mouthX, out float mouthZ)
            : Regions.Cave(Here(), you.x, you.y, you.z, route[now.Leg].X, route[now.Leg].Z, true, out mouthX, out mouthZ))
            return ToCave(now, map, here, you, mouthX, mouthZ);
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
            if (now.Crossing)
                return Cross(now, false);
            EndFar("the rest is on foot", "From here you walk on yourself", true);
            return false;
        }
        if (!Link.Set(here, way.X, way.Z, 3f, true))
            return NoRoads();
        lastSet = (here, way.X, way.Z);
        Go(now, Step.Road);
        return true;
    }

    private const string ThroughCave = "Go through the cave, then set out again";

    /// <summary>A cave has no map and no road, so the journey brings you to its mouth. The far marker stays for the other side.</summary>
    private bool ToCave(Far now, Panel_Map map, string here, Vector3 you, float x, float z)
    {
        now.Cave = (x, z);
        now.Rest = 0f;
        if (new Vector2(you.x - x, you.z - z).magnitude < 12f)
        {
            map.OnCancel();
            Hide();
            EndFar("you're at the cave", ThroughCave, true);
            return false;
        }
        if (!Link.Set(here, x, z, 3f, true))
            return NoRoads();
        lastSet = (here, x, z);
        LoggerInstance.Msg($"Journey: the way on leads through the cave at {x:0}, {z:0}.");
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
        bool close = true;
        if (now.Cave is (float caveX, float caveZ))
        {
            Spot end = road.Trail[road.Trail.Count - 1];
            float left = new Vector2(end.X - caveX, end.Z - caveZ).magnitude;
            close = left <= 15f;
            if (!close)
                LoggerInstance.Msg($"Journey: the road ends {left:0} m short of the cave, at {end.X:0}, {end.Y:0}, {end.Z:0}.");
        }
        else if (!now.Last)
        {
            Way way = now.To.Route![now.Leg];
            Spot end = road.Trail[road.Trail.Count - 1];
            close = Mathf.Min(new Vector2(end.X - way.X, end.Z - way.Z).magnitude, new Vector2(end.X - way.DoorX, end.Z - way.DoorZ).magnitude) <= Close && Mathf.Abs(end.Y - way.DoorY) <= 15f;
            if (!close)
                LoggerInstance.Msg($"Journey: the road ends {new Vector2(end.X - way.X, end.Z - way.Z).magnitude:0} m short of the way to {way.To}, at {end.X:0}, {end.Y:0}, {end.Z:0}.");
        }
        now.Near = close;
        if (road.Trail.Length - from < 3f)
        {
            map.OnCancel();
            Hide();
            if (now.Last && now.Cave == null)
            {
                EndFar(road.ShortBy > Far.Short ? "the road goes no further" : "you're there", road.ShortBy > Far.Short ? "The road ends here" : "", road.ShortBy > Far.Short);
                return false;
            }
            now.Near = close && road.Trouble == "" && !road.Ice;
            return After(now, false);
        }
        now.Step = Step.Walk;
        trip = new Trip(LoggerInstance, road, from, stride.Now()) { StayDark = now.Crossing && close && now.Cave == null };
        return true;
    }

    /// <summary>A trip of the journey is over.</summary>
    private void LegOver(Trip done)
    {
        Far? now = far;
        if (now == null || now.Step != Step.Walk)
            return;
        if (now.Last && now.Cave == null)
        {
            bool early = done.Reached && now.Plan!.ShortBy > Far.Short;
            EndFar(early ? "the road goes no further" : done.Reached ? "you're there" : "the last road ended early", early ? "The road ends here" : "", early);
            return;
        }
        if (now.Cave != null)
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
        if (now.Cave != null)
        {
            if (dark)
                Light();
            EndFar(now.Near ? "you're at the cave" : "the road doesn't go all the way to the cave", now.Near ? ThroughCave : "The way to the cave goes on from here on foot", true);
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
            EndFar("the rest is on foot", "From here you walk on yourself", true);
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
