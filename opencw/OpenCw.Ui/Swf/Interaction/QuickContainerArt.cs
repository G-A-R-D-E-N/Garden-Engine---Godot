namespace OpenCommonwealth.Services.Ui.Swf;

using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;

public static class QuickContainerArt
{
    public const string Widget = "CenterGroup_mc/QuickContainerWidget_mc";
    public const string Header = Widget + "/ListHeaderAndBracket_mc";
    public const string NameField = Header + "/ContainerName_mc/textField_tf";
    public const string NameClip = Header + "/ContainerName_mc";
    public const string BracketPair = Header + "/BracketPairHolder_mc";
    public const string UpperBracket = BracketPair + "/UpperBracket_mc";
    public const string LowerBracket = BracketPair + "/LowerBracket_mc";
    public const string ListItems = Widget + "/ListItems_mc";
    public const string HintBar = Widget + "/ButtonHintBar_mc";
    public const string TakeWord = "$TAKE";
    public const string TakeKey = "E";
    public const string TransferWord = "$TRANSFER";
    public const string TransferKey = "R";
    public const int Rows = 5;
    public const double RowPitch = 30;
    public const int MaxTextLength = 42;
    public const double TextX = 16;
    public const double TextY = 2;
    public const double TextWidth = 238;
    public const double TextHeight = 26.35;
    public const int FontSize = 20;
    public const uint Ink = 0xFFFFFF;
    public const uint SelectedInk = 0x000000;

    private static readonly string[] RowIcons = ["/BetterIcon_mc", "/FavoriteIcon_mc", "/LegendaryIcon_mc", "/TaggedForSearchIcon_mc"];

    public static string Row(int index) => ListItems + "/ItemText" + index;

    public static double ListShift(int count) => (Rows - Math.Max(1, Math.Min(count, Rows))) * RowPitch;

    public static string ItemText(string text) =>
        text.Length > MaxTextLength ? text[..(MaxTextLength - 3)] + "..." : text.Length == 0 ? " " : text;

    public static string NameText(string name) =>
        name.Length == 0 ? " " : name.StartsWith('$') ? name : name.ToUpperInvariant();

    public static void Add(SwfBindings b, QuickContainerModel? model)
    {
        if (model is null)
        {
            b.Hide.Add(Widget);
            return;
        }
        b.Show.Add(Widget);
        b.Show.Add(Header);
        b.Show.Add(NameClip);
        b.Show.Add(NameField);
        b.Show.Add(BracketPair);
        b.Show.Add(UpperBracket);
        b.Show.Add(LowerBracket);
        b.Show.Add(ListItems);
        b.Text[NameField] = NameText(model.Name);
        var rows = model.Items.Select((text, i) => new SwfListRow(text, i == model.Selected)).ToList();
        var window = SwfBindings.Window(rows, Rows, model.First);
        model.First = window.First;
        var shift = ListShift(window.Rows.Count);
        var move = new SwfPlace(1, 0, shift);
        b.Place[ListItems] = move;
        b.Place[UpperBracket] = move;
        b.Place[NameClip] = move;
        var glassTop = -36 + shift;
        var glassBottom = 194.0;
        b.Sprites.Add(new SwfSprite("", Widget, -135, glassTop, 0.62,
            Bar: new SwfSpriteBar(0, 0, 270, Math.Max(40, glassBottom - glassTop), 1, 0, 0)));
        for (var i = 0; i < Rows; i++)
            AddRow(b, i, i < window.Rows.Count ? window.Rows[i] : null);
        AddHint(b, model, window.Rows.Count > 0);
    }

    private static void AddRow(SwfBindings b, int index, SwfListRow? row)
    {
        var path = Row(index);
        if (row is null)
        {
            b.Hide.Add(path);
            return;
        }
        b.Show.Add(path);
        b.Hide.Add(path + "/ItemName_tf");
        foreach (var icon in RowIcons)
            b.Hide.Add(path + icon);
        if (row.Selected)
            b.Show.Add(path + "/SelectionIndicator_mc");
        else
            b.Hide.Add(path + "/SelectionIndicator_mc");
        var label = new SwfSpriteText(ItemText(row.Text), TextX, TextY, TextWidth, TextHeight, FontSize, false, row.Selected ? SelectedInk : Ink, SwfAlign.Left, true);
        b.Sprites.Add(new SwfSprite("", path, 0, 0, 1, label));
    }

    private static void AddHint(SwfBindings b, QuickContainerModel model, bool any)
    {
        b.Hide.Add(HintBar + "/" + SwfHintBars.LeftBracket);
        b.Hide.Add(HintBar + "/" + SwfHintBars.RightBracket);
        if (!any && !model.CanTransfer)
        {
            b.Hide.Add(HintBar);
            return;
        }
        b.Show.Add(HintBar);
        var hints = new List<SwfBarHint>();
        if (any)
            hints.Add(Hint(model, TakeWord, TakeKey, MenuPadButton.X));
        if (model.CanTransfer)
            hints.Add(Hint(model, TransferWord, TransferKey, MenuPadButton.Y));
        b.HintBars.Add(new SwfHintBar(HintBar, hints));
    }

    private static SwfBarHint Hint(QuickContainerModel model, string word, string key, MenuPadButton pad)
    {
        var text = (model.Words ?? SwfTranslations.Empty.Resolve)(word);
        return model.Controller
            ? new SwfBarHint("", SwfHintBars.PadGlyph(pad), text)
            : new SwfBarHint(key, SwfHintBars.NoGlyph, text);
    }
}
