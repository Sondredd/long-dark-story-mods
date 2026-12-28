using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace HomeStorage;

/// <summary>
/// Your gear preset: "Save Preset" notes what you carry now, kind by kind. "Use Preset" at your storage takes what's
/// missing out of it and puts everything else away. What you wear, story things and water aren't part of it.
/// The button between them picks which preset is used: your own, or a ready-made one for a kind of trip. Those
/// leave your food alone, because only you know how much you want along.
/// </summary>
internal sealed class GearPreset
{
    private static readonly string[] Rifles = { "GEAR_Rifle", "GEAR_RifleHuntingLodge", "GEAR_FixedRifle" }, Revolver = { "GEAR_Revolver" }, Bow = { "GEAR_Bow" };
    private static readonly PresetLine[] Basics =
    {
        new(new[] { "GEAR_Knife", "GEAR_JeremiahKnife", "GEAR_KnifeImprovised", "GEAR_KnifeScrapMetal" }, 1),
        new(new[] { "GEAR_WoodMatches", "GEAR_PackMatches" }, 12),
        new(new[] { "GEAR_Firestriker" }, 1, true),
        new(new[] { "GEAR_HeavyBandage" }, 2),
        new(new[] { "GEAR_BottleHydrogenPeroxide" }, 1, true),
        new(new[] { "GEAR_BottlePainKillers" }, 4, true),
        new(new[] { "GEAR_KeroseneLampB" }, 1, true),
    };
    private static readonly PresetLine[] SideArm =
    {
        new(Revolver.Concat(Rifles).ToArray(), 1, true), // the light one first: it's only for the way
        new(new[] { "GEAR_RevolverAmmoSingle", "GEAR_RevolverAmmoBox" }, 12, true, Revolver),
        new(new[] { "GEAR_RifleAmmoSingle", "GEAR_RifleAmmoBox" }, 10, true, Rifles),
    };
    private static readonly (string name, PresetLine[] lines)[] Ready =
    {
        ("Gather", new PresetLine[]
        {
            new(new[] { "GEAR_Hatchet", "GEAR_HatchetImprovised" }, 1),
            new(new[] { "GEAR_Hacksaw" }, 1, true),
            new(new[] { "GEAR_Prybar" }, 1, true),
        }.Concat(SideArm).Concat(Basics).ToArray()),
        ("Hunt", new PresetLine[]
        {
            new(Rifles.Concat(Bow).Concat(Revolver).ToArray(), 1),
            new(new[] { "GEAR_RifleAmmoSingle", "GEAR_RifleAmmoBox" }, 20, true, Rifles),
            new(new[] { "GEAR_Arrow" }, 8, true, Bow),
            new(new[] { "GEAR_RevolverAmmoSingle", "GEAR_RevolverAmmoBox" }, 18, true, Revolver),
            new(new[] { "GEAR_Hatchet", "GEAR_HatchetImprovised" }, 1, true),
            new(new[] { "GEAR_Snare" }, 4, true),
            new(new[] { "GEAR_BedRoll", "GEAR_BearSkinBedRoll" }, 1, true),
        }.Concat(Basics).ToArray()),
        ("Fish", new PresetLine[]
        {
            new(new[] { "GEAR_HookAndLine" }, 2),
            new(new[] { "GEAR_Prybar", "GEAR_Hatchet", "GEAR_HatchetImprovised", "GEAR_Hammer" }, 1), // to open the hole in the ice
            new(new[] { "GEAR_RecycledCan", "GEAR_CookingPot" }, 1, true),
            new(new[] { "GEAR_Stick" }, 5, true),
        }.Concat(SideArm).Concat(Basics).ToArray()),
    };

    private readonly AutofillButton save = new("Save Preset", -145f), pick = new("Preset: Mine", 5f), use = new("Use Preset", 155f);
    private readonly MelonPreferences_Entry<int> choice;
    private readonly MelonPreferences_Category file;
    private readonly MelonPreferences_Entry<string> saved;
    private Panel_Confirmation.CallbackDelegate? yes; // kept here, or it's cleaned up before you answer
    private bool shown, agreed;
    private int weighIn;
    private float added;

