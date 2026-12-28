using System;

namespace MapMarkers;

/// <summary>
/// How many milliseconds of a frame the road search may take while the map is open. No game code, so it can be tested alone.
///
/// It starts at the small share that's known not to be felt, and takes more only while the frames stay about as long as
/// they were before the search: a fast computer has room in every frame, and a long road shouldn't take ten seconds there.
/// It never goes below where it started.
/// </summary>
internal sealed class RoadShare
{
    public const float Most = 4f; // milliseconds, however much room there is
    private const int Window = 8; // frames looked at together; the middle one counts, so a single slow frame doesn't
    private const float Up = 0.4f, Down = 0.4f; // down by one step is the last share that was fine

    private readonly float[] frames = new float[Window];
    private int filled;
    private float usual, least, top;

    /// <summary>Milliseconds for this frame.</summary>
    public float Now { get; private set; } = 1f;

    /// <summary>The most it got to in this search.</summary>
    public float Reached { get; private set; }

    /// <summary>A new search. "Usual" is what a frame took with the map open and nothing to look for.</summary>
    public void Begin(float usualFrame, float start)
    {
        usual = usualFrame;
        least = Now = Reached = MathF.Min(start, Most);
        top = Most;
        filled = 0;
    }

    /// <summary>
    /// How long a frame may get while looking: a little over what it was, or up to 120 pictures a second where it was
    /// faster than that, but never more than half as long again.
    /// </summary>
    public static float Allowed(float usual) => MathF.Max(usual * 1.1f + 0.3f, MathF.Min(usual * 1.5f, 8.3f));

    /// <summary>Once a frame while looking, with the time the frame before took.</summary>
    public void Frame(float milliseconds)
    {
        frames[filled++] = milliseconds;
        if (filled < Window)
            return;
        filled = 0;
        Array.Sort(frames);
        if (frames[Window / 2] > Allowed(usual))
        {
            // too much: this is the limit for the rest of this search, so it doesn't go up and down
            top = MathF.Max(least, Now - Down);
            Now = top;
        }
        else
        {
            Now = MathF.Min(top, Now + Up);
        }
        Reached = MathF.Max(Reached, Now);
    }
}
