using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed record ResourceBase(IReadOnlyDictionary<string, double> Amounts, bool WorkObject, bool IsResource);

internal static class WorkshopResourceRecords
{
    public const string ResourceObjectValue = "WorkshopResourceObject";

    public static IReadOnlyDictionary<string, ResourceBase> BasesOf(string native, IEnumerable<string> baseKeys)
    {
        var wanted = baseKeys.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var failures = 0L;
        Exception? unread = null;
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                var marker = reader.FindEditorId(ResourceObjectValue, "AVIF");
                var read = wanted.ToDictionary(key => key, key => Base(records, reader, key, marker), StringComparer.OrdinalIgnoreCase);
                failures = reader.FailureCount;
                return read;
            },
            out var found, ex =>
            {
                unread = ex;
                GD.PushWarning($"[Papyrus] workshop resource record read failed: {ex.Message}");
            }) && unread is null)
            throw Refused(native, "the record sources are not loaded", RefusalReason.MissingService);
        if (unread is not null || failures > 0) throw Refused(native, "a workshop resource record could not be read");
        return found;
    }

    private static ResourceBase Base(RecordSource records, IRecordReader reader, string baseKey, string? marker)
    {
        var amounts = Amounts(reader, baseKey);
        var work = reader.FormLinks(baseKey, "KWDA").Any(link => reader.EditorId(link) == WorkshopObjectRecords.WorkObjectKeyword);
        var resource = marker is null || amounts.GetValueOrDefault(marker) != 0 || reader.Signature(baseKey) is "NPC_" or "LVLN"
            || (GameLoader.TryParseKey(baseKey, out var form) && FurnitureInfo.SleepsOn(records, form));
        return new ResourceBase(amounts, work, resource);
    }

    private static IReadOnlyDictionary<string, double> Amounts(IRecordReader reader, string baseKey)
    {
        var amounts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (reader.Signature(baseKey) is not { } signature) return amounts;
        var rows = reader.List(baseKey, signature + "\\" + SettlementResourceFacts.PropertyActorValuePath);
        var values = reader.List(baseKey, signature + "\\" + SettlementResourceFacts.PropertyValuePath);
        if (rows is null || values is null) return amounts;
        for (var i = 0; i < rows.Count && i < values.Count; i++)
            if (double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && double.IsFinite(amount))
                amounts[rows[i]] = amounts.GetValueOrDefault(rows[i]) + amount;
        return amounts;
    }
}
