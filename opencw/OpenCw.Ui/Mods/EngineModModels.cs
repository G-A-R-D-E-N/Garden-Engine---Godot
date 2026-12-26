using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Top-level categories shown in the unified Garden Engine Mods &amp; Settings menu.
/// </summary>
public enum EngineModCategory
{
    All = 0,
    Workshop = 1,
    Vehicles = 2,
    F4se = 3,
    Engine = 4,
    InstalledMods = 5,
}

/// <summary>
/// Supported live setting control kinds for an <see cref="EngineModEntry"/>.
/// </summary>
public enum EngineModSettingKind
{
    Toggle = 0,
    Slider = 1,
    Choice = 2,
}

/// <summary>
/// Selectable option for a <see cref="EngineModSettingKind.Choice"/> setting.
/// </summary>
public sealed record EngineModChoice(string Id, string Label);

/// <summary>
/// Typed value stored for an <see cref="EngineModSetting"/>.
/// </summary>
public readonly record struct EngineModValue(
    EngineModSettingKind Kind,
    bool BoolValue,
    double NumberValue,
    string TextValue)
{
    public static EngineModValue FromBool(bool value) =>
        new(EngineModSettingKind.Toggle, value, 0d, string.Empty);

    public static EngineModValue FromNumber(double value) =>
        new(EngineModSettingKind.Slider, false, value, string.Empty);

    public static EngineModValue FromChoice(string id) =>
        new(EngineModSettingKind.Choice, false, 0d, id ?? string.Empty);

    private static readonly IReadOnlyDictionary<EngineModSettingKind, Func<EngineModValue, IReadOnlyList<EngineModChoice>?, string, string>> DisplayFormatters =
        new Dictionary<EngineModSettingKind, Func<EngineModValue, IReadOnlyList<EngineModChoice>?, string, string>>
        {
            [EngineModSettingKind.Toggle] = (value, _, _) => value.BoolValue ? "ON" : "OFF",
            [EngineModSettingKind.Slider] = (value, _, unit) =>
            {
                var formatted = Math.Abs(value.NumberValue - Math.Round(value.NumberValue)) < 0.0001
                    ? value.NumberValue.ToString("0", CultureInfo.InvariantCulture)
                    : value.NumberValue.ToString("0.###", CultureInfo.InvariantCulture);
                return string.IsNullOrEmpty(unit) ? formatted : $"{formatted}{unit}";
            },
            [EngineModSettingKind.Choice] = (value, choices, _) =>
            {
                if (choices is not null)
                {
                    foreach (var choice in choices)
                    {
                        if (string.Equals(choice.Id, value.TextValue, StringComparison.OrdinalIgnoreCase))
                            return choice.Label;
                    }
                }
                return value.TextValue;
            },
        };

    private static readonly IReadOnlyDictionary<EngineModSettingKind, Func<EngineModValue, string>> Serializers =
        new Dictionary<EngineModSettingKind, Func<EngineModValue, string>>
        {
            [EngineModSettingKind.Toggle] = value => value.BoolValue ? "true" : "false",
            [EngineModSettingKind.Slider] = value => value.NumberValue.ToString("R", CultureInfo.InvariantCulture),
            [EngineModSettingKind.Choice] = value => value.TextValue,
        };

    private static readonly IReadOnlyDictionary<EngineModSettingKind, Func<string, (bool Ok, EngineModValue Value)>> Parsers =
        new Dictionary<EngineModSettingKind, Func<string, (bool Ok, EngineModValue Value)>>
        {
            [EngineModSettingKind.Toggle] = raw =>
                bool.TryParse(raw, out var b)
                    ? (true, FromBool(b))
                    : (false, default),
            [EngineModSettingKind.Slider] = raw =>
                double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
                    ? (true, FromNumber(d))
                    : (false, default),
            [EngineModSettingKind.Choice] = raw => (true, FromChoice(raw ?? string.Empty)),
        };

    public string ToDisplayString(IReadOnlyList<EngineModChoice>? choices = null, string unit = "") =>
        DisplayFormatters.TryGetValue(Kind, out var formatter)
            ? formatter(this, choices, unit)
            : string.Empty;

    public string ToSerializedString() =>
        Serializers.TryGetValue(Kind, out var serializer)
            ? serializer(this)
            : string.Empty;

    public bool TryParse(string raw, out EngineModValue parsed)
    {
        if (Parsers.TryGetValue(Kind, out var parser))
        {
            var result = parser(raw);
            if (result.Ok)
            {
                parsed = result.Value;
                return true;
            }
        }
        parsed = this;
        return false;
    }
}

/// <summary>
/// Live, typed setting belonging to an <see cref="EngineModEntry"/>.
/// Backed by optional getter/setter delegates so entries can bind directly to
/// <see cref="Settings.SettingsModel"/>, <see cref="Mcm.McmUiPrefsStore"/>, or a JSON store.
/// </summary>
public sealed class EngineModSetting
{
    private readonly Func<EngineModValue>? _getter;
    private readonly Action<EngineModValue>? _setter;
    private EngineModValue _localValue;

