using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Physics;
using Xunit;

namespace OpenCommonwealth.Tests.Physics;

public class ClutterBodyTests
{
    private static readonly ClutterBounds Box = new(0.1, 0.2, 0.1);

    private static ClutterBodySpec Spec(
        string? signature = "MISC",
        double? weight = 0.5,
        double? havokMass = null,
        bool dynamic = true,
        bool hasCollision = true,
        ClutterBounds? bounds = null) =>
        ClutterBodySpec.Of(signature, weight, havokMass, dynamic, hasCollision, bounds ?? Box);

    [Theory]
    [InlineData("MISC")]
    [InlineData("ALCH")]
    [InlineData("AMMO")]
    [InlineData("WEAP")]
    [InlineData("ARMO")]
    [InlineData("BOOK")]
    [InlineData("NOTE")]
    [InlineData("KEYM")]
    public void EveryCoreClutterSignatureIsDynamicWhenHavokSaysDynamic(string signature)
    {
        var spec = Spec(signature);
        Assert.True(spec.IsClutterType);
        Assert.Equal(ClutterMotion.Dynamic, spec.Motion);
        Assert.True(spec.IsDynamic);
    }

    [Theory]
    [InlineData("STAT")]
    [InlineData("MSTT")]
    [InlineData("CONT")]
    [InlineData(null)]
    public void NonClutterSignaturesStayStatic(string? signature)
    {
        Assert.Equal(ClutterMotion.Static, Spec(signature).Motion);
    }

    [Fact]
    public void HavokMassWinsOverRecordWeightAndWeightIsTheFallback()
    {
        Assert.Equal(2.5, Spec(weight: 0.5, havokMass: 2.5).Mass);
        Assert.Equal(0.5, Spec(weight: 0.5).Mass);
        Assert.Equal(0.5, Spec(weight: 0.5, havokMass: 0).Mass);
        Assert.Equal(0.5, Spec(weight: 0.5, havokMass: double.NaN).Mass);
    }

    [Fact]
    public void MissingMassOrStaticHavokMeetsStaticMotion()
    {
        Assert.Equal(ClutterMotion.Static, Spec(weight: null).Motion);
        Assert.Equal(ClutterMotion.Static, Spec(weight: 0).Motion);
        Assert.Equal(ClutterMotion.Static, Spec(dynamic: false).Motion);
        Assert.Equal(ClutterMotion.Static, Spec(hasCollision: false, bounds: ClutterBounds.Empty).Motion);
    }

    [Fact]
    public void BoundsWithoutCollisionStillMakeADynamicBody()
    {
        Assert.Equal(ClutterMotion.Dynamic, Spec(hasCollision: false).Motion);
    }

    [Fact]
    public void MalformedRecordScalarsProduceNoWeightAndNoBounds()
    {
        var spec = ClutterBodySpec.FromRecordScalars("MISC", "NaN", ["-inf", null!, "x"], 1.0, true, true);
        Assert.Equal(1.0, spec.Mass);
        Assert.True(spec.Bounds.IsEmpty);
        Assert.Equal(ClutterMotion.Dynamic, spec.Motion);
        var empty = ClutterBodySpec.FromRecordScalars("MISC", "not-a-number", null, null, true, true);
        Assert.Equal(0, empty.Mass);
        Assert.Equal(ClutterMotion.Static, empty.Motion);
    }

    [Fact]
    public void ObndScalarsBecomeMetreHalfExtents()
    {
        double u = WorldScale.UnitsPerMeter;
        var list = new[] { "-35", "-70", "-35", "35", "70", "35" };
        var bounds = ClutterBounds.FromScalarList(list);
        Assert.Equal(70 / u * 0.5, bounds.HalfX, 9);
        Assert.Equal(140 / u * 0.5, bounds.HalfY, 9);
        Assert.Equal(70 / u * 0.5, bounds.HalfZ, 9);
        var fromDoubles = ClutterBounds.FromObnd(-35, -70, -35, 35, 70, 35);
        Assert.Equal(bounds, fromDoubles);
        Assert.True(ClutterBounds.FromObnd(double.NaN, 0, 0, 1, 1, 1).IsEmpty);
    }

