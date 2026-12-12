using System.Globalization;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Swf;

public sealed record SaveLoadFrame(IReadOnlyList<SaveSlotInfo?> Entries, int Selected, int First, bool Controller, SaveSlotInfo? Detail,
                                   SaveHealth Health = SaveHealth.Ok, IReadOnlyList<string>? Characters = null, bool CanPickCharacter = false);

public static class SaveLoadArt
{
    public const string Movie = MainMenuArt.Movie;
    public const string Root = MainMenuArt.Root;
    public const string Holder = Root + "SaveLoadHolder_mc";
    public const string Panel = Holder + "/Panel_mc";
    public const string Rows = Panel + "/List_mc";
    public const string PlayerField = Panel + "/PlayerInfo_tf";
    public const string TimeField = Panel + "/SaveTime_tf";
    public const string LocationField = Panel + "/LocationText_tf";
    public const string Backdrop = Root + "BackgroundAndBrackets_mc";
    public const string Background = Backdrop + "/LoadPanelBackground_mc";
    public const string Brackets = Backdrop + "/LoadPanelBrackets_mc";
    public const string HintBar = Root + "ButtonHintBar_mc";

    public const string NewSaveKey = "$[NEW SAVE]";
    public const string ConfirmKey = "$CONFIRM";
    public const string DeleteKey = "$DELETE";
    public const string CancelKey = "$CANCEL";
    public const string SelectKey = "$SELECT";
    public const string BackKey = "$BACK";
    public const string PickCharacterKey = "$SELECT CHARACTER";
    public const string CorruptKey = "$SAVE CORRUPT";
    public const string ObsoleteKey = "$SAVE OBSOLETE";
    public const string DeletePromptKey = "$Delete this save?";
    public const string OverwritePromptKey = "$Overwrite?";
    public const string LoadPromptKey = "$ConfirmLoad";
    public const string ConfirmKeyLabel = "Enter";
    public const string DeleteKeyLabel = "X";
    public const string CancelKeyLabel = "Esc";
    public const string PickCharacterKeyLabel = "T";

    public const int VisibleRows = 3;
    public const double RowTop = 5;
    public const double RowPitch = 27.7;
    public const double RowWidth = 327.5;
    public const double RowHeight = 26;
    public const double LocationX = 7.5;
    public const double LocationY = 2.1;
    public const double LocationWidth = 218;
    public const double TimeX = 230;
    public const double TimeY = 2.65;
    public const double TimeWidth = 95.5;
    public const double FieldHeight = 25.05;
    public const int FontSize = 19;
    public const int MaxLocation = 30;
    public const int MaxPlayer = 20;
    public const uint Rest = 0xFFFFFF;
    public const uint Selected = 0x000000;

    public const double SizerX = 472.5;
    public const double SizerY = 325.45;
    public const double SizerWidth = 335.99;
    public const double SizerHeight = 125.96;

    public static readonly string[] Required = [Rows, PlayerField, TimeField, LocationField, Background, Brackets, HintBar];

    private static readonly string[] Revealed = [Holder, Panel, Rows, PlayerField, TimeField, LocationField, Backdrop, Background, Brackets];

    private static readonly string[] Concealed =
    [
        MainMenuArt.Panel, Root + MainMenuArt.Logo, Backdrop + "/DLCPanelBrackets_mc", Holder + "/icsaveLoadList_mc",
        Panel + "/LevelText_tf", Panel + "/LevelMeter_mc", Panel + "/ModsLoaded_tf", Panel + "/ScreenshotSizer_mc",
    ];

    public static string Truncate(string text, int max)
    {
        var info = new StringInfo(text);
        return info.LengthInTextElements > max ? info.SubstringByTextElements(0, max - 3) + "..." : text;
    }

    public static string PlayTime(TimeSpan playtime)
    {
        if (playtime <= TimeSpan.Zero)
            return "";
        var minutes = Math.Max(0L, (long)playtime.TotalMinutes);
        var days = minutes / 1440;
        var rest = FormattableString.Invariant($"{minutes / 60 % 24}h {minutes % 60}m");
        return days > 0 ? FormattableString.Invariant($"{days}d ") + rest : rest;
    }

    public static string Location(SaveSlotInfo slot) => Truncate(slot.Location, MaxLocation);

    public static string RowText(SaveSlotInfo? slot, SwfTranslations words) => slot is null ? words.Resolve(NewSaveKey) : Location(slot);

