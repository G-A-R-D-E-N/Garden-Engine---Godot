namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Conditions;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;

public static class PairedRecordReader
{
    private const int MaxConditions = 64;

    public static PairedSettings Settings(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var rows = new List<(PairedSettingKind Kind, double? Value)>();
        foreach (var id in reader.Winners("GMST"))
        {
            var editorId = reader.EditorId(id);
            if (string.IsNullOrWhiteSpace(editorId)) continue;
            var kind = ClassifyGmst(editorId);
            if (kind is null) continue;
            var value = Real(reader.Scalar(id, GmstSettings.FloatPath)) ?? Whole(reader.Scalar(id, GmstSettings.IntegerPath));
            if (value is null) continue;
            rows.Add((kind.Value, value));
        }
        return PairedSettings.FromClassified(rows);
    }

    private static readonly Dictionary<string, PairedSettingKind> GmstKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iKillMoveChance"] = PairedSettingKind.Chance,
        ["fKillMoveDurationSeconds"] = PairedSettingKind.Duration,
        ["fKillMoveHealthThreshold"] = PairedSettingKind.HealthThreshold,
        ["fPairedSeparationDistance"] = PairedSettingKind.Separation,
        ["fCombatSneak1HSwordMult"] = PairedSettingKind.SneakMultiplier,
    };

    internal static PairedSettingKind? ClassifyGmst(string editorId) =>
        GmstKinds.TryGetValue(editorId, out var kind) ? kind : null;

    internal static (bool Killmove, bool StealthKill, bool Paired, string? PartnerKey) ClassifyIdle(IReadOnlyDictionary<string, string?> fields)
    {
        var killmove = fields.Any(field => field.Key.Contains("Kill", StringComparison.OrdinalIgnoreCase) && Truthy(field.Value));
        var stealth = fields.Any(field => field.Key.Contains("Stealth", StringComparison.OrdinalIgnoreCase) && Truthy(field.Value));
        var partner = fields
            .Where(field => (field.Key.Contains("Partner", StringComparison.OrdinalIgnoreCase) || field.Key.Contains("Supporting", StringComparison.OrdinalIgnoreCase) || field.Key.Contains("TargetIdle", StringComparison.OrdinalIgnoreCase)) && field.Value is { Length: > 0 } value && value.Contains(':'))
            .OrderBy(field => field.Key, StringComparer.Ordinal)
            .Select(field => field.Value)
            .FirstOrDefault();
        var paired = partner is not null || fields.Any(field => field.Key.Contains("Paired", StringComparison.OrdinalIgnoreCase) && Truthy(field.Value));
        return (killmove, stealth, paired, partner);
    }

    public static IReadOnlyList<PairedIdle> Candidates(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var list = new List<PairedIdle>();
        foreach (var id in reader.Winners("IDLE"))
            if (Read(reader, id) is { } idle) list.Add(idle);
        return list
            .OrderBy(idle => idle.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static PairedIdle? Read(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader is not RadicleRecordReader concrete || string.IsNullOrWhiteSpace(id)) return null;
        return concrete.PairedIdle(id);
    }

    internal static PairedIdle? Map(
        string key,
        string? animationFile,
        string? animationEvent,
        string? parentKey,
        IReadOnlyDictionary<string, string?> fields,
        IReadOnlyList<PairedCondition> conditions) =>
        string.IsNullOrWhiteSpace(key) && string.IsNullOrWhiteSpace(animationFile) && string.IsNullOrWhiteSpace(animationEvent)
            ? null
            : Build(key, animationFile, animationEvent, parentKey, fields, conditions);

    internal static PairedIdle Build(
        string key,
        string? animationFile,
        string? animationEvent,
        string? parentKey,
        IReadOnlyDictionary<string, string?> fields,
        IReadOnlyList<PairedCondition> conditions)
    {
        var classified = ClassifyIdle(fields);
        return new PairedIdle(key, animationFile, animationEvent, parentKey, fields, conditions, classified.Killmove, classified.StealthKill, classified.Paired, classified.PartnerKey);
    }

    internal static bool Truthy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (bool.TryParse(text, out var flag)) return flag;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) return number != 0;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)) return double.IsFinite(real) && real != 0;
        return true;
    }

    internal static double? Real(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    internal static int? Whole(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    internal static PairedCondition? MapCondition(
        RadicleCondition row,
        FormKey? comparisonForm,
        FormKey? param1Form,
        FormKey? param2Form,
        FormKey? referenceForm,
        string? functionName,
        int? param1Raw = null)
    {
        var globalKey = (row.FlagsByte & 4) != 0 ? comparisonForm : null;
        var global = globalKey is { } globalForm ? RecordKey.Format(globalForm) : null;
        var param1 = param1Form is { } paramForm && functionName is "HasKeyword" or "GetIsID" or "GetRace" or "GetIsRace" or "GetGlobalValue" or "GetIsVoiceType"
            ? RecordKey.Format(paramForm)
            : null;
        var reference = referenceForm is { } referenceKey ? RecordKey.Format(referenceKey) : null;
        var raw = functionName is "GetIsSex" ? param1Raw : null;
        return new PairedCondition(new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference), functionName, param1, global, reference, raw);
    }

    internal static int ConditionCap => MaxConditions;
}
}
