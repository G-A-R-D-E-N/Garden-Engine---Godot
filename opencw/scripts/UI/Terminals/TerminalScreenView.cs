using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Terminals;
using System;
using System.Linq;

namespace OpenCommonwealth.UI.Terminals;

internal sealed class TerminalScreenView
{
    public const int Columns = 80;
    public const int Rows = 30;
    private const float FillWidth = 0.94f;
    private const float FillHeight = 0.86f;
    private const float PaperShade = 0.055f;
    private const float DimShade = 0.5f;
    private const double BlinkSeconds = 0.5;

    private static readonly string[] Glyphs = Enumerable.Range(0, 128).Select(code => ((char)code).ToString()).ToArray();
    private static Font? _sharedFont;

    private readonly Control _host;
    private readonly TerminalFlowModel _flow;
    private readonly Func<HudColor> _tint;
    private readonly Font _font = _sharedFont ??= new SystemFont { FontNames = new[] { "Consolas", "Cascadia Mono", "Courier New", "monospace" } };
    private readonly Control _entries;
    private readonly ColorRect _crt;
    private readonly TerminalScreen _screen = new(Columns, Rows);
    private Vector2 _laidOut = new(-1, -1);
    private Vector2 _origin;
    private Vector2 _cell = new(1, 1);
    private int _fontSize = 16;
    private double _ascent;
    private double _clock;
    private bool _cursorOn = true;
    private bool _dirty = true;

    public TerminalScreenView(Control host, TerminalFlowModel flow, Func<HudColor> tint)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _flow = flow ?? throw new ArgumentNullException(nameof(flow));
        _tint = tint ?? throw new ArgumentNullException(nameof(tint));
        var column = Layer("Column", host);
        var menu = Layer("Menu", column);
        _entries = Layer("Entries", menu);
        _crt = CrtScreen.Create();
        host.AddChild(_crt);
    }

    public TerminalBoot Boot { get; } = new();

    public TerminalScreen Screen => _screen;

    public void Invalidate() => _dirty = true;

    public void Tick(double delta)
    {
        _clock += delta;
        bool cursorOn = (int)(_clock / BlinkSeconds) % 2 == 0;
        if (cursorOn != _cursorOn)
        {
            _cursorOn = cursorOn;
            _dirty = true;
        }
        if (_host.Size != _laidOut || _crt.Visible != CrtScreen.Enabled)
            Layout();
        if (!_dirty)
            return;
        _dirty = false;
        _screen.Compose(_flow, Boot, _cursorOn);
        PlaceEntries();
        _host.QueueRedraw();
    }

    public void Scroll(int lines)
    {
        _screen.ScrollBy(lines);
        _dirty = true;
    }

    public (int Column, int Row) CellAt(Vector2 point)
    {
        Vector2 at = CrtScreen.Warp(point, _host.Size) - _origin;
        return (Mathf.FloorToInt(at.X / _cell.X), Mathf.FloorToInt(at.Y / _cell.Y));
    }

    public void Draw()
    {
        HudColor tint = _tint();
        var ink = new Color((float)tint.R, (float)tint.G, (float)tint.B);
        var paper = new Color(ink.R * PaperShade, ink.G * PaperShade, ink.B * PaperShade, 1f);
        var dim = new Color(ink.R * DimShade, ink.G * DimShade, ink.B * DimShade, 1f);
        _host.DrawRect(new Rect2(Vector2.Zero, _host.Size), paper);
        for (int row = 0; row < Rows; row++)
        {
            for (int column = 0; column < Columns; column++)
            {
                TerminalCell cell = _screen[column, row];
                var at = new Vector2(_origin.X + column * _cell.X, _origin.Y + row * _cell.Y);
                if (cell.Ink == TerminalInk.Inverse)
                    _host.DrawRect(new Rect2(at, _cell), ink);
                if (cell.Glyph == ' ')
                    continue;
                Color color = cell.Ink switch
                {
                    TerminalInk.Inverse => paper,
                    TerminalInk.Dim => dim,
                    _ => ink,
                };
                _host.DrawChar(_font, new Vector2(at.X, at.Y + _ascent), cell.Glyph < Glyphs.Length ? Glyphs[cell.Glyph] : cell.Glyph.ToString(), _fontSize, color);
            }
        }
    }

    private void Layout()
    {
        Vector2 size = _laidOut = _host.Size;
        const int probe = 100;
        double advance = Math.Max(1.0, _font.GetCharSize('M', probe).X);
        double height = Math.Max(1.0, _font.GetHeight(probe));
        _fontSize = Math.Max(6, (int)Math.Floor(Math.Min(size.X * FillWidth / Columns / advance, size.Y * FillHeight / Rows / height) * probe));
        _cell = new Vector2(_font.GetCharSize('M', _fontSize).X, _font.GetHeight(_fontSize));
        _ascent = _font.GetAscent(_fontSize);
        _origin = ((size - new Vector2(_cell.X * Columns, _cell.Y * Rows)) / 2f).Floor();
        CrtScreen.Fit(_crt, size, _host.GetViewportRect().Size);
        _flow.Relayout(_screen.TextColumns, _screen.PageLines);
        _dirty = true;
    }

    private void PlaceEntries()
    {
        var rows = _screen.EntryRows;
        while (_entries.GetChildCount() > rows.Count)
        {
            Node last = _entries.GetChild(_entries.GetChildCount() - 1);
            _entries.RemoveChild(last);
            last.QueueFree();
        }
        while (_entries.GetChildCount() < rows.Count)
            _entries.AddChild(new Control { MouseFilter = Control.MouseFilterEnum.Ignore });
        for (int i = 0; i < rows.Count; i++)
        {
            var rect = _entries.GetChild<Control>(i);
            rect.Position = new Vector2(_origin.X + TerminalScreen.Margin * _cell.X, _origin.Y + rows[i].Row * _cell.Y);
            rect.Size = new Vector2(_screen.TextColumns * _cell.X, rows[i].Lines * _cell.Y);
        }
    }

    private static Control Layer(string name, Control parent)
    {
        var layer = new Control { Name = name, MouseFilter = Control.MouseFilterEnum.Ignore };
        parent.AddChild(layer);
        layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        return layer;
    }
}
