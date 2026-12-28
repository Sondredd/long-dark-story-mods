using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Cheats;

/// <summary>Carry as much as you like. The game reads its limits from here all the time and doesn't save them.</summary>
internal static class Weight
{
    private const float Most = 9999f;

    public static bool On;

    private static Encumber? changed;
    private static float max, tired, noSprint, noWalk, low, medium, high, food;

    public static void Tick()
    {
        if (!On)
        {
            Restore();
            return;
        }
        Encumber? now = GameManager.GetEncumberComponent();
        if (now == null || (changed != null && changed.Pointer == now.Pointer && now.m_MaxCarryCapacityKG >= Most))
            return;
        // a new one comes with the game's own numbers
        (max, tired, noSprint, noWalk) = (now.m_MaxCarryCapacityKG, now.m_MaxCarryCapacityWhenExhaustedKG, now.m_NoSprintCarryCapacityKG, now.m_NoWalkCarryCapacityKG);
        (low, medium, high, food) = (now.m_EncumberLowThresholdKG, now.m_EncumberMedThresholdKG, now.m_EncumberHighThresholdKG, now.m_HourlyCalorieBurnPerKG);
        changed = now;
        now.m_MaxCarryCapacityKG = now.m_MaxCarryCapacityWhenExhaustedKG = Most;
        now.m_EncumberLowThresholdKG = Most + 10f;
        now.m_EncumberMedThresholdKG = Most + 20f;
        now.m_EncumberHighThresholdKG = Most + 30f;
        now.m_NoSprintCarryCapacityKG = Most + 40f;
        now.m_NoWalkCarryCapacityKG = Most + 60f;
        now.m_HourlyCalorieBurnPerKG = 0f; // a hundred kilos would starve you
    }

    private static void Restore()
    {
        Encumber? old = changed;
        changed = null;
        if (old == null || old.m_MaxCarryCapacityKG < Most)
            return;
        (old.m_MaxCarryCapacityKG, old.m_MaxCarryCapacityWhenExhaustedKG, old.m_NoSprintCarryCapacityKG, old.m_NoWalkCarryCapacityKG) = (max, tired, noSprint, noWalk);
        (old.m_EncumberLowThresholdKG, old.m_EncumberMedThresholdKG, old.m_EncumberHighThresholdKG, old.m_HourlyCalorieBurnPerKG) = (low, medium, high, food);
    }
}

/// <summary>The game has a switch of its own for this, which it doesn't save. Being tired doesn't shorten your sprint either.</summary>
internal static class Stamina
{
    public static bool On;

    private static bool set;

    public static void Install(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
    {
        try
        {
            harmony.Patch(AccessTools.Method(typeof(PlayerMovement), nameof(PlayerMovement.GetModifiedMaxSprintStamina)), postfix: new HarmonyMethod(AccessTools.Method(typeof(Stamina), nameof(AfterMost))));
        }
        catch (Exception ex)
        {
            log.Error($"Being tired still shortens your sprint: {ex}");
        }
    }

    public static void Tick()
    {
        if (On == set && (!On || PlayerMovement.m_UnlimitedSprint))
            return;
        PlayerMovement.m_UnlimitedSprint = On; // also again, should loading a place have reset it
        set = On;
    }

    private static void AfterMost(PlayerMovement __instance, ref float __result)
    {
        if (On)
            __result = __instance.m_MaxSprintStamina;
    }
}

/// <summary>Raises the game's walking numbers only while it works out one step, so they are its own the rest of the time.</summary>
internal static class Speed
{
    public static bool On;
    public static float Factor = 4f;

    private static bool raised;
    private static float slowest, fastest, push;

    public static void Install(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
    {
        try
        {
            harmony.Patch(AccessTools.Method(typeof(vp_FPSController), "UpdateMoves"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(Speed), nameof(Before))), finalizer: new HarmonyMethod(AccessTools.Method(typeof(Speed), nameof(After))));
        }
        catch (Exception ex)
        {
            log.Error($"No fast walking: {ex}");
        }
    }

    private static void Before(vp_FPSController __instance)
    {
        if (!On || raised)
            return;
        (slowest, fastest, push) = (__instance.MotorVelocityMin, __instance.MotorVelocityMax, __instance.MotorAcceleration);
        raised = true;
        __instance.MotorVelocityMin = slowest * Factor;
        __instance.MotorVelocityMax = fastest * Factor;
        __instance.MotorAcceleration = push * Factor;
        if (Falls.WhenFast())
            Falls.Spare(3f);
    }

    private static void After(vp_FPSController __instance)
    {
        if (!raised)
            return;
        raised = false;
        (__instance.MotorVelocityMin, __instance.MotorVelocityMax, __instance.MotorAcceleration) = (slowest, fastest, push);
    }
}

/// <summary>At this speed you fly off every small ledge, so falls don't hurt then, nor right after traveling. Falls the story wants still do.</summary>
internal static class Falls
{
    private static float until = -1f;

    /// <summary>Whether fast walking spares you. Fast travel always does, for the moment you're set down.</summary>
    public static Func<bool> WhenFast = () => true;

    public static void Spare(float seconds) => until = Math.Max(until, Time.time + seconds);

    public static void Install(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
    {
        try
        {
            harmony.Patch(AccessTools.Method(typeof(FallDamage), nameof(FallDamage.ApplyFallDamage)), prefix: new HarmonyMethod(AccessTools.Method(typeof(Falls), nameof(Before))));
        }
        catch (Exception ex)
        {
            log.Error($"Falls hurt as usual: {ex}");
        }
    }

    private static bool Before(FallDamage __instance) => Time.time > until || __instance.m_DieOnNextFall || __instance.m_FallFromRope;
}
