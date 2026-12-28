using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MapMarkers;

/// <summary>Something you can still take. Mine = you had it before and put it there; Mission = id of the quest object, or "".</summary>
internal sealed record ItemLeft(string Gear, int Units, float X, float Y, float Z, string Container, bool Mine)
{
    public string Mission { get; init; } = "";
}

/// <summary>A container that's there right now. Name is the name of its prefab, such as CONTAINER_BackPack.</summary>
internal sealed record ContainerLeft(string Guid, string Name, bool Searched, bool Locked, float X, float Y, float Z)
{
    public string Mission { get; init; } = "";
    /// <summary>What opens it, the way the level files say it: "Prybar", "Safe", the name of a key, or "" when that isn't known.</summary>
    public string Needs { get; set; } = "";
}

/// <summary>A door to another place. Used = you've been through it.</summary>
internal sealed record DoorLeft(string Guid, bool Used, bool Locked, float X, float Y, float Z);

internal sealed class SceneLoot
{
    public string Scene = "";
    /// <summary>True when read from the place you're in now, false when it's how you left it.</summary>
    public bool Live;
    public List<ItemLeft> Items = new();
    public List<ContainerLeft> Containers = new();
    public List<DoorLeft> Doors = new();
    /// <summary>Plants and other things you've already picked.</summary>
    public List<(float x, float y, float z)> Harvested = new();
    /// <summary>Tab separated: "carcass", prefab, x, y, z  |  "rope", guid (a rope hangs there).</summary>
    public List<string> Extra = new();
    /// <summary>
    /// How many things lie in a container that won't give them back: what you've handed over for a quest, such as the
    /// food and wood for Grey Mother, and what's in a box that's closed for good. They're in none of the lists above.
    /// </summary>
    public int Lost;
}

internal enum QuestState { NotStarted, Active, Done }

/// <summary>Reads the game's own save texts. Nothing in here touches the game, so it may run in the background.</summary>
internal static class LootParse
{
    /// <summary>Unpacks one entry of a save (LZF).</summary>
    public static byte[] Unpack(byte[] packed)
    {
        byte[] result = new byte[Math.Max(1024, packed.Length * 6)];
        int from = 0, to = 0;
        while (from < packed.Length)
        {
            int c = packed[from++];
            int length = c < 32 ? c + 1 : (c >> 5) + 2;
            if (c >= 32 && c >> 5 == 7)
                length += packed[from++];
            if (to + length > result.Length)
                Array.Resize(ref result, Math.Max(result.Length * 2, to + length));
            if (c < 32)
            {
                Buffer.BlockCopy(packed, from, result, to, length);
                from += length;
                to += length;
                continue;
            }
            int back = to - ((c & 31) << 8) - 1 - packed[from++];
            if (back < 0)
                throw new InvalidDataException("The save entry isn't packed the way it should be.");
            for (int i = 0; i < length; i++)
                result[to++] = result[back++];
        }
        Array.Resize(ref result, to);
        return result;
    }

    public static SceneLoot Scene(string name, byte[] packed)
    {
        SceneLoot loot = new() { Scene = name };
        using JsonDocument save = JsonDocument.Parse(Unpack(packed));
        JsonElement root = save.RootElement;

        foreach (JsonElement entry in Inner(root, "m_GearManagerSerialized", "m_SerializedItems"))
        {
            using JsonDocument? gear = Text(entry, "m_SearializedGear");
            if (gear != null && !Flag(gear.RootElement, "m_NonInteractive"))
                loot.Items.Add(Item(entry, gear.RootElement, At(gear.RootElement), ""));
        }
        foreach (JsonElement entry in Inner(root, "m_ContainerManagerSerialized", "m_SerializedContainers"))
        {
            if (Flag(entry, "m_NotActive"))
                continue; // hidden until a quest needs it, or gone for good
            using JsonDocument? inside = Text(entry, "m_SearializedContainer");
            if (inside != null)
                Container(loot, entry, inside.RootElement);
        }
        foreach (JsonDocument plant in Strings(root, "m_HarvestablesSerialized"))
        {
            if (Flag(plant.RootElement, "m_Harvested"))
                loot.Harvested.Add(At(plant.RootElement));
        }
        foreach (JsonDocument door in Strings(root, "m_LoadSceneTriggersSerialized"))
        {
            JsonElement d = door.RootElement;
            (float x, float y, float z) = At(d);
            using JsonDocument? bolt = Text(d, "m_LockSerialized");
            loot.Doors.Add(new DoorLeft(String(d, "m_GUID"), Flag(d, "m_Explored"), IsLocked(bolt), x, y, z));
        }
        foreach (JsonElement body in Inner(root, "m_BodyHarvestManagerSerialized", "m_SerializedBodyHarvests"))
        {
            (float x, float y, float z) = At(body);
            loot.Extra.Add(Carcass(String(body, "m_PrefabName"), x, y, z));
        }
        foreach (JsonDocument rope in Strings(root, "m_RopeAnchorPointsSerialized"))
        {
            if (Flag(rope.RootElement, "m_RopeDeployed"))
                loot.Extra.Add("rope\t" + String(rope.RootElement, "m_Guid"));
        }
        return loot;
    }

