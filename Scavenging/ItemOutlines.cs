using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2Cpp;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

[assembly: AssemblyTitle("Scavenging")]
[assembly: AssemblyVersion("2.10.3")]
[assembly: AssemblyFileVersion("2.10.3")]
[assembly: MelonInfo(typeof(ItemOutlines.ItemOutlinesMod), "Scavenging", "2.10.3", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace ItemOutlines;

/// <summary>
/// The Scavenging skill: how well you spot items, from the number of items you've looted in this save.
/// The game counts looted items by itself and keeps the number in the save.
/// </summary>
internal static class Scavenging
{
    public sealed class Level
    {
        public int Number;
        public string Name = "";
        public string Perk = "";
        /// <summary>Items looted to get here.</summary>
        public int Items;
        /// <summary>Reach in meters at the start of this level. It keeps growing until the next one.</summary>
        public float Range;
        /// <summary>Seconds until a nearby item has your full attention.</summary>
        public float NoticeTime;
        /// <summary>How well you see items in weak light, 0 to 1.</summary>
        public float DimSight;
    }

    // A real playthrough looted about 295 items in episode 1 and 250 in episode 2, so roughly 1100 in four episodes.
    // The last level comes at about two thirds of that, which leaves time to play with it.
    public static readonly Level[] Levels =
    {
        new() { Number = 1, Name = "Beginner", Items = 0, Range = 1.3f, NoticeTime = 1.2f, DimSight = 0f, Perk = "You only notice what's right next to you." },
        new() { Number = 2, Name = "Novice", Items = 150, Range = 1.7f, NoticeTime = 0.9f, DimSight = 0.25f, Perk = "Crouch to search carefully and notice things further away." },
        new() { Number = 3, Name = "Skilled", Items = 320, Range = 2.2f, NoticeTime = 0.65f, DimSight = 0.5f, Perk = "Running no longer makes you miss things." },
        new() { Number = 4, Name = "Expert", Items = 530, Range = 3f, NoticeTime = 0.45f, DimSight = 0.75f, Perk = "Rare things catch your eye from further away. Fog and snow don't bother you." },
        new() { Number = 5, Name = "Master", Items = 760, Range = 4f, NoticeTime = 0.25f, DimSight = 1f, Perk = "You notice unsearched containers from further away, and sense things right next to you in the dark." },
    };

    /// <summary>The skill can be switched off. Then you notice things as far as someone in the middle of it, and it never changes.</summary>
    public static bool On = true;
    private static readonly Level Fixed = new() { Number = 3, Name = "", Range = 2.5f, NoticeTime = 0.6f, DimSight = 0.5f };

    private const int LastItems = 1100;
    private const float LastRange = 5f;

    /// <summary>Items looted in this save, counted by the game.</summary>
    public static float Looted => Math.Max(0f, StatsManager.GetValue(StatID.ItemsLooted));

    public static Level GetLevel(float items)
    {
        if (!On)
            return Fixed;
        Level found = Levels[0];
        foreach (Level level in Levels)
        {
            if (items >= level.Items)
                found = level;
        }
        return found;
    }

    public static Level? GetNext(Level level)
    {
        return level.Number < Levels.Length ? Levels[level.Number] : null;
    }

    /// <summary>Reach in meters. Every item counts a little, not only a new level.</summary>
    public static float GetRange(float items)
    {
        if (!On)
            return Fixed.Range;
        Level level = GetLevel(items);
        Level? next = GetNext(level);
        float progress = (items - level.Items) / ((next?.Items ?? LastItems) - level.Items);
        return level.Range + ((next?.Range ?? LastRange) - level.Range) * Mathf.Clamp01(progress);
    }

    public static string Describe(float items)
    {
        Level level = GetLevel(items);
        Level? next = GetNext(level);
        string progress = next != null ? $"{(int)items} of {next.Items} items" : $"{(int)items} items";
        return $"Scavenging {level.Number}: {level.Name} ({progress})";
    }
}

/// <summary>
/// Sums that are done for many things every frame. Unity's own versions are a call into the game each time, which
/// takes far longer than the sum itself.
/// </summary>
internal static class Calc
{
    public static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

    public static float Lerp(float from, float to, float share) => from + (to - from) * Clamp01(share);

    public static Color Paint(float r, float g, float b, float a)
    {
        Color made = default;
        made.r = r;
        made.g = g;
        made.b = b;
        made.a = a;
        return made;
    }

    public static Color Lerp(Color from, Color to, float share)
    {
        share = Clamp01(share);
        return Paint(from.r + (to.r - from.r) * share, from.g + (to.g - from.g) * share, from.b + (to.b - from.b) * share, from.a + (to.a - from.a) * share);
    }

    public static Vector3 Point(float x, float y, float z)
    {
        Vector3 made = default;
        made.x = x;
        made.y = y;
        made.z = z;
        return made;
    }

    public static Vector2 Point(float x, float y)
    {
        Vector2 made = default;
        made.x = x;
        made.y = y;
        return made;
    }
}

internal enum Rank { Plain, Common, Useful, Good, Rare, Legendary, Quest }

/// <summary>How rare an item is, the same tiers and colours as on the map. Quest items stand apart.</summary>
internal static class Rarity
{
    private static readonly Dictionary<string, Rank> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The bare tiers, 1 to 5, or 0 for notes, keys and the like.</summary>
    public static readonly Dictionary<string, int> Tiers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The key of each item's name in the game's texts, with its tier, in the order of the list.</summary>
    public static readonly List<(string Key, int Tier)> NameKeys = new();

    public static int Load()
    {
        using Stream? file = Assembly.GetExecutingAssembly().GetManifestResourceStream("rarity.tsv");
        if (file == null)
            return 0;
        using StreamReader reader = new(file);
        while (reader.ReadLine() is string line)
        {
            string[] p = line.Split('\t');
            if (p.Length < 2 || line[0] == '#' || !int.TryParse(p[1], out int tier))
                continue;
            Tiers[p[0]] = tier;
            if (tier > 0 && p.Length > 3 && p[3].Trim().Length > 0)
                NameKeys.Add((p[3].Trim(), tier));
            string special = p.Length > 2 ? p[2].Trim() : "";
            // notes and collectibles are nice to find, but only keys and quest items move a quest along
            Known[p[0]] = tier > 0 ? (Rank)Math.Clamp(tier, 1, 5) : special is "quest" or "key" ? Rank.Quest : Rank.Good;
        }
        return Known.Count;
    }

    public static Rank Of(GearItem item)
    {
        if (item.m_RequiredForMission || item.m_MissionObject != null)
            return Rank.Quest;
        string name = item.name ?? "";
        int end = name.IndexOf('(');
        return Known.TryGetValue((end > 0 ? name[..end] : name).Trim(), out Rank rank) ? rank : Rank.Plain;
    }

    /// <summary>The soft outline colours of the style guide, a little stronger than in the menus because they have to show against snow.</summary>
    public static Color ColorOf(Rank rank) => rank switch
    {
        Rank.Common => Calc.Paint(0.698f, 0.627f, 0.541f, 1f),
        Rank.Useful => Calc.Paint(0.596f, 0.737f, 0.506f, 1f),
        Rank.Good => Calc.Paint(0.475f, 0.675f, 0.843f, 1f),
        Rank.Rare => Calc.Paint(0.729f, 0.545f, 0.843f, 1f),
        Rank.Legendary => Calc.Paint(0.922f, 0.780f, 0.459f, 1f),
        Rank.Quest => Calc.Paint(0.686f, 0.906f, 0.784f, 1f),
        _ => Calc.Paint(0.92f, 0.9f, 0.86f, 1f),
    };
}

/// <summary>
/// Outlines items you haven't owned yet, close to you, as far as your Scavenging skill and the light allow, and
/// colours the names of items by their rarity.
/// Settings are in UserData/MelonPreferences.cfg.
/// </summary>
public sealed class ItemOutlinesMod : MelonMod
{
    private const int MostPerFrame = 150;
    private const float RoundTime = 0.25f;     // seconds to go once through all items, and through all containers
    private const float LookTime = 0.1f;       // seconds between two looks at the same nearby thing; the fading goes on every frame
    private const float WatchTime = 0.5f;      // what was under the crosshair is watched every frame for this long, since it may be taken
    private const float ForgetTime = 0.9f;
    private const float BodyHeight = 1.75f;
    private const float SenseRange = 1f;
    private const float SenseStrength = 0.06f;
    private const float NearStrength = 0.26f;
    private const float FocusStrength = 0.36f;
    private const float ContainerStrength = 0.2f;
    private const float FocusedContainerStrength = 0.27f;
    private const float ContainerRange = 0.6f;
    private const float QuestRange = 30f;      // quest items show from far away, whatever your skill
    private const float QuestStormRange = 9f;
    private const float QuestStrength = 0.42f;
    private const float LegendaryRange = 1.8f; // times the normal reach, and at least a room's length
    private const float LegendaryLeast = 5f;

    private MelonPreferences_Entry<bool> enabled = null!, itemColors = null!, moreSorts = null!, liftSunken = null!;
    private MelonPreferences_Entry<bool> skillsPage = null!, skill = null!, tileLines = null!, screenColors = null!, glows = null!;
    private MelonPreferences_Entry<float> brightness = null!;
    private MelonPreferences_Entry<float> rangeScale = null!;
    private MelonPreferences_Entry<KeyCode> toggleKey = null!;

    private readonly Dictionary<IntPtr, Spotted> near = new();
    private readonly List<IntPtr> toRelease = new();
    private readonly OutlinePainter painter = new();
    private readonly Dictionary<IntPtr, Rank> ranks = new();
    private float nextForget;
    private IntPtr focused;
    private float testUntil = -1f;
    private float daylight;
    private int scanIndex;
    private int containerIndex;
    private float nextRefresh;
    private float items = -1f;
    private float nextCount;
    private float nextNote;
    private int notesLeft; // the on and off key asks for a few
    private readonly Dictionary<IntPtr, Spotted> measured = new();
    private readonly Stopwatch clock = new();
    private Conditions conditions;
    private float time, step;                  // of this frame
    private float nextConditions, lastDaylight;
    private IntPtr lastUnder, lastTarget;
    private int looks;
    private double costTotal, costMost;
    private int costFrames, costReports;
    private bool stopped;
    private bool empty = true; // nothing to do in this frame, such as in a menu

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("ItemOutlinesStory", "Scavenging");
        enabled = category.CreateEntry("Enabled", true);
        brightness = category.CreateEntry("Brightness", 1f);
        rangeScale = category.CreateEntry("RangeScale", 1f);
        toggleKey = category.CreateEntry("OnOffKey", KeyCode.End);
        itemColors = category.CreateEntry("ItemColors", true, description: "Colour item names by their rarity and mark the tiles in the backpack and storage");
        LoggerInstance.Msg($"{Rarity.Load()} items with a rarity.");
        TierColors.Log = LoggerInstance.Error;
        TierColors.Init(Rarity.Tiers);
        ScreenNames.Init(Rarity.NameKeys, LoggerInstance);
        SkillsPage.Init(HarmonyInstance, LoggerInstance);
        tileLines = category.CreateEntry("TileLines", true, "Rarity lines on tiles", "Show a thin line in the rarity colour on each item tile in the backpack and storage [live]");
        screenColors = category.CreateEntry("ItemColorsOnScreens", true, "Rarity colours on other screens", "Colour item names by their rarity on the crafting, repair, cooking and similar screens [live]");
        skill = category.CreateEntry("ScavengingSkill", true, "Scavenging skill", "Notice items from further away the more you loot; when off, you notice them at one fixed distance [live]");
        skillsPage = category.CreateEntry("SkillsPage", true, "Skills page", "Add a Skills button to the status screen that opens a page with your skills and what they give you [live]");
        glows = category.CreateEntry("Glows", true, "Glow on special items", "Add a soft glow to the outline of legendary items, quest items and keys [live]");
        liftSunken = category.CreateEntry("LiftSunkenItems", true, description: "Lift loose items that are stuck under the ground onto it when you come near [live]");
        Sunken.Init(LoggerInstance);
        moreSorts = category.CreateEntry("MoreSorts", true, description: "More ways to sort the backpack and storage: rarity, calories, calories per kg, eat first [live]");
        Sorts.Init(HarmonyInstance, LoggerInstance);
    }

    /// <summary>After the game has set its own colours for this frame. Each part stops by itself if it has a problem.</summary>
    public override void OnLateUpdate()
    {
        clock.Start();
        Sorts.Tick(moreSorts.Value);
        Sunken.On = liftSunken.Value;
        TierColors.Enabled = itemColors.Value;
        TierColors.TileLines = tileLines.Value;
        TierColors.OtherScreens = screenColors.Value;
        TierColors.Tick();
        Scavenging.On = skill.Value;
        SkillsPage.On = skillsPage.Value;
        OutlinePainter.Glows = glows.Value;
        SkillsPage.Watch();
        clock.Stop();
        NoteCost();
    }

    public override void OnUpdate()
    {
        clock.Restart();
        Work();
        clock.Stop();
    }

    /// <summary>Write down now and then how long this mod takes for each picture of the game, so lag can be found without guessing.</summary>
    private void NoteCost()
    {
        if (empty || costReports >= 8)
            return;
        double cost = clock.Elapsed.TotalMilliseconds;
        costTotal += cost;
        costMost = Math.Max(costMost, cost);
        if (++costFrames < 10000)
            return;
        costReports++;
        LoggerInstance.Msg($"Time used: {costTotal / costFrames:0.000} ms a frame, {costMost:0.0} ms at most, {painter.Rebuilds} drawings and {GearManager.m_Gear?.Count ?? 0} items in {costFrames} frames. Light: {painter.Meter.Way}.");
        costTotal = costMost = 0;
        costFrames = painter.Rebuilds = 0;
    }

    private void Work()
    {
        empty = true;
        if (stopped)
            return;

        try
        {
            time = Time.unscaledTime;
            step = Time.deltaTime;
            bool playing = GameManager.m_Instance != null && !GameManager.IsMainMenuActive();
            if (!playing)
                items = -1f; // another save may follow

            // the outlines key works in the world only, not in menus such as the one where the key is chosen
            bool keyDown = playing && toggleKey.Value != KeyCode.None && Input.GetKeyDown(toggleKey.Value)
                && !InterfaceManager.IsOverlayActiveCached() && !GameManager.m_IsPaused;
            if (keyDown && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
            {
                // to see whether drawing works at all, without waiting for a new item in good light
                testUntil = Time.unscaledTime + 10f;
                enabled.Value = true;
                near.Clear();
                notesLeft = Math.Max(notesLeft, 3);
                nextNote = Time.unscaledTime + 2.5f;
                HUDMessage.AddMessage("Outline test: everything near you, for 10 seconds", false, false);
            }
            else if (keyDown)
            {
                enabled.Value = !enabled.Value;
                HUDMessage.AddMessage(enabled.Value ? "Outlines on. " + Scavenging.Describe(Math.Max(0f, items)) : "Outlines off", false, false);
                notesLeft = Math.Max(notesLeft, 3); // pressing the key also writes down what's around, to help find problems
                nextNote = 0f;
            }

            Camera? camera = playing ? GetWorldCamera() : null;
            PlayerManager? playerManager = playing ? GameManager.GetPlayerManagerComponent() : null;
            bool busy = camera == null || playerManager == null || InterfaceManager.IsOverlayActiveCached()
                || playerManager.IsInPlacementMode() || playerManager.IsInspectModeActive();
            if (!busy)
                UpdateSkill();

            if (busy || !enabled.Value)
            {
                near.Clear();
                measured.Clear();
                focused = lastUnder = lastTarget = IntPtr.Zero;
                nextConditions = 0f;
                painter.Clear();
                return;
            }

            Scavenging.Level level = Scavenging.GetLevel(items);
            empty = false;
            if (time >= nextConditions || time < testUntil)
            {
                nextConditions = time + LookTime;
                conditions = GetConditions(level, playerManager!);
            }
            Conditions now = conditions;
            Vector3 eyes = camera!.transform.position;
            FindNearItems(eyes, now);
            FindNearContainers(eyes, now);
            UpdateFocus(playerManager!);
            bool changed = UpdateAttention(eyes, now, level);

            // refresh now and then too, since the game can switch parts of an item on and off
            if (time >= nextRefresh)
                changed = true;
            if (changed)
                nextRefresh = time + 0.25f;

            painter.Paint(camera, near.Values, changed);
            TakeNotes(camera, eyes, now);
        }
        catch (Exception ex)
        {
            // stop until the next launch, so a problem can't repeat every frame
            stopped = true;
            LoggerInstance.Error($"Stopped until the next launch after an unexpected problem: {ex}");
            try
            {
                painter.Clear();
            }
            catch (Exception cleanupError)
            {
                LoggerInstance.Error($"Couldn't clean up: {cleanupError.Message}");
            }
        }
    }

    /// <summary>The camera that draws the world. The game draws its hands and its effects with other ones.</summary>
    private static Camera? GetWorldCamera()
    {
        CameraGlobalRT? cameras = GameManager.GetCameraGlobalRT();
        Camera? world = cameras != null ? cameras.m_WorldCamera : null;
        return world != null ? world : GameManager.GetMainCamera();
    }


    /*
    ** The skill
    */
    private void UpdateSkill()
    {
        if (items >= 0f && time < nextCount)
            return;

        nextCount = time + 0.5f;
        float before = items;
        items = Scavenging.Looted;
        if (!Scavenging.On)
            return; // no skill, so nothing to tell
        if (before < 0f || items < before)
        {
            // a save was just loaded
            string status = Scavenging.Describe(items);
            if (items > 0f)
            {
                LoggerInstance.Msg($"{status}, reach {Scavenging.GetRange(items):0.0} m.");
                HUDMessage.AddMessage(status, false, false);
            }
            return;
        }

        Scavenging.Level level = Scavenging.GetLevel(items);
        if (level.Number > Scavenging.GetLevel(before).Number)
        {
            LoggerInstance.Msg($"Level up: {Scavenging.Describe(items)}.");
            ShowLevelUp(level);
        }
    }

    /// <summary>
    /// Show the game's own skill popup. The game doesn't let its skills use it in Story, so fill it in directly,
    /// in the same way as the game does it in Survival.
    /// </summary>
    private void ShowLevelUp(Scavenging.Level level)
    {
        try
        {
            SkillNotify? notify = GameManager.GetSkillNotify();
            if (notify != null && InterfaceManager.TryGetPanel(out Panel_HUD hud) && hud != null)
            {
                hud.m_SkillLevelUpHeader.text = "Scavenging: " + level.Name;
                hud.m_SkillLevelUpFooter.text = level.Perk;
                hud.m_SkillLevelUpLabel.text = level.Number.ToString();
                notify.m_SkillLevelUpElapsedDisplayTimeSeconds = 0f;
                notify.m_SkillLevelUpDisplayTimeGate = Time.time + notify.m_SkillLevelUpDelaySeconds;
                notify.m_SkillLevelUpPending = true;
                return;
            }
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning($"The skill popup didn't work, using a message: {ex.Message}");
        }
        HUDMessage.AddMessage($"Scavenging {level.Number}: {level.Name}. {level.Perk}", false, false);
    }


    /*
    ** What you can notice right now
    */
    private struct Conditions
    {
        public float Range;
        /// <summary>The same for containers.</summary>
        public float ContainerRange;
        /// <summary>Items this close are sensed even without light. 0 if you can't do that.</summary>
        public float Sense;
        public bool Storm;
        /// <summary>Show everything, whatever the skill, the light, the weather and the owner.</summary>
        public bool Test;
    }

    private Conditions GetConditions(Scavenging.Level level, PlayerManager player)
    {
        UpdateDaylight();
        if (Time.unscaledTime < testUntil)
            return new Conditions { Range = 4f, ContainerRange = 4f, Test = true };

        Conditions now = new() { Range = Scavenging.GetRange(items) * rangeScale.Value };
        if (level.Number >= 5)
            now.Sense = SenseRange;

        // only the worst of these counts, or almost nothing would be left
        float hurdle = level.Number < 3 && player.PlayerIsSprinting() ? 0.5f : 1f;
        Weather? weather = GameManager.GetWeatherComponent();
        if (weather != null && !weather.IsIndoorEnvironment())
        {
            now.Storm = weather.IsBlizzard() || weather.IsDenseFog();
            if (level.Number < 4 && (weather.IsFoggy() || weather.IsHeavySnow()))
                hurdle = 0.5f;
        }

        now.Range *= hurdle;
        if (level.Number >= 2 && player.PlayerIsCrouched())
            now.Range *= 1.4f;
        if (now.Storm)
            now.Range = now.Sense;
        now.ContainerRange = now.Range * (level.Number >= 5 ? 1f : ContainerRange);
        return now;
    }

    /// <summary>By day you can make things out in a room that would be too dark at night.</summary>
    private void UpdateDaylight()
    {
        TimeOfDay? clock = GameManager.GetTimeOfDayComponent();
        if (clock == null)
            return;
        float target = clock.IsDay() ? 1f : clock.IsDawn() || clock.IsDusk() ? 0.5f : 0f;
        float most = Math.Min(Time.time - lastDaylight, 1f) * 0.5f;
        lastDaylight = Time.time;
        daylight += Math.Clamp(target - daylight, -most, most);
    }

    /// <summary>Distance to the body rather than the eyes, so the floor isn't further away than a shelf.</summary>
    private static float GetDistance(Vector3 eyes, Vector3 low, Vector3 high)
    {
        float x = Math.Max(0f, Math.Max(low.x - eyes.x, eyes.x - high.x));
        float z = Math.Max(0f, Math.Max(low.z - eyes.z, eyes.z - high.z));
        float y = Math.Max(0f, Math.Max(low.y - eyes.y, eyes.y - BodyHeight - high.y));
        return MathF.Sqrt(x * x + y * y + z * z);
    }

    private static float GetDistance(Vector3 eyes, Component thing)
    {
        Vector3 position = thing.transform.position;
        return GetDistance(eyes, position, position);
    }

    /// <summary>Remembered for a while, since many items are looked at every frame.</summary>
    private Rank RankOf(GearItem item)
    {
        if (time >= nextForget)
        {
            nextForget = time + 8f;
            ranks.Clear();
            measured.Clear();
        }
        if (!ranks.TryGetValue(item.Pointer, out Rank rank))
            ranks[item.Pointer] = rank = Rarity.Of(item);
        return rank;
    }

    /// <summary>How far away an item can be noticed. Better things catch the eye sooner.</summary>
    private float GetReach(Rank rank, Conditions now)
    {
        if (now.Test)
            return now.Range;
        if (rank == Rank.Quest)
            return now.Storm ? QuestStormRange : QuestRange;
        if (now.Storm)
            return now.Range;
        if (rank == Rank.Legendary)
            return Math.Max(LegendaryLeast, now.Range * LegendaryRange);
        return rank == Rank.Rare && Scavenging.GetLevel(items).Number >= 4 ? now.Range * 1.3f : now.Range;
    }

    /// <summary>How many of them to look at in this frame, so that all of them had their turn after a moment.</summary>
    private static int GetShare(int count)
    {
        return Math.Min(Math.Min(count, MostPerFrame), (int)(count * Time.unscaledDeltaTime / RoundTime) + 1);
    }

    private void FindNearItems(Vector3 eyes, Conditions now)
    {
        var all = GearManager.m_Gear;
        int count = all?.Count ?? 0;
        for (int i = GetShare(count); i > 0; i--)
        {
            if (scanIndex >= count)
                scanIndex = 0;

            GearItem? item = all![scanIndex++];
            if (item == null || near.ContainsKey(item.Pointer) || !(now.Test ? IsLoose(item) : IsWorthNoticing(item)))
                continue;
            float distance = GetDistance(eyes, item);
            if (distance > QuestRange && !now.Test)
                continue;
            if (distance <= now.Range || distance <= GetReach(RankOf(item), now))
                near[item.Pointer] = new Spotted(item);
        }
    }

    private void FindNearContainers(Vector3 eyes, Conditions now)
    {
        var all = ContainerManager.m_Containers;
        int count = all?.Count ?? 0;
        for (int i = GetShare(count); i > 0; i--)
        {
            if (containerIndex >= count)
                containerIndex = 0;

            Container? container = all![containerIndex++];
            if (container == null || near.ContainsKey(container.Pointer) || GetDistance(eyes, container) > now.ContainerRange + 2f
                || !(now.Test ? container.gameObject.activeInHierarchy : IsWorthNoticing(container)))
                continue;

            // the exact distance to its surface takes longer to find out, so remember its size for a while
            if (!measured.TryGetValue(container.Pointer, out Spotted? spotted) || !spotted.Exists)
                measured[container.Pointer] = spotted = new Spotted(container);
            if (spotted.Renderers.Count > 0 && GetDistance(eyes, spotted.Low, spotted.High) <= now.ContainerRange)
            {
                near[container.Pointer] = spotted;
                measured.Remove(container.Pointer);
            }
        }
    }

    /// <summary>Loose items you never had. Whatever you placed, dropped or already looted stays plain.</summary>
    private static bool IsWorthNoticing(GearItem item)
    {
        if (!IsLoose(item))
            return false;
        if (item.m_HasBeenOwnedByPlayer || item.m_ItemLooted)
            return false;
        return item.m_Bed == null || item.m_Bed.GetState() != BedRollState.Placed;
    }

    /// <summary>
    /// Lying around and free to take. The story has things that are only there to look at, such as the leather on the
    /// workbench in the trapper's cabin: the game marks them, and may take the mark off later.
    /// </summary>
    private static bool IsLoose(GearItem item)
    {
        return !item.m_NonInteractive && !item.m_InPlayerInventory && !item.m_InsideContainer && item.gameObject.activeInHierarchy;
    }

    /// <summary>Containers you haven't looked into, except ones you built and ones that never open.</summary>
    private static bool IsWorthNoticing(Container container)
    {
        return container.gameObject.activeInHierarchy && !container.IsInspected() && !container.CanNeverBeOpened() && container.m_RockCache == null
            && !container.name.Contains("InaccessibleGear"); // the lost and found box
    }

    private static bool IsStillThere(Spotted spotted, Conditions now)
    {
        if (spotted.Item != null)
            return now.Test ? IsLoose(spotted.Item) : IsWorthNoticing(spotted.Item);
        return now.Test ? spotted.Container!.gameObject.activeInHierarchy : IsWorthNoticing(spotted.Container!);
    }

    /// <summary>Where a nearby thing is and how much light falls on it.</summary>
    private void Look(Spotted spotted, Vector3 eyes, Conditions now)
    {
        spotted.UpdateBounds();
        if (!now.Test && time >= spotted.NextGroundCheck)
            spotted.NextGroundCheck = Sunken.Check(spotted) ? float.MaxValue : time + 3f; // again later if something was in the way
        spotted.Distance = spotted.Item != null ? GetDistance(eyes, spotted.Item) : GetDistance(eyes, spotted.Low, spotted.High);
        spotted.InReach = spotted.Distance <= (spotted.Item != null ? GetReach(spotted.Rank, now) : now.ContainerRange) * (spotted.Attention > 0f ? 1.1f : 1f);
        if (!painter.Meter.TryMeasure(spotted.Low, spotted.High, out float light, out Color color))
            return;
        spotted.LightGoal = light;
        spotted.LightColorGoal = color;
        if (spotted.Measured)
            return;
        spotted.Light = light;
        spotted.LightColor = color;
        spotted.Measured = true;
    }

    /// <summary>Let outlines come and go softly. Returns whether other things than before need an outline.</summary>
    private bool UpdateAttention(Vector3 eyes, Conditions now, Scavenging.Level level)
    {
        bool changed = false;
        foreach ((IntPtr key, Spotted spotted) in near)
        {
            bool isFocused = key == focused;
            if (isFocused)
                spotted.WatchUntil = time + WatchTime;
            bool look = time >= spotted.NextLook;
            if (!spotted.Exists || ((look || time < spotted.WatchUntil) && !IsStillThere(spotted, now)))
            {
                toRelease.Add(key);
                changed = true;
                continue;
            }

            if (look)
            {
                spotted.NextLook = time + LookTime * (0.8f + 0.1f * (looks++ % 5)); // not all in the same frame
                Look(spotted, eyes, now);
            }

            float distance = spotted.Distance;
            spotted.Attention = Calc.Clamp01(spotted.Attention + (spotted.InReach ? step / (spotted.Rank == Rank.Quest ? 0.5f : level.NoticeTime) : -step / ForgetTime));
            if (spotted.Attention <= 0f && !spotted.InReach && spotted.Strength <= 0.01f)
            {
                toRelease.Add(key);
                changed = true;
                continue;
            }

            // the light on it, following changes softly
            if (spotted.Measured)
            {
                float pace = Calc.Clamp01(step * 1.5f);
                spotted.Light += (spotted.LightGoal - spotted.Light) * pace;
                spotted.LightColor = Calc.Lerp(spotted.LightColor, spotted.LightColorGoal, pace);
            }

            float most = spotted.Item != null ? (isFocused ? FocusStrength : NearStrength) : isFocused ? FocusedContainerStrength : ContainerStrength;
            float strength = spotted.Measured && !now.Storm ? most * GetVisibility(spotted.Light, level.DimSight, daylight) : 0f;
            if (spotted.Rank == Rank.Quest)
            {
                // a light of its own, softer from far away and gentle in the dark
                float far = Calc.Lerp(1f, 0.78f, (distance - 5f) / (QuestRange - 5f));
                strength = Math.Max(strength, QuestStrength * far * (now.Storm ? 0.6f : 0.6f + 0.4f * GetVisibility(spotted.Light, 1f, daylight)));
            }
            else if (spotted.Rank == Rank.Legendary && !now.Storm)
                strength = Math.Max(strength, most * 0.45f); // it glints even in poor light
            if (distance <= now.Sense)
                strength = Math.Max(strength, SenseStrength);
            if (now.Test)
                strength = most;
            strength *= spotted.Attention * brightness.Value;

            changed |= isFocused != spotted.Focused;
            if (Math.Abs(strength - spotted.Strength) > 0.004f)
                spotted.Strength = Calc.Lerp(spotted.Strength, strength, step * 5f); // never a jump
            spotted.Focused = isFocused;
            spotted.Tint = GetTint(spotted, level);
        }

        foreach (IntPtr key in toRelease)
            near.Remove(key);
        toRelease.Clear();
        return changed;
    }

    /// <summary>
    /// How strong an outline may be, 0 to 1, from the brightness of the picture around it (1 is white).
    /// Measured in the game: rooms at night are 0 to 0.02, rooms by day 0.03 to 0.08, and a match nearby gives 0.3.
    /// </summary>
    private static float GetVisibility(float light, float dimSight, float daylight)
    {
        float dark = Calc.Lerp(Calc.Lerp(0.03f, 0.015f, dimSight), 0.006f, daylight);
        float clear = Calc.Lerp(Calc.Lerp(0.1f, 0.05f, dimSight), 0.03f, daylight);
        float t = Calc.Clamp01((light - dark) / (clear - dark));

        // softer lines in weak light, so they don't stand out more than in good light
        return t * t * (3f - 2f * t) * (0.55f + 0.45f * Calc.Clamp01(light / 0.3f));
    }

    /// <summary>The colour of the item's rarity, taking on a little of the light around it. Containers stay a dull white.</summary>
    private static Color GetTint(Spotted spotted, Scavenging.Level level)
    {
        Color plain = Calc.Lerp(Calc.Paint(0.92f, 0.9f, 0.86f, 1f), spotted.LightColor, 0.35f);
        if (spotted.Item == null || spotted.Rank == Rank.Plain)
            return plain;
        return Calc.Lerp(plain, Rarity.ColorOf(spotted.Rank), 0.97f);
    }

    private void UpdateFocus(PlayerManager player)
    {
        focused = IntPtr.Zero;
        GameObject? under = player.m_InteractiveObjectUnderCrosshair;
        if (under == null)
        {
            lastUnder = IntPtr.Zero;
            return;
        }
        if (under.Pointer != lastUnder)
        {
            lastUnder = under.Pointer;
            lastTarget = FindTarget(under);
        }
        if (lastTarget != IntPtr.Zero && near.ContainsKey(lastTarget))
            focused = lastTarget;
    }

    private static IntPtr FindTarget(GameObject under)
    {
        GearItem? item = under.GetComponentInParent<GearItem>();
        Container? container = item == null ? under.GetComponentInParent<Container>() : null;
        return item != null ? item.Pointer : container != null ? container.Pointer : IntPtr.Zero;
    }


    /*
    ** Notes to find problems with
    */
    /// <summary>
    /// Write a few lines to the log about what is around and why it does or doesn't have an outline, and once save a
    /// picture of the game next to the settings, so a problem can be found without guessing.
    /// </summary>
    private void TakeNotes(Camera camera, Vector3 eyes, Conditions now)
    {
        if (notesLeft <= 0 || Time.unscaledTime < nextNote)
            return;
        nextNote = Time.unscaledTime + 2f;

        GearItem? closest = null;
        float best = 3f;
        var all = GearManager.m_Gear;
        for (int i = 0; i < (all?.Count ?? 0); i++)
        {
            GearItem? item = all![i];
            if (item == null || item.m_InPlayerInventory || item.m_InsideContainer || !item.gameObject.activeInHierarchy)
                continue;
            float distance = GetDistance(eyes, item);
            if (distance < best)
            {
                best = distance;
                closest = item;
            }
        }
        if (closest == null)
            return;

        nextNote = Time.unscaledTime + 12f;
        notesLeft--;
        string state = near.TryGetValue(closest.Pointer, out Spotted? spotted)
            ? $"attention {spotted.Attention:0.00}, light {(spotted.Measured ? spotted.Light.ToString("0.000") : "unknown")}, strength {spotted.Strength:0.000}, {spotted.Renderers.Count} part(s)"
            : IsWorthNoticing(closest) ? "out of reach" : $"yours (owned {closest.m_HasBeenOwnedByPlayer}, looted {closest.m_ItemLooted}, had {closest.m_BeenInPlayerInventory})";
        int containers = 0;
        foreach (Spotted other in near.Values)
            containers += other.Container != null ? 1 : 0;
        LoggerInstance.Msg($"Closest item: {closest.name}, {best:0.0} m, reach {now.Range:0.0} m, {state}. {near.Count - containers} items and {containers} containers spotted, daylight {daylight:0.0}, {painter.PartsDrawn} part(s) drawn, picture brightness {painter.Meter.Average:0.000}.");

    }
}

/// <summary>An item or container near the player, and how well it is noticed.</summary>
internal sealed class Spotted
{
    public readonly GearItem? Item;
    public readonly Container? Container;
    public readonly List<Renderer> Renderers = new();
    public readonly Rank Rank;
    public Vector3 Low, High, Center;
    public float NextLook, WatchUntil;
    public bool InReach;
    /// <summary>When to look whether it is stuck under the ground; never again once that is settled.</summary>
    public float NextGroundCheck;
    /// <summary>Strong enough to be in the last drawing.</summary>
    public bool Drawn;
    public float Distance;
    public float Attention;
    public bool Focused;
    public bool Measured;
    public float Light;
    public Color LightColor = Calc.Paint(1f, 1f, 1f, 1f);
    public float LightGoal;
    public Color LightColorGoal;
    public float Strength;
    public Color Tint;

    public bool Exists => Item != null || Container != null;

    public Spotted(GearItem item)
    {
        Item = item;
        Rank = Rarity.Of(item);
        FindRenderers(item.gameObject);
    }

    public Spotted(Container container)
    {
        Container = container;
        FindRenderers(container.gameObject);
    }

    private void FindRenderers(GameObject thing)
    {
        foreach (Renderer renderer in thing.GetComponentsInChildren<Renderer>(false))
        {
            if (renderer != null && (renderer.TryCast<MeshRenderer>() != null || renderer.TryCast<SkinnedMeshRenderer>() != null))
                Renderers.Add(renderer); // skip smoke, sparks and similar
        }
        UpdateBounds();
    }

    public void UpdateBounds()
    {
        bool first = true;
        foreach (Renderer renderer in Renderers)
        {
            if (renderer == null || !renderer.enabled)
                continue;
            Bounds bounds = renderer.bounds;
            Vector3 center = bounds.m_Center, half = bounds.m_Extents;
            if (first)
                Low = High = center;
            Low = Calc.Point(Math.Min(Low.x, center.x - half.x), Math.Min(Low.y, center.y - half.y), Math.Min(Low.z, center.z - half.z));
            High = Calc.Point(Math.Max(High.x, center.x + half.x), Math.Max(High.y, center.y + half.y), Math.Max(High.z, center.z + half.z));
            first = false;
        }
        if (first)
        {
            Vector3 position = Item != null ? Item.transform.position : Container!.transform.position;
            Low = Calc.Point(position.x - 0.05f, position.y - 0.05f, position.z - 0.05f);
            High = Calc.Point(position.x + 0.05f, position.y + 0.05f, position.z + 0.05f);
        }
        Center = Calc.Point((Low.x + High.x) / 2f, (Low.y + High.y) / 2f, (Low.z + High.z) / 2f);
    }

    /// <summary>What to draw to get its shape. Finding this out takes a while, so it is only done again after a second.</summary>
    public List<Part> GetParts(string marking)
    {
        if (Time.unscaledTime < nextParts)
            return parts;
        nextParts = Time.unscaledTime + 1f;
        parts.Clear();
        foreach (Renderer renderer in Renderers)
        {
            if (renderer == null)
                continue;
            var materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material? material = materials[i];
                int pass = material != null ? material.FindPass(marking) : -1;
                if (pass >= 0)
                    parts.Add(new Part { Renderer = renderer, Material = material!, Index = i, Pass = pass });
            }
        }
        return parts;
    }

    public sealed class Part
    {
        public Renderer Renderer = null!;
        public Material Material = null!;
        public int Index, Pass;
    }

    private readonly List<Part> parts = new();
    private float nextParts;
}

/// <summary>
/// Measures how bright the game's picture is around an item. Several times a second it looks at a tiny copy of the
/// picture, made before the outlines are drawn.
/// </summary>
internal sealed class LightMeter
{
    private const int Width = 80;
    private const int Height = 45;
    private const float Interval = 0.3f;

    private RenderTexture? picture;
    private Texture2D? copy;
    private Color32[]? pixels;
    private Camera? camera;
    private float nextRead;
    private int waitFrames;

    // Reading the picture right away makes the game wait until the graphics card has finished. Asking for it and
    // fetching it a few frames later doesn't. The first answers are compared with the direct way before they are used.
    private enum Fetch { Direct, Compare, Later, LaterFlipped }

    private const int Bytes = Width * Height * 4;
    private Fetch fetch = Fetch.Compare;
    private int doubts;
    private bool asked;
    private AsyncGPUReadbackRequest request;
    private byte[]? answer;

    /// <summary>How the picture is read, for the log.</summary>
    public string Way => fetch.ToString();

    /// <summary>Brightness of the whole picture, 0 to 1.</summary>
    public float Average { get; private set; }

    public RenderTexture Picture
    {
        get
        {
            if (picture == null)
            {
                picture = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { hideFlags = HideFlags.HideAndDontSave };
                picture.Create();
            }
            return picture;
        }
    }

    /// <summary>Forget the last picture, because nothing was drawn for a while.</summary>
    public void Reset()
    {
        pixels = null;
        asked = false;
        waitFrames = 3;
    }

    /// <summary>Call every frame while the tiny copy is being made.</summary>
    public void Update(Camera from)
    {
        camera = from;
        if (waitFrames > 0)
        {
            waitFrames--;
            return;
        }
        if (asked)
            TakeAnswer();
        if (asked || Time.unscaledTime < nextRead)
            return;
        nextRead = Time.unscaledTime + Interval;

        if (fetch is Fetch.Direct or Fetch.Compare)
            ReadNow();
        if (fetch != Fetch.Direct)
            Ask();
    }

    private void ReadNow()
    {
        if (copy == null)
            copy = new Texture2D(Width, Height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        RenderTexture previous = RenderTexture.active;
        try
        {
            RenderTexture.active = Picture;
            copy.ReadPixels(new Rect(0f, 0f, Width, Height), 0, 0);
            pixels = copy.GetPixels32();
        }
        finally
        {
            RenderTexture.active = previous;
        }
        UpdateAverage();
    }

    private unsafe void Ask()
    {
        try
        {
            request = AsyncGPUReadback.Request_Internal_Texture_2(Picture, 0, GraphicsFormat.R8G8B8A8_UNorm, null);
            asked = true;
        }
        catch (Exception)
        {
            fetch = Fetch.Direct; // this version of the game can't do it
        }
    }

    private void TakeAnswer()
    {
        AsyncGPUReadbackRequest given = request;
        try
        {
            if (!given.IsDone())
                return;
            asked = false;
            IntPtr data = given.HasError() || given.GetLayerDataSize() != Bytes ? IntPtr.Zero : given.GetDataRaw(0);
            if (data == IntPtr.Zero)
            {
                Doubt();
                return;
            }
            answer ??= new byte[Bytes];
            Marshal.Copy(data, answer, 0, Bytes);
        }
        catch (Exception)
        {
            asked = false;
            fetch = Fetch.Direct;
            return;
        }

        if (fetch == Fetch.Compare)
        {
            float same = Compare(false), flipped = Compare(true);
            if (Math.Min(same, flipped) > 3f || Math.Abs(same - flipped) < 2f)
                Doubt(); // wrong, or too plain a picture to tell
            else
                fetch = same < flipped ? Fetch.Later : Fetch.LaterFlipped;
            return;
        }

        doubts = 0;
        pixels ??= new Color32[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            int from = (fetch == Fetch.LaterFlipped ? Height - 1 - y : y) * Width * 4;
            for (int x = 0; x < Width; x++, from += 4)
            {
                Color32 pixel = default;
                pixel.r = answer[from];
                pixel.g = answer[from + 1];
                pixel.b = answer[from + 2];
                pixel.a = answer[from + 3];
                pixels[y * Width + x] = pixel;
            }
        }
        UpdateAverage();
    }

    /// <summary>After too many answers that are no use, stay with the direct way.</summary>
    private void Doubt()
    {
        if (++doubts >= 20)
            fetch = Fetch.Direct;
    }

    /// <summary>How far the answer is from the picture that was read directly at the same moment, 0 to 255.</summary>
    private float Compare(bool flipped)
    {
        if (pixels == null)
            return 255f;
        long total = 0;
        for (int y = 0; y < Height; y++)
        {
            int from = (flipped ? Height - 1 - y : y) * Width * 4;
            for (int x = 0; x < Width; x++, from += 4)
            {
                Color32 pixel = pixels[y * Width + x];
                total += Math.Abs(pixel.r - answer![from]) + Math.Abs(pixel.g - answer[from + 1]) + Math.Abs(pixel.b - answer[from + 2]);
            }
        }
        return total / (Width * Height * 3f);
    }

    private void UpdateAverage()
    {
        float total = 0f;
        foreach (Color32 pixel in pixels!)
            total += GetBrightness(pixel);
        Average = total / pixels.Length;
    }

    private static float GetBrightness(Color32 pixel)
    {
        // between how bright it looks and its strongest color, so red firelight counts as light too
        float strongest = Math.Max(pixel.r, Math.Max(pixel.g, pixel.b));
        return (strongest * 0.5f + (pixel.r * 0.3f + pixel.g * 0.59f + pixel.b * 0.11f) * 0.5f) / 255f;
    }

    /// <summary>Get the brightness and the color of the light at an object. Returns false if it isn't on the screen.</summary>
    public bool TryMeasure(Vector3 low, Vector3 high, out float light, out Color color)
    {
        light = 0f;
        color = Calc.Paint(1f, 1f, 1f, 1f);
        if (pixels == null || camera == null)
            return false;

        float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = Calc.Point((i & 1) == 0 ? low.x : high.x, (i & 2) == 0 ? low.y : high.y, (i & 4) == 0 ? low.z : high.z);
            Vector3 point = camera.WorldToViewportPoint(corner);
            if (point.z <= 0.01f)
                continue;
            left = Math.Min(left, point.x);
            right = Math.Max(right, point.x);
            bottom = Math.Min(bottom, point.y);
            top = Math.Max(top, point.y);
        }
        if (left > right || right < 0f || left > 1f || top < 0f || bottom > 1f)
            return false;

        // one step wider than the object, because what it stands on tells more about the light than a dark object does
        int x0 = Math.Clamp((int)(left * Width) - 1, 0, Width - 1), x1 = Math.Clamp((int)(right * Width) + 1, 0, Width - 1);
        int y0 = Math.Clamp((int)(bottom * Height) - 1, 0, Height - 1), y1 = Math.Clamp((int)(top * Height) + 1, 0, Height - 1);
        float total = 0f, brightest = 0f, r = 0f, g = 0f, b = 0f;
        int count = 0;
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                Color32 pixel = pixels[y * Width + x];
                float value = GetBrightness(pixel);
                total += value;
                brightest = Math.Max(brightest, value);
                r += pixel.r;
                g += pixel.g;
                b += pixel.b;
                count++;
            }
        }
        light = total / count * 0.7f + brightest * 0.3f;
        float strongest = Math.Max(r, Math.Max(g, b));
        if (strongest > 0f)
            color = Calc.Paint(r / strongest, g / strongest, b / strongest, 1f);
        return true;
    }
}

