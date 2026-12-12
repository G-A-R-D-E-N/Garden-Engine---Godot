using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IActorRelations
{
    int? ReactionOf(string actorKey, string otherKey);
}

public interface IPlayerEnemyFactions
{
    bool IsEnemy(string factionKey);
    void FlagEnemy(string factionKey, bool enemy);
}

public sealed class ActorRelationNativeAdapters(IScriptHost host, EvidenceGate gate, IActorRelations relations, IPlayerEnemyFactions factions)
{
    public const string SystemKey = ActorCombatControlNativeAdapters.SystemKey;
    public const int EnemyReaction = 1;

    private static GameplayNativeFamily Family(string script, string name) => NativeBinding.Family("actorcombat", SystemKey, script, name);

    public static readonly GameplayNativeFamily ReactionFamily = Family("Actor", "GetFactionReaction");
    public static readonly GameplayNativeFamily HostileFamily = Family("Actor", "IsHostileToActor");
    public static readonly GameplayNativeFamily SetPlayerEnemyFamily = Family("Faction", "SetPlayerEnemy");
    public static readonly GameplayNativeFamily IsPlayerEnemyFamily = Family("Faction", "IsPlayerEnemy");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "the live relation source and the player-enemy faction set the relation source reads",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(ReactionFamily, Reaction),
        new NativeBinding.Native(HostileFamily, Hostile),
        new NativeBinding.Native(SetPlayerEnemyFamily, SetPlayerEnemy),
        new NativeBinding.Native(IsPlayerEnemyFamily, IsPlayerEnemy));

    private int ReactionBetween(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, string name)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Object) throw new InvalidOperationException($"Actor.{name} takes one actor");
        return relations.ReactionOf(EnableNativeAdapters.RefKey(receiver), EnableNativeAdapters.RefKey(arguments[0]))
            ?? throw new InvalidOperationException($"Actor.{name} reached no live actor");
    }

    private PapyrusValue Reaction(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        PapyrusValue.FromInt(ReactionBetween(receiver, arguments, "GetFactionReaction"));

    private PapyrusValue Hostile(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        PapyrusValue.FromBool(arguments.Count == 1 && arguments[0].Kind == PapyrusValueKind.None ? false : ReactionBetween(receiver, arguments, "IsHostileToActor") == EnemyReaction);

    private PapyrusValue SetPlayerEnemy(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Bool) throw new InvalidOperationException("Faction.SetPlayerEnemy takes at most one bool");
        factions.FlagEnemy(EnableNativeAdapters.ObjectKey(receiver), arguments.Count == 0 || arguments[0].Flag);
        return PapyrusValue.None;
    }

    private PapyrusValue IsPlayerEnemy(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("Faction.IsPlayerEnemy takes no arguments");
        return PapyrusValue.FromBool(factions.IsEnemy(EnableNativeAdapters.ObjectKey(receiver)));
    }
}
