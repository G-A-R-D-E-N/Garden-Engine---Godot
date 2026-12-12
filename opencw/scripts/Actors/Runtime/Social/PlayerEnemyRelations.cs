using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth;

internal sealed class PlayerEnemyRelations(IRelationSource inner, PlayerEnemyFactions flagged, IActorFactions factions) : IRelationSource
{
    private const ulong MemberTtlMsec = 1000;
    private const int MaxCachedMembers = 1024;
    private readonly Dictionary<string, (ulong At, bool Member)> _members = new(StringComparer.OrdinalIgnoreCase);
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
        if (_members.Count >= MaxCachedMembers) _members.Clear();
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
