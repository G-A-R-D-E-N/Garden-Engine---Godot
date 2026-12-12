namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Hud;

public static class ScopeArt
{
    public const string Movie = "Interface/ScopeMenu.swf";
    public const string Symbol = "ScopeMenu";
    public const string Clip = "ScopeMenuInstance";
    public const string HintBar = "ButtonHintInstance";
    public const string TemplatePrefix = "scope_overlay";
    public const int FrameCount = WeaponScopeSource.OverlayCount;
    public const string HoldBreathKey = "$Hold Breath";
    public const string HoldBreathKeyLabel = "Alt";
    public const string HoldBreathPadLabel = "L3";
    public const char HoldBreathGlyph = 'H';

    public static readonly string[] Required = [Clip];

    public static string Template(int frame) => TemplatePrefix + frame;

    public static IEnumerable<SwfTemplate> Templates() =>
        Enumerable.Range(0, FrameCount).Select(frame => new SwfTemplate(Template(frame), Symbol, null, frame, 0, [HintBar]));

    public static IReadOnlyList<SwfBarHint> Hints(SwfTranslations words, bool controller) =>
        [new SwfBarHint(controller ? HoldBreathPadLabel : HoldBreathKeyLabel, controller ? HoldBreathGlyph : SwfHintBars.NoGlyph, words.Resolve(HoldBreathKey))];

    public static SwfBindings Build(int overlay, double alpha, SwfTranslations? words = null, bool controller = false)
    {
        var b = new SwfBindings();
        b.Hollow.Add(Clip);
        var shown = double.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 0;
        if (overlay is >= 0 and < FrameCount)
            b.Sprites.Add(new SwfSprite(Template(overlay), Clip, 0, 0, shown));
        var bar = Clip + "/" + HintBar;
        b.Alpha[bar] = shown;
        b.Show.Add(bar);
        b.Show.Add(bar + "/" + SwfHintBars.LeftBracket);
        b.Show.Add(bar + "/" + SwfHintBars.RightBracket);
        b.HintBars.Add(new SwfHintBar(bar, Hints(words ?? SwfTranslations.Empty, controller)));
        return b;
    }
}
}
