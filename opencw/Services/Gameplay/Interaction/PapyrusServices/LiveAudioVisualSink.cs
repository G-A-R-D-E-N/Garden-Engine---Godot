using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Interaction;

public sealed class LiveAudioVisualSink(
    ImageSpaceModifierBlender imageSpaces,
    Func<FadeController?> fade,
    Func<string, string?, AudioPlayHandle> playSound,
    Func<AudioPlayHandle, bool> stopSound,
    Action<string, bool> setRadio,
    Func<string, bool> isRadioOn,
    Func<string, bool, bool>? setMusic = null,
    Func<string, bool, bool>? setSnapshot = null,
    Func<string, EffectShaderPlan, bool>? applyShader = null,
    Action<string, string>? removeShader = null,
    Action<MagicEffectDispatchEvent>? dispatchArt = null,
    Action<ParticleEffectEvent>? playParticles = null,
    Action<double>? advanceEffects = null,
    Func<AudioPlayHandle, float, bool>? setSoundVolume = null,
    Func<string, double?>? listenerDistance = null,
    Action? loadRadioStations = null,
    Func<string, double, EffectShaderPlan?>? planShader = null) : IAudioVisualService
{
    public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => playSound(soundKey, sourceRefKey);

    public bool StopSound(AudioPlayHandle handle) => stopSound(handle);

    public bool SetSoundVolume(AudioPlayHandle handle, float volume) => setSoundVolume?.Invoke(handle, volume) ?? false;

    public double? ListenerDistanceTo(string refKey) => listenerDistance?.Invoke(refKey);
    public void LoadRadioStations() => loadRadioStations?.Invoke();

    public bool SetMusicTypeActive(string musicTypeKey, bool active) => setMusic?.Invoke(musicTypeKey, active) ?? false;

    public bool SetRadioStationActive(string radioRefKey, bool active)
    {
        setRadio(radioRefKey, active);
        return true;
    }

    public bool IsRadioStationActive(string radioRefKey) => isRadioOn(radioRefKey);

    public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0)
    {
        if (crossFadeSeconds > 0) imageSpaces.ApplyCrossFade(imodKey, crossFadeSeconds);
        else imageSpaces.Apply(imodKey, strength);
        return true;
    }

    public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds)
    {
        imageSpaces.ApplyCrossFade(imodKey, fadeSeconds);
        return true;
    }

    public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0)
    {
        if (crossFadeSeconds > 0)
        {
            imageSpaces.Remove(imodKey);
            if (targetImodKey is not null) imageSpaces.ApplyCrossFade(targetImodKey, crossFadeSeconds);
        }
        else imageSpaces.PopTo(imodKey, targetImodKey);
        return true;
    }

    public bool RemoveImageSpaceModifier(string imodKey)
    {
        imageSpaces.Remove(imodKey);
        return true;
    }

    public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0)
    {
        imageSpaces.RemoveCrossFade(fadeSeconds);
        return true;
    }

    public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF)
    {
        if (fade() is not { } controller) return false;
        FadeOutPlan.Apply(controller, fadeOut, colorRgba == 0x000000FFu, 0, durationSeconds, false);
        return true;
    }

    public bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded)
    {
        if (fade() is not { } controller) return false;
        FadeOutPlan.Apply(controller, fadeOut, blackFade, delaySeconds, durationSeconds, stayFaded);
        return true;
    }

    public bool SetSoundSnapshotActive(string snapshotKey, bool active) => setSnapshot?.Invoke(snapshotKey, active) ?? false;

    public EffectShaderPlan? PlanEffectShader(string effectShaderKey, double durationSeconds) =>
        planShader?.Invoke(effectShaderKey, durationSeconds);

    public bool ApplyEffectShader(string targetRefKey, EffectShaderPlan plan)
    {
        if (string.IsNullOrWhiteSpace(targetRefKey) || plan is null || string.IsNullOrWhiteSpace(plan.EffectShaderKey)) return false;
        if (applyShader is null) return false;
        return applyShader(targetRefKey, plan);
    }

    public bool RemoveEffectShader(string targetRefKey, string effectShaderKey)
    {
        if (string.IsNullOrWhiteSpace(targetRefKey) || string.IsNullOrWhiteSpace(effectShaderKey) || removeShader is null) return false;
        removeShader(targetRefKey, effectShaderKey);
        return true;
    }

    public bool DispatchMagicEffectArt(MagicEffectDispatchEvent dispatch)
    {
        if (dispatch is null || string.IsNullOrWhiteSpace(dispatch.MagicEffectKey) || dispatchArt is null) return false;
        dispatchArt(dispatch);
        return true;
    }

    public bool PlayParticleEffect(ParticleEffectEvent playback)
    {
        if (playback is null || string.IsNullOrWhiteSpace(playback.ModelPath) || string.IsNullOrWhiteSpace(playback.SourceRecordKey) || playParticles is null) return false;
        playParticles(playback);
        return true;
    }

    public void AdvanceVisualEffects(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) return;
        advanceEffects?.Invoke(deltaSeconds);
    }
}
