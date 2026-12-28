using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

namespace SnareMap;

/// <summary>
/// Shows the snares you placed on the map as faint chalk marks. Point at one to read its state. Nothing is added to
/// your save: the marks exist only while the map is open.
/// </summary>
internal sealed class SnarePart
{
    private readonly MelonLogger.Instance log;
    private readonly MelonPreferences_Entry<bool> enabled;
    private readonly MelonPreferences_Entry<float> strength, size;

    private readonly Marks marks = new();
    private readonly List<Snare> known = new(); // all snares of this game, the last state seen
    private readonly HashSet<string> seenNow = new(); // regions read from the loaded world, not from memory
    private int game;
    private bool loaded;
    private float nextLook;
    private string written = "";
    private bool failed;

    private static string NotesFile => Path.Combine(MelonEnvironment.UserDataDirectory, "SnareMap.txt");

    /// <summary>It was a mod of its own once, and still has its own settings and notes file under the old name.</summary>
    public SnarePart(MelonLogger.Instance log)
    {
        this.log = log;
        // the old mod may still be there and have made these already; making them twice is an error
        MelonPreferences_Category category = MelonPreferences.CreateCategory("SnareMap", "Snare Map");
        enabled = category.GetEntry<bool>("Enabled") ?? category.CreateEntry("Enabled", true);
        strength = category.GetEntry<float>("Strength") ?? category.CreateEntry("Strength", 0.5f, description: "How visible the marks are, 0.1 to 1");
        size = category.GetEntry<float>("Size") ?? category.CreateEntry("Size", 0.85f, description: "Size compared with the game's own small icons");
    }

    public void Update()
    {
        if (failed || !enabled.Value)
            return;
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            failed = true;
            log.Error($"Stopped until the next launch after an unexpected problem: {ex}");
            try { marks.Clear(); } catch { /* already gone */ }
        }
    }

    private void Tick()
    {
        if (!IsPlaying(out TimeOfDay time))
        {
            marks.Clear();
            loaded = false;
            seenNow.Clear();
            nextLook = Time.unscaledTime + 2f; // give a new place time to finish loading
            return;
        }
        if (!InterfaceManager.TryGetPanel(out Panel_Map map) || map == null)
            return;

        bool open = map.IsEnabled();
        if (Time.unscaledTime >= nextLook && (!open || !marks.Shown))
        {
            nextLook = Time.unscaledTime + 3f;
            Look(map, time.GetHoursPlayedNotPaused());
        }

        string region = open ? ShownRegion(map) : "";
        if (region == "" || map.m_WorldMapObject?.m_RegionMapObject?.activeInHierarchy == true)
        {
            marks.Clear();
            return;
        }
        if (!marks.Shown || marks.Region != region)
        {
            float hours = time.GetHoursPlayedNotPaused();
            Look(map, hours);
            bool memory = !seenNow.Contains(region);
            marks.Show(map, region, SnareRules.Group(known.Where(s => s.Region == region))
                    .Select(g => (g[0], SnareRules.Describe(g, hours, memory))).ToList(),
                Math.Clamp(strength.Value, 0.1f, 1f), Math.Clamp(size.Value, 0.3f, 3f), log);
        }
        marks.Point(map);
    }

    /// <summary>The region whose map is on the screen. (Story mode never fills in the game's own "loaded region" name.)</summary>
    private static string ShownRegion(Panel_Map map)
    {
        var names = map.m_UnlockedRegionNames;
        int index = map.m_RegionSelectedIndex;
        return names != null && index >= 0 && index < names.Count ? names[index] ?? "" : "";
    }

    private static bool IsPlaying(out TimeOfDay time)
    {
        time = null!;
        if (GameManager.m_Instance == null || GameManager.IsMainMenuActive() || GameManager.IsEmptySceneActive())
            return false;
        string scene = GameManager.m_ActiveScene ?? "";
        if (scene == "" || scene.StartsWith("Boot", StringComparison.OrdinalIgnoreCase) || GameManager.m_SceneTransitionData == null)
            return false;
        time = GameManager.GetTimeOfDayComponent();
        return time != null && time.IsInitializedForScene() && GameManager.GetPlayerTransform() != null;
    }

    /// <summary>Read the snares of the place you're in, and keep a note of them for when you're indoors.</summary>
    private void Look(Panel_Map map, float hours)
    {
        int current = GameManager.m_SceneTransitionData.m_GameRandomSeed;
        if (!loaded || current != game)
        {
            loaded = true;
            game = current;
            known.Clear();
            written = File.Exists(NotesFile) ? File.ReadAllText(NotesFile) : "";
            known.AddRange(SnareRules.Read(written, game, hours) ?? new List<Snare>());
        }

        if (!GameManager.m_ActiveSceneIsRegion)
        {
            seenNow.Clear(); // from here on it's only what you remember
            return;
        }
        string region = map.GetMapNameOfCurrentScene() ?? "";
        var gear = GearManager.m_Gear;
        if (region == "" || gear == null)
            return;

        List<Snare> here = new();
        for (int i = gear.Count - 1; i >= 0; i--)
        {
            GearItem? item = i < gear.Count ? gear[i] : null;
            if (item == null || item.m_InPlayerInventory || item.m_InsideContainer)
                continue;
            SnareItem? snare = item.m_SnareItem;
            // one the game put somewhere stays yours to discover
            if (snare == null || !item.m_HasBeenOwnedByPlayer || !item.gameObject.activeInHierarchy)
                continue;
            Vector3 at = item.transform.position;
            here.Add(new Snare(region, at.x, at.y, at.z, (int)snare.GetState(), snare.m_HoursAtLastRoll, snare.m_HoursBeforeRoll));
        }

        seenNow.Add(region);
        known.RemoveAll(s => s.Region == region);
        known.AddRange(here);

        // the first line holds the time and always differs, so compare only the snares
        string text = SnareRules.Write(game, hours, known);
        if (Body(text) != Body(written) || !SameGame(text, written))
        {
            File.WriteAllText(NotesFile, text);
            written = text;
            log.Msg($"{here.Count} snare(s) of yours in {region}.");
        }
    }

    private static string Body(string text) => text.IndexOf('\n') is int i and >= 0 ? text[i..] : "";
    private static bool SameGame(string a, string b) => a.Split('|') is { Length: > 1 } x && b.Split('|') is { Length: > 1 } y && x[1] == y[1];
}

