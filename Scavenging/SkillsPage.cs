using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace ItemOutlines;

/// <summary>
/// A page on the status screen with every skill: level, what it gives you now and what the next level adds. Story mode
/// has the same skills as Survival but no page for them. Scavenging is shown with them, and it is the only one that
/// grows with what you do: in Story the game leaves its own skills alone until the story raises them.
/// The page only reads the skills, it never changes them.
/// </summary>
internal static class SkillsPage
{
    // in the menu's own units, 720 high, from the middle of the screen
    private const float Width = 1120f, Height = 572f;
    private const float ListAt = -345f, ListWidth = 400f, ListTop = 208f, RowStep = 45f, RowHeight = 40f, ListGap = 14f;
    private const float DetailAt = 213f, DetailWidth = 600f, DetailTop = 250f;
    private const float ButtonX = 329f, ButtonY = -316f, ButtonHalfWidth = 64f, ButtonHalfHeight = 21f;
    private const float FadeTime = 0.25f;
    // the font draws its letters this much of their size too high; measured on a screenshot at the sizes 14, 16 and 22
    private const float TextDrop = 0.11f;

    private static readonly Color White = Frost.Tint("FAFAFA"), Grey = Frost.Tint("C8C8C8"), Faint = Frost.Tint("FAFAFA", 0.47f);
    private const string Strip = "9CB0AE", Badge = "4A4F51";

    /// <summary>One skill as the page shows it.</summary>
    private sealed class Entry
    {
        public string Name = "", Icon = "", LevelName = "", About = "", Perks = "", NextName = "", NextPerks = "", Progress = "", Note = "";
        public int Level;
        public float Share = -1f; // how much of the way to the next level is done, or less than 0 without a bar
    }

    private sealed class Row
    {
        public Entry Entry = null!;
        public float Y;
        public UITexture? Back;
        public UILabel? Name;
        public float Shown = -1f;
    }

    private static MelonLogger.Instance log = null!;
    private static bool stopped;
    private static Panel_FirstAid? owner;
    private static GameObject? buttonRoot, page, detail;
    private static UITexture? buttonFill;
    private static UILabel? buttonText;
    private static UIPanel? pagePanel;
    private static Shader? shader;
    private static readonly List<Row> rows = new();
    private static int chosen;
    private static bool open;

    /// <summary>The setting. Off takes the button away and closes the page.</summary>
    public static bool On = true;
    private static readonly string[] Behind = { "StatusBars", "ConditionBar", "FAK_Container", "Status" }; // what the page takes the place of
    private static readonly List<GameObject> hidden = new();
    private static int lastFrame = -10, closedFrame = -10;

    public static void Init(HarmonyLib.Harmony harmony, MelonLogger.Instance to)
    {
        log = to;
        try
        {
            harmony.Patch(AccessTools.Method(typeof(Panel_FirstAid), nameof(Panel_FirstAid.Update)), prefix: new HarmonyMethod(AccessTools.Method(typeof(SkillsPage), nameof(BeforeUpdate))));
            harmony.Patch(AccessTools.Method(typeof(Panel_FirstAid), nameof(Panel_FirstAid.OnBack)), prefix: new HarmonyMethod(AccessTools.Method(typeof(SkillsPage), nameof(BeforeBack))));
        }
        catch (Exception ex)
        {
            stopped = true;
            log.Error($"No skills page: {ex}");
        }
    }

    /// <summary>Every frame while the status screen is open. While the page is open the screen behind it waits.</summary>
    private static bool BeforeUpdate(Panel_FirstAid __instance)
    {
        if (stopped)
            return true;
        try
        {
            if (Time.frameCount > lastFrame + 1)
                Close(false); // the status screen was closed in between
            lastFrame = Time.frameCount;
            if (!__instance.IsEnabled())
                return true;
            if (InterfaceManager.ShouldImmediatelyExitOverlay())
            {
                Close(false);
                return true;
            }
            if (!On)
            {
                if (open)
                    Close(false);
                if (buttonRoot != null && buttonRoot.activeSelf)
                    buttonRoot.SetActive(false);
                return true;
            }
            if (owner == null || owner.Pointer != __instance.Pointer || buttonRoot == null)
                AddButton(__instance);
            if (!buttonRoot!.activeSelf)
                buttonRoot.SetActive(true);
            Follow(__instance);
            return !open && Time.frameCount > closedFrame + 1; // the key that closed the page must not close the status screen too
        }
        catch (Exception ex)
        {
            Stop(ex);
            return true;
        }
    }

