using System;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Combat;

public readonly record struct SurvivalDamageScales(double Dealt, double Taken);

public static class SurvivalDamage
{
    public static SurvivalDamageScales Scales { get; set; } = new(1, 1);

    public static double Dealt(double amount) => amount * Scales.Dealt;

    public static double Taken(double amount, DamageSource source) =>
        source is DamageSource.Melee or DamageSource.Ranged or DamageSource.Explosion ? amount * Scales.Taken : amount;

    public static void DeliverAt(SurvivalDamageScales admitted, Action deliver)
    {
        var live = Scales;
        Scales = admitted;
        try { deliver(); }
        finally { Scales = live; }
    }
}
