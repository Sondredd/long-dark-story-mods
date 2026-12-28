using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace HomeStorage;

/// <summary>
/// At home, what's in your storage counts at the stove, the workbench and anywhere else you make something. While
/// such a screen is open, the useful things from your storage are in the backpack; what's left goes back to where it
/// was. They are used up before the things you carry, see StorageFirst. Fuel also burns a little longer there. Home is indoors, with something of yours in a container.
/// </summary>
internal sealed partial class AtHome
{
    [Flags]
    public enum Use { Fire = 1, Stove = 2, Make = 4, Heal = 8, Tool = 16, Hang = 32 }

    private sealed class Mover : IMover<GearItem, Container>
    {
        public bool IsCarried(GearItem item) => item != null && item.gameObject != null && GameManager.GetInventoryComponent().GameObjectInInventory(item.gameObject)
            && GameManager.GetPlayerManagerComponent().m_ItemInHands != item;

        public void Take(GearItem item, Container from)
        {
            Inventory bag = GameManager.GetInventoryComponent();
            from.RemoveGear(item, true);
            try
            {
                bag.AddGear(item.gameObject, false);
                item.transform.SetParent(GameManager.GetPlayerTransform(), true);
            }
            catch
            {
                if (!bag.GameObjectInInventory(item.gameObject))
                    from.AddGear(item); // never leave it nowhere
                throw;
            }
        }

        public bool PutAway(GearItem item, Container to)
        {
            if (to == null)
                return false;
            Inventory bag = GameManager.GetInventoryComponent();
            bag.RemoveGear(item.gameObject, true);
            try
            {
                to.AddGear(item);
                return true;
            }
            catch
            {
                if (Storage.Items(to).All(i => i.Pointer != item.Pointer))
                    bag.AddGear(item.gameObject, false);
                throw;
            }
        }
    }

    private static AtHome? current;

    private readonly MelonLogger.Instance log;
    private readonly MelonPreferences_Entry<bool> useStorage;
    private readonly MelonPreferences_Entry<int> longerFires;
    private readonly Func<bool> storageOpen;
    private readonly Loan<GearItem, Container> loan = new(new Mover());
    private readonly HashSet<IntPtr> lentNow = new();
    private readonly List<(WaterSupply supply, Container home, float liters)> water = new();
    private readonly List<Func<bool>> screens = new();
    private float ownWater, ownScent;
    private bool active, weighing, again, isHome, added, removed, stopped, counting;
    private Use use;
    private int idle;

