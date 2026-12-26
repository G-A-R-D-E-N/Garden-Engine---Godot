namespace OpenCommonwealth.Services.Ui.Swf;

public readonly record struct MessageBoxEntry(string Text, int Lines, double FirstWidth, double TextHeight);

public sealed record MessageBoxRow(int Index, double Y, double Height);

public sealed record MessageBoxLayout(double Shift, double BackHeight, double ListY, double BorderX, double BorderWidth, IReadOnlyList<MessageBoxRow> Rows, int First, bool MoreAbove, bool MoreBelow);

public static class MessageBoxArt
{
    public const string Movie = "Interface/MessageBoxMenu.swf";
    public const string Menu = "Menu_mc";
    public const string Root = Menu + "/";
    public const string BackRect = Root + "BGRect_mc";
    public const string BackBlack = Root + "BGRectBlack_mc";
    public const string Body = Root + "Body_tf";
    public const string List = Root + "List_mc";
    public const string ListBorder = List + "/border";
    public const string ScrollUp = List + "/ScrollUp";
    public const string ScrollDown = List + "/ScrollDown";
    public const string EntryTemplate = "mbox_entry";
    public const string EntrySymbol = "MessageBoxButtonEntry";
    public const string EntryText = "textField";
    public const string EntryBorder = "border";

    public const double MenuX = 370;
    public const double MenuY = 230.5;
    public const double BodyY = 18;
    public const double BodyWidth = 316;
    public const double ListX = 45;
    public const double ListY0 = 69.5;
    public const double ListHeight = 185;
    public const double ListGap = 30;
    public const double RowHeight = 30;
    public const double EntryWidth = 446;
    public const double EntryTextY = 4.2;
    public const double Spacing = 7.5;
    public const double Gutter = 2;
    public const double BorderPad = 30;
    public const double BorderCenter = 225.5;
    public const double MultiLinePad = 5;
    public const double BackDesign = 4400.0 / 20 * 1.2272796630859375;
    public const double StageHeight = 720;
    public const double MaxBackHeight = 660;
    public const double BackBuffer = BackDesign - (ListY0 + ListHeight);
    public const double ArrowWidth = 14;
    public const double ArrowHeight = 18;
    public const double ArrowOverhang = 1;
    public const double ArrowUpX = -28;
    public const double ArrowUpY = 6;
    public const double ArrowDownX = -27;
    public const double ArrowDownY = 179;
    public const int MaxRows = 5;
    public const int FontSize = 18;
    public const bool BodyBold = false;
    public const bool EntryBold = true;
    public const uint Ink = 0xFFFFFF;
    public const uint SelectedInk = 0x000000;

    public static readonly string[] MenuModeIds =
        ["barter_menu", "container_menu", "workbench_menu", "lockpick_menu", "main_menu", "pause_menu", "special_menu", "terminal_menu", "workshop_build_menu"];

