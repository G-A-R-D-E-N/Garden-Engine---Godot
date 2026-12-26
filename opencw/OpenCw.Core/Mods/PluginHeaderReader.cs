using System.Buffers.Binary;
using System.Text;

namespace OpenCommonwealth.Core.Mods;

public enum PluginFileKind
{
    Master = 0,
    Plugin = 1,
    Light = 2,
}

public sealed record PluginHeaderInfo(
    bool IsMaster,
    bool IsLight,
    int RecordCount,
    string Author,
    string Description,
    IReadOnlyList<string> Masters,
    string Error = "",
    float HeaderVersion = 0.95f)
{
    public bool IsValid => Error.Length == 0;

    public bool IsNextGenOrNewer => HeaderVersion >= 0.99f;

    public static PluginHeaderInfo Failed(string error) =>
        new(false, false, -1, string.Empty, string.Empty, Array.Empty<string>(), error, 0f);
}

public sealed record Ba2HeaderInfo(
    uint Version,
    string ArchiveType,
    bool Supported,
    string Error = "")
{
    public bool IsValid => Error.Length == 0;

    public static Ba2HeaderInfo Failed(string error) =>
        new(0, string.Empty, false, error);
}

/// <summary>
/// Lightweight pure-C# reader for the header record of .esm, .esl, and .esp plugin files.
/// Reads flags, record count, author, description, and master dependencies without loading full records.
/// </summary>
public static class PluginHeaderReader
{
    private const int RecordHeaderBytes = 24;
    private const uint MasterFlag = 0x0000_0001u;
    private const uint LightFlag = 0x0000_0200u;
    private const uint MaxHeaderPayloadBytes = 8 * 1024 * 1024;

    public static PluginFileKind KindOf(string fileName, PluginHeaderInfo? header = null)
    {
        if (header is { IsValid: true })
        {
            if (header.IsLight) return PluginFileKind.Light;
            if (header.IsMaster) return PluginFileKind.Master;
        }

        var ext = Path.GetExtension(fileName);
        if (ext.Equals(".esl", StringComparison.OrdinalIgnoreCase)) return PluginFileKind.Light;
        if (ext.Equals(".esm", StringComparison.OrdinalIgnoreCase)) return PluginFileKind.Master;
        return PluginFileKind.Plugin;
    }

    public static PluginHeaderInfo Read(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return PluginHeaderInfo.Failed("Plugin path is empty.");

        if (!File.Exists(filePath))
            return PluginHeaderInfo.Failed("File not found.");

        try
        {
#pragma warning disable GRD004 // Pure-C# plugin header inspector in OpenCw.Core (used by GardenPlay launcher without native Radicle)
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
#pragma warning restore GRD004
            return Read(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PluginHeaderInfo.Failed(ex.Message);
        }
    }

    public static PluginHeaderInfo Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        Span<byte> header = stackalloc byte[RecordHeaderBytes];
        if (!ReadExact(stream, header))
            return PluginHeaderInfo.Failed("File is too small to contain a plugin header.");

        if (header[0] != (byte)'T' || header[1] != (byte)'E' || header[2] != (byte)'S' || header[3] != (byte)'4')
            return PluginHeaderInfo.Failed("Missing TES4 plugin header signature.");

        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
        var isMaster = (flags & MasterFlag) != 0;
        var isLight = (flags & LightFlag) != 0;

        if (dataSize > MaxHeaderPayloadBytes)
            return PluginHeaderInfo.Failed("Plugin header payload exceeds maximum supported size.");

        var payload = new byte[dataSize];
        if (dataSize > 0 && !ReadExact(stream, payload))
            return PluginHeaderInfo.Failed("Plugin header payload is truncated.");

        var headerVersion = 0.95f;
        var recordCount = -1;
        var author = string.Empty;
        var description = string.Empty;
        var masters = new List<string>();
        var masterSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        uint? extendedSize = null;
        var offset = 0;
        while (offset + 6 <= payload.Length)
        {
            var tag0 = payload[offset];
            var tag1 = payload[offset + 1];
            var tag2 = payload[offset + 2];
            var tag3 = payload[offset + 3];
            var rawSize = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset + 4, 2));
            offset += 6;

            var size = extendedSize ?? rawSize;
            extendedSize = null;

            if (size > (uint)(payload.Length - offset))
                break;

            var field = payload.AsSpan(offset, (int)size);
            offset += (int)size;

            if (IsTag(tag0, tag1, tag2, tag3, 'X', 'X', 'X', 'X'))
            {
                if (field.Length >= 4)
                    extendedSize = BinaryPrimitives.ReadUInt32LittleEndian(field);
                continue;
            }

            if (IsTag(tag0, tag1, tag2, tag3, 'H', 'E', 'D', 'R'))
            {
                if (field.Length >= 8)
                {
                    headerVersion = BinaryPrimitives.ReadSingleLittleEndian(field.Slice(0, 4));
                    recordCount = BinaryPrimitives.ReadInt32LittleEndian(field.Slice(4, 4));
                }
            }
            else if (IsTag(tag0, tag1, tag2, tag3, 'C', 'N', 'A', 'M'))
            {
                author = ReadZString(field);
            }
            else if (IsTag(tag0, tag1, tag2, tag3, 'S', 'N', 'A', 'M'))
            {
                description = ReadZString(field);
            }
            else if (IsTag(tag0, tag1, tag2, tag3, 'M', 'A', 'S', 'T'))
            {
                var master = ReadZString(field);
                if (!string.IsNullOrWhiteSpace(master) && masterSeen.Add(master))
                    masters.Add(master);
            }
        }

        return new PluginHeaderInfo(isMaster, isLight, recordCount, author, description, masters, string.Empty, headerVersion);
    }

    public static Ba2HeaderInfo ReadBa2Header(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Ba2HeaderInfo.Failed("Archive not found.");

        try
        {
#pragma warning disable GRD004 // Pure-C# BA2 version header inspector in OpenCw.Core (used by GardenPlay launcher without native Radicle)
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
#pragma warning restore GRD004
            Span<byte> header = stackalloc byte[12];
            if (!ReadExact(stream, header))
                return Ba2HeaderInfo.Failed("Archive is too small to contain a BA2 header.");

            if (header[0] != (byte)'B' || header[1] != (byte)'T' || header[2] != (byte)'D' || header[3] != (byte)'X')
                return Ba2HeaderInfo.Failed("Missing BTDX archive signature.");

            var version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
            var type = Encoding.ASCII.GetString(header.Slice(8, 4));
            var supported = version is 1u or 7u or 8u;
            return new Ba2HeaderInfo(version, type, supported);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Ba2HeaderInfo.Failed(ex.Message);
        }
    }

    private static bool IsTag(byte a, byte b, byte c, byte d, char ca, char cb, char cc, char cd) =>
        a == (byte)ca && b == (byte)cb && c == (byte)cc && d == (byte)cd;

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0)
                return false;
            total += read;
        }

        return true;
    }

    private static string ReadZString(ReadOnlySpan<byte> bytes)
    {
        var zero = bytes.IndexOf((byte)0);
        var slice = zero >= 0 ? bytes[..zero] : bytes;
        return Encoding.UTF8.GetString(slice).Trim();
    }
}
