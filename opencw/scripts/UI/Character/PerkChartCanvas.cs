using Godot;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.UI.PipBoy;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.UI.Character;

public partial class PerkChartCanvas : Control
{
    private const float Pad = 6f;
    private const float DetailFraction = 0.38f;
    private const float PipRadius = 6f;

    private static readonly Color CellFill = new(0.07f, 0.13f, 0.1f, 1f);
    private static readonly Color DetailFill = new(0.02f, 0.05f, 0.04f, 0.92f);

    private readonly PerkChartController _chart;
    private readonly List<(Rect2 Rect, string Id)> _cells = new();
    private int _firstRow;

    public PerkChartCanvas(PerkChartController chart)
    {
        _chart = chart;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        ClipContents = true;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        CustomMinimumSize = new Vector2(480, 260);
    }

    public PerkChartCanvas()
        : this(new PerkChartController())
    {
    }

    public override void _EnterTree() => _chart.Changed += Redraw;

    public override void _ExitTree() => _chart.Changed -= Redraw;

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } click)
            return;
        switch (click.ButtonIndex)
        {
            case MouseButton.WheelUp:
                _chart.Handle(MenuInputAction.Up);
                AcceptEvent();
                break;
            case MouseButton.WheelDown:
                _chart.Handle(MenuInputAction.Down);
                AcceptEvent();
                break;
            case MouseButton.Left:
                foreach (var (rect, id) in _cells)
                {
                    if (!rect.HasPoint(click.Position))
                        continue;
                    if (_chart.SelectedId == id)
                        _chart.Handle(MenuInputAction.Accept);
                    else
                        _chart.Select(id);
                    AcceptEvent();
                    break;
                }
                break;
        }
    }

    public override void _Draw()
    {
        var size = Size;
        _cells.Clear();
        DrawRect(new Rect2(Vector2.Zero, size), PipBoyStyle.PanelFill);
        var detailWidth = Math.Max(200f, (float)size.X * DetailFraction);
        var chartWidth = (float)size.X - detailWidth - Pad;
        DrawChart(new Rect2(0f, 0f, chartWidth, size.Y));
        DrawDetail(new Rect2(chartWidth + Pad, 0f, detailWidth, size.Y));
    }

    private void Redraw()
    {
        if (IsInstanceValid(this))
            QueueRedraw();
    }

    private void DrawChart(Rect2 area)
    {
        var font = GetThemeDefaultFont();
        var fontSize = GetThemeDefaultFontSize();
        var columns = _chart.Columns;
        if (columns.Count == 0)
        {
            DrawFitted(font, fontSize, _chart.EmptyMessage ?? string.Empty, area.Position + new Vector2(Pad, Pad), (float)area.Size.X - 2f * Pad, PipBoyStyle.Muted);
            return;
        }
        var cellHeight = font.GetHeight(fontSize) + 2f * Pad;
        var headerHeight = cellHeight;
        var visibleRows = Math.Max(1, (int)(((float)area.Size.Y - headerHeight) / cellHeight));
        var columnWidth = (float)area.Size.X / columns.Count;
        KeepSelectionInView(visibleRows);
        for (var c = 0; c < columns.Count; c++)
        {
            var column = columns[c];
            var left = (float)area.Position.X + columnWidth * c;
            var head = new Rect2(left, 0f, columnWidth - 2f, headerHeight - 2f);
            DrawRect(head, PipBoyStyle.PanelBorder with { A = 0.35f });
            var title = column.Value is { } value ? column.Title + " " + value.ToString(CultureInfo.InvariantCulture) : column.Title;
            DrawFitted(font, fontSize, title, head.Position + new Vector2(Pad, Pad), columnWidth - 2f - 2f * Pad, PipBoyStyle.Accent);
            var last = Math.Min(column.Rows.Count, _firstRow + visibleRows);
            for (var r = _firstRow; r < last; r++)
                DrawCell(font, fontSize, column.Rows[r], new Rect2(left, headerHeight + (r - _firstRow) * cellHeight, columnWidth - 2f, cellHeight - 2f));
            if (column.Rows.Count > last)
                DrawString(font, new Vector2(left + columnWidth - 16f, area.Position.Y + area.Size.Y - 4f), "v", HorizontalAlignment.Left, -1f, fontSize, PipBoyStyle.Muted);
        }
    }

    private void KeepSelectionInView(int visibleRows)
    {
        var maxRows = 0;
        var selectedRow = -1;
        foreach (var column in _chart.Columns)
        {
            maxRows = Math.Max(maxRows, column.Rows.Count);
            for (var r = 0; r < column.Rows.Count; r++)
            {
                if (column.Rows[r].Id == _chart.SelectedId)
                    selectedRow = r;
            }
        }
        if (selectedRow >= 0)
        {
            if (selectedRow < _firstRow)
                _firstRow = selectedRow;
            else if (selectedRow >= _firstRow + visibleRows)
                _firstRow = selectedRow - visibleRows + 1;
        }
        _firstRow = Math.Clamp(_firstRow, 0, Math.Max(0, maxRows - visibleRows));
    }

    private void DrawCell(Font font, int fontSize, PerkChartEntry entry, Rect2 rect)
    {
        var selected = entry.Id == _chart.SelectedId;
        DrawRect(rect, selected ? PipBoyStyle.Accent with { A = 0.3f } : CellFill);
        DrawRect(rect, selected ? PipBoyStyle.Accent : PipBoyStyle.PanelBorder, false, selected ? 2f : 1f);
        var color = entry.CurrentRank >= entry.MaxRank ? PipBoyStyle.Accent : entry.Available ? PipBoyStyle.Text : PipBoyStyle.Muted;
        var right = _chart.IsNew(entry.Id) ? "NEW" : PerkChartController.RankText(entry) ?? string.Empty;
        var rightWidth = right.Length == 0 ? 0f : (float)font.GetStringSize(right, HorizontalAlignment.Left, -1f, fontSize).X + Pad;
        DrawFitted(font, fontSize, entry.Name, rect.Position + new Vector2(Pad, Pad), (float)rect.Size.X - 2f * Pad - rightWidth, color);
        if (right.Length > 0)
            DrawString(font, rect.Position + new Vector2(rect.Size.X - rightWidth, Pad + font.GetAscent(fontSize)), right,
                       HorizontalAlignment.Left, -1f, fontSize, PipBoyStyle.Muted);
        _cells.Add((rect, entry.Id));
    }

    private void DrawDetail(Rect2 area)
    {
        DrawRect(area, DetailFill);
        DrawRect(area, PipBoyStyle.PanelBorder, false, 1f);
        if (_chart.Selected is not { } entry)
            return;
        var font = GetThemeDefaultFont();
        var fontSize = GetThemeDefaultFontSize();
        var x = (float)area.Position.X + Pad;
        var width = (float)area.Size.X - 2f * Pad;
        var y = (float)area.Position.Y + Pad;
        y = DrawLine(font, fontSize, _chart.DetailName, x, y, width, PipBoyStyle.Accent);
        var status = PerkChartController.Badge(entry) + (PerkChartController.RankText(entry) is { } rank ? "  " + rank : string.Empty);
        y = DrawLine(font, fontSize, status, x, y, width, PipBoyStyle.Muted);
        y = DrawPips(x, y);
        if (_chart.ViewingLine is { } viewing)
            y = DrawLine(font, fontSize, viewing, x, y, width, PipBoyStyle.Muted);
        y = DrawWrapped(font, fontSize, _chart.DetailDescription, x, y, width, PipBoyStyle.Text);
        var requirementColor = _chart.IsConfirming ? PipBoyStyle.Accent : PipBoyStyle.Bad;
        foreach (var line in _chart.RequirementLines)
            y = DrawWrapped(font, fontSize, line, x, y, width, requirementColor);
        if (_chart.IsAwaitingModel)
            y = DrawLine(font, fontSize, "Waiting for the game", x, y, width, PipBoyStyle.Muted);
        if (_chart.ErrorLine.Length > 0)
            DrawLine(font, fontSize, _chart.ErrorLine, x, y, width, PipBoyStyle.Bad);
    }

    private float DrawPips(float x, float y)
    {
        var pips = _chart.Pips;
        if (pips.Count == 0)
            return y;
        for (var i = 0; i < pips.Count; i++)
        {
            var centre = new Vector2(x + PipRadius + i * (PipRadius * 2f + 4f), y + PipRadius);
            switch (pips[i])
            {
                case PipState.Filled:
                    DrawCircle(centre, PipRadius, PipBoyStyle.Accent);
                    break;
                case PipState.Outlined:
                    DrawArc(centre, PipRadius, 0f, Mathf.Tau, 20, PipBoyStyle.Accent, 2f);
                    break;
                default:
                    DrawArc(centre, PipRadius, 0f, Mathf.Tau, 20, PipBoyStyle.Muted with { A = 0.5f }, 1f);
                    break;
            }
        }
        return y + PipRadius * 2f + Pad;
    }

    private float DrawLine(Font font, int fontSize, string text, float x, float y, float width, Color color)
    {
        DrawFitted(font, fontSize, text, new Vector2(x, y), width, color);
        return (float)(y + font.GetHeight(fontSize) + 2f);
    }

    private float DrawWrapped(Font font, int fontSize, string text, float x, float y, float width, Color color)
    {
        if (text.Length == 0)
            return y;
        DrawMultilineString(font, new Vector2(x, y + font.GetAscent(fontSize)), text, HorizontalAlignment.Left, width, fontSize, -1, color);
        return y + (float)font.GetMultilineStringSize(text, HorizontalAlignment.Left, width, fontSize).Y + Pad;
    }

    private void DrawFitted(Font font, int fontSize, string text, Vector2 topLeft, float maxWidth, Color color)
    {
        var fitted = TextFit.Fit(text, maxWidth, s => (double)font.GetStringSize(s, HorizontalAlignment.Left, -1f, fontSize).X);
        var textSize = Math.Max(8, (int)Math.Round(fontSize * fitted.Scale));
        DrawString(font, topLeft + new Vector2(0f, font.GetAscent(textSize)), fitted.Text, HorizontalAlignment.Left, -1f, textSize, color);
    }
}
