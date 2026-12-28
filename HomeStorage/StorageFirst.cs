using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace HomeStorage;

/// <summary>
/// While things from the storage are in the backpack, they are used up before your own. Where the game takes something
/// out of the backpack, it gets the one from the storage as long as there is one, so what you carry stays as it is.
/// </summary>
internal sealed partial class AtHome
{
    /// <summary>The switch on the Mods page. Off: the game takes what it would take by itself, as before 1.5.0.</summary>
    public static MelonLoader.MelonPreferences_Entry<bool>? StorageFirst;

    private static int stoveList = -1; // the frame in which the game builds the stove's list

    private int wearing; // the game is wearing down a tool right now, and not just letting time pass

    private void UseStorageFirst(Action<Type, string, Type[]?, string> before, Action<Type, string, Type[]?, string> after)
    {
        before(typeof(Inventory), nameof(Inventory.RemoveGearFromInventory), null, nameof(OnTakeByName));
        before(typeof(PlayerManager), nameof(PlayerManager.ConsumeUnitFromInventory), null, nameof(OnTakeOne));
        before(typeof(PlayerManager), nameof(PlayerManager.RemoveFirstAidItem), null, nameof(OnTakeCure));
        before(typeof(PlayerManager), nameof(PlayerManager.DeductLiquidFromInventory), null, nameof(OnTakeLiquid));
        after(typeof(PlayerManager), nameof(PlayerManager.DeductLiquidFromInventory), null, nameof(OnTaken));
        before(typeof(PlayerManager), nameof(PlayerManager.DeductPowderFromInventory), null, nameof(OnTakePowder));
        after(typeof(PlayerManager), nameof(PlayerManager.DeductPowderFromInventory), null, nameof(OnTaken));
        before(typeof(GearItem), nameof(GearItem.DegradeOnUse), null, nameof(OnToolUsed));
        before(typeof(GearItem), nameof(GearItem.Degrade), null, nameof(OnWear));
        after(typeof(Panel_Cooking), nameof(Panel_Cooking.HaveEnoughUnitsToStartCooking), null, nameof(OnListFood));
        before(typeof(Panel_GearSelect), nameof(Panel_GearSelect.Enable),
            new[] { typeof(bool), typeof(Il2CppSystem.Collections.Generic.List<GearItem>), typeof(bool), typeof(Il2CppSystem.Action) }, nameof(OnListPicker));
        after(typeof(Panel_GearSelect), nameof(Panel_GearSelect.DoFirePickerAction), null, nameof(OnPickedForStove));

        foreach ((Type type, string method) in new[]
        {
            (typeof(Panel_Crafting), nameof(Panel_Crafting.DegradeTools)), (typeof(Panel_BodyHarvest), nameof(Panel_BodyHarvest.ApplyWearToTool)),
            (typeof(FireManager), nameof(FireManager.PlayerStartFire)), (typeof(Panel_TorchLight), nameof(Panel_TorchLight.OnUseFireStriker)),
            (typeof(Panel_TorchLight), nameof(Panel_TorchLight.OnUseFlintAndSteel)),
        })
        {
            before(type, method, null, nameof(OnWearBegins));
            after(type, method, null, nameof(OnWearEnds));
        }
    }

    public static bool IsLent(GearItem? item) => current is { active: true } me && item != null && item.m_InPlayerInventory && me.lentNow.Contains(item.Pointer);

    /// <summary>What's left of the storage in the backpack.</summary>
    private IEnumerable<GearItem> Lent() => loan.Items.Where(i => i != null && i.m_InPlayerInventory && i.m_InProgressCraftItem == null && !i.IsWornOut());

    private static string Name(GearItem item) => Racks.Bare(item.name ?? "");

    /// <summary>The same kind of thing from the storage, if this one is your own and in the backpack.</summary>
    private GearItem? Instead(GearItem? own)
    {
        if (!active || own == null || !own.m_InPlayerInventory || lentNow.Contains(own.Pointer)
            || own.m_TorchItem != null || own.m_FlareItem != null || own.m_ResearchItem != null || own.m_InProgressCraftItem != null
            || own.m_GunItem != null || own.m_BowItem != null || GameManager.GetPlayerManagerComponent().m_ItemInHands?.Pointer == own.Pointer)
            return null;
        string name = Name(own);
        return Lent().FirstOrDefault(i => Name(i) == name);
    }

