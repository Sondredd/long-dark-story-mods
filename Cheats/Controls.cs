using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Cheats;

/// <summary>
/// Holds the game's controls while the menu is open, the way the game's own question windows do it: whoever is on top
/// of its list gets the keys, and the rest wait. The mouse pointer shows as it does over any other window.
/// </summary>
internal static class Controls
{
    private static MonoBehaviour? holder;
    private static int waiting;

    /// <summary>The menu has the controls.</summary>
    public static bool Held { get; private set; }

    public static void Install(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
    {
        foreach (string name in new[] { nameof(InterfaceManager.DetermineIfOverlayIsActiveInternal), nameof(InterfaceManager.ShouldEnableMousePointer) })
        {
            try
            {
                harmony.Patch(AccessTools.Method(typeof(InterfaceManager), name), postfix: new HarmonyMethod(AccessTools.Method(typeof(Controls), nameof(Also))));
            }
            catch (Exception ex)
            {
                log.Error($"{name}: {ex}");
            }
        }
    }

    private static void Also(ref bool __result)
    {
        if (Held)
            __result = true;
    }

    public static void Hold()
    {
        if (holder == null)
        {
            GameObject on = new("CheatsControls") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(on);
            holder = on.AddComponent<UIWidgetContainer>(); // does nothing by itself
        }
        waiting = 0;
        if (Held)
            return;
        Held = true;
        Il2Cpp.InputManager.PushContext(holder);
    }

    /// <summary>Two frames later, so the key that closed the menu doesn't open the game's own.</summary>
    public static void Release()
    {
        if (Held && waiting == 0)
            waiting = 3;
    }

    public static void Tick()
    {
        if (waiting == 0 || --waiting > 0)
            return;
        Held = false;
        if (holder != null)
            Il2Cpp.InputManager.PopContext(holder);
    }
}
