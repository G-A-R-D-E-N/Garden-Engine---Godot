namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Menus;

public static class LockpickArt
{
    public const string Movie = "Interface/LockpickingMenu.swf";
    public const string Root = "LockpickingMenu_mc/";
    public const string LevelField = Root + "LockLevelText";
    public const string PinsField = Root + "NumLockpicksText";
    public const string HintBar = Root + "ButtonHintBar_mc";
    public const string DebugDisplay = Root + "DebugDisplay_mc";

    public const string LockKey = "$Lock";
    public const string PinsKey = "$Lockpicks Left";
    public const string RotatePickKey = "$Rotate Pick";
    public const string RotateLockKey = "$Rotate Lock";
    public const string ExitKey = "$Exit";
    public const int PinCap = 100;
    public const string CappedPins = "99+";

    public static readonly string[] Required = [LevelField, PinsField, HintBar];

    public static string PinCount(int pins) =>
        pins >= PinCap ? CappedPins : Math.Max(pins, 0).ToString(CultureInfo.InvariantCulture);

    public static string LevelText(LockLevel level, SwfTranslations words) =>
        (words.Resolve("$" + level) + " " + words.Resolve(LockKey)).ToUpperInvariant();

    public static string PinsText(int pins, SwfTranslations words) =>
        PinCount(pins) + " " + words.Resolve(PinsKey);

    public static IReadOnlyList<MenuHint> Hints(bool canExit, SwfTranslations words) =>
        canExit ? [new MenuHint(MenuInputAction.Back, words.Resolve(ExitKey))] : [];

    public static IReadOnlyList<SwfBarHint> BarHints(bool canExit, bool hasPins, bool controller, SwfTranslations words)
    {
        if (!canExit)
            return [];
        var pickText = words.Resolve(RotatePickKey);
        var lockText = words.Resolve(RotateLockKey);
        var exitText = words.Resolve(ExitKey);
        if (controller)
            return
            [
                new SwfBarHint("LS", SwfHintBars.PadGlyph(MenuPadButton.LeftStick), pickText, Enabled: hasPins),
                new SwfBarHint(MenuInputBindings.PrimaryLabel(MenuInputAction.Accept, MenuDevice.Controller) ?? "A", SwfHintBars.PadGlyph(MenuPadButton.A), lockText, Enabled: hasPins),
                new SwfBarHint(MenuInputBindings.PrimaryLabel(MenuInputAction.Back, MenuDevice.Controller) ?? "B", SwfHintBars.PadGlyph(MenuPadButton.B), exitText),
            ];
        return
        [
            new SwfBarHint("Mouse", SwfHintBars.NoGlyph, pickText, Enabled: hasPins),
            new SwfBarHint("A", SwfHintBars.NoGlyph, lockText, "D", SwfHintBars.NoGlyph, hasPins, true),
            new SwfBarHint(MenuInputBindings.PrimaryLabel(MenuInputAction.Back, MenuDevice.Keyboard) ?? "Esc", SwfHintBars.NoGlyph, exitText),
        ];
    }

    public static SwfBindings Build(LockpickMenuModel model, SwfTranslations words)
    {
        var view = model.View;
        var b = new SwfBindings();
        b.Hide.Add(DebugDisplay);
        b.Text[LevelField] = LevelText(view.Level, words);
        b.Text[PinsField] = PinsText(view.PinsLeft, words);
        SwfHintBars.AddBar(b, HintBar, BarHints(model.CanExit, view.PinsLeft > 0, model.UsingController, words));
        return b;
    }
}
}
