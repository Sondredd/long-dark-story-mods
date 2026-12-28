using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;

namespace ItemOutlines;

/// <summary>
/// More ways to sort the backpack and the storage screen, next to the game's own A-Z, condition and weight: by rarity,
/// by calories, by calories per kg, and "eat first", which puts food first that is rich in calories and going bad.
///
/// The game finds out what to sort by from the name of the button that was clicked, and remembers per name whether the
/// order is turned around. So each new sort is a copy of one of the game's buttons with a name of its own. For a name
/// the game doesn't know it leaves the list as it is, and the list is put in order here right after.
/// The game only remembers the chosen sort while it runs. Nothing of this gets into a save.
/// </summary>
internal static class Sorts
{
    public sealed class Sort
    {
        public SortKind Kind;
        /// <summary>The button is called Button_ and this, and the game makes GAMEPLAY_ and this of it.</summary>
        public string Id = "";
        public string Title = "";
        public string ButtonName => "Button_" + Id;
        public string SortName => "GAMEPLAY_" + Id;
    }

    public static readonly Sort[] All =
    {
        new() { Kind = SortKind.Rarity, Id = "SortScavRarity", Title = "Rarity" },
        new() { Kind = SortKind.Calories, Id = "SortScavCalories", Title = "Calories" },
        new() { Kind = SortKind.CaloriesPerKg, Id = "SortScavCaloriesPerKg", Title = "Calories per kg" },
        new() { Kind = SortKind.EatFirst, Id = "SortScavEatFirst", Title = "Eat first: rich food going bad" },
    };

    private const string Mine = "GAMEPLAY_SortScav";

    // how much fresh food counts less than food that is about to go bad, in "eat first"
    private const float FreshFoodCounts = 0.25f;

    private static MelonLogger.Instance log = null!;
    private static bool stopped;
    private static bool on = true; // the setting, which can change while the game runs
    private static readonly Row packRow = new(), storageRow = new();
    private static readonly List<Entry> entries = new();
    private static readonly List<IntPtr> before = new();
    private static readonly Order order = new();
    private static int notes = 6;

    public static void Init(HarmonyLib.Harmony harmony, MelonLogger.Instance to)
    {
        log = to;
        try
        {
            After(harmony, typeof(Panel_Inventory), nameof(Panel_Inventory.UpdateFilteredInventoryList), nameof(AfterPack));
            After(harmony, typeof(Panel_Container), nameof(Panel_Container.UpdateFilteredInventoryList), nameof(AfterStoragePack));
            After(harmony, typeof(Panel_Container), nameof(Panel_Container.UpdateFilteredContainerList), nameof(AfterStorage));
        }
        catch (Exception ex)
        {
            stopped = true;
            log.Error($"No new sorts: {ex}");
        }
    }

    private static void After(HarmonyLib.Harmony harmony, Type type, string method, string mine)
    {
        harmony.Patch(AccessTools.Method(type, method) ?? throw new MissingMethodException(type.Name, method), postfix: new HarmonyMethod(AccessTools.Method(typeof(Sorts), mine)));
    }

    /// <summary>What the tile and the name of an item show: 0 nothing, 1 to 5 common to legendary, 6 a quest item or key.</summary>
    public static int MarkOf(GearItem item)
    {
        // An item with a rarity of its own keeps it, also while the story has a use for it: in a list you want to
        // know how good it is. The quest colour is for keys and other things that only the story gives a meaning.
        int tier = TierColors.TierOf(item);
        return tier > 0 ? tier : Rarity.Of(item) == Rank.Quest ? 6 : 0;
    }


