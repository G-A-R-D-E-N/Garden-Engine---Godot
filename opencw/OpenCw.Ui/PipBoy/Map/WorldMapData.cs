namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed record WorldMapData(MapBounds Bounds, IReadOnlyList<MapMarker> Markers)
{
    public const double ViewWidth = 1280;
    public const double ViewHeight = 720;

    public const double MaxZoom = 0.25;

    public const double OpenZoomT = 0.5;

    public const double LocalHalfExtent = 2 * WorldMapFeed.CellSize;

    public MapModel NewModel() => Fit(Bounds, Markers, true);

    public WorldMapData Within(MapBounds land)
    {
        var seen = new MapBounds(Math.Max(Bounds.MinX, land.MinX), Math.Max(Bounds.MinY, land.MinY), Math.Min(Bounds.MaxX, land.MaxX), Math.Min(Bounds.MaxY, land.MaxY));
        return seen.Width > 0 && seen.Height > 0 ? this with { Bounds = seen } : this;
    }

    private static MapModel Fit(MapBounds bounds, IEnumerable<MapMarker> markers, bool fill = false)
    {
        var fit = Math.Min(ViewWidth / bounds.Width, ViewHeight / bounds.Height);
        return new MapModel(bounds, ViewWidth, ViewHeight, markers, fit / 2, Math.Max(MaxZoom, fit), fill);
    }
}

public sealed record MapTerrainGrid(int Width, int Height, float[] Heights, float Low, float High, MapBounds Rect)
{
    public (double X, double Y) Texel(double x, double y) =>
        ((x - Rect.MinX) / Rect.Width * Width - 0.5, (y - Rect.MinY) / Rect.Height * Height - 0.5);

    public double At(double x, double y)
    {
        var (u, v) = Texel(x, y);
        if (!double.IsFinite(u + v)) return 0;
        u = Math.Clamp(u, 0, Width - 1);
        v = Math.Clamp(v, 0, Height - 1);
        var (x0, y0) = ((int)u, (int)v);
        var (x1, y1) = (Math.Min(x0 + 1, Width - 1), Math.Min(y0 + 1, Height - 1));
        double Row(int row) => Heights[row * Width + x0] + (Heights[row * Width + x1] - Heights[row * Width + x0]) * (u - x0);
        return Row(y0) + (Row(y1) - Row(y0)) * (v - y0);
    }
}

public static class MapTerrain
{
    public const int MaxSide = 2048;

    public static MapTerrainGrid Rasterise(MapBounds bounds, double spacing, Func<long, long, float> sample)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentNullException.ThrowIfNull(sample);
        if (!(spacing > 0)) throw new ArgumentOutOfRangeException(nameof(spacing));
        var west = (long)Math.Round(bounds.MinX / spacing);
        var east = (long)Math.Round(bounds.MaxX / spacing);
        var north = (long)Math.Round(-bounds.MinY / spacing);
        var south = (long)Math.Round(-bounds.MaxY / spacing);
        var step = 1L;
        while (Math.Max(east - west, north - south) / step + 1 > MaxSide) step *= 2;
        var width = (int)((east - west) / step) + 1;
        var height = (int)((north - south) / step) + 1;
        var heights = new float[width * height];
        var (low, high) = (float.PositiveInfinity, float.NegativeInfinity);
        for (var py = 0; py < height; py++)
        {
            for (var px = 0; px < width; px++)
            {
                var value = sample(west + px * step, north - py * step);
                heights[py * width + px] = value;
                low = Math.Min(low, value);
                high = Math.Max(high, value);
            }
        }
        var half = step * spacing / 2;
        var rect = new MapBounds(west * spacing - half, -north * spacing - half,
                                 (west + (width - 1) * step) * spacing + half, -(north - (height - 1) * step) * spacing + half);
        return new MapTerrainGrid(width, height, heights, low, high, rect);
    }
}

public sealed record MapGroundLayout(string World, int OriginCellX, int OriginCellY, int MinSide, int MaxSide, int Texels = 512)
{
    public readonly record struct Block(int Side, int CellX, int CellY);

