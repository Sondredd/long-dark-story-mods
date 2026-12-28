using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Cheats;

/// <summary>
/// One line of the menu. Value and Change are a small picker beside the checkbox; leave them out for none. Without On the
/// line has an arrow in place of the checkbox: it opens something, and Flip does the opening.
/// </summary>
internal sealed record Switch(string Name, string Note, Func<bool>? On, Action Flip, Func<string>? Value = null, Action<int>? Change = null);

/// <summary>What the menu and the tip both need: a layer of their own above the game's screens, and where the mouse is on it.</summary>
internal static class Stage
{
    /// <summary>The game's font draws its letters this share of their size too high.</summary>
    private const float TextDrop = 0.11f;

    public static readonly Color White = Frost.Tint("FAFAFA");

    private static Shader? shader;

    /// <summary>An empty layer above every screen that is there now. It is off; switch it on when it's finished.</summary>
    public static UIPanel Raise(MelonLogger.Instance log, string name, out UILabel model)
    {
        if (!InterfaceManager.TryGetPanel(out Panel_HUD hud) || hud == null || hud.m_SkillLevelUpHeader == null)
            throw new InvalidOperationException("The game's screen isn't ready yet.");
        if (shader == null)
            shader = Shader.Find("Unlit/Transparent Colored");
        if (shader == null)
            throw new InvalidOperationException("The menu's shader wasn't found.");
        Frost.Load(log);
        model = hud.m_SkillLevelUpHeader;

        int depth = 0, order = 0;
        foreach (UIPanel other in Resources.FindObjectsOfTypeAll<UIPanel>())
        {
            if (other == null || other.gameObject.layer != hud.gameObject.layer)
                continue;
            depth = Math.Max(depth, other.depth);
            order = Math.Max(order, other.sortingOrder);
        }

        // beside the HUD and not on it, because the HUD hides itself
        GameObject holder = NGUITools.AddChild(hud.transform.parent.gameObject);
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the menus
        holder.name = name;
        holder.layer = hud.gameObject.layer;
        holder.transform.localPosition = hud.transform.localPosition;
        holder.transform.localRotation = hud.transform.localRotation;
        holder.transform.localScale = hud.transform.localScale;
        UIPanel panel = holder.AddComponent<UIPanel>();
        panel.depth = Math.Min(depth, 30000) + 1;
        panel.sortingOrder = order;
        panel.alpha = 0f;
        return panel;
    }

    public static UITexture Make(GameObject parent, string name, Texture picture, Rect cell, float width, float height, int at, Color color) =>
        Ui.Texture(shader!, parent, name, picture, cell, width, height, at, color);

    public static UITexture? Piece(GameObject parent, string sprite, float x, float y, float width, float height, int depth, Color color, int edge = 0)
    {
        UITexture? part = Frost.Piece(parent, Make, sprite, depth, color, edge, edge);
        Frost.Size(part, width, height);
        Frost.Move(part, x, y);
        return part;
    }

    public static UILabel Text(GameObject parent, UILabel model, string text, float x, float y, int size, UIWidget.Pivot pivot, Color color, int width = 0)
    {
        UILabel label = Ui.Label(parent, model, 20, size, pivot, color, width);
        label.fontSizeAsianOverride = label.fontSizeCyrillicOverride = label.fontSizeInuktitutOverride = 0;
        label.text = text.Length > 0 ? text : " ";
        Move(label, x, y);
        return label;
    }

    /// <summary>Puts a text's middle at the given height; one that hangs from its top keeps it.</summary>
    public static void Move(UILabel label, float x, float y) =>
        label.transform.localPosition = new Vector3(x, y - (label.pivot == UIWidget.Pivot.Top ? 0f : label.fontSize * TextDrop), 0f);

    /// <summary>Changes a text, which may be empty.</summary>
    public static void Write(UILabel label, string text)
    {
        bool empty = string.IsNullOrWhiteSpace(text);
        label.text = empty ? " " : text;
        if (!empty)
            Ui.Finish(label);
    }

    /// <summary>Makes a text that came out too wide smaller, so that it never runs out of its place.</summary>
    public static void Fit(UILabel label, float width)
    {
        float scale = Mathf.Min(1f, width / Mathf.Max(1f, label.printedSize.x));
        label.transform.localScale = new Vector3(scale, scale, 1f);
    }

