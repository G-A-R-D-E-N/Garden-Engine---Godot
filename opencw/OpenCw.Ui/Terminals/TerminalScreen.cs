using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Terminals;

public enum TerminalInk : byte
{
    Normal,
    Dim,
    Inverse,
}

public readonly record struct TerminalCell(char Glyph, TerminalInk Ink);

public readonly record struct TerminalEntryRow(int Entry, int Row, int Lines);

public sealed class TerminalBoot
{
    public const string DefaultText =
        "GARDEN TERMLINK OS 2.1\nMEMORY CHECK .......... OK\nSTORAGE CHECK ......... OK\nLINK ESTABLISHED\n\nSTARTING SESSION";

    private readonly TypeWriter _typing;
    private readonly string _text;
    private readonly double _hold;
    private int _shown;
    private double _held;

    public TerminalBoot(string text = DefaultText, double charsPerSecond = 240, double hold = 0.3)
    {
        _text = text ?? string.Empty;
        _typing = new TypeWriter(charsPerSecond);
        _hold = hold;
        Done = _text.Length == 0;
    }

    public bool Done { get; private set; }

    public string Text => _text[.._shown];

    public void Tick(double seconds)
    {
        if (Done || !double.IsFinite(seconds) || seconds <= 0)
            return;
        if (_shown < _text.Length)
        {
            _shown = Math.Min(_text.Length, _shown + _typing.Advance(seconds));
            return;
        }
        _held += seconds;
        Done = _held >= _hold;
    }

    public void Skip() => Done = true;
}

public sealed class TerminalScreen
{
    public const int Margin = 2;
    public const int StatusRows = 2;
    public const int FooterRows = 2;
    public const int ReservedRows = 9;
    public const int EntryIndent = 6;
    public const string Title = "GARDEN TERMLINK";

    private readonly TerminalCell[] _cells;
    private readonly int[] _hits;
    private readonly List<(string Text, TerminalInk Ink, int Entry)> _lines = new();
    private readonly List<TerminalEntryRow> _entryRows = new();
    private string _viewKey = string.Empty;
    private int _selectionKey = -2;
    private bool _pinned;

    public TerminalScreen(int columns, int rows)
    {
        Columns = Math.Max(columns, 40);
        Rows = Math.Max(rows, 12);
        _cells = new TerminalCell[Columns * Rows];
        _hits = new int[Columns * Rows];
        Clear();
    }

    public int Columns { get; }

    public int Rows { get; }

    public int TextColumns => Columns - Margin * 2;

    public int ViewRows => Rows - StatusRows - FooterRows;

    public int PageLines => Math.Max(4, ViewRows - ReservedRows);

    public int Scroll { get; private set; }

    public int ContentRows { get; private set; }

    public bool HackShown { get; private set; }

    public IReadOnlyList<TerminalEntryRow> EntryRows => _entryRows;

    public TerminalCell this[int column, int row] => _cells[row * Columns + column];

    public int EntryAt(int column, int row) => HackShown ? -1 : HitAt(column, row);

    public int HackCellAt(int column, int row) => HackShown ? HitAt(column, row) : -1;

    public string RowText(int row) =>
        string.Create(Columns, (this, row), static (span, state) =>
        {
            for (int i = 0; i < span.Length; i++)
                span[i] = state.Item1[i, state.row].Glyph;
        }).TrimEnd();

    public void ScrollBy(int lines)
    {
        _pinned = true;
        Scroll = Math.Clamp(Scroll + lines, 0, Math.Max(0, ContentRows - ViewRows));
    }

    public void Compose(TerminalFlowModel flow, TerminalBoot? boot = null, bool cursorOn = true)
    {
        ArgumentNullException.ThrowIfNull(flow);
        Clear();
        _entryRows.Clear();
        HackShown = false;
        string mode;
        string detail = string.Empty;
        if (boot is { Done: false })
        {
            mode = "BOOT";
            Block(boot.Text, cursorOn);
        }
        else if (flow.Phase == TerminalFlowPhase.Login)
        {
            mode = "LOGIN";
            Block(flow.LoginText, cursorOn);
        }
        else if (flow.Phase == TerminalFlowPhase.Hacking && flow.Hack is { } hack)
        {
            mode = "SECURITY";
            HackShown = true;
            ComposeHack(hack, cursorOn);
        }
        else if (flow.Phase == TerminalFlowPhase.Menu && flow.Menu is { } menu)
        {
            mode = menu.IsBusy ? "WORKING" : "READY";
            detail = ComposeMenu(menu, cursorOn);
        }
        else
            mode = "OFFLINE";
        Put(0, 0, new string(' ', Columns), TerminalInk.Inverse);
        Put(1, 0, Title + "  " + mode, TerminalInk.Inverse);
        Put(Columns - 1 - detail.Length, 0, detail, TerminalInk.Inverse);
        Put(0, 1, new string('-', Columns), TerminalInk.Dim);
    }