/// <summary>The marks on the open map, made from the game's own small icon so the pop-up text looks and moves the same.</summary>
internal sealed class Marks
{
    private const float PointWithin = 20f; // on the screen, in the map's own units

    private readonly List<(MapIcon icon, UITexture drawing)> icons = new();
    private GameObject? root;
    private Texture2D? picture;
    private int pointed = -1;
    private float alpha;

    public bool Shown { get; private set; }
    public string Region { get; private set; } = "";

    public void Clear()
    {
        if (root != null)
            UnityEngine.Object.Destroy(root);
        root = null;
        icons.Clear();
        pointed = -1;
        Shown = false;
        Region = "";
    }

    public void Show(Panel_Map map, string region, List<(Snare at, string text)> snares, float strength, float size, MelonLogger.Instance log)
    {
        Clear();
        Shown = true;
        Region = region;
        alpha = strength;
        if (snares.Count == 0)
            return;

        Transform model = map.m_SmallSpriteActiveObjects;
        root = NGUITools.AddChild(model.parent.gameObject);
        root.name = "SnareMapMarks";
        root.transform.localPosition = model.localPosition;
        root.transform.localRotation = model.localRotation;
        root.transform.localScale = model.localScale;

        foreach ((Snare at, string text) in snares)
        {
            Vector3 spot = map.WorldPositionToMapPosition(region, new Vector3(at.X, at.Y, at.Z));
            icons.Add(Create(map, new Vector2(spot.x, spot.y), text, size));
        }
        log.Msg($"Drew {icons.Count} mark(s) on the map of {region}.");
    }

