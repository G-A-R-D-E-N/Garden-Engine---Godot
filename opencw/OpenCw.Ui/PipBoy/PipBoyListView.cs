namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Lists;
using global::OpenCommonwealth.Services.Ui.Menus;

public sealed record PipBoyCompare(string Heading, IReadOnlyList<StatComparison> Rows);

public interface IFavouriteListView : IListMenuView
{
}

public sealed class PipBoyListHooks<TItem>
{
    public Func<IReadOnlyList<string>>? Tabs { get; init; }
    public Func<int>? TabIndex { get; init; }
    public Func<IReadOnlyList<string>>? SortNames { get; init; }
    public Func<int>? SortIndex { get; init; }
    public Func<bool>? SortDescending { get; init; }
    public Func<string>? Summary { get; init; }
    public Func<IReadOnlyList<MenuHint>, IReadOnlyList<MenuHint>>? Hints { get; init; }
    public Func<MenuInputAction, Func<MenuInputAction, bool>, bool>? Handle { get; init; }
    public Func<bool>? Locked { get; init; }
    public Func<PipBoyCompare?>? Compare { get; init; }
    public Func<bool>? HasCompare { get; init; }
    public Func<string>? AcceptLabel { get; init; }
    public Func<string?>? FavouriteLabel { get; init; }
    public Func<IEnumerable<MenuHint>>? ExtraHints { get; init; }
    public Func<TItem, string>? TextOf { get; init; }
    public Func<TItem, string>? DetailOf { get; init; }
    public Func<TItem, bool>? IsFavourite { get; init; }
    public Func<bool>? ToggleFavourite { get; init; }
    public Func<TItem, bool>? OnAccept { get; init; }
    public Action? SelectionChanged { get; init; }
    public Action<int>? ApplyTab { get; init; }
    public Action<int, bool>? ApplySort { get; init; }
}

public abstract class PipBoyListView<TItem> : IListMenuView
{
    private readonly MenuList<TItem> _list;
    private PipBoyListHooks<TItem>? _hooks;
    private int _scrollTop;
    private int _viewRows = 10;
    private bool _compareOn = true;

    protected PipBoyListView(MenuList<TItem> list)
    {
        _list = list;
        _list.PageSize = _viewRows - 1;
    }

    protected void ConfigureHooks(PipBoyListHooks<TItem> hooks) => _hooks = hooks;

    public event Action? Changed;

    public MenuList<TItem> Source => _list;

    public TItem? Selected => _list.Current;

    public virtual bool HasSelection => _list.CursorIndex >= 0;

    public virtual int RowCount => _list.Visible.Count;

    public virtual int SelectedIndex => _list.CursorIndex;

    public virtual int ScrollTop => _scrollTop;

    public int ViewRows => _viewRows;

    public string SearchText => string.Empty;

    public bool IsSearching => false;

    public virtual IReadOnlyList<string> Tabs => _hooks?.Tabs?.Invoke() ?? ["All"];

    public virtual int TabIndex => _hooks?.TabIndex?.Invoke() ?? 0;

    public virtual IReadOnlyList<string> SortNames => _hooks?.SortNames?.Invoke() ?? [];

    public virtual int SortIndex => _hooks?.SortIndex?.Invoke() ?? -1;

    public virtual bool SortDescending => _hooks?.SortDescending?.Invoke() ?? false;

    public bool IsComparing => _compareOn && Compare is not null;

    public string CompareHeading => IsComparing ? Compare!.Heading : string.Empty;

    public IReadOnlyList<StatComparison> CompareRows => IsComparing ? Compare!.Rows : [];

    public virtual string Summary => _hooks?.Summary?.Invoke() ?? FormattableString.Invariant($"{RowCount} shown");

    public virtual IReadOnlyList<MenuHint> Hints =>
        _hooks?.Hints is { } custom ? custom(DefaultHints()) : DefaultHints();

    private IReadOnlyList<MenuHint> DefaultHints()
    {
        var hints = new List<MenuHint>();
        if (HasSelection && !string.IsNullOrEmpty(AcceptLabel)) hints.Add(new MenuHint(MenuInputAction.Accept, AcceptLabel));
        hints.Add(new MenuHint(MenuInputAction.Back, "Back"));
        if (SortNames.Count > 0) hints.Add(new MenuHint(MenuInputAction.Sort, "Sort: " + SortNames[Math.Max(SortIndex, 0)] + (SortDescending ? " descending" : " ascending")));
        if (HasCompare && HasSelection) hints.Add(new MenuHint(MenuInputAction.Compare, _compareOn ? "Hide compare" : "Show compare"));
        if (HasSelection && FavouriteLabel is { } favourite) hints.Add(new MenuHint(MenuInputAction.Favourite, favourite));
        hints.AddRange(ExtraHints);
        return hints;
    }

    protected virtual bool Locked => _hooks?.Locked?.Invoke() ?? false;

    protected virtual PipBoyCompare? Compare => _hooks?.Compare?.Invoke();

    protected virtual bool HasCompare => _hooks?.HasCompare?.Invoke() ?? false;

    protected virtual string AcceptLabel => _hooks?.AcceptLabel?.Invoke() ?? "Select";

    protected virtual string? FavouriteLabel => _hooks?.FavouriteLabel?.Invoke();

    protected virtual IEnumerable<MenuHint> ExtraHints => _hooks?.ExtraHints?.Invoke() ?? [];

    protected virtual string TextOf(TItem item) => _hooks?.TextOf?.Invoke(item) ?? string.Empty;

