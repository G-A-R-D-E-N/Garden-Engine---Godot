namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;

public enum LocalMapStyle { Isometric, Blueprint }

public readonly record struct LocalMapSlab(double Cut, double Depth)
{
    public bool Holds(double height) => height <= Cut && height >= Cut - Depth;
}

public readonly record struct LocalMapDoor(string Id, string Name, double X, double Y, double Height);

public readonly record struct PowerArmorMapPoint(string RefKey, double X, double Y, double Height, string? Name = null);

public static class LocalMap
{
    public const double HeadRoom = 0.4;
    public const double FloorDepth = 6;
    public const double SkyHeight = 400;
    public const double WaistDrop = 1;
    public const string DoorType = "door";
    public const string UnnamedDoor = "Door";
    public const string PowerArmorId = "powerarmor:last";
    public const string PowerArmorType = "powerarmor";
    public const string PowerArmorName = "Power Armor";
    public const int DoorIcon = -1;
    public const string IsometricHint = "View: isometric";
    public const string BlueprintHint = "View: blueprint";

    public const double RoomMetres = 9;
    public const double YardMetres = 30;
    public const double ClosestMetres = 4;

    public static readonly MapTilt Tilt = MapTilt.Isometric;

    public static LocalMapStyle Style { get; set; }

    public static LocalMapSlab Slab(double eye, bool interior, bool covered) =>
        interior ? new LocalMapSlab(eye + HeadRoom, FloorDepth)
        : covered ? new LocalMapSlab(eye + HeadRoom, SkyHeight)
        : new LocalMapSlab(eye + SkyHeight, 2 * SkyHeight);

    public static double SliceHeight(double eye) => eye - WaistDrop;

    public static (double X, double Z, double Size) Frame(MapModel map, double metresPerUnit)
    {
        ArgumentNullException.ThrowIfNull(map);
        return (map.CenterX * metresPerUnit, map.CenterY * metresPerUnit, map.ViewHeight / map.Zoom * metresPerUnit);
    }

    public static List<MapMarker> Doors(IEnumerable<LocalMapDoor> doors, LocalMapSlab slab, MapBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(doors);
        ArgumentNullException.ThrowIfNull(bounds);
        var markers = new List<MapMarker>();
        foreach (var door in doors)
        {
            if (!slab.Holds(door.Height) || door.X < bounds.MinX || door.X > bounds.MaxX || door.Y < bounds.MinY || door.Y > bounds.MaxY)
                continue;
            markers.Add(new MapMarker(door.Id, door.Name.Length > 0 ? door.Name : UnnamedDoor, DoorType, door.X, door.Y, true, false, DoorIcon));
        }
        return markers;
    }

    public static MapMarker? PowerArmorMarker(PowerArmorMapPoint? armor, LocalMapSlab? slab, MapBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        if (armor is not { } point || !double.IsFinite(point.X + point.Y + point.Height))
            return null;
        if (slab is { } activeSlab && !activeSlab.Holds(point.Height))
            return null;
        if (point.X < bounds.MinX || point.X > bounds.MaxX || point.Y < bounds.MinY || point.Y > bounds.MaxY)
            return null;
        var label = string.IsNullOrWhiteSpace(point.Name) ? PowerArmorName : point.Name;
        return new MapMarker(PowerArmorId, label, PowerArmorType, point.X, point.Y, true, false, DoorIcon);
    }

    public static MapMarker? WorldPowerArmorMarker(PowerArmorMapPoint? armor, MapBounds bounds) =>
        PowerArmorMarker(armor, null, bounds);

    public static void Slice(ReadOnlySpan<double> triangles, double height, double scale, List<float> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        for (var i = 0; i + 9 <= triangles.Length; i += 9)
        {
            for (var e = 0; e < 3; e++)
            {
                var p = i + e * 3;
                var q = i + (e + 1) % 3 * 3;
                var (py, qy) = (triangles[p + 1], triangles[q + 1]);
                if (py > height == qy > height)
                    continue;
                var t = (height - py) / (qy - py);
                lines.Add((float)((triangles[p] + (triangles[q] - triangles[p]) * t) * scale));
                lines.Add((float)((triangles[p + 2] + (triangles[q + 2] - triangles[p + 2]) * t) * scale));
            }
        }
    }
}

