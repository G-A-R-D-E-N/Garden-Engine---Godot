using System;

namespace OpenCommonwealth.Core.Mods;

/// <summary>
/// Native raw mouse input and X/Y look ratio policy (replaces Raw Input F4SE):
/// eliminates OS pointer acceleration and fixes vertical-to-horizontal look mismatch.
/// </summary>
public sealed class RawMouseInputPolicy
{
    public const string RawInputSettingId = "controls.raw_mouse_input";
    public const string XyRatioSettingId = "controls.mouse_xy_ratio";

    public const float MinXyRatio = 0.5f;
    public const float MaxXyRatio = 2.0f;
    public const float DefaultXyRatio = 1.0f;

    public static RawMouseInputPolicy Current { get; } = new();

    private float _verticalRatio = DefaultXyRatio;

    /// <summary>
    /// When true, bypasses input event accumulation and applies direct 1:1 mouse deltas.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Multiplier applied to vertical mouse pitch relative to horizontal yaw (default 1.0 = equal X/Y).
    /// </summary>
    public float VerticalSensitivityScale
    {
        get => _verticalRatio;
        set => _verticalRatio = float.IsFinite(value)
            ? Math.Clamp(value, MinXyRatio, MaxXyRatio)
            : DefaultXyRatio;
    }

    public (float X, float Y) ScaleDelta(float dx, float dy)
    {
        var safeX = float.IsFinite(dx) ? dx : 0f;
        var safeY = float.IsFinite(dy) ? dy : 0f;
        return (safeX, safeY * _verticalRatio);
    }

    public void ResetDefaults()
    {
        Enabled = true;
        _verticalRatio = DefaultXyRatio;
    }
}
