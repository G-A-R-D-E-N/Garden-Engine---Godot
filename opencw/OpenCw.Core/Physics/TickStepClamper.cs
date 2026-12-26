using System;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Physics;

public sealed class TickStepClamper : ITickStepService
{
    private TickStepConfig _config = TickStepConfig.Default;
    private double _accumulator;

    public TickStepConfig Config
    {
        get => _config;
        set
        {
            _config = value.Sanitized();
            if (_accumulator > _config.MaxAccumulator) _accumulator = _config.MaxAccumulator;
        }
    }

    public double Accumulator => _accumulator;

    public double Carry => _accumulator;

    public double LastDiagnosticsMaxDelta { get; private set; }

    public double Clamp(double delta) => TryClamp(delta, out double clamped) ? clamped : 0.0;

    public bool TryClamp(double delta, out double clamped)
    {
        if (!double.IsFinite(delta) || delta <= 0.0)
        {
            clamped = 0.0;
            return false;
        }
        clamped = Math.Min(delta, _config.MaxFrameDelta);
        if (clamped > LastDiagnosticsMaxDelta) LastDiagnosticsMaxDelta = clamped;
        return true;
    }

    public TickSteps Split(int steps)
    {
        if (steps <= 0) return TickSteps.Empty;
        return new TickSteps(_config.FixedStep, steps, 0.0, 0.0);
    }

    public TickSteps Advance(double delta)
    {
        if (!TryClamp(delta, out double clamped)) return TickSteps.Empty;
        return AdvanceClamped(clamped, _config.FixedStep);
    }

    public TickStepFrame AdvanceFrame(double delta) => AdvanceFrame(delta, _config.FixedStep);

    public TickStepFrame AdvanceFrame(double delta, double fixedStep)
    {
        double step = double.IsFinite(fixedStep) && fixedStep > 0.0 ? fixedStep : _config.FixedStep;
        if (!TryClamp(delta, out double clamped))
            return new TickStepFrame(NormalizeRaw(delta), 0.0, step, 0, _accumulator, 0.0, true);
        var steps = AdvanceClamped(clamped, step);
        return new TickStepFrame(delta, clamped, steps.Step, steps.Count, steps.Remainder, steps.Discarded, false);
    }

    public void Reset() => _accumulator = 0.0;

    public void Seed(double accumulator) =>
        _accumulator = double.IsFinite(accumulator) ? Math.Clamp(accumulator, 0.0, _config.MaxAccumulator) : 0.0;

    private TickSteps AdvanceClamped(double clamped, double fixedStep)
    {
        double available = _accumulator + clamped;
        double wanted = Math.Floor(available / fixedStep);
        int count = wanted >= _config.MaxSubSteps ? _config.MaxSubSteps : (int)wanted;
        double consumed = count * fixedStep;
        double remainder = available - consumed;
        double discarded = remainder > fixedStep ? remainder - fixedStep : 0.0;
        if (discarded > 0.0) remainder = fixedStep;
        if (count == 0 && discarded == 0.0) remainder = available;
        if (remainder > _config.MaxAccumulator)
        {
            discarded += remainder - _config.MaxAccumulator;
            remainder = _config.MaxAccumulator;
        }
        _accumulator = remainder;
        return new TickSteps(fixedStep, count, _accumulator, discarded);
    }

    private static double NormalizeRaw(double delta) => double.IsFinite(delta) ? delta : 0.0;
}
