namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Menus;

public static class CreditsArt
{
    public const string Movie = "Interface/CreditsMenu.swf";
    public const string TextEntry = "Interface/Credits.txt";
    public const string Root = "Menu_mc/";
    public const string Container = Root + "CreditsContainer";
    public const string HintBar = Root + "ButtonHintBar_mc";
    public const string Logo = "Fallout4logo";
    public const string BackKey = "$BACK";

    public const double StageWidth = 1280;
    public const double StartY = 670;
    public const double FadeStartGap = 10;
    public const double FadeBand = 60;
    public const double EndY = -25;
    public const double MinHeight = 10;
    public const double ContainerY = 63.15;
    public const double WheelStep = 20;
    public const double LogoHeight = 127;
    public const double RatePerFrame = 1;
    public const double StageFrameRate = 30;
    public const int FontSize = 16;
    public const uint TextRgb = 0xFFFFFF;

    public static readonly string[] Required = [Container, HintBar];

    private static readonly Regex Markup = new("<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex Image = new(@"<img\b[^>]*>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ImageHeight = new(@"\bheight\s*=\s*['""]?(\d+(?:\.\d+)?)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ImageSource = new(@"\bsrc\s*=\s*['""]?([^'"">\s]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static readonly IReadOnlyDictionary<string, double> ImageHeights = new Dictionary<string, double>
    {
        ["MiddlewareLogos"] = 104,
        ["CreationEngineLogo"] = 100,
    };

    public readonly record struct Line(string Text, double Top, double Height, double Alpha, bool IsLogo);

    public static IEnumerable<SwfTemplate> Templates() => [new SwfTemplate(Logo, Logo, null, 0)];

    public static double FadeStart => StartY - FadeStartGap;

    public static double FadeEnd => FadeStart - FadeBand;

    public static double Speed(double frameRate) => RatePerFrame * (frameRate > 0 ? frameRate : StageFrameRate);

    private static List<string> Raw(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 })
            return [];
        var skip = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        var lines = Encoding.UTF8.GetString(bytes, skip, bytes.Length - skip).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        lines.RemoveAt(0);
        return lines;
    }

    public static IReadOnlyList<string> Parse(byte[]? bytes) =>
        Raw(bytes).ConvertAll(raw => WebUtility.HtmlDecode(Markup.Replace(raw, "")));

    public static IReadOnlyList<double> Images(byte[]? bytes) => Raw(bytes).ConvertAll(ImageLineHeight);

    private static double ImageLineHeight(string raw)
    {
        if (Image.Match(raw) is not { Success: true } tag)
            return 0;
        if (ImageHeight.Match(tag.Value) is { Success: true } height)
            return double.Parse(height.Groups[1].Value, CultureInfo.InvariantCulture);
        return ImageSource.Match(tag.Value) is { Success: true } source && ImageHeights.TryGetValue(source.Groups[1].Value, out var known) ? known : 0;
    }

    public static IReadOnlyList<string> Compose(IReadOnlyList<string> real, IReadOnlyList<string> own) =>
        real.Count == 0 ? own : [.. real, "", .. own];

    public static double Alpha(double menuBottom) =>
        menuBottom <= FadeEnd ? 1 : menuBottom >= FadeStart ? 0 : 1 - (menuBottom - FadeEnd) / FadeBand;

    public static double LineHeight(double measured) => Math.Max(measured, MinHeight);

    public static double Total(IReadOnlyList<double> heights)
    {
        var total = LogoHeight;
        foreach (var h in heights)
            total += h;
        return total;
    }

    public static bool Finished(IReadOnlyList<double> heights, double offset) =>
        ContainerY + offset + StartY + Total(heights) <= EndY;

    public static IReadOnlyList<Line> Visible(IReadOnlyList<string> texts, IReadOnlyList<double> heights, double offset)
    {
        var shown = new List<Line>();
        var top = StartY;
        var previous = double.NegativeInfinity;
        for (var i = -1; i < texts.Count; i++)
        {
            var height = i < 0 ? LogoHeight : heights[i];
            var menuBottom = ContainerY + offset + top + height;
            if (menuBottom > EndY && previous <= StartY)
                shown.Add(new Line(i < 0 ? "" : texts[i], top + offset, height, Alpha(menuBottom), i < 0));
            previous = menuBottom;
            top += height;
        }
        return shown;
    }

    public static SwfBindings Build(IReadOnlyList<string> texts, IReadOnlyList<double> heights, double offset, SwfTranslations words, bool controller)
    {
        var b = new SwfBindings();
        foreach (var line in Visible(texts, heights, offset))
        {
            if (line.IsLogo)
            {
                b.Sprites.Add(new SwfSprite(Logo, Container, StageWidth / 2, line.Top, line.Alpha));
                continue;
            }
            if (line.Text.Length == 0)
                continue;
            b.Sprites.Add(new SwfSprite("", Container, 0, line.Top, line.Alpha,
                new SwfSpriteText(line.Text, 0, 0, StageWidth, line.Height, FontSize, false, TextRgb, SwfAlign.Center)));
        }
        SwfHintBars.Add(b, HintBar, [new MenuHint(MenuInputAction.Back, words.Resolve(BackKey))], controller);
        return b;
    }
}
}
