using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace ModsPage;

/// <summary>
/// The list of all hotkeys: each key on a small plate and what it does, grouped by mod, in the dark, open look of the
/// Mods page. It lies over the screen it was opened on, takes every click, and closes with its button, Enter, Esc or a
/// right click. A list that is longer than the screen scrolls with the wheel or the arrow keys.
/// Open may throw; Tick, Shown and Close don't need anything but each other.
/// </summary>
internal static class KeyWindow
{
    private const float HalfWide = 540f; // what a screen needs to be wide on either side; on a narrower one all gets smaller
    private const float TitleX = -500f, TitleY = 315f;
    private const float Top = 268f, Bottom = -262f, View = Top - Bottom, LineHigh = 30f, GroupGap = 14f;
    private const float ModX = -500f, ModWide = 150f, KeysRight = -120f, KeysWide = 216f, TextX = -96f, WhereX = 270f, End = 500f;
    private const float PlateHigh = 24f, PlateLeast = 34f, PlateAir = 18f, PlusWide = 18f;
    private const float FootY = -317f, CloseX = 446f, BarX = 522f;
    private const float Rest = 0.47f;
    private const int WheelLines = 3;
    private const string Foot = "You can change keys and open this list again in Options, Mods";

    /// <summary>One hotkey's line. At: how far its top lies under the top of the list.</summary>
    private sealed class Line
    {
        public GameObject Holder = null!;
        public float At;
        public UILabel? Where;
        public UILabel Mod = null!, Text = null!;
        public bool First;
        public readonly List<UILabel> Keys = new();
        public readonly List<UITexture?> Plates = new();
        public readonly List<UILabel> Pluses = new();
    }

    private static readonly List<Line> lines = new();
    private static UIPanel? panel;
    private static GameObject? over;
    private static UITexture? closeFill, thumb;
    private static UILabel? closeText;
    private static float scroll, high, closeLit, thumbHigh;
    private static int openedAt, lastTick;
    private static bool armed, leaving;

    /// <summary>True until it is gone.</summary>
    public static bool Shown => panel != null;

    /// <summary>
    /// Builds and shows it over the given screen; the text is a model for the font. False when no mod has a key.
    /// May throw: nothing of it is left then.
    /// </summary>
    public static bool Open(GameObject under, UILabel model, MelonLogger.Instance log)
    {
        Close();
        if (under == null || model == null || !under.activeInHierarchy)
            return false;
        IReadOnlyList<KeyGroup> groups = Settings.Keys();
        if (groups == null || groups.Count == 0)
            return false;
        try
        {
            over = under;
            Build(under, model, log, groups);
        }
        catch
        {
            Close();
            throw;
        }
        return true;
    }

    /// <summary>Takes it away at once.</summary>
    public static void Close()
    {
        Stage.Remove(ref panel);
        lines.Clear();
        over = null;
        closeFill = thumb = null;
        closeText = null;
        scroll = high = closeLit = 0f;
        armed = leaving = false;
    }

    /// <summary>One frame. Does nothing while it is closed, and nothing the second time in a frame.</summary>
    public static void Tick()
    {
        if (panel == null || lastTick == Time.frameCount)
            return;
        lastTick = Time.frameCount;
        // the screen under it was closed or left: the list goes with it
        if (over == null || !over.activeInHierarchy)
        {
            Close();
            return;
        }

        float step = Time.unscaledDeltaTime / Stage.FadeTime;
        if (leaving)
        {
            panel.alpha = Mathf.MoveTowards(panel.alpha, 0f, step * 1.5f);
            if (panel.alpha <= 0.01f)
                Close();
            return;
        }
        if (panel.alpha < 1f)
            panel.alpha = Mathf.MoveTowards(panel.alpha, 1f, step);

        bool known = Stage.Find(panel, Input.mousePosition, out Vector2 mouse);
        bool onClose = known && Math.Abs(mouse.x - CloseX) <= 48f && Math.Abs(mouse.y - FootY) <= 18f;
        closeLit = Mathf.MoveTowards(closeLit, onClose ? 1f : 0f, step);
        Frost.Alpha(closeFill, 0.16f * closeLit);
        Stage.Alpha(closeText, Mathf.Lerp(Rest, 1f, closeLit));

        // the press that opened it isn't meant for it
        if (!armed)
        {
            armed = Time.frameCount != openedAt && !Input.GetKey(KeyCode.Return) && !Input.GetKey(KeyCode.KeypadEnter) && !Input.GetKey(KeyCode.Escape)
                && !Input.GetMouseButton(0) && !Input.GetMouseButton(1);
            return;
        }
        if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetMouseButtonDown(1)
            || (onClose && Input.GetMouseButtonDown(0)))
        {
            GameAudioManager.PlayGUIButtonBack();
            leaving = true;
            return;
        }

