#if TOOLS
using Godot;

namespace OpenCommonwealth.Editor;

// A table that draws only the rows in view, so a record type with hundreds of thousands of records scrolls as
// smoothly as one with fifty. Godot's Tree creates an item per row, which takes seconds and memory at that size.
public partial class VirtualRecordList : Control
{
    private readonly VScrollBar _scroll = new();
    private IReadOnlyList<string> _columns = [];
    private Func<int, int, string> _cell = (_, _) => "";
    private int _count;

    public event Action<int>? RowSelected;

    public int Selected { get; private set; } = -1;

    public VirtualRecordList()
    {
        FocusMode = FocusModeEnum.All;
        ClipContents = true;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.ValueChanged += _ => QueueRedraw();
        AddChild(_scroll);
    }

    private Font TableFont => GetThemeFont("font", "Tree");

    private int FontSize => GetThemeFontSize("font_size", "Tree");

    private double RowHeight => TableFont.GetHeight(FontSize) + EditorUx.Px(6);

    private int VisibleRows => Math.Max(1, (int)((Size.Y - RowHeight) / RowHeight));

    private int First => (int)_scroll.Value;

    public void SetRows(IReadOnlyList<string> columns, int count, Func<int, int, string> cell)
    {
        _columns = columns;
        _count = count;
        _cell = cell;
        if (Selected >= count) Selected = -1;
        UpdateScroll();
        QueueRedraw();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized) UpdateScroll();
    }

    private void UpdateScroll()
    {
        var width = _scroll.GetCombinedMinimumSize().X;
        _scroll.Position = new Vector2(Size.X - width, RowHeight);
        _scroll.Size = new Vector2(width, Math.Max(0, Size.Y - RowHeight));
        _scroll.MaxValue = _count;
        _scroll.Page = VisibleRows;
        _scroll.Visible = _count > VisibleRows;
        _scroll.Value = Math.Clamp(_scroll.Value, 0, Math.Max(0, _count - VisibleRows));
    }

    private double ColumnWidth => (Size.X - (_scroll.Visible ? _scroll.Size.X : 0)) / Math.Max(1, _columns.Count);

    public override void _Draw()
    {
        var font = TableFont;
        var size = FontSize;
        var height = RowHeight;
        var width = ColumnWidth;
        var color = GetThemeColor("font_color", "Tree");
        var ascent = font.GetAscent(size) + EditorUx.Px(3);
        DrawRect(new Rect2(0, 0, Size.X, height), EditorUx.Card);
        for (var c = 0; c < _columns.Count; c++)
            DrawString(font, new Vector2(c * width + EditorUx.Px(6), ascent), _columns[c], HorizontalAlignment.Left, (float)(width - EditorUx.Px(12)), size, EditorUx.TextMeta);
        var last = Math.Min(_count, First + VisibleRows + 1);
        for (var row = First; row < last; row++)
        {
            var y = height * (row - First + 1);
            if (row == Selected) DrawRect(new Rect2(0, y, Size.X, height), EditorUx.AccentPressed);
            for (var c = 0; c < _columns.Count; c++)
                DrawString(font, new Vector2(c * width + EditorUx.Px(6), y + ascent), _cell(row, c), HorizontalAlignment.Left, (float)(width - EditorUx.Px(12)), size, color);
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        switch (input)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }:
                _scroll.Value -= 3;
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }:
                _scroll.Value += 3;
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click when click.Position.Y > RowHeight:
                var row = First + (int)((click.Position.Y - RowHeight) / RowHeight);
                if (row >= _count) return;
                Select(row);
                break;
            case InputEventKey { Pressed: true, Keycode: Key.Down }:
                Select(Math.Min(_count - 1, Selected + 1));
                break;
            case InputEventKey { Pressed: true, Keycode: Key.Up }:
                Select(Math.Max(0, Selected - 1));
                break;
            default:
                return;
        }
        AcceptEvent();
    }

    private void Select(int row)
    {
        if (row < 0) return;
        Selected = row;
        RowSelected?.Invoke(row);
        if (row < First) _scroll.Value = row;
        else if (row >= First + VisibleRows) _scroll.Value = row - VisibleRows + 1;
        QueueRedraw();
    }
}
#endif
