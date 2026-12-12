using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Interaction;

public static class FadeOutPlan
{
    public static void Apply(FadeController controller, bool fadingOut, bool blackFade, double secsBeforeFade, double fadeDuration, bool stayFaded)
    {
        controller.Cancel();
        controller.White = !blackFade;
        double delay = double.IsFinite(secsBeforeFade) ? Math.Max(0, secsBeforeFade) : 0;
        double duration = double.IsFinite(fadeDuration) ? Math.Max(0, fadeDuration) : 0;
        if (delay > 0) controller.Hold(delay);
        if (fadingOut)
        {
            controller.FadeOut(duration);
            if (!stayFaded) controller.FadeIn(duration);
            return;
        }
        controller.FadeIn(duration);
    }
}

public readonly record struct ImageSpaceModifierProfile(
    double ExposureDelta = 0.0,
    double BloomIntensity = 0.0,
    double SaturationDelta = 0.0,
    double ContrastDelta = 0.0,
    double TintR = 1.0,
    double TintG = 1.0,
    double TintB = 1.0,
    double TintStrength = 0.0,
    double VignetteStrength = 0.0,
    double RadialBlurStrength = 0.0,
    double FadeR = 0.0,
    double FadeG = 0.0,
    double FadeB = 0.0,
    double FadeAlpha = 0.0,
    double RadialBlurCenterX = 0.5,
    double RadialBlurCenterY = 0.5,
    double Duration = 0.0)
{
    public static ImageSpaceModifierProfile Neutral { get; } = new(TintR: 1.0, TintG: 1.0, TintB: 1.0);

    public static ImageSpaceModifierProfile FromRadicle(Radicle.Interop.ImageSpaceModifier modifier, float time = 0f)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        var tint = modifier.EvaluateTint(time, new Radicle.Interop.ImadColorSample(1f, 1f, 1f, 0f));
        var fade = modifier.EvaluateFade(time);
        return new ImageSpaceModifierProfile(
            ExposureDelta: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicBrightnessAdd, time, 0f),
            BloomIntensity: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrBloomScaleAdd, time, 0f),
            SaturationDelta: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicSaturationAdd, time, 0f),
            ContrastDelta: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicContrastAdd, time, 0f),
            TintR: tint.R,
            TintG: tint.G,
            TintB: tint.B,
            TintStrength: tint.A,
            VignetteStrength: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.DofVignetteStrength, time, 0f),
            RadialBlurStrength: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.RadialBlurStrength, time, 0f),
            FadeR: fade.R,
            FadeG: fade.G,
            FadeB: fade.B,
            FadeAlpha: fade.A,
            RadialBlurCenterX: modifier.RadialBlurCenter.Item1,
            RadialBlurCenterY: modifier.RadialBlurCenter.Item2,
            Duration: modifier.Duration);
    }
}

public readonly record struct ImageSpaceBlendState(
    bool HasActiveModifiers,
    double TotalWeight,
    double ExposureDelta,
    double BloomIntensity,
    double SaturationDelta,
    double ContrastDelta,
    double TintR,
    double TintG,
    double TintB,
    double TintStrength,
    double VignetteStrength,
    double RadialBlurStrength,
    double FadeR,
    double FadeG,
    double FadeB,
    double FadeAlpha,
    double RadialBlurCenterX = 0.5,
    double RadialBlurCenterY = 0.5)
{
    public static ImageSpaceBlendState Neutral { get; } = new(
        HasActiveModifiers: false,
        TotalWeight: 0.0,
        ExposureDelta: 0.0,
        BloomIntensity: 0.0,
        SaturationDelta: 0.0,
        ContrastDelta: 0.0,
        TintR: 1.0,
        TintG: 1.0,
        TintB: 1.0,
        TintStrength: 0.0,
        VignetteStrength: 0.0,
        RadialBlurStrength: 0.0,
        FadeR: 0.0,
        FadeG: 0.0,
        FadeB: 0.0,
        FadeAlpha: 0.0,
        RadialBlurCenterX: 0.5,
        RadialBlurCenterY: 0.5);
}

public sealed record ImageSpaceSavedEntry(string Key, double Weight, double StartWeight, double Elapsed);

public sealed record ImageSpaceSavedState(int Version, ImageSpaceSavedEntry[] Applied, ImageSpaceSavedEntry[] Fading,
    string? Current, double CurrentWeight, double CurrentStartWeight, double CurrentElapsed,
    double Duration, double TransitionElapsed, bool Removing);

internal static class ImageSpaceModifierPersistence
{
    public static byte[] Serialize(ImageSpaceSavedState state) => JsonSerializer.SerializeToUtf8Bytes(state);

