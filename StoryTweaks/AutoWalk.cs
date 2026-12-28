using System;
using HarmonyLib;
using Il2Cpp;
using Il2CppRewired;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// The game has an auto walk key (Z), but ignores it until Auto Walk is switched on under Options, Accessibility, which
/// is off from the start. This makes the key work either way. It doesn't touch the setting, because the game saves it.
/// </summary>
internal static class AutoWalk
{
    private const KeyCode UsualKey = KeyCode.Z;

    private static MelonLogger.Instance log = null!;
    private static MelonPreferences_Entry<bool> wanted = null!;
    private static bool failed, told;

    public static void Install(HarmonyLib.Harmony harmony, MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        log = logger;
        wanted = category.CreateEntry("AutoWalkKey", true, "Auto walk key always works",
            "The game's auto walk key (Z) works without switching Auto Walk on under Options, Accessibility [live]");
        try
        {
            harmony.Patch(
                AccessTools.Method(typeof(vp_FPSPlayer), nameof(vp_FPSPlayer.SetAutoWalkingEnabled)),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(AutoWalk), nameof(AfterAsked))));
        }
        catch (Exception ex)
        {
            log.Error($"The auto walk key only works with the game's own setting switched on: {ex}");
        }
    }

    /// <summary>The game asks for this when the key is pressed, and turns it down while its setting is off.</summary>
    private static void AfterAsked(vp_FPSPlayer __instance, bool enabled)
    {
        if (failed || !enabled || !wanted.Value)
            return;
        try
        {
            if (!__instance.m_AutoWalking)
                __instance.m_AutoWalking = true;
            if (!told)
                log.Msg("Auto walk started.");
            told = true;
        }
        catch (Exception ex)
        {
            failed = true;
            log.Error($"The auto walk part stopped until the next launch: {ex}");
        }
    }

    /// <summary>
    /// Give auto walk its usual key back if it has none. The game only hands that key out when Z, Q and E are all free,
    /// so older key settings can leave auto walk without one. Returns true once this is settled.
    /// </summary>
    public static bool CheckKey()
    {
        InputSystemRewired? input = Il2Cpp.InputManager.m_InputSystem;
        if (input == null || input.m_Player == null)
            return false;
        Il2CppRewired.InputAction? action = ReInput.mapping?.GetAction("AutoWalk");
        KeyboardMap? keys = input.GetKeyboardMap();
        if (action == null || keys == null)
            return false;

        ActionElementMap? key = keys.GetFirstButtonMapWithAction(action.id) ?? input.GetMouseMap()?.GetFirstButtonMapWithAction(action.id);
        if (key != null)
            log.Msg($"Auto walk key: {(key.keyCode == KeyCode.None ? "a mouse button" : key.keyCode)}.");
        else if (!wanted.Value)
            log.Msg("Auto walk has no key. The mod leaves that alone while its auto walk key setting is off.");
        else if (input.CheckForExistingKeyboardMapping(UsualKey))
            log.Warning($"Auto walk has no key, and {UsualKey} is used for something else.");
        else if (keys.CreateElementMap(action.id, Pole.Positive, UsualKey, ModifierKeyFlags.None))
            log.Msg($"Auto walk had no key, so it got {UsualKey} back.");
        else
            log.Warning("Auto walk has no key, and the game didn't take one.");
        return true;
    }
}
