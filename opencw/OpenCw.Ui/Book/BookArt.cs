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

    public static readonly string[] Required = [Reference, Field];

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.E, MenuModifiers.None, MenuInputAction.Accept, "E"),
        new(MenuKey.Up, MenuModifiers.None, MenuInputAction.PageUp, "Up"),
        new(MenuKey.Down, MenuModifiers.None, MenuInputAction.PageDown, "Down"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "TAB"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
    ];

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

    private static IReadOnlyList<SwfBarHint> Bar(IReadOnlyList<MenuHint> hints, bool controller)
    {
        var device = controller ? MenuDevice.Controller : MenuDevice.Keyboard;
        var bar = new List<SwfBarHint>();
        foreach (var hint in hints)
        {
            var key = MenuInputBindings.PrimaryLabel(hint.Action, device, controller ? null : KeyOverrides) ?? string.Empty;
            var glyph = controller ? SwfHintBars.PadGlyph(MenuInputBindings.PadButtonFor(hint.Action)) : SwfHintBars.NoGlyph;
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
