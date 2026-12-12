using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class VisualEffectScheduler
{
    private readonly List<LiveShader> _shaders = [];
    private readonly List<LiveParticles> _particles = [];

    public int ActiveShaders => _shaders.Count;

    public int ActiveParticles => _particles.Count;

    public bool Apply(string targetRefKey, EffectShaderPlan plan, Action<string, EffectShaderPlan, double>? sink = null)
    {
        if (!Valid(targetRefKey, plan)) return false;
        var existing = _shaders.FindIndex(alive => Same(alive.Target, targetRefKey) && Same(alive.Plan.EffectShaderKey, plan.EffectShaderKey));
        if (existing >= 0) _shaders.RemoveAt(existing);
        _shaders.Add(new LiveShader(targetRefKey, plan, 0.0));
        sink?.Invoke(targetRefKey, plan, 1.0);
        return true;
    }

    public bool Remove(string targetRefKey, string effectShaderKey)
    {
        if (!ValidKey(targetRefKey) || !ValidKey(effectShaderKey)) return false;
        var removed = _shaders.RemoveAll(alive => Same(alive.Target, targetRefKey) && Same(alive.Plan.EffectShaderKey, effectShaderKey));
        return removed > 0;
    }

    public bool Play(ParticleEffectEvent playback, Action<ParticleEffectEvent>? sink = null)
    {
        if (!ValidPlayback(playback)) return false;
        _particles.Add(new LiveParticles(playback, 0.0));
        sink?.Invoke(playback);
        return true;
    }

    public int Advance(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) return 0;
        var expired = ExpireShaders(deltaSeconds);
        expired += ExpireParticles(deltaSeconds);
        return expired;
    }

    public void Clear()
    {
        _shaders.Clear();
        _particles.Clear();
    }

    public IReadOnlyList<EffectShaderPlan> PlansFor(string targetRefKey) =>
        _shaders.Where(alive => Same(alive.Target, targetRefKey)).Select(alive => alive.Plan).ToArray();

    private int ExpireShaders(double delta)
    {
        var expired = 0;
        for (var i = _shaders.Count - 1; i >= 0; i--)
        {
            var alive = _shaders[i];
            var age = alive.Age + delta;
            if (double.IsFinite(alive.Plan.DurationSeconds) && age >= alive.Plan.DurationSeconds)
            {
                _shaders.RemoveAt(i);
                expired++;
            }
            else _shaders[i] = alive with { Age = age };
        }
        return expired;
    }

    private int ExpireParticles(double delta)
    {
        var expired = 0;
        for (var i = _particles.Count - 1; i >= 0; i--)
        {
            var alive = _particles[i];
            var age = alive.Age + delta;
            if (alive.Playback.DurationSeconds > 0 && age >= alive.Playback.DurationSeconds)
            {
                _particles.RemoveAt(i);
                expired++;
            }
            else _particles[i] = alive with { Age = age };
        }
        return expired;
    }

    private static bool Valid(string targetRefKey, EffectShaderPlan plan) =>
        ValidKey(targetRefKey) && plan is not null && ValidKey(plan.EffectShaderKey) && plan.Parameters is not null
        && Nonnegative(plan.FadeInSeconds) && Nonnegative(plan.FadeOutSeconds)
        && (plan.DurationSeconds == double.PositiveInfinity || Nonnegative(plan.DurationSeconds));

    private static bool ValidPlayback(ParticleEffectEvent playback) =>
        playback is not null && ValidKey(playback.ModelPath) && ValidKey(playback.SourceRecordKey)
        && (playback.TargetRefKey is null || ValidKey(playback.TargetRefKey))
        && Nonnegative(playback.DurationSeconds);

    private static bool ValidKey(string? value) => !string.IsNullOrWhiteSpace(value);

    private static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed record LiveShader(string Target, EffectShaderPlan Plan, double Age);

    private sealed record LiveParticles(ParticleEffectEvent Playback, double Age);
}
