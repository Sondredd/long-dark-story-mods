using System;
using HarmonyLib;
using Il2Cpp;
using Il2CppRewired;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// The game's key binding page refuses a fixed list of keys, and Caps Lock is one of them. This handles that single key
/// the way the game handles every key it accepts; all others still go through the game's own code.
/// While the game uses the key, Windows doesn't get it (see KeyboardHook), so capitals stay off. The game may miss the
/// key too then, and gets its presses from here.
/// </summary>
internal static class CapsLock
{
    private const KeyCode Key = KeyCode.CapsLock;

    private static MelonLogger.Instance log = null!;
    private static readonly KeyPresses presses = new();
    private static readonly bool[] uses = new bool[256]; // the game's actions on Caps Lock, by their number
    private static MelonPreferences_Entry<bool> wanted = null!;
    private static bool failed, pressesFailed, toldHow, toldError;
    private static int frame = -1;
    private static long choosingUntil;

    public static void Install(HarmonyLib.Harmony harmony, MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        log = logger;
        wanted = category.CreateEntry("CapsLockKey", true, "Caps Lock as a game key",
            "Caps Lock can be chosen as a key in the game's controls, and doesn't switch capitals on in Windows while the game uses it [live]");
        try
        {
            harmony.Patch(
                AccessTools.Method(typeof(InputSystemRewired), nameof(InputSystemRewired.MaybeCreateElementAssignmentFromKeyboardPolling)),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(CapsLock), nameof(BeforeKeyChosen))));
        }
        catch (Exception ex)
        {
            log.Error($"Caps Lock can't be chosen as a key: {ex}");
        }

        try
        {
            Listen(harmony, nameof(InputSystemRewired.GetButtonPressed), nameof(AfterPressed));
            Listen(harmony, nameof(InputSystemRewired.GetButton), nameof(AfterHeld));
            Listen(harmony, nameof(InputSystemRewired.GetButtonUnpressed), nameof(AfterReleased));
        }
        catch (Exception ex)
        {
            pressesFailed = true; // then Windows keeps getting the key, so it still works in the game
            log.Error($"Caps Lock will still switch capitals on in Windows: {ex}");
        }
    }

    private static void Listen(HarmonyLib.Harmony harmony, string method, string after) => harmony.Patch(
        AccessTools.Method(typeof(InputSystemRewired), method, new[] { typeof(Il2Cpp.InputManager.InputAction) }),
        postfix: new HarmonyMethod(AccessTools.Method(typeof(CapsLock), after)));

    /// <summary>Look up what Caps Lock does in the game, and keep it from Windows only if it does something.</summary>
    public static void Update()
    {
        if (pressesFailed)
            return;
        if (!wanted.Value)
        {
            // switched off: Windows gets the key as always, and nothing of this mod listens to the keyboard
            if (KeyboardHook.Wanted || KeyboardHook.Running)
                KeyboardHook.Stop();
            return;
        }
        try
        {
            bool used = FindUses();
            KeyboardHook.Wanted = used || Environment.TickCount64 < choosingUntil;
        }
        catch (Exception ex)
        {
            StopPresses(ex);
        }
        if (KeyboardHook.Error != 0 && !toldError)
        {
            toldError = true;
            log.Warning($"Windows didn't allow catching Caps Lock (error {KeyboardHook.Error}), so it still switches capitals on.");
        }
    }

    private static bool FindUses()
    {
        if (GameManager.m_Instance == null || !ReInput.isReady)
            return false;
        InputSystemRewired? input = Il2Cpp.InputManager.m_InputSystem;
        KeyboardMap? keys = input == null || input.m_Player == null ? null : input.GetKeyboardMap();
        if (keys == null)
            return KeyboardHook.Wanted; // not ready for a moment, for example while loading

        bool any = false;
        Span<bool> now = stackalloc bool[uses.Length];
        foreach (ActionElementMap map in keys.GetButtonMaps())
        {
            if (map == null || map.keyCode != Key)
                continue;
            Il2CppRewired.InputAction? action = ReInput.mapping.GetAction(map.actionId);
            if (action == null || action.type != InputActionType.Button || !Enum.TryParse(action.name, out Il2Cpp.InputManager.InputAction number))
                return false; // something this can't pass on, so the key stays as it is
            now[(int)number] = any = true;
        }
        now.CopyTo(uses);
        return any;
    }

    private static void AfterPressed(Il2Cpp.InputManager.InputAction action, ref bool __result)
    {
        if (!__result && Uses(action) && presses.Pressed && !Il2Cpp.InputManager.m_IgnoreButtonInput)
            __result = true;
    }

    private static void AfterHeld(Il2Cpp.InputManager.InputAction action, ref bool __result)
    {
        if (!__result && Uses(action) && presses.Held && !Il2Cpp.InputManager.m_IgnoreButtonInput)
            __result = true;
    }

    private static void AfterReleased(Il2Cpp.InputManager.InputAction action, ref bool __result)
    {
        if (!__result && Uses(action) && presses.Released)
            __result = true;
    }

    /// <summary>Whether Caps Lock does this action. The first question in a frame also brings the presses up to date.</summary>
    private static bool Uses(Il2Cpp.InputManager.InputAction action)
    {
        if (pressesFailed || !KeyboardHook.Wanted || !wanted.Value)
            return false;
        try
        {
            int now = Time.frameCount;
            if (now != frame)
            {
                frame = now;
                bool? before = presses.GameSeesIt;
                Keyboard? keyboard = before == null ? ReInput.controllers?.Keyboard : null;
                bool gameSees = keyboard != null && (keyboard.GetKey(Key) || keyboard.GetKeyDown(Key));
                presses.NextFrame(KeyboardHook.Downs, KeyboardHook.DownAt, KeyboardHook.IsDown, gameSees, Environment.TickCount64);
                if (!toldHow && presses.GameSeesIt is bool sees)
                {
                    toldHow = true;
                    log.Msg($"Caps Lock is kept from Windows; the game {(sees ? "still sees it by itself" : "gets it from this mod")}.");
                }
            }
            int number = (int)action;
            return number >= 0 && number < uses.Length && uses[number];
        }
        catch (Exception ex)
        {
            StopPresses(ex);
            return false;
        }
    }

    private static void StopPresses(Exception ex)
    {
        pressesFailed = true;
        KeyboardHook.Wanted = false; // Windows gets the key again, and so does the game
        log.Error($"Keeping Caps Lock from Windows stopped until the next launch: {ex}");
    }

    /// <summary>Runs while the page waits for a key. Returning false means the key was Caps Lock and is bound now.</summary>
    private static bool BeforeKeyChosen(InputSystemRewired __instance, string actionName, ref bool __result)
    {
        if (failed || !wanted.Value)
            return true;
        try
        {
            if (!pressesFailed)
            {
                choosingUntil = Environment.TickCount64 + 1000;
                KeyboardHook.Wanted = true;
            }
            Keyboard? keyboard = ReInput.controllers?.Keyboard;
            if (keyboard == null || !(keyboard.GetKey(Key) || KeyboardHook.IsDown))
                return true;

            Il2CppRewired.InputAction? action = ReInput.mapping?.GetAction(actionName);
            KeyboardMap? keys = __instance.GetKeyboardMap();
            if (action == null || keys == null)
                return true;

            if (!Bind(__instance, keys, action))
                return true;
            Update();
            presses.Forget(KeyboardHook.Downs);
            GameAudioManager.PlayGUIButtonClick();
            __result = true;
            return false;
        }
        catch (Exception ex)
        {
            failed = true;
            log.Error($"Choosing Caps Lock stopped until the next launch: {ex}");
            return true;
        }
    }

    private static bool Bind(InputSystemRewired input, KeyboardMap keys, Il2CppRewired.InputAction action)
    {
        ActionElementMap? old = input.GetExistingBinding(action);
        if (action.userAssignable)
        {
            keys.DeleteButtonMapsWithAction(action.id);
            input.GetMouseMap()?.DeleteButtonMapsWithAction(action.id);
        }

        // whatever used Caps Lock before gets this action's old key, as in the game
        foreach (ActionElementMap taken in keys.GetButtonMaps())
        {
            if (taken == null || taken.keyCode != Key)
                continue;
            Il2CppRewired.InputAction? other = ReInput.mapping.GetAction(taken.actionId);
            if (other == null || !other.userAssignable)
                continue;
            keys.DeleteElementMap(taken.id);
            if (old != null)
                input.CreateReassignment(old, other);
        }

        if (keys.CreateElementMap(action.id, Pole.Positive, Key, ModifierKeyFlags.None))
        {
            log.Msg($"Caps Lock is now the key for {action.name}.");
            return true;
        }

        if (old != null)
            input.CreateReassignment(old, action); // put the old key back
        log.Warning($"The game didn't take Caps Lock for {action.name}.");
        return false;
    }
}
