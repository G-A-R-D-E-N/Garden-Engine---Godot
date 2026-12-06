using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.UI.Hud;

namespace OpenCommonwealth.UI.Character;

internal enum HudIconKind
{
    None,
    Sex,
    Presets,
    Face,
    HairBrows,
    Extras,
    Body,
    Camera,
    Randomize,
    Reset,
    CloseUp,
    Medium,
    Rotate,
    Cancel,
    Confirm,
}

internal readonly record struct DiegeticPalette(
    Color Bright,
    Color Mid,
    Color Muted,
    Color Hairline,
    Color Glow,
    Color PillFill,
    Color PillHoverFill,
    Color PillActiveFill,
    Color ConfirmFill,
    Color TriangleFill,
    Color DrawerBackdrop,
    Color InputBackdrop,
    Color Shadow,
    Color Warn)
{
    public static DiegeticPalette From(HudColor tint)
    {
        var c = FoChrome.Hud(tint);
        return new DiegeticPalette(
            Bright: c,
            Mid: new Color(c.R * 0.80f, c.G * 0.80f, c.B * 0.80f, 0.92f),
            Muted: new Color(c.R * 0.56f, c.G * 0.56f, c.B * 0.56f, 0.90f),
            Hairline: new Color(c.R * 0.78f, c.G * 0.78f, c.B * 0.78f, 0.45f),
            Glow: new Color(c.R, c.G, c.B, 0.26f),
            PillFill: new Color(c.R * 0.03f, c.G * 0.06f, c.B * 0.03f, 0.78f),
            PillHoverFill: new Color(c.R * 0.10f, c.G * 0.18f, c.B * 0.10f, 0.84f),
            PillActiveFill: new Color(c.R * 0.16f, c.G * 0.26f, c.B * 0.16f, 0.90f),
            ConfirmFill: new Color(c.R * 0.20f, c.G * 0.34f, c.B * 0.20f, 0.90f),
            TriangleFill: new Color(c.R * 0.03f, c.G * 0.06f, c.B * 0.03f, 0.56f),
            DrawerBackdrop: new Color(c.R * 0.03f, c.G * 0.06f, c.B * 0.03f, 0.80f),
            InputBackdrop: new Color(c.R * 0.03f, c.G * 0.06f, c.B * 0.03f, 0.64f),
            Shadow: new Color(0f, 0f, 0f, 0.88f),
            Warn: new Color(1.0f, 0.44f, 0.32f, 1.0f));
    }
}

internal static class CharacterCreatorHudArt
{
    private static readonly IReadOnlyDictionary<HudIconKind, Action<CanvasItem, Vector2, Color>> Icons =
        new Dictionary<HudIconKind, Action<CanvasItem, Vector2, Color>>
        {
            [HudIconKind.Sex] = DrawSex,
            [HudIconKind.Presets] = DrawPresets,
            [HudIconKind.Face] = DrawFace,
            [HudIconKind.HairBrows] = DrawHairBrows,
            [HudIconKind.Extras] = DrawExtras,
            [HudIconKind.Body] = DrawBody,
            [HudIconKind.Camera] = DrawCamera,
            [HudIconKind.Randomize] = DrawRandomize,
            [HudIconKind.Reset] = DrawReset,
            [HudIconKind.Rotate] = DrawReset,
            [HudIconKind.CloseUp] = DrawCloseUp,
            [HudIconKind.Medium] = DrawMedium,
            [HudIconKind.Cancel] = DrawCancel,
            [HudIconKind.Confirm] = DrawConfirm,
        };

    internal static Font ActiveFont() => HudStyle.Font ?? ThemeDB.FallbackFont;

    internal static void DrawHudIcon(CanvasItem canvas, HudIconKind kind, Vector2 center, Color color)
    {
        if (Icons.TryGetValue(kind, out var draw))
            draw(canvas, center, color);
    }

