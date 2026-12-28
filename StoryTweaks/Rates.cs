using System;
using System.Globalization;

namespace StoryTweaks;

/// <summary>
/// One of your needs on the status page: how fast it changes at the moment, and how long it lasts at that pace.
/// It knows nothing of the game, so it can be tested without it.
/// </summary>
/// <param name="Full">the whole bar</param>
/// <param name="Have">what is left of it</param>
/// <param name="Least">at or below this the trouble starts: freezing, exhausted, starving, dehydrated</param>
/// <param name="PerHour">the change in an hour of the game's clock; below zero is a loss</param>
internal readonly record struct Rate(float Full, float Have, float Least, float PerHour, bool Calories)
{
    /// <summary>"-12%/h, 5 h 20 min left", "+20%/h, full in 1 h 10 min", "no change", or nothing when there's nothing to say.</summary>
    /// <param name="warn">it runs out within the hour, or has run out</param>
    public string Line(out bool warn)
    {
        warn = false;
        if (!(Full > 0f) || !float.IsFinite(Have) || !float.IsFinite(Least) || !float.IsFinite(PerHour))
            return "";
        string pace = Pace();
        if (pace == "")
            return Have >= Full * 0.995f ? "" : "no change";
        if (PerHour < 0f)
        {
            if (Have <= Least)
            {
                warn = true;
                return pace;
            }
            float hours = (Have - Least) / -PerHour;
            warn = hours < 1f;
            return $"{pace}, {Span(hours)} left";
        }
        return Have >= Full * 0.995f ? "" : $"{pace}, full in {Span((Full - Have) / PerHour)}";
    }

    /// <summary>"-125 kcal/h", "-4.2%/h", "+20%/h". Nothing when it's too slow to matter.</summary>
    public string Pace()
    {
        string sign = PerHour < 0f ? "-" : "+";
        if (Calories)
        {
            float kcal = MathF.Round(MathF.Abs(PerHour));
            return kcal < 1f ? "" : string.Create(CultureInfo.InvariantCulture, $"{sign}{kcal:0} kcal/h");
        }
        float percent = MathF.Abs(PerHour) / Full * 100f;
        if (percent < 0.05f)
            return "";
        return percent < 9.95f
            ? string.Create(CultureInfo.InvariantCulture, $"{sign}{percent:0.0}%/h")
            : string.Create(CultureInfo.InvariantCulture, $"{sign}{percent:0}%/h");
    }

    /// <summary>Hours as you'd say them: "under 5 min", "35 min", "5 h 20 min", "13 h", "4 days".</summary>
    public static string Span(float hours)
    {
        if (!(hours >= 0f))
            return "";
        if (hours >= 95.5f)
            return string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(hours / 24f):0} days");
        if (hours >= 9.75f)
            return string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(hours):0} h");
        int minutes = (int)MathF.Round(hours * 60f);
        if (minutes < 5)
            return "under 5 min";
        minutes = minutes < 60 ? (int)MathF.Round(minutes / 5f) * 5 : (int)MathF.Round(minutes / 10f) * 10;
        if (minutes < 60)
            return $"{minutes} min";
        return minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }
}
