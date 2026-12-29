using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace ModsPage;

/// <summary>What the page is drawn with: a layer of its own on the Options screen, and where the mouse is on it.</summary>
internal static class Stage
{
    public const float FadeTime = 0.2f;

    /// <summary>The game's font draws its letters this share of their size too high.</summary>
    private const float TextDrop = 0.11f;

    public static readonly Color White = Frost.Tint("FAFAFA"), Grey = Frost.Tint("C8C8C8"), Quiet = Frost.Tint("FAFAFA", 0.47f);

    private static Shader? shader;
    private static Camera? eye;

    /// <summary>An empty layer on the given screen, above everything it shows. It is off; switch it on when it's finished.</summary>
    public static UIPanel Raise(MelonLogger.Instance log, GameObject under, string name)
    {
        if (shader == null)
            shader = Shader.Find("Unlit/Transparent Colored");
        if (shader == null)
            throw new InvalidOperationException("The menu's shader wasn't found.");
        Frost.Load(log);
        eye = null; // the main menu and the game each have their own

        int depth = 0, order = 0, layer = under.layer;
        Il2CppSystem.Collections.Generic.List<UIPanel> open = UIPanel.list;
        for (int i = 0; i < open.Count; i++)
        {
            UIPanel other = open[i];
            if (other == null || other.gameObject.layer != layer)
                continue;
            depth = Math.Max(depth, other.depth);
            order = Math.Max(order, other.sortingOrder);
        }

        // on the screen itself, so it goes away with it
        GameObject holder = NGUITools.AddChild(under);
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the menus
        holder.name = name;
        holder.layer = layer;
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
        label.transform.localPosition = new Vector3(x, y - (label.pivot is UIWidget.Pivot.TopLeft or UIWidget.Pivot.Top ? 0f : label.fontSize * TextDrop), 0f);

    /// <summary>Changes a text, which may be empty.</summary>
    public static void Write(UILabel label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            label.text = " ";
            return;
        }
        label.text = text;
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
        if (eye == null)
            eye = NGUITools.FindCameraForLayer(panel.gameObject.layer);
        if (eye == null)
            return false;
        Vector3 found = panel.transform.InverseTransformPoint(eye.ScreenToWorldPoint(new Vector3(screen.x, screen.y, 0f)));
        at = new Vector2(found.x, found.y);
        return true;
    }

    /// <summary>Moves the layer so that its own point lies where its middle was.</summary>
    public static void Shift(UIPanel panel, Vector2 at)
    {
        Transform own = panel.transform;
        own.localPosition += own.localRotation * Vector3.Scale(new Vector3(at.x, at.y, 0f), own.localScale);
    }

    public static void Alpha(UIWidget? part, float alpha)
    {
        if (part != null && Mathf.Abs(part.color.a - alpha) > 0.002f)
            part.color = new Color(part.color.r, part.color.g, part.color.b, alpha);
    }

    public static void Show(UIWidget? part, bool shown)
    {
        if (part != null && part.gameObject.activeSelf != shown)
            part.gameObject.SetActive(shown);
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
/// The "Mods" line in the game's Options and the page it opens: every setting of the mods, grouped by mod, in the dark,
/// open look of the game's own screens. Changes apply at once. Back, Esc and a right click lead back to Options.
/// If anything of it fails, it switches itself off until the next launch and Options is as the game made it.
/// Call Install once and Tick every frame.
/// </summary>
public static class Page
{
    private const string ItemId = "Mods", ItemText = "Mods", ItemTip = "Keys and switches of your mods";

    private const float HalfWide = 620f; // what a screen needs to be wide on either side; on a narrower one all gets smaller
    private const float TitleX = -594f, TitleY = 315f;
    private const int Lines = 13;
    private const float Top = 262f, RowHigh = 36f, Left = -370f, Right = 370f, Wide = Right - Left;
    private const float ControlAt = 250f, ArrowAside = 78f, ArrowReach = 16f, ValueWide = 118f; // the value and the arrows beside it
    private const float BoxAt = ControlAt + ArrowAside, Box = 20f, TextWide = 300f;
    private const float PlaceWide = 96f, PlaceHigh = 34f, PlaceFrom = 43f / 280f, PlaceUntil = 240f / 280f; // the line under a number
    private const float BarAt = Right + 26f;
    private const float TipY = Top - Lines * RowHigh - 14f;
    private const float BackX = 566f, BackY = -317f, ResetX = 418f;
    private const float KeysX = TitleX, KeysWide = 84f; // the way to the list of all hotkeys, bottom left
    private const float Rest = 0.47f, HeadRest = 0.7f;
    private const float IndexX = TitleX, IndexTop = Top - RowHigh / 2f, IndexHigh = 26f, IndexWide = 176f; // the mods' names at the left
    private const int MostMarks = 20, WheelLines = 3;
    private const float ReasonFor = 3f, NotesEvery = 1f, HoldFirst = 0.4f, HoldNext = 0.08f;
    private static readonly Color Alarm = Frost.Tint("E0652B"); // of the game's own sign for danger

    /// <summary>One line of the list: a mod's heading, one of its settings, or the words that it has none.</summary>
    private sealed class Entry
    {
        public Group? Head;
        public Row? Row;
        public string? About; // what the mod does, under its heading
        public bool Empty;
        public int Mod;
    }

    /// <summary>One mod in the list at the left: where it starts in the settings, to jump there.</summary>
    private sealed class Mark
    {
        public string Title = "";
        public int Head, First = -1;
        public UILabel? Name;
    }

    /// <summary>The parts of one line on the screen. They are made once; scrolling fills them with other entries.</summary>
    private sealed class Slot
    {
        public float Y, Lit, LessLit, MoreLit;
        public UITexture? Light, Rule, Less, More, LessBack, MoreBack, Mist, Plate, Tick, KeyPlate, PlaceBack, Place;
        public UILabel Name = null!, Note = null!, Value = null!, Head = null!, Version = null!, About = null!;
        public Entry? Now;
        public string SaidName = "", SaidNote = "", SaidValue = "", SaidHead = "", SaidVersion = "", SaidAbout = "";
        public bool Noted, Warned, Waits, Fresh;
        public int PlaceAt = -1;
        public Rect PlaceCell;
    }

    private static MelonLogger.Instance? log;
    private static bool off;
    private static readonly Action onAsked = Asked;
    private static Il2CppSystem.Action? action; // both kept, so that the game's menu never calls something that is gone
    private static Panel_OptionsMenu? menuOf, asked, options;

    private static readonly List<Entry> entries = new();
    private static readonly List<Slot> slots = new();
    private static readonly List<Mark> marks = new();
    private static UIPanel? panel;
    private static UITexture? backFill, thumb, bar, resetLight, keysLight;
    private static UILabel? backText, tip, resetText, resetKey, keysText;
    private static readonly List<GameObject> resetParts = new();
    private static int scroll, chosen = -1, openedAt, heldTurn;
    private static Row? waiting, held;
    private static KeyCode pressed; // while a key setting waits: the key that is down
    private static string reason = "", saidTip = "";
    private static float reasonAge, notesAge, backLit, resetLit, thumbHigh, nextHold, nextKeyHold, nextMoveHold;
    private static bool dragging, leaving, afterKeys;
    private static float keysLit;
    private static Vector3 lastMouse;

    /// <summary>Whether the page is on the screen.</summary>
    public static bool Shown => panel != null;

    public static void Install(HarmonyLib.Harmony harmony, MelonLogger.Instance logger)
    {
        log = logger;
        try
        {
            harmony.Patch(AccessTools.Method(typeof(Panel_OptionsMenu), nameof(Panel_OptionsMenu.ConfigureMenu)),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(Page), nameof(AfterMenuMade))));
        }
        catch (Exception ex)
        {
            Fail("The Mods line couldn't be added to Options", ex);
        }
    }

