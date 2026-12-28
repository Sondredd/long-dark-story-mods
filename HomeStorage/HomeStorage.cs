using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: AssemblyTitle("Home Storage")]
[assembly: AssemblyVersion("1.10.2")]
[assembly: AssemblyFileVersion("1.10.2")]
[assembly: MelonInfo(typeof(HomeStorage.HomeStorageMod), "Home Storage", "1.10.2", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace HomeStorage;

/// <summary>
/// In a place where you live, any container you've searched opens the contents of all of them, and what's in them
/// counts at the stove, the workbench and for whatever else you do with things. At a container that
/// collects supplies for someone, one key picks what to give: enough for the goal, at the least loss for you.
/// Two racks you can craft take hides, guts, meat and fish, so nothing has to dry on the floor.
/// </summary>
public sealed class HomeStorageMod : MelonMod
{
    private MelonPreferences_Entry<bool> shareStorage = null!;
    private MelonPreferences_Entry<KeyCode> giveKey = null!;
    private MelonPreferences_Entry<KeyCode> stackKey = null!;

    private readonly SharedStorage shared = new();
    private readonly Giving giving = new();
    private readonly QuickStack stack = new();
    private readonly MatchPiles matches = new();
    private GearPreset? preset;
    private MelonPreferences_Entry<bool> joinMatches = null!, autofill = null!, quickStack = null!, presets = null!;
    private bool matchesFailed, presetFailed;
    private Racks? racks;
    private AtHome? home;
    private bool shareFailed, giveFailed, stackFailed, wordsFailed;
    private IntPtr opened;
    private int closedFor;

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("HomeStorage", "Home Storage");
        shareStorage = category.CreateEntry("ShareStorage", true, display_name: "Shared storage window",
            description: "All containers of a building where you keep things show together when you open one of them. [live]");
        autofill = category.CreateEntry("Autofill", true, display_name: "Autofill button",
            description: "A button and a key on boxes that ask for supplies, which put in what is asked for from your backpack. [live]");
        giveKey = category.CreateEntry("GiveKey", KeyCode.G, display_name: "Autofill key",
            description: "The key for Autofill on a box that asks for supplies. None switches the key off; the button stays. [live]");
        quickStack = category.CreateEntry("QuickStack", true, display_name: "Quick Stack button",
            description: "A button and a key on your storage that put away everything you carry of a kind the storage already holds. [live]");
        stackKey = category.CreateEntry("StackKey", KeyCode.G, description: "Quick Stack on a container of your storage. None switches the key off; the button stays.");
        presets = category.CreateEntry("Presets", true, display_name: "Gear preset buttons",
            description: "Save Preset and Use Preset on your storage: keep a set of gear on you and put the rest away with one click. The saved preset is the same for every save. [live]");
        Try("preset", () => preset = new GearPreset(category));
        joinMatches = category.CreateEntry("JoinMatches", true, description: "All matches of one kind lie on one pile, with the average condition.");
        MelonPreferences_Entry<bool> useStorage = category.CreateEntry("UseStorage", true, description: "At home, what's in your storage counts at the stove, the workbench and in crafting.");
        MelonPreferences_Entry<int> longerFires = category.CreateEntry("LongerFires", 25, description: "How much longer fuel burns at home, in percent, 0 to 100. 0 switches it off.");
        Try("storage at home", () => home = new AtHome(HarmonyInstance, LoggerInstance, useStorage, longerFires, () => shared.IsActive));
        AtHome.StorageFirst = category.CreateEntry("StorageFirst", true, display_name: "Use stored things first",
            description: "At home, things from your storage are used up before the ones you carry. Needs the storage to count at home. [live]");
        RackItems.Offered = category.CreateEntry("Racks", true, display_name: "Hide Rack and Drying Rack",
            description: "Two racks to craft, for curing hides and for drying meat and fish. Off hides the recipes; racks that stand keep working. [live]");
        Racks.Note = category.CreateEntry("RackNote", true, display_name: "Note when racks are done",
            description: "A short line at home when something on a rack has finished drying or curing. [live]");
        Try("racks", () => racks = new Racks(HarmonyInstance, LoggerInstance));
    }

    public override void OnUpdate()
    {
        if (racks != null && !wordsFailed)
            wordsFailed = !Try("rack names", RackItems.KeepWords);
        if (!IsPlaying())
        {
            shared.Forget();
            giving.Forget();
            stack.Forget();
            preset?.Forget();
            racks?.Forget();
            home?.Forget();
            opened = IntPtr.Zero;
            return;
        }

        racks?.Update();
        home?.Update();
        InterfaceManager.TryGetPanel(out Panel_Container panel);
        if (joinMatches.Value && !matchesFailed)
            matchesFailed = !Try("matches", () => matches.Update(panel, MovingUnits() || Giving.IsAsking(), LoggerInstance));
        if (panel == null)
            return;
        bool open = panel.IsEnabled() && panel.m_Container != null;
        IntPtr now = open ? panel.m_Container!.Pointer : IntPtr.Zero;

        // put everything back first, also when a part has failed: things must never stay in the wrong place
        closedFor = now == IntPtr.Zero && !MovingUnits() ? closedFor + 1 : 0;
        bool closed = now != IntPtr.Zero || closedFor >= 2; // one empty frame can be the game switching windows
        if (shared.IsActive && now != shared.At && !MovingUnits() && closed)
        {
            if (!Try("shared storage", () => shared.PutBack(LoggerInstance)))
                shareFailed = true;
        }

        if (now != opened && !(now == IntPtr.Zero && MovingUnits()) && closed)
        {
            opened = now;
            giving.Forget();
            stack.Forget();
            preset?.Forget();
            if (open && shareStorage.Value && !shareFailed && !shared.IsActive)
                shareFailed = !Try("shared storage", () => shared.Gather(panel, LoggerInstance));
            if (open && !giveFailed && autofill.Value)
                giveFailed = !Try("giving", () => giving.Begin(panel, giveKey.Value, LoggerInstance));
            if (open && !stackFailed && quickStack.Value) // after the others' things are in: they say which kinds the storage holds
                stackFailed = !Try("quick stack", () => stack.Begin(panel, LoggerInstance));
            if (open && preset != null && !presetFailed && presets.Value)
                presetFailed = !Try("preset", () => preset.Begin(panel, LoggerInstance));
        }
        if (open && !shareFailed && shared.IsActive)
            shareFailed = !Try("shared storage", () => shared.KeepTitle(panel));
        if (open && !giveFailed && autofill.Value)
            giveFailed = !Try("giving", () => giving.Update(panel, giveKey.Value, LoggerInstance));
        if (open && !stackFailed && quickStack.Value && !MovingUnits())
            stackFailed = !Try("quick stack", () => stack.Update(panel, stackKey.Value, LoggerInstance));
        if (open && preset != null && !presetFailed && presets.Value && !MovingUnits() && !Giving.IsAsking())
            presetFailed = !Try("preset", () => preset.Update(panel, LoggerInstance));
    }

    /// <summary>The "how many?" window works on the open container, so nothing may move while it's up.</summary>
    private static bool MovingUnits() =>
        (InterfaceManager.TryGetPanel(out Panel_PickUnits units) && units != null && units.IsEnabled())
        || (InterfaceManager.TryGetPanel(out Panel_PickWater water) && water != null && water.IsEnabled());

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
}

/// <summary>Which containers belong to your storage, and moving things between them.</summary>
internal static class Storage
{
    /// <summary>
    /// The containers you can use here. Outdoors there are none. Unsearched and locked ones stay out, so nothing is
    /// given away, and so do those the story watches, because taking things out of them could upset it. The two the story gives you for
    /// your own things, at Grey Mother's and in the cabin at Mystery Lake, do count.
    /// </summary>
    public static List<Container> Here()
    {
        List<Container> found = new();
        if (GameManager.m_ActiveSceneIsRegion || ContainerManager.m_Containers == null)
            return found;
        var all = ContainerManager.m_Containers;
        for (int i = 0; i < all.Count; i++)
        {
            Container? c = all[i];
            if (c != null && c.gameObject.activeInHierarchy && IsYours(c))
                found.Add(c);
        }
        bool lived = found.Any(HasYourThings) || UnityEngine.Object.FindObjectOfType<Bed>() != null;
        return lived ? found : new List<Container>();
    }

    public static bool IsYours(Container c)
    {
        if (!c.IsInspected() || c.IsLockedOrSafeIsUncracked() || c.m_CanNeverBeOpened || c.m_IsCorpse || c.m_RockCache != null
            || c.m_OnlyShowSpecifiedGearType || c.m_DestoryPending || c.m_SearchInProgress || !string.IsNullOrEmpty(c.m_MissionSupplyObjectiveId)
            || (c.m_GearToInstantiate != null && c.m_GearToInstantiate.Count > 0)
            || c.name.Contains("InaccessibleGear", StringComparison.OrdinalIgnoreCase))
            return false;
        MissionObjectIdentifier? story = c.m_MissionObject;
        return story == null || string.IsNullOrEmpty(story.m_Id) || story.m_Id is "GM_playerContainer" or "J_playerContainer";
    }

    public static bool HasYourThings(Container c) => Items(c).Any(g => g.m_HasBeenOwnedByPlayer);

    public static List<GearItem> Items(Container c)
    {
        List<GearItem> items = new();
        Il2CppSystem.Collections.Generic.List<GearItem> list = new();
        c.GetItems(list);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] != null)
                items.Add(list[i]);
        }
        return items;
    }

    public static void Move(GearItem item, Container from, Container to)
    {
        from.RemoveGear(item, true); // leaving marks it as outside, so it goes before adding
        try
        {
            to.AddGear(item);
        }
        catch
        {
            if (Items(to).All(i => i.Pointer != item.Pointer))
                from.AddGear(item); // never leave it in no container at all
            throw;
        }
    }
}

