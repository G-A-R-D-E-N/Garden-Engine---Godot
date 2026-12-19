using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Hud;

public interface ICompassRecordSource
{
    double? LocationRange();

    IEnumerable<MapMarker> Locations(string worldspaceKey);

    bool IsDoor(string refKey);
}

public static class CompassRecordSource
{
    public static double? LocationRange(IRecordReader records) => CompassMarkerProjection.LocationRange(records);

    public static IReadOnlyList<MapMarker> Locations(IRecordReader records, string worldspaceKey)
    {
        var data = WorldMapFeed.Read(records, worldspaceKey);
        return data?.Markers ?? [];
    }

    public static bool IsDoor(IRecordReader records, string refKey) =>
        records.Signature(refKey) == DoorBaseRecordSignature;

    private const string DoorBaseRecordSignature = "DOOR";
}