    public static string Carcass(string prefab, float x, float y, float z) =>
        FormattableString.Invariant($"carcass\t{prefab}\t{x:0.##}\t{y:0.##}\t{z:0.##}");

    private static void Container(SceneLoot loot, JsonElement entry, JsonElement inside)
    {
        (float x, float y, float z) at = At(entry);
        string guid = String(entry, "m_Guid");
        // some cabinets belong to another version of the place and can never be opened, though loot is noted for them
        if (String(entry, "m_PrefabName").Contains("InaccessibleGear", StringComparison.Ordinal)
            || !Flag(inside, "m_InspectedProxy") && !Flag(inside, "m_RolledSpawnChanceProxy") && MissionOf(inside) == "")
            return;
        using JsonDocument? bolt = Text(inside, "m_LockSerialized");
        using JsonDocument? safe = Text(inside, "m_SafeCrackingSerialized");
        bool locked = IsLocked(bolt) || safe != null && !Flag(safe.RootElement, "m_CrackedProxy") || Flag(inside, "m_CanNeverBeOpened");
        loot.Containers.Add(new ContainerLeft(guid, String(entry, "m_PrefabName"), Flag(inside, "m_InspectedProxy"), locked, at.x, at.y, at.z)
        {
            Mission = MissionOf(inside),
            Needs = safe != null && !Flag(safe.RootElement, "m_CrackedProxy") ? "Safe" : "",
        });
        // what the game has already decided is in there
        foreach (JsonElement name in List(inside, "m_GearToInstantiateSerialized"))
        {
            if (name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } prefab)
                loot.Items.Add(new ItemLeft(prefab, 1, at.x, at.y, at.z, guid, false));
        }
        foreach (JsonElement item in List(inside, "m_SerializedItems"))
        {
            using JsonDocument? gear = Text(item, "m_SerializedGear");
            if (gear == null)
                continue;
            ItemLeft left = Item(item, gear.RootElement, at, guid);
            // the game marks a thing itself when a quest keeps it
            if (Flag(gear.RootElement, "m_LockedInContainer") || left.Mine && Flag(inside, "m_CanNeverBeOpened"))
                loot.Lost += left.Units;
            else
                loot.Items.Add(left);
        }
    }

    private static ItemLeft Item(JsonElement entry, JsonElement gear, (float x, float y, float z) at, string container)
    {
        int units = 1;
        using JsonDocument? stack = Text(gear, "m_StackableItemSerialized");
        if (stack != null && stack.RootElement.TryGetProperty("m_UnitsProxy", out JsonElement n) && n.TryGetInt32(out int count))
            units = Math.Max(1, count);
        bool mine = Flag(gear, "m_HasBeenOwnedByPlayer") || Flag(gear, "m_BeenInPlayerInventoryProxy");
        return new ItemLeft(String(entry, "m_PrefabName"), units, at.x, at.y, at.z, container, mine) { Mission = MissionOf(gear) };
    }

    private static string MissionOf(JsonElement thing)
    {
        using JsonDocument? mission = Text(thing, "m_MissionObjectSerialized");
        return mission == null ? "" : String(mission.RootElement, "m_Id");
    }

    /// <summary>The game leaves the state out when it's still locked.</summary>
    private static bool IsLocked(JsonDocument? bolt)
    {
        if (bolt == null)
            return false;
        if (!bolt.RootElement.TryGetProperty("m_LockStateProxy", out JsonElement state))
            return true;
        return state.ValueKind == JsonValueKind.String ? state.GetString() == "Locked" : state.TryGetInt32(out int n) && n == 0;
    }

    /// <summary>Mission id, active, finished; and the objectives, from the "global" entry.</summary>
    public static List<(string id, bool active, bool done)> Missions(byte[] packedGlobal)
    {
        using JsonDocument save = JsonDocument.Parse(Unpack(packedGlobal));
        return Inner(save.RootElement, "m_StoryMissionDataSerialized", "m_MissionInfo")
            .Select(m => (String(m, "missionID"), Flag(m, "isActive"), Flag(m, "completedSuccessfully"))).ToList();
    }

    // ---- small readers that take missing things for empty ones ----

    private static JsonDocument? Text(JsonElement of, string name)
    {
        if (of.ValueKind != JsonValueKind.Object || !of.TryGetProperty(name, out JsonElement text) || text.ValueKind != JsonValueKind.String)
            return null;
        string value = text.GetString() ?? "";
        if (value.Length < 2 || value[0] is not ('{' or '['))
            return null;
        JsonDocument read = JsonDocument.Parse(value);
        if (read.RootElement.ValueKind == JsonValueKind.Object)
            return read;
        read.Dispose();
        return null;
    }

    private static IEnumerable<JsonElement> Inner(JsonElement root, string part, string list)
    {
        using JsonDocument? text = Text(root, part);
        if (text == null)
            yield break;
        foreach (JsonElement entry in List(text.RootElement, list))
        {
            if (entry.ValueKind == JsonValueKind.Object)
                yield return entry;
        }
    }

    private static IEnumerable<JsonDocument> Strings(JsonElement root, string part)
    {
        using JsonDocument? text = Text(root, part);
        if (text == null)
            yield break;
        foreach (JsonElement entry in List(text.RootElement, "strings"))
        {
            if (entry.ValueKind != JsonValueKind.String || entry.GetString() is not { Length: > 1 } value || value[0] != '{')
                continue;
            using JsonDocument read = JsonDocument.Parse(value);
            yield return read;
        }
    }

    private static IEnumerable<JsonElement> List(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static bool Flag(JsonElement of, string name) => of.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static string String(JsonElement of, string name) =>
        of.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static (float x, float y, float z) At(JsonElement of)
    {
        if (!of.TryGetProperty("m_Position", out JsonElement p) || p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 3)
            return default;
        return (p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle());
    }
}