/// <summary>
/// While a container of yours is open, the contents of the others are in it too. On closing, each thing goes back
/// to where it was, and what you added is spread over all of them.
/// </summary>
internal sealed class SharedStorage
{
    private readonly List<(GearItem item, Container home)> guests = new();
    private readonly HashSet<IntPtr> before = new(); // what the open container had itself
    private Container? at;
    private float ownCapacity;
    private string titleText = "";
    private List<Container> others = new();

    public bool IsActive => at != null;
    public IntPtr At { get; private set; }

    public void Forget()
    {
        guests.Clear();
        before.Clear();
        others.Clear();
        titleText = "";
        at = null;
        At = IntPtr.Zero;
    }

    public void Gather(Panel_Container panel, MelonLogger.Instance log)
    {
        Container open = panel.m_Container;
        if (!Storage.IsYours(open))
            return;
        List<Container> here = Storage.Here();
        others = here.Where(c => c.Pointer != open.Pointer).ToList();
        if (others.Count == 0 || here.Count == others.Count)
            return;

        at = open;
        At = open.Pointer;
        ownCapacity = open.m_CapacityKG;
        guests.Clear();
        before.Clear();
        before.UnionWith(Storage.Items(open).Select(i => i.Pointer));
        foreach (Container other in others)
        {
            foreach (GearItem item in Storage.Items(other))
            {
                if (item.m_WaterSupply != null)
                    continue; // each container keeps its own water, and the game expects only one of a kind
                guests.Add((item, other)); // note its home first, so a problem halfway can still be undone
                Storage.Move(item, other, open);
            }
        }
        open.m_CapacityKG = ownCapacity + others.Sum(c => c.m_CapacityKG);

        panel.UpdateFilteredContainerList();
        panel.RefreshTables();
        titleText = $"Storage ({here.Count})";
        KeepTitle(panel);
        log.Msg($"Opened {here.Count} containers together, {guests.Count} thing(s) from the others.");
    }

