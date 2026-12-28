using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SleepPreview;

/// <summary>
/// The dark, open look of the game's own screens: a near-black smear with rough edges and a breath of smoke on it. The
/// small pictures are taken from the running game. One that can't be found is left out and the rest still works.
/// This file is the same in every mod, apart from the namespace.
/// </summary>
internal static class Frost
{
    /// <summary>The game's pictures are drawn for a screen twice as fine as the menu's own units.</summary>
    private const float Fine = 0.5f;
    private const float SheetWidth = 4096f;

    private static UIAtlas? sheet;
    private static Texture2D? smear;
    private static bool told;

    public static Color Tint(string hex, float strength = 1f)
    {
        Color c = Parse(hex);
        return new Color(c.r, c.g, c.b, strength);
    }

    private static Color Parse(string hex)
    {
        int n = Convert.ToInt32(hex, 16);
        return new Color((n >> 16 & 255) / 255f, (n >> 8 & 255) / 255f, (n & 255) / 255f, 1f);
    }

    /// <summary>Finds the pictures. Quick when they're there already; the game may have let go of them in between.</summary>
    public static void Load(MelonLogger.Instance log)
    {
        if (sheet == null || sheet.texture == null)
            sheet = FindSheet();
        if (told)
            return;
        told = true;
        log.Msg($"Look: the game's pictures {(sheet != null ? sheet.name + " " + sheet.texture.width : "are missing")}.");
    }

    /// <summary>The finest sheet that has the menus' edges and buttons.</summary>
    private static UIAtlas? FindSheet()
    {
        UIAtlas? best = null;
        foreach (UIAtlas one in Resources.FindObjectsOfTypeAll<UIAtlas>())
        {
            if (one == null || one.spriteMaterial == null || one.texture == null || one.GetSprite("inv_slotSelected") == null)
                continue;
            if (best == null || one.texture.width > best.texture.width)
                best = one;
        }
        return best;
    }

    /// <summary>One of the game's small pictures. With an edge (in its own dots) only the middle stretches.</summary>
    public static UITexture? Piece(GameObject parent, Ui.Maker make, string name, int depth, Color color, int edgeX = 0, int edgeY = 0)
    {
        if (sheet == null || sheet.texture == null)
            return null;
        UISpriteData? data = sheet.GetSprite(name);
        if (data == null)
            return null;
        Texture picture = sheet.texture;
        float w = picture.width, h = picture.height;
        Rect cell = new(data.x / w, 1f - (data.y + data.height) / h, data.width / w, data.height / h);
        UITexture part = make(parent, name, picture, cell, 40f, 40f, depth, color);
        if (edgeX > 0)
        {
            float dots = w / SheetWidth; // the edges are given for the fine sheet
            part.type = UIBasicSprite.Type.Sliced;
            part.border = new Vector4(edgeX * dots, edgeY * dots, edgeX * dots, edgeY * dots);
            float scale = Fine / dots;
            part.transform.localScale = new Vector3(scale, scale, 1f); // keeps the edges as thin as in the game's menus
        }
        return part;
    }

    /// <summary>Shows another of the game's small pictures in the same place.</summary>
    public static void Swap(UITexture? part, string name)
    {
        UISpriteData? data = part != null && sheet != null && sheet.texture != null ? sheet.GetSprite(name) : null;
        if (data == null)
            return;
        float w = sheet!.texture.width, h = sheet.texture.height;
        part!.uvRect = new Rect(data.x / w, 1f - (data.y + data.height) / h, data.width / w, data.height / h);
    }

    /// <summary>Sets a piece's size on the screen, whatever its own scale.</summary>
    public static void Size(UITexture? part, float width, float height)
    {
        if (part == null)
            return;
        float scale = part.transform.localScale.x;
        part.SetDimensions(Math.Max(2, Mathf.RoundToInt(width / scale)), Math.Max(2, Mathf.RoundToInt(height / scale)));
    }

    public static void Move(UITexture? part, float x, float y)
    {
        if (part != null)
            part.transform.localPosition = new Vector3(x, y, 0f);
    }

    public static void Alpha(UITexture? part, float alpha)
    {
        if (part != null && Mathf.Abs(part.color.a - alpha) > 0.002f)
            part.color = new Color(part.color.r, part.color.g, part.color.b, alpha);
    }

