using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace HomeStorage;

/// <summary>
/// Matches come in every condition, and the game only puts those within 1% of each other on one pile, so they end up
/// as many small piles. Here the piles of each kind become one, in the backpack and in an open container. No match is
/// lost and none gets better: the pile's condition is the average of all its matches. A match's condition never
/// changes by itself and makes no difference to lighting a fire.
/// </summary>
internal sealed class MatchPiles
{
    private float next;

    /// <summary>Not while a window shows or uses one of the piles, and not while things from the storage are in the backpack.</summary>
    public void Update(Panel_Container? container, bool windowBusy, MelonLogger.Instance log)
    {
        if (Time.unscaledTime < next)
            return;
        next = Time.unscaledTime + 1f;
        bool open = container != null && container.IsEnabled() && container.m_Container != null;
        if (windowBusy || AtHome.IsLending || AtHome.IsBusy() || (!open && InterfaceManager.IsOverlayActiveCached())
            || (InterfaceManager.TryGetPanel(out Panel_ActionsRadial wheel) && wheel != null && wheel.IsEnabled()))
            return;

        Inventory bag = GameManager.GetInventoryComponent();
        List<GearItem> carried = new();
        for (int i = 0; i < bag.m_Items.Count; i++)
        {
            GearItem? item = bag.m_Items[i]?.m_GearItem;
            if (item != null)
                carried.Add(item);
        }
        int gone = Join(carried, pile => bag.DestroyGear(pile.gameObject));
        if (open)
        {
            Container box = container!.m_Container;
            gone += Join(Storage.Items(box), pile => box.DestroyGear(pile));
        }
        if (gone == 0)
            return;
        log.Msg($"Matches: {gone} small pile(s) joined a bigger one.");
        if (open)
        {
            container!.UpdateFilteredInventoryList();
            container.UpdateFilteredContainerList();
            container.RefreshTables();
        }
    }

    /// <summary>Returns how many piles went into another.</summary>
    private static int Join(List<GearItem> items, Action<GearItem> remove)
    {
        PlayerManager player = GameManager.GetPlayerManagerComponent();
        GearItem? held = player.m_ItemInHands;
        // the game may come back to these, so such a pile is the one that stays
        HashSet<IntPtr> noted = new[] { player.m_LastUnequippedItem, player.m_QueuedEquipItem, player.m_PickupGearItem, player.m_ObjectToPlaceGearItem, player.m_ThrownItem, player.m_Gear }
            .Where(i => i != null).Select(i => i.Pointer).ToHashSet();
        int gone = 0;
        foreach (var kind in items.Where(i => i.m_MatchesItem != null && i.m_StackableItem != null).GroupBy(i => Racks.Bare(i.name ?? "")))
        {
            List<GearItem> piles = kind.Where(i => !i.IsWornOut() && i.m_StackableItem.m_Units > 0 && i.m_MaxHP > 0f).ToList();
            if (piles.Count < 2 || kind.Any(i => i.IsLitMatch() || i.m_MatchesItem.m_Ignited || (held != null && held.Pointer == i.Pointer)))
                continue; // one of them is in use: next time
            (int keep, int units, float condition) = Sharing.Join(piles.Select(p => (p.m_StackableItem.m_Units, p.m_CurrentHP / p.m_MaxHP)).ToList());
            List<int> known = Enumerable.Range(0, piles.Count).Where(i => noted.Contains(piles[i].Pointer)).ToList();
            if (known.Count > 1)
                continue;
            if (known.Count == 1)
                keep = known[0];
            GearItem pile = piles[keep];
            pile.m_StackableItem.m_Units = units; // first the big pile, then the small ones go: a failure can't lose matches
            pile.m_CurrentHP = condition * pile.m_MaxHP;
            for (int i = 0; i < piles.Count; i++)
            {
                if (i == keep)
                    continue;
                piles[i].m_StackableItem.m_Units = 0;
                remove(piles[i]);
                gone++;
            }
        }
        return gone;
    }
}
