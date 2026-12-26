using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using ActorFactions = OpenCommonwealth.Services.Ui.Character.ActorFactions;
using CombatReaction = Radicle.Interop.Native.CombatReaction;
using PlayerFactions = OpenCommonwealth.Services.Ui.Character.PlayerFactions;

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
    public static IRelationSource Source { get; set; } = new CompanionAllyRelations(new AggressionRelations(RadicleRelationSource.Live, LiveAggression.Of));
}

/* Constraint: only player and NPC pairs are upgraded, because Radicle reports same-faction members without a self relation as neutral. */
internal sealed class AggressionRelations(IRelationSource inner, Func<ActorIdentity, int?> aggressionOf) : IRelationSource
{
    private static readonly long? VeryAggressive = Level("Very Aggressive");
    internal static readonly long? Frenzied = Level("Frenzied");

    public ActorRelation Between(ActorIdentity observer, ActorIdentity target)
    {
        var relation = inner.Between(observer, target);
        var fromPlayer = observer.Kind == ActorKind.Player;
        return fromPlayer != (target.Kind == ActorKind.Player) && relation != ActorRelation.Enemy
            && aggressionOf(fromPlayer ? target : observer) is { } aggression
            && VeryAggressive is { } veryAggressive && Frenzied is { } frenzied
            && NpcAggressionRules.AttacksOnSight(aggression, relation == ActorRelation.Neutral, veryAggressive, frenzied)
            ? ActorRelation.Enemy : relation;
    }

    private static long? Level(string name)
    {
        var value = RecordFieldSchemaEx.ValueOf("NPC_", "NPC_\\AIAggression", name);
        if (value is null) GardenLog.Warn($"Radicle's NPC_ schema has no aggression level {name}.");
        return value;
    }
}

/* Constraint: decides whether an NPC starts a fight; HUD, crime and script reactions keep ActorRelations.Source. */
internal sealed class AttackOnSightRelations(Func<IRelationSource> inner, Func<ActorIdentity, int?> aggressionOf) : IRelationSource
{
    public static readonly AttackOnSightRelations Live = new(() => ActorRelations.Source, LiveAggression.Of);

    public ActorRelation Between(ActorIdentity observer, ActorIdentity target)
    {
        var relation = inner().Between(observer, target);
        if (observer.Kind != ActorKind.Npc || observer.RefKey == target.RefKey
            || aggressionOf(observer) is not { } aggression || AggressionRelations.Frenzied is not { } frenzied) return relation;
        return NpcAggressionRules.Override(aggression, relation == ActorRelation.Enemy, frenzied) switch
        {
            true => ActorRelation.Enemy,
            false => ActorRelation.Neutral,
            null => relation,
        };
    }
}

internal static class LiveAggression
{
    private static readonly ConcurrentDictionary<string, int?> Recorded = new(StringComparer.OrdinalIgnoreCase);
    private static string? _valueKey;
    private static int _session = -1;
    private static int _warnedSession = -1;

    public static int? Of(ActorIdentity actor)
    {
        if (!GameLoader.HasLoadOrder) return null;
        if (GameLoader.SessionId != _session) { Recorded.Clear(); _valueKey = null; _session = GameLoader.SessionId; }
        var runtime = ScriptRuntimeAccess.Of(actor.Node);
        if (runtime?.Teammates.IsTeammate(actor.RefKey) == true) return null;
        _valueKey ??= PlayRecordAccess.TryReadRecords(records => ActorValues.KeyFor(records, "Aggression"), out var key,
            ex => GardenLog.Warn($"LiveAggression.Of AVIF read failed: {ex.Message}")) ? key : null;
        var bonus = _valueKey is null ? 0 : runtime?.ActiveMagicEffects.Bonus(actor.RefKey, _valueKey) ?? 0;
        if (_valueKey is not null && runtime?.ActorValueOverlay.Get(actor.RefKey, _valueKey) is { } scripted) return (int)(scripted + bonus);
        if (Recorded.TryGetValue(actor.NpcKey, out var known)) return (int?)(known + bonus);
        if (!ServicesNpcCombatRuntimePort.TryReadAggression(actor.NpcKey, out var aggression, WarnOnce)) return null;
        Recorded[actor.NpcKey] = aggression;
        return (int?)(aggression + bonus);
    }

