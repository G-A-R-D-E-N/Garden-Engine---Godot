using System.Buffers.Binary;
using System.Text;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record TerrainSurface(float[] Vertices, float[] Normals, float[] Uvs, float[]? Colors, int[] Indices);

public sealed class TerrainResource
{
    private const uint EngineMajor = 4, EngineMinor = 9, FormatVersion = 6;
    // Named scene ids and UIDs only: without FORMAT_FLAG_REAL_T_IS_DOUBLE every real below is float32.
    private const uint FormatFlags = 1 | 2;
    private const int ReservedFields = 11;
    private const int CompressionBlock = 256 * 1024;
    private const uint ZstdCompressionMode = 2;

    // ARRAY_FORMAT_VERTEX | NORMAL | TEX_UV | INDEX and ARRAY_FLAG_FORMAT_VERSION_2.
    private const long SurfaceFormat = 1L | 2L | 16L | 4096L | (1L << 35);
    private const long SurfaceColorFormat = 8L;
    private const int TrianglePrimitive = 3;

    private sealed record Part(string Type, string Id, (string Name, object Value)[] Properties);
    private sealed record Ref(int Index);
    private sealed record Vectors(float[] Xyz);
    private sealed record Box(float[] PositionAndSize);
    private sealed record Vector4Zero;

    private readonly Part[] _parts;

    private TerrainResource(params Part[] parts) => _parts = parts;

    public static TerrainResource ArrayMesh(IReadOnlyList<TerrainSurface> surfaces) =>
        new(new Part("ArrayMesh", "1", [("_surfaces", surfaces.Select(Surface).ToArray<object>())]));

    public static TerrainResource ConcavePolygon(float[] faces)
    {
        if (faces.Length == 0 || faces.Length % 9 != 0) throw new InvalidDataException("collision faces must be whole triangles");
        return new(new Part("ConcavePolygonShape3D", "1", [("data", new Vectors(faces))]));
    }

    public static TerrainResource ImageTexture(byte[] rgba, int width, int height)
    {
        if (rgba.Length != width * height * 4) throw new InvalidDataException("image data does not match its size");
        (string, object)[] data = [("width", width), ("height", height), ("format", "RGBA8"), ("mipmaps", false), ("data", rgba)];
        return new(
            new Part("Image", "Image_1", [("data", data)]),
            new Part("ImageTexture", "1", [("image", new Ref(0))]));
    }

