namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using System.Text;
using OpenCommonwealth.Services.Ui.Records;
using SwfFile = global::Radicle.Interop.SwfFile;
using SwfShapeCommandKind = global::Radicle.Interop.SwfShapeCommandKind;
using SwfShapeCommandRecord = global::Radicle.Interop.SwfShapeCommandRecord;

public sealed record SwfGlyphArt(string Svg, double Advance, double Ascent, double Size);

public static class SwfFontOutlines
{
    public static readonly string[] FontMovies = ["Interface/fonts_en.swf", "Interface/fonts_console.swf"];

    public static SwfGlyphArt? Read(byte[] fontMovie, string fontClass, char code, double size)
    {
        using var file = RadicleSwfGateway.OpenBytes(fontMovie);
        return Read(file, fontClass, code, size);
    }

    public static SwfFontLocation? Locate(SwfFile file, string fontClass)
    {
        var font = RadicleSwfGateway.Layout(file).Fonts.FirstOrDefault(f => f.FontClass == fontClass && f.Codes is not null);
        if (font?.Codes is null || font.UnitsPerEm is not { } em || em == 0)
            return null;
        var character = RadicleSwfGateway.Characters(file).FirstOrDefault(c => c.CharacterId == font.FontId);
        return character is null ? null : new SwfFontLocation(character.TagIndex, em, font.Ascent ?? 0, font.Codes);
    }

    public static SwfGlyphArt? Read(SwfFile file, string fontClass, char code, double size, ISwfFontSource? fonts = null)
    {
        if (Locate(file, fontClass) is not { } font)
            return null;
        var glyph = font.Codes.ToList().IndexOf(code);
        if (glyph < 0)
            return null;
        var advance = Advance(fonts, fontClass, code);
        return glyph < RadicleSwfGateway.GlyphCount(file, font.TagIndex) ? Outline(RadicleSwfGateway.GlyphCommands(file, font.TagIndex, glyph), font.UnitsPerEm, font.Ascent, size, advance) : null;
    }

