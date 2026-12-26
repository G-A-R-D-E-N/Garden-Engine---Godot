using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Interaction;

public enum PowerArmorExitPhase
{
    Idle = 0,
    OpeningHatch = 1,
    SteppingOut = 2,
    ClosingHatch = 3,
    Completed = 4,
    Cancelled = 5,
}

public sealed class PowerArmorExitState
{
    public const float MinDurationSeconds = 0.05f;
    public const float DefaultBlendIntoPovSeconds = 0.75f;
    private const float OpeningHatchEndFraction = 0.25f;
    private const float SteppingOutEndFraction = 0.80f;

    private Vector3[] _rootMotionCurve = [];
    private Vector3 _exitOffset;

    public PowerArmorExitPhase Phase { get; private set; } = PowerArmorExitPhase.Idle;
    public float Duration { get; private set; }
    public float Elapsed { get; private set; }
    public bool HasRootMotion { get; private set; }
    public bool IsActive => Phase is PowerArmorExitPhase.OpeningHatch or PowerArmorExitPhase.SteppingOut or PowerArmorExitPhase.ClosingHatch;

    public float Progress => Duration > 0f ? Math.Clamp(Elapsed / Duration, 0f, 1f) : 0f;

    public bool Begin(float frameClipLength, float playerClipLength, Vector3 exitOffset = default, Vector3[]? rootMotionCurve = null)
    {
        if (IsActive) return false;
        float duration = MathF.Max(MathF.Max(0f, frameClipLength), MathF.Max(0f, playerClipLength));
        if (!float.IsFinite(duration) || duration <= MinDurationSeconds)
        {
            Reset();
            return false;
        }

        Duration = duration;
        Elapsed = 0f;
        _exitOffset = exitOffset;
        if (rootMotionCurve is { Length: > 0 })
        {
            _rootMotionCurve = (Vector3[])rootMotionCurve.Clone();
            HasRootMotion = true;
        }
        else
        {
            _rootMotionCurve = [];
            HasRootMotion = exitOffset.LengthSquared() > 1e-8f;
        }
        Phase = PowerArmorExitPhase.OpeningHatch;
        return true;
    }

    public bool Step(float deltaSeconds, bool clipDone = false)
    {
        if (!IsActive) return false;
        float dt = float.IsFinite(deltaSeconds) && deltaSeconds > 0f ? deltaSeconds : 0f;
        Elapsed = Math.Clamp(Elapsed + dt, 0f, Duration);
        float progress = Progress;

        if (clipDone || Elapsed >= Duration - 0.01f)
        {
            Phase = PowerArmorExitPhase.Completed;
            Elapsed = Duration;
            return true;
        }

        if (progress < OpeningHatchEndFraction)
            Phase = PowerArmorExitPhase.OpeningHatch;
        else if (progress < SteppingOutEndFraction)
            Phase = PowerArmorExitPhase.SteppingOut;
        else
            Phase = PowerArmorExitPhase.ClosingHatch;

        return false;
    }

    public bool Cancel()
    {
        if (!IsActive) return false;
        Phase = PowerArmorExitPhase.Cancelled;
        Elapsed = 0f;
        return true;
    }

    public void Reset()
    {
        Phase = PowerArmorExitPhase.Idle;
        Duration = 0f;
        Elapsed = 0f;
        _exitOffset = Vector3.Zero;
        _rootMotionCurve = [];
        HasRootMotion = false;
    }

    public Vector3 SampleRootMotion(float elapsed)
    {
        if (Duration <= 0f) return Vector3.Zero;
        float t = Math.Clamp(elapsed / Duration, 0f, 1f);
        if (_rootMotionCurve.Length > 0)
        {
            int count = _rootMotionCurve.Length;
            if (count == 1) return _rootMotionCurve[0];
            float pos = t * (count - 1);
            int i0 = (int)MathF.Floor(pos);
            int i1 = Math.Min(count - 1, i0 + 1);
            return Vector3.Lerp(_rootMotionCurve[i0], _rootMotionCurve[i1], pos - i0);
        }
        float smooth = t * t * (3f - 2f * t);
        return _exitOffset * smooth;
    }

    public float CameraBlendFactor(float elapsed, float blendIntoPovSeconds = DefaultBlendIntoPovSeconds)
    {
        if (Duration <= 0f) return 1f;
        float blendWindow = MathF.Min(MathF.Max(0f, blendIntoPovSeconds), Duration * 0.3f);
        if (blendWindow <= 0.01f) return elapsed >= Duration ? 1f : 0f;
        float blendStart = MathF.Max(0f, Duration - blendWindow);
        if (elapsed <= blendStart) return 0f;
        float bt = Math.Clamp((elapsed - blendStart) / blendWindow, 0f, 1f);
        return bt * bt * (3f - 2f * bt);
    }
}
