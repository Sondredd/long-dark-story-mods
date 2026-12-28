using System;
using System.Collections.Generic;
using System.Globalization;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Cheats;

/// <summary>
/// The screen that hands you items, laid out like the game's own backpack: groups at the left, the items in the middle
/// with the sorting under them, the picked one at the right. Only the cells on the screen exist; scrolling, searching,
/// sorting and groups fill the same ones again. The keys that open and close it belong to the caller, except while the
/// search box has the focus. Typing starts a search without a click on the box, Enter and a double click add the picked
/// item, and the wheel changes the amount it points at.
/// </summary>
internal static class GiveMenu
{
    private const string All = "All";
    private const float HalfWide = 620f; // what a screen needs to be wide on either side; on a narrower one all gets smaller
    private const float TitleX = -594f, TitleY = 315f, HeadY = 246f;
    private const float GroupAt = -496f, GroupWide = 44f, GroupHigh = 48.4f;
    private const float TabRest = 0.55f, IconRest = 0.38f;
    private const int Columns = 5, Lines = 4;
    private const float CellWide = 106.4f, CellHigh = 109.4f, Tile = 101f, GridAt = -198.7f, GridLeft = GridAt - Columns * CellWide / 2f, GridHigh = Lines * CellHigh, AreaTop = GridHigh / 2f;
    private const float BarAt = 78f; // the scroll bar
    private const int SortRows = 8;
    private const float SortY = -238f, SortStep = 20f, SortGap = 15f, SortWide = 540f, ArrowWide = 15f;
    private const float SideAt = 330f, SideWide = 404f, TextWide = 380f, PictureY = 62f, PictureWide = 166f, TextHigh = HeadY - 20f - PictureY - PictureWide / 2f + 2f;
    private const int StatRows = 8;
    private const float StatTop = -32f, StatHigh = 19f;
    private const float StripY = -160f, StripHigh = 66f, LabelY = -143f, PickY = -171f, ControlAside = 101f, LineWide = 160f, AddX = 467f, AddY = -237f;
    private const float BackX = 566f, BackY = -317f;
    private const float SearchAt = -43f, SearchWide = 216f, SearchY = HeadY, SearchHigh = 24f;
    private const float LineHigh = 34f, LineFrom = 43f / 280f, LineUntil = 240f / 280f; // where the line lies in the game's picture
    private const float Rest = 0.47f; // how clear things are that you don't point at, as on the game's own screens
    private const float FadeTime = 0.2f, SaidFor = 5f;
    private const int SearchMost = 24;
    private const float TwiceWithin = 0.35f; // two clicks this close are a double click

    private static readonly Dictionary<string, string> Icons = new()
    {
        [All] = "ico_Radial_pack", ["Food and drink"] = "ico_Radial_food", ["First aid"] = "ico_Radial_firstAid", ["Fire starting"] = "ico_inv_Materials",
        ["Clothing"] = "ico_inv_clothing", ["Tools"] = "ico_Radial_tools", ["Weapons"] = "ico_Radial_weapons", ["Materials"] = "ico_crafting", ["Books"] = "ico_journal",
    };

    private sealed class Cell
    {
        public UITexture? Plate;
        public UITexture Picture = null!;
        public UILabel Name = null!, Stat = null!;
        public Thing? Now;
        public Sort? NowBy;
        public bool Shown = true;
    }

    private sealed class Group
    {
        public string Name = "";
        public float Y, Lit;
        public UITexture? Tab, Icon;
    }

    private sealed class SortRow
    {
        public Sort? By;
        public float X, Y, Wide, Lit;
        public UILabel Text = null!;
    }

    /// <summary>One of the four ways to change the amount.</summary>
    private sealed class Stepper
    {
        public float X, Steps, Lit;
        public UITexture? Arrow;
        public UILabel? Text;
    }

    private enum Drag { None, Scroll, Condition, Amount }

    // these last until the game closes
    private static string group = All, search = "", sortName = "", headed = "";
    private static bool sortHigh;
    private static int condition = 100;

    private static readonly List<Cell> cells = new();
    private static readonly List<Group> groupRows = new();
    private static readonly List<SortRow> sortRows = new();
    private static readonly List<(UILabel name, UILabel value)> stats = new();
    private static readonly Dictionary<string, IReadOnlyList<Sort>> known = new();
    private static readonly List<Stepper> steppers = new();
    private static readonly List<Thing> found = new();
    private static readonly List<(Thing thing, float? value)> order = new();
    private static readonly List<GameObject> sideParts = new(), conditionParts = new();
    private static IReadOnlyList<Thing> things = Array.Empty<Thing>();
    private static Func<Thing, float, int, string>? give;
    private static Func<string, IReadOnlyList<Sort>>? sorts;
    private static Sort? by; // null while sorted by name
    private static bool high;
    private static Texture2D? sheet;
    private static UIPanel? panel;
    private static UITexture? hover, chosen, thumb, bar, addFill, backFill, sidePicture, line, sortArrow;
    private static UILabel? searchText, clearText, nothing, hint, groupName, sortTitle, sideName, sideText, sideNote, amountName, amountText, conditionText, addText, backText, said;
    private static Rect lineCell;
    private static Thing? picked;
    private static float amount, saidAge, addLit, hoverLit, backLit, amountAt, thumbHigh, nextStep, pickedAt;
    private static int scroll, openedAt, typedAt = -10, hoverCell = -1;
    private static bool focused;
    private static Drag drag;
    private static Stepper? pressed;

