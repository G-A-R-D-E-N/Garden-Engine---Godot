namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using System.Text.RegularExpressions;

public sealed record SwfListRow(string Text, bool Selected, bool Dimmed = false);

public sealed record SwfListWindow(IReadOnlyList<SwfListRow> Rows, bool MoreAbove, bool MoreBelow, int First = 0);

public sealed class SwfScroll
{
    private readonly Dictionary<string, int> _first = new();

    public int First(string key) => _first.GetValueOrDefault(key);

    public int Wheel(string key, int count, int notches, int visible = SwfBindings.ListRows)
    {
        var first = Math.Clamp(First(key) + notches, 0, Math.Max(0, count - visible));
        _first[key] = first;
        return first;
    }

    public static SwfListWindow Window(SwfScroll? scroll, string key, IReadOnlyList<SwfListRow> rows, int visible = SwfBindings.ListRows)
    {
        var window = SwfBindings.Window(rows, visible, scroll?.First(key) ?? 0);
        if (scroll is not null)
            scroll._first[key] = window.First;
        return window;
    }
}

public readonly record struct SwfPlace(double Scale, double Tx, double Ty)
{
    public static SwfPlace Identity => new(1, 0, 0);

    public bool IsIdentity => Scale == 1 && Tx == 0 && Ty == 0;
}

public readonly record struct SwfFill(double Fraction, double Width);

public enum SwfAlign { Left, Center, Right }

public sealed record SwfSpriteText(string Text, double X, double Y, double Width, double Height, int FontSize, bool Bold, uint Rgb = 0xFFFFFF, SwfAlign Align = SwfAlign.Center, bool Shrink = false, bool Wrap = false, string FontClass = "");

public sealed record SwfTextField(double X, double Y, double Width, double Height, int FontSize, uint Rgb, string FontClass);

public sealed record SwfSpriteBar(double X, double Y, double Width, double Height, double Fraction, double Track = 0.3, uint Rgb = 0xFFFFFF);

public sealed record SwfHint(string Path, bool RightJustified, string Text, char Glyph, bool Focused, string Fallback, uint Rgb = 0xFFFFFF);

public sealed record SwfCloneSet(string? Text = null, uint? Rgb = null, double? Alpha = null, double? Width = null, double? Height = null, double X = 0, bool Wrap = false, int? Frame = null, double? LinePitch = null);

public static class SwfCloneFit
{
    public static (double Scale, double Shift)? Axis(double offset, double size, double scale, double target) =>
        size > 0 ? (target / size, -offset * (target / size - scale)) : null;

    public static (double R, double G, double B, double A) Tint(uint? rgb, double? alpha, double currentAlpha = 1)
    {
        var a = alpha is { } value ? Math.Clamp(value, 0, 1) : currentAlpha;
        return rgb is { } color
            ? (((color >> 16) & 0xFF) / 255.0, ((color >> 8) & 0xFF) / 255.0, (color & 0xFF) / 255.0, a)
            : (1, 1, 1, a);
    }
}

public sealed record SwfSprite(string Template, string Parent, double X, double Y, double Alpha, SwfSpriteText? Label = null, SwfSpriteBar? Bar = null, double Scale = 1, IReadOnlyDictionary<string, SwfCloneSet>? Overrides = null, double Rotation = 0, uint? Rgb = null);

public sealed class SwfBindings
{
    public HashSet<string> Hide { get; } = new();
    public HashSet<string> Show { get; } = new();
    public HashSet<string> Hollow { get; } = new();

    public HashSet<string> HollowWithTemplate(Func<string, bool> hasTemplate) =>
        Hollow.Where(path => Sprites.Any(s => s.Parent == path && hasTemplate(s.Template))).ToHashSet();
    public Dictionary<string, double> Alpha { get; } = new();
    public Dictionary<string, SwfPlace> Place { get; } = new();
    public Dictionary<string, SwfFill> FillRight { get; } = new();
    public Dictionary<string, double> ScaleY { get; } = new();
    public List<SwfSprite> Sprites { get; } = new();
    public List<SwfHint> Hints { get; } = new();
    public List<SwfHintBar> HintBars { get; } = new();
    public HashSet<string> Headers { get; } = new();
    public List<SwfBracket> Brackets { get; } = new();
    public Dictionary<string, SwfFrameDirective> Frames { get; } = new();
    public Dictionary<string, string> Text { get; } = new();
    public Dictionary<string, uint> SpeechTint { get; } = new();
    public Dictionary<string, double> FillX { get; } = new();
    public Dictionary<string, double> LinePitch { get; } = new();
    public Dictionary<string, IReadOnlyList<SwfListRow>> Lists { get; } = new();