    /// <summary>The game writes the container's name again after the "how many?" window.</summary>
    public void KeepTitle(Panel_Container panel)
    {
        UILabel? title = panel.m_ContainerUIComponent?.m_ContainerTitle;
        if (title != null && titleText != "" && title.text != titleText)
            title.text = titleText;
    }

    public void PutBack(MelonLogger.Instance log)
    {
        Container? from = at;
        List<(GearItem item, Container home)> back = guests.ToList();
        List<Container> spare = others.ToList();
        HashSet<IntPtr> known = guests.Select(g => g.item).Where(i => i != null).Select(i => i.Pointer).Concat(before).ToHashSet();
        Forget();
        if (from == null)
            return;

        from.m_CapacityKG = ownCapacity;
        HashSet<IntPtr> still = Storage.Items(from).Select(i => i.Pointer).ToHashSet();
        int moved = 0;
        foreach ((GearItem item, Container home) in back)
        {
            if (item == null || home == null || !still.Contains(item.Pointer))
                continue; // you took it, or it joined another pile
            try
            {
                Storage.Move(item, from, home);
                moved++;
            }
            catch (Exception ex)
            {
                log.Warning($"Something stays in the container you opened: {ex.Message}");
            }
        }

        int spread = Spread(from, spare, known, log);

        // piles that grew can still be more than this one holds: the rest goes where there's room
        foreach (GearItem item in Storage.Items(from).OrderByDescending(i => i.GetItemWeightKG()))
        {
            if (from.GetTotalWeightKG() <= ownCapacity + 0.01f)
                break;
            if (item.m_WaterSupply != null)
                continue;
            Container? room = spare.FirstOrDefault(c => c != null && c.GetTotalWeightKG() + item.GetItemWeightKG() <= c.m_CapacityKG);
            if (room != null)
                Storage.Move(item, from, room);
        }
        log.Msg($"Closed the storage, {moved} thing(s) back in place, {spread} new one(s) spread.");
    }

