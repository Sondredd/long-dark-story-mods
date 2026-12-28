using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace MapMarkers;

/// <summary>Ordinary places are on the game's map from the start. It was a part of Story Tweaks before.</summary>
internal sealed class Places
{
    private readonly MelonLogger.Instance log;
    private float nextCheck;
    private bool failed;

    public Places(MelonLogger.Instance log) => this.log = log;

    public void Update(bool playing)
    {
        if (failed)
            return;
        if (!playing)
        {
            nextCheck = Time.unscaledTime + 5f; // give a new place time to finish loading
            return;
        }
        if (Time.unscaledTime < nextCheck)
            return;
        nextCheck = Time.unscaledTime + 10f;
        try
        {
            ShowPlaces();
        }
        catch (Exception ex)
        {
            failed = true;
            log.Error($"The places part stopped until the next launch after an unexpected problem: {ex}");
        }
    }

    /// <summary>
    /// Put the ordinary places of this region on the map, the same way as when you find them. The game only knows the
    /// places of the region you're in, so another region follows when you get there.
    /// </summary>
    private void ShowPlaces()
    {
        MapDetailManager? manager = GameManager.GetMapDetailManager();
        var all = manager?.m_MapDetailObjects;
        if (all == null || all.Count == 0)
            return;

        int shown = 0, hidden = 0;
        for (int i = all.Count - 1; i >= 0; i--)
        {
            MapDetail? place = i < all.Count ? all[i] : null;
            if (place == null || place.m_IsUnlocked || !place.gameObject.activeInHierarchy)
                continue;
            if (!MapRules.IsPlainPlace((int)place.m_IconType, place.m_LocID, place.m_SpriteName, place.m_RequiresInteraction))
            {
                hidden++;
                continue;
            }
            place.Unlock(true);
            shown++;
        }

        if (shown > 0)
        {
            log.Msg($"Put {shown} place(s) on the map, left {hidden} other thing(s) for you to find.");
            HUDMessage.AddMessage("Places marked on your map", false, false);
        }
    }
}
