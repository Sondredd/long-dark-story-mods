using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Journeys;

/// <summary>
/// Walks you along a road in fast motion. You really move, step by step over the ground, and the game's clock runs as
/// much faster as you do. So weather and daylight come out as on foot, and warmth, food, water and tiredness as on foot
/// plus what Costs adds. Wherever a trip ends, you have paid for exactly that far. Nothing has to be made good afterwards.
/// </summary>
internal sealed class Trip
{
    private const float FadeOut = 0.3f, FadeIn = 0.7f;

    private readonly MelonLogger.Instance log;
    private readonly Plan plan;
    private readonly float speed;      // metres a second on foot
    private readonly float times, begin;
    private readonly float clock;      // the game's own pace
    private readonly float condition;  // when you set out
    private readonly bool wasFreezing, wasExhausted, wasStarving, wasDry, wasHurt;
    private readonly float keen;
    private readonly double startHours;
    private readonly Costs costs = new();
    private readonly Need[] told;      // what the map said an hour would take
    private readonly float metresAnHour;
    private readonly float began = Time.unscaledTime;
    private readonly float chillFirst, feltFirst, buffFirst; // for the log: why the cold came out as it did
    private float lastHours, passed;   // what the game's clock did since the last frame
    private float owed;                // metres the clock is ahead of you
    private float faster = 1f, set = -1f, rush = 1f;
    private Camera? eye;
    private vp_FPSCamera? head;
    private float facing, nextWatch;
    private int seen;                  // what the camera drew
    private vp_FPSController? legs;
    private float walked;
    private int near, piece;
    private bool changed;              // the clock and the rest are ours at the moment
    private float closeAt = -1f;
    private string after = "";         // said once you can see again
    private Vector3? toWolf;
    private float huntedUntil, nextTry;
    private const float Hunted = 200f; // metres

    // what happens on the way
    private static readonly Queue<string> lately = new(); // the last few, so the same one doesn't come back at once
    private static readonly System.Random dice = new();
    private RoadEvent? happening;      // you're being asked
    private Outcome? doing;            // and this is what you chose
    private float hoursLeft, wary = 1f, waryUntil, lastEvent, saidUntil;
    private int events;
    private string said = "";

    /// <summary>You're on the way. For the parts of the game that ask what you're doing.</summary>
    public static bool Under { get; private set; }

    /// <summary>On the way, and not sitting still.</summary>
    public static bool Walking { get; private set; }

    /// <summary>For the strip.</summary>
    public const string Usual = "On the road", Stop = "Right click to stop here";
    public string Title => doing != null && doing.Doing != "" ? doing.Doing : Usual;
    public string Words => happening != null || doing != null ? "" : Time.unscaledTime < saidUntil ? said : Stop;
    public bool Asking => happening != null;

    public bool Over { get; private set; }

    /// <summary>It got to the end of its road, and the road went all the way.</summary>
    public bool Reached { get; private set; }

    /// <summary>Set before it ends: at the end of the road the screen stays dark, because the way into the next region follows at once.</summary>
    public bool StayDark;

    /// <summary>It ended that way: whoever asked for it has to make it light again.</summary>
    public bool Dark { get; private set; }
    public float Share => Mathf.Clamp01((walked - begin) / Mathf.Max(1f, plan.Trail.Length - begin));
    public float HoursLeft => (plan.Trail.Length - walked) / metresAnHour;
    public bool Leaving => closeAt >= 0f;

    public Trip(MelonLogger.Instance log, Plan plan, float from, float speed)
    {
        (this.log, this.plan, begin, walked, this.speed) = (log, plan, from, from, speed);
        times = Pace.Times(plan.Trail.Length - from, speed);
        piece = (int)(from / Hazards.Piece);
        keen = Wolves.Keen();
        TimeOfDay time = GameManager.GetTimeOfDayComponent();
        clock = time.GetDayLengthScale();
        startHours = lastHours = time.GetHoursPlayedNotPaused();
        chillFirst = GameManager.GetFreezingComponent().m_CurrentFreezingPerHour;
        feltFirst = GameManager.GetWeatherComponent().GetCurrentTemperatureWithWindchill();
        buffFirst = GameManager.GetPlayerManagerComponent().GetFreezingRateScaleBuff();
        condition = GameManager.GetConditionComponent().GetNormalizedCondition();
        wasFreezing = GameManager.GetFreezingComponent().IsFreezing();
        wasExhausted = GameManager.GetFatigueComponent().IsExhausted();
        wasStarving = GameManager.GetHungerComponent().IsStarving();
        wasDry = GameManager.GetThirstComponent().IsDehydrated();
        wasHurt = GameManager.GetSprainedAnkleComponent().HasSprainedAnkle();
        told = Costs.Now();
        metresAnHour = 1f / Mathf.Max(0.000001f, HoursFor(1f, speed));
        log.Msg($"Trip: {plan.Trail.Length - from:0} m at {speed:0.0} m/s, {times:0} times faster, about {Pace.Hours(HoursFor(plan.Trail.Length - from, speed))}; {plan.Grounds.Count} hunting grounds in the region, chance of wolves {Hazards.Whole(plan.Closeness, keen, plan.AnyWolves) * 100f:0}%.");
        try
        {
            Take();
        }
        catch
        {
            GiveBack();
            throw;
        }
    }

