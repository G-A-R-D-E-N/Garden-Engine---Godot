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

    public static SwfBindings Build(LockpickMenuModel model, SwfTranslations words)
    {
        var view = model.View;
        var b = new SwfBindings();
        b.Hide.Add(DebugDisplay);
        b.Text[LevelField] = LevelText(view.Level, words);
        b.Text[PinsField] = PinsText(view.PinsLeft, words);
        SwfHintBars.Add(b, HintBar, Hints(model.CanExit, words), model.UsingController);
        return b;
    }
}
}
