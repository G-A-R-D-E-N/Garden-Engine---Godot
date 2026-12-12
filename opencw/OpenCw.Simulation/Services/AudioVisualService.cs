using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class AudioVisualService(IAudioVisualService? sink = null,
    Func<string, string?, AudioPlayHandle>? playSound = null, Func<AudioPlayHandle, bool>? stopSound = null) : IAudioVisualService
{
    private readonly HashSet<AudioPlayHandle> _sounds = new();
    private readonly HashSet<string> _music = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _radio = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _modifiers = new(StringComparer.OrdinalIgnoreCase);
    private readonly VisualEffectScheduler _effects = new();
    private long _lastSoundId;

    public (string Key, double Strength)? CrossFadeModifier { get; private set; }
    public (bool FadeOut, double DurationSeconds, uint ColorRgba)? LastScreenFade { get; private set; }
    public (bool FadeOut, bool BlackFade, double DelaySeconds, double DurationSeconds, bool StayFaded)? LastScreenFadePlan { get; private set; }

    public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null)
    {
        if (!Valid(soundKey) || (sourceRefKey is not null && !Valid(sourceRefKey))) return AudioPlayHandle.Invalid;
        if (sink is not null) return sink.PlaySound(soundKey, sourceRefKey);
        if (playSound is not null) return playSound(soundKey, sourceRefKey);
        var handle = new AudioPlayHandle(checked(++_lastSoundId));
        _sounds.Add(handle);
        return handle;
    }

    public bool StopSound(AudioPlayHandle handle) =>
        handle.IsValid && (sink?.StopSound(handle) ?? stopSound?.Invoke(handle) ?? _sounds.Remove(handle));

    public bool SetMusicTypeActive(string musicTypeKey, bool active) =>
        Valid(musicTypeKey) && (sink?.SetMusicTypeActive(musicTypeKey, active) ?? true) && SetActive(_music, musicTypeKey, active);

    public bool IsMusicTypeActive(string musicTypeKey) => _music.Contains(musicTypeKey);

    public bool SetSoundSnapshotActive(string snapshotKey, bool active) =>
        Valid(snapshotKey) && (sink?.SetSoundSnapshotActive(snapshotKey, active) ?? false);

    public bool SetRadioStationActive(string radioRefKey, bool active) =>
        Valid(radioRefKey) && (sink?.SetRadioStationActive(radioRefKey, active) ?? true) && SetActive(_radio, radioRefKey, active);

    public bool IsRadioStationActive(string radioRefKey)
    {
        if (!Valid(radioRefKey)) return false;
        if (sink is null) return _radio.Contains(radioRefKey);
        var active = sink.IsRadioStationActive(radioRefKey);
        SetActive(_radio, radioRefKey, active);
        return active;
    }

    public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0)
    {
        if (!Valid(imodKey) || !Nonnegative(strength) || !Nonnegative(crossFadeSeconds) ||
            !(sink?.ApplyImageSpaceModifier(imodKey, strength, crossFadeSeconds) ?? true)) return false;
        ApplyModifier(imodKey, strength, crossFadeSeconds);
        return true;
    }

    public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds)
    {
        if (!Valid(imodKey) || !Nonnegative(fadeSeconds) || !(sink?.CrossFadeImageSpaceModifier(imodKey, fadeSeconds) ?? true)) return false;
        CrossFadeModifier = (imodKey, 1.0);
        return true;
    }

    public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0)
    {
        if (!Valid(imodKey) || (targetImodKey is not null && !Valid(targetImodKey)) || !Nonnegative(crossFadeSeconds) ||
            !(sink?.PopImageSpaceModifier(imodKey, targetImodKey, crossFadeSeconds) ?? true)) return false;
        RemoveModifier(imodKey);
        if (targetImodKey is not null) ApplyModifier(targetImodKey, 1.0, crossFadeSeconds);
        return true;
    }

    public bool RemoveImageSpaceModifier(string imodKey)
    {
        if (!Valid(imodKey) || !(sink?.RemoveImageSpaceModifier(imodKey) ?? true)) return false;
        RemoveModifier(imodKey);
        return true;
    }

    public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0)
    {
        if (!Nonnegative(fadeSeconds) || !(sink?.RemoveCrossFadeImageSpaceModifiers(fadeSeconds) ?? true)) return false;
        CrossFadeModifier = null;
        return true;
    }

    public bool ApplyEffectShader(string targetRefKey, EffectShaderPlan plan)
    {
        if (!Valid(targetRefKey) || plan is null || !Valid(plan.EffectShaderKey)) return false;
        if (sink is not null && !sink.ApplyEffectShader(targetRefKey, plan)) return false;
        return _effects.Apply(targetRefKey, plan);
    }

    public bool RemoveEffectShader(string targetRefKey, string effectShaderKey)
    {
        if (!Valid(targetRefKey) || !Valid(effectShaderKey)) return false;
        var removed = _effects.Remove(targetRefKey, effectShaderKey);
        if (sink is not null) sink.RemoveEffectShader(targetRefKey, effectShaderKey);
        return removed || sink is not null;
    }

    public bool DispatchMagicEffectArt(MagicEffectDispatchEvent dispatch)
    {
        if (dispatch is null || !Valid(dispatch.MagicEffectKey)) return false;
        if (sink is not null && !sink.DispatchMagicEffectArt(dispatch)) return false;
        return true;
    }

    public bool PlayParticleEffect(ParticleEffectEvent playback)
    {
        if (playback is null || !Valid(playback.ModelPath) || !Valid(playback.SourceRecordKey)) return false;
        if (sink is not null && !sink.PlayParticleEffect(playback)) return false;
        return _effects.Play(playback);
    }

    public void AdvanceVisualEffects(double deltaSeconds)
    {
        _effects.Advance(deltaSeconds);
        if (sink is not null) sink.AdvanceVisualEffects(deltaSeconds);
    }

    public int ActiveEffectShaders => _effects.ActiveShaders;

    public int ActiveParticleEffects => _effects.ActiveParticles;

    public double? GetImageSpaceStrength(string imodKey) =>
        _modifiers.TryGetValue(imodKey, out var strength) ? strength : null;

    public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF)
    {
        if (!Nonnegative(durationSeconds) || !(sink?.TriggerScreenFade(fadeOut, durationSeconds, colorRgba) ?? true)) return false;
        LastScreenFade = (fadeOut, durationSeconds, colorRgba);
        return true;
    }

    public bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded)
    {
        if (!double.IsFinite(delaySeconds) || !double.IsFinite(durationSeconds)) return false;
        var delay = delaySeconds > 0 ? delaySeconds : 0;
        var duration = durationSeconds > 0 ? durationSeconds : 0;
        var colorRgba = blackFade ? 0x000000FFu : 0xFFFFFFFFu;
        if (sink is not null && !sink.TriggerScreenFade(fadeOut, blackFade, delay, duration, stayFaded)) return false;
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