    public static IReadOnlyList<SwfBarHint> Hints(SwfTranslations words, bool controller, bool canPick = false, bool picking = false)
    {
        var hints = new List<SwfBarHint>();
        if (!controller)
            hints.Add(new SwfBarHint(ConfirmKeyLabel, SwfHintBars.NoGlyph, words.Resolve(picking ? SelectKey : ConfirmKey)));
        if (!picking)
            hints.Add(new SwfBarHint(DeleteKeyLabel, controller ? SwfHintBars.PadGlyph(MenuPadButton.X) : SwfHintBars.NoGlyph, words.Resolve(DeleteKey)));
        if (canPick && !picking)
            hints.Add(new SwfBarHint(PickCharacterKeyLabel, controller ? SwfHintBars.PadGlyph(MenuPadButton.Y) : SwfHintBars.NoGlyph, words.Resolve(PickCharacterKey)));
        hints.Add(new SwfBarHint(controller ? "B" : CancelKeyLabel, controller ? SwfHintBars.PadGlyph(MenuPadButton.B) : SwfHintBars.NoGlyph, words.Resolve(picking ? BackKey : CancelKey)));
        return hints;
    }

    public static string PlayerText(SaveSlotInfo slot, SaveHealth health, SwfTranslations words) => health switch
    {
        SaveHealth.Corrupt => words.Resolve(CorruptKey),
        SaveHealth.Obsolete => words.Resolve(ObsoleteKey),
        _ => Truncate(slot.Character, MaxPlayer),
    };

    public static (double X, double Y, double Width, double Height) ScreenshotRect(double textureWidth, double textureHeight)
    {
        var height = textureWidth > 0 ? SizerWidth * textureHeight / textureWidth : 0;
        return (0, -(height - SizerHeight) / 2, SizerWidth, height);
    }

    public static int RowAt(double x, double y)
    {
        if (x < 0 || x >= RowWidth || y < RowTop)
            return -1;
        var row = (int)Math.Floor((y - RowTop) / RowPitch);
        return row < VisibleRows && y - RowTop - row * RowPitch < RowHeight ? row : -1;
    }

    public static (SwfBindings Bindings, int First) Build(SaveLoadFrame frame, SwfTranslations words)
    {
        var b = new SwfBindings();
        foreach (var panel in MainMenuArt.Panels)
            b.Hide.Add(Root + panel);
        foreach (var path in Concealed)
            b.Hide.Add(path);
        foreach (var path in Revealed)
        {
            b.Hide.Remove(path);
            b.Show.Add(path);
        }
        var picking = frame.Characters is not null;
        var rows = new List<SwfListRow>();
        if (frame.Characters is { } characters)
            for (var i = 0; i < characters.Count; i++)
                rows.Add(new SwfListRow(Truncate(characters[i], MaxLocation), i == frame.Selected));
        else
            for (var i = 0; i < frame.Entries.Count; i++)
                rows.Add(new SwfListRow(RowText(frame.Entries[i], words), i == frame.Selected));
        var window = SwfBindings.Window(rows, VisibleRows, frame.First);
        for (var i = 0; i < window.Rows.Count; i++)
        {
            var y = RowTop + i * RowPitch;
            var selected = window.Rows[i].Selected;
            var color = selected ? Selected : Rest;
            var time = !picking && frame.Entries[window.First + i] is { } slot ? PlayTime(slot.Playtime) : "";
            if (selected)
                b.Sprites.Add(new SwfSprite("", Rows, 0, y, 1, null, new SwfSpriteBar(0, 0, RowWidth, RowHeight, 1, 0)));
            b.Sprites.Add(new SwfSprite("", Rows, 0, y, 1, new SwfSpriteText(window.Rows[i].Text, LocationX, LocationY,
                time.Length > 0 ? LocationWidth : LocationWidth + TimeWidth, FieldHeight, FontSize, false, color, SwfAlign.Left, true)));
            if (time.Length > 0)
                b.Sprites.Add(new SwfSprite("", Rows, 0, y, 1, new SwfSpriteText(time, TimeX, TimeY, TimeWidth, FieldHeight, FontSize, false, color, SwfAlign.Right)));
        }
        var detail = frame.Detail;
        var intact = detail is not null && frame.Health == SaveHealth.Ok;
        b.Text[PlayerField] = detail is null || picking ? "" : PlayerText(detail, frame.Health, words);
        b.Text[LocationField] = intact && !picking ? Location(detail!) : "";
        b.Text[TimeField] = intact && !picking ? PlayTime(detail!.Playtime) : "";
        b.Hide.Remove(HintBar);
        b.Show.Add(HintBar);
        b.Show.Add(HintBar + "/" + SwfHintBars.LeftBracket);
        b.Show.Add(HintBar + "/" + SwfHintBars.RightBracket);
        b.HintBars.Add(new SwfHintBar(HintBar, Hints(words, frame.Controller, frame.CanPickCharacter, picking)));
        return (b, window.First);
    }
}