    public static readonly string[] Required = [Menu, BackRect, BackBlack, Body, List, ListBorder, ScrollUp, ScrollDown];

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(EntryTemplate, EntrySymbol, null, 0, WithText: true);
    }

    public static double Height(MessageBoxEntry entry) =>
        entry.Lines > 1
            ? entry.TextHeight + 2 * EntryTextY + MultiLinePad
            : Math.Max(RowHeight, EntryTextY + entry.TextHeight + 2 * Gutter);

    public static int Shown(IReadOnlyList<MessageBoxEntry> entries, int first)
    {
        double sum = 0;
        var count = 0;
        for (var i = first; i < entries.Count && count < MaxRows; i++)
        {
            sum += Height(entries[i]);
            if (sum > ListHeight)
                break;
            sum += Spacing;
            count++;
        }
        return Math.Max(count, first < entries.Count ? 1 : 0);
    }

    public static int MaxFirst(IReadOnlyList<MessageBoxEntry> entries)
    {
        for (var first = 0; first < entries.Count; first++)
        {
            if (first + Shown(entries, first) >= entries.Count)
                return first;
        }
        return 0;
    }

    public static int Scroll(IReadOnlyList<MessageBoxEntry> entries, int first, int notches) =>
        Math.Clamp(first + notches, 0, MaxFirst(entries));

    public static int Follow(IReadOnlyList<MessageBoxEntry> entries, int first, int selected)
    {
        if (entries.Count == 0)
            return 0;
        var target = Math.Clamp(selected, 0, entries.Count - 1);
        var start = Math.Clamp(first, 0, MaxFirst(entries));
        if (target < start)
            start = target;
        while (start < target && target >= start + Shown(entries, start))
            start++;
        return Math.Clamp(start, 0, MaxFirst(entries));
    }

    public static MessageBoxLayout Layout(double bodyHeight, IReadOnlyList<MessageBoxEntry> entries, int first)
    {
        var start = Math.Clamp(first, 0, MaxFirst(entries));
        var rows = new List<MessageBoxRow>();
        double y = 0;
        double widest = 0;
        for (var i = start; i < start + Shown(entries, start); i++)
        {
            var height = Height(entries[i]);
            rows.Add(new MessageBoxRow(i, y, height));
            y += height + Spacing;
            widest = Math.Max(widest, entries[i].FirstWidth);
        }
        var listY = bodyHeight > 0 ? BodyY + Gutter + bodyHeight + ListGap : ListY0;
        var back = listY + y + BackBuffer;
        var width = widest + BorderPad;
        return new MessageBoxLayout((BackDesign - back) / 2, back, listY, BorderCenter - width / 2, width, rows, start, start > 0, start < MaxFirst(entries));
    }

    public static bool FitsOnStage(MessageBoxLayout layout) => layout.BackHeight <= MaxBackHeight;

    public static bool FitsOnStage(double bodyHeight, IReadOnlyList<MessageBoxEntry> entries)
    {
        var maxFirst = MaxFirst(entries);
        for (var first = 0; first <= maxFirst; first++)
        {
            if (!FitsOnStage(Layout(bodyHeight, entries, first)))
                return false;
        }
        return true;
    }

    public static int Hit(MessageBoxLayout layout, double x, double y)
    {
        if (x < MenuX + ListX || x >= MenuX + ListX + EntryWidth)
            return -1;
        var top = MenuY + layout.Shift + layout.ListY;
        foreach (var row in layout.Rows)
        {
            if (y >= top + row.Y && y < top + row.Y + row.Height)
                return row.Index;
        }
        return -1;
    }

    public static int ArrowStep(MessageBoxLayout layout, double x, double y)
    {
        var left = MenuX + ListX;
        var top = MenuY + layout.Shift + layout.ListY;
        if (layout.MoreAbove && InArrow(x, y, left + ArrowUpX, top + ArrowUpY - ArrowOverhang))
            return -1;
        if (layout.MoreBelow && InArrow(x, y, left + ArrowDownX, top + ArrowDownY - (ArrowHeight - ArrowOverhang)))
            return 1;
        return 0;
    }

    private static bool InArrow(double x, double y, double left, double top) =>
        x >= left && x < left + ArrowWidth && y >= top && y < top + ArrowHeight;

    public static SwfBindings Build(MessageBoxLayout layout, string body, IReadOnlyList<MessageBoxEntry> entries, int selected, bool menuMode)
    {
        var b = new SwfBindings();
        b.Text[Body] = body;
        b.Hide.Add(ListBorder);
        b.Place[Menu] = new SwfPlace(1, 0, layout.Shift);
        b.Place[List] = new SwfPlace(1, 0, layout.ListY - ListY0);
        b.ScaleY[BackRect] = layout.BackHeight / BackDesign;
        if (menuMode)
            b.ScaleY[BackBlack] = layout.BackHeight / BackDesign;
        else
            b.Hide.Add(BackBlack);
        if (!layout.MoreAbove)
            b.Hide.Add(ScrollUp);
        if (!layout.MoreBelow)
            b.Hide.Add(ScrollDown);
        foreach (var row in layout.Rows)
        {
            var entry = entries[row.Index];
            var chosen = row.Index == selected;
            var sets = new Dictionary<string, SwfCloneSet>
            {
                [EntryText] = new(Text: entry.Text, Rgb: chosen ? SelectedInk : Ink, Wrap: true, LinePitch: entry.Lines > 1 ? entry.TextHeight / entry.Lines : null),
                [EntryBorder] = new(Alpha: chosen ? 1 : 0, Width: layout.BorderWidth, Height: row.Height, X: layout.BorderX),
            };
            b.Sprites.Add(new SwfSprite(EntryTemplate, List, 0, row.Y, 1, Overrides: sets));
        }
        return b;
    }
}
