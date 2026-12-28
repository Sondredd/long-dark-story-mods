using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SleepPreview;

/// <summary>
/// Works out what the chosen hours of sleep, or of passing time, do to warmth, food and water, and when you get up.
/// It uses the rates the game itself counts with. Food and water are sure; warmth holds only while the weather does,
/// so its text says "about". Afterwards the log says how close it was.
/// </summary>
internal static class SleepForecast
{
    private static readonly Forecast shown = new() { Rows = new Row[3] };
    private static MelonLogger.Instance log = null!;
    private static float nextLook;
    private static int forHours = -1;
    private static bool forSleeping, known;
    private static int told;

    // for the log: what the menu said last, against what the game then did
    private static readonly float[] said = new float[3];
    private static float saidHours, saidAt = float.NegativeInfinity, startedAt;
    private static bool away;

    public static void Install(MelonLogger.Instance logger) => log = logger;

    /// <summary>True while you sleep or pass time: the hours on the menu are running then, so there's nothing to forecast.</summary>
    public static bool Away()
    {
        Rest? rest = GameManager.GetRestComponent();
        PassTime? wait = GameManager.GetPassTime();
        return (rest != null && rest.IsSleeping()) || (wait != null && wait.IsPassingTime());
    }

    /// <summary>The forecast for the hours on the menu. The same one is handed out until something changes.</summary>
    public static Forecast Now(Panel_Rest panel)
    {
        bool sleeping = !panel.m_ShowPassTime && !panel.m_ShowPassTimeOnly;
        int chosen = panel.m_SleepHours;
        float now = Time.unscaledTime;
        if (known && chosen == forHours && sleeping == forSleeping && now < nextLook)
            return shown;
        bool fresh = !known;
        (forHours, forSleeping, known, nextLook) = (chosen, sleeping, true, now + 0.5f);

        PlayerManager you = GameManager.GetPlayerManagerComponent();
        Freezing cold = GameManager.GetFreezingComponent();
        Fatigue tired = GameManager.GetFatigueComponent();
        Hunger hunger = GameManager.GetHungerComponent();
        Thirst thirst = GameManager.GetThirstComponent();
        Rest rest = GameManager.GetRestComponent();
        ExperienceMode? mode = GameManager.GetExperienceModeManagerComponent()?.GetCurrentExperienceMode();

        // outside Story the game gets you up once you're rested, unless an illness needs the sleep
        float hours = chosen;
        if (sleeping && rest.m_ReduceFatiguePerHourRest > 0f && !rest.AllowUnlimitedSleep() && (rest.m_WakeUpAtFullRest || !rest.RestNeededForAffliction()))
            hours = Mathf.Min(hours, tired.m_CurrentFatigue / rest.m_ReduceFatiguePerHourRest);

        // the game's own estimate on this menu counts food the same way
        float burn = you.CalculateModifiedCalorieBurnRate(sleeping ? hunger.m_CalorieBurnPerHourSleeping : hunger.m_CalorieBurnPerHourStanding);
        float drying = (sleeping ? thirst.m_ThirstIncreasePerDayWhenResting : thirst.m_ThirstIncreasePerDay) / 24f * (mode != null ? mode.m_ThirstRateScale : 1f);

        // what the air feels like lying down: no warmth from running any more, but the bed's on top
        Bed? bed = panel.m_Bed;
        float feelsNow = cold.CalculateBodyTemperature();
        float feels = feelsNow - cold.m_TemperatureBonusFromRunning + (bed != null ? bed.GetWarmthBonusCelsius() : 0f);
        float wet = you.GetNumWetClothes() * cold.m_PercentModifierPerWetClothingItem;
        float scale = you.GetFreezingRateScaleBuff() * (mode != null ? mode.m_FreezingRateScale : 1f);
        float warming = Outlook.WarmthPerHour(feels, cold.m_TemperatureFreezingStarts, cold.m_WarmingIncreasePerHourPerDegreeCelsius, cold.m_FreezingIncreasePerHourPerDegreeCelsius, wet, scale);

        TimeOfDay time = GameManager.GetTimeOfDayComponent();
        shown.Sleeping = sleeping;
        shown.Wake = Outlook.Clock(time.GetNormalizedTime(), hours);
        shown.Rows[0] = Outlook.Of("Warmth", "Freezing", cold.m_MaxFreezing, cold.m_MaxFreezing - cold.m_CurrentFreezing, cold.m_MaxFreezing - cold.m_FreezingThreshold, warming, hours, false, true);
        shown.Rows[1] = Outlook.Of("Food", "Starving", hunger.m_MaxReserveCalories, hunger.m_CurrentReserveCalories, hunger.m_StarvingCalorieThreshold, -burn, hours, true, false);
        shown.Rows[2] = Outlook.Of("Water", "Dehydrated", thirst.m_MaxThirst, thirst.m_MaxThirst - thirst.m_CurrentThirst, thirst.m_MaxThirst - thirst.m_DehydratedThreshold, -drying, hours, false, false);

        (said[0], said[1], said[2]) = (shown.Rows[0].After * 100f, shown.Rows[1].After * hunger.m_MaxReserveCalories, shown.Rows[2].After * 100f);
        (saidHours, saidAt) = (hours, now);
        if (fresh && told < 8)
        {
            // the first few times the menu opens: our count of the pace at this moment against the one the game keeps
            float ours = Outlook.WarmthPerHour(feelsNow, cold.m_TemperatureFreezingStarts, cold.m_WarmingIncreasePerHourPerDegreeCelsius, cold.m_FreezingIncreasePerHourPerDegreeCelsius, wet, 1f);
            float games = cold.m_CurrentWarmingPerHour - cold.m_CurrentFreezingPerHour;
            told++;
            log.Msg($"Sleep forecast: feels like {feelsNow:0.0} C now and {feels:0.0} C lying down, freezing starts below {cold.m_TemperatureFreezingStarts:0.0} C, {wet:0}% for wet clothes; warmth changes by {ours:0.0} an hour by our count and {games:0.0} by the game's; food {-burn:0} kcal an hour, water {-drying:0.00} an hour.");
        }
        return shown;
    }

