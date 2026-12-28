using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Il2Cpp;
using UnityEngine;

namespace MapMarkers;

/// <summary>Whether a thing marked at a spot is still there. Unknown = you haven't been in that place.</summary>
internal enum Presence { Unknown, There, Gone }

/// <summary>
/// What's really left in every place of the game you're playing. Places you've been to come from the save the game
/// itself keeps in memory, the place you're in from what's around you. Only ever reads. Call from the main thread;
/// unpacking happens in the background, so nothing here takes long. Never throws: LastError says what went wrong.
/// </summary>
internal static class LootState
{
    private sealed class Entry
    {
        public (IntPtr at, int size) Data; // where the game holds it, changes with each save
        public Task<SceneLoot>? Reading;
        public SceneLoot? Loot;      // the last one that was read, shown until the next is ready
    }

    private const float LookAgain = 2f;  // seconds between looks at the save
    private const float LiveFor = 3f;    // seconds the current place is remembered

    private static readonly HashSet<string> NotPlaces = new() { "boot", "global", "info", "screenshot" };
    private static readonly Dictionary<string, Entry> places = new();
    private static Dictionary<string, QuestState> quests = new();
    private static Task<Dictionary<string, QuestState>>? questReading;
    private static IntPtr questData;
    private static uint game;
    private static int episode;
    private static SceneLoot? live;
    private static float lookedAt = -100f, liveAt = -100f;

    public static string LastError { get; private set; } = "";

    /// <summary>Look at everything again, for instance when the map is opened.</summary>
    public static void Invalidate()
    {
        lookedAt = liveAt = -100f;
        live = null;
    }

    /// <summary>Forget it all, when you leave the game.</summary>
    public static void Clear()
    {
        Invalidate();
        places.Clear();
        quests = new Dictionary<string, QuestState>();
        questReading = null;
        questData = IntPtr.Zero;
        game = 0;
    }

    /// <summary>
    /// What's left in a place, or null when you've never been there (or it isn't read yet, see Ready). Takes "MiltonHouseA"
    /// as well as "MiltonHouseA_6fac...", the name of one of several houses that share an interior.
    /// </summary>
    public static SceneLoot? Get(string scene) => Try(() =>
    {
        Refresh();
        string key = KeyOf(scene);
        if (key == "")
            return null;
        if (key == CurrentKey())
            return Live(key) ?? places.GetValueOrDefault(key)?.Loot;
        return places.GetValueOrDefault(key)?.Loot;
    }, null);

    /// <summary>False only while a place you've been to is still being read.</summary>
    public static bool Ready(string scene) => Try(() =>
    {
        Refresh();
        string key = KeyOf(scene);
        return key == "" || !places.TryGetValue(key, out Entry? entry) || entry.Loot != null || entry.Reading == null;
    }, true);

    /// <summary>
    /// The place behind the outdoor door at this spot. Several houses can share one interior, so the door decides which
    /// of them is meant. Null when you've never been inside; region = the outdoor scene, scene = the interior's name.
    /// </summary>
    public static SceneLoot? Behind(string region, float x, float z, string scene) => Try(() =>
    {
        SceneLoot? outside = Get(region);
        if (outside == null)
            return IsKnown(scene) ? Get(scene) : null; // never been out there, so a house like it elsewhere is another one
        DoorLeft? door = outside?.Doors.Where(d => Math.Abs(d.X - x) < 8f && Math.Abs(d.Z - z) < 8f)
            .OrderBy(d => (d.X - x) * (d.X - x) + (d.Z - z) * (d.Z - z)).FirstOrDefault();
        if (door == null)
            return Get(scene);
        string own = scene + "_" + door.Guid;
        if (IsKnown(own))
            return Get(own);
        return IsKnown(scene) ? Get(scene) : null;
    }, null);

    /// <summary>All places you've been to, by the names the save uses.</summary>
    public static List<string> Visited() => Try(() =>
    {
        Refresh();
        List<string> keys = places.Keys.ToList();
        string here = CurrentKey();
        if (here != "" && !keys.Contains(here))
            keys.Add(here);
        return keys;
    }, new List<string>());

