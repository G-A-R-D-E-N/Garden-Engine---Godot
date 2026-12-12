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

    public CompanionAffinityTier TierOf(float value) =>
        !float.IsFinite(value) || value < Hatred ? CompanionAffinityTier.Hatred
        : value < Disdain ? CompanionAffinityTier.Disdain
        : value < Admiration ? CompanionAffinityTier.Neutral
        : value < Infatuation ? CompanionAffinityTier.Admiration
        : CompanionAffinityTier.Infatuation;
}

public sealed record CompanionAffinityChange(string RefKey, float OldValue, float NewValue, CompanionAffinityTier OldTier, CompanionAffinityTier NewTier, string? PerkKey);

public sealed record CompanionAffinityRow(string RefKey, float Value, string? GrantedPerkKey);

public sealed class CompanionAffinityBook
{
    private readonly Dictionary<string, float> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _grantedPerks = new(StringComparer.Ordinal);

    public event Action<CompanionAffinityChange>? Changed;

    public bool IsEmpty => _values.Count == 0 && _grantedPerks.Count == 0;

    public float ValueOf(string refKey) => refKey.Length > 0 && _values.TryGetValue(refKey, out var value) ? value : 0f;

    public CompanionAffinityTier TierOf(string refKey, CompanionAffinityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        return thresholds.TierOf(ValueOf(refKey));
    }

    public bool HasGrantedPerk(string refKey) => _grantedPerks.ContainsKey(refKey);

    public string? GrantedPerkOf(string refKey) => _grantedPerks.GetValueOrDefault(refKey);

    public CompanionAffinityChange? ApplyDelta(string refKey, float delta, CompanionAffinityThresholds thresholds, string? perkKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (!thresholds.IsValid || !float.IsFinite(delta) || delta == 0f) return null;
        float oldValue = ValueOf(refKey);
        float newValue = oldValue + delta;
        if (!float.IsFinite(newValue)) return null;
        var oldTier = thresholds.TierOf(oldValue);
        var newTier = thresholds.TierOf(newValue);
        string? granted = null;
        if (newTier == CompanionAffinityTier.Infatuation && perkKey is { Length: > 0 } && !_grantedPerks.ContainsKey(refKey))
        {
            _grantedPerks[refKey] = perkKey;
            granted = perkKey;
        }
        _values[refKey] = newValue;
        var change = new CompanionAffinityChange(refKey, oldValue, newValue, oldTier, newTier, granted);
        Changed?.Invoke(change);
        return change;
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
            if (row.RefKey.Length == 0 || !float.IsFinite(row.Value)) continue;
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

public static class CompanionAffinityStep
{
    public static float Of(CompanionAffinityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        return thresholds.IsValid ? (thresholds.Infatuation - thresholds.Hatred) / 20f : 0f;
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
    public const string AffinityAvifEditorId = "CA_affinity";

    private static readonly string[] Signatures = ["GLOB", "GMST"];
    private static readonly string[] TierTokens = ["hatred", "disdain", "admiration", "infatuation"];
    private static readonly string[] NumberPaths = ["GLOB\\FloatValue", "GLOB\\IntegerValue", "GMST\\FloatValue", "GMST\\IntegerValue"];

    public static CompanionAffinityFacts? Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.FindEditorId(AffinityAvifEditorId, "AVIF") is not { Length: > 0 } avif) return null;
        var values = TierTokens.Select(token => FindThreshold(reader, token)).ToArray();
        if (values.Any(value => value is null)) return null;
        var thresholds = new CompanionAffinityThresholds(values[0]!.Value, values[1]!.Value, values[2]!.Value, values[3]!.Value);
        return thresholds.IsValid ? new CompanionAffinityFacts(avif, thresholds) : null;
    }

    public static string? CompanionPerkOf(IRecordReader reader, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrEmpty(baseKey)) return null;
        foreach (var link in reader.FormLinks(baseKey, "PNAM"))
            if (reader.Signature(link) == "PERK" && IsCompanionPerk(reader, link)) return link;
        return null;
    }

    private static bool IsCompanionPerk(IRecordReader reader, string perkKey) =>
        Mentions(reader.EditorId(perkKey), "companion") || Mentions(reader.Name(perkKey), "companion");

    private static float? FindThreshold(IRecordReader reader, string token)
    {
        foreach (var signature in Signatures)
            if (FindThreshold(reader, signature, token) is { } value) return value;
        return null;
    }

    private static float? FindThreshold(IRecordReader reader, string signature, string token)
    {
        foreach (var id in reader.Winners(signature))
        {
            var editorId = reader.EditorId(id);
            if (Mentions(editorId, "affinity") && Mentions(editorId, token) && TryNumber(reader, id, out var value)) return value;
        }
        return null;
    }

    private static bool Mentions(string? text, string token) =>
        text is not null && text.Contains(token, StringComparison.OrdinalIgnoreCase);

    private static bool TryNumber(IRecordReader reader, string id, out float value)
    {
        foreach (var path in NumberPaths)
            if (float.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value)) return true;
        value = 0f;
        return false;
    }
}
}