    /// <summary>
    /// Every frame around the menu: notes when you lie down and when you get up, and then writes what the menu said
    /// next to what happened. True while you sleep or pass time.
    /// </summary>
    public static bool Watch()
    {
        bool gone = Away();
        if (gone == away)
            return gone;
        away = gone;
        TimeOfDay? time = GameManager.GetTimeOfDayComponent();
        if (time == null)
            return gone;
        if (gone)
        {
            // only when the menu was up just before, so the numbers belong to this sleep
            startedAt = Time.unscaledTime - saidAt < 6f ? time.GetHoursPlayedNotPaused() : float.NaN;
            known = false;
            return gone;
        }
        if (float.IsNaN(startedAt))
            return gone;
        float took = time.GetHoursPlayedNotPaused() - startedAt;
        startedAt = float.NaN;
        if (took < 0.05f)
            return gone; // the menu was closed without sleeping: what happens next has nothing to do with it
        Freezing cold = GameManager.GetFreezingComponent();
        Hunger hunger = GameManager.GetHungerComponent();
        Thirst thirst = GameManager.GetThirstComponent();
        float warmth = cold.m_MaxFreezing > 0f ? (1f - cold.m_CurrentFreezing / cold.m_MaxFreezing) * 100f : 0f;
        float water = thirst.m_MaxThirst > 0f ? (1f - thirst.m_CurrentThirst / thirst.m_MaxThirst) * 100f : 0f;
        log.Msg($"Sleep forecast: {(forSleeping ? "slept" : "waited")} {took:0.0} h of {saidHours:0.0}; warmth {warmth:0}% (the menu said {said[0]:0}%), food {hunger.m_CurrentReserveCalories:0} kcal ({said[1]:0}), water {water:0}% ({said[2]:0}%).");
        return gone;
    }

    /// <summary>The next look at the menu counts afresh.</summary>
    public static void Forget() => known = false;
}
