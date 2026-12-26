using System;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Ui.Menus;

public readonly record struct MenuRgbColor(float R, float G, float B);

public static class MenuThemePalette
{
    private const double DefaultHudR = 0.0706;
    private const double DefaultHudG = 1.0;
    private const double DefaultHudB = 0.0824;
    private const double DefaultTolerance = 0.0025;
    private const float MinLuminance = 0.24f;

    public static readonly MenuRgbColor DefaultBrass = new(0.855f, 0.698f, 0.40f);

    private static MenuRgbColor _accent = DefaultBrass;
    private static bool _customized;
    private static int _version;

    public static event Action? Changed;

    public static MenuRgbColor Accent => _accent;

    public static bool IsCustomized => _customized;

    public static int Version => _version;

    public static bool IsHudColorCustomized(double r, double g, double b)
    {
        if (!double.IsFinite(r) || !double.IsFinite(g) || !double.IsFinite(b))
            return false;
        return Math.Abs(r - DefaultHudR) > DefaultTolerance
            || Math.Abs(g - DefaultHudG) > DefaultTolerance
            || Math.Abs(b - DefaultHudB) > DefaultTolerance;
    }

    public static void ApplyHudColor(HudColor color, bool customized = true)
    {
        if (!customized)
        {
            ResetToDefault();
            return;
        }
        SetCustomAccent(color.R, color.G, color.B);
    }

    public static void SetCustomAccent(double r, double g, double b)
    {
        if (!double.IsFinite(r) || !double.IsFinite(g) || !double.IsFinite(b))
            return;
        var next = EnsureReadable(
            Math.Clamp((float)r, 0f, 1f),
            Math.Clamp((float)g, 0f, 1f),
            Math.Clamp((float)b, 0f, 1f));
        if (_customized && next == _accent)
            return;
        _accent = next;
        _customized = true;
        _version++;
        Changed?.Invoke();
    }

    public static void ResetToDefault()
    {
        if (!_customized && _accent == DefaultBrass)
            return;
        _accent = DefaultBrass;
        _customized = false;
        _version++;
        Changed?.Invoke();
    }

    private static MenuRgbColor EnsureReadable(float r, float g, float b)
    {
        var luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        if (luma >= MinLuminance)
            return new MenuRgbColor(r, g, b);
        var lift = MinLuminance - luma;
        return new MenuRgbColor(
            Math.Clamp(r + lift, 0f, 1f),
            Math.Clamp(g + lift, 0f, 1f),
            Math.Clamp(b + lift, 0f, 1f));
    }
}
