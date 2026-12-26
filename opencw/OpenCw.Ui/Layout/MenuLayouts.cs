using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text;
using OpenCommonwealth.Services.Ui.Records;
using SwfBoundsRecord = global::Radicle.Interop.SwfBoundsRecord;
using SwfCharacterKind = global::Radicle.Interop.SwfCharacterKind;
using SwfLayoutFontRecord = global::Radicle.Interop.SwfLayoutFontRecord;
using SwfLayoutRecord = global::Radicle.Interop.SwfLayoutRecord;
using SwfLayoutRowRecord = global::Radicle.Interop.SwfLayoutRowRecord;
using SwfLayoutTextRecord = global::Radicle.Interop.SwfLayoutTextRecord;

namespace OpenCommonwealth.Services.Ui.Layout;

public static class DefaultLayouts
{
    public const string State = "default";
    public const double StageWidth = 1280;
    public const double StageHeight = 720;

    private const uint White = 0xFFFFFFFF;

    private static readonly TextStyle HeadingStyle = new(null, 28, White, LayoutTextAlign.Center, false, false, false, "");
    private static readonly TextStyle BodyStyle = new(null, 20, White, LayoutTextAlign.Left, true, true, false, "");
    private static readonly TextStyle NoteStyle = new(null, 16, White, LayoutTextAlign.Left, false, false, false, "");

    public static MenuLayout MessageBox { get; } = Menu(
        "message_box",
        Shape("panel", 0, 320, 200, 640, 320),
        Text("title", 1, 352, 224, 576, 48, HeadingStyle),
        Text("body", 1, 352, 288, 576, 160, BodyStyle),
        Shape("confirm", 1, 352, 456, 270, 48),
        Shape("cancel", 1, 658, 456, 270, 48));

    public static MenuLayout ListMenu { get; } = Menu(
        "list_menu",
        Shape("panel", 0, 64, 80, 704, 544),
        Text("title", 1, 96, 104, 640, 48, HeadingStyle),
        Shape("list", 1, 96, 168, 640, 392),
        Text("hint", 1, 96, 576, 640, 24, NoteStyle));

    public static MenuLayout DetailPane { get; } = Menu(
        "detail_pane",
        Shape("panel", 0, 792, 80, 424, 544),
        Text("title", 1, 816, 104, 376, 48, HeadingStyle),
        Row("image", LayoutRowKind.Bitmap, 1, 816, 168, 376, 184, null),
        Text("body", 1, 816, 368, 376, 192, BodyStyle),
        Text("footer", 1, 816, 576, 376, 32, NoteStyle));

    public static MenuLayout SettingsList { get; } = Menu(
        "settings_list",
        Shape("panel", 0, 80, 60, 1120, 600),
        Text("title", 1, 112, 80, 1056, 48, HeadingStyle),
        Shape("list", 1, 112, 144, 520, 456),
        Text("hint", 1, 112, 612, 1056, 32, NoteStyle));

    public static MenuLayout SettingsDetail { get; } = Menu(
        "settings_detail",
        Shape("panel", 0, 656, 144, 512, 456));

    public static IReadOnlyList<MenuLayout> All { get; } = [MessageBox, ListMenu, DetailPane, SettingsList, SettingsDetail];

    private static MenuLayout Menu(string menu, params LayoutRow[] rows) =>
        new(menu, State, StageWidth, StageHeight, [], rows);

    private static LayoutRow Shape(string path, int depth, double x, double y, double width, double height) =>
        Row(path, LayoutRowKind.Shape, depth, x, y, width, height, null);

    private static LayoutRow Text(string path, int depth, double x, double y, double width, double height, TextStyle style) =>
        Row(path, LayoutRowKind.Text, depth, x, y, width, height, style);

    private static LayoutRow Row(string path, LayoutRowKind kind, int depth, double x, double y, double width, double height, TextStyle? text) =>
        new(path, kind, depth, true, new LayoutRect(x, y, width, height), text);
}

public interface IMenuLayoutSource
{
    int AbiVersion { get; }
    string? InstallFingerprint { get; }
    IReadOnlyList<MenuLayout> ReadAll();
}

public sealed class RadicleMenuLayoutSource : IMenuLayoutSource
{
    public delegate SwfLayoutRecord LayoutReader(MenuSwfRef source);

    private readonly IReadOnlyList<MenuSwfRef> _refs;
    private readonly LayoutReader _read;
    private readonly List<string> _failures = [];

    public RadicleMenuLayoutSource(IReadOnlyList<MenuSwfRef> refs, LayoutReader read, string? installFingerprint)
    {
        ArgumentNullException.ThrowIfNull(refs);
        ArgumentNullException.ThrowIfNull(read);
        _refs = refs;
        _read = read;
        InstallFingerprint = installFingerprint;
    }

    public int AbiVersion => RadicleSwfGateway.AbiVersion;

    public string? InstallFingerprint { get; }

    public IReadOnlyList<string> Failures => _failures;

    public IReadOnlyList<MenuLayout> ReadAll()
    {
        _failures.Clear();
        var layouts = new List<MenuLayout>();
        foreach (var source in _refs)
        {
            try
            {
                var record = _read(source);
                if (!(record.Stage.Width > 0 && record.Stage.Height > 0))
                {
                    _failures.Add($"{source.Menu}: the movie has an empty stage");
                    continue;
                }
                var converted = SwfLayoutConversion.ToMenuLayouts(source, record);
                if (converted.Count == 0)
                {
                    _failures.Add($"{source.Menu}: no drawable rows");
                    continue;
                }
                layouts.AddRange(converted);
            }
            catch (Exception ex)
            {
                _failures.Add($"{source.Menu}: {ex.Message}");
            }
        }
        return layouts;
    }

