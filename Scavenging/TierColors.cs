using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace ItemOutlines;

/// <summary>
/// Shows how good an item is: its name gets the colour of its rarity in the pack, in containers, in the clothing
/// screen, when you look at an item and when you pick it up to inspect it (the game's other screens are in ScreenNames), and its tile in the pack and in containers
/// gets a quiet mark. Names keep the game's own texts and get the game's own colour back after.
/// Call Init once and Tick every frame, best from OnLateUpdate so the game has set its own colours first.
/// </summary>
internal static class TierColors
{
    private static Dictionary<string, int> items = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> stopped = new();
    private static readonly Tinted lookName = new(), inspectName = new(), packName = new(), containerName = new(), clothingName = new();
    private static readonly Grid pack = new(), containerSide = new(), containerPack = new();

    private static readonly Window<Panel_HUD> screen = new();
    private static readonly Window<Panel_Inventory> packPanel = new();
    private static readonly Window<Panel_Container> containerPanel = new();
    private static readonly Window<Panel_Clothing> clothingPanel = new();
    private static readonly Window<Panel_GearSelect> pickerPanel = new();
    private static bool pickerLines;

    /// <summary>Set to hear once about a part that was switched off after a problem.</summary>
    public static Action<string>? Log;

    /// <summary>Colours on names.</summary>
    public static bool Enabled = true;
    /// <summary>The rarity line on tiles, and names on the crafting and other screens. Each can be switched by itself.</summary>
    public static bool TileLines = true, OtherScreens = true;

