using System.Globalization;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public class SwimSettingsTests
{
    private static SwimSettings Gmst(params (string Id, string Value)[] rows)
    {
        var byId = new System.Collections.Generic.Dictionary<string, double?>();
        foreach (var (id, value) in rows)
            byId[id] = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        return SwimSettings.Read(id => byId.GetValueOrDefault(id));
    }

    [Fact]
    public void BreathCapacityScalesWithEnduranceThroughTheMult()
    {
        var settings = Gmst((SwimSettings.BreathBaseSetting, "10"), (SwimSettings.BreathMultSetting, "0.5"));
        Assert.Equal(10, settings.BreathCapacity(0));
        Assert.Equal(15, settings.BreathCapacity(10));
        Assert.Equal(20, settings.BreathCapacity(20));
    }

    [Fact]
    public void MissingBreathBaseMeansNoBreathMeterRatherThanAnInventedDuration()
    {
        var settings = Gmst((SwimSettings.BreathMultSetting, "0.5"));
        Assert.False(settings.HasBreath);
        Assert.Equal(0, settings.BreathCapacity(10));
        var meter = new BreathMeter(settings);
        var tick = meter.Tick(1, true, 10);
        Assert.Equal(0, tick.DrowningDamage);
        Assert.False(meter.Visible);
    }

    [Fact]
    public void SwimSettingsAreReadThroughTheGmstFloatPath()
    {
        var reader = new FakeRecordReader();
        void Add(string id, string editorId, string value) =>
            reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;
        Add("000001:Test.esm", SwimSettings.BreathBaseSetting, "12");
        Add("000002:Test.esm", SwimSettings.BreathMultSetting, "0.25");
        Add("000003:Test.esm", SwimSettings.BreathDamageSetting, "3");
        Add("000004:Test.esm", SwimSettings.SubmergedDepthSetting, "70");
        Add("000005:Test.esm", SwimSettings.MoveSwimMultSetting, "0.8");
        Add("000006:Test.esm", SwimSettings.MoveSwimRunMultSetting, "1.1");
        var settings = SwimRecordSettings.ReadSwim(reader);
        Assert.Equal(12, settings.BreathBase);
        Assert.Equal(0.25, settings.BreathMult);
        Assert.Equal(3, settings.BreathDamage);
        Assert.Equal(70, settings.SubmergedDepth);
        Assert.Equal(0.8, settings.MoveSwimMult);
        Assert.Equal(1.1, settings.MoveSwimRunMult);
        Assert.Equal(1, settings.SubmergedDepthMeters(70));
    }

    [Fact]
    public void MissingGmstsDegradeToEmptySettings()
    {
        var settings = SwimRecordSettings.ReadSwim(new FakeRecordReader());
        Assert.Equal(SwimSettings.Empty, settings);
        Assert.Equal(0, settings.DrowningDamagePerSecond);
        Assert.Equal(0, settings.SwimSpeedMult(false));
    }

    [Theory]
    [InlineData("not a number")]
    [InlineData("NaN")]
    [InlineData("-5")]
    [InlineData("0")]
    public void UnreadableOrNonPositiveGmstsAreTreatedAsMissing(string raw)
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", SwimSettings.BreathBaseSetting).Scalars[GmstSettings.FloatPath] = raw;
        Assert.Equal(SwimSettings.Empty, SwimRecordSettings.ReadSwim(reader));
    }

    [Fact]
    public void SwimSpeedMultPrefersRunAndFallsBackToWalkMult()
    {
        var settings = new SwimSettings(null, null, null, null, 0.8, 1.2);
        Assert.Equal(0.8, settings.SwimSpeedMult(false));
        Assert.Equal(1.2, settings.SwimSpeedMult(true));
        var walkOnly = new SwimSettings(null, null, null, null, 0.8, null);
        Assert.Equal(0.8, walkOnly.SwimSpeedMult(true));
    }
}

public class BreathMeterTests
{
    private static BreathMeter Meter(double breathDamage = 4) =>
        new(new SwimSettings(10, 0.5, breathDamage, 70, null, null));

    [Fact]
    public void SubmergingDrainsBreathAndZeroAppliesDrowningDamagePerSecond()
    {
        var meter = Meter();
        var first = meter.Tick(3, true, 10);
        Assert.Equal(12, first.Breath);
        Assert.Equal(0, first.DrowningDamage);
        var emptied = meter.Tick(15, true, 10);
        Assert.Equal(0, emptied.Breath);
        Assert.Equal(15, meter.Capacity);
        Assert.Equal(12, emptied.DrowningDamage);
        Assert.True(meter.IsDrowning);
        var next = meter.Tick(0.5, true, 10);
        Assert.Equal(2, next.DrowningDamage);
    }