    /// <summary>One frame. Does nothing while the page is closed.</summary>
    public static void Tick()
    {
        if (off)
            return;
        try
        {
            if (asked != null)
            {
                Panel_OptionsMenu from = asked;
                asked = null;
                Open(from);
            }
            else if (panel != null)
                Work();
        }
        catch (Exception ex)
        {
            Fail("The Mods page stopped", ex);
        }
    }

    /// <summary>Switches everything off until the next launch and gives Options back as the game made it.</summary>
    private static void Fail(string what, Exception ex)
    {
        off = true;
        log?.Error($"{what}; it is off until the next launch: {ex}");
        try
        {
            Close(true);
        }
        catch (Exception more)
        {
            log?.Error($"Closing the Mods page: {more.Message}");
        }
    }


    /*
    ** The line in Options
    */
    private static void AfterMenuMade(Panel_OptionsMenu __instance)
    {
        if (off || __instance == null)
            return;
        try
        {
            BasicMenu? menu = __instance.m_BasicMenu;
            if (menu == null || menu.HasActiveItemByID(ItemId))
                return;
            action ??= Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(onAsked);
            menuOf = __instance;
            int at = menu.GetItemCount();
            Color normal = default, lit = default; // what the game gives its own lines
            Il2CppSystem.Collections.Generic.List<BasicMenu.BasicMenuItemModel> made = menu.m_ItemModelList;
            if (made != null && made.Count > 0 && made[made.Count - 1] != null)
                (normal, lit) = (made[made.Count - 1].m_NormalTint, made[made.Count - 1].m_HighlightTint);
            try
            {
                Room.For(menu, at + 1);
            }
            catch (Exception ex) // where the game has room of its own, the line still comes
            {
                log?.Warning($"No room could be made for the Mods line: {ex.Message}");
            }
            if (menu.AddItem(ItemId, at, at, ItemText, ItemTip, "", action, normal, lit) == null)
                log?.Warning($"The game took no Mods line in Options: it has {at} lines and room for {menu.m_MenuItems?.Count ?? 0}.");
        }
        catch (Exception ex)
        {
            off = true;
            log?.Error($"The Mods line couldn't be added to Options; it is off until the next launch: {ex}");
        }
    }

    /// <summary>The game's menu calls this in the middle of its own work, so the page opens a moment later, from Tick.</summary>
    private static void Asked()
    {
        if (off)
            return;
        asked = menuOf;
    }


    /*
    ** Opening and closing
    */
    private static void Open(Panel_OptionsMenu from)
    {
        Close(false);
        if (from == null || !from.gameObject.activeInHierarchy || from.m_BasicMenu == null || from.m_MainTab == null)
            return;
        UILabel? model = from.m_OptionDescriptionLabel;
        if (model == null)
            model = from.m_BasicMenu.m_DescriptionLabel;
        if (model == null)
            model = from.m_BasicMenu.m_TitleLabel;
        if (model == null)
            throw new InvalidOperationException("Options has no text to copy.");

        entries.Clear();
        marks.Clear();
        foreach (Group group in Settings.Read())
        {
            if (group == null)
                continue;
            int mod = marks.Count;
            Mark mark = new() { Title = group.Title ?? "", Head = entries.Count };
            marks.Add(mark);
            entries.Add(new Entry { Head = group, Mod = mod });
            string about = (group.About ?? "").Trim();
            if (about.Length > 0)
                entries.Add(new Entry { About = about, Mod = mod });
            int before = entries.Count;
            if (group.Rows != null)
            {
                foreach (Row row in group.Rows)
                {
                    if (row != null)
                        entries.Add(new Entry { Row = row, Mod = mod });
                }
            }
            if (entries.Count == before)
                entries.Add(new Entry { Empty = true, Mod = mod });
            else
                mark.First = before;
        }

        options = from;
        Build(from.gameObject, model);
        // the game's own list steps aside the way it does for its own pages
        from.m_BasicMenu.Enable(false);
        from.m_MainTab.SetActive(false);
        GameAudioManager.PlayGUIButtonClick();
    }

