using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{

[Collection("PlayerHealth")]
public class PlayerLimbWoundTests
{
    private const string LegValue = "000370:Fallout4.esm";

    private static readonly ConsumableEffect[] Stimpak = [new("stim", 6, 5), new("leg", 100, 0, Conditional: true)];

    private sealed class Records : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => effectKey switch
        {
            "stim" => new MagicEffectInfo(MagicEffectKind.Stimpak, 0, TrackedActorValue.None),
            "leg" => new MagicEffectInfo(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Untracked) { ActorValueKey = "370:fallout4.esm" },
            _ => null,
        };
    }

    private static PlayerLimbs Hurt()
    {
        var limbs = new PlayerLimbs();
        limbs.SetRule(LimbKind.LeftLeg, new LimbRule(1, 0.5, LegValue));
        limbs.SetRule(LimbKind.RightArm, new LimbRule(1, 0.5, "00036F:Fallout4.esm"));
        limbs.Set(LimbKind.LeftLeg, 0);
        limbs.Set(LimbKind.RightArm, 0.3);
        return limbs;
    }

    [Fact]
    public void AStruckHitDamagesOnlyThatLimb()
    {
        var limbs = new PlayerLimbs();
        limbs.SetRule(LimbKind.LeftLeg, new LimbRule(1, 0.5));
        limbs.Set(LimbKind.Head, 1);
        var vitals = new PlayerVitals(100, 100, 90, 90);

        Assert.True(new PlayerVitalsTarget(vitals, limbs).Hit(10, DamageSource.Ranged, null, LimbKind.LeftLeg));

        Assert.Equal(90, vitals.Health);
        Assert.Equal(0.8, limbs.Get(LimbKind.LeftLeg)!.Fraction, 3);
        Assert.Equal(1, limbs.Get(LimbKind.Head)!.Fraction, 3);
    }

    [Fact]
    public void AStimpakRestoresTheLimbItsConditionRowsTarget()
    {
        var limbs = Hurt();
        var items = new PlayerItems();
        var host = new WeaponInventoryHost(new WeaponController(items), items, _ => null,
            new WeaponHostOptions(new PlayerVitals(100, 50, 90, 90), new Records()) { Limbs = limbs });

        Assert.Empty(host.Unapplied("stimpak", Stimpak));
        Assert.True(host.ApplyEffects("stimpak", Stimpak));

        Assert.Equal(1, limbs.Get(LimbKind.LeftLeg)!.Fraction, 3);
        Assert.Equal(0.3, limbs.Get(LimbKind.RightArm)!.Fraction, 3);
    }

    [Fact]
    public void AConditionalLimbRowWithoutAStimpakStaysRefused()
    {
        var limbs = Hurt();

        Assert.False(limbs.Restore([Stimpak[1]], new Records()));

        Assert.Equal(0, limbs.Get(LimbKind.LeftLeg)!.Fraction, 3);
    }

    [Fact]
    public void CrippledLegsScaleMovementByHowManyAreCrippled()
    {
        var limbs = new PlayerLimbs { OneLegCrippledSpeedMult = 0.7, BothLegsCrippledSpeedMult = 0.4 };
        Assert.Equal(1, limbs.MoveSpeedMult);

        limbs.Set(LimbKind.LeftLeg, 0);
        Assert.Equal(0.7, limbs.MoveSpeedMult);

        limbs.Set(LimbKind.RightLeg, 0);
        Assert.Equal(0.4, limbs.MoveSpeedMult);
    }
}
}
