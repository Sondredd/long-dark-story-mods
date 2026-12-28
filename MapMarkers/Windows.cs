using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using UnityEngine;

namespace MapMarkers;

/// <summary>Something on the map you point at. Of tells one from another; At is its place on the map sheet.</summary>
internal sealed record Target(object Of, object? State, Vector3 At, Func<Card> Describe);

/// <summary>A window on the map: fades and grows in, can be locked, and moves along with the map.</summary>
internal abstract class Window
{
    protected const int Pad = 13;

    protected readonly GameObject root;
    protected readonly Atlas atlas;
    protected readonly Ui.Maker make;
    protected readonly Panel_Map map;
    protected readonly int depth;
    private readonly UIWidget veil; // everything inside fades with it
    private readonly Frost.Pane pane;
    private readonly BoxCollider wall;
    private float seen, punch, held = 0.45f; // held: how clear the edge is

    public bool Open { get; private set; }
    public bool Locked { get; private set; }
    public bool Gone => !Open && seen <= 0f;
    public Vector2 Corner { get; set; } // top left
    public float Width { get; private set; } = 40f;
    public float Height { get; private set; } = 40f;
    protected int Front => depth + Frost.Pane.Layers; // the first depth in front of the ice

    protected Window(Panel_Map map, Atlas atlas, Ui.Maker make, int depth)
    {
        this.map = map;
        this.atlas = atlas;
        this.make = make;
        this.depth = depth;
        root = NGUITools.AddChild(map.gameObject);
        root.name = "MapMarkersWindow";
        veil = root.AddComponent<UIWidget>();
        veil.depth = depth;
        veil.alpha = 0f;
        pane = new Frost.Pane(root, make, depth);
        wall = pane.Base.gameObject.AddComponent<BoxCollider>(); // so a click on the window doesn't drag the map under it
        wall.isTrigger = true;
        wall.enabled = false;
        root.SetActive(false);
    }

    public bool Holds(Vector2 at) => Open && at.x >= Corner.x && at.x <= Corner.x + Width && at.y <= Corner.y && at.y >= Corner.y - Height;

    protected Vector2 Inside(Vector2 at) => at - Corner;

    protected void Appear()
    {
        if (!Open)
        {
            Open = true;
            Locked = false;
        }
        root.SetActive(true);
    }

    protected void Resize(float width, float height)
    {
        Width = width;
        Height = height;
        pane.Resize(width, height);
        pane.Move(width / 2f, -height / 2f);
        wall.size = new Vector3(width, height, 1f);
        wall.center = Vector3.zero;
    }

    public virtual void Lock()
    {
        Locked = true;
        punch = 1f;
    }

    public void Solid(bool solid) => wall.enabled = solid;

    public void Close()
    {
        Open = false;
        Locked = false;
        wall.enabled = false;
    }

    public void Destroy()
    {
        if (root != null)
            UnityEngine.Object.Destroy(root);
    }

    public virtual void Tick(float dt)
    {
        if (Gone)
        {
            if (root.activeSelf)
                root.SetActive(false);
            return;
        }
        seen = Mathf.MoveTowards(seen, Open ? 1f : 0f, dt / (Open ? 0.13f : 0.09f));
        punch = Mathf.MoveTowards(punch, 0f, dt / 0.22f);
        float soft = 1f - (1f - seen) * (1f - seen);
        float scale = 0.92f + 0.08f * soft + 0.035f * Mathf.Sin(punch * Mathf.PI);
        veil.alpha = soft;
        root.transform.localScale = new Vector3(scale, scale, 1f);
        root.transform.localPosition = new Vector3(Corner.x + Width * (1f - scale) / 2f, Corner.y - Height * (1f - scale) / 2f + (1f - soft) * -6f, 0f);
        held = Mathf.MoveTowards(held, Locked ? 0.8f : 0.45f, dt * 2f);
        pane.Edge = Mathf.Min(1f, held + punch * 0.2f);
    }