    /// <summary>A point of the screen, such as the mouse, in the layer's own units.</summary>
    public static bool Find(UIPanel panel, Vector3 screen, out Vector2 at)
    {
        at = Vector2.zero;
        Camera? eye = NGUITools.FindCameraForLayer(panel.gameObject.layer);
        if (eye == null)
            return false;
        Vector3 found = panel.transform.InverseTransformPoint(eye.ScreenToWorldPoint(new Vector3(screen.x, screen.y, 0f)));
        at = new Vector2(found.x, found.y);
        return true;
    }

    public static void Alpha(UIWidget? part, float alpha)
    {
        if (part != null && Mathf.Abs(part.color.a - alpha) > 0.002f)
            part.color = new Color(part.color.r, part.color.g, part.color.b, alpha);
    }

    public static void Remove(ref UIPanel? panel)
    {
        UIPanel? old = panel;
        panel = null;
        if (old == null)
            return;
        old.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(old.gameObject);
    }
}

/// <summary>The small window with the switches. It does its own pointing, clicking and sounds; the keys belong to the caller.</summary>
internal static class Menu
{
    private const float Width = 380f, RowHigh = 40f, Head = 64f, Foot = 42f;
    private const float TextAt = -166f, BoxAt = 154f, Box = 20f;
    private const float LessAt = 48f, ValueAt = 78f, MoreAt = 108f; // the picker
    private const float ArrowReach = 15f;
    private const float FadeTime = 0.2f;
    private const float Off = 0.47f, Quiet = 0.4f;

    private sealed class Row
    {
        public Switch What = null!;
        public float Y, Lit, LessLit, MoreLit;
        public UITexture? Light, Tick, Less, More;
        public UILabel Name = null!;
        public UILabel? Value;
        public string Said = "";
    }

    private static readonly List<Row> rows = new();
    private static UIPanel? panel;

    /// <summary>Whether the menu is on the screen. Also turns false when the game removed it, such as on a scene change.</summary>
    public static bool Shown => panel != null;

    public static MonoBehaviour? Holder => panel;

    /// <summary>The key that opens and closes it, for the line at the bottom.</summary>
    public static string Key = "K";

    /// <summary>Opens the menu in the middle of the screen. Throws when the game isn't ready; nothing is left behind then.</summary>
    public static void Open(MelonLogger.Instance log, IReadOnlyList<Switch> switches)
    {
        Close();
        try
        {
            Build(log, switches);
        }
        catch
        {
            Close();
            throw;
        }
    }

    public static void Close()
    {
        rows.Clear();
        Stage.Remove(ref panel);
    }

