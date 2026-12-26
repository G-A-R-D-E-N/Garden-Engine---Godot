using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public readonly record struct BookContent(string Html, byte Flags, uint TextOffsetX, uint TextOffsetY, string Model = "", string? FeaturedItemMessage = null)
{
    public const byte NoMenuFlag = 4;

    public bool OpensMenu => (Flags & NoMenuFlag) == 0;
}

public static class BookRecords
{
    public const string DefaultModel = "Note01/Note01.nif";
    public const string MeshRoot = "Meshes/";

    public static BookContent? Read(RadicleEnvironment env, StringTables strings, string baseKey)
    {
        try
        {
            if (!RecordKey.TryParse(baseKey, out var plugin, out var local) || env.Winner(new FormKey(plugin, local)) is not { } record)
                return null;
            var info = env.Info(record);
            if (info.Signature != "BOOK")
                return null;
            string? ModelOf(FormKey key)
            {
                try
                {
                    return env.Winner(key) is { } target && env.Info(target).Signature == "STAT" ? env.PrimaryModelPath(target) : null;
                }
                catch (RadicleException)
                {
                    return null;
                }
            }
            return From(env.Book(record), id => strings.Lookup(info.PluginIndex, StringTables.SourceFor("BOOK", "DESC"), id), ModelOf);
        }
        catch (Exception e) when (e is RadicleException or InvalidDataException)
        {
            return null;
        }
    }

    public static BookContent From(Radicle.Interop.BookRecord book, Func<uint, byte[]?> lookup, Func<FormKey, string?>? modelOf = null)
    {
        var html = book.Description.Kind switch
        {
            Radicle.Interop.Native.NameKind.Inline => book.Description.Text ?? "",
            Radicle.Interop.Native.NameKind.StringId => lookup(book.Description.StringId) is { } resolved ? GameText.Decode(resolved) : "",
            Radicle.Interop.Native.NameKind.Malformed => throw new InvalidDataException("Invalid BOOK DESC payload."),
            _ => "",
        };
        var model = book.InventoryArt is { } art ? modelOf?.Invoke(art) ?? "" : "";
        var featuredMessage = book.FeaturedItemMessage is { } fimd ? RecordKey.Format(fimd) : null;
        return book.Flags is { } flags
            ? new BookContent(html, flags, book.TextOffsetX, book.TextOffsetY, model, featuredMessage)
            : new BookContent(html, 0, 0, 0, model, featuredMessage);
    }

    public static string ModelPath(BookContent content)
    {
        var path = string.IsNullOrWhiteSpace(content.Model) ? DefaultModel : content.Model.Trim().Replace('\\', '/').TrimStart('/');
        return MeshRoot + (path.StartsWith(MeshRoot, StringComparison.OrdinalIgnoreCase) ? path[MeshRoot.Length..] : path);
    }
}
