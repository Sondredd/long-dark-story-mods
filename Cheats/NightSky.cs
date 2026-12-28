using Il2Cpp;
using MelonLoader;

namespace Cheats;

/// <summary>
/// Starts an aurora with the game's own calls. At night it switches the weather to the aurora, as the game's own test
/// command does, but without moving the clock. By day it asks for one at the coming night, as the story does. The game
/// keeps its weather in its own save; nothing here writes a file.
/// </summary>
internal static class NightSky
{
    /// <summary>What to tell the player.</summary>
    public static string Aurora(MelonLogger.Instance log)
    {
        AuroraManager? lights = GameManager.GetAuroraManager();
        UniStormWeatherSystem? sky = GameManager.GetUniStorm();
        WeatherTransition? weather = GameManager.GetWeatherTransitionComponent();
        if (lights == null || sky == null || weather == null)
            return "Can't start an aurora right now";
        if (lights.AuroraIsActive())
        {
            log.Msg("Aurora: there is one already.");
            return "The aurora is already there";
        }
        if (AuroraManager.m_ForceDisable)
        {
            log.Msg("Aurora: the game had auroras switched off, so that is undone.");
            AuroraManager.m_ForceDisable = false;
        }
        if (sky.IsNightOrNightBlend())
        {
            weather.ActivateWeatherSetImmediate(WeatherStage.ClearAurora);
            log.Msg("Aurora: it's night, so the weather is switched to the aurora now.");
            return "The aurora starts now";
        }
        lights.ForceAuroraNextOpportunity(true, true, 0f);
        log.Msg("Aurora: it's day, so the game is asked for one at the coming night.");
        return "The aurora comes tonight";
    }
}