    public GearPreset(MelonPreferences_Category file)
    {
        this.file = file;
        saved = file.CreateEntry("Preset", "", is_hidden: true, description: "Your gear preset, written by the Save Preset button: kind=amount;kind=amount");
        choice = file.CreateEntry("PresetChoice", 0, display_name: "Preset", description: "Which preset Use Preset takes: 0 your own, 1 Gather, 2 Hunt, 3 Fish. [live]");
    }

    public void Forget()
    {
        shown = agreed = false;
        save.Remove();
        pick.Remove();
        use.Remove();
    }

    public void Begin(Panel_Container panel, MelonLogger.Instance log)
    {
        Forget();
        Container open = panel.m_Container;
        if (Supplies.Find(open, out _) != null || !Storage.IsYours(open) || Storage.Here().All(c => c.Pointer != open.Pointer))
            return;
        shown = save.Add(panel, log) && pick.Add(panel, log) && use.Add(panel, log);
        pick.Say(Words());
    }

    private int Choice => Math.Clamp(choice.Value, 0, Ready.Length);
    private string Words() => "Preset: " + (Choice == 0 ? "Mine" : Ready[Choice - 1].name);

    public void Update(Panel_Container panel, MelonLogger.Instance log)
    {
        if (!shown)
            return;
        if (weighIn > 0 && --weighIn == 0)
        {
            // the game has weighed the backpack again by now: this is the number its bar shows
            Encumber load = GameManager.GetEncumberComponent();
            float game = load.GetGearWeightKG();
            log.Msg(FormattableString.Invariant($"The game's weight: {game:0.00} kg of {load.GetMaxCarryCapacityKG():0.00} kg; the items add up to {added:0.00} kg."));
        }
        bool saving = save.IsClicked(panel), using_ = use.IsClicked(panel), next = pick.IsClicked(panel); // all every frame: they also light up
        if (next)
        {
            choice.Value = (Choice + 1) % (Ready.Length + 1);
            file.SaveToFile(false);
            pick.Say(Words());
            GameAudioManager.PlayGUIButtonClick();
            return;
        }
        if (agreed)
        {
            agreed = false;
            Save(log);
        }
        else if (saving && saved.Value != "" && InterfaceManager.TryGetPanel(out Panel_Confirmation box) && box != null)
        {
            const string question = "Replace your saved preset with what you carry now?";
            yes = new Action(() => agreed = true);
            box.ShowConfirmPanel(question, "GAMEPLAY_Yes", "GAMEPLAY_No", yes, null);
            UILabel? text = box.m_CurrentGroup?.m_MessageLabel;
            if (text != null && text.text != question)
                text.text = question;
        }
        else if (saving)
            Save(log);
        else if (using_)
            Use(panel, log);
    }

    private static string Kind(GearItem item) => Racks.Bare(item.name ?? "") + (item.IsWornOut() ? "|ruined" : "");
    private static int Units(GearItem item) => item.m_StackableItem != null ? Math.Max(1, item.m_StackableItem.m_Units) : 1;

