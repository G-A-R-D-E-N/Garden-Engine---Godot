namespace OpenCommonwealth.Services.Ui.Swf
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

public static class SpecialMenuArt
{
    public const string Movie = "Interface/SPECIALMenu.swf";
    public const string Root = "Menu_mc/";
    public const string Caption = Root + "Caption_tf";
    public const string List = Root + "List_mc";
    public const string ListBorder = List + "/border";
    public const string Description = Root + "Description_tf";
    public const string PointCounter = Root + "PointCounter_tf";
    public const string VaultBoyHolder = Root + "VBHolder_mc";
    public const string Backdrop = Root + "Background_mc";
    // Constraint: Background_mc's own shape in SPECIALMenu.swf, in its local units; it has an outline and no fill.
    public const double BackdropWidth = 284.0;
    public const double BackdropHeight = 214.3;
    public const double BackdropAlpha = 0.65;
    public const string ButtonHintBar = Root + "ButtonHintBar_mc";
    public const double HintTop = 689;
    public const int VisibleRows = 8;
    public const string VaultBoyDirectory = "Interface/Components/VaultBoys/SPECIAL/";
    public const string NameClip = "Name_Clip";
    public const string NameClipSound = "UIPerkMenuChargenName";
    public const string AcceptWord = "$ACCEPT";
    public const string ResetWord = "$RESET";
    public const string CaptionWord = "$REGISTRATION FORM";
    public const string NamePromptWord = "$Enter name.";
    public const string NamePromptFallback = "Enter your name and press Accept when finished.";
    public const string FocusSound = "UIMenuFocus";
    public const string PrevNextSound = "UIMenuPrevNext";
    public const string OkSound = "UIMenuOK";
    public const string PopupSound = "UIMenuPopupGeneric";
    public const string IntroWord = "$SpecialIntroText";

    public static readonly SwfReadOptions Read = new(false, Array.Empty<string>(), true);