    public int Side(double pixelsPerUnit)
    {
        var side = MaxSide;
        while (side > MinSide && Texels / (side * WorldMapFeed.CellSize) < pixelsPerUnit) side /= 2;
        return side;
    }

    public IEnumerable<Block> Covering(int side, MapBounds area)
    {
        if (!(area.Width > 0) || !(area.Height > 0))
            yield break;
        var span = side * WorldMapFeed.CellSize;
        var west = (int)Math.Floor(area.MinX / span - (double)OriginCellX / side);
        var east = (int)Math.Ceiling(area.MaxX / span - (double)OriginCellX / side) - 1;
        var south = (int)Math.Floor(-area.MaxY / span - (double)OriginCellY / side);
        var north = (int)Math.Ceiling(-area.MinY / span - (double)OriginCellY / side) - 1;
        for (var y = north; y >= south; y--)
            for (var x = west; x <= east; x++)
                yield return new Block(side, OriginCellX + x * side, OriginCellY + y * side);
    }

    public IReadOnlyList<Block> Wanted(double pixelsPerUnit, MapBounds world, MapBounds view)
    {
        var wanted = Covering(MaxSide, world).ToList();
        var seen = new MapBounds(Math.Max(world.MinX, view.MinX), Math.Max(world.MinY, view.MinY), Math.Min(world.MaxX, view.MaxX), Math.Min(world.MaxY, view.MaxY));
        for (var side = MaxSide / 2; side >= Side(pixelsPerUnit); side /= 2)
            wanted.AddRange(Covering(side, seen));
        return wanted;
    }

    public MapBounds Rect(Block block) =>
        new(block.CellX * WorldMapFeed.CellSize, -(block.CellY + block.Side) * WorldMapFeed.CellSize,
            (block.CellX + block.Side) * WorldMapFeed.CellSize, -block.CellY * WorldMapFeed.CellSize);

    public string File(Block block) =>
        $"textures\\terrain\\{World}\\{World}.{block.Side}.{block.CellX}.{block.CellY}.dds".ToLowerInvariant();
}

public enum MapFeatureKind
{
    Road,
    Object,
}

