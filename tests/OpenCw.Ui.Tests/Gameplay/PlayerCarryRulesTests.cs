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
            var id = $"000{next:003}:fo4.esm";
            reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;
            next++;
        }
        return reader;
    }

    [Fact]
    public void MissingGmstsFallBackToDefaults()
    {
        var settings = CarrySettings.Read(new FakeRecordReader());
        Assert.Equal(CarrySettings.Default.HoldSeconds, settings.HoldSeconds);
        Assert.Equal(CarrySettings.Default.MaxMass, settings.MaxMass);
        Assert.Equal(CarrySettings.Default.MaxSizeMeters, settings.MaxSizeMeters);
        Assert.Equal(CarrySettings.Default.StartDistanceMeters, settings.StartDistanceMeters);
        Assert.Equal(CarrySettings.Default.ThrowVelocityMeters, settings.ThrowVelocityMeters);
    }

    [Fact]
    public void PresentGmstsAreRead()
    {
        var settings = CarrySettings.Read(ReaderWith(
            (CarrySettings.HoldSecondsSetting, "0.25"),
            (CarrySettings.MaxMassSetting, "40"),
            (CarrySettings.StartDistanceSetting, "2.25"),
            (CarrySettings.ThrowVelocitySetting, "12.5")));
        Assert.Equal(0.25f, settings.HoldSecondsValue);
        Assert.Equal(40f, settings.MaxMassValue);
        Assert.Equal(2.25f, settings.StartDistanceValue);
        Assert.Equal(12.5f, settings.ThrowVelocityValue);
    }

    [Fact]
    public void UnparsableAndNonFiniteGmstsFallBack()
    {
        var settings = CarrySettings.Read(ReaderWith(
            (CarrySettings.HoldSecondsSetting, "not a number"),
            (CarrySettings.MaxMassSetting, "Infinity"),
            (CarrySettings.ThrowVelocitySetting, "-3")));
        Assert.Equal(CarrySettings.Default.HoldSecondsValue, settings.HoldSecondsValue);
        Assert.Equal(CarrySettings.Default.MaxMassValue, settings.MaxMassValue);
        Assert.Equal(CarrySettings.Default.ThrowVelocityValue, settings.ThrowVelocityValue);
    }

    [Fact]
    public void StartDistanceClampsIntoTheMinMaxBand()
    {
        var settings = new CarrySettings { MinDistanceMeters = 1f, MaxDistanceMeters = 3f, StartDistanceMeters = 9f };
        Assert.Equal(3f, settings.StartDistanceValue);
        Assert.Equal(1f, new CarrySettings { MinDistanceMeters = 1f, MaxDistanceMeters = 3f, StartDistanceMeters = 0.1f }.StartDistanceValue);
    }

    [Fact]
    public void TryMassOfDistinguishesMissingWeightFromZero()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:fo4.esm", "MISC", "clutter").Scalars["MISC\\Weight"] = "2.5";
        reader.Add("000002:fo4.esm", "MISC", "weightless").Scalars["MISC\\Weight"] = "0";
        reader.Add("000003:fo4.esm", "WEAP", "heavy").Scalars["WEAP\\Weight"] = "not a number";
        reader.Add("000004:fo4.esm", "STAT", "static_prop");
        Assert.Equal(2.5f, PlayerCarryRules.TryMassOf(reader, "000001:fo4.esm"));
        Assert.Equal(0f, PlayerCarryRules.TryMassOf(reader, "000002:fo4.esm"));
        Assert.Null(PlayerCarryRules.TryMassOf(reader, "000003:fo4.esm"));
        Assert.Null(PlayerCarryRules.TryMassOf(reader, "000004:fo4.esm"));
        Assert.Null(PlayerCarryRules.TryMassOf(reader, "000099:fo4.esm"));
        Assert.Null(PlayerCarryRules.TryMassOf(reader, ""));
        Assert.Equal(2.5f, PlayerCarryRules.MassOf(reader, "000001:fo4.esm"));
        Assert.Equal(0f, PlayerCarryRules.MassOf(reader, "000003:fo4.esm"));
    }

    [Fact]
    public void FitsMassGatesOnTheGmStLimit()
    {
        var settings = new CarrySettings { MaxMass = 10f };
        Assert.True(PlayerCarryRules.FitsMass(settings, 0f));
        Assert.True(PlayerCarryRules.FitsMass(settings, 10f));
        Assert.False(PlayerCarryRules.FitsMass(settings, 10.01f));
        Assert.False(PlayerCarryRules.FitsMass(settings, float.NaN));
        Assert.False(PlayerCarryRules.FitsMass(settings, -1f));
    }

    [Fact]
    public void ZoomDistanceClampsToTheBand()
    {
        var settings = new CarrySettings { MinDistanceMeters = 1f, MaxDistanceMeters = 3f, StartDistanceMeters = 2f };
        Assert.Equal(2.5f, PlayerCarryRules.ZoomDistance(settings, 2f, 0.5f));
        Assert.Equal(3f, PlayerCarryRules.ZoomDistance(settings, 2.9f, 1f));
        Assert.Equal(1f, PlayerCarryRules.ZoomDistance(settings, 1.2f, -1f));
        Assert.Equal(2f, PlayerCarryRules.ZoomDistance(settings, float.NaN, float.NaN));
    }

    [Fact]
    public void ThrowSpeedUsesConfiguredVelocity()
    {
        var settings = new CarrySettings { MaxMass = 20f, ThrowVelocityMeters = 10f };
        Assert.Equal(10f, PlayerCarryRules.ThrowSpeedFor(settings));
        var fallback = new CarrySettings { ThrowVelocityMeters = -5f };
        Assert.Equal(CarrySettings.Default.ThrowVelocityValue, PlayerCarryRules.ThrowSpeedFor(fallback));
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
        var settings = new CarrySettings { MouseRotateRadPerPixel = 0.01f, StickRotateRadPerSecond = 2f };
        var yaw = PlayerCarryRules.RotationDelta(CarryRotateAxis.Yaw, 10f, 5f, 0.5f, -0.5f, 0.1f, settings);
        Assert.Equal(0f, yaw.X);
        Assert.Equal(0.2f, yaw.Y, 5);
        Assert.Equal(0f, yaw.Z);
        var pitch = PlayerCarryRules.RotationDelta(CarryRotateAxis.Pitch, 10f, 5f, 0.5f, -0.5f, 0.1f, settings);
        Assert.Equal(-0.05f, pitch.X, 5);
        Assert.Equal(0f, pitch.Y);
        Assert.Equal(0f, pitch.Z);
        var roll = PlayerCarryRules.RotationDelta(CarryRotateAxis.Roll, 10f, 5f, 0.5f, -0.5f, 0.1f, settings);
        Assert.Equal(0f, roll.X);
        Assert.Equal(0f, roll.Y);
        Assert.Equal(-0.05f, roll.Z, 5);
    }
}
