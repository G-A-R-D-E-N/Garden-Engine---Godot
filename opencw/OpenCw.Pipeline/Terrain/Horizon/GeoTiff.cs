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

public sealed class GeoTiff : IDisposable
{
    private const ushort ImageWidthTag = 256, ImageLengthTag = 257, BitsPerSampleTag = 258, CompressionTag = 259, StripOffsetsTag = 273, SamplesPerPixelTag = 277;
    private const ushort RowsPerStripTag = 278, StripByteCountsTag = 279, PlanarConfigurationTag = 284, PredictorTag = 317, TileWidthTag = 322;
    private const ushort TileLengthTag = 323, TileOffsetsTag = 324, TileByteCountsTag = 325, SampleFormatTag = 339;
    private const ushort ModelPixelScaleTag = 33550, ModelTiepointTag = 33922, GeoKeyDirectoryTag = 34735, NoDataTag = 42113;

    private readonly FileStream _stream;
    private readonly Dictionary<ushort, Tag> _tags;
    private readonly int _bitsPerSample, _sampleFormat, _compression, _predictor;
    private readonly bool _tiled;
    private readonly int _tilesAcross;
    private readonly uint[] _offsets, _byteCounts;

    public int Width { get; }
    public int Height { get; }
    public int TileWidth { get; }
    public int TileHeight { get; }
    public double? NoData { get; }
    public bool PixelIsPoint { get; }
    public double OriginX { get; }
    public double OriginY { get; }
    public double ScaleX { get; }
    public double ScaleY { get; }