    public EngineModSetting(
        string id,
        string label,
        string description,
        EngineModSettingKind kind,
        EngineModValue defaultValue,
        Func<EngineModValue>? getter = null,
        Action<EngineModValue>? setter = null,
        double min = 0d,
        double max = 1d,
        double step = 0.1d,
        string unit = "",
        IReadOnlyList<EngineModChoice>? choices = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Setting id must not be empty.", nameof(id));
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Setting label must not be empty.", nameof(label));

        Id = id.Trim();
        Label = label.Trim();
        Description = description ?? string.Empty;
        Kind = kind;
        Min = min;
        Max = max;
        Step = step;
        Unit = unit ?? string.Empty;
        Choices = choices ?? Array.Empty<EngineModChoice>();
        DefaultValue = Normalize(defaultValue);
        _localValue = DefaultValue;
        _getter = getter;
        _setter = setter;
    }

    public string Id { get; }
    public string Label { get; }
    public string Description { get; }
    public EngineModSettingKind Kind { get; }
    public EngineModValue DefaultValue { get; }
    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public string Unit { get; }
    public IReadOnlyList<EngineModChoice> Choices { get; }

    public EngineModValue Value => Normalize(_getter is not null ? _getter() : _localValue);

    public bool IsDefault => Value.Equals(DefaultValue);

    public string DisplayValue => Value.ToDisplayString(Choices, Unit);

    public static EngineModSetting Toggle(
        string id,
        string label,
        string description,
        bool defaultValue,
        Func<bool>? getter = null,
        Action<bool>? setter = null) =>
        new(
            id,
            label,
            description,
            EngineModSettingKind.Toggle,
            EngineModValue.FromBool(defaultValue),
            getter is null ? null : () => EngineModValue.FromBool(getter()),
            setter is null ? null : v => setter(v.BoolValue));

    public static EngineModSetting Slider(
        string id,
        string label,
        string description,
        double defaultValue,
        double min,
        double max,
        double step,
        string unit = "",
        Func<double>? getter = null,
        Action<double>? setter = null) =>
        new(
            id,
            label,
            description,
            EngineModSettingKind.Slider,
            EngineModValue.FromNumber(defaultValue),
            getter is null ? null : () => EngineModValue.FromNumber(getter()),
            setter is null ? null : v => setter(v.NumberValue),
            min: min,
            max: max,
            step: step,
            unit: unit);

    public static EngineModSetting Choice(
        string id,
        string label,
        string description,
        string defaultChoiceId,
        IReadOnlyList<EngineModChoice> choices,
        Func<string>? getter = null,
        Action<string>? setter = null) =>
        new(
            id,
            label,
            description,
            EngineModSettingKind.Choice,
            EngineModValue.FromChoice(defaultChoiceId),
            getter is null ? null : () => EngineModValue.FromChoice(getter()),
            setter is null ? null : v => setter(v.TextValue),
            choices: choices);

    public void SetValue(EngineModValue raw)
    {
        var normalized = Normalize(raw);
        _localValue = normalized;
        _setter?.Invoke(normalized);
    }