public sealed class LocalMapFog
{
    public const double Reach = 12;
    public const double Texel = 1.5;

    private (int Column, int Row)? _stood;

    public LocalMapFog(double minX, double minZ, double maxX, double maxZ)
    {
        (X, Z) = (minX - 2 * Reach, minZ - 2 * Reach);
        Wide = Math.Max(1, (int)Math.Ceiling((maxX + 2 * Reach - X) / Texel));
        Deep = Math.Max(1, (int)Math.Ceiling((maxZ + 2 * Reach - Z) / Texel));
        Cells = new byte[Wide * Deep];
    }

    public double X { get; }

    public double Z { get; }

    public int Wide { get; }

    public int Deep { get; }

    public byte[] Cells { get; }

    public bool Stamp(double x, double z)
    {
        var (column, row, reach) = ((x - X) / Texel, (z - Z) / Texel, Reach / Texel);
        var stood = ((int)Math.Floor(column), (int)Math.Floor(row));
        if (stood == _stood)
            return false;
        _stood = stood;
        for (var r = Math.Max(0, (int)(row - reach)); r < Math.Min(Deep, row + reach + 1); r++)
            for (var c = Math.Max(0, (int)(column - reach)); c < Math.Min(Wide, column + reach + 1); c++)
                if ((c + 0.5 - column) * (c + 0.5 - column) + (r + 0.5 - row) * (r + 0.5 - row) <= reach * reach)
                    Cells[r * Wide + c] = byte.MaxValue;
        return true;
    }

    public bool Seen(double x, double z)
    {
        var (column, row) = ((int)Math.Floor((x - X) / Texel), (int)Math.Floor((z - Z) / Texel));
        return column >= 0 && row >= 0 && column < Wide && row < Deep && Cells[row * Wide + column] != 0;
    }
}

public readonly record struct MapTilt(double PitchDegrees, double YawDegrees)
{
    public static readonly MapTilt Isometric = new(35, 45);

    public double Rise => Math.Sin(PitchDegrees * Math.PI / 180);

    public double Lean => Math.Cos(PitchDegrees * Math.PI / 180);

    public (double X, double Z) Right => (Math.Cos(YawDegrees * Math.PI / 180), Math.Sin(YawDegrees * Math.PI / 180));

    public (double X, double Z) Ahead => (Right.Z, -Right.X);

    public (double X, double Y) Project(double x, double height, double z) =>
        (x * Right.X + z * Right.Z, -(x * Ahead.X + z * Ahead.Z) * Rise - height * Lean);

    public double Heading(double aheadX, double aheadZ) =>
        Math.Atan2(aheadX * Right.X + aheadZ * Right.Z, (aheadX * Ahead.X + aheadZ * Ahead.Z) * Rise);

    public (double X, double Z) Ground(double x, double y)
    {
        var ahead = -y / Rise;
        return (x * Right.X + ahead * Ahead.X, x * Right.Z + ahead * Ahead.Z);
    }

    public (double X, double Y, double Z) Hover(double x, double y, double height)
    {
        var ground = Ground(x, y);
        var back = height * Lean / Rise;
        return (ground.X - Ahead.X * back, height, ground.Z - Ahead.Z * back);
    }

    public (double Size, double Offset) Lens(double shown, double near, double height) => (shown / Rise * near / height, near * Lean / Rise);

    public static MapModel Model(MapBounds bounds, IEnumerable<MapMarker> markers, double playerX, double playerY, double heading, double shown, double closest)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        var fit = Math.Min(WorldMapData.ViewWidth / bounds.Width, WorldMapData.ViewHeight / bounds.Height);
        var nearest = WorldMapData.ViewHeight / closest;
        var model = new MapModel(bounds, WorldMapData.ViewWidth, WorldMapData.ViewHeight, markers, Math.Min(fit, nearest) / 2, nearest);
        model.SetPlayer(playerX, playerY, heading);
        model.SetZoom(WorldMapData.ViewHeight / shown);
        model.CenterOnPlayer();
        return model;
    }
}
}
