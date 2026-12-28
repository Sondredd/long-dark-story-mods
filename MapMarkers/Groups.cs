using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace MapMarkers;

/// <summary>What the map shows, at the left: an icon and a checkbox each. The names slide out while you point at it.</summary>
internal sealed class GroupWindow : Window
{
    private const float RowHigh = 25f, Edge = 9f, Folded = 66f, Box = 15f;

    private sealed class Row
    {
        public string Name = "";
        public UITexture Icon = null!;
        public UILabel Text = null!;
        public UITexture? Mist, Square, Tick;
        public float Lit;
    }

    private readonly List<Row> rows = new();
    private readonly UITexture? light;
    private readonly float unfolded;
    private float wide = -1f;

    public GroupWindow(Panel_Map map, Atlas atlas, Ui.Maker make, int depth, IEnumerable<(string name, string icon, int count)> groups) : base(map, atlas, make, depth)
    {
        light = Frost.Piece(root, make, "TLDHOME_MenuHighlight", Front, new Color(1f, 1f, 1f, 0f));
        float longest = 0f;
        foreach ((string name, string icon, int count) in groups)
        {
            float y = -Edge - RowHigh * (rows.Count + 0.5f);
            Row row = new()
            {
                Name = name,
                Icon = make(root, "Icon", atlas.Sheet(), atlas.Cell(icon), 23f, 23f, Front + 2, Color.white),
                Text = Ui.Label(root, map, Front + 2, 13, UIWidget.Pivot.Left),
                Mist = Frost.Piece(root, make, "checkboxB", Front + 1, new Color(1f, 1f, 1f, 0.6f)),
                Square = Frost.Piece(root, make, "inv_slotBack", Front + 2, new Color(0f, 0f, 0f, 0.6f)),
                Tick = Frost.Piece(root, make, "checkbox_checkmarkA", Front + 3, Color.white),
            };
            row.Text.text = name.ToUpperInvariant() + (name == Layer.Yours ? "  " + AtlasRules.Dull("Shift") : count > 0 ? "  " + AtlasRules.Dull(count.ToString()) : "");
            Ui.Finish(row.Text);
            longest = Math.Max(longest, row.Text.printedSize.x);
            row.Icon.transform.localPosition = new Vector3(Edge + 11f, y, 0f);
            row.Text.transform.localPosition = new Vector3(Edge + 29f, y, 0f);
            Frost.Size(row.Mist, Box * 2.4f, Box * 2.4f);
            Frost.Size(row.Square, Box, Box);
            Frost.Size(row.Tick, Box * 1.05f, Box * 1.05f);
            rows.Add(row);
        }
        unfolded = Edge + 29f + longest + 14f + Box + Edge + 3f;
        Corner = new Vector2(-Ui.HalfWidth + 36f, 288f); // under "Map"
        Fold(0f);
        Appear();
        Solid(true);
    }

    /// <summary>The group under the pointer, or "".</summary>
    public string At(Vector2 mouse)
    {
        if (!Holds(mouse))
            return "";
        int row = Mathf.FloorToInt((-Inside(mouse).y - Edge) / RowHigh);
        return row >= 0 && row < rows.Count ? rows[row].Name : "";
    }

    public void Work(Vector2 mouse, Func<string, bool> isOn, float dt)
    {
        string over = At(mouse);
        Fold(Mathf.MoveTowards(open, Holds(mouse) ? 1f : 0f, dt / 0.2f));
        float lit = 0f;
        for (int i = 0; i < rows.Count; i++)
        {
            Row row = rows[i];
            bool on = isOn(row.Name);
            row.Lit = Mathf.MoveTowards(row.Lit, row.Name == over ? 1f : 0f, dt / 0.15f);
            row.Icon.color = new Color(1f, 1f, 1f, Mathf.Lerp(on ? 0.75f : 0.25f, 1f, row.Lit * (on ? 1f : 0.4f)));
            row.Text.color = new Color(0.98f, 0.98f, 0.98f, Mathf.Lerp(on ? 0.7f : 0.39f, 1f, row.Lit) * Mathf.Clamp01(open * 2f - 1f));
            Frost.Show(row.Tick, on);
            if (row.Name == over)
            {
                lit = row.Lit;
                Frost.Move(light, wide / 2f, -Edge - RowHigh * (i + 0.5f));
            }
        }
        Frost.Alpha(light, 0.25f * lit);
        Tick(dt);
    }

    private float open;

    private void Fold(float to)
    {
        open = to;
        float next = Mathf.Round(Mathf.Lerp(Folded, unfolded, open * (2f - open)));
        if (next == wide)
            return;
        wide = next;
        Resize(wide, rows.Count * RowHigh + 2f * Edge);
        Frost.Size(light, wide - 6f, RowHigh - 2f);
        for (int i = 0; i < rows.Count; i++)
        {
            float x = wide - Edge - 3f - Box / 2f, y = -Edge - RowHigh * (i + 0.5f);
            Frost.Move(rows[i].Mist, x, y);
            Frost.Move(rows[i].Square, x, y);
            Frost.Move(rows[i].Tick, x, y);
        }
    }
}