    public static readonly string[] StatClips = ["Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck"];

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.T, MenuModifiers.None, MenuInputAction.Compare, "T"),
        new(MenuKey.R, MenuModifiers.None, MenuInputAction.Favourite, "R"),
    ];

    public readonly record struct Clip(string Entry, string Sound);

    public static bool CanAccept(StatAllocationModel model, StatAllocationController controller)
    {
        if (model.Remaining != 0)
            return false;
        return controller.NameModel is not { } name || name.CurrentCheck.IsValid;
    }

    public static IReadOnlyList<MenuHint> Hints(SwfTranslations words) =>
    [
        new(MenuInputAction.Compare, words.Resolve(ResetWord)),
        new(MenuInputAction.Favourite, words.Resolve(AcceptWord)),
    ];

    public static IReadOnlyList<MenuHint> Hints(StatAllocationModel model, StatAllocationController controller, SwfTranslations words) =>
        CanAccept(model, controller)
            ? Hints(words)
            : [new(MenuInputAction.Compare, words.Resolve(ResetWord))];

    public static IReadOnlyList<SwfBarHint> BarHints(StatAllocationModel model, StatAllocationController controller, bool usingController, SwfTranslations words)
    {
        var canAccept = CanAccept(model, controller);
        var built = SwfHintBars.Build(Hints(words), usingController, KeyOverrides);
        var result = new List<SwfBarHint>(built.Count);
        for (var i = 0; i < built.Count; i++)
            result.Add(i == 1 ? built[i] with { Enabled = canAccept } : built[i]);
        return result;
    }

    public static Clip? ClipFor(StatAllocationModel model, StatAllocationController controller)
    {
        var row = controller.SelectedIndex;
        if (row < 0)
            return null;
        if (row == controller.NameRow)
            return new Clip(VaultBoyDirectory + NameClip + ".swf", NameClipSound);
        if (row >= model.Stats.Visible.Count || Array.IndexOf(StatClips, model.Stats.Visible[row].Id) < 0)
            return null;
        var id = model.Stats.Visible[row].Id;
        return new Clip(VaultBoyDirectory + id + ".swf", "UIPerkMenuChargen" + id + "Training");
    }

    public static IReadOnlyList<string> ChangeSounds(bool rowChanged, bool valueChanged)
    {
        var sounds = new List<string>(2);
        if (rowChanged)
            sounds.Add(FocusSound);
        if (valueChanged)
            sounds.Add(PrevNextSound);
        return sounds;
    }

    public static IReadOnlyList<string> ActionSounds(MenuInputAction action, bool wasEditing, bool effective) => action switch
    {
        MenuInputAction.Accept when wasEditing => [OkSound],
        MenuInputAction.Favourite when effective => [OkSound],
        MenuInputAction.Compare when effective => [PopupSound, OkSound],
        _ => [],
    };

    public static bool AcceptDoesNothing(StatAllocationController controller) => controller.SelectedIndex != controller.NameRow;

    public const double StageListX = 299.0;
    public const double StageListY = 75.0;
    public const double ListScaleX = 1.2191;
    public const double ListScaleY = 1.2186;
    public const double RowX = 0.0;
    public const double RowStartY = 48.0;
    public const double NameRowHeight = 30.0;
    public const double Pitch = 28.0;
    public const double RowWidth = 274.925;
    public const double RowHeight = 28.0;
    public const double LabelX = 24.35;
    public const double LabelWidth = 180.7;
    public const double ValueX = 218.0;
    public const double ValueWidth = 33.0;
    public const double DecArrowX = 192.15;
    public const double IncArrowX = 245.85;
    public const double ArrowWidth = 30.1;
    public const double TextY = 3.0;
    public const double TextHeight = 25.0;
    public const int FontSize = 18;

    public const uint Enabled = 0xFFFFFF;
    public const uint Selected = 0x000000;
    public const uint DisabledRest = 0x666666;
    public const uint DisabledSelected = 0x222222;
    public const double DisabledBarAlpha = 0.35;

    public static readonly string[] HiddenClips =
    [
        ListBorder,
    ];

    public static double RowY(int visibleRow) =>
        visibleRow <= 0 ? RowStartY : RowStartY + NameRowHeight + (visibleRow - 1) * Pitch;

    public static double RowHeightFor(int visibleRow) =>
        visibleRow == 0 ? NameRowHeight : RowHeight;

    public static (double X, double Y, double W, double H) RowRect(int visibleRow) =>
        (StageListX + RowX * ListScaleX, StageListY + RowY(visibleRow) * ListScaleY, RowWidth * ListScaleX, RowHeightFor(visibleRow) * ListScaleY);

    public static (double X, double Y, double W, double H) LocalRowRect(int visibleRow) =>
        (RowX, RowY(visibleRow), RowWidth, RowHeightFor(visibleRow));

    public static (double X, double Y, double W, double H) DecrementRect(int visibleRow) =>
        (StageListX + DecArrowX * ListScaleX, StageListY + RowY(visibleRow) * ListScaleY, ArrowWidth * ListScaleX, RowHeightFor(visibleRow) * ListScaleY);

    public static (double X, double Y, double W, double H) LocalDecrementRect(int visibleRow) =>
        (DecArrowX, RowY(visibleRow), ArrowWidth, RowHeightFor(visibleRow));

    public static (double X, double Y, double W, double H) IncrementRect(int visibleRow) =>
        (StageListX + IncArrowX * ListScaleX, StageListY + RowY(visibleRow) * ListScaleY, ArrowWidth * ListScaleX, RowHeightFor(visibleRow) * ListScaleY);

    public static (double X, double Y, double W, double H) LocalIncrementRect(int visibleRow) =>
        (IncArrowX, RowY(visibleRow), ArrowWidth, RowHeightFor(visibleRow));

    public static List<int> DrawnRows(StatAllocationController controller)
    {
        var rows = new List<int>(controller.RowCount);
        if (controller.NameRow >= 0)
            rows.Add(controller.NameRow);
        for (var i = 0; i < controller.RowCount; i++)
            if (controller.Kind(i) == ValueRowKind.Stepper)
                rows.Add(i);
        return rows;
    }

    public static int Neighbor(StatAllocationController controller, int delta)
    {
        var rows = DrawnRows(controller);
        if (rows.Count == 0)
            return controller.SelectedIndex;
        var at = rows.IndexOf(controller.SelectedIndex);
        if (at < 0)
            return rows[delta > 0 ? 0 : rows.Count - 1];
        return rows[((at + delta) % rows.Count + rows.Count) % rows.Count];
    }

    public static void SelectFirst(StatAllocationController controller)
    {
        var rows = DrawnRows(controller);
        if (rows.Count > 0)
            controller.Select(rows[0]);
    }

    public static SwfListWindow Window(StatAllocationController controller, SwfScroll? scroll = null)
    {
        var rows = DrawnRows(controller);
        var entries = new List<SwfListRow>(rows.Count);
        foreach (var row in rows)
            entries.Add(new SwfListRow(controller.Label(row), row == controller.SelectedIndex));
        return SwfBindings.Window(entries, VisibleRows, scroll?.First("special") ?? 0);
    }

    public static SwfBindings Build(StatAllocationModel model, StatAllocationController controller, SwfScroll? scroll = null, SwfTranslations? words = null)
    {
        var b = new SwfBindings();
        foreach (var path in HiddenClips)
            b.Hide.Add(path);
        b.Text[Caption] = (words ?? SwfTranslations.Empty).Resolve(CaptionWord);
        b.Text[PointCounter] = SwfBindings.Number(model.Remaining);
        b.Text[Description] = BuildDescription(model, controller, words);
        b.Sprites.Add(new SwfSprite("", Backdrop, 0, 0, BackdropAlpha, null, new SwfSpriteBar(0, 0, BackdropWidth, BackdropHeight, 1, 0, 0x000000)));
        var drawn = DrawnRows(controller);
        var window = Window(controller, scroll);
        for (var i = 0; i < window.Rows.Count; i++)
        {
            var absolute = drawn[window.First + i];
            var selected = absolute == controller.SelectedIndex;
            var ok = controller.Enabled(absolute);
            var y = RowY(i);
            var h = RowHeightFor(i);
            if (selected)
                b.Sprites.Add(new SwfSprite("", List, RowX, y, ok ? 1 : DisabledBarAlpha, null, new SwfSpriteBar(0, 0, RowWidth, h, 1, 0)));
            var color = ok ? (selected ? Selected : Enabled) : (selected ? DisabledSelected : DisabledRest);
            var label = controller.Label(absolute);
            var value = controller.ValueText(absolute);
            if (controller.Kind(absolute) == ValueRowKind.Stepper && value.Length > 0)
            {
                b.Sprites.Add(new SwfSprite("", List, RowX, y, 1, new SwfSpriteText(label.ToUpperInvariant(), LabelX, TextY, LabelWidth, TextHeight, FontSize, selected, color, SwfAlign.Left, true)));
                if (selected && controller.CanStep(absolute, -1))
                    b.Sprites.Add(new SwfSprite("", List, RowX, y, 1, new SwfSpriteText("<", DecArrowX, TextY, ArrowWidth, TextHeight, FontSize, true, color, SwfAlign.Center)));
                b.Sprites.Add(new SwfSprite("", List, RowX, y, 1, new SwfSpriteText(value, ValueX, TextY, ValueWidth, TextHeight, FontSize, selected, color, SwfAlign.Center)));
                if (selected && controller.CanStep(absolute, 1))
                    b.Sprites.Add(new SwfSprite("", List, RowX, y, 1, new SwfSpriteText(">", IncArrowX, TextY, ArrowWidth, TextHeight, FontSize, true, color, SwfAlign.Center)));
            }
            else
            {
                var rowText = absolute == controller.NameRow && controller.NameModel is { } name
                    ? $"NAME: {(name.IsEditing ? name.EditText : name.Name)}"
                    : label;
                b.Sprites.Add(new SwfSprite("", List, RowX, y, 1, new SwfSpriteText(rowText.ToUpperInvariant(), LabelX, TextY, RowWidth - LabelX - 8, TextHeight, FontSize, selected, color, SwfAlign.Left, true)));
            }
        }
        return b;
    }

    private static string BuildDescription(StatAllocationModel model, StatAllocationController controller, SwfTranslations? words)
    {
        if (controller.Message.Length > 0)
            return controller.Message;
        if (controller.NameModel is { IsEditing: true })
            return words is not null && words.TryResolve(NamePromptWord, out var prompt) ? prompt : NamePromptFallback;
        if (controller.NameRow >= 0 && controller.SelectedIndex == controller.NameRow)
            return words is not null && words.TryResolve(IntroWord, out var intro) ? intro : string.Empty;
        if (controller.SelectedIndex >= 0 && controller.SelectedIndex < model.Stats.Visible.Count)
            return model.Stats.Visible[controller.SelectedIndex].Description;
        return string.Empty;
    }
}
}
