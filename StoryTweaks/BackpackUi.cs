using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// On the backpack screen, left of the game's own weight: the calories of all food carried, the drinking water, and
/// the water that isn't safe yet, each with the game's own small sign for it. The plate and the texts are copies of
/// the weight's plate and text, so they look the same and hide with that part of the screen.
/// Show may be called as often as you like: it only does something when a number or the room for it changed.
/// </summary>
internal static class BackpackUi
{
    private const int Entries = 3; // from the right: water that isn't safe, water, food
    private const float Space = 6f, Pad = 9f, Gap = 11f, Sign = 16f, SignGap = 3f, Clear = 14f;
    private const float Dim = 0.6f; // water that isn't safe yet
    private static readonly string[] Signs = { "ico_units_waterUntreated", "ico_units_liquid", "ico_units_calories" };

    private static readonly UILabel?[] texts = new UILabel?[Entries];
    private static readonly UISprite?[] signs = new UISprite?[Entries];
    private static readonly string?[] said = new string?[Entries];
    private static Panel_Inventory? owner;
    private static GameObject? root;
    private static UISprite? plate;
    private static float room = -1f;
    private static bool failed;

    /// <summary>Texts like "12450 kcal", "2.50 L" and, for water that isn't safe yet, "1.25 L" or "".</summary>
    public static void Show(Panel_Inventory panel, string food, string water, string unsafeWater)
    {
        if (failed || panel == null)
            return;
        try
        {
            if (root == null || owner == null || owner.Pointer != panel.Pointer)
            {
                Hide();
                if (!Build(panel))
                    return;
            }
            // how far to the left there is room: the name of the chosen group can be long
            UILabel? group = panel.m_CategoryLabel;
            float until = group != null && group.gameObject.activeInHierarchy ? root!.transform.parent.InverseTransformPoint(group.worldCorners[2]).x + Clear : float.MinValue;
            string[] now = { unsafeWater ?? "", water ?? "", food ?? "" };
            if (now[0] == said[0] && now[1] == said[1] && now[2] == said[2] && Mathf.Abs(until - room) < 1f)
                return;
            room = until;
            Lay(panel, now, until);
        }
        catch (Exception ex)
        {
            failed = true;
            Hide();
            MelonLogger.Error($"Calories and water on the backpack screen are off until the next launch: {ex}");
        }
    }

    /// <summary>Takes everything away.</summary>
    public static void Hide()
    {
        GameObject? old = root;
        root = null;
        owner = null;
        plate = null;
        room = -1f;
        for (int i = 0; i < Entries; i++)
        {
            texts[i] = null;
            signs[i] = null;
            said[i] = null;
        }
        if (old == null)
            return;
        old.SetActive(false);
        UnityEngine.Object.Destroy(old);
    }

    private static bool Build(Panel_Inventory panel)
    {
        UILabel? model = panel.m_CategoryWeightLabel;
        GameObject? back = panel.m_CategoryWeightBG;
        if (model == null || back == null || back.GetComponent<UISprite>() == null)
            return false; // nothing to copy and to stand beside: better nothing than something in the wrong place
        if (model.ambigiousFont == null)
            throw new InvalidOperationException("The backpack's text has no font.");

        GameObject holder = NGUITools.AddChild(model.transform.parent.gameObject);
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the menus
        holder.name = "StoryTweaksCarried";
        root = holder;
        owner = panel;

        plate = Copy(holder, back);
        for (int i = 0; i < Entries; i++)
        {
            GameObject copy = NGUITools.AddChild(holder, model.gameObject);
            copy.SetActive(false);
            copy.name = "Text";
            UILabel label = copy.GetComponent<UILabel>();
            Bare(copy, label);
            label.SetAnchor((Transform?)null);
            copy.transform.localScale = Vector3.one;
            label.enabled = true;
            label.overflowMethod = UILabel.Overflow.ResizeFreely;
            label.pivot = UIWidget.Pivot.BottomLeft;
            label.alignment = NGUIText.Alignment.Left;
            label.maxLineCount = 1;
            label.supportEncoding = false;
            label.symbolStyle = NGUIText.SymbolStyle.None;
            label.text = "0";
            Color ink = model.color;
            label.color = i == 0 ? new Color(ink.r, ink.g, ink.b, ink.a * Dim) : ink;
            copy.SetActive(true);
            texts[i] = label;

            // the game's own small sign, if this sheet of pictures has it
            UISprite sign = Copy(holder, back);
            if (sign.atlas != null && sign.atlas.GetSprite(Signs[i]) != null)
            {
                sign.type = UIBasicSprite.Type.Simple;
                sign.spriteName = Signs[i];
                sign.SetDimensions((int)Sign, (int)Sign);
                sign.depth = label.depth;
                sign.color = label.color;
                signs[i] = sign;
            }
            else
                UnityEngine.Object.DestroyImmediate(sign.gameObject);
        }
        holder.SetActive(true);
        foreach (UILabel? label in texts)
        {
            label!.ProcessText(); // the step that fails when a text is incomplete
            if (label.printedSize.y <= 0f)
                throw new InvalidOperationException("A text came out empty.");
        }
        return true;
    }

