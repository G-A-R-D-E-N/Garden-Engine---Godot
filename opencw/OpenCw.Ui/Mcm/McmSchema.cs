using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Mcm;

public enum McmPluginKind
{
    Unknown = 0,
    Esm,
    Esp,
    Esl,
    Virtual,
}

public enum McmControlKind
{
    Switcher = 0,
    Slider,
    Stepper,
    Dropdown,
    Button,
    Hotkey,
    Text,
    Header,
    Spacer,
}

public enum McmValueSourceKind
{
    None = 0,
    ModSettingBool,
    ModSettingInt,
    ModSettingFloat,
    ModSettingString,
    GlobalValue,
    GameSetting,
    PropertyValueBool,
    PropertyValueInt,
    PropertyValueFloat,
    PropertyValueString,
    ModIni,
    ModToml,
    ModJson,
    Hotkey,
    Action,
}

public enum McmActionType
{
    None = 0,
    CallFunction,
    CallGlobalFunction,
    SendEvent,
    RunConsoleCommand,
}

[Flags]
public enum McmKeyModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
}

public readonly record struct McmKeybindBinding(int KeyCode, McmKeyModifiers Modifiers)
{
    public static readonly McmKeybindBinding Empty = new(0, McmKeyModifiers.None);

    public bool IsBound => KeyCode > 0;

    public string Encode()
    {
        if (KeyCode <= 0) return "0";
        return Modifiers == McmKeyModifiers.None
            ? KeyCode.ToString(CultureInfo.InvariantCulture)
            : $"{KeyCode.ToString(CultureInfo.InvariantCulture)}|{(int)Modifiers}";
    }

    public static McmKeybindBinding Decode(object? value)
    {
        if (value is null)
        {
            return Empty;
        }
        else if (value is McmKeybindBinding binding)
        {
            return binding.KeyCode > 0 ? binding : Empty;
        }
        else if (value is int i)
        {
            return i > 0 ? new McmKeybindBinding(i, McmKeyModifiers.None) : Empty;
        }
        else if (value is long l)
        {
            var li = unchecked((int)l);
            return li > 0 ? new McmKeybindBinding(li, McmKeyModifiers.None) : Empty;
        }
        else if (value is double d)
        {
            var di = (int)Math.Truncate(d);
            return di > 0 ? new McmKeybindBinding(di, McmKeyModifiers.None) : Empty;
        }
        else if (value is string s)
        {
            var trimmed = s.Trim();
            if (trimmed.Length == 0) return Empty;
            var sep = trimmed.IndexOf('|');
            if (sep > 0 && sep < trimmed.Length - 1)
            {
                if (int.TryParse(trimmed.AsSpan(0, sep), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code > 0)
                {
                    var mods = int.TryParse(trimmed.AsSpan(sep + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var modInt)
                        ? (McmKeyModifiers)(modInt & (int)(McmKeyModifiers.Shift | McmKeyModifiers.Ctrl | McmKeyModifiers.Alt))
                        : McmKeyModifiers.None;
                    return new McmKeybindBinding(code, mods);
                }
                return Empty;
            }
            return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var plain) && plain > 0
                ? new McmKeybindBinding(plain, McmKeyModifiers.None)
                : Empty;
        }
        else
        {
            return int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fallback) && fallback > 0
                ? new McmKeybindBinding(fallback, McmKeyModifiers.None)
                : Empty;
        }
    }
}

public sealed record McmKeybindDef(string Id, string Description, McmActionDef Action);

public sealed record McmKeybindsConfig(string ModName, IReadOnlyList<McmKeybindDef> Keybinds);

public sealed class McmActionDef
{
    public McmActionType Type { get; init; }
    public string? Form { get; init; }
    public string? Script { get; init; }
    public string? Function { get; init; }
    public string? EventName { get; init; }
    public string? Command { get; init; }
    public IReadOnlyList<object?> Params { get; init; } = Array.Empty<object?>();
}