    public static float HoursFor(float metres, float speed) => metres / Mathf.Max(0.2f, speed) * GameManager.GetTimeOfDayComponent().GetTODHours(1f);

    private void Take()
    {
        GameObject you = GameManager.GetPlayerObject();
        changed = true;
        Under = Walking = true;
        legs = you.GetComponent<vp_FPSController>();
        if (legs != null)
        {
            legs.Stop();
            legs.enabled = false; // your own steps would sound like a machine
        }
        head = GameManager.GetVpFPSCamera();
        int start = near;
        heading = Ahead(ref start);
        facing = Quaternion.LookRotation(heading).eulerAngles.y;
        eye = GameManager.GetMainCamera();
        if (eye != null)
        {
            seen = eye.cullingMask;
            eye.cullingMask = 0; // the land flying past behind the map costs time and only blurs
        }
        Clock(times);
    }

    /// <summary>Everything back the way it was. Safe to call at any time, and more than once.</summary>
    public void GiveBack()
    {
        if (!changed)
            return;
        changed = false;
        Under = Walking = false;
        if (happening != null)
            Part("card", Card.Close);
        happening = null;
        doing = null;
        Part("clock", () => GameManager.GetTimeOfDayComponent()?.SetDayLengthScale(clock));
        Part("camera", () =>
        {
            if (eye != null && eye.cullingMask == 0)
                eye.cullingMask = seen;
        });
        Part("legs", () =>
        {
            if (legs == null)
                return;
            legs.enabled = true;
            legs.Stop();
        });
    }

