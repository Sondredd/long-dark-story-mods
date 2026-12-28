using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace MapMarkers;

/// <summary>A place that a note or a quest step talks about.</summary>
internal sealed record Spot(string Region, float X, float Z);

/// <summary>What to point out on the map: the places in one region, and the words they come from.</summary>
internal sealed record Goal(string Region, List<Spot> Spots, string Title);

/// <summary>
/// Makes notes and quest steps in the journal lead to the map. Those that talk about a place get a small mark; a click
/// on the text opens the map there.
/// </summary>
internal sealed class Journal
{
    private const float Still = 6f; // a press that moves further is a drag

    private sealed class Link
    {
        public UILabel Label = null!;
        public List<Spot> Spots = null!;
        public string Title = "";
        public UITexture? Mark;
    }

    private readonly Dictionary<string, List<Spot>> spots = new(); // "note GEAR_...", "step ...", "quest ..."
    private readonly Atlas atlas;
    private readonly MelonLogger.Instance log;
    private readonly List<Link> links = new();
    private string shown = "";
    private float nextLook, sorryUntil;
    private Vector3 pressed;
    private Link? pressedOn;
    private GameObject? tip;
    private UILabel? tipText;
    private Frost.Pane? tipBack;

    public Goal? Goal; // waiting for the map to open

    public Journal(Atlas atlas, string table, MelonLogger.Instance log)
    {
        this.atlas = atlas;
        this.log = log;
        foreach (string[] p in AtlasRules.Rows(table, 5))
        {
            string key = p[0] + " " + p[1];
            if (!spots.TryGetValue(key, out List<Spot>? list))
                spots[key] = list = new List<Spot>();
            list.Add(new Spot(p[2], AtlasRules.Number(p[3]), AtlasRules.Number(p[4])));
        }
    }

    public int Count => spots.Count;

    /// <summary>Called every frame while you're in the game.</summary>
    public void Tick(Panel_Map map)
    {
        Panel_MissionsStory? quests = InterfaceManager.TryGetPanel(out Panel_MissionsStory q) && q != null && q.IsEnabled() ? q : null;
        Panel_Log? notes = quests == null && InterfaceManager.TryGetPanel(out Panel_Log n) && n != null && n.IsEnabled() ? n : null;
        if (quests == null && notes == null)
        {
            if (shown != "" || tip != null)
                Clear();
            return;
        }
        GameObject panel = quests != null ? quests.gameObject : notes!.gameObject;
        if (Time.unscaledTime >= nextLook)
        {
            nextLook = Time.unscaledTime + 0.15f;
            Look(map, quests != null ? Quest(quests) : Note(notes!));
        }
        if (links.Count > 0)
            Work(map, quests, notes, panel);
        else
            Hide();
    }

    public void Clear()
    {
        foreach (Link link in links)
        {
            if (link.Mark != null)
                UnityEngine.Object.Destroy(link.Mark.gameObject);
        }
        links.Clear();
        shown = "";
        pressedOn = null;
        if (tip != null)
            UnityEngine.Object.Destroy(tip);
        tip = null;
        tipText = null;
        tipBack = null;
    }

    /// <summary>The steps on the page of the quest you're looking at, and its title.</summary>
    private List<Link> Quest(Panel_MissionsStory quests)
    {
        List<Link> found = new();
        string id = quests.GetCurrentMissionId() ?? "";
        if (id == "" || quests.m_MissionObjetiveActiveObjects == null)
            return found;

        // the page only holds texts, so find the step that each one was made from
        Dictionary<string, string> steps = new();
        var all = quests.m_ObjectiveInfoList;
        for (int i = 0; all != null && i < all.Count; i++)
        {
            StoryMissionObjective step = all[i];
            if (step != null && step.missionID == id && !string.IsNullOrEmpty(step.descriptionLocID))
                steps[Localization.Get(step.descriptionLocID)] = step.objectiveID;
        }
        List<Spot>? next = null;
        foreach (UILabel label in quests.m_MissionObjetiveActiveObjects.GetComponentsInChildren<UILabel>(false))
        {
            if (label == null || !label.enabled || !steps.TryGetValue(label.text ?? "", out string? step) || !spots.TryGetValue("step " + step, out List<Spot>? at))
                continue;
            found.Add(new Link { Label = label, Spots = at, Title = label.text! });
            StoryMissionObjective info = quests.GetObjective(step);
            if (next == null && info != null && !info.completed)
                next = at; // what's still to do
        }
        next ??= spots.TryGetValue("quest " + id, out List<Spot>? whole) ? whole : null;
        UILabel title = quests.m_SelectedMissionName;
        if (next != null && title != null && title.gameObject.activeInHierarchy)
            found.Add(new Link { Label = title, Spots = next, Title = title.text ?? "" });
        return found;
    }

