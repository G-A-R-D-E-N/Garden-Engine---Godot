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
    Func<string, bool> isRadioOn) : IAudioVisualService
{
    public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => playSound(soundKey, sourceRefKey);

    public bool StopSound(AudioPlayHandle handle) => stopSound(handle);

    public bool SetMusicTypeActive(string musicTypeKey, bool active) => false;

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
}