        float last = Math.Max(0f, high - View);
        if (last <= 0f)
            return;
        float wheel = Input.mouseScrollDelta.y;
        int move = (wheel < 0f ? WheelLines : wheel > 0f ? -WheelLines : 0)
            + (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S) ? 1 : 0) - (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W) ? 1 : 0)
            + (Input.GetKeyDown(KeyCode.PageDown) ? 10 : 0) - (Input.GetKeyDown(KeyCode.PageUp) ? 10 : 0);
        if (move == 0)
            return;
        float next = Math.Clamp(scroll + move * LineHigh, 0f, last);
        if (Math.Abs(next - scroll) < 0.5f)
            return;
        scroll = next;
        Place();
        GameAudioManager.PlayGUIScroll();
    }

    private static void Build(GameObject under, UILabel model, MelonLogger.Instance log, IReadOnlyList<KeyGroup> groups)
    {
        panel = Stage.Raise(log, under, "ModsPageKeys");
        GameObject root = panel.gameObject;
        if (Stage.Find(panel, new Vector3(Screen.width / 2f, Screen.height / 2f), out Vector2 middle))
            Stage.Shift(panel, middle);
        Stage.Find(panel, new Vector3(Screen.width, Screen.height), out Vector2 corner);
        if (corner.y > 10f && Mathf.Abs(corner.y - 360f) > 4f) // the screen is 720 of these units high, whatever the screen under it counts in
        {
            float fit = corner.y / 360f;
            root.transform.localScale *= fit;
            corner /= fit;
        }
        if (corner.x > 10f && corner.x < HalfWide)
        {
            float smaller = corner.x / HalfWide;
            root.transform.localScale *= smaller;
            corner /= smaller;
        }

        // a screen of its own, like the Mods page: nothing behind it shows, and no click reaches it
        UITexture back = Ui.Back(root, Stage.Make, 1, Frost.Tint("050809"));
        back.SetDimensions((int)(Math.Max(corner.x, HalfWide) * 2f) + 60, (int)(Math.Max(corner.y, 360f) * 2f) + 60);
        BoxCollider wall = back.gameObject.AddComponent<BoxCollider>();
        wall.isTrigger = true;
        wall.size = new Vector3(back.width, back.height, 1f);
        Stage.Piece(root, "bg_texture1", 150f, -30f, 820f, 860f, 2, Frost.Tint("7F9690", 0.07f));
        Stage.Piece(root, "bg_texture1", -300f, -70f, 660f, 700f, 2, Frost.Tint("7F9690", 0.05f));

        Color clear = Frost.Tint("FAFAFA", 0f);
        Stage.Piece(root, "backHeader", TitleX + 62f, TitleY + 6f, 170f, 150f, 3, Frost.Tint("FAFAFA", 0.6f));
        Stage.Text(root, model, "HOTKEYS", TitleX, TitleY, 22, UIWidget.Pivot.Left, Stage.White);

        float at = 0f;
        for (int g = 0; g < groups.Count; g++)
        {
            KeyGroup group = groups[g];
            if (group?.Lines == null || group.Lines.Count == 0)
                continue;
            if (lines.Count > 0)
                at += GroupGap;
            bool first = true;
            foreach (KeyLine key in group.Lines)
            {
                if (key == null)
                    continue;
                lines.Add(MakeLine(root, model, group, key, first, lines.Count > 0, at));
                first = false;
                at += LineHigh;
            }
        }
        if (lines.Count == 0)
            throw new InvalidOperationException("The list of hotkeys came out empty.");
        high = at;

        if (high > View)
        {
            Stage.Piece(root, "scrollbar_back", BarX, (Top + Bottom) / 2f, 11f, View - 8f, 8, Frost.Tint("FAFAFA", 0.03f));
            thumbHigh = Math.Max(30f, View * View / high);
            thumb = Stage.Piece(root, "scrollbar_thumb", BarX, Top, 10f, thumbHigh, 9, Frost.Tint("FAFAFA", 0.24f));
        }

        UILabel foot = Stage.Text(root, model, Foot, ModX, FootY, 13, UIWidget.Pivot.Left, Stage.Quiet);
        Stage.Piece(root, "menuButtonBack_outer", CloseX, FootY, 143f, 82f, 9, Frost.Tint("FAFAFA", 0.6f));
        Stage.Piece(root, "menuButtonBack_fill", CloseX, FootY, 109f, 38f, 8, new Color(0f, 0f, 0f, 0.6f));
        closeFill = Stage.Piece(root, "menuButtonBack_fill", CloseX, FootY, 109f, 38f, 10, clear);
        closeText = Stage.Text(root, model, "CLOSE", CloseX, FootY, 15, UIWidget.Pivot.Center, Stage.Quiet);

        root.SetActive(true); // still invisible, Tick fades it in; texts are measured best while they're on
        Measure(foot, CloseX - 80f - ModX);
        foreach (Line line in lines)
            Arrange(line);
        Place();
        openedAt = lastTick = Time.frameCount;
    }

    /// <summary>The parts of one line, each in its place but for the keys: those are set out once their words are measured.</summary>
    private static Line MakeLine(GameObject root, UILabel model, KeyGroup group, KeyLine key, bool first, bool ruled, float at)
    {
        GameObject holder = NGUITools.AddChild(root);
        holder.name = "Key";
        const float y = -LineHigh / 2f;
        Line line = new() { Holder = holder, At = at, First = first };
        if (first && ruled)
            Stage.Piece(holder, "linebreak_description", 0f, GroupGap / 2f, End - ModX + 20f, 8f, 4, Frost.Tint("DEE0E1", 0.1f));
        // every line knows its mod: the name shows on a mod's first line, and on the top line after scrolling
        line.Mod = Stage.Text(holder, model, (group.Title ?? "").ToUpperInvariant(), ModX, y, 14, UIWidget.Pivot.Left, Frost.Tint("FAFAFA", 0.7f));
        IReadOnlyList<string> names = key.Keys ?? Array.Empty<string>();
        for (int i = 0; i < names.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(names[i]))
                continue;
            if (line.Keys.Count > 0)
                line.Pluses.Add(Stage.Text(holder, model, "+", KeysRight, y, 13, UIWidget.Pivot.Center, Stage.Quiet));
            line.Plates.Add(Stage.Piece(holder, "inv_statBack", KeysRight, y, PlateLeast, PlateHigh, 8, Frost.Tint("9CB0AE", 0.2f), 20));
            line.Keys.Add(Stage.Text(holder, model, names[i].Trim().ToUpperInvariant(), KeysRight, y, 13, UIWidget.Pivot.Center, Stage.White));
        }
        line.Text = Stage.Text(holder, model, key.Text ?? "", TextX, y, 15, UIWidget.Pivot.Left, Stage.Grey);
        if (!string.IsNullOrWhiteSpace(key.Where))
            line.Where = Stage.Text(holder, model, key.Where.Trim(), WhereX, y, 13, UIWidget.Pivot.Left, Stage.Quiet);
        return line;
    }

    /// <summary>Sets a line's keys out from the right, each plate as wide as its word, and keeps every text inside its place.</summary>
    private static void Arrange(Line line)
    {
        const float y = -LineHigh / 2f;
        float[] wide = new float[line.Keys.Count];
        float all = Math.Max(0, line.Keys.Count - 1) * PlusWide;
        for (int i = 0; i < line.Keys.Count; i++)
        {
            Measure(line.Keys[i], 1000f);
            wide[i] = Math.Max(PlateLeast, line.Keys[i].printedSize.x + PlateAir);
            all += wide[i];
        }
        // more keys than there is room for: all of them get smaller together
        float fit = Math.Min(1f, KeysWide / Math.Max(1f, all)), x = KeysRight;
        for (int i = line.Keys.Count - 1; i >= 0; i--)
        {
            float w = Math.Max(22f, wide[i] * fit); // a plate's edges need this much
            Frost.Size(line.Plates[i], w, PlateHigh);
            Frost.Move(line.Plates[i], x - w / 2f, y);
            line.Keys[i].transform.localScale = new Vector3(fit, fit, 1f);
            Stage.Move(line.Keys[i], x - w / 2f, y);
            x -= w;
            if (i > 0)
            {
                Stage.Move(line.Pluses[i - 1], x - PlusWide * fit / 2f, y);
                x -= PlusWide * fit;
            }
        }
        Measure(line.Mod, ModWide);
        Measure(line.Text, (line.Where != null ? WhereX - 16f : End) - TextX);
        if (line.Where != null)
            Measure(line.Where, End - WhereX);
    }

    /// <summary>Has a text measured, and makes one that is too wide for its place smaller. An empty one is left alone.</summary>
    private static void Measure(UILabel label, float width)
    {
        if (string.IsNullOrWhiteSpace(label.text))
            return;
        Ui.Finish(label);
        Stage.Fit(label, width);
    }

    /// <summary>Puts every line where the scrolling has it. A line that wouldn't fit whole isn't shown.</summary>
    private static void Place()
    {
        bool topmost = true;
        foreach (Line line in lines)
        {
            float from = line.At - scroll;
            bool shown = from >= -0.5f && from + LineHigh <= View + 0.5f;
            if (line.Holder.activeSelf != shown)
                line.Holder.SetActive(shown);
            if (!shown)
                continue;
            line.Holder.transform.localPosition = new Vector3(0f, Top - from, 0f);
            Stage.Show(line.Mod, line.First || topmost);
            topmost = false;
        }
        float last = Math.Max(0f, high - View);
        if (thumb != null && last > 0f)
            Frost.Move(thumb, BarX, Top - thumbHigh / 2f - (View - thumbHigh) * (scroll / last));
    }
}
