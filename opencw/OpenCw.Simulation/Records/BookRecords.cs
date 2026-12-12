using System.Buffers.Binary;
using System.Text;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public readonly record struct BookContent(string Html, byte Flags, uint TextOffsetX, uint TextOffsetY, string Model = "")
{
    public const byte NoMenuFlag = 4;

    public bool OpensMenu => (Flags & NoMenuFlag) == 0;
}

public static class BookRecords
{
    public const int DataLength = 13;
    public const string DefaultModel = "Note01/Note01.nif";
    public const string MeshRoot = "Meshes/";

    private static readonly Encoding Cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    public static BookContent? Read(RadicleEnvironment env, StringTables strings, string baseKey)
    {
        try
        {
            if (!RecordKey.TryParse(baseKey, out var plugin, out var local) || env.Winner(new FormKey(plugin, local)) is not { } record)
                return null;
            var info = env.Info(record);
            if (info.Signature != "BOOK")
                return null;
            var fields = env.ReadPayload(record).Subrecords;
            byte[]? Single(string signature)
            {
                byte[]? found = null;
                foreach (var field in fields)
                {
                    if (field.Signature != signature)
                        continue;
                    if (found is not null)
                        throw new InvalidDataException($"Duplicate BOOK {signature} fields.");
                    found = field.Bytes;
                }
                return found;
            }
            string? ModelOf(uint raw)
            {
                try
                {
                    return env.ResolveFormId(record, raw) is { } key && env.Winner(key) is { } target && env.Info(target).Signature == "STAT" ? env.PrimaryModelPath(target) : null;
                }
                catch (RadicleException)
                {
                    return null;
                }
            }
            return Decode(Single("DESC"), Single("DNAM"), env.Plugins[info.PluginIndex].Localized,
                id => strings.Lookup(info.PluginIndex, StringTables.SourceFor("BOOK", "DESC"), id), Single("INAM"), ModelOf);
        }
        catch (Exception e) when (e is RadicleException or InvalidDataException)
        {
            return null;
        }
    }

    public static BookContent Decode(byte[]? desc, byte[]? dnam, bool localized, Func<uint, byte[]?> lookup, byte[]? inam = null, Func<uint, string?>? modelOf = null)
    {
        var html = "";
        if (desc is not null)
        {
            if (localized)
            {
                if (desc.Length != 4)
                    throw new InvalidDataException("Invalid localized BOOK DESC payload length.");
                html = lookup(BinaryPrimitives.ReadUInt32LittleEndian(desc)) is { } resolved ? Cp1252.GetString(resolved) : "";
            }
            else
            {
                var end = Array.IndexOf(desc, (byte)0);
                if (end < 0)
                    throw new InvalidDataException("BOOK DESC is not terminated.");
                html = Cp1252.GetString(desc, 0, end);
            }
        }
        if (dnam is { } data && data.Length != DataLength)
            throw new InvalidDataException("Invalid BOOK DNAM payload length.");
        var model = inam is { Length: 4 } ? modelOf?.Invoke(BinaryPrimitives.ReadUInt32LittleEndian(inam)) ?? "" : "";
        return dnam is null
            ? new BookContent(html, 0, 0, 0, model)
            : new BookContent(html, dnam[0], BinaryPrimitives.ReadUInt32LittleEndian(dnam.AsSpan(5, 4)), BinaryPrimitives.ReadUInt32LittleEndian(dnam.AsSpan(9, 4)), model);
    }

    public static string ModelPath(BookContent content)
    {
        var path = string.IsNullOrWhiteSpace(content.Model) ? DefaultModel : content.Model.Trim().Replace('\\', '/').TrimStart('/');
        return MeshRoot + (path.StartsWith(MeshRoot, StringComparison.OrdinalIgnoreCase) ? path[MeshRoot.Length..] : path);
    }
}
