using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System;

namespace OpenCommonwealth.Services.Terrain.Horizon;

public sealed class Raster
{
    private readonly float[] _data;

    public Raster(double originX, double originY, double scaleX, double scaleY, int width, int height, float[] data, double? noData, bool pixelIsPoint)
    {
        if (width < 1 || height < 1) throw new ArgumentException("Raster dimensions must be positive.");
        if (data.Length != width * height) throw new ArgumentException("Raster data length does not match its dimensions.", nameof(data));
        if (!(scaleX > 0.0)) throw new ArgumentException("Scale must be positive.", nameof(scaleX));
        if (!(scaleY > 0.0)) throw new ArgumentException("Scale must be positive.", nameof(scaleY));

        OriginX = originX; OriginY = originY;
        ScaleX = scaleX; ScaleY = scaleY;
        Width = width; Height = height;
        _data = data;
        NoData = noData; PixelIsPoint = pixelIsPoint;
    }

    public int Width { get; }

    public int Height { get; }

    public double OriginX { get; }

    public double OriginY { get; }

    public double ScaleX { get; }

    public double ScaleY { get; }

    public double? NoData { get; }

    public bool PixelIsPoint { get; }

    private double Left => PixelIsPoint ? OriginX - 0.5 * ScaleX : OriginX;

    private double Top => PixelIsPoint ? OriginY + 0.5 * ScaleY : OriginY;

    public float Bilinear(double lon, double lat)
    {
        double x = PixelIsPoint ? (lon - OriginX) / ScaleX : (lon - OriginX) / ScaleX - 0.5;
        double y = PixelIsPoint ? (OriginY - lat) / ScaleY : (OriginY - lat) / ScaleY - 0.5;
        const double edge = 1e-9;
        if (!(x >= -0.5 - edge) || !(y >= -0.5 - edge) || x > Width - 0.5 + edge || y > Height - 0.5 + edge) return float.NaN;
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);

        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        int x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
        float v00 = _data[y0 * Width + x0], v10 = _data[y0 * Width + x1];
        float v01 = _data[y1 * Width + x0], v11 = _data[y1 * Width + x1];
        if (IsBad(v00) || IsBad(v10) || IsBad(v01) || IsBad(v11)) return float.NaN;

        double tx = x - x0;
        double ty = y - y0;
        double top = v00 + (v10 - v00) * tx;
        double bottom = v01 + (v11 - v01) * tx;
        return (float)(top + (bottom - top) * ty);
    }

    public float Nearest(double lon, double lat)
    {
        double left = Left, top = Top;
        int x = (int)Math.Floor((lon - left) / ScaleX);
        int y = (int)Math.Floor((top - lat) / ScaleY);
        if (x < 0 || x >= Width || y < 0 || y >= Height) return float.NaN;

        float value = _data[y * Width + x];
        return IsBad(value) ? float.NaN : value;
    }

    public static Raster? FromGeoTiff(GeoTiff tiff, double west, double south, double east, double north)
    {
        double half = tiff.PixelIsPoint ? 0.5 : 0, left = tiff.OriginX - half * tiff.ScaleX, top = tiff.OriginY + half * tiff.ScaleY;
        double right = left + tiff.Width * tiff.ScaleX, bottom = top - tiff.Height * tiff.ScaleY;
        if (east < left || west > right || north < bottom || south > top) return null;

        int x0 = (int)Math.Floor((west - left) / tiff.ScaleX);
        int x1 = (int)Math.Ceiling((east - left) / tiff.ScaleX) - 1;
        int y0 = (int)Math.Floor((top - north) / tiff.ScaleY);
        int y1 = (int)Math.Ceiling((top - south) / tiff.ScaleY) - 1;
        if (x1 < x0) x1 = x0;
        if (y1 < y0) y1 = y0;
        if (x1 < 0 || x0 >= tiff.Width || y1 < 0 || y0 >= tiff.Height) return null;

        x0 = Math.Max(x0, 0); x1 = Math.Min(x1, tiff.Width - 1);
        y0 = Math.Max(y0, 0); y1 = Math.Min(y1, tiff.Height - 1);
        int startX = Math.Max(0, x0 - 2), startY = Math.Max(0, y0 - 2);
        int endX = Math.Min(tiff.Width - 1, x1 + 2), endY = Math.Min(tiff.Height - 1, y1 + 2);
        int width = endX - startX + 1, height = endY - startY + 1;
        float[] window = tiff.Read(startX, startY, width, height);
        double originX = tiff.OriginX + startX * tiff.ScaleX, originY = tiff.OriginY - startY * tiff.ScaleY;
        return new Raster(originX, originY, tiff.ScaleX, tiff.ScaleY, width, height, window, tiff.NoData, tiff.PixelIsPoint);
    }

    private bool IsBad(float value) => float.IsNaN(value) || (NoData.HasValue && value == (float)NoData.Value);
}