/// <summary>
/// Draws the outlines with shaders the game already has.
/// Each item is drawn with its own material into a separate picture, which gives its visible shape. That shape is
/// made slightly bigger, the original is cut out of it, and the rim that is left is added to the game's picture.
/// The rim is a thin, soft line with a fine, faint grain like wax crayon on paper. It has to stay calm: no holes, no
/// loose specks, no hard steps along the edge, and the grain slides along with what you look at without ever jumping.
/// A faint dark edge keeps it readable on snow.
/// Everything has to happen in one command buffer: this version of Unity throws temporary pictures away at the end
/// of each command buffer, so they can't be handed over to a later one.
/// </summary>
internal sealed class OutlinePainter
{
    private const string MarkingPass = "DEFERRED";
    private const CameraEvent DrawEvent = CameraEvent.AfterForwardAlpha;
    private const int BlurDown = 1;
    private const int BlurAcross = 2;
    private const int MostGroups = 7;

    // a third of the reach of the line, and of the dark edge around it, in crayon pixels
    private static readonly (float line, float edge)[] Widths = { (0.75f, 1.05f), (0.9f, 1.25f) }; // far away, near
    private const float FarAway = 5f;
    private const float Faintest = 0.004f;
    private const float Fade = 6f;       // how quickly the line gets solid towards the item; a high number gives hard steps
    private const float Wax = 1.5f;      // the grain takes away a little of the line
    private const float PlainWax = 1.05f;
    private const float DarkEdge = 0.16f;
    private const float SortTime = 0.05f; // seconds between two drawings when things in one group fade differently

