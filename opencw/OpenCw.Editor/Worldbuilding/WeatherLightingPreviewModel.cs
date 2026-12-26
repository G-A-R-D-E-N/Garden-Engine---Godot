using System;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.Worldbuilding;

public sealed record LightingPreviewState(
    float TimeOfDayHours,
    float SunElevationDegrees,
    float SunAzimuthDegrees,
    float SunIntensity,
    float AmbientIntensity,
    float FogFactor,
    string FormattedTime);

/// <summary>
/// Live time-of-day, weather, image-space, and diagnostic overlay preview model.
/// </summary>
public sealed class WeatherLightingPreviewModel
{
    private float _timeOfDayHours = 12f;

    public float TimeOfDayHours
    {
        get => _timeOfDayHours;
        set
        {
            float wrapped = WrapHours(value);
            if (MathF.Abs(wrapped - _timeOfDayHours) < 1e-5f)
                return;
            _timeOfDayHours = wrapped;
            Changed?.Invoke();
        }
    }

    public FormKey? SelectedWeatherFormKey { get; set; }
    public FormKey? SelectedImageSpaceFormKey { get; set; }
    public bool ShowLightRadii { get; set; }
    public bool ShowShadowCasters { get; set; }
    public bool ShowPerfHeatOverlay { get; set; }

    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    public static float WrapHours(float hours)
    {
        float wrapped = hours % 24f;
        if (wrapped < 0f)
            wrapped += 24f;
        return wrapped;
    }

    public LightingPreviewState GetPreviewState()
    {
        // Sunrise at 06:00, solar noon at 12:00, sunset at 18:00.
        float angleRad = ((_timeOfDayHours - 6f) / 12f) * MathF.PI;
        float sinElev = MathF.Sin(angleRad);
        float elevationDeg = MathF.Asin(Math.Clamp(sinElev, -1f, 1f)) * (180f / MathF.PI);
        float azimuthDeg = (_timeOfDayHours / 24f) * 360f;
        float dayFactor = Math.Clamp(sinElev, 0f, 1f);
        float sunIntensity = dayFactor;
        float ambientIntensity = 0.15f + 0.55f * dayFactor;
        float duskFactor = 1f - MathF.Min(1f, MathF.Abs(sinElev) * 3f);
        float fogFactor = Math.Clamp(0.15f + 0.35f * duskFactor, 0f, 1f);

        int totalMinutes = (int)MathF.Round(_timeOfDayHours * 60f) % (24 * 60);
        int hh = totalMinutes / 60;
        int mm = totalMinutes % 60;
        string formatted = $"{hh:00}:{mm:00}";

        return new LightingPreviewState(
            _timeOfDayHours,
            elevationDeg,
            azimuthDeg,
            sunIntensity,
            ambientIntensity,
            fogFactor,
            formatted);
    }
}
