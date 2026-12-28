using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.AI;

namespace Journeys;

/// <summary>
/// The wolves of the region as the game has them now: the grounds that are in use, with wolves left in them. An ambush
/// uses a wolf of the ground you're in, so it belongs there, counts as one of them, and behaves like any other.
/// </summary>
internal static class Wolves
{
    private const float Closest = 26f, Furthest = 46f;

    private static readonly System.Random dice = new();
    private static readonly Dictionary<int, SpawnRegion> regions = new();
    private static readonly List<BaseAi> coming = new();
    private static float noticeAt = -1f, checkAt = -1f;
    private static MelonLogger.Instance log = null!;
    private static NavMeshPath? way;
    private static string trouble = "";
    private static bool blind;

    /// <summary>What the last ambush was, for the words on the screen: "bear", "pack" or "wolf".</summary>
    public static string Kind { get; private set; } = "";

    public static void Install(MelonLogger.Instance logger) => log = logger;

    /// <summary>Every ground that has wolves at the moment. What the story opens later isn't there yet, so it isn't in it.</summary>
    public static List<HuntingGround> Grounds()
    {
        List<HuntingGround> grounds = new();
        regions.Clear();
        var all = GameManager.GetSpawnRegionManager()?.m_SpawnRegions;
        for (int i = 0; all != null && i < all.Count; i++)
        {
            SpawnRegion region = all[i];
            if (region == null || !region.gameObject.activeInHierarchy || region.m_AiSubTypeSpawned != AiSubType.Wolf || Left(region) <= 0)
                continue;
            Vector3 at = region.transform.position;
            HuntingGround ground = new() { Id = regions.Count, X = at.x, Z = at.z, Radius = Mathf.Clamp(region.m_Radius, 10f, 200f) };
            AddPaths(region, ground);
            regions[ground.Id] = region;
            grounds.Add(ground);
        }
        return grounds;
    }

    private static int Left(SpawnRegion region)
    {
        int most = GameManager.GetTimeOfDayComponent().IsNight() ? region.GetMaxSimultaneousSpawnsNight() : region.GetMaxSimultaneousSpawnsDay();
        return Math.Max(Alive(region) != null ? 1 : 0, most - region.m_NumTrapped - region.m_NumRespawnsPending);
    }

