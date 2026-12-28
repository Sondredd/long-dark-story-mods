using System;
using System.Collections.Generic;
using UnityEngine;

namespace ModsPage;

/// <summary>The page's door to the settings of all mods. Nothing here throws.</summary>
public static class Settings
{
    private static IWorld? world;
    private static Book? book;

    internal static void Use(IWorld with) => world = with;

    /// <summary>
    /// Everything there is to change right now, by mod. Call it when the page opens: a mod may have added a setting, and
    /// values may have changed in the game or in the file since the last time.
    /// </summary>
    public static IReadOnlyList<Group> Read()
    {
        if (world == null)
            return Array.Empty<Group>();
        try
        {
            book?.Save();
            Book fresh = new(world);
            fresh.Fill();
            book = fresh;
            return fresh.Groups;
        }
        catch (Exception ex)
        {
            world.Warn($"The settings couldn't be listed: {ex}");
            return Array.Empty<Group>();
        }
    }

    /// <summary>Writes the changes to the settings file. Call it when the page closes; calling it more often does no harm.</summary>
    public static void Save()
    {
        try
        {
            book?.Save();
        }
        catch (Exception ex)
        {
            world?.Warn($"The settings weren't written to the file: {ex.Message}");
        }
    }

    /// <summary>The key that went down in this frame, for a row that waits for one. None when there was none.</summary>
    public static KeyCode Pressed()
    {
        try
        {
            return world?.Pressed() ?? KeyCode.None;
        }
        catch
        {
            return KeyCode.None;
        }
    }
}
