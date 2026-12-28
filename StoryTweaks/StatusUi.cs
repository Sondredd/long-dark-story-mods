using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace StoryTweaks;

/// <summary>
/// One small, pale line under each need's word on the status screen: how fast the need changes and how long it lasts.
/// The lines are copies of the game's own word beside each ring and hang on the same part of the screen, so they move
/// and hide with it (the Scavenging mod's skills page hides that part). A line that warns is in the warning colour.
/// Show may be called as often as you like: it only touches a line whose text, warning or place changed.
/// </summary>
internal static class StatusUi
{
    private const int Needs = 4, Size = 11, LineGap = 1;

    /// <summary>How far under the middle of the game's word a line starts; lower when the game shows its percent there.</summary>
    private const float Below = 11f, BelowPercent = 17f;

    private static readonly Color Pale = new(0.98f, 0.98f, 0.98f, 0.5f);
    private static readonly Color Alarm = new(0.878f, 0.396f, 0.169f, 1f); // E0652B, the orange of the game's own sign for danger

    private static readonly UILabel?[] made = new UILabel?[Needs];
    private static readonly string?[] said = new string?[Needs];
    private static readonly bool[] warned = new bool[Needs], lowered = new bool[Needs];
    private static Panel_FirstAid? owner;
    private static bool failed;

    /// <summary>The lines for cold, fatigue, hunger and thirst, in that order. An empty one shows nothing.</summary>
    public static void Show(Panel_FirstAid panel, string[] lines, bool[] warn)
    {
        if (failed || panel == null)
            return;
        try
        {
            if (owner == null || owner.Pointer != panel.Pointer)
            {
                Hide();
                owner = panel;
            }
            for (int i = 0; i < Needs; i++)
                One(panel, i, lines != null && i < lines.Length ? lines[i] ?? "" : "", warn != null && i < warn.Length && warn[i]);
        }
        catch (Exception ex)
        {
            failed = true;
            Hide();
            MelonLogger.Error($"The extra lines on the status screen are off until the next launch: {ex}");
        }
    }

    /// <summary>Takes all lines away.</summary>
    public static void Hide()
    {
        for (int i = 0; i < Needs; i++)
        {
            UILabel? label = made[i];
            made[i] = null;
            said[i] = null;
            if (label == null)
                continue;
            label.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(label.gameObject);
        }
        owner = null;
    }

    private static void One(Panel_FirstAid panel, int need, string line, bool warn)
    {
        UILabel? word = need switch
        {
            0 => panel.m_ColdStatusLabel,
            1 => panel.m_FatigueStatusLabel,
            2 => panel.m_HungerStatusLabel,
            _ => panel.m_ThirstStatusLabel,
        };
        UILabel? percent = need switch
        {
            0 => panel.m_ColdPercentLabel,
            1 => panel.m_FatiguePercentLabel,
            2 => panel.m_HungerPercentLabel,
            _ => panel.m_ThirstPercentLabel,
        };
        if (word == null)
            return;
        UILabel? label = made[need];
        if (label == null) // not made yet, or gone with the screen
        {
            if (line.Length == 0)
                return;
            label = made[need] = Copy(word);
            said[need] = null;
        }

        bool lower = percent != null && percent.enabled && percent.gameObject.activeSelf;
        if (line == said[need] && warn == warned[need] && lower == lowered[need])
            return;
        said[need] = line;
        warned[need] = warn;
        lowered[need] = lower;

        bool shown = line.Length > 0;
        if (label.gameObject.activeSelf != shown)
            label.gameObject.SetActive(shown);
        if (!shown)
            return;
        // the rate above, what's left below: side by side they would run into the ring
        label.text = line.Replace(", ", "\n");
        label.color = warn ? Alarm : Pale;
        label.ProcessText();

        // from the left edge of the game's word, a little under it
        Vector3 at = word.transform.localPosition;
        Vector2 hold = word.pivotOffset;
        float left = at.x - hold.x * word.width, middle = at.y + (0.5f - hold.y) * word.height;
        label.transform.localPosition = new Vector3(Mathf.Round(left), Mathf.Round(middle - (lower ? BelowPercent : Below)), at.z);
    }

    /// <summary>
    /// A copy of one of the game's own texts with nothing on it but the text. A text made from nothing misses its font,
    /// and one broken text stops the game from drawing any menu, so the copy is checked and removed if anything is wrong.
    /// </summary>
    private static UILabel Copy(UILabel model)
    {
        if (model.bitmapFont == null && model.trueTypeFont == null)
            throw new InvalidOperationException("The status screen's text has no font.");
        GameObject holder = NGUITools.AddChild(model.transform.parent.gameObject, model.gameObject);
        try
        {
            holder.SetActive(false); // finish it first
            holder.name = "StoryTweaksStatusLine";
            UILabel label = holder.GetComponent<UILabel>();
            foreach (MonoBehaviour other in holder.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (other != null && other.Pointer != label.Pointer)
                    UnityEngine.Object.DestroyImmediate(other); // nothing else may move, translate or fade it
            }
            label.SetAnchor((Transform?)null);
            holder.transform.localScale = Vector3.one;
            holder.transform.localRotation = Quaternion.identity;
            label.enabled = true;
            label.effectStyle = UILabel.Effect.None;
            label.capsLock = false;
            label.applyGradient = false;
            label.fontSizeAsianOverride = label.fontSizeCyrillicOverride = label.fontSizeInuktitutOverride = 0;
            label.maxLineCount = 0;
            label.multiLine = true;
            label.overflowMethod = UILabel.Overflow.ResizeFreely;
            label.pivot = UIWidget.Pivot.TopLeft;
            label.alignment = NGUIText.Alignment.Left;
            label.fontSize = Size;
            label.spacingY = LineGap;
            label.supportEncoding = false;
            label.symbolStyle = NGUIText.SymbolStyle.None;
            label.color = Pale;
            label.text = "0";
            holder.SetActive(true);
            label.ProcessText(); // the step that fails when a text is incomplete
            if (label.printedSize.y <= 0f)
                throw new InvalidOperationException("A text came out empty.");
            return label;
        }
        catch
        {
            UnityEngine.Object.DestroyImmediate(holder);
            throw;
        }
    }
}
