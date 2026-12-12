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
}