    /// <summary>Takes the page away and saves. With back, the Options list returns the way the game brings it back itself.</summary>
    private static void Close(bool back)
    {
        bool was = panel != null;
        Stage.Remove(ref panel);
        slots.Clear();
        entries.Clear();
        marks.Clear();
        resetParts.Clear();
        backFill = thumb = bar = resetLight = keysLight = null;
        backText = tip = resetText = resetKey = keysText = null;
        waiting = held = null;
        pressed = KeyCode.None;
        if (afterKeys)
            KeyWindow.Close(); // the list was opened from here and goes with the page
        dragging = leaving = afterKeys = false;
        keysLit = 0f;
        chosen = -1;
        scroll = 0;
        reason = saidTip = "";
        backLit = resetLit = 0f;
        Panel_OptionsMenu? from = options;
        options = null;
        if (back && from != null && from.gameObject.activeInHierarchy && from.m_MainTab != null && !from.m_MainTab.activeSelf)
            from.MainMenuTabOnEnable();
        if (was)
            Settings.Save();
    }

    private static void Build(GameObject under, UILabel model)
    {
        panel = Stage.Raise(log!, under, "ModsPage");
        GameObject root = panel.gameObject;
        if (Stage.Find(panel, new Vector3(Screen.width / 2f, Screen.height / 2f), out Vector2 middle))
            Stage.Shift(panel, middle);
        Stage.Find(panel, new Vector3(Screen.width, Screen.height), out Vector2 corner);
        if (corner.y > 10f && Mathf.Abs(corner.y - 360f) > 4f) // the screen is 720 of the page's units high, whatever Options itself counts in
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

        // a screen of its own: nothing of the list behind it shows, and no click reaches it
        UITexture back = Ui.Back(root, Stage.Make, 1, Frost.Tint("050809"));
        back.SetDimensions((int)(Math.Max(corner.x, HalfWide) * 2f) + 60, (int)(Math.Max(corner.y, 360f) * 2f) + 60);
        BoxCollider wall = back.gameObject.AddComponent<BoxCollider>();
        wall.isTrigger = true;
        wall.size = new Vector3(back.width, back.height, 1f);
        Stage.Piece(root, "bg_texture1", 130f, -40f, 760f, 860f, 2, Frost.Tint("7F9690", 0.07f));
        Stage.Piece(root, "bg_texture1", -330f, -60f, 640f, 700f, 2, Frost.Tint("7F9690", 0.05f));

        Color clear = Frost.Tint("FAFAFA", 0f);
        Stage.Piece(root, "backHeader", TitleX + 46f, TitleY + 6f, 150f, 150f, 3, Frost.Tint("FAFAFA", 0.6f));
        Stage.Text(root, model, "MODS", TitleX, TitleY, 22, UIWidget.Pivot.Left, Stage.White);

        for (int i = 0; i < Lines; i++)
            slots.Add(MakeSlot(root, model, Top - RowHigh * (i + 0.5f), clear));
        // with more than one mod, their names at the left: the one you're in is bright, a click jumps to another
        for (int i = 0; marks.Count > 1 && i < marks.Count && i < MostMarks; i++)
            marks[i].Name = Stage.Text(root, model, "", IndexX, IndexTop - IndexHigh * i, 14, UIWidget.Pivot.Left, Stage.Quiet);

        Stage.Piece(root, "linebreak_description", 0f, TipY, Wide + 20f, 8f, 8, Frost.Tint("DEE0E1", 0.22f));
        tip = Stage.Text(root, model, "", Left, TipY - 10f, 14, UIWidget.Pivot.TopLeft, Stage.Grey, (int)Wide);
        tip.alignment = NGUIText.Alignment.Left;
        tip.maxLineCount = 2;
        tip.spacingY = 2;

        float high = Lines * RowHigh;
        bar = Stage.Piece(root, "scrollbar_back", BarAt, Top - high / 2f, 11f, high - 8f, 8, Frost.Tint("FAFAFA", 0.03f));
        thumb = Stage.Piece(root, "scrollbar_thumb", BarAt, Top, 10f, 40f, 9, Frost.Tint("FAFAFA", 0.24f));

        // back to the default, only offered for a setting that was changed
        resetLight = Stage.Piece(root, "TLDHOME_MenuHighlight", ResetX - 46f, BackY, 150f, 30f, 7, clear);
        UITexture? keyMist = Stage.Piece(root, "checkboxB", ResetX - 104f, BackY, 62f, 62f, 9, new Color(1f, 1f, 1f, 0.6f));
        UITexture? keyPlate = Stage.Piece(root, "inv_statBack", ResetX - 104f, BackY, 34f, 22f, 10, new Color(0f, 0f, 0f, 0.6f), 20);
        resetKey = Stage.Text(root, model, "DEL", ResetX - 104f, BackY, 12, UIWidget.Pivot.Center, Stage.White);
        resetText = Stage.Text(root, model, "DEFAULT", ResetX - 78f, BackY, 15, UIWidget.Pivot.Left, Stage.Quiet);
        foreach (UIWidget? part in new UIWidget?[] { resetLight, keyMist, keyPlate, resetKey, resetText })
        {
            if (part != null)
                resetParts.Add(part.gameObject);
        }

        // the list of all hotkeys, when a mod has one
        if (Settings.Keys().Count > 0)
        {
            keysLight = Stage.Piece(root, "TLDHOME_MenuHighlight", KeysX + KeysWide / 2f - 6f, BackY, KeysWide + 56f, 30f, 7, clear);
            keysText = Stage.Text(root, model, "HOTKEYS", KeysX, BackY, 15, UIWidget.Pivot.Left, Stage.Quiet);
        }

        Stage.Piece(root, "menuButtonBack_outer", BackX, BackY, 143f, 82f, 9, Frost.Tint("FAFAFA", 0.6f));
        Stage.Piece(root, "menuButtonBack_fill", BackX, BackY, 109f, 38f, 8, new Color(0f, 0f, 0f, 0.6f));
        backFill = Stage.Piece(root, "menuButtonBack_fill", BackX, BackY, 109f, 38f, 10, clear);
        backText = Stage.Text(root, model, "BACK", BackX, BackY, 15, UIWidget.Pivot.Center, Stage.Quiet);

        root.SetActive(true); // still invisible, Work fades it in; texts are measured best while they're on
        foreach (Mark mark in marks)
        {
            if (mark.Name == null)
                continue;
            Stage.Write(mark.Name, mark.Title);
            Stage.Fit(mark.Name, IndexWide);
        }
        chosen = Next(-1, 1);
        Fill();
        ShowChosen();
        openedAt = Time.frameCount;
        lastMouse = Input.mousePosition;
        notesAge = 0f;
    }

