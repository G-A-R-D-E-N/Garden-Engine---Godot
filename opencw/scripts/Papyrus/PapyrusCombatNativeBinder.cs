using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PapyrusCombatNativeBinder
{
    internal static void Bind(GameSession session)
    {
        var combat = Combat();
        PapyrusBinderLog.PrintUnbound(new ActorCombatControlNativeAdapters(session.Host, session.Gate, combat.Control).Bind());
        PapyrusBinderLog.PrintUnbound(new GameCombatValueNativeAdapters(session.Host, session.Gate, new AvifForms()).Bind());
        Enemies.Clear();
        if (ActorRelations.Source is not PlayerEnemyRelations)
            ActorRelations.Source = new PlayerEnemyRelations(ActorRelations.Source, Enemies, new RadicleActorFactions());
        PapyrusBinderLog.PrintUnbound(new ActorRelationNativeAdapters(session.Host, session.Gate, combat.Relations, combat.Enemies).Bind());
    }

    internal static LiveActorCombat Combat() => new(
        new ActorCombatAccess(StateOf, BrainOf, AggroOf, ClearAggro, LiveKeys, Revive, ToEngine, ToScript, ActorRegistry.PlayerKey), new LiveRelations(), Enemies, new AvifForms());

    private static readonly PlayerEnemyFactions Enemies = new();

    private sealed class PlayerEnemyRelations(IRelationSource inner, PlayerEnemyFactions flagged, IActorFactions factions) : IRelationSource
    {
        private const ulong MemberTtlMsec = 1000;
        private readonly Dictionary<string, (ulong At, bool Member)> _members = new(System.StringComparer.OrdinalIgnoreCase);
        private int _version = -1;

        private bool Member(string refKey)
        {
            if (flagged.Count == 0) return false;
            if (_version != flagged.Version)
            {
                _members.Clear();
                _version = flagged.Version;
            }
            var now = Time.GetTicksMsec();
            if (_members.TryGetValue(refKey, out var held) && now - held.At < MemberTtlMsec) return held.Member;
            var member = flagged.CoversAny(faction => factions.Rank(refKey, faction) is not null);
            _members[refKey] = (now, member);
            return member;
        }

        public ActorRelation Between(ActorIdentity observer, ActorIdentity target)
        {
            var relation = inner.Between(observer, target);
            if (relation is ActorRelation.Ally or ActorRelation.Friend) return relation;
            var npc = observer.Kind == ActorKind.Player ? target : target.Kind == ActorKind.Player ? observer : null;
            return npc is { Kind: ActorKind.Npc } && Member(npc.RefKey) ? ActorRelation.Enemy : relation;
        }
    }

    private sealed class LiveRelations : IActorRelations
    {
        public int? ReactionOf(string actorKey, string otherKey) =>
            Live(actorKey) is { } actor && Live(otherKey) is { } other
                ? ActorRelations.Source.Between(actor, other) switch { ActorRelation.Unknown => (int?)null, ActorRelation.Enemy => 1, ActorRelation.Ally => 2, ActorRelation.Friend => 3, _ => 0 }
                : null;
    }

    private sealed class AvifForms : IActorValueFormLookup
    {
        public string? FormKeyOf(string editorId) =>
            PlayRecordAccess.TryReadActiveRecords<string?>(
                records => records.FindEditorId(editorId, "AVIF") is { } avif ? RecordKey.Format(records.Info(avif).FormKey) : null, out var key) ? key : null;
    }

    private static ActorIdentity? Live(string refKey) =>
        SceneActorLookup.FindActor(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) ? actor : null;

    private static ActorState? StateOf(string refKey) =>
        Live(refKey) is { } actor ? ActorCombat.Of(actor.Node)?.State : null;

    private static NpcCombatBrain? BrainOf(string refKey) =>
        Live(refKey)?.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain;

    private static string? AggroOf(string refKey) =>
        Live(refKey)?.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.Target;

    private static void ClearAggro(string refKey) =>
        Live(refKey)?.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.ClearAggro();

    private static IEnumerable<string> LiveKeys() => ActorRegistry.Npcs().Select(actor => actor.RefKey);

    private static void Revive(string refKey)
    {
        if (Live(refKey) is { } actor) ActorCombat.RestoreAlive(actor.Node);
    }

    private static string ToEngine(string refKey) => SceneActorLookup.FindActor(refKey)?.RefKey ?? refKey;

    private static string ToScript(string engineKey) =>
        SceneActorLookup.FindActor(engineKey) is { Kind: ActorKind.Player } ? SceneRuntime.PlayerRefKey : engineKey;
}
