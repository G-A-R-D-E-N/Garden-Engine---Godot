using System.Numerics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class ExplosionPhysicsTests
{
    [Fact]
    public void BiasDirection_AddsDefaultUpwardBiasAndRenormalizes()
    {
        var biased = ExplosionPhysics.BiasDirection(new Vector3(10f, 0f, 0f));
        var expected = Vector3.Normalize(new Vector3(1f, (float)ExplosionPhysics.DefaultUpwardBias, 0f));
        Assert.Equal(expected.X, biased.X, 5);
        Assert.Equal(expected.Y, biased.Y, 5);
        Assert.Equal(expected.Z, biased.Z, 5);
        Assert.Equal(1f, biased.Length(), 5);
    }

    [Fact]
    public void BiasDirection_ZeroOrNaNDirection_FallsBackSafely()
    {
        Assert.Equal(Vector3.UnitY, ExplosionPhysics.BiasDirection(Vector3.Zero));
        Assert.Equal(Vector3.UnitY, ExplosionPhysics.BiasDirection(new Vector3(float.NaN, 0f, 0f)));
        Assert.Equal(Vector3.Zero, ExplosionPhysics.BiasDirection(Vector3.Zero, upwardBias: 0.0));
        Assert.Equal(Vector3.Zero, ExplosionPhysics.BiasDirection(new Vector3(0f, -1f, 0f), upwardBias: 1.0));
    }

    [Fact]
    public void ScaleImpulseForMass_ReducesBelowThresholdAndKeepsFullAtOrAbove()
    {
        Assert.Equal(50.0, ExplosionPhysics.ScaleImpulseForMass(100.0, 0.5, minMassThreshold: 1.0), 6);
        Assert.Equal(100.0, ExplosionPhysics.ScaleImpulseForMass(100.0, 1.0, minMassThreshold: 1.0), 6);
        Assert.Equal(100.0, ExplosionPhysics.ScaleImpulseForMass(100.0, 5.0, minMassThreshold: 1.0), 6);
        Assert.Equal(25.0, ExplosionPhysics.ScaleImpulseForMass(100.0, 0.5, minMassThreshold: 1.0, layerScale: 0.5), 6);
    }

    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(100.0, 0.0)]
    [InlineData(100.0, -2.0)]
    [InlineData(-10.0, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    public void ScaleImpulseForMass_InvalidInputsReturnZero(double impulse, double mass)
    {
        Assert.Equal(0.0, ExplosionPhysics.ScaleImpulseForMass(impulse, mass));
    }

    [Fact]
    public void ClampImpulseGodot_CapsAtMaxUnlessSourceBypassEnabled()
    {
        var max = ExplosionPhysics.MaxImpulseGodot;
        Assert.Equal(max, ExplosionPhysics.ClampImpulseGodot(max * 3.0), 6);
        Assert.Equal(max * 0.5, ExplosionPhysics.ClampImpulseGodot(max * 0.5), 6);
        Assert.Equal(max * 3.0 * 1.5, ExplosionPhysics.ClampImpulseGodot(max * 3.0, isSourceObject: true, sourceMultiplier: 1.5), 6);
        Assert.Equal(0.0, ExplosionPhysics.ClampImpulseGodot(double.NaN));
        Assert.Equal(0.0, ExplosionPhysics.ClampImpulseGodot(10.0, isSourceObject: true, sourceMultiplier: double.NaN));
        Assert.Equal(8000.0 / WorldScale.UnitsPerMeter, max, 6);
    }

    [Fact]
    public void ComputeAngularTumble_IsDeterministicWithSeedAndClamped()
    {
        var a = ExplosionPhysics.ComputeAngularTumble(maxMagnitude: 4.5, seed: 42);
        var b = ExplosionPhysics.ComputeAngularTumble(maxMagnitude: 4.5, seed: 42);
        Assert.Equal(a, b);
        Assert.True(ExplosionPhysics.IsFinite(a));
        Assert.True(a.Length() <= 4.5001f);
        Assert.Equal(Vector3.Zero, ExplosionPhysics.ComputeAngularTumble(0.0, seed: 42));
        Assert.Equal(Vector3.Zero, ExplosionPhysics.ComputeAngularTumble(double.NaN, seed: 42));
    }

    [Fact]
    public void ClampLinearVelocity_ClampsAndSetsRearmFlagForActorBodiesOnly()
    {
        var fast = new Vector3(100f, 0f, 0f);
        var actorResult = ExplosionPhysics.ClampLinearVelocity(fast, maxSpeedGodot: 25.0, isActorBody: true);
        Assert.True(actorResult.WasClamped);
        Assert.True(actorResult.ShouldRearmRagdollRecovery);
        Assert.Equal(25f, actorResult.Velocity.Length(), 5);

        var clutterResult = ExplosionPhysics.ClampLinearVelocity(fast, maxSpeedGodot: 25.0, isActorBody: false);
        Assert.True(clutterResult.WasClamped);
        Assert.False(clutterResult.ShouldRearmRagdollRecovery);
        Assert.Equal(25f, clutterResult.Velocity.Length(), 5);

        var slowResult = ExplosionPhysics.ClampLinearVelocity(new Vector3(5f, 0f, 0f), maxSpeedGodot: 25.0, isActorBody: true);
        Assert.False(slowResult.WasClamped);
        Assert.False(slowResult.ShouldRearmRagdollRecovery);

        var nanResult = ExplosionPhysics.ClampLinearVelocity(new Vector3(float.NaN, 1f, 0f), maxSpeedGodot: 25.0, isActorBody: true);
        Assert.True(nanResult.WasClamped);
        Assert.True(nanResult.ShouldRearmRagdollRecovery);
        Assert.Equal(Vector3.Zero, nanResult.Velocity);
    }

    [Fact]
    public void WaterAndLosHelpers_UseExpectedRatiosAndUnitConversions()
    {
        Assert.Equal(75.0, ExplosionPhysics.WaterBlastRadius(100.0), 6);
        Assert.Equal(0.0, ExplosionPhysics.WaterBlastRadius(-10.0));
        Assert.Equal(0.0, ExplosionPhysics.WaterBlastRadius(double.NaN));

        Assert.True(ExplosionPhysics.ShouldReflectOffWater(reflectionEnabled: true, isUnderwater: false, hitWaterSurface: true));
        Assert.False(ExplosionPhysics.ShouldReflectOffWater(reflectionEnabled: false, isUnderwater: false, hitWaterSurface: true));
        Assert.False(ExplosionPhysics.ShouldReflectOffWater(reflectionEnabled: true, isUnderwater: true, hitWaterSurface: true));
        Assert.False(ExplosionPhysics.ShouldReflectOffWater(reflectionEnabled: true, isUnderwater: false, hitWaterSurface: false));

        Assert.Equal(3.0 / WorldScale.UnitsPerMeter, ExplosionPhysics.LosBufferGodot, 6);
        Assert.Equal(24.0 / WorldScale.UnitsPerMeter, ExplosionPhysics.LosDistanceMarginGodot, 6);
        Assert.True(ExplosionPhysics.IsLineOfSightExemptByDistance(24.0));
        Assert.False(ExplosionPhysics.IsLineOfSightExemptByDistance(24.1));
        Assert.True(ExplosionPhysics.WithinLosMargin(ExplosionPhysics.LosDistanceMarginGodot));
        Assert.False(ExplosionPhysics.WithinLosMargin(ExplosionPhysics.LosDistanceMarginGodot + 0.01));

        var probe = ExplosionPhysics.LosProbeStart(Vector3.Zero, new Vector3(10f, 0f, 0f));
        Assert.Equal((float)ExplosionPhysics.LosBufferGodot, probe.X, 5);
        Assert.Equal(Vector3.Zero, ExplosionPhysics.LosProbeStart(Vector3.Zero, Vector3.Zero));
    }

    [Fact]
    public void ExplosionPhysicsSettings_FallsBackToDefaultsWhenReaderIsNullOrEmpty()
    {
        var fromNull = ExplosionPhysicsSettings.Read(null);
        Assert.Equal(ExplosionPhysicsSettings.Default, fromNull);

        var fromEmpty = ExplosionPhysicsSettings.Read(new FakeRecordReader());
        Assert.Equal(ExplosionPhysics.DefaultUpwardBias, fromEmpty.ClutterUpBias, 6);
        Assert.Equal(ExplosionPhysics.MaxImpulseFo4, fromEmpty.MaxImpulseFo4, 6);
        Assert.Equal(ExplosionPhysics.WaterRadiusRatio, fromEmpty.WaterRadiusRatio, 6);
        Assert.Equal(ExplosionPhysics.LosBufferFo4, fromEmpty.LosBufferFo4, 6);
        Assert.Equal(ExplosionPhysics.LosDistanceMarginFo4, fromEmpty.LosDistanceMarginFo4, 6);
    }

    [Fact]
    public void ExplosionPhysicsSettings_ReadsGmstOverridesAndIgnoresInvalidValues()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:fo4.esm", "GMST", ExplosionPhysicsSettings.ClutterUpBiasSetting).Scalars[GmstSettings.FloatPath] = "0.85";
        reader.Add("000002:fo4.esm", "GMST", ExplosionPhysicsSettings.MaxImpulseSetting).Scalars[GmstSettings.FloatPath] = "4000";
        reader.Add("000003:fo4.esm", "GMST", ExplosionPhysicsSettings.WaterRadiusRatioSetting).Scalars[GmstSettings.FloatPath] = "-1";
        reader.Add("000004:fo4.esm", "GMST", ExplosionPhysicsSettings.LosBufferSetting).Scalars[GmstSettings.FloatPath] = "6";
        reader.Add("000005:fo4.esm", "GMST", ExplosionPhysicsSettings.LosBufferDistanceSetting).Scalars[GmstSettings.FloatPath] = "48";

        var settings = ExplosionPhysicsSettings.Read(reader);
        Assert.Equal(0.85, settings.ClutterUpBias, 5);
        Assert.Equal(4000.0, settings.MaxImpulseFo4, 5);
        Assert.Equal(ExplosionPhysics.WaterRadiusRatio, settings.WaterRadiusRatio, 5);
        Assert.Equal(6.0, settings.LosBufferFo4, 5);
        Assert.Equal(48.0, settings.LosDistanceMarginFo4, 5);
        Assert.Equal(4000.0 / WorldScale.UnitsPerMeter, ExplosionPhysics.ClampImpulseGodot(500.0, maxImpulseGodot: settings.MaxImpulseGodot), 5);
        Assert.Equal(50.0, ExplosionPhysics.WaterBlastRadius(100.0, waterRadiusRatio: 0.5), 5);
        Assert.True(ExplosionPhysics.IsLineOfSightExemptByDistance(40.0, marginFo4: settings.LosDistanceMarginFo4));
        Assert.False(ExplosionPhysics.IsLineOfSightExemptByDistance(50.0, marginFo4: settings.LosDistanceMarginFo4));
    }
}
