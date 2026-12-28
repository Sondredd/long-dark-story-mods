using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace HomeStorage;

/// <summary>
/// "Quick Stack" on a container of your storage: everything you carry of a kind the storage already holds goes in.
/// What you need on the way stays with you: tools, weapons, light, fire starters, medicine, water, the bedroll, what
/// you wear and hold, and anything the story keeps track of.
/// </summary>
internal sealed class QuickStack
{
    private readonly AutofillButton button = new("Quick Stack");
    private bool shown;

    public void Forget()
    {
        shown = false;
        button.Remove();
    }

    public void Begin(Panel_Container panel, MelonLogger.Instance log)
    {
        Forget();
        Container open = panel.m_Container;
        if (Supplies.Find(open, out _) != null || !Storage.IsYours(open) || Storage.Here().All(c => c.Pointer != open.Pointer))
            return;
        shown = true; // the key works without the button
        button.Add(panel, log);
    }

    public void Update(Panel_Container panel, KeyCode key, MelonLogger.Instance log)
    {
        if (!shown)
            return;
        if (button.IsClicked(panel) || (key != KeyCode.None && Input.GetKeyDown(key)))
            Store(panel, log);
    }

    private static void Store(Panel_Container panel, MelonLogger.Instance log)
    {
        Container open = panel.m_Container;
        Inventory bag = GameManager.GetInventoryComponent();
        List<GearItem> carried = new();
        for (int i = 0; i < bag.m_Items.Count; i++)
        {
            GearItem? item = bag.m_Items[i]?.m_GearItem;
            if (item != null)
                carried.Add(item);
        }

        HashSet<string> stored = Storage.Items(open).Select(Kind).ToHashSet();
        bool[] goes = Sharing.Stack(carried.Select(i => (Kind(i), i.GetItemWeightKG(), !panel.CanMoveItemToContainerInMoveAll(i) || Keeps(i))).ToList(),
            stored, open.m_CapacityKG - open.GetTotalWeightKG(), out bool[] noRoom);
        int done = 0, left = 0;
        for (int i = 0; i < carried.Count; i++)
        {
            int pieces = carried[i].m_StackableItem != null ? Math.Max(1, carried[i].m_StackableItem.m_Units) : 1;
            if (noRoom[i])
                left += pieces;
            if (!goes[i])
                continue;
            try
            {
                Put(carried[i], bag, open);
                done += pieces;
            }
            catch (Exception ex)
            {
                log.Warning($"Something stays in your backpack: {ex.Message}");
            }
        }

        if (done > 0)
        {
            panel.UpdateFilteredInventoryList();
            panel.UpdateFilteredContainerList();
            panel.RefreshTables();
            GameAudioManager.PlayGUIButtonClick();
        }
        else
        {
            GameAudioManager.PlayGUIError();
        }
        HUDMessage.AddMessage(Notes.Stored(done, left), 5f, false, true);
        log.Msg($"Quick stack: {done} item(s) stored, no room for {left}.");
    }

    /// <summary>The way the game's own "move all" does it: onto a pile of the same kind if there is one.</summary>
    public static void Put(GearItem item, Inventory bag, Container to)
    {
        if (item.m_StackableItem != null && to.AddToExistingStackable(item.name, Mathf.Clamp01(item.GetNormalizedCondition()), item.m_StackableItem.m_Units, item))
        {
            bag.DestroyGear(item.gameObject);
            return;
        }
        bag.RemoveGear(item.gameObject, true);
        try
        {
            to.AddGear(item);
        }
        catch
        {
            if (Storage.Items(to).All(i => i.Pointer != item.Pointer))
                bag.AddGear(item.gameObject, false); // never leave it nowhere
            throw;
        }
    }

    private static string Kind(GearItem item) => Racks.Bare(item.name ?? "");

    /// <summary>What you'd miss outdoors, and what isn't yours to put away.</summary>
    private static bool Keeps(GearItem item)
    {
        if (item.m_WaterSupply != null || item.m_MissionObject != null || item.m_NarrativeCollectibleItem != null || (item.name ?? "").Contains("Polaroid")
            || item.m_BodyHarvest != null || item.m_CarryableBody != null || AtHome.IsLent(item))
            return true;
        bool fire = (item.m_FireStarterItem != null && !item.m_FireStarterItem.m_IsAccelerant) || item.m_MatchesItem != null;
        bool light = item.m_KeroseneLampItem != null || item.m_TorchItem != null || item.m_FlareItem != null || item.m_FlashlightItem != null;
        bool heal = item.m_FirstAidItem != null || item.m_EmergencyStim != null || item.m_PurifyWater != null;
        bool tool = item.m_ToolsItem != null || item.m_BodyHarvestItem != null || item.m_CanOpeningItem != null || item.m_ForceLockItem != null
            || item.m_IceFishingHoleClearItem != null || item.m_FishingItem != null || item.m_CookingPotItem != null || item.m_RopeItem != null
            || item.m_SnareItem != null || item.m_SprayPaintCan != null || item.m_HandheldShortwaveItem != null || item.m_Bed != null;
        bool weapon = item.IsWeapon() || item.m_GunItem != null || item.m_BowItem != null || item.m_AmmoItem != null || item.m_ArrowItem != null
            || item.m_BearSpearItem != null || item.m_NoiseMakerItem != null;
        return fire || light || heal || tool || weapon;
    }
}