/// <summary>Which quest is which, and how far it is, from the list the journal keeps.</summary>
internal static class Quests
{
    /// <summary>English journal title, mission id, episode.</summary>
    private static readonly (string title, string id, int episode)[] All =
    {
        ("Paradise Lost", "01LeaveMilton", 1),
        ("Milton Supply Caches", "sideMiltonHiddenCaches", 1),
        ("Highway Robbery", "side_HiddenFlareGun", 1),
        ("Convict Caches", "side_ConvictCaches", 4),
        ("One Last Thing", "side_LilysGrave", 1),
        ("Milton Safety Deposit Box Keys", "side_DepositBoxKeys", 1),
        ("Forge Blueprints", "side_ForgeBlurprints", 2),
        ("Blackrock Lockers", "side_BlackrockLockers", 4),
        ("Aurora Hatch", "side_AuroraHatch", 2),
        ("Forest Talker Supply Caches", "side_ForestTalkersCaches", 2),
        ("What One Man Can Do", "02BearHunt", 2),
        ("The Grey Mother", "01GreyMother", 1),
        ("Extra Supplies", "side_GMExtraSupplies", 1),
        ("The Basics of Survival", "02School_milton", 1),
        ("Survival School", "02School", 2),
        ("Mystery Lake Supply Caches", "sideEP2HiddenCaches", 2),
        ("Hidden Cache", "ClearCutHiddenCache", 2),
        ("Hidden Cache", "TracksEntHiddenCache", 2),
        ("Hidden Cache", "TreeRoots_FM_HiddenCache", 2),
        ("Hidden Cache", "RavineEnd_RW_HiddenCache", 2),
        ("Hidden Cache", "AlansCaveHiddenCache", 2),
        ("Hidden Cache", "HunterLodge_RW_HiddenCache", 2),
        ("Signal to Noise", "02RadioTowers", 2),
        ("The Wounded Trapper", "02GetMeds", 2),
        ("The Best Defense", "02SpearQuest", 2),
        ("Tall Tales", "TallTales", 3),
        ("Dark Star", "PrisonLore", 4),
        ("Lake Gunshots", "side_LakeGunshots", 2),
        ("Joplin's Bunker Raid", "side_Bunkers", 3),
        ("Molly's Gift", "BlueFlares", 3),
        ("Finding a Rifle", "02ArmingWill", 2),
        ("Survivors", "side_Survivors", 3),
        ("Hank's Hatch", "side_HankHatch", 2),
        ("A Riddle Among the Shadows", "ForestTalkers", 4),
        ("Church Artifact", "Church", 3),
        ("Lost Power Workers", "LostWorkers", 4),
        ("Forest Talkers", "PVForestTalkers", 3),
        ("Blackrock", "Blackrock", 3),
        ("Blackrock Rumours", "Rumours", 4),
        ("Do No Harm", "03Triage", 3),
        ("Coming Storm", "03Whiteout", 3),
        ("The Power Plant", "04Power", 4),
        ("Donner", "04Escape", 4),
        ("Prologue", "04Prologue", 4),
        ("Fallen Star", "03CrashSite", 3),
        ("The Detonators", "04Mine", 4),
        ("Memories", "00hangar", 1),
        ("Aftermath", "03LeavePV", 3),
        ("The Crash", "01AstridSearch", 1),
        ("Survival of the Fittest", "critPath_surviveCrash", 1),
        ("Blackrock Blues", "04Mathis", 4),
        ("Trauma", "03Molly", 3),
        ("Renewed Hope", "critPath_toSignalHill", 2),
    };

