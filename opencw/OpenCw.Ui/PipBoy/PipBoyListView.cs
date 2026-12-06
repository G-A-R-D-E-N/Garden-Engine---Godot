namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Lists;

public interface IPipBoyStatusSource
{
    double? Health { get; }

    double? MaxHealth { get; }

    int? Level { get; }

    double? LevelProgress { get; }

    double? ActionPoints { get; }

    double? MaxActionPoints { get; }

    double? CarryWeight { get; }

    double? CarryCapacity { get; }

    long? Caps { get; }

    DateTime? WorldTime { get; }

    string? Location { get; }

    double? PendingHealthGain => null;
}

public static class PipBoyFooter
{
    public const string Unknown = "--";
    public const long CapsCeiling = 1_000_000;

    public static IReadOnlyList<string> Segments(PipBoyTab tab, IPipBoyStatusSource? source)
    {
        if (source is null) return tab == PipBoyTab.Radio ? Array.Empty<string>() : new[] { Unknown };
        return tab switch
        {
            PipBoyTab.Stats => [Health(source), Level(source), ActionPoints(source)],
            PipBoyTab.Inventory => [Weight(source), Caps(source)],
            PipBoyTab.Data => [Date(source.WorldTime), Clock(source.WorldTime)],
            PipBoyTab.Map => MapSegments(source),
            _ => [],
        };
    }

    public static string Text(PipBoyTab tab, IPipBoyStatusSource? source) => string.Join("    ", Segments(tab, source));

    private static IReadOnlyList<string> MapSegments(IPipBoyStatusSource source)
    {
        var segments = new List<string> { Date(source.WorldTime), Clock(source.WorldTime) };
        if (!string.IsNullOrWhiteSpace(source.Location)) segments.Add(source.Location!);
        return segments;
    }

    private static string Health(IPipBoyStatusSource source)
    {
        var current = source.Health is { } health && double.IsFinite(health) ? Whole(Math.Max(health, 0)) : Unknown;
        return "HP  " + current + "/" + Whole(source.MaxHealth);
    }

    private static string Level(IPipBoyStatusSource source)
    {
        return "LEVEL " + (source.Level is { } level ? level.ToString(CultureInfo.InvariantCulture) : Unknown);
    }

    private static string ActionPoints(IPipBoyStatusSource source)
    {
        if (source.MaxActionPoints is not { } max || !double.IsFinite(max) || max <= 0) return "AP  --/--";
        return "AP  " + Whole(source.ActionPoints) + "/" + Whole(max);
    }

    private static string Weight(IPipBoyStatusSource source)
    {
        var text = Whole(source.CarryWeight);
        return source.CarryCapacity is { } capacity && double.IsFinite(capacity) ? text + "/" + Whole(capacity) : text;
    }

    private static string Caps(IPipBoyStatusSource source) =>
        source.Caps is not { } caps ? Unknown
            : caps >= CapsCeiling ? CapsCeiling.ToString(CultureInfo.InvariantCulture) + "+"
            : Math.Max(caps, 0).ToString(CultureInfo.InvariantCulture);

    private static string Date(DateTime? time) =>
        time is { } value ? string.Create(CultureInfo.InvariantCulture, $"{value.Month}.{value.Day}.{value.Year}") : "--.--.----";

    private static string Clock(DateTime? time)
    {
        if (time is not { } value) return "--:-- --";
        var hour = value.Hour % 12 == 0 ? 12 : value.Hour % 12;
        return string.Create(CultureInfo.InvariantCulture, $"{hour}:{value.Minute:00} {(value.Hour < 12 ? "AM" : "PM")}");
    }

    private static string Whole(double? value) =>
        value is { } number && double.IsFinite(number)
            ? Math.Floor(number).ToString("0", CultureInfo.InvariantCulture)
            : Unknown;
}
}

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

public abstract class PipBoyListView<TItem> : IListMenuView
{
    private readonly MenuList<TItem> _list;
    private int _scrollTop;
    private int _viewRows = 10;
    private bool _compareOn = true;

    protected PipBoyListView(MenuList<TItem> list)
    {
        _list = list;
        _list.PageSize = _viewRows - 1;
    }

    public event Action? Changed;

    public MenuList<TItem> Source => _list;

    public TItem? Selected => _list.Current;

    public bool HasSelection => _list.CursorIndex >= 0;

    public int RowCount => _list.Visible.Count;

    public int SelectedIndex => _list.CursorIndex;

    public int ScrollTop => _scrollTop;

    public int ViewRows => _viewRows;

    public string SearchText => string.Empty;

    public bool IsSearching => false;

    public virtual IReadOnlyList<string> Tabs => ["All"];

    public virtual int TabIndex => 0;

    public virtual IReadOnlyList<string> SortNames => [];

    public virtual int SortIndex => -1;

    public virtual bool SortDescending => false;

    public bool IsComparing => _compareOn && Compare is not null;

    public string CompareHeading => IsComparing ? Compare!.Heading : string.Empty;

    public IReadOnlyList<StatComparison> CompareRows => IsComparing ? Compare!.Rows : [];

    public virtual string Summary => FormattableString.Invariant($"{RowCount} shown");

    public virtual IReadOnlyList<MenuHint> Hints
    {
        get
        {
            var hints = new List<MenuHint>();
            if (HasSelection) hints.Add(new MenuHint(MenuInputAction.Accept, AcceptLabel));
            hints.Add(new MenuHint(MenuInputAction.Back, "Back"));
            if (SortNames.Count > 0) hints.Add(new MenuHint(MenuInputAction.Sort, "Sort: " + SortNames[Math.Max(SortIndex, 0)] + (SortDescending ? " descending" : " ascending")));
            if (HasCompare && HasSelection) hints.Add(new MenuHint(MenuInputAction.Compare, _compareOn ? "Hide compare" : "Show compare"));
            if (HasSelection && FavouriteLabel is { } favourite) hints.Add(new MenuHint(MenuInputAction.Favourite, favourite));
            hints.AddRange(ExtraHints);
            return hints;
        }
    }

    protected virtual bool Locked => false;

    protected virtual PipBoyCompare? Compare => null;

    protected virtual bool HasCompare => false;

    protected virtual string AcceptLabel => "Select";

    protected virtual string? FavouriteLabel => null;

    protected virtual IEnumerable<MenuHint> ExtraHints => [];

    protected abstract string TextOf(TItem item);

    protected virtual string DetailOf(TItem item) => string.Empty;

    protected virtual bool IsFavourite(TItem item) => false;

    protected virtual bool ToggleFavourite() => false;

    protected virtual bool OnAccept(TItem item) => false;

    protected virtual void SelectionChanged()
    {
    }

    protected virtual void ApplyTab(int index)
    {
    }

    protected virtual void ApplySort(int index, bool descending)
    {
    }

    public string RowText(int index) => InRange(index) ? TextOf(_list.Visible[index]) : string.Empty;

    public string RowDetail(int index) => InRange(index) ? DetailOf(_list.Visible[index]) : string.Empty;

    public bool RowIsFavourite(int index) => InRange(index) && IsFavourite(_list.Visible[index]);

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

    public bool Select(int index)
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

    public bool Activate(int index) => Select(index) && Accept();

    public bool ToggleFavouriteAt(int index) => Select(index) && ToggleFavouriteCurrent();

    public virtual bool Handle(MenuInputAction action)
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

    private void SyncScroll()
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
