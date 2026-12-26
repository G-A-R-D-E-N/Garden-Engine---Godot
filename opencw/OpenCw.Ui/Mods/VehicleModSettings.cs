using System;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Thread-safe runtime settings bridge synchronized from the built-in Drivable Vehicles
/// entry in <see cref="EngineModsBuiltins"/> so gameplay, camera, and HUD layers can read
/// live toggles without taking a dependency on preference storage.
/// </summary>
public static class VehicleModSettings
{
    private static readonly object Gate = new();
    private static bool _enabled = true;
    private static string _defaultCameraMode = "chase";
    private static bool _hudTelemetryEnabled = true;
    private static double _steeringSensitivity = 1.0;
    private static bool _infiniteFuel = true;
    private static bool _reactorDamageEnabled = true;
    private static bool _classicAmberDashboard;

    public static bool Enabled
    {
        get { lock (Gate) return _enabled; }
        set { lock (Gate) _enabled = value; }
    }

    public static string DefaultCameraMode
    {
        get { lock (Gate) return _defaultCameraMode; }
        set
        {
            var normalized = NormalizeCameraMode(value);
            lock (Gate) _defaultCameraMode = normalized;
        }
    }

    public static bool HudTelemetryEnabled
    {
        get { lock (Gate) return _hudTelemetryEnabled; }
        set { lock (Gate) _hudTelemetryEnabled = value; }
    }

    public static double SteeringSensitivity
    {
        get { lock (Gate) return _steeringSensitivity; }
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.25, 2.0) : 1.0;
            lock (Gate) _steeringSensitivity = clamped;
        }
    }

    public static bool InfiniteFuel
    {
        get { lock (Gate) return _infiniteFuel; }
        set { lock (Gate) _infiniteFuel = value; }
    }

    public static bool ReactorDamageEnabled
    {
        get { lock (Gate) return _reactorDamageEnabled; }
        set { lock (Gate) _reactorDamageEnabled = value; }
    }

    public static bool ClassicAmberDashboard
    {
        get { lock (Gate) return _classicAmberDashboard; }
        set { lock (Gate) _classicAmberDashboard = value; }
    }

    public static void ResetDefaults()
    {
        lock (Gate)
        {
            _enabled = true;
            _defaultCameraMode = "chase";
            _hudTelemetryEnabled = true;
            _steeringSensitivity = 1.0;
            _infiniteFuel = true;
            _reactorDamageEnabled = true;
            _classicAmberDashboard = false;
        }
    }

    private static string NormalizeCameraMode(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "first_person" => "first_person",
            "orbit" => "orbit",
            _ => "chase",
        };
}
