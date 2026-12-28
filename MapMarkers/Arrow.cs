using System;
using Il2Cpp;
using UnityEngine;

namespace MapMarkers;

/// <summary>
/// Shows where you are, in the style of the map: a chalk arrow with a faint view cone, or a round mark while you're
/// inside. The game sets its own arrow once, when the map opens; this one follows you every frame and keeps its size.
/// </summary>
internal sealed class Arrow
{
    private const float Size = 34f, ConeSize = 104f, RingFrom = 26f, RingTo = 92f;
    private const float Beat = 2.6f; // seconds between two rings

    private readonly Panel_Map map;
    private readonly GameObject root;
    private readonly string region;
    private readonly Transform turning;
    private readonly UITexture arrow, spot, cone, ring;
    private readonly bool outside; // you're in the region this map shows
    private readonly float started = Time.unscaledTime;
    private Vector2 at;
    private float angle, size = 1f;
    private bool placed;

    public UISprite? Old { get; }

    public Arrow(Panel_Map map, GameObject parent, string region, Atlas atlas, Ui.Maker make, int depth)
    {
        this.map = map;
        this.region = region;
        outside = GameManager.m_ActiveSceneIsRegion && map.GetMapNameOfCurrentScene() == region;
        Old = map.m_PlayerIcon != null ? map.m_PlayerIcon.GetComponent<UISprite>() : null;

        root = NGUITools.AddChild(parent);
        root.name = "You";
        GameObject inner = NGUITools.AddChild(root);
        turning = inner.transform;
        Texture2D sheet = atlas.PlayerSheet();
        Rect Cell(int i) => new(i * 0.25f, 0f, 0.25f, 1f);
        cone = make(inner, "View", sheet, Cell(2), ConeSize, ConeSize, depth, new Color(1f, 0.97f, 0.9f, 0.5f));
        ring = make(root, "Ring", sheet, Cell(3), RingFrom, RingFrom, depth + 1, Color.white);
        arrow = make(inner, "Arrow", sheet, Cell(0), Size, Size, depth + 2, Color.white);
        spot = make(root, "Inside", sheet, Cell(1), Size, Size, depth + 2, Color.white);
        arrow.enabled = cone.enabled = outside;
        spot.enabled = !outside;
        root.SetActive(false);
    }

    /// <summary>Called after the game and the zoom have placed the map for this frame.</summary>
    public void Follow(float zoom, float close)
    {
        bool shown = map.m_PlayerIcon != null && map.m_PlayerIcon.gameObject.activeSelf; // the game knows when it shouldn't be seen
        if (root.activeSelf != shown)
            root.SetActive(shown);
        if (!shown)
            return;

        Vector2 to;
        float turn = angle;
        Transform? you = outside ? GameManager.GetPlayerTransform() : null;
        if (you != null)
        {
            Vector3 spotOnMap = map.WorldPositionToMapPosition(region, you.position);
            to = new Vector2(spotOnMap.x, spotOnMap.y);
            Camera eye = GameManager.GetMainCamera();
            turn = map.WorldRotationToMapRotation(region, (eye != null ? eye.transform : you).rotation).eulerAngles.z;
        }
        else
        {
            // inside, the game keeps the spot where you went in
            Vector3 door = root.transform.parent.InverseTransformPoint(map.m_PlayerIcon!.position);
            to = new Vector2(door.x, door.y);
        }

        float ease = 1f - Mathf.Exp(-22f * Time.unscaledDeltaTime);
        at = placed ? Vector2.Lerp(at, to, ease) : to;
        angle = placed ? Mathf.LerpAngle(angle, turn, ease) : turn;
        placed = true;

        size = Mathf.Clamp(Mathf.Sqrt(close), 0.8f, 1.25f) / Mathf.Max(0.01f, zoom);
        // inside, it sits just above the building, so the number on it stays readable
        root.transform.localPosition = new Vector3(at.x, at.y + (outside ? 0f : 17f * size), 0f);
        root.transform.localScale = new Vector3(size, size, 1f);
        turning.localRotation = Quaternion.Euler(0f, 0f, angle);

        // a soft ring now and then; clear right after opening the map, so you find yourself at once
        float age = Time.unscaledTime - started, step = Mathf.Repeat(age, Beat) / Beat;
        float strong = age < Beat ? 0.85f : 0.3f;
        float wide = Mathf.Lerp(RingFrom, RingTo, 1f - (1f - step) * (1f - step));
        ring.transform.localScale = new Vector3(wide / RingFrom, wide / RingFrom, 1f);
        ring.color = new Color(1f, 0.96f, 0.88f, strong * (1f - step) * (1f - step));
        if (Old != null && Old.enabled)
            Old.enabled = false; // this one is in its place now
    }
}
