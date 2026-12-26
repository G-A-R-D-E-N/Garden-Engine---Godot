using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Terminals;

public sealed class TerminalMenuModel
{
    private const int FirstEntrySegment = 3;

    private static readonly IReadOnlyDictionary<MenuInputAction, Action<TerminalMenuModel>> InputCommands =
        new Dictionary<MenuInputAction, Action<TerminalMenuModel>>
        {
            [MenuInputAction.Up] = menu => menu.Move(-1),
            [MenuInputAction.Down] = menu => menu.Move(1),
            [MenuInputAction.Left] = menu => menu.ShowPage(menu._nav.Page - 1),
            [MenuInputAction.PageUp] = menu => menu.ShowPage(menu._nav.Page - 1),
            [MenuInputAction.Right] = menu => menu.ShowPage(menu._nav.Page + 1),
            [MenuInputAction.PageDown] = menu => menu.ShowPage(menu._nav.Page + 1),
            [MenuInputAction.Accept] = menu => menu.AcceptReady(),
            [MenuInputAction.Back] = menu => menu.BackReady(),
        };

    private static readonly IReadOnlyDictionary<TerminalEntryKind, Action<TerminalMenuModel, TerminalEntry>> EntryCommands =
        new Dictionary<TerminalEntryKind, Action<TerminalMenuModel, TerminalEntry>>
        {
            [TerminalEntryKind.Submenu] = (menu, entry) => menu.EnterSubmenu(entry),
            [TerminalEntryKind.ReturnToTop] = (menu, _) => menu.ReturnToTop(),
            [TerminalEntryKind.Text] = (menu, entry) => menu.ShowText(entry.PageText ?? string.Empty),
            [TerminalEntryKind.Image] = (menu, entry) => menu.ShowImage(entry),
        };

    private readonly ITerminalSource _source;
    private readonly string _id;
    private readonly TerminalNavigationState _nav;
    private readonly TerminalTypingBuffer _buffer;
    private TerminalOptions _options;
    private TerminalEntry? _pending;

    public TerminalMenuModel(ITerminalSource source, string terminalId, string rootNode, TerminalOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(terminalId);
        ArgumentException.ThrowIfNullOrEmpty(rootNode);
        _source = source;
        _id = terminalId;
        _nav = new TerminalNavigationState(rootNode);
        _options = options ?? new TerminalOptions();
        _buffer = new TerminalTypingBuffer(_options.CharsPerSecond);
        Redraw();
    }

    public event Action? Changed;
    public event Action? Closed;
    public event Action<string>? SoundRequested;

    public TerminalPhase Phase { get; private set; } = TerminalPhase.Typing;
    public string TerminalId => _id;
    public string NodeId => _nav.NodeId;
    public int Depth => _nav.Depth;
    public int Page => _nav.Page;
    public int PageCount => _nav.PageCount;
    public bool IsTyping => Phase == TerminalPhase.Typing;
    public bool IsBusy => Phase == TerminalPhase.Busy;
    public bool IsShowingText => _nav.IsShowingText;
    public string? ActiveImagePath { get; private set; }
    public bool EntriesVisible => _nav.EntriesVisible(Phase);
    public IReadOnlyList<TerminalEntry> Entries => _nav.Entries(Phase);
    public int SelectedIndex => _nav.SelectedIndex(Phase);
    public int ScrollTop => _nav.ScrollTop;
    public int VisibleRows => _options.VisibleRows;
    public string Header => _buffer.Reveal(0);
    public string Welcome => _buffer.Reveal(1);
    public string Body => _buffer.Reveal(2);

    public string EntryText(int index) => index >= 0 && index < Entries.Count ? _buffer.Reveal(FirstEntrySegment + index) : string.Empty;
    public bool IsEntryAvailable(int index) => index >= 0 && index < Entries.Count && TerminalNavigationState.BlockReason(Entries[index], _options) is null;

    public string Prompt
    {
        get
        {
            if (Phase == TerminalPhase.Busy)
                return _buffer.BusyPrompt(_pending?.Response);
            if (Phase != TerminalPhase.Closed && EntriesVisible && _nav.EntryAt(_nav.Cursor) is { } entry
                && TerminalNavigationState.BlockReason(entry, _options) is { } reason)
                return reason;
            return string.Empty;
        }
    }

    public IReadOnlyList<MenuHint> Hints => _nav.BuildHints();

    public void Tick(double seconds)
    {
        if (Phase == TerminalPhase.Closed || !double.IsFinite(seconds) || seconds <= 0)
            return;
        if (!_source.IsValid(_id))
        {
            Close();
            return;
        }
        if (Phase == TerminalPhase.Typing)
        {
            var (advanced, completed) = _buffer.AdvanceTyping(seconds, Sound);
            if (!advanced)
                return;
            if (completed)
                Phase = TerminalPhase.Ready;
            Raise();
        }
        else if (Phase == TerminalPhase.Busy)
        {
            var (advanced, ready) = _buffer.AdvanceBusy(seconds, _pending?.Response ?? string.Empty, _options.BusyMinimum, _options.BusyMaximum);
            if (ready)
                Apply();
            else if (advanced)
                Raise();
        }
    }

