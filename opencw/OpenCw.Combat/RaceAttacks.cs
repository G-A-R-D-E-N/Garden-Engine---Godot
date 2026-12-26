using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

/* One RACE ATKD entry. */
public readonly record struct RaceAttack(float DamageMult, float Chance, bool Bash);

public static class RaceAttacks
{
    /* roll is in [0,1). Weighted by attack chance; bash entries are never swung unless requested; 1 when nothing is usable. */
    public static float DamageMult(IReadOnlyList<RaceAttack>? attacks, double roll) =>
        SelectAttack(attacks, roll, allowBash: false, out _);

    public static bool HasBash(IReadOnlyList<RaceAttack>? attacks)
    {
        if (attacks is null) return false;
        foreach (var attack in attacks)
            if (attack.Bash && Usable(attack, allowBash: true)) return true;
        return false;
    }

    public static float SelectAttack(IReadOnlyList<RaceAttack>? attacks, double roll, bool allowBash, out bool isBash)
    {
        isBash = false;
        if (attacks is null) return 1f;
        double total = 0;
        foreach (var attack in attacks)
            if (Usable(attack, allowBash)) total += attack.Chance;
        if (total <= 0) return 1f;
        double clampedRoll = double.IsFinite(roll)
            ? (roll < 0.0 ? 0.0 : roll >= 1.0 ? Math.BitDecrement(1.0) : roll)
            : 0.0;
        var at = clampedRoll * total;
        var picked = 1f;
        foreach (var attack in attacks)
        {
            if (!Usable(attack, allowBash)) continue;
            picked = attack.DamageMult;
            isBash = attack.Bash;
            if ((at -= attack.Chance) < 0) break;
        }
        return picked;
    }

    private static bool Usable(in RaceAttack attack, bool allowBash) =>
        (allowBash || !attack.Bash) && attack.Chance > 0f && float.IsFinite(attack.Chance) && attack.DamageMult > 0f && float.IsFinite(attack.DamageMult);
}