    private GeoTiff(FileStream stream)
    {
        _stream = stream;
        _tags = ParseIfd(stream);
        Width = ToInt(RequiredUInt(ImageWidthTag));
        Height = ToInt(RequiredUInt(ImageLengthTag));
        if (Width == 0 || Height == 0) throw new InvalidDataException("TIFF image dimensions must be positive.");
        if (ToInt(UIntOr(SamplesPerPixelTag, 1)) != 1) throw new InvalidDataException("Only single-sample TIFF images are supported.");
        if (ToInt(UIntOr(PlanarConfigurationTag, 1)) != 1) throw new InvalidDataException("Only planar configuration 1 is supported.");
        _bitsPerSample = ToInt(RequiredUInt(BitsPerSampleTag));
        _sampleFormat = ToInt(UIntOr(SampleFormatTag, 1));
        _compression = ToInt(UIntOr(CompressionTag, 1));
        _predictor = ToInt(UIntOr(PredictorTag, 1));
        if ((_bitsPerSample, _sampleFormat) is not ((8, 1) or (32, 3))) throw new InvalidDataException("Only 8-bit unsigned or 32-bit float samples are supported.");
        if (_compression != 1 && _compression != 5 && _compression != 8 && _compression != 32946) throw new InvalidDataException("Unsupported TIFF compression.");
        if (_predictor != 1 && _predictor != 2 && _predictor != 3) throw new InvalidDataException("Unsupported TIFF predictor.");
        if ((_predictor == 2 && _bitsPerSample != 8) || (_predictor == 3 && _bitsPerSample != 32)) throw new InvalidDataException("Predictor does not match BitsPerSample.");
        _tiled = _tags.ContainsKey(TileWidthTag) || _tags.ContainsKey(TileLengthTag) || _tags.ContainsKey(TileOffsetsTag) || _tags.ContainsKey(TileByteCountsTag);
        TileWidth = _tiled ? ToInt(RequiredUInt(TileWidthTag)) : Width;
        TileHeight = _tiled ? ToInt(RequiredUInt(TileLengthTag)) : ToInt(Math.Min(UIntOr(RowsPerStripTag, (uint)Height), (uint)Height));
        if (TileWidth <= 0 || TileHeight <= 0) throw new InvalidDataException("TIFF tile or strip dimensions must be positive.");
        _tilesAcross = (Width + TileWidth - 1) / TileWidth;
        int count = ExpectedCount(_tilesAcross, (Height + TileHeight - 1) / TileHeight);
        _offsets = UInts(_tiled ? TileOffsetsTag : StripOffsetsTag);
        _byteCounts = UInts(_tiled ? TileByteCountsTag : StripByteCountsTag);
        if (_offsets.Length < count || _byteCounts.Length < count) throw new InvalidDataException("Tile or strip offset or byte-count array is too short.");
        var scale = Doubles(ModelPixelScaleTag);
        if (scale.Length < 2) throw new InvalidDataException("ModelPixelScale must contain at least two values.");
        ScaleX = scale[0];
        ScaleY = scale[1];
        if (!(ScaleX > 0) || !(ScaleY > 0)) throw new InvalidDataException("ModelPixelScale values must be positive.");
        var tiepoint = Doubles(ModelTiepointTag);
        if (tiepoint.Length < 6) throw new InvalidDataException("ModelTiepoint must contain at least six values.");
        OriginX = tiepoint[3] - tiepoint[0] * ScaleX;
        OriginY = tiepoint[4] + tiepoint[1] * ScaleY;
        string? noDataText = AsciiOrNull(NoDataTag);
        if (noDataText is not null)
        {
            if (noDataText.Length == 0 || !double.TryParse(noDataText, NumberStyles.Float, CultureInfo.InvariantCulture, out double noData)) throw new InvalidDataException("GDAL_NODATA is not a valid number.");
            NoData = noData;
        }
        var geoKeys = OptionalUInts(GeoKeyDirectoryTag);
        if (geoKeys is not null && geoKeys.Length >= 4)
        {
            uint keyCount = geoKeys[3];
            if (keyCount > (uint)((geoKeys.Length - 4) / 4)) throw new InvalidDataException("GeoKeyDirectory is truncated.");
            for (int i = 0; i < (int)keyCount; i++)
            {
                int p = 4 + i * 4;
                uint value = geoKeys[p + 3];
                if (geoKeys[p] == 1024 && value != 2)
                    throw new NotSupportedException("Only geographic (latitude/longitude) GeoTIFFs are supported.");
                if (geoKeys[p] != 1025) continue;
                if (value == 2) PixelIsPoint = true;
                else if (value != 1) throw new InvalidDataException("GTRasterTypeGeoKey has an unknown value.");
            }
        }
    }