    // the halo is made at a quarter of the size: first the shape grows a little, so small things far away still get
    // one, then it fades out softly
    private const float HaloGrow = 0.55f;
    private const float HaloSoft = 1.5f;

    private sealed class Group
    {
        public readonly List<Spotted> Members = new();
        public float Strength;
        public float Spread; // how far its things were apart when they were sorted
        public Color Tint;
        public bool Focused;
        public Rank Rank;
        public int Width => Members.Average(m => m.Distance) > FarAway ? 0 : 1;
        public Material Tone = null!, Edge = null!;
        public Glow? Glow;
        public Rank Halo; // Legendary or Quest: these glow, the others only have a line
    }

    /// <summary>A halo that changes with time. The drawing steps use the material as it is at that moment.</summary>
    private sealed class Glow
    {
        public Material Tone = null!;
        public Color Tint;
        public float Strength;
        public Rank Kind;
    }

    private readonly List<Glow> glows = new();
    private readonly List<Material> haloTones = new();
    private Material? growBlur, softBlur;
    private int haloId, haloBlurId, haloInkId;

    public readonly LightMeter Meter = new();

    private readonly int[] targetIds = new int[4];
    private readonly List<Material> tones = new();
    private int shapeId, solidId, blurId, rimId, inkId, smallId, tinyId;
    private Shader? copyShader;
    private Material? add;
    private Material? fill, soften;
    private Material? cut;
    private Material? darken, halve, takeOut;
    private readonly List<Material> lineBlurs = new(), edgeBlurs = new(), edges = new();
    private List<Group> drawn = new();
    private Texture2D? grain;
    private int farId, nearId, darkId, edgeId;
    private int pixel = 2, wide = 1, high = 1; // the size of a crayon pixel, and of a picture made of them
    private float nextSort;
    private RenderTexture? grainPicture; // the grain where it is on the screen in this frame
    private CommandBuffer? grainBuffer;
    private IntPtr anchor;         // the grain follows this thing over the screen
    private Vector2 anchorAt, grainAt, grainDrawn;
    private bool grainStale = true;
    private CommandBuffer? buffer;
    private Camera? attachedTo;
    private bool empty = true;

