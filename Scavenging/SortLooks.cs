using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace ItemOutlines;

/// <summary>The mod's own ways to sort the backpack and the storage, in the order of their buttons.</summary>
internal enum SortKind { Rarity, Calories, CaloriesPerKg, EatFirst }

/// <summary>
/// How the mod's sort buttons look, beside the game's own three. Each one is a copy of a button of the game that gets
/// one of the game's own small pictures here, so it is as dim, lights up and clicks like its neighbours. Because
/// pictures have no words, the sort you point at is named in a quiet line under "SORT:".
/// </summary>
internal static class SortLooks
{
    private sealed record Look(string Picture, int Size, float Backpack, float Storage);

    // x of each button in its row; the game's own three are at 12, 38, 61 in the backpack and 12, 49, 75 in the storage
    private static readonly Look[] looks =
    {
        new("ico_skills", 28, 87f, 101f),         // a diamond
        new("ico_units_calories", 24, 113f, 127f), // the game's sign for calories
        new("ico_units_calories", 21, 137f, 151f), // the same with a small weight beside it
        new("ico_units_time", 24, 169f, 183f),     // an hourglass
    };

    private const string Weight = "ico_inv_ItemWeight", WeightName = "PerKg", NameOf = "SortName";
    private const float WeightX = 11f, WeightY = -7f;
    private const int WeightSize = 16;

    private static readonly List<(UISprite icon, UISprite part)> pairs = new();
    private static readonly Dictionary<IntPtr, UILabel?> names = new();

    /// <summary>Where the button goes in its row, the same way the game places its own.</summary>
    public static float X(SortKind kind, bool storage) => storage ? looks[(int)kind].Storage : looks[(int)kind].Backpack;

    /// <summary>
    /// Gives a copy of one of the game's sort buttons its picture and size. It keeps the copy's colours, so it rests and
    /// lights up like the game's own. For the chosen one, set its picture's colour to the one the game's chosen button has.
    /// Returns false, and changes nothing, when the game doesn't have the picture.
    /// </summary>
    public static bool Dress(UIButton button, SortKind kind)
    {
        if (button == null)
            return false;
        Look look = looks[(int)kind];
        GameObject target = button.tweenTarget != null ? button.tweenTarget : button.gameObject;
        UISprite? icon = target.GetComponent<UISprite>();
        if (icon == null)
            return false;
        UIAtlas? atlas = TileMark.Sheet(icon.atlas, look.Picture);
        if (atlas == null)
            return false;

        // only one picture: lighting up is left to the colours, or the game would put its star back
        button.hoverSprite = button.pressedSprite = button.disabledSprite = "";
        icon.atlas = atlas;
        icon.spriteName = look.Picture;
        button.normalSprite = look.Picture;
        icon.SetDimensions(look.Size, look.Size);

        Transform old = icon.transform.Find(WeightName);
        if (kind != SortKind.CaloriesPerKg)
        {
            if (old != null)
                old.gameObject.SetActive(false);
            return true;
        }
        if (old != null)
        {
            old.gameObject.SetActive(true);
            return true;
        }
        UIAtlas? second = TileMark.Sheet(atlas, Weight);
        if (second == null)
            return true; // without the weight it still works
        GameObject holder = NGUITools.AddChild(icon.gameObject);
        holder.name = WeightName;
        holder.SetActive(false); // finish it first
        UISprite part = holder.AddComponent<UISprite>();
        part.atlas = second;
        part.spriteName = Weight;
        part.type = UIBasicSprite.Type.Simple;
        part.pivot = UIWidget.Pivot.Center;
        part.depth = icon.depth + 1;
        part.SetDimensions(WeightSize, WeightSize);
        part.color = icon.color;
        holder.transform.localPosition = new Vector3(WeightX, WeightY, 0f);
        holder.SetActive(true);
        pairs.Add((icon, part));
        return true;
    }

    /// <summary>Call every frame while the backpack or the storage is open: the small weight follows its button's colour.</summary>
    public static void Tick()
    {
        for (int i = pairs.Count - 1; i >= 0; i--)
        {
            (UISprite icon, UISprite part) = pairs[i];
            if (icon == null || part == null)
            {
                pairs.RemoveAt(i); // the game threw the screen away
                continue;
            }
            Color now = icon.color;
            if (part.color != now)
                part.color = now;
        }
    }

    /// <summary>
    /// Names a sort in a quiet line under the game's "SORT:" text, or takes the line away with null. Show the name of
    /// the button under the mouse, and otherwise the chosen sort's when it is one of the mod's.
    /// </summary>
    public static void Show(UILabel title, string? name)
    {
        if (title == null)
            return;
        bool any = !string.IsNullOrWhiteSpace(name);
        if (!names.TryGetValue(title.Pointer, out UILabel? line) || (line == null && any && names.Remove(title.Pointer)))
        {
            if (!any)
                return;
            names[title.Pointer] = line = MakeName(title);
        }
        if (line == null)
            return;
        if (line.gameObject.activeSelf != any)
            line.gameObject.SetActive(any);
        if (!any)
            return;
        string text = name!.ToUpperInvariant();
        if (line.text == text)
            return;
        line.text = text;
        if (line.gameObject.activeInHierarchy)
            line.ProcessText();
    }

    private static UILabel? MakeName(UILabel title)
    {
        Transform parent = title.transform.parent;
        if (parent == null)
            return null;
        Transform old = parent.Find(NameOf);
        if (old != null)
            return old.GetComponent<UILabel>();
        UILabel line = Ui.Label(parent.gameObject, title, title.depth, Math.Max(10, title.fontSize - 2), UIWidget.Pivot.TopLeft, title.color);
        line.gameObject.name = NameOf;
        line.alignment = NGUIText.Alignment.Left;
        line.multiLine = false;
        line.transform.localScale = title.transform.localScale;
        // under the title's lower left corner
        Vector3 corner = parent.InverseTransformPoint(title.worldCorners[0]);
        line.transform.localPosition = new Vector3(corner.x, corner.y - 4f * title.transform.localScale.y, 0f);
        return line;
    }
}
