using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// Auto walk goes on while you look at the map, the backpack or one of their other pages. The game itself ends it as soon
/// as a screen opens. You walk straight on in the direction you looked, never run, and nothing you press on the
/// screen steers. As you can't see the way, you stop before thin ice and drops, and when you're hunted, hurt or stuck.
///
/// With a road to your marker on the map (Map Markers), auto walk follows that road instead of going straight, behind a
/// screen or not, and ends where the road ends. You can look around meanwhile.
///
/// A new press of a movement key ends auto walk altogether, wherever it is; turning the view never does.
/// </summary>
internal static class WalkOn
{
    private const float LookEvery = 0.1f;

    private static readonly WalkState state = new();
    private static readonly Il2CppSystem.Type[] pages = new Il2CppSystem.Type[8];
    private static readonly Il2CppSystem.Type[] stops = new Il2CppSystem.Type[13];
    private static readonly List<Bounds> thinIce = new();

    private static MelonLogger.Instance log = null!;
    private static MelonPreferences_Entry<bool> wanted = null!, follow = null!;
    private static bool ready, failed, was, stepping, hidden;
    private static int keys, pressed;

    // the road
    private static RoadPath? road;
    private static bool walking, prepared;
    private static int roadSeen = -1, toldFar = -1;
    private static float nextRoad, turnedAt, yawSet, roadStart;
    private static string say = "", scene = "";
    private static Vector3 last, stuckAt, start, looked;
    private static float nextLook, nextHunt, stuckTime, condition, conditionTime, highest, pace;
    private static bool sprained;
    private static int solid;

