using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Physics;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class TickStepClamperTests
{
    private static TickStepConfig BinaryConfig() => new(0.125, 0.0625, 0.25, 3);

    [Fact]
    public void ClampPassesThroughNormalDelta()
    {
        var clamper = new TickStepClamper();
        Assert.True(clamper.TryClamp(1.0 / 60.0, out double clamped));
        Assert.Equal(1.0 / 60.0, clamped, precision: 12);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.016)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ClampRejectsZeroNegativeAndNonFinite(double delta)
    {
        var clamper = new TickStepClamper();
        Assert.False(clamper.TryClamp(delta, out double clamped));
        Assert.Equal(0.0, clamped);
        Assert.Equal(0.0, clamper.Clamp(delta));
    }

    [Fact]
    public void HitchSpikeIsClampedToMaxFrameDelta()
    {
        var clamper = new TickStepClamper { Config = BinaryConfig() };
        Assert.True(clamper.TryClamp(2.0, out double clamped));
        Assert.Equal(0.125, clamped);
        var frame = clamper.AdvanceFrame(5.0);
        Assert.Equal(0.125, frame.ClampedDelta);
        Assert.False(frame.Rejected);
        Assert.Equal(2, frame.SubSteps);
        Assert.Equal(0.0, frame.Remainder);
        Assert.Equal(0.0, frame.Discarded);
    }

    [Fact]
    public void HighFramerateAccumulatesSubSteps()
    {
        var clamper = new TickStepClamper { Config = BinaryConfig() };
        var first = clamper.AdvanceFrame(0.03125);
        Assert.Equal(0, first.SubSteps);
        Assert.Equal(0.03125, first.Remainder);
        var second = clamper.AdvanceFrame(0.03125);
        Assert.Equal(1, second.SubSteps);
        Assert.Equal(0.0625, second.Step);
        Assert.Equal(0.0, second.Remainder);
    }

    [Fact]
    public void LowFramerateSubStepsWithoutTunneling()
    {
        var clamper = new TickStepClamper { Config = BinaryConfig() };
        var frame = clamper.AdvanceFrame(0.125);
        Assert.Equal(2, frame.SubSteps);
        Assert.Equal(0.0625, frame.Step);
        Assert.Equal(0.125, frame.SubSteps * frame.Step);
        Assert.All(
            new[] { frame.Step },
            step => Assert.InRange(step, 0.0, BinaryConfig().MaxFrameDelta));
    }

    [Fact]
    public void AccumulatorConservationHoldsWithoutDiscard()
    {
        var clamper = new TickStepClamper { Config = BinaryConfig() };
        double input = 0.0;
        double consumed = 0.0;
        for (int i = 0; i < 16; i++)
        {
            double delta = i % 3 == 0 ? 0.03125 : 0.0625;
            input += delta;
            var steps = clamper.Advance(delta);
            consumed += steps.Total;
            Assert.Equal(0.0, steps.Discarded);
            Assert.True(steps.Remainder >= 0.0 && steps.Remainder < 0.0625);
        }
        Assert.Equal(input, consumed + clamper.Accumulator, precision: 12);
    }

    [Fact]
    public void MaxSubStepsCapsAndDiscardsExcess()
    {
        var clamper = new TickStepClamper { Config = BinaryConfig() };
        clamper.Seed(0.25);
        var steps = clamper.Advance(0.125);
        Assert.Equal(3, steps.Count);
        Assert.Equal(0.0625, steps.Remainder);
        Assert.True(steps.Discarded > 0.0);
        Assert.Equal(0.375, steps.Total + steps.Discarded + steps.Remainder, precision: 12);
        Assert.True(clamper.Accumulator <= BinaryConfig().MaxAccumulator);
    }

    [Fact]
    public void AdvanceFrameRejectsBadDeltaAndPreservesAccumulator()
    {
        var clamper = new TickStepClamper { Config = BinaryConfig() };
        clamper.AdvanceFrame(0.03125);
        var rejected = clamper.AdvanceFrame(double.NaN);
        Assert.True(rejected.Rejected);
        Assert.Equal(0, rejected.SubSteps);
        Assert.Equal(0.03125, rejected.Remainder);
        Assert.Equal(0.03125, clamper.Accumulator);
        var zero = clamper.AdvanceFrame(0.0);
        Assert.True(zero.Rejected);
        var negative = clamper.AdvanceFrame(-0.01);
        Assert.True(negative.Rejected);
        Assert.Equal(0.03125, clamper.Accumulator);
    }

    [Fact]
    public void AdvanceInterfaceMatchesConcreteClamper()
    {
        ITickStepService service = new TickStepClamper { Config = BinaryConfig() };
        Assert.True(service.TryClamp(0.05, out double clamped));
        Assert.Equal(0.05, clamped);
        var steps = service.Advance(0.0625);
        Assert.Equal(1, steps.Count);
        Assert.Equal(0.0625, steps.Total);
        var split = service.Split(3);
        Assert.Equal(3, split.Count);
        Assert.Equal(BinaryConfig().FixedStep, split.Step);
    }

    [Fact]
    public void ConfigFromSettingsReadsProjectKeysAndFallsBack()
    {
        var settings = new Dictionary<string, double>
        {
            [TickStepConfig.MaxFrameDeltaSetting] = 0.05,
            [TickStepConfig.FixedStepSetting] = 0.01,
            [TickStepConfig.MaxAccumulatorSetting] = 0.04,
            [TickStepConfig.MaxSubStepsSetting] = 4.0,
        };
        var config = TickStepConfig.FromSettings(settings);
        Assert.Equal(0.05, config.MaxFrameDelta);
        Assert.Equal(0.01, config.FixedStep);
        Assert.Equal(0.05, config.MaxAccumulator);
        Assert.Equal(4, config.MaxSubSteps);
        var fallback = TickStepConfig.FromSettings(new Dictionary<string, double>
        {
            [TickStepConfig.MaxFrameDeltaSetting] = double.NaN,
            [TickStepConfig.FixedStepSetting] = -1.0,
        });
        Assert.Equal(TickStepConfig.DefaultMaxFrameDelta, fallback.MaxFrameDelta);
        Assert.Equal(TickStepConfig.DefaultFixedStep, fallback.FixedStep);
    }

    [Fact]
    public void SanitizedConfigRepairsInvalidValues()
    {
        var config = new TickStepConfig(double.NaN, 0.0, -1.0, 0).Sanitized();
        Assert.Equal(TickStepConfig.Default, config);
        var raised = new TickStepConfig(0.2, 0.01, 0.1, 2).Sanitized();
        Assert.Equal(0.2, raised.MaxAccumulator);
    }

    [Fact]
    public void DefaultConfigMatchesProjectTickSettings()
    {
        var clamper = new TickStepClamper();
        Assert.Equal(TickStepConfig.Default, clamper.Config);
        Assert.Equal(0.1, clamper.Config.MaxFrameDelta);
        Assert.Equal(1.0 / 60.0, clamper.Config.FixedStep);
        Assert.Equal(0.25, clamper.Config.MaxAccumulator);
        Assert.Equal(5, clamper.Config.MaxSubSteps);
    }

    [Fact]
    public void ConfigSetterClampsAccumulatorAndResets()
    {
        var clamper = new TickStepClamper { Config = BinaryConfig() };
        clamper.Seed(0.2);
        clamper.Config = new TickStepConfig(0.125, 0.0625, 0.1, 3);
        Assert.True(clamper.Accumulator <= 0.125);
        clamper.Reset();
        Assert.Equal(0.0, clamper.Accumulator);
    }
}
