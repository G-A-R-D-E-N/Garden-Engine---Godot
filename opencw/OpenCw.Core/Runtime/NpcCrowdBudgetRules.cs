using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

public enum NpcCrowdTier
{
    Animated = 0,
    Frozen = 1,
    Hidden = 2,
}

public static class NpcCrowdBudgetRules
{
    public const int AnimatedDivisor = 1;
    public const int FrozenDivisor = 4;
    public const int HiddenDivisor = 16;

    public static int DivisorForTier(NpcCrowdTier tier)
    {
        if (tier == NpcCrowdTier.Frozen)
            return FrozenDivisor;
        if (tier == NpcCrowdTier.Hidden)
            return HiddenDivisor;
        return AnimatedDivisor;
    }

    public static bool ShouldBeginTurn(NpcCrowdTier tier) => tier != NpcCrowdTier.Frozen;

    public static NpcCrowdTier[] AssignTiers(
        IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets,
        double hideDistance,
        int maxAnimated)
    {
        ArgumentNullException.ThrowIfNull(puppets);
        var tiers = new NpcCrowdTier[puppets.Count];
        var near = new List<int>();
        for (int i = 0; i < puppets.Count; i++)
        {
            var (distance, enabled, alive) = puppets[i];
            if (!enabled || !double.IsFinite(distance) || distance < 0.0 || (double.IsFinite(hideDistance) && hideDistance > 0 && distance > hideDistance))
            {
                tiers[i] = NpcCrowdTier.Hidden;
            }
            else
            {
                tiers[i] = NpcCrowdTier.Frozen;
                if (alive)
                    near.Add(i);
            }
        }
        near.Sort((a, b) => puppets[a].Distance != puppets[b].Distance
            ? puppets[a].Distance.CompareTo(puppets[b].Distance)
            : a.CompareTo(b));
        int animated = maxAnimated > 0 ? Math.Min(maxAnimated, near.Count) : near.Count;
        for (int k = 0; k < animated; k++)
            tiers[near[k]] = NpcCrowdTier.Animated;
        return tiers;
    }

    public static bool[] ComputeShadowed(
        IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets,
        IReadOnlyList<NpcCrowdTier> tiers)
    {
        ArgumentNullException.ThrowIfNull(puppets);
        ArgumentNullException.ThrowIfNull(tiers);
        double reach = 0.0;
        bool capped = false;
        for (int i = 0; i < tiers.Count; i++)
        {
            if (tiers[i] == NpcCrowdTier.Animated && double.IsFinite(puppets[i].Distance))
                reach = Math.Max(reach, puppets[i].Distance);
            else if (tiers[i] == NpcCrowdTier.Frozen && puppets[i].Alive)
                capped = true;
        }
        if (!capped)
            reach = double.PositiveInfinity;
        var result = new bool[tiers.Count];
        for (int i = 0; i < tiers.Count; i++)
        {
            result[i] = tiers[i] == NpcCrowdTier.Animated
                || (tiers[i] == NpcCrowdTier.Frozen && !puppets[i].Alive && puppets[i].Distance <= reach);
        }
        return result;
    }
}
