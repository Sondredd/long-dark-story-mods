using System;
using Il2Cpp;
using MelonLoader;

namespace StoryTweaks;

/// <summary>
/// On the status page, next to each need: how fast it changes at the moment and how long it lasts at that pace. The
/// numbers are the game's own rates, the ones it uses to move the bars; nothing about the needs is changed. What you
/// see is made by <see cref="StatusUi"/>.
/// </summary>
internal static class StatusNumbers
{
    private static readonly string[] Names = { "warmth", "energy", "food", "water" };

    private static MelonPreferences_Entry<bool> wanted = null!;
    private static MelonLogger.Instance log = null!;
    private static readonly string[] lines = { "", "", "", "" };
    private static readonly bool[] warn = new bool[4];
    // for the log: what the page said when it opened, against what the game then did
    private static readonly Rate[] first = new Rate[4];
    private static float openedAt;
    private static bool open;
    private static int compared;

    public static void Install(MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        log = logger;
        wanted = category.CreateEntry("StatusNumbers", true, "Numbers on the status page",
            "The status page shows how fast each need changes, and how long it lasts at that pace [live]");
    }

    /// <summary>Four times a second while you play.</summary>
    public static void Tick()
    {
        Panel_FirstAid? page = wanted.Value && InterfaceManager.TryGetPanel(out Panel_FirstAid found) && found != null && found.IsEnabled() ? found : null;
        if (page == null)
        {
            Close();
            return;
        }
        Rate[] now = Read();
        for (int i = 0; i < 4; i++)
            lines[i] = now[i].Line(out warn[i]);
        if (!open)
        {
            open = true;
            now.CopyTo(first, 0);
            openedAt = Clock();
        }
        StatusUi.Show(page, lines, warn);
    }

    /// <summary>Take everything off the page again.</summary>
    public static void Close()
    {
        if (!open)
            return;
        open = false;
        StatusUi.Hide();
        if (compared >= 12)
            return;
        // long enough on the page to tell: about a quarter of a minute of your time
        float hours = Clock() - openedAt;
        if (!(hours > 0.05f) || GameManager.m_Instance == null)
            return;
        compared++;
        Rate[] now = Read();
        string said = "";
        for (int i = 0; i < 4; i++)
        {
            string unit = first[i].Calories ? " kcal" : "";
            said += $"{(i > 0 ? ", " : "")}{Names[i]} {first[i].PerHour:0.0}{unit} an hour said and {(now[i].Have - first[i].Have) / hours:0.0} seen";
        }
        log.Msg($"Status page: open for {hours * 60f:0} minutes of the game; {said}.");
    }

    /// <summary>Hours of the game's clock that have passed, for measuring.</summary>
    private static float Clock()
    {
        TimeOfDay? time = GameManager.m_Instance == null ? null : GameManager.GetTimeOfDayComponent();
        return time == null ? 0f : time.GetHoursPlayedNotPaused();
    }

    /// <summary>Warmth, energy, food, water: the order the game shows them in.</summary>
    private static Rate[] Read()
    {
        PlayerManager you = GameManager.GetPlayerManagerComponent();
        Freezing cold = GameManager.GetFreezingComponent();
        Fatigue tired = GameManager.GetFatigueComponent();
        Hunger hunger = GameManager.GetHungerComponent();
        Thirst thirst = GameManager.GetThirstComponent();
        ExperienceMode? mode = GameManager.GetExperienceModeManagerComponent()?.GetCurrentExperienceMode();
        (float coldScale, float tiredScale, float thirstScale) = mode == null ? (1f, 1f, 1f) : (mode.m_FreezingRateScale, mode.m_FatigueRateScale, mode.m_ThirstRateScale);

        // the game keeps the pace of freezing and of warming up apart; only one of them is above zero
        float warming = cold.m_CurrentWarmingPerHour - cold.m_CurrentFreezingPerHour * you.GetFreezingRateScaleBuff() * coldScale;
        float tiring = tired.m_CurrentFatigueBurnPerHour * you.GetFatigueRateScaleBuff() * tiredScale;
        float drying = thirst.m_ThirstIncreasePerDay / 24f * thirstScale;
        return new[]
        {
            new Rate(cold.m_MaxFreezing, cold.m_MaxFreezing - cold.m_CurrentFreezing, cold.m_MaxFreezing - cold.m_FreezingThreshold, warming, false),
            new Rate(tired.m_MaxFatigue, tired.m_MaxFatigue - tired.m_CurrentFatigue, tired.m_MaxFatigue - tired.m_ExhaustedThreshold, -tiring, false),
            new Rate(hunger.m_MaxReserveCalories, hunger.m_CurrentReserveCalories, hunger.m_StarvingCalorieThreshold, -hunger.GetCurrentCalorieBurnPerHour(), true),
            new Rate(thirst.m_MaxThirst, thirst.m_MaxThirst - thirst.m_CurrentThirst, thirst.m_MaxThirst - thirst.m_DehydratedThreshold, -drying, false),
        };
    }
}