    /// <summary>Keeps a window on the screen.</summary>
    protected static Vector2 Fit(Vector2 corner, float width, float height)
    {
        const float Top = 352f;
        float side = Ui.HalfWidth - 8f;
        return new Vector2(Mathf.Clamp(corner.x, -side, Mathf.Max(-side, side - width)), Mathf.Clamp(corner.y, Mathf.Min(Top, -Top + height), Top));
    }

    protected float Put(UILabel label, string text, float x, float y, float after, ref float wide)
    {
        label.gameObject.SetActive(text != "");
        if (text == "")
            return y;
        label.text = text;
        label.transform.localPosition = new Vector3(x, y, 0f);
        Ui.Finish(label);
        wide = Math.Max(wide, x - Pad + label.printedSize.x);
        return y - label.printedSize.y - after;
    }

    // ---- item squares ----

    protected sealed class Slot
    {
        public GameObject Root = null!;
        public UITexture Picture = null!, Icon = null!;
        public UITexture? Back, Glow, Edge, Edge2, Line;
        public UILabel Count = null!;
        public float Side, Lift, Lit;
    }

    protected const float GlowAtRest = 0.15f;

    protected Slot NewSlot(float side, int number)
    {
        GameObject holder = NGUITools.AddChild(root);
        holder.name = "Item";
        Slot slot = new()
        {
            Root = holder, Side = side,
            Back = Frost.Piece(holder, make, "inv_slotBack", Front + 1, new Color(0f, 0f, 0f, 0.9f)),
            Glow = Frost.Piece(holder, make, "inv_slotInnerGlow", Front + 2, Frost.Tint("FAFAFA", GlowAtRest)),
            Edge = Frost.Piece(holder, make, "inv_slotSelected", Front + 3, Frost.Tint("C8CCCC", 0f)),
            Edge2 = Frost.Piece(holder, make, "inv_slotSelected", Front + 3, Frost.Tint("C8CCCC", 0f)), // twice, as it's faint
            Line = Frost.Piece(holder, make, "linebreak_description", Front + 5, Color.white),
            Picture = make(holder, "Picture", atlas.Sheet(), new Rect(0f, 0f, 1f, 1f), side - 5f, side - 5f, Front + 4, Color.white), // gets the game's own picture of the thing
            Icon = make(holder, "Icon", atlas.Sheet(), atlas.Cell("dot"), side - 9f, side - 9f, Front + 4, Color.white),
            Count = Ui.Label(holder, map, Front + 6, number, UIWidget.Pivot.Center),
        };
        Frost.Size(slot.Back, side, side);
        Frost.Size(slot.Glow, side, side);
        Frost.Size(slot.Edge, side * 1.25f, side * 1.25f); // its line lies a little inside the picture
        Frost.Size(slot.Edge2, side * 1.25f, side * 1.25f);
        Frost.Size(slot.Line, side - 5f, 4f);
        Frost.Move(slot.Line, 0f, -side / 2f + 3f);
        Ui.Shaded(slot.Count);
        return slot;
    }

    protected void Fill(Slot slot, Tile tile, int more, int number)
    {
        Color shade = Layer.Parse(tile.Tier == 0 ? AtlasRules.QuestColor : AtlasRules.TierColors[tile.Tier]);
        float strong = tile.Faint ? 0.5f : 1f;
        if (slot.Line != null)
            slot.Line.color = new Color(shade.r, shade.g, shade.b, strong);
        Texture2D? picture = more == 0 && tile.Gear != "" ? GameItems.Picture(tile.Gear) : null;
        bool pictured = picture != null;
        bool unknown = tile.Icon == AtlasRules.Unknown, locked = tile.Bolt != null;
        slot.Picture.gameObject.SetActive(pictured);
        slot.Icon.gameObject.SetActive(!pictured && more == 0 && !unknown);
        if (pictured)
        {
            slot.Picture.mainTexture = picture;
            slot.Picture.uvRect = new Rect(0f, 0f, 1f, 1f);
            slot.Picture.color = new Color(1f, 1f, 1f, tile.Faint ? 0.45f : 1f);
        }
        else if (more == 0 && !unknown)
        {
            slot.Icon.uvRect = atlas.Cell(tile.Icon);
            slot.Icon.color = locked ? Layer.Ink(tile.Bolt!, 0.85f) : new Color(0.98f, 0.98f, 0.98f, 0.8f * strong);
            float across = slot.Side - (locked ? 13f : 9f);
            slot.Icon.SetDimensions((int)across, (int)across);
        }
        string text = more > 0 ? "+" + more : unknown ? AtlasRules.Unknown : tile.Count > 1 ? tile.Count.ToString() : "";
        slot.Count.gameObject.SetActive(text != "");
        if (text == "")
            return;
        slot.Count.fontSize = unknown && more == 0 ? number * 9 / 5 : number;
        slot.Count.text = text;
        Ui.Finish(slot.Count);
        Vector2 room = slot.Count.printedSize;
        bool corner = more == 0 && !unknown; // a number of items sits in the corner, off the picture
        slot.Count.transform.localPosition = corner ? new Vector3((slot.Side - room.x) / 2f - 2f, (slot.Side - room.y) / 2f - 1f, 0f) : Vector3.zero;
    }
}

