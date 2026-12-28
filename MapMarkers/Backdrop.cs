using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace MapMarkers;

/// <summary>
/// The detailed drawing that covers the game's own map. It's put in place soon after your save has loaded and stays
/// there while the map is closed, so the old map is never seen, not even for a moment.
/// </summary>
internal sealed class Backdrop
{
    private readonly List<UITexture> covered = new(); // the game's drawings that would show through
    private readonly Atlas atlas;
    private UITexture? paint;
    private Transform? sheet;
    private string region = "";
    private bool on = true;

    public Backdrop(Atlas atlas) => this.atlas = atlas;

    public bool Ready => paint != null && paint.enabled;
    public bool Exists => paint != null;

    /// <summary>Puts the drawing of a region in place. Quick when it's there already. Home is the region to keep at hand.</summary>
    public void Prepare(Panel_Map map, string wanted, string home)
    {
        Transform parent = map.m_SmallSpriteActiveObjects.parent;
        if (paint != null && region == wanted && sheet == parent)
            return;

        // the one that's on the screen, or, while the map is closed, the first with this name (they're all the same size)
        List<GameObject> same = new();
        UITexture? own = null;
        var maps = map.m_MapObjects;
        for (int i = 0; maps != null && i < maps.Count; i++)
        {
            if (maps[i] == null || maps[i].m_RegionName != wanted || maps[i].m_RegionMapObject == null)
                continue;
            same.Add(maps[i].m_RegionMapObject);
            UITexture? drawn = maps[i].m_RegionMapObject.GetComponent<UITexture>();
            if (drawn != null && (own == null || maps[i].m_RegionMapObject.activeSelf))
                own = drawn;
        }
        Texture2D? picture = own != null ? atlas.Drawing(wanted, home) : null;
        if (own == null || picture == null)
        {
            Remove();
            return;
        }

        if (paint == null || sheet != parent)
        {
            Remove();
            Shader? shader = map.m_SmallSpritePrefab.GetComponent<MapIcon>().m_MainSprite.atlas?.spriteMaterial?.shader;
            if (shader == null)
                return;
            sheet = parent;
            paint = Ui.Texture(shader, parent.gameObject, "MapMarkersDrawing", picture, new Rect(0f, 0f, 1f, 1f), own.width, own.height, 1, Color.white); // below the game's dark frame
        }
        else
        {
            paint.mainTexture = picture;
            paint.SetDimensions(own.width, own.height);
        }
        region = wanted;
        Vector3 spot = parent.InverseTransformPoint(own.transform.position);
        paint.transform.localPosition = new Vector3(spot.x, spot.y, 0f);
        paint.transform.localScale = own.transform.localScale;

        Uncover();
        foreach (GameObject drawing in same)
        {
            foreach (UITexture under in drawing.GetComponentsInChildren<UITexture>(true))
            {
                if (under != null && under.gameObject.GetInstanceID() != drawing.GetInstanceID() && under.enabled)
                    covered.Add(under);
            }
        }
        Set(on);
    }

    /// <summary>Shows it, or lets the game's own drawing be seen again.</summary>
    public void Set(bool shown)
    {
        on = shown;
        if (paint != null)
            paint.enabled = shown;
        foreach (UITexture under in covered)
        {
            if (under != null)
                under.enabled = !shown || paint == null;
        }
    }

    /// <summary>Out of the way for the world map, without changing what you chose.</summary>
    public void Hide(bool hidden)
    {
        if (paint != null && paint.enabled == hidden)
            paint.enabled = on && !hidden;
    }

    private void Uncover()
    {
        foreach (UITexture under in covered)
        {
            if (under != null)
                under.enabled = true;
        }
        covered.Clear();
    }

    public void Remove()
    {
        Uncover();
        if (paint != null)
            UnityEngine.Object.Destroy(paint.gameObject);
        paint = null;
        sheet = null;
        region = "";
    }
}
