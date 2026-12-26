using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Per-member outcome produced when propagating a single player action across the active squad.
/// </summary>
public sealed record SquadAffinityPropagationResult(
    string MemberRefKey,
    SquadRole Role,
    AffinityEventResult EventResult,
    double MultiplierApplied);

/// <summary>
/// Diff returned when reconciling active shared team perks against the player's perk set.
/// </summary>
public sealed record SharedPerkDiff(
    IReadOnlyList<string> ActivePerks,
    IReadOnlyList<string> AddedPerks,
    IReadOnlyList<string> RemovedPerks);

/// <summary>
/// Handles shared team affinity propagation across Leader and Lite Allies as well as
/// optional Fallout 76-style companion perk sharing.
/// </summary>
public static class SquadAffinityAndPerks
{
    public const double MinAffinityMultiplier = 0.0;
    public const double MaxAffinityMultiplier = 1.5;

    public static IReadOnlyList<SquadAffinityPropagationResult> PropagateAffinityEvent(
        SquadRoster roster,
        CompanionAffinityStore store,
        SquadOwner owner,
        string eventId,
        double nowGameHours,
        double? cooldownHours = null,
        Action<string>? grantIdolizedPerk = null)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);

        var config = roster.Config;
        var members = roster.MembersFor(owner);
        var results = new List<SquadAffinityPropagationResult>(members.Count);
        var allyScale = double.IsFinite(config.AllyAffinityMultiplier)
            ? Math.Clamp(config.AllyAffinityMultiplier, MinAffinityMultiplier, MaxAffinityMultiplier)
            : 1.0;

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (member.Role != SquadRole.Leader && !config.SharedAffinityEnabled)
                continue;

            var scale = member.Role == SquadRole.Leader ? 1.0 : allyScale;
            if (scale <= 0.0) continue;

            var raw = store.SendAffinityEvent(member.RefKey, eventId, nowGameHours, cooldownHours, grantIdolizedPerk);
            var adjusted = raw;
            if (!raw.BlockedByCooldown && raw.Reaction != AffinityReaction.Neutral && Math.Abs(scale - 1.0) > 1e-6)
            {
                var delta = (raw.NewAffinity - raw.PreviousAffinity) * scale;
                var scaledAffinity = CompanionAffinityStore.Clamp(raw.PreviousAffinity + delta);
                store.SetAffinity(member.RefKey, scaledAffinity, grantIdolizedPerk);
                var nextThreshold = CompanionAffinityStore.ThresholdOf(scaledAffinity);
                adjusted = raw with
                {
                    NewAffinity = scaledAffinity,
                    NewThreshold = nextThreshold,
                    ThresholdCrossed = nextThreshold != raw.PreviousThreshold,
                };
            }

            if (!adjusted.BlockedByCooldown && adjusted.Reaction != AffinityReaction.Neutral)
                roster.SetAffinity(member.RefKey, adjusted.NewAffinity);

            results.Add(new SquadAffinityPropagationResult(member.RefKey, member.Role, adjusted, scale));
        }

        return results;
    }

    public static IReadOnlyList<string> ComputeActiveSharedPerks(
        IReadOnlyList<SquadMemberEntry> members,
        SquadConfig config,
        Func<string, bool>? isIdolizedPerkUnlocked = null)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(config);
        if (!config.Enabled || !config.PerkSharingEnabled)
            return Array.Empty<string>();

        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (string.IsNullOrWhiteSpace(member.SharedPerkId)) continue;
            if (member.Role != SquadRole.Leader && !config.ShareAllyPerks) continue;
            if (isIdolizedPerkUnlocked is not null && !isIdolizedPerkUnlocked(member.RefKey))
                continue;
            active.Add(member.SharedPerkId);
        }

        var list = new List<string>(active);
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static SharedPerkDiff ReconcileSharedPerks(
        IReadOnlyCollection<string> previousActivePerks,
        IReadOnlyList<string> desiredActivePerks)
    {
        ArgumentNullException.ThrowIfNull(previousActivePerks);
        ArgumentNullException.ThrowIfNull(desiredActivePerks);

        var prev = new HashSet<string>(previousActivePerks, StringComparer.OrdinalIgnoreCase);
        var next = new HashSet<string>(desiredActivePerks, StringComparer.OrdinalIgnoreCase);
        var added = new List<string>();
        var removed = new List<string>();

        for (var i = 0; i < desiredActivePerks.Count; i++)
        {
            var perk = desiredActivePerks[i];
            if (!prev.Contains(perk)) added.Add(perk);
        }
        foreach (var perk in prev)
        {
            if (!next.Contains(perk)) removed.Add(perk);
        }
        added.Sort(StringComparer.OrdinalIgnoreCase);
        removed.Sort(StringComparer.OrdinalIgnoreCase);
        return new SharedPerkDiff(desiredActivePerks, added, removed);
    }
}