/// <summary>What's at a place, as pictures. Shown while you point at it; a click locks it, and then its items can be used.</summary>
internal sealed class PlaceWindow : Window
{
    private const int Usual = 6; // squares in a row
    private const float Side = 36f, Step = 40f;
    private const int Inner = (int)(Usual * Step - 4f);
    private const float ButtonHigh = 26f;

    private readonly UITexture closed, own;
    private readonly UITexture? rule, strip, buttonBack, buttonFill, mist, mistLit;
    private readonly UILabel title, lines, closedCount, ownCount, buttonText;
    private readonly List<Slot> slots = new();
    private object? shown, state;
    private Card? card;
    private int visible, hidden, rows = 4, perRow = Usual;
    private float tilesTop, buttonTop, buttonLit;
    private Vector2 offset;

    /// <summary>The quest in your journal that belongs to this place, or "".</summary>
    public string Journal { get; private set; } = "";

    /// <summary>The journal's name for a quest, or "" when it has none or the links are switched off.</summary>
    internal static string Link(string quest) => Switches.Journal.Value ? LootState.JournalId(quest) : "";

    public PlaceWindow(Panel_Map map, Atlas atlas, Ui.Maker make, int depth) : base(map, atlas, make, depth)
    {
        title = Ui.Label(root, map, Front + 2, 15, UIWidget.Pivot.TopLeft, Inner);
        lines = Ui.Label(root, map, Front + 2, 12, UIWidget.Pivot.TopLeft, Inner);
        closed = make(root, "Closed", atlas.Sheet(), atlas.Cell("container"), 20f, 20f, Front + 2, new Color(1f, 1f, 1f, 0.55f));
        closedCount = Ui.Label(root, map, Front + 2, 12, UIWidget.Pivot.Left);
        own = make(root, "Yours", atlas.Sheet(), atlas.Cell("backpack"), 20f, 20f, Front + 2, new Color(1f, 1f, 1f, 0.55f));
        ownCount = Ui.Label(root, map, Front + 2, 12, UIWidget.Pivot.Left);
        rule = Frost.Piece(root, make, "linebreak_description", Front + 1, new Color(1f, 1f, 1f, 0.22f));
        strip = Frost.Piece(root, make, "inv_statBack", Front, Frost.Tint("9CB0AE", 0.13f), 20, 20);
        buttonBack = Frost.Piece(root, make, "menuButtonCenter_fill", Front, new Color(0f, 0f, 0f, 0.4f), 20, 20);
        buttonFill = Frost.Piece(root, make, "menuButtonCenter_fill", Front + 1, new Color(1f, 1f, 1f, 0f), 20, 20);
        mist = Frost.Piece(root, make, "menuButtonCenter_outer", Front + 2, Color.white, 120, 56);
        mistLit = Frost.Piece(root, make, "menuButtonCenter_outer", Front + 3, new Color(1f, 1f, 1f, 0f), 120, 56);
        buttonText = Ui.Label(root, map, Front + 4, 13, UIWidget.Pivot.Center);
        buttonText.spacingY = closedCount.spacingY = ownCount.spacingY = 0; // room for a next line would push them up, out of the middle
    }

