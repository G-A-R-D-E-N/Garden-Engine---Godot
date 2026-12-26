using System.Numerics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PlayerCarryRulesTests
{
    private static FakeRecordReader ReaderWith(params (string EditorId, string Value)[] gmsts)
    {
        var reader = new FakeRecordReader();
        var next = 1;
        foreach (var (editorId, value) in gmsts)
        {
            var id = $"000{next:000}:fo4.esm";
            reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;
            next++;
        }
        return reader;
    }

    [Fact]
    public void UnreadSettingsAllowNoGrab()
    {
        Assert.False(CarrySettings.Read(new FakeRecordReader()).CanGrab);
        Assert.False(CarrySettings.Read(ReaderWith((CarrySettings.MaxMassSetting, "100"))).CanGrab);
    }

    [Fact]
    public void TheMassLimitRefusesHeavierAndUnreadableWeights()
    {
        Assert.True(PlayerCarryRules.FitsMass(0f, 10f));
        Assert.True(PlayerCarryRules.FitsMass(10f, 10f));
        Assert.False(PlayerCarryRules.FitsMass(10.01f, 10f));
        Assert.False(PlayerCarryRules.FitsMass(float.NaN, 10f));
        Assert.False(PlayerCarryRules.FitsMass(-1f, 10f));
        Assert.False(PlayerCarryRules.FitsMass(1f, float.NaN));
        Assert.False(PlayerCarryRules.FitsMass(1f, CarrySettings.Read(new FakeRecordReader()).MaxMass));
    }

    [Fact]
    public void GrabSettingsComeFromTheRecords()
    {
        var settings = CarrySettings.Read(ReaderWith(
            (CarrySettings.GrabDelaySetting, "0.25"),
            (CarrySettings.MaxMassSetting, "40"),
            (CarrySettings.ArmorExitDelaySetting, "0.75"),
            (CarrySettings.SpringElasticitySetting, "0.5"),
            (CarrySettings.ThrowImpulseBaseSetting, "Infinity")));
        Assert.True(settings.CanGrab);
        Assert.Equal(0.25f, settings.GrabDelaySeconds);
        Assert.Equal(40f, settings.MaxMass);
        Assert.Equal(0.75f, settings.ArmorExitDelaySeconds);
        Assert.Equal(0.5f, settings.SpringElasticity);
        Assert.Equal(0f, settings.ThrowImpulseBase);
    }

    [Fact]
    public void TheSpringCorrectsAShareOfTheStretchAndCapsTheForce()
    {
        var settings = new CarrySettings { SpringElasticity = 0.5f, SpringDamping = 0.5f, ObjectDamping = 0.8f, MaxForce = 1000f };
        Assert.Equal(new Vector3(5f, 0f, 0f), CarrySpring.Step(new Vector3(1f, 0f, 0f), Vector3.Zero, 0.1f, settings));
        Assert.Equal(new Vector3(0f, 4f, 0f), CarrySpring.Step(Vector3.Zero, new Vector3(0f, 10f, 0f), 0.1f, settings));
        var capped = CarrySpring.Step(new Vector3(100f, 0f, 0f), Vector3.Zero, 0.1f, settings with { MaxForce = 10f });
        Assert.Equal(1f, capped.X, 5);
        Assert.Equal(Vector3.UnitX, CarrySpring.Step(Vector3.One, Vector3.UnitX, 0f, settings));
    }

    [Fact]
    public void ThrowImpulseGrowsWithHoldTimeUpToItsCap()
    {
        var settings = new CarrySettings { ThrowMultiplier = 100f, ThrowImpulseMax = 1000f, ThrowImpulseBase = 250f };
        Assert.Equal(250f, PlayerCarryRules.ThrowImpulse(settings, 0f));
        Assert.Equal(450f, PlayerCarryRules.ThrowImpulse(settings, 2f));
        Assert.Equal(1250f, PlayerCarryRules.ThrowImpulse(settings, 60f));
    }

    [Fact]
    public void ZoomDistanceStaysBetweenTheMinimumAndTheReach()
    {
        Assert.Equal(2.5f, PlayerCarryRules.ZoomDistance(2f, 0.5f, 1f));
        Assert.Equal(CarrySettings.MaxDistanceMeters, PlayerCarryRules.ZoomDistance(2f, 100f, 1f));
        Assert.Equal(1f, PlayerCarryRules.ZoomDistance(1.2f, -1f, 1f));
        Assert.Equal(2f, PlayerCarryRules.ZoomDistance(2f, float.NaN, 1f));
    }

    [Fact]
    public void AxisCycleRotatesYawPitchRoll()
    {
        Assert.Equal(CarryRotateAxis.Pitch, CarryRotateAxisSteps.Next(CarryRotateAxis.Yaw));
        Assert.Equal(CarryRotateAxis.Roll, CarryRotateAxisSteps.Next(CarryRotateAxis.Pitch));
        Assert.Equal(CarryRotateAxis.Yaw, CarryRotateAxisSteps.Next(CarryRotateAxis.Roll));
    }

    [Fact]
    public void RotationDeltaRoutesLookToTheActiveAxisOnly()
    {
        var yaw = PlayerCarryRules.RotationDelta(CarryRotateAxis.Yaw, 100f, 5f, 0f, 0f, 0.1f);
        Assert.Equal(0f, yaw.X);
        Assert.Equal(100f * CarrySettings.MouseRotateRadPerPixel, yaw.Y, 5);
        Assert.Equal(0f, yaw.Z);
        var roll = PlayerCarryRules.RotationDelta(CarryRotateAxis.Roll, 10f, 0f, 0f, -0.5f, 0.1f);
        Assert.Equal(0f, roll.X);
        Assert.Equal(-0.5f * CarrySettings.StickRotateRadPerSecond * 0.1f, roll.Z, 5);
        Assert.Equal(0f, PlayerCarryRules.RotationDelta(CarryRotateAxis.Yaw, float.NaN, 0f, 1f, 0f, -1f).Y);
    }

    [Fact]
    public void MissingSpringGmstsUseVanillaFallbacks()
    {
        var settings = CarrySettings.Read(new FakeRecordReader());
        Assert.Equal(CarrySettings.DefaultSpringDamping, settings.SpringDamping);
        Assert.Equal(CarrySettings.DefaultSpringElasticity, settings.SpringElasticity);
        Assert.Equal(CarrySettings.DefaultObjectDamping, settings.ObjectDamping);
        Assert.Equal(CarrySettings.DefaultMaxForce, settings.MaxForce);
        Assert.Equal(0.5f, settings.SpringDamping);
        Assert.Equal(0.2f, settings.SpringElasticity);
        Assert.Equal(0.75f, settings.ObjectDamping);
        Assert.Equal(250f, settings.MaxForce);
        Assert.Equal(CarrySpringPresets.ZKeyRigid, new CarrySpringPreset(0.5f, 0.2f, 0.75f, 250f));
    }

    [Fact]
    public void ExplicitZeroSpringGmstsArePreservedAndNegativeFallsBack()
    {
        var settings = CarrySettings.Read(ReaderWith(
            (CarrySettings.SpringDampingSetting, "0"),
            (CarrySettings.SpringElasticitySetting, "-0.5"),
            (CarrySettings.ObjectDampingSetting, "0"),
            (CarrySettings.MaxForceSetting, "NaN")));
        Assert.True(settings.HasSpringSettings);
        Assert.Equal(0f, settings.SpringDamping);
        Assert.Equal(CarrySettings.DefaultSpringElasticity, settings.SpringElasticity);
        Assert.Equal(0f, settings.ObjectDamping);
        Assert.Equal(CarrySettings.DefaultMaxForce, settings.MaxForce);
    }

    [Fact]
    public void ExtraZKeyGmstsComeFromTheRecords()
    {
        var settings = CarrySettings.Read(ReaderWith(
            (CarrySettings.MaxForceScaleLowSetting, "0.4"),
            (CarrySettings.MaxForceScaleHighSetting, "1.6"),
            (CarrySettings.MaxForceWeightLowSetting, "5.0"),
            (CarrySettings.MaxForceWeightHighSetting, "80.0"),
            (CarrySettings.MaxContactDistanceSetting, "12.5"),
            (CarrySettings.MaxContactMassRatioSetting, "2.5")));
        Assert.Equal(0.4f, settings.MaxForceScaleLow);
        Assert.Equal(1.6f, settings.MaxForceScaleHigh);
        Assert.Equal(5.0f, settings.MaxForceWeightLow);
        Assert.Equal(80.0f, settings.MaxForceWeightHigh);
        Assert.Equal(12.5f, settings.MaxContactDistance);
        Assert.Equal(2.5f, settings.MaxContactMassRatio);
    }

    [Fact]
    public void SpringPresetsDifferByModeAndBodyKind()
    {
        var zRigid = CarrySpringPresets.For(CarryGrabMode.ZKey, isRagdoll: false);
        var zRagdoll = CarrySpringPresets.For(CarryGrabMode.ZKey, isRagdoll: true);
        var tkRigid = CarrySpringPresets.For(CarryGrabMode.Telekinesis, isRagdoll: false);
        var tkRagdoll = CarrySpringPresets.For(CarryGrabMode.Telekinesis, isRagdoll: true);

        Assert.NotEqual(zRigid, zRagdoll);
        Assert.NotEqual(zRigid, tkRigid);
        Assert.NotEqual(tkRigid, tkRagdoll);
        Assert.NotEqual(zRagdoll, tkRagdoll);

        var custom = new CarrySettings { SpringDamping = 0.3f, SpringElasticity = 0.9f, ObjectDamping = 0.7f, MaxForce = 420f };
        Assert.Equal(new CarrySpringPreset(0.3f, 0.9f, 0.7f, 420f), custom.PresetFor(CarryGrabMode.ZKey, isRagdoll: false));
        Assert.Equal(zRagdoll, custom.PresetFor(CarryGrabMode.ZKey, isRagdoll: true));
        Assert.Equal(tkRigid, custom.PresetFor(CarryGrabMode.Telekinesis, isRagdoll: false));

        var unset = CarrySettings.Read(new FakeRecordReader());
        Assert.False(unset.HasSpringSettings);
        Assert.Equal(zRigid, unset.PresetFor(CarryGrabMode.ZKey, isRagdoll: false));

        var loadedZeros = CarrySettings.Read(ReaderWith(
            (CarrySettings.SpringDampingSetting, "0"),
            (CarrySettings.SpringElasticitySetting, "0"),
            (CarrySettings.ObjectDampingSetting, "0"),
            (CarrySettings.MaxForceSetting, "0")));
        Assert.True(loadedZeros.HasSpringSettings);
        Assert.Equal(new CarrySpringPreset(0f, 0f, 0f, 0f), loadedZeros.PresetFor(CarryGrabMode.ZKey, isRagdoll: false));
    }

    [Fact]
    public void SpringPresetStepClampsMaxForceAndHandlesBadInputs()
    {
        var preset = new CarrySpringPreset(Damping: 0.5f, Elasticity: 2f, ObjectDamping: 0.8f, MaxForce: 15f);
        var pulled = CarrySpring.Step(new Vector3(50f, 0f, 0f), Vector3.Zero, 0.1f, preset);
        Assert.Equal(1.5f, pulled.X, 5);
        Assert.Equal(Vector3.UnitY, CarrySpring.Step(Vector3.One, Vector3.UnitY, float.NaN, preset));
        var zeroForce = CarrySpring.Step(new Vector3(10f, 0f, 0f), Vector3.Zero, 0.1f, preset with { MaxForce = -5f });
        Assert.Equal(Vector3.Zero, zeroForce);
    }

    [Fact]
    public void RunningMaxWeightFallsBackToWalkingWeightAndIsReadFromGmst()
    {
        var settings = CarrySettings.Read(ReaderWith(
            (CarrySettings.MaxMassSetting, "100"),
            (CarrySettings.MaxMassRunningSetting, "60")));
        Assert.Equal(100f, settings.MaxMass);
        Assert.Equal(60f, settings.MaxMassRunning);
        Assert.True(PlayerCarryRules.FitsMassForMovement(80f, settings, isRunning: false));
        Assert.False(PlayerCarryRules.FitsMassForMovement(80f, settings, isRunning: true));
        Assert.True(PlayerCarryRules.FitsMassForMovement(60f, settings, isRunning: true));

        var walkOnly = new CarrySettings { MaxMass = 50f };
        Assert.Equal(50f, PlayerCarryRules.MaxMassFor(walkOnly, isRunning: true));
    }

    [Fact]
    public void RagdollLimbMassScalingScalesElasticityAndForce()
    {
        var basePreset = new CarrySpringPreset(Damping: 0.6f, Elasticity: 1f, ObjectDamping: 0.8f, MaxForce: 1000f);
        var scaled = PlayerCarryRules.ScaleForLimbMass(basePreset, limbMass: 20f, totalMass: 80f);
        Assert.Equal(0.25f, scaled.Elasticity, 5);
        Assert.Equal(250f, scaled.MaxForce, 5);
        Assert.Equal(basePreset.Damping, scaled.Damping);
        Assert.Equal(basePreset.ObjectDamping, scaled.ObjectDamping);

        var clampedLow = PlayerCarryRules.ScaleForLimbMass(basePreset, limbMass: 0.1f, totalMass: 100f);
        Assert.Equal(PlayerCarryRules.MinLimbMassRatio, clampedLow.Elasticity, 5);
        Assert.Equal(basePreset, PlayerCarryRules.ScaleForLimbMass(basePreset, float.NaN, 50f));
    }

    [Fact]
    public void Layer14SofteningAppliesExactElasticityAndForceMultipliers()
    {
        var basePreset = new CarrySpringPreset(Damping: 0.5f, Elasticity: 1f, ObjectDamping: 0.8f, MaxForce: 100f);
        var softened = PlayerCarryRules.ApplyLayerSoftening(basePreset, PlayerCarryRules.SoftenedCollisionLayer);
        Assert.Equal(0.1f, softened.Elasticity, 5);
        Assert.Equal(50f, softened.MaxForce, 5);
        Assert.Equal(basePreset.Damping, softened.Damping);
        Assert.Equal(basePreset.ObjectDamping, softened.ObjectDamping);
        Assert.Equal(basePreset, PlayerCarryRules.ApplyLayerSoftening(basePreset, 13));
    }

    [Fact]
    public void ActiveProjectileGrabBlockAndRagdollPivotOffsetWork()
    {
        Assert.False(PlayerCarryRules.CanGrabBody(isActiveProjectile: true));
        Assert.True(PlayerCarryRules.CanGrabBody(isActiveProjectile: false));

        var offset = PlayerCarryRules.RagdollGrabPivotOffset(new Vector3(1f, 2f, 3f), new Vector3(0f, 5f, 0f), 0.25f);
        Assert.Equal(1f, offset.X, 5);
        Assert.Equal(2.25f, offset.Y, 5);
        Assert.Equal(3f, offset.Z, 5);
        Assert.Equal(new Vector3(1f, 2f, 3f), PlayerCarryRules.RagdollGrabPivotOffset(new Vector3(1f, 2f, 3f), Vector3.Zero, 0.25f));
    }

    [Fact]
    public void CarryLifecycleEventsSupportSubscribeUnsubscribeAndClear()
    {
        var events = new PlayerCarryRules.CarryLifecycleEvents<string>();
        var grabbed = new List<string>();
        var released = new List<string>();
        Action<string> onGrabbed = target => grabbed.Add(target);
        Action<string> onReleased = target => released.Add(target);

        events.Grabbed += onGrabbed;
        events.Released += onReleased;
        events.RaiseGrabbed("crate");
        events.RaiseReleased("crate");

        events.Grabbed -= onGrabbed;
        events.Released -= onReleased;
        events.RaiseGrabbed("barrel");
        events.RaiseReleased("barrel");

        Assert.Equal(["crate"], grabbed);
        Assert.Equal(["crate"], released);

        events.Grabbed += onGrabbed;
        events.Released += onReleased;
        events.Clear();
        events.RaiseGrabbed("mug");
        events.RaiseReleased("mug");

        Assert.Equal(["crate"], grabbed);
        Assert.Equal(["crate"], released);
    }
}
