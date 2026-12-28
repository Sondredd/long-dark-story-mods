using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SleepPreview;

/// <summary>
/// The forecast on the sleep screen: the time you wake up, beside the hours, and under the game's own box one bar each
/// for warmth, food and water. A bar shows what you have now; the part you will lose is in the red the game's own bars
/// use for a loss, a gain is pale like the rest arc. A warning stands under its bar in the warning colour.
/// Call Show every frame while the screen is open; it only touches what changed. Hide takes everything away.
/// </summary>
internal static class SleepUi
{
    private const int Columns = 3;

    // all places are in the units of the screen's own middle part (m_OffsetTransform), measured from the game's layout
    private const float WakeX = 122f, WakeNameY = 4f, WakeY = -13f; // right of the arrow that adds an hour
    private const float StripWide = 500f, StripTop = -264f, StripHigh = 62f, StripHighWarned = 80f; // the game's box ends at -237
    private const float Apart = 166f, NameDown = 14f, BarDown = 28f, TextDown = 44f, WarningDown = 61f;
    private const float BarWide = 130f, BarHigh = 28f, BarFrom = 43f / 280f, BarUntil = 240f / 280f; // where the line lies in the game's picture
    private const float BarFull = BarWide / (BarUntil - BarFrom), Fine = 0.25f;
    private const float RoomWide = 156f, MarkSide = 16f;

    /// <summary>The game's font draws its letters this share of their size too high.</summary>
    private const float TextDrop = 0.11f;

    private static readonly Color Ink = Frost.Tint("FAFAFA"), Soft = Frost.Tint("FAFAFA", 0.8f);
    private static readonly Color Label = Frost.Tint("6E837C"); // the colour of this screen's own "Calorie Store", "Feels like"
    private static readonly Color Alarm = Frost.Tint("E0652B"); // the orange of the game's own sign for danger
    private static readonly Color Loss = Frost.Tint("A3343B"); // what the game's own bars show a loss in
    private static readonly Color Gain = Frost.Tint("FAFAFA", 0.4f); // as the pale arc on the rest ring

    private sealed class Column
    {
        public float X;
        public UILabel Name = null!, Text = null!, Warning = null!;
        public UITexture? Kept, Change, Mark;
        public Rect Cell;
        public string? SaidName, SaidText, SaidWarning;
        public int NowAt = -1, AfterAt = -1;
    }

    private static readonly MelonLogger.Instance log = new("Sleep Preview");
    private static readonly Column[] columns = new Column[Columns];
    private static Panel_Rest? owner;
    private static GameObject? root;
    private static UITexture? strip;
    private static UILabel? wakeName, wake;
    private static Shader? shader;
    private static string? saidWake;
    private static bool saidSleeping, warned, failed;

    public static void Show(Panel_Rest panel, Forecast f)
    {
        if (failed || panel == null || f == null)
            return;
        try
        {
            if (root == null || owner == null || owner.Pointer != panel.Pointer)
                Build(panel);

            // only while the hours can be chosen: the game takes its own parts away while the time passes
            GameObject? hours = panel.m_RestDurationLabel;
            bool shown = hours == null || hours.activeInHierarchy;
            if (root!.activeSelf != shown)
                root.SetActive(shown);
            if (shown)
                Fill(f);
        }
        catch (Exception ex)
        {
            failed = true;
            Hide();
            log.Error($"The forecast on the sleep screen is off until the next launch: {ex}");
        }
    }

    /// <summary>Takes everything away.</summary>
    public static void Hide()
    {
        GameObject? old = root;
        root = null;
        owner = null;
        strip = null;
        wakeName = wake = null;
        saidWake = null;
        Array.Clear(columns, 0, columns.Length);
        if (old == null)
            return;
        old.SetActive(false);
        UnityEngine.Object.Destroy(old);
    }