    public object? Of => shown;

    public void Show(Target target)
    {
        bool fresh = !Open || !ReferenceEquals(target.Of, shown) || !ReferenceEquals(target.State, state);
        Appear();
        if (!fresh)
            return;
        shown = target.Of;
        state = target.State;
        rows = 4;
        Journal = "";
        card = target.Describe();
        Build();
    }

    public override void Lock()
    {
        base.Lock();
        Solid(true);
        rows = 6;
        Journal = Link(card?.Quest ?? "");
        Vector2 before = Corner;
        Build();
        Corner = before;
    }

    /// <summary>Shows everything there's room for, after a click on "+12".</summary>
    public void Expand()
    {
        rows = 14;
        Build();
    }

    /// <summary>Next to the pin; once locked it keeps its distance to it and moves along with the map.</summary>
    public void Beside(Vector2 pin)
    {
        if (Locked)
        {
            Corner = Fit(pin + offset, Width, Height);
            return;
        }
        float x = pin.x + 24f + Width > Ui.HalfWidth - 8f ? pin.x - 24f - Width : pin.x + 24f;
        Corner = Fit(new Vector2(Mathf.Round(x), Mathf.Round(pin.y + 24f)), Width, Height);
        offset = Corner - pin;
    }

    private void Build()
    {
        if (card == null)
            return;
        float y = -Pad, wide = 0f;
        // a single thing sits next to its name, so there's no half-empty row
        bool single = card.Tiles.Count == 1;
        float left = single ? Pad + Side + 10f : Pad;
        title.width = lines.width = Inner - (single ? (int)Side + 10 : 0);
        y = Put(title, card.Title, left, y, 5f, ref wide);
        y = Put(lines, card.Lines, left, y, 5f, ref wide);
        y += 5f + (card.Lines == "" ? 4f : 2f); // no gap after the last line
        if (single)
        {
            float lower = (Side - (-Pad - y)) / 2f; // in the middle of the picture's height
            if (lower > 0f)
            {
                title.transform.localPosition -= new Vector3(0f, lower, 0f);
                lines.transform.localPosition -= new Vector3(0f, lower, 0f);
            }
            y = Math.Min(y, -Pad - Side);
        }
        else if (card.Tiles.Count > 0)
            y -= 9f;
        bool ruled = card.Tiles.Count > 1;
        float ruleAt = y - 1f;
        if (ruled)
            y -= 8f;

        perRow = AtlasRules.InRow(card.Tiles.Count, Usual);
        int most = perRow * rows;
        visible = Math.Min(card.Tiles.Count, most);
        hidden = card.Tiles.Count > most ? card.Tiles.Skip(most - 1).Sum(t => t.Count) : 0;
        tilesTop = single ? -Pad : y - 2f;
        for (int i = 0; i < Math.Max(slots.Count, visible); i++)
        {
            if (i >= slots.Count)
                slots.Add(NewSlot(Side, 10));
            slots[i].Root.SetActive(i < visible);
            if (i >= visible)
                continue;
            slots[i].Root.transform.localPosition = new Vector3(Pad + Side / 2f + i % perRow * Step, tilesTop - Side / 2f - i / perRow * Step, 0f);
            Fill(slots[i], card.Tiles[i], hidden > 0 && i == visible - 1 ? hidden : 0, 10);
        }
        if (visible > 1)
        {
            wide = Math.Max(wide, Math.Min(visible, perRow) * Step - 4f);
            y -= 2f + ((visible - 1) / perRow + 1) * Step - 4f;
        }

        bool foot = card.Unsearched > 0 || card.Yours > 0;
        float x = Pad + 6f;
        if (foot)
            y -= 19f;
        float footAt = y;
        x = Counter(closed, closedCount, card.Unsearched, x, y);
        x = Counter(own, ownCount, card.Yours, x, y);
        if (foot)
        {
            y -= 12f;
            wide = Math.Max(wide, x - Pad - 8f);
        }

        bool quest = Journal != "";
        foreach (UITexture? part in new[] { buttonBack, buttonFill, mist, mistLit })
            Frost.Show(part, quest);
        buttonText.gameObject.SetActive(quest);
        if (quest)
        {
            buttonText.text = "SEE JOURNAL";
            Ui.Finish(buttonText);
            float across = buttonText.printedSize.x + 44f;
            wide = Math.Max(wide, across + 12f);
            y -= 13f; // room for the mist
            buttonTop = y;
            float middle = Pad + wide / 2f;
            foreach (UITexture? part in new[] { buttonBack, buttonFill })
            {
                Frost.Size(part, across, ButtonHigh);
                Frost.Move(part, middle, y - ButtonHigh / 2f);
            }
            foreach (UITexture? part in new[] { mist, mistLit })
            {
                Frost.Size(part, Math.Max(across + 25f, 122f), ButtonHigh + 32f);
                Frost.Move(part, middle, y - ButtonHigh / 2f);
            }
            buttonText.transform.localPosition = new Vector3(middle, y - ButtonHigh / 2f, 0f);
            y -= ButtonHigh + 9f;
        }

        // these run across the whole window, so its width has to be known first
        Frost.Show(rule, ruled);
        Frost.Size(rule, wide, 4f);
        Frost.Move(rule, Pad + wide / 2f, ruleAt);
        Frost.Show(strip, foot);
        Frost.Size(strip, wide, 24f);
        Frost.Move(strip, Pad + wide / 2f, footAt);
        Resize(wide + 2 * Pad, -y + Pad);
    }

