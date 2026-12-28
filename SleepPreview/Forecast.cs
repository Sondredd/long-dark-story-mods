using System;
using System.Globalization;

namespace SleepPreview;

/// <summary>What the chosen hours do to you. <see cref="SleepForecast"/> works it out and SleepUi shows it.</summary>
internal sealed class Forecast
{
    /// <summary>False on the Pass Time tab: no rest there, the rows still count.</summary>
    public bool Sleeping;

    /// <summary>The game's clock after the chosen hours, such as "07:30".</summary>
    public string Wake = "";

    /// <summary>Always three: warmth, food, water.</summary>
    public Row[] Rows = Array.Empty<Row>();
}

internal struct Row
{
    public string Name;

    /// <summary>Parts of the full bar, 0 to 1. After can be above Now, when you warm up in bed.</summary>
    public float Now, After;

    /// <summary>"62% to about 48%", "1740 to 1180 kcal", "stays at 100%".</summary>
    public string Text;

    /// <summary>Nothing, or "Freezing after 3 h", "Starving after 5 h 30 min", "Dehydrated".</summary>
    public string Warning;
}

/// <summary>The sums behind the forecast. They know nothing of the game, so they can be tested without it.</summary>
internal static class Outlook
{
    /// <summary>One row.</summary>
    /// <param name="trouble">what it's called when it runs out: "Freezing"</param>
    /// <param name="full">the whole bar</param>
    /// <param name="have">what is left of it now</param>
    /// <param name="least">at or below this the trouble starts</param>
    /// <param name="perHour">the change in an hour; below zero is a loss</param>
    /// <param name="about">the pace is only an estimate, which the text then says</param>
    public static Row Of(string name, string trouble, float full, float have, float least, float perHour, float hours, bool calories, bool about)
    {
        Row row = new() { Name = name, Text = "", Warning = "" };
        if (!(full > 0f) || !float.IsFinite(have) || !float.IsFinite(least) || !float.IsFinite(perHour) || !(hours >= 0f))
            return row;
        float after = Math.Clamp(have + perHour * hours, 0f, full);
        (row.Now, row.After) = (Math.Clamp(have / full, 0f, 1f), after / full);

        string some = about ? "about " : "";
        if (calories)
        {
            (float from, float to) = (MathF.Round(have), MathF.Round(after));
            row.Text = from == to
                ? string.Create(CultureInfo.InvariantCulture, $"stays at {from:0} kcal")
                : string.Create(CultureInfo.InvariantCulture, $"{from:0} to {some}{to:0} kcal");
        }
        else
        {
            (float from, float to) = (MathF.Round(row.Now * 100f), MathF.Round(row.After * 100f));
            row.Text = from == to
                ? string.Create(CultureInfo.InvariantCulture, $"stays at {some}{from:0}%")
                : string.Create(CultureInfo.InvariantCulture, $"{from:0}% to {some}{to:0}%");
        }

        if (have <= least)
        {
            if (after <= least)
                row.Warning = trouble; // so from the start, and still so when you get up
        }
        else if (perHour < 0f)
        {
            float lasts = (have - least) / -perHour;
            if (lasts < hours)
                row.Warning = lasts * 60f < 4.5f ? $"{trouble} almost at once" : $"{trouble} after {Span(lasts)}";
        }
        return row;
    }

    /// <summary>
    /// How fast you warm up (above zero) or cool down, the way the game counts it: by the degrees between what the air
    /// feels like and the point where freezing starts, slower to warm and faster to cool for each wet piece of clothing.
    /// </summary>
    public static float WarmthPerHour(float feels, float starts, float warmPerDegree, float coolPerDegree, float wetPercent, float coolScale) =>
        feels >= starts
            ? (feels - starts) * warmPerDegree * (100f - wetPercent) / 100f
            : -(starts - feels) * coolPerDegree * (100f + wetPercent) / 100f * coolScale;

    /// <summary>The clock after some hours, from the part of the day that has passed (0 to 1): "07:30".</summary>
    public static string Clock(float day, float hours)
    {
        if (!float.IsFinite(day) || !float.IsFinite(hours))
            return "";
        int minutes = (int)MathF.Round((day - MathF.Floor(day)) * 1440f + hours * 60f) % 1440;
        if (minutes < 0)
            minutes += 1440;
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    /// <summary>Hours as you'd say them: "35 min", "5 h 20 min", "13 h".</summary>
    public static string Span(float hours)
    {
        if (!(hours >= 0f))
            return "";
        if (hours >= 9.75f)
            return string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(hours):0} h");
        int minutes = (int)MathF.Round(hours * 60f);
        minutes = minutes < 60 ? Math.Max(5, (int)MathF.Round(minutes / 5f) * 5) : (int)MathF.Round(minutes / 10f) * 10;
        if (minutes < 60)
            return $"{minutes} min";
        return minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }
}
