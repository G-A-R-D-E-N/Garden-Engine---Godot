namespace OpenCommonwealth.Services.Ui.PipBoy
{
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

public sealed class LocationDiscoveryRadii
{
    public const string LocationSignature = "LCTN";
    public const string MarkerSubrecord = "MNAM";
    public const string RadiusPath = "LCTN\\WorldLocationRadius";

    public const string RevealDistanceGmstId = "fMapMarkerRevealDistance";
    public const double DefaultRevealDistance = 4096.0;

    private readonly Dictionary<string, double> _byMarker;
    private readonly Dictionary<string, string> _locationByMarker;
    private readonly double _fallback;

    private LocationDiscoveryRadii(Dictionary<string, double> byMarker, Dictionary<string, string> locationByMarker, double fallback)
    {
        _byMarker = byMarker;
        _locationByMarker = locationByMarker;
        _fallback = fallback;
    }

    public int Count => _byMarker.Count;
    public double FallbackRadius => _fallback;

    public static LocationDiscoveryRadii Read(IRecordReader records, double? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        double resolvedFallback = fallback ?? GmstSettings.FloatOrNull(records, RevealDistanceGmstId) ?? DefaultRevealDistance;
        if (!double.IsFinite(resolvedFallback) || resolvedFallback <= 0) throw new ArgumentOutOfRangeException(nameof(fallback));
        var byMarker = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var locationByMarker = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var location in records.Winners(LocationSignature))
        {
            if (records.FormLinks(location, MarkerSubrecord) is not [var marker, ..] || string.IsNullOrWhiteSpace(marker)) continue;
            locationByMarker[marker] = location;
            if (!double.TryParse(records.Scalar(location, RadiusPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var radius)
                || !double.IsFinite(radius) || radius <= 0) continue;
            byMarker[marker] = byMarker.TryGetValue(marker, out var held) ? Math.Max(held, radius) : radius;
        }
        return new LocationDiscoveryRadii(byMarker, locationByMarker, resolvedFallback);
    }

    public double Of(string markerId) => _byMarker.TryGetValue(markerId, out var radius) ? radius : _fallback;

    public string? LocationOf(string markerId) => _locationByMarker.TryGetValue(markerId, out var location) ? location : null;
}

public static class LocationDiscovery
{
    public static IReadOnlyList<MapMarker> Nearby(IEnumerable<MapMarker> markers, double x, double y, Func<string, double> radiusOf, Func<string, bool> isDiscovered, Func<string, bool>? isEnabled = null)
    {
        ArgumentNullException.ThrowIfNull(markers);
        ArgumentNullException.ThrowIfNull(radiusOf);
        ArgumentNullException.ThrowIfNull(isDiscovered);
        var found = new List<MapMarker>();
        if (!double.IsFinite(x) || !double.IsFinite(y)) return found;
        foreach (var marker in markers)
        {
            if (marker.Discovered || isDiscovered(marker.Id)) continue;
            if (isEnabled is not null && !isEnabled(marker.Id)) continue;
            var radius = radiusOf(marker.Id);
            var dx = marker.X - x;
            var dy = marker.Y - y;
            if (double.IsFinite(radius) && dx * dx + dy * dy <= radius * radius)
                found.Add(marker with { Discovered = true });
        }
        return found;
    }

    public const string XpRewardSettingId = "iXPRewardDiscoverMapMarker";

    public static int XpReward(IRecordReader records)
    {
        ArgumentNullException.ThrowIfNull(records);
        return GmstSettings.IntValue(records, XpRewardSettingId) ?? 0;
    }

    public static string Toast(MapMarker marker) => "Discovered: " + (string.IsNullOrWhiteSpace(marker.Name) ? marker.Id : marker.Name);
}
}
