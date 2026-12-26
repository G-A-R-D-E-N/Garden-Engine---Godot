using System;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Mode governing whether remote peers may mutate another peer's squad members.
/// </summary>
public enum SquadCommandAuthorityMode
{
    OwnerOnly = 0,
    OwnerOrHost = 1,
    SharedParty = 2,
}

/// <summary>
/// Enforces co-op-safe ownership rules so peers cannot hijack, dismiss, or double-recruit
/// another player's squadmates in multiplayer sessions.
/// </summary>
public static class SquadOwnershipPolicy
{
    public static bool CanMutateMember(
        SquadMemberEntry member,
        SquadOwner caller,
        bool callerIsHostAuthority,
        SquadCommandAuthorityMode mode = SquadCommandAuthorityMode.OwnerOrHost)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (!caller.IsValid) return false;
        if (member.Owner.Matches(caller)) return true;
        if (mode == SquadCommandAuthorityMode.SharedParty) return true;
        if (mode == SquadCommandAuthorityMode.OwnerOrHost && callerIsHostAuthority) return true;
        return false;
    }

    public static bool CanRecruitFor(
        SquadOwner targetOwner,
        SquadOwner caller,
        bool callerIsHostAuthority)
    {
        if (!targetOwner.IsValid || !caller.IsValid) return false;
        return targetOwner.Matches(caller) || callerIsHostAuthority;
    }

    public static bool CanActorBeRecruited(
        SquadMemberEntry? existingMembership,
        SquadOwner caller)
    {
        if (!caller.IsValid) return false;
        return existingMembership is null || existingMembership.Owner.Matches(caller);
    }

    public static bool ShouldHoldVanillaQuestAlias(
        SquadMemberEntry member,
        bool isSharedWorldCoOp,
        SquadOwner hostOwner)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.Role != SquadRole.Leader) return false;
        return !isSharedWorldCoOp || member.Owner.Matches(hostOwner);
    }
}

/// <summary>
/// Optional replication seam consumed by multiplayer networking when synced squad snapshots arrive.
/// </summary>
public interface ISquadAuthoritySink
{
    void OnSquadChanged(SquadOwner owner, SquadSnapshot snapshot);
    void OnOrderIssued(SquadCommandRequest command);
}