    private static float Counter(UITexture icon, UILabel label, int count, float x, float y)
    {
        icon.gameObject.SetActive(count > 0);
        label.gameObject.SetActive(count > 0);
        if (count <= 0)
            return x;
        icon.transform.localPosition = new Vector3(x + 9f, y, 0f);
        label.text = AtlasRules.Dull(count.ToString());
        label.transform.localPosition = new Vector3(x + 23f, y, 0f);
        Ui.Finish(label);
        return x + 23f + label.printedSize.x + 14f;
    }

    public int TileAt(Vector2 mouse)
    {
        if (!Locked || !Holds(mouse))
            return -1;
        Vector2 at = Inside(mouse);
        int column = Mathf.FloorToInt((at.x - Pad) / Step), row = Mathf.FloorToInt((tilesTop - at.y) / Step);
        if (column < 0 || column >= perRow || row < 0)
            return -1;
        int i = row * perRow + column;
        return i < visible ? i : -1;
    }

    public bool IsMore(int tile) => hidden > 0 && tile == visible - 1;
    public Tile TileOf(int tile) => card!.Tiles[tile];
    public float TopOf(int tile) => Corner.y + tilesTop - tile / perRow * Step + 8f;
    public bool OnButton(Vector2 mouse) => Journal != "" && Holds(mouse) && Inside(mouse).y <= buttonTop && Inside(mouse).y >= buttonTop - ButtonHigh;

    /// <summary>The square under the pointer (or whose window is open) lifts a little.</summary>
    public void Point(int over, Func<int, bool> used, bool overButton, float dt)
    {
        for (int i = 0; i < visible && i < slots.Count; i++)
        {
            Slot s = slots[i];
            s.Lift = Mathf.MoveTowards(s.Lift, i == over ? 1f : used(i) ? 0.45f : 0f, dt / 0.09f);
            float scale = 1f + 0.08f * s.Lift * (2f - s.Lift);
            s.Root.transform.localScale = new Vector3(scale, scale, 1f);
            if (s.Lit != s.Lift)
            {
                s.Lit = s.Lift;
                Frost.Alpha(s.Glow, Mathf.Lerp(GlowAtRest, 0.7f, s.Lift));
                Frost.Alpha(s.Edge, s.Lift);
                Frost.Alpha(s.Edge2, 0.4f * s.Lift);
            }
        }
        if (Journal == "")
            return;
        buttonLit = Mathf.MoveTowards(buttonLit, overButton ? 1f : 0f, dt / 0.2f);
        Frost.Alpha(buttonFill, 0.16f * buttonLit);
        Frost.Alpha(mistLit, buttonLit);
        buttonText.color = new Color(0.98f, 0.98f, 0.98f, Mathf.Lerp(0.47f, 1f, buttonLit));
    }
}