    public int PartsDrawn { get; private set; }

    /// <summary>How often the drawing steps were written, for the log.</summary>
    public int Rebuilds;

    /// <summary>Update the outlines, and the light measurement they depend on.</summary>
    public void Paint(Camera camera, Dictionary<IntPtr, Spotted>.ValueCollection spotted, bool changed)
    {
        if (spotted.Count == 0)
        {
            Clear();
            return;
        }

        Prepare();
        if (attachedTo == null || attachedTo.GetInstanceID() != camera.GetInstanceID())
        {
            if (attachedTo != null)
                attachedTo.RemoveCommandBuffer(DrawEvent, buffer);
            camera.AddCommandBuffer(DrawEvent, buffer);
            attachedTo = camera;
            changed = true;
        }
        if (empty)
        {
            Meter.Reset();
            changed = true;
        }
        MoveGrain(camera, spotted);
        if (changed || !Retone(spotted))
            Fill(camera, spotted);
        DrawGrain();
        Animate();
        Meter.Update(camera);
    }

    /// <summary>
    /// Outlines that only get stronger or weaker keep their drawing steps, and just their colours are set. Writing the
    /// steps takes much longer. Returns false if the things have to be sorted into groups again.
    /// </summary>
    private bool Retone(Dictionary<IntPtr, Spotted>.ValueCollection things)
    {
        bool sorted = Time.unscaledTime < nextSort;
        if (!sorted)
        {
            foreach (Spotted spotted in things)
            {
                if (spotted.Drawn != spotted.Strength > Faintest)
                    return false;
            }
        }
        foreach (Group group in drawn)
        {
            float before = group.Strength;
            Color tint = group.Tint;
            Average(group);
            if (!sorted && group.Members.Count > 1)
            {
                foreach (Spotted spotted in group.Members)
                {
                    float off = GetDifference(group, spotted);
                    if (off > 0.12f && off > group.Spread + 0.02f)
                        return false;
                }
            }
            if (group.Strength != before || group.Tint.r != tint.r || group.Tint.g != tint.g || group.Tint.b != tint.b)
                SetColors(group);
        }
        return true;
    }

