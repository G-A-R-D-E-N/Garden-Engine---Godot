namespace OpenCommonwealth.Services.Ui.Swf;

using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Looks;

public static class LooksMenuArt
{
    public const string Movie = "Interface/LooksMenu.swf";
    public const string Root = "LooksMenu_mc/";
    public const string FeaturePanel = Root + "FeaturePanel_mc";
    public const string PanelLabel = FeaturePanel + "/Brackets_mc/Label_tf";
    public const string List = FeaturePanel + "/List_mc";
    public const string ListBorder = List + "/border";
    public const string ScrollUp = List + "/ScrollUp";
    public const string ScrollDown = List + "/ScrollDown";
    public const string FacePartLabel = Root + "FacePartLabel_tf";
    public const string ButtonHintBar = Root + "ButtonHintBar_mc";
    public const string WeightTriangle = Root + "WeightTriangle_mc";
    public const string WeightTick = WeightTriangle + "/CurrentWeightTick_mc";
    public const string Cursor = Root + "Cursor_mc";
    public const string LoadingSpinner = Root + "LoadingSpinner_mc";
    public const string EntryTemplate = "looks_entry";
    public const string EntrySymbol = "FeatureListEntry";
    public const string EntryText = "textField";
    public const string EntryBorder = "border";
    public const string EntryEquip = "EquipIcon_mc";
    public const string ScrollKey = "looks";
    public const double HintTop = 652;
    public const int VisibleRows = 8;

    public const double StageListX = 981.95;
    public const double StageListY = 402.35;
    public const double ListScaleX = 0.9668;
    public const double ListScaleY = 0.8862;
    public const double RowX = 0.0;
    public const double RowStartY = -32.5;
    public const double Pitch = 28.4;
    public const double RowWidth = 250.0;
    public const double RowHeight = 28.0;

    public const double TriangleScale = 0.5;
    public const double TickHomeX = 94.0;
    public const double TickHomeY = 102.0;

    public const uint Ink = 0xFFFFFF;
    public const uint SelectedInk = 0x000000;

    public static readonly string[] HiddenClips =
    [
        Cursor,
        LoadingSpinner,
        ListBorder,
    ];

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(EntryTemplate, EntrySymbol, null, 0, WithText: true);
    }

    public static (double X, double Y, double W, double H) RowRect(int visibleRow) =>
        (StageListX + RowX * ListScaleX, StageListY + (RowStartY + visibleRow * Pitch) * ListScaleY, RowWidth * ListScaleX, RowHeight * ListScaleY);

    public static (double X, double Y, double W, double H) LocalRowRect(int visibleRow) =>
        (RowX, RowStartY + visibleRow * Pitch, RowWidth, RowHeight);

    public static string Label(SwfTranslations translations, string text)
    {
        if (text.StartsWith("$$", StringComparison.Ordinal))
        {
            var space = text.IndexOf(' ');
            return space < 0 ? translations.Resolve(text[1..]) : translations.Resolve(text[1..space]) + text[space..];
        }
        return text.StartsWith('$') ? translations.Resolve(text) : text.ToUpperInvariant();
    }

    public static List<SwfListRow> Rows(LooksModeController modes, SwfTranslations translations)
    {
        var rows = new List<SwfListRow>(modes.Rows.Count);
        for (var i = 0; i < modes.Rows.Count; i++)
            rows.Add(new SwfListRow(Label(translations, modes.Rows[i].Text), i == modes.SelectedRow));
        return rows;
    }

    public static SwfListWindow Window(SwfScroll? scroll, IReadOnlyList<SwfListRow> rows) =>
        SwfScroll.Window(scroll, ScrollKey, rows, VisibleRows);

    public static SwfPlace TickPlace((double X, double Y) point) =>
        new(1, (point.X * LooksModeController.TriangleSize - TickHomeX) * TriangleScale, (point.Y * LooksModeController.TriangleSize - TickHomeY) * TriangleScale);

    public static (double X, double Y) TrianglePoint(double localX, double localY) =>
        (Math.Clamp(localX / LooksModeController.TriangleSize, 0, 1), Math.Clamp(localY / LooksModeController.TriangleSize, 0, 1));

    public static IReadOnlyList<SwfBarHint> Bar(LooksModeController modes, SwfTranslations translations, bool controller)
    {
        var bar = new List<SwfBarHint>();
        foreach (var hint in modes.Hints())
        {
            var text = Label(translations, hint.Text);
            bar.Add(controller
                ? new SwfBarHint(string.Empty, hint.Glyph, text, string.Empty, hint.Glyph2, hint.Enabled, hint.Enabled2)
                : new SwfBarHint(hint.Key, SwfHintBars.NoGlyph, text, hint.Key2, SwfHintBars.NoGlyph, hint.Enabled, hint.Enabled2));
        }
        return bar;
    }

    public static SwfBindings Build(LooksModeController modes, SwfTranslations translations, bool controller, SwfScroll? scroll = null)
    {
        var b = new SwfBindings();
        foreach (var path in HiddenClips)
            b.Hide.Add(path);
        b.Text[PanelLabel] = Label(translations, modes.PanelLabel);
        b.Text[FacePartLabel] = modes.FaceLabel is { } face ? Label(translations, face) : string.Empty;
        if (!modes.PanelVisible)
            b.Hide.Add(FeaturePanel);
        if (modes.TriangleVisible)
        {
            b.Show.Add(WeightTriangle);
            b.Alpha[WeightTriangle] = 1;
            b.Place[WeightTick] = TickPlace(modes.WeightPoint);
        }
        else
        {
            b.Hide.Add(WeightTriangle);
        }
        var entries = modes.PanelVisible ? Rows(modes, translations) : new List<SwfListRow>();
        var window = Window(scroll, entries);
        if (!window.MoreAbove)
            b.Hide.Add(ScrollUp);
        if (!window.MoreBelow)
            b.Hide.Add(ScrollDown);
        for (var i = 0; i < window.Rows.Count; i++)
        {
            var row = window.Rows[i];
            var sets = new Dictionary<string, SwfCloneSet>
            {
                [EntryText] = new(Text: row.Text, Rgb: row.Selected ? SelectedInk : Ink),
                [EntryBorder] = new(Alpha: row.Selected ? 1 : 0),
                [EntryEquip] = new(Rgb: row.Selected ? SelectedInk : Ink, Alpha: modes.Rows[window.First + i].Applied ? 1 : 0),
            };
            b.Sprites.Add(new SwfSprite(EntryTemplate, List, RowX, RowStartY + i * Pitch, 1, Overrides: sets));
        }
        SwfHintBars.AddBar(b, ButtonHintBar, Bar(modes, translations, controller));
        return b;
    }
}
