namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Lists;

public static class MapCamera
{
    public const double WheelStepT = 0.15;
    public const double StickZoomPerStep = 0.05;
    public const double StickStepSeconds = 1.0 / 30.0;
    public const double ArrowPixels = 30;
    public const double Deadzone = 0.2;
    private const double LocalPanScale = 2.75;
    private const double WorldPanScale = 1.0;
    public const double LocalDragMultiplier = LocalPanScale;
    public const double WorldDragMultiplier = WorldPanScale;
    public const double TopInset = 30;
    public const double SideInset = 10;
    public const double LabelGap = 10;

    public static double DragMultiplier(MapView view) => view == MapView.Local ? LocalDragMultiplier : WorldDragMultiplier;

    public const double LevelAheadSquared = 1e-6;

    public static double Heading(double aheadX, double aheadZ, double last) =>
        double.IsFinite(aheadX) && double.IsFinite(aheadZ) && aheadX * aheadX + aheadZ * aheadZ >= LevelAheadSquared ? Math.Atan2(aheadX, -aheadZ) : last;

    public static double Axis(double value) => double.IsFinite(value) && Math.Abs(value) >= Deadzone ? Math.Clamp(value, -1, 1) : 0;

    public static void ZoomNotch(MapModel map, bool zoomIn, double? anchorX = null, double? anchorY = null) =>
        map.StepZoomT(zoomIn ? WheelStepT : -WheelStepT, anchorX, anchorY);

    public static void PanArrow(MapModel map, double directionX, double directionY)
    {
        if (!double.IsFinite(directionX) || !double.IsFinite(directionY)) return;
        map.DragByScreen(-Math.Sign(directionX) * ArrowPixels, -Math.Sign(directionY) * ArrowPixels);
    }

    public static bool ZoomStick(MapModel map, double amount, double seconds)
    {
        amount = Axis(amount);
        if (amount == 0 || !(seconds > 0) || !double.IsFinite(seconds)) return false;
        var before = map.ZoomT;
        map.StepZoomT(amount * StickZoomPerStep * seconds / StickStepSeconds);
        return map.ZoomT != before;
    }

    public static void Drag(MapModel map, MapView view, double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return;
        map.DragByScreen(dx, dy, DragMultiplier(view));
    }

    public static (double X, double Y) ClampToEdge(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !(width > 0) || !(height > 0)) return (width / 2, height / 2);
        if (x >= 0 && x <= width && y >= 0 && y <= height) return (x, y);
        double cx = width / 2, cy = height / 2;
        double left = SideInset, right = width - SideInset, top = TopInset, bottom = height - SideInset;
        if (left > right) left = right = cx;
        if (top > bottom) top = bottom = cy;
        var dx = x - cx;
        var dy = y - cy;
        var tx = dx > 0 ? (right - cx) / dx : dx < 0 ? (left - cx) / dx : double.PositiveInfinity;
        var ty = dy > 0 ? (bottom - cy) / dy : dy < 0 ? (top - cy) / dy : double.PositiveInfinity;
        var t = Math.Min(Math.Min(tx, ty), 1);
        return (cx + dx * t, cy + dy * t);
    }

    public static MapLabelBox PlaceLabel(double anchorX, double anchorY, double width, double height, double viewWidth, double viewHeight)
    {
        var x = Math.Clamp(anchorX - width / 2, 0, Math.Max(0, viewWidth - width));
        var y = anchorY + LabelGap;
        if (y + height > viewHeight) y = anchorY - LabelGap - height;
        y = Math.Clamp(y, 0, Math.Max(0, viewHeight - height));
        return new MapLabelBox(x, y);
    }
}

public sealed record SupplyLineMapSpan(string FromId, string ToId, double FromX, double FromY, double ToX, double ToY);

public static class SupplyLineMap
{
    public static IReadOnlyList<SupplyLineMapSpan> Spans(MapMarker markerA, MapMarker markerB) => Span(markerA, markerB) is { } span ? [span] : [];

