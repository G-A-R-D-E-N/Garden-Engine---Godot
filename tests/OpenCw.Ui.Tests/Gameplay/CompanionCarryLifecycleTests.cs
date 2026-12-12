using System.Numerics;
using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CompanionCarryLifecycleTests
{
    [Fact]
    public void EnterExitAndPredeleteResetStateAndAvoidDuplicateReleases()
    {
        var lifecycle = new CompanionFollowerLifecycle();

        Assert.False(lifecycle.EnterTree(false));
        Assert.True(lifecycle.EnterTree(true));
        Assert.Equal(FollowMemory.None, lifecycle.Memory);
        Assert.True(lifecycle.CanRetry);

        Assert.Equal(
            CompanionProcessAction.StepFollow,
            lifecycle.BeginProcess(true, true, "0001D162:Fallout4.esm", "0001D162:Fallout4.esm", false, 0.25f));
        lifecycle.RecordBackoff(1.0f);
        Assert.False(lifecycle.CanRetry);

        lifecycle.ExitTree();
        Assert.Equal(
            CompanionProcessAction.Skip,
            lifecycle.BeginProcess(true, true, null, "0001D162:Fallout4.esm", false, 0.1f));

        Assert.True(lifecycle.EnterTree(true));
        Assert.True(lifecycle.CanRetry);

        Assert.Equal(
            CompanionProcessAction.StepFollow,
            lifecycle.BeginProcess(true, true, "0001D162:Fallout4.esm", "0001D162:Fallout4.esm", false, 0.1f));
        lifecycle.Predelete();
        Assert.Equal(
            CompanionProcessAction.Skip,
            lifecycle.BeginProcess(true, true, "other", "0001D162:Fallout4.esm", false, 0.1f));
    }

    [Fact]
    public void BeginProcessGuardsInvalidPuppetMissingActorInactiveTransitionAndSceneBound()
    {
        var lifecycle = new CompanionFollowerLifecycle();
        lifecycle.EnterTree(true);

        Assert.Equal(
            CompanionProcessAction.Skip,
            lifecycle.BeginProcess(false, true, "ref", "ref", false, 0.5f));
        Assert.Equal(
            CompanionProcessAction.Skip,
            lifecycle.BeginProcess(true, false, "ref", "ref", false, 0.5f));
        Assert.Equal(0f, lifecycle.Clock, 5);

        Assert.Equal(
            CompanionProcessAction.StepFollow,
            lifecycle.BeginProcess(true, true, "ref", "ref", false, 0.5f));
        Assert.Equal(0.5f, lifecycle.Clock, 5);

        Assert.Equal(
            CompanionProcessAction.YieldSceneBound,
            lifecycle.BeginProcess(true, true, "ref", "ref", true, 0.5f));
        Assert.Equal(0.5f, lifecycle.Clock, 5);

        Assert.Equal(
            CompanionProcessAction.ReleaseInactive,
            lifecycle.BeginProcess(true, true, null, "ref", false, 0.5f));
        Assert.Equal(
            CompanionProcessAction.Skip,
            lifecycle.BeginProcess(true, true, null, "ref", false, 0.5f));
    }

    [Fact]
    public void GoDispatchAndBackoffThrottleIdenticalGoalsAndRegaitHold()
    {
        var lifecycle = new CompanionFollowerLifecycle();
        lifecycle.EnterTree(true);
        lifecycle.BeginProcess(true, true, "ref", "ref", false, 1.0f);

        var goalMemory = new FollowMemory(true, new Vector3(10f, 0f, 5f), Vector3.Zero, 1.0f);
        var walkStep = new FollowStep(FollowAction.GoTo, FollowGait.Walk, goalMemory);
        var runStep = new FollowStep(FollowAction.GoTo, FollowGait.Run, goalMemory);

        Assert.True(lifecycle.ShouldDispatchGo(walkStep, 1.0f));
        lifecycle.RecordGoDispatched(walkStep);
        Assert.Equal(goalMemory, lifecycle.Memory);
        Assert.False(lifecycle.ShouldDispatchGo(walkStep, 1.0f));
        Assert.False(lifecycle.ShouldDispatchGo(runStep, 1.0f));

        lifecycle.BeginProcess(true, true, "ref", "ref", false, 1.1f);
        Assert.True(lifecycle.ShouldDispatchGo(runStep, 1.0f));
        lifecycle.RecordGoDispatched(runStep);

        lifecycle.RecordBackoff(1.0f);
        Assert.Equal(FollowMemory.None, lifecycle.Memory);
        Assert.False(lifecycle.CanRetry);

        lifecycle.BeginProcess(true, true, "ref", "ref", false, 1.0f);
        Assert.True(lifecycle.CanRetry);

        lifecycle.SetMemory(goalMemory);
        Assert.Equal(goalMemory, lifecycle.Memory);
        lifecycle.ClearMemory();
        Assert.Equal(FollowMemory.None, lifecycle.Memory);
    }
}
