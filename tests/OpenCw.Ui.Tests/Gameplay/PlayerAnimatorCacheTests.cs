using OpenCommonwealth;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PlayerAnimatorCacheTests
{
    [Fact]
    public void InitialCooldownMatchesPositiveIntervalAndRejectsInvalidIntervals()
    {
        Assert.Equal(5.0, PlayerFallbackRetryPolicy.InitialCooldown(5.0));
        Assert.Equal(0.0, PlayerFallbackRetryPolicy.InitialCooldown(0.0));
        Assert.Equal(0.0, PlayerFallbackRetryPolicy.InitialCooldown(-2.5));
        Assert.Equal(0.0, PlayerFallbackRetryPolicy.InitialCooldown(double.NaN));
        Assert.Equal(0.0, PlayerFallbackRetryPolicy.InitialCooldown(double.PositiveInfinity));
    }

    [Fact]
    public void AdvanceCooldownSkipsInitialTickAndFiresOnlyAfterIntervalElapses()
    {
        double remaining = PlayerFallbackRetryPolicy.InitialCooldown(5.0);

        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, 1.0 / 60.0, 5.0));
        Assert.True(remaining > 4.9);

        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, 4.0, 5.0));
        Assert.True(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, 1.0, 5.0));
        Assert.Equal(5.0, remaining);

        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, 0.5, 5.0));
    }

    [Fact]
    public void AdvanceCooldownIgnoresInvalidDeltasAndRecoversNonFiniteState()
    {
        double remaining = 3.0;
        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, 0.0, 5.0));
        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, -1.0, 5.0));
        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, double.NaN, 5.0));
        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref remaining, double.PositiveInfinity, 5.0));
        Assert.Equal(3.0, remaining);

        double corrupted = double.NaN;
        Assert.False(PlayerFallbackRetryPolicy.AdvanceCooldown(ref corrupted, 1.0, 5.0));
        Assert.Equal(4.0, corrupted);
    }

    [Theory]
    [InlineData(false, PlayerClipLoadMode.UseResourceCache)]
    [InlineData(true, PlayerClipLoadMode.ReplaceResourceCache)]
    public void ResolveLoadModeReusesCacheNormallyAndReplacesOnlyOnForcedReload(bool forceReload, PlayerClipLoadMode expected)
    {
        Assert.Equal(expected, PlayerClipCachePolicy.ResolveLoadMode(forceReload));
    }

    [Fact]
    public void IsMissingDiskFileShortCircuitsUserAndAbsolutePathsButPreservesPackedResPaths()
    {
        Assert.True(PlayerClipCachePolicy.IsMissingDiskFile("user://cache/Idle.res", 0UL, 0UL));
        Assert.True(PlayerClipCachePolicy.IsMissingDiskFile("E:/cache/Idle.res", 0UL, 0UL));
        Assert.False(PlayerClipCachePolicy.IsMissingDiskFile("user://cache/Idle.res", 123UL, 0UL));
        Assert.False(PlayerClipCachePolicy.IsMissingDiskFile("user://cache/Idle.res", 0UL, 64UL));
        Assert.False(PlayerClipCachePolicy.IsMissingDiskFile("res://Converted/Idle.res", 0UL, 0UL));
        Assert.False(PlayerClipCachePolicy.IsMissingDiskFile("", 0UL, 0UL));
    }

    [Fact]
    public void SessionCacheNormalizesSlashesAndCaseForClipsAndResolvedPaths()
    {
        var cache = new PlayerClipSessionCache<string>(maxClips: 8, maxResolvedPaths: 8);
        cache.StoreResolvedPath("user://Cache\\H2H\\Idle.res", "user://cache/h2h/Idle.res");
        cache.StoreClip("user://cache\\h2h\\Idle.res", "idle_clip");

        Assert.True(cache.TryGetResolvedPath("USER://cache/h2h/idle.res", out string? resolved));
        Assert.Equal("user://cache/h2h/Idle.res", resolved);
        Assert.True(cache.TryGetClip("USER://CACHE/H2H/IDLE.RES", out string? clip));
        Assert.Equal("idle_clip", clip);
    }

    [Fact]
    public void SessionCacheEnforcesFifoBoundsWithoutEvictingRestoredEntries()
    {
        var cache = new PlayerClipSessionCache<string>(maxClips: 2, maxResolvedPaths: 2);
        cache.StoreClip("user://a.res", "clip_a");
        cache.StoreClip("user://b.res", "clip_b");
        cache.StoreClip("user://a.res", "clip_a_updated");
        cache.StoreClip("user://c.res", "clip_c");

        Assert.Equal(2, cache.ClipCount);
        Assert.False(cache.TryGetClip("user://b.res", out _));
        Assert.True(cache.TryGetClip("user://a.res", out string? clipA));
        Assert.Equal("clip_a_updated", clipA);
        Assert.True(cache.TryGetClip("user://c.res", out string? clipC));
        Assert.Equal("clip_c", clipC);
    }

    [Fact]
    public void InvalidatePathRemovesRawMappingAndMappedClipCleanly()
    {
        var cache = new PlayerClipSessionCache<string>(maxClips: 4, maxResolvedPaths: 4);
        cache.StoreResolvedPath("user://raw/Idle.res", "user://disk/Idle.res");
        cache.StoreClip("user://disk/Idle.res", "clip_v1");

        cache.InvalidatePath("user://raw/Idle.res");

        Assert.False(cache.TryGetResolvedPath("user://raw/Idle.res", out _));
        Assert.False(cache.TryGetClip("user://disk/Idle.res", out _));

        cache.StoreClip("user://disk/Idle.res", "clip_v2");
        cache.StoreClip("user://disk/Walk.res", "walk");
        cache.StoreClip("user://disk/Run.res", "run");
        cache.StoreClip("user://disk/Sprint.res", "sprint");
        Assert.True(cache.TryGetClip("user://disk/Idle.res", out string? reloaded));
        Assert.Equal("clip_v2", reloaded);

        cache.Clear();
        Assert.Equal(0, cache.ClipCount);
        Assert.Equal(0, cache.ResolvedPathCount);
    }
}