    protected virtual string DetailOf(TItem item) => _hooks?.DetailOf?.Invoke(item) ?? string.Empty;

    protected virtual bool IsFavourite(TItem item) => _hooks?.IsFavourite?.Invoke(item) ?? false;

    protected virtual bool ToggleFavourite() => _hooks?.ToggleFavourite?.Invoke() ?? false;

    protected virtual bool OnAccept(TItem item) => _hooks?.OnAccept?.Invoke(item) ?? false;

    protected virtual void SelectionChanged() => _hooks?.SelectionChanged?.Invoke();

    protected virtual void ApplyTab(int index) => _hooks?.ApplyTab?.Invoke(index);

    protected virtual void ApplySort(int index, bool descending) => _hooks?.ApplySort?.Invoke(index, descending);

    public virtual string RowText(int index) => InRange(index) ? TextOf(_list.Visible[index]) : string.Empty;

    public virtual string RowDetail(int index) => InRange(index) ? DetailOf(_list.Visible[index]) : string.Empty;

    public virtual bool RowIsFavourite(int index) => InRange(index) && IsFavourite(_list.Visible[index]);

    public void Refresh()
    {
        _list.Refresh();
        Notify();
    }

    public void SetViewRows(int rows)
    {
        rows = Math.Max(1, rows);
        if (rows == _viewRows) return;
        _viewRows = rows;
        _list.PageSize = Math.Max(1, rows - 1);
        Notify();
    }

    public void SetSearch(string? text)
    {
    }

    public void BeginSearch()
    {
    }

    public void EndSearch(bool clear)
    {
    }

    public void SelectTab(int index)
    {
        if (Locked || index < 0 || index >= Tabs.Count || index == TabIndex) return;
        ApplyTab(index);
        _list.Refresh();
        Notify();
    }

    public void CycleTab(int delta)
    {
        if (Locked) return;
        var count = Tabs.Count;
        SelectTab(((TabIndex + delta) % count + count) % count);
    }

    public void SortBy(int index)
    {
        if (Locked || index < 0 || index >= SortNames.Count) return;
        ApplySort(index, index == SortIndex && !SortDescending);
        _list.Refresh();
        Notify();
    }

    public void CycleSort()
    {
        if (Locked || SortNames.Count == 0) return;
        if (SortIndex < 0) SortBy(0);
        else if (!SortDescending) ApplyThenNotify(SortIndex, true);
        else ApplyThenNotify((SortIndex + 1) % SortNames.Count, false);
    }

    public virtual bool Select(int index)
    {
        if (Locked || index < 0 || index >= RowCount) return false;
        if (index != _list.CursorIndex)
        {
            _list.SelectVisible(index);
            SelectionChanged();
            Notify();
        }
        return true;
    }

    public virtual bool Activate(int index) => Select(index) && Accept();

    public virtual bool ToggleFavouriteAt(int index) => Select(index) && ToggleFavouriteCurrent();

    public virtual bool Handle(MenuInputAction action) =>
        _hooks?.Handle is { } custom ? custom(action, HandleCore) : HandleCore(action);

    private bool HandleCore(MenuInputAction action)
    {
        var move = action switch
        {
            MenuInputAction.Up => CursorMove.Up,
            MenuInputAction.Down => CursorMove.Down,
            MenuInputAction.PageUp => CursorMove.PageUp,
            MenuInputAction.PageDown => CursorMove.PageDown,
            _ => (CursorMove?)null,
        };
        if (move is { } direction)
        {
            Move(direction);
            return true;
        }
        switch (action)
        {
            case MenuInputAction.Left: CycleTab(-1); return true;
            case MenuInputAction.Right: CycleTab(1); return true;
            case MenuInputAction.Accept: return Accept();
            case MenuInputAction.Sort: CycleSort(); return SortNames.Count > 0;
            case MenuInputAction.Compare: return ToggleCompare();
            case MenuInputAction.Favourite: return ToggleFavouriteCurrent();
            default: return false;
        }
    }

    protected void Notify()
    {
        SyncScroll();
        Changed?.Invoke();
    }

    private void Move(CursorMove move)
    {
        var before = _list.CursorIndex;
        _list.Move(move);
        if (_list.CursorIndex != before) SelectionChanged();
        Notify();
    }

    private bool Accept()
    {
        if (!HasSelection || !OnAccept(_list.Current!)) return false;
        _list.Refresh();
        Notify();
        return true;
    }

    private bool ToggleFavouriteCurrent()
    {
        if (!HasSelection || !ToggleFavourite()) return false;
        _list.Refresh();
        Notify();
        return true;
    }

    private bool ToggleCompare()
    {
        if (!HasCompare) return false;
        _compareOn = !_compareOn;
        Notify();
        return true;
    }

    private void ApplyThenNotify(int index, bool descending)
    {
        ApplySort(index, descending);
        _list.Refresh();
        Notify();
    }

    private bool InRange(int index) => index >= 0 && index < _list.Visible.Count;

    protected virtual void SyncScroll()
    {
        var cursor = _list.CursorIndex;
        if (cursor >= 0)
        {
            if (cursor < _scrollTop) _scrollTop = cursor;
            else if (cursor >= _scrollTop + _viewRows) _scrollTop = cursor - _viewRows + 1;
        }
        _scrollTop = Math.Clamp(_scrollTop, 0, Math.Max(0, _list.Visible.Count - _viewRows));
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Lists;

}
