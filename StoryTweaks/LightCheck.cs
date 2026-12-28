using System.Collections.Generic;
using System.Text;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// Only watches and writes to the log, changes nothing. While you hold a burning match, torch, flare or lamp, it notes
/// which lights hang on it and on you, and whether they shine. A lit match was seen that lit nothing; the next time
/// the log says what was switched off.
/// </summary>
internal static class LightCheck
{
    private static readonly HashSet<System.IntPtr> seen = new();
    private static readonly StringBuilder words = new();
    private static string last = "";
    private static int told;
    private static MelonPreferences_Entry<bool> wanted = null!;

    /// <summary>A helper for finding one bug, so it has no line on the Mods page.</summary>
    public static void Install(MelonPreferences_Category category)
    {
        wanted = category.CreateEntry("LightCheck", false, "Light check",
            "Writes to the log which lights shine while you hold a burning light. Changes nothing in the game [live]", is_hidden: true);
    }

    /// <summary>Four times a second while you play.</summary>
    public static void Tick(MelonLogger.Instance log)
    {
        if (told >= 60 || !wanted.Value)
            return;
        GearItem? held = GameManager.GetPlayerManagerComponent()?.m_ItemInHands;
        // a flashlight counts as lit without charge, and then has no beam: that's the game's way, not the bug
        if (held == null || held.m_FlashlightItem != null || !held.IsLitLightsource())
        {
            last = "";
            return;
        }
        seen.Clear();
        words.Clear();
        int shining = 0;
        string key = $"{held.name} {held.gameObject.activeInHierarchy}";
        Transform? you = GameManager.GetPlayerTransform();
        foreach (Light light in held.GetComponentsInChildren<Light>(true))
            Note(light, ref shining, ref key);
        if (you != null)
        {
            foreach (Light light in you.root.GetComponentsInChildren<Light>(true))
                Note(light, ref shining, ref key);
        }
        if (key == last)
            return;
        last = key;
        told++;
        log.Msg($"Light in hand: {held.name}, {(held.gameObject.activeInHierarchy ? "shown" : "NOT shown")}, {shining} of {seen.Count} light(s) shining, time runs at {Time.timeScale:0.##}.{words}");
    }

    private static void Note(Light light, ref int shining, ref string key)
    {
        if (light == null || !seen.Add(light.Pointer))
            return;
        bool on = light.enabled && light.gameObject.activeInHierarchy;
        bool bright = on && light.intensity > 0.05f && light.range > 0.2f;
        if (bright)
            shining++;
        key += $"|{light.name}{(on ? 1 : 0)}{(bright ? 1 : 0)}";
        if (seen.Count <= 8)
            words.Append($" {light.name}: {(on ? "on" : light.enabled ? "its object is off" : "switched off")}, strength {light.intensity:0.00}, reach {light.range:0.0} m.");
    }
}
