using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>When the dot in the middle of the screen shows.</summary>
public enum DotMode
{
    Off,
    Contextual,
    AlwaysOn,
}

/// <summary>
/// A "Center Dot" line in Options, Display, right under HUD Type. It is a copy of that line, so it looks and works the
/// same, and its choice is kept when you confirm the options.
/// </summary>
internal static class CenterDot
{
    private const string Title = "Center Dot";
    private const string Description = "The dot in the middle of the screen: never, near things you can use, or always";

    private static MelonPreferences_Category category = null!;
    private static MelonPreferences_Entry<DotMode> mode = null!;
    private static MelonLogger.Instance log = null!;

    private static ConsoleComboBox? row;
    private static int shownIndex;
    private static bool dotFailed, menuFailed;

    public static void Install(HarmonyLib.Harmony harmony, MelonPreferences_Category preferences, MelonLogger.Instance logger)
    {
        category = preferences;
        log = logger;
        mode = category.CreateEntry("CenterDot", DotMode.Contextual, description: "The dot in the middle of the screen: Off, Contextual or AlwaysOn");

        try
        {
            After(harmony, typeof(HUDManager), nameof(HUDManager.UpdateCrosshair), nameof(AfterDot));
            After(harmony, typeof(Panel_OptionsMenu), nameof(Panel_OptionsMenu.InitializeDisplayMenuItems), nameof(AfterMenuMade));
            After(harmony, typeof(Panel_OptionsMenu), nameof(Panel_OptionsMenu.RefreshDisplaySettings), nameof(AfterMenuRefreshed));
            After(harmony, typeof(Panel_OptionsMenu), nameof(Panel_OptionsMenu.ProcessDisplayMenu), nameof(AfterMenuUsed));
            After(harmony, typeof(Panel_OptionsMenu), nameof(Panel_OptionsMenu.OnConfirmDisplay), nameof(AfterConfirmed));
        }
        catch (Exception ex)
        {
            log.Error($"The center dot option isn't available: {ex}");
        }
    }

    private static void After(HarmonyLib.Harmony harmony, Type type, string method, string postfix)
    {
        harmony.Patch(AccessTools.Method(type, method), postfix: new HarmonyMethod(AccessTools.Method(typeof(CenterDot), postfix)));
    }

    /// <summary>The game has just decided about the dot for this frame; change only what the option asks for.</summary>
    private static void AfterDot()
    {
        if (dotFailed || mode.Value == DotMode.Contextual)
            return;
        try
        {
            if (!InterfaceManager.TryGetPanel(out Panel_HUD hud) || hud == null || hud.m_Sprite_Crosshair == null)
                return;

            UISprite dot = hud.m_Sprite_Crosshair;
            if (mode.Value == DotMode.Off)
            {
                dot.alpha = 0f;
                return;
            }

            if (InterfaceManager.IsOverlayActiveCached())
                return; // no dot on top of the backpack, the map and other windows

            // The game hides the dot in menus, story scenes and struggles, and that stays. Aiming is the one exception.
            if (!dot.gameObject.activeSelf)
            {
                PlayerManager? player = GameManager.GetPlayerManagerComponent();
                PlayerStruggle? struggle = GameManager.GetPlayerStruggleComponent();
                if (player == null || !player.PlayerIsZooming() || HUDManager.DoNotRenderHUD() || hud.ShouldHideReticle()
                    || CustomCameraPosition.m_SuppressCrosshairs || (struggle != null && struggle.InStruggle()))
                    return;
                dot.gameObject.SetActive(true);
            }
            dot.alpha = 1f;
        }
        catch (Exception ex)
        {
            dotFailed = true;
            log.Error($"The center dot is back to the game's own way until the next launch: {ex}");
        }
    }

    private static void AfterMenuMade(Panel_OptionsMenu __instance) => Menu(() => AddRow(__instance));

    private static void AfterMenuRefreshed() => Menu(() =>
    {
        if (row != null)
            Show((int)mode.Value);
    });

    private static void AfterMenuUsed(Panel_OptionsMenu __instance) => Menu(() =>
    {
        if (row == null)
            return;

        if (row.m_CurrentIndex != shownIndex)
        {
            shownIndex = row.m_CurrentIndex;
            __instance.SettingsNeedConfirmation();
        }

        int selected = __instance.m_DisplaySelectedButtonIndex;
        var items = __instance.m_DisplayMenuItems;
        if (selected >= 0 && selected < items.Count && items[selected].Pointer == row.gameObject.Pointer)
            __instance.ShowOptionDescriptionLabel(row.gameObject, Description);
    });

    private static void AfterConfirmed() => Menu(() =>
    {
        if (row == null)
            return;
        DotMode chosen = (DotMode)Math.Clamp(row.m_CurrentIndex, 0, 2);
        if (chosen == mode.Value)
            return;
        mode.Value = chosen;
        category.SaveToFile(false);
        log.Msg($"Center dot: {chosen}.");
    });

    private static void AddRow(Panel_OptionsMenu panel)
    {
        ConsoleComboBox model = panel.m_HudTypePopupList;
        GameObject copy = UnityEngine.Object.Instantiate(model.gameObject, model.transform.parent);
        try
        {
            copy.name = "StoryTweaksCenterDot";
            ConsoleComboBox made = copy.GetComponent<ConsoleComboBox>();

            // The values are the game's own words, in any language. HUD Type lists them as Always On, Off, Contextual.
            var values = new Il2CppSystem.Collections.Generic.List<string>();
            values.Add(model.items[1]); // the order of DotMode
            values.Add(model.items[2]);
            values.Add(model.items[0]);
            made.items = values;
            made.onChange = new Il2CppSystem.Collections.Generic.List<EventDelegate>();
            made.m_LocalizedToolTip = new LocalizedString { m_LocalizationID = "" };

            UILocalize translation = made.m_LableName.GetComponent<UILocalize>();
            if (translation != null)
                UnityEngine.Object.DestroyImmediate(translation); // it would put "HUD Type" back
            made.m_LableName.text = Title;

            var items = panel.m_DisplayMenuItems;
            int place = items.Count;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Pointer == model.gameObject.Pointer)
                    place = i + 1;
            }
            items.Insert(place, copy);
            row = made;
            Show((int)mode.Value);
            log.Msg($"Center Dot is in Options, Display, line {place + 1}.");
        }
        catch
        {
            row = null;
            UnityEngine.Object.DestroyImmediate(copy);
            throw;
        }
    }

    private static void Show(int index)
    {
        shownIndex = Math.Clamp(index, 0, 2);
        row!.value = row.items[shownIndex];
    }

    private static void Menu(Action action)
    {
        if (menuFailed)
            return;
        try
        {
            action();
        }
        catch (Exception ex)
        {
            menuFailed = true;
            log.Error($"The Center Dot line in the options stopped until the next launch: {ex}");
        }
    }
}