    private static Slot MakeSlot(GameObject root, UILabel model, float y, Color clear)
    {
        const float Less = ControlAt - ArrowAside, More = ControlAt + ArrowAside;
        Slot slot = new()
        {
            Y = y,
            Light = Stage.Piece(root, "TLDHOME_MenuHighlight", 0f, y, Wide + 24f, RowHigh - 4f, 7, clear),
            Name = Stage.Text(root, model, "", Left, y, 16, UIWidget.Pivot.Left, Stage.White),
            Note = Stage.Text(root, model, "", Left, y - 9f, 12, UIWidget.Pivot.Left, Stage.Quiet),
            Value = Stage.Text(root, model, "", ControlAt, y, 15, UIWidget.Pivot.Center, Stage.White),
            Head = Stage.Text(root, model, "", Left, y - 3f, 14, UIWidget.Pivot.Left, Frost.Tint("FAFAFA", HeadRest)),
            About = Stage.Text(root, model, "", Left, y + RowHigh / 2f - 2f, 12, UIWidget.Pivot.TopLeft, Frost.Tint("C8C8C8", 0.8f), (int)Wide),
            Version = Stage.Text(root, model, "", Left, y - 3f, 12, UIWidget.Pivot.Left, Stage.Quiet),
            Rule = Stage.Piece(root, "linebreak_description", 0f, y - RowHigh / 2f + 3f, Wide + 20f, 8f, 8, Frost.Tint("DEE0E1", 0.22f)),
            LessBack = Stage.Piece(root, "arrow_nav2_back", Less, y, 34f, 34f, 9, Stage.White),
            MoreBack = Stage.Piece(root, "arrow_nav3_back", More, y, 34f, 34f, 9, Stage.White),
            Less = Stage.Piece(root, "arrow_nav2", Less, y, 34f, 34f, 10, Stage.Quiet),
            More = Stage.Piece(root, "arrow_nav3", More, y, 34f, 34f, 10, Stage.Quiet),
            Mist = Stage.Piece(root, "checkboxB", BoxAt, y, Box * 2.4f, Box * 2.4f, 9, new Color(1f, 1f, 1f, 0.6f)),
            Plate = Stage.Piece(root, "inv_slotBack", BoxAt, y, Box, Box, 10, new Color(0f, 0f, 0f, 0.6f)),
            Tick = Stage.Piece(root, "checkbox_checkmarkA", BoxAt, y, Box * 1.05f, Box * 1.05f, 11, Stage.White),
            KeyPlate = Stage.Piece(root, "inv_statBack", ControlAt, y, ValueWide, 24f, 8, Frost.Tint("9CB0AE", 0.15f), 20),
        };
        const float Full = PlaceWide / (PlaceUntil - PlaceFrom);
        slot.PlaceBack = Stage.Piece(root, "progressbar_horizontal2", ControlAt, y - 12f, Full, PlaceHigh * 0.5f, 8, Frost.Tint("8A9296", 0.45f));
        slot.Place = Stage.Piece(root, "progressbar_horizontal1", ControlAt, y - 12f, Full, PlaceHigh * 0.5f, 9, Frost.Tint("FAFAFA", 0.75f));
        if (slot.Place != null)
            slot.PlaceCell = slot.Place.uvRect;
        // three lines at most; the third reaches a little into the next line's empty top
        slot.About.alignment = NGUIText.Alignment.Left;
        slot.About.maxLineCount = 3;
        slot.About.spacingY = 2;
        return slot;
    }


    /*
    ** What it shows
    */
    private static int LastScroll => Math.Max(0, entries.Count - Lines);

    private static Row? Chosen => chosen >= 0 && chosen < entries.Count ? entries[chosen].Row : null;

    /// <summary>The next line that holds a setting, from the given one in the given direction; the given one if there is none.</summary>
    private static int Next(int from, int step)
    {
        for (int i = from + step; i >= 0 && i < entries.Count; i += step)
        {
            if (entries[i].Row != null)
                return i;
        }
        return from;
    }

    /// <summary>Puts the entries into the lines on the screen and brings every value up to date.</summary>
    private static void Fill()
    {
        scroll = Math.Clamp(scroll, 0, LastScroll);
        for (int i = 0; i < slots.Count; i++)
        {
            Slot slot = slots[i];
            Entry? entry = scroll + i < entries.Count ? entries[scroll + i] : null;
            if (!ReferenceEquals(entry, slot.Now))
            {
                slot.Now = entry;
                slot.Lit = slot.LessLit = slot.MoreLit = 0f;
                slot.PlaceAt = -1;
                slot.Fresh = true; // nothing fades in on a line that only scrolled
            }
            Paint(slot);
        }
        bool longer = LastScroll > 0;
        Stage.Show(bar, longer);
        Stage.Show(thumb, longer);
        if (longer)
        {
            float high = Lines * RowHigh;
            thumbHigh = Math.Max(30f, high * Lines / entries.Count);
            Frost.Size(thumb, 10f, thumbHigh);
            Frost.Move(thumb, BarAt, Top - thumbHigh / 2f - (high - thumbHigh) * scroll / LastScroll);
        }
    }

