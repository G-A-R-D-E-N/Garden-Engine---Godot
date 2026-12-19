using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

/* One RACE ATKD entry. */
public readonly record struct RaceAttack(float DamageMult, float Chance, bool Bash);

public static class RaceAttacks
{
    /* roll is in [0,1). Weighted by attack chance; bash entries are never swung; 1 when nothing is usable. */
    public static float DamageMult(IReadOnlyList<RaceAttack>? attacks, double roll)
    {
        if (attacks is null) return 1f;
        double total = 0;
        foreach (var attack in attacks)
            if (Usable(attack)) total += attack.Chance;
        var at = roll * total;
        var picked = 1f;
        foreach (var attack in attacks)
        {
            if (!Usable(attack)) continue;
            picked = attack.DamageMult;
            if ((at -= attack.Chance) < 0) break;
        }
        return picked;
    }

    private static bool Usable(in RaceAttack attack) =>
        !attack.Bash && attack.Chance > 0f && float.IsFinite(attack.Chance) && attack.DamageMult > 0f && float.IsFinite(attack.DamageMult);
}
