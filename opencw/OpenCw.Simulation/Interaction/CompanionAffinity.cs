namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;

public enum CompanionAffinityTier { Hatred = 0, Disdain = 1, Neutral = 2, Admiration = 3, Infatuation = 4 }

public sealed record CompanionAffinityThresholds(float Hatred, float Disdain, float Admiration, float Infatuation)
{
    public bool IsValid =>
        float.IsFinite(Hatred) && float.IsFinite(Disdain) && float.IsFinite(Admiration) && float.IsFinite(Infatuation)
        && Hatred < Disdain && Disdain < Admiration && Admiration < Infatuation;

    public CompanionAffinityTier TierOf(double value) =>
        !double.IsFinite(value) || value < Hatred ? CompanionAffinityTier.Hatred
        : value < Disdain ? CompanionAffinityTier.Disdain
        : value < Admiration ? CompanionAffinityTier.Neutral
        : value < Infatuation ? CompanionAffinityTier.Admiration
        : CompanionAffinityTier.Infatuation;
}

public sealed record CompanionAffinityChange(string RefKey, double OldValue, double NewValue, CompanionAffinityTier OldTier, CompanionAffinityTier NewTier, string? PerkKey);

public sealed record CompanionAffinityRow(string RefKey, double Value, string? GrantedPerkKey);

public sealed class CompanionAffinityBook
{
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _grantedPerks = new(StringComparer.OrdinalIgnoreCase);

    public event Action<CompanionAffinityChange>? Changed;

    public bool IsEmpty => _values.Count == 0 && _grantedPerks.Count == 0;

    public double ValueOf(string refKey) => refKey.Length > 0 && _values.TryGetValue(refKey, out var value) ? value : 0;

    public CompanionAffinityTier TierOf(string refKey, CompanionAffinityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        return thresholds.TierOf(ValueOf(refKey));
    }

    public bool HasGrantedPerk(string refKey) => _grantedPerks.ContainsKey(refKey);

    public string? GrantedPerkOf(string refKey) => _grantedPerks.GetValueOrDefault(refKey);

    public CompanionAffinityChange? SetValue(string refKey, double value, CompanionAffinityThresholds thresholds, string? perkKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        ArgumentNullException.ThrowIfNull(thresholds);
        double oldValue = ValueOf(refKey);
        if (!thresholds.IsValid || !double.IsFinite(value) || value == oldValue) return null;
        var oldTier = thresholds.TierOf(oldValue);
        var newTier = thresholds.TierOf(value);
        string? granted = null;
        if (newTier == CompanionAffinityTier.Infatuation && perkKey is { Length: > 0 } && !_grantedPerks.ContainsKey(refKey))
        {
            _grantedPerks[refKey] = perkKey;
            granted = perkKey;
        }
        _values[refKey] = value;
        var change = new CompanionAffinityChange(refKey, oldValue, value, oldTier, newTier, granted);
        Changed?.Invoke(change);
        return change;
    }

    public CompanionAffinityChange? Record(string refKey, double? previous, double value, CompanionAffinityThresholds thresholds, string? perkKey = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        if (previous is { } held && double.IsFinite(held)) _values[refKey] = held;
        return SetValue(refKey, value, thresholds, perkKey);
    }

    public void Seed(string refKey, double value)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        if (double.IsFinite(value)) _values[refKey] = value;
    }

    public IReadOnlyList<CompanionAffinityRow> Rows() =>
        _values.Keys.Order(StringComparer.Ordinal)
            .Select(key => new CompanionAffinityRow(key, _values[key], GrantedPerkOf(key))).ToArray();

    public void RestoreRows(IEnumerable<CompanionAffinityRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _values.Clear();
        _grantedPerks.Clear();
        foreach (var row in rows)
        {
            if (row.RefKey.Length == 0 || !double.IsFinite(row.Value)) continue;
            _values[row.RefKey] = row.Value;
            if (row.GrantedPerkKey is { Length: > 0 }) _grantedPerks[row.RefKey] = row.GrantedPerkKey;
        }
    }

    public void Clear()
    {
        _values.Clear();
        _grantedPerks.Clear();
    }
}

public static class CompanionAffinityText
{
    public static string? Notice(CompanionAffinityChange change, string displayName)
    {
        ArgumentNullException.ThrowIfNull(change);
        var name = string.IsNullOrWhiteSpace(displayName) ? "Your companion" : displayName.Trim();
        if (change.NewTier == change.OldTier) return null;
        if (change.NewTier > change.OldTier) return Rising(change.NewTier, name);
        return Falling(change.NewTier, name);
    }

    private static string? Rising(CompanionAffinityTier tier, string name) =>
        tier == CompanionAffinityTier.Infatuation ? name + " loves that."
        : tier == CompanionAffinityTier.Admiration ? name + " likes that."
        : null;

    private static string? Falling(CompanionAffinityTier tier, string name) =>
        tier == CompanionAffinityTier.Hatred ? name + " hates that."
        : tier == CompanionAffinityTier.Disdain ? name + " dislikes that."
        : null;
}

public sealed record CompanionAffinityFacts(string AffinityAvif, CompanionAffinityThresholds Thresholds);

public static class CompanionAffinityRecords
{
    private const string ValuePath = "GLOB\\Value";

    private static readonly string[] TierGlobals = ["CA_T5_Hatred", "CA_T4_Disdain", "CA_T2_Admiration", "CA_T1_Infatuation"];

    public static CompanionAffinityFacts? Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (NpcAffinity.Resolve(reader) is not { } avif) return null;
        var values = TierGlobals.Select(editorId => Global(reader, editorId)).ToArray();
        if (values.Any(value => value is null)) return null;
        var thresholds = new CompanionAffinityThresholds(values[0]!.Value, values[1]!.Value, values[2]!.Value, values[3]!.Value);
        return thresholds.IsValid ? new CompanionAffinityFacts(avif, thresholds) : null;
    }

    public static string? CompanionPerkOf(IRecordReader reader, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrEmpty(baseKey)) return null;
        return reader.BaseScriptObject(baseKey, "InfatuationPerk") is { } perk && reader.Signature(perk) == "PERK" ? perk : null;
    }

    private static float? Global(IRecordReader reader, string editorId) =>
        reader.FindEditorId(editorId, "GLOB") is { } key
        && float.TryParse(reader.Scalar(key, ValuePath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && float.IsFinite(value) ? value : null;
}
}