    private static void DrawSex(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawArc(new Vector2(cx - 2.5f, cy + 1f), 4.0f, 0f, MathF.Tau, 16, color, 1.3f, true);
        canvas.DrawLine(new Vector2(cx + 0.5f, cy - 2f), new Vector2(cx + 5.5f, cy - 6.5f), color, 1.3f, true);
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx + 2.5f, cy - 6.5f),
            new Vector2(cx + 5.5f, cy - 6.5f),
            new Vector2(cx + 5.5f, cy - 3.5f),
        }, color, 1.3f, true);
        canvas.DrawLine(new Vector2(cx - 2.5f, cy + 5f), new Vector2(cx - 2.5f, cy + 8f), color, 1.3f, true);
        canvas.DrawLine(new Vector2(cx - 4.5f, cy + 6.8f), new Vector2(cx - 0.5f, cy + 6.8f), color, 1.3f, true);
    }

    private static void DrawPresets(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        DrawSliderBarIcon(canvas, cx, cy - 5f, -3f, color);
        DrawSliderBarIcon(canvas, cx, cy, 3f, color);
        DrawSliderBarIcon(canvas, cx, cy + 5f, -1f, color);
    }

    private static void DrawFace(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx - 4f, cy + 7f),
            new Vector2(cx - 4f, cy + 4f),
            new Vector2(cx - 6f, cy + 2f),
            new Vector2(cx - 6f, cy - 1f),
            new Vector2(cx - 7.5f, cy - 2.5f),
            new Vector2(cx - 5.5f, cy - 5f),
            new Vector2(cx - 2f, cy - 7.5f),
            new Vector2(cx + 3f, cy - 7.5f),
            new Vector2(cx + 6.5f, cy - 4f),
            new Vector2(cx + 6f, cy + 1f),
            new Vector2(cx + 3.5f, cy + 4.5f),
            new Vector2(cx + 3.5f, cy + 7f),
        }, color, 1.3f, true);
    }

    private static void DrawHairBrows(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawArc(new Vector2(cx, cy - 1f), 7f, MathF.PI, MathF.Tau, 16, color, 2.2f, true);
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx - 7f, cy - 1f),
            new Vector2(cx - 6.5f, cy + 5f),
            new Vector2(cx - 4.5f, cy + 2.5f),
            new Vector2(cx - 3.5f, cy - 3f),
            new Vector2(cx, cy - 1.5f),
            new Vector2(cx + 3.5f, cy - 3f),
            new Vector2(cx + 4.5f, cy + 2.5f),
            new Vector2(cx + 6.5f, cy + 5f),
            new Vector2(cx + 7f, cy - 1f),
        }, color, 1.4f, true);
    }

    private static void DrawExtras(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        DrawFourPointStar(canvas, new Vector2(cx - 2.5f, cy - 2f), 5.5f, color);
        DrawFourPointStar(canvas, new Vector2(cx + 4.5f, cy + 4f), 3.6f, color);
    }

    private static void DrawBody(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx - 2.5f, cy - 7f),
            new Vector2(cx - 2.5f, cy - 4.5f),
            new Vector2(cx - 7f, cy - 2.5f),
            new Vector2(cx - 7.5f, cy + 6.5f),
        }, color, 1.3f, true);
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx + 2.5f, cy - 7f),
            new Vector2(cx + 2.5f, cy - 4.5f),
            new Vector2(cx + 7f, cy - 2.5f),
            new Vector2(cx + 7.5f, cy + 6.5f),
        }, color, 1.3f, true);
        canvas.DrawLine(new Vector2(cx - 4.5f, cy + 0.5f), new Vector2(cx - 4f, cy + 6.5f), color, 1.2f, true);
        canvas.DrawLine(new Vector2(cx + 4.5f, cy + 0.5f), new Vector2(cx + 4f, cy + 6.5f), color, 1.2f, true);
    }

    private static void DrawCamera(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawRect(new Rect2(cx - 7.5f, cy - 4.5f, 15f, 10f), color, false, 1.3f);
        canvas.DrawLine(new Vector2(cx - 3f, cy - 6.5f), new Vector2(cx + 3f, cy - 6.5f), color, 1.3f, true);
        canvas.DrawLine(new Vector2(cx - 3f, cy - 6.5f), new Vector2(cx - 4.5f, cy - 4.5f), color, 1.2f, true);
        canvas.DrawLine(new Vector2(cx + 3f, cy - 6.5f), new Vector2(cx + 4.5f, cy - 4.5f), color, 1.2f, true);
        canvas.DrawArc(new Vector2(cx, cy + 0.5f), 3.0f, 0f, MathF.Tau, 16, color, 1.3f, true);
    }

    private static void DrawRandomize(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        var top = new Vector2(cx, cy - 7f);
        var right = new Vector2(cx + 6.5f, cy - 3.5f);
        var bottomRight = new Vector2(cx + 6.5f, cy + 3.5f);
        var bottom = new Vector2(cx, cy + 7f);
        var bottomLeft = new Vector2(cx - 6.5f, cy + 3.5f);
        var left = new Vector2(cx - 6.5f, cy - 3.5f);
        var mid = new Vector2(cx, cy);
        canvas.DrawPolyline(new[] { top, right, bottomRight, bottom, bottomLeft, left, top }, color, 1.2f, true);
        canvas.DrawLine(left, mid, color, 1.1f, true);
        canvas.DrawLine(right, mid, color, 1.1f, true);
        canvas.DrawLine(mid, bottom, color, 1.1f, true);
        canvas.DrawCircle(new Vector2(cx, cy - 3.5f), 1.1f, color);
        canvas.DrawCircle(new Vector2(cx - 3.2f, cy + 2f), 1.0f, color);
        canvas.DrawCircle(new Vector2(cx + 3.2f, cy + 2f), 1.0f, color);
    }

    private static void DrawReset(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawArc(center, 5.5f, 0.45f, MathF.Tau - 0.55f, 18, color, 1.4f, true);
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx + 2.5f, cy - 6.2f),
            new Vector2(cx + 5.5f, cy - 3.2f),
            new Vector2(cx + 2.0f, cy - 2.4f),
        }, color, 1.3f, true);
    }

    private static void DrawCloseUp(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawArc(new Vector2(cx - 1.5f, cy - 1.5f), 4.8f, 0f, MathF.Tau, 18, color, 1.4f, true);
        canvas.DrawLine(new Vector2(cx + 2f, cy + 2f), new Vector2(cx + 6.5f, cy + 6.5f), color, 1.6f, true);
    }

    private static void DrawMedium(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawLine(new Vector2(cx - 6.5f, cy), new Vector2(cx + 6.5f, cy), color, 1.4f, true);
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx - 3.5f, cy - 3f),
            new Vector2(cx - 6.5f, cy),
            new Vector2(cx - 3.5f, cy + 3f),
        }, color, 1.3f, true);
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx + 3.5f, cy - 3f),
            new Vector2(cx + 6.5f, cy),
            new Vector2(cx + 3.5f, cy + 3f),
        }, color, 1.3f, true);
    }

    private static void DrawCancel(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawLine(new Vector2(cx - 5f, cy - 5f), new Vector2(cx + 5f, cy + 5f), color, 1.6f, true);
        canvas.DrawLine(new Vector2(cx + 5f, cy - 5f), new Vector2(cx - 5f, cy + 5f), color, 1.6f, true);
    }

    private static void DrawConfirm(CanvasItem canvas, Vector2 center, Color color)
    {
        var cx = (float)center.X;
        var cy = (float)center.Y;
        canvas.DrawPolyline(new[]
        {
            new Vector2(cx - 6f, cy + 0.5f),
            new Vector2(cx - 1.5f, cy + 5f),
            new Vector2(cx + 6.5f, cy - 4.5f),
        }, color, 1.8f, true);
    }

    private static void DrawSliderBarIcon(CanvasItem canvas, float cx, float y, float knobOffset, Color color)
    {
        canvas.DrawLine(new Vector2(cx - 8f, y), new Vector2(cx + 8f, y), color, 1.2f, true);
        canvas.DrawCircle(new Vector2(cx + knobOffset, y), 2.1f, color);
    }

    private static void DrawFourPointStar(CanvasItem canvas, Vector2 c, float r, Color color)
    {
        var inner = r * 0.30f;
        canvas.DrawColoredPolygon(new[]
        {
            new Vector2((float)c.X, (float)c.Y - r),
            new Vector2((float)c.X + inner, (float)c.Y - inner),
            new Vector2((float)c.X + r, (float)c.Y),
            new Vector2((float)c.X + inner, (float)c.Y + inner),
            new Vector2((float)c.X, (float)c.Y + r),
            new Vector2((float)c.X - inner, (float)c.Y + inner),
            new Vector2((float)c.X - r, (float)c.Y),
            new Vector2((float)c.X - inner, (float)c.Y - inner),
        }, color);
    }

    internal static Vector2[] BuildChamferedRect(float w, float h, float cut)
    {
        var c = MathF.Min(cut, MathF.Min(w, h) * 0.3f);
        return
        [
            new Vector2(c, 0.5f),
            new Vector2(w - c, 0.5f),
            new Vector2(w - 0.5f, c),
            new Vector2(w - 0.5f, h - c),
            new Vector2(w - c, h - 0.5f),
            new Vector2(c, h - 0.5f),
            new Vector2(0.5f, h - c),
            new Vector2(0.5f, c),
        ];
    }
    internal static StyleBoxFlat CreateFlatBorderStyle(Color bg, Color border, int borderWidth, int padding) => new()
    {
        BgColor = bg,
        BorderColor = border,
        BorderWidthLeft = borderWidth,
        BorderWidthTop = borderWidth,
        BorderWidthRight = borderWidth,
        BorderWidthBottom = borderWidth,
        CornerRadiusTopLeft = 3,
        CornerRadiusTopRight = 3,
        CornerRadiusBottomRight = 3,
        CornerRadiusBottomLeft = 3,
        ContentMarginLeft = padding,
        ContentMarginRight = padding,
        ContentMarginTop = 2,
        ContentMarginBottom = 2,
    };


    internal static void ApplyShadowedLabel(Label label, int fontSize, Color color, Color shadow)
    {
        label.AddThemeFontOverride("font", ActiveFont());
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_shadow_color", shadow);
        label.AddThemeConstantOverride("shadow_offset_x", 1);
        label.AddThemeConstantOverride("shadow_offset_y", 2);
        label.AddThemeConstantOverride("shadow_outline_size", 3);
    }
}
