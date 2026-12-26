using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public sealed class PlayerEnemyRelations(
    IRelationSource inner,
    PlayerEnemyFactions flagged,
    IActorFactions factions,
    Func<string, bool>? isCompanion = null,
    Func<ulong>? ticksMsec = null,
    CrimeLedger? crimes = null,
    Func<string, string, string?>? crimeFaction = null) : IRelationSource
{
    private const ulong MemberTtlMsec = 1000;
    private const int MaxCachedMembers = 1024;
    private readonly Dictionary<string, (ulong At, bool Member)> _members = new(StringComparer.OrdinalIgnoreCase);
    private (int Script, int Crime) _version = (-1, -1);

    private bool Member(ActorIdentity npc)
    {
        crimes?.CoolDown();
        var standing = crimes?.Standing;
        if (flagged.Count == 0 && standing is not { Count: > 0 }) return false;
        var version = (flagged.Version, standing?.Version ?? 0);
        if (_version != version)
        {
            _members.Clear();
            _version = version;
        }
        var refKey = npc.RefKey;
        var now = (ticksMsec ?? Time.GetTicksMsec)();
        if (_members.TryGetValue(refKey, out var held) && now - held.At < MemberTtlMsec) return held.Member;
        Func<string, bool> belongs = faction => factions.Rank(refKey, faction) is >= 0;
        var member = flagged.CoversAny(belongs) || standing is { Count: > 0 }
            && (standing.CoversAny(belongs) || crimeFaction?.Invoke(refKey, npc.NpcKey) is { } own && standing.IsFlagged(own));
        if (_members.Count >= MaxCachedMembers) _members.Clear();
        _members[refKey] = (now, member);
        return member;
    }

    private bool Teammate(ActorIdentity npc) => isCompanion is not null
        ? isCompanion(npc.RefKey)
        : ContainerLedger.Current.Companions.IsTeammate(npc.RefKey,
            npc.Node is { } node && NpcPuppetMeta.TeammatePredicate(node)?.Invoke(npc.RefKey) == true);

    public bool OnlyForCrime(ActorIdentity npc, ActorIdentity player)
    {
        if (crimes is null || inner.Between(npc, player) == ActorRelation.Enemy) return false;
        Func<string, bool> belongs = faction => factions.Rank(npc.RefKey, faction) is >= 0
            || string.Equals(crimeFaction?.Invoke(npc.RefKey, npc.NpcKey), faction, StringComparison.OrdinalIgnoreCase);
        return !flagged.CoversAny(belongs) && !crimes.Standing.CoversByScript(belongs);
    }

    public ActorRelation Between(ActorIdentity observer, ActorIdentity target)
    {
        var npc = observer.Kind == ActorKind.Player ? target : target.Kind == ActorKind.Player ? observer : null;
        if (npc is { Kind: ActorKind.Npc } && Member(npc) && !Teammate(npc))
            return ActorRelation.Enemy;
        return inner.Between(observer, target);
    }
}