    /// <summary>A copy of the weight's plate with nothing on it that could move or change it.</summary>
    private static UISprite Copy(GameObject parent, GameObject model)
    {
        GameObject copy = NGUITools.AddChild(parent, model);
        copy.name = "Plate";
        UISprite sprite = copy.GetComponent<UISprite>();
        Bare(copy, sprite);
        sprite.SetAnchor((Transform?)null);
        copy.transform.localScale = Vector3.one;
        sprite.enabled = true;
        copy.SetActive(true);
        return sprite;
    }

    private static void Bare(GameObject copy, MonoBehaviour keep)
    {
        foreach (MonoBehaviour other in copy.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (other != null && other.Pointer != keep.Pointer)
                UnityEngine.Object.DestroyImmediate(other);
        }
        foreach (Collider one in copy.GetComponentsInChildren<Collider>(true))
            UnityEngine.Object.DestroyImmediate(one);
    }

    /// <summary>Sets the entries from the weight's plate to the left; what doesn't fit beside the group's name is left out.</summary>
    private static void Lay(Panel_Inventory panel, string[] now, float until)
    {
        Transform back = panel.m_CategoryWeightBG.transform;
        UISprite backSprite = back.GetComponent<UISprite>();
        UILabel model = panel.m_CategoryWeightLabel;
        float right = back.localPosition.x - backSprite.width / 2f - Space, middle = back.localPosition.y;
        float line = model.transform.localPosition.y - model.pivotOffset.y * model.height; // the bottom of the weight's own text

        float x = right - Pad;
        bool any = false;
        float[] wide = new float[Entries];
        for (int i = 0; i < Entries; i++)
        {
            said[i] = now[i];
            UILabel label = texts[i]!;
            bool has = now[i].Length > 0;
            if (has)
            {
                label.text = now[i].ToUpperInvariant();
                label.ProcessText();
            }
            wide[i] = has ? label.printedSize.x + (signs[i] != null ? Sign + SignGap : 0f) : 0f;
        }
        // on the screen: food, water, unsafe water, then the weight. Food is kept first when the room runs out
        float need = 2f * Pad;
        bool[] shown = new bool[Entries];
        for (int i = Entries - 1; i >= 0; i--)
        {
            if (wide[i] <= 0f)
                continue;
            float with = need + wide[i] + (any ? Gap : 0f);
            if (right - with < until)
                continue; // no room beside the group's name
            need = with;
            shown[i] = any = true;
        }
        for (int i = 0; i < Entries; i++)
        {
            UILabel label = texts[i]!;
            UISprite? sign = signs[i];
            if (label.gameObject.activeSelf != shown[i])
                label.gameObject.SetActive(shown[i]);
            if (sign != null && sign.gameObject.activeSelf != shown[i])
                sign.gameObject.SetActive(shown[i]);
            if (!shown[i])
                continue;
            float text = label.printedSize.x;
            label.transform.localPosition = new Vector3(Mathf.Round(x - text), line, 0f);
            x -= text;
            if (sign != null)
            {
                sign.transform.localPosition = new Vector3(Mathf.Round(x - SignGap - Sign / 2f), middle, 0f);
                x -= SignGap + Sign;
            }
            x -= Gap;
        }
        if (plate != null)
        {
            if (plate.gameObject.activeSelf != any)
                plate.gameObject.SetActive(any);
            if (any)
            {
                plate.SetDimensions(Mathf.CeilToInt(need), backSprite.height);
                plate.transform.localPosition = new Vector3(right - need / 2f, middle, 0f);
            }
        }
    }
}
