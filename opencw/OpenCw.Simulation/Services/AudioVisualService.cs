using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class AudioVisualService : IAudioVisualService
{
    private readonly IAudioVisualService? _sink;
    private readonly Func<string, string?, AudioPlayHandle>? _playSound;
    private readonly Func<AudioPlayHandle, bool>? _stopSound;
    private readonly HashSet<AudioPlayHandle> _sounds = new();
    private readonly HashSet<string> _music = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _radio = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _modifiers = new(StringComparer.OrdinalIgnoreCase);
    private readonly VisualEffectScheduler _effects = new();
    private readonly List<(string Target, EffectShaderPlan Plan)> _awaiting = new();
    private Func<string, bool>? _has3D;
    private long _lastSoundId;

    public AudioVisualService(
        IAudioVisualService? sink = null,
        Func<string, string?, AudioPlayHandle>? playSound = null,
        Func<AudioPlayHandle, bool>? stopSound = null)
    {
        _sink = sink;
        _playSound = playSound;
        _stopSound = stopSound;
    }

    public (string Key, double Strength)? CrossFadeModifier { get; private set; }
    public (bool FadeOut, double DurationSeconds, uint ColorRgba)? LastScreenFade { get; private set; }
    public (bool FadeOut, bool BlackFade, double DelaySeconds, double DurationSeconds, bool StayFaded)? LastScreenFadePlan { get; private set; }

    public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null)
    {
        if (!Valid(soundKey) || (sourceRefKey is not null && !Valid(sourceRefKey))) return AudioPlayHandle.Invalid;
        if (_sink is not null) return _sink.PlaySound(soundKey, sourceRefKey);
        if (_playSound is not null) return _playSound(soundKey, sourceRefKey);
        var handle = new AudioPlayHandle(checked(++_lastSoundId));
        _sounds.Add(handle);
        return handle;
    }

    public bool StopSound(AudioPlayHandle handle) =>
        handle.IsValid && (_sink?.StopSound(handle) ?? _stopSound?.Invoke(handle) ?? _sounds.Remove(handle));

    public bool SetSoundVolume(AudioPlayHandle handle, float volume) =>
        handle.IsValid && float.IsFinite(volume) && (_sink?.SetSoundVolume(handle, volume) ?? _sounds.Contains(handle));

    public OpenCommonwealth.Services.Audio.RadioBroadcaster PlayerRadio => _sink?.PlayerRadio ?? OpenCommonwealth.Services.Audio.RadioBroadcaster.Shared;

    public double? ListenerDistanceTo(string refKey) => _sink?.ListenerDistanceTo(refKey);
    public void LoadRadioStations() => _sink?.LoadRadioStations();

    public bool SetMusicTypeActive(string musicTypeKey, bool active) =>
        Valid(musicTypeKey) && (_sink?.SetMusicTypeActive(musicTypeKey, active) ?? true) && SetActive(_music, musicTypeKey, active);

    public bool IsMusicTypeActive(string musicTypeKey) => _music.Contains(musicTypeKey);

    public bool SetSoundSnapshotActive(string snapshotKey, bool active) =>
        Valid(snapshotKey) && (_sink?.SetSoundSnapshotActive(snapshotKey, active) ?? false);

    public bool SetRadioStationActive(string radioRefKey, bool active) =>
        Valid(radioRefKey) && (_sink?.SetRadioStationActive(radioRefKey, active) ?? true) && SetActive(_radio, radioRefKey, active);

    public bool IsRadioStationActive(string radioRefKey)
    {
        if (!Valid(radioRefKey)) return false;
        if (_sink is null) return _radio.Contains(radioRefKey);
        var active = _sink.IsRadioStationActive(radioRefKey);
        SetActive(_radio, radioRefKey, active);
        return active;
    }

    public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0)
    {
        if (!Valid(imodKey) || !Nonnegative(strength) || !Nonnegative(crossFadeSeconds) ||
            !(_sink?.ApplyImageSpaceModifier(imodKey, strength, crossFadeSeconds) ?? true)) return false;
        ApplyModifier(imodKey, strength, crossFadeSeconds);
        return true;
    }

    public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds)
    {
        if (!Valid(imodKey) || !Nonnegative(fadeSeconds) || !(_sink?.CrossFadeImageSpaceModifier(imodKey, fadeSeconds) ?? true)) return false;
        CrossFadeModifier = (imodKey, 1.0);
        return true;
    }

    public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0)
    {
        if (!Valid(imodKey) || (targetImodKey is not null && !Valid(targetImodKey)) || !Nonnegative(crossFadeSeconds) ||
            !(_sink?.PopImageSpaceModifier(imodKey, targetImodKey, crossFadeSeconds) ?? true)) return false;
        RemoveModifier(imodKey);
        if (targetImodKey is not null) ApplyModifier(targetImodKey, 1.0, crossFadeSeconds);
        return true;
    }

    public bool RemoveImageSpaceModifier(string imodKey)
    {
        if (!Valid(imodKey) || !(_sink?.RemoveImageSpaceModifier(imodKey) ?? true)) return false;
        RemoveModifier(imodKey);
        return true;
    }

    public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0)
    {
        if (!Nonnegative(fadeSeconds) || !(_sink?.RemoveCrossFadeImageSpaceModifiers(fadeSeconds) ?? true)) return false;
        CrossFadeModifier = null;
        return true;
    }

    public EffectShaderPlan? PlanEffectShader(string effectShaderKey, double durationSeconds) =>
        _sink?.PlanEffectShader(effectShaderKey, durationSeconds);

    public bool ApplyEffectShader(string targetRefKey, EffectShaderPlan plan)
    {
        if (!Valid(targetRefKey) || plan is null || !Valid(plan.EffectShaderKey)) return false;
        if (_sink is not null && !_sink.ApplyEffectShader(targetRefKey, plan)) return false;
        DropAwaiting(targetRefKey, plan.EffectShaderKey);
        return _effects.Apply(targetRefKey, plan);
    }

    public bool RemoveEffectShader(string targetRefKey, string effectShaderKey)
    {
        if (!Valid(targetRefKey) || !Valid(effectShaderKey)) return false;
        var removed = _effects.Remove(targetRefKey, effectShaderKey);
        var sinkRemoved = _sink is not null && _sink.RemoveEffectShader(targetRefKey, effectShaderKey);
        var dropped = DropAwaiting(targetRefKey, effectShaderKey);
        return removed || sinkRemoved || dropped;
    }

    public IReadOnlyList<SavedShaderEffect> SaveEffectShaders(Func<string, bool> has3D) =>
        [.. _effects.Shaders().Where(running => has3D(running.Target)),
         .. _awaiting.Select(waiting => SavedShaderEffect.Of(waiting.Target, waiting.Plan, 0))];

    // A rollback must also bring back the shaders a save file leaves out because their target has no 3D now.
    public Action CaptureShadersForRollback(Func<string, bool> has3D)
    {
        var all = SaveEffectShaders(_ => true);
        return () => LoadEffectShaders(all, has3D);
    }

    // Ordering: a loaded effect starts on a later advance, once its target has 3D again.
    public void LoadEffectShaders(IReadOnlyList<SavedShaderEffect> saved, Func<string, bool> has3D)
    {
        foreach (var running in _effects.Shaders()) _sink?.RemoveEffectShader(running.Target, running.Shader);
        _effects.Clear();
        _awaiting.Clear();
        _has3D = has3D;
        foreach (var row in saved)
            if (PlanEffectShader(row.Shader, row.Seconds) is { } plan) _awaiting.Add((row.Target, plan));
    }

    private bool DropAwaiting(string target, string shader) =>
        _awaiting.RemoveAll(waiting => string.Equals(waiting.Target, target, StringComparison.OrdinalIgnoreCase)
            && string.Equals(waiting.Plan.EffectShaderKey, shader, StringComparison.OrdinalIgnoreCase)) > 0;

    private void ResumeEffectShaders()
    {
        // Invariant: a successful apply drops every waiting row for that target and shader, so walk a copy; a refused row stays queued.
        foreach (var waiting in _awaiting.ToArray())
        {
            if (_has3D?.Invoke(waiting.Target) != true || !_awaiting.Contains(waiting)) continue;
            ApplyEffectShader(waiting.Target, waiting.Plan);
        }
    }

    public bool DispatchMagicEffectArt(MagicEffectDispatchEvent dispatch)
    {
        if (dispatch is null || !Valid(dispatch.MagicEffectKey)) return false;
        if (_sink is not null && !_sink.DispatchMagicEffectArt(dispatch)) return false;
        return true;
    }

    public bool PlayParticleEffect(ParticleEffectEvent playback)
    {
        if (playback is null || !Valid(playback.ModelPath) || !Valid(playback.SourceRecordKey)) return false;
        if (_sink is not null && !_sink.PlayParticleEffect(playback)) return false;
        return _effects.Play(playback);
    }

    public void AdvanceVisualEffects(double deltaSeconds)
    {
        // Ordering: resumed shaders must be in both effect stores before either is charged this tick.
        ResumeEffectShaders();
        _effects.Advance(deltaSeconds);
        if (_sink is not null) _sink.AdvanceVisualEffects(deltaSeconds);
    }

    public int ActiveEffectShaders => _effects.ActiveShaders;

    public int ActiveParticleEffects => _effects.ActiveParticles;

    public double? GetImageSpaceStrength(string imodKey) =>
        _modifiers.TryGetValue(imodKey, out var strength) ? strength : null;

    public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF)
    {
        if (!Nonnegative(durationSeconds) || !(_sink?.TriggerScreenFade(fadeOut, durationSeconds, colorRgba) ?? true)) return false;
        LastScreenFade = (fadeOut, durationSeconds, colorRgba);
        return true;
    }

    public bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded)
    {
        if (!double.IsFinite(delaySeconds) || !double.IsFinite(durationSeconds)) return false;
        var delay = delaySeconds > 0 ? delaySeconds : 0;
        var duration = durationSeconds > 0 ? durationSeconds : 0;
        var colorRgba = blackFade ? 0x000000FFu : 0xFFFFFFFFu;
        if (_sink is not null && !_sink.TriggerScreenFade(fadeOut, blackFade, delay, duration, stayFaded)) return false;
        LastScreenFade = (fadeOut, duration, colorRgba);
        LastScreenFadePlan = (fadeOut, blackFade, delay, duration, stayFaded);
        return true;
    }

    private void ApplyModifier(string key, double strength, double crossFadeSeconds)
    {
        if (crossFadeSeconds > 0) CrossFadeModifier = (key, strength);
        else _modifiers[key] = strength;
    }

    private void RemoveModifier(string key)
    {
        _modifiers.Remove(key);
        if (CrossFadeModifier is { } fade && StringComparer.OrdinalIgnoreCase.Equals(fade.Key, key)) CrossFadeModifier = null;
    }

    private static bool SetActive(HashSet<string> set, string key, bool active)
    {
        if (active) set.Add(key);
        else set.Remove(key);
        return true;
    }

    private static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value);
    private static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;
}
