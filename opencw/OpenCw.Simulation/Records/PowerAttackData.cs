using System;
using System.Globalization;

namespace OpenCommonwealth.Services.Ui.Records;

public static class PowerAttackData
{
    public const string AttackEventPath = "RACE\\AttackEvent";
    public const string DamageMultPath = "RACE\\AttackDamageMult";
    // ponytail: the standing power attack row of the player's race stands for every direction and for power armor until the controller carries the played attack event.
    public const string StandingAttackEvent = "meleeattackPowerStart";

    public static double? DamageMultiplier(IRecordReader reader)
    {
        if (OpeningActorKeys.PlayableRace(reader) is not { } race
            || reader.List(race, AttackEventPath) is not { } events
            || reader.List(race, DamageMultPath) is not { } multipliers
            || events.Count != multipliers.Count)
            return null;
        for (var i = 0; i < events.Count; i++)
            if (string.Equals(events[i], StandingAttackEvent, StringComparison.OrdinalIgnoreCase))
                return double.TryParse(multipliers[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
        return null;
    }
}