    public void Clear()
    {
        Hide.Clear();
        Show.Clear();
        Hollow.Clear();
        Alpha.Clear();
        Place.Clear();
        FillRight.Clear();
        ScaleY.Clear();
        Sprites.Clear();
        Hints.Clear();
        HintBars.Clear();
        Headers.Clear();
        Brackets.Clear();
        Frames.Clear();
        Text.Clear();
        SpeechTint.Clear();
        FillX.Clear();
        LinePitch.Clear();
        Lists.Clear();
    }

    public const int ListRows = 9;
    public const double HeaderArrowGap = 10;

    public const string HeaderText = "/textField";
    public const string HeaderRightArrow = "/RightArrow";

    public static double HeaderArrowX(double textX, double textWidth, double fieldWidth) =>
        textX + Math.Clamp(textWidth, 0, Math.Max(0, fieldWidth)) + HeaderArrowGap;

    public static SwfListWindow Window(IReadOnlyList<SwfListRow> rows, int visible = ListRows, int prior = 0)
    {
        var selected = -1;
        for (var i = 0; i < rows.Count && selected < 0; i++)
            if (rows[i].Selected)
                selected = i;
        var first = prior;
        if (selected >= 0)
            first = Math.Clamp(first, selected - visible + 1, selected);
        first = Math.Max(0, Math.Min(first, rows.Count - visible));
        return new SwfListWindow(rows.Skip(first).Take(visible).ToList(), first > 0, first + visible < rows.Count, first);
    }

    private static string Step(double value, double step) => (Math.Round(value / step) * step + 0.0).ToString("R", CultureInfo.InvariantCulture);