    public AtHome(HarmonyLib.Harmony harmony, MelonLogger.Instance log, MelonPreferences_Entry<bool> useStorage, MelonPreferences_Entry<int> longerFires, Func<bool> storageOpen)
    {
        this.log = log;
        this.useStorage = useStorage;
        this.longerFires = longerFires;
        this.storageOpen = storageOpen;

        void Before(Type type, string method, Type[]? args, string mine) => harmony.Patch(Find(type, method, args), prefix: new HarmonyMethod(typeof(AtHome), mine));
        void After(Type type, string method, Type[]? args, string mine) => harmony.Patch(Find(type, method, args), postfix: new HarmonyMethod(typeof(AtHome), mine));
        Type[] one = { typeof(bool) }, two = { typeof(bool), typeof(bool) };

        Before(typeof(SaveGameSystem), nameof(SaveGameSystem.SaveGame), null, nameof(OnSave));
        Before(typeof(Panel_Inventory), nameof(Panel_Inventory.Enable), two, nameof(OnOther));
        Before(typeof(Panel_Container), nameof(Panel_Container.Enable), two, nameof(OnOther));
        Before(typeof(Panel_Clothing), nameof(Panel_Clothing.Enable), one, nameof(OnOther));
        After(typeof(Inventory), nameof(Inventory.ProcessItems), null, nameof(OnWeighed));
        After(typeof(Inventory), nameof(Inventory.GetClosestMatchStackable), null, nameof(OnFindPile));
        Before(typeof(MissionServicesManager), nameof(MissionServicesManager.OnInventoryItemAdded), null, nameof(OnAdded));
        Before(typeof(MissionServicesManager), nameof(MissionServicesManager.OnInventoryItemRemoved), null, nameof(OnRemoved));

        Before(typeof(Container), nameof(Container.GetHoursFuel), null, nameof(OnCountFuel));
        After(typeof(Container), nameof(Container.GetHoursFuel), null, nameof(OnFuelCounted));
        After(typeof(FuelSourceItem), nameof(FuelSourceItem.GetModifiedBurnDurationHours), null, nameof(OnBurnTime));

        Screen<Panel_FireStart>(one, nameof(OnFire));
        Screen<Panel_FeedFire>(one, nameof(OnStove));
        Screen<Panel_Cooking>(one, nameof(OnStove));
        Screen<Panel_Crafting>(two, nameof(OnMake));
        Screen<Panel_Repair>(one, nameof(OnMake));
        Screen<Panel_BreakDown>(one, nameof(OnMake));
        Screen<Panel_Milling>(new[] { typeof(MillingMachine) }, nameof(OnMill));
        Screen<Panel_Inventory_Examine>(new[] { typeof(bool), typeof(ComingFromScreenCategory) }, nameof(OnMake));
        Screen<Panel_FirstAid>(one, nameof(OnHeal));
        Screen<Panel_Affliction>(new[] { typeof(bool), typeof(Il2CppSystem.Collections.Generic.List<Affliction>), typeof(FirstAidItem) }, nameof(OnHeal));
        Screen<Panel_TorchLight>(one, nameof(OnFire));
        Screen<Panel_CanOpening>(one, nameof(OnTool));
        Screen<Panel_BodyHarvest>(new[] { typeof(bool), typeof(BodyHarvest), typeof(bool), typeof(ComingFromScreenCategory) }, nameof(OnTool));
        After(typeof(Panel_BodyHarvest), nameof(Panel_BodyHarvest.HasNoHarvestingTool), null, nameof(OnNoKnife));
        Before(typeof(PlayerManager), nameof(PlayerManager.UseFirstAidItem), null, nameof(OnTreat));
        Before(typeof(Panel_GearSelect), nameof(Panel_GearSelect.ShowCookFoodPicker), null, nameof(OnPickFood));
        Before(typeof(Panel_GearSelect), nameof(Panel_GearSelect.ShowCookWaterPicker), null, nameof(OnPickFood));
        Counts<Panel_GearSelect>();
        Counts<Panel_PickWater>(); // how much to melt or boil
        Counts<Panel_ActionPicker>(); // the racks' menu
        UseStorageFirst(Before, After);
        current = this; // last: nothing is lent unless all of it is in place

        void Screen<T>(Type[] args, string mine) where T : Panel_Base
        {
            Before(typeof(T), "Enable", args, mine);
            Counts<T>();
        }

        void Counts<T>() where T : Panel_Base => screens.Add(() => InterfaceManager.TryGetPanel(out T panel) && panel != null && panel.IsEnabled());
    }

    private static MethodInfo Find(Type type, string name, Type[]? args) =>
        AccessTools.Method(type, name, args) ?? throw new MissingMethodException(type.Name, name);

    /// <summary>Another place is loading. What's lent is in the backpack, and stays there.</summary>
    public void Forget()
    {
        if (active)
            StopWeighing();
        loan.Forget();
        lentNow.Clear();
        water.Clear();
        active = again = isHome = added = removed = counting = false;
        idle = wearing = 0;
    }

