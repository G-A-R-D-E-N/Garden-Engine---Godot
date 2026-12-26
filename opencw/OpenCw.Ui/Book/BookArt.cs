using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.Services.Ui.Books;

public static class BookArt
{
    public const string Movie = "Interface/Book.swf";
    public const string Reference = "ReferenceTextInstance";
    public const string Field = Reference + "/PageTextField";
    public const string HintBar = "ButtonHintBar_mc";

    public const string TakeKey = "$TAKE";
    public const string PrevKey = "$PREV";
    public const string NextKey = "$NEXT";
    public const string ExitKey = "$EXIT";
    public const string TurnSound = "ITMNotePageTurn";
    public const double HintBarTopFraction = 0.88;

    public static readonly string[] Required = [Reference, Field];

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.E, MenuModifiers.None, MenuInputAction.Accept, "E"),
        new(MenuKey.Left, MenuModifiers.None, MenuInputAction.PageUp, "Left"),
        new(MenuKey.Right, MenuModifiers.None, MenuInputAction.PageDown, "Right"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "TAB"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
    ];

    public static int WheelTurnDelta(bool wheelUp, bool wheelDown) =>
        wheelUp ? -1 : wheelDown ? 1 : 0;

    public static int ClickTurnDelta(double x, double y, double width, double height, double? hintBarTopY = null)
    {
        if (!(width > 0) || !(height > 0) || x < 0 || x > width || y < 0)
            return 0;
        var cutoff = hintBarTopY is { } top && double.IsFinite(top) && top > 0
            ? Math.Min(top, height)
            : height * HintBarTopFraction;
        if (y >= cutoff)
            return 0;
        return x < width / 2 ? -1 : 1;
    }

    public static IReadOnlyList<MenuHint> Hints(BookModel model, SwfTranslations words)
    {
        var hints = new List<MenuHint>();
        if (model.CanTake)
            hints.Add(new MenuHint(MenuInputAction.Accept, words.Resolve(TakeKey)));
        if (model.CanPrev)
            hints.Add(new MenuHint(MenuInputAction.PageUp, words.Resolve(PrevKey)));
        if (model.CanNext)
            hints.Add(new MenuHint(MenuInputAction.PageDown, words.Resolve(NextKey)));
        hints.Add(new MenuHint(MenuInputAction.Back, words.Resolve(ExitKey)));
        return hints;
    }

    private static char PadGlyph(MenuInputAction action) => action switch
    {
        MenuInputAction.PageUp => 'I',
        MenuInputAction.PageDown => 'N',
        _ => SwfHintBars.PadGlyph(MenuInputBindings.PadButtonFor(action)),
    };

    private static IReadOnlyList<SwfBarHint> Bar(IReadOnlyList<MenuHint> hints, bool controller)
    {
        var device = controller ? MenuDevice.Controller : MenuDevice.Keyboard;
        var bar = new List<SwfBarHint>();
        foreach (var hint in hints)
        {
            var key = MenuInputBindings.PrimaryLabel(hint.Action, device, controller ? null : KeyOverrides) ?? string.Empty;
            var glyph = controller ? PadGlyph(hint.Action) : SwfHintBars.NoGlyph;
            bar.Add(new SwfBarHint(key, glyph, hint.Label));
        }
        return bar;
    }

    public static SwfBindings Build(BookModel model, SwfTranslations words, bool controller)
    {
        var b = new SwfBindings();
        b.Hide.Add(Field);
        SwfHintBars.AddBar(b, HintBar, Bar(Hints(model, words), controller));
        var lines = model.PageLines();
        if (lines.Count == 0)
            return b;
        var field = model.Field;
        var shift = lines[0].Top - BookLayout.Gutter;
        foreach (var line in lines)
        {
            foreach (var piece in line.Pieces)
            {
                if (piece.Text.Trim(' ').Length == 0)
                    continue;
                var text = new SwfSpriteText(piece.Text, 0, 0, piece.Width, line.Height, (int)Math.Round(piece.Style.Size), piece.Style.Bold, piece.Style.Rgb, SwfAlign.Left, false, false, piece.Style.Face);
                b.Sprites.Add(new SwfSprite("", Reference, field.X + model.OffsetX + BookLayout.Gutter + piece.X, field.Y + model.OffsetY + line.Top - shift, 1, text));
            }
        }
        return b;
    }
}
