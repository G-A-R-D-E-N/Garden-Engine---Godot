using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Ui.PipBoy.Games;
using Radicle.Interop;

namespace OpenCommonwealth.UI.PipBoy;

public sealed partial class SwfHolotapeCanvas : Control
{
    private const byte FillSolid = 0x00;
    private const byte FillLinearGradient = 0x10;
    private const byte FillRadialGradient = 0x12;
    private const byte FillFocalRadialGradient = 0x13;
    private const byte FillBitmapFirst = 0x40;
    private const byte FillBitmapLast = 0x43;

    private readonly SwfHolotapeSession _session;
    private readonly Dictionary<ushort, ImageTexture?> _bitmapCache = new();
    private readonly Font _fallbackFont;
    private readonly Color _backdropColor = new(0.02f, 0.05f, 0.03f, 1.0f);
    private int _cachedArtRevision = -1;
    private float _fitScale = 1.0f;
    private Vector2 _fitOffset = Vector2.Zero;

    public bool PhosphorTint { get; set; }

    public Color PhosphorColor { get; set; } = PipBoyStyle.Accent;

    public SwfHolotapeCanvas(SwfHolotapeSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _fallbackFont = new SystemFont { FontNames = new[] { "Share-TechMono", "Consolas", "Courier New", "monospace" } };
        MouseFilter = MouseFilterEnum.Pass;
        FocusMode = FocusModeEnum.None;
        ClipContents = true;
    }

    public Vector2 ViewportToStage(Vector2 localPosition)
    {
        UpdateFit();
        var scale = MathF.Max(_fitScale, 0.0001f);
        return (localPosition - _fitOffset) / scale;
    }

    public override void _Draw()
    {
        UpdateFit();
        DrawRect(new Rect2(Vector2.Zero, Size), _backdropColor, filled: true);

        if (_cachedArtRevision != _session.ArtRevision)
        {
            _bitmapCache.Clear();
            _cachedArtRevision = _session.ArtRevision;
        }

        var snapshot = _session.CurrentSnapshot;
        if (snapshot is null)
            return;

        var fitTransform = new Transform2D(
            new Vector2(_fitScale, 0.0f),
            new Vector2(0.0f, _fitScale),
            _fitOffset);

        for (var i = 0; i < snapshot.Entries.Count; i++)
        {
            var entry = snapshot.Entries[i];
            if (entry.ClipDepth > 0)
                continue;
            if (!_session.IsEntryVisible(i, out var effectiveAlpha))
                continue;

            var entryTransform = fitTransform * ToTransform(entry.Matrix);

            if (entry.Kind == RuntimeEntryKind.Shape)
            {
                var shape = _session.GetDrawnShape(i);
                if (shape is null && !_session.TryGetShape(entry.CharacterId, out shape))
                    continue;
                DrawShape(shape, entryTransform, entry.Colour, effectiveAlpha);
            }
            else if (entry.Kind == RuntimeEntryKind.Bitmap)
            {
                if (_session.TryGetBitmap(entry.CharacterId, out var bitmap))
                    DrawBitmap(bitmap, entryTransform, entry.Colour, effectiveAlpha);
            }
            else if (entry.Kind == RuntimeEntryKind.Text)
            {
                DrawTextRuns(entry, entryTransform, effectiveAlpha);
            }
        }
    }

    private void UpdateFit()
    {
        var stageW = (float)Math.Max(_session.StageWidth, 1.0);
        var stageH = (float)Math.Max(_session.StageHeight, 1.0);
        var viewW = MathF.Max((float)Size.X, 1.0f);
        var viewH = MathF.Max((float)Size.Y, 1.0f);
        _fitScale = MathF.Min(viewW / stageW, viewH / stageH);
        _fitOffset = new Vector2((viewW - stageW * _fitScale) * 0.5f, (viewH - stageH * _fitScale) * 0.5f);
    }

    private void DrawShape(RuntimeArtShape shape, Transform2D transform, double[] colour, double alpha)
    {
        DrawSetTransformMatrix(transform);

        foreach (var fill in shape.Fills)
        {
            var tint = ResolveFillColor(fill, colour, alpha);
            if (fill.Kind >= FillBitmapFirst && fill.Kind <= FillBitmapLast && !fill.BitmapMissing)
            {
                if (GetBitmapTexture(fill.BitmapId) is { } tex)
                {
                    DrawBitmapFill(tex, fill, tint);
                    continue;
                }
            }
            if (tint.A <= 0.002f)
                continue;
            foreach (var contour in fill.Contours)
                DrawFilledContour(contour, tint);
        }

        foreach (var line in shape.Lines)
        {
            var strokeColor = ToGodotColor(SwfHolotapeSession.ApplyColorTransform(line.Color, colour, alpha, hasExplicitAlpha: true));
            if (strokeColor.A <= 0.002f)
                continue;
            var width = (float)Math.Max(line.Width, 1.0);
            foreach (var contour in line.Contours)
                DrawContourLine(contour, strokeColor, width);
        }

        DrawSetTransformMatrix(Transform2D.Identity);
    }