    /// <summary>
    /// Call every frame. When the status screen was closed with the page still open, puts everything back right away,
    /// so that the screen is whole again before it is opened the next time.
    /// </summary>
    public static void Watch()
    {
        if (stopped || !open || Time.frameCount <= lastFrame + 1)
            return;
        try
        {
            Close(false);
        }
        catch (Exception ex)
        {
            Stop(ex);
        }
    }

    /// <summary>The status screen's own bars, body and texts would show through the ice and stick out at the sides.</summary>
    private static void HideBehind(Panel_FirstAid panel)
    {
        ShowBehind();
        Transform top = panel.transform;
        for (int i = 0; i < top.childCount; i++)
        {
            GameObject part = top.GetChild(i).gameObject;
            if (!part.activeSelf || Array.IndexOf(Behind, part.name) < 0)
                continue;
            hidden.Add(part);
            part.SetActive(false);
        }
    }

    private static void ShowBehind()
    {
        foreach (GameObject part in hidden)
        {
            if (part != null)
                part.SetActive(true);
        }
        hidden.Clear();
    }

    /// <summary>The status screen's Back button closes the page first.</summary>
    private static bool BeforeBack()
    {
        if (stopped || !open)
            return true;
        Close(true);
        return false;
    }

    private static void Stop(Exception ex)
    {
        stopped = true;
        open = false;
        log.Error($"The skills page is off until the next launch after an unexpected problem: {ex}");
        try
        {
            ShowBehind();
            RemovePage();
            if (buttonRoot != null)
                UnityEngine.Object.Destroy(buttonRoot);
        }
        catch (Exception cleanupError)
        {
            log.Error($"Couldn't clean up: {cleanupError.Message}");
        }
    }

