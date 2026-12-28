namespace StoryTweaks;

/// <summary>
/// Turns what the keyboard hook counted into presses and releases that last exactly one frame, as the game expects.
/// First it finds out if the game still notices the key by itself. If it does, this stays silent, so that one press
/// never counts twice.
/// </summary>
internal sealed class KeyPresses
{
    private const int WaitFrames = 3;
    private const long WaitMs = 60, TooOldMs = 500;

    private enum Seen { Unknown, ByGame, OnlyHere }

    private Seen seen;
    private int counted, waited;
    private long waitingSince;
    private bool waiting;

    public bool Pressed { get; private set; }
    public bool Held { get; private set; }
    public bool Released { get; private set; }

    /// <summary>Whether the game notices the key without help. Null until the first press has shown it.</summary>
    public bool? GameSeesIt => seen == Seen.Unknown ? null : seen == Seen.ByGame;

    /// <summary>Call once at the start of each frame.</summary>
    /// <param name="downs">How often the key went down so far.</param>
    /// <param name="downAt">When it last went down, in milliseconds.</param>
    /// <param name="isDown">Whether it is down now.</param>
    /// <param name="gameSees">Whether the game itself notices the key in this frame.</param>
    /// <param name="now">The time in milliseconds.</param>
    public void NextFrame(int downs, long downAt, bool isDown, bool gameSees, long now)
    {
        Pressed = Released = false;
        bool fresh = downs != counted && now - downAt <= TooOldMs; // an old press must not open anything later
        counted = downs;

        if (seen == Seen.ByGame)
            return;
        if (seen == Seen.Unknown)
        {
            if (gameSees && (fresh || waiting))
            {
                seen = Seen.ByGame;
                waiting = false;
                return;
            }
            if (fresh && !waiting)
            {
                waiting = true;
                waited = 0;
                waitingSince = now;
                return;
            }
            if (!waiting || ++waited < WaitFrames || now - waitingSince < WaitMs)
                return;
            seen = Seen.OnlyHere;
            waiting = false;
            fresh = true;
        }

        if (fresh)
        {
            Pressed = Held = true;
        }
        else if (Held && !isDown)
        {
            Held = false;
            Released = true;
        }
    }

    /// <summary>Leave out everything up to now, for a press that was used to choose the key.</summary>
    public void Forget(int downs)
    {
        counted = downs;
        waiting = Pressed = Held = Released = false;
    }
}