public sealed class McmControl
{
    public string Id { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string HelpText { get; init; } = string.Empty;
    public McmControlKind Kind { get; init; }
    public McmValueSourceKind SourceKind { get; init; }
    public string? SourceForm { get; init; }
    public string? PropertyName { get; init; }
    public bool IsIntegerGameSetting { get; init; }
    public double Min { get; init; }
    public double Max { get; init; } = 1.0;
    public double Step { get; init; } = 1.0;
    public string? ValueFormat { get; init; }
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    public string? OptionsFormList { get; init; }
    public int GroupControl { get; init; }
    public int GroupCondition { get; init; }
    public string? GroupControlKey { get; init; }
    public IReadOnlyList<string> GroupConditions { get; init; } = Array.Empty<string>();
    public McmActionDef? ActionDef { get; init; }
    public object? DefaultValue { get; init; }
    public object? CurrentValue { get; set; }
    public bool IsModified { get; set; }

    public bool IsInteractive => Kind is not (McmControlKind.Header or McmControlKind.Spacer or McmControlKind.Text);
}

public sealed class McmPage
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<McmControl> Controls { get; init; } = Array.Empty<McmControl>();
}

public sealed class McmModEntry
{
    public string ModId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string PluginFileName { get; init; } = string.Empty;
    public int LoadOrderIndex { get; init; } = -1;
    public McmPluginKind PluginKind { get; init; }
    public bool HasMcmJson { get; init; }
    public bool IsBaseMaster { get; init; }
    public int MinMcmVersion { get; init; }
    public IReadOnlyList<string> PluginRequirements { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MissingPluginRequirements { get; init; } = Array.Empty<string>();
    public bool HasMissingRequirements => MissingPluginRequirements.Count > 0;
    public IReadOnlyList<string> Masters { get; init; } = Array.Empty<string>();
    public int RecordCount { get; init; }
    public IReadOnlyList<McmPage> Pages { get; init; } = Array.Empty<McmPage>();
    public string SummaryText { get; init; } = string.Empty;
    public string SourceBadge { get; init; } = string.Empty;
    public string AssetSummary { get; init; } = string.Empty;

    public bool HasModifiedControls => Pages.Any(page => page.Controls.Any(control => control.IsModified));
}

/// <summary>
/// Runtime bridge for reading/writing live MCM control values and invoking MCM actions.
/// </summary>
public interface IMcmValueBridge
{
    object? ReadModSetting(string modId, string settingId, McmValueSourceKind kind);
    void WriteModSetting(string modId, string settingId, McmValueSourceKind kind, object? value);

    float? ReadGlobalValue(string sourceForm);
    bool WriteGlobalValue(string sourceForm, float value);

    object? ReadGameSetting(string settingName);
    bool WriteGameSetting(string settingName, object? value);

    object? ReadPropertyValue(string sourceForm, string? scriptName, string propertyName, McmValueSourceKind kind);
    bool WritePropertyValue(string sourceForm, string? scriptName, string propertyName, McmValueSourceKind kind, object? value);

    string? ReadModIni(string modId, string settingId);
    void WriteModIni(string modId, string settingId, string value);

    string? ReadModConfig(string modId, string fileName, string settingId, McmValueSourceKind kind) =>
        ReadModIni(modId, settingId);

    void WriteModConfig(string modId, string fileName, string settingId, McmValueSourceKind kind, string value) =>
        WriteModIni(modId, settingId, value);

    int ReadKeybind(string modId, string keybindId);
    void WriteKeybind(string modId, string keybindId, int keyCode);

    McmKeybindBinding ReadKeybindBinding(string modId, string keybindId) =>
        new(ReadKeybind(modId, keybindId), McmKeyModifiers.None);

    void WriteKeybindBinding(string modId, string keybindId, McmKeybindBinding binding) =>
        WriteKeybind(modId, keybindId, binding.KeyCode);

    bool InvokeAction(McmModEntry mod, McmControl control, McmActionDef action);
}
