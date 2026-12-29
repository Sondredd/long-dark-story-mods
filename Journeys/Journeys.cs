using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: AssemblyTitle("Journeys")]
[assembly: AssemblyVersion("1.7.0")]
[assembly: AssemblyFileVersion("1.7.0")]
[assembly: MelonInfo(typeof(Journeys.JourneysMod), "Journeys", "1.7.0", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]
[assembly: MelonAdditionalDependencies("MapMarkers")]

namespace Journeys;

/// <summary>
/// Travel along the road to your marker: middle click on the map makes the road, T walks it. The trip costs more
/// than walking the same road, the wolves whose ground you cross may find you, and small things happen on the way. Nothing here writes to a save.
/// </summary>
public sealed partial class JourneysMod : MelonMod
{
    private MelonPreferences_Entry<bool> enabled = null!;
    private MelonPreferences_Entry<string> keyName = null!;
    private MelonPreferences_Entry<float> usual = null!;
    private KeyCode key;
    private Stride stride = null!;
    private Plan? plan;
    private Trip? trip;
    private IList? seen;       // the road the plan was made from
    private float nextLook, quietUntil, nextWords;
    private string detail = "", warning = "";
    private readonly Cost[] costs = new Cost[4]; // for the strip
    private float nextCosts;
    private bool shown, failed;

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("Journeys", "Journeys");
        enabled = category.CreateEntry("Enabled", true, "Journeys", "Travel along the road to your map marker in fast motion; off takes the whole mod away [live]");
        var ambushes = category.CreateEntry("Ambushes", true, "Ambushes on a trip", "Wolves or a bear can catch you on a trip; off makes every trip safe from them [live]");
        var events = category.CreateEntry("Events", true, "Events on a trip", "Small things happen on a trip and ask what you do; off lets every trip run through [live]");
        var regions = category.CreateEntry("OtherRegions", true, "Travel to other regions", "A marker on another region's map can be travelled to; off keeps trips inside the region you're in [live]");
        var aurora = category.CreateEntry("NoAuroraTravel", true, "No travel during an aurora", "A trip can't start while the aurora is in the sky, and one that's under way stops; off lets you travel through it [live]");
        var story = category.CreateEntry("StoryStops", true, "Stop for the story", "A trip ends a few steps before a place where the story may have something for you, and you walk in yourself; off lets trips run through such places [live]");
        (Story.NoAurora, Story.Stops) = (aurora.Value, story.Value);
        aurora.OnEntryValueChanged.Subscribe((_, now) => Story.NoAurora = now);
        story.OnEntryValueChanged.Subscribe((_, now) => Story.Stops = now);
        (Switches.Ambushes, Switches.Events, Switches.Regions) = (ambushes.Value, events.Value, regions.Value);
        ambushes.OnEntryValueChanged.Subscribe((_, now) => Switches.Ambushes = now);
        events.OnEntryValueChanged.Subscribe((_, now) => Switches.Events = now);
        regions.OnEntryValueChanged.Subscribe((_, now) => Switches.Regions = now);
        keyName = category.CreateEntry("TravelKey", "T", description: "Starts a journey on the open map, once your marker has a road");
        usual = category.CreateEntry("WalkingSpeed", 0f, description: "Measured while you walk, in metres a second; 0 measures it again", is_hidden: true);
        var speed = category.CreateEntry("TripSpeed", 1f, description: "How fast a trip goes on the map, 0.25 to 4; 2 is twice as fast to watch. The hours in the game stay the same");
        Pace.Setting = speed.Value is >= 0.25f and <= 4f ? speed.Value : 1f;
        speed.OnEntryValueChanged.Subscribe((_, now) => Pace.Setting = now is >= 0.25f and <= 4f ? now : 1f);
        var cost = category.CreateEntry("Cost", Costs.Usual, description: "What a trip takes of your food, water and energy, 1 to 5; 1 is the same as on foot. Warmth goes up half as much");
        Costs.Set(cost.Value);
        cost.OnEntryValueChanged.Subscribe((_, now) => Costs.Set(now));
        var danger = category.CreateEntry("Danger", 1f, description: "How often wolves find you on a trip, 0.25 to 4; 2 is twice as often [live]");
        Hazards.Danger = danger.Value is >= 0.25f and <= 4f ? danger.Value : 1f;
        danger.OnEntryValueChanged.Subscribe((_, now) => Hazards.Danger = now is >= 0.25f and <= 4f ? now : 1f);
        key = Enum.TryParse(keyName.Value, true, out KeyCode chosen) && chosen != KeyCode.None ? chosen : KeyCode.T;
        keyName.OnEntryValueChanged.Subscribe((_, now) => key = Enum.TryParse(now, true, out KeyCode other) && other != KeyCode.None ? other : KeyCode.T);
        stride = new Stride(usual.Value);
        Wolves.Install(LoggerInstance);
        Link.Mine = () => shown && Bar.Over || trip != null || far != null;

        Patch(typeof(PlayerManager), nameof(PlayerManager.PlayerIsWalking), postfix: nameof(AlsoWalking));
        Patch(typeof(SpawnRegionManager), "Update", prefix: nameof(NotWhileTraveling));
        Patch(typeof(FallDamage), nameof(FallDamage.ApplyFallDamage), prefix: nameof(FallHurts));
        Patch(typeof(Panel_HUD), nameof(Panel_HUD.EnableTimeOfDayScaleDisplay), prefix: nameof(NotWhileTraveling)); // the sign for waiting and sleeping
        LoggerInstance.Msg($"Middle click on the map makes a road, {key} walks it.");
    }

    private void Patch(Type type, string method, string? prefix = null, string? postfix = null)
    {
        try
        {
            HarmonyInstance.Patch(AccessTools.Method(type, method),
                prefix == null ? null : new HarmonyMethod(AccessTools.Method(typeof(JourneysMod), prefix)),
                postfix == null ? null : new HarmonyMethod(AccessTools.Method(typeof(JourneysMod), postfix)));
        }
        catch (Exception ex)
        {
            LoggerInstance.Error($"{type.Name}.{method}: {ex}");
        }
    }

    /// <summary>On a trip you walk, so it makes you as tired and hungry as walking does.</summary>
    private static void AlsoWalking(ref bool __result)
    {
        if (Trip.Walking || Costs.Asking)
            __result = true;
    }

    /// <summary>The game brings animals in wherever you pass. At this pace that would stop the picture again and again.</summary>
    private static bool NotWhileTraveling() => !Trip.Under;

    private static bool FallHurts(FallDamage __instance) => Time.time > Falls.Until || __instance.m_DieOnNextFall || __instance.m_FallFromRope;

    public override void OnUpdate()
    {
        if (failed || !enabled.Value)
            return;
        try
        {
            Work();
        }
        catch (Exception ex)
        {
            failed = true;
            LoggerInstance.Error($"Journeys are off until the next launch after an unexpected problem: {ex}");
            Stop("a problem");
            if (far != null)
                Light(); // a journey may have left the screen dark for the way into the next region
            (far, pending, offer) = (null, null, null);
            Try(Bar.Close);
            Try(Card.Close);
        }
    }

    public override void OnApplicationQuit() => Stop("the game closes");

    private void Stop(string why)
    {
        Trip? now = trip;
        trip = null;
        if (now != null)
            Try(() => now.Leave(why));
        Try(Wolves.Forget);
    }

    private void Try(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            LoggerInstance.Error(ex.ToString());
        }
    }

    private void Work()
    {
        if (!IsPlaying())
        {
            if (trip != null)
                Stop("the place is gone");
            Hide();
            Wolves.Forget();
            Story.Forget();
            WhileLoading();
            return;
        }
        Link.Connect(LoggerInstance);
        if (!Link.Ready)
        {
            Missing();
            return;
        }
        Wolves.Tick();
        if (trip != null)
        {
            Travel();
            return;
        }
        if (far != null && Onward())
            return;
        if (GameManager.m_ActiveSceneIsRegion)
            Story.Tick(LoggerInstance);
        if (stride.Watch())
            usual.Value = stride.Speed;
        if (!InterfaceManager.TryGetPanel(out Panel_Map map) || map == null || !map.IsEnabled())
        {
            Hide();
            return;
        }
        Look(map);
    }

    /// <summary>Without Map Markers there are no roads. Whoever presses the key on the map is told so there, not only in the log.</summary>
    private void Missing()
    {
        if (!InterfaceManager.TryGetPanel(out Panel_Map map) || map == null || !map.IsEnabled())
        {
            if (shown)
                Bar.Close();
            shown = false;
            return;
        }
        if (Input.GetKeyDown(key) && UIInput.selection == null)
        {
            Show(() => Bar.Say(LoggerInstance, "Journeys needs the Map Markers mod, 2.10.1 or newer"));
            shown = true;
        }
        if (shown)
            Bar.Work();
    }

    private void Hide()
    {
        if (shown)
            Bar.Close();
        shown = false;
        offer = null;
        plan = null;
        seen = null;
        quietUntil = 0f;
    }

    /// <summary>On the open map: is there a road, and can you go.</summary>
    private void Look(Panel_Map map)
    {
        if (Time.unscaledTime >= nextLook)
        {
            nextLook = Time.unscaledTime + 0.1f;
            Link.TakeClicks();
            if (Link.Searching())
                Link.Hurry(false); // no journey waits now: a search left in a hurry would make the map stutter
            if (GameManager.m_ActiveSceneIsRegion)
                Restore();
            IList? found = Link.Found(out Vector2 goal, out float shortBy);
            // a road that ends before the marker is no use where a rope is known in between: the journey goes to the rope
            bool roped = found != null && shortBy > Far.Short && Roped(map);
            if (found == null || !GameManager.m_ActiveSceneIsRegion || roped)
            {
                if (plan != null && shown)
                    Bar.Close();
                (plan, seen) = (null, null);
                bool had = offer != null;
                LookFar(map);
                if (had && offer == null && shown)
                    Bar.Close();
            }
            else if (found != seen)
            {
                offer = null;
                (seen, detail) = (found, "");
                Story.Scan(LoggerInstance, 3f);
                plan = new Plan(found, Link.Corners(found), goal, shortBy);
                if (shown)
                    Bar.Close();
            }
        }
        shown = plan != null || offer != null || quietUntil > 0f;
        if (plan != null && !plan.Ready)
        {
            plan.Work(1.5f);
            if (plan.Ready && plan.Trouble != "")
                LoggerInstance.Msg($"Road: {plan.Trouble}; {plan.Trail.Length:0} m of it can be used.");
            if (plan.Ready && plan.Story)
                LoggerInstance.Msg($"Road: it ends before a place the story watches; {plan.Trail.Length:0} m of it can be used.");
        }
        if (plan != null && plan.Ready && Time.unscaledTime >= quietUntil)
        {
            if (plan.Trail.Length < 40f)
            {
                if (plan.Story)
                {
                    // not "nearly there": the road is this short because the story watches what comes next
                    Show(() => Bar.Say(LoggerInstance, Trip.OnFoot));
                    quietUntil = Time.unscaledTime + 3f;
                }
                plan = null; // you're nearly there
            }
            else
            {
                if (Time.unscaledTime >= nextWords || detail == "")
                    Forecast(plan);
                Show(() => Bar.Offer(LoggerInstance, "Travel there", detail, warning, key.ToString(), costs));
            }
        }
        if (plan == null && offer != null && Time.unscaledTime >= quietUntil)
        {
            if (offer.Route == null)
            {
                if (!offer.Told)
                {
                    offer.Told = true;
                    string none = offer.Why != "" ? offer.Why : Same(offer.Scene, offer.From) ? "No road to your marker from here" : $"No open way to {offer.Name} from here";
                    Show(() => Bar.Say(LoggerInstance, none));
                    quietUntil = Time.unscaledTime + 3f;
                }
            }
            else
            {
                if (Time.unscaledTime >= nextWords || detail == "")
                    ForecastFar(offer);
                string title = $"Travel to {offer.Name}";
                Show(() => Bar.Offer(LoggerInstance, title, detail, warning, key.ToString(), costs));
            }
        }
        Bar.Work();
        bool go = Bar.Clicked || Input.GetKeyDown(key) && UIInput.selection == null;
        if (go && plan == null && offer?.Route != null && Time.unscaledTime >= quietUntil)
        {
            StartFar(offer);
            return;
        }
        if (!go || plan == null || !plan.Ready)
            return;
        string no = Refusal(plan, out float from);
        if (no != "")
        {
            LoggerInstance.Msg($"Trip: {no}.");
            Show(() => Bar.Say(LoggerInstance, no));
            quietUntil = Time.unscaledTime + 3f;
            return;
        }
        trip = new Trip(LoggerInstance, plan, from, stride.Now());
    }

    /// <summary>The strip isn't worth stopping for: the key works without it.</summary>
    private void Show(Action draw)
    {
        if (Time.unscaledTime < noStripUntil)
            return;
        try
        {
            draw();
        }
        catch (Exception ex)
        {
            noStripUntil = Time.unscaledTime + 5f;
            LoggerInstance.Warning($"The strip on the map didn't show: {ex}");
        }
    }

    private float noStripUntil;

    /// <summary>What the trip would cost if you left now. The weather and your load change it, so it's made anew each second.</summary>
    private void Forecast(Plan road)
    {
        nextWords = Time.unscaledTime + 1f;
        float speed = stride.Now(), hours = Trip.HoursFor(road.Trail.Length, speed);
        Need[] needs = Costs.Now();
        detail = $"{Pace.Metres(road.Trail.Length)}, about {Pace.Hours(hours)}";
        Fill(needs, hours);
        int first = Need.First(needs, hours);
        warning = Warning(road);
        if (first >= 0)
            warning = $"{needs[first].Trouble} after {Pace.Metres(road.Trail.Length * needs[first].Lasts / hours)}" + (warning != "" ? ". " + warning : "");
    }

    private void Fill(Need[] needs, float hours)
    {
        for (int i = 0; i < costs.Length; i++)
            costs[i] = new Cost(needs[i].Name, needs[i].Words(hours), needs[i].Now, needs[i].After(hours), needs[i].Short(hours));
    }

    private static string Warning(Plan road)
    {
        float closest = 0f;
        foreach (float close in road.Closeness)
            closest = Mathf.Max(closest, close);
        if (!Switches.Ambushes)
            closest = 0f;
        string wolves = closest >= 1f ? "Wolves hunt along this road" : closest > 0.1f ? "Wolves live near this road" : "";
        // where the story may need you the road is shorter than the marker says, and that has to be said whatever else is
        return road.Story ? "Ends early: the last part is on foot" + (wolves != "" ? ". " + wolves : "") : wolves != "" ? wolves : road.Ice ? "Ends at thin ice" : "";
    }

    private string Refusal(Plan road, out float from)
    {
        from = 0f;
        string no = Unfit();
        if (no != "")
            return no;
        from = road.Join(GameManager.GetPlayerObject().transform.position);
        return from < 0f ? "Set the marker again from here" : "";
    }

    /// <summary>Why you can't set out right now, whatever the road. Empty when you can.</summary>
    private static string Unfit()
    {
        PlayerManager you = GameManager.GetPlayerManagerComponent();
        if (you.GetControlMode() != PlayerControlMode.Normal || you.PlayerIsClimbing() || GameManager.AreControlsLockedForIntro() || GameManager.GetPassTime().IsPassingTime() || GameManager.GetRestComponent().IsSleeping())
            return "You can't travel right now";
        if (GameManager.GetPlayerMovementComponent().GetBodyCarryMovementMultiplier() < 0.99f)
            return "Not while you carry someone";
        if (Stride.Slowed() < 0.05f)
            return "You carry too much to walk";
        if (GameManager.GetWeatherComponent().IsBlizzard())
            return "Wait until the blizzard is over";
        if (Story.Aurora())
            return "Wait until the aurora is over";
        if (Story.Speaking())
            return "You can't travel right now";
        if (Wolves.AfterYou())
            return "Something is after you";
        if (GameManager.GetFatigueComponent().IsExhausted())
            return "You're too tired to travel";
        if (GameManager.GetConditionComponent().GetNormalizedCondition() < 0.15f)
            return "You're too weak to travel";
        return "";
    }

    private void Travel()
    {
        Bar.Work();
        trip!.Tick(!trip.Leaving && !trip.Asking && (Input.GetMouseButtonDown(1) || Input.GetKeyDown(key) && UIInput.selection == null));
        if (trip.Over)
        {
            Trip done = trip;
            trip = null;
            Hide();
            LegOver(done);
            return;
        }
        float share = trip.Share;
        if (Time.unscaledTime >= nextCosts)
        {
            nextCosts = Time.unscaledTime + 0.25f;
            Fill(Costs.Now(), trip.HoursLeft + (far?.Rest ?? 0f)); // what the rest of the road still takes
        }
        string title = trip.Title, words = trip.Words;
        if (far != null)
        {
            if (title == Trip.Usual)
                title = $"To {far.To.Name}";
            if (words == Trip.Stop && !far.Last)
                words = $"Next: {Passage(far.To.Route![far.Leg].To)}. {Trip.Stop}";
        }
        Show(() => Bar.Going(LoggerInstance, title, words, share, costs));
        shown = true;
    }

    /// <summary>Whether a save is loaded. While the game starts up, some of its parts exist but aren't ready yet.</summary>
    private static bool IsPlaying()
    {
        if (GameManager.m_Instance == null || GameManager.IsMainMenuActive() || GameManager.IsEmptySceneActive())
            return false;
        string scene = GameManager.m_ActiveScene ?? "";
        if (scene == "" || scene.StartsWith("Boot", StringComparison.OrdinalIgnoreCase))
            return false;
        TimeOfDay? time = GameManager.GetTimeOfDayComponent();
        return time != null && time.IsInitializedForScene() && GameManager.GetPlayerTransform() != null;
    }
}