    /// <summary>Some copies are called "GEAR_Gut(Clone)".</summary>
    private static string Kind(GearItem item) => (item.name ?? "").Split('(', ' ')[0];

    /// <summary>New things go to the container with more of the same, or else to the emptiest one.</summary>
    private static int Spread(Container from, List<Container> spare, HashSet<IntPtr> known, MelonLogger.Instance log)
    {
        List<Container> boxes = spare.Where(c => c != null).Prepend(from).ToList();
        List<HashSet<string>> kinds = boxes.Select(c => Storage.Items(c).Where(i => c.Pointer != from.Pointer || known.Contains(i.Pointer)).Select(i => Kind(i)).ToHashSet()).ToList();
        List<GearItem> added = Storage.Items(from).Where(i => !known.Contains(i.Pointer) && i.m_WaterSupply == null).OrderByDescending(i => i.GetItemWeightKG()).ToList();
        float[] used = boxes.Select(c => c.GetTotalWeightKG()).ToArray();
        used[0] -= added.Sum(i => i.GetItemWeightKG());
        int count = 0;
        foreach (GearItem item in added)
        {
            float kg = item.GetItemWeightKG();
            int box = Sharing.Choose(kg, boxes.Select((c, i) => (used[i], c.m_CapacityKG, kinds[i].Contains(Kind(item)))).ToList());
            if (box < 0)
                box = 0; // too much for any of them: it stays where you put it
            try
            {
                if (box > 0)
                {
                    Storage.Move(item, from, boxes[box]);
                    count++;
                }
                used[box] += kg;
                kinds[box].Add(Kind(item));
            }
            catch (Exception ex)
            {
                log.Warning($"Something stays in the container you opened: {ex.Message}");
            }
        }
        return count;
    }
}