public sealed class PlayerAnimatorLocomotionRulesTests
{
    [Fact]
    public void JumpSelectionUsesInPlaceBelowThresholdAndRunAtOrAbove()
    {
        var still = PlayerLocomotionBlendState.SelectJumpClips(0.49f);
        Assert.True(still.InPlace);
        Assert.Equal("JumpInPlace", still.JumpClip);
        Assert.Equal("JumpInPlaceFall", still.FallClip);
        Assert.Equal("JumpInPlaceLand", still.LandClip);

        var running = PlayerLocomotionBlendState.SelectJumpClips(0.5f);
        Assert.False(running.InPlace);
        Assert.Equal("JumpRun", running.JumpClip);
        Assert.Equal("JumpRunFall", running.FallClip);
        Assert.Equal("JumpRunLand", running.LandClip);

        var nan = PlayerLocomotionBlendState.SelectJumpClips(float.NaN);
        Assert.False(nan.InPlace);
    }

    [Fact]
    public void LocomotionBlendStateTracksPlanarBlendGaitSprintSneakAndLanding()
    {
        var state = new PlayerLocomotionBlendState();
        var moving = new PlayerLocomotionInput(3f, 4f, 0.5f, Grounded: true, IsWalking: false, IsSprinting: true, SneakTarget: 0.75f);
        Assert.False(state.Step(dt: 10f, blendSharpness: 10f, airDelay: 0.15f, landAfterAirTime: 0.3f, moving));
        Assert.Equal(0.3f, state.BlendX, 4);
        Assert.Equal(0.4f, state.BlendY, 4);
        Assert.Equal(1f, state.Gait, 4);
        Assert.Equal(1f, state.Sprint, 4);
        Assert.Equal(0.75f, state.Sneak, 4);
        Assert.Equal(0f, state.Air, 4);

        var tiny = new PlayerLocomotionInput(0.005f, 0f, 1f, Grounded: false, IsWalking: true, IsSprinting: false, SneakTarget: 0f);
        state.MarkJumpAir(0.15f);
        Assert.False(state.Step(dt: 0.2f, blendSharpness: 10f, airDelay: 0.15f, landAfterAirTime: 0.3f, tiny));
        Assert.True(state.Air > 0f);

        var landed = new PlayerLocomotionInput(0f, 0f, 0f, Grounded: true, IsWalking: true, IsSprinting: false, SneakTarget: 0f);
        Assert.True(state.Step(dt: 0.016f, blendSharpness: 10f, airDelay: 0.15f, landAfterAirTime: 0.3f, landed));
        Assert.False(state.Step(dt: 0.016f, blendSharpness: 10f, airDelay: 0.15f, landAfterAirTime: 0.3f, landed));
    }

    [Fact]
    public void FacingTrackerCoversHoldStartTurnMoveTowardFadeOutAndReset()
    {
        var config = new PlayerFacingConfig(MathF.PI / 3.0, 12f);
        var tracker = new PlayerFacingTracker();
        tracker.Initialize(0.0);

        var hold = tracker.Step(new PlayerFacingInput(0.2, 0.1f, true, 0f, "ThirdPerson", false), config);
        Assert.Equal(PlayerFacingAction.Hold, hold.Action);
        Assert.Equal(-0.2, tracker.Lag, 4);

        var startLeft90 = tracker.Step(new PlayerFacingInput(1.5, 0.1f, true, 0f, "ThirdPerson", false), config);
        Assert.Equal(PlayerFacingAction.StartTurn, startLeft90.Action);
        Assert.Equal("RelaxedTurnInPlaceLeft90_NonLooping", startLeft90.TurnClipName);

        tracker.BeginTurn(1.0f);
        double lagBefore = tracker.Lag;
        var moveToward = tracker.Step(new PlayerFacingInput(1.5, 0.2f, true, 0f, "ThirdPerson", true), config);
        Assert.Equal(PlayerFacingAction.MoveToward, moveToward.Action);
        Assert.True(Math.Abs(tracker.Lag) < Math.Abs(lagBefore));

        var fadeOut = tracker.Step(new PlayerFacingInput(1.5, 0.1f, true, 1.5f, "ThirdPerson", true), config);
        Assert.Equal(PlayerFacingAction.FadeOutAndLerp, fadeOut.Action);

        tracker.Reset(0.0);
        Assert.Equal(0.0, tracker.Lag);

        var startRight180 = tracker.Step(new PlayerFacingInput(-2.8, 0.1f, true, 0f, "ThirdPerson", false), config);
        Assert.Equal(PlayerFacingAction.StartTurn, startRight180.Action);
        Assert.Equal("RelaxedTurnInPlaceRight180_NonLooping", startRight180.TurnClipName);

        var firstPerson = tracker.Step(new PlayerFacingInput(-2.8, 0.1f, true, 0f, PlayerFacingTracker.FirstPersonCameraName, false), config);
        Assert.Equal(PlayerFacingAction.FadeOutAndLerp, firstPerson.Action);
    }
}