    private static string CloneSets(IReadOnlyDictionary<string, SwfCloneSet>? sets) =>
        sets is null ? "" : string.Join(';', sets.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x =>
            FormattableString.Invariant($"{x.Key}={x.Value.Text}|{x.Value.Rgb}|{x.Value.Alpha:R}|{x.Value.Width:R}|{x.Value.Height:R}|{x.Value.X:R}|{x.Value.Wrap}|{x.Value.Frame}")));

    private static string FormatListRow(SwfListRow row) =>
        (row.Selected ? "*" : "-") + (row.Dimmed ? "~" : "_") + row.Text;

    private static string SpriteRgb(uint? rgb) => rgb is { } v ? v.ToString("X6", CultureInfo.InvariantCulture) : "";

    public string Signature()
    {
        var sb = new System.Text.StringBuilder();
        AppendKeys(sb, 'H', Hide);
        AppendKeys(sb, 'S', Show);
        AppendKeys(sb, 'O', Hollow);
        AppendScalars(sb);
        AppendOverlays(sb);
        return sb.ToString();
    }

    private static void AppendKeys(System.Text.StringBuilder sb, char tag, IEnumerable<string> keys)
    {
        foreach (var k in keys.OrderBy(x => x, StringComparer.Ordinal))
            sb.Append(tag).Append(k).Append('\n');
    }

    private void AppendScalars(System.Text.StringBuilder sb)
    {
        foreach (var (k, v) in Alpha.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('A').Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var (k, v) in Place.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('P').Append(k).Append('=').Append(v.Scale.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(v.Tx.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(v.Ty.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var (k, v) in FillX.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('F').Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var (k, v) in ScaleY.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('Z').Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var (k, v) in FillRight.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('R').Append(k).Append('=').Append(v.Fraction.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(v.Width.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var (k, v) in Frames.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('G').Append(k).Append('=').Append(v.Frame).Append(',').Append(v.Playing ? '1' : '0').Append('\n');
        foreach (var (k, v) in Text.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('T').Append(k).Append('=').Append(v).Append('\n');
        foreach (var (k, v) in SpeechTint.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('C').Append(k).Append('=').Append(v.ToString("X8", CultureInfo.InvariantCulture)).Append('\n');
    }

    private void AppendOverlays(System.Text.StringBuilder sb)
    {
        foreach (var sprite in Sprites.Where(x => Math.Round(x.Alpha / 0.05) > 0))
            sb.Append('X').Append(sprite.Template).Append('|').Append(sprite.Parent).Append('|').Append(Step(sprite.X, 0.5)).Append(',').Append(Step(sprite.Y, 0.5)).Append(',').Append(Step(sprite.Alpha, 0.05)).Append('|').Append(sprite.Label is { } label ? FormattableString.Invariant($"{label.Text}@{label.X:R},{label.Y:R},{label.Width:R},{label.Height:R},{label.FontSize},{label.Bold},{label.Rgb},{label.Align},{label.Shrink},{label.Wrap},{label.FontClass}") : "").Append('|').Append(sprite.Bar is { } bar ? Step(bar.Fraction, 0.02) + "," + bar.Track.ToString("R", CultureInfo.InvariantCulture) + "," + Step(bar.Width, 0.5) + "," + Step(bar.Height, 0.5) + "," + bar.Rgb : "").Append('|').Append(Step(sprite.Scale, 0.01)).Append('|').Append(Step(sprite.Rotation, 0.01)).Append('|').Append(CloneSets(sprite.Overrides)).Append('|').Append(SpriteRgb(sprite.Rgb)).Append('\n');
        foreach (var hint in Hints)
            sb.Append('K').Append(hint.Path).Append('|').Append(hint.RightJustified).Append('|').Append(hint.Text).Append('|').Append(hint.Glyph).Append('|').Append(hint.Focused).Append('|').Append(hint.Fallback).Append('|').Append(hint.Rgb).Append('\n');
        foreach (var hintBar in HintBars)
            sb.Append('Y').Append(hintBar.Path).Append('=').Append(string.Join('\u001f', hintBar.Hints.Select(h => h.Key + "|" + h.Glyph + "|" + h.Text + "|" + h.Key2 + "|" + h.Glyph2 + "|" + h.Enabled + "|" + h.Enabled2))).Append('\n');
        AppendKeys(sb, 'D', Headers);
        foreach (var bracket in Brackets)
            sb.Append('B').Append(bracket.Header).Append('=').Append(bracket.Right.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(bracket.Bottom.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(bracket.ArrowsVisible ? '1' : '0').Append('\n');
        foreach (var (k, rows) in Lists.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append('L').Append(k).Append('=').Append(string.Join('\u001f', rows.Select(FormatListRow))).Append('\n');
    }

    public ulong ContentFingerprint() => Mix(NonSpriteFingerprint(), SpritesFingerprint());

    public ulong ContentFingerprint(double width, double height) =>
        Mix(Mix(ContentFingerprint(), (ulong)BitConverter.DoubleToInt64Bits(width)), (ulong)BitConverter.DoubleToInt64Bits(height));

    public ulong NonSpriteFingerprint()
    {
        ulong h = 14695981039346656037UL;
        h = Mix(h, SetHash(Hide));
        h = Mix(h, SetHash(Show));
        h = Mix(h, SetHash(Hollow));
        h = Mix(h, DictDoubleHash(Alpha));
        h = Mix(h, DictPlaceHash(Place));
        h = Mix(h, DictDoubleHash(FillX));
        h = Mix(h, DictDoubleHash(ScaleY));
        h = Mix(h, DictFillHash(FillRight));
        h = Mix(h, DictFrameHash(Frames));
        h = Mix(h, DictStringHash(Text));
        h = Mix(h, DictUintHash(SpeechTint));
        h = Mix(h, DictDoubleHash(LinePitch));
        h = Mix(h, HintsFingerprint());
        h = Mix(h, SetHash(Headers));
        h = Mix(h, BracketsFingerprint());
        h = Mix(h, ListsFingerprint());
        return h;
    }

    public ulong BindSetFingerprint() => Mix(SetHash(Hide), DictDoubleHash(FillX));

    public ulong HintsFingerprint()
    {
        ulong h = 14695981039346656037UL;
        h = Mix(h, (ulong)Hints.Count);
        for (int i = 0; i < Hints.Count; i++)
        {
            var hint = Hints[i];
            h = Mix(h, HashString(hint.Path));
            h = Mix(h, hint.RightJustified ? 1UL : 0UL);
            h = Mix(h, HashString(hint.Text));
            h = Mix(h, hint.Glyph);
            h = Mix(h, hint.Focused ? 1UL : 0UL);
            h = Mix(h, HashString(hint.Fallback));
            h = Mix(h, hint.Rgb);
        }
        h = Mix(h, (ulong)HintBars.Count);
        for (int i = 0; i < HintBars.Count; i++)
        {
            var bar = HintBars[i];
            h = Mix(h, HashString(bar.Path));
            for (int j = 0; j < bar.Hints.Count; j++)
            {
                var item = bar.Hints[j];
                h = Mix(h, HashString(item.Key));
                h = Mix(h, item.Glyph);
                h = Mix(h, HashString(item.Text));
                h = Mix(h, HashString(item.Key2));
                h = Mix(h, item.Glyph2);
                h = Mix(h, (item.Enabled ? 1UL : 0UL) | (item.Enabled2 ? 2UL : 0UL));
            }
        }
        return h;
    }

    public ulong BracketsFingerprint()
    {
        ulong h = 14695981039346656037UL;
        h = Mix(h, (ulong)Brackets.Count);
        for (int i = 0; i < Brackets.Count; i++)
        {
            var br = Brackets[i];
            h = Mix(h, HashString(br.Parent));
            h = Mix(h, HashString(br.Header));
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(br.Right));
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(br.Bottom));
            h = Mix(h, br.ArrowsVisible ? 1UL : 0UL);
        }
        return h;
    }

    public ulong ListsFingerprint()
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, rows) in Lists)
        {
            ulong e = HashString(k);
            e = Mix(e, (ulong)rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                e = Mix(e, rows[i].Selected ? 1UL : 0UL);
                e = Mix(e, rows[i].Dimmed ? 1UL : 0UL);
                e = Mix(e, HashString(rows[i].Text));
            }
            xor ^= e;
            sum += e;
        }
        return Mix(xor, sum);
    }

    private ulong SpritesFingerprint()
    {
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < Sprites.Count; i++)
        {
            var s = Sprites[i];
            long qAlpha = (long)Math.Round(s.Alpha / 0.05);
            if (qAlpha <= 0) continue;
            h = Mix(h, HashString(s.Template));
            h = Mix(h, HashString(s.Parent));
            h = Mix(h, (ulong)(long)Math.Round(s.X / 0.5));
            h = Mix(h, (ulong)(long)Math.Round(s.Y / 0.5));
            h = Mix(h, (ulong)qAlpha);
            h = Mix(h, (ulong)(long)Math.Round(s.Scale / 0.01));
            h = Mix(h, (ulong)(long)Math.Round(s.Rotation / 0.01));
            if (s.Label is { } l) h = Mix(h, HashLabel(l));
            if (s.Bar is { } b) h = Mix(h, HashBar(b));
            if (s.Overrides is { } o) h = Mix(h, HashOverrides(o));
            h = Mix(h, s.Rgb ?? 0xFFFFFFFFUL);
        }
        return h;
    }

    private static ulong HashLabel(SwfSpriteText l)
    {
        ulong h = HashString(l.Text);
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(l.X));
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(l.Y));
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(l.Width));
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(l.Height));
        h = Mix(h, (ulong)l.FontSize);
        h = Mix(h, (l.Bold ? 1UL : 0UL) | (l.Shrink ? 2UL : 0UL) | (l.Wrap ? 4UL : 0UL) | ((ulong)(int)l.Align << 4));
        h = Mix(h, l.Rgb);
        return Mix(h, HashString(l.FontClass));
    }

    private static ulong HashBar(SwfSpriteBar b)
    {
        ulong h = (ulong)(long)Math.Round(b.Fraction / 0.02);
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(b.Track));
        h = Mix(h, (ulong)(long)Math.Round(b.Width / 0.5));
        h = Mix(h, (ulong)(long)Math.Round(b.Height / 0.5));
        return Mix(h, b.Rgb);
    }

    private static ulong HashOverrides(IReadOnlyDictionary<string, SwfCloneSet> sets)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, v) in sets)
        {
            ulong e = HashString(k);
            e = Mix(e, v.Text is null ? 0UL : HashString(v.Text));
            e = Mix(e, v.Rgb ?? 0x100000000UL);
            e = Mix(e, v.Alpha is { } a ? (ulong)BitConverter.DoubleToInt64Bits(a) : 0UL);
            e = Mix(e, v.Width is { } w ? (ulong)BitConverter.DoubleToInt64Bits(w) : 0UL);
            e = Mix(e, v.Height is { } ht ? (ulong)BitConverter.DoubleToInt64Bits(ht) : 0UL);
            e = Mix(e, (ulong)BitConverter.DoubleToInt64Bits(v.X));
            e = Mix(e, (v.Wrap ? 1UL : 0UL) | ((ulong)(v.Frame ?? -1) << 8));
            xor ^= e;
            sum += e;
        }
        return Mix(xor, sum);
    }

    private static ulong SetHash(HashSet<string> set)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var k in set) { ulong e = HashString(k); xor ^= e; sum += e; }
        return Mix(xor, sum);
    }

    private static ulong DictDoubleHash(Dictionary<string, double> dict)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, v) in dict) { ulong e = Mix(HashString(k), (ulong)BitConverter.DoubleToInt64Bits(v)); xor ^= e; sum += e; }
        return Mix(xor, sum);
    }

    private static ulong DictStringHash(Dictionary<string, string> dict)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, v) in dict) { ulong e = Mix(HashString(k), HashString(v)); xor ^= e; sum += e; }
        return Mix(xor, sum);
    }

    private static ulong DictUintHash(Dictionary<string, uint> dict)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, v) in dict) { ulong e = Mix(HashString(k), v); xor ^= e; sum += e; }
        return Mix(xor, sum);
    }

    private static ulong DictPlaceHash(Dictionary<string, SwfPlace> dict)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, v) in dict)
        {
            ulong e = HashString(k);
            e = Mix(e, (ulong)BitConverter.DoubleToInt64Bits(v.Scale));
            e = Mix(e, (ulong)BitConverter.DoubleToInt64Bits(v.Tx));
            e = Mix(e, (ulong)BitConverter.DoubleToInt64Bits(v.Ty));
            xor ^= e;
            sum += e;
        }
        return Mix(xor, sum);
    }

    private static ulong DictFillHash(Dictionary<string, SwfFill> dict)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, v) in dict)
        {
            ulong e = Mix(HashString(k), (ulong)BitConverter.DoubleToInt64Bits(v.Fraction));
            e = Mix(e, (ulong)BitConverter.DoubleToInt64Bits(v.Width));
            xor ^= e;
            sum += e;
        }
        return Mix(xor, sum);
    }

    private static ulong DictFrameHash(Dictionary<string, SwfFrameDirective> dict)
    {
        ulong xor = 0;
        ulong sum = 0;
        foreach (var (k, v) in dict)
        {
            ulong e = Mix(HashString(k), ((ulong)(uint)v.Frame << 1) | (v.Playing ? 1UL : 0UL));
            xor ^= e;
            sum += e;
        }
        return Mix(xor, sum);
    }

    private static ulong HashString(string s)
    {
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
        return h;
    }

    private static ulong Mix(ulong a, ulong b)
    {
        a ^= b + 0x9e3779b97f4a7c15UL + (a << 6) + (a >> 2);
        return a;
    }

    public static string Clean(string s) =>
        s.StartsWith('$') ? Regex.Replace(s[1..].Replace('_', ' '), @"\s+", " ").Trim() : s;

    private static readonly string[] NumberCache0 = BuildNumberCache(1000, "D");
    private static readonly string[] NumberCache2 = BuildNumberCache(100, "D2");
    private static readonly string[] NumberCache3 = BuildNumberCache(1000, "D3");

    private static string[] BuildNumberCache(int count, string format)
    {
        var cache = new string[count];
        for (int i = 0; i < count; i++)
            cache[i] = i.ToString(format, CultureInfo.InvariantCulture);
        return cache;
    }

    public static string Number(int n, int digits = 0)
    {
        if (n >= 0)
        {
            if (digits <= 0 && n < NumberCache0.Length) return NumberCache0[n];
            if (digits == 2 && n < NumberCache2.Length) return NumberCache2[n];
            if (digits == 3 && n < NumberCache3.Length) return NumberCache3[n];
        }
        return n.ToString(digits > 0 ? "D" + digits : "D", CultureInfo.InvariantCulture);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
public sealed record SwfBracket(string Parent, string Header, double Right, double Bottom, bool ArrowsVisible = true);

public static class SwfBracketLines
{
    public const double LineWidth = 2;
    public const double ArrowWidth = 14.3;
    public const double TopY = 27.5;
    public const double TopTick = 31.5;
    public const double BottomTick = 4;
    public const double InactiveLeftInset = 15;
    public const double InactiveRightInset = 17;

    public static IReadOnlyList<(double X, double Y)[]> Polylines(SwfBracket b, double headerX, double arrowX)
    {
        var leftEnd = b.ArrowsVisible ? headerX : headerX + InactiveLeftInset;
        var rightStart = headerX + arrowX + ArrowWidth - (b.ArrowsVisible ? 0 : InactiveRightInset);
        return new[]
        {
            new[] { (0.0, TopTick), (0.0, TopY), (leftEnd, TopY) },
            new[] { (rightStart, TopY), (b.Right, TopY), (b.Right, TopTick) },
            new[] { (0.0, b.Bottom - BottomTick), (0.0, b.Bottom), (b.Right, b.Bottom), (b.Right, b.Bottom - BottomTick) },
        };
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using System;

public static class SwfCacheWrite
{
    public static bool Try(Func<bool> write, Action<Exception>? failed = null)
    {
        try { return write(); }
        catch (Exception e)
        {
            try { failed?.Invoke(e); } catch (Exception) { }
            return false;
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
public enum SwfBlend { Mix, Add, Sub, Mul }

public readonly record struct SwfFilter(byte Id, bool Inner, bool Knockout, byte Passes, uint Color, double BlurX, double BlurY, double Angle, double Distance, double Strength)
{
    public const byte DropShadow = 0;
    public const byte Glow = 2;

    public bool IsDropShadow => Id == DropShadow;

    public bool IsGlow => Id == Glow;
}

public sealed record SwfEffects(bool HasColor, int[] Multiply, int[] Add, byte? BlendMode, IReadOnlyList<SwfFilter> Filters)
{
    public static readonly SwfEffects None = new(false, new[] { 256, 256, 256, 256 }, new[] { 0, 0, 0, 0 }, null, Array.Empty<SwfFilter>());

    public (float R, float G, float B, float A) Tint => (Multiply[0] / 256f, Multiply[1] / 256f, Multiply[2] / 256f, Multiply[3] / 256f);

    public bool HasTint => HasColor && Multiply.Any(m => m != 256);

    public (float R, float G, float B, float A) Offset => (Add[0] / 255f, Add[1] / 255f, Add[2] / 255f, Add[3] / 255f);

    public SwfEffects Inherit(SwfEffects above)
    {
        if (!above.HasColor)
            return new(HasColor, Multiply, Add, BlendMode ?? above.BlendMode, Filters.Count > 0 ? Filters : above.Filters);
        if (!HasColor)
            return new(true, above.Multiply, above.Add, BlendMode ?? above.BlendMode, Filters.Count > 0 ? Filters : above.Filters);
        var mul = new int[4];
        var add = new int[4];
        for (int i = 0; i < 4; i++)
        {
            mul[i] = (Multiply[i] * above.Multiply[i]) >> 8;
            add[i] = ((Add[i] * above.Multiply[i]) >> 8) + above.Add[i];
        }
        return new(true, mul, add, BlendMode ?? above.BlendMode, Filters.Count > 0 ? Filters : above.Filters);
    }

    public bool HasOffset => HasColor && Add.Any(a => a != 0);

    public SwfBlend Blend => BlendMode switch { 3 => SwfBlend.Mul, 4 or 8 => SwfBlend.Add, 9 => SwfBlend.Sub, _ => SwfBlend.Mix };
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Menus;

public sealed record SwfBarHint(string Key, char Glyph, string Text, string Key2 = "", char Glyph2 = '\0', bool Enabled = true, bool Enabled2 = true);

public sealed record SwfHintBar(string Path, IReadOnlyList<SwfBarHint> Hints);

public static class SwfHintBars
{
    public const string LeftBracket = "ButtonBracket_Left_mc";
    public const string RightBracket = "ButtonBracket_Right_mc";
    public const int FontSize = 20;
    public const double Gap = 20;
    public const double DisabledAlpha = 0.5;
    public const char NoGlyph = '\0';

    public static readonly MenuInputAction[] Order =
    {
        MenuInputAction.Accept, MenuInputAction.Back, MenuInputAction.Search, MenuInputAction.Sort,
        MenuInputAction.Compare, MenuInputAction.Favourite, MenuInputAction.SwitchView, MenuInputAction.TabPrev, MenuInputAction.TabNext,
    };

    public static readonly char[] PadGlyphs = ['A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I', 'L', 'N', 'O', 'q', 'r'];

    public static bool GeBarVisible(bool hintsInArt, int hintCount) => !hintsInArt && hintCount > 0;

    public static bool ArtDrawsBar(bool viewAlive, bool barPresent) => viewAlive && barPresent;

    public static char PadGlyph(MenuPadButton? button) => button switch
    {
        MenuPadButton.A => 'A',
        MenuPadButton.B => 'B',
        MenuPadButton.X => 'C',
        MenuPadButton.Y => 'D',
        MenuPadButton.Back => 'E',
        MenuPadButton.LeftShoulder => 'G',
        MenuPadButton.LeftStick => 'H',
        MenuPadButton.RightShoulder => 'L',
        MenuPadButton.Start => 'O',
        _ => NoGlyph,
    };

    public static IReadOnlyList<SwfBarHint> Build(IReadOnlyList<MenuHint> hints, bool controller, IReadOnlyList<KeyBinding>? keyOverrides = null)
    {
        var bar = new List<SwfBarHint>();
        foreach (var action in Order)
        {
            MenuHint? hint = null;
            foreach (var candidate in hints)
            {
                if (candidate.Action == action)
                    hint = candidate;
            }
            if (hint is null)
                continue;
            bar.Add(controller
                ? new SwfBarHint(MenuInputBindings.PrimaryLabel(action, MenuDevice.Controller) ?? string.Empty, PadGlyph(MenuInputBindings.PadButtonFor(action)), hint.Label)
                : new SwfBarHint(MenuInputBindings.PrimaryLabel(action, MenuDevice.Keyboard, keyOverrides) ?? string.Empty, NoGlyph, hint.Label));
        }
        return bar;
    }

    public static void Add(SwfBindings b, string path, IReadOnlyList<MenuHint> hints, bool controller, IReadOnlyList<KeyBinding>? keyOverrides = null) => AddBar(b, path, Build(hints, controller, keyOverrides));

    public static void AddBar(SwfBindings b, string path, IReadOnlyList<SwfBarHint> entries)
    {
        if (entries.Count == 0)
        {
            b.Hide.Add(path);
            return;
        }
        b.Hide.Remove(path);
        b.Show.Add(path);
        b.Show.Add(path + "/" + LeftBracket);
        b.Show.Add(path + "/" + RightBracket);
        b.HintBars.Add(new SwfHintBar(path, entries));
    }
}

public struct SwfNonSpriteCache
{
    private bool _valid;
    private ulong _hash;

    public bool TrySkip(SwfBindings bindings, out ulong nonSpriteHash)
    {
        nonSpriteHash = bindings.NonSpriteFingerprint();
        return _valid && bindings.Hollow.Count == 0 && bindings.Frames.Count == 0 && nonSpriteHash == _hash;
    }

    public void Record(SwfBindings bindings, ulong nonSpriteHash)
    {
        _hash = nonSpriteHash;
        _valid = bindings.Hollow.Count == 0 && bindings.Frames.Count == 0;
    }

    public void Invalidate() => _valid = false;
}
}