public sealed class HorizonSources
{
    private readonly IReadOnlyList<Raster> _elevation;
    private readonly IReadOnlyList<Raster> _landCover;
    private readonly IReadOnlyList<Raster> _seaFloor;
    private readonly IReadOnlyList<(Raster R, Raster G, Raster B)> _albedo;

    public HorizonSources(IReadOnlyList<Raster> elevation, IReadOnlyList<Raster> landCover, IReadOnlyList<Raster>? seaFloor = null,
                          IReadOnlyList<(Raster R, Raster G, Raster B)>? albedo = null)
    {
        _elevation = elevation;
        _landCover = landCover;
        _seaFloor = seaFloor ?? Array.Empty<Raster>();
        _albedo = albedo ?? Array.Empty<(Raster, Raster, Raster)>();
    }

    public int ElevationTiles => _elevation.Count;

    public int LandCoverTiles => _landCover.Count;

    public int SeaFloorTiles => _seaFloor.Count;

    public int AlbedoTiles => _albedo.Count;

    public float Elevation(double lat, double lon) => First(_elevation, lat, lon);

    public float SeaFloor(double lat, double lon) => First(_seaFloor, lat, lon);

    public bool Albedo(double lat, double lon, out Vector3 albedo)
    {
        foreach (var (r, g, b) in _albedo)
        {
            albedo = new Vector3(r.Bilinear(lon, lat), g.Bilinear(lon, lat), b.Bilinear(lon, lat));
            if (IsAlbedo(albedo.X) && IsAlbedo(albedo.Y) && IsAlbedo(albedo.Z)) return true;
        }
        albedo = default;
        return false;
    }

    private static bool IsAlbedo(float value) => value >= 0f && value <= 1f;

    private static float First(IReadOnlyList<Raster> rasters, double lat, double lon)
    {
        foreach (Raster raster in rasters)
        {
            float value = raster.Bilinear(lon, lat);
            if (!float.IsNaN(value)) return value;
        }
        return float.NaN;
    }

    public int LandCover(double lat, double lon)
    {
        foreach (Raster raster in _landCover)
        {
            float value = raster.Nearest(lon, lat);
            if (!float.IsNaN(value)) return (int)value;
        }
        return 0;
    }

    public static HorizonSources Load(string dataDir, double west, double south, double east, double north)
    {
        List<Raster> elevation = LoadDirectory(Path.Combine(dataDir, "3dep"), west, south, east, north);
        List<Raster> landCover = LoadDirectory(Path.Combine(dataDir, "worldcover"), west, south, east, north);
        List<Raster> seaFloor = LoadDirectory(Path.Combine(dataDir, "cudem"), west, south, east, north);
        var albedo = LoadAlbedo(Path.Combine(dataDir, "albedo"), west, south, east, north);
        return new HorizonSources(elevation, landCover, seaFloor, albedo);
    }