    /// <summary>Whether the window is on the screen. Also turns false when the game removed it, such as on a scene change.</summary>
    public static bool Shown => panel != null;

    /// <summary>
    /// Whether the keys belong to the search box. Still true for the rest of the frame in which Esc or Enter left it, so
    /// that the same key press doesn't close the window.
    /// </summary>
    public static bool Typing => panel != null && (focused || Time.frameCount == typedAt);

    /// <summary>Opens the window. Throws when the game isn't ready; nothing is left behind then.</summary>
    public static void Open(MelonLogger.Instance log, IReadOnlyList<Thing> things, IReadOnlyList<string> groups, Func<string, IReadOnlyList<Sort>> sorts, Texture2D sheet, Func<Thing, float, int, string> give)
    {
        Close();
        try
        {
            (GiveMenu.things, GiveMenu.sorts, GiveMenu.sheet, GiveMenu.give) = (things, sorts, sheet, give);
            Build(log, groups);
        }
        catch
        {
            Close();
            throw;
        }
    }

    public static void Close()
    {
        Stage.Remove(ref panel);
        cells.Clear();
        groupRows.Clear();
        sortRows.Clear();
        stats.Clear();
        known.Clear();
        steppers.Clear();
        found.Clear();
        order.Clear();
        sideParts.Clear();
        conditionParts.Clear();
        things = Array.Empty<Thing>();
        give = null;
        sorts = null;
        by = null;
        sheet = null;
        hover = chosen = thumb = bar = addFill = backFill = sidePicture = line = sortArrow = null;
        searchText = clearText = nothing = hint = groupName = sortTitle = sideName = sideText = sideNote = amountName = amountText = conditionText = addText = backText = said = null;
        picked = null;
        pressed = null;
        pickedAt = 0f;
        focused = false;
        drag = Drag.None;
        scroll = 0;
        hoverCell = -1;
        addLit = hoverLit = backLit = 0f;
    }


    /*
    ** Making it
    */
    private static void Build(MelonLogger.Instance log, IReadOnlyList<string> groups)
    {
        panel = Stage.Raise(log, "CheatsGiveMenu", out UILabel model);
        GameObject root = panel.gameObject;
        if (Stage.Find(panel, new Vector3(Screen.width / 2f, Screen.height / 2f), out Vector2 middle))
            root.transform.localPosition = root.transform.TransformPointIn(middle);
        Stage.Find(panel, new Vector3(Screen.width, Screen.height), out Vector2 corner);
        if (corner.x > 10f && corner.x < HalfWide)
        {
            float smaller = corner.x / HalfWide;
            root.transform.localScale *= smaller;
            corner /= smaller;
        }

        // a screen of its own, so nothing of the one behind it shows
        Ui.Back(root, Stage.Make, 1, Frost.Tint("050809")).SetDimensions((int)(Math.Max(corner.x, HalfWide) * 2f) + 60, (int)(Math.Max(corner.y, 360f) * 2f) + 60);
        Stage.Piece(root, "bg_texture1", 130f, -40f, 760f, 860f, 2, Frost.Tint("7F9690", 0.07f));
        Stage.Piece(root, "bg_texture1", -330f, -60f, 640f, 700f, 2, Frost.Tint("7F9690", 0.05f));

        Color quiet = Frost.Tint("FAFAFA", Rest), grey = Frost.Tint("C8C8C8"), clear = Frost.Tint("FAFAFA", 0f);
        Stage.Piece(root, "backHeader", TitleX + 70f, TitleY + 6f, 190f, 150f, 3, Frost.Tint("FAFAFA", 0.6f));
        Stage.Text(root, model, "GIVE ITEMS", TitleX, TitleY, 22, UIWidget.Pivot.Left, Stage.White);
        groupName = Stage.Text(root, model, "", GridLeft + 10f, HeadY, 18, UIWidget.Pivot.Left, Stage.White);

        Stage.Piece(root, "inv_statBack", SearchAt, SearchY, SearchWide, SearchHigh, 9, Frost.Tint("9CA1A3", 0.13f), 20);
        searchText = Stage.Text(root, model, "", SearchAt - SearchWide / 2f + 12f, SearchY, 13, UIWidget.Pivot.Left, Stage.White);
        searchText.supportEncoding = false; // what you type is shown as it is
        clearText = Stage.Text(root, model, "Clear", SearchAt + SearchWide / 2f - 12f, SearchY, 12, UIWidget.Pivot.Right, quiet);

        AddGroup(root, All);
        foreach (string name in groups)
        {
            if (name != All)
                AddGroup(root, name);
        }
        if (!groupRows.Exists(g => g.Name == group))
            group = All;

        Stage.Piece(root, "inv_gridBack", GridAt, 0f, 890f * 0.6625f, 745f * 0.6625f, 6, Stage.White);
        for (int i = 0; i < SortRows; i++)
            sortRows.Add(new SortRow { Text = Stage.Text(root, model, "", 0f, SortY, 13, UIWidget.Pivot.Left, quiet) });
        sortTitle = Stage.Text(root, model, "", 0f, SortY, 13, UIWidget.Pivot.Left, quiet);
        sortArrow = Stage.Piece(root, "ico_status_arrow", 0f, SortY, 18f, 18f, 9, Stage.White);

        for (int i = 0; i < Columns * Lines; i++)
        {
            Vector2 at = Place(i);
            Cell cell = new()
            {
                Plate = Stage.Piece(root, "inv_slotBack", at.x, at.y, Tile, Tile + 2f, 7, Color.black),
                Picture = Stage.Make(root, "Item", sheet!, new Rect(0f, 0f, 1f, 1f), 62f, 62f, 10, Color.white),
                Name = Stage.Text(root, model, "", at.x, at.y - 21f, 12, UIWidget.Pivot.Top, grey, (int)Tile - 12),
                Stat = Stage.Text(root, model, "", at.x - Tile / 2f + 8f, at.y + Tile / 2f - 11f, 12, UIWidget.Pivot.Left, Stage.White),
            };
            cell.Stat.depth = 21;
            cell.Stat.effectStyle = UILabel.Effect.Shadow; // it may lie on the picture
            cell.Stat.effectColor = new Color(0f, 0f, 0f, 0.8f);
            cell.Stat.effectDistance = Vector2.one;
            Frost.Move(cell.Picture, at.x, at.y + 9f);
            cell.Name.spacingY = 0;
            cell.Name.maxLineCount = 2;
            cell.Name.overflowMethod = UILabel.Overflow.ShrinkContent; // a long name gets smaller and never runs into the next cell
            cell.Name.height = 28;
            cells.Add(cell);
        }
        hover = Stage.Piece(root, "inv_slotInnerGlow", 0f, 0f, Tile, Tile + 2f, 8, clear);
        chosen = Stage.Piece(root, "inv_slotSelected", 0f, 0f, Tile + 20f, Tile + 22f, 9, Frost.Tint("C8CCCC", 0.8f), 25);
        Frost.Show(chosen, false);
        nothing = Stage.Text(root, model, "Nothing found", GridAt, 0f, 14, UIWidget.Pivot.Center, quiet);
        bar = Stage.Piece(root, "scrollbar_back", BarAt, 0f, 11f, GridHigh - 8f, 8, Frost.Tint("FAFAFA", 0.03f));
        thumb = Stage.Piece(root, "scrollbar_thumb", BarAt, 0f, 10f, 40f, 9, Frost.Tint("FAFAFA", 0.24f));

        BuildSide(root, model, quiet, grey, clear);
        root.SetActive(true); // still invisible, Work fades it in; texts are measured best while they're on
        ShowSorts();
        Search(false);
        ShowPicked();
        openedAt = Time.frameCount;
    }

