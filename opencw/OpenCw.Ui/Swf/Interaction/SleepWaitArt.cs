namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;

public static class SleepWaitArt
{
    public const string Movie = "Interface/SleepWaitMenu.swf";
    public const string Root = "Menu_mc/";
    public const string FunctionField = Root + "Function_tf";
    public const string ValueField = Root + "Value_tf";
    public const string HoursField = Root + "HoursLabel_tf";
    public const string TimeField = Root + "CurrentTime_tf";
    public const string UpArrow = Root + "UpArrow_mc";
    public const string DownArrow = Root + "DownArrow_mc";
    public const string HintBar = Root + "ButtonHintBar_mc";

    public const string SleepKey = "$SleepPrompt";
    public const string WaitKey = "$WaitPrompt";
    public const string HourKey = "$hour.";
    public const string HoursKey = "$hours.";
    public const string OkKey = "$OK";
    public const string CancelKey = "$CANCEL";
    public const string AcceptKeyLabel = "Enter";
    public const string CancelKeyLabel = "Tab";

    public const double StageWidth = 1280;
    public const double FunctionWidth = 104;
    public const double ValueWidth = 38;
    public const double FunctionX = 520.95;
    public const double ValueX = 624.55;
    public const double HoursX = 658.85;
    public const double UpArrowX = 630;
    public const double DownArrowX = 650.55;
    public const int TriggerHours = 5;
    public const int OkHint = 0;
    public const int CancelHint = 1;
    public const double ArrowTop = -8.75;
    public const double ArrowWidth = 8.75;
    public const double ArrowHeight = 17.5;
    public const double DisabledArrowAlpha = 0.25;

    public static readonly string[] Required = [FunctionField, ValueField, HoursField, TimeField, UpArrow, DownArrow, HintBar];

    public readonly record struct Layout(double FunctionX, double ValueX, double HoursX, double ArrowX);

    public static Layout Centre(double functionText, double hoursText)
    {
        var edge = (StageWidth - functionText - hoursText - ValueWidth) / 2 + functionText;
        return new Layout(edge - FunctionWidth, edge, edge + ValueWidth, edge + ValueWidth / 2);
    }

    public static string FunctionText(WaitMode mode, SwfTranslations words) =>
        words.Resolve(mode == WaitMode.Sleep ? SleepKey : WaitKey);

    public static string HoursText(int hours, SwfTranslations words) =>
        words.Resolve(hours == 1 ? HourKey : HoursKey);

    public static string ValueText(int hours) => hours.ToString(CultureInfo.InvariantCulture);

    public static IReadOnlyList<SwfBarHint> Hints(SwfTranslations words, bool controller) =>
    [
        new SwfBarHint(controller ? "A" : AcceptKeyLabel, controller ? SwfHintBars.PadGlyph(MenuPadButton.A) : SwfHintBars.NoGlyph, words.Resolve(OkKey)),
        new SwfBarHint(controller ? "B" : CancelKeyLabel, controller ? SwfHintBars.PadGlyph(MenuPadButton.B) : SwfHintBars.NoGlyph, words.Resolve(CancelKey)),
    ];

    public static bool Centred(ISwfMetrics? metrics, WaitMode mode, int hours, SwfTranslations words, out Layout layout)
    {
        layout = default;
        if (metrics is null
            || !metrics.TextSpan(FunctionField, FunctionText(mode, words), out var fl, out var fr)
            || !metrics.TextSpan(HoursField, HoursText(hours, words), out var hl, out var hr))
            return false;
        layout = Centre(fr - fl, hr - hl);
        return true;
    }

    public static SwfBindings Build(WaitDurationModel model, SwfTranslations words, ISwfMetrics? metrics, int layoutHours, bool controller)
    {
        var b = new SwfBindings();
        b.Text[FunctionField] = FunctionText(model.Mode, words);
        b.Text[ValueField] = ValueText(model.Hours);
        b.Text[HoursField] = HoursText(model.Hours, words);
        b.Text[TimeField] = model.Now.Format12();
        b.Alpha[DownArrow] = model.Hours <= model.MinHours ? DisabledArrowAlpha : 1.0;
        b.Alpha[UpArrow] = model.Hours >= model.MaxHours ? DisabledArrowAlpha : 1.0;
        if (Centred(metrics, model.Mode, layoutHours, words, out var at))
        {
            b.Place[FunctionField] = new SwfPlace(1, at.FunctionX - FunctionX, 0);
            b.Place[ValueField] = new SwfPlace(1, at.ValueX - ValueX, 0);
            b.Place[HoursField] = new SwfPlace(1, at.HoursX - HoursX, 0);
            b.Place[UpArrow] = new SwfPlace(1, at.ArrowX - UpArrowX, 0);
            b.Place[DownArrow] = new SwfPlace(1, at.ArrowX - DownArrowX, 0);
        }
        b.Hide.Remove(HintBar);
        b.Show.Add(HintBar);
        b.Hide.Add(HintBar + "/" + SwfHintBars.LeftBracket);
        b.Hide.Add(HintBar + "/" + SwfHintBars.RightBracket);
        b.HintBars.Add(new SwfHintBar(HintBar, Hints(words, controller)));
        return b;
    }
}
}
