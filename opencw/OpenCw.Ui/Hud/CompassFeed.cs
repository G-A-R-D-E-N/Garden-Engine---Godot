using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Hud;

public interface ICompassRecordSource
{
    bool TryLocationRange(bool survival, out double? range);

    bool TryElevationThreshold(out double? threshold);

    bool TryLocationDisplay(out CompassLocationDisplay display);

    IEnumerable<MapMarker> Locations(string worldspaceKey);

    bool IsDoor(string refKey);
}

public static class CompassRecordSource
{
    public static double? LocationRange(IRecordReader records, bool survival = false) =>
        CompassMarkerProjection.LocationRange(records, survival);

    public static double? ElevationThreshold(IRecordReader records) =>
        CompassMarkerProjection.ElevationThreshold(records);

    public static CompassLocationDisplay LocationDisplay(IRecordReader records) =>
        CompassMarkerProjection.LocationDisplay(records);

    public static IReadOnlyList<MapMarker> Locations(IRecordReader records, string worldspaceKey)
    {
        var data = WorldMapFeed.Read(records, worldspaceKey);
        return data?.Markers ?? [];
    }

    public static bool IsDoor(IRecordReader records, string refKey) =>
        records.Signature(refKey) == DoorBaseRecordSignature;

    private const string DoorBaseRecordSignature = "DOOR";
}