    /// <summary>The note you're looking at or reading: its name and its text.</summary>
    private List<Link> Note(Panel_Log notes)
    {
        List<Link> found = new();
        if (notes.m_State is not (PanelLogState.CollectibleList or PanelLogState.ExamineCollectible) || notes.m_CollectionsCurrType == Panel_Log.CollectionsType.AuroraScreens)
            return found;
        var items = notes.m_CollectibleGearItems;
        int index = notes.GetCollectibleListTrueIndex();
        GearItem? item = items != null && index >= 0 && index < items.Count ? items[index] : null;
        if (item == null || !spots.TryGetValue("note " + (item.name ?? "").Replace("(Clone)", "").Trim(), out List<Spot>? at))
            return found;
        bool reading = notes.m_State == PanelLogState.ExamineCollectible;
        foreach (UILabel label in reading ? new[] { notes.m_CollectibleNameExamineLabel, notes.m_CollectibleReadTextLabel } : new[] { notes.m_CollectibleNameLabel, notes.m_CollectibleDescLabel })
        {
            if (label != null && label.gameObject.activeInHierarchy && !string.IsNullOrWhiteSpace(label.text))
                found.Add(new Link { Label = label, Spots = at, Title = item.m_DisplayName ?? "" });
        }
        return found;
    }

    /// <summary>Puts a mark at each text that leads somewhere. Nothing happens while the page stays the same.</summary>
    private void Look(Panel_Map map, List<Link> found)
    {
        string now = string.Join("|", found.Select(l => l.Label.GetInstanceID() + ":" + l.Title));
        if (now == shown && links.All(l => l.Mark == null || l.Mark.gameObject != null))
            return;
        foreach (Link link in links)
        {
            if (link.Mark != null)
                UnityEngine.Object.Destroy(link.Mark.gameObject);
        }
        links.Clear();
        shown = now;
        pressedOn = null;
        Shader? shader = map.m_SmallSpritePrefab.GetComponent<MapIcon>().m_MainSprite.atlas?.spriteMaterial?.shader;
        HashSet<string> marked = new();
        foreach (Link link in found)
        {
            links.Add(link);
            if (shader == null || !marked.Add(link.Title))
                continue; // one mark for a note is enough
            Steps.Do("journal marks", () =>
            {
                UILabel label = link.Label;
                var corner = label.localCorners;
                float left = corner[0].x, right = corner[2].x, top = corner[2].y, wide = Mathf.Min(label.printedSize.x, right - left);
                float text = label.alignment == NGUIText.Alignment.Center || label.alignment == NGUIText.Alignment.Automatic && Mathf.Abs(label.pivotOffset.x - 0.5f) < 0.1f
                    ? (left + right + wide) / 2f : left + wide;
                link.Mark = Ui.Texture(shader, label.gameObject, "MapMarkersLink", atlas.PinSheet(), new Rect(0f, 0f, 1f, 1f), 24f, 24f, label.depth + 1, Frost.Tint(AtlasRules.QuestColor, 0.75f));
                link.Mark.transform.localPosition = new Vector3(text + 13f, top - label.fontSize * 0.5f, 0f);
            });
        }
    }