    /// <summary>Is a marked item (GEAR_X) or container still at its spot, and can it be taken right now?</summary>
    public static Presence Look(string scene, string prefab, float x, float z, float within = 1.5f)
    {
        SceneLoot? loot = Get(scene);
        if (loot == null)
            return Presence.Unknown;
        bool Near(float ax, float az) => Math.Abs(ax - x) <= within && Math.Abs(az - z) <= within;
        bool there = prefab.StartsWith("GEAR_", StringComparison.OrdinalIgnoreCase)
            ? loot.Items.Any(i => !i.Mine && Near(i.X, i.Z) && string.Equals(i.Gear, prefab, StringComparison.OrdinalIgnoreCase))
            : loot.Containers.Any(c => Near(c.X, c.Z) && (prefab == "" || string.Equals(c.Name, prefab, StringComparison.OrdinalIgnoreCase)));
        return there ? Presence.There : Presence.Gone;
    }

    /// <summary>How far a quest is, by its English journal title ("The Grey Mother" or "The Grey Mother (Episode 1)").</summary>
    public static bool TryGetQuest(string journalTitle, out QuestState state)
    {
        QuestState found = QuestState.NotStarted;
        bool known = Try(() =>
        {
            Refresh();
            return Quests.TryGet(journalTitle, quests, episode, out found);
        }, false);
        state = found;
        return known;
    }

    /// <summary>The mission id of a quest that's in progress in your journal, or "".</summary>
    public static string JournalId(string title) => title == "" ? "" : Try(() =>
    {
        Refresh();
        string id = Quests.ActiveId(title, quests);
        return id != "" && InterfaceManager.TryGetPanel(out Panel_MissionsStory journal) && journal != null && journal.GetMissionInfoFromID(id) != null ? id : "";
    }, "");

    /// <summary>Is it in your backpack? Working = a broken one doesn't count.</summary>
    public static bool Carried(string gear, bool working) => Try(() =>
    {
        Inventory pack = GameManager.GetInventoryComponent();
        return pack != null && (working ? pack.HasNonRuinedItem(gear) : pack.GearInInventory(gear, 1) != null);
    }, false);

    // ---- the save the game keeps in memory ----