    private static void Build(Panel_Rest panel)
    {
        Hide();
        UILabel? model = panel.m_TemperatureLabel;
        if (model == null)
            model = panel.m_CalorieReservesLabel;
        if (model == null)
            model = panel.m_ConditionLabel;
        if (model == null)
            throw new InvalidOperationException("The sleep screen has no text to copy.");
        if (shader == null)
            shader = Shader.Find("Unlit/Transparent Colored");
        if (shader == null)
            throw new InvalidOperationException("The menu's shader wasn't found.");
        Frost.Load(log);

        Transform middle = panel.m_OffsetTransform != null ? panel.m_OffsetTransform : panel.transform;
        GameObject holder = NGUITools.AddChild(middle.gameObject);
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the menus
        holder.name = "SleepPreviewForecast";
        root = holder;
        owner = panel;

        wakeName = Text(holder, model, 10, UIWidget.Pivot.Left, Label);
        wake = Text(holder, model, 16, UIWidget.Pivot.Left, Ink);
        Move(wakeName, WakeX, WakeNameY);
        Move(wake, WakeX, WakeY);

        // the same dark plate as the game's own box above it
        strip = Piece(holder, "inv_statBack", 0f, 0f, StripWide, StripHigh, 2, new Color(0f, 0f, 0f, 0.47f), 20);
        for (int i = 0; i < Columns; i++)
        {
            float x = (i - (Columns - 1) / 2f) * Apart;
            Column one = columns[i] = new Column { X = x };
            one.Name = Text(holder, model, 10, UIWidget.Pivot.Center, Label);
            one.Text = Text(holder, model, 12, UIWidget.Pivot.Center, Soft);
            one.Warning = Text(holder, model, 12, UIWidget.Pivot.Center, Alarm);
            Move(one.Name, x, StripTop - NameDown);
            Move(one.Text, x, StripTop - TextDown);
            Piece(holder, "progressbar_horizontal2", x, StripTop - BarDown, BarFull, BarHigh, 20, Frost.Tint("8A9296", 0.45f));
            one.Kept = Piece(holder, "progressbar_horizontal1", x, StripTop - BarDown, BarFull, BarHigh, 21, Soft);
            one.Change = Piece(holder, "progressbar_horizontal1", x, StripTop - BarDown, BarFull, BarHigh, 22, Loss);
            one.Mark = Piece(holder, "icoMap_SprayPaint_Danger", x, StripTop - WarningDown, MarkSide, MarkSide, 23, Color.white);
            if (one.Kept != null)
            {
                one.Cell = one.Kept.uvRect;
                // finer than whole units, so the two parts of a bar meet without a gap
                one.Kept.transform.localScale = new Vector3(Fine, Fine, 1f);
                if (one.Change != null)
                    one.Change.transform.localScale = new Vector3(Fine, Fine, 1f);
            }
        }
        warned = false;
        Fit(false);
        holder.SetActive(true);
    }

    private static void Fill(Forecast f)
    {
        string time = f.Wake ?? "";
        if (time != saidWake || f.Sleeping != saidSleeping)
        {
            saidWake = time;
            saidSleeping = f.Sleeping;
            Write(wakeName!, time.Length > 0 ? f.Sleeping ? "WAKE UP" : "UNTIL" : "");
            Write(wake!, time);
        }

        bool any = false;
        for (int i = 0; i < Columns; i++)
        {
            Column one = columns[i];
            bool has = f.Rows != null && i < f.Rows.Length;
            Row row = has ? f.Rows![i] : default;
            string name = row.Name ?? "", text = row.Text ?? "", warning = row.Warning ?? "";
            any |= warning.Length > 0;
            if (name != one.SaidName)
            {
                one.SaidName = name;
                Write(one.Name, name.ToUpperInvariant());
            }
            if (text != one.SaidText)
            {
                one.SaidText = text;
                Write(one.Text, text);
                Narrow(one.Text, RoomWide);
            }
            if (warning != one.SaidWarning)
            {
                one.SaidWarning = warning;
                Write(one.Warning, warning);
                Narrow(one.Warning, RoomWide - MarkSide - 4f);
                // the sign and the words together are in the middle
                float wide = warning.Length > 0 ? Mathf.Min(RoomWide - MarkSide - 4f, one.Warning.printedSize.x) : 0f;
                Move(one.Warning, one.X + (MarkSide + 4f) / 2f, StripTop - WarningDown);
                Frost.Move(one.Mark, one.X - wide / 2f - 2f, StripTop - WarningDown + 1f);
                Frost.Show(one.Mark, warning.Length > 0);
            }
            Bar(one, has ? Mathf.Clamp01(row.Now) : 0f, has ? Mathf.Clamp01(row.After) : 0f);
        }
        if (any != warned)
            Fit(any);
    }

