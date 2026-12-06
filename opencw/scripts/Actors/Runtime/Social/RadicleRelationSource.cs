using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using CombatReaction = Radicle.Interop.Native.CombatReaction;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;
using PickpocketSkillRule = OpenCommonwealth.Services.Ui.Trade.PickpocketSkills;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public enum ActorRelation
{
    Unknown,
    Neutral,
    Enemy,
    Ally,
    Friend,
}

public interface IRelationSource
{
    ActorRelation Between(ActorIdentity observer, ActorIdentity target);
}

public static class ActorRelations
{
    public static IRelationSource Source { get; set; } = new CompanionAllyRelations(RadicleRelationSource.Live);
}

internal sealed class CompanionAllyRelations(IRelationSource inner) : IRelationSource
{
    public ActorRelation Between(ActorIdentity observer, ActorIdentity target)
    {
        var companions = ContainerLedger.Current.Companions;
        return CompanionRelations.AlliedWithPlayer(
            companions.IsCompanion(observer.RefKey), observer.Kind == ActorKind.Player,
            companions.IsCompanion(target.RefKey), target.Kind == ActorKind.Player)
            ? ActorRelation.Ally
            : inner.Between(observer, target);
    }
}

internal sealed class RadicleNpcRecords : INpcRecords
{
    private static readonly ConditionalWeakTable<RecordSource, RadicleNpcRecords> Readers = new();
    private static readonly object PlayerBaseGate = new();
    private static int _playerBaseSession = -1;
    private static FormKey? _playerBaseKey;

    /* Requires: the caller holds the GameLoader.EnvLifetime read lock; cached per load session, a miss is not cached. */
    internal static FormKey? PlayerBaseKey(RadicleEnvironment env)
    {
        lock (PlayerBaseGate)
        {
            if (_playerBaseSession == GameLoader.SessionId) return _playerBaseKey;
            if (env.FindEditorId(PlayerIdentity.BaseEditorId, "NPC_") is not { } record) return null;
            _playerBaseKey = env.Info(record).FormKey;
            _playerBaseSession = GameLoader.SessionId;
            return _playerBaseKey;
        }
    }

    private readonly RecordSource _source;
    private readonly ConcurrentDictionary<FormKey, NpcFacts> _facts = new();
    private readonly ConcurrentDictionary<FormKey, double?> _globals = new();
    private readonly IRecordReader _reader;

    private RadicleNpcRecords(RecordSource source)
    {
        _source = source;
        _reader = new RadicleRecordReader(source);
    }

    public static RadicleNpcRecords For(RecordSource source) => Readers.GetValue(source, s => new RadicleNpcRecords(s));

    public NpcFacts FactsOf(FormKey npc) => _facts.GetOrAdd(npc, key => NpcTemplates.FactsOf(key, this));

    public FormKey? TemplateSource(FormKey npc, NpcTemplateSlot slot)
    {
        try
        {
            if (NpcRecord(npc) is not { } record) return null;
            var source = _source.Environment.NpcTemplateSource(record, slot);
            return source.Reason is NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc ? source.Source : null;
        }
        catch (RadicleException) { return null; }
    }

    public IReadOnlyList<FormKey>? PackageKeys(FormKey npc)
    {
        try { return NpcRecord(npc) is { } record ? _source.Environment.NpcPackageList(record).Keys : null; }
        catch (RadicleException) { return null; }
    }

    public FormKey? VoiceType(FormKey npc)
    {
        try { return NpcRecord(npc) is { } record ? _source.Environment.NpcVoiceType(record).Voice : null; }
        catch (RadicleException) { return null; }
    }

    public uint? TemplateFlags(FormKey npc)
    {
        try { return NpcView.Of(_source, npc)?.TemplateFlags; }
        catch (RadicleException) { return null; }
    }

    public FormKey? OwnCrimeFaction(FormKey npc)
    {
        var view = NpcView.Of(_source, npc) ?? throw new InvalidOperationException("not an NPC_ record");
        return view.CrimeFaction;
    }

    public FormKey? Race(FormKey npc)
    {
        try { return NpcView.Of(_source, npc)?.Race; }
        catch (RadicleException) { return null; }
    }