    [Fact]
    public void PickupGrabDropAndThrowTransitionsFollowTheSpec()
    {
        var spec = Spec();
        Assert.Equal(ClutterMotion.Gone, spec.AfterPickup());
        Assert.Equal(ClutterMotion.Held, spec.AfterGrab());
        Assert.Equal(ClutterMotion.Dynamic, spec.AfterDrop());
        Assert.Equal(ClutterMotion.Dynamic, spec.AfterThrow());
        var stat = Spec(dynamic: false);
        Assert.Equal(ClutterMotion.Static, stat.AfterGrab());
        Assert.Equal(ClutterMotion.Gone, stat.AfterPickup());
    }

    [Fact]
    public void SleepAndWakeThresholdsUseSquaredSpeeds()
    {
        var spec = Spec();
        Assert.True(spec.ShouldSleep(0.01, 0.01));
        Assert.True(spec.ShouldSleep(0, 0));
        Assert.False(spec.ShouldSleep(0.02, 0));
        Assert.False(spec.ShouldSleep(0, 0.02));
        Assert.False(spec.ShouldSleep(double.NaN, 0));
        Assert.False(Spec(dynamic: false).ShouldSleep(0, 0));
        Assert.True(spec.ShouldWake(0.02));
        Assert.False(spec.ShouldWake(0.01));
        Assert.False(spec.ShouldWake(double.PositiveInfinity));
        Assert.True(ClutterPhysics.ShouldSleep(0.005, 0.005));
        Assert.False(ClutterPhysics.ShouldWake(0.005));
    }

    [Fact]
    public void ExplosionDeltaVScalesByFalloffForceAndInverseMass()
    {
        var spec = Spec(weight: 0.5);
        Assert.Equal(20, spec.ExplosionDeltaV(1, 10));
        Assert.Equal(10, spec.ExplosionDeltaV(0.5, 10));
        Assert.Equal(0, spec.ExplosionDeltaV(0, 10));
        Assert.Equal(0, spec.ExplosionDeltaV(1, 0));
        Assert.Equal(0, Spec(dynamic: false).ExplosionDeltaV(1, 10));
        Assert.Equal(20, ClutterPhysics.ExplosionDeltaV(0.5, 1, 10));
        Assert.Equal(0, ClutterPhysics.ExplosionDeltaV(0, 1, 10));
        Assert.Equal(0, ClutterPhysics.ExplosionDeltaV(double.NaN, 1, 10));
    }

    [Fact]
    public void ThrowDeltaVIsZeroForBadInputs()
    {
        Assert.Equal(9, ClutterPhysics.ThrowDeltaV(9, 0.5));
        Assert.Equal(0, ClutterPhysics.ThrowDeltaV(double.NaN, 0.5));
        Assert.Equal(0, ClutterPhysics.ThrowDeltaV(9, 0));
    }

    [Fact]
    public void NextMotionNeverResurrectsGoneOrFreezesDynamicByAccident()
    {
        Assert.Equal(ClutterMotion.Gone, ClutterPhysics.NextMotion(ClutterMotion.Dynamic, ClutterMotion.Gone));
        Assert.Equal(ClutterMotion.Held, ClutterPhysics.NextMotion(ClutterMotion.Dynamic, ClutterMotion.Held));
        Assert.Equal(ClutterMotion.Static, ClutterPhysics.NextMotion(ClutterMotion.Static, ClutterMotion.Held));
        Assert.Equal(ClutterMotion.Dynamic, ClutterPhysics.NextMotion(ClutterMotion.Held, ClutterMotion.Dynamic));
        Assert.Equal(ClutterMotion.Dynamic, ClutterPhysics.NextMotion(ClutterMotion.Dynamic, ClutterMotion.Static));
    }

    [Fact]
    public void MovableStaticWithHavokMassBecomesDynamicWhilePickupStateStaysFalse()
    {
        var skeleton = Spec(signature: "MSTT", weight: null, havokMass: 35.0, dynamic: true);
        Assert.False(skeleton.IsClutterType);
        Assert.True(skeleton.IsMovableStatic);
        Assert.Equal(ClutterMotion.Dynamic, skeleton.Motion);
        Assert.True(skeleton.IsDynamic);

        var staticMstt = Spec(signature: "MSTT", weight: null, havokMass: 35.0, dynamic: false);
        Assert.Equal(ClutterMotion.Static, staticMstt.Motion);

        var masslessMstt = Spec(signature: "MSTT", weight: 5.0, havokMass: null, dynamic: true);
        Assert.False(masslessMstt.IsMovableStatic);
        Assert.Equal(ClutterMotion.Static, masslessMstt.Motion);
    }
}