    /// <summary>Runs one of the parts below. When it fails, the game goes on by itself, with whatever it would have taken.</summary>
    private static bool Guard(Func<AtHome, bool> part)
    {
        if (current is not { active: true } me || StorageFirst is { Value: false })
            return true;
        try
        {
            return part(me);
        }
        catch (Exception ex)
        {
            me.log.Warning($"The game chose by itself what to use up: {ex}");
            return true;
        }
    }

    // ---- what gets used up

    /// <summary>Materials for crafting and repairing.</summary>
    private static bool OnTakeByName(Inventory __instance, string __0, ref int __1)
    {
        int need = __1;
        bool more = Guard(me =>
        {
            List<GearItem> piles = me.Lent().Where(i => Name(i) == Racks.Bare(__0)).ToList();
            int[] take = Sharing.TakeFirst(piles.Select(p => p.m_StackableItem != null ? p.m_StackableItem.m_Units : 1).ToList(), need);
            for (int i = 0; i < piles.Count; i++)
            {
                if (take[i] == 0)
                    continue;
                need -= take[i]; // counted first, so nothing is taken twice if the rest fails
                if (piles[i].m_StackableItem != null)
                    piles[i].m_StackableItem.m_Units -= take[i];
                if (piles[i].m_StackableItem == null || piles[i].m_StackableItem.m_Units <= 0)
                    __instance.DestroyGear(piles[i].gameObject);
            }
            return true;
        });
        bool all = more && __1 > 0 && need <= 0;
        __1 = need;
        return !all;
    }

    /// <summary>Fuel, tinder and matches.</summary>
    private static bool OnTakeOne(PlayerManager __instance, GameObject __0)
    {
        GearItem? other = null;
        Guard(me =>
        {
            other = __0 != null ? me.Instead(__0.GetComponent<GearItem>()) : null;
            return true;
        });
        if (other == null)
            return true;
        __instance.ConsumeUnitFromInventory(other.gameObject);
        return false;
    }

    /// <summary>Bandages, pills and the like.</summary>
    private static bool OnTakeCure(PlayerManager __instance, GearItem __0)
    {
        GearItem? other = null;
        Guard(me =>
        {
            other = me.Instead(__0);
            return true;
        });
        if (other == null)
            return true;
        __instance.RemoveFirstAidItem(other);
        return false;
    }

    /// <summary>Lamp oil and antiseptic.</summary>
    private static bool OnTakeLiquid(ref float __0, GearLiquidTypeEnum __1, ref float __result, ref float __state)
    {
        float need = __0;
        Guard(me =>
        {
            List<GearItem> cans = me.Lent().Where(i => i.m_LiquidItem != null && i.m_LiquidItem.m_LiquidType == __1).OrderBy(i => i.m_LiquidItem.m_LiquidLiters).ToList();
            Pour(cans, i => i.m_LiquidItem.m_LiquidLiters, (i, left) => i.m_LiquidItem.m_LiquidLiters = left, ref need);
            return true;
        });
        return Rest(ref __0, need, ref __result, ref __state);
    }

    private static bool OnTakePowder(ref float __0, GearPowderType __1, ref float __result, ref float __state)
    {
        float need = __0;
        Guard(me =>
        {
            List<GearItem> tins = me.Lent().Where(i => i.m_PowderItem != null && i.m_PowderItem.m_Type == __1).OrderBy(i => i.m_PowderItem.m_WeightKG).ToList();
            Pour(tins, i => i.m_PowderItem.m_WeightKG, (i, left) => i.m_PowderItem.m_WeightKG = left, ref need);
            return true;
        });
        return Rest(ref __0, need, ref __result, ref __state);
    }

    /// <summary>Takes from the smallest one first and throws empty ones away, like the game does.</summary>
    private static void Pour(List<GearItem> from, Func<GearItem, float> amount, Action<GearItem, float> set, ref float need)
    {
        float[] take = Sharing.TakeFirst(from.Select(amount).ToList(), need);
        for (int i = 0; i < from.Count; i++)
        {
            if (take[i] <= 0f)
                continue;
            float left = amount(from[i]) - take[i];
            set(from[i], left < 0.001f ? 0f : left);
            need -= take[i];
            if (left < 0.001f)
                GameManager.GetInventoryComponent().DestroyGear(from[i].gameObject);
        }
    }

    /// <summary>The game takes what's missing from you, and hears how much there was altogether.</summary>
    private static bool Rest(ref float asked, float need, ref float result, ref float taken)
    {
        taken = asked - need;
        if (taken <= 0f)
            return true;
        asked = need;
        if (need > 0.0001f)
            return true;
        result = 0f; // the part from the storage is added below
        return false;
    }