/// <summary>One item: a bigger picture, what it is, its numbers and its description.</summary>
internal sealed class ItemWindow : Window
{
    private const float Side = 58f;
    private const int Inner = 232;

    public int Tile { get; }
    public Vector2 Offset; // from the window it belongs to
    public float Away;     // how long the pointer has been elsewhere

    public ItemWindow(Panel_Map map, Atlas atlas, Ui.Maker make, int depth, int index, Tile tile) : base(map, atlas, make, depth)
    {
        Tile = index;
        const float Beside = Pad + Side + 10f;
        const int Narrow = Inner - (int)Side - 10;
        Slot slot = NewSlot(Side, 14);
        slot.Root.transform.localPosition = new Vector3(Pad + Side / 2f, -Pad - Side / 2f, 0f);
        Fill(slot, tile, 0, 14);

        GameItems.About? about = tile.Bolt == null ? GameItems.Of(tile.Gear) : null; // from the game, in your language
        float wide = 0f, y = -Pad;
        y = Put(Ui.Label(root, map, Front + 1, 14, UIWidget.Pivot.TopLeft, Narrow), string.IsNullOrEmpty(about?.Name) ? tile.Name : about!.Name, Beside, y, 3f, ref wide);
        y = Put(Ui.Label(root, map, Front + 1, 12, UIWidget.Pivot.TopLeft, Narrow), AtlasRules.Kind(tile), Beside, y, 3f, ref wide);
        y = Put(Ui.Label(root, map, Front + 1, 12, UIWidget.Pivot.TopLeft, Narrow), string.IsNullOrEmpty(about?.Facts) ? "" : AtlasRules.Dull(about!.Facts), Beside, y, 0f, ref wide);
        y = Math.Min(y, -Pad - Side) - 9f;
        y = Put(Ui.Label(root, map, Front + 1, 12, UIWidget.Pivot.TopLeft, Inner), AtlasRules.Text(tile, about?.Text ?? ""), Pad, y, 0f, ref wide);
        if (tile.Quest != "" && tile.Bolt == null) // a lock doesn't give away its quest
            y = Put(Ui.Label(root, map, Front + 1, 12, UIWidget.Pivot.TopLeft, Inner), AtlasRules.Dull("Quest: " + tile.Quest), Pad, y - 6f, 0f, ref wide);
        Resize(Inner + 2 * Pad, -y + Pad);
        Appear();
        Solid(true);
    }
}

/// <summary>The little text at the pointer: an item's name and rarity.</summary>
internal sealed class Tip : Window
{
    private readonly UILabel text;
    private string now = "";

    public Tip(Panel_Map map, Atlas atlas, Ui.Maker make, int depth) : base(map, atlas, make, depth) =>
        text = Ui.Label(root, map, Front + 1, 12, UIWidget.Pivot.TopLeft);

    public void Show(string what, Vector2 mouse)
    {
        Appear();
        if (what != now)
        {
            now = what;
            float wide = 0f;
            float y = Put(text, what, 10f, -8f, 0f, ref wide);
            Resize(text.printedSize.x + 20f, -y + 8f);
        }
        Corner = Fit(new Vector2(mouse.x + 16f, mouse.y - 14f), Width, Height);
    }
}

/// <summary>
/// All windows and what the mouse does with them. Pointing shows, a click locks; right click closes the newest one, a
/// click next to them closes all.
/// </summary>
internal sealed class Desk
{
    private const float Still = 6f; // a press that moves further is a drag
    private const int Apart = 14; // depths one window needs

    private readonly Panel_Map map;
    private readonly Atlas atlas;
    private readonly Ui.Maker make;
    private readonly int depth;
    private readonly PlaceWindow[] places;
    private readonly List<ItemWindow> items = new(); // the newest last
    private readonly List<Window> leaving = new();
    private readonly Tip tip;
    private PlaceWindow hover;
    private PlaceWindow? locked;
    private Vector3 hoverAt, lockedAt;
    private Vector2 pressed;
    private float pressedFor;
    private bool pressing;