    private string ComposeMenu(TerminalMenuModel menu, bool cursorOn)
    {
        _lines.Clear();
        Wrap(menu.Header, TerminalInk.Normal);
        Wrap(menu.Welcome, TerminalInk.Normal);
        if (_lines.Count > 0)
            _lines.Add((string.Empty, TerminalInk.Normal, -1));
        int before = _lines.Count;
        Wrap(menu.Body, TerminalInk.Normal);
        int follow = menu.IsTyping ? _lines.Count - 1 : -1;
        if (_lines.Count > before)
            _lines.Add((string.Empty, TerminalInk.Normal, -1));
        int first = menu.ScrollTop;
        int end = Math.Min(menu.Entries.Count, first + menu.VisibleRows);
        if (first > 0)
            _lines.Add(("    ...", TerminalInk.Dim, -1));
        var starts = new List<(int Entry, int Line)>();
        for (int i = first; i < end; i++)
        {
            bool selected = i == menu.SelectedIndex;
            starts.Add((i, _lines.Count));
            if (selected)
                follow = _lines.Count;
            string number = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(2);
            Wrap((selected ? "> " : "  ") + number + ". " + menu.EntryText(i),
                selected ? TerminalInk.Inverse : menu.IsEntryAvailable(i) ? TerminalInk.Normal : TerminalInk.Dim, i);
        }
        if (end < menu.Entries.Count)
            _lines.Add(("    ...", TerminalInk.Dim, -1));

        string viewKey = menu.NodeId + "/" + menu.Page + "/" + menu.IsShowingText;
        if (viewKey != _viewKey)
        {
            _viewKey = viewKey;
            Scroll = 0;
            _pinned = false;
        }
        if (menu.SelectedIndex != _selectionKey)
        {
            _selectionKey = menu.SelectedIndex;
            _pinned = false;
        }
        ContentRows = _lines.Count;
        if (!_pinned && follow >= 0)
        {
            if (follow < Scroll)
                Scroll = follow;
            else if (follow >= Scroll + ViewRows)
                Scroll = follow - ViewRows + 1;
        }
        Scroll = Math.Clamp(Scroll, 0, Math.Max(0, ContentRows - ViewRows));

        for (int row = 0; row < ViewRows && Scroll + row < _lines.Count; row++)
        {
            var (text, ink, entry) = _lines[Scroll + row];
            if (entry >= 0)
                Put(Margin, StatusRows + row, text.PadRight(TextColumns), ink, entry + 1);
            else
                Put(Margin, StatusRows + row, text, ink);
        }
        for (int i = 0; i < starts.Count; i++)
        {
            int next = i + 1 < starts.Count ? starts[i + 1].Line : starts[i].Line + CountFor(starts[i].Entry, starts[i].Line);
            _entryRows.Add(new TerminalEntryRow(starts[i].Entry, StatusRows + starts[i].Line - Scroll, next - starts[i].Line));
        }
        Prompt(menu.Prompt, cursorOn);

        string detail = menu.PageCount > 1 ? "PAGE " + (menu.Page + 1) + "/" + menu.PageCount : string.Empty;
        if (ContentRows > ViewRows)
            detail = (detail.Length > 0 ? detail + "  " : string.Empty) + "LINE " + (Scroll + 1) + "-" + Math.Min(ContentRows, Scroll + ViewRows) + "/" + ContentRows;
        return detail;
    }

    private int CountFor(int entry, int line)
    {
        int count = 0;
        while (line + count < _lines.Count && _lines[line + count].Entry == entry)
            count++;
        return count;
    }