/// <summary>Containers that collect supplies for someone, and which goal each of them counts for.</summary>
internal static class Supplies
{
    private static readonly (string container, string[] goals, bool food)[] Known =
    {
        ("milton_pantry", new[] { "01GMSupplies02", "side_GMExtraSupplies_food" }, true),
        ("milton_woodBin", new[] { "01GMFuel", "side_GMExtraSupplies_fuel" }, false),
    };

    /// <summary>The open goal this container collects for, or null.</summary>
    public static StoryMissionObjective? Find(Container c, out bool food)
    {
        food = false;
        string id = c.m_MissionObject != null ? c.m_MissionObject.m_Id ?? "" : "";
        if (id == "" || !InterfaceManager.TryGetPanel(out Panel_MissionsStory missions) || missions == null)
            return null;
        foreach ((string container, string[] goals, bool isFood) in Known)
        {
            if (container != id)
                continue;
            food = isFood;
            foreach (string goal in goals)
            {
                StoryMissionObjective? found = missions.GetObjective(goal);
                if (found != null && !found.completed)
                    return found;
            }
        }
        return null;
    }
}

/// <summary>Where a thing is now: in a container, or on you when there is none.</summary>
internal sealed record Place(GearItem Item, Container? From);

/// <summary>Works out and hands over the best set for a goal, after asking.</summary>
internal sealed class Giving
{
    private Panel_Confirmation.CallbackDelegate? yes; // kept here, or it's cleaned up before you answer
    private bool agreed;
    private IntPtr askedAt;

    private readonly AutofillButton button = new();
    private float nextCount;

    public void Forget()
    {
        agreed = false;
        askedAt = IntPtr.Zero;
        button.Remove();
    }

    public void Begin(Panel_Container panel, KeyCode key, MelonLogger.Instance log)
    {
        Container open = panel.m_Container;
        if (Supplies.Find(open, out bool food) is not { } goal || !Need(open, goal, food, out _, out _))
            return;
        ShowCount(panel, open, food);
        if (button.Add(panel, log))
            return;
        if (key != KeyCode.None)
            HUDMessage.AddMessage($"Press {key} to fill it", 5f, false, true);
    }

    public void Update(Panel_Container panel, KeyCode key, MelonLogger.Instance log)
    {
        Container open = panel.m_Container;
        if (agreed)
        {
            bool same = askedAt == open.Pointer;
            agreed = false;
            askedAt = IntPtr.Zero;
            if (same)
                Ask(panel, open, false, log);
            if (Supplies.Find(open, out bool food) is not { } goal || !Need(open, goal, food, out _, out _))
                button.Remove();
            return;
        }
        if (Time.unscaledTime >= nextCount)
        {
            nextCount = Time.unscaledTime + 0.3f;
            if (Supplies.Find(open, out bool counted) != null)
                ShowCount(panel, open, counted);
        }
        if (IsAsking())
            return;
        if (button.IsClicked(panel) || (key != KeyCode.None && Input.GetKeyDown(key)))
            Ask(panel, open, true, log);
    }

    /// <summary>The count so far in the container's own title, because the game shows none for a second delivery.</summary>
    private static void ShowCount(Panel_Container panel, Container open, bool food)
    {
        UILabel? title = panel.m_ContainerUIComponent?.m_ContainerTitle;
        if (title == null || Supplies.Find(open, out _) is not { } goal || !goal.TryGetCurrentAndRequired(out _, out float required))
            return;
        string text = food ? Text($"{open.GetTotalCalories():#,0} / {required:#,0} cal") : Text($"{open.GetHoursFuel():0.#} / {required:0} h of fuel");
        if (title.text != text)
            title.text = text;
    }

    /// <summary>Numbers always as 1,234.5: the game's font may lack the separators of other languages.</summary>
    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    public static bool IsAsking() =>
        (InterfaceManager.TryGetPanel(out Panel_Confirmation box) && box != null && box.IsEnabled())
        || (InterfaceManager.TryGetPanel(out Panel_PickUnits units) && units != null && units.IsEnabled());

