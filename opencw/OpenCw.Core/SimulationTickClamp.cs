using System;

namespace OpenCommonwealth.Core;

public static class SimulationTickClamp
{
    public const double DefaultMaxRenderDeltaSeconds = 0.05;
    public const double DefaultMaxPhysicsDeltaSeconds = 0.05;
    public const float DefaultMinInverseDeltaSeconds = 1.0f / 300.0f;
    public const double DefaultMaxSubstepSeconds = 1.0 / 60.0;
    public const int DefaultMaxSubsteps = 4;

    public static double ClampRenderDelta(double deltaSeconds, double maxDeltaSeconds = DefaultMaxRenderDeltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0) return 0.0;
        double cap = double.IsFinite(maxDeltaSeconds) && maxDeltaSeconds > 0.0 ? maxDeltaSeconds : DefaultMaxRenderDeltaSeconds;
        return deltaSeconds > cap ? cap : deltaSeconds;
    }

    public static double ClampPhysicsDelta(double deltaSeconds, double maxDeltaSeconds = DefaultMaxPhysicsDeltaSeconds) =>
        ClampRenderDelta(deltaSeconds, maxDeltaSeconds);

    public static float SafeInverseDelta(float deltaSeconds, float minDeltaSeconds = DefaultMinInverseDeltaSeconds)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0.0f) return 0.0f;
        float floor = float.IsFinite(minDeltaSeconds) && minDeltaSeconds > 0.0f ? minDeltaSeconds : DefaultMinInverseDeltaSeconds;
        float effective = deltaSeconds < floor ? floor : deltaSeconds;
        return 1.0f / effective;
    }

    public static (int Steps, float StepDelta) ComputeSubsteps(
        double deltaSeconds,
        double maxSubstepSeconds = DefaultMaxSubstepSeconds,
        int maxSubsteps = DefaultMaxSubsteps,
        double maxDeltaSeconds = DefaultMaxRenderDeltaSeconds)
    {
        double clamped = ClampRenderDelta(deltaSeconds, maxDeltaSeconds);
        if (clamped <= 0.0) return (0, 0.0f);
        double stepCap = double.IsFinite(maxSubstepSeconds) && maxSubstepSeconds > 0.0 ? maxSubstepSeconds : DefaultMaxSubstepSeconds;
        int limit = maxSubsteps > 0 ? maxSubsteps : DefaultMaxSubsteps;
        int steps = (int)Math.Ceiling(clamped / stepCap);
        if (steps < 1) steps = 1;
        if (steps > limit) steps = limit;
        return (steps, (float)(clamped / steps));
    }

    public static double AdvanceWrappedClock(double clockSeconds, double deltaSeconds, double periodSeconds)
    {
        double safeClock = double.IsFinite(clockSeconds) && clockSeconds >= 0.0 ? clockSeconds : 0.0;
        double dt = ClampRenderDelta(deltaSeconds);
        if (!double.IsFinite(periodSeconds) || periodSeconds <= 0.0) return safeClock + dt;
        return (safeClock + dt) % periodSeconds;
    }
}