    public void Save(string path, Func<ReadOnlyMemory<byte>, byte[]?>? compress)
    {
        byte[] bytes = (compress == null ? null : Compressed(compress)) ?? Serialize(magic: true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProcessTemp.WriteThenMove(path, temp => File.WriteAllBytes(temp, bytes));
    }

    private byte[]? Compressed(Func<ReadOnlyMemory<byte>, byte[]?> compress)
    {
        byte[] payload = Serialize(magic: false);
        var blocks = new byte[payload.Length / CompressionBlock + 1][];
        for (int i = 0; i < blocks.Length; i++)
        {
            int start = i * CompressionBlock;
            if (compress(payload.AsMemory(start, Math.Min(CompressionBlock, payload.Length - start))) is not { } block) return null;
            blocks[i] = block;
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RSCC"u8);
        writer.Write(ZstdCompressionMode);
        writer.Write((uint)CompressionBlock);
        writer.Write((uint)payload.Length);
        foreach (var block in blocks) writer.Write((uint)block.Length);
        foreach (var block in blocks) writer.Write(block);
        writer.Write("RSCC"u8);
        writer.Flush();
        return stream.ToArray();
    }

    private byte[] Serialize(bool magic)
    {
        var names = _parts.SelectMany(p => p.Properties.Select(x => x.Name)).Distinct(StringComparer.Ordinal).ToList();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        if (magic) writer.Write("RSRC"u8);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(EngineMajor);
        writer.Write(EngineMinor);
        writer.Write(FormatVersion);
        WriteText(writer, _parts[^1].Type);
        writer.Write(0UL);
        writer.Write(FormatFlags);
        writer.Write(ulong.MaxValue);
        for (int i = 0; i < ReservedFields; i++) writer.Write(0u);
        writer.Write((uint)names.Count);
        foreach (var name in names) WriteText(writer, name);
        writer.Write(0u);
        writer.Write((uint)_parts.Length);
        var offsets = new long[_parts.Length];
        for (int i = 0; i < _parts.Length; i++)
        {
            WriteText(writer, "local://" + _parts[i].Id);
            offsets[i] = stream.Position;
            writer.Write(0UL);
        }
        for (int i = 0; i < _parts.Length; i++)
        {
            long start = stream.Position;
            stream.Position = offsets[i];
            writer.Write((ulong)start);
            stream.Position = start;
            WriteText(writer, _parts[i].Type);
            writer.Write((uint)_parts[i].Properties.Length);
            foreach (var (name, value) in _parts[i].Properties)
            {
                writer.Write((uint)names.IndexOf(name));
                WriteValue(writer, value);
            }
        }
        writer.Write("RSRC"u8);
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteText(BinaryWriter writer, string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        writer.Write((uint)(utf8.Length + 1));
        writer.Write(utf8);
        writer.Write((byte)0);
    }

    private static void WriteValue(BinaryWriter writer, object value)
    {
        switch (value)
        {
            case bool flag:
                writer.Write(2u);
                writer.Write(flag ? 1u : 0u);
                break;
            case int number:
                writer.Write(3u);
                writer.Write(number);
                break;
            case long number:
                writer.Write(40u);
                writer.Write(number);
                break;
            case string text:
                writer.Write(5u);
                WriteText(writer, text);
                break;
            case byte[] bytes:
                writer.Write(31u);
                writer.Write((uint)bytes.Length);
                writer.Write(bytes);
                for (int i = bytes.Length; i % 4 != 0; i++) writer.Write((byte)0);
                break;
            case Vectors vectors:
                writer.Write(35u);
                writer.Write((uint)(vectors.Xyz.Length / 3));
                foreach (float f in vectors.Xyz) writer.Write(f);
                break;
            case Box box:
                writer.Write(15u);
                foreach (float f in box.PositionAndSize) writer.Write(f);
                break;
            case Vector4Zero:
                writer.Write(50u);
                for (int i = 0; i < 4; i++) writer.Write(0f);
                break;
            case Ref reference:
                writer.Write(24u);
                writer.Write(2u);
                writer.Write((uint)reference.Index);
                break;
            case (string, object)[] dictionary:
                writer.Write(26u);
                writer.Write((uint)dictionary.Length);
                foreach (var (key, item) in dictionary)
                {
                    WriteValue(writer, key);
                    WriteValue(writer, item);
                }
                break;
            case object[] array:
                writer.Write(30u);
                writer.Write((uint)array.Length);
                foreach (var item in array) WriteValue(writer, item);
                break;
            default:
                throw new InvalidDataException($"unsupported resource value {value.GetType().Name}");
        }
    }

    private static (string, object)[] Surface(TerrainSurface surface)
    {
        int count = surface.Vertices.Length / 3;
        if (count == 0 || count > ushort.MaxValue + 1 || surface.Vertices.Length != count * 3
            || surface.Normals.Length != count * 3 || surface.Uvs.Length != count * 2
            || (surface.Colors != null && surface.Colors.Length != count * 4))
            throw new InvalidDataException("terrain surface arrays do not match");

        var vertexData = new byte[count * 16];
        Buffer.BlockCopy(surface.Vertices, 0, vertexData, 0, count * 12);
        for (int i = 0; i < count; i++)
        {
            var (u, v) = Octahedron(surface.Normals[i * 3], surface.Normals[i * 3 + 1], surface.Normals[i * 3 + 2]);
            BinaryPrimitives.WriteUInt16LittleEndian(vertexData.AsSpan(count * 12 + i * 4), u);
            BinaryPrimitives.WriteUInt16LittleEndian(vertexData.AsSpan(count * 12 + i * 4 + 2), v);
        }

        int colorBytes = surface.Colors == null ? 0 : 4, stride = colorBytes + 8;
        var attributes = new byte[count * stride];
        for (int i = 0; i < count; i++)
        {
            for (int c = 0; c < colorBytes; c++)
                attributes[i * stride + c] = (byte)Math.Clamp(surface.Colors![i * 4 + c] * 255.0, 0.0, 255.0);
            BinaryPrimitives.WriteSingleLittleEndian(attributes.AsSpan(i * stride + colorBytes), surface.Uvs[i * 2]);
            BinaryPrimitives.WriteSingleLittleEndian(attributes.AsSpan(i * stride + colorBytes + 4), surface.Uvs[i * 2 + 1]);
        }

        var indexData = new byte[surface.Indices.Length * 2];
        for (int i = 0; i < surface.Indices.Length; i++)
        {
            if ((uint)surface.Indices[i] >= (uint)count) throw new InvalidDataException("terrain index out of range");
            BinaryPrimitives.WriteUInt16LittleEndian(indexData.AsSpan(i * 2), (ushort)surface.Indices[i]);
        }

        long format = SurfaceFormat | (surface.Colors == null ? 0 : SurfaceColorFormat);
        return
        [
            ("format", format),
            ("primitive", TrianglePrimitive),
            ("vertex_data", vertexData),
            ("vertex_count", count),
            ("attribute_data", attributes),
            ("aabb", Bounds(surface.Vertices)),
            ("uv_scale", new Vector4Zero()),
            ("index_data", indexData),
            ("index_count", surface.Indices.Length),
        ];
    }

    private static Box Bounds(float[] xyz)
    {
        float[] min = [xyz[0], xyz[1], xyz[2]], max = [xyz[0], xyz[1], xyz[2]];
        for (int i = 0; i < xyz.Length; i++)
        {
            min[i % 3] = Math.Min(min[i % 3], xyz[i]);
            max[i % 3] = Math.Max(max[i % 3], xyz[i]);
        }
        return new Box([min[0], min[1], min[2], max[0] - min[0], max[1] - min[1], max[2] - min[2]]);
    }

    private static (ushort, ushort) Octahedron(float x, float y, float z)
    {
        float sum = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
        if (sum > 0f) (x, y, z) = (x / sum, y / sum, z / sum);
        var (ox, oy) = z >= 0f
            ? (x, y)
            : ((1f - Math.Abs(y)) * (x >= 0f ? 1f : -1f), (1f - Math.Abs(x)) * (y >= 0f ? 1f : -1f));
        return (Unorm(ox * 0.5f + 0.5f), Unorm(oy * 0.5f + 0.5f));
    }

    private static ushort Unorm(float value) => (ushort)Math.Clamp(value * 65535.0, 0.0, 65535.0);
}
