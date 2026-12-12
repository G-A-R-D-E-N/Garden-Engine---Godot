using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenCommonwealth.Launcher;

internal static class Icons
{
    public const string Graph = "M6 3v12M18 9a3 3 0 1 0 0-6 3 3 0 0 0 0 6ZM6 21a3 3 0 1 0 0-6 3 3 0 0 0 0 6Zm12-12a9 9 0 0 1-9 9";
    public const string Refresh = "M21 12a9 9 0 1 1-2.64-6.36M21 3v6h-6";
    public const string Search = "M11 19a8 8 0 1 0 0-16 8 8 0 0 0 0 16ZM21 21l-4.35-4.35";
    public const string Folder = "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7Z";

    public static Control Svg(string pathData, IBrush stroke, double size = 14)
    {
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = stroke,
                StrokeThickness = 1.8,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Width = 24,
                Height = 24
            }
        };
    }

    public static StackPanel LabelWithIcon(string pathData, string text, IBrush iconBrush, IBrush textBrush, double iconSize = 13.5, double fontSize = 12)
    {
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Svg(pathData, iconBrush, iconSize),
                new TextBlock { Text = text, Foreground = textBrush, FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center }
            }
        };
    }
}