    private static void AddGroup(GameObject root, string name)
    {
        float y = AreaTop - GroupHigh * (groupRows.Count + 0.5f);
        groupRows.Add(new Group
        {
            Name = name, Y = y,
            Tab = Stage.Piece(root, "inv_Tab_selected", GroupAt, y, GroupWide, GroupWide, 7, Frost.Tint("FAFAFA", TabRest)),
            Icon = Stage.Piece(root, Icons.TryGetValue(name, out string? icon) ? icon : "ico_Radial_pack", GroupAt, y, 50f, 50f, 9, Frost.Tint("FAFAFA", IconRest)),
        });
    }

    private static void BuildSide(GameObject root, UILabel model, Color quiet, Color grey, Color clear)
    {
        hint = Stage.Text(root, model, "Pick an item", SideAt, 0f, 14, UIWidget.Pivot.Center, quiet);
        UITexture? smudge = Stage.Piece(root, "backHeader", SideAt, HeadY + 6f, 200f, 158f, 3, Frost.Tint("FAFAFA", 0.45f));
        sideName = Stage.Text(root, model, "", SideAt, HeadY, 18, UIWidget.Pivot.Center, Stage.White);
        sideText = Stage.Text(root, model, "", SideAt, HeadY - 20f, 14, UIWidget.Pivot.Top, grey, (int)TextWide);
        sideText.maxLineCount = 0; // FitText sees to it
        sideNote = Stage.Text(root, model, "", SideAt, HeadY - 60f, 12, UIWidget.Pivot.Top, quiet, (int)TextWide);
        sideNote.maxLineCount = 2;
        sideText.spacingY = sideNote.spacingY = 2;
        sidePicture = Stage.Make(root, "Item", sheet!, new Rect(0f, 0f, 1f, 1f), PictureWide, PictureWide, 10, Color.white);
        Frost.Move(sidePicture, SideAt, PictureY);

        // two beside each other
        for (int i = 0; i < StatRows; i++)
        {
            float left = SideAt - SideWide / 2f + 14f + i % 2 * (SideWide / 2f), y = StatTop - StatHigh * (i / 2);
            stats.Add((Stage.Text(root, model, "", left, y, 13, UIWidget.Pivot.Left, quiet), Stage.Text(root, model, "", left + SideWide / 2f - 28f, y, 13, UIWidget.Pivot.Right, Stage.White)));
        }

        UITexture? strip = Stage.Piece(root, "inv_statBack", SideAt, StripY, SideWide, StripHigh, 7, Frost.Tint("9CB0AE", 0.15f), 20);
        amountName = Stage.Text(root, model, "Amount", SideAt, LabelY, 13, UIWidget.Pivot.Center, quiet);
        amountText = Stage.Text(root, model, "", SideAt, PickY, 16, UIWidget.Pivot.Center, Stage.White);
        foreach ((float x, float steps) in new[] { (-76f, -10f), (-42f, -1f), (42f, 1f), (76f, 10f) })
        {
            bool big = Math.Abs(steps) > 1f;
            string arrow = steps < 0f ? "arrow_nav2" : "arrow_nav3";
            steppers.Add(new Stepper
            {
                X = x, Steps = steps,
                Arrow = big ? null : Stage.Piece(root, arrow, SideAt + x, PickY, 32f, 32f, 10, quiet),
                Text = big ? Stage.Text(root, model, "", SideAt + x, PickY, 13, UIWidget.Pivot.Center, quiet) : null,
            });
        }

        const float LineAt = SideAt + ControlAside;
        UILabel conditionName = Stage.Text(root, model, "Condition", LineAt - LineWide / 2f, LabelY, 13, UIWidget.Pivot.Left, quiet);
        conditionText = Stage.Text(root, model, "", LineAt + LineWide / 2f, LabelY, 13, UIWidget.Pivot.Right, Stage.White);
        float full = LineWide / (LineUntil - LineFrom);
        UITexture? lineBack = Stage.Piece(root, "progressbar_horizontal2", LineAt, PickY, full, LineHigh, 8, Frost.Tint("8A9296", 0.45f));
        line = Stage.Piece(root, "progressbar_horizontal1", LineAt, PickY, full, LineHigh, 9, Frost.Tint("FAFAFA", 0.75f));
        if (line != null)
            lineCell = line.uvRect;

        UITexture? mist = Stage.Piece(root, "menuButtonCenter_outer", AddX, AddY, 173f, 67f, 9, Stage.White);
        UITexture? fill = Stage.Piece(root, "menuButtonCenter_fill", AddX, AddY, 120f, 30f, 8, new Color(0f, 0f, 0f, 0.6f));
        addFill = Stage.Piece(root, "menuButtonCenter_fill", AddX, AddY, 120f, 30f, 10, clear);
        addText = Stage.Text(root, model, "ADD", AddX, AddY, 15, UIWidget.Pivot.Center, quiet);
        said = Stage.Text(root, model, "", SideAt - SideWide / 2f + 4f, AddY, 13, UIWidget.Pivot.Left, Frost.Tint("C8C8C8", 0f));

        Stage.Piece(root, "menuButtonBack_outer", BackX, BackY, 143f, 82f, 9, Frost.Tint("FAFAFA", 0.6f));
        Stage.Piece(root, "menuButtonBack_fill", BackX, BackY, 109f, 38f, 8, new Color(0f, 0f, 0f, 0.6f));
        backFill = Stage.Piece(root, "menuButtonBack_fill", BackX, BackY, 109f, 38f, 10, clear);
        backText = Stage.Text(root, model, "BACK", BackX, BackY, 15, UIWidget.Pivot.Center, quiet);

        Keep(sideParts, smudge, sidePicture, sideName, sideText, sideNote, strip, amountName, amountText, mist, fill, addFill, addText, said);
        foreach (Stepper step in steppers)
            Keep(sideParts, step.Arrow, step.Text);
        Keep(conditionParts, conditionName, conditionText, lineBack, line);
    }

