namespace OpenCommonwealth.Services.Ui.Swf;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

public static class SwfConversionCache
{
    public const string ConverterVersion = "v24";

    public static string Path(string entry, string version, string radicleCommit, string stamp, string templateKey) =>
        "user://swf-cache/" + entry.Replace('/', '_').Replace(".swf", "") + "-" + version + "-r" + radicleCommit[..12] + "-" + stamp + templateKey + ".scn";

    public static string LooseKey(IEnumerable<(string Path, ulong Size, DateTime ModifiedUtc)> mods)
    {
        var text = string.Join("|", mods.OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase).Select(m => $"{m.Path}:{m.Size}:{m.ModifiedUtc.Ticks}"));
        return text.Length == 0 ? "" : "-m" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)))[..8];
    }
}

public readonly record struct PaddedSvg(string Svg, float OriginX, float OriginY, float OriginalWidth, float OriginalHeight, float Pad, bool Padded);

public static class SwfSvgPadding
{
    public const float DefaultMargin = 2f;

    private static readonly Regex ViewBoxFull = new(
        @"viewBox\s*=\s*""\s*(-?[\d.eE+-]+)[ ,]+(-?[\d.eE+-]+)[ ,]+([\d.eE+-]+)[ ,]+([\d.eE+-]+)\s*""",
        RegexOptions.Compiled);

    private static readonly Regex SvgWidth = new(@"\bwidth\s*=\s*""\s*[\d.eE+-]+\s*""", RegexOptions.Compiled);
    private static readonly Regex SvgHeight = new(@"\bheight\s*=\s*""\s*[\d.eE+-]+\s*""", RegexOptions.Compiled);
    private static readonly Regex StrokeWidthAttr = new(@"\bstroke-width\s*=\s*""\s*([\d.eE+-]+)\s*""", RegexOptions.Compiled);
    private static readonly Regex PathDataAttr = new(@"\bd\s*=\s*""([^""]+)""", RegexOptions.Compiled);
    private static readonly Regex PathToken = new(@"[MLQCZz]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?", RegexOptions.Compiled);

    public static (string Svg, bool Rescaled) RescaleStroked(string svg, float scaleX, float scaleY)
    {
        var sx = MathF.Abs(scaleX);
        var sy = MathF.Abs(scaleY);
        if (sx < 0.01f || sy < 0.01f || MathF.Max(sx / sy, sy / sx) <= 1.05f)
            return (svg, false);
        if (!svg.Contains("fill=\"none\"", StringComparison.Ordinal))
            return (svg, false);
        var swMatch = StrokeWidthAttr.Match(svg);
        if (!swMatch.Success || !float.TryParse(swMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var strokeWidth) || strokeWidth <= 0f)
            return (svg, false);
        foreach (Match data in PathDataAttr.Matches(svg))
            if (PathToken.Replace(data.Groups[1].Value, "").AsSpan().ContainsAnyExcept(" ,\t\r\n"))
                return (svg, false);

        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        bool anyPoint = false;
        var scaled = PathDataAttr.Replace(svg, m =>
        {
            var tokens = PathToken.Matches(m.Groups[1].Value);
            var sb = new StringBuilder(m.Groups[1].Value.Length + 16);
            int coordIndex = 0;
            bool needSpace = false;
            foreach (Match tok in tokens)
            {
                var v = tok.Value;
                if (v.Length == 1 && char.IsLetter(v[0]))
                {
                    sb.Append(v);
                    coordIndex = 0;
                    needSpace = false;
                    continue;
                }
                var num = float.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture);
                bool isX = (coordIndex & 1) == 0;
                float s = isX ? num * sx : num * sy;
                if (isX)
                {
                    minX = MathF.Min(minX, s);
                    maxX = MathF.Max(maxX, s);
                }
                else
                {
                    minY = MathF.Min(minY, s);
                    maxY = MathF.Max(maxY, s);
                    anyPoint = true;
                }
                if (needSpace)
                    sb.Append(' ');
                sb.Append(s.ToString("0.###", CultureInfo.InvariantCulture));
                needSpace = true;
                coordIndex++;
            }
            return $"d=\"{sb}\"";
        });

        if (!anyPoint || !float.IsFinite(maxX - minX) || !float.IsFinite(maxY - minY))
            return (svg, false);
        var pad = strokeWidth * 0.75f + 0.5f;
        var ox = minX - pad;
        var oy = minY - pad;
        var w = MathF.Max(1f, (maxX - minX) + pad * 2f);
        var h = MathF.Max(1f, (maxY - minY) + pad * 2f);
        var fOx = ox.ToString("0.###", CultureInfo.InvariantCulture);
        var fOy = oy.ToString("0.###", CultureInfo.InvariantCulture);
        var fW = w.ToString("0.###", CultureInfo.InvariantCulture);
        var fH = h.ToString("0.###", CultureInfo.InvariantCulture);
        scaled = ViewBoxFull.Replace(scaled, $"viewBox=\"{fOx} {fOy} {fW} {fH}\"", 1);
        scaled = SvgWidth.Replace(scaled, $"width=\"{fW}\"", 1);
        scaled = SvgHeight.Replace(scaled, $"height=\"{fH}\"", 1);
        return (scaled, true);
    }

    public static PaddedSvg Pad(string svg, float margin = DefaultMargin)
    {
        var m = ViewBoxFull.Match(svg);
        if (!m.Success
            || !float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ox)
            || !float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var oy)
            || !float.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
            || !float.TryParse(m.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
            || w <= 0f || h <= 0f)
            return new(svg, 0f, 0f, 0f, 0f, 0f, false);

        var pad = MathF.Max(0f, margin);
        var newOx = ox - pad;
        var newOy = oy - pad;
        var newW = MathF.Ceiling(w + pad * 2f);
        var newH = MathF.Ceiling(h + pad * 2f);
        var fOx = newOx.ToString("0.###", CultureInfo.InvariantCulture);
        var fOy = newOy.ToString("0.###", CultureInfo.InvariantCulture);
        var fW = newW.ToString("0.###", CultureInfo.InvariantCulture);
        var fH = newH.ToString("0.###", CultureInfo.InvariantCulture);

        var updated = ViewBoxFull.Replace(svg, $"viewBox=\"{fOx} {fOy} {fW} {fH}\"", 1);
        updated = SvgWidth.Replace(updated, $"width=\"{fW}\"", 1);
        updated = SvgHeight.Replace(updated, $"height=\"{fH}\"", 1);
        return new(updated, newOx, newOy, w, h, pad, true);
    }
}

public static class SwfIntegrity
{
    public const string FontsMissing = "is missing";

    public static string DecodeFailed(Exception e) => "failed to decode (" + e.GetType().Name + ": " + e.Message + ")";

    public static string? Failure(string entry, string? fontsError) =>
        fontsError is null ? null : $"SWF integrity check failed for {entry}: fonts_en.swf {fontsError}; the menu falls back.";
}

public interface ISwfDecoder<out T> where T : class
{
    T? Decode(byte[] bytes);
}