    public static void Show(UITexture? part, bool shown)
    {
        if (part != null)
            part.gameObject.SetActive(shown);
    }

    /// <summary>A dark smear to put things on, without a frame. Takes the depths from the given one up to two more.</summary>
    internal sealed class Pane
    {
        public const int Layers = 5;

        /// <summary>How far the smear's rough edge reaches past the window's own size.</summary>
        private const float Reach = 18f;
        private const float Smoke = 0.09f;

        public readonly UITexture Base;
        private readonly UITexture dark;
        private readonly UITexture? smoke;

        public Pane(GameObject parent, Ui.Maker make, int depth)
        {
            Base = Ui.Back(parent, make, depth, Tint("050809", 0.5f));
            dark = make(parent, "Smear", Smear(), new Rect(0f, 0f, 1f, 1f), 100f, 60f, depth + 1, Tint("050809", 0.95f));
            dark.type = UIBasicSprite.Type.Sliced;
            dark.border = new Vector4(Rim, Rim, Rim, Rim);
            smoke = Piece(parent, make, "bg_texture1", depth + 2, Tint("7F9690", Smoke));
        }

        /// <summary>From 0 to 1: how much the window stands out, such as when it's locked. Usually 0.45.</summary>
        public float Edge { set => Alpha(smoke, Smoke + Math.Max(0f, value - 0.45f) * 0.25f); }

        public void Resize(float width, float height)
        {
            Base.SetDimensions(Math.Max(26, (int)width - 14), Math.Max(26, (int)height - 14));
            float wide = width + 2f * Reach, high = height + 2f * Reach;
            float scale = Math.Min(0.66f, Math.Min(wide, high) / (2f * Rim + 4f)); // a low window gets a finer edge
            dark.transform.localScale = new Vector3(scale, scale, 1f);
            Size(dark, wide, high);
            Size(smoke, width - 16f, height - 12f);
        }

        public void Move(float x, float y)
        {
            foreach (UITexture? part in new[] { Base, dark, smoke })
                Frost.Move(part, x, y);
        }
    }

    private const int Side = 128, Rim = 48;

    /// <summary>White with an edge that frays like a brush stroke. Only its rim matters; the middle is stretched.</summary>
    private static Texture2D Smear()
    {
        if (smear != null)
            return smear;
        Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32> dots = new((long)(Side * Side)); // long: an int would be taken for a memory address
        for (int y = 0; y < Side; y++)
        {
            for (int x = 0; x < Side; x++)
            {
                float dx = Math.Max(Rim - Math.Min(x, Side - 1 - x), 0), dy = Math.Max(Rim - Math.Min(y, Side - 1 - y), 0);
                float inside = Rim - (float)Math.Sqrt(dx * dx + dy * dy);
                float rough = Noise(x / 14f, y / 14f) * 0.5f + Noise(x / 6f + 40f, y / 6f + 9f) * 0.3f + Noise(x / 2.6f + 7f, y / 2.6f + 80f) * 0.2f;
                float t = Math.Clamp((inside - 1f - rough * 26f) / 19f, 0f, 1f);
                dots[y * Side + x] = new Color32(255, 255, 255, (byte)(255f * t * t * (3f - 2f * t)));
            }
        }
        Texture2D made = new(Side, Side, TextureFormat.RGBA32, false) { name = "Smear", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        made.SetPixels32(dots);
        made.Apply(false, true);
        return smear = made;
    }

    private static float Noise(float x, float y)
    {
        int i = (int)x, j = (int)y;
        float a = x - i, b = y - j;
        a = a * a * (3f - 2f * a);
        b = b * b * (3f - 2f * b);
        return (Dot(i, j) * (1f - a) + Dot(i + 1, j) * a) * (1f - b) + (Dot(i, j + 1) * (1f - a) + Dot(i + 1, j + 1) * a) * b;
    }

    private static float Dot(int x, int y)
    {
        unchecked
        {
            uint v = (uint)(x * 374761393 + y * 668265263);
            v = (v ^ (v >> 13)) * 1274126177u;
            return ((v ^ (v >> 16)) & 0xffff) / 65535f;
        }
    }
}