    private static void Say(UILabel label, ref string said, string? text)
    {
        text ??= "";
        if (text == said)
            return;
        said = text;
        Stage.Write(label, text);
    }

    /// <summary>One line: which parts show, and what they say now. Only what changed is touched.</summary>
    private static void Paint(Slot slot)
    {
        Entry? entry = slot.Now;
        Row? row = entry?.Row;
        Group? head = entry?.Head;
        RowKind? kind = row?.Kind;
        bool waits = row != null && ReferenceEquals(row, waiting);
        bool arrows = kind is RowKind.Choice or RowKind.Number, boxed = kind == RowKind.Switch;

        Stage.Show(slot.Light, row != null);
        Stage.Show(slot.Name, row != null || entry?.Empty == true);
        Stage.Show(slot.Note, row != null);
        Stage.Show(slot.Value, row != null);
        Stage.Show(slot.Head, head != null);
        Stage.Show(slot.Version, head != null);
        Stage.Show(slot.Rule, head != null);
        Stage.Show(slot.Less, arrows);
        Stage.Show(slot.More, arrows);
        Stage.Show(slot.LessBack, arrows);
        Stage.Show(slot.MoreBack, arrows);
        Stage.Show(slot.Mist, boxed);
        Stage.Show(slot.Plate, boxed);
        Stage.Show(slot.Tick, boxed);
        Stage.Show(slot.KeyPlate, kind == RowKind.Key);
        Stage.Show(slot.PlaceBack, kind == RowKind.Number);
        Stage.Show(slot.Place, kind == RowKind.Number);

        string? about = entry?.About;
        Stage.Show(slot.About, about != null);
        if (about != null)
        {
            Say(slot.About, ref slot.SaidAbout, about);
            return;
        }
        if (head != null)
        {
            Say(slot.Head, ref slot.SaidHead, (head.Title ?? "").ToUpperInvariant());
            Say(slot.Version, ref slot.SaidVersion, head.Version);
            Stage.Move(slot.Version, Left + slot.Head.printedSize.x + 10f, slot.Y - 3f);
            return;
        }
        if (entry?.Empty == true)
        {
            Say(slot.Name, ref slot.SaidName, "No settings");
            Stage.Move(slot.Name, Left, slot.Y);
            Stage.Alpha(slot.Name, Rest);
            return;
        }
        if (row == null)
            return;

        // the words under the name: why a key was refused, for a moment, and otherwise the setting's own note
        bool warned = waits && reason.Length > 0;
        string note = warned ? reason : waits ? (row.CanBeEmpty ? "Esc leaves it as it is, Delete empties it" : "Esc leaves it as it is") : row.Note ?? "";
        Say(slot.Name, ref slot.SaidName, row.Label);
        Say(slot.Note, ref slot.SaidNote, note);
        bool noted = note.Length > 0;
        if (noted != slot.Noted || slot.Fresh)
        {
            slot.Noted = noted;
            Stage.Move(slot.Name, Left, noted ? slot.Y + 7f : slot.Y);
        }
        if (warned != slot.Warned || slot.Fresh)
        {
            slot.Warned = warned;
            slot.Note.color = warned ? Alarm : Stage.Quiet;
        }
        float room = (kind == RowKind.Text ? Right - 6f - TextWide : ControlAt - ArrowAside) - 30f - Left;
        Stage.Fit(slot.Name, room);
        Stage.Fit(slot.Note, room);

        string value = kind switch
        {
            RowKind.Switch => row.On ? "On" : "Off",
            RowKind.Choice => row.Choices != null && row.Choice >= 0 && row.Choice < row.Choices.Count ? row.Choices[row.Choice] : "",
            RowKind.Number => row.NumberText,
            RowKind.Key => waits ? "Press a key" : string.IsNullOrEmpty(row.KeyText) ? "None" : row.KeyText,
            _ => row.Text,
        } ?? "";
        if (value != slot.SaidValue || waits != slot.Waits || slot.Fresh)
        {
            Say(slot.Value, ref slot.SaidValue, value);
            slot.Value.transform.localScale = Vector3.one;
            Stage.Fit(slot.Value, kind == RowKind.Text ? TextWide : ValueWide - 8f);
            // a text that only informs may be long, so it ends at the right edge
            float at = kind == RowKind.Text ? Right - 6f - Mathf.Min(TextWide, slot.Value.printedSize.x) / 2f : ControlAt;
            Stage.Move(slot.Value, at, kind == RowKind.Number ? slot.Y + 3f : slot.Y);
        }
        slot.Waits = waits;

        if (kind == RowKind.Number && slot.Place != null)
        {
            float share = row.Max > row.Min ? Mathf.Clamp01((row.Number - row.Min) / (row.Max - row.Min)) : 0f;
            int at = Mathf.RoundToInt(share * PlaceWide * 2f);
            if (at != slot.PlaceAt)
            {
                slot.PlaceAt = at;
                const float Full = PlaceWide / (PlaceUntil - PlaceFrom);
                float shown = at == 0 ? 0.01f : PlaceFrom + at / 2f / Full;
                slot.Place.uvRect = new Rect(slot.PlaceCell.x, slot.PlaceCell.y, slot.PlaceCell.width * shown, slot.PlaceCell.height);
                Frost.Size(slot.Place, Full * shown, PlaceHigh * 0.5f);
                Frost.Move(slot.Place, ControlAt - Full * (1f - shown) / 2f, slot.Y - 12f);
            }
        }
        Glow(slot, slot.Fresh ? 1f : 0f);
        slot.Fresh = false;
    }

