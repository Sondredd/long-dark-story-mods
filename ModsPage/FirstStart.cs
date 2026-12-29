using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace ModsPage;

/// <summary>
/// Opens the window with all hotkeys once, the first time the main menu is ready with mods that have keys. After it was
/// closed it only opens from the Mods page. While it's open, the game's menus behind it take no input.
/// If anything of it fails, it is off until the next launch and the main menu is as the game made it.
/// </summary>
internal static class FirstStart
{
    private const float LookEvery = 0.25f, ReadyFor = 0.6f;

    private static MelonLogger.Instance log = null!;
    private static MelonPreferences_Entry<bool>? seen;
    private static bool off, opened, blocked;
    private static float nextLook, ready;

    public static void Install(HarmonyLib.Harmony harmony, MelonLogger.Instance logger)
    {
        log = logger;
        try
        {
            seen = MelonPreferences.CreateCategory("ModsPage", "Mods Page").CreateEntry("KeysShown", false, "Hotkeys shown",
                "The window with all hotkeys was shown; false shows it once more at the next game start", is_hidden: true);
            harmony.Patch(AccessTools.Method(typeof(BasicMenu), nameof(BasicMenu.AcceptInput)),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(FirstStart), nameof(AfterAsked))));
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>The game's menus ask this before they react to a key or a click.</summary>
    private static void AfterAsked(ref bool __result)
    {
        if (blocked)
            __result = false;
    }

    /// <summary>One frame.</summary>
    public static void Tick()
    {
        if (off)
            return;
        try
        {
            KeyWindow.Tick();
            if (KeyWindow.Shown)
            {
                blocked = true;
                return;
            }
            // the press that closed the window isn't meant for the menu behind it
            if (blocked && !Input.anyKey)
                blocked = false;
            if (opened)
            {
                opened = false;
                seen!.Value = true;
                seen.Category.SaveToFile(false);
            }
            if (seen!.Value || Time.unscaledTime < nextLook)
                return;
            nextLook = Time.unscaledTime + LookEvery;
            Look();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private static void Look()
    {
        if (!InterfaceManager.TryGetPanel(out Panel_MainMenu panel) || !IsReady(panel))
        {
            ready = 0f;
            return;
        }
        ready += LookEvery;
        if (ready < ReadyFor)
            return;
        ready = 0f;
        if (Settings.Keys().Count == 0)
        {
            nextLook = float.MaxValue; // no mod with keys yet: it waits for a start that has one
            return;
        }
        BasicMenu menu = panel.m_BasicMenu;
        UILabel model = menu.m_DescriptionLabel != null ? menu.m_DescriptionLabel : menu.m_TitleLabel;
        opened = blocked = KeyWindow.Open(panel.gameObject, model, log);
        if (!opened)
            nextLook = float.MaxValue;
        else
            log.Msg("First start with these mods: the window with all hotkeys is open.");
    }

    /// <summary>The main menu itself is on the screen and would take a click: nothing over it, no page of it open.</summary>
    private static bool IsReady(Panel_MainMenu panel) =>
        panel != null && panel.IsEnabled() && panel.gameObject.activeInHierarchy && panel.HasFadedIn() && !panel.IsSubMenuEnabled()
        && panel.m_BasicMenu != null && panel.m_BasicMenu.IsEnabled() && panel.m_BasicMenu.AcceptInput();

    private static void Fail(Exception ex)
    {
        off = true;
        blocked = opened = false;
        log.Error($"The window with all hotkeys is off until the next launch: {ex}");
        try
        {
            KeyWindow.Close();
        }
        catch (Exception more)
        {
            log.Error($"Closing the window with all hotkeys: {more.Message}");
        }
    }
}
