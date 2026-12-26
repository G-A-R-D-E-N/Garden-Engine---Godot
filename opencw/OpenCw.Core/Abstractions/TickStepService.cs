using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public interface ITickStepService
{
    TickStepConfig Config { get; set; }

    bool TryClamp(double delta, out double clamped);

    TickSteps Advance(double delta);

    TickSteps Split(int steps);
}

public readonly record struct TickStepConfig(
    double MaxFrameDelta,
    double FixedStep,
    double MaxAccumulator,
    int MaxSubSteps)
{
    public const string MaxFrameDeltaSetting = "garden/tick/max_frame_delta";
    public const string FixedStepSetting = "garden/tick/fixed_step";
    public const string MaxAccumulatorSetting = "garden/tick/max_accumulator";
    public const string MaxSubStepsSetting = "garden/tick/max_sub_steps";
    public const double DefaultMaxFrameDelta = 0.1;
    public const double DefaultFixedStep = 1.0 / 60.0;
    public const double DefaultMaxAccumulator = 0.25;
    public const int DefaultMaxSubSteps = 5;

    public static readonly TickStepConfig Default = new(
        DefaultMaxFrameDelta,
        DefaultFixedStep,
        DefaultMaxAccumulator,
        DefaultMaxSubSteps);

    public bool IsFinite =>
        double.IsFinite(MaxFrameDelta) &&
        double.IsFinite(FixedStep) &&
        double.IsFinite(MaxAccumulator);

    public TickStepConfig Sanitized()
    {
        if (!IsFinite) return Default;
        double maxFrameDelta = MaxFrameDelta > 0.0 ? MaxFrameDelta : DefaultMaxFrameDelta;
        double fixedStep = FixedStep > 0.0 ? FixedStep : DefaultFixedStep;
        double maxAccumulator = MaxAccumulator > 0.0 ? MaxAccumulator : DefaultMaxAccumulator;
        if (maxAccumulator < maxFrameDelta) maxAccumulator = maxFrameDelta;
        int maxSubSteps = MaxSubSteps > 0 ? MaxSubSteps : DefaultMaxSubSteps;
        return new TickStepConfig(maxFrameDelta, fixedStep, maxAccumulator, maxSubSteps);
    }

    public static TickStepConfig FromSettings(IReadOnlyDictionary<string, double> settings)
    {
        if (settings is null) return Default;
        double Read(string key, double fallback) =>
            settings.TryGetValue(key, out double value) && double.IsFinite(value) && value > 0.0 ? value : fallback;
        int ReadCount(string key, int fallback)
        {
            double value = Read(key, fallback);
            return value >= 1.0 ? (int)value : fallback;
        }
        return new TickStepConfig(
            Read(MaxFrameDeltaSetting, DefaultMaxFrameDelta),
            Read(FixedStepSetting, DefaultFixedStep),
            Read(MaxAccumulatorSetting, DefaultMaxAccumulator),
            ReadCount(MaxSubStepsSetting, DefaultMaxSubSteps)).Sanitized();
    }
}

public readonly record struct TickSteps(double Step, int Count, double Remainder, double Discarded)
{
    public double Total => Step * Count;

    public double Consumed => Total;

    public static readonly TickSteps Empty = new(0.0, 0, 0.0, 0.0);
}

public readonly record struct TickStepFrame(
    double RawDelta,
    double ClampedDelta,
    double Step,
    int SubSteps,
    double Remainder,
    double Discarded,
    bool Rejected);