    private void DrawBitmap(RuntimeArtBitmap bitmap, Transform2D transform, double[] colour, double alpha)
    {
        if (GetBitmapTexture(bitmap.CharacterId) is not { } tex)
            return;
        var tint = ToGodotColor(SwfHolotapeSession.ApplyColorTransform(0xFFFFFFFFu, colour, alpha, hasExplicitAlpha: true));
        if (tint.A <= 0.002f)
            return;
        DrawSetTransformMatrix(transform);
        DrawTextureRect(tex, new Rect2(Vector2.Zero, new Vector2(bitmap.Width, bitmap.Height)), tile: false, tint);
        DrawSetTransformMatrix(Transform2D.Identity);
    }

    private void DrawBitmapFill(ImageTexture tex, RuntimeArtFill fill, Color tint)
    {
        if (tint.A <= 0.002f)
            return;
        var texSize = tex.GetSize();
        if (texSize.X <= 0.0f || texSize.Y <= 0.0f)
            return;
        foreach (var contour in fill.Contours)
        {
            if (contour.Points.Length < 6)
                continue;
            var points = ToPoints(contour.Points);
            var minX = points[0].X;
            var maxX = points[0].X;
            var minY = points[0].Y;
            var maxY = points[0].Y;
            for (var i = 1; i < points.Length; i++)
            {
                if (points[i].X < minX) minX = points[i].X;
                if (points[i].X > maxX) maxX = points[i].X;
                if (points[i].Y < minY) minY = points[i].Y;
                if (points[i].Y > maxY) maxY = points[i].Y;
            }
            var rect = new Rect2(minX, minY, Math.Max(maxX - minX, 1.0f), Math.Max(maxY - minY, 1.0f));
            DrawTextureRect(tex, rect, tile: fill.Kind == 0x40 || fill.Kind == 0x42, tint);
        }
    }

    private void DrawTextRuns(RuntimeSnapshotEntry entry, Transform2D transform, double alpha)
    {
        if (entry.Runs.Count == 0)
            return;

        DrawSetTransformMatrix(transform);
        foreach (var run in entry.Runs)
        {
            if (run.Glyphs.Count == 0)
                continue;
            // RuntimeTextRun.Color is packed as 0x00RRGGBB; opacity comes from entry alpha and color transform.
            var textColor = ToGodotColor(SwfHolotapeSession.ApplyColorTransform(run.Color, entry.Colour, alpha, hasExplicitAlpha: false));
            if (textColor.A <= 0.002f)
                continue;
            var fontSize = Math.Max(6, (int)Math.Round(run.FontSize));

            if (run.FontId != 0 && _session.TryGetFont(run.FontId, out var artFont))
            {
                DrawVectorRun(run, artFont, textColor);
                continue;
            }

            var chars = new char[run.Glyphs.Count];
            for (var i = 0; i < run.Glyphs.Count; i++)
            {
                var id = run.Glyphs[i].GlyphId;
                chars[i] = id == 0 ? ' ' : (char)id;
            }
            var text = new string(chars).TrimEnd('\r', '\n');
            if (text.Length == 0)
                continue;
            var baseline = new Vector2((float)run.X, (float)(run.Y + run.FontSize * 0.82));
            DrawString(_fallbackFont, baseline, text, HorizontalAlignment.Left, width: -1, fontSize, textColor);
        }
        DrawSetTransformMatrix(Transform2D.Identity);
    }

    private void DrawVectorRun(RuntimeTextRun run, RuntimeArtFont artFont, Color color)
    {
        var scale = (float)Math.Max(run.FontSize, 1.0);
        var glyphCount = artFont.Glyphs.Count;
        foreach (var glyph in run.Glyphs)
        {
            if (glyph.GlyphId >= glyphCount)
                continue;
            var shape = artFont.Glyphs[glyph.GlyphId];
            var origin = new Vector2((float)glyph.X, (float)run.Y);
            foreach (var fill in shape.Fills)
            {
                foreach (var contour in fill.Contours)
                {
                    if (contour.Points.Length < 6)
                        continue;
                    var pts = new Vector2[contour.Points.Length / 2];
                    for (var i = 0; i < pts.Length; i++)
                        pts[i] = origin + new Vector2((float)contour.Points[i * 2] * scale, (float)contour.Points[i * 2 + 1] * scale);
                    DrawRawPolygon(pts, color);
                }
            }
        }
    }