    /// <summary>The plate is only as high as what stands on it.</summary>
    private static void Fit(bool withWarning)
    {
        warned = withWarning;
        float high = withWarning ? StripHighWarned : StripHigh;
        Frost.Size(strip, StripWide, high);
        Frost.Move(strip, 0f, StripTop - high / 2f + 4f);
    }

    /// <summary>What stays is bright; what goes is red, what comes is pale.</summary>
    private static void Bar(Column one, float now, float after)
    {
        int nowAt = Mathf.RoundToInt(now * BarWide * 2f), afterAt = Mathf.RoundToInt(after * BarWide * 2f); // half units
        if (nowAt == one.NowAt && afterAt == one.AfterAt)
            return;
        one.NowAt = nowAt;
        one.AfterAt = afterAt;
        float low = Math.Min(nowAt, afterAt) / (BarWide * 2f), high = Math.Max(nowAt, afterAt) / (BarWide * 2f);
        Part(one, one.Kept, 0f, low);
        Part(one, one.Change, low, high);
        if (one.Change != null && afterAt != nowAt)
            one.Change.color = afterAt < nowAt ? Loss : Gain;
    }

    /// <summary>Shows the bar's picture between two shares of its length.</summary>
    private static void Part(Column one, UITexture? part, float from, float until)
    {
        if (part == null)
            return;
        bool some = until - from > 0.001f;
        Frost.Show(part, some);
        if (!some)
            return;
        float a = from <= 0f ? 0f : BarFrom + from * (BarUntil - BarFrom), b = BarFrom + until * (BarUntil - BarFrom);
        part.uvRect = new Rect(one.Cell.x + one.Cell.width * a, one.Cell.y, one.Cell.width * (b - a), one.Cell.height);
        Frost.Size(part, BarFull * (b - a), BarHigh);
        Frost.Move(part, one.X - BarFull / 2f + BarFull * (a + b) / 2f, StripTop - BarDown);
    }

    private static UITexture? Piece(GameObject parent, string sprite, float x, float y, float width, float height, int depth, Color color, int edge = 0)
    {
        UITexture? part = Frost.Piece(parent, Make, sprite, depth, color, edge, edge);
        Frost.Size(part, width, height);
        Frost.Move(part, x, y);
        return part;
    }

    private static UITexture Make(GameObject parent, string name, Texture picture, Rect cell, float width, float height, int at, Color color) =>
        Ui.Texture(shader!, parent, name, picture, cell, width, height, at, color);

    private static UILabel Text(GameObject parent, UILabel model, int size, UIWidget.Pivot pivot, Color color)
    {
        UILabel label = Ui.Label(parent, model, 24, size, pivot, color);
        label.fontSizeAsianOverride = label.fontSizeCyrillicOverride = label.fontSizeInuktitutOverride = 0;
        label.spacingY = 0;
        return label;
    }

    private static void Move(UILabel label, float x, float y) =>
        label.transform.localPosition = new Vector3(x, y - label.fontSize * TextDrop, 0f);

    private static void Write(UILabel label, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            label.text = " ";
            return;
        }
        label.text = text;
        Ui.Finish(label);
    }

    /// <summary>Makes a text that came out too wide smaller, so that it never runs into its neighbour.</summary>
    private static void Narrow(UILabel label, float width)
    {
        float scale = Mathf.Min(1f, width / Mathf.Max(1f, label.printedSize.x));
        label.transform.localScale = new Vector3(scale, scale, 1f);
    }
}