/// <summary>The parts of the mod that can be switched off one by one.</summary>
internal static class Switches
{
    public static bool Ambushes = true, Events = true, Regions = true;
}

/// <summary>The ground is right under you when a trip ends, so what the game takes for a fall doesn't hurt.</summary>
internal static class Falls
{
    public static float Until { get; private set; } = -1f;
    public static void Spare(float seconds) => Until = Math.Max(Until, Time.time + seconds);
}

/// <summary>How fast you walk, measured while you do, so a trip takes as long as it would on foot.</summary>
internal sealed class Stride
{
    private const float Guess = 2f, Slowest = 1.1f, Fastest = 3f, Window = 2f;

    private float since, length, slow = 1f;
    private Vector3 last;
    private bool walking;

    /// <summary>Without a load, in metres a second. 0 until it has been measured.</summary>
    public float Speed { get; private set; }

    public Stride(float known) => Speed = known >= Slowest && known <= Fastest ? known : 0f;

    /// <summary>What your load and a bad leg leave of it, 0 to 1.</summary>
    public static float Slowed()
    {
        Encumber? load = GameManager.GetEncumberComponent();
        PlayerMovement? legs = GameManager.GetPlayerMovementComponent();
        return Mathf.Clamp01((load != null ? load.GetEncumbranceSlowdownMultiplier() : 1f) * (legs != null ? legs.GetLimpMovementMultiplier() : 1f));
    }

