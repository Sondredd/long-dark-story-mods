using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace ItemOutlines;

/// <summary>Rarity lines under the tiles of the game's item picker (the row you choose from at a stove or for a tool).</summary>
internal static class PickerLines
{
    private const string Name = "RarityMark", Line = "linebreak_description";
    private const float UsualSide = 80f, SoftEdge = 0.032f, Wide = 0.87f, Lift = 2f;

    private sealed class Tile
    {
        public GearSelectCoverflow Flow = null!;
        public UISprite? Mark;
        public IntPtr Last;
        public int Tier;
        public bool Looked;
    }

    private static readonly List<Tile> tiles = new();
    private static IntPtr listSeen;
    private static int countSeen;
    private static float side;
    private static bool told;

    /// <summary>Every frame while the picker is open.</summary>
    public static void Keep(Panel_GearSelect panel)
    {
        ScrollList? row = panel.m_ScrollList;
        var objects = row != null ? row.m_ScrollObjects : null;
        if (objects == null)
            return;
        int count = objects.Count;
        if (objects.Pointer != listSeen || count != countSeen || (tiles.Count > 0 && tiles[0].Flow == null))
        {
            // a new row
            listSeen = objects.Pointer;
            countSeen = count;
            tiles.Clear();
            for (int i = 0; i < count; i++)
            {
                GameObject one = objects[i];
                GearSelectCoverflow? flow = one != null ? one.GetComponentInChildren<GearSelectCoverflow>(true) : null;
                if (flow != null)
                    tiles.Add(new Tile { Flow = flow });
            }
            Transform back = panel.transform.Find("PanelContent/Coverflow/SelectedEffectL1/SelectionBack");
            UISprite? frame = back != null ? back.GetComponent<UISprite>() : null;
            side = frame != null && frame.height > 20 ? frame.height : UsualSide;
            if (!told && count > 0)
            {
                told = true;
                MelonLogger.Msg($"Picker: {tiles.Count} of {count} tiles found for the rarity lines.");
            }
        }

        foreach (Tile tile in tiles)
        {
            GearItem? gear = tile.Flow.m_GearItem;
            IntPtr now = gear != null ? gear.Pointer : IntPtr.Zero;
            if (tile.Looked && now == tile.Last)
                continue;
            tile.Looked = true;
            tile.Last = now;
            Set(tile, gear != null ? Sorts.MarkOf(gear) : 0);
        }
    }

    /// <summary>The picker closed.</summary>
    public static void Forget()
    {
        tiles.Clear();
        listSeen = IntPtr.Zero;
    }

    /// <summary>The setting was switched off.</summary>
    public static void Clear()
    {
        foreach (Tile tile in tiles)
        {
            if (tile.Mark != null)
                tile.Mark.gameObject.SetActive(false);
        }
        Forget();
    }

    private static void Set(Tile tile, int tier)
    {
        if (tile.Mark == null)
        {
            if (tier <= 0)
                return;
            tile.Mark = Make(tile.Flow);
            if (tile.Mark == null)
                return;
        }
        bool shown = tier > 0;
        if (tile.Mark.gameObject.activeSelf != shown)
            tile.Mark.gameObject.SetActive(shown);
        if (!shown || tier == tile.Tier)
            return;
        tile.Tier = tier;
        Color ink = TierColors.Of(tier);
        ink.a = tier switch { 1 => 0.6f, 2 => 0.85f, 3 => 0.95f, _ => 1f }; // as on the backpack's tiles
        tile.Mark.color = ink;
    }

    private static UISprite? Make(GearSelectCoverflow flow)
    {
        Transform old = flow.transform.Find(Name);
        if (old != null)
            return old.GetComponent<UISprite>();
        UIAtlas? atlas = TileMark.Sheet(null, Line);
        if (atlas == null)
            return null;
        GameObject holder = NGUITools.AddChild(flow.gameObject);
        holder.name = Name;
        holder.SetActive(false); // finished before it is shown
        UISprite mark = holder.AddComponent<UISprite>();
        mark.atlas = atlas;
        mark.spriteName = Line;
        mark.type = UIBasicSprite.Type.Simple;
        mark.pivot = UIWidget.Pivot.Center;
        mark.depth = (flow.m_Texture != null ? flow.m_Texture.depth : 10) + 1;
        mark.SetDimensions(Math.Max(2, (int)(side * Wide)), Math.Max(3, (int)(side * 0.047f)));
        holder.transform.localPosition = new Vector3(0f, -side / 2f + SoftEdge * side + Lift, 0f);
        return mark;
    }
}