    public static GeoTiff Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { return new GeoTiff(stream); }
        catch { stream.Dispose(); throw; }
    }

    public float[] Read(int x0, int y0, int width, int height)
    {
        if (width < 0 || height < 0 || (long)width * height > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(width));
        var result = new float[width * height];
        Array.Fill(result, float.NaN);
        if (width == 0 || height == 0) return result;
        int ix0 = (int)Math.Max(0L, x0), iy0 = (int)Math.Max(0L, y0);
        int ix1 = (int)Math.Min((long)Width, (long)x0 + width), iy1 = (int)Math.Min((long)Height, (long)y0 + height);
        if (ix0 >= ix1 || iy0 >= iy1) return result;
        for (int ty = iy0 / TileHeight; ty <= (iy1 - 1) / TileHeight; ty++)
        {
            int sy = ty * TileHeight, rows = _tiled ? TileHeight : Math.Min(TileHeight, Height - sy);
            int copyY1 = Math.Min(iy1, sy + rows);
            for (int tx = ix0 / TileWidth; tx <= (ix1 - 1) / TileWidth; tx++)
            {
                int sx = tx * TileWidth;
                int copyX0 = Math.Max(ix0, sx), copyWidth = Math.Min(ix1, sx + TileWidth) - copyX0;
                float[] data = DecodeSegment(ty * _tilesAcross + tx, rows);
                for (int y = Math.Max(iy0, sy); y < copyY1; y++)
                    Array.Copy(data, (y - sy) * TileWidth + (copyX0 - sx), result, (y - y0) * width + (copyX0 - x0), copyWidth);
            }
        }
        return result;
    }

    public float Pixel(int x, int y) => Read(x, y, 1, 1)[0];

    public void Dispose() => _stream.Dispose();

    private float[] DecodeSegment(int index, int rows)
    {
        int rawLength = TileWidth * (_bitsPerSample / 8) * rows;
        int byteCount = ToInt(_byteCounts[index]);
        if (byteCount <= 0) throw new InvalidDataException("A TIFF tile has no data.");
        byte[] encoded = ReadAt(_stream, _offsets[index], byteCount);
        byte[] raw = _compression switch
        {
            1 => Uncompressed(encoded, rawLength),
            5 => LzwDecode(encoded, rawLength),
            8 or 32946 => Inflate(encoded, rawLength),
            _ => throw new InvalidDataException("Unsupported TIFF compression.")
        };
        ApplyPredictor(raw, TileWidth, rows);
        return ToFloats(raw);
    }

    private void ApplyPredictor(byte[] raw, int width, int rows)
    {
        if (_predictor == 1) return;
        int rowBytes = width * (_bitsPerSample / 8);
        var row = new byte[rowBytes];
        for (int r = 0; r < rows; r++)
        {
            int o = r * rowBytes;
            for (int i = 1; i < rowBytes; i++) raw[o + i] = (byte)(raw[o + i] + raw[o + i - 1]);
            if (_predictor == 2) continue;
            Array.Copy(raw, o, row, 0, rowBytes);
            for (int x = 0; x < width; x++)
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(o + x * 4, 4),
                    ((uint)row[x] << 24) | ((uint)row[width + x] << 16) | ((uint)row[2 * width + x] << 8) | row[3 * width + x]);
        }
    }

    private float[] ToFloats(byte[] raw) =>
        _bitsPerSample == 8 ? Array.ConvertAll(raw, b => (float)b) : MemoryMarshal.Cast<byte, float>(raw).ToArray();

    private static byte[] Uncompressed(byte[] data, int length)
    {
        if (data.Length < length) throw new InvalidDataException("TIFF strip or tile data is shorter than expected.");
        if (data.Length == length) return data;
        var result = new byte[length];
        Array.Copy(data, result, length);
        return result;
    }

    private static byte[] Inflate(byte[] data, int length)
    {
        using var input = new MemoryStream(data, false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        var output = new byte[length];
        try { zlib.ReadExactly(output); }
        catch (EndOfStreamException) { throw new InvalidDataException("Deflate data is shorter than the strip or tile."); }
        if (zlib.ReadByte() != -1) throw new InvalidDataException("Deflate data is longer than the strip or tile.");
        return output;
    }

    private static byte[] LzwDecode(byte[] data, int length)
    {
        var output = new byte[length];
        var prefix = new int[4096];
        var suffix = new byte[4096];
        var first = new byte[4096];
        var itemLength = new int[4096];
        for (int i = 0; i < 256; i++) { prefix[i] = -1; suffix[i] = (byte)i; first[i] = (byte)i; itemLength[i] = 1; }
        int next = 258, width = 9, previous = -1, outPos = 0, bitPos = 0;
        while (outPos < length)
        {
            int code = ReadCode(data, ref bitPos, width);
            if (code == 256) { next = 258; width = 9; previous = -1; continue; }
            if (code == 257) break;
            int firstChar;
            if (code < next)
            {
                int end = outPos + itemLength[code];
                if (end > length) throw new InvalidDataException("LZW data overflows the strip or tile.");
                for (int p = end, c = code; c >= 0; c = prefix[c]) output[--p] = suffix[c];
                outPos = end;
                firstChar = first[code];
            }
            else if (code == next && previous >= 0)
            {
                int end = outPos + itemLength[previous] + 1;
                if (end > length) throw new InvalidDataException("LZW data overflows the strip or tile.");
                for (int p = outPos + itemLength[previous], c = previous; c >= 0; c = prefix[c]) output[--p] = suffix[c];
                output[end - 1] = first[previous];
                outPos = end;
                firstChar = first[previous];
            }
            else throw new InvalidDataException("LZW code is outside the dictionary.");
            if (previous >= 0 && next < 4096)
            {
                prefix[next] = previous; suffix[next] = (byte)firstChar; itemLength[next] = itemLength[previous] + 1; first[next] = first[previous];
                next++;
                if (width < 12 && next == (1 << width) - 1) width++;
            }
            previous = code;
        }
        if (outPos != length) throw new InvalidDataException("LZW data is shorter than the strip or tile.");
        return output;
    }

    private static int ReadCode(byte[] data, ref int bitPos, int width)
    {
        if ((long)bitPos + width > (long)data.Length * 8) throw new InvalidDataException("LZW data ends in the middle of a code.");
        int code = 0;
        for (int i = 0; i < width; i++) code = (code << 1) | ((data[bitPos >> 3] >> (7 - (bitPos++ & 7))) & 1);
        return code;
    }

    private static Dictionary<ushort, Tag> ParseIfd(FileStream stream)
    {
        byte[] header = ReadAt(stream, 0, 8);
        if (header[0] == (byte)'I' && header[1] == (byte)'I')
        {
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
            if (version == 43) throw new NotSupportedException("BigTIFF is not supported.");
            if (version != 42) throw new InvalidDataException($"Unsupported TIFF version {version}.");
        }
        else if (header[0] == (byte)'M' && header[1] == (byte)'M') throw new NotSupportedException("Big-endian TIFF is not supported.");
        else throw new InvalidDataException("The file is not a TIFF image.");
        uint ifdOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        if (ifdOffset == 0) throw new InvalidDataException("The TIFF has no IFD.");
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(ReadAt(stream, ifdOffset, 2));
        if (count == 0) throw new InvalidDataException("The first TIFF IFD is empty.");
        byte[] records = ReadAt(stream, ifdOffset + 2L, count * 12);
        var result = new Dictionary<ushort, Tag>();
        for (int i = 0; i < count; i++)
        {
            int p = i * 12;
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(records.AsSpan(p, 2));
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(records.AsSpan(p + 2, 2));
            uint valueCount = BinaryPrimitives.ReadUInt32LittleEndian(records.AsSpan(p + 4, 4));
            int typeSize = TypeSize(type);
            if (typeSize == 0 && valueCount != 0) throw new InvalidDataException($"TIFF tag {tag} has an unsupported type.");
            long totalLength = (long)typeSize * valueCount;
            if (totalLength > int.MaxValue) throw new InvalidDataException($"TIFF tag {tag} is too large.");
            byte[] value = totalLength <= 4
                ? records.AsSpan(p + 8, (int)totalLength).ToArray()
                : ReadAt(stream, BinaryPrimitives.ReadUInt32LittleEndian(records.AsSpan(p + 8, 4)), (int)totalLength);
            result[tag] = new Tag(type, valueCount, value);
        }
        return result;
    }

    private static byte[] ReadAt(FileStream stream, long offset, int count)
    {
        if (offset < 0 || count < 0 || offset > stream.Length - count) throw new InvalidDataException("TIFF data lies outside the file.");
        stream.Position = offset;
        var data = new byte[count];
        try { stream.ReadExactly(data); }
        catch (EndOfStreamException) { throw new InvalidDataException("Unexpected end of TIFF file."); }
        return data;
    }

    private static int TypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 => 8,
        _ => 0
    };

    private uint RequiredUInt(ushort tag)
    {
        if (!_tags.TryGetValue(tag, out var entry) || entry.Count == 0) throw new InvalidDataException($"TIFF tag {tag} is missing.");
        return ReadUInts(entry)[0];
    }

    private uint UIntOr(ushort tag, uint fallback) => !_tags.TryGetValue(tag, out var entry) || entry.Count == 0 ? fallback : ReadUInts(entry)[0];

    private uint[] UInts(ushort tag) => OptionalUInts(tag) ?? throw new InvalidDataException($"TIFF tag {tag} is missing.");

    private uint[]? OptionalUInts(ushort tag) => _tags.TryGetValue(tag, out var entry) && entry.Count > 0 ? ReadUInts(entry) : null;

    private static uint[] ReadUInts(Tag entry)
    {
        int count = (int)entry.Count;
        var result = new uint[count];
        switch (entry.Type)
        {
            case 1: case 6: case 7: for (int i = 0; i < count; i++) result[i] = entry.Data[i]; break;
            case 3: for (int i = 0; i < count; i++) result[i] = BinaryPrimitives.ReadUInt16LittleEndian(entry.Data.AsSpan(i * 2, 2)); break;
            case 4: case 13: for (int i = 0; i < count; i++) result[i] = BinaryPrimitives.ReadUInt32LittleEndian(entry.Data.AsSpan(i * 4, 4)); break;
            default: throw new InvalidDataException($"TIFF tag type {entry.Type} is not an integer type.");
        }
        return result;
    }

    private double[] Doubles(ushort tag)
    {
        if (!_tags.TryGetValue(tag, out var entry) || entry.Count == 0) throw new InvalidDataException($"TIFF tag {tag} is missing.");
        if (entry.Type != 12) throw new InvalidDataException($"TIFF tag {tag} is not a DOUBLE array.");
        var result = new double[(int)entry.Count];
        for (int i = 0; i < result.Length; i++) result[i] = BinaryPrimitives.ReadDoubleLittleEndian(entry.Data.AsSpan(i * 8, 8));
        return result;
    }

    private string? AsciiOrNull(ushort tag) => _tags.TryGetValue(tag, out var entry) && entry.Count > 0
        ? entry.Type == 2 ? Encoding.ASCII.GetString(entry.Data).Trim('\0', ' ', '\t', '\r', '\n') : throw new InvalidDataException($"TIFF tag {tag} is not ASCII.")
        : null;
    private static int ToInt(uint value) => value > int.MaxValue ? throw new InvalidDataException("A TIFF dimension is too large.") : (int)value;

    private static int ExpectedCount(int across, int down)
    {
        long count = (long)across * down;
        return count > 0 && count <= int.MaxValue ? (int)count : throw new InvalidDataException("TIFF tile grid is too large.");
    }

    private readonly record struct Tag(ushort Type, uint Count, byte[] Data);
}

public readonly record struct CellBox(int MinX, int MinY, int MaxX, int MaxY)
{
    public bool Contains(int x, int y) => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

public sealed record HorizonSeam(CellBox? Land = null, double ReachMetres = 4670, double BandFadeMetres = 117)
{
    public const double BandColourMetres = 1170, ShoreRiseMetres = 2;
    public const int StaleBytes = 3;

    public CellBox LandBox(WorldHeightfield world)
    {
        if (Land is { } box) return box;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (var (gx, gy) in world.CellCoords)
        {
            if (!world.TryGetCell(gx, gy, out var h) || h.Max() < (float)HorizonPlacement.WaterPlaneUnits) continue;
            (minX, minY, maxX, maxY) = (Math.Min(minX, gx), Math.Min(minY, gy), Math.Max(maxX, gx), Math.Max(maxY, gy));
        }
        if (minX > maxX) throw new InvalidOperationException("the world has no land above the water plane to seam the ring to");
        return new CellBox(minX, minY, maxX, maxY);
    }
}

public sealed record HorizonHarbour(double FromDegrees = 30, double ToDegrees = 150, double FadeDegrees = 5,
                                    double ReachMetres = 5000, double FadeMetres = 1000, double DepthMetres = 5);
