using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.Services.Worldspace;

public readonly record struct BorderPoint(double X, double Y);

public sealed class WorldspaceBorderGuard
{
    public const string IniSettingKey = "bBorderRegionsEnabled";
    public const string BlockedMessage = "You cannot go that way.";
    public const double DefaultMessageCooldownSeconds = 3.0;

    private readonly List<BorderPoint[]> _polygons = [];
    private double _minX = double.NegativeInfinity;
    private double _minY = double.NegativeInfinity;
    private double _maxX = double.PositiveInfinity;
    private double _maxY = double.PositiveInfinity;
    private bool _hasBounds;
    private double _lastMessageTime = double.NegativeInfinity;

    public bool Enabled { get; set; } = true;
    public bool HasBounds => _hasBounds;
    public bool HasPolygons => _polygons.Count > 0;
    public double MinX => _minX;
    public double MinY => _minY;
    public double MaxX => _maxX;
    public double MaxY => _maxY;

    public static bool ReadEnabledFromIni(Func<string, string?> lookup, bool fallback = true)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        var raw = lookup(IniSettingKey);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        raw = raw.Trim();
        if (raw == "0" || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)) return false;
        if (raw == "1" || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)) return true;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) ? num != 0.0 : fallback;
    }

    public void SetBounds(double minX, double minY, double maxX, double maxY)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(minY) || !double.IsFinite(maxX) || !double.IsFinite(maxY)
            || maxX <= minX || maxY <= minY)
        {
            _hasBounds = false;
            return;
        }
        _minX = minX;
        _minY = minY;
        _maxX = maxX;
        _maxY = maxY;
        _hasBounds = true;
    }

    public void SetBorderPolygons(IEnumerable<BorderPoint[]>? polygons)
    {
        _polygons.Clear();
        if (polygons is null) return;
        foreach (var poly in polygons)
            if (poly is { Length: >= 3 })
                _polygons.Add(poly);
    }

    public bool CheckAndClamp(double x, double y, double nowSeconds, out double clampedX, out double clampedY, out bool showMessage)
    {
        clampedX = x;
        clampedY = y;
        showMessage = false;
        if (!Enabled || (!_hasBounds && _polygons.Count == 0)) return false;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;

        bool blocked = false;
        if (_polygons.Count > 0)
        {
            if (!InsideAnyPolygon(x, y))
            {
                (clampedX, clampedY) = NearestPolygonPoint(x, y);
                blocked = true;
            }
        }
        else if (_hasBounds)
        {
            double nx = Math.Clamp(x, _minX, _maxX);
            double ny = Math.Clamp(y, _minY, _maxY);
            if (nx != x || ny != y)
            {
                clampedX = nx;
                clampedY = ny;
                blocked = true;
            }
        }

        if (blocked && nowSeconds - _lastMessageTime >= DefaultMessageCooldownSeconds)
        {
            _lastMessageTime = nowSeconds;
            showMessage = true;
        }
        return blocked;
    }

    private bool InsideAnyPolygon(double x, double y)
    {
        for (int i = 0; i < _polygons.Count; i++)
            if (PointInPolygon(_polygons[i], x, y))
                return true;
        return false;
    }

    private static bool PointInPolygon(BorderPoint[] poly, double x, double y)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            if (PointOnSegment(a, b, x, y)) return true;
            bool intersects = (a.Y > y) != (b.Y > y)
                && x < (b.X - a.X) * (y - a.Y) / ((b.Y - a.Y) + 1e-12) + a.X;
            if (intersects) inside = !inside;
        }
        return inside;
    }

    private static bool PointOnSegment(BorderPoint a, BorderPoint b, double x, double y)
    {
        const double epsilon = 1e-9;
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq <= epsilon * epsilon)
            return (x - a.X) * (x - a.X) + (y - a.Y) * (y - a.Y) <= epsilon * epsilon;
        double cross = (x - a.X) * dy - (y - a.Y) * dx;
        if (cross * cross > epsilon * epsilon * lenSq) return false;
        double dot = (x - a.X) * dx + (y - a.Y) * dy;
        return dot >= -epsilon * Math.Sqrt(lenSq) && dot <= lenSq + epsilon * Math.Sqrt(lenSq);
    }

    private (double X, double Y) NearestPolygonPoint(double x, double y)
    {
        double bestDistSq = double.PositiveInfinity;
        double bestX = x;
        double bestY = y;
        for (int p = 0; p < _polygons.Count; p++)
        {
            var poly = _polygons[p];
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                var a = poly[j];
                var b = poly[i];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                double t = lenSq > 1e-12 ? Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / lenSq, 0.0, 1.0) : 0.0;
                double px = a.X + dx * t;
                double py = a.Y + dy * t;
                double distSq = (x - px) * (x - px) + (y - py) * (y - py);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestX = px;
                    bestY = py;
                }
            }
        }
        return (bestX, bestY);
    }
}