    public bool Handle(MenuInputAction action)
    {
        if (Phase == TerminalPhase.Closed)
            return false;
        if (!_source.IsValid(_id))
        {
            Close();
            return true;
        }
        if (Phase == TerminalPhase.Busy)
        {
            if (action == MenuInputAction.Back && Depth == 0)
                Close();
            return true;
        }
        if (Phase == TerminalPhase.Typing)
        {
            if (action is MenuInputAction.Accept or MenuInputAction.Back)
            {
                if (action == MenuInputAction.Accept)
                    Sound("type_skip");
                EndTyping();
                Raise();
            }
            return true;
        }
        if (!InputCommands.TryGetValue(action, out var command))
            return false;
        command(this);
        return true;
    }

    public void Relayout(int columns, int pageLines)
    {
        if (columns == _options.Columns && pageLines == _options.PageLines)
            return;
        _options = _options with { Columns = columns, PageLines = pageLines };
        if (Phase is TerminalPhase.Typing or TerminalPhase.Ready)
        {
            if (_nav.IsShowingText)
            {
                _nav.RepaginateText(_options);
                BeginTyping();
                Raise();
            }
            else
                Redraw();
        }
    }

    public bool Select(int index)
    {
        if (!_nav.TrySelect(index, Phase, _options.VisibleRows, out bool changed))
            return false;
        if (changed)
        {
            Sound("select_move");
            Raise();
        }
        return true;
    }

    public bool Activate(int index)
    {
        if (!Select(index) || _nav.EntryAt(index) is not { } entry)
            return false;
        if (TerminalNavigationState.BlockReason(entry, _options) is not null)
            return false;
        _nav.RememberSelection(index);
        Sound("terminal.accept");
        Sound("store_a");
        Sound("store_b");
        _source.EntryRun(_id, _nav.NodeId, entry.Id);
        if (Phase == TerminalPhase.Closed)
            return true;
        _pending = CurrentEntry(entry);
        _buffer.BeginBusy();
        Phase = TerminalPhase.Busy;
        Raise();
        return true;
    }

    public void Close()
    {
        if (Phase == TerminalPhase.Closed)
            return;
        _buffer.StopLoop(Sound);
        Phase = TerminalPhase.Closed;
        _pending = null;
        Closed?.Invoke();
        Raise();
    }

    private void AcceptReady()
    {
        if (_nav.HasNextPage)
            ShowPage(_nav.Page + 1);
        else if (_nav.IsShowingText)
        {
            Redraw();
            Raise();
        }
        else
            Activate(_nav.Cursor);
    }

    private void BackReady()
    {
        if (_nav.IsShowingText || _nav.TryPopSubmenu())
        {
            Redraw();
            Raise();
            return;
        }
        Close();
    }

    private void Apply()
    {
        TerminalEntry entry = _pending!;
        _pending = null;
        Phase = TerminalPhase.Ready;
        if (EntryCommands.TryGetValue(entry.Kind, out var command))
            command(this, entry);
        else
            Redraw();
        Raise();
    }

    private TerminalEntry CurrentEntry(TerminalEntry entry) => _source.RanEntry(_id, _nav.NodeId, entry.Id) ?? entry;

    private void EnterSubmenu(TerminalEntry entry) { ActiveImagePath = null; _nav.EnterSubmenu(entry.TargetNode!); Redraw(); }
    private void ReturnToTop() { ActiveImagePath = null; _nav.ReturnToTop(); Redraw(); }
    private void ShowText(string text) { ActiveImagePath = null; _nav.ShowText(text, _options); BeginTyping(); }
    private void ShowImage(TerminalEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.ImagePath))
        {
            ActiveImagePath = entry.ImagePath;
            _nav.ShowText(entry.PageText ?? string.Empty, _options);
            BeginTyping();
            return;
        }
        ShowText(_options.ImageText);
    }
    private void Sound(string name) => SoundRequested?.Invoke(name);
    private void Raise() => Changed?.Invoke();

    private void Redraw()
    {
        ActiveImagePath = null;
        TerminalNode? node = _source.Node(_id, _nav.NodeId);
        if (node is null)
        {
            Close();
            return;
        }
        _nav.LoadNode(node, _options);
        _buffer.SetHeaderAndWelcome(
            string.IsNullOrEmpty(node.Header) ? _options.DefaultHeader : TerminalTypingBuffer.Normalize(node.Header),
            TerminalTypingBuffer.Normalize(node.Welcome));
        BeginTyping();
    }

    private void ShowPage(int page)
    {
        if (!_nav.TrySetPage(page))
            return;
        BeginTyping();
        Raise();
    }

    private void BeginTyping()
    {
        Phase = TerminalPhase.Typing;
        if (!_buffer.BeginTyping(_nav.CurrentPage, EntriesVisible ? Entries : null, Sound))
            Phase = TerminalPhase.Ready;
    }

    private void EndTyping()
    {
        _buffer.FinishTyping(Sound);
        if (Phase == TerminalPhase.Typing)
            Phase = TerminalPhase.Ready;
    }

    private void Move(int delta)
    {
        if (!_nav.TryMove(delta, Phase, _options.VisibleRows))
            return;
        Sound("select_move");
        Raise();
    }
}
