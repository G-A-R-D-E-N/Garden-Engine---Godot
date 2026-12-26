using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth;

internal sealed class RadicleNpcRecords : INpcRecords
{
    private static readonly ConditionalWeakTable<RecordSource, RadicleNpcRecords> Readers = new();

    internal static FormKey? PlayerBaseKey(RadicleEnvironment env) => LoadSession.PlayerBaseKey(env);

    internal static FormKey? PlayerBaseKey(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var found = reader.FindEditorId(PlayerIdentity.BaseEditorId, NpcRecordRows.Signature);
        return found is not null && RecordKey.TryParse(found, out var plugin, out var local) ? new FormKey(plugin, local) : null;
    }

    private readonly RecordSource _source;
    private readonly ConcurrentDictionary<FormKey, NpcFacts> _facts = new();
    private readonly ConcurrentDictionary<FormKey, double?> _globals = new();
    private readonly IRecordReader _reader;
    private long _unread;

    private RadicleNpcRecords(RecordSource source)
    {
        _source = source;
        _reader = new RadicleRecordReader(source);
    }

    internal RadicleNpcRecords(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _source = null!;
        _reader = reader;
    }

    public static RadicleNpcRecords For(RecordSource source) => Readers.GetValue(source, s => new RadicleNpcRecords(s));

    [ModuleInitializer]
    internal static void ServeCombatSounds() => CombatSounds.NpcRaceResolver = (records, npc) => For(records).FactsOf(npc).Race;

    public NpcFacts FactsOf(FormKey npc) => FactsOf(npc, out _);

    public NpcFacts FactsOf(FormKey npc, out bool complete) => NpcTemplates.Cached(_facts, npc, this, Failures, out complete);

    private long Failures() => Interlocked.Read(ref _unread) + (_reader is RadicleRecordReader own ? own.FailureCount : 0);

    private void Unread() => Interlocked.Increment(ref _unread);

    public FormKey? TemplateSource(FormKey npc, NpcTemplateSlot slot)
    {
        try
        {
            if (_source is null || NpcRecord(npc) is not { } record) return null;
            var source = _source.Environment.NpcTemplateSource(record, slot);
            return source.Reason is NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc ? source.Source : null;
        }
        catch (RadicleException ex)
        {
            Unread();
            Godot.GD.PushWarning($"RadicleNpcRecords template source for {npc} ({slot}) unreadable: {ex.Message}");
            return null;
        }
    }

    public IReadOnlyList<FormKey>? PackageKeys(FormKey npc)
    {
        try { return _source is not null && NpcRecord(npc) is { } record ? _source.Environment.NpcPackageList(record).Keys : null; }
        catch (RadicleException) { return null; }
    }

    public FormKey? VoiceType(FormKey npc)
    {
        try { return _source is not null && NpcRecord(npc) is { } record ? _source.Environment.NpcVoiceType(record).Voice : null; }
        catch (RadicleException) { return null; }
    }

    public uint? TemplateFlags(FormKey npc) => NpcRecordRows.TemplateFlags(_reader, RecordKey.Format(npc));

    public FormKey? OwnCrimeFaction(FormKey npc)
    {
        if (!NpcRecordRows.TryOwnCrimeFaction(_reader, RecordKey.Format(npc), out var found))
            throw new InvalidOperationException("not an NPC_ record");
        return Key(found);
    }

    public FormKey? Race(FormKey npc) => Key(NpcRecordRows.Race(_reader, RecordKey.Format(npc)));

    public (float Min, float Max) IdleChatterTimes(FormKey npc)
    {
        if (FactsOf(npc).Race is not { } race) return default;
        float Read(string path) => float.TryParse(_reader.Scalar(RecordKey.Format(race), path), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0f;
        return (Read("RACE\\IdleChatterTimeMin"), Read("RACE\\IdleChatterTimeMax"));
    }

    public IReadOnlyDictionary<FormKey, int>? Factions(FormKey npc)
    {
        var rows = NpcRecordRows.Factions(_reader, RecordKey.Format(npc));
        if (rows is null)
        {
            if (_reader.Signature(RecordKey.Format(npc)) == NpcRecordRows.Signature)
                Godot.GD.PrintErr($"[Package] {npc}: NPC_ factions unreadable.");
            return null;
        }
        var factions = new Dictionary<FormKey, int>();
        foreach (var (faction, rank) in rows)
            if (Key(faction) is { } key) factions[key] = rank;
        return factions;
    }

    public IReadOnlyList<FormKey>? Keywords(FormKey record)
    {
        if (_source is not null)
            return RadicleKeywords.Of(_source.Environment, record, Unread);
        var rows = NpcRecordRows.Keywords(_reader, RecordKey.Format(record));
        if (rows is null) return null;
        var keys = new List<FormKey>();
        foreach (var row in rows)
            if (Key(row) is { } key) keys.Add(key);
        return keys;
    }

    public double? GlobalValue(FormKey key) =>
        GlobalVariables.Current.Get(RecordKey.Format(key))
        ?? _globals.GetOrAdd(key, ReadGlobal);

    private double? ReadGlobal(FormKey key)
    {
        try
        {
            if (_source is null || _source.Winner(key) is not { } record) return null;
            bool clock = Services.Papyrus.World.GameCalendar.GlobalIds.Contains(_source.Info(record).EditorId);
            return _source.Environment.GlobalValue(record, constantOnly: clock).Value;
        }
        catch (RadicleException) { return null; }
    }

    private static FormKey? Key(string? text) =>
        text is not null && RecordKey.TryParse(text, out var plugin, out var local) ? new FormKey(plugin, local) : null;

    private Record? NpcRecord(FormKey key) =>
        _source.Winner(key) is { } record && _source.Info(record).Signature == "NPC_" ? record : null;
}
