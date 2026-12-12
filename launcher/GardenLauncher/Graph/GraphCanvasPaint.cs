using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace OpenCommonwealth.Launcher;

internal static class GraphCanvasPaint
{
    internal static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.Parse("#0A0E17"));
    internal static readonly Pen GridLinePen = new(new SolidColorBrush(Color.Parse("#151D2E")), 1);
    internal static readonly IBrush GroupFill = new SolidColorBrush(Color.Parse("#0E1525"));
    internal static readonly IBrush GroupHeaderFill = new SolidColorBrush(Color.Parse("#131D31"));
    internal static readonly IBrush GroupHoverFill = new SolidColorBrush(Color.Parse("#17243A"));
    internal static readonly IBrush CardShadowBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0));
    internal static readonly IBrush NodeFill = new SolidColorBrush(Color.Parse("#131B2C"));
    internal static readonly IBrush NodeHoverFill = new SolidColorBrush(Color.Parse("#18243A"));
    internal static readonly IBrush NodeSelectedFill = new SolidColorBrush(Color.Parse("#16243D"));
    internal static readonly IBrush NodeNeighborFill = new SolidColorBrush(Color.Parse("#162034"));
    internal static readonly IBrush NodeDimFill = new SolidColorBrush(Color.Parse("#0D121F"));
    internal static readonly IBrush BarTrackBrush = new SolidColorBrush(Color.Parse("#1D293F"));
    internal static readonly IBrush PortFillBrush = new SolidColorBrush(Color.Parse("#0B101B"));
    internal static readonly IBrush HeadCsFill = new SolidColorBrush(Color.FromArgb(42, 56, 189, 248));
    internal static readonly IBrush HeadGdFill = new SolidColorBrush(Color.FromArgb(42, 52, 211, 153));
    internal static readonly IBrush HeadGodotFill = new SolidColorBrush(Color.FromArgb(42, 167, 139, 250));
    internal static readonly IBrush HeadOtherFill = new SolidColorBrush(Color.FromArgb(36, 148, 163, 184));
    internal static readonly IBrush BadgeBgBrush = new SolidColorBrush(Color.FromArgb(40, 56, 189, 248));
    internal static readonly IBrush BadgeNeutralBg = new SolidColorBrush(Color.FromArgb(38, 148, 163, 184));

    internal static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#EDF2F9"));
    internal static readonly IBrush TextDimBrush = new SolidColorBrush(Color.Parse("#4B5B73"));
    internal static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#8FA1BC"));
    internal static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#34D399"));
    internal static readonly IBrush CyanBrush = new SolidColorBrush(Color.Parse("#38BDF8"));
    internal static readonly IBrush PurpleBrush = new SolidColorBrush(Color.Parse("#A78BFA"));
    internal static readonly IBrush TealBrush = new SolidColorBrush(Color.Parse("#38BDF8"));

    internal static readonly IBrush TooltipBg = new SolidColorBrush(Color.FromArgb(245, 17, 24, 39));
    internal static readonly IBrush MinimapBg = new SolidColorBrush(Color.FromArgb(236, 13, 19, 32));
    internal static readonly IBrush MinimapViewportFill = new SolidColorBrush(Color.FromArgb(34, 56, 189, 248));

    internal static readonly Pen GroupBorder = new(new SolidColorBrush(Color.Parse("#26334D")), 1.2);
    internal static readonly Pen GroupHoverBorder = new(new SolidColorBrush(Color.Parse("#38BDF8")), 1.6);
    internal static readonly Pen DividerPen = new(new SolidColorBrush(Color.Parse("#223049")), 1);
    internal static readonly Pen NodeBorder = new(new SolidColorBrush(Color.Parse("#2A3954")), 1.4);
    internal static readonly Pen NodeHoverBorder = new(new SolidColorBrush(Color.Parse("#38BDF8")), 1.8);
    internal static readonly Pen NodeSelectedBorder = new(new SolidColorBrush(Color.Parse("#FFFFFF")), 1.8);
    internal static readonly Pen NodeSelectedGlow = new(new SolidColorBrush(Color.FromArgb(140, 56, 189, 248)), 4.0);
    internal static readonly Pen NodeNeighborBorder = new(new SolidColorBrush(Color.Parse("#3B5278")), 1.4);
    internal static readonly Pen TooltipBorder = new(new SolidColorBrush(Color.Parse("#26334D")), 1);
    internal static readonly Pen MinimapViewportPen = new(new SolidColorBrush(Color.Parse("#38BDF8")), 1.2);
    internal static readonly Pen PortPenCs = new(CyanBrush, 1.8);
    internal static readonly Pen PortPenGd = new(AccentBrush, 1.8);
    internal static readonly Pen PortPenGodot = new(PurpleBrush, 1.8);
    internal static readonly Pen PortPenOther = new(MutedBrush, 1.8);

    internal static readonly Typeface TypefaceRegular = new("Segoe UI", FontStyle.Normal, FontWeight.Normal);
    internal static readonly Typeface TypefaceSemiBold = new("Segoe UI", FontStyle.Normal, FontWeight.SemiBold);

    internal static readonly Pen[] MacroLinkPens = Enumerable.Range(0, 8).Select(i =>
        new Pen(new SolidColorBrush(Color.FromArgb((byte)(52 + i * 12), 71, 98, 138)), 1.0 + i * 0.25)).ToArray();
    internal static readonly Pen MacroLinkHoverPen = new(new SolidColorBrush(Color.FromArgb(235, 56, 189, 248)), 2.2);

    internal static readonly Pen LinkCall = new(new SolidColorBrush(Color.FromArgb(115, 71, 98, 138)), 1.2);
    internal static readonly Pen LinkPossible = new(new SolidColorBrush(Color.FromArgb(100, 251, 191, 36)), 1.2, new DashStyle(new[] { 4.0, 4.0 }, 0));
    internal static readonly Pen LinkResource = new(new SolidColorBrush(Color.FromArgb(115, 167, 139, 250)), 1.2);
    internal static readonly Pen LinkOther = new(new SolidColorBrush(Color.FromArgb(105, 96, 165, 250)), 1.2);
    internal static readonly Pen LinkDim = new(new SolidColorBrush(Color.FromArgb(24, 71, 98, 138)), 0.9);
    internal static readonly Pen LinkHighlightIn = new(new SolidColorBrush(Color.Parse("#38BDF8")), 2.0);
    internal static readonly Pen LinkHighlightOut = new(new SolidColorBrush(Color.Parse("#34D399")), 2.0);
    internal static readonly Pen LinkHighlightPossible = new(new SolidColorBrush(Color.Parse("#FBBF24")), 1.8, new DashStyle(new[] { 5.0, 3.0 }, 0));
    internal static readonly Pen LinkHighlightResource = new(new SolidColorBrush(Color.Parse("#A78BFA")), 2.0);

    internal static IBrush LanguageBrush(string language) => language switch
    {
        "C#" => CyanBrush,
        "GDScript" => AccentBrush,
        "Godot" => PurpleBrush,
        _ => MutedBrush
    };

    internal static IBrush LanguageHeaderBrush(string language) => language switch
    {
        "C#" => HeadCsFill,
        "GDScript" => HeadGdFill,
        "Godot" => HeadGodotFill,
        _ => HeadOtherFill
    };

    internal static Pen LanguagePortPen(string language) => language switch
    {
        "C#" => PortPenCs,
        "GDScript" => PortPenGd,
        "Godot" => PortPenGodot,
        _ => PortPenOther
    };

    internal static string ShortLang(string language) => language switch
    {
        "C#" => "C#",
        "GDScript" => "GD",
        "Godot" => "RES",
        _ => "FILE"
    };

    internal static void DrawPortWire(DrawingContext context, Pen pen, Rect fromRect, Rect toRect, bool drawArrow)
    {
        Point from, to, c1, c2;
        if (toRect.Left >= fromRect.Right - 8)
        {
            from = new Point(fromRect.Right, fromRect.Center.Y);
            to = new Point(toRect.Left, toRect.Center.Y);
            double dx = Math.Clamp((to.X - from.X) * 0.45, 28, 160);
            double arch = Math.Abs(to.Y - from.Y) < 20 && (to.X - from.X) > 160 ? -28 : 0;
            c1 = new Point(from.X + dx, from.Y + arch);
            c2 = new Point(to.X - dx, to.Y + arch);
        }
        else if (fromRect.Left >= toRect.Right - 8)
        {
            from = new Point(fromRect.Left, fromRect.Center.Y);
            to = new Point(toRect.Right, toRect.Center.Y);
            double dx = Math.Clamp((from.X - to.X) * 0.45, 28, 160);
            double arch = Math.Abs(to.Y - from.Y) < 20 && (from.X - to.X) > 160 ? -28 : 0;
            c1 = new Point(from.X - dx, from.Y + arch);
            c2 = new Point(to.X + dx, to.Y + arch);
        }
        else
        {
            from = new Point(fromRect.Right, fromRect.Center.Y);
            to = new Point(toRect.Right, toRect.Center.Y);
            double bulge = Math.Clamp(Math.Abs(to.Y - from.Y) * 0.35, 36, 130);
            double mx = Math.Max(from.X, to.X) + bulge;
            c1 = new Point(mx, from.Y);
            c2 = new Point(mx, to.Y);
        }

        double dist = Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));
        if (dist < 2) return;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(from, false);
            ctx.CubicBezierTo(c1, c2, to);
        }
        context.DrawGeometry(null, pen, geom);

        if (!drawArrow || dist < 24) return;
        double tx = to.X - c2.X;
        double ty = to.Y - c2.Y;
        double tLen = Math.Sqrt(tx * tx + ty * ty);
        if (tLen < 0.001) return;
        double ux = tx / tLen, uy = ty / tLen;
        context.DrawLine(pen, to, new Point(to.X - 7.5 * ux - 4.0 * uy, to.Y - 7.5 * uy + 4.0 * ux));
        context.DrawLine(pen, to, new Point(to.X - 7.5 * ux + 4.0 * uy, to.Y - 7.5 * uy - 4.0 * ux));
    }

    internal static Pen GetEdgePen(string kind, bool highlighted, bool inbound)
    {
        if (!highlighted)
        {
            return kind switch
            {
                "possible call between files" or "possible call" => LinkPossible,
                "loads resource" => LinkResource,
                "calls between files" or "calls" => LinkCall,
                _ => LinkOther
            };
        }
        return kind switch
        {
            "possible call between files" or "possible call" => LinkHighlightPossible,
            "loads resource" => LinkHighlightResource,
            _ => inbound ? LinkHighlightIn : LinkHighlightOut
        };
    }

    internal static Point RectPort(Rect r, Point toward)
    {
        var c = r.Center;
        double dx = toward.X - c.X;
        double dy = toward.Y - c.Y;
        if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01) return c;
        double sx = Math.Abs(dx) > 0.01 ? (r.Width / 2) / Math.Abs(dx) : double.MaxValue;
        double sy = Math.Abs(dy) > 0.01 ? (r.Height / 2) / Math.Abs(dy) : double.MaxValue;
        double t = Math.Min(sx, sy);
        return new Point(c.X + dx * t, c.Y + dy * t);
    }

    internal static void DrawCurvedLink(DrawingContext context, Pen pen, Point from, Point to)
    {
        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 2) return;

        double bend = Math.Clamp(length * 0.08, 6, 36);
        double nx = -dy / length;
        double ny = dx / length;
        var ctrl = new Point((from.X + to.X) / 2 + nx * bend, (from.Y + to.Y) / 2 + ny * bend);

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(from, false);
            ctx.QuadraticBezierTo(ctrl, to);
        }
        context.DrawGeometry(null, pen, geom);

        if (length < 26) return;
        const double t = 0.72;
        double omt = 1 - t;
        double ax = omt * omt * from.X + 2 * omt * t * ctrl.X + t * t * to.X;
        double ay = omt * omt * from.Y + 2 * omt * t * ctrl.Y + t * t * to.Y;
        double tx = 2 * omt * (ctrl.X - from.X) + 2 * t * (to.X - ctrl.X);
        double ty = 2 * omt * (ctrl.Y - from.Y) + 2 * t * (to.Y - ctrl.Y);
        double tLen = Math.Sqrt(tx * tx + ty * ty);
        if (tLen < 0.001) return;
        double ux = tx / tLen, uy = ty / tLen;
        context.DrawLine(pen, new Point(ax, ay), new Point(ax - 7 * ux - 3.8 * uy, ay - 7 * uy + 3.8 * ux));
        context.DrawLine(pen, new Point(ax, ay), new Point(ax - 7 * ux + 3.8 * uy, ay - 7 * uy - 3.8 * ux));
    }
}