    private static void AddPaths(SpawnRegion region, HuntingGround ground)
    {
        var paths = region.m_PathManagers;
        for (int i = 0; paths != null && i < paths.Length; i++)
        {
            var points = paths[i] != null ? paths[i].waypoints : null;
            Vector3? before = null;
            for (int j = 0; points != null && j < points.Length; j++)
            {
                if (points[j] == null)
                    continue;
                Vector3 at = points[j].position;
                if (before is Vector3 last)
                {
                    int parts = Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(last, at) / 20f), 1, 30);
                    for (int k = 1; k < parts; k++)
                        ground.Paths.Add((Mathf.Lerp(last.x, at.x, (float)k / parts), Mathf.Lerp(last.z, at.z, (float)k / parts)));
                }
                ground.Paths.Add((at.x, at.z));
                before = at;
            }
        }
    }

    private static BaseAi? Alive(SpawnRegion region)
    {
        var spawns = region.m_Spawns;
        for (int i = 0; spawns != null && i < spawns.Count; i++)
        {
            if (spawns[i] != null && Usable(spawns[i]) && !coming.Contains(spawns[i]))
                return spawns[i];
        }
        return null;
    }

    private static bool Usable(BaseAi wolf) => wolf.gameObject.activeInHierarchy && wolf.m_CurrentHP > 0f && wolf.GetAiMode() is not (AiMode.Dead or AiMode.Struggle or AiMode.Disabled or AiMode.ScriptedSequence);

    /// <summary>How keen they are right now: 1 by day, more at night and when you carry something they smell.</summary>
    public static float Keen()
    {
        float keen = GameManager.GetTimeOfDayComponent().IsNight() ? 1.5f : 1f;
        Inventory? pack = GameManager.GetInventoryComponent();
        if (pack != null)
            keen *= 1f + Mathf.Clamp(pack.GetCurrentTotalScentIntensity() / 100f, 0f, 0.7f);
        return keen;
    }

    /// <summary>Whether wolves attack at all here: not in a blizzard, and not when the game's difficulty rules it out.</summary>
    public static bool About()
    {
        ExperienceModeManager? mode = GameManager.GetExperienceModeManagerComponent();
        return !GameManager.GetWeatherComponent().IsBlizzard() && (mode == null || !mode.GetWildlifeNotAttackUnprovoked());
    }

    public static bool Roll(float chance) => dice.NextDouble() < chance;

    /// <summary>An animal that is after you right now. You can't travel away from a fight.</summary>
    public static bool AfterYou()
    {
        Vector3 you = GameManager.GetPlayerTransform().position;
        var all = BaseAiManager.m_BaseAis;
        for (int i = 0; all != null && i < all.Count; i++)
        {
            BaseAi animal = all[i];
            if (animal == null || !animal.gameObject.activeInHierarchy || animal.GetAiMode() is not (AiMode.Attack or AiMode.Stalking or AiMode.HoldGround or AiMode.PassingAttack or AiMode.JoinPack))
                continue;
            AiTarget target = animal.m_CurrentTarget;
            if (target != null && target.IsPlayer() && Vector3.Distance(animal.transform.position, you) < 90f)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Brings a wolf to where it can see you, far enough away for you to do something about it. False when there's no
    /// good spot or no wolf, and then the trip just goes on.
    /// </summary>
    public static bool Ambush(HuntingGround ground, Vector3 you, Vector3 ahead, Plan plan, out Vector3 from)
    {
        from = default;
        coming.Clear();
        noticeAt = checkAt = -1f;
        if (!regions.TryGetValue(ground.Id, out SpawnRegion? region) || region == null || !region.gameObject.activeInHierarchy)
            return false;
        // a pack, whatever the ground usually lets out at once: being caught on the road is meant to hurt
        int left = Left(region), wanted = (region.m_WolfTypeSpawned == WolfType.Timberwolf ? 4 : 2 + dice.Next(3)) + (Keen() > 1.4f ? 1 : 0);
        if (left <= 0)
            return false;
        if (!Place(you, ahead, plan, out Vector3 spot))
        {
            log.Msg($"Wolves: no good spot for one around {you.x:0}, {you.y:0}, {you.z:0} ({trouble}), so none came yet.");
            return false;
        }
        if (Bear(you, spot, plan))
        {
            from = coming[0].transform.position;
            Kind = "bear";
            log.Msg($"Wolves: a bear instead, at {from.x:0}, {from.y:0}, {from.z:0}, {Vector3.Distance(from, you):0} m away.");
            return true;
        }
        List<Vector3> spots = new() { spot };
        for (int i = 0; i < wanted; i++)
        {
            Vector3 to = spot;
            if (i > 0)
            {
                // each from its own side if there's room, otherwise next to the first
                bool own = false;
                for (int k = 0; k < 3 && !own; k++)
                    own = Place(you, ahead, plan, out to) && spots.TrueForAll(s => Vector3.Distance(s, to) > 6f);
                if (!own)
                {
                    to = spot + Quaternion.Euler(0f, 90f * i, 0f) * Vector3.forward * 6f;
                    if (!plan.Look(to.x, spot.y + 4f, to.z, 9f, out float y, out _))
                        continue;
                    to.y = y;
                    if (!Walkable(to, 3f, out to))
                        continue;
                }
                spots.Add(to);
            }
            BaseAi? wolf = Bring(region, to, you, plan, true);
            if (wolf == null)
                break;
            coming.Add(wolf);
        }
        if (coming.Count == 0)
            return false;
        from = coming[0].transform.position;
        Kind = coming.Count > 1 ? "pack" : "wolf";
        log.Msg($"Wolves: {coming.Count} {(coming[0].IsTimberwolf() ? "timberwolves" : "of the wolves")} from the ground at {ground.X:0}, {ground.Z:0} at {from.x:0}, {from.y:0}, {from.z:0}, {Vector3.Distance(from, you):0} m away; {left} left there.");
        return true;
    }

    /// <summary>One of the ground's wolves to this spot: one that is about already, or one that wasn't out yet.</summary>
    private static BaseAi? Bring(SpawnRegion region, Vector3 spot, Vector3 you, Plan plan, bool mayMove)
    {
        BaseAi? wolf = mayMove ? Alive(region) : null;
        bool fresh = wolf == null;
        if (fresh)
            wolf = region.InstantiateSpawn(spot, Quaternion.LookRotation(Flat(you - spot)), AiMode.Wander, region.m_WildlifeMode);
        if (wolf == null)
            return null;
        MoveAgent agent = wolf.GetMoveAgent();
        bool there = agent != null && agent.Warp(spot, 4f, true, -1);
        float away = Vector3.Distance(wolf.transform.position, you);
        if ((there || fresh) && away > Closest - 8f && away < Furthest + 15f)
            return wolf;
        log.Msg($"Wolves: one isn't where it should be ({away:0} m away, moved {there}, new {fresh}), so it stays out of it.");
        if (fresh)
        {
            wolf.SetAiMode(AiMode.Flee); // never seen; the game keeps it for later, like any that went out of sight
            wolf.Despawn();
        }
        return null;
    }

    /// <summary>
    /// Where a bear lives nearby and isn't out, it may come in place of the wolves. Always a new one from its own
    /// ground: a bear that is out already is left alone, and so is everything while the story has a bear of its own about.
    /// </summary>
    private static bool Bear(Vector3 you, Vector3 spot, Plan plan)
    {
        var all = GameManager.GetSpawnRegionManager()?.m_SpawnRegions;
        SpawnRegion? den = null;
        float nearest = float.MaxValue;
        for (int i = 0; all != null && i < all.Count; i++)
        {
            SpawnRegion region = all[i];
            if (region == null || !region.gameObject.activeInHierarchy || region.m_AiSubTypeSpawned != AiSubType.Bear)
                continue;
            float away = Mathf.Max(0f, Vector3.Distance(Flat(region.transform.position - you), Vector3.zero) - Mathf.Clamp(region.m_Radius, 10f, 200f));
            if (away < nearest && Alive(region) == null && Left(region) > 0)
                (den, nearest) = (region, away);
        }
        if (den == null || !Roll(nearest < 150f ? 0.6f : nearest < 600f ? 0.25f : 0.08f))
            return false;
        var animals = BaseAiManager.m_BaseAis;
        for (int i = 0; animals != null && i < animals.Count; i++)
        {
            if (animals[i] != null && animals[i].GetComponent<BearHuntAiRedux>() != null)
                return false;
        }
        BaseAi? bear = Bring(den, spot, you, plan, false);
        if (bear == null)
            return false;
        coming.Add(bear);
        return true;
    }

    private static Vector3 Flat(Vector3 way) => new(way.x, 0f, way.z);

    /// <summary>
    /// The nearest spot animals can walk on. Not AiUtils.FindNearestGroundAndNavmeshFor: that one looks straight down from
    /// exactly the point it's given, so a point on the ground finds nothing.
    /// </summary>
    private static bool Walkable(Vector3 at, float within, out Vector3 point)
    {
        point = at;
        if (NavMesh.SamplePosition(at, out NavMeshHit hit, within, NavMesh.AllAreas))
            point = hit.position;
        else
            return false;
        return true;
    }

    /// <summary>Whether an animal can walk from there to here, and not by a way around that takes it half a minute.</summary>
    private static bool Joined(Vector3 there, Vector3 here)
    {
        if (blind)
            return true;
        try
        {
            way ??= new NavMeshPath();
            if (!NavMesh.CalculatePath(there, here, NavMesh.AllAreas, way) || way.status != NavMeshPathStatus.PathComplete)
                return false;
        }
        catch (Exception ex)
        {
            blind = true; // then only the ground counts
            log.Warning($"Wolves: can't look for their way to you: {ex.Message}");
            return true;
        }
        var corners = way.corners;
        float metres = 0f;
        for (int i = 1; i < corners.Length; i++)
            metres += Vector3.Distance(corners[i - 1], corners[i]);
        return metres < Vector3.Distance(there, here) * 2f + 15f;
    }

    /// <summary>
    /// Somewhere ahead or to the side, on ground the animals walk on, with a way to you, and best where you can see it.
    /// When there's nothing like that, anywhere around you and a little nearer or further.
    /// </summary>
    private static bool Place(Vector3 you, Vector3 ahead, Plan plan, out Vector3 spot)
    {
        spot = default;
        trouble = "";
        if (!Walkable(you, 2f, out Vector3 feet))
        {
            trouble = "animals can't get to where you are";
            return false;
        }
        bool any = false;
        int bare = 0, steep = 0, off = 0, apart = 0;
        Vector3 forward = Flat(ahead).normalized;
        for (int i = 0; i < 60; i++)
        {
            bool wide = i >= 30;
            if (wide && any)
                return true;
            float turn = wide ? 360f * (float)dice.NextDouble() : (25f + 75f * (float)dice.NextDouble()) * (dice.Next(2) == 0 ? -1f : 1f);
            float far = Mathf.Lerp(wide ? Closest : Closest + 4f, wide ? Furthest + 6f : Furthest, (float)dice.NextDouble());
            Vector3 to = you + Quaternion.Euler(0f, turn, 0f) * forward * far;
            if (!plan.Look(to.x, you.y + 25f, to.z, 50f, out float y, out float flat))
            {
                bare++;
                continue;
            }
            if (flat < (wide ? 0.65f : 0.75f))
            {
                steep++;
                continue;
            }
            to.y = y;
            if (!Walkable(to, 3f, out Vector3 floor))
            {
                off++;
                continue;
            }
            float away = Vector3.Distance(floor, you);
            if (away < Closest - 2f || away > Furthest + 10f)
                continue;
            if (!Joined(floor, feet))
            {
                apart++;
                continue;
            }
            spot = floor;
            any = true;
            if (!Physics.Linecast(you + Vector3.up * 1.5f, floor + Vector3.up * 0.8f, plan.Solid, QueryTriggerInteraction.Ignore))
                return true;
        }
        trouble = any ? "" : $"no ground {bare}, too steep {steep}, not for animals {off}, no way to you {apart}";
        return any;
    }

    /// <summary>You're standing there and can see again: now it notices you.</summary>
    public static void Release(float after) => noticeAt = coming.Count > 0 ? Time.time + after : -1f;

    public static void Tick()
    {
        if (noticeAt >= 0f && Time.time >= noticeAt)
        {
            noticeAt = -1f;
            foreach (BaseAi wolf in coming)
            {
                if (wolf == null || !Usable(wolf))
                    continue;
                wolf.ForceSetPlayerTarget();
                wolf.ChangeModeWhenTargetDetected(); // from here on it's the game's own animal
            }
            checkAt = Time.time + 1.5f;
        }
        if (checkAt >= 0f && Time.time >= checkAt)
        {
            checkAt = -1f;
            foreach (BaseAi wolf in coming)
            {
                if (wolf == null || !Usable(wolf))
                    continue;
                AiMode mode = wolf.GetAiMode();
                if (mode is AiMode.Wander or AiMode.WanderPaused or AiMode.Idle or AiMode.FollowWaypoints or AiMode.Sleep or AiMode.None)
                {
                    wolf.ForceSetPlayerTarget();
                    wolf.SetAiMode(AiMode.Stalking);
                }
                log.Msg($"Wolves: it noticed you, {mode}, now {wolf.GetAiMode()}, {Vector3.Distance(wolf.transform.position, GameManager.GetPlayerTransform().position):0} m away.");
            }
            coming.Clear();
        }
    }

    public static void Forget()
    {
        coming.Clear();
        noticeAt = checkAt = -1f;
    }
}