    public float Now() => (Speed > 0f ? Speed : Guess) * Mathf.Max(0.2f, Slowed());

    private static FieldInfo? cheat;
    private static bool looked;

    /// <summary>The Cheats mod makes you walk faster at the moment. That isn't how fast you walk.</summary>
    private static bool Hurried()
    {
        if (!looked)
        {
            looked = true;
            foreach (Assembly other in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (other.GetName().Name == "Cheats")
                    cheat = other.GetType("Cheats.Speed")?.GetField("On", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            }
        }
        return cheat != null && cheat.GetValue(null) is true;
    }

    /// <summary>Every frame. True when it has learned something new.</summary>
    public bool Watch()
    {
        if (!GameManager.m_ActiveSceneIsRegion || InterfaceManager.IsOverlayActiveCached())
        {
            walking = false;
            return false;
        }
        PlayerManager you = GameManager.GetPlayerManagerComponent();
        bool now = you.GetControlMode() == PlayerControlMode.Normal && you.PlayerIsWalking() && !you.PlayerIsCrouched() && !Hurried();
        Vector3 at = GameManager.GetPlayerTransform().position;
        if (!now || !walking)
        {
            (walking, since, length, last) = (now, 0f, 0f, at);
            return false;
        }
        length += new Vector2(at.x - last.x, at.z - last.z).magnitude;
        since += Time.deltaTime;
        last = at;
        if (since < Window)
            return false;
        slow = Slowed();
        float speed = length / since / Mathf.Max(0.3f, slow);
        (since, length) = (0f, 0f);
        if (slow < 0.3f || speed < Slowest || speed > Fastest)
            return false; // against a wall, or faster than you can walk
        float before = Speed;
        Speed = Speed <= 0f ? speed : Mathf.Lerp(Speed, speed, 0.1f);
        return Mathf.Abs(Speed - before) > 0.005f;
    }
}