    private static void Average(Group group)
    {
        float strength = 0f, r = 0f, g = 0f, b = 0f;
        foreach (Spotted spotted in group.Members)
        {
            strength += spotted.Strength;
            r += spotted.Tint.r;
            g += spotted.Tint.g;
            b += spotted.Tint.b;
        }
        float share = 1f / group.Members.Count;
        group.Strength = strength * share;
        group.Tint = Calc.Paint(r * share, g * share, b * share, 1f);
    }

    private static float GetDifference(Group group, Spotted spotted)
    {
        return Math.Abs(group.Strength - spotted.Strength) * 4f + (Math.Abs(group.Tint.r - spotted.Tint.r)
            + Math.Abs(group.Tint.g - spotted.Tint.g) + Math.Abs(group.Tint.b - spotted.Tint.b)) * 2f;
    }

    private static void SetColors(Group group)
    {
        Color tone = group.Tint;
        tone.a = Calc.Clamp01(group.Strength * (group.Rank == Rank.Plain ? PlainWax : Wax));
        group.Tone.color = tone;
        group.Edge.color = Calc.Paint(0f, 0f, 0f, 2f * DarkEdge * Calc.Clamp01(group.Strength / 0.2f)); // the mask is half as strong
        if (group.Glow == null)
            return;
        group.Glow.Tint = group.Tint;
        group.Glow.Strength = group.Strength * (group.Halo == Rank.Quest ? 1.25f : 0.95f);
    }

