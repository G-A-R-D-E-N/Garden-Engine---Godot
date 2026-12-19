using System;
using OpenCommonwealth.Core.Diagnostics;
using Xunit;

namespace OpenCommonwealth.Tests.Diagnostics;

public sealed class FrameHitchDetectorTests
{
    [Fact]
    public void IgnoresFramesAtOrBelowDefaultThreshold()
    {
        var detector = new FrameHitchDetector();

        Assert.Null(detector.CheckFrame(16.67, "PrewarSanctuary", 450));
        Assert.Null(detector.CheckFrame(100.0, "PrewarSanctuary", 450));
        Assert.Null(detector.CheckFrame(0.0, "PrewarSanctuary", 450));
        Assert.Null(detector.CheckFrame(-5.0, "PrewarSanctuary", 450));
        Assert.Null(detector.CheckFrame(double.NaN, "PrewarSanctuary", 450));
        Assert.Equal(0, detector.HitchCount);
        Assert.Equal(0.0, detector.MaxDeltaMs);
    }

    [Fact]
    public void DetectsHitchesAboveThresholdAndTracksStats()
    {
        var detector = new FrameHitchDetector();

        var first = detector.CheckFrame(142.5, "res://scenes/play/prewar_sanctuary.tscn", 1234, "PrewarSanctuary");
        Assert.NotNull(first);
        Assert.Equal(142.5, first.DeltaMs);
        Assert.Equal(100.0, first.ThresholdMs);
        Assert.Equal("res://scenes/play/prewar_sanctuary.tscn", first.SceneName);
        Assert.Equal(1234, first.ActiveNodeCount);
        Assert.Equal("PrewarSanctuary", first.ActiveNodeName);
        Assert.Equal(1, first.HitchCount);
        Assert.Equal(142.5, first.MaxDeltaMs);

        var second = detector.CheckFrame(115.0, null, -3);
        Assert.NotNull(second);
        Assert.Equal("(unknown)", second.SceneName);
        Assert.Equal(0, second.ActiveNodeCount);
        Assert.Equal(2, second.HitchCount);
        Assert.Equal(142.5, second.MaxDeltaMs);

        detector.Reset();
        Assert.Equal(0, detector.HitchCount);
        Assert.Equal(0.0, detector.MaxDeltaMs);
    }

    [Fact]
    public void SupportsCustomThresholdAndValidatesInput()
    {
        var detector = new FrameHitchDetector(50.0);
        Assert.Null(detector.CheckFrame(49.9, "MainMenu", 20));
        Assert.NotNull(detector.CheckFrame(50.1, "MainMenu", 20));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameHitchDetector(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => detector.ThresholdMs = -10.0);
    }
}
