namespace StoryTweaks;

/// <summary>What is in front of you, as far as walking on goes.</summary>
internal enum Front
{
    Nothing, // you see the world and have the controls
    Screen,  // the map, the backpack or one of their other pages
    Other,   // something that needs you to stand still, such as a question, a progress bar or the pause menu
    Locked,  // the world, but the game keeps the controls for a moment
}

internal enum Walk
{
    Leave,    // the game does what it always does
    Go,       // take a step behind the screen
    GiveBack, // the screen is closed: auto walk is on again
    End,      // it's over, auto walk stays off
}

/// <summary>Decides frame by frame whether auto walk goes on behind a screen. Knows nothing of the game, so it can be tested without it.</summary>
internal sealed class WalkState
{
    private const float Late = 0.5f;    // a page can come a few frames after the game has stopped the walk
    private const float Patience = 1.5f; // how long the game may keep the controls after a screen closes

    private float lostAt = float.NegativeInfinity, lockedAt = -1f;

    /// <summary>Auto walk belongs to a screen at the moment.</summary>
    public bool Carrying { get; private set; }

    /// <summary>The game has just stopped the walk, and a page may still come.</summary>
    public bool Waiting(float now) => now - lostAt <= Late;

    /// <param name="was">auto walk before the game's own turn</param>
    /// <param name="on">and after it</param>
    /// <param name="able">you're on your own feet, and nothing else moves you</param>
    public Walk Next(bool was, bool on, Front front, bool able, float now)
    {
        if (!Carrying)
        {
            if (!able || front == Front.Nothing)
            {
                lostAt = float.NegativeInfinity;
                return Walk.Leave;
            }
            if (was && !on)
                lostAt = now;
            if (front != Front.Screen || now - lostAt > Late)
                return Walk.Leave;
            Carrying = true;
            lockedAt = -1f;
            return Walk.Go;
        }
        if (!able)
            return Stop();
        if (front == Front.Locked)
        {
            if (lockedAt < 0f)
                lockedAt = now;
            return now - lockedAt > Patience ? Stop() : Walk.Leave;
        }
        lockedAt = -1f;
        if (front == Front.Nothing)
        {
            Stop();
            return Walk.GiveBack;
        }
        return front == Front.Screen ? Walk.Go : Walk.Leave;
    }

    public Walk Stop()
    {
        Carrying = false;
        lostAt = float.NegativeInfinity;
        lockedAt = -1f;
        return Walk.End;
    }
}