    public static ImageSpaceSavedState DeserializeAndValidate(byte[] bytes)
    {
        ImageSpaceSavedState state;
        try { state = JsonSerializer.Deserialize<ImageSpaceSavedState>(bytes) ?? throw new FormatException("Missing image space state"); }
        catch (JsonException ex) { throw new FormatException("Invalid image space state", ex); }
        static bool ValidNumber(double n) => double.IsFinite(n) && n >= 0;
        static bool ValidEntry(ImageSpaceSavedEntry? e) => e is not null && !string.IsNullOrWhiteSpace(e.Key)
            && ValidNumber(e.Weight) && ValidNumber(e.StartWeight) && ValidNumber(e.Elapsed);
        if (state.Version != 1 || state.Applied is null || state.Fading is null
            || state.Applied.Any(e => !ValidEntry(e)) || state.Fading.Any(e => !ValidEntry(e))
            || state.Applied.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Applied.Length
            || state.Fading.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Fading.Length
            || (state.Current is not null && (string.IsNullOrWhiteSpace(state.Current) || state.Fading.Any(e => StringComparer.OrdinalIgnoreCase.Equals(e.Key, state.Current))))
            || !ValidNumber(state.CurrentWeight) || !ValidNumber(state.CurrentStartWeight) || !ValidNumber(state.CurrentElapsed)
            || !ValidNumber(state.Duration) || !ValidNumber(state.TransitionElapsed) || state.TransitionElapsed > state.Duration)
            throw new FormatException("Invalid image space state");
        return state;
    }
}

internal struct ImageSpaceBlendAccumulator
{
    private double _totalWeight;
    private double _exposure;
    private double _bloom;
    private double _saturation;
    private double _contrast;
    private double _tintR;
    private double _tintG;
    private double _tintB;
    private double _tintWeight;
    private double _vignette;
    private double _radialBlur;
    private double _fadeR;
    private double _fadeG;
    private double _fadeB;
    private double _fadeWeight;
    private double _blurCenterX;
    private double _blurCenterY;
    private double _blurWeight;
    private bool _active;

    public void Add(ImageSpaceModifierProfile profile, double weight)
    {
        if (weight <= 0.0) return;
        _active = true;
        _totalWeight += weight;
        _exposure += profile.ExposureDelta * weight;
        _bloom += profile.BloomIntensity * weight;
        _saturation += profile.SaturationDelta * weight;
        _contrast += profile.ContrastDelta * weight;
        double tw = Math.Clamp(profile.TintStrength, 0.0, 1.0) * weight;
        if (tw > 0.0)
        {
            _tintR += profile.TintR * tw;
            _tintG += profile.TintG * tw;
            _tintB += profile.TintB * tw;
            _tintWeight += tw;
        }
        _vignette += Math.Clamp(profile.VignetteStrength, 0.0, 1.0) * weight;
        double rw = Math.Clamp(profile.RadialBlurStrength, 0.0, 1.0) * weight;
        _radialBlur += rw;
        if (rw > 0.0)
        {
            _blurCenterX += Math.Clamp(profile.RadialBlurCenterX, 0.0, 1.0) * rw;
            _blurCenterY += Math.Clamp(profile.RadialBlurCenterY, 0.0, 1.0) * rw;
            _blurWeight += rw;
        }
        double fw = Math.Clamp(profile.FadeAlpha, 0.0, 1.0) * weight;
        if (fw > 0.0)
        {
            _fadeR += profile.FadeR * fw;
            _fadeG += profile.FadeG * fw;
            _fadeB += profile.FadeB * fw;
            _fadeWeight += fw;
        }
    }

    public readonly ImageSpaceBlendState Build()
    {
        if (!_active) return ImageSpaceBlendState.Neutral;
        return new ImageSpaceBlendState(
            HasActiveModifiers: true,
            TotalWeight: _totalWeight,
            ExposureDelta: _exposure,
            BloomIntensity: Math.Max(0.0, _bloom),
            SaturationDelta: _saturation,
            ContrastDelta: _contrast,
            TintR: _tintWeight > 0.0 ? Math.Clamp(_tintR / _tintWeight, 0.0, 1.0) : 1.0,
            TintG: _tintWeight > 0.0 ? Math.Clamp(_tintG / _tintWeight, 0.0, 1.0) : 1.0,
            TintB: _tintWeight > 0.0 ? Math.Clamp(_tintB / _tintWeight, 0.0, 1.0) : 1.0,
            TintStrength: Math.Clamp(_tintWeight, 0.0, 1.0),
            VignetteStrength: Math.Clamp(_vignette, 0.0, 1.0),
            RadialBlurStrength: Math.Clamp(_radialBlur, 0.0, 1.0),
            FadeR: _fadeWeight > 0.0 ? Math.Clamp(_fadeR / _fadeWeight, 0.0, 1.0) : 0.0,
            FadeG: _fadeWeight > 0.0 ? Math.Clamp(_fadeG / _fadeWeight, 0.0, 1.0) : 0.0,
            FadeB: _fadeWeight > 0.0 ? Math.Clamp(_fadeB / _fadeWeight, 0.0, 1.0) : 0.0,
            FadeAlpha: Math.Clamp(_fadeWeight, 0.0, 1.0),
            RadialBlurCenterX: _blurWeight > 0.0 ? Math.Clamp(_blurCenterX / _blurWeight, 0.0, 1.0) : 0.5,
            RadialBlurCenterY: _blurWeight > 0.0 ? Math.Clamp(_blurCenterY / _blurWeight, 0.0, 1.0) : 0.5);
    }
}
