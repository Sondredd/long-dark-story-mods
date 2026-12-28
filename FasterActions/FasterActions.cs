using System;
using System.Reflection;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: AssemblyTitle("Faster Actions")]
[assembly: AssemblyVersion("1.1.1")]
[assembly: AssemblyFileVersion("1.1.1")]
[assembly: MelonInfo(typeof(FasterActions.FasterActionsMod), "Faster Actions", "1.1.1", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace FasterActions;

/// <summary>
/// Runs the game faster while you wait for an action: lighting a fire, harvesting, crafting, repairing, eating,
/// and while you fall asleep and sleep.
/// Everything speeds up together, so an action costs the same time, food and warmth in the game as before.
/// Ctrl with one of two keys (Page Up and Page Down unless changed) changes the speed.
/// </summary>
public sealed class FasterActionsMod : MelonMod
{
    private static readonly float[] Steps = { 1f, 1.5f, 2f, 3f, 4f, 5f };

    private MelonPreferences_Entry<float> speed = null!;
    private MelonPreferences_Entry<bool> sleepToo = null!;
    private MelonPreferences_Entry<bool> enabled = null!;
    private MelonPreferences_Entry<KeyCode> fasterKey = null!, slowerKey = null!;
    private float laidDownAt = -1f;
    private int sleepsTold;
    private float applied; // the speed this mod set, 0 when it set none
    private bool failed, told;

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("FasterActions", "Faster Actions");
        enabled = category.CreateEntry("Enabled", true, "Faster actions",
            "Long actions such as harvesting, crafting and lighting a fire run faster. They cost the same time, food and warmth in the game [live]");
        speed = category.CreateEntry("Speed", 3f, "Speed", "How many times faster actions run, 1 to 5 [live]");
        fasterKey = category.CreateEntry("FasterKey", KeyCode.PageUp, "Faster key",
            "Hold Ctrl and press this key to raise the speed. None switches the key off [live]");
        slowerKey = category.CreateEntry("SlowerKey", KeyCode.PageDown, "Slower key",
            "Hold Ctrl and press this key to lower the speed. None switches the key off [live]");
        sleepToo = category.CreateEntry("FasterSleep", true, "Faster sleep",
            "Falling asleep and sleeping run faster too. You sleep the same hours and wake up the same [live]");
    }

    public override void OnUpdate()
    {
        if (failed)
            return;
        try
        {
            bool playing = IsPlaying();
            if (playing && !enabled.Value)
                playing = false; // switched off: no keys, no log lines, and the game's own pace
            if (playing)
            {
                ReadKeys();
                TimeSleep();
            }
            float wanted = playing && IsWaiting() ? Math.Clamp(speed.Value, 1f, 5f) : 1f;
            Apply(wanted);
        }
        catch (Exception ex)
        {
            failed = true;
            LoggerInstance.Error($"Stopped until the next launch after an unexpected problem: {ex}");
            try { Apply(1f); } catch { /* the game sets its own speed when it loads */ }
        }
    }

    /// <summary>
    /// The game copies this value to the engine every frame and handles pausing itself. Only change it from normal
    /// speed, and only take back what this mod set, so slow motion in a struggle stays the game's own.
    /// </summary>
    private void Apply(float wanted)
    {
        float now = GameManager.m_GlobalTimeScale;
        bool ours = applied > 0f && Math.Abs(now - applied) < 0.001f;
        if (wanted > 1.001f)
        {
            if ((ours || Math.Abs(now - 1f) < 0.001f) && Math.Abs(now - wanted) >= 0.001f)
            {
                GameManager.m_GlobalTimeScale = wanted;
                applied = wanted;
                if (!told)
                    LoggerInstance.Msg($"First action running {wanted:0.#} times faster.");
                told = true;
            }
        }
        else if (ours)
        {
            GameManager.m_GlobalTimeScale = 1f; // stays watched: a struggle can put the faster value back when it ends
        }
    }

    private static bool IsPlaying()
    {
        if (GameManager.m_Instance == null || GameManager.IsMainMenuActive() || GameManager.IsEmptySceneActive())
            return false;
        string scene = GameManager.m_ActiveScene ?? "";
        if (scene == "" || scene.StartsWith("Boot", StringComparison.OrdinalIgnoreCase))
            return false;
        return GameManager.GetPlayerTransform() != null;
    }

    private bool IsWaiting()
    {
        PlayerStruggle? struggle = GameManager.GetPlayerStruggleComponent();
        if (struggle != null && struggle.InStruggle())
        {
            // it remembers the speed from before the attack and returns to it afterwards
            if (struggle.m_PreviousTimeScaleFactor > 1f)
                struggle.m_PreviousTimeScaleFactor = 1f;
            return false;
        }

        // "pass time" runs on a real clock: faster would mean losing more hours than you asked for
        PassTime? pass = GameManager.GetPassTime();
        if (pass != null && pass.IsPassingTime())
            return false;

        // sleep is counted on the game's own clock, which runs faster along with everything else: the same hours pass
        // and the same rest comes of it, only the wait before your eyes close and the night itself are shorter
        Rest? rest = GameManager.GetRestComponent();
        if (rest != null && rest.IsSleeping())
            return sleepToo.Value;

        if (InterfaceManager.TryGetPanel(out Panel_GenericProgressBar bar) && bar != null && bar.IsEnabled() && !bar.IsPaused())
            return true;

        // harvesting, crafting, repairs and the like make the day go by quicker while they run. None of them runs behind
        // the open map, but a trip of the Journeys mod does, and it sets its own pace
        TimeOfDay? time = GameManager.GetTimeOfDayComponent();
        if (time != null && Math.Abs(time.m_DayLengthScale - 1f) > 0.0001f && time.m_DayLengthScale > 0f && !MapOpen())
            return true;

        PlayerManager? player = GameManager.GetPlayerManagerComponent();
        return player != null && player.IsClickHoldActive();
    }

    /// <summary>For the log: how long a sleep took of your own time, the first few times.</summary>
    private void TimeSleep()
    {
        Rest? rest = GameManager.GetRestComponent();
        bool asleep = rest != null && rest.IsSleeping();
        if (asleep && laidDownAt < 0f)
        {
            laidDownAt = Time.realtimeSinceStartup;
        }
        else if (!asleep && laidDownAt >= 0f)
        {
            if (sleepsTold++ < 10)
                LoggerInstance.Msg($"Sleep took {Time.realtimeSinceStartup - laidDownAt:0.0} s of your time, {(sleepToo.Value ? $"at up to {Math.Clamp(speed.Value, 1f, 5f):0.#} times the game's pace" : "at the game's own pace")}.");
            laidDownAt = -1f;
        }
    }

    private static bool MapOpen() => InterfaceManager.TryGetPanel(out Panel_Map map) && map != null && map.IsEnabled();

    private void ReadKeys()
    {
        KeyCode faster = fasterKey.Value, slower = slowerKey.Value;
        bool up = faster != KeyCode.None && Input.GetKeyDown(faster), down = slower != KeyCode.None && Input.GetKeyDown(slower);
        if (up == down || !(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
            return;

        int at = 0;
        for (int i = 0; i < Steps.Length; i++)
        {
            if (Steps[i] <= speed.Value + 0.01f)
                at = i;
        }
        speed.Value = Steps[Math.Clamp(at + (up ? 1 : -1), 0, Steps.Length - 1)];
        MelonPreferences.Save();
        HUDMessage.AddMessage(speed.Value > 1f ? $"Actions run {speed.Value:0.#}x faster" : "Actions run at normal speed", false, true);
    }
}
