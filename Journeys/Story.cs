using System;
using System.Collections.Generic;
using System.Diagnostics;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace Journeys;

/// <summary>
/// What the story needs you on foot for. A trip never walks you into a place the story watches (where a scene, a
/// cinematic or a line of yours can begin): it ends a few steps before it, and you walk in yourself. Once you've stood
/// in such a place it's known and trips pass through it, until the game is started again or the place is made anew.
/// It also knows the aurora, and whether you're saying something that matters right now.
/// </summary>
internal static class Story
{
    internal sealed class Watch
    {
        public Collider Area = null!;
        public int Id;
        public Vector3 Min, Max;
        public bool Exact;      // the game can tell how far a spot is from it; otherwise only its box is known
        public string What = "";
        public float Margin = Before;
    }

    public const float Before = 8f; // metres a trip ends before such a place
    private const float Inside = 0.6f; // a body's half width: this close is in it
    private static readonly List<Watch> watches = new();
    private static readonly Dictionary<int, Watch> byId = new();
    private static readonly HashSet<int> known = new();
    private static readonly List<Watch> fresh = new();
    private static string scene = "";
    private static float scanned = -100f, nextTick, nextAurora, nextVoice;
    private static int part = -1;
    private static bool aurora, speaking;
    private static readonly Stopwatch watch = new();

    public static bool Stops = true, NoAurora = true; // the settings
    private static bool broken, skyBroken, voiceBroken; // something of the game wasn't as expected: that part rests until the game is started again

    private static void Broke(ref bool part, string what, Exception ex)
    {
        part = true;
        MelonLogger.Warning($"Journeys: {what} couldn't be looked at, so trips go without it until the game is started again: {ex}");
    }

    public static int Count => watches.Count;

    public static void Forget()
    {
        watches.Clear();
        byId.Clear();
        known.Clear();
        fresh.Clear();
        (scene, scanned, part) = ("", -100f, -1);
    }

    /// <summary>The aurora is in the sky.</summary>
    public static bool Aurora()
    {
        if (!NoAurora || skyBroken)
            return false;
        if (Time.unscaledTime >= nextAurora)
        {
            nextAurora = Time.unscaledTime + 0.25f;
            try
            {
                AuroraManager sky = GameManager.GetAuroraManager();
                aurora = sky != null && sky.AuroraIsActive();
            }
            catch (Exception ex)
            {
                aurora = false;
                Broke(ref skyBroken, "the aurora", ex);
            }
        }
        return aurora;
    }

    /// <summary>You're saying something that matters; what you say about cold, hunger and the like doesn't count.</summary>
    public static bool Speaking()
    {
        if (!Stops || voiceBroken)
            return false;
        if (Time.unscaledTime >= nextVoice)
        {
            nextVoice = Time.unscaledTime + 0.25f;
            try
            {
                PlayerVoice voice = GameManager.GetPlayerVoiceComponent();
                Il2CppVoice.ActiveRequest? line = voice != null && voice.IsSpeaking() ? voice.GetActiveRequest() : null;
                speaking = line != null && line.m_Priority == Il2CppVoice.Priority.Critical;
            }
            catch (Exception ex)
            {
                speaking = false;
                Broke(ref voiceBroken, "what you say", ex);
            }
        }
        return speaking;
    }

    /// <summary>Every frame while you're on foot: a little of the looking, and where you stand.</summary>
    public static void Tick(MelonLogger.Instance log)
    {
        if (!Stops || broken)
            return;
        try
        {
            Step(log);
        }
        catch (Exception ex)
        {
            Broke(ref broken, "the places the story watches", ex);
        }
    }

    private static void Step(MelonLogger.Instance log)
    {
        string now = GameManager.m_ActiveScene ?? "";
        if (now != scene)
        {
            Forget();
            (scene, part) = (now, 0);
        }
        else if (part < 0 && Time.unscaledTime - scanned > 20f)
            part = 0;
        if (part >= 0)
        {
            // one kind a frame, so no frame gets long
            Take(part++);
            if (part >= Kinds)
                Done(log, false);
            return;
        }
        if (Time.unscaledTime < nextTick)
            return;
        nextTick = Time.unscaledTime + 1f;
        GameObject you = GameManager.GetPlayerObject();
        if (you != null)
            Stand(log, you.transform.position + Vector3.up * 0.9f);
    }

