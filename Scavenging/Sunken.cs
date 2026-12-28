using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace ItemOutlines;

/// <summary>
/// The game sometimes leaves a loose item mostly under the ground, where the outline shows it but the game's aim hits
/// the ground first, so it can't be picked up. When you come near such an item, it is lifted straight up until it
/// rests on the ground above it.
///
/// Only things nobody has touched are moved: never anything you owned or placed, nothing the story needs, no scenery.
/// The item only moves up, at most a metre, onto ground that was found right above it, and not if anything is in the
/// way. The game saves the new place like any other item's place.
/// </summary>
internal static class Sunken
{
    private const int GroundLayer = 8, PlayerLayer = 14;
    private const float MostlyUnder = 0.6f;  // this share of its height is below the ground
    private const float CentreUnder = 0.03f; // and its middle is this deep, so things that lie snugly in the snow stay
    private const float MaxLift = 1f;

    public static bool On = true;
    public static int Lifted, Blocked; // shows up in reports
    private static MelonLogger.Instance? log;
    private static int notes = 12;
    private static bool stopped;

    public static void Init(MelonLogger.Instance to) => log = to;

    /// <summary>Looks at a thing that has just come near, once. Its Low and High must be up to date.</summary>
    /// <returns>False if it should be looked at again: something was in the way.</returns>
    public static bool Check(Spotted spotted)
    {
        if (stopped || spotted.Item == null)
            return true;
        if (!On)
            return false;
        try
        {
            return Lift(spotted, spotted.Item);
        }
        catch (Exception ex)
        {
            stopped = true;
            log?.Error($"Sunken items are left alone until the next launch after an unexpected problem: {ex}");
            return true;
        }
    }

    private static bool Lift(Spotted spotted, GearItem item)
    {
        if (spotted.Rank == Rank.Quest || item.m_RequiredForMission || item.m_MissionObject != null)
            return true; // the story's own things stay exactly where the story put them
        if (item.m_NonInteractive || item.m_InPlayerInventory || item.m_InsideContainer || item.m_HasBeenOwnedByPlayer || item.m_ItemLooted || item.m_Bed != null)
            return true;

        Vector3 low = spotted.Low, high = spotted.High;
        float height = high.y - low.y, middleY = (low.y + high.y) / 2f;
        float x = (low.x + high.x) / 2f, z = (low.z + high.z) / 2f;
        if (height <= 0f || height > 2f)
            return true;

        // the ground right above the middle of the item, looking down from a metre above its top
        if (!Ground(x, high.y + MaxLift, z, MaxLift + height, out float surface))
            return true;
        bool whollyUnder = high.y < surface + 0.01f;
        bool mostlyUnder = surface - low.y >= MostlyUnder * height && surface - middleY > CentreUnder;
        if (!whollyUnder && !mostlyUnder)
            return true;

        // on a slope the ground is higher on one side: rest on the highest of it
        float halfX = (high.x - low.x) * 0.35f, halfZ = (high.z - low.z) * 0.35f, top = surface;
        for (int i = 0; i < 4; i++)
        {
            float sx = x + (i < 2 ? halfX : -halfX), sz = z + (i % 2 == 0 ? halfZ : -halfZ);
            if (Ground(sx, high.y + MaxLift, sz, MaxLift + height, out float there) && there > top)
                top = there;
        }
        float lift = top - low.y - Math.Min(0.02f, 0.2f * height); // it settles a little into the snow
        if (lift <= 0.005f || lift > MaxLift)
            return true;

        // nothing may be where it is going: a rock, a wreck, a wall
        Vector3 middle = new(x, middleY + lift + 0.2f * height + 0.03f, z);
        Vector3 half = new(Math.Max(0.01f, (high.x - low.x) * 0.45f), Math.Max(0.01f, height * 0.3f), Math.Max(0.01f, (high.z - low.z) * 0.45f));
        int others = ~((1 << item.gameObject.layer) | (1 << PlayerLayer));
        if (Physics.CheckBox(middle, half, Quaternion.identity, others, QueryTriggerInteraction.Ignore))
        {
            Blocked++;
            Note($"{item.name} is {surface - middleY:0.00} m under the ground, but something is in the way above it, so it stays for now.");
            return false;
        }

        Transform place = item.transform;
        Vector3 was = place.position;
        place.position = new Vector3(was.x, was.y + lift, was.z);
        spotted.UpdateBounds();
        Lifted++;
        Note($"Lifted {item.name} by {lift:0.00} m onto the ground at {was.x:0.0}, {was.y + lift:0.0}, {was.z:0.0}. It was {(whollyUnder ? "wholly" : "mostly")} under it.");
        return true;
    }

    /// <summary>The height of the open ground under a point, if the first ground below it is the terrain itself.</summary>
    private static bool Ground(float x, float fromY, float z, float reach, out float height)
    {
        height = 0f;
        if (!Physics.Raycast(new Vector3(x, fromY, z), new Vector3(0f, -1f, 0f), out RaycastHit hit, reach, 1 << GroundLayer, QueryTriggerInteraction.Ignore))
            return false;
        Collider? ground = hit.collider;
        if (ground == null)
            return false;
        string kind = ground.GetIl2CppType().Name;
        if (kind != "TerrainCollider" && ground.gameObject.name.IndexOf("Terrain", StringComparison.OrdinalIgnoreCase) < 0)
            return false; // a floor, a rock or a wreck: things lie on those as they should
        height = hit.point.y;
        return true;
    }

    private static void Note(string text)
    {
        if (notes-- > 0)
            log?.Msg(text);
    }
}
