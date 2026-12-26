using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

public sealed class CharGenMirrorChoreographyStateTests
{
    [Fact]
    public void Mirror_clock_wipe_trigger_and_completion_respect_overlay_and_clips()
    {
        var state = new CharGenMirrorChoreographyState();
        Assert.Equal(0f, CharGenMirrorChoreographyState.ClampDelta(double.NaN));
        Assert.Equal(0f, CharGenMirrorChoreographyState.ClampDelta(-0.1));
        Assert.Equal(0.05f, CharGenMirrorChoreographyState.ClampDelta(0.5), 4);

        state.BeginMirrorHold();
        Assert.True(state.MirrorHeld);
        Assert.True(state.IsActive);
        Assert.False(state.ShouldShowFemaleSpouse(playerIsFemale: false));

        Assert.False(state.AdvanceMirrorClock(0.5f, loadingOverlayVisible: true));
        Assert.Equal(0.0, state.MirrorElapsed, 4);
        Assert.True(state.AdvanceMirrorClock(1.0f, loadingOverlayVisible: false));
        Assert.False(state.TryTriggerWipe(playerIsFemale: false, out _));

        Assert.True(state.AdvanceMirrorClock(0.5f, loadingOverlayVisible: false));
        Assert.True(state.TryTriggerWipe(playerIsFemale: false, out bool startMaleWipe));
        Assert.True(startMaleWipe);
        Assert.True(state.WipeTriggered);
        Assert.True(state.IsWiping);
        Assert.True(state.ShouldShowFemaleSpouse(playerIsFemale: false));
        Assert.False(state.ShouldShowFemaleSpouse(playerIsFemale: true));

        Assert.False(state.StepWipe(1.5f, clipStillRunning: true, playerIsFemale: false));
        Assert.True(state.IsWiping);
        Assert.True(state.StepWipe(0.1f, clipStillRunning: false, playerIsFemale: false));
        Assert.False(state.IsWiping);
    }

    [Fact]
    public void Sex_swap_timeout_exit_handoff_and_release_transition_cleanly()
    {
        var state = new CharGenMirrorChoreographyState();
        state.BeginMirrorHold();
        state.BeginSexSwap();
        Assert.True(state.IsSwapping);
        Assert.True(state.ShouldShowFemaleSpouse(playerIsFemale: false));

        state.StepSwapBlend(0.3f);
        Assert.Equal(0.5f, state.SwapProgress, 3);
        Assert.True(state.ConsumeSwapPending());
        Assert.False(state.ConsumeSwapPending());

        Assert.False(state.BeginSwapClips(anyClipPlaying: true));
        Assert.True(state.SwapClipsActive);
        Assert.Equal(SwapClipStepAction.None, state.StepSwapClips(5f, () => true));
        Assert.Equal(SwapClipStepAction.PostSwapIdle, state.StepSwapClips(7f, () => true));
        Assert.False(state.SwapClipsActive);

        state.BeginSexSwap();
        state.StepSwapBlend(0.6f);
        Assert.False(state.IsSwapping);
        Assert.Equal(SwapClipStepAction.FallbackIdle, state.StepSwapClips(0.01f, () => false));

        state.BeginMirrorExit();
        state.SetExitDuration(1.0f, isExitSwap: true);
        Assert.True(state.IsExitingMirror);
        Assert.False(state.AdvanceExit(0.4f));
        Assert.Equal(0.4f, state.ExitHandoffProgress, 3);
        Assert.True(state.AdvanceExit(0.6f));
        Assert.True(state.ConsumeExitSwapPlaying());
        Assert.False(state.ConsumeExitSwapPlaying());
        state.FinishExit();
        Assert.False(state.IsExitingMirror);

        state.Release();
        Assert.False(state.IsActive);
        Assert.False(state.WipeTriggered);
        Assert.Equal(0.0, state.MirrorElapsed, 4);
        Assert.True(CharGenMirrorChoreographyState.ShouldRestoreMaleSpouseHome(playerIsFemale: false));
        Assert.False(CharGenMirrorChoreographyState.ShouldRestoreMaleSpouseHome(playerIsFemale: true));
    }
}
