using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Terminals;

internal sealed class TerminalNavigationState
{
    private static readonly IReadOnlyList<TerminalEntry> NoEntries = Array.Empty<TerminalEntry>();

    private readonly string _root;
    private readonly List<string> _stack = new();
    private readonly Dictionary<string, int> _memory = new(StringComparer.OrdinalIgnoreCase);
    private string _nodeId;
    private TerminalNode? _node;
    private IReadOnlyList<string> _pages = new[] { string.Empty };
    private int _page;
    private bool _showingText;
    private string? _shownText;
    private int _cursor = -1;
    private int _scroll;

    internal TerminalNavigationState(string rootNode)
    {
        _root = rootNode;
        _nodeId = rootNode;
    }

    internal string NodeId => _nodeId;

    internal int Depth => _stack.Count;

    internal int Page => _page;

    internal int PageCount => _pages.Count;

    internal bool IsShowingText => _showingText;

    internal bool HasNextPage => _page < _pages.Count - 1;

    internal string CurrentPage => _pages[_page];

    internal int ScrollTop => _scroll;

    internal int Cursor => _cursor;

    internal bool EntriesVisible(TerminalPhase phase) =>
        phase != TerminalPhase.Closed && !_showingText && _node is not null && _page == _pages.Count - 1;

    internal IReadOnlyList<TerminalEntry> Entries(TerminalPhase phase) =>
        EntriesVisible(phase) ? _node!.Entries : NoEntries;

    internal int SelectedIndex(TerminalPhase phase) => EntriesVisible(phase) ? _cursor : -1;

    internal TerminalEntry? EntryAt(int index) =>
        _node is not null && index >= 0 && index < _node.Entries.Count ? _node.Entries[index] : null;

    internal void LoadNode(TerminalNode node, TerminalOptions options)
    {
        _node = node;
        _showingText = false;
        _shownText = null;
        _pages = TerminalTypingBuffer.Paginate(node.Body, options.Columns, options.PageLines);
        _page = 0;
        _cursor = node.Entries.Count == 0 ? -1 : Math.Clamp(_memory.GetValueOrDefault(_nodeId, 0), 0, node.Entries.Count - 1);
        _scroll = 0;
        EnsureVisible(options.VisibleRows);
    }

    internal void ShowText(string text, TerminalOptions options)
    {
        _showingText = true;
        _shownText = text;
        _pages = TerminalTypingBuffer.Paginate(text, options.Columns, options.PageLines);
        _page = 0;
    }

    internal void RepaginateText(TerminalOptions options)
    {
        if (!_showingText) return;
        _pages = TerminalTypingBuffer.Paginate(_shownText ?? string.Empty, options.Columns, options.PageLines);
        _page = Math.Clamp(_page, 0, Math.Max(0, _pages.Count - 1));
    }

    internal bool TrySetPage(int page)
    {
        if (page < 0 || page >= _pages.Count)
            return false;
        _page = page;
        return true;
    }

    internal void EnterSubmenu(string targetNode)
    {
        _stack.Add(_nodeId);
        _nodeId = targetNode;
    }

    internal void ReturnToTop()
    {
        _stack.Clear();
        _nodeId = _root;
    }

    internal bool TryPopSubmenu()
    {
        if (_stack.Count == 0)
            return false;
        _nodeId = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        return true;
    }

    internal bool TrySelect(int index, TerminalPhase phase, int visibleRows, out bool changed)
    {
        changed = false;
        if (phase != TerminalPhase.Ready || !EntriesVisible(phase) || index < 0 || index >= _node!.Entries.Count)
            return false;
        if (index != _cursor)
        {
            _cursor = index;
            _memory[_nodeId] = index;
            EnsureVisible(visibleRows);
            changed = true;
        }
        return true;
    }

    internal bool TryMove(int delta, TerminalPhase phase, int visibleRows)
    {
        if (!EntriesVisible(phase) || _node!.Entries.Count == 0)
            return false;
        int count = _node.Entries.Count;
        _cursor = ((_cursor + delta) % count + count) % count;
        _memory[_nodeId] = _cursor;
        EnsureVisible(visibleRows);
        return true;
    }

    internal void RememberSelection(int index) => _memory[_nodeId] = index;

    internal IReadOnlyList<MenuHint> BuildHints()
    {
        var hints = new List<MenuHint> { new(MenuInputAction.Accept, "Accept") };
        if (PageCount > 1)
        {
            hints.Add(new MenuHint(MenuInputAction.PageUp, "Page up"));
            hints.Add(new MenuHint(MenuInputAction.PageDown, "Page down"));
        }
        hints.Add(new MenuHint(MenuInputAction.Back, Depth > 0 || _showingText ? "Back" : "Exit"));
        return hints;
    }

    internal static string? BlockReason(TerminalEntry entry, TerminalOptions options)
    {
        if (entry.Unavailable is not null)
            return entry.Unavailable.Length == 0 ? options.UnavailableText : entry.Unavailable;
        if (entry.Kind == TerminalEntryKind.Unsupported)
            return options.UnsupportedText;
        if (entry.Kind == TerminalEntryKind.Submenu && string.IsNullOrEmpty(entry.TargetNode))
            return options.UnavailableText;
        return null;
    }

    private void EnsureVisible(int visibleRows)
    {
        if (_cursor < 0)
            return;
        if (_cursor < _scroll)
            _scroll = _cursor;
        else if (_cursor >= _scroll + visibleRows)
            _scroll = _cursor - visibleRows + 1;
    }
}
