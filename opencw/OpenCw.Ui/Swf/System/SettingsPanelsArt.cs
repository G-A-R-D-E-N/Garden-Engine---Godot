namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;

public static class SettingsPanelsArt
{
    public const string Movie = MainMenuArt.Movie;
    public const string Root = MainMenuArt.Root;
    public const string SettingsPanel = "SettingsPanel_mc";
    public const string OptionsPanel = "OptionsPanel_mc";
    public const string BackdropName = "BackgroundAndBrackets_mc";
    public const string HintBarName = "ButtonHintBar_mc";
    public const string CategoryList = Root + SettingsPanel + "/SettingsList_mc";
    public const string OptionList = Root + OptionsPanel + "/Fader_mc/List_mc";
    public const string ControlsPanel = "ControlsPanel_mc";
    public const string ControlList = Root + ControlsPanel + "/Fader_mc/List_mc";
    public const string RemapPrompt = "RemapPrompt_mc";
    public const string RemapText = Root + RemapPrompt + "/textField";
    public const string Guide = Root + OptionsPanel + "/GuideText_tf";
    public const string Backdrop = Root + BackdropName;
    public const string HintBar = Root + HintBarName;
    public const string MainPanel = "MainPanel_mc";

    public const double CategoryX = 471.35;
    public const double CategoryY = 325.05;
    public const double CategoryWidth = 327.54;
    public const double CategoryHeight = 26;
    public const double CategoryPitch = CategoryHeight;
    public const double CategoryTextWidth = 327.5;

    public const double OptionX = 471.4;
    public const double OptionY = 347.8;
    public const double OptionWidth = 330;
    public const double OptionHeight = 25.954;
    public const double OptionPitch = OptionHeight + 0.6;
    public const double OptionTextWidth = 187;

    public const double ControlListX = 470.75;
    public const double ControlListY = 318;
    public const double ControlWidth = 327.471923828125;
    public const double ControlHeight = 26.0543823242188;
    public const double ControlTextWidth = 205;
    public const double ControlRowHeight = 27.05;
    public const double ControlSpacing = 1.2;
    public const double ControlPitch = ControlRowHeight + ControlSpacing;
    public const double ControlBottom = -26 + 105 * 2.4852752685546875;
    public const double PcKeyX = 228;
    public const double PcKeyY = 2;
    public const double PcKeyWidth = 71;
    public const int PcKeySize = 12;
    public const double IconX = 233;
    public const double IconY = 3;
    public const double IconWidth = 61;
    public const double IconHeight = 21.25;
    public const string IconFont = "$Controller_Buttons";

    public const double TextX = 12;
    public const double TextY = 2;
    public const double TextHeight = 25.05;
    public const int FontSize = 19;

    public const double ControlX = 210;
    public const double ControlY = -1;
    public const double CheckboxTextX = 30.75;
    public const double CheckboxTextY = 3.85;
    public const double CheckboxTextWidth = 51;
    public const double StepperTextX = 8.5;
    public const double StepperTextY = 3.6;
    public const double StepperTextWidth = 96;
    public const double TrackX = 3;
    public const double TrackY = 9.05;
    public const double TrackWidth = 106.95;
    public const double TrackHeight = 11.5;
    public const double TrackStrokeAcross = 1.4375;
    public const double TrackStrokeAlong = 1.7533;
    public const double ThumbWidth = 7.016;

    public const uint Idle = 0xFFFFFF;
    public const uint Selected = 0x000000;

    public const string BackKey = "$BACK";
    public const string DefaultsKey = "$DEFAULTS";
    public const string OnKey = "$ON";
    public const string OffKey = "$OFF";
    public const string PressKey = "$Press a button to map to this action.";
    public const string PcKeySuffix = ")";
    public const string UnknownKey = "???";
    public const string DifficultyGuideKey = "$SettingDifficultyGuideText";
    public const int DifficultyRow = 0;

    public static readonly string[] Required = [CategoryList, OptionList, ControlList, RemapText, Backdrop, HintBar];

    public static (double X, double Y, double W, double H) CategoryRect(int row) =>
        (CategoryX, CategoryY + row * CategoryPitch, CategoryWidth, CategoryHeight);

