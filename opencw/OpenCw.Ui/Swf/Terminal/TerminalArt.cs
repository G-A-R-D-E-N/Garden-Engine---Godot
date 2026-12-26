namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Terminals;

public abstract class TerminalMetrics
{
    public abstract double LineHeight { get; }

    public abstract double TerminalTextWidth(string text);

    public abstract IReadOnlyList<double> LineWidths(string text);
}

public sealed record TerminalLayout(double ListY, SwfListWindow Window, IReadOnlyList<double> BodyWidths);

public readonly record struct TerminalCrtOverlayConfig(
    double ScanlineCount,
    double ScanlineStrength,
    double VignetteStrength,
    double VignetteRadius,
    double PhosphorGlow,
    double MaxOpacity)
{
    public const double DefaultScanlineCount = 360.0;
    public const double DefaultScanlineStrength = 0.10;
    public const double DefaultVignetteStrength = 0.24;
    public const double DefaultVignetteRadius = 0.72;
    public const double DefaultPhosphorGlow = 0.04;
    public const double DefaultMaxOpacity = 0.65;
    public const double MinScanlineCount = 60.0;
    public const double MaxScanlineCount = 1080.0;

    public static TerminalCrtOverlayConfig Default => new(
        DefaultScanlineCount,
        DefaultScanlineStrength,
        DefaultVignetteStrength,
        DefaultVignetteRadius,
        DefaultPhosphorGlow,
        DefaultMaxOpacity);

    public TerminalCrtOverlayConfig Clamped() => new(
        ClampFinite(ScanlineCount, MinScanlineCount, MaxScanlineCount, DefaultScanlineCount),
        ClampFinite(ScanlineStrength, 0.0, 0.5, DefaultScanlineStrength),
        ClampFinite(VignetteStrength, 0.0, 0.6, DefaultVignetteStrength),
        ClampFinite(VignetteRadius, 0.2, 1.3, DefaultVignetteRadius),
        ClampFinite(PhosphorGlow, 0.0, 0.25, DefaultPhosphorGlow),
        ClampFinite(MaxOpacity, 0.0, 0.85, DefaultMaxOpacity));

    internal static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

public static class TerminalArt
{
    public const string Movie = "Interface/TerminalMenu.swf";
    public const string ButtonsMovie = "Interface/TerminalButtons.swf";
    public const string RootClip = "TerminalBase_mc";
    public const string Root = RootClip + "/";
    public const string HeaderField = Root + "HeaderText_tf";
    public const string WelcomeField = Root + "WelcomeText_tf";
    public const string DisplayField = Root + "DisplayText_tf";
    public const string ResponseField = Root + "ResponseText_tf";
    public const string ResponsePrompt = Root + "ResponsePrompt_tf";
    public const string Cursor = Root + "BlinkingCursor_mc";
    public const string DisplayImage = Root + "DisplayImage_mc";
    public const string List = Root + "MenuItemList_mc";
    public const string ScrollUp = List + "/ScrollUp";
    public const string ScrollDown = List + "/ScrollDown";
    public const string ListBorder = List + "/border";
    public const string HintBar = "TerminalMenuButtons_mc/ButtonHintBar_mc";
    public const string FontClass = "$Terminal_Font";
    public const string CrtOverlayNodeName = "TerminalCrtOverlay";
    public static TerminalCrtOverlayConfig CrtOverlay => TerminalCrtOverlayConfig.Default;

    public static readonly string[] HackingClips =
    [
        Root + "ResponseLog_tf", Root + "HackingAttempts_tf", Root + "DisplayImage_mc",
        Root + "HackingHighlight1_mc", Root + "HackingHighlight2_mc",
        Root + "HackingGuess1_mc", Root + "HackingGuess2_mc", Root + "HackingGuess3_mc",
        Root + "HackingGuess4_mc", Root + "HackingGuess5_mc",
    ];

    public static readonly string[] Required = [HeaderField, WelcomeField, DisplayField, ResponseField, ResponsePrompt, Cursor, List, ScrollUp, ScrollDown, ListBorder];

    public static readonly string[] ButtonsRequired = [HintBar];

    public const double StageWidth = 826;
    public const int FontSize = 26;
    public const double LineLeading = 2;
    public const double TextGutter = 2;
    public const double HeaderX = 51;
    public const double HeaderY = 33.9;
    public const double WelcomeX = 51;
    public const double WelcomeY = 72.45;
    public const double DisplayX = 51;
    public const double DisplayY = 119.45;
    public const double DisplayWidth = 720;
    public const double DisplayHeight = 497.65;
    public const double DisplayGap = 10;
    public const double ListX = 49.85;
    public const double ListY = 122.45;
    public const double ListHeight = 501.97;
    public const double EntryPitch = 37.8;
    public const double EntryTextX = 2;
    public const double EntryTextY = 3;
    public const double EntryTextWidth = 707.95;
    public const double EntryTextHeight = 34.8;
    public const double BarX = 2.35;
    public const double BarWidth = 1071.2;
    public const double BarHeight = 37.5;
    public const double ResponseX = 83;
    public const double ResponseY = 634.45;
    public const double CursorX = 51.2;
    public const double CursorY = 36.25;
    public const double BlinkSeconds = 5.0 / 24;
    public const uint SelectedInk = 0x000000;
    public const uint PlainInk = 0xFFFFFF;

    public static double BarSpan => Math.Min(BarWidth, StageWidth - ListX - BarX);

    public static bool BlinkOn(double seconds) => (long)Math.Floor(Math.Max(seconds, 0) / BlinkSeconds) % 2 == 0;

    public static int Lines(string text, TerminalMetrics metrics) => Widths(text, metrics).Count;

    private static IReadOnlyList<double> Widths(string text, TerminalMetrics metrics) =>
        text.Length == 0 ? Array.Empty<double>() : metrics.LineWidths(text);

    public static (int Columns, int PageLines) Fit(TerminalMetrics metrics)
    {
        var advance = metrics.TerminalTextWidth("0000000000") / 10;
        var defaults = new TerminalOptions();
        var columns = advance > 0 ? (int)Math.Floor((DisplayWidth - 2 * TextGutter) / advance) : defaults.Columns;
        var pageLines = metrics.LineHeight > 0 ? (int)Math.Floor(DisplayHeight / metrics.LineHeight) : defaults.PageLines;
        return (Math.Max(1, columns), Math.Max(1, pageLines));
    }

    public static TerminalLayout Layout(TerminalMenuModel model, TerminalMetrics metrics, int? prior = null)
    {
        var bodyWidths = Widths(model.Body, metrics);
        var listY = DisplayY + bodyWidths.Count * metrics.LineHeight + DisplayGap;
        var fit = Math.Clamp((int)Math.Floor((ListHeight - (listY - ListY)) / EntryPitch), 1, Math.Max(1, model.VisibleRows));
        var selected = model.IsTyping ? -1 : model.SelectedIndex;
        var rows = new List<SwfListRow>(model.Entries.Count);
        for (var i = 0; i < model.Entries.Count; i++)
            rows.Add(new SwfListRow(model.EntryText(i), i == selected));
        return new TerminalLayout(listY, SwfBindings.Window(rows, fit, prior ?? model.ScrollTop), bodyWidths);
    }

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "Tab"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
        new(MenuKey.Backspace, MenuModifiers.None, MenuInputAction.Back, "Backspace"),
    ];

    public static IReadOnlyList<MenuHint> Hints(IReadOnlyList<MenuHint> hints, SwfTranslations words) =>
        hints.Where(h => h.Action == MenuInputAction.Back).Select(h => new MenuHint(h.Action, words.Resolve("$" + h.Label))).ToList();

    public static SwfBindings BuildButtons(IReadOnlyList<MenuHint> hints, SwfTranslations words, bool controller)
    {
        var b = new SwfBindings();
        SwfHintBars.Add(b, HintBar, Hints(hints, words), controller, KeyOverrides);
        return b;
    }

    public static (double X, double Y) CursorTarget(TerminalMenuModel model, TerminalLayout layout, TerminalMetrics metrics)
    {
        if (!model.IsTyping)
            return TextEnd(ResponseX, ResponseY, model.Prompt, metrics);
        var last = LastTyped(model);
        if (last >= 0)
        {
            var row = Math.Clamp(last - layout.Window.First, 0, Math.Max(0, layout.Window.Rows.Count - 1));
            return TextEnd(ListX + EntryTextX, layout.ListY + row * EntryPitch + EntryTextY, model.EntryText(last), metrics);
        }
        if (model.Body.Length > 0)
        {
            var typed = model.Body.TrimEnd('\r', '\n');
            var widths = typed.Length == model.Body.Length ? layout.BodyWidths : Widths(typed, metrics);
            var x = widths.Count == 0 ? 0 : widths[^1];
            return (DisplayX + TextGutter + x, DisplayY + TextGutter + Math.Max(0, widths.Count - 1) * metrics.LineHeight);
        }
        if (model.Welcome.Length > 0)
            return TextEnd(WelcomeX, WelcomeY, model.Welcome, metrics);
        return TextEnd(HeaderX, HeaderY, model.Header, metrics);
    }

    private static int LastTyped(TerminalMenuModel model)
    {
        for (var i = model.Entries.Count - 1; i >= 0; i--)
            if (model.EntryText(i).Length > 0)
                return i;
        return -1;
    }

    public static (double X, double Y) TextEnd(double x, double y, string text, TerminalMetrics metrics) =>
        text.Length == 0 ? (x, y) : (x + TextGutter + metrics.TerminalTextWidth(text), y + TextGutter);

    public static SwfBindings BuildLogin(string loginText, bool cursorOn)
    {
        var b = new SwfBindings();
        b.Show.Add(RootClip);
        b.Show.Add(DisplayField);
        b.Hide.Add(HeaderField);
        b.Hide.Add(WelcomeField);
        b.Hide.Add(ResponseField);
        b.Hide.Add(ResponsePrompt);
        b.Hide.Add(List);
        b.Hide.Add(ListBorder);
        foreach (var clip in HackingClips)
            b.Hide.Add(clip);
        b.Text[DisplayField] = loginText;
        if (!cursorOn)
            b.Hide.Add(Cursor);
        else
            b.Show.Add(Cursor);
        return b;
    }

    public static SwfBindings Build(TerminalMenuModel model, TerminalMetrics metrics, bool cursorOn, TerminalLayout? layout = null)
    {
        layout ??= Layout(model, metrics);
        var b = new SwfBindings();
        b.Show.Add(RootClip);
        b.Show.Add(HeaderField);
        b.Show.Add(WelcomeField);
        b.Show.Add(DisplayField);
        b.Show.Add(ResponseField);
        b.Show.Add(List);
        foreach (var clip in HackingClips)
            b.Hide.Add(clip);
        if (!string.IsNullOrWhiteSpace(model.ActiveImagePath))
        {
            b.Hide.Remove(DisplayImage);
            b.Show.Add(DisplayImage);
        }
        b.Hide.Add(ListBorder);
        b.Text[HeaderField] = model.Header;
        b.Text[WelcomeField] = model.Welcome;
        b.Text[DisplayField] = model.Body;
        b.Text[ResponseField] = model.Prompt;
        if (model.IsTyping)
            b.Hide.Add(ResponsePrompt);
        else
            b.Show.Add(ResponsePrompt);
        if (!cursorOn)
            b.Hide.Add(Cursor);
        else
            b.Show.Add(Cursor);
        var (cursorX, cursorY) = CursorTarget(model, layout, metrics);
        b.Place[Cursor] = new SwfPlace(1, cursorX - CursorX, cursorY - CursorY);
        var shift = layout.ListY - ListY;
        if (shift != 0)
        {
            b.Place[List] = new SwfPlace(1, 0, shift);
            b.Place[ScrollDown] = new SwfPlace(1, 0, -shift);
        }
        if (!layout.Window.MoreAbove)
            b.Hide.Add(ScrollUp);
        else
            b.Show.Add(ScrollUp);
        if (!layout.Window.MoreBelow)
            b.Hide.Add(ScrollDown);
        else
            b.Show.Add(ScrollDown);
        AddRows(b, layout.Window);
        return b;
    }

    private static void AddRows(SwfBindings b, SwfListWindow window)
    {
        for (var i = 0; i < window.Rows.Count; i++)
        {
            var row = window.Rows[i];
            if (row.Selected)
                b.Sprites.Add(new SwfSprite("", List, BarX, i * EntryPitch, 1, null, new SwfSpriteBar(0, 0, BarSpan, BarHeight, 1, 0)));
        }
        for (var i = 0; i < window.Rows.Count; i++)
        {
            var row = window.Rows[i];
            if (row.Text.Length == 0)
                continue;
            var label = new SwfSpriteText(row.Text, TextGutter, TextGutter, EntryTextWidth, EntryTextHeight, FontSize, false,
                row.Selected ? SelectedInk : PlainInk, SwfAlign.Left, true, false, FontClass);
            b.Sprites.Add(new SwfSprite("", List, EntryTextX, i * EntryPitch + EntryTextY, 1, label));
        }
    }
}
}