    private static bool Need(Container open, StoryMissionObjective goal, bool food, out float need, out float required)
    {
        need = required = 0f;
        if (!goal.TryGetCurrentAndRequired(out _, out required) || required <= 0f)
            return false;
        need = required - (food ? open.GetTotalCalories() : open.GetHoursFuel());
        return need > 0f;
    }

    /// <summary>Plan it, then either ask or, once agreed, do it. Planning again means the answer can't be out of date.</summary>
    private void Ask(Panel_Container panel, Container open, bool onlyAsk, MelonLogger.Instance log)
    {
        if (Supplies.Find(open, out bool food) is not { } goal || !Need(open, goal, food, out float need, out float required))
            return;

        List<Offer> offers = Collect(open, food);
        int[]? give = GivePlan.Choose(offers, need, food ? 1f : 0.01f);
        if (give == null)
        {
            HUDMessage.AddMessage(food ? "Not enough calories" : "Not enough fuel", 5f, false, true);
            return;
        }

        float total = offers.Select((o, i) => o.Amount * give[i]).Sum();
        if (onlyAsk)
        {
            string question = $"Give {GivePlan.List(offers, give)}?\n\n"
                + (food ? Text($"{total:#,0} calories, {need:#,0} needed") : Text($"{total:0.#} hours, {need:0.#} needed")) + ". You can't take it back.";
            if (!InterfaceManager.TryGetPanel(out Panel_Confirmation box) || box == null)
                return;
            askedAt = open.Pointer;
            yes = new Action(() => agreed = true);
            box.ShowConfirmPanel(question, "GAMEPLAY_Yes", "GAMEPLAY_No", yes, null);
            UILabel? text = box.m_CurrentGroup?.m_MessageLabel;
            if (text != null && text.text != question)
                text.text = question;
            return;
        }

        int pieces = 0;
        for (int i = 0; i < offers.Count; i++)
        {
            if (give[i] <= 0 || offers[i].Source is not Place place)
                continue;
            Hand(place.Item, place.From, open, give[i], offers[i].Pieces);
            pieces += give[i];
        }
        panel.UpdateFilteredInventoryList();
        panel.UpdateFilteredContainerList();
        panel.RefreshTables();
        panel.RequestObjectiveUpdate();
        string done = food ? Text($"{open.GetTotalCalories():#,0} of {required:#,0} calories") : Text($"{open.GetHoursFuel():0.#} of {required:0} hours");
        HUDMessage.AddMessage($"Given: {done}", 5f, false, true);
        log.Msg($"Gave {pieces} thing(s): {done}.");
    }

    private static void Hand(GearItem item, Container? from, Container to, int count, int pieces)
    {
        if (count < pieces)
        {
            // part of a pile: the game makes a new pile of that size, and the old one gets smaller
            GameObject? part = item.InstantiateStackable(count);
            GearItem? split = part != null ? part.GetComponent<GearItem>() : null;
            if (split == null)
                return;
            item.m_StackableItem.m_Units -= count;
            split.m_BeenInPlayerInventory = true;
            split.m_HasBeenOwnedByPlayer = true;
            to.AddGear(split);
        }
        else if (from != null)
        {
            Storage.Move(item, from, to);
        }
        else
        {
            GameManager.GetInventoryComponent().RemoveGear(item.gameObject, true);
            to.AddGear(item);
        }
    }

