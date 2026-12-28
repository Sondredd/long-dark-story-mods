using System;
using Il2Cpp;
using UnityEngine;

namespace MapMarkers;

/// <summary>Small helpers to make texts and backgrounds that the game's menus can draw.</summary>
internal static class Ui
{
    public delegate UITexture Maker(GameObject parent, string name, Texture picture, Rect cell, float width, float height, int at, Color color);

    private static Texture2D? paper;

    public static float HalfWidth => 360f * Screen.width / Math.Max(1, Screen.height);

    /// <summary>A picture the game's menus can draw.</summary>
    public static UITexture Texture(Shader shader, GameObject parent, string name, Texture picture, Rect cell, float width, float height, int at, Color color)
    {
        GameObject holder = NGUITools.AddChild(parent);
        holder.name = name;
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the whole menu
        UITexture mark = holder.AddComponent<UITexture>();
        mark.shader = shader;
        mark.mainTexture = picture;
        mark.uvRect = cell;
        mark.pivot = UIWidget.Pivot.Center;
        mark.SetDimensions(Math.Max(2, (int)width), Math.Max(2, (int)height));
        mark.depth = at;
        mark.color = color;
        holder.SetActive(true);
        return mark;
    }

    /// <summary>A soft dark background that can be stretched.</summary>
    public static UITexture Back(GameObject parent, Maker make, int depth, Color color)
    {
        UITexture back = make(parent, "Paper", Paper(), new Rect(0f, 0f, 1f, 1f), 100f, 60f, depth, color);
        back.type = UIBasicSprite.Type.Sliced;
        back.border = new Vector4(12f, 12f, 12f, 12f);
        return back;
    }

    /// <summary>A copy of the game's own map text, with nothing on it but the text.</summary>
    public static UILabel Label(GameObject parent, Panel_Map map, int depth, int size, UIWidget.Pivot pivot, int width = 0)
    {
        UILabel model = map.m_SmallSpritePrefab.GetComponent<MapIcon>().m_Label;
        if (model.bitmapFont == null && model.trueTypeFont == null)
            throw new InvalidOperationException("The map's text has no font.");
        // a copy has its font and everything else the game needs; a new, half-made text would freeze the menu
        GameObject holder = NGUITools.AddChild(parent, model.gameObject);
        holder.name = "Text";
        holder.SetActive(false);
        UILabel label = holder.GetComponent<UILabel>();
        foreach (MonoBehaviour other in holder.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (other != null && other.Pointer != label.Pointer)
                UnityEngine.Object.DestroyImmediate(other); // nothing else may move, translate or fade it
        }
        label.SetAnchor((Transform?)null);
        holder.transform.localScale = Vector3.one;
        holder.transform.localRotation = Quaternion.identity;
        label.effectStyle = UILabel.Effect.None;
        label.capsLock = false;
        label.applyGradient = false;
        label.maxLineCount = 0;
        label.pivot = pivot;
        label.alignment = pivot == UIWidget.Pivot.Top ? NGUIText.Alignment.Center : NGUIText.Alignment.Left;
        label.fontSize = size;
        label.supportEncoding = true;
        label.symbolStyle = NGUIText.SymbolStyle.None;
        label.multiLine = true;
        label.spacingY = 4;
        label.depth = depth;
        label.color = new Color(0.98f, 0.98f, 0.98f, 0.95f);
        if (width > 0)
        {
            label.overflowMethod = UILabel.Overflow.ResizeHeight;
            label.width = width;
        }
        else
            label.overflowMethod = UILabel.Overflow.ResizeFreely;
        label.text = " ";
        holder.SetActive(true);
        return label;
    }

    /// <summary>White with a thin dark edge, for numbers on icons.</summary>
    public static void Bordered(UILabel label, float strength)
    {
        label.color = new Color(0.98f, 0.98f, 0.98f, strength);
        label.effectStyle = UILabel.Effect.Outline8;
        label.effectColor = new Color(0.04f, 0.035f, 0.03f, 0.95f);
        label.effectDistance = new Vector2(0.8f, 0.8f);
    }

    /// <summary>White with a soft shadow, for numbers on pictures.</summary>
    public static void Shaded(UILabel label)
    {
        label.color = new Color(0.98f, 0.98f, 0.98f, 0.95f);
        label.effectStyle = UILabel.Effect.Shadow;
        label.effectColor = new Color(0f, 0f, 0f, 0.8f);
        label.effectDistance = new Vector2(1f, 1f);
    }

    /// <summary>The step that fails when a text is incomplete, done here so that it can't happen inside the game.</summary>
    public static void Finish(UILabel label)
    {
        label.ProcessText();
        if (label.printedSize.y <= 0f)
            throw new InvalidOperationException("A text on the map came out empty.");
    }

    /// <summary>A soft dark square whose edges fade a little, stretched behind the texts.</summary>
    private static Texture2D Paper()
    {
        if (paper != null)
            return paper;
        const int Side = 32;
        Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32> dots = new((long)(Side * Side)); // long: an int would be taken for a memory address
        for (int y = 0; y < Side; y++)
        {
            for (int x = 0; x < Side; x++)
            {
                float edge = Math.Min(Math.Min(x, Side - 1 - x), Math.Min(y, Side - 1 - y)) + 0.5f;
                float grain = ((x * 7919 + y * 104729) % 97) / 97f;
                float a = Math.Clamp((edge - grain) / 2f, 0f, 1f);
                dots[y * Side + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        Texture2D made = new(Side, Side, TextureFormat.RGBA32, false) { name = "MapMarkersPaper", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        made.SetPixels32(dots);
        made.Apply(false, true);
        return paper = made;
    }
}
