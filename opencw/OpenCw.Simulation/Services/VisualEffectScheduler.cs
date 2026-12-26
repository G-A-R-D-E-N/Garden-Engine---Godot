using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed record SavedShaderEffect(string Target, string Shader, double Seconds)
{
    public static SavedShaderEffect Of(string target, EffectShaderPlan plan, double age) =>
        new(target, plan.EffectShaderKey, double.IsFinite(plan.DurationSeconds) ? Math.Max(0, plan.DurationSeconds - age) : -1);
}

public sealed class VisualEffectScheduler
{
    private readonly List<LiveShader> _shaders = [];
    private readonly List<LiveParticles> _particles = [];

    public int ActiveShaders => _shaders.Count;

    public int ActiveParticles => _particles.Count;

    public IReadOnlyList<SavedShaderEffect> Shaders() =>
        _shaders.Select(alive => SavedShaderEffect.Of(alive.Target, alive.Plan, alive.Age)).ToArray();

    public bool Apply(string targetRefKey, EffectShaderPlan plan, Action<string, EffectShaderPlan, double>? sink = null)
    {
        if (!VisualEffectExpiry.ValidShader(targetRefKey, plan)) return false;
        var existing = _shaders.FindIndex(alive =>
            VisualEffectExpiry.Same(alive.Target, targetRefKey) && VisualEffectExpiry.Same(alive.Plan.EffectShaderKey, plan.EffectShaderKey));
        if (existing >= 0) _shaders.RemoveAt(existing);
        _shaders.Add(new LiveShader(targetRefKey, plan, 0.0));
        sink?.Invoke(targetRefKey, plan, 1.0);
        return true;
    }

    public bool Remove(string targetRefKey, string effectShaderKey)
    {
        if (!VisualEffectExpiry.ValidKey(targetRefKey) || !VisualEffectExpiry.ValidKey(effectShaderKey)) return false;
        var removed = _shaders.RemoveAll(alive =>
            VisualEffectExpiry.Same(alive.Target, targetRefKey) && VisualEffectExpiry.Same(alive.Plan.EffectShaderKey, effectShaderKey));
        return removed > 0;
    }

    public bool Play(ParticleEffectEvent playback, Action<ParticleEffectEvent>? sink = null)
    {
        if (!VisualEffectExpiry.ValidPlaybackBase(playback)) return false;
        _particles.Add(new LiveParticles(playback, 0.0));
        sink?.Invoke(playback);
        return true;
    }

    public int Advance(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) return 0;
        var expired = VisualEffectExpiry.ExpireShaders(_shaders, deltaSeconds);
        expired += VisualEffectExpiry.ExpireParticles(_particles, deltaSeconds);
        return expired;
    }

    public void Clear()
    {
        _shaders.Clear();
        _particles.Clear();
    }

    public IReadOnlyList<EffectShaderPlan> PlansFor(string targetRefKey) =>
        _shaders.Where(alive => VisualEffectExpiry.Same(alive.Target, targetRefKey)).Select(alive => alive.Plan).ToArray();
}