    public static (double X, double Y, double W, double H) OptionRect(int visibleRow) =>
        (OptionX, OptionY + visibleRow * OptionPitch, OptionWidth, OptionHeight);

    public static double ControlRowY(int index, int last) => ControlBottom - ControlRowHeight - (last - 1 - index) * ControlPitch;

    public static (double X, double Y, double W, double H) ControlRect(int index, int last) =>
        (ControlListX, ControlListY + ControlRowY(index, last), ControlWidth, ControlHeight);

    public static IReadOnlyList<MenuHint> Hints(PanelLevel level, SwfTranslations words)
    {
        var hints = new List<MenuHint> { new(MenuInputAction.Back, words.Resolve(BackKey)) };
        if (level != PanelLevel.Categories)
            hints.Add(new MenuHint(MenuInputAction.Compare, words.Resolve(DefaultsKey)));
        return hints;
    }

    public static SwfBindings Build(SettingsPanelModel panel, SwfTranslations words, bool controller)
    {
        var b = new SwfBindings();
        var level = panel.Level;
        var shown = new List<string> { BackdropName, HintBarName, level switch { PanelLevel.Options => OptionsPanel, PanelLevel.Controls => ControlsPanel, _ => SettingsPanel } };
        if (level == PanelLevel.Controls && panel.Remapping)
        {
            shown.Add(RemapPrompt);
            b.Show.Add(Root + RemapPrompt);
        }
        foreach (var name in MainMenuArt.Panels.Where(name => !shown.Contains(name)))
            b.Hide.Add(Root + name);
        b.Hide.Add(Root + MainPanel);
        b.Hide.Add(Root + MainMenuArt.Logo);
        b.Hide.Add(Backdrop + "/DLCPanelBrackets_mc");
        b.Show.Add(Backdrop + "/LoadPanelBrackets_mc");
        if (level == PanelLevel.Options)
            AddOptions(b, panel, words);
        else if (level == PanelLevel.Controls)
            AddControls(b, panel, words);
        else
            AddCategories(b, panel, words);
        SwfHintBars.Add(b, HintBar, Hints(panel.Level, words), controller);
        return b;
    }

    private static void AddCategories(SwfBindings b, SettingsPanelModel panel, SwfTranslations words)
    {
        b.Show.Add(CategoryList);
        for (var i = 0; i < SettingsPanelRows.Categories.Count; i++)
        {
            var selected = i == panel.Category;
            var y = i * CategoryPitch;
            if (selected)
                b.Sprites.Add(new SwfSprite("", CategoryList, 0, y, 1, null, new SwfSpriteBar(0, 0, CategoryWidth, CategoryHeight, 1, 0)));
            b.Sprites.Add(Text(CategoryList, 0, y, words.Resolve(SettingsPanelRows.Categories[i]), TextX, TextY, CategoryTextWidth, SwfAlign.Left, selected ? Selected : Idle));
        }
    }

    private static void AddOptions(SwfBindings b, SettingsPanelModel panel, SwfTranslations words)
    {
        var rows = panel.Rows;
        var last = Math.Min(rows.Count, panel.First + SettingsPanelModel.VisibleRows);
        b.Hide.Add(OptionList + "/border");
        if (panel.First == 0)
            b.Hide.Add(OptionList + "/ScrollUp");
        if (last >= rows.Count)
            b.Hide.Add(OptionList + "/ScrollDown");
        b.Text[Guide] = panel.Selected?.NativeId == DifficultyRow ? words.Resolve(DifficultyGuideKey) : "";
        for (var index = panel.First; index < last; index++)
        {
            var row = rows[index];
            var selected = index == panel.Row;
            var rgb = selected ? Selected : Idle;
            var y = (index - panel.First) * OptionPitch;
            if (selected)
                b.Sprites.Add(new SwfSprite("", OptionList, 0, y, 1, null, new SwfSpriteBar(0, 0, OptionWidth, OptionHeight, 1, 0)));
            b.Sprites.Add(Text(OptionList, 0, y, words.Resolve(row.Label), TextX, TextY, OptionTextWidth, SwfAlign.Left, rgb));
            AddControl(b, panel, row, y, rgb, words);
        }
    }