    /// <summary>Never counted and never moved.</summary>
    /// <summary>Keys and codes (the kinds Scavenging marks as "key"): a door may need them, so no preset puts them away.</summary>
    private static readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        "GEAR_AuroraHatchCode", "GEAR_BankManagerHouseKey", "GEAR_BankVaultCode", "GEAR_DamFenceKey", "GEAR_DamLockerKey", "GEAR_DamOfficeKey", "GEAR_EP4_RooftopKey", "GEAR_Ep4LockerKey1", "GEAR_Ep4LockerKey2", "GEAR_Ep4LockerKey3", "GEAR_Ep4LockerKey8", "GEAR_Ep4MineGateKey", "GEAR_Ep4PrisonGateKey", "GEAR_Ep4RumoursLockBoxKey", "GEAR_FarmerDepositBoxKey", "GEAR_GreyMotherTrunkKey", "GEAR_HankHatchCode", "GEAR_HankLockboxKey", "GEAR_LakeCabinKey1", "GEAR_LakeCabinKey2", "GEAR_LakeCabinKey3", "GEAR_LakeCabinKey8", "GEAR_LakeTrailerKey1", "GEAR_MiltonDepositBoxKey1", "GEAR_MiltonDepositBoxKey2", "GEAR_MiltonDepositBoxKey3", "GEAR_MountainTownFarmKey", "GEAR_MountainTownLockBoxKey", "GEAR_RuralRegionFarmKey",
    };

    private static bool IsOutside(GearItem item) =>
        Keys.Contains(Racks.Bare(item.name ?? "")) || item.m_WaterSupply != null || item.m_MissionObject != null || item.m_NarrativeCollectibleItem != null || (item.name ?? "").Contains("Polaroid")
        || item.m_BodyHarvest != null || item.m_CarryableBody != null || AtHome.IsLent(item) || (item.m_ClothingItem != null && item.m_ClothingItem.IsWearing());

    private static List<GearItem> Carried(bool withFood = true)
    {
        Inventory bag = GameManager.GetInventoryComponent();
        List<GearItem> carried = new();
        for (int i = 0; i < bag.m_Items.Count; i++)
        {
            GearItem? item = bag.m_Items[i]?.m_GearItem;
            if (item != null && !IsOutside(item) && (withFood || item.m_FoodItem == null))
                carried.Add(item);
        }
        return carried;
    }

    private void Save(MelonLogger.Instance log)
    {
        Dictionary<string, int> want = new();
        foreach (GearItem item in Carried().Where(i => !i.IsWornOut()))
            want[Kind(item)] = want.GetValueOrDefault(Kind(item)) + Units(item);
        saved.Value = string.Join(";", want.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => $"{w.Key}={w.Value}"));
        file.SaveToFile(false);
        GameAudioManager.PlayGUIButtonClick();
        HUDMessage.AddMessage(Notes.Saved(want.Values.Sum()), 5f, false, true);
        log.Msg($"Preset saved: {want.Count} kind(s), {want.Values.Sum()} item(s).");
    }

    private void Use(Panel_Container panel, MelonLogger.Instance log)
    {
        bool mine = Choice == 0;
        Container open = panel.m_Container;
        Inventory bag = GameManager.GetInventoryComponent();
        List<GearItem> carried = Carried(mine).OrderBy(i => i.GetNormalizedCondition()).ToList(); // the worst goes into the storage first
        List<GearItem> stored = Storage.Items(open).Where(i => !IsOutside(i) && !i.IsWornOut() && (mine || i.m_FoodItem == null))
            .OrderByDescending(i => i.GetNormalizedCondition()).ToList();
        Dictionary<string, int> want = mine
            ? Sharing.ReadPreset(saved.Value)
            : Sharing.Resolve(Ready[Choice - 1].lines, Count(carried), Count(stored));
        if (want.Count == 0)
        {
            GameAudioManager.PlayGUIError();
            HUDMessage.AddMessage(mine ? "No preset saved yet" : "Nothing for this preset here", 5f, false, true);
            return;
        }
        PresetPlan plan = Sharing.Preset(want,
            carried.Select(i => (Kind(i), Units(i), i.GetItemWeightKG() / Units(i), !panel.CanMoveItemToContainerInMoveAll(i))).ToList(),
            stored.Select(i => (Kind(i), Units(i), i.GetItemWeightKG() / Units(i))).ToList(),
            open.m_CapacityKG - open.GetTotalWeightKG());

        int taken = 0, put = 0;
        for (int i = 0; i < stored.Count; i++)
            taken += Move(stored[i], plan.Take[i], part => ToBag(part, open, bag, part.Pointer == stored[i].Pointer), log);
        for (int i = 0; i < carried.Count; i++)
            put += Move(carried[i], plan.Store[i], part => ToStorage(part, open, bag, part.Pointer == carried[i].Pointer), log);

        panel.UpdateFilteredInventoryList();
        panel.UpdateFilteredContainerList();
        panel.RefreshTables();
        GameAudioManager.PlayGUIButtonClick();
        HUDMessage.AddMessage(Notes.PresetDone(put, taken), 5f, false, true);
        if (plan.NoRoom > 0)
            HUDMessage.AddMessage(Notes.Full(plan.NoRoom), 5f, false, true);
        if (plan.Missing.Count > 0)
            HUDMessage.AddMessage(Notes.Missing(plan.Missing.Select(m => (Name(m.Key), m.Value)).ToList()), 7f, false, true);
        Weigh(bag, log);
        log.Msg($"Preset {(mine ? "Mine" : Ready[Choice - 1].name)} used: {put} stored, {taken} taken, no room for {plan.NoRoom}, missing {string.Join(", ", plan.Missing.Select(m => $"{m.Key} x{m.Value}"))}.");
    }

    /// <summary>What you carry now, by what it is, so you can see where the weight comes from.</summary>
    private void Weigh(Inventory bag, MelonLogger.Instance log)
    {
        float gear = 0f, clothes = 0f, water = 0f, food = 0f, story = 0f;
        List<string> heavy = new();
        for (int i = 0; i < bag.m_Items.Count; i++)
        {
            GearItem? item = bag.m_Items[i]?.m_GearItem;
            if (item == null)
                continue;
            float kg = item.GetItemWeightKG();
            if (item.m_WaterSupply != null)
                water += kg;
            else if (item.m_ClothingItem != null && item.m_ClothingItem.IsWearing())
                clothes += kg;
            else if (item.m_FoodItem != null)
                food += kg;
            else if (IsOutside(item))
                story += kg;
            else
                gear += kg;
            if (kg >= 0.5f)
                heavy.Add(FormattableString.Invariant($"{Racks.Bare(item.name ?? "")} {kg:0.00}"));
        }
        added = gear + clothes + water + food + story;
        weighIn = 3;
        log.Msg(FormattableString.Invariant($"Carrying {added:0.00} kg: gear {gear:0.00}, worn clothes {clothes:0.00}, water {water:0.00}, food {food:0.00}, story items {story:0.00}. From 0.5 kg up: {string.Join(", ", heavy)}."));
    }

    private static Dictionary<string, int> Count(List<GearItem> items)
    {
        Dictionary<string, int> count = new();
        foreach (GearItem item in items)
            count[Kind(item)] = count.GetValueOrDefault(Kind(item)) + Units(item);
        return count;
    }

    /// <summary>Moves a whole thing, or splits that many pieces off a pile first. Returns how many pieces moved.</summary>
    private static int Move(GearItem item, int count, Action<GearItem> move, MelonLogger.Instance log)
    {
        if (count <= 0)
            return 0;
        try
        {
            if (count >= Units(item))
            {
                move(item);
                return Units(item);
            }
            GameObject? made = item.InstantiateStackable(count);
            GearItem? part = made != null ? made.GetComponent<GearItem>() : null;
            if (part == null)
                return 0;
            item.m_StackableItem.m_Units -= count;
            part.m_BeenInPlayerInventory = true;
            part.m_HasBeenOwnedByPlayer = true;
            try
            {
                move(part);
            }
            catch
            {
                item.m_StackableItem.m_Units += count; // back onto the pile it came from
                GearManager.DestroyGearObject(part.gameObject);
                throw;
            }
            return count;
        }
        catch (Exception ex)
        {
            log.Warning($"Something stays where it was: {ex.Message}");
            return 0;
        }
    }

    private static void ToBag(GearItem item, Container from, Inventory bag, bool inContainer)
    {
        if (inContainer)
            from.RemoveGear(item, true);
        try
        {
            bag.AddGear(item.gameObject, false);
            item.transform.SetParent(GameManager.GetPlayerTransform(), true);
        }
        catch
        {
            if (inContainer && !bag.GameObjectInInventory(item.gameObject))
                from.AddGear(item); // never leave it nowhere
            throw;
        }
    }

    private static void ToStorage(GearItem item, Container to, Inventory bag, bool inBag)
    {
        if (inBag)
            QuickStack.Put(item, bag, to);
        else
            to.AddGear(item);
    }

    /// <summary>The game's own name for a kind of thing, also when none of it is around.</summary>
    private static string Name(string kind)
    {
        try
        {
            GameObject? model = Resources.Load<GameObject>(kind);
            string? name = model != null ? model.GetComponent<GearItem>()?.m_DisplayName : null;
            if (!string.IsNullOrEmpty(name))
                return name!;
        }
        catch
        {
            // the plain name below
        }
        return kind.StartsWith("GEAR_", StringComparison.Ordinal) ? kind.Substring(5) : kind;
    }
}