    public static void Install(HarmonyLib.Harmony harmony, MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        log = logger;
        wanted = category.CreateEntry("AutoWalkBehindScreens", true, description: "Auto walk goes on while the map or the backpack is open [live]");
        follow = category.CreateEntry("AutoWalkFollowsRoad", true, description: "Auto walk follows the road to your marker on the map, when you stand on it [live]");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(vp_FPSController), nameof(vp_FPSController.ShouldFreezeMovement)), Mine(nameof(BeforeFreeze)), Mine(nameof(AfterFreeze)));
            harmony.Patch(AccessTools.Method(typeof(PlayerManager), nameof(PlayerManager.PlayerCanSprint)), postfix: Mine(nameof(NoRunning)));
            harmony.Patch(AccessTools.Method(typeof(vp_FPSPlayer), nameof(vp_FPSPlayer.Update)), Mine(nameof(Before)), Mine(nameof(After)));
        }
        catch (Exception ex)
        {
            failed = true;
            log.Error($"Auto walk stops when a screen opens, as the game has it: {ex}");
        }
    }

    private static HarmonyMethod Mine(string name) => new(AccessTools.Method(typeof(WalkOn), name));

    private static void Before(vp_FPSPlayer __instance)
    {
        if (failed)
            return;
        was = __instance.m_AutoWalking;
        try
        {
            int now = MoveKeys();
            pressed = now & ~keys; // only a key that goes down now: one you held when the walk began doesn't count
            keys = now;
        }
        catch (Exception ex)
        {
            failed = true;
            log.Error($"Auto walk stops when a screen opens until the next launch, as the game has it: {ex}");
        }
    }

    /// <summary>Forward, back, left and right, by the keys the game has for them, as one bit each.</summary>
    private static int MoveKeys()
    {
        InputSystemRewired? input = Il2Cpp.InputManager.m_InputSystem;
        if (input == null)
            return 0;
        return (input.GetButton(Il2Cpp.InputManager.InputAction.Up) ? 1 : 0) | (input.GetButton(Il2Cpp.InputManager.InputAction.Down) ? 2 : 0)
            | (input.GetButton(Il2Cpp.InputManager.InputAction.Left) ? 4 : 0) | (input.GetButton(Il2Cpp.InputManager.InputAction.Right) ? 8 : 0);
    }

    /// <summary>You took over: a movement key ends auto walk for good, on a road, off it and behind a screen.</summary>
    private static void Dismiss(vp_FPSPlayer you)
    {
        bool behind = state.Carrying;
        you.m_AutoWalking = false;
        state.Stop();
        say = behind ? "Auto walk off" : "";
        Done(you.Controller, "you pressed a movement key", behind);
        Idle();
    }

    private static void After(vp_FPSPlayer __instance)
    {
        if (failed)
            return;
        try
        {
            // typing a W into a search box isn't walking
            if (pressed != 0 && !UICamera.inputHasFocus && (was || state.Carrying || state.Waiting(Time.unscaledTime)))
                Dismiss(__instance);
            else if (was || state.Carrying || say != "" || state.Waiting(Time.unscaledTime))
                Turn(__instance);
        }
        catch (Exception ex)
        {
            failed = true;
            stepping = false;
            road = null;
            state.Stop();
            log.Error($"Auto walk stops when a screen opens until the next launch, as the game has it: {ex}");
        }
    }

    private static void Turn(vp_FPSPlayer you)
    {
        if (GameManager.m_IsPaused)
        {
            stepping = false;
            return;
        }
        Front front = InFront();
        if (say != "" && front == Front.Nothing)
        {
            HUDMessage.AddMessage(say, false, false);
            say = "";
        }
        bool before = state.Carrying;
        vp_FPSController legs = you.Controller;
        bool able = Able(legs, before || road != null);
        switch (state.Next(was && wanted.Value, you.m_AutoWalking, front, able, Time.unscaledTime))
        {
            case Walk.Go:
                if (!before)
                {
                    start = legs.transform.position;
                    say = "";
                    log.Msg("Auto walk goes on behind the screen.");
                }
                Step(you, legs, true);
                break;
            case Walk.GiveBack:
                stepping = false;
                you.m_AutoWalking = true;
                log.Msg($"Auto walk: {Vector3.Distance(start, legs.transform.position):0} m behind the screen, and on.");
                break;
            case Walk.End:
                Done(legs, "the game needed you, or something else moved you");
                Idle();
                break;
            default:
                stepping = false;
                if (state.Carrying)
                    Rest(legs.transform.position); // standing still for a good reason isn't being stuck
                else if (able && front == Front.Nothing && you.m_AutoWalking && follow.Value)
                    Step(you, legs, false); // the game walks; all that's left to do is to follow the road
                else
                    Idle();
                break;
        }
    }

    /// <summary>No auto walk at the moment: the next one starts afresh.</summary>
    private static void Idle()
    {
        if (road != null)
            log.Msg($"Auto walk left the road after {road.At - roadStart:0} m of it.");
        road = null;
        walking = prepared = false;
    }

    /// <summary>One frame of walking: behind a screen all of it is ours, in the open only the way along the road.</summary>
    private static void Step(vp_FPSPlayer you, vp_FPSController legs, bool behind)
    {
        Transform body = legs.transform;
        Vector3 feet = body.position;
        if (!prepared)
            Prepare(legs);
        Vector3 ahead = body.forward;
        ahead.y = 0f;
        ahead.Normalize();

        string over = "";
        if (follow.Value)
        {
            Join(feet);
            if (road != null)
            {
                float look = Mathf.Clamp(1f + 2f * pace, 1f, 6f);
                switch (road.Next(feet.x, feet.y, feet.z, look, out float dx, out float dz))
                {
                    case Heading.On:
                        ahead = new Vector3(dx, 0f, dz);
                        break;
                    case Heading.Arrived:
                        over = RoadLink.ShortBy > 3f ? "The road ends here" : "You're there";
                        break;
                    default:
                        Leave("You left the road");
                        break;
                }
            }
        }
        walking = true;
        if (road == null && !behind)
            return; // the game's own auto walk, as it always was

        string trouble = over != "" ? over : Trouble(feet, ahead, behind);
        if (trouble != "")
        {
            stepping = false;
            if (behind)
            {
                state.Stop();
                say = trouble;
            }
            else
            {
                you.m_AutoWalking = false;
                HUDMessage.AddMessage(trouble, false, false);
            }
            Done(legs, trouble, behind);
            Idle();
            return;
        }
        stepping = behind;
        Vector3 own = body.InverseTransformDirection(ahead);
        legs.m_MoveInput = new Vector2(own.x, own.z);
        if (behind)
            you.m_MovementInputLastFrame = true;
        if (road != null)
            Face(you, ahead, behind);
    }

    /// <summary>Take the road if you stand on it: when the walk starts, and when the map gets another road meanwhile.</summary>
    private static void Join(Vector3 feet)
    {
        float now = Time.unscaledTime;
        if (walking && now < nextRoad)
            return;
        nextRoad = now + 0.25f;
        RoadLink.Read(log);
        if (walking && RoadLink.Version == roadSeen)
            return;
        roadSeen = RoadLink.Version;
        bool had = road != null;
        if (had)
            log.Msg($"Auto walk: another road, after {road!.At - roadStart:0} m of this one.");
        road = RoadLink.Corners.Count >= 2 ? new RoadPath(RoadLink.Corners) : null;
        if (road == null)
        {
            if (had)
                Tell("The road is gone");
        }
        else if (!road.Join(feet.x, feet.y, feet.z))
        {
            road = null;
            if (had || toldFar != roadSeen)
                Tell(had ? "You left the road" : "You're not on the road to your marker. Open the map to renew it");
            toldFar = roadSeen;
        }
        else
        {
            roadStart = road.At;
            (turnedAt, yawSet) = (float.NegativeInfinity, float.NaN);
            Rest(feet);
            log.Msg($"Auto walk follows the road: {road.Length - road.At:0} m to go.");
            if (!had)
                Tell("Following the road to your marker");
        }
    }

    private static void Leave(string words)
    {
        if (road == null)
            return;
        log.Msg($"Auto walk left the road after {road.At - roadStart:0} m of it: {words}.");
        road = null;
        Tell(words);
    }

    /// <summary>At once in the open, and after the screen has closed otherwise.</summary>
    private static void Tell(string words)
    {
        if (InterfaceManager.s_IsOverlayActive)
            say = words;
        else
            HUDMessage.AddMessage(words, false, false);
    }

    /// <summary>
    /// You look along the road, gently, so a turn of the road isn't a walk sideways. Your own look wins: after you've
    /// turned, the view is left alone for a while. Behind a screen it also turns the arrow on the map.
    /// </summary>
    private static void Face(vp_FPSPlayer you, Vector3 ahead, bool behind)
    {
        vp_FPSCamera? head = you.FPSCamera;
        if (head == null)
            return;
        float now = Time.unscaledTime, yaw = head.m_Yaw;
        if (!behind && (!float.IsNaN(yawSet) && Mathf.Abs(Mathf.DeltaAngle(yaw, yawSet)) > 0.05f || you.m_InZoom))
            turnedAt = now;
        if (behind || now - turnedAt > 2.5f)
        {
            float want = Quaternion.LookRotation(ahead).eulerAngles.y - head.m_InitialRotation.x;
            float turn = Mathf.DeltaAngle(yaw, want) * (1f - Mathf.Exp(-3f * Time.unscaledDeltaTime));
            head.m_Yaw = yaw + Mathf.Clamp(turn, -120f * Time.unscaledDeltaTime, 120f * Time.unscaledDeltaTime);
            if (behind)
                head.UpdateCameraRotation(); // the game doesn't do it itself while a screen is open
        }
        yawSet = head.m_Yaw;
    }

    private static void Done(vp_FPSController? legs, string why, bool behind = true)
    {
        stepping = false;
        log.Msg(behind ? $"Auto walk ended behind the screen{(legs != null ? $" after {Vector3.Distance(start, legs.transform.position):0} m" : "")}: {why}." : $"Auto walk ended: {why}.");
    }

    /// <summary>The page has to be the only thing open. Anything on top of it, such as eating or a question, makes you stand still.</summary>
    private static Front InFront()
    {
        bool locked = GameManager.ControlsLocked();
        if (!InterfaceManager.s_IsOverlayActive)
            return locked ? Front.Locked : Front.Nothing;
        if (locked || GameManager.GetPassTime().IsPassingTime() || GameManager.GetPlayerManagerComponent().IsCancelableActionInProgress())
            return Front.Other;
        Collect();
        InterfaceManager all = InterfaceManager.GetInstance();
        return Any(all, pages) && !Any(all, stops) && !Crafting(all) ? Front.Screen : Front.Other;
    }

    private static bool Any(InterfaceManager all, Il2CppSystem.Type[] kinds)
    {
        foreach (Il2CppSystem.Type kind in kinds)
        {
            if (all.TryGetPanel_Internal(kind, out Panel_Base panel) && panel != null && panel.IsEnabled())
                return true;
        }
        return false;
    }

    private static bool Crafting(InterfaceManager all) =>
        all.TryGetPanel_Internal(pages[3], out Panel_Base panel) && panel != null && panel.TryCast<Panel_Crafting>() is Panel_Crafting table && table.m_CraftingInProgress;

    private static void Collect()
    {
        if (ready)
            return;
        pages[0] = Il2CppType.Of<Panel_Map>();
        pages[1] = Il2CppType.Of<Panel_Inventory>();
        pages[2] = Il2CppType.Of<Panel_Clothing>();
        pages[3] = Il2CppType.Of<Panel_Crafting>();
        pages[4] = Il2CppType.Of<Panel_FirstAid>();
        pages[5] = Il2CppType.Of<Panel_Log>();
        pages[6] = Il2CppType.Of<Panel_MissionsStory>();
        pages[7] = Il2CppType.Of<Panel_ActionsRadial>(); // the wheel is one way to these pages
        stops[0] = Il2CppType.Of<Panel_Inventory_Examine>();
        stops[1] = Il2CppType.Of<Panel_GenericProgressBar>();
        stops[2] = Il2CppType.Of<Panel_Confirmation>();
        stops[3] = Il2CppType.Of<Panel_PauseMenu>();
        stops[4] = Il2CppType.Of<Panel_OptionsMenu>();
        stops[5] = Il2CppType.Of<Panel_Loading>();
        stops[6] = Il2CppType.Of<Panel_Container>();
        stops[7] = Il2CppType.Of<Panel_BodyHarvest>();
        stops[8] = Il2CppType.Of<Panel_PickUnits>();
        stops[9] = Il2CppType.Of<Panel_PickWater>();
        stops[10] = Il2CppType.Of<Panel_Rest>();
        stops[11] = Il2CppType.Of<Panel_TutorialPopup>();
        stops[12] = Il2CppType.Of<Panel_Repair>();
        ready = true;
    }

    /// <summary>On your own feet. On a trip of the Journeys mod your legs are switched off, and fast travel is a jump.</summary>
    private static bool Able(vp_FPSController? legs, bool carrying)
    {
        if (legs == null || !legs.enabled)
            return false;
        PlayerManager you = GameManager.GetPlayerManagerComponent();
        if (you.GetControlMode() is not (PlayerControlMode.Normal or PlayerControlMode.BigCarry) || you.PlayerIsClimbing())
            return false;
        Vector3 at = legs.transform.position;
        bool jumped = carrying && (scene != GameManager.m_ActiveScene || Vector3.Distance(at, last) > 4f);
        last = at;
        return !jumped;
    }

    /// <summary>What the look ahead needs, once for each walk.</summary>
    private static void Prepare(vp_FPSController legs)
    {
        prepared = true;
        Vector3 at = legs.transform.position;
        scene = GameManager.m_ActiveScene;
        Rest(at);
        looked = at;
        pace = 0f;
        nextLook = nextHunt = 0f;
        condition = GameManager.GetConditionComponent().GetNormalizedCondition();
        conditionTime = Time.unscaledTime;
        sprained = GameManager.GetSprainedAnkleComponent().HasSprainedAnkle();
        highest = Mathf.Clamp(GameManager.GetFallDamageComponent().m_HeightStartDamage * 0.8f, 1.5f, 3f);

        int own = legs.gameObject.layer;
        solid = 0;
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
            if (area != null)
                thinIce.Add(area.bounds);
        }
    }

    private static void Rest(Vector3 at) => (stuckAt, stuckTime) = (at, Time.unscaledTime);

    /// <summary>What you'd have stopped for if you had seen it, in words for the screen. Empty while all is well.</summary>
    /// <param name="blind">behind a screen. In the open you see wolves and wounds yourself, and only the ground is watched.</param>
    private static string Trouble(Vector3 feet, Vector3 ahead, bool blind)
    {
        float now = Time.unscaledTime;
        if (now < nextLook)
            return "";
        nextLook = now + LookEvery;

        float left = GameManager.GetConditionComponent().GetNormalizedCondition();
        if (blind && (left < condition - 0.01f || !sprained && GameManager.GetSprainedAnkleComponent().HasSprainedAnkle()))
            return "You stopped: you're hurt";
        if (now - conditionTime > 1f)
            (condition, conditionTime) = (left, now); // the slow loss from cold or hunger isn't a blow

        if (blind && now >= nextHunt)
        {
            nextHunt = now + 0.3f;
            if (Hunted(feet))
                return "You stopped: something is after you";
        }

        // what you cover until the next look; more than a step when something makes you much faster than walking
        pace = Mathf.Min(new Vector2(feet.x - looked.x, feet.z - looked.z).magnitude, 6f);
        looked = feet;
        if (GameManager.GetIceCrackingManager() is IceCrackingManager ice && ice != null && ice.IsInsideTrigger() || Ice(feet + ahead) || Ice(feet + ahead * 3f) || pace > 0.5f && Ice(feet + ahead * (3f + 2f * pace)))
            return "You stopped: thin ice";
        if (road != null ? Breaks(feet, ahead, pace) : Drop(feet, ahead, pace))
            return "You stopped: it goes down steeply here";

        if (Vector3.Distance(feet, stuckAt) > 0.5f)
            Rest(feet);
        else if (now - stuckTime > 3f)
            return "You stopped: something is in the way";
        return "";
    }

    private static bool Ice(Vector3 at)
    {
        foreach (Bounds b in thinIce)
        {
            if (at.x >= b.min.x && at.x <= b.max.x && at.z >= b.min.z && at.z <= b.max.z && at.y >= b.min.y - 2f && at.y <= b.max.y + 2f)
                return true;
        }
        return false;
    }

    /// <summary>
    /// No ground in front of you within the height that starts to hurt. Behind a wall there may be none either, but you
    /// don't get there. Looks one step ahead at walking pace, and as much further as you move between two looks.
    /// </summary>
    private static bool Drop(Vector3 feet, Vector3 ahead, float pace)
    {
        const float reach = 0.9f, apart = 0.5f;
        float far = reach + 1.5f * pace;
        Vector3 chest = feet + Vector3.up * 0.7f;
        float free = Physics.Raycast(chest, ahead, out RaycastHit wall, far + 0.3f, solid, QueryTriggerInteraction.Ignore) ? wall.distance - 0.3f : far;
        if (free < reach)
            return false;
        for (float at = reach; at <= free + 0.01f; at += apart)
        {
            if (!Physics.Raycast(chest + ahead * at, Vector3.down, 0.7f + highest, solid, QueryTriggerInteraction.Ignore))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The same on a road, which was planned over ground you can walk: slopes are fine, only a real fall isn't. Drop
    /// counts from the height of your feet, so on a slope it takes the way down for a fall when it looks far ahead.
    /// </summary>
    private static bool Breaks(Vector3 feet, Vector3 ahead, float pace) => Ledge.Ahead(feet.y, 0.9f + 1.5f * pace, highest,
        (float along, float top, float deep, out float ground) =>
        {
            Vector3 from = new(feet.x + ahead.x * along, top, feet.z + ahead.z * along);
            bool found = Physics.Raycast(from, Vector3.down, out RaycastHit hit, deep, solid, QueryTriggerInteraction.Ignore);
            ground = found ? hit.point.y : 0f;
            return found;
        },
        (along, height, length) => Physics.Raycast(new Vector3(feet.x + ahead.x * along, height, feet.z + ahead.z * along), ahead, length, solid, QueryTriggerInteraction.Ignore));

    private static bool Hunted(Vector3 you)
    {
        var all = BaseAiManager.m_BaseAis;
        for (int i = 0; all != null && i < all.Count; i++)
        {
            BaseAi animal = all[i];
            if (animal == null || !animal.gameObject.activeInHierarchy || animal.GetAiMode() is not (AiMode.Attack or AiMode.Stalking or AiMode.HoldGround or AiMode.PassingAttack or AiMode.JoinPack))
                continue;
            AiTarget target = animal.m_CurrentTarget;
            if (target != null && target.IsPlayer() && Vector3.Distance(animal.transform.position, you) < 90f)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The game holds you in place while a screen is open, and for several other reasons. For the length of this one
    /// question the screen doesn't count; the other reasons still do.
    /// </summary>
    private static void BeforeFreeze()
    {
        hidden = stepping && InterfaceManager.s_IsOverlayActive;
        if (hidden)
            InterfaceManager.s_IsOverlayActive = false;
    }

    private static void AfterFreeze()
    {
        if (hidden)
            InterfaceManager.s_IsOverlayActive = true;
        hidden = false;
    }

    /// <summary>Shift does other things on the map.</summary>
    private static void NoRunning(ref bool __result)
    {
        if (stepping)
            __result = false;
    }
}
