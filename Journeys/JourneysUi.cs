using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Journeys;

/// <summary>What the strip and the card both need: a layer of their own above the open map, and where the mouse is on it.</summary>
internal static class Stage
{
    public const float FadeTime = 0.2f;

    /// <summary>The game's font draws its letters this share of their size too high.</summary>
    private const float TextDrop = 0.11f;

    public static readonly Color White = Frost.Tint("FAFAFA"), Grey = Frost.Tint("C8C8C8"), Quiet = Frost.Tint("FAFAFA", 0.47f);

    private static Shader? shader;
    private static Camera? eye;

    /// <summary>An empty layer above every open screen. It is off; switch it on when it's finished.</summary>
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

        int depth = 0, order = 0, layer = hud.gameObject.layer;
        Il2CppSystem.Collections.Generic.List<UIPanel> open = UIPanel.list;
        for (int i = 0; i < open.Count; i++)
        {
            UIPanel other = open[i];
            if (other == null || other.gameObject.layer != layer)
                continue;
            depth = Math.Max(depth, other.depth);
            order = Math.Max(order, other.sortingOrder);
        }

        // beside the HUD and not on it, because the HUD hides itself
        GameObject holder = NGUITools.AddChild(hud.transform.parent.gameObject);
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the menus
        holder.name = name;
        holder.layer = layer;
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
        label.transform.localPosition = new Vector3(x, y - (label.pivot == UIWidget.Pivot.TopLeft ? 0f : label.fontSize * TextDrop), 0f);

