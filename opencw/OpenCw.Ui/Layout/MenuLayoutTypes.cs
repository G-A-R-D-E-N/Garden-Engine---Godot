using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System;

namespace OpenCommonwealth.Services.Ui.Layout;

public interface IMenuLayoutSource
{
    int AbiVersion { get; }
    string? InstallFingerprint { get; }
    IReadOnlyList<MenuLayout> ReadAll();
}

public enum LayoutRowKind
{
    Shape,
    Bitmap,
    Text,
    Clip,
}

public enum LayoutTextAlign
{
    Left,
    Center,
    Right,
    Justify,
}

public readonly record struct LayoutRect(double X, double Y, double Width, double Height);

public sealed record TextStyle(
    int? FontId,
    double FontSize,
    uint Rgba,
    LayoutTextAlign Align,
    bool Multiline,
    bool WordWrap,
    bool AutoSize,
    string InitialText,
    string? FontClass = null);

public sealed record LayoutRow(
    string Path,
    LayoutRowKind Kind,
    int Depth,
    bool Visible,
    LayoutRect Rect,
    TextStyle? Text);

public sealed record LayoutFont(
    int FontId,
    string Name,
    bool? Bold,
    bool? Italic,
    string? FontName,
    string? FontClass,
    uint? GlyphCount,
    IReadOnlyList<ushort>? Codes);

public sealed record MenuLayout(
    string Menu,
    string State,
    double StageWidth,
    double StageHeight,
    IReadOnlyList<LayoutFont> Fonts,
    IReadOnlyList<LayoutRow> Rows)
{
    public LayoutRow? Row(string path) => Rows.FirstOrDefault(row => row.Path == path);
}

public static class LayoutRows
{
    public static (MenuLayout Layout, LayoutRow Row)? Resolve(MenuLayout? primary, MenuLayout fallback, string path)
    {
        if (primary is not null && primary.Row(path) is { } cached) return (primary, cached);
        if (fallback.Row(path) is { } defaults) return (fallback, defaults);
        return null;
    }
}

public sealed record MenuSwfRef(string Menu, string? Archive, string Entry, IReadOnlyDictionary<string, string> Rows);

public static class MenuSwfMapping
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static IReadOnlyList<MenuSwfRef> Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"menu layout mapping is not valid JSON: {ex.Message}", ex);
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("menus", out var menus)
                || menus.ValueKind != JsonValueKind.Array)
                throw new FormatException("menu layout mapping needs a \"menus\" array");
            var refs = new List<MenuSwfRef>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in menus.EnumerateArray())
            {
                var entry = ReadRef(item);
                if (!seen.Add(entry.Menu))
                    throw new FormatException($"menu layout mapping lists menu \"{entry.Menu}\" twice");
                refs.Add(entry);
            }
            return refs;
        }
    }

    private static MenuSwfRef ReadRef(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new FormatException("each menu layout mapping entry must be an object");
        var menu = RequiredString(item, "menu");
        var entry = RequiredString(item, "entry");
        var archive = OptionalString(item, "archive", menu);
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        if (item.TryGetProperty("rows", out var rowMap))
        {
            if (rowMap.ValueKind != JsonValueKind.Object)
                throw new FormatException($"menu \"{menu}\": \"rows\" must be an object");
            foreach (var row in rowMap.EnumerateObject())
            {
                if (row.Value.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(row.Value.GetString()))
                    throw new FormatException($"menu \"{menu}\": row \"{row.Name}\" must map to a non-empty path");
                rows[row.Name] = row.Value.GetString()!;
            }
        }
        return new MenuSwfRef(menu, archive, entry, rows);
    }

    private static string RequiredString(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new FormatException($"menu layout mapping entry needs a non-empty \"{name}\"");
        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement item, string name, string menu)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException($"menu \"{menu}\": \"{name}\" must be a string");
        var text = value.GetString();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

public readonly record struct StageTransform(double Scale, double OffsetX, double OffsetY)
{
    public LayoutRect Apply(LayoutRect rect) =>
        new(OffsetX + rect.X * Scale, OffsetY + rect.Y * Scale, rect.Width * Scale, rect.Height * Scale);
}

public static class StageFit
{
    public static StageTransform Fit(LayoutRect area, LayoutRect safe, double stageWidth, double stageHeight)
    {
        var box = safe.Width > 0 && safe.Height > 0 ? safe : area;
        double scale = Math.Min(box.Width / stageWidth, box.Height / stageHeight);
        return new StageTransform(
            scale,
            box.X + (box.Width - stageWidth * scale) / 2,
            box.Y + (box.Height - stageHeight * scale) / 2);
    }
}

public sealed record TextPresentation(
    double Size,
    uint Rgba,
    LayoutTextAlign Align,
    bool Wrap,
    bool Bold,
    bool Italic,
    string? FontName);

public static class TextPresentations
{
    public static TextPresentation? Resolve(MenuLayout layout, LayoutRow row, double stageScale)
    {
        if (row.Text is not { } style) return null;
        var font = layout.Fonts.FirstOrDefault(candidate => candidate.FontId == style.FontId);
        if (font is null && !string.IsNullOrEmpty(style.FontClass))
            font = layout.Fonts.FirstOrDefault(candidate => candidate.FontClass == style.FontClass);
        return new TextPresentation(
            double.IsFinite(style.FontSize * stageScale) ? Math.Max(1, style.FontSize * stageScale) : 1,
            style.Rgba,
            style.Align,
            style.Multiline && style.WordWrap,
            font?.Bold ?? false,
            font?.Italic ?? false,
            font?.FontName);
    }
}
