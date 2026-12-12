namespace OpenCommonwealth.Services.Ui.Records
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public sealed record WorldspaceLinkFacts(string? ParentId, ushort ParentFlags, double[]? MapOffset, string? TopCellId);

public readonly record struct WorldspaceMapOffset(double East, double North, double Up)
{
    public static WorldspaceMapOffset None => default;

    public bool IsNone => East == 0 && North == 0 && Up == 0;

    public WorldspaceMapOffset Plus(WorldspaceMapOffset other) => new(East + other.East, North + other.North, Up + other.Up);

    public (double X, double Y) Shift(double x, double y) => (x + East, y + North);

    public (int X, int Y) ParentCell(int x, int y, double cellSizeFo4) =>
        (x + (int)Math.Round(East / cellSizeFo4), y + (int)Math.Round(North / cellSizeFo4));
}

public sealed record EffectiveMapData(string WorldspaceId, double NorthWestCellX, double NorthWestCellY,
    double SouthEastCellX, double SouthEastCellY, WorldspaceMapOffset Offset);

public static class WorldspaceParentBits
{
    public const ushort UseLandData = (ushort)Radicle.Interop.WorldspaceParentFlags.UseLandData;
    public const ushort UseLodData = (ushort)Radicle.Interop.WorldspaceParentFlags.UseLodData;
    public const ushort UseMapData = (ushort)Radicle.Interop.WorldspaceParentFlags.UseMapData;
    public const ushort UseWaterData = (ushort)Radicle.Interop.WorldspaceParentFlags.UseWaterData;
    public const ushort UseClimateData = (ushort)Radicle.Interop.WorldspaceParentFlags.UseClimateData;
    public const ushort UseSkyCell = (ushort)Radicle.Interop.WorldspaceParentFlags.UseSkyCell;
}

public interface IWorldspaceParentService
{
    bool UsesParent(string worldspaceId, ushort flagBit);

    string EffectiveWorldspace(string worldspaceId, ushort flagBit);

    string? EffectiveSkyCell(string worldspaceId);

    EffectiveMapData? EffectiveMap(string worldspaceId);
}

public sealed class RecordWorldspaceParents : IWorldspaceParentService
{
    private const string NorthWestCellXPath = "WRLD\\MapNwCellX";
    private const string NorthWestCellYPath = "WRLD\\MapNwCellY";
    private const string SouthEastCellXPath = "WRLD\\MapSeCellX";
    private const string SouthEastCellYPath = "WRLD\\MapSeCellY";

    private readonly IRecordReader _records;

    public RecordWorldspaceParents(IRecordReader records)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = records;
    }

    public bool UsesParent(string worldspaceId, ushort flagBit) =>
        !string.Equals(EffectiveWorldspace(worldspaceId, flagBit), worldspaceId, StringComparison.OrdinalIgnoreCase);

    public string EffectiveWorldspace(string worldspaceId, ushort flagBit) => Walk(worldspaceId, flagBit).Id;

    public string? EffectiveSkyCell(string worldspaceId) =>
        _records.WorldspaceLink(Walk(worldspaceId, WorldspaceParentBits.UseSkyCell).Id)?.TopCellId;

    public EffectiveMapData? EffectiveMap(string worldspaceId)
    {
        var (effective, offset) = Walk(worldspaceId, WorldspaceParentBits.UseMapData);
        if (Number(_records.Scalar(effective, NorthWestCellXPath)) is not { } northWestX
            || Number(_records.Scalar(effective, NorthWestCellYPath)) is not { } northWestY
            || Number(_records.Scalar(effective, SouthEastCellXPath)) is not { } southEastX
            || Number(_records.Scalar(effective, SouthEastCellYPath)) is not { } southEastY)
            return null;
        return new EffectiveMapData(effective, northWestX, northWestY, southEastX, southEastY, offset);
    }

    private (string Id, WorldspaceMapOffset Offset) Walk(string worldspaceId, ushort flagBit)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { worldspaceId };
        var current = worldspaceId;
        var offset = WorldspaceMapOffset.None;
        while (true)
        {
            var link = _records.WorldspaceLink(current);
            if (link?.ParentId is not { Length: > 0 } parent) break;
            if ((link.ParentFlags & flagBit) == 0) break;
            if (!seen.Add(parent)) break;
            offset = offset.Plus(MapOffsetFrom(link));
            current = parent;
        }
        return (current, offset);
    }

    private static WorldspaceMapOffset MapOffsetFrom(WorldspaceLinkFacts? link) =>
        link?.MapOffset is { Length: 3 } offset ? new WorldspaceMapOffset(offset[0], offset[1], offset[2]) : default;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}

internal static class WorldspaceLinkDefaults
{
    public static WorldspaceLinkFacts? Of(IRecordReader records, string worldspaceId)
    {
        if (string.IsNullOrWhiteSpace(worldspaceId)) return null;
        var parent = records.FormLinks(worldspaceId, "WRLD\\Parent").FirstOrDefault();
        var flags = Flags(records, worldspaceId);
        var offset = Offset(records, worldspaceId);
        var topCell = records.FormLinks(worldspaceId, "WRLD\\TopCell").FirstOrDefault();
        return parent is null && flags == 0 && offset is null && topCell is null
            ? null
            : new WorldspaceLinkFacts(parent, flags, offset, topCell);
    }

    private static ushort Flags(IRecordReader records, string worldspaceId)
    {
        var value = Number(records.Scalar(worldspaceId, "WRLD\\ParentFlags"));
        return value is { } flags ? (ushort)flags : (ushort)0;
    }

    private static double[]? Offset(IRecordReader records, string worldspaceId)
    {
        if (Number(records.Scalar(worldspaceId, "WRLD\\MapCellOffsetX")) is not { } east
            || Number(records.Scalar(worldspaceId, "WRLD\\MapCellOffsetY")) is not { } north
            || Number(records.Scalar(worldspaceId, "WRLD\\MapCellOffsetZ")) is not { } up)
            return null;
        return [east, north, up];
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
}