    private void ComposeHack(HackingMenuModel hack, bool cursorOn)
    {
        HackingGeometry geometry = hack.Geometry;
        int top = StatusRows + 2;
        string banner = hack.Phase switch
        {
            HackingPhase.Accepted => hack.Options.Strings.Granted,
            HackingPhase.LockedOut => hack.Options.Strings.LockedOut,
            _ => string.Empty,
        };
        Put(Margin, StatusRows, hack.AttemptsText, TerminalInk.Normal);
        for (int i = 0; i < hack.AttemptsRemaining; i++)
            Put(Margin + hack.AttemptsText.Length + 2 + i * 2, StatusRows, " ", TerminalInk.Inverse);
        if (banner.Length > 0)
            Put(Columns - Margin - banner.Length - 2, StatusRows, " " + banner + " ", TerminalInk.Inverse);

        HackingHit? highlight = hack.Highlight;
        int typed = hack.Phase == HackingPhase.Typing ? hack.BoardTyped : int.MaxValue;
        for (int line = 0; line < geometry.RowsPerColumn && top + line < Rows - 1; line++)
        {
            for (int x = 0; x < geometry.LineChars; x++)
            {
                if (line * (geometry.LineChars + 1) + x >= typed)
                    continue;
                int cell = geometry.CellAtDisplay(line, x);
                if (cell >= 0)
                {
                    bool lit = highlight is { } hit && hit.Contains(cell);
                    Set(Margin + x, top + line, hack.CellAt(cell), lit ? TerminalInk.Inverse : TerminalInk.Normal, cell + 1);
                    continue;
                }
                int within = x % geometry.ColumnChars;
                if (within >= HackingGeometry.AddressChars)
                    continue;
                string address = HackingGeometry.Address(x / geometry.ColumnChars * geometry.CellsPerColumn + line * geometry.CellsPerRow);
                Set(Margin + x, top + line, address[within], TerminalInk.Dim, 0);
            }
        }

        int logColumn = Margin + geometry.LineChars + 3;
        int promptRow = Math.Min(Rows - 2, top + geometry.RowsPerColumn - 1);
        int room = promptRow - top;
        int skip = Math.Max(0, hack.Log.Count - room);
        for (int i = skip; i < hack.Log.Count; i++)
            Put(logColumn, promptRow - (hack.Log.Count - i), hack.Log[i], TerminalInk.Normal);
        Put(logColumn, promptRow, "> " + hack.Prompt, TerminalInk.Normal);
        if (cursorOn)
            Put(logColumn + 2 + hack.Prompt.Length, promptRow, " ", TerminalInk.Inverse);
    }

    private void Block(string text, bool cursorOn)
    {
        _lines.Clear();
        Wrap(text, TerminalInk.Normal);
        int skip = Math.Max(0, _lines.Count - ViewRows);
        for (int i = skip; i < _lines.Count; i++)
            Put(Margin, StatusRows + 1 + i - skip, _lines[i].Text, TerminalInk.Normal);
        if (!cursorOn)
            return;
        int last = Math.Max(0, _lines.Count - 1 - skip);
        int at = _lines.Count == 0 ? 0 : _lines[^1].Text.Length;
        Put(Margin + at, StatusRows + 1 + last, " ", TerminalInk.Inverse);
    }

    private void Prompt(string text, bool cursorOn)
    {
        int row = Rows - FooterRows;
        string shown = text.Length > TextColumns - 3 ? text[..(TextColumns - 3)] : text;
        Put(Margin, row, "> " + shown, TerminalInk.Normal);
        if (cursorOn)
            Put(Margin + 2 + shown.Length, row, " ", TerminalInk.Inverse);
    }

    private void Wrap(string text, TerminalInk ink, int entry = -1)
    {
        if (string.IsNullOrEmpty(text))
            return;
        int width = TextColumns;
        foreach (string paragraph in text.Replace("\r", string.Empty).Split('\n'))
        {
            string rest = paragraph;
            int indent = 0;
            while (rest.Length > width)
            {
                int cut = rest.LastIndexOf(' ', width);
                if (cut <= indent)
                    cut = width;
                _lines.Add((rest[..cut], ink, entry));
                indent = entry >= 0 ? EntryIndent : 0;
                rest = new string(' ', indent) + rest[cut..].TrimStart(' ');
            }
            _lines.Add((rest, ink, entry));
        }
    }

    private int HitAt(int column, int row) =>
        column < 0 || column >= Columns || row < 0 || row >= Rows ? -1 : _hits[row * Columns + column] - 1;

    private void Put(int column, int row, string text, TerminalInk ink, int hit = 0)
    {
        for (int i = 0; i < text.Length; i++)
            Set(column + i, row, text[i], ink, hit);
    }

    private void Set(int column, int row, char glyph, TerminalInk ink, int hit)
    {
        if (column < 0 || column >= Columns || row < 0 || row >= Rows)
            return;
        _cells[row * Columns + column] = new TerminalCell(glyph < ' ' ? ' ' : glyph, ink);
        _hits[row * Columns + column] = hit;
    }

    private void Clear()
    {
        Array.Fill(_cells, new TerminalCell(' ', TerminalInk.Normal));
        Array.Clear(_hits);
    }
}