    private static void OnTaken(ref float __result, float __state) => __result += __state;

    // ---- wear

    private static void OnWearBegins()
    {
        if (current != null)
            current.wearing++;
    }

    private static void OnWearEnds()
    {
        if (current is { wearing: > 0 })
            current.wearing--;
    }

    private static bool OnToolUsed(GearItem __instance)
    {
        GearItem? other = null;
        Guard(me =>
        {
            other = me.Instead(__instance);
            return true;
        });
        if (other == null)
            return true;
        other.DegradeOnUse();
        return false;
    }

    /// <summary>The game also calls this for the wear that comes with time, which stays with each thing.</summary>
    private static bool OnWear(GearItem __instance, float __0)
    {
        if (current is not { active: true, wearing: > 0 })
            return true;
        GearItem? other = null;
        Guard(me =>
        {
            other = me.Instead(__instance);
            return true;
        });
        if (other == null)
            return true;
        other.Degrade(__0);
        return false;
    }

    // ---- what the stove lists

    /// <summary>Your own food is listed once the storage has no more of the same kind.</summary>
    private static void OnListFood(Panel_Cooking __instance, GearItem __0, ref bool __result)
    {
        if (!__result)
            return;
        bool hide = false;
        Guard(me =>
        {
            GearItem? other = me.InsteadToEat(__0);
            hide = other != null && __instance.HaveEnoughUnitsToStartCooking(other);
            return true;
        });
        __result = !hide;
    }

    private static void OnListPicker(bool __0, Il2CppSystem.Collections.Generic.List<GearItem> __1)
    {
        bool stove = stoveList == Time.frameCount;
        stoveList = -1;
        if (!__0 || __1 == null)
            return;
        Guard(me =>
        {
            for (int i = __1.Count - 1; i >= 0; i--)
            {
                if (me.InsteadToEat(__1[i]) != null)
                    __1.RemoveAt(i);
            }
            return true;
        });
        if (stove && current is { active: true } home)
        {
            try
            {
                home.OneOfEach(__1);
            }
            catch (Exception ex)
            {
                home.log.Warning($"The stove's list stays as the game made it: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// The stove's list: with the storage added it would show every piece of meat and every can on its own, so pieces
    /// that are alike show once. The others come up as soon as that one is on the stove.
    /// </summary>
    private void OneOfEach(Il2CppSystem.Collections.Generic.List<GearItem> list)
    {
        Dictionary<string, int> shown = new();
        int alike = 0;
        for (int i = 0; i < list.Count; i++)
        {
            GearItem item = list[i];
            if (item == null)
                continue;
            string key = FormattableString.Invariant(
                $"{Name(item)}|{Mathf.RoundToInt(item.GetNormalizedCondition() * 100f)}|{item.GetItemWeightKG():0.00}|{item.m_FoodItem?.m_Opened}");
            if (!shown.TryGetValue(key, out int first))
            {
                shown[key] = i;
                continue;
            }
            if (IsLent(item) && !IsLent(list[first]) && StorageFirst is not { Value: false })
                list[first] = item; // the stored one goes on the stove before yours
            list.RemoveAt(i--);
            alike++;
        }
        if (alike > 0)
            log.Msg($"Stove list: {list.Count} shown, {alike} more that are alike left out.");
    }

    /// <summary>For the log: what was picked for the stove and whether it left the backpack.</summary>
    private static void OnPickedForStove(Panel_GearSelect __instance)
    {
        if (current is not { active: true } me)
            return;
        try
        {
            GearItem? picked = __instance.m_SelectedItem;
            if (picked != null)
                me.log.Msg($"Stove: picked {Name(picked)}, {(picked.m_InPlayerInventory ? "still in the backpack" : "put on the stove")}.");
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Not for an opened can when the others are still closed, and not when the other one could make you sick.</summary>
    private GearItem? InsteadToEat(GearItem? own)
    {
        if (own == null || Instead(own) == null)
            return null;
        float fresh = own.GetNormalizedCondition();
        return Lent().FirstOrDefault(i => Name(i) == Name(own) && i.m_FoodItem?.m_Opened == own.m_FoodItem?.m_Opened
            && (i.GetNormalizedCondition() >= 0.75f || i.GetNormalizedCondition() >= fresh));
    }
}