    private static List<(Raster R, Raster G, Raster B)> LoadAlbedo(string directory, double west, double south, double east, double north)
    {
        var channels = new[] { "r", "g", "b" }
            .Select(c => LoadNamed(Path.Combine(directory, c), west, south, east, north)
                .ToDictionary(t => t.Name, t => t.Raster, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        var tiles = new List<(Raster R, Raster G, Raster B)>();
        foreach (string name in channels.SelectMany(c => c.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!channels.All(c => c.ContainsKey(name)))
                throw new InvalidDataException($"{directory}: {name} covers the ring in only some of r, g and b; each tile needs all three");
            tiles.Add((channels[0][name], channels[1][name], channels[2][name]));
        }
        return tiles;
    }

    private static List<Raster> LoadDirectory(string directory, double west, double south, double east, double north) =>
        LoadNamed(directory, west, south, east, north).Select(t => t.Raster).ToList();

    private static List<(string Name, Raster Raster)> LoadNamed(string directory, double west, double south, double east, double north)
    {
        var rasters = new List<(string, Raster)>();
        if (!Directory.Exists(directory)) return rasters;

        string[] files = Directory.GetFiles(directory, "*.tif");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        foreach (string path in files)
        {
            using GeoTiff tiff = GeoTiff.Open(path);
            Raster? raster = Raster.FromGeoTiff(tiff, west, south, east, north);
            if (raster is not null) rasters.Add((Path.GetFileName(path), raster));
        }
        return rasters;
    }
}

public sealed class HorizonLattice
{
    public static readonly int[] Classes = { 10, 20, 30, 40, 50, 60, 70, 80, 90, 95, 100 };

    public const float SeaLevelTolerance = 0.5f;

    private const int SubSamples = 6;

    private const int Q = TerrainLodConstants.PatchQuads;
    private const double PointSpacingFo4 = HorizonRing.Stride * TerrainLodConstants.SampleSpacingFo4;

    internal HorizonLattice(int minCellX, int minCellY, int widthCells, int heightCells, float[] landMetres, float[] seaShare,
                            float[] classShares, float[] shoreMetres, int missingPoints, float[] seaFloorMetres,
                            float[]? albedo = null, float[]? albedoShare = null)
    {
        MinCellX = minCellX;
        MinCellY = minCellY;
        WidthCells = widthCells;
        HeightCells = heightCells;
        PointsX = widthCells * HorizonRing.PointsPerCell + 1;
        PointsY = heightCells * HorizonRing.PointsPerCell + 1;
        LandMetres = landMetres;
        SeaShare = seaShare;
        ClassShares = classShares;
        ShoreMetres = shoreMetres;
        MissingPoints = missingPoints;
        SeaFloorMetres = seaFloorMetres;
        Albedo = albedo ?? Enumerable.Repeat(float.NaN, seaShare.Length * 3).ToArray();
        AlbedoShare = albedoShare ?? new float[seaShare.Length];
    }

    public int MinCellX { get; }

    public int MinCellY { get; }

    public int WidthCells { get; }

    public int HeightCells { get; }

    public int PointsX { get; }

    public int PointsY { get; }

    public double SpacingMetres => PointSpacingFo4 * HorizonPlacement.MetresPerUnit;

    public float[] LandMetres { get; }

    public float[] SeaShare { get; }

    public float[] ClassShares { get; }

    public float[] ShoreMetres { get; }

    public float[] SeaFloorMetres { get; }

    public float[] Albedo { get; }

    public float[] AlbedoShare { get; }

    public int MissingPoints { get; }

    public bool IsSea(int index) => SeaShare[index] >= 0.5f;

    public static (double West, double South, double East, double North) Bounds(HorizonPlacement place, int minCellX, int minCellY, int widthCells, int heightCells)
    {
        const double cell = TerrainLodConstants.CellSizeFo4, half = PointSpacingFo4 / 2;
        double xMin = minCellX * cell - half;
        double xMax = (minCellX + widthCells) * cell + half;
        double yMin = minCellY * cell - half;
        double yMax = (minCellY + heightCells) * cell + half;
        double minLon = double.PositiveInfinity, minLat = double.PositiveInfinity;
        double maxLon = double.NegativeInfinity, maxLat = double.NegativeInfinity;

        void Consider(double x, double y)
        {
            var (lat, lon) = place.GeoOfFo4(x, y);
            if (lon < minLon) minLon = lon;
            if (lon > maxLon) maxLon = lon;
            if (lat < minLat) minLat = lat;
            if (lat > maxLat) maxLat = lat;
        }

        for (int i = 0; i <= 16; i++)
        {
            double t = i / 16.0;
            double x = xMin + (xMax - xMin) * t;
            double y = yMin + (yMax - yMin) * t;
            Consider(x, yMin);
            Consider(x, yMax);
            Consider(xMin, y);
            Consider(xMax, y);
        }

        return (minLon - 0.001, minLat - 0.001, maxLon + 0.001, maxLat + 0.001);
    }

    public static HorizonLattice Build(HorizonSources sources, HorizonPlacement place, int minCellX, int minCellY, int widthCells, int heightCells)
    {
        int pointsX = widthCells * HorizonRing.PointsPerCell + 1, pointsY = heightCells * HorizonRing.PointsPerCell + 1;
        int pointCount = pointsX * pointsY;
        float[] landMetres = new float[pointCount], seaShare = new float[pointCount], seaFloor = new float[pointCount];
        float[] classShares = new float[pointCount * Classes.Length];
        float[] albedo = new float[pointCount * 3], albedoShare = new float[pointCount];
        int[] missingByRow = new int[pointsY];
        const double sampleCount = SubSamples * SubSamples;

        Parallel.For(0, pointsY, row =>
        {
            int missing = 0;
            for (int col = 0; col < pointsX; col++)
            {
                double pointX = ((long)minCellX * Q + (long)col * HorizonRing.Stride) * TerrainLodConstants.SampleSpacingFo4;
                double pointY = ((long)minCellY * Q + (long)row * HorizonRing.Stride) * TerrainLodConstants.SampleSpacingFo4;
                int index = row * pointsX + col;
                int seaCount = 0, finiteCount = 0, floorCount = 0, measured = 0;
                double elevationSum = 0.0, floorSum = 0.0;
                var albedoSum = Vector3.Zero;
                int[] classCounts = new int[Classes.Length];

                for (int a = 0; a < SubSamples; a++)
                {
                    double offsetX = ((a + 0.5) / SubSamples - 0.5) * PointSpacingFo4;
                    for (int b = 0; b < SubSamples; b++)
                    {
                        double offsetY = ((b + 0.5) / SubSamples - 0.5) * PointSpacingFo4;
                        var (lat, lon) = place.GeoOfFo4(pointX + offsetX, pointY + offsetY);
                        float elevation = sources.Elevation(lat, lon);
                        int cover = sources.LandCover(lat, lon);
                        bool sea = (float.IsNaN(elevation) || elevation <= SeaLevelTolerance) && (cover == 80 || cover == 0);
                        if (sea)
                        {
                            seaCount++;
                            float floor = sources.SeaFloor(lat, lon);
                            if (!float.IsNaN(floor)) { floorSum += floor; floorCount++; }
                        }
                        else if (!float.IsNaN(elevation)) { elevationSum += elevation; finiteCount++; }

                        if (!sea && sources.Albedo(lat, lon, out var seen)) { albedoSum += seen; measured++; continue; }
                        int classIndex = Array.IndexOf(Classes, cover);
                        if (classIndex >= 0) classCounts[classIndex]++;
                    }
                }

                float share = (float)(seaCount / sampleCount);
                seaShare[index] = share;
                bool isSea = share >= 0.5f;
                if (isSea || finiteCount == 0) { landMetres[index] = float.NaN; if (!isSea) missing++; }
                else landMetres[index] = (float)(elevationSum / finiteCount);
                seaFloor[index] = isSea && floorCount > 0 ? (float)(floorSum / floorCount) : float.NaN;

                int classBase = index * Classes.Length;
                for (int k = 0; k < Classes.Length; k++) classShares[classBase + k] = (float)(classCounts[k] / sampleCount);
                albedoShare[index] = (float)(measured / sampleCount);
                var mean = measured > 0 ? albedoSum / measured : new Vector3(float.NaN);
                (albedo[index * 3], albedo[index * 3 + 1], albedo[index * 3 + 2]) = (mean.X, mean.Y, mean.Z);
            }
            missingByRow[row] = missing;
        });

        int missingPoints = 0;
        for (int row = 0; row < pointsY; row++) missingPoints += missingByRow[row];
        float[] shoreMetres = ComputeShore(seaShare, pointsX, pointsY);
        return new HorizonLattice(minCellX, minCellY, widthCells, heightCells, landMetres, seaShare, classShares, shoreMetres,
                                  missingPoints, seaFloor, albedo, albedoShare);
    }

    private static float[] ComputeShore(float[] seaShare, int pointsX, int pointsY)
    {
        var land = new bool[seaShare.Length];
        for (int i = 0; i < land.Length; i++) land[i] = seaShare[i] < 0.5f;
        return HorizonDistance.Metres(land, pointsX, pointsY, PointSpacingFo4 * HorizonPlacement.MetresPerUnit);
    }
}