    private static void Keep(List<GameObject> list, params UIWidget?[] parts)
    {
        foreach (UIWidget? part in parts)
        {
            if (part != null)
                list.Add(part.gameObject);
        }
    }

    /// <summary>The middle of a cell.</summary>
    private static Vector2 Place(int cell) => new(GridLeft + CellWide * (cell % Columns + 0.5f), AreaTop - CellHigh * (cell / Columns + 0.5f));


    /*
    ** What it shows
    */
    private static int LastScroll => Math.Max(0, (found.Count + Columns - 1) / Columns - Lines);

    private static IReadOnlyList<Sort> SortsOf(string name)
    {
        if (!known.TryGetValue(name, out IReadOnlyList<Sort>? list))
            known[name] = list = sorts!(name) ?? Array.Empty<Sort>();
        return list;
    }

    /// <summary>
    /// Lists the stats of the group. The one you picked stays remembered: a group that doesn't have it is sorted by name,
    /// and the next one that has it uses it again.
    /// </summary>
    private static void ShowSorts()
    {
        IReadOnlyList<Sort> list = SortsOf(group);
        int now = 0;
        for (int i = 1; i < Math.Min(list.Count, SortRows); i++)
        {
            if (list[i].Name == sortName)
                now = i;
        }
        by = now > 0 ? list[now] : null;
        high = list.Count > 0 && (list[now].Name == sortName ? sortHigh : list[now].HighFirst);
        headed = group;
        Stage.Write(groupName!, group.ToUpperInvariant());

        // one line under the grid, and a second one when a group has many
        Stage.Write(sortTitle!, "SORT:");
        float x = sortTitle!.printedSize.x + SortGap, y = SortY;
        int lineFrom = 0, count = Math.Min(list.Count, sortRows.Count);
        void Settle(int until)
        {
            float from = GridAt - (x - SortGap) / 2f; // the line's middle goes under the grid's
            if (lineFrom == 0)
                Stage.Move(sortTitle!, from, y);
            for (int i = lineFrom; i < until; i++)
            {
                sortRows[i].X += from;
                sortRows[i].Y = y;
                Stage.Move(sortRows[i].Text, sortRows[i].X, y);
            }
            (lineFrom, x, y) = (until, 0f, y - SortStep);
        }
        for (int i = 0; i < sortRows.Count; i++)
        {
            SortRow row = sortRows[i];
            Sort? next = i < count ? list[i] : null;
            row.Text.gameObject.SetActive(next != null);
            if (next != null && next.Name != row.By?.Name)
                Stage.Write(row.Text, next.Name.ToUpperInvariant());
            row.By = next;
            if (next == null)
                continue;
            row.Wide = row.Text.printedSize.x + (i == now ? ArrowWide : 0f);
            if (x + row.Wide > SortWide && i > lineFrom)
                Settle(i);
            row.X = x;
            x += row.Wide + SortGap;
        }
        Settle(count);
        sortTitle.gameObject.SetActive(count > 0);
        Frost.Show(sortArrow, count > 0);
        if (sortArrow == null || count == 0)
            return;
        Frost.Move(sortArrow, sortRows[now].X + sortRows[now].Wide - 6f, sortRows[now].Y);
        Rect cell = sortArrow.uvRect;
        if (cell.height < 0f != high) // points down when the high ones come first
            sortArrow.uvRect = new Rect(cell.x, cell.y + cell.height, cell.width, -cell.height);
    }