    private void DrawFilledContour(RuntimeArtContour contour, Color color)
    {
        if (contour.Points.Length < 6)
            return;
        var points = ToPoints(contour.Points);
        DrawRawPolygon(points, color);
    }

    private void DrawRawPolygon(Vector2[] points, Color color)
    {
        if (points.Length < 3)
            return;
        var triangles = Geometry2D.TriangulatePolygon(points);
        if (triangles.Length >= 3)
        {
            var triVerts = new Vector2[3];
            var triColors = new Color[] { color, color, color };
            for (var i = 0; i + 2 < triangles.Length; i += 3)
            {
                triVerts[0] = points[triangles[i]];
                triVerts[1] = points[triangles[i + 1]];
                triVerts[2] = points[triangles[i + 2]];
                DrawPolygon(triVerts, triColors);
            }
            return;
        }
        // Fallback triangle fan keeps degenerate contours visible without throwing in Godot.
        var fan = new Vector2[3];
        var fanColors = new Color[] { color, color, color };
        for (var i = 1; i + 1 < points.Length; i++)
        {
            fan[0] = points[0];
            fan[1] = points[i];
            fan[2] = points[i + 1];
            DrawPolygon(fan, fanColors);
        }
    }

    private void DrawContourLine(RuntimeArtContour contour, Color color, float width)
    {
        if (contour.Points.Length < 4)
            return;
        var count = contour.Points.Length / 2;
        var pts = new Vector2[contour.Closed ? count + 1 : count];
        for (var i = 0; i < count; i++)
            pts[i] = new Vector2((float)contour.Points[i * 2], (float)contour.Points[i * 2 + 1]);
        if (contour.Closed)
            pts[count] = pts[0];
        DrawPolyline(pts, color, width, antialiased: false);
    }

    private Color ResolveFillColor(RuntimeArtFill fill, double[] colour, double alpha)
    {
        uint argb = fill.Color;
        if ((fill.Kind == FillLinearGradient || fill.Kind == FillRadialGradient || fill.Kind == FillFocalRadialGradient) && fill.Stops.Count > 0)
            argb = AverageStops(fill.Stops);
        else if (fill.Kind != FillSolid && fill.Stops.Count > 0)
            argb = fill.Stops[0].Color;
        return ToGodotColor(SwfHolotapeSession.ApplyColorTransform(argb, colour, alpha, hasExplicitAlpha: true));
    }

    private static uint AverageStops(IReadOnlyList<RuntimeArtStop> stops)
    {
        double a = 0.0, r = 0.0, g = 0.0, b = 0.0;
        for (var i = 0; i < stops.Count; i++)
        {
            var c = stops[i].Color;
            a += (c >> 24) & 0xFF;
            r += (c >> 16) & 0xFF;
            g += (c >> 8) & 0xFF;
            b += c & 0xFF;
        }
        var n = Math.Max(stops.Count, 1);
        return ((uint)Math.Clamp(Math.Round(a / n), 0, 255) << 24)
             | ((uint)Math.Clamp(Math.Round(r / n), 0, 255) << 16)
             | ((uint)Math.Clamp(Math.Round(g / n), 0, 255) << 8)
             | (uint)Math.Clamp(Math.Round(b / n), 0, 255);
    }

    private ImageTexture? GetBitmapTexture(ushort characterId)
    {
        if (_bitmapCache.TryGetValue(characterId, out var cached))
            return cached;
        if (!_session.TryGetBitmap(characterId, out var bitmap) || bitmap.Png.Length == 0)
            return _bitmapCache[characterId] = null;
        var image = new Image();
        if (image.LoadPngFromBuffer(bitmap.Png) != Error.Ok || image.IsEmpty())
            return _bitmapCache[characterId] = null;
        return _bitmapCache[characterId] = ImageTexture.CreateFromImage(image);
    }

    private Color ToGodotColor(SwfRgba rgba)
    {
        if (!PhosphorTint)
            return new Color(rgba.R, rgba.G, rgba.B, rgba.A);
        var luma = 0.299f * rgba.R + 0.587f * rgba.G + 0.114f * rgba.B;
        return new Color(PhosphorColor.R * luma, PhosphorColor.G * luma, PhosphorColor.B * luma, rgba.A);
    }

    private static Vector2[] ToPoints(double[] raw)
    {
        var pts = new Vector2[raw.Length / 2];
        for (var i = 0; i < pts.Length; i++)
            pts[i] = new Vector2((float)raw[i * 2], (float)raw[i * 2 + 1]);
        return pts;
    }

    private static Transform2D ToTransform(double[] m) =>
        m.Length >= 6
            ? new Transform2D(
                new Vector2((float)m[0], (float)m[1]),
                new Vector2((float)m[2], (float)m[3]),
                new Vector2((float)m[4], (float)m[5]))
            : Transform2D.Identity;
}