    private Func<Vector3, Vector3> screen = p => p;

    public Vector2 Mouse;

    /// <summary>Asked before a click on the map itself does anything; true keeps it from doing so.</summary>
    public Func<bool>? First;

    public Desk(Panel_Map map, Atlas atlas, Ui.Maker make, int depth)
    {
        this.map = map;
        this.atlas = atlas;
        this.make = make;
        this.depth = depth;
        places = new[] { new PlaceWindow(map, atlas, make, depth), new PlaceWindow(map, atlas, make, depth + Apart), new PlaceWindow(map, atlas, make, depth + 2 * Apart) };
        hover = places[0];
        tip = new Tip(map, atlas, make, depth + 16 * Apart);
    }

    public void Destroy()
    {
        foreach (Window window in places.Concat<Window>(items).Concat(leaving).Append(tip))
            window.Destroy();
    }

    /// <summary>Whether the pointer is on a window you can use.</summary>
    public bool Over => locked?.Holds(Mouse) == true || items.Any(w => w.Holds(Mouse));

    /// <summary>One frame. Returns false when the map was left for the journal.</summary>
    public bool Work(Target? target, bool elsewhere, Func<Vector3, Vector3> toScreen)
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        screen = toScreen;

        if (target != null && !(locked != null && ReferenceEquals(locked.Of, target.Of)))
        {
            hover.Show(target);
            hoverAt = target.At;
        }
        else
            hover.Close();

        bool click = Clicked();
        if (Input.GetMouseButtonDown(1))
            CloseNewest();
        else if (click && !elsewhere && (Over || First?.Invoke() != true) && !Click(target))
            return false;