    private static readonly System.Text.RegularExpressions.Regex Ending = new(@"\s*(\(Episode \d\)|, Episode \d)\s*$");

    public static bool TryGet(string title, IReadOnlyDictionary<string, QuestState> listed, int episode, out QuestState state)
    {
        state = QuestState.NotStarted;
        title = Ending.Replace(title ?? "", "").Trim();
        bool known = false, active = false, done = false;
        foreach ((_, string id, int part) in All.Where(q => string.Equals(q.title, title, StringComparison.OrdinalIgnoreCase)))
        {
            known = true;
            QuestState now = Of(id, part, listed, episode);
            active |= now == QuestState.Active;
            done |= now == QuestState.Done;
        }
        state = active ? QuestState.Active : done ? QuestState.Done : QuestState.NotStarted;
        return known;
    }

    /// <summary>The ids of a journal title that are listed right now, the ones in progress only.</summary>
    public static string ActiveId(string title, IReadOnlyDictionary<string, QuestState> listed)
    {
        title = Ending.Replace(title ?? "", "").Trim();
        return All.Where(q => string.Equals(q.title, title, StringComparison.OrdinalIgnoreCase)).Select(q => q.id)
            .FirstOrDefault(id => listed.TryGetValue(id, out QuestState s) && s == QuestState.Active) ?? "";
    }

    private static QuestState Of(string id, int part, IReadOnlyDictionary<string, QuestState> listed, int episode)
    {
        if (listed.TryGetValue(id, out QuestState state))
            return state;
        if (episode > part)
            return QuestState.Done; // that episode is behind you
        // two stretches of the story have no entry in the journal of their own
        if (id == "critPath_surviveCrash")
            return listed.ContainsKey("01GreyMother") || Is("01AstridSearch", QuestState.Done) ? QuestState.Done
                : listed.ContainsKey("01AstridSearch") ? QuestState.Active : QuestState.NotStarted;
        if (id == "critPath_toSignalHill")
            return Is("02RadioTowers", QuestState.Done) ? QuestState.Active : QuestState.NotStarted;
        return QuestState.NotStarted;

        bool Is(string other, QuestState wanted) => listed.TryGetValue(other, out QuestState s) && s == wanted;
    }

    public static QuestState From(bool active, bool done) => done ? QuestState.Done : active ? QuestState.Active : QuestState.Done; // listed but closed
}
