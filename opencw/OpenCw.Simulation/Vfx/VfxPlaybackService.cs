namespace OpenCommonwealth.Services.Vfx
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed class VfxPlaybackService
{
    public const int DefaultMaxActiveParticles = VfxParticlePool<ParticleEffectEvent>.DefaultCapacity;

    private readonly List<LiveShader> _shaders = [];
    private readonly List<LiveParticles> _particles = [];
    private readonly int _maxActiveParticles;

    public VfxPlaybackService(int maxActiveParticles = DefaultMaxActiveParticles)
    {
        _maxActiveParticles = Math.Max(1, maxActiveParticles);
    }

    public int ActiveShaders => _shaders.Count;

    public int ActiveParticles => _particles.Count;

    public int MaxActiveParticles => _maxActiveParticles;

    public bool PlayShader(IRecordReader reader, string targetRefKey, string shaderKey, double durationSeconds)
    {
        var plan = Plan(reader, shaderKey, durationSeconds);
        return plan is not null && ApplyShader(targetRefKey, plan);
    }

    public bool PlayShader(IRecordReader reader, string targetRefKey, string shaderKey, EffectShaderTiming timing)
    {
        var record = EfshRecordReader.Read(reader, shaderKey);
        return record is not null && timing is not null && ApplyShader(targetRefKey, ToPlan(record, timing));
    }

    public bool ApplyShader(string targetRefKey, EffectShaderPlan plan)
    {
        if (!ValidShader(targetRefKey, plan)) return false;
        RemoveShader(targetRefKey, plan.EffectShaderKey);
        _shaders.Add(new LiveShader(targetRefKey, plan, 0.0));
        return true;
    }

    public bool StopShader(string targetRefKey, string shaderKey)
    {
        if (!ValidKey(targetRefKey) || !ValidKey(shaderKey)) return false;
        var removed = _shaders.RemoveAll(alive => Same(alive.Target, targetRefKey) && Same(alive.Plan.EffectShaderKey, shaderKey));
        return removed > 0;
    }

    public bool RemoveShader(string targetRefKey, string shaderKey) => StopShader(targetRefKey, shaderKey);

    public EffectShaderPlan? Plan(IRecordReader reader, string shaderKey, double durationSeconds)
    {
        var record = EfshRecordReader.Read(reader, shaderKey);
        if (record is null || !ValidDuration(durationSeconds)) return null;
        var duration = durationSeconds > 0 && double.IsFinite(durationSeconds) ? durationSeconds : record.DurationSeconds ?? double.PositiveInfinity;
        return new EffectShaderPlan(
            record.Key, record.Parameters, duration, record.FadeInSeconds, record.FadeOutSeconds,
            !(durationSeconds > 0 && double.IsFinite(durationSeconds)));
    }

    public bool PlayAddon(IRecordReader reader, string addonKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction, double durationSeconds)
    {
        var playback = AddonNodeReader.ParticlesFor(reader, addonKey, targetRefKey, position, direction, durationSeconds);
        return playback is not null && PlayParticles(playback);
    }

    public bool PlayParticles(ParticleEffectEvent playback)
    {
        if (!ValidPlayback(playback)) return false;
        if (_particles.Count >= _maxActiveParticles) _particles.RemoveAt(0);
        _particles.Add(new LiveParticles(playback, 0.0));
        return true;
    }

    public int Advance(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) return 0;
        return ExpireShaders(deltaSeconds) + ExpireParticles(deltaSeconds);
    }

    public void Clear()
    {
        _shaders.Clear();
        _particles.Clear();
    }

    public IReadOnlyList<EffectShaderPlan> PlansFor(string targetRefKey) =>
        ValidKey(targetRefKey) ? ShadersFor(targetRefKey) : [];

    private IReadOnlyList<EffectShaderPlan> ShadersFor(string targetRefKey)
    {
        var plans = new List<EffectShaderPlan>();
        foreach (var alive in _shaders)
            if (Same(alive.Target, targetRefKey)) plans.Add(alive.Plan);
        return plans;
    }

    private static EffectShaderPlan ToPlan(EfshRecord record, EffectShaderTiming timing) => new(
        record.Key, record.Parameters, timing.DurationSeconds, timing.FadeInSeconds, timing.FadeOutSeconds, timing.RemoveOnExpire);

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

    private static bool ValidShader(string targetRefKey, EffectShaderPlan plan) =>
        ValidKey(targetRefKey) && plan is not null && ValidKey(plan.EffectShaderKey) && plan.Parameters is not null
        && Nonnegative(plan.FadeInSeconds) && Nonnegative(plan.FadeOutSeconds)
        && (plan.DurationSeconds == double.PositiveInfinity || Nonnegative(plan.DurationSeconds));

    private static bool ValidPlayback(ParticleEffectEvent playback) =>
        playback is not null && ValidKey(playback.ModelPath) && ValidKey(playback.SourceRecordKey)
        && (playback.TargetRefKey is null || ValidKey(playback.TargetRefKey)) && Nonnegative(playback.DurationSeconds)
        && VfxImpactResolver.IsFiniteVector(playback.Position)
        && VfxImpactResolver.IsFiniteVector(playback.Direction);

    private static bool ValidKey(string? value) => !string.IsNullOrWhiteSpace(value);

    private static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;

    private static bool ValidDuration(double value) => double.IsFinite(value) && value >= 0;

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed record LiveShader(string Target, EffectShaderPlan Plan, double Age);

    private sealed record LiveParticles(ParticleEffectEvent Playback, double Age);
}
}
