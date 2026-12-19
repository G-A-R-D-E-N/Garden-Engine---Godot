namespace OpenCommonwealth.Services.Vfx
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Simulation.Services;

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
        if (!VisualEffectExpiry.ValidShader(targetRefKey, plan)) return false;
        RemoveShader(targetRefKey, plan.EffectShaderKey);
        _shaders.Add(new LiveShader(targetRefKey, plan, 0.0));
        return true;
    }

    public bool StopShader(string targetRefKey, string shaderKey)
    {
        if (!VisualEffectExpiry.ValidKey(targetRefKey) || !VisualEffectExpiry.ValidKey(shaderKey)) return false;
        var removed = _shaders.RemoveAll(alive =>
            VisualEffectExpiry.Same(alive.Target, targetRefKey) && VisualEffectExpiry.Same(alive.Plan.EffectShaderKey, shaderKey));
        return removed > 0;
    }

    public bool RemoveShader(string targetRefKey, string shaderKey) => StopShader(targetRefKey, shaderKey);

    public EffectShaderPlan? Plan(IRecordReader reader, string shaderKey, double durationSeconds)
    {
        var record = EfshRecordReader.Read(reader, shaderKey);
        if (record is null || !VisualEffectExpiry.Nonnegative(durationSeconds)) return null;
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
        return VisualEffectExpiry.ExpireShaders(_shaders, deltaSeconds)
            + VisualEffectExpiry.ExpireParticles(_particles, deltaSeconds);
    }

    public void Clear()
    {
        _shaders.Clear();
        _particles.Clear();
    }

    public IReadOnlyList<EffectShaderPlan> PlansFor(string targetRefKey) =>
        VisualEffectExpiry.ValidKey(targetRefKey) ? ShadersFor(targetRefKey) : [];

    private IReadOnlyList<EffectShaderPlan> ShadersFor(string targetRefKey)
    {
        var plans = new List<EffectShaderPlan>();
        foreach (var alive in _shaders)
            if (VisualEffectExpiry.Same(alive.Target, targetRefKey)) plans.Add(alive.Plan);
        return plans;
    }

    private static EffectShaderPlan ToPlan(EfshRecord record, EffectShaderTiming timing) => new(
        record.Key, record.Parameters, timing.DurationSeconds, timing.FadeInSeconds, timing.FadeOutSeconds, timing.RemoveOnExpire);

    private static bool ValidPlayback(ParticleEffectEvent playback) =>
        VisualEffectExpiry.ValidPlaybackBase(playback)
        && VfxImpactResolver.IsFiniteVector(playback.Position)
        && VfxImpactResolver.IsFiniteVector(playback.Direction);
}
}
