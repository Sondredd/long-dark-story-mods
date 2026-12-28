using System;
using System.Collections.Generic;

namespace Journeys;

/// <summary>What a choice does. Hours pass first, then the rest happens.</summary>
internal sealed class Outcome
{
    public string Doing = "";            // on the strip while the time passes
    public float Hours;
    public bool Rest;                    // sitting still, not working
    public string Item = "";             // something to take along
    public int Least, Most;
    public float Nothing;                // the chance to find nothing after all
    public string Found = "", Empty = ""; // said afterwards
    public float Tired;                  // out of 100
    public float Sprain;                 // the chance of a twisted ankle
    public string Hurt = "";
    public float Wolves = 1f;            // how much likelier they are on the next stretch
}

internal sealed record Choice(string Name, string Note, Outcome Does);

/// <summary>Something small that happens on the road.</summary>
internal sealed class RoadEvent
{
    public string Name = "", Title = "", Text = "";
    public Choice[] Choices = Array.Empty<Choice>();
    public Func<Around, float> Weight = _ => 1f; // how well it fits there; 0 is not at all
}

/// <summary>What it's like where you are.</summary>
internal readonly record struct Around(float Wolves, float Steep, bool Night);

/// <summary>
/// The small events. They give a little or cost a little, never anything you couldn't find or suffer on foot, and they
/// are rare enough that a short trip usually has none. Nothing in here knows the game.
/// </summary>
internal static class Events
{
    private const float Rate = 1f / 700f;                    // a metre
    private const float After = 150f, Between = 350f, Before = 80f; // metres at the start, between two, and before the end
    public const int MostInOneTrip = 3;
    public const float Stretch = 400f;                       // metres that a choice can change the wolves for

    public static readonly RoadEvent[] All =
    {
        new()
        {
            Name = "tracks", Title = "Wolf tracks", Text = "Fresh tracks cross the road ahead. They can't be old, the wind hasn't touched them yet.",
            Weight = a => a.Wolves <= 0f ? 0f : 1f + 2f * a.Wolves,
            Choices = new Choice[]
            {
                new("Wait until they're gone", "about 40 minutes", new Outcome { Doing = "Waiting", Hours = 40f / 60f, Rest = true, Wolves = 0.3f, Found = "It's quiet now" }),
                new("Go around", "about 20 minutes, tiring", new Outcome { Doing = "Going around", Hours = 20f / 60f, Tired = 3f, Wolves = 0.6f }),
                new("Walk on", "", new Outcome { Wolves = 1.6f }),
            },
        },
        new()
        {
            Name = "branches", Title = "Fallen branches", Text = "The wind broke a few branches off a tree beside the road. Some of them are dry.",
            Choices = new Choice[]
            {
                new("Gather them", "about 15 minutes", new Outcome { Doing = "Gathering wood", Hours = 0.25f, Item = "GEAR_Stick", Least = 3, Most = 5, Found = "You take {0} sticks along" }),
                new("Walk on", "", new Outcome()),
            },
        },
        new()
        {
            Name = "drift", Title = "Snowdrift", Text = "The wind has buried the road. The snow is deep, and you can't see how far it goes.",
            Choices = new Choice[]
            {
                new("Push through", "about 10 minutes, very tiring", new Outcome { Doing = "Pushing through the snow", Hours = 10f / 60f, Tired = 6f }),
                new("Go around", "about 35 minutes", new Outcome { Doing = "Going around", Hours = 35f / 60f, Tired = 1f }),
            },
        },
        new()
        {
            Name = "slope", Title = "Icy slope", Text = "The ground is steep here, and there's ice under the snow. A wrong step could hurt.",
            Weight = a => a.Steep < 0.22f ? 0f : 2f,
            Choices = new Choice[]
            {
                new("Take it slowly", "about 20 minutes", new Outcome { Doing = "Taking it slowly", Hours = 20f / 60f }),
                new("Walk on", "you could twist an ankle", new Outcome { Sprain = 0.2f, Hurt = "You slipped and twisted your ankle" }),
            },
        },
        new()
        {
            Name = "crows", Title = "Crows", Text = "Crows circle over something behind the trees. Whatever it is, others may have noticed it too.",
            Weight = a => a.Night ? 0f : 1f,
            Choices = new Choice[]
            {
                new("Take a look", "about 20 minutes, may draw wolves", new Outcome { Doing = "Looking around", Hours = 20f / 60f, Item = "GEAR_CrowFeather", Least = 2, Most = 4, Nothing = 0.25f, Wolves = 1.8f, Found = "You take {0} crow feathers along", Empty = "Only bones, picked clean" }),
                new("Walk on", "", new Outcome()),
            },
        },
        new()
        {
            Name = "ashes", Title = "Cold ashes", Text = "Someone made a fire here once. The ashes are cold, and snow has covered most of the camp.",
            Choices = new Choice[]
            {
                new("Search the camp", "about 10 minutes", new Outcome { Doing = "Searching", Hours = 10f / 60f, Item = "GEAR_Charcoal", Least = 1, Most = 2, Nothing = 0.35f, Found = "You take {0} charcoal along", Empty = "Nothing left here" }),
                new("Walk on", "", new Outcome()),
            },
        },
    };

    /// <summary>The chance that something happens on this many metres.</summary>
    public static float Chance(float metres, float walked, float left, float sinceLast, int already) =>
        already >= MostInOneTrip || walked < After || left < Before || already > 0 && sinceLast < Between ? 0f : 1f - MathF.Exp(-Rate * metres);

    /// <summary>One that fits the place and hasn't just happened. Roll is from 0 to 1.</summary>
    public static RoadEvent? Pick(Around around, ICollection<string> lately, double roll)
    {
        float whole = 0f;
        foreach (RoadEvent one in All)
            whole += lately.Contains(one.Name) ? 0f : MathF.Max(0f, one.Weight(around));
        if (whole <= 0f)
            return null;
        float left = (float)roll * whole;
        RoadEvent? last = null;
        foreach (RoadEvent one in All)
        {
            float weight = lately.Contains(one.Name) ? 0f : MathF.Max(0f, one.Weight(around));
            if (weight <= 0f)
                continue;
            last = one;
            left -= weight;
            if (left < 0f)
                return one;
        }
        return last;
    }
}