    private void Part(string what, Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            log.Error($"Trip: the {what} didn't go back: {ex}");
        }
    }

    /// <summary>Every frame until it's over.</summary>
    public void Tick(bool stop)
    {
        if (Over)
            return;
        float hours = GameManager.GetTimeOfDayComponent().GetHoursPlayedNotPaused();
        (passed, lastHours) = (Mathf.Max(0f, hours - lastHours), hours);
        if (plan.Scene != GameManager.m_ActiveScene)
        {
            Leave("another place is loading");
            return;
        }
        bool map = InterfaceManager.TryGetPanel(out Panel_Map panel) && panel != null && panel.IsEnabled();
        if (Leaving)
        {
            if (Time.unscaledTime >= closeAt || !map)
                Arrive(map ? panel : null);
            return;
        }
        PlayerManager you = GameManager.GetPlayerManagerComponent();
        if (you.GetControlMode() != PlayerControlMode.Normal)
        {
            Leave($"the game needs you ({you.GetControlMode()})");
            if (map)
                panel!.OnCancel();
            return;
        }
        if (!map)
        {
            End("you closed the map", "");
            Arrive(null);
            return;
        }
        Keep();
        costs.Tick(happening == null && doing == null, passed);
        if (happening != null)
        {
            Ask();
            return;
        }
        string trouble = Trouble(stop);
        if (trouble != "")
        {
            End(trouble, stop ? "" : trouble);
            return;
        }

        if (doing != null)
        {
            Do();
            return;
        }
        if (placed is Vector3 expected && Vector3.Distance(GameManager.GetPlayerObject().transform.position, expected) > 3f)
        {
            Leave("something else moved you");
            panel!.OnCancel();
            return;
        }
        // you get as far as the game's clock went on. So the road costs what it should however fast the game runs,
        // and after a frame that took long you catch up in steps the story can still follow
        owed += passed * metresAnHour;
        float step = Mathf.Min(owed, Mathf.Max(1f, speed * times * 0.1f));
        owed -= step;
        walked = Mathf.Min(plan.Trail.Length, walked + step);
        Spot at = plan.Trail.At(walked, ref near);
        // the height between two steps comes from the ground itself
        float y = plan.Look(at.X, at.Y + 0.7f, at.Z, 1.5f, out float ground, out _) ? ground : at.Y;
        Transform body = GameManager.GetPlayerObject().transform;
        body.position = new Vector3(at.X, y + 0.05f, at.Z);
        placed = body.position;
        heading = Ahead(ref near);
        Face();
        Physics.SyncTransforms(); // so that the story notices where you are

        while (piece < (int)(walked / Hazards.Piece))
        {
            piece++;
            if (Wolf(body.position) || Something())
                return;
        }
        if (walked >= plan.Trail.Length - 0.01f)
        {
            Reached = !plan.Ice && !plan.Story && plan.Trouble == "";
            End(plan.Story ? "arrived before a place the story watches" : "arrived", plan.Ice ? "Thin ice ahead" : plan.Story ? OnFoot : plan.Trouble != "" ? "You can't get any further here" : "");
        }
    }

    /// <summary>Where the road goes here, over a few metres, so that a corner is a turn and not a jump.</summary>
    private Vector3 Ahead(ref int step)
    {
        int a = step, b = step;
        Spot from = plan.Trail.At(Mathf.Max(0f, walked - 2f), ref a), to = plan.Trail.At(Mathf.Min(plan.Trail.Length, walked + 5f), ref b);
        Vector3 way = new(to.X - from.X, 0f, to.Z - from.Z);
        return way.sqrMagnitude > 0.01f ? way.normalized : heading;
    }

    /// <summary>You look where you walk. The arrow on the map points where you look.</summary>
    private void Face()
    {
        if (head == null)
            return;
        facing = Mathf.LerpAngle(facing, Quaternion.LookRotation(heading).eulerAngles.y, 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
        head.Angle = new Vector2(facing, 0f);
        head.UpdateCameraRotation(); // the game doesn't do it itself while the map is open
    }

    private Vector3 heading = Vector3.forward;
    private Vector3? placed; // where the last step left you

    private bool Wolf(Vector3 you)
    {
        if (piece >= plan.Closeness.Count || !Switches.Ambushes)
            return false;
        float close = plan.Closeness[piece];
        // once they're after you, a bad spot for it only puts it off: they try again further along
        bool hunted = walked < huntedUntil;
        if (hunted && walked < nextTry)
            return false;
        if (!hunted && !Wolves.Roll(Hazards.Chance(close, Hazards.Piece, walked - begin, keen * (walked < waryUntil ? wary : 1f), plan.AnyWolves)) || !Wolves.About())
            return false;
        HuntingGround? ground = Hazards.Closest(plan.Grounds, you.x, you.z, out _);
        if (ground == null || !Wolves.Ambush(ground, you, heading, plan, out Vector3 from))
        {
            if (!hunted)
                huntedUntil = walked + Hunted;
            nextTry = walked + 30f;
            return false;
        }
        toWolf = from;
        End($"wolves after {walked - begin:0} m, closeness {close:0.00}", Wolves.Kind == "bear" ? "A bear has found you" : Wolves.Kind == "pack" ? "A pack is hunting you" : "Something is hunting you");
        return true;
    }

    /// <summary>Whether one of the small events comes up here.</summary>
    private bool Something()
    {
        float left = plan.Trail.Length - walked;
        if (!Switches.Events || dice.NextDouble() >= Events.Chance(Hazards.Piece, walked - begin, left, walked - lastEvent, events))
            return false;
        int a = near, b = near;
        Spot from = plan.Trail.At(walked - 8f, ref a), to = plan.Trail.At(walked + 8f, ref b);
        Around around = new(Switches.Ambushes && piece < plan.Closeness.Count && plan.AnyWolves && Wolves.About() ? plan.Closeness[piece] : 0f, Mathf.Abs(to.Y - from.Y) / 16f, GameManager.GetTimeOfDayComponent().IsNight());
        RoadEvent? one = Events.Pick(around, lately.ToArray(), dice.NextDouble());
        if (one == null)
            return false;
        events++;
        lastEvent = walked;
        try
        {
            Card.Show(log, one.Title, one.Text, one.Choices.Select(c => (c.Name, c.Note)).ToArray());
        }
        catch (Exception ex)
        {
            events = Events.MostInOneTrip; // the trip is worth more than what happens on it
            log.Warning($"Trip: \"{one.Name}\" couldn't be shown: {ex}");
            return false;
        }
        lately.Enqueue(one.Name);
        while (lately.Count > 3)
            lately.Dequeue();
        happening = one;
        Clock(1f); // you have all the time you want to think about it
        log.Msg($"Trip: \"{one.Name}\" after {walked - begin:0} m.");
        return true;
    }

    /// <summary>How many times faster than usual the day goes by, as you see it.</summary>
    private void Clock(float faster)
    {
        this.faster = faster;
        Keep();
    }

    /// <summary>
    /// Every frame. Something else may make the whole game run faster meanwhile: Faster Actions does, whenever the day
    /// goes by quicker. That is taken out again here, so a trip takes as long to watch as it was meant to.
    /// </summary>
    private void Keep()
    {
        rush = Time.timeScale > 0.01f ? Mathf.Clamp(Time.timeScale, 0.1f, 10f) : 1f;
        // at its usual pace the day is left as it was, so nobody takes it for something to speed up
        float scale = faster <= 1.001f ? clock : clock * rush / faster;
        if (Mathf.Abs(scale - set) <= 0.00001f * scale)
            return;
        set = scale;
        GameManager.GetTimeOfDayComponent().SetDayLengthScale(scale);
    }

    private void Ask()
    {
        Card.Work();
        if (Card.Shown && Card.Chosen < 0)
            return;
        RoadEvent one = happening!;
        int chosen = Card.Chosen;
        happening = null;
        Card.Close();
        if (chosen < 0 || chosen >= one.Choices.Length)
        {
            Clock(times); // the game took the card away: you just walk on
            return;
        }
        log.Msg($"Trip: \"{one.Choices[chosen].Name}\".");
        doing = one.Choices[chosen].Does;
        hoursLeft = doing.Hours;
        Walking = !doing.Rest;
        if (hoursLeft <= 0f)
        {
            Do();
            return;
        }
        // two or three seconds in front of the screen, whatever it takes in the game
        Clock(Mathf.Clamp(hoursLeft / HourShare() / 2.5f, 1f, Pace.MostTimes));
    }

    /// <summary>Hours that pass in a second at the game's own pace.</summary>
    private float HourShare() => GameManager.GetTimeOfDayComponent().GetTODHours(1f) * GameManager.GetTimeOfDayComponent().GetDayLengthScale() / clock;

    /// <summary>Time passes with what you chose, and then you get what comes of it.</summary>
    private void Do()
    {
        hoursLeft -= passed;
        if (hoursLeft > 0f)
            return;
        Outcome what = doing!;
        doing = null;
        Walking = true;
        Clock(times);
        if (what.Wolves != 1f)
            (wary, waryUntil) = (what.Wolves, walked + Events.Stretch);
        if (what.Tired > 0f)
            GameManager.GetFatigueComponent().AddFatigue(what.Tired);
        costs.Tick(false); // that was the price already
        if (what.Sprain > 0f && dice.NextDouble() < what.Sprain)
        {
            GameManager.GetSprainsComponent().MaybeSprainAnkle();
            log.Msg("Trip: a sprained ankle.");
            End("you hurt yourself", what.Hurt);
            return;
        }
        if (what.Item != "")
        {
            int many = dice.NextDouble() < what.Nothing ? 0 : dice.Next(what.Least, what.Most + 1);
            GearItem? got = many > 0 ? GameManager.GetPlayerManagerComponent().InstantiateItemInPlayerInventory(what.Item, many, true) : null;
            log.Msg($"Trip: {(got != null ? $"{many} {what.Item}" : "nothing")} found.");
            Say(got != null ? string.Format(what.Found, many) : what.Empty);
        }
        else if (what.Found != "")
            Say(what.Found);
    }

    private void Say(string words) => (said, saidUntil) = (words, Time.unscaledTime + 4f);

    /// <summary>Said where a trip ends before a place the story watches. It gives nothing away: most such places are quiet.</summary>
    public const string OnFoot = "Go on by foot from here";
    private float nextStory;

    private string Trouble(bool stop)
    {
        if (stop)
            return "you stopped";
        if (Time.unscaledTime >= nextWatch)
        {
            nextWatch = Time.unscaledTime + 0.25f;
            if (Wolves.AfterYou())
                return "Something is after you";
            if (Time.unscaledTime >= nextStory)
            {
                // the story can put a new place on your road while you're on it
                nextStory = Time.unscaledTime + 4f;
                Story.Scan(log, 3f);
            }
            if (Story.Sudden(GameManager.GetPlayerObject().transform.position))
                return OnFoot;
        }
        if (GameManager.GetWeatherComponent().IsBlizzard())
            return "A blizzard is here";
        if (Story.Aurora())
            return "The aurora is here";
        if (Story.Speaking())
            return "You stop for a moment";
        if (!wasFreezing && GameManager.GetFreezingComponent().IsFreezing())
            return "You're freezing";
        if (!wasExhausted && GameManager.GetFatigueComponent().IsExhausted())
            return "You're too tired to go on";
        if (!wasHurt && GameManager.GetSprainedAnkleComponent().HasSprainedAnkle())
            return "You twisted your ankle";
        if (!wasDry && GameManager.GetThirstComponent().IsDehydrated())
            return "You need water";
        if (!wasStarving && GameManager.GetHungerComponent().IsStarving())
            return "You need food";
        float now = GameManager.GetConditionComponent().GetNormalizedCondition();
        if (now < condition - 0.15f || now < 0.2f && now < condition - 0.02f)
            return "You can't go on like this";
        return "";
    }

    /// <summary>The trip ends where you are: the screen goes dark, the map closes, and you stand there.</summary>
    private void End(string why, string say)
    {
        TimeOfDay time = GameManager.GetTimeOfDayComponent();
        Vector3 at = GameManager.GetPlayerObject().transform.position;
        log.Msg($"Trip: {why}, after {walked - begin:0} m and {time.GetHoursPlayedNotPaused() - startHours:0.00} h, at {at.x:0}, {at.y:0}, {at.z:0}.");
        float off = eye != null ? Mathf.Abs(Mathf.DeltaAngle(eye.transform.eulerAngles.y, facing)) : -1f;
        log.Msg($"Trip: the road took {costs.Took(told, (walked - begin) / metresAnHour)}; you look {off:0} degrees away from it.");
        log.Msg($"Trip: {Time.unscaledTime - began:0.0} s to watch, planned {(plan.Trail.Length - begin) / Mathf.Max(0.2f, speed) / times:0.0} s for all of it, the game ran {rush:0.#} times as fast; cold an hour {chillFirst:0.0} at first and {GameManager.GetFreezingComponent().m_CurrentFreezingPerHour:0.0} now, it felt like {feltFirst:0.0} and {GameManager.GetWeatherComponent().GetCurrentTemperatureWithWindchill():0.0} degrees, warm drink {buffFirst:0.00} and {GameManager.GetPlayerManagerComponent().GetFreezingRateScaleBuff():0.00}.");
        (faster, set) = (1f, clock);
        after = say;
        // time goes back to normal at once, so nothing more happens to you in the dark
        Part("clock", () => time.SetDayLengthScale(clock));
        CameraFade.StartAlphaFade(Color.black, false, FadeOut, 0f, null);
        closeAt = Time.unscaledTime + FadeOut + 0.05f;
    }

    private void Arrive(Panel_Map? map)
    {
        Over = true;
        Dark = StayDark && Reached && toWolf == null;
        try
        {
            GiveBack();
            Falls.Spare(3f);
            Transform body = GameManager.GetPlayerObject().transform;
            Vector3 look = toWolf is Vector3 wolf ? wolf - body.position : heading;
            look.y = 0f;
            PlayerManager you = GameManager.GetPlayerManagerComponent();
            if (look.sqrMagnitude > 0.01f && you.GetControlMode() == PlayerControlMode.Normal)
            {
                // not straight at it: you hear it and still have to find it
                Quaternion turn = Quaternion.LookRotation(look) * Quaternion.Euler(0f, toWolf == null ? 0f : UnityEngine.Random.Range(-18f, 18f), 0f);
                you.TeleportPlayer(body.position + Vector3.up * 0.05f, turn);
                you.StickPlayerToGround();
            }
            if (map != null)
                map.OnCancel();
        }
        catch
        {
            Dark = false;
            throw;
        }
        finally
        {
            if (!Dark)
                CameraFade.StartAlphaFade(Color.black, true, FadeIn, 0.1f, null);
        }
        if (after != "")
            HUDMessage.AddMessage(after, false, false);
        if (toWolf != null)
            Wolves.Release(1.2f);
    }

    /// <summary>At once and without a word: something bigger is going on, or something went wrong.</summary>
    public void Leave(string why)
    {
        if (Over)
            return;
        Over = true;
        Reached = false;
        log.Msg($"Trip: ends after {walked - begin:0} m, {why}.");
        GiveBack();
        Falls.Spare(3f);
        if (Leaving)
            Part("light", () => CameraFade.StartAlphaFade(Color.black, true, 0.3f, 0f, null)); // never leave the screen dark
    }
}