    /// <summary>
    /// The glow of legendary things and quest items breathes, so slowly and lightly that nothing flashes.
    /// </summary>
    private void Animate()
    {
        float time = Time.unscaledTime;
        foreach (Glow glow in glows)
        {
            float wave = glow.Kind == Rank.Quest ? 0.5f + 0.12f * MathF.Sin(time * 1.2f) : 0.62f + 0.1f * MathF.Sin(time * 0.95f);
            Color tone = glow.Tint;
            tone.a = Calc.Clamp01(glow.Strength * wave);
            glow.Tone.color = tone;
        }
    }

    /// <summary>Stop drawing. The empty buffer stays on the camera and costs nothing.</summary>
    public void Clear()
    {
        if (empty)
            return;

        empty = true;
        PartsDrawn = 0;
        buffer?.Clear();
    }

    private void Fill(Camera camera, IEnumerable<Spotted> items)
    {
        empty = false;
        PartsDrawn = 0;
        float scale = Mathf.Max(1f, camera.pixelHeight / 1440f);
        nextSort = Time.unscaledTime + SortTime;
        Rebuilds++;
        pixel = Math.Max(2, Mathf.RoundToInt(camera.pixelHeight / 720f));
        wide = Math.Max(1, camera.pixelWidth / pixel);
        high = Math.Max(1, camera.pixelHeight / pixel);
        float fine = camera.pixelHeight / 720f / pixel; // thinner on a small screen, where the pixels can't get smaller
        for (int i = 0; i < Widths.Length; i++)
        {
            lineBlurs[i].SetVector("_Parameter", new Vector4(Widths[i].line * fine, 0f, 0f, 0f));
            edgeBlurs[i].SetVector("_Parameter", new Vector4(Widths[i].edge * fine, 0f, 0f, 0f));
        }
        growBlur!.SetVector("_Parameter", new Vector4(HaloGrow * scale, 0f, 0f, 0f));
        softBlur!.SetVector("_Parameter", new Vector4(HaloSoft * scale, 0f, 0f, 0f));
        glows.Clear();
        PrepareGrain();

        buffer!.Clear();
        AddLightCopy();

        List<Group> groups = drawn = MakeGroups(items);
        for (int i = 0; i < groups.Count; i++)
        {
            if (i == tones.Count)
                tones.Add(NewMaterial(copyShader!));
            if (i == edges.Count)
                edges.Add(NewMaterial(copyShader!));
            Group group = groups[i];
            group.Tone = tones[i];
            group.Edge = edges[i];
            if (group.Halo != Rank.Plain)
            {
                if (glows.Count == haloTones.Count)
                    haloTones.Add(NewMaterial(copyShader!));
                group.Glow = new Glow { Tone = haloTones[glows.Count], Kind = group.Halo };
                glows.Add(group.Glow);
            }
            SetColors(group);
            AddRim(group);
        }
    }