    private void Work(Panel_Map map, Panel_MissionsStory? quests, Panel_Log? notes, GameObject panel)
    {
        Camera? eye = NGUITools.FindCameraForLayer(panel.layer);
        if (eye == null)
            return;
        Vector3 mouse = eye.ScreenToWorldPoint(Input.mousePosition);
        Link? over = links.FirstOrDefault(l => IsOver(l.Label, mouse));
        foreach (Link link in links)
        {
            if (link.Mark == null)
                continue;
            bool lit = over != null && over.Title == link.Title;
            float beat = lit ? 1.18f : 1f;
            float size = Mathf.Lerp(link.Mark.transform.localScale.x, beat, 1f - Mathf.Exp(-16f * Time.unscaledDeltaTime));
            link.Mark.transform.localScale = new Vector3(size, size, 1f);
            link.Mark.color = Frost.Tint(AtlasRules.QuestColor, lit ? 1f : 0.7f);
        }

        if (Input.GetMouseButtonDown(0))
        {
            pressed = Input.mousePosition;
            pressedOn = over;
        }
        if (Input.GetMouseButtonUp(0) && pressedOn != null)
        {
            Link link = pressedOn;
            pressedOn = null;
            if (over == link && (Input.mousePosition - pressed).magnitude < Still * Mathf.Max(1f, Screen.height / 1080f))
            {
                if (Open(map, quests, notes, link))
                    return;
                sorryUntil = Time.unscaledTime + 2.5f;
            }
        }
        if (over == null && Time.unscaledTime >= sorryUntil)
            Hide();
        else
            Steps.Do("journal tip", () => ShowTip(map, panel, mouse, Time.unscaledTime < sorryUntil ? "There's no map of that place yet" : "Show on the map"));
    }

    private static bool IsOver(UILabel label, Vector3 mouse)
    {
        if (label == null || !label.isActiveAndEnabled)
            return false;
        Vector3 at = label.transform.InverseTransformPoint(mouse);
        var corner = label.localCorners;
        return at.x >= corner[0].x - 4f && at.x <= corner[2].x + 30f && at.y >= corner[0].y - 3f && at.y <= corner[2].y + 3f
            && (label.panel == null || label.panel.IsVisible(new Vector3(mouse.x, mouse.y, label.transform.position.z)));
    }

    /// <summary>The game's own way from the journal to a point on the map.</summary>
    private bool Open(Panel_Map map, Panel_MissionsStory? quests, Panel_Log? notes, Link link)
    {
        var names = map.m_UnlockedRegionNames;
        HashSet<string> open = new();
        for (int i = 0; names != null && i < names.Count; i++)
            open.Add(names[i] ?? "");
        string home = map.GetMapNameOfCurrentScene() ?? "";
        List<Spot> can = link.Spots.Where(s => open.Contains(s.Region)).ToList();
        if (can.Count == 0)
            return false;
        string region = can.Any(s => s.Region == home) ? home : can[0].Region;
        can = can.Where(s => s.Region == region).ToList();
        Transform? you = region == home && GameManager.m_ActiveSceneIsRegion ? GameManager.GetPlayerTransform() : null;
        if (you != null)
            can = can.OrderBy(s => (new Vector2(s.X, s.Z) - new Vector2(you.position.x, you.position.z)).sqrMagnitude).ToList();

        Goal = new Goal(region, can, link.Title);
        Clear();
        if (quests != null)
            quests.Enable(false);
        if (notes == null && !(InterfaceManager.TryGetPanel(out notes) && notes != null))
            return false;
        notes!.OnMapNav(); // closes the journal and opens the map
        if (!map.IsEnabled())
        {
            Goal = null;
            return true;
        }
        var shownNames = map.m_UnlockedRegionNames;
        int at = map.m_RegionSelectedIndex;
        if (at < 0 || at >= shownNames.Count || shownNames[at] != region)
            map.SetRegion(region);
        map.ForceZoomIn();
        map.CenterOnPoint(new Vector3(can[0].X, 0f, can[0].Z));
        log.Msg($"From the journal to {can.Count} place(s) in {region}.");
        return true;
    }

    private void Hide()
    {
        if (tip != null && tip.activeSelf)
            tip.SetActive(false);
    }