    public static RadicleMenuLayoutSource Open(string mappingPath)
    {
#pragma warning disable GRD004 // own menu mapping json, not game data
        var json = File.ReadAllText(mappingPath);
#pragma warning restore GRD004
        var refs = Resolve(MenuSwfMapping.Parse(json), Path.GetDirectoryName(Path.GetFullPath(mappingPath))!);
        return new RadicleMenuLayoutSource(refs, ReadFromRadicle, Fingerprint(json, refs));
    }

    public static IReadOnlyList<MenuSwfRef> Resolve(IReadOnlyList<MenuSwfRef> refs, string baseDirectory) =>
        refs.Select(source => source.Archive is { } archive
            ? source with { Archive = FullPath(archive, baseDirectory) }
            : source with { Entry = FullPath(source.Entry, baseDirectory) }).ToList();

    private static string FullPath(string path, string baseDirectory)
    {
        try
        {
            return Path.GetFullPath(path, baseDirectory);
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

    public static string Fingerprint(string mappingJson, IReadOnlyList<MenuSwfRef> refs)
    {
        var builder = new StringBuilder(mappingJson);
        foreach (var path in refs.Select(source => source.Archive ?? source.Entry).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            builder.Append('\n').Append(path).Append('|');
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                builder.Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static SwfLayoutRecord ReadFromRadicle(MenuSwfRef source)
    {
        return source.Archive is null
            ? RadicleSwfGateway.LayoutFromFile(source.Entry)
            : RadicleSwfGateway.LayoutFromArchive(source.Archive, source.Entry);
    }
}

public static partial class SwfLayoutConversion
{
    public const double FallbackFontSize = 16;
    private const ushort RootTimelineId = 0;
    private const uint White = 0xFFFFFFFF;

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"<br\s*/?>|</p\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreaks();

    public static IReadOnlyList<MenuLayout> ToMenuLayouts(MenuSwfRef source, SwfLayoutRecord record)
    {
        var rootStates = record.States.Where(state => state.TimelineId == RootTimelineId).ToList();
        var fonts = record.Fonts.Select(ToLayoutFont).ToList();
        var layouts = new List<MenuLayout>();
        foreach (var state in rootStates)
        {
            var rows = ConvertRows(state.Rows, record.Stage, source.Rows);
            if (rows.Count == 0)
                continue;
            var name = state.Label.Length > 0 ? state.Label : DefaultLayouts.State;
            layouts.Add(new MenuLayout(source.Menu, name, record.Stage.Width, record.Stage.Height, fonts, rows));
        }
        return layouts;
    }

    private static List<LayoutRow> ConvertRows(IReadOnlyList<SwfLayoutRowRecord> source, SwfBoundsRecord stage, IReadOnlyDictionary<string, string> aliases)
    {
        var rows = new List<LayoutRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in source)
        {
            if (!row.HasRect || ToKind(row.Kind) is not { } kind || !seen.Add(row.Path))
                continue;
            rows.Add(new LayoutRow(
                row.Path,
                kind,
                rows.Count,
                row.Visible,
                new LayoutRect(row.Rect.X - stage.X, row.Rect.Y - stage.Y, row.Rect.Width, row.Rect.Height),
                row.Text is { } text ? ToTextStyle(text) : null));
        }
        foreach (var (name, swfPath) in aliases)
        {
            if (seen.Contains(name) || rows.FirstOrDefault(row => row.Path == swfPath) is not { } target)
                continue;
            seen.Add(name);
            rows.Add(target with { Path = name });
        }
        return rows;
    }

    private static LayoutRowKind? ToKind(SwfCharacterKind kind) => kind switch
    {
        SwfCharacterKind.Shape or SwfCharacterKind.Morph => LayoutRowKind.Shape,
        SwfCharacterKind.Bitmap => LayoutRowKind.Bitmap,
        SwfCharacterKind.Text or SwfCharacterKind.EditText => LayoutRowKind.Text,
        SwfCharacterKind.Sprite or SwfCharacterKind.Button => LayoutRowKind.Clip,
        _ => null,
    };

    private static TextStyle ToTextStyle(SwfLayoutTextRecord text) => new(
        text.FontId,
        text.FontHeight ?? FallbackFontSize,
        text.Color is { } argb ? ToRgba(argb) : White,
        ToAlign(text.Align),
        text.Multiline,
        text.WordWrap,
        text.AutoSize,
        text.Html ? WebUtility.HtmlDecode(Tags().Replace(LineBreaks().Replace(text.Text, "\n"), "")).TrimEnd('\n', '\r') : text.Text,
        text.FontClass);

    private static LayoutFont ToLayoutFont(SwfLayoutFontRecord font) => new(
        font.FontId,
        font.Name,
        font.Bold,
        font.Italic,
        font.FontName,
        font.FontClass,
        font.GlyphCount,
        font.Codes);

    internal static uint ToRgba(uint argb) => (argb << 8) | (argb >> 24);

    private static LayoutTextAlign ToAlign(byte? align) => align switch
    {
        1 => LayoutTextAlign.Right,
        2 => LayoutTextAlign.Center,
        3 => LayoutTextAlign.Justify,
        _ => LayoutTextAlign.Left,
    };
}
