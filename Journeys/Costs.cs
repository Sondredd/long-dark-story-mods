using System;
using Il2Cpp;
using UnityEngine;

namespace Journeys;

/// <summary>
/// What the road takes out of you. The game counts food, water, tiredness and cold itself while you travel; this adds
/// the rest on top, as a share of what the game has just taken. So clothes, load, weather and difficulty count as always,
/// and the forecast on the map uses the same numbers the game does.
/// </summary>
internal sealed class Costs
{
    public const float Usual = 1.75f;

    /// <summary>1 is the same as on foot. Cold grows half as much: it's what kills, and the weather decides it.</summary>
    public static float Times { get; private set; } = Usual;
    private static float Cold => 1f + (Times - 1f) / 2f;

    /// <summary>True while the game is asked what walking costs.</summary>
    public static bool Asking { get; private set; }

    private float food, water, tired, cold; // as the last frame left them
    private bool known;

    // What walking explains. The game also takes things in one go, an energy drink wearing off for one; that is the
    // game's business and isn't made worse here. Each need may only be charged for as much as walking takes in the
    // game time that passed, twice over for slack, and never for more than a few minutes saved up.
    private const float Slack = 2f, Saved = 0.1f;
    private readonly float[] pace = new float[4], room = new float[4]; // warmth, energy, water, food, as in Now
    private float paceAt = -1f;

    // for the log: what the road took so far
    private float tookFood, tookWater, tookTired, tookCold;

    public static void Set(float times) => Times = times >= 1f && times <= 5f ? times : Usual;

    /// <summary>Warmth, energy, water and food, with what an hour on the road takes at the moment.</summary>
    public static Need[] Now()
    {
        PlayerManager you = GameManager.GetPlayerManagerComponent();
        Hunger hunger = GameManager.GetHungerComponent();
        Thirst thirst = GameManager.GetThirstComponent();
        Fatigue fatigue = GameManager.GetFatigueComponent();
        Freezing freezing = GameManager.GetFreezingComponent();
        ExperienceMode? mode = GameManager.GetExperienceModeManagerComponent()?.GetCurrentExperienceMode();
        float burn;
        try
        {
            Asking = true; // the load you carry only counts while you walk
            burn = you.CalculateModifiedCalorieBurnRate(hunger.m_CalorieBurnPerHourWalking);
        }
        finally
        {
            Asking = false;
        }
        float dry = thirst.m_ThirstIncreasePerDay / 24f * (mode != null ? mode.m_ThirstRateScale : 1f);
        float tire = fatigue.m_FatigueIncreasePerHourWalking * you.GetFatigueRateScaleBuff() * (mode != null ? mode.m_FatigueRateScale : 1f);
        float chill = Mathf.Max(0f, freezing.m_CurrentFreezingPerHour) * you.GetFreezingRateScaleBuff() * (mode != null ? mode.m_FreezingRateScale : 1f);
        return new[]
        {
            new Need("Warmth", "Freezing", freezing.m_MaxFreezing, freezing.m_MaxFreezing - freezing.m_CurrentFreezing, freezing.m_MaxFreezing - freezing.m_FreezingThreshold, chill * Cold, false),
            new Need("Energy", "Too tired", fatigue.m_MaxFatigue, fatigue.m_MaxFatigue - fatigue.m_CurrentFatigue, fatigue.m_MaxFatigue - fatigue.m_ExhaustedThreshold, tire * Times, false),
            new Need("Water", "Out of water", thirst.m_MaxThirst, thirst.m_MaxThirst - thirst.m_CurrentThirst, thirst.m_MaxThirst - thirst.m_DehydratedThreshold, dry * Times, false),
            new Need("Food", "Starving", hunger.m_MaxReserveCalories, hunger.m_CurrentReserveCalories, hunger.m_StarvingCalorieThreshold, burn * Times, true),
        };
    }

    /// <summary>Every frame on the way. Without a charge it only keeps up with what the game does.</summary>
    public void Tick(bool charge, float hours = 0f)
    {
        if (charge && Time.unscaledTime >= paceAt)
        {
            paceAt = Time.unscaledTime + 0.5f;
            Need[] now = Now();
            for (int i = 0; i < 4; i++)
                pace[i] = now[i].PerHour / Mathf.Max(1f, i == 0 ? Cold : Times);
        }
        for (int i = 0; i < 4; i++)
            room[i] = Mathf.Min(room[i] + pace[i] * hours * Slack, pace[i] * Saved);
        Hunger hunger = GameManager.GetHungerComponent();
        Thirst thirst = GameManager.GetThirstComponent();
        Fatigue fatigue = GameManager.GetFatigueComponent();
        Freezing freezing = GameManager.GetFreezingComponent();
        if (known && charge)
        {
            // only what went down; warming up, or food that still settles, is left alone
            float moreFood = Walked(3, food - hunger.m_CurrentReserveCalories) * (Times - 1f);
            float moreWater = Walked(2, thirst.m_CurrentThirst - water) * (Times - 1f);
            float moreTired = Walked(1, fatigue.m_CurrentFatigue - tired) * (Times - 1f);
            float moreCold = Walked(0, freezing.m_CurrentFreezing - cold) * (Cold - 1f);
            if (moreFood > 0f)
                hunger.RemoveReserveCalories(moreFood);
            if (moreWater > 0f)
                thirst.m_CurrentThirst = Mathf.Min(thirst.m_MaxThirst, thirst.m_CurrentThirst + moreWater);
            if (moreTired > 0f)
                fatigue.m_CurrentFatigue = Mathf.Min(fatigue.m_MaxFatigue, fatigue.m_CurrentFatigue + moreTired);
            if (moreCold > 0f)
                freezing.m_CurrentFreezing = Mathf.Min(freezing.m_MaxFreezing, freezing.m_CurrentFreezing + moreCold);
            tookFood += food - hunger.m_CurrentReserveCalories;
            tookWater += thirst.m_CurrentThirst - water;
            tookTired += fatigue.m_CurrentFatigue - tired;
            tookCold += freezing.m_CurrentFreezing - cold;
        }
        (food, water, tired, cold, known) = (hunger.m_CurrentReserveCalories, thirst.m_CurrentThirst, fatigue.m_CurrentFatigue, freezing.m_CurrentFreezing, true);
    }

    /// <summary>The part of what a need went down by that walking accounts for.</summary>
    private float Walked(int need, float went)
    {
        float part = Mathf.Clamp(went, 0f, room[need]);
        room[need] -= part;
        return part;
    }

    /// <summary>For the log, next to what the map said before.</summary>
    public string Took(Need[] said, float hours) =>
        $"food {tookFood:0} (the map said {said[3].PerHour * hours:0}), water {tookWater:0.0} ({said[2].PerHour * hours:0.0}), energy {tookTired:0.0} ({said[1].PerHour * hours:0.0}), warmth {tookCold:0.0} ({said[0].PerHour * hours:0.0})";
}