    private static void Follow(Panel_FirstAid panel)
    {
        Camera? eye = NGUITools.FindCameraForLayer(panel.gameObject.layer);
        if (eye == null)
            return;
        Vector3 at = panel.transform.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition));
        bool click = Input.GetMouseButtonDown(0);

        bool overButton = Math.Abs(at.x - ButtonX) <= ButtonHalfWidth && Math.Abs(at.y - ButtonY) <= ButtonHalfHeight;
        float step = Time.unscaledDeltaTime / 0.2f;
        if (buttonText != null)
            buttonText.color = new Color(White.r, White.g, White.b, Mathf.MoveTowards(buttonText.color.a, overButton || open ? 1f : 0.47f, step));
        Frost.Alpha(buttonFill, Mathf.MoveTowards(buttonFill != null ? buttonFill.color.a : 0f, overButton ? 0.16f : 0f, step));

        if (!open)
        {
            if (click && overButton)
            {
                GameAudioManager.PlayGUIButtonClick();
                Open(panel);
            }
            return;
        }

        if (pagePanel != null && pagePanel.alpha < 1f)
            pagePanel.alpha = Mathf.MoveTowards(pagePanel.alpha, 1f, Time.unscaledDeltaTime / FadeTime);
        if ((click && overButton) || Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
        {
            Close(true);
            return;
        }

        int over = rows.FindIndex(r => Math.Abs(at.x - ListAt) <= ListWidth / 2f && Math.Abs(at.y - r.Y) <= RowStep / 2f);
        int next = click && over >= 0 ? over : chosen;
        if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S))
            next = Math.Min(rows.Count - 1, chosen + 1);
        if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W))
            next = Math.Max(0, chosen - 1);
        if (next != chosen)
        {
            GameAudioManager.PlayGUIScroll();
            chosen = next;
            ShowDetail(panel);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            Row row = rows[i];
            float want = i == chosen ? 0.25f : i == over ? 0.12f : 0f;
            row.Shown = row.Shown < 0f ? want : Mathf.MoveTowards(row.Shown, want, step * 0.2f);
            Frost.Alpha(row.Back, row.Shown);
            if (row.Name != null) // only what you look at is bright, as on the game's own screens
            {
                float clear = Mathf.Lerp(0.55f, 1f, row.Shown / 0.25f);
                if (Mathf.Abs(row.Name.color.a - clear) > 0.002f)
                    row.Name.color = new Color(White.r, White.g, White.b, clear);
            }
        }
    }

    private static void Open(Panel_FirstAid panel)
    {
        RemovePage();
        chosen = 0;
        Build(panel);
        HideBehind(panel);
        open = true;
    }

    private static void Close(bool byHand)
    {
        if (!open)
            return;
        open = false;
        ShowBehind();
        RemovePage();
        if (!byHand)
            return;
        closedFrame = Time.frameCount;
        GameAudioManager.PlayGUIButtonBack();
    }

    private static void RemovePage()
    {
        rows.Clear();
        if (page != null)
            UnityEngine.Object.Destroy(page);
        page = detail = null;
        pagePanel = null;
    }


    /*
    ** What it says
    */
    private static List<Entry> Collect()
    {
        SkillsManager? skills = GameManager.GetSkillsManager();
        List<Entry> found = new();
        if (Scavenging.On || skills == null || skills.GetNumSkills() == 0) // never an empty page
            found.Add(Describe(skills));
        int count = skills != null ? skills.GetNumSkills() : 0;
        for (int i = 0; i < count; i++)
        {
            Skill? skill = skills!.GetSkillFromIndex(i);
            if (skill != null)
                found.Add(Describe(skills, skill));
        }
        return found;
    }

    private static Entry Describe(SkillsManager skills, Skill skill)
    {
        int tier = Math.Max(0, skill.GetCurrentTierNumber());
        int last = (skill.m_TierPoints?.Length ?? 1) - 1;
        Entry entry = new()
        {
            Name = Clean(skill.m_DisplayName), Icon = skill.m_SkillIcon ?? "", Level = tier + 1, LevelName = Clean(skills.GetTierName(tier)),
            About = Clean(skill.GetTierDescription(tier)), Perks = Clean(skill.GetTierBenefits(tier)), Note = "Only the story raises this skill",
        };
        if (tier < last)
        {
            entry.NextName = Clean(skills.GetTierName(tier + 1));
            entry.NextPerks = Clean(skill.GetTierBenefits(tier + 1));
        }
        return entry;
    }

    private static Entry Describe(SkillsManager? skills)
    {
        float items = Scavenging.Looted;
        Scavenging.Level level = Scavenging.GetLevel(items);
        Scavenging.Level? next = Scavenging.GetNext(level);
        int left = next != null ? next.Items - (int)items : 0; // the bar starts at this level, so its text says what is left and not the total
        string NameOf(Scavenging.Level l) => skills != null && Clean(skills.GetTierName(l.Number - 1)) is { Length: > 0 } name ? name : l.Name;

        List<string> perks = new() { $"You notice items up to {Scavenging.GetRange(items):0.0} m away" };
        perks.AddRange(Scavenging.Levels.Where(l => l.Number > 1 && l.Number <= level.Number).Select(l => l.Perk.TrimEnd('.')));
        Entry entry = new()
        {
            Name = "Scavenging", Icon = "ico_Radial_pack", Level = level.Number, LevelName = NameOf(level),
            About = "You spot things that others walk past. The more you find, the further you notice.",
            Perks = string.Join("\n", perks), Note = "Every item you loot counts",
            Progress = next == null ? $"{(int)items} items" : left == 1 ? "1 item to the next level" : $"{left} items to the next level",
        };
        if (next != null)
        {
            entry.Share = Mathf.Clamp01((items - level.Items) / (next.Items - level.Items));
            entry.NextName = NameOf(next);
            entry.NextPerks = next.Perk.TrimEnd('.');
        }
        return entry;
    }

    private static string Clean(string? text) => (text ?? "").Replace("\r", "").Replace("\\n", "\n").Trim();


    /*
    ** How it looks
    */
    private static UITexture Make(GameObject parent, string name, Texture picture, Rect cell, float width, float height, int at, Color color) =>
        Ui.Texture(shader!, parent, name, picture, cell, width, height, at, color);

    private static UITexture? Piece(GameObject parent, string sprite, float x, float y, float width, float height, int depth, Color color, int edge = 0)
    {
        UITexture? part = Frost.Piece(parent, Make, sprite, depth, color, edge, edge);
        Frost.Size(part, width, height);
        Frost.Move(part, x, y);
        return part;
    }

    private static UILabel Text(GameObject parent, UILabel model, string text, float x, float y, int size, UIWidget.Pivot pivot, Color color, int width = 0)
    {
        UILabel label = Ui.Label(parent, model, 20, size, pivot, color, width);
        label.text = text.Length > 0 ? text : " ";
        label.transform.localPosition = new Vector3(x, y - (pivot == UIWidget.Pivot.Top ? 0f : size * TextDrop), 0f);
        return label;
    }

    private static void AddButton(Panel_FirstAid panel)
    {
        Close(false);
        if (buttonRoot != null)
            UnityEngine.Object.Destroy(buttonRoot);
        shader = Shader.Find("Unlit/Transparent Colored");
        if (shader == null)
            throw new InvalidOperationException("The menu's shader wasn't found.");
        Frost.Load(log);

        owner = panel;
        buttonRoot = NGUITools.AddChild(panel.gameObject);
        buttonRoot.name = "ScavengingSkillsButton";
        buttonRoot.SetActive(false); // finish it first: a half-made part stops the game from drawing the whole menu
        buttonRoot.transform.localPosition = new Vector3(ButtonX, ButtonY, 0f);
        Piece(buttonRoot, "menuButtonCenter_outer", 0f, 0f, 205f, 94f, 12, White);
        Piece(buttonRoot, "menuButtonCenter_fill", 0f, 0f, 164f, 42f, 11, new Color(0f, 0f, 0f, 0.4f));
        buttonFill = Piece(buttonRoot, "menuButtonCenter_fill", 0f, 0f, 164f, 42f, 13, new Color(White.r, White.g, White.b, 0f));
        buttonText = Text(buttonRoot, Model(panel), "SKILLS", 0f, 0f, 16, UIWidget.Pivot.Center, new Color(White.r, White.g, White.b, 0.47f));
        buttonRoot.SetActive(true);
        Ui.Finish(buttonText);
    }

    private static UILabel Model(Panel_FirstAid panel) => panel.m_LabelAfflictionDescription;

    private static void Build(Panel_FirstAid panel)
    {
        Frost.Load(log);
        int above = 0, order = 0;
        foreach (UIPanel other in panel.GetComponentsInChildren<UIPanel>(true))
        {
            above = Math.Max(above, other.depth);
            order = Math.Max(order, other.sortingOrder);
        }

        page = NGUITools.AddChild(panel.gameObject);
        page.name = "ScavengingSkillsPage";
        page.SetActive(false);
        pagePanel = page.AddComponent<UIPanel>();
        pagePanel.depth = above + 1; // above everything on the status screen, some of which has a layer of its own
        pagePanel.sortingOrder = order;
        pagePanel.alpha = 0f;

        Frost.Pane pane = new(page, Make, 1);
        pane.Resize(Width, Height);
        // nothing behind the page may be clicked through it
        BoxCollider wall = pane.Base.gameObject.AddComponent<BoxCollider>();
        wall.isTrigger = true;
        wall.size = new Vector3(Width, Height, 1f);

        UILabel model = Model(panel);
        List<UILabel> texts = new() { Text(page, model, "SKILLS", ListAt - ListWidth / 2f + 4f, 254f, 22, UIWidget.Pivot.Left, White) };
        Piece(page, "linebreak_description", ListAt, 236f, ListWidth, 8f, 8, Frost.Tint("DEE0E1", 0.22f));

        List<Entry> entries = Collect();
        float step = Math.Min(RowStep, (ListTop + Height / 2f - 30f) / Math.Max(1, entries.Count));
        for (int i = 0; i < entries.Count; i++)
        {
            Entry entry = entries[i];
            float y = ListTop - i * step - (i > 0 ? ListGap : 0f);
            Row row = new() { Entry = entry, Y = y, Back = Piece(page, "TLDHOME_MenuHighlight", ListAt, y, ListWidth, Math.Min(RowHeight, step - 4f), 7, new Color(White.r, White.g, White.b, 0f)) };
            rows.Add(row);
            Piece(page, entry.Icon, ListAt - 175f, y, 54f, 54f, 9, Frost.Tint("E6E8E9", 0.75f));
            Piece(page, "ico_skills", ListAt + 172f, y, 66f, 66f, 9, Frost.Tint(Badge));
            row.Name = Text(page, model, entry.Name, ListAt - 146f, y, 16, UIWidget.Pivot.Left, White);
            texts.Add(row.Name);
            texts.Add(Text(page, model, entry.LevelName, ListAt + 148f, y, 13, UIWidget.Pivot.Right, Faint));
            texts.Add(Text(page, model, entry.Level.ToString(), ListAt + 172f, y, 20, UIWidget.Pivot.Center, White));
        }
        page.SetActive(true);
        foreach (UILabel label in texts)
            label.ProcessText();
        ShowDetail(panel);
        log.Msg($"Skills page: {string.Join(", ", entries.Select(e => $"{e.Name} {e.Level}"))}.");
    }

    /// <summary>The right side, for the chosen skill. Each part goes under the one before it.</summary>
    private static void ShowDetail(Panel_FirstAid panel)
    {
        if (page == null || chosen < 0 || chosen >= rows.Count)
            return;
        if (detail != null)
        {
            detail.SetActive(false);
            UnityEngine.Object.Destroy(detail);
        }
        Entry entry = rows[chosen].Entry;
        UILabel model = Model(panel);
        detail = NGUITools.AddChild(page);
        detail.name = "Detail";
        detail.transform.localPosition = new Vector3(DetailAt, 0f, 0f);
        GameObject on = detail;

        UILabel Put(string text, float y, int size, UIWidget.Pivot pivot, Color color, int width = 0)
        {
            UILabel label = Text(on, model, text, 0f, y, size, pivot, color, width);
            label.ProcessText();
            return label;
        }

        Put(entry.Name, DetailTop, 24, UIWidget.Pivot.Center, White);
        Piece(on, "ico_skills", 0f, DetailTop - 58f, 132f, 132f, 8, Frost.Tint(Badge));
        Put(entry.Level.ToString(), DetailTop - 58f, 36, UIWidget.Pivot.Center, White);
        Put(entry.LevelName, DetailTop - 107f, 16, UIWidget.Pivot.Center, White);

        float y = DetailTop - 128f;
        if (entry.About.Length > 0)
            y -= Put(entry.About, y, 14, UIWidget.Pivot.Top, Grey, (int)DetailWidth - 60).printedSize.y + 14f;

        if (entry.Progress.Length > 0)
        {
            if (entry.Share >= 0f)
            {
                Bar(on, y - 6f, entry.Share);
                y -= 20f;
            }
            y -= Put(entry.Progress, y, 13, UIWidget.Pivot.Top, Grey, (int)DetailWidth).printedSize.y + 14f;
        }

        if (entry.Perks.Length > 0)
            y = Block(on, Put, y, "Now", entry.Perks, White, 0.13f);
        if (entry.NextPerks.Length > 0)
            y = Block(on, Put, y, "Next level: " + entry.NextName, entry.NextPerks, Faint, 0.06f);
        if (entry.Note.Length > 0)
            Put(entry.Note, y - 10f, 12, UIWidget.Pivot.Center, Faint);
    }

    private static float Block(GameObject parent, Func<string, float, int, UIWidget.Pivot, Color, int, UILabel> put, float y, string title, string lines, Color color, float strength)
    {
        y -= put(title, y, 13, UIWidget.Pivot.Top, Faint, (int)DetailWidth).printedSize.y + 5f;
        float height = put(lines, y - 10f, 15, UIWidget.Pivot.Top, color, (int)DetailWidth - 40).printedSize.y + 16f;
        Piece(parent, "inv_statBack", 0f, y - height / 2f, DetailWidth, height, 7, Frost.Tint(Strip, strength), 20);
        return y - height - 12f;
    }

    /// <summary>The game's worn progress bar. Its line covers the pictures from 43 to 240 of 280 dots.</summary>
    private static void Bar(GameObject parent, float y, float share)
    {
        const float Long = 520f, High = 85f, From = 43f / 280f, Until = 240f / 280f;
        Piece(parent, "progressbar_horizontal2", 0f, y, Long, High, 8, Frost.Tint("8A9296", 0.45f));
        UITexture? fill = Piece(parent, "progressbar_horizontal1", 0f, y, Long, High, 9, White);
        if (fill == null)
            return;
        float shown = From + (Until - From) * Mathf.Clamp01(share);
        Rect cell = fill.uvRect;
        fill.uvRect = new Rect(cell.x, cell.y, cell.width * shown, cell.height);
        Frost.Size(fill, Long * shown, High);
        Frost.Move(fill, -Long * (1f - shown) / 2f, y);
    }
}