    /// <summary>All of the looking at once, where a longer frame isn't seen: on the map, when a road is ready or a trip runs.</summary>
    public static void Scan(MelonLogger.Instance log, float notOlderThan)
    {
        if (!Stops || broken)
            return;
        try
        {
            Whole(log, notOlderThan);
        }
        catch (Exception ex)
        {
            Broke(ref broken, "the places the story watches", ex);
        }
    }

    private static void Whole(MelonLogger.Instance log, float notOlderThan)
    {
        string now = GameManager.m_ActiveScene ?? "";
        if (now != scene)
        {
            Forget();
            scene = now;
        }
        else if (part < 0 && Time.unscaledTime - scanned < notOlderThan)
            return;
        watch.Restart();
        fresh.Clear();
        for (int i = 0; i < Kinds; i++)
            Take(i);
        Done(log, true);
    }

    private const int Kinds = 6;

    private static void Take(int kind)
    {
        if (kind == 0)
            fresh.Clear();
        switch (kind)
        {
            case 0:
                foreach (MissionTrigger one in UnityEngine.Object.FindObjectsOfType<MissionTrigger>())
                    Add(one, "a mission's");
                break;
            case 1:
                foreach (SendMissionEventTrigger one in UnityEngine.Object.FindObjectsOfType<SendMissionEventTrigger>())
                {
                    if (one != null && one.m_SendEventOnEnterTrigger)
                        Add(one, "an event's");
                }
                break;
            case 2:
                foreach (ScriptActionsTrigger one in UnityEngine.Object.FindObjectsOfType<ScriptActionsTrigger>())
                    Add(one, "a script's");
                break;
            case 3:
                foreach (LoadTimelineTrigger one in UnityEngine.Object.FindObjectsOfType<LoadTimelineTrigger>())
                    Add(one, "a scene's");
                break;
            case 4:
                foreach (TriggerVolumeSetBBValue one in UnityEngine.Object.FindObjectsOfType<TriggerVolumeSetBBValue>())
                    Add(one, "a note's");
                break;
            default:
                foreach (TriggerNoticeAstridsPack one in UnityEngine.Object.FindObjectsOfType<TriggerNoticeAstridsPack>())
                    Add(one, "a find's");
                break;
        }
    }

    private static void Add(MonoBehaviour one, string what)
    {
        if (one == null || !one.isActiveAndEnabled)
            return;
        // the game tells the script when you walk into a shape of its own, or into one below it if it has a body
        var shapes = one.GetComponent<Rigidbody>() != null ? one.GetComponentsInChildren<Collider>() : one.GetComponents<Collider>();
        foreach (Collider shape in shapes)
        {
            if (shape == null || !shape.enabled || !shape.isTrigger)
                continue;
            int id = shape.GetInstanceID();
            Bounds box = shape.bounds;
            if (!byId.TryGetValue(id, out Watch? kept) || kept.Area == null)
            {
                MeshCollider? mesh = shape.TryCast<MeshCollider>();
                kept = new Watch { Area = shape, Id = id, Exact = mesh == null || mesh.convex, What = what };
            }
            (kept.Min, kept.Max) = (box.min, box.max);
            fresh.Add(kept);
        }
    }

    private static void Done(MelonLogger.Instance log, bool atOnce)
    {
        int before = watches.Count;
        watches.Clear();
        byId.Clear();
        foreach (Watch one in fresh)
        {
            if (byId.TryAdd(one.Id, one))
                watches.Add(one);
        }
        fresh.Clear();
        // a place that was gone and is there again may be watched for something new
        known.RemoveWhere(id => !byId.ContainsKey(id));
        (scanned, part) = (Time.unscaledTime, -1);
        float took = atOnce ? (float)watch.Elapsed.TotalMilliseconds : 0f;
        if (watches.Count != before || took > 8f)
            log.Msg($"Story: {watches.Count} places are watched here, {known.Count} of them known{(atOnce ? $"; looking took {took:0.0} ms" : "")}.");
    }