    private static void Build(MelonLogger.Instance log, IReadOnlyList<Switch> switches)
    {
        panel = Stage.Raise(log, "CheatsMenu", out UILabel model);
        GameObject root = panel.gameObject;
        if (Stage.Find(panel, new Vector3(Screen.width / 2f, Screen.height / 2f), out Vector2 middle))
            root.transform.localPosition = root.transform.TransformPointIn(middle);

        float height = Head + switches.Count * RowHigh + Foot, top = height / 2f;
        new Frost.Pane(root, Stage.Make, 1).Resize(Width, height);

        List<UILabel> texts = new() { Stage.Text(root, model, "CHEATS", TextAt, top - 30f, 22, UIWidget.Pivot.Left, Stage.White) };
        Stage.Piece(root, "linebreak_description", 0f, top - 51f, Width - 40f, 8f, 8, Frost.Tint("DEE0E1", 0.22f));
        for (int i = 0; i < switches.Count; i++)
        {
            Switch what = switches[i];
            float y = top - Head - RowHigh * (i + 0.5f);
            bool noted = !string.IsNullOrEmpty(what.Note);
            Row row = new()
            {
                What = what, Y = y,
                Light = Stage.Piece(root, "TLDHOME_MenuHighlight", 0f, y, Width - 30f, RowHigh - 4f, 7, Frost.Tint("FAFAFA", 0f)),
                Name = Stage.Text(root, model, what.Name, TextAt, noted ? y + 7f : y, 16, UIWidget.Pivot.Left, Stage.White),
            };
            texts.Add(row.Name);
            if (noted)
                texts.Add(Stage.Text(root, model, what.Note, TextAt, y - 10f, 12, UIWidget.Pivot.Left, Frost.Tint("FAFAFA", Quiet)));

            if (what.On != null)
            {
                Stage.Piece(root, "checkboxB", BoxAt, y, Box * 2.4f, Box * 2.4f, 9, new Color(1f, 1f, 1f, 0.6f));
                Stage.Piece(root, "inv_slotBack", BoxAt, y, Box, Box, 10, new Color(0f, 0f, 0f, 0.6f));
                row.Tick = Stage.Piece(root, "checkbox_checkmarkA", BoxAt, y, Box * 1.05f, Box * 1.05f, 11, Stage.White);
            }
            else
            {
                Stage.Piece(root, "arrow_nav3_back", BoxAt, y, 34f, 34f, 9, Stage.White);
                Stage.Piece(root, "arrow_nav3", BoxAt, y, 34f, 34f, 10, Frost.Tint("FAFAFA", 0.7f));
            }

            if (what.Value != null && what.Change != null)
            {
                Stage.Piece(root, "arrow_nav2_back", LessAt, y, 34f, 34f, 9, Stage.White);
                Stage.Piece(root, "arrow_nav3_back", MoreAt, y, 34f, 34f, 9, Stage.White);
                row.Less = Stage.Piece(root, "arrow_nav2", LessAt, y, 34f, 34f, 10, Frost.Tint("FAFAFA", Off));
                row.More = Stage.Piece(root, "arrow_nav3", MoreAt, y, 34f, 34f, 10, Frost.Tint("FAFAFA", Off));
                row.Said = what.Value();
                row.Value = Stage.Text(root, model, row.Said, ValueAt, y, 16, UIWidget.Pivot.Center, Stage.White);
                texts.Add(row.Value);
            }
            rows.Add(row);
        }
        texts.Add(Stage.Text(root, model, $"{Key} closes", 0f, -top + 22f, 12, UIWidget.Pivot.Center, Frost.Tint("FAFAFA", Quiet)));

        foreach (Row row in rows)
            Paint(row, 1f);
        root.SetActive(true);
        foreach (UILabel text in texts)
            Ui.Finish(text);
    }

    /// <summary>One frame while the menu is open.</summary>
    public static void Work()
    {
        if (panel == null)
            return;
        float dt = Time.unscaledDeltaTime;
        if (panel.alpha < 1f)
            panel.alpha = Mathf.MoveTowards(panel.alpha, 1f, dt / FadeTime);

        bool known = Stage.Find(panel, Input.mousePosition, out Vector2 mouse);
        bool click = known && Input.GetMouseButtonDown(0);
        float wheel = known ? Input.mouseScrollDelta.y : 0f;
        Row? pressed = null;
        int turn = 0;
        foreach (Row row in rows)
        {
            bool over = known && Math.Abs(mouse.x) <= Width / 2f - 15f && Math.Abs(mouse.y - row.Y) < RowHigh / 2f;
            bool less = over && row.Value != null && Math.Abs(mouse.x - LessAt) <= ArrowReach;
            bool more = over && row.Value != null && Math.Abs(mouse.x - MoreAt) <= ArrowReach;
            row.Lit = Mathf.MoveTowards(row.Lit, over ? 1f : 0f, dt / FadeTime);
            row.LessLit = Mathf.MoveTowards(row.LessLit, less ? 1f : 0f, dt / FadeTime);
            row.MoreLit = Mathf.MoveTowards(row.MoreLit, more ? 1f : 0f, dt / FadeTime);
            // between the arrows nothing happens, so that a near miss doesn't flip the switch
            if (click && over && (less || more || row.Value == null || mouse.x < LessAt - ArrowReach || mouse.x > MoreAt + ArrowReach))
            {
                pressed = row;
                turn = less ? -1 : more ? 1 : 0;
            }
            else if (wheel != 0f && over && row.Value != null && pressed == null) // the wheel turns the picker of the line it points at
            {
                pressed = row;
                turn = Math.Sign(wheel);
            }
            Paint(row, dt / FadeTime);
        }

        if (pressed == null)
            return;
        // last, because the caller may close the menu from here
        if (turn != 0)
        {
            GameAudioManager.PlayGUIScroll();
            pressed.What.Change!(turn);
        }
        else
        {
            GameAudioManager.PlayGUIButtonClick();
            pressed.What.Flip();
        }
    }