    /// <summary>Everything you could give: what you carry, and at home also what's in your storage.</summary>
    private static List<Offer> Collect(Container open, bool food)
    {
        List<Offer> offers = new();
        Inventory carried = GameManager.GetInventoryComponent();
        for (int i = 0; i < carried.m_Items.Count; i++)
            Add(carried.m_Items[i].m_GearItem, null);
        foreach (Container c in Storage.Here())
        {
            if (c.Pointer != open.Pointer)
                Storage.Items(c).ForEach(item => Add(item, c));
        }
        return offers;

        void Add(GearItem? item, Container? from)
        {
            if (item == null || !(food ? IsSpareFood(item) : IsSpareFuel(item)))
                return;
            int pieces = item.m_StackableItem != null ? Math.Max(1, item.m_StackableItem.m_Units) : 1;
            float condition = item.GetNormalizedCondition(), kg = item.GetSingleItemWeightKG();
            float amount, loss;
            if (food)
            {
                amount = item.m_FoodItem.m_CaloriesRemaining;
                loss = GivePlan.FoodLoss(amount, kg, condition);
            }
            else
            {
                FuelSourceItem fuel = item.m_FuelSourceItem;
                amount = AtHome.PlainBurnTime(fuel, condition);
                loss = GivePlan.FuelLoss(amount, kg, fuel.m_IsTinder, fuel.m_HeatIncrease);
            }
            if (amount > 0f)
                offers.Add(new Offer(item.m_DisplayName ?? "item", amount, loss, pieces, new Place(item, from)));
        }
    }

    /// <summary>Not raw meat, which is better cooked first, and nothing that also heals or wakes you up.</summary>
    private static bool IsSpareFood(GearItem item) =>
        item.m_FoodItem != null && !item.m_FoodItem.m_IsRawMeat && item.m_FirstAidItem == null && item.m_EnergyBoost == null
        && item.m_FatigueBuff == null && item.m_FreezingBuff == null && item.m_FuelSourceItem == null;

    /// <summary>Only plain fuel: no torches, unread skill books, notes or lamp fuel.</summary>
    private static bool IsSpareFuel(GearItem item) =>
        item.m_FuelSourceItem != null && item.m_TorchItem == null && item.m_FlareItem == null && item.m_ResearchItem == null
        && item.m_NarrativeCollectibleItem == null && item.m_FireStarterItem == null && item.m_MissionObject == null;
}

/// <summary>"Autofill" or "Quick Stack", below the container's side of the screen. Drawn with copies of the game's own button parts.</summary>
internal sealed class AutofillButton
{
    private readonly string words;
    private readonly Vector3 Spot;

    /// <summary>The free strip under "Move all to inventory" is at 305, in the screen's own units; others line up to its left.</summary>
    public AutofillButton(string words = "Autofill", float x = 305f)
    {
        this.words = words;
        Spot = new Vector3(x, -288f, 0f);
    }

    private const float HalfWidth = 63f, HalfHeight = 15f; // the shape of the game's own button picture
    private const float MistWidth = 173f, MistHeight = 67f, FillWidth = 138f;
    private const float Dim = 0.47f, FadeTime = 0.2f;

    private GameObject? root;
    private UILabel? label;
    private UITexture? fill, mistLit;
    private float lit;

    public void Remove()
    {
        if (root != null)
            UnityEngine.Object.Destroy(root);
        root = null;
        label = null;
        fill = mistLit = null;
        lit = 0f;
    }

