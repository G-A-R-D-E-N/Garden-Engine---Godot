namespace OpenCommonwealth.Services.Ui.Records
{
using System;
using System.Collections.Generic;
using System.Globalization;
using Radicle.Interop;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

public sealed record AliasDisplay(string? Reference, string Display);

public sealed record QuestAliasRef(uint? Id, string Name, string? ForcedReference);

public sealed record RecordCondition(RadicleCondition Row, FormKey? Global, FormKey? Param1, FormKey? Param2, FormKey? Reference)
{
    public float ComparisonFloat => Row.ComparisonFloat;

    public bool IsMinimumCompare => Row.CompareOperator is ConditionCompare.GreaterThan or ConditionCompare.GreaterThanOrEqualTo;

    public static RecordCondition From(RecipeCondition condition) =>
        new(condition.Row, condition.Global, condition.Param1, condition.Param2, condition.Reference);
}

public static class RecordKey
{
    public static string Format(string plugin, uint localId) => Compose(plugin, localId);

    private static string Compose(string plugin, uint localId) =>
        string.Create(CultureInfo.InvariantCulture, $"{localId:X6}:{plugin}");

    public static string Format(FormKey key) => Compose(key.Plugin, key.LocalId);

    public static string? FormatNonZero(string? text) =>
        TryParse(text, out var plugin, out var local) && local != 0 ? Compose(plugin, local) : null;

    public static bool TryParse(string? id, out string plugin, out uint localId)
    {
        plugin = string.Empty;
        localId = 0;
        if (id is null)
            return false;
        var colon = id.IndexOf(':');
        if (colon <= 0 || colon == id.Length - 1
            || !uint.TryParse(id.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out localId))
            return false;
        plugin = id[(colon + 1)..];
        return true;
    }
}

public static class RadicleConditionIds
{
    public static ushort? Id(string name) => ConditionFunctions.Id(name);
}

/// <summary>Invariant: Radicle failure check for callers outside the record doorway.</summary>
public static class RadicleRecordFailures
{
    public static bool IsRadicleFailure(Exception ex) => ex is RadicleException;
}

/// <summary>Constraint: record source for the environment alone; the reader never resolves names through it.</summary>
public sealed class EnvOnlyRecordSource(RadicleEnvironment environment) : IRecordSource
{
    public RadicleEnvironment Environment { get; } = environment;

    public StringTables Strings => null!;
}

public static class RadicleBodyWeights
{
    public static (float Thin, float Muscular, float Large)? Read(RadicleEnvironment environment, Record npc)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return Read(new RadicleRecordReader(new EnvOnlyRecordSource(environment)), RecordKey.Format(environment.Info(npc).FormKey));
    }

    public static (float Thin, float Muscular, float Large)? Read(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.NpcTemplateSource(id, NpcTemplateSlot.Traits) is not { } traits) return null;
        if (traits.Reason is not (NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc)) return null;
        if (traits.SourceKey is not { } owner) return null;
        float parses(string path) => float.TryParse(reader.Scalar(owner, path), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) && value > 0f ? value : 0f;
        var thin = parses("NPC_\\WeightThin");
        var muscular = parses("NPC_\\WeightMuscular");
        var large = parses("NPC_\\WeightFat");
        return thin + muscular + large > 0f ? (thin, muscular, large) : null;
    }
}

public static class RadicleKeywords
{
    public static IReadOnlyList<FormKey>? Of(RadicleEnvironment environment, FormKey record, Action? unread = null)
    {
        try { return environment.Winner(record) is { } found ? environment.RecordKeywords(found) : null; }
        catch (RadicleException) { unread?.Invoke(); return null; }
    }
}
}
