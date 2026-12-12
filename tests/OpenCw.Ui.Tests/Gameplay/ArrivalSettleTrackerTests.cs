using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class ArrivalSettleTrackerTests
{
    [Fact]
    public void BeginAndStepSettleDueCountDownSettleFramesThenResolveOnResidentGround()
    {
        var tracker = new ArrivalSettleTracker();
        Assert.False(tracker.Settling);

        tracker.Begin();
        Assert.True(tracker.Settling);
        Assert.False(tracker.StepSettleDue());
        Assert.False(tracker.StepSettleDue());
        Assert.True(tracker.StepSettleDue());
        Assert.False(tracker.Settling);

        Assert.False(tracker.TryResolve(resident: false, hasGround: false, out var waitDecision, out int waited));
        Assert.Equal(ArrivalDecision.Wait, waitDecision);
        Assert.Equal(1, waited);
        Assert.True(tracker.Settling);
        Assert.True(tracker.StepSettleDue());

        Assert.True(tracker.TryResolve(resident: true, hasGround: true, out var placeDecision, out int resolvedWaited));
        Assert.Equal(ArrivalDecision.Place, placeDecision);
        Assert.Equal(1, resolvedWaited);

        Assert.True(tracker.TryResolve(resident: true, hasGround: true, out var nextPlace, out int nextWaited));
        Assert.Equal(ArrivalDecision.Place, nextPlace);
        Assert.Equal(0, nextWaited);
    }

    [Fact]
    public void RetryArmsOneSettleFrameAndTimeoutGivesUp()
    {
        var tracker = new ArrivalSettleTracker();
        tracker.Retry();
        Assert.True(tracker.Settling);
        Assert.True(tracker.StepSettleDue());
        Assert.False(tracker.Settling);

        for (int i = 0; i < ArrivalSettleTracker.ArrivalMaxFrames; i++)
        {
            Assert.False(tracker.TryResolve(resident: true, hasGround: false, out var decision, out _));
            Assert.Equal(ArrivalDecision.Wait, decision);
        }

        Assert.True(tracker.TryResolve(resident: true, hasGround: false, out var finalDecision, out int finalWaited));
        Assert.Equal(ArrivalDecision.GiveUp, finalDecision);
        Assert.Equal(ArrivalSettleTracker.ArrivalMaxFrames, finalWaited);
    }
}
