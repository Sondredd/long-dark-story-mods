using System;
using System.Reflection;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: AssemblyTitle("Story Tweaks")]
[assembly: AssemblyVersion("1.10.2")]
[assembly: AssemblyFileVersion("1.10.2")]
[assembly: MelonInfo(typeof(StoryTweaks.StoryTweaksMod), "Story Tweaks", "1.10.2", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace StoryTweaks;

/// <summary>
/// Small changes for Story: there is no cabin fever, a tiny clock shows the time in the game, the dot in the middle of
/// the screen has its own line under Options, Display, Caps Lock can be chosen as a key without switching
/// capitals on in Windows, the auto walk key always works and
/// keeps you walking behind the map and the backpack and along the road to your marker, the status page says how fast each
/// need changes, and a lit torch in your hand warms you a little more. Settings are kept in UserData/MelonPreferences.cfg.
/// </summary>
public sealed class StoryTweaksMod : MelonMod
{
    private MelonPreferences_Entry<bool> noCabinFever = null!;
    private MelonPreferences_Entry<bool> showClock = null!;
    private MelonPreferences_Entry<int> clockSize = null!;

    private readonly Clock clock = new();
    private float nextCheck;
    private bool feverOff; // this mod stopped the game's count of time indoors
    private bool feverFailed, clockFailed, statusFailed, lightFailed, carriedFailed, walkKeyDone;

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("StoryTweaks", "Story Tweaks");
        noCabinFever = category.CreateEntry("NoCabinFever", true, "No cabin fever",
            "Staying indoors for a long time never gives you cabin fever [live]");
        showClock = category.CreateEntry("Clock", true, "Clock",
            "A small clock in the top right corner shows the time in the game [live]");
        clockSize = category.CreateEntry("ClockSize", 14, "Clock size",
            "The size of the clock's digits, 8 to 40 [live]");
        CenterDot.Install(HarmonyInstance, category, LoggerInstance);
        CapsLock.Install(HarmonyInstance, category, LoggerInstance);
        TorchWarmth.Install(HarmonyInstance, category, LoggerInstance);
        AutoWalk.Install(HarmonyInstance, category, LoggerInstance);
        WalkOn.Install(HarmonyInstance, category, LoggerInstance);
        StatusNumbers.Install(category, LoggerInstance);
        Carried.Install(category);
        LightCheck.Install(category);
    }

    public override void OnUpdate()
    {
        if (Time.unscaledTime < nextCheck)
            return;
        nextCheck = Time.unscaledTime + 0.25f;

        CapsLock.Update();

        if (!IsPlaying())
            return;

        // each part stands alone, so a problem in one doesn't stop the others
        if (!feverFailed)
            feverFailed = !Try("cabin fever", noCabinFever.Value ? RemoveCabinFever : GiveBackCabinFever);
        if (!clockFailed)
            clockFailed = !Try("clock", () =>
            {
                if (showClock.Value)
                    clock.Update(clockSize.Value, LoggerInstance);
                else
                    clock.Hide(); // switched off while playing
            });
        if (!carriedFailed && !Try("backpack totals", Carried.Tick))
        {
            carriedFailed = true;
            Try("backpack totals", Carried.Close);
        }
        if (!lightFailed)
            lightFailed = !Try("light check", () => LightCheck.Tick(LoggerInstance));
        if (!statusFailed && !Try("status numbers", StatusNumbers.Tick))
        {
            statusFailed = true;
            Try("status numbers", StatusNumbers.Close);
        }
        if (!walkKeyDone && !Try("auto walk key", () => walkKeyDone = AutoWalk.CheckKey()))
            walkKeyDone = true;
    }

    public override void OnApplicationQuit() => KeyboardHook.Stop();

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

    /// <summary>Switched off while playing: the game counts time indoors again, from now on.</summary>
    private void GiveBackCabinFever()
    {
        if (!feverOff)
            return;
        feverOff = false;
        CabinFever? fever = GameManager.GetCabinFeverComponent();
        if (fever != null && !fever.enabled)
            fever.enabled = true;
    }

    /// <summary>End cabin fever and its warning stage if you have them, and stop the game from counting time indoors.</summary>
    private void RemoveCabinFever()
    {
        CabinFever? fever = GameManager.GetCabinFeverComponent();
        if (fever == null)
            return;

        if (fever.HasCabinFeverRisk())
            fever.ClearCabinFeverRisk();
        if (fever.HasCabinFever())
        {
            fever.CabinFeverEnd();
            LoggerInstance.Msg("Cured cabin fever.");
        }
        if (fever.enabled)
            fever.enabled = false;
        feverOff = true;
    }
}

/// <summary>A tiny clock in the top right corner, in the game's own font.</summary>
internal sealed class Clock
{
    private const float Margin = 14f;
    private static readonly Color Paint = new(0.98f, 0.98f, 0.98f, 0.4f);

    private UILabel? label;
    private string shown = "";

    /// <summary>Off the screen until it's wanted again.</summary>
    public void Hide()
    {
        if (label != null && label.gameObject.activeSelf)
            label.gameObject.SetActive(false);
    }

    public void Update(int size, MelonLogger.Instance log)
    {
        TimeOfDay? time = GameManager.GetTimeOfDayComponent();
        if (time == null || !InterfaceManager.TryGetPanel(out Panel_HUD hud) || hud == null)
            return;

        if (label == null)
        {
            shown = "";
            label = Create(hud, size, log);
            if (label == null)
                return;
        }

        int wanted = Math.Clamp(size, 8, 40);
        if (label.fontSize != wanted)
        {
            label.fontSize = wanted; // changed while playing
            shown = "";
        }

        bool visible = !InterfaceManager.IsOverlayActiveCached() && !HUDManager.DoNotRenderHUD();
        if (label.gameObject.activeSelf != visible)
            label.gameObject.SetActive(visible);
        if (!visible)
            return;

        int minutes = (int)(Mathf.Repeat(time.GetNormalizedTime(), 1f) * 1440f) % 1440;
        string text = $"{minutes / 60:00}:{minutes % 60:00}";
        if (text != shown)
        {
            shown = text;
            label.text = text;
        }
        Place(hud);
    }

    /// <summary>
    /// Make a copy of one of the game's own texts. A text made from nothing misses its font, and one broken text stops
    /// the game from drawing any menu at all, so this checks the copy and removes it again if anything is wrong.
    /// </summary>
    private static UILabel? Create(Panel_HUD hud, int size, MelonLogger.Instance log)
    {
        UILabel? model = hud.m_SkillLevelUpHeader;
        UIPanel? panel = hud.GetComponentInParent<UIPanel>();
        if (panel == null)
            panel = hud.GetComponentInChildren<UIPanel>(false);
        if (model == null || panel == null)
            return null;
        if (model.bitmapFont == null && model.trueTypeFont == null)
            throw new InvalidOperationException("The game's text has no font to use.");

        GameObject copy = NGUITools.AddChild(panel.gameObject, model.gameObject);
        try
        {
            copy.name = "StoryTweaksClock";
            copy.transform.localScale = new Vector3(1f, 1f, 1f);
            UILabel label = copy.GetComponent<UILabel>();
            foreach (MonoBehaviour other in copy.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (other != null && other.Pointer != label.Pointer)
                    UnityEngine.Object.DestroyImmediate(other); // nothing else may move, translate or fade it
            }

            label.SetAnchor((Transform?)null);
            label.capsLock = false;
            label.applyGradient = false;
            label.fontSizeAsianOverride = 0;
            label.fontSizeCyrillicOverride = 0;
            label.fontSizeInuktitutOverride = 0;
            label.overflowMethod = UILabel.Overflow.ResizeFreely;
            label.fontSize = Math.Clamp(size, 8, 40);
            label.pivot = UIWidget.Pivot.TopRight;
            label.color = Paint;
            label.depth = 100;
            label.text = "00:00";
            copy.SetActive(true);
            label.ProcessText(); // the step that fails when a text is incomplete
            if (label.fontSize <= 0 || label.printedSize.x <= 0f)
                throw new InvalidOperationException("The text came out empty.");

            log.Msg($"Clock added to {panel.name}, size {label.fontSize}, {label.printedSize.x:0}x{label.printedSize.y:0}.");
            return label;
        }
        catch
        {
            UnityEngine.Object.DestroyImmediate(copy);
            throw;
        }
    }

    /// <summary>Keep it in the corner, whatever the window's shape is.</summary>
    private void Place(Panel_HUD hud)
    {
        UIRoot? root = hud.GetComponentInParent<UIRoot>();
        if (root == null || Screen.height == 0)
            return;

        float height = root.activeHeight;
        float width = height * Screen.width / Screen.height;
        Vector3 corner = new(width / 2f - Margin, height / 2f - Margin, 0f);
        label!.transform.position = root.transform.TransformPoint(corner);
    }
}
