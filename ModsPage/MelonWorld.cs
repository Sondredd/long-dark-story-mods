using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2Cpp;
using Il2CppRewired;
using MelonLoader;
using MelonLoader.Preferences;
using UnityEngine;

namespace ModsPage;

/// <summary>A value of the mod loader's settings file.</summary>
internal sealed class MelonSetting : ISetting
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly MelonPreferences_Entry entry;

    public MelonSetting(MelonPreferences_Entry entry)
    {
        this.entry = entry;
        Type = entry.GetReflectedType();
        Default = entry.GetType().GetProperty("DefaultValue", Any)?.GetValue(entry) ?? entry.BoxedValue;
    }

    public string Section => entry.Category?.Identifier ?? "";

    public string SectionTitle => entry.Category?.DisplayName ?? "";

    public string Name => entry.Identifier ?? "";

    public string Title => entry.DisplayName ?? "";

    public string About => entry.Description ?? "";

    public Type Type { get; }

    public object Value
    {
        get => entry.BoxedValue;
        set => entry.BoxedValue = value != null && !Type.IsInstanceOfType(value)
            ? (Type.IsEnum ? Enum.ToObject(Type, value) : Convert.ChangeType(value, Type, System.Globalization.CultureInfo.InvariantCulture))
            : value;
    }

    public object Default { get; }

    public object? Least => (entry.Validator as IValueRange)?.MinValue;

    public object? Most => (entry.Validator as IValueRange)?.MaxValue;

    public bool Hidden => entry.IsHidden || entry.Category?.IsHidden == true;

    /// <summary>The loader has four ways to be told about a change, two of them older; any of them counts.</summary>
    public bool Listened
    {
        get
        {
            try
            {
                if (entry.OnEntryValueChangedUntyped?.GetSubscribers()?.Length > 0)
                    return true;
                Type type = entry.GetType();
                object? typed = type.GetField("OnEntryValueChanged", Any)?.GetValue(entry);
                if (typed?.GetType().GetMethod("GetSubscribers")?.Invoke(typed, null) is Array { Length: > 0 })
                    return true;
                for (Type? t = type; t != null; t = t.BaseType)
                {
                    foreach (string older in new[] { "OnValueChanged", "OnValueChangedUntyped" })
                    {
                        if (t.GetField(older, Any | BindingFlags.DeclaredOnly)?.GetValue(entry) != null)
                            return true;
                    }
                }
            }
            catch
            {
                // then the page says what it knows without this
            }
            return false;
        }
    }
}

/// <summary>The running game and its mod loader, as the page needs them.</summary>
internal sealed class MelonWorld : IWorld
{
    private static readonly KeyCode[] Keyboard = Enum.GetValues(typeof(KeyCode)).Cast<KeyCode>()
        .Where(k => k != KeyCode.None && k < KeyCode.Mouse0).Distinct().ToArray();

    private readonly MelonLogger.Instance log;
    private bool keysFailed;

    public MelonWorld(MelonLogger.Instance log) => this.log = log;

    public IEnumerable<ISetting> Settings()
    {
        List<ISetting> all = new();
        foreach (MelonPreferences_Category category in MelonPreferences.Categories.ToArray())
        {
            if (category?.Entries == null)
                continue;
            foreach (MelonPreferences_Entry entry in category.Entries.ToArray())
            {
                try
                {
                    all.Add(new MelonSetting(entry));
                }
                catch (Exception ex)
                {
                    log.Warning($"{category.Identifier}/{entry?.Identifier} is left out of the page: {ex.Message}");
                }
            }
        }
        return all;
    }

    public IEnumerable<Loaded> Mods() => MelonMod.RegisteredMelons
        .Where(m => m?.Info != null)
        .Select(m => new Loaded(m.Info.Name ?? "", m.Info.Version ?? "", m.Info.Author ?? ""))
        .ToList();

    public IReadOnlyList<string> GameUses(KeyCode key)
    {
        List<string> uses = new();
        if (keysFailed)
            return uses;
        try
        {
            InputSystemRewired? input = Il2Cpp.InputManager.m_InputSystem;
            KeyboardMap? keys = input == null || input.m_Player == null ? null : input.GetKeyboardMap();
            if (keys == null)
                return uses;
            foreach (ActionElementMap map in keys.GetButtonMaps())
            {
                if (map == null || map.keyCode != key)
                    continue;
                InputAction? action = ReInput.mapping.GetAction(map.actionId);
                string name = action?.descriptiveName is { Length: > 0 } told ? told : action?.name ?? "";
                uses.Add(name == "" ? "something" : Words.Plain(name));
            }
        }
        catch (Exception ex)
        {
            keysFailed = true;
            log.Warning($"The game's own keys can't be read, so the page only checks keys against the other mods: {ex.Message}");
        }
        return uses;
    }

    public string KeyFor(string action)
    {
        try
        {
            InputSystemRewired? input = Il2Cpp.InputManager.m_InputSystem;
            InputAction? wanted = input == null || input.m_Player == null ? null : ReInput.mapping?.GetAction(action);
            if (wanted == null)
                return "";
            ActionElementMap? key = input!.GetKeyboardMap()?.GetFirstButtonMapWithAction(wanted.id);
            if (key != null && key.keyCode != KeyCode.None)
                return Words.Key(key.keyCode);
            ActionElementMap? button = input.GetMouseMap()?.GetFirstButtonMapWithAction(wanted.id);
            return button == null ? "" : button.elementIdentifierName ?? "";
        }
        catch (Exception ex)
        {
            log.Warning($"The game's key for {action} can't be read: {ex.Message}");
            return "";
        }
    }

    public KeyCode Pressed()
    {
        if (!Input.anyKeyDown)
            return KeyCode.None;
        foreach (KeyCode key in Keyboard)
        {
            if (Input.GetKeyDown(key))
                return key;
        }
        return KeyCode.None;
    }

    public void Save(IEnumerable<string> sections)
    {
        HashSet<string> wanted = new(sections);
        foreach (MelonPreferences_Category category in MelonPreferences.Categories.ToArray())
        {
            if (category != null && wanted.Contains(category.Identifier))
                category.SaveToFile(false);
        }
    }

    public void Say(string line) => log.Msg(line);

    public void Warn(string line) => log.Warning(line);
}