    /// <summary>Things that need about the same line are drawn together, because each group costs some time.</summary>
    private static List<Group> MakeGroups(IEnumerable<Spotted> items)
    {
        List<Group> groups = new();
        Group? focused = null;
        foreach (Spotted spotted in items)
        {
            spotted.Drawn = spotted.Strength > Faintest;
            if (!spotted.Drawn)
                continue;

            Group? best = null;
            float bestDifference = float.MaxValue;
            if (spotted.Focused)
            {
                best = focused = new Group { Focused = true, Strength = spotted.Strength, Tint = spotted.Tint, Rank = spotted.Rank, Halo = HaloOf(spotted) };
            }
            else
            {
                foreach (Group group in groups)
                {
                    if (group.Rank != spotted.Rank)
                        continue; // every rarity keeps its own colour
                    float difference = GetDifference(group, spotted);
                    if (difference < bestDifference)
                    {
                        bestDifference = difference;
                        best = group;
                    }
                }
                if (best == null || (bestDifference > 0.1f && groups.Count < MostGroups))
                {
                    best = new Group { Strength = spotted.Strength, Tint = spotted.Tint, Rank = spotted.Rank, Halo = HaloOf(spotted) };
                    groups.Add(best);
                }
            }
            best.Members.Add(spotted);
            float share = 1f / best.Members.Count;
            best.Strength += (spotted.Strength - best.Strength) * share;
            best.Tint = Calc.Lerp(best.Tint, spotted.Tint, share);
        }
        if (focused != null)
            groups.Add(focused);
        foreach (Group group in groups)
        {
            foreach (Spotted spotted in group.Members)
                group.Spread = Math.Max(group.Spread, GetDifference(group, spotted));
        }
        return groups;
    }

    /// <summary>The glow can be switched off; the line stays.</summary>
    public static bool Glows = true;

    private static Rank HaloOf(Spotted spotted) => Glows && spotted.Rank is Rank.Legendary or Rank.Quest ? spotted.Rank : Rank.Plain;

    private void Prepare()
    {
        if (buffer != null && add != null && takeOut != null && softBlur != null && grain != null)
            return;

        copyShader = FindShader("Hidden/_LongDark/BlitCopyAlpha");
        Shader blurShader = FindShader("Hidden/_LongDark/FastBlur");
        add = NewMaterial(FindShader("Hidden/_LongDark/BlitCopyAdd"));
        fill = NewMaterial(copyShader);
        fill.color = new Color(50f, 50f, 50f, 1f); // anything that isn't empty becomes white
        soften = NewMaterial(copyShader);
        soften.color = new Color(Fade, Fade, Fade, 1f);
        cut = NewMaterial(copyShader);
        cut.color = new Color(0f, 0f, 0f, 1f);
        darken = NewMaterial(copyShader);
        darken.color = new Color(0f, 0f, 0f, Fade);
        halve = NewMaterial(copyShader);
        halve.color = new Color(0f, 0f, 0f, 0.5f);
        takeOut = NewMaterial(copyShader);
        takeOut.color = new Color(0f, 0f, 0f, -1f); // on a half-strong mask this leaves nothing where the item is
        lineBlurs.Clear();
        edgeBlurs.Clear();
        edges.Clear();
        foreach (var _ in Widths)
        {
            lineBlurs.Add(NewMaterial(blurShader));
            edgeBlurs.Add(NewMaterial(blurShader));
        }
        grain = Crayon.Make();
        growBlur = NewMaterial(blurShader);
        softBlur = NewMaterial(blurShader);
        tones.Clear();
        haloTones.Clear();
        glows.Clear();

        for (int i = 0; i < targetIds.Length; i++)
            targetIds[i] = Shader.PropertyToID("_ItemOutlinesTarget" + i);
        shapeId = Shader.PropertyToID("_ItemOutlinesShape");
        solidId = Shader.PropertyToID("_ItemOutlinesSolid");
        blurId = Shader.PropertyToID("_ItemOutlinesBlur");
        rimId = Shader.PropertyToID("_ItemOutlinesRim");
        inkId = Shader.PropertyToID("_ItemOutlinesInk");
        farId = Shader.PropertyToID("_ItemOutlinesFar");
        nearId = Shader.PropertyToID("_ItemOutlinesNear");
        darkId = Shader.PropertyToID("_ItemOutlinesDark");
        edgeId = Shader.PropertyToID("_ItemOutlinesEdge");
        haloId = Shader.PropertyToID("_ItemOutlinesHalo");
        haloBlurId = Shader.PropertyToID("_ItemOutlinesHaloBlur");
        haloInkId = Shader.PropertyToID("_ItemOutlinesHaloInk");
        smallId = Shader.PropertyToID("_ItemOutlinesSmall");
        tinyId = Shader.PropertyToID("_ItemOutlinesTiny");

        if (attachedTo != null && buffer != null)
            attachedTo.RemoveCommandBuffer(DrawEvent, buffer);
        attachedTo = null;
        buffer = new CommandBuffer { name = "Item Outlines" };
        empty = true;
    }

    private static Shader FindShader(string name)
    {
        Shader? shader = Shader.Find(name);
        return shader != null ? shader : throw new InvalidOperationException($"The game's shader {name} wasn't found.");
    }

    private static Material NewMaterial(Shader shader)
    {
        return new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
    }

