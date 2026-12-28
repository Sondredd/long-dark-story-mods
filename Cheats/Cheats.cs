using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using Il2CppRewired;
using MelonLoader;
using UnityEngine;

[assembly: AssemblyTitle("Cheats")]
[assembly: AssemblyVersion("1.7.2")]
[assembly: AssemblyFileVersion("1.7.2")]
[assembly: MelonInfo(typeof(Cheats.CheatsMod), "Cheats", "1.7.2", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace Cheats;

/// <summary>
/// Cheats for Story behind a small menu (F3): no weight limit, endless stamina, fast walking and fast travel from
/// the map, and a window that puts any ordinary item in the backpack. Everything is off when the game starts and when you leave to the main menu, and switching a cheat off puts
/// the game's own numbers back. Nothing here writes to a save, and none of the changed numbers are part of one.
/// The bigger locker is the one switch that's remembered.
/// </summary>
public sealed class CheatsMod : MelonMod
{
    private static readonly float[] Speeds = { 2f, 3f, 4f, 6f };

    /// <summary>Keys to fall back on. Not F7, the Reports mod's, F8 to F10, the game's screenshots, nor F12, Steam's.</summary>
    private static readonly KeyCode[] Spare = { KeyCode.F3, KeyCode.F2, KeyCode.F6, KeyCode.F11 };


    private MelonPreferences_Entry<float> speed = null!;
    private MelonPreferences_Entry<string> keyName = null!;
    private KeyCode key;
    private bool menuFailed, keyChecked, playing, itemsReady, itemsAsked;
    private float menuSince = -1f;
    private int menuFrames;
    private readonly HashSet<string> failed = new();
    private Func<IReadOnlyList<Switch>> rows = null!; // made again each time the menu opens, so its notes are up to date

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("Cheats", "Cheats");
        speed = category.CreateEntry("Speed", 4f, "Fast walking speed", "How many times faster you walk with Fast walking on, 1 to 6");
        keyName = category.CreateEntry("MenuKey", "F3", "Menu key", "Opens the cheats menu");
        // read each time they're needed, so the Mods page in the game's options changes them at once
        MelonPreferences_Entry<bool> softFalls = category.CreateEntry("NoFallDamage", true, "No fall damage when fast", "Falls don't hurt while Fast walking is on. Falls the story wants still do [live]");
        MelonPreferences_Entry<bool> toRegions = category.CreateEntry("TravelToRegions", true, "Fast travel to other regions", "A click on a marker in another region's map takes you there through the game's own region changes [live]");
        MelonPreferences_Entry<bool> anywhere = category.CreateEntry("TravelWithoutAWay", true, "Fast travel without a way on foot", "When fast travel finds no way you could walk, it lands on open ground at the marker. Off: only where you could walk [live]");
        Falls.WhenFast = () => softFalls.Value;
        Travel.ToRegions = () => toRegions.Value;
        Travel.Anywhere = () => anywhere.Value;
        if (!Enum.TryParse(keyName.Value, true, out key) || key is KeyCode.None or KeyCode.K) // up to 1.2.0 it was Shift+K, and K is the game's own key for crafting
            UseKey(KeyCode.F3);
        Speed.Factor = Mathf.Clamp(speed.Value, 1f, 6f);
        // both can be changed while the game runs, by the Mods page in the game's options
        speed.OnEntryValueChanged.Subscribe((_, now) => Speed.Factor = Mathf.Clamp(now, 1f, 6f));
        keyName.OnEntryValueChanged.Subscribe((_, now) =>
        {
            if (Enum.TryParse(now, true, out KeyCode other) && other is not (KeyCode.None or KeyCode.K) && other != key)
                (key, keyChecked) = (other, false); // and it's looked up again whether the game uses it
        });

        // Story and Survival are two games with the same name. This was built for and tried in Story only.
        if (Application.dataPath.IndexOf("wintermute", StringComparison.OrdinalIgnoreCase) < 0)
            LoggerInstance.Warning($"This mod was made for the Story game (Wintermute). This looks like another game ({Application.dataPath}, version {Application.version}); it hasn't been tried here.");
        Controls.Install(HarmonyInstance, LoggerInstance);
        Stamina.Install(HarmonyInstance, LoggerInstance);
        Speed.Install(HarmonyInstance, LoggerInstance);
        Falls.Install(HarmonyInstance, LoggerInstance);
        Travel.Install(LoggerInstance);
        Try("list of regions", Regions.Load); // without it fast travel stays inside a region
        Locker.Install(HarmonyInstance, category, LoggerInstance);

        rows = () => new Switch[]
        {
            new("No weight limit", "", () => Weight.On, () => Flip("weight", Weight.On = !Weight.On), null, null),
            new("Endless stamina", "", () => Stamina.On, () => Flip("stamina", Stamina.On = !Stamina.On), null, null),
            new("Fast walking", "", () => Speed.On, () => Flip("speed", Speed.On = !Speed.On), () => $"{Speed.Factor:0.#}x", Faster),
            new("Fast travel", Travel.Missing ? "Needs the Map Markers mod" : "Click a marker on the map", () => Travel.On, () => Flip("travel", Travel.On = !Travel.On && !Travel.Missing), null, null),
            new("Bigger locker", $"{Locker.Kg:0} kg in one locker of the story", () => Locker.On, () => Flip("locker", Locker.On = !Locker.On), null, null),
            new("Aurora", "Now at night, or tonight", null, StartAurora, null, null),
            new("Give items", "", null, OpenItems, null, null),
        };
        LoggerInstance.Msg($"{key} opens the menu. Everything that makes you stronger is off.");
    }

    /// <summary>The list and its pictures, on a loading screen, where nobody notices the moment it takes.</summary>
    public override void OnSceneWasLoaded(int buildIndex, string sceneName)
    {
        if (itemsAsked)
            return;
        itemsAsked = true;
        itemsReady = Try("item list", () => Items.Load(LoggerInstance));
    }

    private void Flip(string what, bool on) => LoggerInstance.Msg($"{what} {(on ? "on" : "off")}.");

    private void Faster(int by)
    {
        int at = Array.FindLastIndex(Speeds, s => s <= Speed.Factor + 0.01f);
        Speed.Factor = Speeds[(Math.Max(at, 0) + by + Speeds.Length) % Speeds.Length];
        speed.Value = Speed.Factor;
    }

    public override void OnUpdate()
    {
        bool now = IsPlaying();
        if (!now)
        {
            if (playing)
                Try("menu", CloseMenu);
            Items.Forget();
            playing = false;
            if (InMainMenu())
                AllOff(); // another save may come next
            Controls.Tick();
            return;
        }
        playing = true;
        menuSince = -1f;
        if (!keyChecked)
            Try("key check", CheckKey);
        if (!menuFailed && !Try("menu", WorkMenu))
        {
            menuFailed = true;
            AllOff();
            Try("closing", CloseMenu);
        }
        Controls.Tick();
        // each part stands alone, so a problem in one doesn't stop the others
        Part("weight", Weight.Tick, () => Weight.On = false);
        Part("stamina", Stamina.Tick, () => Stamina.On = false);
        Part("travel", Travel.Tick, () => { Travel.On = false; Travel.Cancel(); });
        Part("locker", Locker.Tick, () => { });
        if (itemsReady)
            Part("items", Items.Tick, () => itemsReady = false);
    }

    /// <summary>
    /// Really in the main menu, and not on the way through a door: while a place loads, the game's own parts are gone for
    /// a moment as well, and the cheats have to last through that.
    /// </summary>
    private bool InMainMenu()
    {
        if (GameManager.m_Instance == null || !GameManager.IsMainMenuActive())
        {
            menuSince = -1f;
            return false;
        }
        if (menuSince < 0f)
            (menuSince, menuFrames) = (Time.unscaledTime, 0);
        return ++menuFrames > 60 && Time.unscaledTime - menuSince > 2f;
    }

    private void AllOff()
    {
        if (Weight.On || Stamina.On || Speed.On || Travel.On)
            LoggerInstance.Msg("All off.");
        Weight.On = Stamina.On = Speed.On = Travel.On = false;
        Travel.Cancel();
        Stamina.Tick();
        Weight.Tick();
    }

    private void Part(string name, Action tick, Action off)
    {
        if (failed.Contains(name) || Try(name, tick))
            return;
        failed.Add(name);
        Try(name, off);
    }

    // ---- the menu ----

    private void WorkMenu()
    {
        bool asked = Input.GetKeyDown(key);
        if (GiveMenu.Shown)
        {
            // while you type a name, Esc belongs to the search box
            // a key that writes something belongs to the search there, which starts as soon as you type
            bool leave = (asked && !Writes(key)) || (!GiveMenu.Typing && Input.GetKeyDown(KeyCode.Escape));
            if (leave || Input.GetMouseButtonDown(1) || InterfaceManager.ShouldImmediatelyExitOverlay() || !Calm())
                CloseMenu();
            else
                GiveMenu.Work();
            return;
        }
        if (!Menu.Shown)
        {
            if (Controls.Held)
                Controls.Release();
            if (asked && MayOpen())
            {
                Controls.Hold();
                try
                {
                    Menu.Key = key.ToString();
                    Menu.Open(LoggerInstance, rows());
                }
                catch (Exception ex)
                {
                    Controls.Release(); // it may work a moment later
                    LoggerInstance.Error($"The menu didn't open: {ex}");
                }
            }
            return;
        }
        if (asked || Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1) || InterfaceManager.ShouldImmediatelyExitOverlay() || !Calm())
            CloseMenu();
        else
            Menu.Work();
    }

    /// <summary>From the row in the menu: its window takes the menu's place and keeps the controls.</summary>
    private void StartAurora()
    {
        CloseMenu();
        try
        {
            HUDMessage.AddMessage(NightSky.Aurora(LoggerInstance), false, false);
        }
        catch (Exception ex)
        {
            LoggerInstance.Error($"The aurora didn't start: {ex}");
        }
    }

    private void OpenItems()
    {
        if (!itemsReady || Items.Sheet == null)
        {
            LoggerInstance.Warning("The item list isn't there, so its window stays closed.");
            return;
        }
        Menu.Close();
        try
        {
            GiveMenu.Open(LoggerInstance, Items.All, Items.Groups, Items.SortsFor, Items.Sheet, Items.Give);
        }
        catch (Exception ex)
        {
            CloseMenu();
            LoggerInstance.Error($"The item window didn't open: {ex}");
        }
    }

    /// <summary>Whether the key puts a character in a text, as letters, digits and the space bar do.</summary>
    private static bool Writes(KeyCode k) => k is >= KeyCode.Space and <= KeyCode.Tilde or >= KeyCode.Keypad0 and <= KeyCode.KeypadEquals;

    private static void CloseMenu()
    {
        try
        {
            if (Menu.Shown)
                Menu.Close();
            if (GiveMenu.Shown)
                GiveMenu.Close();
        }
        finally
        {
            Controls.Release(); // never leave you standing there without controls
        }
    }

    private static bool MayOpen() => !InterfaceManager.IsOverlayActiveCached() && !CameraFade.IsFadingOut() && Calm();

    /// <summary>Nothing is going on that needs the controls or the story's own camera.</summary>
    private static bool Calm() => GameManager.GetPlayerManagerComponent()?.GetControlMode() is not (null or PlayerControlMode.Dead or PlayerControlMode.Struggle
        or PlayerControlMode.InConversation or PlayerControlMode.ScrapMetalStruggle or PlayerControlMode.InFPCinematic or PlayerControlMode.Locked);

    private void UseKey(KeyCode other)
    {
        key = other;
        keyName.Value = other.ToString();
        MelonPreferences.Save();
    }

    /// <summary>Looks whether the game uses the key itself, and takes a free one if so. One key must not do two things.</summary>
    private void CheckKey()
    {
        InputSystemRewired? input = Il2Cpp.InputManager.m_InputSystem;
        if (input == null || input.m_Player == null || input.GetKeyboardMap() == null)
            return;
        keyChecked = true;
        List<string> uses = UsesOf(input.GetKeyboardMap(), key);
        if (uses.Count == 0)
        {
            LoggerInstance.Msg($"{key} is free in the game's own keys.");
            return;
        }
        KeyCode free = Array.Find(Spare, k => UsesOf(input.GetKeyboardMap(), k).Count == 0);
        if (free == KeyCode.None)
        {
            LoggerInstance.Warning($"The game uses {key} for something too ({string.Join(", ", uses)}). MenuKey in UserData/MelonPreferences.cfg changes it here.");
            return;
        }
        LoggerInstance.Warning($"The game uses {key} itself ({string.Join(", ", uses)}), so {free} opens the menu now.");
        UseKey(free);
    }

    private static List<string> UsesOf(KeyboardMap keys, KeyCode wanted)
    {
        List<string> uses = new();
        foreach (ActionElementMap map in keys.GetButtonMaps())
        {
            if (map != null && map.keyCode == wanted)
                uses.Add(ReInput.mapping.GetAction(map.actionId)?.name ?? "?");
        }
        return uses;
    }

    /// <summary>Whether a save is loaded. While the game starts up, some of its parts exist but aren't ready yet.</summary>
    private static bool IsPlaying()
    {
        if (GameManager.m_Instance == null || GameManager.IsMainMenuActive() || GameManager.IsEmptySceneActive())
            return false;
        string scene = GameManager.m_ActiveScene ?? "";
        if (scene == "" || scene.StartsWith("Boot", StringComparison.OrdinalIgnoreCase))
            return false;
        TimeOfDay? time = GameManager.GetTimeOfDayComponent();
        return time != null && time.IsInitializedForScene() && GameManager.GetPlayerTransform() != null;
    }

    private bool Try(string part, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            LoggerInstance.Error($"The {part} part stopped until the next launch after an unexpected problem: {ex}");
            return false;
        }
    }
}
