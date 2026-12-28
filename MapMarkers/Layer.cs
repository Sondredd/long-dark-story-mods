using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace MapMarkers;

/// <summary>Everything drawn on the map of one region: the detailed drawing, the pins, the card and the list of groups.</summary>
internal sealed class Layer
{
    private const int PinsPerFrame = 60; // spread the work, so opening the map doesn't stutter
    private const float PointWithin = 14f;
    private const float PlaceSize = 23f;
    private const int OnTop = 90100;
    private const int Front = 6; // how much further up things for later are drawn, so nothing covers them

    private sealed class Dot
    {
        public Pin Pin = null!;
        public Transform Place = null!;
        public UITexture Mark = null!;
        public UITexture? Ring;
        public UILabel? Number;
        public UITexture? Bolt; // the lock in place of a number
        public Haul? Haul;
        public Vector2 At;
        public Color Color;
        public UITexture? Smoke; // the dark smudge under a coloured one
        public UITexture? Tick;  // nothing left to take here
        public UITexture? TickShade; // its dark twin, so it reads on pale ground
        public UITexture? Sign; // what a coloured patch stands for
        public bool Visible;
        public bool Cut;       // under the menu's own things at the edge
        public bool Later;     // a block of things the story opens later
        public bool Quest;     // one of your quests leads here
        public int Members;    // more than one: this is a block
        public Dot? Beside;    // for later, and on top of something you can take now: sits at a corner of it
        public Vector2 Corner;
        public Vector2 Spot;   // where it's drawn
        public MapIcon? From;  // the game's icon that this one replaces, until it turns out to be pushed aside
        public Vector2 Own;    // where the place really is
        public MapIcon? Game;  // the same, for as long as the map is open
    }

    private readonly List<Dot> dots = new();
    private readonly List<Dot> blocks = new(); // made once and used again
    private float bunchedAt, nextBunch;
    private bool changedInside;
    private GroupWindow? groups;
    private readonly List<UISprite> twice = new();
    private readonly List<(UISprite sprite, bool on, Vector3 size)> covering = new(); // the game's quest circles on top of our places
    private readonly List<(float x, float y, string icon, MapIcon from)> gameIcons = new();
    private Queue<Pin> waiting = new();
    private List<Pin> pinsHere = new();
    private int reloads;
    private UISprite? oldArrow; // the game's own
    private Queue<Dot> toLook = new();
    private GameObject? root;
    private Desk? desk;
    private Arrow? arrow;
    private Road? road; // kept while the map is closed
    internal Road? RoadOrNull => Switches.Roads.Value ? road : null;
    private Pointer? pointer;
    private Goal? goal;
    private Atlas atlas = null!;
    private Look look = null!;
    private Shader? shader;
    internal const string Painted = "Detailed drawing";
    internal const string Yours = "Your things";
    private bool mine; // the map shows what you've left in places instead of what's to find
    private Backdrop backdrop = null!;
    private readonly List<(UILabel label, Color ink)> writing = new();
    private readonly List<(UILabel label, Vector3 at)> under = new(); // the game's place names, and where they belong
    private readonly List<(UISprite sprite, Vector3 size)> others = new(); // the game's icons that we have no icon for
    private readonly List<Transform> rings = new(); // around quests that aren't at a place you can go into
    private Dot? pointed;
    private MelonLogger.Instance log = null!;
    private int depth;
    private float zoom, begun;
    private bool planned, wheeled, stale, overGroups;
    private float normal, wanted; // how close the map is: the game's own way, and where the mouse wheel wants it
    private Panel_Map? shownMap;

    public string Region { get; private set; } = "";
    public HashSet<string> Off { get; private set; } = new();

    public void Close()
    {
        if (Region != "")
            Clear();
    }

    public void Clear()
    {
        if (Region != "")
            GameItems.Tell();
        GiveBack();
        questSpots.Clear();
        if (oldArrow != null)
            oldArrow.enabled = true;
        oldArrow = null;
        rings.Clear();
        if (wheeled && shownMap != null && shownMap.m_MapElementsTransform != null)
            shownMap.m_MapElementsTransform.localScale = new Vector3(normal, normal, normal); // as the game left it
        wheeled = false;
        shownMap = null;
        if (root != null)
            UnityEngine.Object.Destroy(root);
        desk?.Destroy();
        groups?.Destroy();
        groups = null;
        overGroups = false;
        root = null;
        desk = null;
        arrow = null;
        road?.Close();
        pointer = null;
        goal = null;
        pointed = null;
        dots.Clear();
        blocks.Clear();
        bunchedAt = nextBunch = 0f;
        changedInside = false;
        gameIcons.Clear();
        taken.Clear();
        waiting = new Queue<Pin>();
        toLook = new Queue<Dot>();
        planned = false;
        mine = false;
        Region = "";
    }

    /// <summary>The game's own icons and names as it left them.</summary>
    private void GiveBack()
    {
        foreach ((UISprite sprite, bool on, Vector3 size) in covering)
        {
            if (sprite == null)
                continue;
            sprite.enabled = on;
            sprite.transform.localScale = size;
        }
        covering.Clear();
        covered.Clear();
        always = 0;
        spotsOf.Clear();
        quests.Clear();
        arrows.Clear();
        marked.Clear();
        seenIcons = Array.Empty<MapIcon>();
        scans = 0;
        foreach (UISprite sprite in twice)
        {
            if (sprite != null)
                sprite.enabled = true;
        }
        twice.Clear();
        foreach ((UISprite sprite, Vector3 size) in others)
        {
            if (sprite != null)
                sprite.transform.localScale = size;
        }
        others.Clear();
        foreach ((UILabel name, Color ink) in writing)
        {
            if (name != null)
                name.color = ink; // the game uses these again
        }
        writing.Clear();
        foreach ((UILabel name, Vector3 at) in under)
        {
            if (name == null)
                continue;
            name.transform.localPosition = at;
            name.enabled = true;
        }
        under.Clear();
        gameIcons.Clear();
        taken.Clear();
    }

    /// <summary>
    /// The game loads its icons anew while the map is open, for example when its list of markers closes. It uses the
    /// same few objects again for other places, so everything is given back first and then replaced again. Without this
    /// the game's house came back on top of ours.
    /// </summary>
    public void BeforeReload()
    {
        if (planned && root != null)
            Steps.Do("icons given back", GiveBack);
    }

    public void AfterReload(Panel_Map map)
    {
        if (!planned || root == null || shownMap == null)
            return;
        Steps.Do("icons again", () =>
        {
            Lighten(map);
            foreach (Transform ring in rings)
                UnityEngine.Object.Destroy(ring.gameObject);
            rings.Clear();
            LookAtGameIcons(map);
            ShareIcons(map, pinsHere);
            FindSpots(map, pinsHere);
            foreach (Dot dot in dots)
                Replace(dot);
            FindNames();
            PlaceExtras();
            UncoverPlaces(map);
            bunchedAt = 0f;
        });
        if (reloads++ == 0)
            log.Msg($"The game loaded its icons again; {taken.Count} of them replaced again.");
    }

    public void Begin(Panel_Map map, string region, Atlas from, Backdrop behind, Look how, HashSet<string> off, MelonLogger.Instance logger)
    {
        Clear();
        Region = region;
        atlas = from;
        AtlasRules.ShowLocked = Switches.Locked.Value;
        AtlasRules.ShowLater = Switches.Later.Value;
        look = how;
        Off = off;
        log = logger;
        zoom = 0f;
        begun = Time.unscaledTime;
        LootState.Invalidate();
        shownMap = map;
        backdrop = behind;
        Lighten(map);

        Transform model = map.m_SmallSpriteActiveObjects;
        root = NGUITools.AddChild(model.parent.gameObject);
        root.name = "MapMarkers";
        root.transform.localPosition = model.localPosition;
        root.transform.localRotation = model.localRotation;
        root.transform.localScale = model.localScale;

        UISprite own = map.m_SmallSpritePrefab.GetComponent<MapIcon>().m_MainSprite;
        shader = own.atlas?.spriteMaterial?.shader;
        if (shader == null)
            throw new InvalidOperationException("The map icons have no shader to use.");
        depth = Math.Max(8, own.depth - 4);
    }

