using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using MapMarkers;
using MelonLoader;
using UnityEngine;

namespace Cheats;

/// <summary>
/// Fast travel: click a marker on the map and you stand next to it. It looks for a way you could have walked, the same as
/// the road on the map, and without one it takes open ground at the marker. Landing.cs says which spots are safe.
///
/// A marker in another region is reached through the game's own region changes, one after the other: each time the way
/// out has to be open and within walking reach, and then the game changes the region just as it does when you wait at
/// the edge. So the game saves, keeps time and tells the story about it as on foot. The last part, from where the game
/// puts you to the marker, is the same as inside a region.
/// </summary>
internal static class Travel
{
    private const float LongestFar = 20f; // seconds of work on the way to a region's edge
    private const float FadeOut = 0.35f, Watched = 3f;
    private const float Quick = 2.5f; // seconds for a way on foot inside a region; after that, open ground at the marker will do
    private const float Settle = 2.5f, LongestWait = 45f; // seconds after a region has loaded, and until it has

    /// <summary>Where a trip into another region is: looking for the way out, waiting for the next region, or letting it settle.</summary>
    private enum Stage { None, ToEdge, Loading, Settling }

    public static bool On;

    /// <summary>Map Markers isn't there, so there are no markers to click.</summary>
    public static bool Missing { get; private set; }

    /// <summary>Settings: also to other regions, and also where no way on foot leads.</summary>
    public static Func<bool> ToRegions = () => true, Anywhere = () => true;

    private static MelonLogger.Instance log = null!;
    private static bool looked;

    private static RoadSearch? search;
    private static readonly RoadIce thinIce = new();
    private static float radius, height, step, spent, aimX, aimZ;
    private static int solid;
    private static string scene = "";

    private static Vector3 back, landing;   // where you came from, and where you arrive
    private static Quaternion backTurn, turn;
    private static float leaveAt = -1f, watchUntil = -1f;

    private static Stage stage;
    private static List<Way>? route;    // the region changes still to come, while a trip is on
    private static int hop;
    private static LoadingZone? zone;   // the way out that's being looked for
    private static float farX, farZ, stageSince;
    private static bool needsMap = true, arrived;
    private static RoadGround? floor;
    private static float fromX, fromZ;

    public static void Install(MelonLogger.Instance logger) => log = logger;