    public IReadOnlyDictionary<FormKey, int>? Factions(FormKey npc)
    {
        try
        {
            if (NpcRecord(npc) is null) return null;
            if (RecordRows.NpcFactions(_reader, RecordKey.Format(npc)) is not { } memberships)
            {
                Godot.GD.PrintErr($"[Package] {npc}: NPC_ factions unreadable.");
                return null;
            }
            var factions = new Dictionary<FormKey, int>();
            foreach (var (faction, rank) in memberships)
                if (RecordKey.TryParse(faction, out var plugin, out var local)) factions[new FormKey(plugin, local)] = rank;
            return factions;
        }
        catch (RadicleException e)
        {
            Godot.GD.PrintErr($"[Package] {npc}: NPC_ factions unreadable ({e.Message}).");
            return null;
        }
    }

    public IReadOnlyList<FormKey>? Keywords(FormKey record) => RadicleKeywords.Of(_source.Environment, record);

    public double? GlobalValue(FormKey key) =>
        OpenCommonwealth.Services.Ui.Character.GlobalVariables.Current.Get(OpenCommonwealth.Services.Ui.Records.RecordKey.Format(key))
        ?? _globals.GetOrAdd(key, ReadGlobal);

    private sealed class NoHostValues : IConditionLiveState;

    private static readonly IConditionLiveState Host = new NoHostValues();

    private double? ReadGlobal(FormKey key)
    {
        try { return _source.Winner(key) is { } record ? _source.Environment.LiveGlobalValue(record, Host).Value : null; }
        catch (RadicleException) { return null; }
    }

    private Record? NpcRecord(FormKey key) =>
        _source.Winner(key) is { } record && _source.Info(record).Signature == "NPC_" ? record : null;
}

internal sealed class RadicleRelationSource(Func<ActorIdentity, IReadOnlyCollection<FormKey>?> factionsOf,
    Func<IReadOnlyList<FormKey>, IReadOnlyList<FormKey>, CombatReaction> reaction) : IRelationSource
{
    private readonly ConcurrentDictionary<(string, string), ActorRelation> _decided = new();
    private int _session = GameLoader.SessionId;
    private static int _warnedSession = -1;

    public static readonly RadicleRelationSource Live = new(LiveFactions, LiveReaction);

    public ActorRelation Between(ActorIdentity observer, ActorIdentity target) =>
        PlayHost.TryReadRecords(_ =>
        {
            var session = GameLoader.SessionId;
            if (session != _session) { _decided.Clear(); _session = session; }
            var pair = (observer.NpcKey, target.NpcKey);
            if (_decided.TryGetValue(pair, out var known)) return known;
            if (factionsOf(observer) is not { } own || factionsOf(target) is not { } other) return ActorRelation.Unknown;
            var relation = Map(reaction(own.ToList(), other.ToList()));
            if (relation != ActorRelation.Unknown) _decided[pair] = relation;
            return relation;
        }, out var decided, ex =>
        {
            if (_warnedSession == GameLoader.SessionId) return;
            _warnedSession = GameLoader.SessionId;
            GD.PushWarning($"RadicleRelationSource.Between record read failed: {ex.Message}");
        }) ? decided : ActorRelation.Unknown;

    public static ActorRelation Map(CombatReaction reaction) => reaction switch
    {
        CombatReaction.Neutral => ActorRelation.Neutral,
        CombatReaction.Enemy => ActorRelation.Enemy,
        CombatReaction.Ally => ActorRelation.Ally,
        CombatReaction.Friendly => ActorRelation.Friend,
        _ => ActorRelation.Unknown,
    };

    private static IReadOnlyCollection<FormKey>? LiveFactions(ActorIdentity actor)
    {
        if (!GameLoader.HasLoadOrder) return null;
        FormKey npc;
        if (actor.Kind == ActorKind.Player)
        {
            var env = GameLoader.Records.Environment;
            if (RadicleNpcRecords.PlayerBaseKey(env) is not { } player) return null;
            npc = player;
        }
        else if (!GameLoader.TryParseKey(actor.NpcKey, out npc)) return null;
        return RadicleNpcRecords.For(GameLoader.Records).FactsOf(npc).Factions?.Keys.ToList();
    }

    private static CombatReaction LiveReaction(IReadOnlyList<FormKey> actor, IReadOnlyList<FormKey> target) =>
        GameLoader.Records.Environment.FactionReaction(actor, target).Reaction;
}
