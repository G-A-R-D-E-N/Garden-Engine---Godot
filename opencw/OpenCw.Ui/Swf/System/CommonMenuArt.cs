namespace OpenCommonwealth.Services.Ui.Swf
{
public readonly record struct ComparisonThresholds(
    double Worse3,
    double Worse2,
    double Worse1,
    double Better1,
    double Better2,
    double Better3)
{
    public const string Worse3Setting = "fItemCompare_Worse3Ratio";
    public const string Worse2Setting = "fItemCompare_Worse2Ratio";
    public const string Worse1Setting = "fItemCompare_Worse1Ratio";
    public const string Better1Setting = "fItemCompare_Better1Ratio";
    public const string Better2Setting = "fItemCompare_Better2Ratio";
    public const string Better3Setting = "fItemCompare_Better3Ratio";

    public static ComparisonThresholds? Read(OpenCommonwealth.Services.Ui.Records.IRecordReader? reader)
    {
        if (ReadSetting(reader, Worse3Setting) is not { } w3
            || ReadSetting(reader, Worse2Setting) is not { } w2
            || ReadSetting(reader, Worse1Setting) is not { } w1
            || ReadSetting(reader, Better1Setting) is not { } b1
            || ReadSetting(reader, Better2Setting) is not { } b2
            || ReadSetting(reader, Better3Setting) is not { } b3)
            return null;
        return new ComparisonThresholds(w3, w2, w1, b1, b2, b3);
    }

    private static double? ReadSetting(OpenCommonwealth.Services.Ui.Records.IRecordReader? reader, string editorId) =>
        reader is not null
            ? OpenCommonwealth.Services.Ui.Records.GmstSettings.FloatOrNull(reader, editorId)
            : OpenCommonwealth.Services.Ui.Records.EngineSettingDefaults.Number(editorId);
}

public static class ItemCardArt
{
    public const string Entry = "card_std";
    public const string Symbol = "ItemCard_StandardEntry";
    public const string TimedEntry = "card_timed";
    public const string TimedSymbol = "Components.ItemCard_TimedEntry";
    public const string ComparisonField = "Comparison_mc";
    public const string WeightKey = CardEntry.WeightKey;
    public const string ValueKey = CardEntry.ValueKey;
    public const string LabelField = "Label_tf";
    public const string ValueField = "Value_tf";
    public const string Clip = "FilterHolder_mc/Menu_mc/ItemCard_mc";
    public const double Height = 33.4;
    public const double Spacing = -3.5;
    public const double Scale = 0.7;
    public const double OriginX = 722;
    public const double OriginY = 484;

    public static readonly string[] Nested = [ComparisonField];

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(Entry, Symbol, null, 0, WithText: true, Frames: Nested);
        yield return new SwfTemplate(TimedEntry, TimedSymbol, null, 0, WithText: true, Frames: Nested);
    }

    public static string TemplateOf(CardEntry entry) => entry.Duration > 0 ? TimedEntry : Entry;

    public static bool ShowsDifference(CardEntry entry)
    {
        var step = 1.0;
        for (var i = 0; i < entry.Precision; i++)
            step /= 10;
        return Math.Abs(entry.Difference) >= step;
    }

    public static int ComparisonFrame(int rating) => rating switch { 1 => 1, 2 => 2, 3 => 3, -1 => 4, -2 => 5, -3 => 6, _ => 0 };

    public static int DifferenceRating(double candidate, double baseline, bool higherIsBetter = true, ComparisonThresholds? thresholds = null)
    {
        if (!double.IsFinite(candidate) || !double.IsFinite(baseline))
            return 0;
        int raw;
        if (thresholds is not { } t)
            raw = Math.Sign(candidate - baseline);
        else if (baseline == 0)
            raw = candidate == 0 ? 0 : candidate > 0 ? 3 : -3;
        else
        {
            var ratio = (float)(candidate / baseline);
            raw = ratio < (float)t.Worse3 ? -3
                : ratio < (float)t.Worse2 ? -2
                : ratio < (float)t.Worse1 ? -1
                : ratio > (float)t.Better3 ? 3
                : ratio > (float)t.Better2 ? 2
                : ratio > (float)t.Better1 ? 1
                : 0;
        }
        return higherIsBetter ? raw : -raw;
    }

    public static int DifferenceRating(OpenCommonwealth.Services.Ui.Lists.StatComparison compared, ComparisonThresholds? thresholds = null) =>
        DifferenceRating(compared.Right, compared.Left, compared.HigherIsBetter, thresholds);

    public static void Add(SwfBindings b, IReadOnlyList<CardEntry> entries, string clip = Clip, double scale = Scale, SwfTranslations? words = null)
    {
        words ??= SwfTranslations.Empty;
        var current = 0.0;
        foreach (var e in entries)
        {
            var y = (current - Height) * scale;
            current -= Height + Spacing;
            var sets = new Dictionary<string, SwfCloneSet>
            {
                [LabelField] = new(Text: words.Resolve(e.Label)),
                [ValueField] = new(Text: e.Value),
            };
            if (ShowsDifference(e) && ComparisonFrame(e.DiffRating) is var frame and > 0)
                sets[ComparisonField] = new SwfCloneSet(Frame: frame);
            b.Sprites.Add(new SwfSprite(TemplateOf(e), clip, 0, y, 1, Scale: scale, Overrides: sets));
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
public static class LoadingArt
{
    public const string Movie = "Interface/LoadingMenu.swf";
    public const string Root = "FilterHolder_mc/Menu_mc/";
    public const string Left = Root + "LeftText_mc";
    public const string Black = Root + "BlackRect_mc";
    public const string Spinner = Root + "VaultTecLogo_mc/#14";

    public const double TextX = 13;
    public const double TextY = 81.35;
    public const double TextWidth = 501;
    public const double LineHeight = 22.8;
    public const int TextSize = 19;
    public const bool TipBold = true;
    public const double NumberSpacer = 29;
    public const double BorderLeft = 8;
    public const double BorderTop = 3;
    public const double BorderRight = 5;
    public const double BorderBottom = 10;
    public const double BorderWidth = 2;
    public const double FieldWidth = 504.95;

    public const string TipField = Left + "/LoadScreenText_tf";
    public const string NumberField = Left + "/VDSGText_tf";
    public const string LevelMeter = Left + "/LevelMeter_mc";
    public const string LevelField = Left + "/LevelText_tf";
    public const string PrependKey = "$VDSGPrepend";
    public const string LevelKey = "$LEVEL";
    public const double MeterSpacer = 44;
    public const double LevelSpacer = 27;
    public const double NumberFieldY = 52.6;
    public const double MeterOriginY = 6.4;
    public const double LevelFieldY = -18;
    public const double RefreshSeconds = 20;
    public const uint CatalogueModulus = 10000u;

    public static readonly string[] Hidden = [TipField, NumberField, LevelMeter, LevelField];

    public static int CatalogueNumber(uint formId) => (int)(formId % CatalogueModulus);

    public static int ResolveCatalogueNumber(IReadOnlyList<OpenCommonwealth.Services.Ui.Hud.LoadingCard>? cards, int tipNumber) =>
        cards is { Count: > 0 } && tipNumber > 0 && tipNumber <= cards.Count && cards[tipNumber - 1].FormId is { } formId
            ? CatalogueNumber(formId)
            : tipNumber;

    public static string NumberText(int number, SwfTranslations words)
    {
        var prefix = words.Resolve(PrependKey);
        return (prefix == SwfBindings.Clean(PrependKey) ? "" : prefix) + SwfBindings.Number(number);
    }

    public static string LevelText(int level, SwfTranslations words) => words.Resolve(LevelKey) + " " + SwfBindings.Number(level);

    public static bool ShowsLevel(string tip, int level) => tip.Length > 0 && level > 0;

    public static double TextTop(int lines) => TextY - (Math.Max(1, lines) - 1) * LineHeight;

    public static (double X, double Y, double W, double H) Border(int lines)
    {
        var top = TextTop(lines) - BorderTop;
        return (TextX - BorderLeft, top, FieldWidth + BorderLeft + BorderRight, 2 + Math.Max(1, lines) * LineHeight + BorderTop + BorderBottom);
    }

    public static IEnumerable<SwfTemplate> Templates() => SpinnerArt.Templates(Spinner);

    public static SwfBindings BuildMinimal(int? spinnerFrame = null)
    {
        var b = new SwfBindings();
        if (spinnerFrame is { } frame)
            SpinnerArt.Drive(b, Spinner, frame);
        foreach (var path in Hidden)
            b.Hide.Add(path);
        return b;
    }

    public static SwfBindings Build(string tip, int number, int lines, int? spinnerFrame = null, int level = 0, double progress = 0, SwfTranslations? words = null)
    {
        if (tip.Length == 0)
            return BuildMinimal(spinnerFrame);
        words ??= SwfTranslations.Empty;
        var b = new SwfBindings();
        if (spinnerFrame is { } frame)
            SpinnerArt.Drive(b, Spinner, frame);
        b.Hide.Add(Black);
        var top = TextTop(lines);
        b.Text[TipField] = tip;
        b.LinePitch[TipField] = LineHeight;
        b.Text[NumberField] = NumberText(number, words);
        b.Place[TipField] = new SwfPlace(1, 0, top - TextY);
        b.Place[NumberField] = new SwfPlace(1, 0, top - NumberSpacer - NumberFieldY);
        if (ShowsLevel(tip, level))
        {
            var meterY = top - NumberSpacer - MeterSpacer;
            b.Place[LevelMeter] = new SwfPlace(1, 0, meterY - MeterOriginY);
            b.Place[LevelField] = new SwfPlace(1, 0, meterY - LevelSpacer - LevelFieldY);
            b.FillX[LevelMeter + "/Fill_mc"] = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
            b.Text[LevelField] = LevelText(level, words);
        }
        else
        {
            b.Hide.Add(LevelMeter);
            b.Hide.Add(LevelField);
        }
        var (x, y, w, h) = Border(lines);
        var t = BorderWidth;
        foreach (var (bx, by, bw, bh) in new[] { (x - t / 2, y - t / 2, w + t, t), (x - t / 2, y + h - t / 2, w + t, t), (x - t / 2, y - t / 2, t, h + t), (x + w - t / 2, y - t / 2, t, h + t) })
            b.Sprites.Add(new SwfSprite("", Left, bx, by, 1, null, new SwfSpriteBar(0, 0, bw, bh, 1, 0)));
        return b;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
public sealed record MainMenuRow(string Label, bool Enabled, bool Selected);

public static class MainMenuArt
{
    public const string Movie = "Interface/MainMenu.swf";
    public const string Root = "Menu_mc/";
    public const string Panel = Root + "MainPanel_mc";
    public const string List = Panel + "/List_mc";
    public const string ListBorder = List + "/border";
    public const string HintBar = Root + "ButtonHintBar_mc";

    public const double OriginX = 303;
    public const double OriginY = 302;
    public const double Pitch = 29.2;
    public const double RowWidth = 134.12;
    public const double RowHeight = 28;
    public const double TextX = 12;
    public const double TextY = 2.6;
    public const double TextWidth = 121;
    public const double TextHeight = 22.8;
    public const int FontSize = 19;
    public const double NoticeY = 9 * Pitch + 8;
    public const double NoticeWidth = 300;

    public const uint Enabled = 0xFFFFFF;
    public const uint Selected = 0x000000;
    public const uint DisabledRest = 4473924;
    public const uint DisabledSelected = 2236962;
    public const double DisabledBarAlpha = 0.35;

    public static readonly string[] Panels =
    [
        "GamerIcon_mc", "GamerTag_mc", "SplashScreenHolder_mc", "VersionText_tf", "ColorReference_mc", "ButtonHintBar_mc",
        "BackgroundAndBrackets_mc", "LoginHolder_mc", "ModManager_mc", "DLCPanel_mc", "DLCImageSizer_mc", "ConfirmPanel_mc",
        "SettingsPanel_mc", "BackgroundAndBracketsInstalledContentTopic_mc", "InstalledContentPanel_mc",
        "BackgroundAndBracketsHelpTopic_mc", "HelpPanel_mc", "ControlsPanel_mc", "RemapPrompt_mc", "OptionsPanel_mc",
        "SaveLoadHolder_mc", "CharacterSelectList_mc", "MessageOfTheDay_mc", "Upsell_mc", "BlackLoading_mc", "Spinner_mc",
    ];

    public const string Logo = "BethesdaLogo_mc";

    public static readonly string[] Shown = ["MainPanel_mc", Logo];

    public const string FocusSound = "focus.move";
    public const string OkSound = "menu.confirm";
    public const string CancelSound = "menu.back";

    public static readonly IReadOnlyList<OpenCommonwealth.Services.Ui.Menus.MenuHint> Hints = Array.Empty<OpenCommonwealth.Services.Ui.Menus.MenuHint>();

    public static string Label(string text, SwfTranslations? words = null) => (words ?? SwfTranslations.Empty).Resolve(text).ToUpperInvariant();

    public static string? PressSound(bool enabled, bool silent) => !enabled ? CancelSound : silent ? null : OkSound;

    public static string? BackSound(bool resumesOnBack) => resumesOnBack ? CancelSound : null;

    public static bool Silent(OpenCommonwealth.Services.Ui.MainMenuFlow.MainMenuAction action) =>
        action is OpenCommonwealth.Services.Ui.MainMenuFlow.MainMenuAction.Quicksave or OpenCommonwealth.Services.Ui.MainMenuFlow.MainMenuAction.Save
            or OpenCommonwealth.Services.Ui.MainMenuFlow.MainMenuAction.Load;

    public static bool Silent(OpenCommonwealth.Services.Ui.Flow.PauseAction action) =>
        action is OpenCommonwealth.Services.Ui.Flow.PauseAction.SaveGame or OpenCommonwealth.Services.Ui.Flow.PauseAction.LoadGame;

    public static (double X, double Y, double W, double H) RowRect(int visibleRow) =>
        (OriginX, OriginY + visibleRow * Pitch, RowWidth, RowHeight);

    public static SwfListWindow Window(SwfScroll? scroll, IReadOnlyList<MainMenuRow> rows) =>
        SwfScroll.Window(scroll, "main", rows.Select(r => new SwfListRow(r.Label, r.Selected)).ToList());

    public static SwfBindings Build(IReadOnlyList<MainMenuRow> rows, bool pause, string notice = "", SwfScroll? scroll = null, SwfTranslations? words = null)
    {
        var b = new SwfBindings();
        foreach (var panel in Panels)
            b.Hide.Add(Root + panel);
        b.Hide.Add(ListBorder);
        b.Hide.Add(Root + Logo);
        var window = Window(scroll, rows);
        for (var i = 0; i < window.Rows.Count; i++)
        {
            var row = rows[window.First + i];
            var y = i * Pitch;
            if (row.Selected)
                b.Sprites.Add(new SwfSprite("", List, 0, y, row.Enabled ? 1 : DisabledBarAlpha, null, new SwfSpriteBar(0, 0, RowWidth, RowHeight, 1, 0)));
            var color = row.Enabled ? (row.Selected ? Selected : Enabled) : (row.Selected ? DisabledSelected : DisabledRest);
            b.Sprites.Add(new SwfSprite("", List, 0, y, 1, new SwfSpriteText(Label(row.Label, words), TextX, TextY, TextWidth, TextHeight, FontSize, false, color, SwfAlign.Left, true)));
        }
        if (notice.Length > 0)
            b.Sprites.Add(new SwfSprite("", List, 0, NoticeY, 1, new SwfSpriteText(notice, 0, 0, NoticeWidth, 60, 14, false, Enabled, SwfAlign.Left, false, true)));
        return b;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
public static class SpinnerArt
{
    public const int Frames = 57;
    public const string TemplatePrefix = "spin";
    public const double DefaultRate = 30;

    public static string Template(int frame) => TemplatePrefix + frame;

    public static IEnumerable<SwfTemplate> Templates(string clipPath) =>
        Enumerable.Range(0, Frames).Select(frame => new SwfTemplate(Template(frame), null, clipPath, frame));

    public static int Frame(double seconds, double frameRate) =>
        frameRate > 0 && seconds > 0 ? (int)((long)(seconds * frameRate) % Frames) : 0;

    public static void Drive(SwfBindings bindings, string clipPath, int frame)
    {
        bindings.Hollow.Add(clipPath);
        bindings.Sprites.Add(new SwfSprite(Template(Math.Clamp(frame, 0, Frames - 1)), clipPath, 0, 0, 1));
    }
}

public sealed class SpinnerClock
{
    private double _seconds;
    private bool _running;

    public int Tick(double delta, bool shown, double frameRate)
    {
        if (!shown)
        {
            _running = false;
            return 0;
        }
        if (!_running)
        {
            _running = true;
            _seconds = 0;
        }
        var frame = SpinnerArt.Frame(_seconds, frameRate);
        _seconds += Math.Max(0, delta);
        return frame;
    }
}
}
