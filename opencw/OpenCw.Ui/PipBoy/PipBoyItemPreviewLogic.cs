using OpenCommonwealth.Services.Ui.Hud;
using System;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public readonly record struct PreviewPoint(double X, double Y, double Z);

public readonly record struct PreviewBox(PreviewPoint Min, PreviewPoint Max);

public readonly record struct PipBoyPreviewFrame(double Distance, double CenterX, double CenterY, double CenterZ, double Near, double Far);

public static class PipBoyItemPreviewLogic
{
    public const double SlotX = 540.0;
    public const double SlotY = 115.0;
    public const double SlotWidth = 276.0;
    public const double SlotHeight = 270.0;
    public const double FovDegrees = 35.0;
    public const double FillRatio = 0.72;
    public const double SpinSpeedRadians = 0.65;
    public const double TiltDegrees = 14.0;
    private const double TwoPi = Math.PI * 2.0;

    public static bool ShouldShow(PipBoyTab tab, bool usable, string? itemId, bool modalOpen) =>
        tab == PipBoyTab.Inventory && usable && !modalOpen && !string.IsNullOrWhiteSpace(itemId);

    public static double AdvanceYaw(double currentYaw, double deltaSeconds, bool active)
    {
        if (!active || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            return double.IsFinite(currentYaw) ? currentYaw : 0;
        var baseYaw = double.IsFinite(currentYaw) ? currentYaw : 0;
        var next = (baseYaw + deltaSeconds * SpinSpeedRadians) % TwoPi;
        return next < 0 ? next + TwoPi : next;
    }

    public static PipBoyPreviewFrame? FrameBounds(PreviewBox box, double fovDegrees = FovDegrees, double fillRatio = FillRatio)
    {
        if (!IsFinite(box.Min) || !IsFinite(box.Max) || !double.IsFinite(fovDegrees) || !double.IsFinite(fillRatio) || fovDegrees <= 1 || fovDegrees >= 170 || fillRatio <= 0.05)
            return null;
        var dx = box.Max.X - box.Min.X;
        var dy = box.Max.Y - box.Min.Y;
        var dz = box.Max.Z - box.Min.Z;
        if (dx < 0 || dy < 0 || dz < 0)
            return null;
        var radius = 0.5 * Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (!double.IsFinite(radius) || radius <= 1e-5)
            return null;
        var halfFov = fovDegrees * Math.PI / 360.0;
        var distance = radius / (fillRatio * Math.Tan(halfFov));
        var near = Math.Max(0.01, distance - radius * 2.5);
        var far = Math.Max(near + 1.0, distance + radius * 4.0);
        return new PipBoyPreviewFrame(distance, (box.Min.X + box.Max.X) * 0.5, (box.Min.Y + box.Max.Y) * 0.5, (box.Min.Z + box.Max.Z) * 0.5, near, far);
    }

    public static (double R, double G, double B) TintColor(HudColor pipboyTint) =>
        (Math.Clamp(pipboyTint.R, HudColor.Min, 1.0),
         Math.Clamp(pipboyTint.G, HudColor.Min, 1.0),
         Math.Clamp(pipboyTint.B, HudColor.Min, 1.0));

    public static string? NormalizeModelPath(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
            return null;
        var path = modelPath.Trim().Replace('/', '\\').TrimStart('\\');
        if (path.Length == 0)
            return null;
        return path.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase) ? path : "meshes\\" + path;
    }

    private static bool IsFinite(PreviewPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
}
