using OpenCommonwealth;
using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PackageRefreshStateTests
{
    [Fact]
    public void RefreshTracksClockMinuteRevisionsForceAndResets()
    {
        var state = new PackageRefreshState();
        Assert.Equal(90L, PackageRefreshState.ClockMinute(1.5));
        Assert.Equal(-60L, PackageRefreshState.ClockMinute(-1.0));

        Assert.True(state.ShouldRefresh(90, 1, 2, 3));
        state.MarkRefreshed(90, 1, 2, 3);
        Assert.False(state.ShouldRefresh(90, 1, 2, 3));

        Assert.True(state.ShouldRefresh(91, 1, 2, 3));
        Assert.True(state.ShouldRefresh(90, 2, 2, 3));
        Assert.True(state.ShouldRefresh(90, 1, 3, 3));
        Assert.True(state.ShouldRefresh(90, 1, 2, 4));

        state.Force();
        Assert.True(state.ShouldRefresh(90, 1, 2, 3));
        state.MarkRefreshed(90, 1, 2, 3);
        Assert.False(state.ShouldRefresh(90, 1, 2, 3));

        state.ResetClock();
        Assert.True(state.ShouldRefresh(90, 1, 2, 3));
        state.MarkRefreshed(90, 1, 2, 3);

        state.ResetOnEnter();
        Assert.True(state.ShouldRefresh(90, 0, 0, 3));
    }

    [Fact]
    public void FailureDeduplicationAndSingleShotNoteWorkDeterministically()
    {
        var state = new PackageRefreshState();
        state.Force();
        Assert.True(state.RecordFailure(120, "InvalidOperationException: boom"));
        Assert.False(state.RecordFailure(120, "InvalidOperationException: boom"));
        Assert.True(state.RecordFailure(120, "ArgumentException: bad"));
        Assert.False(state.ShouldRefresh(120, 0, 0, 0));

        Assert.True(state.TryConsumeNote());
        Assert.False(state.TryConsumeNote());
        state.ResetNoted();
        Assert.True(state.TryConsumeNote());
    }

    [Fact]
    public void RoutineMinuteTickDistinguishesClockAdvancesFromInitialForcedAndRevisionChanges()
    {
        var state = new PackageRefreshState();
        Assert.False(state.IsRoutineMinuteTick(90, 1, 2, 3));

        state.MarkRefreshed(90, 1, 2, 3);
        Assert.False(state.IsRoutineMinuteTick(90, 1, 2, 3));
        Assert.True(state.IsRoutineMinuteTick(91, 1, 2, 3));
        Assert.False(state.IsRoutineMinuteTick(91, 2, 2, 3));
        Assert.False(state.IsRoutineMinuteTick(91, 1, 3, 3));
        Assert.False(state.IsRoutineMinuteTick(91, 1, 2, 4));

        state.Force();
        Assert.False(state.IsRoutineMinuteTick(91, 1, 2, 3));
        state.MarkRefreshed(91, 1, 2, 3);

        state.ResetClock();
        Assert.False(state.IsRoutineMinuteTick(92, 1, 2, 3));
        state.MarkRefreshed(92, 1, 2, 3);

        state.ResetOnEnter();
        Assert.False(state.IsRoutineMinuteTick(93, 0, 0, 3));

        state.MarkRefreshed(93, 0, 0, 3);
        Assert.True(state.IsRoutineMinuteTick(94, 0, 0, 3));
        Assert.True(state.RecordFailure(94, "InvalidOperationException: transient"));
        Assert.False(state.ShouldRefresh(94, 0, 0, 3));
    }

    [Fact]
    public void FrameBudgetCapsRefreshesAndTimeWhilePreservingFirstRegularAndBypass()
    {
        var budget = new PackageRefreshFrameBudget();

        Assert.True(budget.TryClaim(1, bypass: false));
        budget.RecordElapsed(1, 0.2);
        Assert.True(budget.TryClaim(1, bypass: false));
        budget.RecordElapsed(1, 0.2);
        Assert.True(budget.TryClaim(1, bypass: false));
        budget.RecordElapsed(1, 0.2);
        Assert.False(budget.TryClaim(1, bypass: false));
        Assert.True(budget.TryClaim(1, bypass: true));

        Assert.True(budget.TryClaim(2, bypass: false));
        budget.RecordElapsed(2, 1.6);
        Assert.False(budget.TryClaim(2, bypass: false));
        Assert.True(budget.TryClaim(2, bypass: true));

        Assert.True(budget.TryClaim(3, bypass: true));
        budget.RecordElapsed(3, 2.0);
        Assert.True(budget.TryClaim(3, bypass: false));
        Assert.False(budget.TryClaim(3, bypass: false));
    }

    [Fact]
    public void StationaryCadencePreservesStaggerPhaseAndEnforcesFrameBudget()
    {
        Assert.Equal(0.01, StationaryPackageCadence.AdvanceRemainder(0.11, 0.05), precision: 9);
        Assert.Equal(0.03, StationaryPackageCadence.AdvanceRemainder(0.13, 0.05), precision: 9);
        Assert.Equal(0.02, StationaryPackageCadence.AdvanceRemainder(0.02, 0.05), precision: 9);
        Assert.Equal(0.0, StationaryPackageCadence.AdvanceRemainder(0.05, 0.05), precision: 9);
        Assert.Equal(0.0, StationaryPackageCadence.AdvanceRemainder(0.15, 0.05), precision: 9);

        Assert.True(StationaryPackageCadence.WithinBudget(0, 5.0));
        Assert.True(StationaryPackageCadence.WithinBudget(1, 1.4));
        Assert.False(StationaryPackageCadence.WithinBudget(1, 1.5));

        double elapsed = 0.0;
        double phase = 0.01;
        double totalDelivered = 0.0;
        double[] frames = [0.11, 0.05, 0.02, 0.03];
        double totalInput = 0.0;
        foreach (double dt in frames)
        {
            totalInput += dt;
            elapsed += dt;
            phase += dt;
            if (StationaryPackageCadence.TryConsumeStationary(ref elapsed, ref phase, 0.05, out double step))
                totalDelivered += step;
        }
        Assert.Equal(totalInput, totalDelivered + elapsed, precision: 9);
        Assert.Equal(0.02, phase, precision: 9);
    }
}
