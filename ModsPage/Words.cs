using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ModsPage;

/// <summary>When a mod acts on a changed setting.</summary>
internal enum When
{
    AtOnce,
    NextStart,
}

/// <summary>Turns the names in the settings file into words for the page.</summary>
internal static class Words
{
    /// <summary>A mod may end a setting's description with one of these, to say when it acts on a change.</summary>
    public const string LiveMark = "[live]", RestartMark = "[restart]";

    private static readonly Dictionary<KeyCode, string> KeyNames = new()
    {
        [KeyCode.None] = "Not set",
        [KeyCode.BackQuote] = "`", [KeyCode.Minus] = "-", [KeyCode.Equals] = "=", [KeyCode.LeftBracket] = "[", [KeyCode.RightBracket] = "]",
        [KeyCode.Backslash] = "\\", [KeyCode.Semicolon] = ";", [KeyCode.Quote] = "'", [KeyCode.Comma] = ",", [KeyCode.Period] = ".", [KeyCode.Slash] = "/",
        [KeyCode.Return] = "Enter", [KeyCode.KeypadEnter] = "Num Enter", [KeyCode.Escape] = "Esc", [KeyCode.Delete] = "Del", [KeyCode.Insert] = "Ins",
        [KeyCode.UpArrow] = "Up", [KeyCode.DownArrow] = "Down", [KeyCode.LeftArrow] = "Left", [KeyCode.RightArrow] = "Right",
        [KeyCode.LeftControl] = "Left Ctrl", [KeyCode.RightControl] = "Right Ctrl", [KeyCode.AltGr] = "Alt Gr",
        [KeyCode.KeypadPlus] = "Num +", [KeyCode.KeypadMinus] = "Num -", [KeyCode.KeypadMultiply] = "Num *", [KeyCode.KeypadDivide] = "Num /",
        [KeyCode.KeypadPeriod] = "Num .", [KeyCode.KeypadEquals] = "Num =", [KeyCode.Numlock] = "Num Lock", [KeyCode.CapsLock] = "Caps Lock",
        [KeyCode.ScrollLock] = "Scroll Lock", [KeyCode.SysReq] = "Print Screen", [KeyCode.Print] = "Print Screen",
    };