    /// <summary>Items without a value come last in both directions; equal ones go by name.</summary>
    private static int Compare((Thing thing, float? value) a, (Thing thing, float? value) b)
    {
        int names = string.Compare(a.thing.Name, b.thing.Name, StringComparison.CurrentCultureIgnoreCase);
        if (by == null)
            return high ? -names : names;
        if (a.value == null || b.value == null)
            return a.value != null ? -1 : b.value != null ? 1 : names;
        int values = a.value.Value.CompareTo(b.value.Value);
        return values == 0 ? names : high ? -values : values;
    }

    /// <summary>Finds and sorts the items for the group and the search.</summary>
    private static void Search(bool sound)
    {
        found.Clear();
        order.Clear();
        string wanted = search.Trim();
        foreach (Thing thing in things)
        {
            if ((group == All || thing.Group == group) && (wanted.Length == 0 || thing.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)))
                order.Add((thing, by?.Value(thing) is float value && !float.IsNaN(value) ? value : null));
        }
        order.Sort(Compare);
        foreach ((Thing thing, _) in order)
            found.Add(thing);
        scroll = 0;
        if (sound)
            GameAudioManager.PlayGUIScroll();
        ShowSearch();
        Fill();
    }

    private static void ShowSearch()
    {
        Stage.Write(searchText!, focused ? search + "|" : search.Length > 0 ? search : "Type to search");
        Stage.Alpha(searchText, focused || search.Length > 0 ? 1f : 0.47f);
        clearText!.gameObject.SetActive(search.Length > 0);
    }

    /// <summary>Puts the items into the cells. A cell that shows the right one already isn't touched.</summary>
    private static void Fill()
    {
        scroll = Math.Clamp(scroll, 0, LastScroll);
        int mark = -1;
        for (int i = 0; i < cells.Count; i++)
        {
            Cell cell = cells[i];
            int at = scroll * Columns + i;
            Thing? thing = at < found.Count ? found[at] : null;
            if (thing != null && ReferenceEquals(thing, picked))
                mark = i;
            if (cell.Shown != (thing != null))
            {
                cell.Shown = thing != null;
                Frost.Show(cell.Plate, cell.Shown);
                Frost.Show(cell.Picture, cell.Shown);
                cell.Name.gameObject.SetActive(cell.Shown);
                cell.Stat.gameObject.SetActive(cell.Shown);
            }
            if (thing == null)
                continue;
            bool same = ReferenceEquals(thing, cell.Now);
            if (!same || !ReferenceEquals(by, cell.NowBy))
            {
                cell.NowBy = by;
                string stat = by != null ? by.Show(thing) ?? "" : "";
                if (stat.Length > 0 || cell.Stat.text != " ")
                    Stage.Write(cell.Stat, stat);
            }
            if (same)
                continue;
            cell.Now = thing;
            cell.Name.color = thing.Ink;
            Draw(cell.Picture, thing);
            Stage.Write(cell.Name, thing.Name);
        }
        Frost.Show(chosen, mark >= 0);
        if (mark >= 0)
            Frost.Move(chosen, Place(mark).x, Place(mark).y);
        nothing!.gameObject.SetActive(found.Count == 0);
        bool longer = LastScroll > 0;
        Frost.Show(bar, longer);
        Frost.Show(thumb, longer);
        if (longer)
        {
            thumbHigh = Math.Max(30f, GridHigh * Lines / (LastScroll + Lines));
            Frost.Size(thumb, 10f, thumbHigh);
            Frost.Move(thumb, BarAt, AreaTop - thumbHigh / 2f - (GridHigh - thumbHigh) * scroll / LastScroll);
        }
    }

    private static void Draw(UITexture? part, Thing thing)
    {
        if (part == null)
            return;
        Texture picture = thing.Picture != null ? thing.Picture : sheet!;
        if (part.mainTexture == null || part.mainTexture.Pointer != picture.Pointer)
            part.mainTexture = picture;
        float w = picture.width, h = picture.height;
        part.uvRect = thing.Picture != null ? new Rect(0f, 0f, 1f, 1f) : new Rect(thing.Cell.x / w, 1f - (thing.Cell.y + thing.Cell.height) / h, thing.Cell.width / w, thing.Cell.height / h);
    }

    private static void ShowPicked()
    {
        bool any = picked != null;
        hint!.gameObject.SetActive(!any);
        foreach ((UILabel name, UILabel value) in stats)
        {
            name.gameObject.SetActive(any);
            value.gameObject.SetActive(any);
        }
        foreach (GameObject part in sideParts)
            part.SetActive(any);
        foreach (GameObject part in conditionParts)
            part.SetActive(any && picked!.HasCondition);
        if (picked == null)
            return;
        DrawLarge(picked);
        Stage.Write(sideName!, picked.Name.ToUpperInvariant());
        sideName!.color = picked.Ink;
        Stage.Fit(sideName, SideWide);
        Stage.Write(sideNote!, picked.Note);
        FitText(picked.Text, TextHigh - (string.IsNullOrWhiteSpace(picked.Note) ? 0f : sideNote!.printedSize.y + 5f));
        float under = HeadY - 20f - (string.IsNullOrWhiteSpace(picked.Text) ? 0f : sideText!.printedSize.y + 5f);
        sideNote!.transform.localPosition = new Vector3(SideAt, under, 0f);
        ShowStats();
        Stage.Write(said!, "");
        saidAge = SaidFor;
        amountAt = SideAt - (picked.HasCondition ? ControlAside : 0f);
        Stage.Move(amountName!, amountAt, LabelY);
        Stage.Move(amountText!, amountAt, PickY);
        foreach (Stepper step in steppers)
        {
            Frost.Move(step.Arrow, amountAt + step.X, PickY);
            if (step.Text != null)
                Stage.Move(step.Text, amountAt + step.X, PickY);
            bool useful = picked.Max > picked.Step * (Math.Abs(step.Steps) > 1f ? 10f : 1f);
            Frost.Show(step.Arrow, useful);
            if (step.Text == null)
                continue;
            step.Text.gameObject.SetActive(useful);
            Stage.Write(step.Text, (step.Steps > 0f ? "+" : "-") + Number(Math.Abs(step.Steps) * picked.Step));
        }
        ShowAmount();
        ShowCondition();
    }

    /// <summary>Writes the description in the room above the picture: four lines, and smaller when it's longer than that.</summary>
    private static void FitText(string text, float room)
    {
        sideText!.maxLineCount = 0;
        for (int size = 14; ; size--)
        {
            sideText.fontSize = size;
            Stage.Write(sideText, text);
            if (sideText.printedSize.y <= room)
                return;
            if (size > 11)
                continue;
            sideText.maxLineCount = Math.Max(1, (int)(room / (size + sideText.spacingY))); // any smaller can't be read
            Stage.Write(sideText, text);
            return;
        }
    }

    /// <summary>The game's own large picture of an item, or the small one when it has none.</summary>
    private static void DrawLarge(Thing thing)
    {
        Texture? large = string.IsNullOrEmpty(thing.Gear) ? null : Utils.GetInventoryIconTextureFromPrefabName(thing.Gear);
        bool own = large != null && sidePicture != null;
        Frost.Size(sidePicture, own ? PictureWide : 100f, own ? PictureWide : 100f); // the small ones get blurry any larger
        if (!own)
        {
            Draw(sidePicture, thing);
            return;
        }
        sidePicture!.mainTexture = large;
        sidePicture.uvRect = new Rect(0f, 0f, 1f, 1f);
    }

    /// <summary>What there is to know about the picked item, its weight first.</summary>
    private static void ShowStats()
    {
        IReadOnlyList<Sort> list = SortsOf(picked!.Group);
        Stage.Write(stats[0].name, "Weight"); // counts the amount, so it's written with that
        int used = 1;
        for (int i = 1; i < list.Count && used < stats.Count; i++)
        {
            if (list[i].Name == "Weight" || list[i].Value(picked) == null)
                continue;
            Stage.Write(stats[used].name, list[i].Name);
            Stage.Write(stats[used].value, list[i].Show(picked) ?? "");
            used++;
        }
        for (int i = 0; i < stats.Count; i++)
        {
            stats[i].name.gameObject.SetActive(i < used);
            stats[i].value.gameObject.SetActive(i < used);
        }
    }

    private static void ShowAmount()
    {
        Stage.Write(amountText!, picked!.Unit.Length > 0 ? Number(amount) + " " + picked.Unit : Number(amount));
        Stage.Write(stats[0].value, Number(amount * picked.Kg) + " kg");
    }

    private static void ShowCondition()
    {
        Stage.Write(conditionText!, condition + "%");
        if (line == null)
            return;
        float full = LineWide / (LineUntil - LineFrom), shown = LineFrom + (LineUntil - LineFrom) * condition / 100f;
        line.uvRect = new Rect(lineCell.x, lineCell.y, lineCell.width * shown, lineCell.height);
        Frost.Size(line, full * shown, LineHigh);
        Frost.Move(line, SideAt + ControlAside - full * (1f - shown) / 2f, PickY);
    }

    private static string Number(float value) => value.ToString(value < 0.1f ? "0.###" : "0.##", CultureInfo.InvariantCulture);


    /*
    ** What you do with it
    */

    /// <summary>One frame while the window is open.</summary>
    public static void Work()
    {
        if (panel == null)
            return;
        float dt = Time.unscaledDeltaTime, step = dt / FadeTime;
        if (panel.alpha < 1f)
            panel.alpha = Mathf.MoveTowards(panel.alpha, 1f, step);
        bool known = Stage.Find(panel, Input.mousePosition, out Vector2 mouse);
        bool fresh = Time.frameCount != openedAt; // the click or key that opened the window isn't meant for it
        bool click = known && fresh && Input.GetMouseButtonDown(0);

        if (fresh)
            Type();
        if (click)
            WorkSearchBox(mouse);
        WorkGroups(mouse, click, step);
        WorkSorts(mouse, click, step);
        WorkGrid(mouse, click, step);
        bool back = known && Near(mouse, BackX, BackY, 96f, 36f);
        backLit = Mathf.MoveTowards(backLit, back ? 1f : 0f, step);
        Frost.Alpha(backFill, 0.16f * backLit);
        Stage.Alpha(backText, Mathf.Lerp(Rest, 1f, backLit));
        if (back && click)
        {
            GameAudioManager.PlayGUIButtonBack();
            Close();
            return;
        }
        if (picked != null)
            WorkSide(mouse, click, dt);
        if (!Input.GetMouseButton(0))
        {
            drag = Drag.None;
            pressed = null;
        }
    }

    private static bool Near(Vector2 mouse, float x, float y, float width, float height) => Math.Abs(mouse.x - x) <= width / 2f && Math.Abs(mouse.y - y) <= height / 2f;

    private static void WorkSearchBox(Vector2 mouse)
    {
        bool on = Near(mouse, SearchAt, SearchY, SearchWide, 30f);
        bool clear = on && search.Length > 0 && mouse.x > SearchAt + SearchWide / 2f - 54f;
        if (clear)
            search = "";
        if (on != focused)
            focused = on;
        else if (!clear)
            return;
        if (clear)
            Search(true);
        else
            ShowSearch();
    }

    /// <summary>
    /// What the keyboard wrote. A letter or digit starts a search by itself, so the box needs no click first. Enter in the
    /// box leaves it and picks the first item found, unless the picked one is among them; Enter outside it adds.
    /// </summary>
    private static void Type()
    {
        string typed = Input.inputString ?? "";
        if (!focused)
        {
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (picked != null)
                    Add(picked);
                return;
            }
            bool starts = false;
            foreach (char c in typed)
                starts |= char.IsLetterOrDigit(c);
            if (!starts)
                return;
            focused = true;
            typed = typed.TrimStart();
        }
        typedAt = Time.frameCount;
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            focused = false;
            ShowSearch();
            return;
        }
        if (typed.Length == 0)
            return;
        bool entered = false;
        string next = search;
        foreach (char c in typed)
        {
            if (c == '\b')
                next = next.Length > 0 ? next[..^1] : next;
            else if (c is '\n' or '\r')
                entered = true;
            else if (!char.IsControl(c) && next.Length < SearchMost)
                next += c;
        }
        if (entered)
            focused = false;
        if (next != search)
        {
            search = next;
            Search(false);
        }
        else
            ShowSearch();
        if (entered && found.Count > 0 && (picked == null || !found.Contains(picked)))
            Pick(found[0], false);
    }

    private static void WorkGroups(Vector2 mouse, bool click, float step)
    {
        string named = group;
        foreach (Group row in groupRows)
        {
            bool over = Near(mouse, GroupAt, row.Y, GroupWide + 8f, GroupHigh - 0.5f);
            if (over && click && row.Name != group)
            {
                group = row.Name;
                ShowSorts();
                Search(true);
            }
            if (over)
                named = row.Name;
            bool now = row.Name == group;
            row.Lit = Mathf.MoveTowards(row.Lit, now ? 1f : over ? 0.6f : 0f, step);
            Frost.Alpha(row.Tab, Mathf.Lerp(TabRest, 1f, row.Lit));
            Frost.Alpha(row.Icon, Mathf.Lerp(IconRest, 1f, row.Lit));
        }
        // the heading names the group you point at, since the icons have no words
        if (named != headed)
        {
            headed = named;
            Stage.Write(groupName!, named.ToUpperInvariant());
        }
        Stage.Alpha(groupName, named == group ? 1f : Rest);
    }

    /// <summary>A click picks a stat; another one on the same stat turns the order around.</summary>
    private static void WorkSorts(Vector2 mouse, bool click, float step)
    {
        Sort? taken = null;
        IReadOnlyList<Sort> list = SortsOf(group);
        Sort? current = by ?? (list.Count > 0 ? list[0] : null);
        foreach (SortRow row in sortRows)
        {
            if (row.By == null)
                continue;
            bool over = Near(mouse, row.X + row.Wide / 2f, row.Y, row.Wide + SortGap - 2f, SortStep - 0.5f), now = ReferenceEquals(row.By, current);
            if (over && click)
                taken = row.By;
            row.Lit = Mathf.MoveTowards(row.Lit, now ? 1f : over ? 0.6f : 0f, step);
            Stage.Alpha(row.Text, Mathf.Lerp(Rest, 1f, row.Lit));
        }
        if (taken == null)
            return;
        (sortHigh, sortName) = (ReferenceEquals(taken, current) ? !high : taken.HighFirst, taken.Name);
        ShowSorts();
        Search(true);
    }

    private static void WorkGrid(Vector2 mouse, bool click, float step)
    {
        float right = GridLeft + Columns * CellWide, bottom = AreaTop - GridHigh;
        int over = -1;
        if (drag == Drag.None && mouse.x >= GridLeft && mouse.x < right && mouse.y <= AreaTop && mouse.y > bottom)
        {
            int cell = Math.Min(Lines - 1, (int)((AreaTop - mouse.y) / CellHigh)) * Columns + Math.Min(Columns - 1, (int)((mouse.x - GridLeft) / CellWide));
            if (scroll * Columns + cell < found.Count)
                over = cell;
        }

        int next = scroll;
        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0f && mouse.x >= GridLeft && mouse.x <= BarAt + 12f && mouse.y <= AreaTop && mouse.y > bottom)
            next -= Math.Sign(wheel);
        if (click && LastScroll > 0 && Near(mouse, BarAt, 0f, 20f, GridHigh))
            drag = Drag.Scroll;
        if (drag == Drag.Scroll)
            next = Mathf.RoundToInt((AreaTop - thumbHigh / 2f - mouse.y) / (GridHigh - thumbHigh) * LastScroll);
        next = Math.Clamp(next, 0, LastScroll);
        if (next != scroll)
        {
            scroll = next;
            Fill();
        }

        if (over >= 0 && over != hoverCell)
        {
            hoverCell = over;
            hoverLit = 0f;
            Frost.Move(hover, Place(over).x, Place(over).y);
        }
        else if (over < 0 && hoverLit <= 0f)
            hoverCell = -1;
        hoverLit = Mathf.MoveTowards(hoverLit, over >= 0 ? 0.5f : 0f, step * 0.5f);
        Frost.Alpha(hover, hoverLit);

        if (!click || over < 0)
            return;
        int at = scroll * Columns + over;
        if (at >= found.Count)
            return;
        if (!ReferenceEquals(found[at], picked))
            Pick(found[at], true);
        else if (Time.unscaledTime - pickedAt <= TwiceWithin) // the second click of two adds it, as a double click uses a thing in the backpack
        {
            pickedAt = 0f;
            Add(picked!);
        }
        else
            pickedAt = Time.unscaledTime;
    }

    private static void Pick(Thing thing, bool sound)
    {
        picked = thing;
        pickedAt = Time.unscaledTime;
        amount = Mathf.Clamp(thing.Start, 0f, thing.Max);
        if (sound)
            GameAudioManager.PlayGUIScroll();
        ShowPicked();
        Fill();
    }

    private static void WorkSide(Vector2 mouse, bool click, float dt)
    {
        Thing thing = picked!;
        float step = dt / FadeTime;
        foreach (Stepper one in steppers)
        {
            bool useful = thing.Max > thing.Step * (Math.Abs(one.Steps) > 1f ? 10f : 1f);
            bool over = useful && Near(mouse, amountAt + one.X, PickY, 32f, 28f);
            one.Lit = Mathf.MoveTowards(one.Lit, over ? 1f : 0f, step);
            Frost.Alpha(one.Arrow, Mathf.Lerp(Rest, 1f, one.Lit));
            Stage.Alpha(one.Text, Mathf.Lerp(Rest, 1f, one.Lit));
            if (over && click)
            {
                drag = Drag.Amount;
                pressed = one;
                nextStep = Time.unscaledTime + 0.4f;
                Change(thing, one.Steps, true);
            }
            else if (over && pressed == one && Time.unscaledTime >= nextStep) // held down
            {
                nextStep = Time.unscaledTime + 0.08f;
                Change(thing, one.Steps, false);
            }
        }

        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0f && drag == Drag.None && Near(mouse, amountAt, StripY, 190f, StripHigh))
            Change(thing, Math.Sign(wheel), true);

        if (thing.HasCondition)
        {
            bool over = Near(mouse, SideAt + ControlAside, PickY, LineWide + 16f, 26f);
            int next = condition;
            if (over && click)
                drag = Drag.Condition;
            if (drag == Drag.Condition)
                next = Mathf.RoundToInt((mouse.x - SideAt - ControlAside + LineWide / 2f) / LineWide * 100f);
            else if (over && wheel != 0f)
                next += Math.Sign(wheel) * (condition % 5 == 0 ? 5 : wheel > 0f ? 5 - condition % 5 : condition % 5); // in steps of five
            next = Math.Clamp(next, 1, 100);
            if (next != condition)
            {
                condition = next;
                ShowCondition();
            }
        }

        bool add = Near(mouse, AddX, AddY, 130f, 36f);
        addLit = Mathf.MoveTowards(addLit, add ? 1f : 0f, step);
        Frost.Alpha(addFill, 0.16f * addLit);
        Stage.Alpha(addText, Mathf.Lerp(Rest, 1f, addLit));
        if (saidAge < SaidFor)
        {
            saidAge += dt;
            Stage.Alpha(said, Mathf.Clamp01((SaidFor - saidAge) / 0.4f));
        }
        if (add && click)
            Add(thing);
    }

    /// <summary>Hands the picked item over, and says under it what came of that.</summary>
    private static void Add(Thing thing)
    {
        if (give == null)
            return;
        GameAudioManager.PlayGUIButtonClick();
        string answer = give(thing, amount, thing.HasCondition ? condition : 100);
        if (panel == null || said == null) // the caller closed the window
            return;
        Stage.Write(said, answer ?? "");
        Stage.Fit(said, SideWide - 150f);
        saidAge = 0f;
        Stage.Alpha(said, 1f);
        addLit = 1f; // the button answers a key or a double click as well
    }

    private static void Change(Thing thing, float steps, bool sound)
    {
        float least = Math.Min(thing.Step, thing.Max);
        float next = amount + steps * thing.Step;
        if (steps > 1f && amount <= least)
            next = steps * thing.Step; // from 1 to 10 and not to 11
        next = (float)Math.Round(Mathf.Clamp(next, least, thing.Max), 3);
        if (next == amount)
            return;
        amount = next;
        if (sound)
            GameAudioManager.PlayGUIScroll();
        ShowAmount();
    }
}