    private static void AddControls(SwfBindings b, SettingsPanelModel panel, SwfTranslations words)
    {
        var total = ControlRows.All.Count;
        var last = Math.Min(total, panel.First + SettingsPanelModel.VisibleRows);
        b.Hide.Add(ControlList + "/border");
        if (panel.First == 0)
            b.Hide.Add(ControlList + "/ScrollUp");
        if (last >= total)
            b.Hide.Add(ControlList + "/ScrollDown");
        b.Text[RemapText] = panel.Remapping ? words.Resolve(PressKey) : "";
        for (var index = panel.First; index < last; index++)
        {
            var row = ControlRows.All[index];
            var selected = index == panel.Row;
            var rgb = selected ? Selected : Idle;
            var y = ControlRowY(index, last);
            if (selected)
                b.Sprites.Add(new SwfSprite("", ControlList, 0, y, 1, null, new SwfSpriteBar(0, 0, ControlWidth, ControlHeight, 1, 0)));
            b.Sprites.Add(Text(ControlList, 0, y, words.Resolve(row.Label), TextX, TextY, ControlTextWidth, SwfAlign.Left, rgb));
            AddBinding(b, y, panel.Code(row), panel.Device == InputDevice.Controller, rgb);
        }
    }

    private static void AddBinding(SwfBindings b, double y, string? code, bool pad, uint rgb)
    {
        if (!pad)
        {
            b.Sprites.Add(Text(ControlList, 0, y, code is null ? UnknownKey : code + PcKeySuffix, PcKeyX, PcKeyY, PcKeyWidth, SwfAlign.Center, rgb, PcKeySize));
            return;
        }
        var glyph = ControlRows.Glyph(code);
        if (glyph != ControlRows.NoGlyph)
            b.Sprites.Add(Text(ControlList, 0, y, glyph.ToString(), IconX, IconY, IconWidth, SwfAlign.Center, rgb, FontSize, IconHeight, IconFont));
    }

    private static void AddControl(SwfBindings b, SettingsPanelModel panel, PanelRow row, double y, uint rgb, SwfTranslations words)
    {
        if (row.Control == PanelControl.Checkbox)
            b.Sprites.Add(Text(OptionList, 0, y, words.Resolve(panel.Flag(row) ? OnKey : OffKey),
                ControlX + CheckboxTextX, ControlY + CheckboxTextY, CheckboxTextWidth, SwfAlign.Center, rgb));
        else if (row.Control == PanelControl.Stepper)
            b.Sprites.Add(Text(OptionList, 0, y, words.Resolve(row.Options[panel.IndexOf(row)].Label),
                ControlX + StepperTextX, ControlY + StepperTextY, StepperTextWidth, SwfAlign.Center, rgb));
        else
            AddScrollbar(b, y, panel.Fraction(row), rgb);
    }

    private static void AddScrollbar(SwfBindings b, double y, double fraction, uint rgb)
    {
        var x = ControlX + TrackX;
        var top = y + ControlY + TrackY;
        b.Sprites.Add(Block(x, top, TrackWidth, TrackStrokeAcross, rgb));
        b.Sprites.Add(Block(x, top + TrackHeight - TrackStrokeAcross, TrackWidth, TrackStrokeAcross, rgb));
        b.Sprites.Add(Block(x, top, TrackStrokeAlong, TrackHeight, rgb));
        b.Sprites.Add(Block(x + TrackWidth - TrackStrokeAlong, top, TrackStrokeAlong, TrackHeight, rgb));
        b.Sprites.Add(Block(x + Math.Clamp(fraction, 0, 1) * (TrackWidth - ThumbWidth), top, ThumbWidth, TrackHeight, rgb));
    }

    private static SwfSprite Block(double x, double y, double width, double height, uint rgb) =>
        new("", OptionList, x, y, 1, null, new SwfSpriteBar(0, 0, width, height, 1, 0, rgb));

    private static SwfSprite Text(string parent, double x, double y, string text, double textX, double textY, double width, SwfAlign align, uint rgb,
        int size = FontSize, double height = TextHeight, string fontClass = "") =>
        new("", parent, x, y, 1, new SwfSpriteText(text, textX, textY, width, height, size, false, rgb, align, true, false, fontClass));
}
}