    private static double? Advance(ISwfFontSource? fonts, string fontClass, char code)
    {
        try
        {
            return fonts?.Metrics(fontClass) is { } metrics && metrics.Advances.TryGetValue(code, out var em) ? em : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static SwfGlyphArt? Outline(IReadOnlyList<SwfShapeCommandRecord> commands, double unitsPerEm, double ascent, double size, double? advanceEm = null)
    {
        var k = size / unitsPerEm;
        var path = new StringBuilder();
        double x = 0, y = 0, minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        void Mark(double px, double py)
        {
            minX = Math.Min(minX, px);
            maxX = Math.Max(maxX, px);
            minY = Math.Min(minY, py);
            maxY = Math.Max(maxY, py);
        }
        static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        foreach (var c in commands)
        {
            switch (c.Kind)
            {
                case SwfShapeCommandKind.Move:
                    x = c.X;
                    y = c.Y;
                    path.Append('M').Append(F(x * k)).Append(' ').Append(F(y * k));
                    Mark(x, y);
                    break;
                case SwfShapeCommandKind.StraightEdge:
                    x += c.X;
                    y += c.Y;
                    path.Append('L').Append(F(x * k)).Append(' ').Append(F(y * k));
                    Mark(x, y);
                    break;
                case SwfShapeCommandKind.CurvedEdge:
                    var cx = x + c.ControlX;
                    var cy = y + c.ControlY;
                    x = cx + c.X;
                    y = cy + c.Y;
                    path.Append('Q').Append(F(cx * k)).Append(' ').Append(F(cy * k)).Append(' ').Append(F(x * k)).Append(' ').Append(F(y * k));
                    Mark(cx, cy);
                    Mark(x, y);
                    break;
            }
        }
        if (path.Length == 0 || maxX <= minX || maxY <= minY)
            return null;
        var svg = FormattableString.Invariant($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{F(minX * k)} {F(minY * k)} {F((maxX - minX) * k)} {F((maxY - minY) * k)}\" width=\"{F((maxX - minX) * k)}\" height=\"{F((maxY - minY) * k)}\"><path fill=\"#fff\" fill-rule=\"evenodd\" d=\"{path}Z\"/></svg>");
        return new SwfGlyphArt(svg, advanceEm is { } em ? em * size : (minX + maxX) * k, ascent * k, size);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Collections;
using System.Reflection;
using OpenCommonwealth.Services.Ui.Records;
using SwfFile = global::Radicle.Interop.SwfFile;

public sealed record SwfFontMetrics(double UnitsPerEm, IReadOnlyDictionary<char, double> Advances);

public sealed record SwfFontLocation(int TagIndex, double UnitsPerEm, double Ascent, IReadOnlyList<ushort> Codes);

public interface ISwfFontSource
{
    byte[]? Ttf(string fontClass);

    SwfFontMetrics? Metrics(string fontClass);
}

public static class SwfFontResolver
{
    public const string Regular = "$MAIN_Font";
    public const string Bold = "$MAIN_Font_Bold";

    public static string Default(bool heavy) => heavy ? Bold : Regular;

    public static byte[]? Ttf(ISwfFontSource? source, string fontClass, bool heavy)
    {
        if (source is null)
            return null;
        try
        {
            if (fontClass.Length > 0 && fontClass != Default(heavy) && source.Ttf(fontClass) is { } own)
                return own;
            return source.Ttf(Default(heavy));
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public sealed class ReflectedFontSource : ISwfFontSource
{
    public const string TtfMethod = "FontTtf";
    public const string MetricsMethod = "FontMetrics";
    public const string AdvancesProperty = "Advances";

    private readonly object _file;
    private readonly Func<string, SwfFontLocation?> _locate;
    private readonly MethodInfo? _ttf;
    private readonly MethodInfo? _metrics;
    private readonly Dictionary<string, byte[]?> _ttfCache = new();
    private readonly Dictionary<string, SwfFontMetrics?> _metricsCache = new();
    private bool _dead;

    public ReflectedFontSource(object file, Func<string, SwfFontLocation?> locate)
    {
        _file = file;
        _locate = locate;
        _ttf = file.GetType().GetMethod(TtfMethod, [typeof(int)]);
        _metrics = file.GetType().GetMethod(MetricsMethod, [typeof(int)]);
    }

    public static ISwfFontSource For(SwfFile file)
    {
        var located = new Dictionary<string, SwfFontLocation?>();
        return new ReflectedFontSource(file, cls =>
        {
            if (!located.TryGetValue(cls, out var hit))
                located[cls] = hit = SwfFontOutlines.Locate(file, cls);
            return hit;
        });
    }

    public static bool BindingHasTtf => RadicleSwfGateway.BindingHasTtf;

    public bool HasTtf => !_dead && _ttf is not null;

    public bool HasMetrics => !_dead && _metrics is not null;

    public byte[]? Ttf(string fontClass)
    {
        if (!HasTtf)
            return null;
        if (_ttfCache.TryGetValue(fontClass, out var hit))
            return hit;
        var bytes = Call(_ttf!, fontClass) as byte[];
        return _ttfCache[fontClass] = bytes is { Length: >= 12 } ? bytes : null;
    }

    public SwfFontMetrics? Metrics(string fontClass)
    {
        if (!HasMetrics)
            return null;
        if (_metricsCache.TryGetValue(fontClass, out var hit))
            return hit;
        return _metricsCache[fontClass] = ReadMetrics(fontClass);
    }

    private SwfFontMetrics? ReadMetrics(string fontClass)
    {
        try
        {
            if (_locate(fontClass) is not { } location || Call(_metrics!, fontClass) is not { } record)
                return null;
            if (record.GetType().GetProperty(AdvancesProperty)?.GetValue(record) is not IEnumerable advances)
                return null;
            var advance = new Dictionary<char, double>();
            var index = 0;
            foreach (var value in advances)
            {
                if (index >= location.Codes.Count)
                    break;
                advance.TryAdd((char)location.Codes[index++], Convert.ToDouble(value));
            }
            return new SwfFontMetrics(location.UnitsPerEm, advance);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private object? Call(MethodInfo method, string fontClass)
    {
        try
        {
            return _locate(fontClass) is { } location ? method.Invoke(_file, [location.TagIndex]) : null;
        }
        catch (TargetInvocationException e) when (e.InnerException is EntryPointNotFoundException)
        {
            _dead = true;
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
}
