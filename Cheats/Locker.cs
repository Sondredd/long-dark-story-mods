using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace Cheats;

/// <summary>
/// The locker in the hunter's cabin at Mystery Lake holds more with the switch on, 300 kg unless set otherwise. The game doesn't save how much a container holds, and
/// doesn't check it when it loads one, so everything stays in the locker with this off or without the mod: you can take
/// things out, and add new ones once it's below its usual limit.
/// </summary>
internal static class Locker
{
    /// <summary>The game's own name for that locker.</summary>
    private const string Id = "J_playerContainer";
    private static MelonPreferences_Entry<float> size = null!;

    /// <summary>How much it holds when the switch is on.</summary>
    public static float Kg => Math.Clamp(size.Value, 50f, 1000f);

    private static MelonPreferences_Entry<bool> bigger = null!;
    private static MelonLogger.Instance log = null!;
    private static Container? locker;
    private static float usual;
    private static bool due; // its size still has to be set

    /// <summary>Unlike the others this is remembered, because things lie in the locker for a long time.</summary>
    public static bool On
    {
        get => bigger.Value;
        set
        {
            bigger.Value = value;
            due = true;
        }
    }

    public static void Install(HarmonyLib.Harmony harmony, MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        log = logger;
        // Off for someone new. A settings file that already has it keeps what it says.
        bigger = category.CreateEntry("BiggerLocker", false, "Bigger locker", "The storage locker in the hunter's cabin at Mystery Lake holds more than its usual 30 kg. Nothing is lost when this is off");
        size = category.CreateEntry("LockerKg", 300f, "Bigger locker size", "How many kg the bigger locker holds, 50 to 1000");
        // the Mods page in the game's options sets these directly
        bigger.OnEntryValueChanged.Subscribe((_, _) => due = true);
        size.OnEntryValueChanged.Subscribe((_, _) => due = true);
        try
        {
            harmony.Patch(AccessTools.Method(typeof(Container), nameof(Container.Start)), postfix: new HarmonyMethod(AccessTools.Method(typeof(Locker), nameof(AfterStart))));
        }
        catch (Exception ex)
        {
            log.Error($"The locker keeps its usual size: {ex}");
        }
    }

    /// <summary>The game calls this when a place loads, and again at each save. Only the first time counts: later, Home Storage may have added up several containers.</summary>
    private static void AfterStart(Container __instance)
    {
        try
        {
            if (locker != null && locker.Pointer == __instance.Pointer)
                return;
            MissionObjectIdentifier? story = __instance.GetComponent<MissionObjectIdentifier>();
            if (story == null || story.m_Id != Id)
                return;
            (locker, usual, due) = (__instance, __instance.m_CapacityKG, true);
        }
        catch (Exception ex)
        {
            log.Error($"Looking at a container: {ex}");
        }
    }

    public static void Tick()
    {
        if (!due || locker == null)
            return;
        if (InterfaceManager.TryGetPanel(out Panel_Container panel) && panel != null && panel.IsEnabled())
            return; // not while a container is open: the numbers on the screen belong to it
        due = false;
        locker.m_CapacityKG = On ? Math.Max(usual, Kg) : usual;
        log.Msg($"The locker holds {locker.m_CapacityKG:0} kg, usually {usual:0}, and {locker.GetTotalWeightKG():0.0} kg is in it.");
    }
}
