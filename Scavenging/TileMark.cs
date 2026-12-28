using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace ItemOutlines;

/// <summary>
/// A quiet rarity mark on an item tile of the game's own backpack and storage screens: a chalk line in the rarity's
/// colour along the tile's bottom edge, under the condition and the weight. It is the same mark as under the items in
/// the map's windows. The line is one of the game's own pictures, made once per tile and reused.
/// </summary>
internal static class TileMark
{
    private const string Name = "RarityMark", Line = "linebreak_description", Back = "inv_slotBack";

    /// <summary>The tile's picture is this large when the tile itself can't be measured.</summary>
    private const float UsualSide = 107f;

    /// <summary>The share of the tile's picture that is its soft edge, on each side.</summary>
    private const float SoftEdge = 0.032f;

    /// <summary>The line: how wide it is as a share of the tile's picture, how thick, and how far its middle is above the tile's dark bottom.</summary>
    private const float Wide = 0.87f, Thick = 5f, Lift = 2.2f;

    private static readonly Dictionary<IntPtr, UISprite> marks = new();
    private static readonly HashSet<IntPtr> failed = new(); // tiles that aren't built the way this expects
    private static UIAtlas? sheet;

    /// <summary>Tier 0 takes the mark away; 1 to 5 are common to legendary, 6 is a quest item.</summary>
    public static void Set(InventoryGridItem tile, int tier)
    {
        if (tile == null)
            return;
        IntPtr key = tile.Pointer;
        if (failed.Contains(key))
            return;
        marks.TryGetValue(key, out UISprite? mark);
        if (mark == null) // not made yet, or the game threw it away
        {
            if (tier <= 0)
                return;
            if (marks.Count > 400)
                marks.Clear(); // tiles the game has thrown away
            mark = Make(tile);
            if (mark == null)
            {
                failed.Add(key);
                return;
            }
            marks[key] = mark;
        }
        bool shown = tier > 0;
        if (mark.gameObject.activeSelf != shown)
            mark.gameObject.SetActive(shown);
        if (!shown)
            return;
        Color ink = TierColors.Of(tier);
        ink.a = tier switch { 1 => 0.6f, 2 => 0.85f, 3 => 0.95f, _ => 1f }; // common things stay in the background
        if (mark.color != ink)
            mark.color = ink;
    }

    /// <summary>One of the game's sheets that has the picture, the given one first.</summary>
    internal static UIAtlas? Sheet(UIAtlas? near, string picture)
    {
        if (near != null && near.GetSprite(picture) != null)
            return near;
        if (sheet == null || sheet.texture == null)
        {
            sheet = null;
            foreach (UIAtlas one in Resources.FindObjectsOfTypeAll<UIAtlas>())
            {
                if (one == null || one.texture == null || one.spriteMaterial == null || one.GetSprite("inv_slotSelected") == null)
                    continue;
                if (sheet == null || one.texture.width > sheet.texture.width)
                    sheet = one;
            }
        }
        return sheet != null && sheet.GetSprite(picture) != null ? sheet : null;
    }

    /// <summary>Null when the tile isn't built the way this expects; it stays without a mark then.</summary>
    private static UISprite? Make(InventoryGridItem tile)
    {
        GameObject? elements = tile.m_ItemElements;
        if (elements == null)
            return null;
        Transform old = elements.transform.Find(Name); // from before the mod's lists were cleared
        if (old != null)
            return old.GetComponent<UISprite>();

        UISprite? back = null;
        foreach (UISprite one in tile.GetComponentsInChildren<UISprite>(true))
        {
            if (one != null && one.spriteName == Back)
            {
                back = one;
                break;
            }
        }
        UIAtlas? atlas = Sheet(back != null ? back.atlas : tile.m_SelectedSprite != null ? tile.m_SelectedSprite.atlas : null, Line);
        if (atlas == null)
            return null;

        // where the tile's dark square ends, in the units of the part the mark hangs on
        float wide = UsualSide, x = 0f, bottom = -UsualSide / 2f;
        int depth = tile.m_ConditionLabel != null ? tile.m_ConditionLabel.depth - 1 : 3;
        if (back != null && back.pivot == UIWidget.Pivot.Center)
        {
            Transform from = back.transform, to = elements.transform;
            Vector3 low = to.InverseTransformPoint(from.TransformPoint(new Vector3(0f, -back.height / 2f, 0f)));
            Vector3 middle = to.InverseTransformPoint(from.TransformPoint(Vector3.zero));
            Vector3 side = to.InverseTransformPoint(from.TransformPoint(new Vector3(back.width / 2f, 0f, 0f)));
            float high = 2f * (middle.y - low.y);
            if (high > 20f && side.x - middle.x > 10f)
            {
                wide = 2f * (side.x - middle.x);
                x = middle.x;
                bottom = low.y + SoftEdge * high;
                depth = back.depth + 1;
            }
        }
        else
            bottom += SoftEdge * UsualSide;

        GameObject holder = NGUITools.AddChild(elements);
        holder.name = Name;
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the whole screen
        UISprite mark = holder.AddComponent<UISprite>();
        mark.atlas = atlas;
        mark.spriteName = Line;
        mark.type = UIBasicSprite.Type.Simple;
        mark.pivot = UIWidget.Pivot.Center;
        mark.depth = depth;
        mark.SetDimensions(Math.Max(2, Mathf.RoundToInt(wide * Wide)), (int)Thick);
        holder.transform.localPosition = new Vector3(x, bottom + Lift, 0f);
        return mark;
    }
}