    private static void WarnOnce(Exception ex)
    {
        if (_warnedSession == GameLoader.SessionId) return;
        _warnedSession = GameLoader.SessionId;
        GardenLog.Warn($"LiveAggression.Of record read failed: {ex.Message}");
    }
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

public sealed class RadicleRelationSource(Func<ActorIdentity, IReadOnlyCollection<FormKey>?> factionsOf,
    Func<IReadOnlyList<FormKey>, IReadOnlyList<FormKey>, CombatReaction> reaction,
    Func<int>? factionVersion = null) : IRelationSource
{
    public RadicleRelationSource(
        Func<ActorIdentity, IReadOnlyCollection<FormKey>?> factionsOf,
        Func<IReadOnlyList<FormKey>, IReadOnlyList<FormKey>, CombatReaction> reaction,
        Func<ActorIdentity, bool>? overridden,
        Func<int>? factionsVersion)
        : this(factionsOf, reaction, factionsVersion)
    {
    }

    private const int MaxDecidedPairs = 4096;
    private readonly ConcurrentDictionary<(string, string, string, string), ActorRelation> _decided = new();
    private volatile int _session = GameLoader.SessionId;
    private volatile int _factions;
    private static int _warnedSession = -1;

    public static readonly RadicleRelationSource Live = new(LiveFactions, LiveReaction,
        () => FactionStances.Current.Version + ActorFactions.Current.Version + PlayerFactions.Current.Version);

    public ActorRelation Between(ActorIdentity observer, ActorIdentity target)
    {
        var session = GameLoader.SessionId;
        var factions = factionVersion?.Invoke() ?? 0;
        var pair = (observer.RefKey, observer.NpcKey, target.RefKey, target.NpcKey);
        if (session == _session && factions == _factions && _decided.TryGetValue(pair, out var cached))
            return cached;
        using var hold = new RecordReadScope();
        try
        {
            if (session != _session || factions != _factions) { _decided.Clear(); _session = session; _factions = factions; }
            if (_decided.TryGetValue(pair, out var known)) return known;
            if (factionsOf(observer) is not { } own || factionsOf(target) is not { } other) return ActorRelation.Unknown;
            var relation = Map(reaction(own.ToList(), other.ToList()));
            if (_decided.Count >= MaxDecidedPairs) _decided.Clear();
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
            if (!PlayRecordAccess.TryReadRecords(records => records.PlayerBaseKey(), out var player)) return null;
            if (player is not { } resolved) return null;
            npc = resolved;
        }
        else if (!GameLoader.TryParseKey(actor.NpcKey, out npc)) return null;
        return PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.For(records).FactsOf(npc).Factions, out var factions) && factions is not null
            ? Memberships(actor, factions)
            : null;
    }

    internal static IReadOnlyCollection<FormKey> Memberships(ActorIdentity actor, IReadOnlyDictionary<FormKey, int> recorded) =>
        (actor.Kind == ActorKind.Player ? PlayerFactions.Current.Merge(recorded) : ActorFactions.Current.Merge(actor.RefKey, recorded)).Keys.ToList();

    internal static CombatReaction? Scripted(FactionStances stances, IReadOnlyList<FormKey> actor, IReadOnlyList<FormKey> target) =>
        stances.Strongest(actor.Select(RecordKey.Format), target.Select(RecordKey.Format).ToList()) switch
        {
            FactionStance.Enemy => CombatReaction.Enemy,
            FactionStance.Ally => CombatReaction.Ally,
            FactionStance.Friend => CombatReaction.Friendly,
            FactionStance.Neutral => CombatReaction.Neutral,
            _ => null,
        };

    internal static bool AreAllied(string first, string second) =>
        GameLoader.TryParseKey(first, out FormKey one) && GameLoader.TryParseKey(second, out FormKey other)
        && LiveReaction([one], [other]) == CombatReaction.Ally;

    internal static bool AreEnemies(string first, string second) =>
        GameLoader.TryParseKey(first, out FormKey one) && GameLoader.TryParseKey(second, out FormKey other)
        && LiveReaction([one], [other]) == CombatReaction.Enemy;

    private static CombatReaction LiveReaction(IReadOnlyList<FormKey> actor, IReadOnlyList<FormKey> target)
    {
        if (Scripted(FactionStances.Current, actor, target) is { } scripted) return scripted;
        Exception? error = null;
        if (PlayRecordAccess.TryReadRecords(records => records.Environment.FactionReaction(actor, target).Reaction, out var reaction, ex => error = ex))
            return reaction;
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        throw new InvalidOperationException("No load order has been loaded.");
    }
}
