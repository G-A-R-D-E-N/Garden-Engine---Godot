using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using CombatReaction = Radicle.Interop.Native.CombatReaction;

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

internal sealed class RadicleRelationSource(Func<ActorIdentity, IReadOnlyCollection<FormKey>?> factionsOf,
    Func<IReadOnlyList<FormKey>, IReadOnlyList<FormKey>, CombatReaction> reaction) : IRelationSource
{
    private readonly ConcurrentDictionary<(string, string), ActorRelation> _decided = new();
    private int _session = GameLoader.SessionId;
    private static int _warnedSession = -1;

    public static readonly RadicleRelationSource Live = new(LiveFactions, LiveReaction);

    public ActorRelation Between(ActorIdentity observer, ActorIdentity target)
    {
        using var hold = new RecordReadScope();
        try
        {
            var session = GameLoader.SessionId;
            if (session != _session) { _decided.Clear(); _session = session; }
            var pair = (observer.NpcKey, target.NpcKey);
            if (_decided.TryGetValue(pair, out var known)) return known;
            if (factionsOf(observer) is not { } own || factionsOf(target) is not { } other) return ActorRelation.Unknown;
            var relation = Map(reaction(own.ToList(), other.ToList()));
            if (relation != ActorRelation.Unknown) _decided[pair] = relation;
            return relation;
        }
        catch (Exception ex)
        {
            if (_warnedSession != GameLoader.SessionId)
            {
                _warnedSession = GameLoader.SessionId;
                GardenLog.Warn($"RadicleRelationSource.Between record read failed: {ex.Message}");
            }
            return ActorRelation.Unknown;
        }
    }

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
        FormKey npc;
        if (actor.Kind == ActorKind.Player)
        {
            if (!PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.PlayerBaseKey(new RadicleRecordReader(records)), out var player)) return null;
            if (player is not { } resolved) return null;
            npc = resolved;
        }
        else if (!GameLoader.TryParseKey(actor.NpcKey, out npc)) return null;
        return PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.For(records).FactsOf(npc).Factions?.Keys.ToList(), out var factions) ? factions : null;
    }

    private static CombatReaction LiveReaction(IReadOnlyList<FormKey> actor, IReadOnlyList<FormKey> target) =>
        GameLoader.Records.Environment.FactionReaction(actor, target).Reaction;
}