    /// <summary>Asks Map Markers for the clicks on its markers. It does nothing else while this says no.</summary>
    private static void Connect()
    {
        looked = true;
        Type? type = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "MapMarkers").Select(a => a.GetType("MapMarkers.MarkerClick")).FirstOrDefault(t => t != null);
        FieldInfo? hook = type?.GetField("Taken", BindingFlags.Public | BindingFlags.Static);
        if (hook == null)
        {
            Missing = true;
            log.Warning("Fast travel needs Map Markers 2.10.1 or newer.");
            return;
        }
        hook.SetValue(null, new Func<string, float, float, bool, bool>(Clicked));
        log.Msg("Fast travel is connected to the map.");
    }

    /// <summary>A click on a marker. True when it was for traveling.</summary>
    private static bool Clicked(string region, float x, float z, bool later)
    {
        if (!On)
            return false;
        try
        {
            if (leaveAt < 0f && search == null && stage == Stage.None)
                Ask(region, x, z, later);
        }
        catch (Exception ex)
        {
            On = false;
            Cancel();
            log.Error($"Fast travel is off after an unexpected problem: {ex}");
        }
        return true;
    }

    private static void Ask(string region, float x, float z, bool later)
    {
        string no = Refusal(later);
        bool far = no == "" && Map()!.GetMapNameOfCurrentScene() != region;
        if (far)
            no = ToRegions() ? Plan(region) : "That's in another region";
        if (no != "")
        {
            log.Msg($"Travel to {x:0}, {z:0} in {region}: {no}.");
            Say(no);
            return;
        }
        arrived = false;
        if (far)
        {
            (farX, farZ, hop) = (x, z, 0);
            log.Msg($"Travel to {x:0}, {z:0} in {region}: by {string.Join(", ", route!.Select(w => w.To))}.");
            NextHop();
            return;
        }
        needsMap = true;
        Start(x, z);
        Say("Looking for a safe spot");
    }

    private static string Refusal(bool later)
    {
        if (later)
            return "Not there yet";
        if (!GameManager.m_ActiveSceneIsRegion)
            return "Go outside first";
        return Map() != null && Free() ? "" : "Can't travel right now";
    }

    private static Panel_Map? Map() => InterfaceManager.TryGetPanel(out Panel_Map map) && map != null ? map : null;

    /// <summary>Finds the region changes that lead to another region's map. Returns why not, or nothing.</summary>
    private static string Plan(string region)
    {
        route = null;
        if (!Regions.Loaded)
            return "That's in another region";
        string? here = Regions.Known(GameManager.m_ActiveScene);
        string? there = Regions.Outdoors.FirstOrDefault(s => s.Equals(region, StringComparison.OrdinalIgnoreCase)) ?? Regions.Outdoors.FirstOrDefault(s => MapOf(s) == region);
        if (here == null || there == null)
            return "No way there from here";
        route = Regions.Route(here, there, out bool indoors);
        if (route != null && route.Count > 0)
            return "";
        route = null;
        return indoors ? "The way there leads indoors" : "No open way to that region";
    }

    private static string MapOf(string scene)
    {
        try
        {
            return Map()?.GetMapNameOfScene(scene) ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>The region's name as the game writes it.</summary>
    private static string Name(string scene)
    {
        string word = Regions.Word(scene), name = word != "" ? Localization.Get(word) : "";
        return string.IsNullOrEmpty(name) || name == word ? scene : name;
    }

    /// <summary>Looks for the road to the next way out. Nothing moves yet.</summary>
    private static void NextHop()
    {
        Way way = route![hop];
        zone = Zone(way);
        if (zone == null)
        {
            End($"The way to {Name(way.To)} is closed");
            return;
        }
        Vector3 at = zone.transform.position;
        needsMap = hop == 0; // after the first change the map is closed anyway
        Start(at.x, at.z);
        stage = Stage.ToEdge;
        Tell($"Looking for the way to {Name(way.To)}");
    }

    /// <summary>The walk-in area of a way, if the game has it switched on, unlocked and not in use right now.</summary>
    private static LoadingZone? Zone(Way way)
    {
        var doors = LoadScene.m_LoadScenesList;
        for (int i = 0; doors != null && i < doors.Count; i++)
        {
            LoadScene door = doors[i];
            if (door == null || !door.m_Active || door.m_FadeOutStarted || !door.gameObject.activeInHierarchy)
                continue;
            LoadingZone area = door.m_PartnerLoadingZone;
            if (area == null || area.m_FadeOutStarted || !area.isActiveAndEnabled)
                continue;
            if (!Regions.Same(door.GetSceneToLoad(), way.To) || (way.ExitPoint != "" && door.m_ExitPointName != way.ExitPoint) || door.IsLocked())
                continue;
            return area;
        }
        return null;
    }

    /// <summary>The road to the way out is known: if it gets there, the game changes the region.</summary>
    private static void AtEdge(RoadSearch done, string what)
    {
        Way way = route![hop];
        if (zone == null || !zone.isActiveAndEnabled)
        {
            End($"The way to {Name(way.To)} is closed");
            return;
        }
        Vector3 end = done.Road.Count > 0 ? new Vector3(done.Road[^1].X, done.Road[^1].Y, done.Road[^1].Z) : GameManager.GetPlayerObject().transform.position;
        Vector3 at = zone.transform.position;
        float flat = new Vector2(end.x - at.x, end.z - at.z).magnitude;
        Collider? area = zone.GetComponent<Collider>();
        bool reaches = (flat <= 6f && Mathf.Abs(end.y - at.y) <= 6f) || (area != null && (area.bounds.ClosestPoint(end) - end).magnitude <= 2.5f);
        log.Msg($"{what}; the road ends {flat:0.0} m from the way to {way.To}{(reaches ? "" : ", too far")}.");
        if (!reaches)
        {
            End("No safe way to the edge of this region");
            return;
        }
        if (!Free())
        {
            End("Can't travel right now");
            return;
        }
        Panel_Map? map = Map();
        if (map != null && map.IsEnabled())
            map.OnCancel();
        Tip.Close();
        LoadScene? door = zone.m_PartnerLoadScene;
        zone.Activate(); // what the game does once you've waited at the edge of a region
        if (!zone.m_FadeOutStarted && (door == null || !door.m_FadeOutStarted))
        {
            End($"The way to {Name(way.To)} is closed right now"); // the game has said why
            return;
        }
        log.Msg($"Travel: from {way.From} to {way.To}.");
        (stage, stageSince) = (Stage.Loading, Time.unscaledTime);
    }

    /// <summary>Waits for the next region. The game does the loading and the saving.</summary>
    private static void Loading()
    {
        Way way = route![hop];
        string now = GameManager.m_ActiveScene ?? "";
        if (Regions.Same(now, way.To))
            (stage, stageSince) = (Stage.Settling, Time.unscaledTime);
        else if (!Regions.Same(now, way.From))
            Stop($"ended up in {now} and not in {way.To}, so it stops here");
        else if (Time.unscaledTime - stageSince > LongestWait)
            Stop($"{way.From} didn't change to {way.To}, so it stops here");
    }

    /// <summary>You stand in the next region. Once the game has faded in, the trip goes on.</summary>
    private static void Settling()
    {
        float waited = Time.unscaledTime - stageSince;
        if (waited < Settle || CameraFade.IsFadingIn() || CameraFade.IsFadingOut() || !Free())
        {
            if (waited > LongestWait)
                Stop("the game didn't hand the controls back in time, so it stops here");
            return;
        }
        if (++hop < route!.Count)
        {
            NextHop();
            return;
        }
        // the last part is the same as inside a region
        (stage, route, zone, needsMap, arrived) = (Stage.None, null, null, false, true);
        Start(farX, farZ);
        Tell("Looking for a safe spot");
    }

    /// <summary>The trip ends where you are, and you're told why.</summary>
    private static void End(string why)
    {
        Stop(why.ToLowerInvariant());
        Tell(why);
    }

    private static void Stop(string why)
    {
        log.Msg($"Travel: {why}.");
        (stage, route, zone, search) = (Stage.None, null, null, null);
    }

    /// <summary>A line beside the mouse while the map is open, and the game's own line on the screen when it isn't.</summary>
    private static void Tell(string text)
    {
        if (MapOpen())
            Say(text);
        else
            HUDMessage.AddMessage(text, false, false);
    }

    private static bool Free()
    {
        PlayerManager? you = GameManager.GetPlayerManagerComponent();
        return you != null && you.GetControlMode() == PlayerControlMode.Normal && !you.PlayerIsClimbing() && !GameManager.AreControlsLockedForIntro();
    }

    // RoadRules.cs, RoadGround.cs and RoadIce.cs are Map Markers' files, compiled in here (see Cheats.csproj). When Map Markers
    // changes them, build this mod again so both follow the same rules.
    /// <summary>The same rules as the road on the map: your own size, slope and step height, and no thin ice.</summary>
    private static void Start(float x, float z)
    {
        GameObject you = GameManager.GetPlayerObject();
        CharacterController body = you.GetComponent<CharacterController>() ?? throw new InvalidOperationException("No body to move.");
        radius = Mathf.Max(0.27f, body.radius * 0.9f);
        height = Mathf.Max(1.2f, body.height);
        step = Mathf.Clamp(body.stepOffset, 0.2f, 0.6f);
        float steep = Mathf.Clamp(body.slopeLimit, 20f, 50f); // the game's own limit, as in Map Markers
        float kerb = Mathf.Clamp(body.stepOffset, 0.05f, step); // the game's real step; "step" is what the body check leaves free
        solid = 0;
        int own = you.layer;
        for (int i = 0; i < 32; i++)
        {
            if (i != own && i != vp_Layer.Player && i != vp_Layer.NPC && i != vp_Layer.Gear && !Physics.GetIgnoreLayerCollision(own, i))
                solid |= 1 << i;
        }
        thinIce.Clear();
        var fragile = GameManager.GetIceCrackingManager()?.m_IceFallTriggers;
        for (int i = 0; fragile != null && i < fragile.Count; i++)
        {
            Collider? area = fragile[i] != null && fragile[i].isActiveAndEnabled ? fragile[i].GetComponent<Collider>() : null;
            if (area == null)
                continue;
            Vector3 least = area.bounds.min, most = area.bounds.max;
            thinIce.Add(least.x, most.x, least.y, most.y, least.z, most.z);
        }
        Vector3 feet = you.transform.position;
        if (Physics.Raycast(feet + Vector3.up, Vector3.down, out RaycastHit under, 4f, solid, QueryTriggerInteraction.Ignore))
            feet = under.point;
        RoadGround ground = new(feet.x, feet.z, step, steep, Look, Blocked, radius) { Narrow = Thin, RiskFrom = SprainFrom(steep), Kerb = kerb };
        (floor, fromX, fromZ) = (ground, feet.x, feet.z);
        search = new RoadSearch(new Step3(feet.x, feet.y, feet.z), x, z, 4f, ground.Walk, at => Slow(ground.Risk(at)), Grounds) { Back = ground.WalkBack, Slides = ground.Steep, Risk = ground.Risk };
        (aimX, aimZ, spent, scene) = (x, z, 0f, GameManager.m_ActiveScene);
    }

    /// <summary>How much longer a metre counts: most on ground too steep to climb, a little where you risk your ankles.</summary>
    private static float Slow(float risky) => risky >= 1f ? 5f : 1f + 1.2f * risky;

    /// <summary>Degrees from which the game risks your ankles.</summary>
    private static float SprainFrom(float steep)
    {
        try
        {
            Sprains? sprains = GameManager.GetSprainsComponent();
            if (sprains != null && sprains.m_MinSlopeDegreesForSprain > 5f)
                return Mathf.Clamp(sprains.m_MinSlopeDegreesForSprain, 25f, steep - 6f);
        }
        catch (Exception)
        {
            // the game's own number isn't there: the usual one will do
        }
        return Mathf.Min(33f, steep - 6f);
    }

    private static bool Look(float x, float top, float z, float deep, out float y, out float flat)
    {
        bool any = Physics.Raycast(new Vector3(x, top, z), Vector3.down, out RaycastHit hit, deep, solid, QueryTriggerInteraction.Ignore);
        y = any ? hit.point.y : 0f;
        flat = any ? hit.normal.y : 0f;
        return any;
    }

    private static bool Blocked(float x, float y, float z)
    {
        if (thinIce.On(x, y, z))
            return true;
        float low = y + step + radius, high = Mathf.Max(low + 0.05f, y + height - radius);
        return Physics.CheckCapsule(new Vector3(x, low, z), new Vector3(x, high, z), radius, solid, QueryTriggerInteraction.Ignore);
    }

    /// <summary>The same with a thinner body: a low rail on a slope that the whole one would pass above.</summary>
    private static bool Thin(float x, float y, float z, float thin)
    {
        float low = y + step + thin, high = Mathf.Max(low + 0.05f, y + height - thin);
        return Physics.CheckCapsule(new Vector3(x, low, z), new Vector3(x, high, z), thin, solid, QueryTriggerInteraction.Ignore);
    }

    /// <summary>Every height at a place that has ground, the highest first.</summary>
    private static IReadOnlyList<float> Grounds(float x, float z)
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

    /// <summary>Every frame.</summary>
    public static void Tick()
    {
        if (!looked)
            Connect();
        Tip.Work();
        if (!MapOpen())
            Tip.Close();
        if (stage != Stage.None && !On)
            Stop("fast travel was switched off on the way");
        if (stage == Stage.Loading)
            Loading();
        else if (stage == Stage.Settling)
            Settling();
        if (search != null)
            Search();
        if (leaveAt >= 0f && Time.unscaledTime >= leaveAt)
            Leave();
        if (watchUntil >= 0f)
            Watch();
    }

    public static void Cancel()
    {
        (search, stage, route, zone) = (null, Stage.None, null, null);
        if (leaveAt >= 0f)
            CameraFade.StartAlphaFade(Color.black, true, 0.3f, 0f, null); // never leave the screen dark
        leaveAt = watchUntil = -1f;
    }

    private static bool MapOpen() => InterfaceManager.TryGetPanel(out Panel_Map map) && map != null && map.IsEnabled();

    /// <summary>A line beside the mouse. Traveling works without it.</summary>
    private static void Say(string text)
    {
        try
        {
            Tip.Show(log, text);
        }
        catch (Exception ex)
        {
            log.Warning($"Couldn't show \"{text}\": {ex.Message}");
        }
    }

    private static bool Same() => scene == GameManager.m_ActiveScene;

    private static void Search()
    {
        Panel_Map? map = Map();
        bool open = map != null && map.IsEnabled();
        if (!Same() || (needsMap && !open))
        {
            (search, stage, route, zone) = (null, Stage.None, null, null); // you closed the map: never mind
            Tip.Close();
            return;
        }
        Stopwatch watch = Stopwatch.StartNew();
        search!.Work(() => watch.ElapsedMilliseconds >= 20);
        spent += (float)watch.Elapsed.TotalSeconds;
        if (!search.Finished && spent >= (stage == Stage.ToEdge ? LongestFar : Quick))
            search.GiveUp();
        if (!search.Finished)
            return;
        RoadSearch done = search;
        search = null;
        string what = $"Travel to {aimX:0}, {aimZ:0}: looked at {done.Looked} spots in {spent:0.00} s{(done.Story != "" ? $" ({done.Story})" : "")}";
        if (stage == Stage.ToEdge)
        {
            AtEdge(done, what);
            return;
        }
        if (!Free())
        {
            log.Msg($"{what}; no, the game is busy.");
            Tell("Can't travel right now");
            return;
        }
        // No way on foot, one that ends well short, or one down to where you couldn't get away from: open ground at the
        // marker will do.
        bool safe = floor != null && Landing.Safe(floor, done.Road);
        Vector3 spot = default;
        bool straight = Anywhere() && (!safe || done.Short > 6f) && Direct(aimX, aimZ, out spot);
        if (!straight && !safe)
        {
            log.Msg($"{what}; no{(done.Road.Count > 0 ? ", the way there is one you can't walk back" : "")}{(Anywhere() ? ", and no open ground at the marker" : "")}.");
            Tell(Anywhere() ? "No safe ground near that marker" : "No safe way there");
            return;
        }
        Step3 end = straight ? new Step3(spot.x, spot.y, spot.z) : done.Road[^1];
        float off = Mathf.Sqrt((end.X - aimX) * (end.X - aimX) + (end.Z - aimZ) * (end.Z - aimZ));
        log.Msg($"{what}; {(straight ? "straight " : "")}to {end.X:0}, {end.Y:0}, {end.Z:0}, {off:0} m from the marker.");
        Transform you = GameManager.GetPlayerObject().transform;
        (back, backTurn) = (you.position, you.rotation);
        landing = new Vector3(end.X, end.Y, end.Z);
        Vector3 ahead = new(aimX - end.X, 0f, aimZ - end.Z);
        turn = ahead.sqrMagnitude > 0.5f ? Quaternion.LookRotation(ahead) : backTurn;
        Tip.Close();
        if (open)
            map!.OnCancel();
        CameraFade.StartAlphaFade(Color.black, false, FadeOut, 0f, null);
        leaveAt = Time.unscaledTime + FadeOut + 0.1f;
    }

    /// <summary>
    /// Open ground at the marker or a little beside it: under the open sky, level enough, room to stand, no thin ice, and
    /// part of a wide stretch you can walk on, so not a roof, a ledge or a hole.
    /// </summary>
    private static bool Direct(float x, float z, out Vector3 spot)
    {
        spot = default;
        if (floor == null)
            return false;
        Stopwatch watch = Stopwatch.StartNew();
        for (int ring = 0; ring <= 15; ring++)
        {
            for (int i = 0; i < (ring == 0 ? 1 : 8); i++)
            {
                if (watch.ElapsedMilliseconds > 300)
                    return false;
                float turned = i * Mathf.PI / 4f + ring * 0.4f;
                float nearX = fromX + Mathf.Round((x + Mathf.Cos(turned) * ring * 2f - fromX) / 2f) * 2f;
                float nearZ = fromZ + Mathf.Round((z + Mathf.Sin(turned) * ring * 2f - fromZ) / 2f) * 2f;
                IReadOnlyList<float> heights = Grounds(nearX, nearZ);
                if (heights.Count == 0 || !floor.Walk(new Step3(nearX, heights[0], nearZ), nearX, nearZ, out float y))
                    continue;
                if (Landing.Wide(floor, new Step3(nearX, y, nearZ)))
                {
                    spot = new Vector3(nearX, y, nearZ);
                    return true;
                }
            }
        }
        return false;
    }

    private static void Leave()
    {
        leaveAt = -1f;
        try
        {
            if (Same() && Free())
            {
                Go(landing, turn);
                watchUntil = Time.time + Watched;
            }
            else
                log.Msg("Travel: something else came in between, so you stay.");
        }
        finally
        {
            CameraFade.StartAlphaFade(Color.black, true, 0.5f, 0.15f, null);
        }
    }

    private static void Go(Vector3 to, Quaternion facing)
    {
        PlayerManager you = GameManager.GetPlayerManagerComponent();
        Falls.Spare(5f);
        you.TeleportPlayer(to + Vector3.up * 0.1f, facing);
        you.StickPlayerToGround();
    }

    /// <summary>For a moment after you arrive: should the ground not hold you, you go back to where you were.</summary>
    private static void Watch()
    {
        if (!Same())
        {
            watchUntil = -1f;
            return;
        }
        Vector3 now = GameManager.GetPlayerObject().transform.position;
        float off = new Vector2(now.x - landing.x, now.z - landing.z).magnitude;
        if (now.y > landing.y + 1.5f && off < 3f && Time.time < watchUntil - Watched + 0.5f)
        {
            // The game looks for the ground from high above you, so under a roof or a ledge it puts you on top of it.
            // Setting you down once more without its help leaves you where you belong; the screen is still dark.
            log.Msg($"Travel: put {now.y - landing.y:0.0} m too high, so down again.");
            GameManager.GetPlayerManagerComponent().TeleportPlayer(landing + Vector3.up * 0.1f, turn);
            return;
        }
        if (now.y < landing.y - 4f && off < 6f)
        {
            watchUntil = -1f;
            Go(back, backTurn);
            log.Warning($"Travel: the ground at {landing.x:0}, {landing.y:0}, {landing.z:0} didn't hold, so you're back.");
            HUDMessage.AddMessage("No safe ground there", false, false);
        }
        else if (Time.time > watchUntil)
        {
            watchUntil = -1f;
            log.Msg($"Travel: arrived, {now.y - landing.y:0.0} m from the height that was meant.");
        }
    }
}