    /// <summary>One frame of work. Returns true when you switched a group on or off.</summary>
    public bool Update(Panel_Map map)
    {
        if (root == null)
            return false;
        float now = Mathf.Max(0.01f, root.transform.lossyScale.x / Mathf.Max(1e-6f, map.transform.lossyScale.x));
        bool zoomed = stale || Mathf.Abs(now - zoom) > 0.001f;
        stale = false;
        zoom = now;
        if (normal <= 0f || !wheeled)
            normal = map.m_ZoomedInSize > 0.5f ? map.m_ZoomedInSize : Mathf.Max(0.5f, map.m_MapElementsTransform.localScale.x);

        if (!planned)
        {
            // what's left is read in the background; it's nearly always there at once
            if (!LootState.Ready(Region) && Time.unscaledTime - begun < 1.5f)
                return false;
            planned = true;
            LookAtGameIcons(map);
            List<Pin> pins = Loot.Pins(Region, atlas);
            pinsHere = pins;
            ShareIcons(map, pins);
            Steps.Do("quest circles", () => FindSpots(map, pins));
            Steps.Do("place names", () => FindNames());
            waiting = new Queue<Pin>(pins.OrderByDescending(p => p.Story).ThenBy(p => p.Now).ThenBy(p => p.Group == "Places"));
            log.Msg($"{pins.Count} pins for {Region}, {pins.Count(p => p.Scenes.Count > 0)} places to go into{(LootState.LastError == "" ? "" : ", loot problem: " + LootState.LastError)}.");
            Steps.Do("frost", () => Frost.Load(log));
            Steps.Do("list of groups", () => MakeGroups(map, pins));
            if (Switches.Arrow.Value) Steps.Do("arrow", () =>
            {
                arrow = new Arrow(map, root!, Region, atlas, Texture, depth + 30);
                if (arrow.Old != null)
                    oldArrow = arrow.Old; // back again when the map closes
            });
            if (Switches.Roads.Value)
                Steps.Do("road", () => (road ??= new Road(log)).Open(map, root!, Region, atlas, Texture, depth));
            else
                DropRoad();
            if (Switches.Windows.Value)
                Steps.Do("windows", () => desk = new Desk(map, atlas, Texture, OnTop + 20));
            if (goal != null)
                Steps.Do("place from the journal", () => GoTo(map, goal));
        }

        if (Time.unscaledTime >= nextQuests)
            Steps.Do("quest circles", () => UncoverPlaces(map));
        for (int i = 0; i < PinsPerFrame && waiting.Count > 0; i++)
        {
            Pin pin = waiting.Dequeue();
            Steps.Do("icons", () => Make(map, pin));
        }
        for (int i = 0; i < 3 && toLook.Count > 0; i++)
        {
            Dot dot = toLook.Dequeue();
            Steps.Do("houses", () => LookInside(dot));
        }
        if (zoomed)
        {
            foreach (Dot dot in dots)
                Place(dot);
            foreach (Dot dot in blocks)
                Place(dot);
            PlaceExtras();
        }
        if (waiting.Count == 0 && (bunchedAt <= 0f || Mathf.Abs(Mathf.Log(zoom / bunchedAt)) > 0.09f || changedInside && Time.unscaledTime >= nextBunch))
            Steps.Do("blocks", Bunch);

        bool changed = false;
        if (UIInput.selection == null && (Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift))) // not while you name a marker
            Steps.Do("your things", () => Swap());
        Steps.Do("list in use", () => changed = ClickGroups(map));
        Steps.Do("road", () => WorkRoad(map));
        bool stay = true;
        Steps.Do("windows in use", () => stay = Handle(map));
        if (!stay)
            Close();
        return changed;
    }

    /// <summary>
    /// The mouse wheel brings the map closer or further away, around the spot you point at. The game keeps story maps at
    /// one size and limits dragging by the size, so nothing else needs to know.
    /// </summary>
    /// <summary>A place the journal wants to show. It's pointed out as soon as the map is ready.</summary>
    public void Show(Goal wanted)
    {
        goal = wanted;
        if (planned && shownMap != null)
            Steps.Do("place from the journal", () => GoTo(shownMap, wanted));
    }

    /// <summary>Moves the map to the place, close enough to see the icons there on their own.</summary>
    private void GoTo(Panel_Map map, Goal to)
    {
        pointer = new Pointer(map, root!, to, atlas, Texture, depth + 40);
        Transform sheet = map.m_MapElementsTransform;
        wheeled = true;
        wanted = normal * 1.9f;
        sheet.localScale = new Vector3(wanted, wanted, wanted);
        // the point on the map that should be in the middle, seen from the sheet that moves
        Vector3 spot = sheet.InverseTransformPoint(root!.transform.TransformPoint(new Vector3(pointer.First.x, pointer.First.y, 0f)));
        sheet.localPosition = new Vector3(-spot.x * wanted, -spot.y * wanted, sheet.localPosition.z);
    }

    public void Zoom()
    {
        KeepUncovered();
        bool closer = Closer();
        Trim();
        if (!closer && arrow == null && pointer == null || root == null || shownMap == null || !planned)
            return;
        float now = Mathf.Max(0.01f, root.transform.lossyScale.x / Mathf.Max(1e-6f, shownMap.transform.lossyScale.x));
        if (Mathf.Abs(now - zoom) > 0.001f)
        {
            // right away, not a frame later, so nothing seems to swim while you zoom
            zoom = now;
            foreach (Dot dot in dots.Concat(blocks))
            {
                if (dot.Visible)
                    Place(dot);
            }
            PlaceExtras();
            stale = true;
        }
        if (pointer != null)
            Steps.Do("ring from the journal", () => pointer.Follow(zoom));
        if (arrow != null)
            Steps.Do("arrow moving", () => arrow.Follow(zoom, zoom / Mathf.Max(0.1f, normal)));
    }

    /// <summary>Icons stop where the menu begins: the row of tabs, the list at the left, and the corner with "Back".</summary>
    private void Trim()
    {
        if (root == null || shownMap == null || !planned)
            return;
        // where the map lies on the screen, worked out once a frame instead of for every icon
        Vector3 Seen(float x, float y) => shownMap.transform.InverseTransformPoint(root!.transform.TransformPoint(new Vector3(x, y, 0f)));
        Vector3 from = Seen(0f, 0f), right = (Seen(100f, 0f) - from) / 100f, up = (Seen(0f, 100f) - from) / 100f;
        float side = Ui.HalfWidth;
        bool Outside(Vector2 at)
        {
            float x = from.x + right.x * at.x + up.x * at.y, y = from.y + right.y * at.x + up.y * at.y;
            return y > 278f || x < -side + 118f && y > -140f || x > side - 135f && y < -262f;
        }
        foreach (Dot dot in dots.Concat(blocks))
        {
            if (!dot.Visible)
                continue;
            bool cut = Outside(dot.Spot);
            if (cut == dot.Cut)
                continue;
            dot.Cut = cut;
            dot.Place.gameObject.SetActive(!cut);
        }
        foreach (Transform ring in rings)
        {
            bool shown = !Outside(ring.localPosition);
            if (ring.gameObject.activeSelf != shown)
                ring.gameObject.SetActive(shown);
        }
    }

    private bool Closer()
    {
        if (root == null || !planned || shownMap == null || !shownMap.IsEnabled())
            return false;
        Transform sheet = shownMap.m_MapElementsTransform;
        float now = sheet.localScale.x;
        float wheel = desk != null && desk.Over ? 0f : Input.mouseScrollDelta.y;
        if (wheel != 0f)
        {
            if (!wheeled)
                wanted = now;
            wheeled = true;
            wanted = Mathf.Clamp(wanted * Mathf.Pow(1.2f, Mathf.Clamp(wheel, -3f, 3f)), normal * 0.4f, normal * 3.4f);
        }
        if (!wheeled || now <= 0f || Mathf.Abs(wanted - now) < 0.001f)
            return false;
        float next = Mathf.Abs(wanted - now) < wanted * 0.004f ? wanted : Mathf.Lerp(now, wanted, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
        Camera? eye = NGUITools.FindCameraForLayer(root.layer);
        if (eye == null)
            return false;
        Vector3 aim = sheet.parent.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition)), at = sheet.localPosition;
        float r = next / now;
        sheet.localScale = new Vector3(next, next, next);
        sheet.localPosition = new Vector3(aim.x - (aim.x - at.x) * r, aim.y - (aim.y - at.y) * r, at.z);
        return true;
    }

    // ---- making things ----

    private UITexture Texture(GameObject parent, string name, Texture picture, Rect cell, float width, float height, int at, Color color) =>
        Ui.Texture(shader!, parent, name, picture, cell, width, height, at, color);

    /// <summary>The game writes place names in dark ink, which needs to be light on the darker drawing.</summary>
    private void Lighten(Panel_Map map)
    {
        foreach (UILabel name in map.m_TextActiveObjects.GetComponentsInChildren<UILabel>(false))
        {
            if (name != null)
                writing.Add((name, name.color));
        }
        ShowDrawing();
    }

    private void ShowDrawing()
    {
        bool on = Switches.Painted.Value && !Off.Contains(Painted);
        backdrop.Set(on);
        foreach ((UILabel name, Color ink) in writing)
        {
            if (name != null)
                name.color = on && backdrop.Exists ? new Color(0.93f, 0.91f, 0.86f, ink.a) : ink;
        }
    }

    private static float SizeOf(string group) => group switch
    {
        "Places" => 25f,
        "Keys and notes" or "Quest items" or "Caves and ropes" => 23f,
        "Possible limbs" => 15f,
        "Plants" or "Wood and coal" or "Vehicles" => 18f,
        _ => 20f,
    };

    private void Make(Panel_Map map, Pin pin)
    {
        GameObject holder = NGUITools.AddChild(root);
        holder.name = "Pin";
        Vector3 at = map.WorldPositionToMapPosition(Region, new Vector3(pin.X, pin.Y, pin.Z));
        bool inside = pin.Scenes.Count > 0;
        int up = pin.Story ? Front : 0;
        float size = inside ? PlaceSize : SizeOf(pin.Group);
        Color color = pin.Bolt != null && pin.Scenes.Count == 0 && pin.Bolt.Have ? Ink(pin.Bolt, 1f) : pin.Now ? Parse(AtlasRules.QuestColor) : pin.Things.Count > 0 && atlas.Ranks.TryGetValue(BestOf(pin), out Rank? rank) && rank.Tier > 1 ? Soft(rank.Tier) : inside ? new Color(0.86f, 0.85f, 0.82f) : Color.white;
        color.a = Loot.Strength(pin, look);
        if (inside && !pin.Story)
            color.a = 0.68f;
        Dot dot = new()
        {
            Pin = pin, Place = holder.transform, At = new Vector2(at.x, at.y), Color = color,
            Mark = inside ? Texture(holder, "Place", atlas.SolidSheet(), Flat(pin) ? RubAt(at.x, at.y) : Atlas.On(atlas.SolidSheet(), Solid(pin).cell), Flat(pin) ? Rub : size, Flat(pin) ? Rub : size, depth + up, color)
                : Texture(holder, "Icon", atlas.Sheet(), atlas.Cell(pin.Icon), size, size, depth + 2 + up, color),
        };
        if (Flat(pin))
            Backed(dot, true, pin.Icon, pin.Story, 0, depth + 1 + up);
        dot.Own = dot.At;
        dot.Quest = questSpots.Contains(pin);
        if (pin.Now || dot.Quest)
            Ringed(dot, size);
        Replace(dot);
        Show(dot, false); // until it's clear which ones stand alone
        dots.Add(dot);
        if (pin.Scenes.Count > 0)
            toLook.Enqueue(dot);
    }

    /// <summary>Puts our icon in the place of the game's, if the game has one here.</summary>
    private void Replace(Dot dot)
    {
        dot.From = dot.Game = null;
        dot.At = dot.Own;
        if (taken.TryGetValue(dot.Pin, out (float x, float y, MapIcon from) spot) && spot.from != null)
        {
            dot.At = new Vector2(spot.x, spot.y);
            spot.from.m_MainSprite.enabled = false; // until the map closes
            twice.Add(spot.from.m_MainSprite);
            // its dark background would stay behind and make our icon darker
            Cover(spot.from.m_BGSprite, false);
            Cover(spot.from.m_BGSelectedSprite, false);
            dot.From = dot.Game = spot.from;
            Straight(dot);
        }
        Place(dot);
    }

    private (Rect cell, Vector2 middle) Solid(Pin pin) => atlas.Solids.TryGetValue(pin.Icon, out var shape) ? shape : atlas.Solids["house"];

    /// <summary>Places whose shape would be nothing but a box: they get a chalk rub with their icon instead.</summary>
    private static bool Flat(Pin pin) => pin.Scenes.Count > 0 && (pin.Icon is "postoffice" or "container");

    /// <summary>One of the four rubs, always the same one for a spot.</summary>
    private Rect RubAt(float x, float y) => Atlas.On(atlas.SolidSheet(), atlas.Solids["smudge" + (Math.Abs((int)(x * 7f + y * 13f)) & 3)].cell);

    /// <summary>The dark smudge and the icon that go with a rub.</summary>
    private void Backed(Dot dot, bool patch, string icon, bool faint, int total, int above)
    {
        if (patch)
        {
            dot.Smoke ??= Texture(dot.Place.gameObject, "Smoke", atlas.SolidSheet(), dot.Mark.uvRect, Rub + 4f, Rub + 4f, dot.Mark.depth - 1, Color.black);
            dot.Sign ??= Texture(dot.Place.gameObject, "Sign", atlas.Sheet(), atlas.Cell(icon), PatchIcon, PatchIcon, above, Color.white);
            dot.Smoke.uvRect = dot.Mark.uvRect;
            dot.Smoke.color = new Color(0.035f, 0.035f, 0.04f, dot.Pin.Story ? 0.35f : faint ? 0.15f : 0.5f);
            dot.Sign.uvRect = atlas.Cell(icon);
            dot.Sign.color = new Color(0.98f, 0.97f, 0.94f, dot.Pin.Story ? 0.8f : faint ? 0.2f : total > 0 ? 0.75f : 0.92f);
        }
        if (dot.Smoke != null)
            dot.Smoke.gameObject.SetActive(patch);
        if (dot.Sign != null)
            dot.Sign.gameObject.SetActive(patch && total <= 99); // three digits would hide it
    }

    private string BestOf(Pin pin) => pin.Things.OrderByDescending(t => atlas.Ranks.TryGetValue(t.gear, out Rank? r) ? r.Tier : 0).First().gear;

    private void LookInside(Dot dot)
    {
        dot.Haul = Loot.Inside(dot.Pin, Region, atlas);
        if (dot.Haul == null)
        {
            if (Time.unscaledTime - begun < 20f)
                toLook.Enqueue(dot); // still being read
            return;
        }
        changedInside = true;
        if (dot.Haul.Lost > 0)
            log.Msg($"{dot.Pin.Name}: {dot.Haul.Lost} thing(s) left out, they can't be taken back.");
        Dress(dot);
        if (dot.Haul.Special)
            Ringed(dot, PlaceSize);
    }

    private void Ringed(Dot dot, float size)
    {
        dot.Ring ??= Texture(dot.Place.gameObject, "Ring", atlas.Sheet(), atlas.Cell("ring"), size * 1.4f, size * 1.4f, depth - 1, Parse(AtlasRules.QuestColor));
        dot.Ring.enabled = !mine;
    }

    private const float TickSize = 14f;

    /// <summary>The game's own tick, where the number would be: nothing is left to take here.</summary>
    private void Ticked(Dot dot, bool done, Vector2 middle, int above)
    {
        if (done && dot.Tick == null)
        {
            dot.TickShade = Frost.Piece(dot.Place.gameObject, Texture, "checkbox_checkmarkA", above, new Color(0.04f, 0.04f, 0.045f, 0.6f));
            dot.Tick = Frost.Piece(dot.Place.gameObject, Texture, "checkbox_checkmarkA", above + 1, new Color(0.98f, 0.98f, 0.98f, 0.95f));
        }
        if (dot.Tick == null || dot.TickShade == null)
            return; // the game's picture is missing; the place is still paler
        dot.Tick.gameObject.SetActive(done);
        dot.TickShade.gameObject.SetActive(done);
        if (!done)
            return;
        dot.TickShade.depth = above;
        dot.Tick.depth = above + 1;
        dot.Tick.SetDimensions((int)TickSize, (int)TickSize);
        dot.TickShade.SetDimensions((int)TickSize + 2, (int)TickSize + 2);
        dot.Tick.transform.localPosition = new Vector3(middle.x, middle.y, 0f);
        dot.TickShade.transform.localPosition = new Vector3(middle.x + 0.6f, middle.y - 0.9f, 0f);
    }

    /// <summary>What a pin stands for right now: what's to find there, or your own things.</summary>
    private Haul? HaulOf(Dot dot) => mine ? dot.Pin.Own ? AtlasRules.Pile(dot.Pin, atlas.Ranks) : dot.Haul?.Own : dot.Haul ?? AtlasRules.Pile(dot.Pin, atlas.Ranks);

    /// <summary>The colour and the number of a place you can go into.</summary>
    private void Dress(Dot dot)
    {
        if (dot.Pin.Scenes.Count == 0 || dot.Haul == null)
            return;
        Haul? haul = mine ? dot.Haul.Own : dot.Haul;
        float size = PlaceSize, strong = dot.Pin.Story ? Loot.Strength(dot.Pin, look) : 0.68f;
        int total = haul?.Total ?? 0;
        bool locked = total == 0 && haul != null && haul.HasLocked && Switches.Locked.Value, counts = Switches.Counts.Value;
        dot.Color = haul != null && haul.Top > 0 ? Tier(haul.Top) : new Color(0.62f, 0.6f, 0.56f);
        bool done = !mine && haul != null && haul.Done;
        dot.Color.a = mine && total == 0 ? 0.14f : total == 0 && (done || haul!.Empty) ? strong * 0.5f : strong; // nothing (left) to come back for
        if (dot != pointed)
            dot.Mark.color = dot.Color;
        if (dot.Ring != null)
            dot.Ring.enabled = !mine;

        bool flat = Flat(dot.Pin);
        Vector2 middle = flat ? Vector2.zero : Solid(dot.Pin).middle * size;
        Backed(dot, flat, dot.Pin.Icon, dot.Pin.Story || done || mine && total == 0, total, dot.Mark.depth + 1);
        Ticked(dot, done && counts, middle, dot.Mark.depth + 2);
        Bolt? bolt = locked ? AtlasRules.BestBolt(haul!) : null;
        bool icon = bolt != null && bolt.Kind != AtlasRules.Unknown;
        if (dot.Bolt != null)
            dot.Bolt.gameObject.SetActive(icon);
        if (icon)
        {
            dot.Bolt ??= Texture(dot.Place.gameObject, "Lock", atlas.Sheet(), atlas.Cell(bolt!.Kind), BoltSize, BoltSize, dot.Mark.depth + 2, Color.white);
            Bolted(dot.Bolt, bolt!, middle, 0.85f);
            if (dot.Sign != null)
                dot.Sign.gameObject.SetActive(false); // two icons in one spot can't be read
        }
        bool written = !icon && (total > 0 && counts || locked);
        if (dot.Number != null)
            dot.Number.gameObject.SetActive(written);
        if (!written)
            return;
        if (dot.Number == null)
        {
            dot.Number = Ui.Label(dot.Place.gameObject, shownMap!, dot.Mark.depth + 2, 10, UIWidget.Pivot.Center);
            dot.Number.spacingY = 0; // room for a next line would push the number up, out of the middle
            Ui.Bordered(dot.Number, dot.Pin.Story ? 0.85f : 1f);
        }
        dot.Number.text = total > 0 ? total.ToString() : AtlasRules.Unknown; // everything is behind a lock
        dot.Number.transform.localPosition = new Vector3(middle.x, middle.y, 0f);
        Ui.Finish(dot.Number);
    }

    private const float BoltSize = 13f;

    private void Bolted(UITexture mark, Bolt bolt, Vector2 at, float strong)
    {
        mark.gameObject.SetActive(true);
        mark.uvRect = atlas.Cell(bolt.Kind);
        mark.color = Ink(bolt, strong);
        mark.transform.localPosition = new Vector3(at.x, at.y, 0f);
    }

    /// <summary>White, or a soft green when you can open it.</summary>
    internal static Color Ink(Bolt bolt, float strong) => bolt.Have ? new Color(0.66f, 0.86f, 0.62f, strong) : new Color(0.97f, 0.96f, 0.93f, strong);

    /// <summary>Between what's to find and what you've left yourself.</summary>
    private void Swap()
    {
        mine = !mine;
        desk?.CloseAll();
        Point(null);
        foreach (Dot dot in dots)
            Dress(dot);
        bunchedAt = 0f; // sort them anew
    }

    private float Grow => Mathf.Clamp(Mathf.Sqrt(zoom / Mathf.Max(0.1f, normal)), 0.62f, 1.25f) / zoom;

    /// <summary>The place names the game writes, and where it put them.</summary>
    private void FindNames()
    {
        foreach ((UILabel name, _) in writing)
        {
            if (name != null && name.enabled)
                under.Add((name, name.transform.localPosition));
        }
    }

    /// <summary>
    /// A name never crosses an icon: it goes down, or up, to the nearest free place, and is left out at this zoom when
    /// there is none close by.
    /// </summary>
    private void PlaceNames()
    {
        float unit = Grow * look.Size;
        List<Rect> full = new();
        void Fill(float x, float y, float halfX, float halfY) => full.Add(new Rect(x - halfX, y - halfY, 2f * halfX, 2f * halfY));
        foreach (Dot dot in dots.Concat(blocks))
        {
            if (dot.Visible)
                Fill(dot.Spot.x, dot.Spot.y, (Room(dot.Pin).x - 1f) * unit, (Room(dot.Pin).y - 1f) * unit);
        }
        foreach ((UILabel name, Vector3 home) in under)
        {
            if (name == null)
                continue;
            name.transform.localPosition = home;
            Vector3[] corners = name.worldCorners.Select(c => root!.transform.InverseTransformPoint(c)).ToArray();
            Vector2 middle = (corners[0] + corners[2]) / 2f, room = new(Mathf.Abs(corners[2].x - corners[0].x), Mathf.Abs(corners[2].y - corners[0].y));
            // the text itself can be narrower than the space the game keeps for it
            float halfX = room.x / 2f * Mathf.Min(1f, name.printedSize.x / Mathf.Max(1f, name.width)), halfY = room.y / 2f * Mathf.Min(1f, name.printedSize.y / Mathf.Max(1f, name.height));
            float step = 3f / zoom, found = float.NaN;
            for (int i = 0; i <= 28 && float.IsNaN(found); i++)
            {
                float off = (i % 2 == 0 ? 1f : -1f) * ((i + 1) / 2) * step; // 0, down, up, further down
                Rect at = new(middle.x - halfX, middle.y - halfY + off, 2f * halfX, 2f * halfY);
                if (!full.Any(f => f.Overlaps(at)))
                    found = off;
            }
            name.enabled = !float.IsNaN(found);
            if (!name.enabled)
                continue;
            if (found != 0f)
                name.transform.localPosition = home + name.transform.parent.InverseTransformVector(root!.transform.TransformVector(new Vector3(0f, found, 0f)));
            Fill(middle.x, middle.y + found, halfX, halfY);
        }
    }

    private void PlaceExtras()
    {
        float grow = Grow;
        foreach (Transform ring in rings)
            ring.localScale = new Vector3(grow, grow, 1f);
        // the game's own icons would grow with the map and cover ours
        foreach ((UISprite sprite, Vector3 size) in others)
        {
            if (sprite != null)
                sprite.transform.localScale = size * (grow * Mathf.Max(0.1f, normal));
        }
    }

    /// <summary>Nearly the same size on the screen at any zoom; a little smaller from far away and bigger from close up.</summary>
    private void Place(Dot dot)
    {
        float grow = Grow * look.Size; // icon, colour, number and ring as one piece
        dot.Spot = dot.Beside != null ? dot.Beside.At + dot.Corner * grow : dot.At;
        dot.Place.localPosition = new Vector3(dot.Spot.x, dot.Spot.y, 0f);
        dot.Place.localScale = new Vector3(grow, grow, 1f);
    }

    private static void Show(Dot dot, bool visible)
    {
        dot.Visible = visible;
        dot.Place.gameObject.SetActive(visible && !dot.Cut);
    }

    /// <summary>
    /// From far away neighbours join into one block: the items added up, in the colour of the best one among them. The
    /// closer you come, the more of them stand alone.
    /// </summary>
    private void Bunch()
    {
        bunchedAt = zoom;
        nextBunch = Time.unscaledTime + 0.35f;
        changedInside = false;

        // your own things: every place, faint when there's nothing of yours, and what lies outside
        bool Shown(Dot d) => mine ? d.Pin.Own || d.Pin.Scenes.Count > 0 && !d.Pin.Story : !d.Pin.Own && (d.Quest || !Off.Contains(d.Pin.Group));
        List<Dot> here = dots.Where(Shown).ToList();
        foreach (Dot dot in dots.Where(d => !Shown(d)))
            Show(dot, false);
        float unit = Grow * look.Size;
        List<(float x, float y, string kind, float weight, float halfX, float halfY)> spots = here.Select(d =>
        {
            Haul? haul = HaulOf(d);
            float weight = (d.Pin.Scenes.Count > 0 ? 1000f : 0f) + (haul != null ? haul.Top * 100f + Math.Min(haul.Total, 90) : 0f) + (d.Pin.Group == "Places" ? 50f : 0f) + d.Pin.Count * 0.1f;
            return (d.At.x, d.At.y, mine && (haul == null || haul.Total == 0) ? "Nothing" : AtlasRules.Kind(d.Pin), weight, Room(d.Pin).x * unit, Room(d.Pin).y * unit);
        }).ToList();

        int made = 0;
        foreach (List<int> group in AtlasRules.Bunch(spots, AtlasRules.Together(zoom / Mathf.Max(0.1f, normal)) / zoom))
        {
            Show(here[group[0]], group.Count == 1);
            if (group.Count == 1)
                continue;
            for (int i = 1; i < group.Count; i++)
                Show(here[group[i]], false);
            if (made == blocks.Count)
                blocks.Add(NewBlock());
            Fill(blocks[made++], group.Select(i => here[i]).ToList());
        }
        for (int i = made; i < blocks.Count; i++)
            Show(blocks[i], false);
        GiveWay();
        StepAside();
        Steps.Do("names beside icons", PlaceNames);
        if (pointed != null && !pointed.Visible)
            Point(null);
    }

    /// <summary>Half the width and height an icon takes, with a little air.</summary>
    private static Vector2 Room(Pin pin) => pin.Scenes.Count > 0 && !Flat(pin) ? new Vector2(11.5f, 11f) : AtlasRules.Kind(pin) == "Loot" ? new Vector2(13f, 13f) : new Vector2(9.5f, 9.5f);

    /// <summary>A plant or an animal right on top of a marked place would make both unreadable. It comes back when you zoom in.</summary>
    private void GiveWay()
    {
        if (zoom / Mathf.Max(0.1f, normal) > 2.6f)
            return;
        float unit = Grow * look.Size;
        List<Dot> shown = dots.Concat(blocks).Where(d => d.Visible).ToList();
        List<Dot> loot = shown.Where(d => !d.Pin.Story && AtlasRules.Kind(d.Pin) == "Loot").ToList();
        foreach (Dot dot in shown.Where(d => d.Pin.Group is "Plants" or "Animals" or "Wood and coal" or "Possible limbs" && !d.Pin.Story && !d.Pin.Now && !d.Quest))
        {
            if (loot.Any(l => Mathf.Abs(l.At.x - dot.At.x) < (Room(l.Pin).x + 3f) * unit && Mathf.Abs(l.At.y - dot.At.y) < (Room(l.Pin).y + 3f) * unit))
                Show(dot, false);
        }
    }

    /// <summary>What's for later goes to a corner of what you can take now, so both can be read.</summary>
    private void StepAside()
    {
        float unit = Grow * look.Size;
        List<Dot> shown = dots.Concat(blocks).Where(d => d.Visible).ToList();
        List<Dot> loot = shown.Where(d => AtlasRules.Kind(d.Pin) == "Loot").ToList();
        Dictionary<Dot, int> taken = new();
        foreach (Dot dot in dots.Concat(blocks))
        {
            Dot? was = dot.Beside;
            dot.Beside = null;
            if (dot.Visible && dot.Pin.Story)
            {
                foreach (Dot l in loot)
                {
                    Vector2 room = Room(l.Pin), own = Room(dot.Pin);
                    if (Mathf.Abs(l.At.x - dot.At.x) >= (room.x + own.x * 0.7f) * unit || Mathf.Abs(l.At.y - dot.At.y) >= (room.y + own.y * 0.7f) * unit)
                        continue;
                    int n = taken.GetValueOrDefault(l);
                    taken[l] = n + 1;
                    dot.Beside = l;
                    dot.Corner = new Vector2((n % 4 is 0 or 3 ? 1f : -1f) * (room.x + 8f), (n % 4 < 2 ? 1f : -1f) * (room.y + 7f));
                    break;
                }
            }
            if (dot.Visible && (was != null || dot.Beside != null))
                Place(dot);
        }
    }

    private Dot NewBlock()
    {
        GameObject holder = NGUITools.AddChild(root);
        holder.name = "Block";
        Dot dot = new()
        {
            Place = holder.transform, Color = Color.white,
            Mark = Texture(holder, "Block", atlas.SolidSheet(), Atlas.On(atlas.SolidSheet(), atlas.Solids["house_big"].cell), 28f, 28f, depth, Color.white),
            Ring = Texture(holder, "Ring", atlas.Sheet(), atlas.Cell("ring"), 28f, 28f, depth + 1, Parse(AtlasRules.QuestColor)),
            Number = Ui.Label(holder, shownMap!, depth + 4, 10, UIWidget.Pivot.Center),
        };
        dot.Number.spacingY = 0;
        Ui.Bordered(dot.Number, 1f);
        return dot;
    }

    private const float PatchIcon = 23f, Rub = 34f;

    private void Fill(Dot block, List<Dot> members)
    {
        Pin pin = AtlasRules.Block(members.Select(m => m.Pin).ToList());
        bool loot = AtlasRules.Kind(members[0].Pin) == "Loot";
        Haul haul = AtlasRules.Sum(members.Select(HaulOf).Where(h => h != null)!);
        int total = loot ? haul.Total : members.Sum(m => m.Pin.Count);
        int places = members.Count(m => m.Pin.Scenes.Count > 0);
        bool solid = loot && (total > 0 || places > 0 || haul.HasLocked);
        float size = !solid ? 23f : places > 1 ? PlaceSize + 5f : places == 1 ? PlaceSize + 1f : 26f;

        block.Pin = pin;
        block.Members = members.Count;
        block.Later = members[0].Pin.Story;
        block.Haul = loot ? haul : null;
        // a block is used again for something else; what's for later lies on top
        int up = members[0].Pin.Story ? Front : 0;
        if (block.Mark.depth != depth + up)
        {
            block.Mark.depth = depth + up;
            block.Number!.depth = depth + 4 + up;
            if (block.Smoke != null)
                block.Smoke.depth = depth - 1 + up;
            if (block.Sign != null)
                block.Sign.depth = depth + 3 + up;
            if (block.Bolt != null)
                block.Bolt.depth = depth + 4 + up;
        }
        block.Beside = null;
        block.Mark.mainTexture = solid ? atlas.SolidSheet() : atlas.Sheet();
        (Rect cell, Vector2 middle) shape = places > 1 ? atlas.Solids["house_big"] : places == 1 ? Solid(members[0].Pin) : atlas.Solids["container"];
        block.Mark.uvRect = solid ? Atlas.On(atlas.SolidSheet(), shape.cell) : atlas.Cell(members[0].Pin.Icon);
        // things outside: a soft chalk rub in the colour on a dark smudge, their icon on it and their number on that, all around one middle
        bool patch = solid && (places == 0 || places == 1 && Flat(members[0].Pin));
        if (patch)
            block.Mark.uvRect = RubAt(members[0].At.x, members[0].At.y);
        block.Mark.SetDimensions((int)(patch ? Rub : size), (int)(patch ? Rub : size));
        // every place in it is emptied, and nothing lies beside them
        bool done = !mine && loot && places > 0 && total == 0 && members.Where(m => m.Pin.Scenes.Count > 0).All(m => m.Haul != null && m.Haul.Done);
        string sign = (places == 1 ? members[0] : members.FirstOrDefault(m => m.Pin.Group == "Vehicles") ?? members[0]).Pin.Icon;
        Backed(block, patch, sign, members[0].Pin.Story || done || mine && total == 0, total, depth + 3 + up);
        Vector2 middle = patch ? Vector2.zero : shape.middle * size;
        Ticked(block, done && Switches.Counts.Value, middle, depth + 4 + up);
        block.Color = !solid ? Color.white : haul.Top > 0 ? Tier(haul.Top) : new Color(0.62f, 0.6f, 0.56f);
        block.Color.a = members[0].Pin.Story ? members.Max(m => m.Color.a) : done ? 0.34f : patch ? 0.78f : solid ? 0.74f : look.Strength * 0.85f;
        if (mine && total == 0)
            block.Color.a = 0.14f;
        block.Mark.color = block.Color;

        bool special = !mine && loot && (haul.Special || members.Any(m => m.Pin.Now || m.Quest));
        block.Ring!.gameObject.SetActive(special);
        if (special)
            block.Ring.SetDimensions((int)(size * 1.4f), (int)(size * 1.4f));

        UILabel number = block.Number!;
        bool unknown = loot && total == 0 && haul.HasLocked && Switches.Locked.Value;
        Bolt? bolt = unknown ? AtlasRules.BestBolt(haul) : null;
        bool icon = bolt != null && bolt.Kind != AtlasRules.Unknown;
        if (block.Bolt != null)
            block.Bolt.gameObject.SetActive(icon);
        if (icon)
        {
            block.Bolt ??= Texture(block.Place.gameObject, "Lock", atlas.Sheet(), atlas.Cell(bolt!.Kind), BoltSize, BoltSize, depth + 4 + up, Color.white);
            Bolted(block.Bolt, bolt!, middle, 0.85f);
            block.Sign?.gameObject.SetActive(false); // two icons in one spot can't be read
        }
        bool counted = !icon && ((total > 1 || solid && total > 0) && Switches.Counts.Value || unknown);
        number.gameObject.SetActive(counted);
        if (counted)
        {
            number.color = new Color(0.98f, 0.98f, 0.98f, members[0].Pin.Story ? 0.85f : 1f);
            number.text = unknown ? AtlasRules.Unknown : total.ToString();
            number.transform.localPosition = solid ? new Vector3(middle.x, middle.y, 0f) : new Vector3(size * 0.3f, -size * 0.28f, 0f);
            Ui.Finish(number);
        }

        // exactly on the most important one: that spot is right at every zoom, and there it stays when the others split off
        block.At = members[0].At;
        Place(block);
        Show(block, true);
    }

    private static Color Tier(int tier) => Parse(AtlasRules.TierColors[tier]);
    private static Color Soft(int tier) => Color.Lerp(Color.white, Tier(tier), 0.75f);

    internal static Color Parse(string hex) => new(
        Convert.ToInt32(hex.Substring(0, 2), 16) / 255f, Convert.ToInt32(hex.Substring(2, 2), 16) / 255f, Convert.ToInt32(hex.Substring(4, 2), 16) / 255f, 1f);

    // ---- what the game already shows ----

    private void LookAtGameIcons(Panel_Map map)
    {
        gameIcons.Clear();
        foreach (MapIcon icon in map.m_MapElementsTransform.GetComponentsInChildren<MapIcon>(false))
        {
            if (icon == null || icon.m_MainSprite == null || !icon.m_MainSprite.enabled)
                continue;
            string sprite = icon.m_MainSprite.spriteName ?? "";
            if (sprite == "" || icon.gameObject.name == "SnareMark")
                continue;
            Vector3 at = root!.transform.InverseTransformPoint(icon.transform.position);
            // the game itself puts some places on the map twice, one for each door
            float apart = sprite == "icoMap_orcaGas" ? 8f : 3.5f; // about 30 and 13 metres
            if (sprite != "icoMap_mission" && gameIcons.Any(g => g.icon == sprite && Math.Abs(g.x - at.x) < apart && Math.Abs(g.y - at.y) < apart))
            {
                icon.m_MainSprite.enabled = false;
                twice.Add(icon.m_MainSprite);
                continue;
            }
            gameIcons.Add((at.x, at.y, sprite, icon));
        }
    }

    private static readonly Dictionary<string, string> Same = new()
    {
        ["cave"] = "cave", ["rope"] = "rope", ["corpse"] = "corpse", ["carcass"] = "Carcass", ["rabbit"] = "rabbit", ["vehicle"] = "car", ["cattail"] = "cattails", ["rosehip"] = "rosehips",
        ["mushroom"] = "reishi", ["lichen"] = "oldmansbeard", ["coal"] = "coal", ["limb"] = "limb", ["container"] = "container", ["exit"] = "transitions", ["cache"] = "container", ["fishing"] = "fishing", ["tower"] = "radioTower", ["bridge"] = "bridge",
    };

    /// <summary>Game icons that aren't buildings.</summary>
    private static readonly string[] Small =
    {
        "mission", "Generic", "cave", "rope", "corpse", "Carcass", "rabbit", "car", "cattails", "rosehips", "reishi", "oldmansbeard", "coal", "limb", "sapling", "bark",
        "container", "transitions", "fishing", "radioTower", "rockCache", "campfireBurnt", "grave", "bridge", "MultiMark", "MultiCache",
    };

    private readonly Dictionary<Pin, (float x, float y, MapIcon from)> taken = new();

    /// <summary>
    /// Gives each building the game's own icon of it, if there is one: the pin then sits exactly there and doesn't draw
    /// a second house. Every icon goes to one building only, the closest pairs first.
    /// </summary>
    private void ShareIcons(Panel_Map map, List<Pin> pins)
    {
        taken.Clear();
        List<(float d, Pin pin, int icon)> pairs = new();
        foreach (Pin pin in pins)
        {
            string? same = Same.GetValueOrDefault(pin.Icon);
            bool ruin = pin.Icon == "ruin", building = !ruin && !pin.Lift && (pin.Group == "Places" || pin.Scenes.Count > 0) && pin.Icon is not ("cave" or "vista" or "exit" or "tower");
            if (pin.Lift || !ruin && !building && same == null)
                continue;
            Vector3 at = map.WorldPositionToMapPosition(Region, new Vector3(pin.X, pin.Y, pin.Z));
            for (int i = 0; i < gameIcons.Count; i++)
            {
                (float x, float y, string icon, _) = gameIcons[i];
                bool husk = icon == "icoMap_burntHusk";
                bool fits = ruin ? husk : building ? !husk && !Small.Any(w => icon.EndsWith(w, StringComparison.Ordinal)) : icon.EndsWith(same!, StringComparison.Ordinal);
                float d = Mathf.Sqrt((x - at.x) * (x - at.x) + (y - at.y) * (y - at.y));
                if (fits && d < (building ? 9f : pin.Icon == "bridge" ? 14f : 5f))
                    pairs.Add((d, pin, i));
            }
        }
        HashSet<int> used = new();
        foreach ((_, Pin pin, int icon) in pairs.OrderBy(p => p.d))
        {
            if (taken.ContainsKey(pin) || !used.Add(icon))
                continue;
            taken[pin] = (gameIcons[icon].x, gameIcons[icon].y, gameIcons[icon].from);
        }
        for (int i = 0; i < gameIcons.Count; i++)
        {
            UISprite sprite = gameIcons[i].from.m_MainSprite;
            if (!used.Contains(i) && sprite != null)
                others.Add((sprite, sprite.transform.localScale));
        }
    }

    private readonly HashSet<Pin> questSpots = new();
    private readonly Dictionary<Pin, (float x, float y)> spotsOf = new(); // buildings, and other places with an icon of ours such as a bridge
    private readonly List<(float x, float y)> quests = new(), arrows = new();
    private readonly HashSet<IntPtr> marked = new(); // the game's icons whose quest circle is dealt with
    private readonly HashSet<IntPtr> covered = new();
    private int always, turn; // how many of the covered parts belong to quests, and which of the others is next to be checked
    private MapIcon[] seenIcons = Array.Empty<MapIcon>();
    private int scans;
    private float nextScan, nextQuests;

    private static bool Seen(UISprite? sprite) => sprite != null && sprite.enabled && sprite.alpha > 0.01f && sprite.gameObject.activeInHierarchy;

    private void FindSpots(Panel_Map map, List<Pin> pins)
    {
        foreach ((Pin pin, (float x, float y, _)) in taken)
            spotsOf[pin] = (x, y);
        foreach (Pin pin in pins.Where(p => !p.Story && p.Group == "Places" && !spotsOf.ContainsKey(p)))
        {
            Vector3 at = map.WorldPositionToMapPosition(Region, new Vector3(pin.X, pin.Y, pin.Z));
            spotsOf[pin] = (at.x, at.y);
        }
        nextScan = nextQuests = 0f;
    }

    /// <summary>
    /// The game marks a quest with a big dark circle and an arrow, drawn above everything of ours. On a building it hid
    /// the building's icon and its number, and two quests in one spot were drawn over each other. A building gets our own
    /// quest ring instead, and only one arrow is left in every spot. The game can add its circles a moment after the map
    /// opens, so this looks again now and then.
    /// </summary>
    private void UncoverPlaces(Panel_Map map)
    {
        float time = Time.unscaledTime;
        nextQuests = time + 0.25f;
        if (time >= nextScan)
        {
            seenIcons = map.m_MapElementsTransform.GetComponentsInChildren<MapIcon>(false);
            nextScan = time + (scans < 4 ? 0.25f * (1 << scans) : 5f);
            scans++;
            foreach (Dot dot in dots)
            {
                Straight(dot);
                if (dot.Game != null && dot.Game.m_MainSprite.enabled)
                    dot.Game.m_MainSprite.enabled = false; // the game switched it on again
            }
        }
        List<string> told = new();
        foreach (MapIcon icon in seenIcons)
        {
            if (icon == null || marked.Contains(icon.Pointer) || !Seen(icon.m_MissionHighlight) || icon.gameObject.name == "SnareMark")
                continue;
            marked.Add(icon.Pointer);
            Steps.Do("quest circle", () => told.Add(Uncover(icon)));
        }
        if (told.Count == 0)
            return;
        log.Msg($"Quest marks of the game: {string.Join("; ", told)}.");
        KeepUncovered();
    }

    private string Uncover(MapIcon icon)
    {
        Vector3 at = root!.transform.InverseTransformPoint(icon.transform.position);
        float Far((float x, float y) spot) => Mathf.Sqrt((spot.x - at.x) * (spot.x - at.x) + (spot.y - at.y) * (spot.y - at.y));
        // the game pushes icons a little apart, so the same spot can be a few steps away
        const float Same = 12f;
        Pin? place = spotsOf.Select(t => (t.Key, d: Far(t.Value))).Where(t => t.d < Same).OrderBy(t => t.d).Select(t => t.Key).FirstOrDefault();
        string sprite = icon.m_MainSprite != null ? icon.m_MainSprite.spriteName ?? "" : "";
        bool again = quests.Any(q => Far(q) < Same), pictured = Seen(icon.m_MainSprite), twin = false;
        if (place == null && !again && sprite != "" && sprite != "icoMap_mission")
        {
            // the same place twice, once for the quest: the ring goes around the other one
            foreach ((float x, float y, string name, MapIcon from) in gameIcons)
            {
                if (name != sprite || from == null || from.Pointer == icon.Pointer || Far((x, y)) >= 14f)
                    continue;
                twin = true;
                place = taken.Where(t => t.Value.from != null && t.Value.from.Pointer == from.Pointer).Select(t => t.Key).FirstOrDefault();
                at = new Vector3(x, y, 0f);
                break;
            }
        }
        Cover(icon.m_MissionHighlight);
        Cover(icon.m_BGSprite);
        Cover(icon.m_BGSelectedSprite);
        if (place != null && questSpots.Add(place))
        {
            Dot? dot = dots.FirstOrDefault(d => d.Pin == place);
            if (dot != null)
            {
                dot.Quest = true;
                Ringed(dot, place.Scenes.Count > 0 ? PlaceSize : dot.Mark.width);
                bunchedAt = 0f; // joined markers show it too
            }
        }
        if (place != null || again || twin)
            Cover(icon.m_MainSprite);
        if (place == null && !again)
        {
            GameObject holder = NGUITools.AddChild(root);
            holder.name = "Quest";
            holder.transform.localPosition = new Vector3(at.x, at.y, 0f);
            holder.transform.localScale = new Vector3(Grow, Grow, 1f);
            Texture(holder, "Ring", atlas.Sheet(), atlas.Cell("ring"), 34f, 34f, depth - 1, Parse(AtlasRules.QuestColor));
            if (!pictured)
                Texture(holder, "Icon", atlas.Sheet(), atlas.Cell("quest"), 20f, 20f, depth, Parse(AtlasRules.QuestColor));
            holder.SetActive(!mine);
            rings.Add(holder.transform);
        }
        quests.Add((at.x, at.y));
        if (Seen(icon.m_Directional))
        {
            if (twin || arrows.Any(q => Far(q) < Same))
                Cover(icon.m_Directional);
            else
                arrows.Add((at.x, at.y));
        }
        return $"{sprite}{(pictured ? "" : " (hidden)")} at {at.x:0}, {at.y:0}{(place != null ? ", " + place.Name : again ? ", again" : twin ? ", twice" : "")}";
    }

    /// <summary>
    /// Where icons would lie on each other the game pushes one aside, with a white arrow to where it belongs. Ours makes
    /// its own room, so it goes back to the right spot and the arrow isn't needed.
    /// </summary>
    private void Straight(Dot dot)
    {
        if (dot.From == null || !Seen(dot.From.m_Directional))
            return;
        Cover(dot.From.m_Directional, false);
        dot.From = null;
        dot.At = dot.Own;
        Place(dot);
        bunchedAt = 0f;
    }

    private void Cover(UISprite? sprite, bool quest = true)
    {
        if (sprite == null || !covered.Add(sprite.Pointer))
            return;
        var part = (sprite, sprite.enabled, sprite.transform.localScale);
        if (quest)
            covering.Insert(always++, part);
        else
            covering.Add(part);
        Hide(sprite);
    }

    /// <summary>Quest circles every frame, because the game sets these again when you point at them; the many others in turn.</summary>
    private void KeepUncovered()
    {
        for (int i = 0; i < always; i++)
            Hide(covering[i].sprite);
        int rest = covering.Count - always;
        for (int i = 0; i < 12 && i < rest; i++)
            Hide(covering[always + turn++ % rest].sprite);
    }

    private static void Hide(UISprite? sprite)
    {
        if (sprite == null)
            return;
        if (sprite.enabled)
            sprite.enabled = false;
        if (sprite.transform.localScale.x != 0f)
            sprite.transform.localScale = Vector3.zero;
    }

    // ---- the road to your marker ----

    /// <summary>While the map is closed.</summary>
    public void KeepLooking()
    {
        if (road != null && Switches.Roads.Value)
            Steps.Do("road", road.KeepLooking);
    }

    /// <summary>The road is switched off: the marker and the road go, for the other mods that read them too.</summary>
    public void DropRoad()
    {
        if (road == null)
            return;
        Steps.Do("road", () =>
        {
            road.Remove();
            road.Close();
        });
    }

    /// <summary>Middle click: a marker with a road to it. On the marker itself, or a second time, it goes away.</summary>
    private void WorkRoad(Panel_Map map)
    {
        if (road == null || !Switches.Roads.Value)
            return;
        Camera? eye = NGUITools.FindCameraForLayer(root!.layer);
        if (eye != null && Input.GetMouseButtonDown(2) && !overGroups && (desk == null || !desk.Over))
        {
            Vector3 aim = root.transform.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition));
            Vector2 spot = new(aim.x, aim.y);
            if (road.At(spot, zoom))
                road.Remove();
            else
            {
                // a place you point at: right to its door
                Dot? dot = dots.Concat(blocks).Where(d => d.Visible && !d.Cut).Select(d => (d, away: Vector2.Distance(d.Spot, spot) * zoom)).Where(d => d.away < 11f).OrderBy(d => d.away).Select(d => d.d).FirstOrDefault();
                if (dot != null && dot.Members <= 1)
                    road.To(Region, dot.Pin.X, dot.Pin.Z, 4f);
                else if (WorldAt(map, dot?.At ?? spot) is Vector2 world)
                    road.To(Region, world.x, world.y, 2.5f);
            }
        }
        road.Work(Region, zoom, Grow);
    }

    /// <summary>The game only says where a spot in the world is on the map; three of those give the way back.</summary>
    private Vector2? WorldAt(Panel_Map map, Vector2 spot)
    {
        const float Far = 1000f;
        Vector3 o = map.WorldPositionToMapPosition(Region, Vector3.zero), x = map.WorldPositionToMapPosition(Region, new Vector3(Far, 0f, 0f)) - o, z = map.WorldPositionToMapPosition(Region, new Vector3(0f, 0f, Far)) - o;
        float whole = x.x * z.y - x.y * z.x, dx = spot.x - o.x, dy = spot.y - o.y;
        if (Mathf.Abs(whole) < 1e-6f)
            return null;
        return new Vector2((dx * z.y - dy * z.x) / whole * Far, (x.x * dy - x.y * dx) / whole * Far);
    }

    // ---- pointing ----

    private Dot? Nearest(Panel_Map map)
    {
        if (map.m_Crosshair == null)
            return null;
        // compare in the pins' own space, where nothing moves when the map is dragged
        Vector3 aim = root!.transform.InverseTransformPoint(map.m_Crosshair.transform.position);
        float best = PointWithin / zoom;
        Dot? nearest = null;
        foreach (Dot dot in dots.Concat(blocks))
        {
            if (!dot.Visible || dot.Cut)
                continue;
            Vector2 at = dot.Spot;
            float d = Mathf.Sqrt((at.x - aim.x) * (at.x - aim.x) + (at.y - aim.y) * (at.y - aim.y));
            if (dot.Pin.Scenes.Count > 0 || dot.Pin.Now)
                d *= 0.7f; // these have the most to tell
            if (d < best)
            {
                best = d;
                nearest = dot;
            }
        }
        return nearest;
    }

    private void Point(Dot? dot)
    {
        if (dot == pointed)
            return;
        if (pointed != null && pointed.Mark != null)
            pointed.Mark.color = pointed.Color;
        pointed = dot;
        if (dot != null)
            dot.Mark.color = new Color(dot.Color.r, dot.Color.g, dot.Color.b, Mathf.Min(1f, dot.Color.a + 0.35f));
    }

    /// <summary>Pointing and clicking, on the map and in the windows. Returns false when the map was left for the journal.</summary>
    private bool Handle(Panel_Map map)
    {
        Camera? eye = NGUITools.FindCameraForLayer(root!.layer);
        if (desk == null || eye == null)
        {
            // no windows: the icon you point at still lights up, and a click still goes to the mods that take clicks
            Point(overGroups ? null : Nearest(map));
            if (eye != null && BareClick() && !overGroups)
                Taken(map, pointed, root.transform.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition)));
            return true;
        }
        Vector3 at = map.transform.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition));
        desk.Mouse = new Vector2(at.x, at.y);
        bool window = desk.Over;
        Point(window || overGroups ? null : Nearest(map));

        Dot? dot = pointed;
        Target? target = dot == null ? null : new Target(dot, dot.Haul, dot.Place.localPosition,
            () => !mine ? AtlasRules.Describe(dot.Pin, dot.Haul, atlas.Ranks) : AtlasRules.DescribeOwn(dot.Pin, dot.Members > 1 ? dot.Haul : HaulOf(dot)));
        desk.First = () => Taken(map, dot, root.transform.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition)));
        return desk.Work(target, overGroups, p => map.transform.InverseTransformPoint(root.transform.TransformPoint(p)));
    }

    private Vector3 bareAt;
    private float bareFor = -1f;

    /// <summary>A press and release in one spot; dragging the map isn't a click.</summary>
    private bool BareClick()
    {
        if (Input.GetMouseButtonDown(0))
        {
            bareAt = Input.mousePosition;
            bareFor = 0f;
        }
        if (bareFor < 0f)
            return false;
        bareFor += Time.unscaledDeltaTime;
        if ((Input.mousePosition - bareAt).sqrMagnitude > 36f || bareFor > 0.7f)
            bareFor = -1f;
        if (!Input.GetMouseButtonUp(0))
            return false;
        bool click = bareFor >= 0f;
        bareFor = -1f;
        return click;
    }

    /// <summary>A click on a marker, or on the one you put down yourself, when another mod wants to have it.</summary>
    private bool Taken(Panel_Map map, Dot? dot, Vector3 spot)
    {
        if (MarkerClick.Taken == null)
            return false;
        if (dot == null)
            return road != null && road.Region == Region && road.At(new Vector2(spot.x, spot.y), zoom) && MarkerClick.Taken(Region, road.Goal.x, road.Goal.y, false);
        if (dot.Members <= 1)
            return MarkerClick.Taken(Region, dot.Pin.X, dot.Pin.Z, dot.Pin.Story);
        return WorldAt(map, dot.At) is Vector2 world && MarkerClick.Taken(Region, world.x, world.y, dot.Later);
    }

    // ---- the groups at the side ----

    private void MakeGroups(Panel_Map map, List<Pin> pins)
    {
        List<(string, string, int)> found = AtlasRules.Groups.Select(n => (n, IconOf(n), pins.Count(p => p.Group == n))).Where(g => g.Item3 > 0).ToList();
        if (backdrop.Exists && Switches.Painted.Value)
            found.Add((Painted, IconOf(Painted), 0));
        found.Add((Yours, "backpack", 0));
        if (found.Count > 0)
            groups = new GroupWindow(map, atlas, Texture, OnTop, found);
    }

    private static string IconOf(string group) => group switch
    {
        "Places" => "house", "Caves and ropes" => "cave", "Loose items" => "tool", "Keys and notes" => "key", "Quest items" => "quest", "Containers" => "container",
        "Camps and benches" => "campfire", "Plants" => "mushroom", "Wood and coal" => "limb", "Animals" => "wolf", "Vehicles" => "vehicle", "Story-locked" => "lock", Painted => "vista", _ => "limb",
    };

    /// <summary>Returns true when you switched a group on or off.</summary>
    private bool ClickGroups(Panel_Map map)
    {
        overGroups = false;
        Camera? eye = NGUITools.FindCameraForLayer(root!.layer);
        if (groups == null || eye == null)
            return false;
        Vector3 at = map.transform.InverseTransformPoint(eye.ScreenToWorldPoint(Input.mousePosition));
        Vector2 mouse = new(at.x, at.y);
        bool covered = desk != null && desk.Over; // a window of a place can lie on top of the list
        if (covered)
            mouse = new Vector2(-99999f, 0f);
        overGroups = groups.Holds(mouse);
        string over = groups.At(mouse);
        bool changed = over != "" && Input.GetMouseButtonDown(0);
        if (changed)
        {
            if (over == Yours)
            {
                Swap();
                changed = false; // nothing to remember
            }
            else if (!Off.Remove(over))
                Off.Add(over);
            bunchedAt = 0f; // sort them anew without these
            if (over == Painted)
                ShowDrawing();
        }
        groups.Work(mouse, name => name == Yours ? mine : !Off.Contains(name), Mathf.Min(Time.unscaledDeltaTime, 0.05f));
        return changed;
    }
}

/// <summary>
/// For other mods: gets each click on a marker first, with the region, where the marker is in the world (x and z) and
/// whether the story opens it later. Return true to keep the click. Nobody listens unless another mod sets this.
/// </summary>
public static class MarkerClick
{
    public static Func<string, float, float, bool, bool>? Taken;
}
