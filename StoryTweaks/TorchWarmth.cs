using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// A lit torch in your hand makes the air around you a little warmer. The game gives torches a small heat source of
/// their own, up to 3 degrees; this adds to it and follows its rules: it builds up over a minute in the game, and does
/// nothing next to a burning fire. Only the temperature of the moment changes. The torch's own numbers stay as they
/// are, because the game writes those to the save.
/// </summary>
internal static class TorchWarmth
{
    private const float Most = 5f;

    private static MelonPreferences_Entry<float> degrees = null!;
    private static MelonLogger.Instance log = null!;
    private static bool failed, reported;

    public static void Install(HarmonyLib.Harmony harmony, MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        log = logger;
        degrees = category.CreateEntry("TorchWarmth", 1.5f, description: "Degrees Celsius a lit torch in your hand adds, 0 to 5");
        try
        {
            harmony.Patch(
                AccessTools.Method(typeof(Weather), nameof(Weather.CalculateCurrentTemperature)),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(TorchWarmth), nameof(AfterTemperature))));
        }
        catch (Exception ex)
        {
            log.Error($"Torches won't warm you more than usual: {ex}");
        }
    }

    /// <summary>The game works the temperature out from scratch every time, so what is added here never piles up.</summary>
    private static void AfterTemperature(Weather __instance)
    {
        if (failed)
            return;
        try
        {
            float extra = Extra(__instance);
            if (extra <= 0f)
                return;

            float before = __instance.m_CurrentTemperature;
            float after = Mathf.Min(before + extra, Mathf.Max(before, __instance.m_MaxAirTemperature));
            __instance.m_CurrentTemperature = after;
            Report(__instance, before, after, extra);
        }
        catch (Exception ex)
        {
            failed = true;
            log.Error($"The torch warmth stopped until the next launch after an unexpected problem: {ex}");
        }
    }

    private static float Extra(Weather weather)
    {
        float most = Mathf.Clamp(degrees.Value, 0f, Most);
        if (!(most > 0f) || weather == null || weather.m_LockedAirTemperature > -1000f)
            return 0f; // the story can fix the temperature, and that stays as it is

        PlayerManager? player = GameManager.GetPlayerManagerComponent();
        GearItem? held = player == null ? null : player.m_ItemInHands;
        TorchItem? torch = held == null ? null : held.m_TorchItem;
        if (torch == null || !torch.IsBurning())
            return 0f;

        HeatSource? heat = torch.m_HeatSource;
        if (heat == null || heat.m_MaskTempIncrease)
            return 0f; // the game ignores a torch's heat beside a burning fire

        float full = heat.m_MaxTempIncrease;
        return full > 0f ? most * Mathf.Clamp01(heat.m_TempIncrease / full) : most;
    }

    /// <summary>Write the numbers down once per launch, when the torch is fully warm.</summary>
    private static void Report(Weather weather, float before, float after, float extra)
    {
        if (reported || extra < Mathf.Clamp(degrees.Value, 0f, Most) * 0.99f)
            return;
        reported = true;
        log.Msg($"Torch warmth: {before:0.0} C with the game's own heat, {after:0.0} C now; {weather.GetCurrentTemperatureWithoutHeatSources():0.0} C without any heat.");
    }
}