    public static SupplyLineMapSpan? Span(MapMarker markerA, MapMarker markerB) =>
        markerA is { } && markerB is { } && markerA.Id != markerB.Id && double.IsFinite(markerA.X + markerA.Y + markerB.X + markerB.Y)
            ? new SupplyLineMapSpan(markerA.Id, markerB.Id, markerA.X, markerA.Y, markerB.X, markerB.Y)
            : null;
}

public sealed class MapModel : IPipBoyTabSource
{
    public const double SpecGutter = 0.06;
    public const string SatelliteHint = "Satellite";
    public const string IsometricHint = "Isometric";
    public const double TiltYaw = Math.PI / 4;
    public const double TiltPitch = 35 * Math.PI / 180;

    private static readonly double TiltCos = Math.Cos(TiltYaw);
    private static readonly double TiltSin = Math.Sin(TiltYaw);
    private static readonly double TiltSquash = Math.Sin(TiltPitch);
    private static readonly double TiltRise = Math.Cos(TiltPitch);

    private readonly List<MapMarker> _markers;
    private readonly List<(string FromId, string ToId)> _supplyLinks = [];
    private readonly HashSet<string> _hiddenTypes = new();
    private string[] _tokens = Array.Empty<string>();
    private readonly double _minZoom;
    private readonly bool _fill;
    private bool _isometric;

    public MapModel(MapBounds bounds, double viewWidth, double viewHeight, IEnumerable<MapMarker>? markers = null,
                    double minZoom = 0.05, double maxZoom = 16, bool fill = false)
    {
        if (!(bounds.Width > 0) || !(bounds.Height > 0)) throw new ArgumentOutOfRangeException(nameof(bounds));
        if (!(viewWidth > 0) || !(viewHeight > 0)) throw new ArgumentOutOfRangeException(nameof(viewWidth));
        if (!(minZoom > 0) || !(maxZoom >= minZoom)) throw new ArgumentOutOfRangeException(nameof(minZoom));
        Bounds = bounds;
        ViewWidth = viewWidth;
        ViewHeight = viewHeight;
        _minZoom = minZoom;
        _fill = fill;
        MaxZoom = maxZoom;
        _markers = (markers ?? Array.Empty<MapMarker>()).ToList();
        Zoom = Math.Clamp(Math.Min(viewWidth / bounds.Width, viewHeight / bounds.Height), MinZoom, maxZoom);
        CenterX = (bounds.MinX + bounds.MaxX) / 2;
        CenterY = (bounds.MinY + bounds.MaxY) / 2;
        Clamp();
    }

    public PipBoyTab Tab => PipBoyTab.Map;

    public MapBounds Bounds { get; }

    public double ViewWidth { get; private set; }

    public double ViewHeight { get; private set; }

    public double MinZoom => _fill ? Math.Min(MaxZoom, Math.Max(SpanX / Bounds.Width, SpanY / Bounds.Height)) : _minZoom;

    public bool Isometric
    {
        get => _isometric;
        set
        {
            _isometric = value;
            SetZoom(Zoom);
        }
    }

    public Func<double, double, double>? Height { get; set; }

    public double CentreHeight => Height?.Invoke(CenterX, CenterY) ?? 0;

    public double SpanX => _isometric ? ViewWidth * TiltCos + ViewHeight / TiltSquash * TiltSin : ViewWidth;

    public double SpanY => _isometric ? ViewWidth * TiltSin + ViewHeight / TiltSquash * TiltCos : ViewHeight;

    public MapBounds Seen => new(CenterX - SpanX / (2 * Zoom), CenterY - SpanY / (2 * Zoom), CenterX + SpanX / (2 * Zoom), CenterY + SpanY / (2 * Zoom));

    public double ScreenHeading
    {
        get
        {
            if (!_isometric) return PlayerHeading;
            var (x, y) = (Math.Sin(PlayerHeading), -Math.Cos(PlayerHeading));
            return Math.Atan2(x * TiltCos - y * TiltSin, -(x * TiltSin + y * TiltCos) * TiltSquash);
        }
    }

