using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace MapMarkers;

/// <summary>
/// What the game itself knows about a thing: its picture, its name, what it weighs and what the backpack says about it.
/// All of it is asked from the running game, in the player's language, so none of the game's pictures or texts come
/// with the mod. When the game has no answer the windows fall back on the mod's own icon and its own plain name.
/// </summary>
internal static class GameItems
{
    public sealed record About(string Name, string Facts, string Text);

    public static MelonLogger.Instance? Log;

    private const string Prefix = "ico_GearItem__";
    private static readonly Dictionary<string, Texture2D> pictures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> without = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, About?> abouts = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string>? standIns; // things that share another thing's picture: our own list
    private static readonly Stopwatch watch = new();
    private static int asked;
    private static double slowest, whole;
    private static bool pictureFailed, aboutFailed;

    /// <summary>The picture the backpack shows for a thing, or null when the game has none.</summary>
    public static Texture2D? Picture(string gear)
    {
        if (gear == "" || pictureFailed || without.Contains(gear))
            return null;
        if (pictures.TryGetValue(gear, out Texture2D? kept) && kept != null)
            return kept; // the game can let go of them when a place loads; then it's asked again
        Texture2D? found = null;
        watch.Restart();
        try
        {
            // our list first: for one thing the game has only a purple stand-in of its own, and it does hand that out
            standIns ??= ReadStandIns();
            if (standIns.TryGetValue(gear, out string? other))
                found = Utils.GetInventoryGridIconTexture(Prefix + other);
            if (found == null)
                found = Utils.GetInventoryIconTextureFromPrefabName(gear, false);
            if (found == null && gear.StartsWith("GEAR_Book", StringComparison.OrdinalIgnoreCase))
                found = Utils.GetInventoryGridIconTexture(Prefix + "KnowledgePVbook1");
        }
        catch (Exception ex)
        {
            pictureFailed = true;
            Log?.Error($"The game's pictures of things can't be read; the windows show the mod's own icons instead: {ex}");
            return null;
        }
        Took();
        if (found == null)
        {
            without.Add(gear);
            return null;
        }
        return pictures[gear] = found;
    }

    /// <summary>Name, a line of numbers and the text from the backpack, or null when the game doesn't know the thing.</summary>
    public static About? Of(string gear)
    {
        if (gear == "" || aboutFailed)
            return null;
        if (abouts.TryGetValue(gear, out About? known))
            return known;
        About? about = null;
        watch.Restart();
        try
        {
            GameObject? prefab = Resources.Load(gear)?.TryCast<GameObject>(); // the way the game itself gets a thing by its name
            GearItem? item = prefab != null ? prefab.GetComponent<GearItem>() : null;
            if (item != null)
                about = new About(Word(item.m_LocalizedDisplayName), Facts(prefab!, item), Word(item.m_LocalizedDescription));
        }
        catch (Exception ex)
        {
            aboutFailed = true;
            Log?.Error($"The game's names and texts of things can't be read; the windows show the mod's own plain names instead: {ex}");
            return null;
        }
        Took();
        return abouts[gear] = about;
    }

    /// <summary>The thing's name in the player's language, or the plain one that was given.</summary>
    public static string Name(string gear, string plain)
    {
        string name = Of(gear)?.Name ?? "";
        return name != "" ? name : plain;
    }

    /// <summary>For the log, once in a while: how long the game took to answer.</summary>
    public static void Tell()
    {
        if (asked == 0)
            return;
        Log?.Msg($"Things: asked the game {asked} times for a picture or a text, {whole:0.0} ms in all, slowest {slowest:0.0} ms; {pictures.Count} pictures, {without.Count} without one.");
        asked = 0;
        slowest = whole = 0;
    }

    private static void Took()
    {
        double ms = watch.Elapsed.TotalMilliseconds;
        asked++;
        whole += ms;
        slowest = Math.Max(slowest, ms);
    }

    private static string Word(LocalizedString? text)
    {
        if (text == null || string.IsNullOrEmpty(text.m_LocalizationID))
            return "";
        string said = text.Text() ?? "";
        return said == text.m_LocalizationID ? "" : said.Trim(); // the game gives the key back when it has no words for it
    }

    private static string Facts(GameObject prefab, GearItem item)
    {
        CultureInfo plain = CultureInfo.InvariantCulture;
        List<string> facts = new();
        if (item.m_WeightKG > 0f)
            facts.Add(item.m_WeightKG.ToString("0.##", plain) + " kg");
        ClothingItem? clothing = prefab.GetComponent<ClothingItem>();
        if (clothing != null)
        {
            if (clothing.m_Warmth > 0f)
                facts.Add("+" + clothing.m_Warmth.ToString("0.#", plain) + " °C");
            if (clothing.m_Windproof > 0f)
                facts.Add("wind +" + clothing.m_Windproof.ToString("0.#", plain) + " °C");
        }
        FoodItem? food = prefab.GetComponent<FoodItem>();
        if (food != null && food.m_CaloriesTotal > 0f)
            facts.Add(food.m_CaloriesTotal.ToString("0", plain) + " cal");
        FuelSourceItem? fuel = prefab.GetComponent<FuelSourceItem>();
        if (fuel != null && fuel.m_BurnDurationHours > 0f)
            facts.Add(fuel.m_BurnDurationHours.ToString("0.##", plain) + " h fire");
        return string.Join("   ", facts);
    }

    private static Dictionary<string, string> ReadStandIns()
    {
        Dictionary<string, string> all = new(StringComparer.OrdinalIgnoreCase);
        foreach (string[] p in AtlasRules.Rows(Atlas.Text("pictures.tsv"), 2))
            all[p[0]] = p[1];
        return all;
    }
}