    [Fact]
    public void SurfacingRecoversBreathAtTheDrainRate()
    {
        var meter = Meter();
        meter.Tick(5, true, 10);
        Assert.Equal(10, meter.Breath);
        var surfaced = meter.Tick(2, false, 10);
        Assert.Equal(12, surfaced.Breath);
        Assert.False(meter.IsSubmerged);
    }

    [Fact]
    public void DrowningDamageFlowsIntoPlayerVitals()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        var meter = Meter(10);
        var tick = meter.Tick(100, true, 0);
        Assert.True(tick.Drowning);
        vitals.AddHealth(-tick.DrowningDamage);
        Assert.True(vitals.Health < 100);
    }

    [Fact]
    public void WaterDamageAndRadiationApplyWhileInWaterEvenAboveTheSurface()
    {
        var meter = Meter();
        var water = new WaterTypeInfo(2, 0.5, 0);
        var tick = meter.Tick(2, false, 10, water, inWater: true);
        Assert.Equal(4, tick.DrowningDamage);
        Assert.Equal(1, tick.Radiation);
        Assert.Equal(15, tick.Breath);
    }

    [Fact]
    public void MissingBreathSettingsStillApplyWaterHazardWithoutDrowning()
    {
        var meter = new BreathMeter(SwimSettings.Empty);
        var water = new WaterTypeInfo(3, 0, 0);
        var tick = meter.Tick(2, true, 10, water, inWater: true);
        Assert.Equal(6, tick.DrowningDamage);
        Assert.False(tick.Drowning);
        Assert.True(double.IsPositiveInfinity(tick.Breath));
    }

    [Fact]
    public void HeadSubmergedUsesDepthAndBuoyantRestSitsAtTheSurface()
    {
        Assert.True(SwimRules.HeadSubmerged(9, 10, 0.5));
        Assert.False(SwimRules.HeadSubmerged(9.8, 10, 0.5));
        Assert.Equal(10 - 1.71 + 0.5, SwimRules.BuoyantTargetY(10, 1.71, 0.5));
    }
}

public class WaterTypeRecordTests
{
    [Fact]
    public void WatrDamageRadiationAndFlagsAreReadFromTheRecord()
    {
        var reader = new FakeRecordReader();
        var water = reader.Add("0000AA:Test.esm", "WATR", "IrradiatedWater");
        water.Scalars[SwimRecordSettings.DamagePath] = "1.5";
        water.Scalars[SwimRecordSettings.RadiationPath] = "0.25";
        water.Scalars[SwimRecordSettings.FlagsPath] = "3";
        var info = SwimRecordSettings.Read(reader, "0000AA:Test.esm");
        Assert.Equal(new WaterTypeInfo(1.5, 0.25, 3), info);
    }

    [Fact]
    public void MissingOrNonWaterRecordDegradesToEmptyWater()
    {
        var reader = new FakeRecordReader();
        reader.Add("0000BB:Test.esm", "ACTI", "NotWater");
        Assert.Equal(WaterTypeInfo.Empty, SwimRecordSettings.Read(reader, "0000BB:Test.esm"));
        Assert.Equal(WaterTypeInfo.Empty, SwimRecordSettings.Read(reader, "0000CC:Test.esm"));
        Assert.Equal(WaterTypeInfo.Empty, SwimRecordSettings.Read(reader, null));
    }
}

public class HudBreathTests
{
    [Fact]
    public void HudShowsBreathOnlyWhileVisibleAndTracksFraction()
    {
        var hud = new HudState();
        hud.SetBreath(5, 10, true);
        Assert.True(hud.ShowBreath);
        Assert.Equal(0.5, hud.BreathFraction);
        hud.SetBreath(10, 10, false);
        Assert.False(hud.ShowBreath);
        Assert.Equal(1, hud.BreathFraction);
        hud.ClearBreath();
        Assert.False(hud.BreathVisible);
    }

    [Fact]
    public void HudIgnoresNonFiniteBreath()
    {
        var hud = new HudState();
        hud.SetBreath(double.NaN, 10, true);
        Assert.False(hud.BreathVisible);
    }
}
