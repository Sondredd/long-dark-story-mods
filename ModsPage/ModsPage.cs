using System;
using System.Reflection;
using MelonLoader;

[assembly: AssemblyTitle("ModsPage")]
[assembly: AssemblyVersion("1.2.0")]
[assembly: AssemblyFileVersion("1.2.0")]
[assembly: MelonInfo(typeof(ModsPage.ModsPageMod), "Mods Page", "1.2.0", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace ModsPage;

/// <summary>
/// A "Mods" page in the game's own Options with the switches, numbers and keys of all mods, grouped by mod. It reads
/// what the mods registered with the mod loader each time it opens, so a setting a mod adds later shows up by itself.
/// A change is handed to the mod at once and written to UserData/MelonPreferences.cfg when the page closes. A key the
/// game or another mod uses is refused. The first time the main menu opens with mods that have hotkeys, a window lists
/// them once. Nothing here touches a save.
/// </summary>
public sealed class ModsPageMod : MelonMod
{
    private bool pageFailed;

    public override void OnInitializeMelon()
    {
        Settings.Use(new MelonWorld(LoggerInstance));
        FirstStart.Install(HarmonyInstance, LoggerInstance);
        try
        {
            Page.Install(HarmonyInstance, LoggerInstance);
        }
        catch (Exception ex)
        {
            pageFailed = true;
            LoggerInstance.Error($"The Mods page isn't in Options this time; everything else works as before: {ex}");
        }
    }

    public override void OnUpdate()
    {
        FirstStart.Tick(); // guards itself
        if (pageFailed)
            return;
        try
        {
            Page.Tick();
        }
        catch (Exception ex)
        {
            pageFailed = true;
            Settings.Save();
            LoggerInstance.Error($"The Mods page stopped until the next launch after an unexpected problem: {ex}");
        }
    }

    /// <summary>Closing the game with the page open still keeps what was changed.</summary>
    public override void OnApplicationQuit() => Settings.Save();
}