    /*
    ** Putting a list in order
    */
    private static void AfterPack(Panel_Inventory __instance)
    {
        if (stopped || !on)
            return;
        try
        {
            Arrange(__instance.m_SortName, __instance.m_SortFlipDictionary, __instance.m_FilteredInventoryList);
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    private static void AfterStoragePack(Panel_Container __instance)
    {
        if (stopped || !on)
            return;
        try
        {
            Arrange(__instance.m_InventorySortName, __instance.m_SortFlipDictionary, __instance.m_FilteredInventoryList);
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    private static void AfterStorage(Panel_Container __instance)
    {
        if (stopped || !on)
            return;
        try
        {
            Arrange(__instance.m_InventorySortName, __instance.m_SortFlipDictionary, __instance.m_FilteredContainerList);
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    private static Sort? Find(string? sortName)
    {
        if (sortName == null || !sortName.StartsWith(Mine, StringComparison.Ordinal))
            return null;
        foreach (Sort sort in All)
        {
            if (sort.SortName == sortName)
                return sort;
        }
        return null;
    }

    private struct Entry
    {
        public GearItem Item;
        public IntPtr Pointer;
        /// <summary>Lower groups come first, whichever way the order is turned.</summary>
        public int Group;
        public float Score;
        public string Name;
        public float Condition;
    }

    private sealed class Order : IComparer<Entry>
    {
        public bool Flipped;

        public int Compare(Entry a, Entry b)
        {
            if (a.Group != b.Group)
                return a.Group.CompareTo(b.Group);
            if (a.Score != b.Score)
                return Flipped ? a.Score.CompareTo(b.Score) : b.Score.CompareTo(a.Score);
            int byName = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (byName != 0)
                return byName;
            if (a.Condition != b.Condition)
                return a.Condition.CompareTo(b.Condition);
            return a.Pointer.ToInt64().CompareTo(b.Pointer.ToInt64()); // always the same order, so nothing hops around
        }
    }

    /// <summary>The game has just filled this list. Each thing is looked at once, then the list is put in order.</summary>
    private static void Arrange(string? sortName, Il2CppSystem.Collections.Generic.Dictionary<string, bool>? flips, Il2CppSystem.Collections.Generic.List<GearItem>? list)
    {
        Sort? sort = Find(sortName);
        if (sort == null || list == null)
            return;
        int count = list.Count;
        if (count < 2)
            return;

        entries.Clear();
        before.Clear();
        for (int i = 0; i < count; i++)
        {
            GearItem item = list[i];
            before.Add(item != null ? item.Pointer : IntPtr.Zero);
            entries.Add(item != null ? Describe(item, sort.Kind) : new Entry { Group = 9, Name = "" });
        }
        order.Flipped = flips != null && flips.ContainsKey(sortName!) && flips[sortName!];
        entries.Sort(order);
        for (int i = 0; i < count; i++)
        {
            if (entries[i].Pointer != before[i])
                list[i] = entries[i].Item;
        }
        if (notes > 0)
        {
            notes--;
            log.Msg($"Sorted {count} things by {sort.Id.Substring(8)}{(order.Flipped ? ", turned around" : "")}. First: {entries[0].Name}.");
        }
        entries.Clear();
    }

    private static Entry Describe(GearItem item, SortKind kind)
    {
        Entry entry = new() { Item = item, Pointer = item.Pointer, Name = item.GetBasicDisplayNameForInventoryInterfaces() ?? "" };
        if (kind == SortKind.Rarity)
        {
            entry.Score = MarkOf(item);
            return entry;
        }

        FoodItem? food = item.m_FoodItem;
        if (food == null)
        {
            entry.Group = 2; // what isn't food comes after the food
            return entry;
        }
        float calories = Math.Max(0f, food.m_CaloriesRemaining);
        StackableItem? stack = item.m_StackableItem;
        if (stack != null)
            calories *= Math.Max(1, stack.m_Units);
        entry.Condition = item.GetNormalizedCondition();
        if (kind == SortKind.Calories)
        {
            entry.Score = calories;
            return entry;
        }

        float kg = item.GetItemWeightKG();
        float perKg = kg > 0.0005f ? calories / kg : 0f;
        if (kind == SortKind.CaloriesPerKg)
        {
            entry.Score = perKg;
            return entry;
        }

        // eat first: rich food counts most when it's about to go bad. Ruined food comes after all other food.
        if (item.IsWornOut())
            entry.Group = 1;
        entry.Score = perKg * (1f - (1f - FreshFoodCounts) * Calc.Clamp01(entry.Condition));
        return entry;
    }


    /*
    ** The buttons
    */
    /// <summary>Call every frame. Adds the buttons to a screen when it's open and keeps them working.</summary>
    public static void Tick(bool wanted)
    {
        if (stopped)
            return;
        if (!wanted)
        {
            if (on)
            {
                on = false;
                TakeAway(); // the game's own three buttons again
            }
            return;
        }
        on = true;
        try
        {
            Panel_Inventory? pack = TierColors.OpenPack();
            if (pack != null)
                packRow.Keep(pack, false, pack.m_SortLabel, pack.m_SortFlipDictionary, pack.m_SortButtons, pack.m_SelectedSortButton, pack.m_SortName, made => pack.m_SortButtons = made, button => pack.OnSortChange(button));
            Panel_Container? storage = TierColors.OpenStorage();
            if (storage != null)
                storageRow.Keep(storage, true, storage.m_SortLabel, storage.m_SortFlipDictionary, storage.m_SortButtons, storage.m_SelectedSortButton, storage.m_InventorySortName, made => storage.m_SortButtons = made, button => storage.OnSortInventoryChange(button));
            if (pack != null || storage != null)
                SortLooks.Tick();
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    /// <summary>The sort buttons of one screen.</summary>
    private sealed class Row
    {
        private IntPtr panel, flipsSeen;
        private readonly UIButton?[] mine = new UIButton?[All.Length];
        private readonly IntPtr[] objects = new IntPtr[All.Length];
        private bool ownClicks;
        private IntPtr pressed;
        private Action<UIButton>? click;
        private UILabel? title;
        private Sort? shown;
        private bool shownOnce;

        public void Keep(MonoBehaviour host, bool storage, GameObject? sortLabel, Il2CppSystem.Collections.Generic.Dictionary<string, bool>? flips, Il2CppReferenceArray<UIButton>? buttons, UIButton? chosen,
            string? sortName, Action<Il2CppReferenceArray<UIButton>> set, Action<UIButton> onClick)
        {
            if (flips == null || buttons == null)
                return;
            click = onClick;
            if (flips.Pointer != flipsSeen)
            {
                // the game throws an error for a sort it has no entry for, so these come before any button
                foreach (Sort sort in All)
                {
                    if (!flips.ContainsKey(sort.SortName))
                        flips[sort.SortName] = false;
                }
                flipsSeen = flips.Pointer;
            }
            if (host.Pointer != panel || mine[0] == null)
            {
                Build(host, storage, buttons, chosen, set);
                panel = host.Pointer;
                title = sortLabel != null ? sortLabel.GetComponent<UILabel>() ?? sortLabel.GetComponentInChildren<UILabel>(true) : null;
                shownOnce = false;
            }

            GameObject? under = UICamera.hoveredObject;
            IntPtr over = under != null ? under.Pointer : IntPtr.Zero;
            if (ownClicks)
                FollowClicks(over);

            // the name of the sort under the mouse, or else of the chosen one
            Sort? now = null;
            for (int i = 0; i < All.Length; i++)
            {
                if (over != IntPtr.Zero && over == objects[i])
                    now = All[i];
            }
            now ??= Find(sortName);
            if (!shownOnce || !ReferenceEquals(now, shown))
            {
                if (title != null)
                    SortLooks.Show(title, now?.Title);
                shown = now;
                shownOnce = true;
            }
        }

        private void Build(MonoBehaviour host, bool storage, Il2CppReferenceArray<UIButton> buttons, UIButton? chosen, Action<Il2CppReferenceArray<UIButton>> set)
        {
            // one of the game's two picture buttons, and not the chosen one, which looks different
            UIButton? model = null;
            int found = 0;
            foreach (UIButton button in buttons)
            {
                if (button == null)
                    continue;
                string name = button.name;
                int index = Array.FindIndex(All, s => s.ButtonName == name);
                if (index >= 0)
                {
                    mine[index] = button; // still there from before
                    objects[index] = button.gameObject.Pointer;
                    found++;
                }
                else if (button.GetComponent<UISprite>() != null && (model == null || (chosen != null && model.Pointer == chosen.Pointer)))
                    model = button;
            }
            if (found == All.Length)
                return;
            if (model == null || model.transform.parent == null)
                throw new InvalidOperationException("The screen has no sort button to copy.");

            GameObject holder = model.transform.parent.gameObject;
            Vector3 place = model.transform.localPosition;
            Color resting = model.defaultColor;
            int wired = 0;
            for (int i = 0; i < All.Length; i++)
            {
                if (mine[i] != null)
                    continue;
                GameObject copy = NGUITools.AddChild(holder, model.gameObject);
                copy.name = All[i].ButtonName;
                UIButton button = copy.GetComponent<UIButton>();
                if (!SortLooks.Dress(button, All[i].Kind))
                {
                    UnityEngine.Object.Destroy(copy);
                    throw new InvalidOperationException($"The game has no picture for the sort button {All[i].Id}.");
                }
                copy.transform.localPosition = new Vector3(SortLooks.X(All[i].Kind, storage), place.y, place.z);
                button.defaultColor = resting; // the copy may have been made while the mouse was on the original
                if (Rewire(button))
                    wired++;
                mine[i] = button;
                objects[i] = copy.Pointer;
            }
            ownClicks = wired < All.Length - found;
            if (ownClicks)
            {
                foreach (UIButton? button in mine)
                    button?.onClick?.Clear();
            }

            // the key that steps through the sorts goes through this list
            Il2CppReferenceArray<UIButton> all = new((long)(buttons.Length + All.Length - found)); // long: an int would be taken for a memory address
            int next = 0;
            foreach (UIButton button in buttons)
                all[next++] = button;
            for (int i = 0; i < All.Length; i++)
            {
                bool listed = false;
                foreach (UIButton button in buttons)
                    listed |= button != null && button.Pointer == mine[i]!.Pointer;
                if (!listed)
                    all[next++] = mine[i]!;
            }
            set(all);
            log.Msg($"Sorting: {All.Length} more sort buttons on the {host.GetIl2CppType().Name}{(ownClicks ? ", with clicks of my own" : "")}.");
        }

        /// <summary>
        /// A click tells the screen which button it was. In the copy that has to be the copy itself.
        /// Returns false if the button doesn't do that, and then clicks are followed here.
        /// </summary>
        private static bool Rewire(UIButton button)
        {
            var clicks = button.onClick;
            if (clicks == null)
                return false;
            bool done = false;
            for (int i = 0; i < clicks.Count; i++)
            {
                EventDelegate call = clicks[i];
                Il2CppReferenceArray<EventDelegate.Parameter>? given = call?.mParameters;
                if (given == null || call!.mTarget == null)
                    continue;
                foreach (EventDelegate.Parameter one in given)
                {
                    if (one == null || one.obj == null || one.obj.TryCast<UIButton>() == null)
                        continue;
                    one.obj = button;
                    done = true;
                }
            }
            return done;
        }

        private void FollowClicks(IntPtr over)
        {
            if (Input.GetMouseButtonDown(0))
                pressed = Array.IndexOf(objects, over) >= 0 ? over : IntPtr.Zero;
            if (!Input.GetMouseButtonUp(0))
                return;
            int index = pressed != IntPtr.Zero && pressed == over ? Array.IndexOf(objects, over) : -1;
            pressed = IntPtr.Zero;
            if (index >= 0 && mine[index] != null)
                click?.Invoke(mine[index]!);
        }

        /// <summary>Take the buttons away again and leave the screen as the game made it.</summary>
        public void Remove(Il2CppReferenceArray<UIButton>? buttons, UIButton? first, string? sortName, Action<Il2CppReferenceArray<UIButton>> set, Action<UIButton> onClick)
        {
            if (buttons == null || mine[0] == null)
                return;
            if (Find(sortName) != null && first != null)
                onClick(first);
            List<UIButton> kept = new();
            foreach (UIButton button in buttons)
            {
                if (button != null && Array.IndexOf(objects, button.gameObject.Pointer) < 0)
                    kept.Add(button);
            }
            Il2CppReferenceArray<UIButton> own = new((long)kept.Count);
            for (int i = 0; i < kept.Count; i++)
                own[i] = kept[i];
            set(own);
            if (title != null)
                SortLooks.Show(title, null);
            for (int i = 0; i < mine.Length; i++)
            {
                if (mine[i] != null)
                    UnityEngine.Object.Destroy(mine[i]!.gameObject);
                mine[i] = null;
                objects[i] = IntPtr.Zero;
            }
        }
    }

    private static void Stop(Exception ex)
    {
        stopped = true;
        log.Error($"The new sorts are off until the next launch after an unexpected problem: {ex}");
        TakeAway();
    }

    /// <summary>Leaves both screens as the game made them. The buttons come back when a screen is kept again.</summary>
    private static void TakeAway()
    {
        try
        {
            if (InterfaceManager.TryGetPanel(out Panel_Inventory pack) && pack != null)
                packRow.Remove(pack.m_SortButtons, pack.m_DefaultSortButton, pack.m_SortName, made => pack.m_SortButtons = made, button => pack.OnSortChange(button));
            if (InterfaceManager.TryGetPanel(out Panel_Container storage) && storage != null)
                storageRow.Remove(storage.m_SortButtons, storage.m_DefaultSortButton, storage.m_InventorySortName, made => storage.m_SortButtons = made, button => storage.OnSortInventoryChange(button));
        }
        catch (Exception cleanupError)
        {
            log.Error($"Couldn't clean up: {cleanupError.Message}");
        }
    }
}