    private static void Refresh()
    {
        Collect();
        if (Time.unscaledTime - lookedAt < LookAgain)
            return;
        lookedAt = Time.unscaledTime;

        SlotData? slot = CurrentSlot();
        if (slot == null)
        {
            if (places.Count > 0)
                Clear();
            lookedAt = Time.unscaledTime;
            return;
        }
        uint id = SaveGameSystem.m_CurrentGameId;
        if (id != game)
        {
            Clear();
            lookedAt = Time.unscaledTime;
            game = id;
        }
        episode = (int)slot.m_Episode + 1;

        var held = slot.m_Dict;
        var names = slot.GetAllDataKeys();
        if (held == null || names == null)
            return;
        HashSet<string> seen = new();
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i];
            if (string.IsNullOrEmpty(name) || !held.ContainsKey(name))
                continue;
            var packed = held[name];
            if (packed == null || packed.Length == 0)
                continue;
            if (name == "global")
            {
                if (questData != packed.Pointer)
                {
                    questData = packed.Pointer;
                    byte[] copy = packed.AsSpan().ToArray();
                    questReading = Task.Run(() => Named(LootParse.Missions(copy)));
                }
                continue;
            }
            if (NotPlaces.Contains(name))
                continue;
            seen.Add(name);
            if (!places.TryGetValue(name, out Entry? entry))
                places[name] = entry = new Entry();
            if (entry.Data == (packed.Pointer, packed.Length) || entry.Reading != null)
                continue;
            entry.Data = (packed.Pointer, packed.Length);
            byte[] bytes = packed.AsSpan().ToArray(); // a copy, so the background work never touches the game
            entry.Reading = Task.Run(() => LootParse.Scene(name, bytes));
        }
        foreach (string gone in places.Keys.Where(k => !seen.Contains(k)).ToList())
            places.Remove(gone); // another save was loaded
        ReadJournal();
    }

    /// <summary>Every change of place is first written to the "autosave" slot in memory; right after loading there's only the loaded one.</summary>
    private static SlotData? CurrentSlot()
    {
        uint id = SaveGameSystem.m_CurrentGameId;
        SlotData? moving = SaveGameSlots.m_AutoSaveSlot;
        if (Holds(moving, id) || moving != null && moving.m_GameId == 0 && Holds(moving, 0))
            return moving;
        string name = SaveGameSystem.m_CurrentSaveName ?? "";
        SlotData? loaded = name == "" ? null : SaveGameSlots.GetSaveSlotFromName(name);
        return Holds(loaded, id) ? loaded : null;
    }

    private static bool Holds(SlotData? slot, uint id) =>
        slot != null && slot.m_GameId == id && slot.m_Dict != null && slot.m_Dict.Count > 0 && slot.HasData("global");

    private static void Collect()
    {
        foreach ((string name, Entry entry) in places)
        {
            if (entry.Reading is not { IsCompleted: true } read)
                continue;
            entry.Reading = null;
            if (read.IsCompletedSuccessfully)
            {
                entry.Loot = read.Result;
                foreach (ContainerLeft box in entry.Loot.Containers)
                {
                    if (box.Locked && box.Needs == "" && known.TryGetValue(box.Guid, out string? needs))
                        box.Needs = needs;
                }
            }
            else
                LastError = $"{name}: {read.Exception?.InnerException?.Message}";
        }
        if (questReading is { IsCompleted: true } done)
        {
            questReading = null;
            if (done.IsCompletedSuccessfully)
            {
                quests = done.Result;
                ReadJournal();
            }
            else
                LastError = $"quests: {done.Exception?.InnerException?.Message}";
        }
    }

    private static Dictionary<string, QuestState> Named(List<(string id, bool active, bool done)> missions)
    {
        Dictionary<string, QuestState> named = new();
        foreach ((string id, bool active, bool done) in missions)
            named[id] = Quests.From(active, done);
        return named;
    }

    /// <summary>The journal itself is newer than the save, when the game has it loaded.</summary>
    private static void ReadJournal()
    {
        if (!InterfaceManager.TryGetPanel(out Panel_MissionsStory journal) || journal == null)
            return;
        var list = journal.m_MissionInfoList;
        for (int i = 0; list != null && i < list.Count; i++)
        {
            StoryMissionInfo mission = list[i];
            if (mission != null && !string.IsNullOrEmpty(mission.missionID))
                quests[mission.missionID] = Quests.From(mission.isActive, mission.completedSuccessfully);
        }
    }

    private static bool IsKnown(string key) => key == CurrentKey() || places.ContainsKey(key);

    /// <summary>The name in the save for a scene, or "" when you've never been there.</summary>
    private static string KeyOf(string scene)
    {
        if (string.IsNullOrEmpty(scene))
            return "";
        if (IsKnown(scene))
            return scene;
        // an interior used by several houses: only certain when you've been in just one of them
        List<string> own = places.Keys.Append(CurrentKey()).Where(k => k.StartsWith(scene + "_", StringComparison.Ordinal) && k.Length == scene.Length + 37)
            .Distinct().ToList();
        return own.Count == 1 ? own[0] : "";
    }

    // ---- the place you're in ----

    private static string CurrentKey()
    {
        string scene = GameManager.m_ActiveScene ?? "";
        if (scene == "" || GameManager.IsMainMenuActive() || GameManager.IsEmptySceneActive())
            return "";
        string saved = GameManager.m_SceneTransitionData?.m_SceneSaveFilenameCurrent ?? "";
        return saved.StartsWith(scene, StringComparison.OrdinalIgnoreCase) ? saved : scene;
    }

    private static SceneLoot? Live(string key)
    {
        if (live != null && live.Scene == key && Time.unscaledTime - liveAt < LiveFor)
            return live;
        if (SaveGameSystem.IsSceneRestoreInProgress())
            return null;
        try
        {
            live = Around(key);
            liveAt = Time.unscaledTime;
            return live;
        }
        catch (Exception ex)
        {
            LastError = $"{key} (around you): {ex.Message}";
            return null; // the save still tells how it was
        }
    }

    private static SceneLoot Around(string key)
    {
        SceneLoot loot = new() { Scene = key, Live = true };
        IReadOnlyDictionary<string, Rank> names = Names;

        var gear = GearManager.m_Gear;
        for (int i = 0; gear != null && i < gear.Count; i++)
        {
            GearItem item = gear[i];
            if (item == null || item.m_InPlayerInventory || item.m_InsideContainer || item.m_NonInteractive || !item.gameObject.activeInHierarchy)
                continue;
            loot.Items.Add(Item(item, item.transform.position, ""));
        }

        HashSet<IntPtr> seen = new();
        foreach (var containers in new[] { ContainerManager.m_Containers, ContainerManager.m_CorpseContainers })
        {
            for (int i = 0; containers != null && i < containers.Count; i++)
            {
                Container box = containers[i];
                if (box == null || !seen.Add(box.Pointer) || !box.gameObject.activeInHierarchy || box.gameObject.name.Contains("InaccessibleGear"))
                    continue;
                Vector3 at = box.transform.position;
                string guid = Utils.GetGuidFromGameObject(box.gameObject) ?? "";
                loot.Containers.Add(new ContainerLeft(guid, Prefab(box.gameObject.name), box.IsInspected(), box.IsLockedOrSafeIsUncracked() || box.m_CanNeverBeOpened, at.x, at.y, at.z)
                {
                    Mission = box.m_MissionObject != null ? box.m_MissionObject.m_Id ?? "" : "",
                    Needs = NeedsOf(box, guid, names),
                });
                if (box.m_NotPopulated)
                {
                    var planned = box.m_GearToInstantiate;
                    for (int n = 0; planned != null && n < planned.Count; n++)
                    {
                        if (!string.IsNullOrEmpty(planned[n]))
                            loot.Items.Add(new ItemLeft(Prefab(planned[n]), 1, at.x, at.y, at.z, guid, false));
                    }
                }
                Il2CppSystem.Collections.Generic.List<GearItem> inside = new();
                box.GetItems(inside);
                for (int n = 0; n < inside.Count; n++)
                {
                    GearItem item = inside[n];
                    if (item == null)
                        continue;
                    ItemLeft left = Item(item, at, guid);
                    if (item.m_LockedInContainer || left.Mine && box.m_CanNeverBeOpened)
                        loot.Lost += left.Units; // the same as in LootParse
                    else
                        loot.Items.Add(left);
                }
            }
        }

        var plants = HarvestableManager.m_Harvestables;
        for (int i = 0; plants != null && i < plants.Count; i++)
        {
            Harvestable plant = plants[i];
            if (plant == null || !plant.m_Harvested)
                continue;
            Vector3 at = plant.transform.position;
            loot.Harvested.Add((at.x, at.y, at.z));
        }
        var doors = LoadScene.m_LoadScenesList;
        for (int i = 0; doors != null && i < doors.Count; i++)
        {
            LoadScene door = doors[i];
            if (door == null)
                continue;
            Vector3 at = door.transform.position;
            string guid = door.m_LoadSceneParent != null && !string.IsNullOrEmpty(door.m_LoadSceneParent.m_GUID) ? door.m_LoadSceneParent.m_GUID : door.m_GUID ?? "";
            loot.Doors.Add(new DoorLeft(guid, door.m_Explored, door.IsLocked(), at.x, at.y, at.z));
        }
        var bodies = BodyHarvestManager.m_BodyHarvestList;
        for (int i = 0; bodies != null && i < bodies.Count; i++)
        {
            BodyHarvest body = bodies[i];
            if (body == null || !body.gameObject.activeInHierarchy)
                continue;
            Vector3 at = body.transform.position;
            loot.Extra.Add(LootParse.Carcass(Prefab(body.gameObject.name), at.x, at.y, at.z));
        }
        var ropes = RopeAnchorPoint.m_RopeAnchorPoints;
        for (int i = 0; ropes != null && i < ropes.Count; i++)
        {
            if (ropes[i] != null && ropes[i].m_RopeDeployed)
                loot.Extra.Add("rope\t" + (Utils.GetGuidFromGameObject(ropes[i].gameObject) ?? ""));
        }
        return loot;
    }

    /// <summary>The names of all things, for the keys among them.</summary>
    public static IReadOnlyDictionary<string, Rank> Names = new Dictionary<string, Rank>();

    private static string NeedsOf(Container box, string guid, IReadOnlyDictionary<string, Rank> names)
    {
        if (box.IsSafeLocked())
            return "Safe";
        GearItem? tool = box.m_Lock != null && box.IsLocked() ? box.m_Lock.m_GearPrefabToForceLock : null;
        if (tool == null)
            return "";
        string gear = Prefab(tool.gameObject.name);
        string needs = names.TryGetValue(gear, out Rank? rank) ? rank.Name : "";
        if (needs != "" && guid != "")
            known[guid] = needs; // the save doesn't say, so it's kept for when you've left
        return needs;
    }

    private static readonly Dictionary<string, string> known = new();

    private static ItemLeft Item(GearItem item, Vector3 at, string container)
    {
        StackableItem stack = item.m_StackableItem;
        return new ItemLeft(Prefab(item.gameObject.name), stack != null ? Math.Max(1, stack.m_Units) : 1, at.x, at.y, at.z, container,
            item.m_HasBeenOwnedByPlayer || item.m_BeenInPlayerInventory)
        {
            Mission = item.m_MissionObject != null ? item.m_MissionObject.m_Id ?? "" : "",
        };
    }

    private static string Prefab(string name)
    {
        int end = name.IndexOf('(');
        return (end > 0 ? name[..end] : name).Trim();
    }

    private static T Try<T>(Func<T> read, T otherwise)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return otherwise;
        }
    }
}