    private void ShowTip(Panel_Map map, GameObject panel, Vector3 mouse, string text)
    {
        if (tip == null)
        {
            Shader shader = map.m_SmallSpritePrefab.GetComponent<MapIcon>().m_MainSprite.atlas.spriteMaterial.shader;
            tip = NGUITools.AddChild(panel);
            tip.name = "MapMarkersTip";
            tip.SetActive(false);
            tip.AddComponent<UIPanel>().depth = 900; // above the pages, which are panels of their own
            tip.SetActive(true);
            Steps.Do("frost", () => Frost.Load(log));
            tipBack = new Frost.Pane(tip, (parent, name, picture, cell, width, height, at, color) => Ui.Texture(shader, parent, name, picture, cell, width, height, at, color), 1);
            tipText = Ui.Label(tip, map, 1 + Frost.Pane.Layers, 14, UIWidget.Pivot.Left);
        }
        if (!tip.activeSelf)
            tip.SetActive(true);
        if (tipText!.text != text)
        {
            tipText.text = text;
            Ui.Finish(tipText);
            tipBack!.Resize(tipText.printedSize.x + 24f, 30f);
        }
        Vector3 at = panel.transform.InverseTransformPoint(mouse);
        float wide = tipText.printedSize.x + 24f;
        float x = Mathf.Min(at.x + 18f, Ui.HalfWidth - wide - 8f), y = at.y - 24f;
        tip.transform.localPosition = new Vector3(x, y, 0f);
        tipBack!.Move(wide / 2f, 0f);
        tipText.transform.localPosition = new Vector3(12f, 0f, 0f);
    }
}

/// <summary>Rings on the map around the places the journal sent you to. They stay until you close the map.</summary>
internal sealed class Pointer
{
    private readonly List<(Transform holder, UITexture ring, UITexture wave, Vector2 at)> marks = new();
    private readonly float started = Time.unscaledTime;

    public Vector2 First => marks.Count > 0 ? marks[0].at : Vector2.zero;

    public Pointer(Panel_Map map, GameObject parent, Goal goal, Atlas atlas, Ui.Maker make, int depth)
    {
        foreach (Spot spot in goal.Spots)
        {
            GameObject holder = NGUITools.AddChild(parent);
            holder.name = "Pointed out";
            Vector3 at = map.WorldPositionToMapPosition(goal.Region, new Vector3(spot.X, 0f, spot.Z));
            Rect cell = new(0.75f, 0f, 0.25f, 1f);
            UITexture ring = make(holder, "Ring", atlas.PlayerSheet(), cell, 58f, 58f, depth, Frost.Tint(AtlasRules.QuestColor, 0.95f));
            UITexture wave = make(holder, "Wave", atlas.PlayerSheet(), cell, 58f, 58f, depth, Frost.Tint(AtlasRules.QuestColor, 0f));
            holder.transform.localPosition = new Vector3(at.x, at.y, 0f);
            marks.Add((holder.transform, ring, wave, new Vector2(at.x, at.y)));
            if (goal.Title != "" && marks.Count == 1)
            {
                UILabel name = Ui.Label(holder, map, depth + 2, 15, UIWidget.Pivot.Top, 260);
                Ui.Shaded(name);
                name.text = goal.Title;
                Ui.Finish(name);
                name.transform.localPosition = new Vector3(0f, -34f, 0f);
            }
        }
    }

    public void Follow(float zoom)
    {
        float age = Time.unscaledTime - started, size = 1f / Mathf.Max(0.01f, zoom);
        float fall = 1f - Mathf.Clamp01(age / 0.55f);
        float land = 1f + 2.2f * fall * fall * fall, step = Mathf.Repeat(age, 2.4f) / 2.4f;
        foreach ((Transform holder, UITexture ring, UITexture wave, _) in marks)
        {
            if (holder == null)
                continue;
            holder.localScale = new Vector3(size, size, 1f);
            ring.transform.localScale = new Vector3(land, land, 1f); // closes in on the place, then rests
            ring.alpha = Mathf.Clamp01(age / 0.25f) * 0.9f;
            float grow = 1f + step * 0.9f;
            wave.transform.localScale = new Vector3(grow, grow, 1f);
            wave.alpha = age < 0.55f ? 0f : 0.45f * (1f - step) * (1f - step);
        }
    }
}
