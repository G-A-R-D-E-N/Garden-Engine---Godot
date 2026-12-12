namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using OpenCommonwealth.Core;
using Xunit;

public sealed class SeatHoldTests
{
    private static (SeatHold<string> hold, List<string> log) NewHold()
    {
        var log = new List<string>();
        var hold = new SeatHold<string> { Sat = s => log.Add("sat " + s), Left = s => log.Add("left " + s) };
        return (hold, log);
    }

    [Fact]
    public void TakingThenReleasingRaisesSatAndLeftOnce()
    {
        var (hold, log) = NewHold();

        hold.Take("chair");
        hold.Release(notify: true);
        hold.Release(notify: true);

        Assert.Equal(new[] { "sat chair", "left chair" }, log);
    }

    [Fact]
    public void ReleasingWithNothingHeldRaisesNothing()
    {
        var (hold, log) = NewHold();

        hold.Release(notify: true);

        Assert.Empty(log);
    }

    [Fact]
    public void TeardownReleaseIsSilentAndForgetsTheSeat()
    {
        var (hold, log) = NewHold();
        hold.Take("pod");

        hold.Release(notify: false);
        hold.Release(notify: true);

        Assert.Equal(new[] { "sat pod" }, log);
    }

    [Fact]
    public void TakingANewSeatLeavesTheOldOneFirst()
    {
        var (hold, log) = NewHold();

        hold.Take("chair");
        hold.Take("bench");

        Assert.Equal(new[] { "sat chair", "left chair", "sat bench" }, log);
    }
}
}