public static class MapFeatures
{
    private static readonly string[] RoadFolders = { @"landscape\roads\", @"landscape\sidewalks\", @"landscape\rrtracks\" };

    public static MapFeatureKind? Kind(string? model, bool distantLod)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var folder = model.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        if (folder.StartsWith(@"meshes\", StringComparison.Ordinal))
            folder = folder[7..];
        if (RoadFolders.Any(road => folder.StartsWith(road, StringComparison.Ordinal)))
            return MapFeatureKind.Road;
        return distantLod && !folder.StartsWith(@"landscape\", StringComparison.Ordinal) ? MapFeatureKind.Object : null;
    }

    public static (double X, double Y)[] Corners(double x, double y, (double X, double Y) east, (double X, double Y) north, double minX, double minY, double maxX, double maxY)
    {
        (double X, double Y) At(double across, double along) => (x + east.X * across + north.X * along, -(y + east.Y * across + north.Y * along));
        return new[] { At(minX, minY), At(maxX, minY), At(maxX, maxY), At(minX, maxY) };
    }
}

public static class MapSkyCamera
{
    public static double Size(MapModel map, double metresPerUnit) => map.ViewHeight / map.Zoom * metresPerUnit;

    public static (double X, double Z) Centre(MapModel map, double metresPerUnit) => (map.CenterX * metresPerUnit, map.CenterY * metresPerUnit);

    public static (double X, double Y) Screen(MapModel map, double x, double z, double metresPerUnit) =>
        map.WorldToScreen(x / metresPerUnit, z / metresPerUnit);

    public static double Fade(MapModel map, int loadedRadiusCells)
    {
        var loaded = 2 * loadedRadiusCells * WorldMapFeed.CellSize;
        return loaded > 0 ? Math.Clamp(4 - 4 * Math.Max(map.SpanX, map.SpanY) / map.Zoom / loaded, 0, 1) : 0;
    }
}

public static class MapHaze
{
    public const double ClearZoomT = 0.45;

    public static double Density(double zoomT) => double.IsFinite(zoomT) ? Math.Clamp(1 - zoomT / ClearZoomT, 0, 1) : 0;
}

public static class WorldMapFeed
{
    public const double CellSize = 4096;
    public const string MarkerType = "location";
    public const string UnnamedMarker = "Unnamed location";
    public const string NwCellXPath = "WRLD\\MapNwCellX";
    public const string NwCellYPath = "WRLD\\MapNwCellY";
    public const string SeCellXPath = "WRLD\\MapSeCellX";
    public const string SeCellYPath = "WRLD\\MapSeCellY";
    public const string WorldFlagsPath = "WRLD\\Flags";
    public const string MarkerFlagsPath = "REFR\\MapFlags";
    public const string MarkerIconPath = "REFR\\MapMarkerType";
    public const string PositionXPath = "REFR\\PositionX";
    public const string PositionYPath = "REFR\\PositionY";
    public const int CantFastTravelWorld = 0x02;
    public const int MarkerVisible = 0x01;
    public const int MarkerCanTravelTo = 0x02;
    public const int MarkerShowAllHidden = 0x04;
    public const int UnknownIcon = -1;

    public static MapMarker Flagged(MapMarker marker, bool visible, bool canTravelTo, bool worldTravel) =>
        marker with { Visible = visible, CanTravelTo = canTravelTo, Discovered = false, CanFastTravel = worldTravel && canTravelTo };

    public static WorldMapData? Read(IRecordReader records, string worldspaceId)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(worldspaceId);
        if (Number(records.Scalar(worldspaceId, NwCellXPath)) is not { } nwX || Number(records.Scalar(worldspaceId, NwCellYPath)) is not { } nwY
            || Number(records.Scalar(worldspaceId, SeCellXPath)) is not { } seX || Number(records.Scalar(worldspaceId, SeCellYPath)) is not { } seY)
            return null;
        var bounds = new MapBounds(nwX * CellSize, -(nwY + 1) * CellSize, (seX + 1) * CellSize, -seY * CellSize);
        if (!(bounds.Width > 0) || !(bounds.Height > 0))
            return null;
        var worldFlags = Flags(records.Scalar(worldspaceId, WorldFlagsPath));
        var canTravelWorld = (worldFlags & CantFastTravelWorld) == 0;
        var markers = new List<MapMarker>();
        foreach (var id in records.WorldspaceMapMarkers(worldspaceId))
        {
            if (Number(records.Scalar(id, PositionXPath)) is not { } x || Number(records.Scalar(id, PositionYPath)) is not { } y)
                continue;
            var name = records.Name(id) is { Length: > 0 } full ? full : records.EditorId(id) is { Length: > 0 } editorId ? editorId : UnnamedMarker;
            var flags = Flags(records.Scalar(id, MarkerFlagsPath));
            var icon = Number(records.Scalar(id, MarkerIconPath)) is { } type ? (int)type : UnknownIcon;
            var marker = new MapMarker(id, name, MarkerType, x, -y, Icon: icon, ShowAllHidden: (flags & MarkerShowAllHidden) != 0);
            markers.Add(Flagged(marker, (flags & MarkerVisible) != 0, (flags & MarkerCanTravelTo) != 0, canTravelWorld));
        }
        return new WorldMapData(bounds, markers);
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static long Flags(string? text) => Number(text) is { } value ? (long)value : 0;
}

public sealed class MapTravelRules : IMapTravelRules
{
    public const string NoExecutorReason = "Fast travel is not available yet";

    private readonly bool _executorAvailable;

    public MapTravelRules(bool executorAvailable)
    {
        _executorAvailable = executorAvailable;
    }

    public TravelVerdict CanFastTravel(MapMarker marker)
    {
        if (!marker.Discovered || !marker.CanFastTravel)
            return TravelVerdict.No();
        return _executorAvailable ? TravelVerdict.Yes : TravelVerdict.No(NoExecutorReason);
    }
}
}