    private static void Paint(Row row, float step)
    {
        bool on = row.What.On == null || row.What.On();
        float strength = Mathf.Lerp(on ? 1f : Off, 1f, row.Lit);
        Frost.Alpha(row.Light, 0.25f * row.Lit);
        Stage.Alpha(row.Name, strength);
        Frost.Alpha(row.Tick, Mathf.MoveTowards(row.Tick != null ? row.Tick.color.a : 0f, on ? 1f : 0f, step));
        if (row.Value == null)
            return;
        Stage.Alpha(row.Value, strength);
        Frost.Alpha(row.Less, Mathf.Lerp(Off, 1f, row.LessLit));
        Frost.Alpha(row.More, Mathf.Lerp(Off, 1f, row.MoreLit));
        string says = row.What.Value!();
        if (says == row.Said || string.IsNullOrEmpty(says))
            return;
        row.Said = says;
        row.Value.text = says;
        Ui.Finish(row.Value);
    }
}

/// <summary>One short line beside the mouse, above the open map.</summary>
internal static class Tip
{
    private const float Height = 30f, Side = 14f, Gap = 18f, Margin = 8f;
    private const float FadeTime = 0.2f, Stay = 2.5f;

    private static UIPanel? panel;
    private static float width, age;

    /// <summary>Shows the line and starts its time again. Throws when the game isn't ready; nothing is left behind then.</summary>
    public static void Show(MelonLogger.Instance log, string text)
    {
        float from = panel != null ? panel.alpha : 0f; // a new line in place of an old one doesn't blink
        Close();
        try
        {
            panel = Stage.Raise(log, "CheatsTip", out UILabel model);
            GameObject root = panel.gameObject;
            Frost.Pane pane = new(root, Stage.Make, 1);
            UILabel label = Stage.Text(root, model, text, 0f, 0f, 14, UIWidget.Pivot.Center, Stage.White);
            root.SetActive(true);
            Ui.Finish(label);
            width = label.printedSize.x + 2f * Side;
            pane.Resize(width, Height);
            panel.alpha = from;
            age = from * FadeTime;
            Place();
        }
        catch
        {
            Close();
            throw;
        }
    }

    /// <summary>Call every frame, also while no line is shown. Close it when the map closes.</summary>
    public static void Work()
    {
        if (panel == null)
            return;
        age += Time.unscaledDeltaTime;
        if (age >= Stay + FadeTime * 2f)
        {
            Close();
            return;
        }
        panel.alpha = Mathf.Clamp01(Math.Min(age / FadeTime, (Stay + FadeTime * 2f - age) / FadeTime));
        Place();
    }

    public static void Close() => Stage.Remove(ref panel);

    /// <summary>Above and right of the mouse, because the map's own windows open below it; turned around at the screen's edges.</summary>
    private static void Place()
    {
        if (panel == null || !Stage.Find(panel, Input.mousePosition, out Vector2 mouse) || !Stage.Find(panel, Vector3.zero, out Vector2 low)
            || !Stage.Find(panel, new Vector3(Screen.width, Screen.height), out Vector2 high))
            return;
        float x = mouse.x + Gap + width / 2f, y = mouse.y + Gap + Height / 2f;
        if (x + width / 2f > high.x - Margin)
            x = mouse.x - Gap - width / 2f;
        if (y + Height / 2f > high.y - Margin)
            y = mouse.y - Gap - Height / 2f;
        x = Mathf.Max(x, low.x + Margin + width / 2f);
        y = Mathf.Max(y, low.y + Margin + Height / 2f);
        Transform root = panel.transform;
        root.localPosition = root.TransformPointIn(new Vector2(x, y));
    }
}

internal static class StageMath
{
    /// <summary>A point in a transform's own units, in the units of its parent, which its position is given in.</summary>
    public static Vector3 TransformPointIn(this Transform own, Vector2 at) =>
        own.localPosition + own.localRotation * Vector3.Scale(new Vector3(at.x, at.y, 0f), own.localScale);
}
