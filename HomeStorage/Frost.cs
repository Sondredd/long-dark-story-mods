using System;
using Il2Cpp;
using UnityEngine;

namespace HomeStorage;

/// <summary>The game's own button edges, taken from the running game. The same way as in Map Markers.</summary>
internal static class Frost
{
    /// <summary>The game's pictures are drawn for a screen twice as fine as the menu's own units.</summary>
    private const float Fine = 0.5f, SheetWidth = 4096f;

    /// <summary>The finest sheet that has the menus' buttons.</summary>
    public static UIAtlas? FindSheet()
    {
        UIAtlas? best = null;
        foreach (UIAtlas one in Resources.FindObjectsOfTypeAll<UIAtlas>())
        {
            if (one == null || one.spriteMaterial == null || one.texture == null || one.GetSprite("menuButtonCenter_outer") == null)
                continue;
            if (best == null || one.texture.width > best.texture.width)
                best = one;
        }
        return best;
    }

    /// <summary>One of the game's small pictures. Its edges (in its own dots) stay as they are, and the middle stretches. Without edges it is drawn whole.</summary>
    public static UITexture? Piece(GameObject parent, UIAtlas sheet, Shader shader, string name, int depth, Color color, int edgeX, int edgeY, float width, float height)
    {
        UISpriteData? data = sheet.GetSprite(name);
        if (data == null)
            return null;
        Texture picture = sheet.texture;
        float w = picture.width, h = picture.height, dots = w / SheetWidth, scale = Fine / dots;
        GameObject holder = NGUITools.AddChild(parent);
        holder.name = name;
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the whole menu
        UITexture part = holder.AddComponent<UITexture>();
        part.shader = shader;
        part.mainTexture = picture;
        part.uvRect = new Rect(data.x / w, 1f - (data.y + data.height) / h, data.width / w, data.height / h);
        part.pivot = UIWidget.Pivot.Center;
        part.type = edgeX > 0 ? UIBasicSprite.Type.Sliced : UIBasicSprite.Type.Simple;
        part.border = new Vector4(edgeX * dots, edgeY * dots, edgeX * dots, edgeY * dots);
        part.SetDimensions(Math.Max(2, Mathf.RoundToInt(width / scale)), Math.Max(2, Mathf.RoundToInt(height / scale)));
        part.depth = depth;
        part.color = color;
        holder.transform.localPosition = Vector3.zero;
        holder.transform.localScale = new Vector3(scale, scale, 1f);
        holder.SetActive(true);
        return part;
    }
}