        // everything belonging to the locked place moves along with the map
        if (hover.Open)
            hover.Beside(toScreen(hoverAt));
        if (locked != null)
            locked.Beside(toScreen(lockedAt));
        int tile = locked != null && !items.Any(w => w.Holds(Mouse)) ? locked.TileAt(Mouse) : -1;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            ItemWindow w = items[i];
            if (locked != null)
                w.Corner = locked.Corner + w.Offset;
            w.Away = w.Locked || w.Holds(Mouse) || w.Tile == tile ? 0f : w.Away + dt;
            if (w.Away > 0.18f)
                Close(w); // only locked ones stay
        }

        if (locked != null && tile >= 0 && !items.Any(w => w.Tile == tile))
            tip.Show(TipFor(tile), Mouse);
        else
            tip.Close();
        if (locked != null)
            locked.Point(tile, i => items.Any(w => w.Tile == i), locked.OnButton(Mouse) && !items.Any(w => w.Holds(Mouse)), dt);

        foreach (PlaceWindow place in places)
            place.Tick(dt);
        foreach (ItemWindow item in items)
            item.Tick(dt);
        tip.Tick(dt);
        for (int i = leaving.Count - 1; i >= 0; i--)
        {
            leaving[i].Tick(dt);
            if (!leaving[i].Gone)
                continue;
            leaving[i].Destroy();
            leaving.RemoveAt(i);
        }
        return true;
    }

    private bool Clicked()
    {
        if (Input.GetMouseButtonDown(0))
        {
            pressing = true;
            pressed = Mouse;
            pressedFor = 0f;
        }
        if (!pressing)
            return false;
        pressedFor += Time.unscaledDeltaTime;
        if (Vector2.Distance(pressed, Mouse) > Still || pressedFor > 0.7f)
            pressing = false;
        if (!Input.GetMouseButtonUp(0))
            return false;
        bool click = pressing;
        pressing = false;
        return click;
    }

    private bool Click(Target? target)
    {
        ItemWindow? item = items.LastOrDefault(w => w.Holds(Mouse));
        if (item != null)
        {
            if (!item.Locked)
                item.Lock();
            return true;
        }
        if (locked != null && locked.Holds(Mouse))
        {
            if (locked.OnButton(Mouse))
                return !OpenJournal(locked.Journal);
            int tile = locked.TileAt(Mouse);
            return tile < 0 || ClickTile(tile);
        }

        CloseAll();
        if (target != null)
        {
            hover.Show(target);
            hover.Beside(screen(target.At));
            locked = hover;
            lockedAt = target.At;
            locked.Lock();
            hover = places.FirstOrDefault(p => p != locked && p.Gone) ?? places.First(p => p != locked);
        }
        return true;
    }

    private bool ClickTile(int index)
    {
        if (locked!.IsMore(index))
        {
            foreach (ItemWindow open in items.ToList())
                Close(open);
            locked.Expand();
            return true;
        }
        Tile tile = locked.TileOf(index);
        string quest = PlaceWindow.Link(tile.Quest);
        if (quest != "")
            return !OpenJournal(quest);

        ItemWindow? same = items.FirstOrDefault(w => w.Tile == index);
        if (same != null)
        {
            same.Lock(); // the second click keeps it
            return true;
        }
        foreach (ItemWindow loose in items.Where(w => !w.Locked).ToList())
            Close(loose);
        ItemWindow made = new(map, atlas, make, depth + (3 + items.Count % 12) * Apart, index, tile);
        made.Offset = Room(made, locked.TopOf(index)) - locked.Corner;
        made.Corner = locked.Corner + made.Offset;
        items.Add(made);
        return true;
    }

    /// <summary>A free spot next to the place's window, as close to the item as possible.</summary>
    private Vector2 Room(ItemWindow made, float top)
    {
        const float Gap = 8f, High = 352f;
        float side = Ui.HalfWidth - 8f, w = made.Width, h = made.Height;
        List<float> columns = new() { locked!.Corner.x + locked.Width + Gap, locked.Corner.x - w - Gap, locked.Corner.x + locked.Width + w + 2f * Gap, locked.Corner.x - 2f * w - 2f * Gap };
        List<float> lines = new() { top };
        lines.AddRange(items.Select(i => i.Corner.y - i.Height - Gap));
        lines.AddRange(items.Select(i => i.Corner.y + h + Gap));
        foreach (float x in columns.Where(x => x >= -side && x + w <= side))
        {
            foreach (float y in lines.Select(y => Mathf.Clamp(y, -High + h, High)))
            {
                if (!items.Any(i => x < i.Corner.x + i.Width && x + w > i.Corner.x && y > i.Corner.y - i.Height && y - h < i.Corner.y))
                    return new Vector2(Mathf.Round(x), Mathf.Round(y));
            }
        }
        // no room left: on top, a little further down each time
        float step = items.Count * 14f;
        return new Vector2(Mathf.Clamp(columns[0], -side, side - w) - step, Mathf.Clamp(top - step, -High + h, High));
    }

    private string TipFor(int index)
    {
        if (locked!.IsMore(index))
            return "Show all";
        Tile tile = locked.TileOf(index);
        string text = $"{(tile.Bolt == null ? GameItems.Name(tile.Gear, tile.Name) : tile.Name)}\n{AtlasRules.Kind(tile)}" + (tile.Bolt != null ? "\n" + AtlasRules.Dull(tile.Bolt.Line) : "");
        return PlaceWindow.Link(tile.Quest) == "" ? text : text + $"\n[{AtlasRules.QuestColor}]Left click: open the quest[-]";
    }

    private void Close(ItemWindow item)
    {
        items.Remove(item);
        item.Close();
        leaving.Add(item);
    }

    private void CloseNewest()
    {
        if (items.Count > 0)
            Close(items[^1]);
        else
            CloseAll();
    }

    public void CloseAll()
    {
        foreach (ItemWindow item in items.ToList())
            Close(item);
        locked?.Close();
        locked = null;
    }

    /// <summary>The game's own way from the map to the missions, then to this one.</summary>
    private bool OpenJournal(string id)
    {
        map.OnMissionsNav();
        if (InterfaceManager.TryGetPanel(out Panel_MissionsStory journal) && journal != null)
            journal.NavigateToMissionById(id);
        return true;
    }
}
