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
    double Duration = 0.0,
    bool Animatable = true,
    double SaturationMult = 1.0,
    double ContrastMult = 1.0,
    double BrightnessMult = 1.0,
    double BloomScaleMult = 1.0,
    double BloomThresholdMult = 1.0,
    double BloomThresholdAdd = 0.0,
    double EyeAdaptSpeedMult = 1.0,
    double EyeAdaptSpeedAdd = 0.0,
    double SunlightScaleMult = 1.0,
    double SunlightScaleAdd = 0.0,
    double SkyScaleMult = 1.0,
    double SkyScaleAdd = 0.0,
    double TargetLumMinMult = 1.0,
    double TargetLumMinAdd = 0.0,
    double TargetLumMaxMult = 1.0,
    double TargetLumMaxAdd = 0.0,
    double DofStrength = 0.0,
    double DofDistance = 0.0,
    double DofRange = 0.0,
    double DofVignetteRadius = 0.0,
    byte DofFlags = 0,
    double RadialBlurRampUp = 0.0,
    double RadialBlurStart = 0.0,
    double RadialBlurRampDown = 0.0,
    double RadialBlurDownStart = 0.0)
{
    public static ImageSpaceModifierProfile Neutral { get; } = new(TintR: 1.0, TintG: 1.0, TintB: 1.0);

    public static ImageSpaceModifierProfile FromRadicle(Radicle.Interop.ImageSpaceModifier modifier, float time = 0f)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        float sampleTime = modifier.Animatable ? time : 0f;
        var tint = modifier.EvaluateTint(sampleTime, new Radicle.Interop.ImadColorSample(1f, 1f, 1f, 0f));
        var fade = modifier.EvaluateFade(sampleTime);
        return new ImageSpaceModifierProfile(
            ExposureDelta: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicBrightnessAdd, sampleTime, 0f),
            BloomIntensity: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrBloomScaleAdd, sampleTime, 0f),
            SaturationDelta: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicSaturationAdd, sampleTime, 0f),
            ContrastDelta: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicContrastAdd, sampleTime, 0f),
            TintR: tint.R,
            TintG: tint.G,
            TintB: tint.B,
            TintStrength: tint.A,
            VignetteStrength: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.DofVignetteStrength, sampleTime, 0f),
            RadialBlurStrength: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.RadialBlurStrength, sampleTime, 0f),
            FadeR: fade.R,
            FadeG: fade.G,
            FadeB: fade.B,
            FadeAlpha: fade.A,
            RadialBlurCenterX: modifier.RadialBlurCenter.Item1,
            RadialBlurCenterY: modifier.RadialBlurCenter.Item2,
            Duration: modifier.Duration,
            Animatable: modifier.Animatable,
            SaturationMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicSaturationMult, sampleTime, 1f),
            ContrastMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicContrastMult, sampleTime, 1f),
            BrightnessMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.CinematicBrightnessMult, sampleTime, 1f),
            BloomScaleMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrBloomScaleMult, sampleTime, 1f),
            BloomThresholdMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrBloomThresholdMult, sampleTime, 1f),
            BloomThresholdAdd: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrBloomThresholdAdd, sampleTime, 0f),
            EyeAdaptSpeedMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrEyeAdaptSpeedMult, sampleTime, 1f),
            EyeAdaptSpeedAdd: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrEyeAdaptSpeedAdd, sampleTime, 0f),
            SunlightScaleMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrSunlightScaleMult, sampleTime, 1f),
            SunlightScaleAdd: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrSunlightScaleAdd, sampleTime, 0f),
            SkyScaleMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrSkyScaleMult, sampleTime, 1f),
            SkyScaleAdd: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrSkyScaleAdd, sampleTime, 0f),
            TargetLumMinMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrTargetLumMinMult, sampleTime, 1f),
            TargetLumMinAdd: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrTargetLumMinAdd, sampleTime, 0f),
            TargetLumMaxMult: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrTargetLumMaxMult, sampleTime, 1f),
            TargetLumMaxAdd: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.HdrTargetLumMaxAdd, sampleTime, 0f),
            DofStrength: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.DofStrength, sampleTime, 0f),
            DofDistance: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.DofDistance, sampleTime, 0f),
            DofRange: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.DofRange, sampleTime, 0f),
            DofVignetteRadius: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.DofVignetteRadius, sampleTime, 0f),
            DofFlags: modifier.DofFlags,
            RadialBlurRampUp: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.RadialBlurRampUp, sampleTime, 0f),
            RadialBlurStart: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.RadialBlurStart, sampleTime, 0f),
            RadialBlurRampDown: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.RadialBlurRampDown, sampleTime, 0f),
            RadialBlurDownStart: modifier.EvaluateScalar(Radicle.Interop.Native.ImadScalarCurve.RadialBlurDownStart, sampleTime, 0f));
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
    double RadialBlurCenterY = 0.5,
    double SaturationMult = 1.0,
    double ContrastMult = 1.0,
    double BrightnessMult = 1.0,
    double BloomScaleMult = 1.0,
    double BloomThresholdMult = 1.0,
    double BloomThresholdAdd = 0.0,
    double EyeAdaptSpeedMult = 1.0,
    double EyeAdaptSpeedAdd = 0.0,
    double SunlightScaleMult = 1.0,
    double SunlightScaleAdd = 0.0,
    double SkyScaleMult = 1.0,
    double SkyScaleAdd = 0.0,
    double TargetLumMinMult = 1.0,
    double TargetLumMinAdd = 0.0,
    double TargetLumMaxMult = 1.0,
    double TargetLumMaxAdd = 0.0,
    double DofStrength = 0.0,
    double DofDistance = 0.0,
    double DofRange = 0.0,
    double DofVignetteRadius = 0.0,
    byte DofFlags = 0,
    double RadialBlurRampUp = 0.0,
    double RadialBlurStart = 0.0,
    double RadialBlurRampDown = 0.0,
    double RadialBlurDownStart = 0.0)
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
        if ((state.Version != 1 && state.Version != 2) || state.Applied is null || state.Fading is null
            || state.Applied.Any(e => !ValidEntry(e)) || state.Fading.Any(e => !ValidEntry(e))
            || (state.Version == 1 && state.Applied.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Applied.Length)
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
    private double _saturationMultLog;
    private double _contrastMultLog;
    private double _brightnessMultLog;
    private double _bloomScaleMultLog;
    private double _bloomThresholdMultLog;
    private double _bloomThresholdAdd;
    private double _eyeAdaptSpeedMultLog;
    private double _eyeAdaptSpeedAdd;
    private double _sunlightScaleMultLog;
    private double _sunlightScaleAdd;
    private double _skyScaleMultLog;
    private double _skyScaleAdd;
    private double _targetLumMinMultLog;
    private double _targetLumMinAdd;
    private double _targetLumMaxMultLog;
    private double _targetLumMaxAdd;
    private double _dofStrength;
    private double _dofDistanceWeighted;
    private double _dofRangeWeighted;
    private double _dofWeight;
    private double _vignetteRadiusWeighted;
    private double _vignetteWeight;
    private byte _dofFlags;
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
    private double _blurRampUp;
    private double _blurStart;
    private double _blurRampDown;
    private double _blurDownStart;
    private double _blurWeight;
    private bool _active;

    private static double SafeLogMult(double value, double weight)
    {
        if (!double.IsFinite(value) || value == 1.0) return 0.0;
        double clamped = Math.Clamp(value, 0.0, 16.0);
        return clamped <= 0.0 ? -12.0 * weight : Math.Log(clamped) * weight;
    }

    private static double ExpMult(double logSum) => logSum == 0.0 ? 1.0 : logSum <= -11.5 ? 0.0 : Math.Clamp(Math.Exp(logSum), 0.0, 16.0);

    public void Add(ImageSpaceModifierProfile profile, double weight)
    {
        if (weight <= 0.0) return;
        _active = true;
        _totalWeight += weight;
        _exposure += profile.ExposureDelta * weight;
        _bloom += profile.BloomIntensity * weight;
        _saturation += profile.SaturationDelta * weight;
        _contrast += profile.ContrastDelta * weight;
        _saturationMultLog += SafeLogMult(profile.SaturationMult, weight);
        _contrastMultLog += SafeLogMult(profile.ContrastMult, weight);
        _brightnessMultLog += SafeLogMult(profile.BrightnessMult, weight);
        _bloomScaleMultLog += SafeLogMult(profile.BloomScaleMult, weight);
        _bloomThresholdMultLog += SafeLogMult(profile.BloomThresholdMult, weight);
        _bloomThresholdAdd += profile.BloomThresholdAdd * weight;
        _eyeAdaptSpeedMultLog += SafeLogMult(profile.EyeAdaptSpeedMult, weight);
        _eyeAdaptSpeedAdd += profile.EyeAdaptSpeedAdd * weight;
        _sunlightScaleMultLog += SafeLogMult(profile.SunlightScaleMult, weight);
        _sunlightScaleAdd += profile.SunlightScaleAdd * weight;
        _skyScaleMultLog += SafeLogMult(profile.SkyScaleMult, weight);
        _skyScaleAdd += profile.SkyScaleAdd * weight;
        _targetLumMinMultLog += SafeLogMult(profile.TargetLumMinMult, weight);
        _targetLumMinAdd += profile.TargetLumMinAdd * weight;
        _targetLumMaxMultLog += SafeLogMult(profile.TargetLumMaxMult, weight);
        _targetLumMaxAdd += profile.TargetLumMaxAdd * weight;
        double ds = Math.Clamp(profile.DofStrength, 0.0, 1.0) * weight;
        if (ds > 0.0)
        {
            _dofStrength += ds;
            _dofDistanceWeighted += Math.Max(0.0, profile.DofDistance) * ds;
            _dofRangeWeighted += Math.Max(0.0, profile.DofRange) * ds;
            _dofWeight += ds;
            _dofFlags |= profile.DofFlags;
        }
        double tw = Math.Clamp(profile.TintStrength, 0.0, 1.0) * weight;
        if (tw > 0.0)
        {
            _tintR += profile.TintR * tw;
            _tintG += profile.TintG * tw;
            _tintB += profile.TintB * tw;
            _tintWeight += tw;
        }
        double vw = Math.Clamp(profile.VignetteStrength, 0.0, 1.0) * weight;
        _vignette += vw;
        if (profile.DofVignetteRadius > 0.0)
        {
            double vrw = vw > 0.0 ? vw : weight;
            _vignetteRadiusWeighted += profile.DofVignetteRadius * vrw;
            _vignetteWeight += vrw;
        }
        double rw = Math.Clamp(profile.RadialBlurStrength, 0.0, 1.0) * weight;
        _radialBlur += rw;
        if (rw > 0.0)
        {
            _blurCenterX += Math.Clamp(profile.RadialBlurCenterX, 0.0, 1.0) * rw;
            _blurCenterY += Math.Clamp(profile.RadialBlurCenterY, 0.0, 1.0) * rw;
            _blurRampUp += Math.Max(0.0, profile.RadialBlurRampUp) * rw;
            _blurStart += Math.Max(0.0, profile.RadialBlurStart) * rw;
            _blurRampDown += Math.Max(0.0, profile.RadialBlurRampDown) * rw;
            _blurDownStart += Math.Max(0.0, profile.RadialBlurDownStart) * rw;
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
            RadialBlurCenterY: _blurWeight > 0.0 ? Math.Clamp(_blurCenterY / _blurWeight, 0.0, 1.0) : 0.5,
            SaturationMult: ExpMult(_saturationMultLog),
            ContrastMult: ExpMult(_contrastMultLog),
            BrightnessMult: ExpMult(_brightnessMultLog),
            BloomScaleMult: ExpMult(_bloomScaleMultLog),
            BloomThresholdMult: ExpMult(_bloomThresholdMultLog),
            BloomThresholdAdd: _bloomThresholdAdd,
            EyeAdaptSpeedMult: ExpMult(_eyeAdaptSpeedMultLog),
            EyeAdaptSpeedAdd: _eyeAdaptSpeedAdd,
            SunlightScaleMult: ExpMult(_sunlightScaleMultLog),
            SunlightScaleAdd: _sunlightScaleAdd,
            SkyScaleMult: ExpMult(_skyScaleMultLog),
            SkyScaleAdd: _skyScaleAdd,
            TargetLumMinMult: ExpMult(_targetLumMinMultLog),
            TargetLumMinAdd: _targetLumMinAdd,
            TargetLumMaxMult: ExpMult(_targetLumMaxMultLog),
            TargetLumMaxAdd: _targetLumMaxAdd,
            DofStrength: Math.Clamp(_dofStrength, 0.0, 1.0),
            DofDistance: _dofWeight > 0.0 ? _dofDistanceWeighted / _dofWeight : 0.0,
            DofRange: _dofWeight > 0.0 ? _dofRangeWeighted / _dofWeight : 0.0,
            DofVignetteRadius: _vignetteWeight > 0.0 ? _vignetteRadiusWeighted / _vignetteWeight : 0.0,
            DofFlags: _dofFlags,
            RadialBlurRampUp: _blurWeight > 0.0 ? _blurRampUp / _blurWeight : 0.0,
            RadialBlurStart: _blurWeight > 0.0 ? _blurStart / _blurWeight : 0.0,
            RadialBlurRampDown: _blurWeight > 0.0 ? _blurRampDown / _blurWeight : 0.0,
            RadialBlurDownStart: _blurWeight > 0.0 ? _blurDownStart / _blurWeight : 0.0);
    }
}