    public bool Add(Panel_Container panel, MelonLogger.Instance log)
    {
        Remove();
        UILabel? textModel = null;
        UISprite? frameModel = null;
        if (panel.m_MoveAllToContainerButtons == null)
            return false;
        foreach (UIButton? b in panel.m_MoveAllToContainerButtons)
        {
            if (b == null)
                continue;
            textModel ??= b.GetComponentInChildren<UILabel>(true);
            foreach (UISprite part in b.GetComponentsInChildren<UISprite>(true))
            {
                if (part.gameObject.name == "Background")
                    frameModel = part;
            }
        }
        if (textModel == null || (textModel.bitmapFont == null && textModel.trueTypeFont == null))
            return false;

        root = NGUITools.AddChild(panel.gameObject);
        try
        {
            root.name = "HomeStorageAutofill";
            root.SetActive(false); // finish it first: a half-made part stops the game from drawing the whole menu
            root.transform.localPosition = Spot;
            if (frameModel != null)
            {
                UISprite frame = Copy(frameModel);
                frame.SetDimensions((int)(HalfWidth * 2f), (int)(HalfHeight * 2f));
                frame.color = new Color(0f, 0f, 0f, 0.45f);
                frame.depth = 11;
                AddMist(root, log);
            }
            UILabel text = Copy(textModel);
            text.SetDimensions((int)(HalfWidth * 2f), 24);
            text.alignment = NGUIText.Alignment.Center; // the game's own label next to an arrow is set to one side
            text.color = new Color(0.98f, 0.98f, 0.98f, Dim);
            text.depth = 20;
            text.text = words;
            text.transform.localPosition = new Vector3(0f, -0.11f * text.fontSize, 0f); // the game's letters sit too high
            root.SetActive(true);
            text.ProcessText(); // the step that fails when a text is incomplete
            if (text.printedSize.x <= 0f)
                throw new InvalidOperationException("The button's text came out empty.");
            label = text;
            return true;
        }
        catch (Exception ex)
        {
            log.Warning($"No {words} button, the key still works: {ex.Message}");
            UnityEngine.Object.DestroyImmediate(root);
            Remove();
            return false;
        }
    }

    /// <summary>The mist around the game's own menu buttons. Without it the button still works.</summary>
    private void AddMist(GameObject holder, MelonLogger.Instance log)
    {
        try
        {
            UIAtlas? sheet = Frost.FindSheet();
            Shader? shader = sheet != null ? sheet.spriteMaterial.shader : null;
            if (sheet == null || shader == null)
                return;
            fill = Frost.Piece(holder, sheet, shader, "menuButtonCenter_fill", 12, new Color(1f, 1f, 1f, 0f), 0, 0, FillWidth, HalfHeight * 2f);
            Frost.Piece(holder, sheet, shader, "menuButtonCenter_outer", 13, Color.white, 0, 0, MistWidth, MistHeight);
            mistLit = Frost.Piece(holder, sheet, shader, "menuButtonCenter_outer", 14, new Color(1f, 1f, 1f, 0f), 0, 0, MistWidth, MistHeight);
        }
        catch (Exception ex)
        {
            log.Warning($"The autofill button has no mist: {ex.Message}");
        }
    }

    private T Copy<T>(T model) where T : UIWidget
    {
        GameObject copy = NGUITools.AddChild(root, model.gameObject);
        copy.transform.localPosition = Vector3.zero;
        copy.transform.localScale = new Vector3(1f, 1f, 1f);
        T widget = copy.GetComponent<T>();
        foreach (MonoBehaviour other in copy.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (other != null && other.Pointer != widget.Pointer)
                UnityEngine.Object.DestroyImmediate(other); // nothing else may move, translate or click it
        }
        widget.SetAnchor((Transform?)null);
        widget.pivot = UIWidget.Pivot.Center;
        copy.SetActive(true);
        return widget;
    }

    public void Say(string text)
    {
        if (label != null && label.text != text)
            label.text = text;
    }

    public bool IsClicked(Panel_Container panel)
    {
        if (root == null || label == null)
            return false;
        Camera? eye = NGUITools.FindCameraForLayer(root.layer);
        if (eye == null)
            return false;
        Vector3 at = panel.transform.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition));
        bool over = Math.Abs(at.x - Spot.x) <= HalfWidth && Math.Abs(at.y - Spot.y) <= HalfHeight;
        float now = Mathf.MoveTowards(lit, over ? 1f : 0f, Time.unscaledDeltaTime / FadeTime);
        if (now != lit)
        {
            lit = now;
            label.color = new Color(0.98f, 0.98f, 0.98f, Mathf.Lerp(Dim, 1f, lit));
            if (fill != null)
                fill.color = new Color(1f, 1f, 1f, 0.16f * lit);
            if (mistLit != null)
                mistLit.color = new Color(1f, 1f, 1f, lit);
        }
        return over && Input.GetMouseButtonDown(0);
    }
}