    public ((double X, double Y, double Z) Right, (double X, double Y, double Z) Up, (double X, double Y, double Z) Back) CameraAxes =>
        _isometric
            ? ((TiltCos, 0, -TiltSin), (-TiltSin * TiltSquash, TiltRise, -TiltCos * TiltSquash), (TiltSin * TiltRise, TiltSquash, TiltCos * TiltRise))
            : ((1, 0, 0), (0, 0, -1), (0, 1, 0));

    public double MaxZoom { get; }

    public double Zoom { get; private set; }

    public double GutterFraction { get; set; }

    public double ZoomT => MaxZoom > MinZoom ? (Zoom - MinZoom) / (MaxZoom - MinZoom) : 0;

    public double CenterX { get; private set; }

    public double CenterY { get; private set; }

    public double? PlayerX { get; private set; }

    public double? PlayerY { get; private set; }

    public double PlayerHeading { get; private set; }

    public string? SelectedId { get; private set; }

    public string? CurrentKey => SelectedId;

    public IReadOnlyList<string> Types => _markers.Select(m => m.Type).Distinct().ToArray();

    public bool ShowUndiscovered { get; set; }

    public IReadOnlyList<MapMarker> VisibleMarkers =>
        _markers.Where(m => (m.OnMapList || ShowUndiscovered) && !_hiddenTypes.Contains(m.Type) && ListSearch.Matches(m.Name, _tokens)).ToArray();

    public IReadOnlyList<SupplyLineMapSpan> SupplyLines => _supplyLinks
        .Select(link => (Marker(link.FromId), Marker(link.ToId)))
        .Where(pair => pair.Item1 is not null && pair.Item2 is not null)
        .Select(pair => SupplyLineMap.Span(pair.Item1!, pair.Item2!))
        .OfType<SupplyLineMapSpan>().ToArray();

    public void SetSupplyLines(IEnumerable<(string FromId, string ToId)> links)
    {
        _supplyLinks.Clear();
        if (links is null) return;
        foreach (var link in links)
            if (link.FromId.Length > 0 && link.ToId.Length > 0 && link.FromId != link.ToId && !_supplyLinks.Contains(link)) _supplyLinks.Add(link);
    }

    public void SetViewport(double width, double height)
    {
        if (!(width > 0) || !(height > 0)) return;
        var t = ZoomT;
        ViewWidth = width;
        ViewHeight = height;
        if (_fill) SetZoomT(t);
        Clamp();
    }

    public (double X, double Y) PlaneToScreen(double x, double y)
    {
        if (!_isometric) return ((x - CenterX) * Zoom + ViewWidth / 2, (y - CenterY) * Zoom + ViewHeight / 2);
        var (dx, dy) = (x - CenterX, y - CenterY);
        return ((dx * TiltCos - dy * TiltSin) * Zoom + ViewWidth / 2, (dx * TiltSin + dy * TiltCos) * TiltSquash * Zoom + ViewHeight / 2);
    }

    public (double X, double Y) WorldToScreen(double x, double y)
    {
        var (sx, sy) = PlaneToScreen(x, y);
        return _isometric && Height is { } height ? (sx, sy - (height(x, y) - height(CenterX, CenterY)) * TiltRise * Zoom) : (sx, sy);
    }

    public (double X, double Y) ScreenToWorld(double x, double y)
    {
        if (!_isometric) return ((x - ViewWidth / 2) / Zoom + CenterX, (y - ViewHeight / 2) / Zoom + CenterY);
        var lift = 0.0;
        var (wx, wy) = (CenterX, CenterY);
        for (var pass = 0; pass < (Height is null ? 1 : LiftPasses); pass++)
        {
            var (gx, gy) = Ground((x - ViewWidth / 2) / Zoom, (y + lift - ViewHeight / 2) / Zoom);
            (wx, wy) = (gx + CenterX, gy + CenterY);
            lift = Height is { } height ? (height(wx, wy) - height(CenterX, CenterY)) * TiltRise * Zoom : 0;
        }
        return (wx, wy);
    }

