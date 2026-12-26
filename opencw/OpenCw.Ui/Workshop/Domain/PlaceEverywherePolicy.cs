using System;
using OpenCommonwealth.Services.Ui.Settings;

namespace OpenCommonwealth.Services.Ui.Workshop;

/// <summary>
/// Native Place Everywhere policy allowing unrestricted workshop object placement,
/// rotation across all three axes, and scaling when enabled.
/// </summary>
public static class PlaceEverywherePolicy
{
    public const string SettingId = "gameplay.place_everywhere";
    public const string AllowOutsideAreaSettingId = "gameplay.place_everywhere_outside_area";
    public const double MinScale = 0.1;
    public const double MaxScale = 10.0;

    public static bool IsEnabled(SettingsModel? settings) =>
        settings is not null && settings.AppliedValue(SettingId).Flag;

    public static bool AllowOutsideArea(SettingsModel? settings) =>
        settings is not null && settings.AppliedValue(AllowOutsideAreaSettingId).Flag;

    public static PlacementStatus ResolvePlacement(PlacementStatus raw, bool placeEverywhere, bool allowOutsideArea = false)
    {
        if (!placeEverywhere)
            return raw;

        return raw switch
        {
            PlacementStatus.Blocked => PlacementStatus.Valid,
            PlacementStatus.Unsupported => PlacementStatus.Valid,
            PlacementStatus.NeedsTerrain => PlacementStatus.Valid,
            PlacementStatus.NeedsWater => PlacementStatus.Valid,
            PlacementStatus.OutsideArea when allowOutsideArea => PlacementStatus.Valid,
            _ => raw,
        };
    }

    public static PlacementStatus ResolvePlacement(PlacementStatus raw, SettingsModel? settings) =>
        ResolvePlacement(raw, IsEnabled(settings), AllowOutsideArea(settings));

    public static double ClampScale(double scale) =>
        double.IsFinite(scale) && scale > 0 ? Math.Clamp(scale, MinScale, MaxScale) : 1.0;

    public static double StepAngle(double currentRadians, double deltaDegrees)
    {
        if (!double.IsFinite(currentRadians)) currentRadians = 0.0;
        if (!double.IsFinite(deltaDegrees)) return currentRadians;
        return Math.IEEERemainder(currentRadians + deltaDegrees * (Math.PI / 180.0), Math.Tau);
    }
}