    public void Update()
    {
        counting = false;
        wearing = 0;
        try
        {
            if (!active && !again)
                return;
            bool open = screens.Any(s => s());
            idle = active && !open && !IsBusy() ? idle + 1 : 0;
            if (idle >= 3) // a few empty frames can be the game switching windows
                Return();
            else if (again)
            {
                again = false;
                if (open && !active)
                    Lend(use);
            }
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    /// <summary>The fire is being lit, and what it takes is only used at the end.</summary>
    public static bool IsLending => current is { active: true };

    public static bool IsBusy() =>
        Fire.IsStartingFireUIInProgress() || (InterfaceManager.TryGetPanel(out Panel_GenericProgressBar bar) && bar != null && bar.IsEnabled());

    // ---- lending and returning

    private void Open(Use what)
    {
        if (stopped)
            return;
        try
        {
            if (active)
            {
                if (use.HasFlag(what) || IsBusy())
                    return;
                if (what == Use.Tool)
                {
                    Lend(what); // for the can that's being opened, which may be from the storage itself
                    return;
                }
                Return();
            }
            List<Container> here = Storage.Here();
            isHome = here.Any(Storage.HasYourThings);
            Lend(what);
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    private void Lend(Use what)
    {
        if (stopped || !isHome || !useStorage.Value || storageOpen())
            return;
        List<Container> here = Storage.Here();
        Inventory bag = GameManager.GetInventoryComponent();
        List<(GearItem, Container)> things = here.SelectMany(c => Storage.Items(c).Where(i => IsUseful(i, what)).Select(i => (i, c))).ToList();
        List<(WaterSupply supply, Container home)> tanks = (what & (Use.Stove | Use.Heal)) != 0
            ? here.SelectMany(c => Storage.Items(c).Select(i => (i.m_WaterSupply, c))).Where(t => t.m_WaterSupply != null
                && t.m_WaterSupply.m_WaterQuality == LiquidQuality.Potable && t.m_WaterSupply.m_VolumeInLiters > 0f).ToList()
            : new List<(WaterSupply, Container)>();
        if (things.Count == 0 && tanks.Count == 0)
            return;

        bool more = active;
        use = more ? use | what : what;
        idle = 0;
        WaterSupply? mine = tanks.Count > 0 ? bag.GetPotableWaterSupply()?.m_WaterSupply : null; // may make an empty one, so before the rest
        active = true;
        if (!more)
        {
            ownScent = bag.m_TotalScentIntensity;
            weighing = !bag.m_ForceOverrideWeight; // the story sets a weight of its own at times
            if (weighing)
                bag.SetOverrideGearWeight(bag.m_TotalWeight);
        }
        lentNow.UnionWith(things.Select(t => t.Item1.Pointer));
        loan.Begin(things);
        if (mine != null)
        {
            ownWater = mine.m_VolumeInLiters;
            foreach ((WaterSupply tank, Container box) in tanks)
            {
                float liters = tank.m_VolumeInLiters;
                water.Add((tank, box, liters));
                tank.m_VolumeInLiters = 0f;
                mine.m_VolumeInLiters += liters;
            }
        }
        log.Msg($"Using the storage: {things.Count} thing(s), {water.Sum(w => w.liters):0.##} L of water.");
    }

    private void Return()
    {
        if (!active)
            return;
        Inventory bag = GameManager.GetInventoryComponent();
        try
        {
            ReturnWater(bag);
            (int home, int kept) = loan.End();
            log.Msg($"Done with the storage: {home} thing(s) back" + (kept > 0 ? $", {kept} left in the backpack." : "."));
        }
        finally
        {
            StopWeighing();
            lentNow.Clear();
            active = false;
            if (InterfaceManager.TryGetPanel(out Panel_Inventory list) && list != null && list.IsEnabled())
                list.m_IsDirty = true;
            MissionServicesManager? story = GameManager.GetMissionServicesManager();
            bool tellAdded = added, tellRemoved = removed;
            added = removed = false;
            if (story != null && tellAdded)
                story.OnInventoryItemAdded();
            if (story != null && tellRemoved)
                story.OnInventoryItemRemoved();
        }
    }

    private void ReturnWater(Inventory bag)
    {
        if (water.Count == 0)
            return;
        List<(WaterSupply supply, Container home, float liters)> tanks = water.ToList();
        water.Clear();
        WaterSupply? mine = bag.GetPotableWaterSupply()?.m_WaterSupply;
        if (mine == null)
            return;
        float[] back = Sharing.WaterBack(ownWater, tanks.Select(t => t.liters).ToList(), mine.m_VolumeInLiters);
        for (int i = 0; i < tanks.Count; i++)
        {
            if (tanks[i].supply == null)
                continue; // it stays with you
            mine.m_VolumeInLiters -= back[i];
            tanks[i].supply.m_VolumeInLiters += back[i];
            if (tanks[i].supply.m_VolumeInLiters <= 0.0001f && tanks[i].home != null)
                tanks[i].home.DestroyGear(tanks[i].supply.GetComponent<GearItem>()); // the game removes empty ones too
        }
    }

    private void StopWeighing()
    {
        Inventory? bag = GameManager.GetInventoryComponent();
        if (weighing && bag != null)
        {
            bag.m_TotalWeight = bag.m_OverridedWeight; // until the game weighs again, next frame
            bag.ResetOverrideGearWeight();
        }
        weighing = false;
    }

    private void Stop(Exception ex)
    {
        stopped = true;
        log.Error($"Using the storage at home stopped until the next launch after an unexpected problem: {ex}");
        try
        {
            if (active && !IsBusy())
                Return();
        }
        catch (Exception again)
        {
            log.Error($"Some things from the storage stay in your backpack: {again.Message}");
        }
    }

    /// <summary>Only things that have been yours, and nothing the story keeps track of.</summary>
    private static bool IsUseful(GearItem item, Use what)
    {
        if (item.m_WaterSupply != null || item.m_MissionObject != null || (item.name ?? "").Contains("Polaroid") || item.m_NarrativeCollectibleItem != null
            || !(item.m_BeenInPlayerInventory || item.m_HasBeenOwnedByPlayer) || item.IsWornOut()
            || (item.m_TorchItem != null && item.m_TorchItem.IsBurning()) || (item.m_FlareItem != null && item.m_FlareItem.IsBurning()))
            return false;
        bool food = item.m_FoodItem != null || item.m_Cookable != null;
        bool fuel = item.m_FuelSourceItem != null || item.m_FireStarterItem != null || item.m_LiquidItem != null || item.m_PowderItem != null;
        bool tool = item.m_GunItem == null && (item.m_ToolsItem != null || item.m_BodyHarvestItem != null || item.m_CanOpeningItem != null);
        return what.HasFlag(Use.Make)
            || (what.HasFlag(Use.Fire) && fuel)
            || (what.HasFlag(Use.Stove) && (fuel || food || item.m_CookingPotItem != null)) // pots and cans go on the stove too
            || (what.HasFlag(Use.Heal) && (item.m_FirstAidItem != null || item.m_LiquidItem != null))
            || (what.HasFlag(Use.Tool) && tool)
            || (what.HasFlag(Use.Hang) && Racks.CanHang(item));
    }

    // ---- what the game asks

    private static void OnFire(bool __0) => Opening(__0, Use.Fire);
    private static void OnStove(bool __0) => Opening(__0, Use.Stove);
    private static void OnMake(bool __0) => Opening(__0, Use.Make);
    private static void OnMill(MillingMachine __0) => Opening(__0 != null, Use.Make);

    private static void OnHeal(bool __0) => Opening(__0, Use.Heal);
    private static void OnTool(bool __0) => Opening(__0, Use.Tool);
    private static void OnTreat() => Opening(true, Use.Heal);
    private static void OnPickFood()
    {
        stoveList = Time.frameCount;
        Opening(true, Use.Stove);
    }

    /// <summary>For the racks' menu.</summary>
    public static void ForRack() => Opening(true, Use.Hang);

    private static void Opening(bool open, Use what)
    {
        if (open)
            current?.Open(what);
    }

    /// <summary>The game asks this before it opens a carcass from the backpack.</summary>
    private static void OnNoKnife(ref bool __result)
    {
        if (!__result || current is not { stopped: false, active: false } me || !me.useStorage.Value)
            return;
        try
        {
            __result = !Storage.Here().SelectMany(Storage.Items).Any(i => i.m_BodyHarvestItem != null && IsUseful(i, Use.Tool));
        }
        catch (Exception ex)
        {
            me.Stop(ex);
        }
    }

    /// <summary>A screen that lists what you carry: everything goes home first.</summary>
    private static void OnOther(bool __0)
    {
        if (__0)
            current?.ReturnNow(false);
    }

    /// <summary>A save must have everything in its place. An open screen gets it back afterwards.</summary>
    private static void OnSave() => current?.ReturnNow(true);

    private void ReturnNow(bool thenAgain)
    {
        if (!active || IsBusy())
            return; // while a fire is being lit, the save simply has them in the backpack
        try
        {
            Return();
            again = thenAgain;
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    /// <summary>What's lent weighs nothing for you, and no wolf smells it on you.</summary>
    private static void OnWeighed(Inventory __instance)
    {
        if (current is not { active: true } me)
            return;
        try
        {
            __instance.m_TotalScentIntensity = me.ownScent;
            if (!me.weighing)
                return;
            float lent = 0f;
            foreach (GearItem item in me.loan.Items)
            {
                if (item != null && item.m_InPlayerInventory)
                    lent += item.GetItemWeightKG();
            }
            if (me.water.Count > 0 && __instance.m_WaterSupplyPotable is { } bottle && bottle != null)
            {
                float left = Math.Clamp(bottle.m_WaterSupply.m_VolumeInLiters - me.ownWater, 0f, me.water.Sum(w => w.liters));
                float all = Math.Max(0.001f, bottle.m_WaterSupply.m_VolumeInLiters);
                lent += bottle.GetItemWeightKG() * left / all;
            }
            __instance.SetOverrideGearWeight(Math.Max(0f, __instance.m_TotalWeight - lent));
        }
        catch (Exception ex)
        {
            me.Stop(ex);
        }
    }

    /// <summary>New things never join a pile that goes back to the storage, only one of your own.</summary>
    private static void OnFindPile(Inventory __instance, string __0, float __1, ref GearItem __result)
    {
        if (current is not { active: true } me || __result == null || !me.lentNow.Contains(__result.Pointer))
            return;
        GearItem? best = null;
        try
        {
            var items = __instance.m_Items;
            for (int i = 0; i < items.Count; i++)
            {
                GearItem? item = items[i]?.m_GearItem;
                if (item == null || item.m_StackableItem == null || item.name != __0 || me.lentNow.Contains(item.Pointer))
                    continue;
                if (best == null || Math.Abs(item.GetNormalizedCondition() - __1) < Math.Abs(best.GetNormalizedCondition() - __1))
                    best = item;
            }
        }
        catch (Exception ex)
        {
            me.log.Warning($"A new pile starts in your backpack: {ex.Message}");
        }
        __result = best!; // none: the game starts a new pile
    }

    /// <summary>The story counts what you carry at these moments. It gets to look once everything is back in its place.</summary>
    private static bool OnAdded()
    {
        if (current is not { active: true } me)
            return true;
        me.added = true;
        return false;
    }

    private static bool OnRemoved()
    {
        if (current is not { active: true } me)
            return true;
        me.removed = true;
        return false;
    }

    // ---- fires

    /// <summary>Fuel you give away counts as it always did.</summary>
    public static float PlainBurnTime(FuelSourceItem fuel, float condition)
    {
        if (current == null)
            return fuel.GetModifiedBurnDurationHours(condition);
        bool before = current.counting;
        current.counting = true;
        try
        {
            return fuel.GetModifiedBurnDurationHours(condition);
        }
        finally
        {
            current.counting = before;
        }
    }

    private static void OnCountFuel(ref bool __state)
    {
        if (current == null)
            return;
        __state = current.counting;
        current.counting = true;
    }

    private static void OnFuelCounted(bool __state)
    {
        if (current != null)
            current.counting = __state;
    }

    private static void OnBurnTime(ref float __result)
    {
        if (current is { isHome: true, counting: false } me)
            __result *= 1f + Math.Clamp(me.longerFires.Value, 0, 100) / 100f;
    }
}
