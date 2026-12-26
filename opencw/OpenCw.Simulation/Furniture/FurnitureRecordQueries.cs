using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public sealed record FurnitureActorVisual(string? Skeleton, FormKey? Race, bool Female);

public sealed record SyncIdleRow(
    FormKey Key,
    FormKey? Parent,
    string? Event,
    IReadOnlyList<RecordCondition>? Conditions,
    Func<IReadOnlyList<RecordCondition>?>? ConditionsProvider = null)
{
    public IReadOnlyList<RecordCondition>? ResolveConditions() => Conditions ?? ConditionsProvider?.Invoke();
}

public interface IFurnitureRecords
{
    bool Exists(FormKey key);

    FurnitureActorVisual? Visual(FormKey npc, ushort level, ulong seed);

    IReadOnlyList<FormKey> Keywords(FormKey key);

    IReadOnlyList<FormKey?>? FurnitureKeywords(FormKey key);

    (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive) Race(FormKey race);

    FormKey? FindEditorId(string editorId, string signature);

    IReadOnlyList<SyncIdleRow> SyncIdles();
}

public static class FurnitureQueries
{
    public const string FemaleActorKeywordEditorId = "Female";

    private const ushort CurrentFurnitureHasKeyword = 766;
    private const string ActionFurnitureEditorId = "ActionFurnitureFull";
    private const string ActionSignature = "AACT";
    private const string KeywordSignature = "KYWD";

    public static FormKey? ResolveFemaleActorKeyword(IFurnitureRecords records) =>
        records.FindEditorId(FemaleActorKeywordEditorId, KeywordSignature);

    public static (string Skeleton, FormKey Race, HashSet<FormKey> Keywords)? Actor(
        IFurnitureRecords records, string npcText, ushort level, ulong seed, bool playerFemale, out string failure)
    {
        failure = "the NPC record does not resolve";
        if (!RecordKey.TryParse(npcText, out var plugin, out var local)) return null;
        var npc = new FormKey(plugin, local);
        if (records.Visual(npc, level, seed) is not { } visual) return null;
        failure = "the NPC has no usable skeleton";
        if (visual.Skeleton is not { } skeleton) return null;
        failure = "the race does not resolve";
        if (visual.Race is not { } race || !records.Exists(race)) return null;
        var keywords = new HashSet<FormKey>(records.Keywords(npc));
        keywords.UnionWith(records.Keywords(race));
        if ((visual.Female || playerFemale) && ResolveFemaleActorKeyword(records) is { } femaleKeyword)
            keywords.Add(femaleKeyword);
        return (skeleton, race, keywords);
    }

    public static IReadOnlyList<IReadOnlyList<FormKey>> SyncRules(IFurnitureRecords records)
    {
        if (records.FindEditorId(ActionFurnitureEditorId, ActionSignature) is not { } action) return [];
        var idles = new Dictionary<FormKey, SyncIdleNode>();
        foreach (var row in records.SyncIdles())
            idles[row.Key] = new SyncIdleNode(row.Parent, row.Event, () => Needs(row.ResolveConditions()));
        return FurnitureSyncIdle.Rules(action, idles);
    }

    public static IReadOnlyList<FormKey?> Needs(IReadOnlyList<RecordCondition>? rows)
    {
        if (rows is null) return [];
        return rows.Select(row => IsCurrentFurniture(row.Row) ? row.Param1 : null).ToArray();
    }

    private static bool IsCurrentFurniture(RadicleCondition row) =>
        row.Function == CurrentFurnitureHasKeyword && row.FlagsByte >> 5 == 0
        && row.ComparisonRaw == BitConverter.SingleToUInt32Bits(1f);
}

public sealed class RadicleFurnitureRecords : IFurnitureRecords
{
    private const string TemplateRacePath = @"RACE\SubgraphTemplateRace";
    private const string AdditiveRacePath = @"RACE\SubgraphAdditiveRace";

    private static readonly ConditionalWeakTable<IRecordSource, RadicleFurnitureRecords> Readers = new();

    private readonly IRecordSource _source;
    private readonly RadicleRecordReader _reader;

    private RadicleFurnitureRecords(IRecordSource source)
    {
        _source = source;
        _reader = new RadicleRecordReader(source);
    }

    public static RadicleFurnitureRecords For(IRecordSource source) =>
        Readers.GetValue(source, static existing => new RadicleFurnitureRecords(existing));

    public bool Exists(FormKey key) => _source.Environment.Winner(key) is not null;

    public FurnitureActorVisual? Visual(FormKey npc, ushort level, ulong seed) =>
        _source.Environment.Winner(npc) is { } record
            ? VisualOf(_source.Environment.NpcVisual(record, level, seed))
            : null;

    public IReadOnlyList<FormKey> Keywords(FormKey key) =>
        _source.Environment.Winner(key) is { } record ? _source.Environment.RecordKeywords(record) : [];

    public IReadOnlyList<FormKey?>? FurnitureKeywords(FormKey key) =>
        _source.Environment.Winner(key) is { } record ? _source.Environment.FurnitureKeywords(record) : null;

    public (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive) Race(FormKey race)
    {
        var env = _source.Environment;
        if (env.Winner(race) is not { } record)
            return (Array.Empty<RaceSubgraphRow>(), null, Array.Empty<FormKey>());
        var additive = new List<FormKey>();
        if (env.TryListSize(record, AdditiveRacePath, out var count))
            for (var i = 0; i < count; i++)
                if (LinkKey(env, record, AdditiveRacePath, i) is { } added) additive.Add(added);
        return (env.RaceSubgraphs(record), LinkKey(env, record, TemplateRacePath), additive);
    }

    public FormKey? FindEditorId(string editorId, string signature) =>
        RadicleEditorIdIndex.Find(_source.Environment, editorId, signature) is { } record
            ? _source.Environment.Info(record).FormKey
            : null;

    public IReadOnlyList<SyncIdleRow> SyncIdles()
    {
        var env = _source.Environment;
        var rows = new List<SyncIdleRow>();
        foreach (var record in env.WinnersOf("IDLE"))
        {
            var idle = env.Idle(record);
            var key = env.Info(record).FormKey;
            rows.Add(new SyncIdleRow(key, idle.Parent, idle.AnimationEvent, null, () => _reader.Conditions(RecordKey.Format(key))));
        }
        return rows;
    }

    private static FurnitureActorVisual VisualOf(NpcVisual visual) =>
        new(visual.SkeletonHkxEntry, visual.Race, visual.Female);

    private static FormKey? LinkKey(RadicleEnvironment env, Record record, string path, int index = 0) =>
        env.GetField(record, path, index) is { Length: > 0 } text
        && RecordKey.TryParse(text, out var plugin, out var local)
            ? new FormKey(plugin, local)
            : null;
}