    /// <summary>How far a spot is from it; 0 in it. "Far" and more when it's further than that, or gone.</summary>
    private static float Away(Watch one, Vector3 at, float far)
    {
        if (at.x < one.Min.x - far || at.x > one.Max.x + far || at.z < one.Min.z - far || at.z > one.Max.z + far || at.y < one.Min.y - far || at.y > one.Max.y + far)
            return float.MaxValue;
        if (one.Area == null || !one.Area.enabled || !one.Area.gameObject.activeInHierarchy)
            return float.MaxValue;
        if (!one.Exact)
        {
            float dx = MathF.Max(0f, MathF.Max(one.Min.x - at.x, at.x - one.Max.x)), dy = MathF.Max(0f, MathF.Max(one.Min.y - at.y, at.y - one.Max.y)), dz = MathF.Max(0f, MathF.Max(one.Min.z - at.z, at.z - one.Max.z));
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return Vector3.Distance(one.Area.ClosestPoint(at), at);
    }

    /// <summary>Where you stand you know: a trip may pass through it from now on.</summary>
    private static void Stand(MelonLogger.Instance log, Vector3 at)
    {
        foreach (Watch one in watches)
        {
            if (known.Contains(one.Id) || Away(one, at, Inside) > Inside)
                continue;
            known.Add(one.Id);
            log.Msg($"Story: you've been in {one.What} place at {(one.Min.x + one.Max.x) / 2f:0}, {(one.Min.z + one.Max.z) / 2f:0}; trips may pass it now.");
        }
    }

    /// <summary>
    /// For a road: the places before which it has to end. The ones you stand in are known from now on. One that you, or
    /// the road's first step, are close to is only kept clear of by about as much as now, so you can still travel away
    /// from it.
    /// </summary>
    public static List<Watch> Ahead(Vector3 feet, Vector3 start)
    {
        List<Watch> ahead = new();
        if (!Stops || broken)
            return ahead;
        try
        {
            Vector3 at = feet + Vector3.up * 0.9f, first = start + Vector3.up * 0.9f;
            foreach (Watch one in watches)
            {
                if (known.Contains(one.Id))
                    continue;
                float away = Away(one, at, 4000f);
                if (away <= Inside)
                {
                    known.Add(one.Id);
                    continue;
                }
                away = MathF.Min(away, Away(one, first, 4000f));
                if (away == float.MaxValue)
                    continue;
                one.Margin = MathF.Min(Before, MathF.Max(away - 1f, MathF.Min(1.5f, away - 0.05f)));
                ahead.Add(one);
            }
        }
        catch (Exception ex)
        {
            ahead.Clear();
            Broke(ref broken, "the places the story watches", ex);
        }
        return ahead;
    }

    /// <summary>A step of a road would come too close to one of them.</summary>
    public static bool Near(List<Watch> ahead, float x, float y, float z)
    {
        if (ahead.Count == 0 || broken || !Stops)
            return false;
        try
        {
            Vector3 at = new(x, y + 0.9f, z);
            foreach (Watch one in ahead)
            {
                if (one.Margin > 0f && Away(one, at, one.Margin) < one.Margin)
                    return true;
            }
        }
        catch (Exception ex)
        {
            Broke(ref broken, "the places the story watches", ex);
        }
        return false;
    }

    /// <summary>On a trip: a place that wasn't there when the road was made, or one the road didn't know, is close.</summary>
    public static bool Sudden(Vector3 feet)
    {
        if (!Stops || broken)
            return false;
        try
        {
            Vector3 at = feet + Vector3.up * 0.9f;
            foreach (Watch one in watches)
            {
                if (known.Contains(one.Id))
                    continue;
                // a little less than the road keeps, so a step between two of its spots doesn't count
                float margin = one.Margin - 0.75f;
                if (margin > 0f && Away(one, at, margin) < margin)
                    return true;
            }
        }
        catch (Exception ex)
        {
            Broke(ref broken, "the places the story watches", ex);
        }
        return false;
    }
}
