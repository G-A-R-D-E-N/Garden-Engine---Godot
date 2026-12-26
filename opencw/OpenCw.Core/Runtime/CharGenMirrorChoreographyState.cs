using System;

namespace OpenCommonwealth.Core;

public enum SwapClipStepAction
{
    None,
    FallbackIdle,
    PostSwapIdle,
}

public sealed class CharGenMirrorChoreographyState
{
    public const float WipeTriggerSeconds = 1.5f;
    public const float WipeDurationSeconds = 1.45f;
    public const float SwapDurationSeconds = 0.6f;
    public const float SwapClipTimeoutSeconds = 12f;
    public const float PostSwapCrossfadeSeconds = 0.5f;
    public const float ExitHandoffDurationSeconds = 0.8f;
    public const float MaxDeltaSeconds = 0.05f;

    private float _swapElapsed;
    private float _swapClipElapsed;
    private bool _swapPending;
    private float _wipeElapsed;
    private float _exitElapsed;
    private float _exitDuration = ExitHandoffDurationSeconds;
    private bool _exitSwapPlaying;

    public bool MirrorHeld { get; private set; }

    public bool IsSwapping { get; private set; }

    public bool SwapClipsActive { get; private set; }

    public bool IsWiping { get; private set; }

    public bool WipeTriggered { get; set; }

    public double MirrorElapsed { get; private set; }

    public bool IsExitingMirror { get; private set; }

    public bool PlayerClipPlaying { get; set; }

    public bool StandbyPlacedByClip { get; set; }

    public bool IsActive => MirrorHeld || IsExitingMirror;

    public float SwapProgress => IsSwapping ? Math.Clamp(_swapElapsed / SwapDurationSeconds, 0f, 1f) : 0f;

    public float ExitHandoffProgress => IsExitingMirror ? Math.Clamp(_exitElapsed / _exitDuration, 0f, 1f) : 0f;

    public static float ClampDelta(double delta) =>
        double.IsFinite(delta) && delta > 0.0 ? MathF.Min((float)delta, MaxDeltaSeconds) : 0f;

    public void BeginMirrorHold()
    {
        MirrorHeld = true;
        MirrorElapsed = 0.0;
        WipeTriggered = false;
        IsWiping = false;
        _wipeElapsed = 0f;
    }

    public void BeginSexSwap()
    {
        IsSwapping = true;
        _swapElapsed = 0f;
        _swapClipElapsed = 0f;
        SwapClipsActive = false;
        _swapPending = true;
        IsWiping = false;
    }

    public void ClearSwap()
    {
        IsSwapping = false;
        _swapElapsed = 0f;
        _swapClipElapsed = 0f;
        _swapPending = false;
        SwapClipsActive = false;
    }

    public bool ConsumeSwapPending()
    {
        if (!_swapPending)
        {
            return false;
        }
        _swapPending = false;
        return true;
    }

    public bool BeginSwapClips(bool anyClipPlaying)
    {
        SwapClipsActive = anyClipPlaying;
        _swapClipElapsed = 0f;
        return !anyClipPlaying;
    }

    public void BeginMirrorExit()
    {
        IsExitingMirror = true;
        _exitElapsed = 0f;
        IsSwapping = false;
        _swapPending = false;
        SwapClipsActive = false;
        IsWiping = false;
    }

    public void SetExitDuration(float durationSeconds, bool isExitSwap)
    {
        _exitDuration = float.IsFinite(durationSeconds) && durationSeconds > 0f ? durationSeconds : ExitHandoffDurationSeconds;
        _exitSwapPlaying = isExitSwap;
    }

    public bool AdvanceExit(float dt)
    {
        if (float.IsFinite(dt) && dt > 0f)
            _exitElapsed = MathF.Min(_exitDuration, _exitElapsed + dt);
        return _exitElapsed >= _exitDuration;
    }

    public void FinishExit()
    {
        IsExitingMirror = false;
    }

    public bool ConsumeExitSwapPlaying()
    {
        if (!_exitSwapPlaying)
        {
            return false;
        }
        _exitSwapPlaying = false;
        return true;
    }

    public bool AdvanceMirrorClock(float dt, bool loadingOverlayVisible)
    {
        if (loadingOverlayVisible || !float.IsFinite(dt) || dt <= 0f)
        {
            return false;
        }
        MirrorElapsed += dt;
        return true;
    }

    public bool TryTriggerWipe(bool playerIsFemale, out bool shouldStartMaleWipe)
    {
        shouldStartMaleWipe = false;
        if (WipeTriggered || MirrorElapsed < WipeTriggerSeconds)
        {
            return false;
        }
        WipeTriggered = true;
        IsWiping = true;
        _wipeElapsed = 0f;
        shouldStartMaleWipe = !SwapClipsActive && !playerIsFemale;
        return true;
    }

    public bool StepWipe(float dt, bool clipStillRunning, bool playerIsFemale)
    {
        if (!IsWiping)
        {
            return false;
        }
        if (float.IsFinite(dt) && dt > 0f)
            _wipeElapsed += dt;
        if (_wipeElapsed < WipeDurationSeconds || clipStillRunning)
        {
            return false;
        }
        IsWiping = false;
        return !SwapClipsActive && !playerIsFemale;
    }

    public void StepSwapBlend(float dt)
    {
        if (!IsSwapping || !float.IsFinite(dt) || dt <= 0f)
        {
            return;
        }
        _swapElapsed = MathF.Min(SwapDurationSeconds, _swapElapsed + dt);
        if (_swapElapsed >= SwapDurationSeconds)
        {
            IsSwapping = false;
        }
    }

    public SwapClipStepAction StepSwapClips(float dt, Func<bool> clipsStillRunning)
    {
        if (_swapPending && !IsSwapping)
        {
            _swapPending = false;
            return SwapClipStepAction.FallbackIdle;
        }
        if (!SwapClipsActive)
        {
            return SwapClipStepAction.None;
        }
        if (float.IsFinite(dt) && dt > 0f)
            _swapClipElapsed += dt;
        if (clipsStillRunning() && _swapClipElapsed < SwapClipTimeoutSeconds)
        {
            return SwapClipStepAction.None;
        }
        SwapClipsActive = false;
        return SwapClipStepAction.PostSwapIdle;
    }

    public bool ShouldShowFemaleSpouse(bool playerIsFemale) =>
        !playerIsFemale && (WipeTriggered || IsSwapping || _swapPending || SwapClipsActive);

    public static bool ShouldRestoreMaleSpouseHome(bool playerIsFemale) => !playerIsFemale;

    public void Release()
    {
        MirrorHeld = false;
        IsSwapping = false;
        _swapPending = false;
        SwapClipsActive = false;
        IsWiping = false;
        WipeTriggered = false;
        IsExitingMirror = false;
        _exitSwapPlaying = false;
        _exitDuration = ExitHandoffDurationSeconds;
        _exitElapsed = 0f;
        _swapElapsed = 0f;
        _swapClipElapsed = 0f;
        _wipeElapsed = 0f;
        PlayerClipPlaying = false;
        MirrorElapsed = 0.0;
    }
}
