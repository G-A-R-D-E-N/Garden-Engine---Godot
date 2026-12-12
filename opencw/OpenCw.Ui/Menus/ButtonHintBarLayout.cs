using System;
using System.Buffers;

namespace OpenCommonwealth.Services.Ui.Menus;

public readonly record struct ButtonHintBounds(double X, double Y, double Width, double Height)
{
    public double EndX => X + Width;

    public double EndY => Y + Height;
}

public readonly record struct ButtonHintMetrics(
    double MarginX,
    double MarginY,
    double ScrollbarWidth,
    double HorizontalSeparation);

public static class ButtonHintBarLayout
{
    private static readonly SearchValues<char> ForbiddenNameChars = SearchValues.Create(".:@/\"%");

    public static bool IsValidHintName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.AsSpan().IndexOfAny(ForbiddenNameChars) >= 0)
        {
            return false;
        }
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsControl(name[i]))
            {
                return false;
            }
        }
        return true;
    }

    public static string FormatButtonContent(string binding, string label) =>
        string.IsNullOrEmpty(binding) ? label : binding + "\n" + label;

    public static double MeasureMultilineWidth(string text, Func<string, double> measureLine)
    {
        double natural = 0.0;
        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int nl = text.IndexOf('\n', lineStart);
            string line = nl < 0
                ? (lineStart == 0 ? text : text[lineStart..])
                : text[lineStart..nl];
            natural = Math.Max(natural, measureLine(line));
            if (nl < 0)
            {
                break;
            }
            lineStart = nl + 1;
        }
        return natural;
    }

    public static double ComputeAvailableWidth(ButtonHintBounds bounds, ButtonHintMetrics metrics) =>
        Math.Max(0.0, bounds.Width - metrics.MarginX - metrics.ScrollbarWidth);

    public static (double Width, double Height) ComputeBarSize(
        double itemsWidth,
        int itemCount,
        double flowMinHeight,
        ButtonHintBounds bounds,
        ButtonHintMetrics metrics)
    {
        double totalWidth = itemsWidth + Math.Max(0, itemCount - 1) * metrics.HorizontalSeparation;
        double desiredWidth = Math.Min(totalWidth + metrics.MarginX + metrics.ScrollbarWidth, bounds.Width);
        double desiredHeight = Math.Min(flowMinHeight + metrics.MarginY, bounds.Height);
        return (desiredWidth, desiredHeight);
    }

    public static (double X, double Y) ClampBarPosition(
        double centerX,
        double centerY,
        double barWidth,
        double barHeight,
        ButtonHintBounds bounds)
    {
        double x = Math.Clamp(centerX - barWidth / 2.0, bounds.X, Math.Max(bounds.X, bounds.EndX - barWidth));
        double y = Math.Clamp(centerY, bounds.Y, Math.Max(bounds.Y, bounds.EndY - barHeight));
        return (x, y);
    }
}
