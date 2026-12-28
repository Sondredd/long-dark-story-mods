using System;
using System.Collections.Generic;
using System.Reflection;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: AssemblyTitle("Sleep Preview")]
[assembly: AssemblyVersion("1.2.1")]
[assembly: AssemblyFileVersion("1.2.1")]
[assembly: MelonInfo(typeof(SleepPreview.SleepPreviewMod), "Sleep Preview", "1.2.1", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace SleepPreview;

/// <summary>
/// Shows how much rest the chosen hours of sleep will give you, as a pale arc on the game's own round rest bar.
/// A copy of that bar sits above the sleep menu. Next to it: what those hours do to warmth, food and water, and
/// when you get up (<see cref="SleepForecast"/>). Nothing about sleeping itself is changed.
/// </summary>
public sealed class SleepPreviewMod : MelonMod
{
    private const string ArcName = "SleepPreviewArc";
    private const string RingName = "SleepPreviewRing";

    /// <summary>Where the ring sits in the sleep menu: centered, just above the two tabs.</summary>
    private static readonly Vector3 RingPosition = new(0f, 304f, 0f);
    private const float RingScale = 0.62f;

    private static readonly Color ExtraRest = new(0.98f, 0.98f, 0.98f, 0.4f);

    private readonly List<StatusBar> bars = new();
    private readonly List<UISprite> arcs = new();
    private StatusBar? menuRing;
    private MelonPreferences_Entry<bool> forecast = null!, restArc = null!;
    private bool showing;
    private bool reported;
    private bool stopped;
    private bool forecastStopped, forecastUp;
    private float watchUntil = float.NegativeInfinity;

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("SleepPreview", "Sleep Preview");
        restArc = category.CreateEntry("RestPreview", true, "Rest preview",
            "The sleep menu shows on a round rest bar how much rest the chosen hours will give you [live]");
        forecast = category.CreateEntry("Forecast", true, "Sleep forecast",
            "The sleep menu shows warmth, food and water after the chosen hours, and the time you get up [live]");
        SleepForecast.Install(LoggerInstance);
    }

    // the game moves its bars in Update, so the arc follows in LateUpdate
    public override void OnLateUpdate()
    {
        Foresee();
        if (stopped)
            return;

        try
        {
            Panel_Rest? panel = restArc.Value ? GetOpenRestPanel() : null;
            if (panel == null)
            {
                Hide();
                return;
            }

            if (!showing)
                Show(panel);
            UpdateArcs(panel);
        }
        catch (Exception ex)
        {
            // stop until the next launch, so a problem can't repeat every frame
            stopped = true;
            LoggerInstance.Error($"Stopped until the next launch after an unexpected problem: {ex}");
            try
            {
                Hide();
            }
            catch (Exception cleanupError)
            {
                LoggerInstance.Error($"Couldn't clean up: {cleanupError.Message}");
            }
        }
    }

    /// <summary>The forecast stands alone, so a problem in it leaves the rest arc as it was.</summary>
    private void Foresee()
    {
        if (forecastStopped)
            return;
        try
        {
            Panel_Rest? panel = GetOpenRestPanel();
            if (panel == null && Time.unscaledTime > watchUntil)
            {
                if (forecastUp)
                {
                    forecastUp = false;
                    SleepForecast.Forget();
                    SleepUi.Hide();
                }
                return;
            }

            // the menu closes when you lie down: keep watching until you're up again, for the line in the log
            bool away = SleepForecast.Watch();
            if (panel != null || away)
                watchUntil = Time.unscaledTime + 5f;
            if (panel == null || away || !forecast.Value)
            {
                if (forecastUp)
                {
                    forecastUp = false;
                    SleepForecast.Forget();
                    SleepUi.Hide();
                }
                return;
            }
            forecastUp = true;
            SleepUi.Show(panel, SleepForecast.Now(panel));
        }
        catch (Exception ex)
        {
            forecastStopped = true;
            LoggerInstance.Error($"The forecast stopped until the next launch after an unexpected problem: {ex}");
            try
            {
                SleepUi.Hide();
            }
            catch (Exception cleanupError)
            {
                LoggerInstance.Error($"Couldn't clean up: {cleanupError.Message}");
            }
        }
    }

    private static Panel_Rest? GetOpenRestPanel()
    {
        if (GameManager.m_Instance == null || GameManager.IsMainMenuActive())
            return null;
        if (!InterfaceManager.TryGetPanel(out Panel_Rest panel) || panel == null || !panel.IsEnabled())
            return null;
        return panel;
    }

    private void Show(Panel_Rest panel)
    {
        showing = true;
        bars.Clear();
        arcs.Clear();

        GenericStatusBarSpawner? source = FindHudRestBar();
        if (source != null)
        {
            if (menuRing == null)
                menuRing = CreateMenuRing(panel, source);
            AddArc(menuRing);
            AddArc(source.m_SpawnedStatusBar); // also on the normal bar, in case it's visible
        }

        if (!reported)
        {
            reported = true;
            LoggerInstance.Msg($"Sleep menu opened: rest bar found: {source != null}, rest per hour: {GameManager.GetRestComponent().m_ReduceFatiguePerHourRest}.");
        }
    }

    private void Hide()
    {
        if (!showing)
            return;

        showing = false;
        if (menuRing != null && menuRing.gameObject.activeSelf)
            menuRing.gameObject.SetActive(false); // it sits on the sleep menu, which may still be open
        foreach (UISprite arc in arcs)
        {
            if (arc != null)
                arc.gameObject.SetActive(false);
        }
    }

    /// <summary>Find the rest bar on the HUD, preferring the HUD size in use.</summary>
    private static GenericStatusBarSpawner? FindHudRestBar()
    {
        if (!InterfaceManager.TryGetPanel(out Panel_HUD hud) || hud == null)
            return null;

        GenericStatusBarSpawner? found = null;
        foreach (GenericStatusBarSpawner spawner in hud.GetComponentsInChildren<GenericStatusBarSpawner>(true))
        {
            if (spawner == null || spawner.m_StatusBarType != StatusBar.StatusBarType.Fatigue || spawner.m_Prefab == null || spawner.m_SpawnedStatusBar == null)
                continue;

            found = spawner;
            if (spawner.gameObject.activeInHierarchy)
                break;
        }
        return found;
    }

    /// <summary>Make another of the game's rest bars, above the sleep menu. The game keeps it up to date by itself.</summary>
    private static StatusBar CreateMenuRing(Panel_Rest panel, GenericStatusBarSpawner source)
    {
        GameObject ring = NGUITools.AddChild(panel.m_OffsetTransform.gameObject, source.m_Prefab);
        ring.name = RingName;
        ring.transform.localPosition = RingPosition;
        ring.transform.localScale = new Vector3(RingScale, RingScale, RingScale);

        // the same setup the game does for each of its bars
        StatusBar bar = ring.GetComponent<StatusBar>();
        bar.m_StatusBarType = source.m_StatusBarType;
        bar.m_MediumThreshold = source.m_MediumThreshold;
        bar.m_HighThreshold = source.m_HighThreshold;
        bar.m_IsOnHUD = false;
        bar.m_OuterBoxSprite.spriteName = source.m_MainSpriteName;
        bar.m_SpriteWhenEmpty.spriteName = source.m_EmptySpriteName;
        return bar;
    }

    /// <summary>Add the pale arc to a bar: a copy of its white ring, drawn just behind it.</summary>
    private void AddArc(StatusBar bar)
    {
        if (bar == null || bar.m_FillSprite == null)
            return;

        UISprite fill = bar.m_FillSprite;
        Transform? existing = fill.transform.parent.Find(ArcName);
        UISprite arc;
        if (existing != null)
        {
            arc = existing.GetComponent<UISprite>();
        }
        else
        {
            GameObject copy = NGUITools.AddChild(fill.transform.parent.gameObject, fill.gameObject);
            copy.name = ArcName;
            copy.transform.localPosition = fill.transform.localPosition;
            copy.transform.localRotation = fill.transform.localRotation;
            copy.transform.localScale = fill.transform.localScale;
            arc = copy.GetComponent<UISprite>();
            arc.depth = fill.depth - 1;
        }

        bars.Add(bar);
        arcs.Add(arc);
    }

    private void UpdateArcs(Panel_Rest panel)
    {
        // the second tab passes time without sleeping, which gives no rest
        bool sleeping = !panel.m_ShowPassTime && !panel.m_ShowPassTimeOnly;
        if (menuRing != null && menuRing.gameObject.activeSelf != sleeping)
            menuRing.gameObject.SetActive(sleeping);

        float gain = sleeping ? GetRestGain(panel.m_SleepHours) : 0f;
        for (int i = 0; i < arcs.Count; i++)
        {
            UISprite arc = arcs[i];
            StatusBar bar = bars[i];
            if (arc == null || bar == null)
                continue;

            // nothing blocks part of the bar in Story
            float blocked = 0f; // this version of the game has no blocked part
            float now = bar.m_FillSprite.fillAmount;
            float after = Mathf.Min(now + gain, Mathf.Max(now, 1f - blocked));

            bool visible = after > now + 0.001f;
            if (arc.gameObject.activeSelf != visible)
                arc.gameObject.SetActive(visible);
            if (!visible)
                continue;

            arc.color = ExtraRest;
            arc.fillAmount = after;
        }
    }

    /// <summary>The part of the bar that a number of hours restores. This is the calculation the game uses while you sleep.</summary>
    private static float GetRestGain(int hours)
    {
        float perHour = GameManager.GetRestComponent().m_ReduceFatiguePerHourRest;
        float max = GameManager.GetFatigueComponent().m_MaxFatigue;
        return max > 0f ? hours * perHour / max : 0f;
    }
}