    /// <summary>Shrink the game's picture in steps, so every part of it counts, into the light meter.</summary>
    private void AddLightCopy()
    {
        CommandBuffer steps = buffer!;
        RenderTargetIdentifier small = NewPicture(smallId, -4);
        RenderTargetIdentifier tiny = NewPicture(tinyId, -16);
        RenderTargetIdentifier meter = new(Meter.Picture);
        Empty(small);
        steps.Blit(new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget), small, add);
        Empty(tiny);
        steps.Blit(small, tiny, add);
        Empty(meter);
        steps.Blit(tiny, meter, add);
        steps.ReleaseTemporaryRT(smallId);
        steps.ReleaseTemporaryRT(tinyId);
    }

    private void AddRim(Group group)
    {
        CommandBuffer steps = buffer!;
        Material line = lineBlurs[group.Width], broad = edgeBlurs[group.Width];
        RenderTargetIdentifier screen = new(BuiltinRenderTextureType.CameraTarget);

        // the visible shape of the items, tested against the depth of the real scene
        RenderTargetIdentifier[] targets = new RenderTargetIdentifier[targetIds.Length];
        for (int i = 0; i < targetIds.Length; i++)
            targets[i] = NewPicture(targetIds[i], -1);
        steps.SetRenderTarget(targets, screen);
        steps.ClearRenderTarget(false, true, new Color(0f, 0f, 0f, 0f));
        foreach (Spotted spotted in group.Members)
            DrawItem(spotted);

        // some materials leave one of these empty, so use both
        RenderTargetIdentifier shape = NewCrayon(shapeId, FilterMode.Bilinear);
        Empty(shape);
        steps.Blit(targets[0], shape, add);
        steps.Blit(targets[2], shape, add);
        foreach (int id in targetIds)
            steps.ReleaseTemporaryRT(id);

        // blur the solid shape and make the result solid again: a bigger shape, once for the line and once for the dark edge
        RenderTargetIdentifier solid = NewCrayon(solidId, FilterMode.Bilinear), halfway = NewCrayon(blurId, FilterMode.Bilinear);
        RenderTargetIdentifier around = NewCrayon(farId, FilterMode.Bilinear), close = NewCrayon(nearId, FilterMode.Bilinear);
        Empty(solid);
        steps.Blit(shape, solid, fill);
        steps.Blit(solid, halfway, broad, BlurDown);
        steps.Blit(halfway, around, broad, BlurAcross);
        steps.Blit(solid, halfway, line, BlurDown);
        steps.Blit(halfway, close, line, BlurAcross);

        // a faint dark edge, with the item itself left out
        RenderTargetIdentifier mask = NewCrayon(darkId, FilterMode.Bilinear), dark = NewCrayon(edgeId, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf);
        Empty(mask);
        steps.Blit(around, mask, darken);
        Empty(dark);
        steps.Blit(mask, dark, halve);
        steps.Blit(shape, dark, takeOut);
        Empty(mask);
        steps.Blit(dark, mask, group.Edge); // this picture can't hold less than nothing, which small things leave in the last one
        steps.Blit(mask, screen, cut);

        // the line, then the grain of the wax, and the item is cut out
        RenderTargetIdentifier rim = NewCrayon(rimId, FilterMode.Bilinear);
        Empty(rim);
        steps.Blit(close, rim, soften);
        steps.Blit(new RenderTargetIdentifier(grainPicture), rim, cut); // takes away what the grain leaves out
        steps.Blit(shape, rim, cut);

        // in the wanted strength and color, added to the game's picture
        RenderTargetIdentifier ink = NewCrayon(inkId, FilterMode.Bilinear);
        Empty(ink);
        steps.Blit(rim, ink, group.Tone);
        steps.Blit(ink, screen, add);

        if (group.Glow != null)
            AddHalo(shape, screen, group.Glow.Tone);

        steps.ReleaseTemporaryRT(shapeId);
        steps.ReleaseTemporaryRT(solidId);
        steps.ReleaseTemporaryRT(blurId);
        steps.ReleaseTemporaryRT(farId);
        steps.ReleaseTemporaryRT(nearId);
        steps.ReleaseTemporaryRT(darkId);
        steps.ReleaseTemporaryRT(edgeId);
        steps.ReleaseTemporaryRT(rimId);
        steps.ReleaseTemporaryRT(inkId);
    }

    /// <summary>A soft light around the shape, with the thing itself left out.</summary>
    private void AddHalo(RenderTargetIdentifier shape, RenderTargetIdentifier screen, Material tone)
    {
        CommandBuffer steps = buffer!;
        RenderTargetIdentifier light = NewPicture(haloId, -4), between = NewPicture(haloBlurId, -4), ink = NewPicture(haloInkId, -4);
        Empty(light);
        steps.Blit(shape, light, fill);
        steps.Blit(light, between, growBlur, BlurDown);
        steps.Blit(between, light, growBlur, BlurAcross);
        Empty(between);
        steps.Blit(light, between, fill); // grown, and solid again
        steps.Blit(between, light, softBlur, BlurDown);
        steps.Blit(light, between, softBlur, BlurAcross);
        steps.Blit(between, light, softBlur, BlurDown);
        steps.Blit(light, between, softBlur, BlurAcross);
        steps.Blit(shape, between, cut);
        Empty(ink);
        steps.Blit(between, ink, tone);
        steps.Blit(ink, screen, add);
        steps.ReleaseTemporaryRT(haloId);
        steps.ReleaseTemporaryRT(haloBlurId);
        steps.ReleaseTemporaryRT(haloInkId);
    }

    private void PrepareGrain()
    {
        if (grainPicture != null && grainPicture.IsCreated() && grainPicture.width == wide && grainPicture.height == high)
            return;
        if (grainPicture != null)
        {
            grainPicture.Release();
            UnityEngine.Object.Destroy(grainPicture);
        }
        grainPicture = new RenderTexture(wide, high, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { hideFlags = HideFlags.HideAndDontSave };
        grainPicture.Create();
        grainStale = true;
    }

    /// <summary>
    /// Puts the grain where it belongs in this frame. One dot of it is as big as one crayon pixel. It has a picture of
    /// its own, so that it can move in every frame while the drawing steps stay the same.
    /// </summary>
    private void DrawGrain()
    {
        float x = grainAt.x - grainDrawn.x, y = grainAt.y - grainDrawn.y;
        if (grainPicture == null || drawn.Count == 0 || (!grainStale && x * x + y * y <= 0.01f))
            return;
        grainStale = false;
        grainDrawn = grainAt;

        float side = Crayon.Side;
        grainBuffer ??= new CommandBuffer { name = "Item Outlines grain" };
        grainBuffer.Clear();
        RenderTargetIdentifier target = new(grainPicture);
        grainBuffer.SetRenderTarget(target);
        grainBuffer.ClearRenderTarget(false, true, Calc.Paint(0f, 0f, 0f, 0f));
        grainBuffer.Blit_Texture(grain!, ref target, cut, 0, Calc.Point(wide / side, high / side), Calc.Point(-grainDrawn.x / side, -grainDrawn.y / side), 0, 0);
        RenderTexture previous = RenderTexture.active;
        Graphics.ExecuteCommandBuffer(grainBuffer);
        RenderTexture.active = previous;
    }

    /// <summary>
    /// Slide the grain along with the thing you look at, or else the closest one. Only its movement counts, so the
    /// grain never jumps when that becomes another thing. All outlines share it, so it doesn't matter how they are grouped.
    /// </summary>
    private void MoveGrain(Camera camera, Dictionary<IntPtr, Spotted>.ValueCollection things)
    {
        Spotted? followed = null;
        foreach (Spotted spotted in things)
        {
            if (followed == null || (spotted.Focused && !followed.Focused) || (spotted.Focused == followed.Focused && spotted.Distance < followed.Distance))
                followed = spotted;
        }
        if (followed == null)
            return;

        IntPtr key = followed.Item != null ? followed.Item.Pointer : followed.Container!.Pointer;
        Vector3 at = camera.WorldToScreenPoint(followed.Center);
        if (at.z <= 0f)
        {
            anchor = IntPtr.Zero;
            return;
        }
        Vector2 now = Calc.Point(at.x / pixel, at.y / pixel);
        if (key == anchor)
            grainAt = Calc.Point(grainAt.x + now.x - anchorAt.x, grainAt.y + now.y - anchorAt.y);
        if (Math.Abs(grainAt.x) > 100000f || Math.Abs(grainAt.y) > 100000f)
            grainAt = Calc.Point(Mathf.Repeat(grainAt.x, Crayon.Side), Mathf.Repeat(grainAt.y, Crayon.Side));
        anchor = key;
        anchorAt = now;
    }

    private RenderTargetIdentifier NewCrayon(int id, FilterMode filter, RenderTextureFormat format = RenderTextureFormat.ARGB32)
    {
        buffer!.GetTemporaryRT(id, wide, high, 0, filter, format, RenderTextureReadWrite.Linear);
        return new RenderTargetIdentifier(id);
    }

    private RenderTargetIdentifier NewPicture(int id, int size)
    {
        buffer!.GetTemporaryRT(id, size, size, 0, FilterMode.Bilinear, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        return new RenderTargetIdentifier(id);
    }

    private void Empty(RenderTargetIdentifier picture)
    {
        buffer!.SetRenderTarget(picture);
        buffer.ClearRenderTarget(false, true, new Color(0f, 0f, 0f, 0f));
    }

    private void DrawItem(Spotted spotted)
    {
        Renderer? last = null;
        bool visible = false;
        foreach (Spotted.Part part in spotted.GetParts(MarkingPass))
        {
            if (!ReferenceEquals(part.Renderer, last))
            {
                last = part.Renderer;
                visible = last != null && last.enabled && last.gameObject.activeInHierarchy;
            }
            if (!visible || part.Material == null)
                continue;
            buffer!.DrawRenderer(last, part.Material, part.Index, part.Pass);
            PartsDrawn++;
        }
    }
}

/// <summary>Paper grain for the crayon: how much of the wax each spot takes away, in a repeating picture.</summary>
internal static class Crayon
{
    public const int Side = 256;

    public static Texture2D Make()
    {
        System.Random dice = new(5);
        float[] raw = Dice(dice), strokes = new float[raw.Length];
        for (int y = 0; y < Side; y++)
        {
            for (int x = 0; x < Side; x++)
            {
                for (int k = 0; k < 4; k++) // short strokes on a slant
                    strokes[y * Side + x] += raw[(y + k) % Side * Side + (x + Side - k) % Side];
            }
        }
        strokes = Even(strokes);
        float[] dots = Dice(dice);
        for (int i = 0; i < strokes.Length; i++)
            strokes[i] = 0.75f * strokes[i] + 0.25f * dots[i];
        return Picture("grain", Even(strokes), v => 0.75f * (1f - v) * (1f - v) + 0.02f); // fine and light, and never a hole
    }

    private static float[] Dice(System.Random dice)
    {
        float[] made = new float[Side * Side];
        for (int i = 0; i < made.Length; i++)
            made[i] = (float)dice.NextDouble();
        return made;
    }

    /// <summary>The same picture with every strength equally common, from 0 to 1.</summary>
    private static float[] Even(float[] values)
    {
        int[] order = Enumerable.Range(0, values.Length).ToArray();
        Array.Sort((float[])values.Clone(), order);
        float[] made = new float[values.Length];
        for (int i = 0; i < order.Length; i++)
            made[order[i]] = i / (float)(order.Length - 1);
        return made;
    }

    private static Texture2D Picture(string name, float[] values, Func<float, float> takes)
    {
        Texture2D made = new(Side, Side, TextureFormat.RGBA32, false)
        {
            name = "ItemOutlines " + name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
        };
        Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32> dots = new((long)values.Length); // long: an int would be taken for a memory address
        for (int i = 0; i < values.Length; i++)
            dots[i] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt(takes(values[i]) * 255f));
        made.SetPixels32(dots);
        made.Apply(false, true);
        return made;
    }
}