    private (MapIcon, UITexture) Create(Panel_Map map, Vector2 spot, string text, float size)
    {
        MapElementSaveData data = new()
        {
            m_SpriteName = "icoMap_Generic",
            m_LocationNameLocID = "GAMEPLAY_Snare",
            m_CustomName = "",
            m_NameIsKnown = true,
            m_PositionOnMap = spot,
            m_DirectionalAngle = float.NaN,
            m_ActiveMissionLocIDs = new Il2CppSystem.Collections.Generic.List<string>(),
            m_ActiveMissionTimerIDs = new Il2CppSystem.Collections.Generic.List<string>(),
            m_ActiveMissionIDs = new Il2CppSystem.Collections.Generic.List<string>(),
            m_ActiveObjectiveIDs = new Il2CppSystem.Collections.Generic.List<string>(),
            m_Guid = "",
        };

        GameObject copy = NGUITools.AddChild(root, map.m_SmallSpritePrefab);
        copy.name = "SnareMark";
        MapIcon icon = copy.GetComponent<MapIcon>();
        icon.DoSetup(data, root!.transform, 0, MapIcon.MapIconType.TopIcon, 1f, false);

        UISprite own = icon.m_MainSprite;
        Shader? shader = own.atlas?.spriteMaterial?.shader;
        Texture2D? drawing = Picture();
        if (shader == null || drawing == null)
            throw new InvalidOperationException("The map icon has no shader to use.");

        GameObject holder = NGUITools.AddChild(own.transform.parent.gameObject);
        holder.name = "SnareDrawing";
        holder.SetActive(false); // finish it first: a half-made part stops the game from drawing the whole menu
        holder.transform.localPosition = own.transform.localPosition;
        UITexture mark = holder.AddComponent<UITexture>();
        mark.shader = shader;
        mark.mainTexture = drawing;
        mark.pivot = UIWidget.Pivot.Center;
        mark.SetDimensions((int)(own.width * size), (int)(own.height * size));
        mark.depth = own.depth;
        mark.color = new Color(1f, 1f, 1f, alpha);

        foreach (UISprite? part in new[] { own, icon.m_BGSprite, icon.m_Directional, icon.m_MissionHighlight, icon.m_OffscreenStationary, icon.m_OffscreenDirectional })
        {
            if (part != null)
                part.enabled = false;
        }
        icon.m_Label.multiLine = true;
        icon.m_Label.text = text;
        holder.SetActive(true);
        copy.SetActive(true);
        icon.HideHoverWidget();
        return (icon, mark);
    }

    /// <summary>Show the text of the mark under the pointer, the way the game does for its own icons.</summary>
    public void Point(Panel_Map map)
    {
        if (icons.Count == 0 || root == null)
            return;

        int nearest = -1;
        if (map.m_Crosshair != null && map.m_MapIconBeingHovered == null)
        {
            Transform sheet = map.m_MapElementsTransform;
            Vector3 aim = map.m_Crosshair.transform.position;
            float best = PointWithin * PointWithin;
            Transform frame = sheet.parent;
            Vector3 from = frame.InverseTransformPoint(aim);
            for (int i = 0; i < icons.Count; i++)
            {
                Vector3 to = frame.InverseTransformPoint(icons[i].icon.transform.position);
                float d = (to.x - from.x) * (to.x - from.x) + (to.y - from.y) * (to.y - from.y);
                if (d < best)
                {
                    best = d;
                    nearest = i;
                }
            }
        }

        if (nearest != pointed)
        {
            if (pointed >= 0)
                icons[pointed].icon.HideHoverWidget();
            if (nearest >= 0)
                icons[nearest].icon.ShowHoverWidget();
            pointed = nearest;
        }
        for (int i = 0; i < icons.Count; i++)
        {
            UITexture mark = icons[i].drawing;
            float want = i == pointed ? Mathf.Min(1f, alpha + 0.3f) : alpha;
            float now = Mathf.MoveTowards(mark.color.a, want, Time.unscaledDeltaTime * 2f);
            if (now != mark.color.a)
                mark.color = new Color(1f, 1f, 1f, now);
        }
    }

    /// <summary>The chalk drawing: only its strength is stored, the colour is white like the game's icons.</summary>
    private Texture2D? Picture()
    {
        if (picture != null)
            return picture;
        const int Side = 128;
        using Stream? file = Assembly.GetExecutingAssembly().GetManifestResourceStream("snare.a8");
        if (file == null)
            return null;
        byte[] ink = new byte[Side * Side];
        int got = 0;
        while (got < ink.Length && file.Read(ink, got, ink.Length - got) is int n and > 0)
            got += n;

        Il2CppStructArray<Color32> dots = new((long)ink.Length); // long: an int would be taken for a memory address
        for (int i = 0; i < ink.Length; i++)
            dots[i] = new Color32(255, 255, 255, ink[i]);
        Texture2D made = new(Side, Side, TextureFormat.RGBA32, true) { name = "SnareMark", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
        made.SetPixels32(dots);
        made.Apply(true, true);
        made.hideFlags = HideFlags.HideAndDontSave;
        return picture = made;
    }
}