    private static readonly IReadOnlyDictionary<EngineModSettingKind, Action<EngineModSetting, EngineModValue, int>> Steppers =
        new Dictionary<EngineModSettingKind, Action<EngineModSetting, EngineModValue, int>>
        {
            [EngineModSettingKind.Toggle] = (setting, current, _) =>
                setting.SetValue(EngineModValue.FromBool(!current.BoolValue)),
            [EngineModSettingKind.Slider] = (setting, current, direction) =>
            {
                var step = setting.Step > 0d ? setting.Step : (setting.Max - setting.Min) / 10d;
                var next = current.NumberValue + (direction > 0 ? step : -step);
                setting.SetValue(EngineModValue.FromNumber(next));
            },
            [EngineModSettingKind.Choice] = (setting, current, direction) =>
            {
                if (setting.Choices.Count == 0) return;
                var idx = 0;
                for (var i = 0; i < setting.Choices.Count; i++)
                {
                    if (string.Equals(setting.Choices[i].Id, current.TextValue, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                var nextIdx = ((idx + (direction > 0 ? 1 : -1)) % setting.Choices.Count + setting.Choices.Count) % setting.Choices.Count;
                setting.SetValue(EngineModValue.FromChoice(setting.Choices[nextIdx].Id));
            },
        };

    private static readonly IReadOnlyDictionary<EngineModSettingKind, Func<EngineModSetting, EngineModValue, EngineModValue>> Normalizers =
        new Dictionary<EngineModSettingKind, Func<EngineModSetting, EngineModValue, EngineModValue>>
        {
            [EngineModSettingKind.Toggle] = (_, raw) => EngineModValue.FromBool(raw.BoolValue),
            [EngineModSettingKind.Slider] = (setting, raw) =>
            {
                var n = double.IsFinite(raw.NumberValue) ? raw.NumberValue : setting.DefaultValue.NumberValue;
                if (setting.Max > setting.Min)
                {
                    n = Math.Clamp(n, setting.Min, setting.Max);
                    if (setting.Step > 0d)
                    {
                        n = Math.Clamp(
                            setting.Min + Math.Round((n - setting.Min) / setting.Step, MidpointRounding.AwayFromZero) * setting.Step,
                            setting.Min,
                            setting.Max);
                    }
                }
                return EngineModValue.FromNumber(Math.Round(n, 6));
            },
            [EngineModSettingKind.Choice] = (setting, raw) =>
            {
                if (setting.Choices.Count == 0)
                    return EngineModValue.FromChoice(raw.TextValue);
                foreach (var choice in setting.Choices)
                {
                    if (string.Equals(choice.Id, raw.TextValue, StringComparison.OrdinalIgnoreCase))
                        return EngineModValue.FromChoice(choice.Id);
                }
                return EngineModValue.FromChoice(setting.Choices[0].Id);
            },
        };

    public void StepValue(int direction)
    {
        if (direction == 0) return;
        if (Steppers.TryGetValue(Kind, out var stepper))
            stepper(this, Value, direction);
    }

    public void ResetToDefault() => SetValue(DefaultValue);

    public EngineModValue Normalize(EngineModValue raw) =>
        Normalizers.TryGetValue(Kind, out var normalizer)
            ? normalizer(this, raw)
            : raw;
}

/// <summary>
/// Describes a single custom Garden Engine feature, subsystem, or mod entry
/// displayed in the unified Mods &amp; Settings menu.
/// </summary>
public sealed class EngineModEntry
{
    private readonly Func<bool>? _enabledGetter;
    private readonly Action<bool>? _enabledSetter;
    private bool _localEnabled;

    public EngineModEntry(
        string id,
        string name,
        EngineModCategory category,
        string summary,
        bool defaultEnabled = true,
        string statusBadge = "BUILT-IN",
        IReadOnlyList<EngineModSetting>? settings = null,
        Func<bool>? enabledGetter = null,
        Action<bool>? enabledSetter = null,
        bool canToggle = true,
        string source = "Garden Engine")
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Entry id must not be empty.", nameof(id));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Entry name must not be empty.", nameof(name));
        if (category == EngineModCategory.All)
            throw new ArgumentException("Entry category must be a concrete category, not All.", nameof(category));

        Id = id.Trim();
        Name = name.Trim();
        Category = category;
        Summary = summary ?? string.Empty;
        DefaultEnabled = defaultEnabled;
        StatusBadge = string.IsNullOrWhiteSpace(statusBadge) ? "BUILT-IN" : statusBadge.Trim();
        Settings = settings ?? Array.Empty<EngineModSetting>();
        CanToggle = canToggle;
        Source = string.IsNullOrWhiteSpace(source) ? "Garden Engine" : source.Trim();
        _localEnabled = defaultEnabled;
        _enabledGetter = enabledGetter;
        _enabledSetter = enabledSetter;
    }

    public string Id { get; }
    public string Name { get; }
    public EngineModCategory Category { get; }
    public string Summary { get; }
    public bool DefaultEnabled { get; }
    public string StatusBadge { get; }
    public IReadOnlyList<EngineModSetting> Settings { get; }
    public bool CanToggle { get; }
    public string Source { get; }

    public bool Enabled => _enabledGetter is not null ? _enabledGetter() : _localEnabled;

    public bool IsModified => Enabled != DefaultEnabled || Settings.Any(s => !s.IsDefault);

    public string SearchText =>
        $"{Name} {Summary} {StatusBadge} {Source} {CategoryLabel(Category)} " +
        string.Join(" ", Settings.Select(s => $"{s.Label} {s.Description}"));

    public void SetEnabled(bool enabled)
    {
        if (!CanToggle) return;
        _localEnabled = enabled;
        _enabledSetter?.Invoke(enabled);
    }

    public void Toggle() => SetEnabled(!Enabled);

    public void ResetToDefaults()
    {
        if (CanToggle)
            SetEnabled(DefaultEnabled);
        foreach (var setting in Settings)
            setting.ResetToDefault();
    }

    private static readonly IReadOnlyDictionary<EngineModCategory, string> CategoryLabels =
        new Dictionary<EngineModCategory, string>
        {
            [EngineModCategory.All] = "ALL",
            [EngineModCategory.Workshop] = "WORKSHOP",
            [EngineModCategory.Vehicles] = "VEHICLES & DRIVABLES",
            [EngineModCategory.F4se] = "F4SE NATIVE & COMPAT",
            [EngineModCategory.Engine] = "ENGINE & GAMEPLAY",
            [EngineModCategory.InstalledMods] = "INSTALLED MODS / MCM",
        };

    public static string CategoryLabel(EngineModCategory category) =>
        CategoryLabels.TryGetValue(category, out var label)
            ? label
            : category.ToString().ToUpperInvariant();
}