    /// <summary>Changes a text and returns how wide it came out.</summary>
    public static float Write(UILabel label, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            label.text = " ";
            return 0f;
        }
        label.text = text;
        Ui.Finish(label);
        return label.printedSize.x;
    }

    /// <summary>Makes a text that came out too wide smaller, so that it never runs out of its window.</summary>
    public static void Fit(UILabel label, float width)
    {
        float scale = Mathf.Min(1f, width / Mathf.Max(1f, label.printedSize.x));
        label.transform.localScale = new Vector3(scale, scale, 1f);
    }

    /// <summary>A point of the screen, such as the mouse, in the layer's own units.</summary>
    public static bool Find(UIPanel panel, Vector3 screen, out Vector2 at)
    {
        at = Vector2.zero;
        if (eye == null)
            eye = NGUITools.FindCameraForLayer(panel.gameObject.layer);
        if (eye == null)
            return false;
        Vector3 found = panel.transform.InverseTransformPoint(eye.ScreenToWorldPoint(new Vector3(screen.x, screen.y, 0f)));
        at = new Vector2(found.x, found.y);
        return true;
    }

    /// <summary>Moves the layer so that its own point lies in the middle.</summary>
    public static void Shift(UIPanel panel, Vector2 at)
    {
        Transform own = panel.transform;
        own.localPosition += own.localRotation * Vector3.Scale(new Vector3(at.x, at.y, 0f), own.localScale);
    }

    /// <summary>A key on a small misty plate, like the checkboxes.</summary>
    public static UILabel Key(GameObject parent, UILabel model, string key, float x, float y, List<GameObject>? parts = null)
    {
        const float Side = 22f;
        UITexture? mist = Piece(parent, "checkboxB", x, y, Side * 2.4f, Side * 2.4f, 9, new Color(1f, 1f, 1f, 0.6f));
        UITexture? plate = Piece(parent, "inv_slotBack", x, y, Side, Side, 10, new Color(0f, 0f, 0f, 0.6f));
        UILabel text = Text(parent, model, key, x, y, 14, UIWidget.Pivot.Center, White);
        if (parts != null)
        {
            if (mist != null)
                parts.Add(mist.gameObject);
            if (plate != null)
                parts.Add(plate.gameObject);
            parts.Add(text.gameObject);
        }
        return text;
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

/// <summary>
/// What the trip takes of one of your needs. Name is Warmth, Energy, Water or Food; Now and After go from 0 to 1, full is
/// good. Short means that you can't afford it.
/// </summary>
public readonly record struct Cost(string Name, string Value, float Now, float After, bool Short);

/// <summary>
/// The strip at the bottom of the open map. It offers a journey, then shows how far you are, or says why it can't go on.
/// It's made once and changed after that; call Close when the map closes.
/// </summary>
internal static class Bar
{
    private enum Kind { None, Offer, Going, Say }

    private const float Tall = 60f, Low = 34f; // heights with two lines and with one
    private const float Floor = 24f; // from the bottom of the screen
    private const float GoingWide = 380f, SayFor = 3f;
    private const float Corner = 160f, UnderDown = 20f; // what the map's own Back button needs at the side; how much higher a strip with its warning below is
    private const float KeyAt = 32f, TextAt = 58f, Side = 22f, Between = 26f;
    private const float LineHigh = 34f, LineFrom = 43f / 280f, LineUntil = 240f / 280f; // where the line lies in the game's picture

    private const int MostCosts = 4;
    private const float CostWide = 88f, CostBar = 58f, CostBarHigh = 20f, CostGap = 24f; // one need: its icon, the value and a bar under it
    private static readonly Color Alarm = Frost.Tint("E0652B"); // of the game's own sign for danger

    /// <summary>One need on the strip. Remembers what it shows, so that only a change costs time.</summary>
    private sealed class Entry
    {
        public UITexture? Icon, Back, Spent, Left;
        public UILabel Value = null!;
        public Rect Cell;
        public float X;
        public string Name = "", Said = "";
        public int SpentAt = -1, LeftAt = -1;
        public bool Short, Shown = true;
    }

    private static readonly List<Entry> entries = new();
    private static int shownCosts = -1;
    private static readonly List<GameObject> offerParts = new(), warningParts = new(), goingParts = new();
    private static UIPanel? panel;
    private static Frost.Pane? pane;
    private static UITexture? light, mark, fill, lineBack;
    private static UILabel? title, detail, warning, key;
    private static Rect fillCell;
    private static Kind kind;
    private static string saidTitle = "", saidDetail = "", saidWarning = "", saidKey = "";
    private static float wide, high, lit, age, lineLong, lineX, goingWide;
    private static int lineAt = -1;

    /// <summary>Whether the mouse is on the strip. Hold other clicks on the map off while it is.</summary>
    public static bool Over { get; private set; }

    /// <summary>True for the one frame in which the offer was clicked.</summary>
    public static bool Clicked { get; private set; }

    /// <summary>Offers a journey. The whole strip is a button. The warning may be empty.</summary>
    public static void Offer(MelonLogger.Instance log, string title, string detail, string warning, string key, Cost[]? costs = null)
    {
        int count = Math.Min(costs?.Length ?? 0, MostCosts);
        if (panel != null && kind == Kind.Offer && title == saidTitle && detail == saidDetail && warning == saidWarning && key == saidKey && count == shownCosts)
        {
            ShowCosts(costs, count);
            return;
        }
        StartOffer(log, title, detail, warning, key, count);
        ShowCosts(costs, count);
    }

    private static void StartOffer(MelonLogger.Instance log, string title, string detail, string warning, string key, int count) => Guard(() =>
    {
        Ready(log, Kind.Offer);
        (saidTitle, saidDetail, saidWarning, saidKey) = (title, detail, warning, key);
        bool warned = !string.IsNullOrEmpty(warning);
        Show(offerParts, true);
        Show(goingParts, false);
        Show(warningParts, warned);
        float head = Stage.Write(Bar.title!, title.ToUpperInvariant()), words = Stage.Write(Bar.detail!, detail);
        float alarm = warned ? Stage.Write(Bar.warning!, warning) : 0f;
        Stage.Write(Bar.key!, key);
        float needs = count > 0 ? CostGap + count * CostWide : 0f;
        Bar.warning!.transform.localScale = Vector3.one;

        // a long way with a warning doesn't fit beside the map's Back button: then the warning goes under the texts
        float most = Most(), room = warned ? Between + 34f + alarm : 0f;
        bool under = warned && TextAt + Math.Max(head, words) + needs + room + Side > most;
        if (under)
            room = 0f;
        float fits = Math.Max(120f, most - TextAt - needs - room - Side);
        Stage.Fit(Bar.detail!, fits);
        if (under)
            Stage.Fit(Bar.warning!, fits - 24f);
        float text = Math.Max(Math.Min(head, fits), Math.Min(words, fits));
        if (under)
            text = Math.Max(text, 24f + Math.Min(alarm, fits - 24f));
        float tall = under ? Tall + UnderDown : Tall, up = under ? UnderDown / 2f : 0f;
        Resize(TextAt + text + needs + room + Side, tall);
        float left = -wide / 2f;
        PlaceCosts(count, left + TextAt + text + CostGap);
        Stage.Move(Bar.title!, left + TextAt, 11f + up);
        Stage.Move(Bar.detail!, left + TextAt, -11f + up);
        if (warned)
        {
            float from = under ? left + TextAt : left + TextAt + text + needs + Between, side = under ? 20f : 30f;
            Frost.Size(mark, side, side);
            Frost.Move(mark, from + (under ? 8f : 12f), under ? -32f + up : 0f);
            Stage.Move(Bar.warning!, from + (under ? 24f : 34f), under ? -33f + up : 0f);
        }
        Frost.Size(light, wide - 12f, tall - 12f);
        foreach (GameObject part in offerParts)
        {
            if (light == null || part.Pointer != light.gameObject.Pointer)
                part.transform.localPosition = new Vector3(left + KeyAt, part.transform.localPosition.y, 0f);
        }
    });

    /// <summary>The strip on the way. Call it every frame; it only touches what changed.</summary>
    public static void Going(MelonLogger.Instance log, string title, string detail, float share, Cost[]? costs = null)
    {
        int count = Math.Min(costs?.Length ?? 0, MostCosts);
        if (panel == null || kind != Kind.Going || title != saidTitle || detail != saidDetail || count != shownCosts)
            StartGoing(log, title, detail, count);
        ShowCosts(costs, count);
        int at = Mathf.RoundToInt(Mathf.Clamp01(share) * lineLong * 2f); // half units, about one dot on a large screen
        if (at == lineAt || fill == null)
            return;
        lineAt = at;
        float full = lineLong / (LineUntil - LineFrom), shown = LineFrom + at / 2f / full;
        fill.uvRect = new Rect(fillCell.x, fillCell.y, fillCell.width * shown, fillCell.height);
        Frost.Size(fill, full * shown, LineHigh);
        Frost.Move(fill, lineX - full * (1f - shown) / 2f, -13f);
    }

    private static void StartGoing(MelonLogger.Instance log, string title, string detail, int count) => Guard(() =>
    {
        bool fresh = panel == null || kind != Kind.Going || count != shownCosts;
        Ready(log, Kind.Going);
        (saidTitle, saidDetail) = (title, detail);
        float text = Stage.Write(Bar.title!, title.ToUpperInvariant()), width = Stage.Write(Bar.detail!, detail);
        float needs = count > 0 ? CostGap + count * CostWide : 0f;
        // as wide as its two texts need, in steps so that it doesn't twitch, and never into the map's Back button
        float want = Mathf.Ceil((text + 16f + width + 2f * Side) / 20f) * 20f;
        want = Mathf.Clamp(want, GoingWide, Math.Max(GoingWide, Most() - needs));
        if (fresh || want != goingWide)
        {
            goingWide = want;
            Show(offerParts, false);
            Show(warningParts, false);
            Show(goingParts, true);
            Resize(goingWide + needs, Tall);
            lineX = -needs / 2f;
            lineLong = goingWide - 2f * Side;
            Frost.Size(lineBack, lineLong / (LineUntil - LineFrom), LineHigh);
            Frost.Move(lineBack, lineX, -13f);
            PlaceCosts(count, wide / 2f - Side - count * CostWide);
            lineAt = -1;
        }
        float edge = lineX + goingWide / 2f - Side; // where the first part ends
        Stage.Move(Bar.title!, -wide / 2f + Side, 9f);
        // both on one line; the second one ends at the right
        float room = goingWide - 2f * Side - text - 16f;
        Stage.Fit(Bar.detail!, room);
        Stage.Move(Bar.detail!, edge - Math.Min(width, Math.Max(1f, room)), 9f);
    });

    /// <summary>Puts the needs beside each other from the given place on, and hides the ones that aren't used.</summary>
    private static void PlaceCosts(int count, float from)
    {
        shownCosts = count;
        for (int i = 0; i < entries.Count; i++)
        {
            Entry one = entries[i];
            bool shown = i < count;
            if (shown != one.Shown)
            {
                one.Shown = shown;
                Frost.Show(one.Icon, shown);
                Frost.Show(one.Back, shown);
                Frost.Show(one.Spent, shown);
                Frost.Show(one.Left, shown);
                one.Value.gameObject.SetActive(shown);
            }
            one.X = from + i * CostWide;
            one.SpentAt = one.LeftAt = -1; // the bars have to move along
            Frost.Move(one.Icon, one.X + 11f, 0f);
            Frost.Move(one.Back, one.X + 26f + CostBar / 2f, -10f);
            Stage.Move(one.Value, one.X + 26f, 8f);
        }
    }

    /// <summary>Called every frame; only touches what changed.</summary>
    private static void ShowCosts(Cost[]? costs, int count)
    {
        for (int i = 0; i < count && i < entries.Count; i++)
        {
            Entry one = entries[i];
            Cost cost = costs![i];
            if (cost.Name != one.Name)
            {
                one.Name = cost.Name;
                Frost.Swap(one.Icon, cost.Name switch { "Warmth" => "ico_status_cold1", "Energy" => "ico_status_fatigue1", "Water" => "ico_status_water1", _ => "ico_status_hunger1" });
            }
            if (cost.Value != one.Said)
            {
                one.Said = cost.Value;
                Stage.Write(one.Value, cost.Value);
                Stage.Fit(one.Value, CostWide - 30f);
            }
            if (cost.Short != one.Short)
            {
                one.Short = cost.Short;
                one.Value.color = cost.Short ? Alarm : Stage.Grey;
                if (one.Icon != null)
                    one.Icon.color = cost.Short ? Alarm : IconInk;
                if (one.Spent != null)
                    one.Spent.color = cost.Short ? Alarm : SpentInk;
            }
            Fill(one.Spent, one, cost.Now, ref one.SpentAt);
            Fill(one.Left, one, Math.Min(cost.After, cost.Now), ref one.LeftAt);
        }
    }

    private static readonly Color IconInk = Frost.Tint("FAFAFA", 0.75f), SpentInk = Frost.Tint("FAFAFA", 0.32f), LeftInk = Frost.Tint("FAFAFA", 0.85f);

    /// <summary>Fills a need's bar in half units, from the left.</summary>
    private static void Fill(UITexture? part, Entry one, float share, ref int shownAt)
    {
        int at = Mathf.RoundToInt(Mathf.Clamp01(share) * CostBar * 2f);
        if (at == shownAt || part == null)
            return;
        shownAt = at;
        const float Full = CostBar / (LineUntil - LineFrom);
        float shown = at == 0 ? 0.01f : LineFrom + at / 2f / Full;
        part.uvRect = new Rect(one.Cell.x, one.Cell.y, one.Cell.width * shown, one.Cell.height);
        Frost.Size(part, Full * shown, CostBarHigh);
        Frost.Move(part, one.X + 26f + CostBar / 2f - Full * (1f - shown) / 2f, -10f);
    }

    /// <summary>One line that goes away by itself after three seconds, unless something else is shown first.</summary>
    public static void Say(MelonLogger.Instance log, string text) => Guard(() =>
    {
        Ready(log, Kind.Say);
        Show(offerParts, false);
        Show(warningParts, false);
        Show(goingParts, false);
        detail!.gameObject.SetActive(false);
        PlaceCosts(0, 0f);
        float width = Stage.Write(title!, text);
        Resize(width + 2f * Side, Low);
        Stage.Move(title!, -width / 2f, 0f);
    });

    /// <summary>Call every frame while the map is open.</summary>
    public static void Work()
    {
        Clicked = false;
        if (panel == null || kind == Kind.None)
        {
            Over = false;
            return;
        }
        float dt = Time.unscaledDeltaTime;
        age += dt;
        bool leaving = kind == Kind.Say && age > SayFor;
        float want = leaving ? 0f : 1f, now = panel.alpha;
        if (now != want)
            panel.alpha = now = Mathf.MoveTowards(now, want, dt / Stage.FadeTime);
        if (leaving && now <= 0f)
        {
            kind = Kind.None;
            Over = false;
            panel.gameObject.SetActive(false);
            return;
        }

        Over = Stage.Find(panel, Input.mousePosition, out Vector2 mouse) && Math.Abs(mouse.x) <= wide / 2f && Math.Abs(mouse.y) <= high / 2f;
        if (kind != Kind.Offer)
            return;
        float glow = Mathf.MoveTowards(lit, Over ? 1f : 0f, dt / Stage.FadeTime);
        if (glow != lit)
        {
            lit = glow;
            Frost.Alpha(light, 0.25f * lit);
        }
        if (Over && Input.GetMouseButtonDown(0))
        {
            Clicked = true;
            GameAudioManager.PlayGUIButtonClick();
        }
    }

    public static void Close()
    {
        Stage.Remove(ref panel);
        offerParts.Clear();
        warningParts.Clear();
        goingParts.Clear();
        entries.Clear();
        shownCosts = -1;
        lineBack = null;
        pane = null;
        light = mark = fill = null;
        title = detail = warning = key = null;
        kind = Kind.None;
        Over = Clicked = false;
    }

    private static void Guard(Action work)
    {
        try
        {
            work();
        }
        catch
        {
            Close(); // nothing half-made may stay behind
            throw;
        }
    }

    private static void Ready(MelonLogger.Instance log, Kind next)
    {
        if (panel == null)
        {
            Close(); // the game may have removed the old one
            Build(log);
        }
        panel!.gameObject.SetActive(true);
        if (kind != next)
        {
            lit = 0f;
            Frost.Alpha(light, 0f);
        }
        kind = next;
        age = 0f;
        title!.color = Stage.White;
        detail!.transform.localScale = Vector3.one;
        detail.gameObject.SetActive(true);
    }

    private static void Build(MelonLogger.Instance log)
    {
        panel = Stage.Raise(log, "JourneysBar", out UILabel model);
        GameObject root = panel.gameObject;
        pane = new Frost.Pane(root, Stage.Make, 1);
        light = Stage.Piece(root, "TLDHOME_MenuHighlight", 0f, 0f, 200f, Tall - 12f, 7, Frost.Tint("FAFAFA", 0f));
        if (light != null)
            offerParts.Add(light.gameObject);
        key = Stage.Key(root, model, "T", 0f, 0f, offerParts);
        title = Stage.Text(root, model, "", 0f, 0f, 16, UIWidget.Pivot.Left, Stage.White);
        detail = Stage.Text(root, model, "", 0f, 0f, 13, UIWidget.Pivot.Left, Stage.Grey);

        mark = Stage.Piece(root, "icoMap_SprayPaint_Danger", 0f, 0f, 30f, 30f, 9, Color.white); // the game's own sign for danger, in its own colour
        warning = Stage.Text(root, model, "", 0f, 0f, 13, UIWidget.Pivot.Left, Stage.Grey);
        if (mark != null)
            warningParts.Add(mark.gameObject);
        warningParts.Add(warning.gameObject);

        lineLong = GoingWide - 2f * Side;
        float full = lineLong / (LineUntil - LineFrom);
        lineBack = Stage.Piece(root, "progressbar_horizontal2", 0f, -13f, full, LineHigh, 8, Frost.Tint("8A9296", 0.45f));
        fill = Stage.Piece(root, "progressbar_horizontal1", 0f, -13f, full, LineHigh, 9, Frost.Tint("FAFAFA", 0.8f));
        if (lineBack != null)
            goingParts.Add(lineBack.gameObject);
        if (fill != null)
        {
            fillCell = fill.uvRect;
            goingParts.Add(fill.gameObject);
        }
        lineAt = -1;

        const float Full = CostBar / (LineUntil - LineFrom);
        for (int i = 0; i < MostCosts; i++)
        {
            Entry one = new()
            {
                Icon = Stage.Piece(root, "ico_status_cold1", 0f, 0f, 44f, 44f, 9, IconInk),
                Back = Stage.Piece(root, "progressbar_horizontal2", 0f, 0f, Full, CostBarHigh, 8, Frost.Tint("8A9296", 0.5f)),
                Spent = Stage.Piece(root, "progressbar_horizontal1", 0f, 0f, Full, CostBarHigh, 9, SpentInk),
                Left = Stage.Piece(root, "progressbar_horizontal1", 0f, 0f, Full, CostBarHigh, 10, LeftInk),
                Value = Stage.Text(root, model, "", 0f, 0f, 12, UIWidget.Pivot.Left, Stage.Grey),
            };
            if (one.Left != null)
                one.Cell = one.Left.uvRect;
            entries.Add(one);
        }
        PlaceCosts(0, 0f);
        shownCosts = -1;
    }

    private static void Show(List<GameObject> parts, bool shown)
    {
        foreach (GameObject part in parts)
            part.SetActive(shown);
    }

    /// <summary>How wide the strip may be: the screen without the corners, where the map's own Back button is.</summary>
    private static float Most()
    {
        if (panel != null && Stage.Find(panel, new Vector3(Screen.width, 0f), out Vector2 right) && Stage.Find(panel, new Vector3(Screen.width / 2f, 0f), out Vector2 middle))
            return Math.Max(GoingWide, 2f * (right.x - middle.x - Corner));
        return 960f;
    }

    /// <summary>Sizes the strip and keeps it at the bottom of the screen, whatever the screen's shape.</summary>
    private static void Resize(float width, float height)
    {
        wide = Mathf.Ceil(width / 2f) * 2f;
        high = height;
        pane!.Resize(wide, high);
        if (Stage.Find(panel!, new Vector3(Screen.width / 2f, 0f), out Vector2 bottom))
            Stage.Shift(panel!, new Vector2(bottom.x, bottom.y + Floor + high / 2f));
    }
}

/// <summary>A small window in the middle of the screen: something happens on the road, and you choose what to do.</summary>
internal static class Card
{
    private const float Width = 420f, Side = 26f, Head = 66f, Foot = 20f;
    private const float RowHigh = 44f, RowGap = 6f, TextGap = 18f;
    private const float KeyAt = -Width / 2f + 46f, NameAt = -Width / 2f + 72f;

    private sealed class Row
    {
        public float Y, Lit;
        public UITexture? Light;
        public UILabel Name = null!;
        public UILabel? Note;
    }

    private static readonly List<Row> rows = new();
    private static UIPanel? panel;

    /// <summary>Whether the card is on the screen. Also turns false when the game removed it, such as on a scene change.</summary>
    public static bool Shown => panel != null;

    /// <summary>The picked choice, counted from 0, or -1. It stays until the next Show.</summary>
    public static int Chosen { get; private set; } = -1;

    /// <summary>Shows the card. Throws when the game isn't ready; nothing is left behind then.</summary>
    public static void Show(MelonLogger.Instance log, string title, string text, (string name, string note)[] choices)
    {
        Close();
        Chosen = -1;
        try
        {
            Build(log, title, text, choices);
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

    private static void Build(MelonLogger.Instance log, string title, string text, (string name, string note)[] choices)
    {
        panel = Stage.Raise(log, "JourneysCard", out UILabel model);
        GameObject root = panel.gameObject;
        if (Stage.Find(panel, new Vector3(Screen.width / 2f, Screen.height / 2f), out Vector2 middle))
            Stage.Shift(panel, middle);

        // the text first: its height decides the rest
        UILabel story = Stage.Text(root, model, text, 0f, 0f, 14, UIWidget.Pivot.TopLeft, Stage.Grey, (int)(Width - 2f * Side));
        root.SetActive(true); // still invisible, Work fades it in
        Ui.Finish(story);
        float rowsFrom = Head + story.printedSize.y + TextGap;
        float height = Mathf.Ceil((rowsFrom + choices.Length * (RowHigh + RowGap) - RowGap + Foot) / 2f) * 2f, top = height / 2f;
        new Frost.Pane(root, Stage.Make, 1).Resize(Width, height);
        Stage.Move(story, -Width / 2f + Side, top - Head);

        UILabel head = Stage.Text(root, model, title.ToUpperInvariant(), -Width / 2f + Side, top - 29f, 20, UIWidget.Pivot.Left, Stage.White);
        Ui.Finish(head);
        Stage.Fit(head, Width - 2f * Side);
        Stage.Piece(root, "linebreak_description", 0f, top - 49f, Width - 2f * Side + 8f, 8f, 8, Frost.Tint("DEE0E1", 0.22f));

        for (int i = 0; i < choices.Length; i++)
        {
            (string name, string note) = choices[i];
            float y = top - rowsFrom - i * (RowHigh + RowGap) - RowHigh / 2f;
            bool noted = !string.IsNullOrEmpty(note);
            Stage.Piece(root, "inv_statBack", 0f, y, Width - 2f * Side + 8f, RowHigh, 7, Frost.Tint("9CB0AE", 0.13f), 20);
            Row row = new()
            {
                Y = y,
                Light = Stage.Piece(root, "TLDHOME_MenuHighlight", 0f, y, Width - 2f * Side + 8f, RowHigh, 8, Frost.Tint("FAFAFA", 0f)),
                Name = Stage.Text(root, model, name.ToUpperInvariant(), NameAt, noted ? y + 8f : y, 14, UIWidget.Pivot.Left, Stage.White),
                Note = noted ? Stage.Text(root, model, note, NameAt, y - 10f, 12, UIWidget.Pivot.Left, Stage.Quiet) : null,
            };
            Ui.Finish(Stage.Key(root, model, (i + 1).ToString(), KeyAt, y));
            Ui.Finish(row.Name);
            Stage.Fit(row.Name, Width / 2f - Side - NameAt);
            if (row.Note != null)
            {
                Ui.Finish(row.Note);
                Stage.Fit(row.Note, Width / 2f - Side - NameAt);
            }
            rows.Add(row);
        }
    }

    /// <summary>One frame while the card is open.</summary>
    public static void Work()
    {
        if (panel == null)
            return;
        float dt = Time.unscaledDeltaTime;
        // the card comes up by itself, so a click or key meant for the map must not pick anything
        bool ready = panel.alpha >= 1f && Chosen < 0;
        if (panel.alpha < 1f)
            panel.alpha = Mathf.MoveTowards(panel.alpha, 1f, dt / Stage.FadeTime);

        bool known = Stage.Find(panel, Input.mousePosition, out Vector2 mouse);
        bool click = Input.GetMouseButtonDown(0);
        for (int i = 0; i < rows.Count; i++)
        {
            Row row = rows[i];
            bool over = known && Math.Abs(mouse.x) <= Width / 2f - Side + 4f && Math.Abs(mouse.y - row.Y) <= RowHigh / 2f;
            if (ready && Chosen < 0 && (over && click || Input.GetKeyDown(KeyCode.Alpha1 + i) || Input.GetKeyDown(KeyCode.Keypad1 + i)))
            {
                Chosen = i;
                GameAudioManager.PlayGUIButtonClick();
            }
            row.Lit = Mathf.MoveTowards(row.Lit, Chosen >= 0 ? (Chosen == i ? 1f : 0f) : over ? 1f : 0f, dt / Stage.FadeTime);
            Frost.Alpha(row.Light, 0.25f * row.Lit);
        }
    }
}