    /// <summary>How bright a line is: the chosen one is lit, a switch that is off and a text that only informs stay dim.</summary>
    private static void Glow(Slot slot, float step)
    {
        Row? row = slot.Now?.Row;
        if (row == null)
            return;
        bool now = chosen >= 0 && chosen < entries.Count && ReferenceEquals(entries[chosen], slot.Now);
        slot.Lit = Mathf.MoveTowards(slot.Lit, now ? 1f : 0f, step);
        bool waits = ReferenceEquals(row, waiting);
        bool dim = row.Kind == RowKind.Text || (row.Kind == RowKind.Switch && !row.On);
        Frost.Alpha(slot.Light, 0.25f * slot.Lit);
        Stage.Alpha(slot.Name, Mathf.Lerp(0.8f, 1f, slot.Lit));
        Stage.Alpha(slot.Value, waits ? 0.6f + 0.4f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 3f)) : Mathf.Lerp(dim ? Rest : 0.8f, dim ? 0.7f : 1f, slot.Lit));
        Frost.Alpha(slot.Less, Mathf.Lerp(Rest, 1f, slot.LessLit));
        Frost.Alpha(slot.More, Mathf.Lerp(Rest, 1f, slot.MoreLit));
        if (row.Kind == RowKind.Switch)
            Frost.Alpha(slot.Tick, Mathf.MoveTowards(slot.Tick != null ? slot.Tick.color.a : 0f, row.On ? 1f : 0f, step));
        if (row.Kind == RowKind.Key)
            Frost.Alpha(slot.KeyPlate, waits ? 0.32f : Mathf.Lerp(0.15f, 0.22f, slot.Lit));
    }

    /// <summary>The line under the list tells about the chosen setting, and the way back to its default is offered if it was changed.</summary>
    private static void ShowChosen()
    {
        Row? row = Chosen;
        string text = row?.Tip ?? "";
        if (text != saidTip)
        {
            saidTip = text;
            Stage.Write(tip!, text);
        }
        bool offered = row != null && waiting == null && row.Kind != RowKind.Text && row.Changed;
        foreach (GameObject part in resetParts)
        {
            if (part.activeSelf != offered)
                part.SetActive(offered);
        }
    }

    /// <summary>Scrolls just far enough that the chosen line shows, with its mod's heading if that is right above it.</summary>
    private static void Reveal()
    {
        if (chosen < 0)
            return;
        int first = chosen; // with its mod's heading and explanation, if they are right above it
        while (first > 0 && entries[first - 1].Row == null && entries[first - 1].Mod == entries[chosen].Mod)
            first--;
        if (first < scroll)
            scroll = first;
        else if (chosen >= scroll + Lines)
            scroll = chosen - Lines + 1;
    }


    /*
    ** What you do with it
    */
    private static void Work()
    {
        // Options was closed or left some other way: the page goes with it
        if (options == null || !options.gameObject.activeInHierarchy)
        {
            Close(false);
            return;
        }
        if (options.m_MainTab != null && options.m_MainTab.activeSelf)
        {
            Close(false);
            return;
        }

        if (leaving)
        {
            if (!Input.GetKey(KeyCode.Escape) && !Input.GetMouseButton(0) && !Input.GetMouseButton(1))
                Close(true);
            return;
        }

        // the list of all hotkeys lies over the page: the page waits, also for the press that closed the list to end
        if (KeyWindow.Shown)
        {
            afterKeys = true;
            try
            {
                KeyWindow.Tick(); // does nothing when it already ran in this frame; it keeps the list alive when nothing else runs it
            }
            catch (Exception ex)
            {
                KeyWindow.Close();
                log!.Warning($"The list of hotkeys was closed: {ex.Message}");
            }
            return;
        }
        if (afterKeys)
        {
            if (Input.GetKey(KeyCode.Escape) || Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter) || Input.GetMouseButton(0) || Input.GetMouseButton(1))
                return;
            afterKeys = false;
            lastMouse = Input.mousePosition;
        }

        float dt = Time.unscaledDeltaTime, step = dt / Stage.FadeTime;
        if (panel!.alpha < 1f)
            panel.alpha = Mathf.MoveTowards(panel.alpha, 1f, step);
        bool known = Stage.Find(panel, Input.mousePosition, out Vector2 mouse);
        bool fresh = Time.frameCount != openedAt; // the click that opened the page isn't meant for it
        bool click = known && fresh && Input.GetMouseButtonDown(0);

        if (waiting != null)
        {
            if (fresh)
                WaitForKey(dt);
            Glows(step);
            return;
        }

        if (fresh && (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1)))
        {
            Leave();
            return;
        }
        bool back = known && Near(mouse, BackX, BackY, 96f, 36f);
        backLit = Mathf.MoveTowards(backLit, back ? 1f : 0f, step);
        Frost.Alpha(backFill, 0.16f * backLit);
        Stage.Alpha(backText, Mathf.Lerp(Rest, 1f, backLit));
        if (back && click)
        {
            Leave();
            return;
        }
        bool keys = keysText != null && known && !dragging && Near(mouse, KeysX + KeysWide / 2f - 6f, BackY, KeysWide + 24f, 32f);
        keysLit = Mathf.MoveTowards(keysLit, keys ? 1f : 0f, step);
        Frost.Alpha(keysLight, 0.25f * keysLit);
        Stage.Alpha(keysText, Mathf.Lerp(Rest, 1f, keysLit));
        if (keys && click && tip != null)
        {
            bool open = false;
            try
            {
                open = KeyWindow.Open(options.gameObject, tip, log!);
            }
            catch (Exception ex) // the page itself stays; the way to the list goes
            {
                log!.Warning($"The list of hotkeys didn't open: {ex.Message}");
                Stage.Show(keysText, false);
                Stage.Show(keysLight, false);
                keysText = null;
            }
            if (open)
            {
                GameAudioManager.PlayGUIButtonClick();
                afterKeys = true;
                return;
            }
        }

        bool changed = false;
        int before = chosen, scrolled = scroll;
        if (fresh)
            changed |= Keys();
        if (known)
            changed |= Mouse(mouse, click);
        Index(mouse, known, click, step);
        if (!Input.GetMouseButton(0))
        {
            dragging = false;
            held = null;
        }

        notesAge += dt;
        if (changed || notesAge >= NotesEvery || scroll != scrolled)
        {
            notesAge = 0f;
            Fill();
            ShowChosen();
        }
        else if (chosen != before)
            ShowChosen();
        Glows(step);

        bool offered = resetParts.Count > 0 && resetParts[0].activeSelf;
        bool over = offered && known && Near(mouse, ResetX - 46f, BackY, 156f, 32f);
        resetLit = Mathf.MoveTowards(resetLit, over ? 1f : 0f, step);
        Frost.Alpha(resetLight, 0.25f * resetLit);
        Stage.Alpha(resetText, Mathf.Lerp(Rest, 1f, resetLit));
        if (over && click)
            Reset();
    }

    /// <summary>Goes to a mod: its heading at the top, its first setting chosen.</summary>
    private static void Jump(int mod)
    {
        if (mod < 0 || mod >= marks.Count)
            return;
        Mark mark = marks[mod];
        if (mark.First >= 0)
            chosen = mark.First;
        scroll = Math.Clamp(mark.Head, 0, LastScroll);
        GameAudioManager.PlayGUIScroll();
    }

    /// <summary>The mods' names at the left: the one of the chosen setting is bright, and a click jumps.</summary>
    private static void Index(Vector2 mouse, bool known, bool click, float step)
    {
        int now = chosen >= 0 && chosen < entries.Count ? entries[chosen].Mod : -1, over = -1;
        for (int i = 0; i < marks.Count; i++)
        {
            UILabel? name = marks[i].Name;
            if (name == null)
                continue;
            if (known && !dragging && mouse.x >= IndexX - 10f && mouse.x <= IndexX + IndexWide && Math.Abs(mouse.y - (IndexTop - IndexHigh * i)) <= IndexHigh / 2f)
                over = i;
            Stage.Alpha(name, Mathf.MoveTowards(name.color.a, i == now ? 1f : i == over ? 0.8f : Rest, step * 0.6f));
        }
        if (over >= 0 && click && over != now)
            Jump(over);
    }

    private static void Glows(float step)
    {
        foreach (Slot slot in slots)
            Glow(slot, step);
    }

    private static bool Near(Vector2 mouse, float x, float y, float width, float height) => Math.Abs(mouse.x - x) <= width / 2f && Math.Abs(mouse.y - y) <= height / 2f;

    private static void Leave()
    {
        GameAudioManager.PlayGUIButtonBack();
        leaving = true; // Options comes back once the key or button is let go, so the same press doesn't close Options too
    }

    private static void Reset()
    {
        Row? row = Chosen;
        if (row == null || !row.Changed)
            return;
        row.Reset();
        GameAudioManager.PlayGUIButtonClick();
        Fill();
        ShowChosen();
    }

    /// <summary>The keyboard. True when a setting changed.</summary>
    private static bool Keys()
    {
        int page = (Input.GetKeyDown(KeyCode.PageDown) ? 1 : 0) - (Input.GetKeyDown(KeyCode.PageUp) ? 1 : 0);
        if (page != 0 && marks.Count > 0)
            Jump(Math.Clamp((chosen >= 0 && chosen < entries.Count ? entries[chosen].Mod : 0) + page, 0, marks.Count - 1));
        int move = (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S) ? 1 : 0) - (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W) ? 1 : 0);
        if (move != 0)
            nextMoveHold = Time.unscaledTime + HoldFirst;
        else if (Time.unscaledTime >= nextMoveHold) // held down: the list is long
        {
            move = (Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.S) ? 1 : 0) - (Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.W) ? 1 : 0);
            nextMoveHold = Time.unscaledTime + HoldNext;
        }
        if (move != 0)
        {
            int next = Next(chosen, move);
            if (next != chosen)
            {
                chosen = next;
                Reveal();
                GameAudioManager.PlayGUIScroll();
            }
            else if (move < 0)
                scroll = 0; // up to the first heading
        }
        Row? row = Chosen;
        if (row == null)
            return false;
        int turn = (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D) ? 1 : 0) - (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A) ? 1 : 0);
        if (turn != 0)
        {
            nextKeyHold = Time.unscaledTime + HoldFirst;
            return Turn(row, turn, true);
        }
        int kept = (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A) ? 1 : 0);
        if (kept != 0 && row.Kind == RowKind.Number && Time.unscaledTime >= nextKeyHold) // held down
        {
            nextKeyHold = Time.unscaledTime + HoldNext;
            return Turn(row, kept, false);
        }
        if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space))
            return Use(row);
        if ((Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace)) && row.Changed && row.Kind != RowKind.Text)
        {
            Reset();
            return true;
        }
        return false;
    }

    /// <summary>The mouse: pointing chooses a line, the wheel scrolls, a click uses what it hits. True when a setting changed.</summary>
    private static bool Mouse(Vector2 mouse, bool click)
    {
        float high = Lines * RowHigh, bottom = Top - high;
        bool inside = mouse.y <= Top && mouse.y > bottom && mouse.x >= Left - 20f && mouse.x <= BarAt + 14f;

        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0f && inside)
            scroll = Math.Clamp(scroll - Math.Sign(wheel) * WheelLines, 0, LastScroll);
        if (click && LastScroll > 0 && Near(mouse, BarAt, Top - high / 2f, 22f, high))
            dragging = true;
        if (dragging)
            scroll = Math.Clamp(Mathf.RoundToInt((Top - thumbHigh / 2f - mouse.y) / (high - thumbHigh) * LastScroll), 0, LastScroll);

        Slot? over = null;
        int line = (int)((Top - mouse.y) / RowHigh);
        if (inside && !dragging && mouse.x <= Right + 12f && line >= 0 && line < slots.Count && slots[line].Now?.Row != null)
            over = slots[line];
        bool moved = (Input.mousePosition - lastMouse).sqrMagnitude > 0.5f || wheel != 0f;
        lastMouse = Input.mousePosition;
        // the keyboard's choice stays until the mouse moves again
        if (over != null && (moved || click))
        {
            int at = entries.IndexOf(over.Now!);
            if (at >= 0 && at != chosen)
                chosen = at;
        }

        bool changed = false;
        foreach (Slot slot in slots)
        {
            Row? row = slot.Now?.Row;
            bool arrows = row != null && row.Kind is RowKind.Choice or RowKind.Number && ReferenceEquals(slot, over);
            bool less = arrows && Math.Abs(mouse.x - (ControlAt - ArrowAside)) <= ArrowReach, more = arrows && Math.Abs(mouse.x - (ControlAt + ArrowAside)) <= ArrowReach;
            float step = Time.unscaledDeltaTime / Stage.FadeTime;
            slot.LessLit = Mathf.MoveTowards(slot.LessLit, less ? 1f : 0f, step);
            slot.MoreLit = Mathf.MoveTowards(slot.MoreLit, more ? 1f : 0f, step);
            if (row == null || !ReferenceEquals(slot, over))
                continue;
            int turn = less ? -1 : more ? 1 : 0;
            if (click)
            {
                if (turn != 0)
                {
                    changed |= Turn(row, turn, true);
                    (held, heldTurn, nextHold) = (row, turn, Time.unscaledTime + HoldFirst);
                }
                else if (row.Kind is RowKind.Switch or RowKind.Key || (row.Kind == RowKind.Choice && Math.Abs(mouse.x - ControlAt) < ArrowAside))
                    changed |= Use(row);
            }
            else if (turn != 0 && turn == heldTurn && ReferenceEquals(row, held) && row.Kind == RowKind.Number && Time.unscaledTime >= nextHold) // held down
            {
                nextHold = Time.unscaledTime + HoldNext;
                changed |= Turn(row, turn, false);
            }
        }
        return changed;
    }

    /// <summary>Left and right: the next choice, around the end, or one step of a number.</summary>
    private static bool Turn(Row row, int turn, bool sound)
    {
        if (row.Kind == RowKind.Choice)
        {
            int count = row.Choices?.Count ?? 0;
            if (count < 2)
                return false;
            row.Choice = ((row.Choice + turn) % count + count) % count;
        }
        else if (row.Kind == RowKind.Number)
        {
            float step = row.Step > 0f ? row.Step : (row.Max - row.Min) / 20f;
            if (step <= 0f)
                return false;
            float next = Mathf.Clamp(row.Min + Mathf.Round((row.Number - row.Min) / step + turn) * step, row.Min, row.Max);
            if (Mathf.Approximately(next, row.Number))
                return false;
            row.Number = next;
        }
        else if (row.Kind == RowKind.Switch)
        {
            if (row.On == turn > 0)
                return false;
            row.On = turn > 0;
        }
        else
            return false;
        if (sound)
            GameAudioManager.PlayGUIScroll();
        return true;
    }

    /// <summary>Enter or a click: flips a switch, or starts waiting for a key.</summary>
    private static bool Use(Row row)
    {
        if (row.Kind == RowKind.Switch)
        {
            row.On = !row.On;
            GameAudioManager.PlayGUIButtonClick();
            return true;
        }
        if (row.Kind == RowKind.Choice)
            return Turn(row, 1, true);
        if (row.Kind != RowKind.Key)
            return false;
        waiting = row;
        pressed = KeyCode.None;
        reason = "";
        reasonAge = 0f;
        GameAudioManager.PlayGUIButtonClick();
        Fill();
        ShowChosen();
        return false;
    }

    /// <summary>While a key setting waits: the next key is meant for it, and nothing else on the page reacts.</summary>
    private static void WaitForKey(float dt)
    {
        Row row = waiting!;
        if (reason.Length > 0)
        {
            reasonAge += dt;
            if (reasonAge >= ReasonFor)
            {
                reason = "";
                Fill();
            }
        }
        // a key counts once it is let go: a mod that gets its new key while it is still going down would take that press as its own
        if (pressed == KeyCode.None)
        {
            pressed = Settings.Pressed();
            return;
        }
        if (Input.GetKey(pressed))
            return;
        KeyCode key = pressed;
        pressed = KeyCode.None;
        bool done = true;
        if (key == KeyCode.Escape)
            GameAudioManager.PlayGUIButtonBack();
        else if (key is KeyCode.Delete or KeyCode.Backspace && row.CanBeEmpty)
        {
            row.ClearKey();
            GameAudioManager.PlayGUIButtonClick();
        }
        else
        {
            string answer = row.TryKey(key) ?? "";
            if (answer.Length > 0)
            {
                (reason, reasonAge, done) = (answer, 0f, false);
                GameAudioManager.PlayGUIError();
            }
            else
                GameAudioManager.PlayGuiConfirm();
        }
        if (done)
        {
            waiting = null;
            reason = "";
            openedAt = Time.frameCount; // the same press isn't meant for the page as well
        }
        Fill();
        ShowChosen();
    }
}