    /// <summary>"AutoWalkBehindScreens" becomes "Auto walk behind screens".</summary>
    public static string Plain(string name)
    {
        name = (name ?? "").Replace('_', ' ').Trim();
        StringBuilder words = new();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool start = i > 0 && name[i - 1] != ' ' && c != ' ' && (
                (char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1]))))
                || (char.IsDigit(c) && char.IsLetter(name[i - 1]) && !(char.IsUpper(name[i - 1]) && (i < 2 || !char.IsLetter(name[i - 2]))))
                || (char.IsLetter(c) && char.IsDigit(name[i - 1])));
            if (start)
                words.Append(' ');
            words.Append(c);
        }

        string[] parts = words.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            bool shout = part.Length > 1 && part.ToUpperInvariant() == part; // HUD stays HUD
            if (!shout)
                parts[i] = i == 0 ? char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant() : part.ToLowerInvariant();
        }
        return string.Join(" ", parts);
    }

    public static When? MarkOf(string about)
    {
        about ??= "";
        if (about.Contains(LiveMark, StringComparison.OrdinalIgnoreCase))
            return When.AtOnce;
        return about.Contains(RestartMark, StringComparison.OrdinalIgnoreCase) ? When.NextStart : null;
    }

    public static string WithoutMarks(string about)
    {
        about = (about ?? "").Replace(LiveMark, "", StringComparison.OrdinalIgnoreCase).Replace(RestartMark, "", StringComparison.OrdinalIgnoreCase);
        about = Regex.Replace(about, @"\s+", " ").Trim();
        // Tips on the page end without a full stop, whichever way a mod wrote its sentence.
        return about.EndsWith(".", StringComparison.Ordinal) && !about.EndsWith("..", StringComparison.Ordinal) ? about[..^1] : about;
    }

    /// <summary>The first "1 to 5" in a description.</summary>
    public static bool RangeIn(string about, out float min, out float max)
    {
        min = max = 0f;
        foreach (Match m in Regex.Matches(about ?? "", @"(-?\d+(?:\.\d+)?)\s+to\s+(-?\d+(?:\.\d+)?)"))
        {
            if (float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out min)
                && float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out max) && min < max)
                return true;
        }
        return false;
    }

    /// <summary>Units: "x" for times, "%" for a number that already is a percentage, "share" for 0.5 shown as 50%, "warmth" for degrees added.</summary>
    public static string Number(float value, float step, string? unit)
    {
        if (unit == "share")
            return Math.Round(value * 100f).ToString(CultureInfo.InvariantCulture) + "%";
        string digits = Whole(step) ? "0" : Whole(step * 10f) ? "0.#" : "0.##";
        string text = value.ToString(digits, CultureInfo.InvariantCulture);
        if (text == "-0")
            text = "0";
        return unit switch
        {
            "x" => text + "x",
            "%" => text + "%",
            "warmth" => (value > 0f ? "+" : "") + text + "\u00B0C",
            null or "" => text,
            _ => text + " " + unit,
        };
    }

    private static bool Whole(float number) => Math.Abs(number - Math.Round(number)) < 0.001f;

    public static string Key(KeyCode key)
    {
        if (KeyNames.TryGetValue(key, out string? known))
            return known;
        string name = key.ToString();
        if (name.StartsWith("Alpha", StringComparison.Ordinal) && name.Length == 6)
            return name[5..];
        if (name.StartsWith("Keypad", StringComparison.Ordinal))
            return "Num " + name[6..];
        if (name.Length <= 3)
            return name; // letters and F keys
        StringBuilder spaced = new();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
                spaced.Append(' ');
            spaced.Append(name[i]);
        }
        return spaced.ToString(); // "Page Up", "Left Shift"
    }

    public static bool LooksLikeKey(string name, string? usual)
    {
        if (name == null || !name.EndsWith("Key", StringComparison.OrdinalIgnoreCase))
            return false;
        return string.IsNullOrWhiteSpace(usual) || Enum.TryParse(usual.Trim(), true, out KeyCode _);
    }

    public static string Short(string text, int most)
    {
        text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        return text.Length <= most ? text : text[..(most - 3)].TrimEnd() + "...";
    }

    /// <summary>Two names for the same mod: "Home Storage" and "HomeStorage".</summary>
    public static bool SameName(string a, string b) =>
        string.Equals((a ?? "").Replace(" ", ""), (b ?? "").Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Limits and steps of the numbers.</summary>
internal static class Ranges
{
    public static bool IsNumber(Type? type) => type == typeof(float) || type == typeof(double) || type == typeof(int) || type == typeof(long)
        || type == typeof(short) || type == typeof(byte) || type == typeof(uint) || type == typeof(decimal);

    public static bool IsWhole(Type type) => IsNumber(type) && type != typeof(float) && type != typeof(double) && type != typeof(decimal);

    public static float Float(object value) => Convert.ToSingle(value, CultureInfo.InvariantCulture);

    public static object As(Type type, float value) =>
        Convert.ChangeType(IsWhole(type) ? Math.Round(value) : Math.Round(value, 4), type, CultureInfo.InvariantCulture);

    public static float Snap(float value, float min, float max, float step)
    {
        value = Math.Clamp(value, min, max);
        if (step <= 0f)
            return value;
        float snapped = min + (float)Math.Round((value - min) / step) * step;
        return Math.Clamp((float)Math.Round(snapped, 4), min, max);
    }

    public static (float Min, float Max, float Step) For(ISetting setting, Hint hint, object now)
    {
        bool whole = IsWhole(setting.Type);
        float min, max;
        if (hint.Min is float least && hint.Max is float most)
        {
            (min, max) = (least, most);
        }
        else if (setting.Least != null && setting.Most != null && Float(setting.Least) < Float(setting.Most))
        {
            (min, max) = (Float(setting.Least), Float(setting.Most));
        }
        else if (!Words.RangeIn(setting.About, out min, out max))
        {
            // nothing says how far it goes: from nothing to twice what the mod starts with, and never less than what's set
            float usual = Float(setting.Default), set = Float(now);
            min = Math.Min(0f, Math.Min(usual * 2f, set));
            max = Math.Max(Math.Max(usual * 2f, set), whole ? 10f : 1f);
        }

        float step = hint.Step ?? Nice((max - min) / 20f);
        if (whole)
            step = Math.Max(1f, (float)Math.Round(step));
        return (min, max, step);
    }

    /// <summary>The nearest of 1, 2, 2.5 and 5 times a power of ten.</summary>
    private static float Nice(float rough)
    {
        if (rough <= 0f)
            return 1f;
        double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        double part = rough / power;
        double nice = part < 1.5 ? 1 : part < 2.25 ? 2 : part < 3.75 ? 2.5 : part < 7.5 ? 5 : 10;
        return (float)(nice * power);
    }
}