    public static void Init(Dictionary<string, int> tiers)
    {
        items = new Dictionary<string, int>(tiers, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The menu colours of the style guide, muted to sit next to the game's off-white. 0 or anything unknown is the off-white itself.</summary>
    public static Color Of(int tier) => tier switch
    {
        1 => new Color(0.612f, 0.569f, 0.518f),
        2 => new Color(0.561f, 0.647f, 0.506f),
        3 => new Color(0.518f, 0.639f, 0.741f),
        4 => new Color(0.671f, 0.561f, 0.741f),
        5 => new Color(0.847f, 0.710f, 0.400f),
        6 => new Color(0.663f, 0.796f, 0.722f), // a quest item or key
        _ => new Color(0.93f, 0.92f, 0.89f),
    };

    public static int TierOf(GearItem? item)
    {
        if (item == null)
            return 0;
        string name = item.name ?? "";
        int end = name.IndexOfAny(new[] { '(', ' ' }); // "GEAR_Knife(Clone)", "GEAR_Knife (1)"
        if (end > 0)
            name = name.Substring(0, end);
        if (!items.TryGetValue(name, out int found))
            items.TryGetValue(name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'), out found); // copies like GEAR_HomeMadeSoup2
        return found;
    }

    public static void Tick()
    {
        if (items.Count == 0)
            return;
        Try("name you look at", LookedAt);
        Try("inspected item", Inspected);
        Try("pack", Pack);
        Try("container", InContainer);
        Try("clothing", Clothing);
        Try("picker", Picker);
        ScreenNames.Tick(OtherScreens);
    }

    private static void Try(string part, Action work)
    {
        if (stopped.Contains(part))
            return;
        try
        {
            work();
        }
        catch (Exception ex)
        {
            stopped.Add(part);
            Log?.Invoke($"Item colours: '{part}' is off until the next launch: {ex.Message}");
        }
    }

    /// <summary>The backpack screen if it's open.</summary>
    public static Panel_Inventory? OpenPack()
    {
        Panel_Inventory? panel = packPanel.Get();
        return panel != null && panel.IsEnabled() ? panel : null;
    }

    /// <summary>The storage screen if it's open.</summary>
    public static Panel_Container? OpenStorage()
    {
        Panel_Container? panel = containerPanel.Get();
        return panel != null && panel.IsEnabled() ? panel : null;
    }

    // ---- the parts ----

    private static void LookedAt()
    {
        Panel_HUD? hud = Enabled ? screen.Get() : null;
        if (hud == null)
        {
            lookName.Restore();
            return;
        }
        GameObject? under = hud.m_PreviousItemUnderCrosshairs; // the thing the text on the screen is about
        lookName.Set(hud.m_Label_ObjectName, lookName.TierFor(under), hud.m_HoverTextNormalColor); // stealing and locks keep their own colours
    }

    private static void Inspected()
    {
        PlayerManager? player = GameManager.GetPlayerManagerComponent();
        GearItem? item = Enabled && player != null && player.IsInspectModeActive() ? player.GearItemBeingInspected() : null;
        Panel_HUD? hud = item != null ? screen.Get() : null;
        if (hud == null)
            inspectName.Restore();
        else
            inspectName.Set(hud.m_InspectMode_Title, inspectName.TierFor(item), null);
    }

    private static void Pack()
    {
        Panel_Inventory? panel = Enabled || TileLines ? OpenPack() : null;
        if (panel == null)
        {
            packName.Restore();
            pack.Close(!TileLines);
            return;
        }
        if (Enabled)
            packName.Set(panel.m_ItemDescriptionPage?.m_ItemNameLabel, packName.TierFor(panel.GetCurrentlySelectedGearItem()), null);
        else
            packName.Restore();
        if (TileLines)
            pack.Tint(panel.m_TableItems);
        else
            pack.Close(true);
    }

    private static void InContainer()
    {
        Panel_Container? panel = Enabled || TileLines ? OpenStorage() : null;
        if (panel == null)
        {
            containerName.Restore();
            containerSide.Close(!TileLines);
            containerPack.Close(!TileLines);
            return;
        }
        if (Enabled)
            containerName.Set(panel.m_ItemDescriptionPage?.m_ItemNameLabel, containerName.TierFor(panel.GetCurrentlySelectedGearItem()), null);
        else
            containerName.Restore();
        ContainerUI? sides = panel.m_ContainerUIComponent;
        if (sides == null)
            return;
        if (TileLines)
        {
            containerSide.Tint(sides.m_ContainerTableItems);
            containerPack.Tint(sides.m_InventoryTableItems);
        }
        else
        {
            containerSide.Close(true);
            containerPack.Close(true);
        }
    }

    private static void Picker()
    {
        if (!TileLines)
        {
            if (pickerLines)
                PickerLines.Clear();
            pickerLines = false;
            return;
        }
        Panel_GearSelect? panel = pickerPanel.Get();
        if (panel == null || !panel.IsEnabled())
        {
            if (pickerLines)
                PickerLines.Forget();
            pickerLines = false;
            return;
        }
        pickerLines = true;
        PickerLines.Keep(panel);
    }

    private static void Clothing()
    {
        Panel_Clothing? panel = Enabled ? clothingPanel.Get() : null;
        if (panel == null || !panel.IsEnabled())
        {
            clothingName.Restore();
            return;
        }
        clothingName.Set(panel.m_ItemDescriptionPage?.m_ItemNameLabel, clothingName.TierFor(panel.GetCurrentlySelectedGearItem()), null);
    }

    private static bool Same(Color a, Color b) => Math.Abs(a.r - b.r) < 0.004f && Math.Abs(a.g - b.g) < 0.004f && Math.Abs(a.b - b.b) < 0.004f;

    /// <summary>One of the game's windows. Asking the game for it takes longer than remembering it.</summary>
    private sealed class Window<T> where T : Panel_Base
    {
        private T? panel;
        private float nextTry;

        public T? Get()
        {
            if (panel != null)
                return panel;
            float now = Time.unscaledTime;
            if (now < nextTry)
                return null;
            nextTry = now + 0.25f;
            panel = InterfaceManager.TryGetPanel(out T found) ? found : null;
            return panel;
        }
    }

    /// <summary>One text whose colour is borrowed. The see-through part always stays the game's.</summary>
    private sealed class Tinted
    {
        private UILabel? label;
        private Color own, mine;
        private bool active;
        private IntPtr last;
        private int lastTier;

        public int TierFor(GameObject? thing)
        {
            if (thing == null)
                return 0;
            if (thing.Pointer != last)
            {
                last = thing.Pointer;
                GearItem? item = thing.GetComponent<GearItem>() ?? thing.GetComponentInParent<GearItem>();
                lastTier = item != null ? Sorts.MarkOf(item) : 0;
            }
            return lastTier;
        }

        public int TierFor(GearItem? item)
        {
            if (item == null)
                return 0;
            if (item.Pointer != last)
            {
                last = item.Pointer;
                lastTier = Sorts.MarkOf(item); // the same as the line on its tile
            }
            return lastTier;
        }

        public void Set(UILabel? target, int tier, Color? onlyInsteadOf)
        {
            if (target == null || tier <= 0)
            {
                Restore();
                return;
            }
            if (label == null || label.Pointer != target.Pointer)
            {
                Restore();
                label = target;
            }
            Color now = target.color;
            if (!active || !Same(now, mine))
            {
                active = false; // the game wrote its own colour again
                if (onlyInsteadOf.HasValue && !Same(now, onlyInsteadOf.Value))
                    return;
                own = now;
            }
            Color want = Of(tier);
            if (!active || !Same(mine, want))
                target.color = new Color(want.r, want.g, want.b, now.a);
            mine = want;
            active = true;
        }

        public void Restore()
        {
            if (active && label != null)
            {
                Color now = label.color;
                if (Same(now, mine))
                    label.color = new Color(own.r, own.g, own.b, now.a);
            }
            active = false;
        }
    }

    /// <summary>The tiles of one side. Each gets the mark of the thing that lies on it.</summary>
    private sealed class Grid
    {
        private sealed class Slot
        {
            public InventoryGridItem Item = null!;
            public IntPtr Last;
            public int Mark;
        }

        private readonly List<Slot> slots = new();
        private IntPtr source;

        public void Tint(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<InventoryGridItem>? table)
        {
            if (table == null)
                return;
            if (table.Pointer != source)
            {
                slots.Clear();
                for (int i = 0; i < table.Length; i++)
                {
                    InventoryGridItem item = table[i];
                    if (item != null)
                        slots.Add(new Slot { Item = item });
                }
                source = table.Pointer;
            }
            foreach (Slot slot in slots)
            {
                if (slot.Item == null)
                    continue;
                GearItem? gear = slot.Item.m_GearItem;
                IntPtr now = gear != null ? gear.Pointer : IntPtr.Zero;
                if (now == slot.Last)
                    continue;
                slot.Last = now;
                int mark = gear != null ? Sorts.MarkOf(gear) : 0;
                if (mark == slot.Mark)
                    continue;
                TileMark.Set(slot.Item, mark);
                slot.Mark = mark;
            }
        }

        /// <summary>The screen is closed. Its tiles keep their marks for the next time, unless the marks were switched off.</summary>
        public void Close(bool clear)
        {
            if (!clear)
                return;
            foreach (Slot slot in slots)
            {
                if (slot.Mark != 0 && slot.Item != null)
                    TileMark.Set(slot.Item, 0);
                slot.Mark = 0;
                slot.Last = IntPtr.Zero;
            }
        }
    }
}