    private const int LiftPasses = 8;

    private (double X, double Y) Ground(double u, double v) =>
        _isometric ? (u * TiltCos + v / TiltSquash * TiltSin, -u * TiltSin + v / TiltSquash * TiltCos) : (u, v);

    public void PanByWorld(double dx, double dy)
    {
        CenterX += dx;
        CenterY += dy;
        Clamp();
    }

    public void DragByScreen(double dx, double dy)
    {
        var (x, y) = Ground(-dx / Zoom, -dy / Zoom);
        PanByWorld(x, y);
    }

    public void DragByScreen(double dx, double dy, double multiplier)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(multiplier)) return;
        var (x, y) = Ground(-dx * multiplier / Zoom, -dy * multiplier / Zoom);
        PanByWorld(x, y);
    }

    public void CenterOn(double x, double y)
    {
        CenterX = x;
        CenterY = y;
        Clamp();
    }

    public void SetZoom(double zoom, double? anchorX = null, double? anchorY = null)
    {
        if (!double.IsFinite(zoom)) return;
        var ax = anchorX ?? ViewWidth / 2;
        var ay = anchorY ?? ViewHeight / 2;
        var (bx, by) = Ground((ax - ViewWidth / 2) / Zoom, (ay - ViewHeight / 2) / Zoom);
        var (wx, wy) = (bx + CenterX, by + CenterY);
        Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var (nx, ny) = Ground((ax - ViewWidth / 2) / Zoom, (ay - ViewHeight / 2) / Zoom);
        CenterX = wx - nx;
        CenterY = wy - ny;
        Clamp();
    }

    public void ZoomBy(double factor, double? anchorX = null, double? anchorY = null)
    {
        if (factor > 0 && double.IsFinite(factor)) SetZoom(Zoom * factor, anchorX, anchorY);
    }

    public void SetZoomT(double t, double? anchorX = null, double? anchorY = null)
    {
        if (double.IsFinite(t)) SetZoom(MinZoom + Math.Clamp(t, 0, 1) * (MaxZoom - MinZoom), anchorX, anchorY);
    }

    public void StepZoomT(double delta, double? anchorX = null, double? anchorY = null)
    {
        if (double.IsFinite(delta)) SetZoomT(ZoomT + delta, anchorX, anchorY);
    }

    public void SetPlayer(double x, double y, double heading = 0)
    {
        PlayerX = x;
        PlayerY = y;
        PlayerHeading = double.IsFinite(heading) ? heading : 0;
    }

    public bool CenterOnPlayer()
    {
        if (PlayerX is not { } x || PlayerY is not { } y) return false;
        CenterOn(x, y);
        return true;
    }

    public void SetSearch(string? query) => _tokens = ListSearch.Tokenize(query);

    public void SetTypeVisible(string type, bool visible)
    {
        if (visible) _hiddenTypes.Remove(type);
        else _hiddenTypes.Add(type);
    }

    public bool IsTypeVisible(string type) => !_hiddenTypes.Contains(type);

    public void Upsert(MapMarker marker)
    {
        var index = _markers.FindIndex(m => m.Id == marker.Id);
        if (index >= 0) _markers[index] = marker;
        else _markers.Add(marker);
    }

    public bool Remove(string id)
    {
        if (SelectedId == id) SelectedId = null;
        return _markers.RemoveAll(m => m.Id == id) > 0;
    }

    public MapMarker? Nearest(double x, double y, double maxDistance = double.PositiveInfinity)
    {
        MapMarker? best = null;
        var limit = maxDistance * maxDistance;
        var bestSquared = double.PositiveInfinity;
        foreach (var marker in VisibleMarkers)
        {
            var squared = Squared(marker.X - x, marker.Y - y);
            if (squared > limit) continue;
            if (best is null || squared < bestSquared || (squared == bestSquared && string.CompareOrdinal(marker.Id, best.Id) < 0))
            {
                best = marker;
                bestSquared = squared;
            }
        }
        return best;
    }

    public (double X, double Y) DisplayPosition(MapMarker marker)
    {
        var (x, y) = WorldToScreen(marker.X, marker.Y);
        return MapGlyphs.IsEdgeClamped(marker.Type) ? MapCamera.ClampToEdge(x, y, ViewWidth, ViewHeight) : (x, y);
    }

    public MapMarker? NearestToScreen(double screenX, double screenY, double maxPixels)
    {
        MapMarker? best = null;
        var limit = maxPixels * maxPixels;
        var bestSquared = double.PositiveInfinity;
        foreach (var marker in VisibleMarkers)
        {
            var (x, y) = DisplayPosition(marker);
            var squared = Squared(x - screenX, y - screenY);
            if (squared > limit) continue;
            if (best is null || squared < bestSquared || (squared == bestSquared && string.CompareOrdinal(marker.Id, best.Id) < 0))
            {
                best = marker;
                bestSquared = squared;
            }
        }
        return best;
    }

    public bool Select(string key) => SelectMarker(key, true);

    public bool SelectMarker(string key, bool centre)
    {
        var marker = _markers.Find(m => m.Id == key && (m.OnMap || ShowUndiscovered));
        if (marker is null) return false;
        _hiddenTypes.Remove(marker.Type);
        _tokens = Array.Empty<string>();
        SelectedId = marker.Id;
        if (centre) CenterOn(marker.X, marker.Y);
        return true;
    }

    public void ClearSelection() => SelectedId = null;

    public MapMarker? Marker(string id) => _markers.Find(m => m.Id == id);

    public string TravelName(string markerId) => Marker(markerId)?.Name is { Length: > 0 } name ? name : markerId;

    public bool Cycle(int delta)
    {
        var ordered = VisibleMarkers
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
        if (ordered.Count == 0) return false;
        var index = ordered.FindIndex(m => m.Id == SelectedId);
        var next = index < 0
            ? (delta >= 0 ? 0 : ordered.Count - 1)
            : ((index + delta) % ordered.Count + ordered.Count) % ordered.Count;
        return Select(ordered[next].Id);
    }

    public FastTravelRequest? RequestFastTravel(string? markerId = null)
    {
        var id = markerId ?? SelectedId;
        var marker = id is null ? null : _markers.Find(m => m.Id == id);
        return marker is { Discovered: true, CanFastTravel: true }
            ? new FastTravelRequest(marker.Id, marker.X, marker.Y)
            : null;
    }

    public IReadOnlyList<PipBoySearchHit> Search(IReadOnlyList<string> tokens) =>
        _markers.Where(m => m.OnMapList && ListSearch.Matches(m.Name + " " + m.Type, tokens))
                .Select(m => new PipBoySearchHit(PipBoyTab.Map, m.Id, m.Name, m.Type))
                .ToArray();

    private static double Squared(double dx, double dy) => dx * dx + dy * dy;

    private void Clamp()
    {
        var gutter = _fill ? 0 : GutterFraction;
        CenterX = ClampAxis(CenterX, Bounds.MinX, Bounds.MaxX, SpanX / (2 * Zoom), gutter * ViewWidth / Zoom);
        CenterY = ClampAxis(CenterY, Bounds.MinY, Bounds.MaxY, SpanY / (2 * Zoom), gutter * ViewHeight / Zoom);
    }

    private static double ClampAxis(double center, double min, double max, double half, double margin)
    {
        if (!double.IsFinite(center)) return (min + max) / 2;
        var lo = min + half - margin;
        var hi = max - half + margin;
        return lo > hi ? (min + max) / 2 : Math.Clamp(center, lo, hi);
    }
}
}
