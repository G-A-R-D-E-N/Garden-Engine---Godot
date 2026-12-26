namespace OpenCommonwealth.Services.Ui.Service
{
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;

public readonly record struct ServiceResult(bool Ok, string Message)
{
    public static ServiceResult Success(string message = "") => new(true, message);

    public static ServiceResult Fail(string message) => new(false, message);
}

public enum ContentType
{
    Installed,
    CreationClub,
}

public sealed record ContentFile(string Path, long Bytes);

public sealed record ContentItem(
    string FileName,
    ContentType Type,
    bool Enabled,
    string Author,
    string Description,
    IReadOnlyList<ContentFile> Files,
    string Error = "")
{
    public long AssociatedBytes
    {
        get
        {
            long total = 0;
            foreach (var file in Files) total += file.Bytes;
            return total;
        }
    }
}

public interface IContentLibrary
{
    IReadOnlyList<ContentItem> Load();
}

public enum ModKind
{
    Master,
    Plugin,
    Light,
}

public enum ProblemSeverity
{
    Warning,
    Error,
}

public enum ModCompatState
{
    Normal,
    SuppressedRedundant,
    EmulatedBuiltIn,
    UnsupportedDll,
}

public sealed record ModProblem(string FileName, ProblemSeverity Severity, string Message);

public sealed record ModEntry(
    string FileName,
    ModKind Kind,
    bool Enabled,
    string Path,
    IReadOnlyList<string> Masters,
    int RecordCount,
    bool Mandatory = false,
    bool Missing = false,
    string Error = "",
    ModCompatState CompatState = ModCompatState.Normal,
    string CompatReason = "",
    bool CompatOverridden = false);

public interface IModLibrary
{
    IReadOnlyList<ModEntry> Load();
    IReadOnlyList<ModProblem> Validate(IReadOnlyList<ModEntry> order);
    ServiceResult Apply(IReadOnlyList<ModEntry> order);
    ServiceResult ToggleCompatOverride(string fileName) => ServiceResult.Fail("Overrides not supported.");
}

public static class ServiceDetailScroll
{
    public const int Step = 48;

    public static IReadOnlyList<MenuHint> Hints { get; } =
    [
        new MenuHint(MenuInputAction.Left, "Detail up"),
        new MenuHint(MenuInputAction.Right, "Detail down"),
    ];

    public static int Delta(MenuInputAction action) => action == MenuInputAction.Left ? -Step : action == MenuInputAction.Right ? Step : 0;
}

public static class ServiceText
{
    public const string NotSupplied = "not supplied";
    public const string DialogBusy = "Another dialog is open. Try again.";

    public static string Bytes(long bytes)
    {
        if (bytes < 1024) return FormattableString.Invariant($"{Math.Max(0, bytes)} B");
        double value = bytes;
        string[] units = ["KB", "MB", "GB", "TB"];
        var unit = -1;
        while ((unit < 0 || Math.Round(value, 1) >= 1024) && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString("0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    public static string OrNotSupplied(string? text) => string.IsNullOrWhiteSpace(text) ? NotSupplied : text;

    public static string KindLabel(ModKind kind) => kind == ModKind.Master ? "ESM" : kind == ModKind.Light ? "ESL" : "ESP";

    public static string TypeLabel(ContentType type) => type == ContentType.CreationClub ? "Creation Club (manifest)" : "Installed plugin";
}

public sealed class ServiceListView<TItem> : IListMenuView
{
    private static readonly IReadOnlyList<StatComparison> NoRows = Array.Empty<StatComparison>();
    private static readonly IReadOnlyList<string> NoTabs = Array.Empty<string>();

    private readonly ListMenuModel<TItem> _inner;
    private readonly Func<TItem, string> _display;

    public ServiceListView(ListMenuModel<TItem> inner, Func<TItem, string> display)
    {
        _inner = inner;
        _display = display;
    }

    public event Action? Changed
    {
        add => _inner.Changed += value;
        remove => _inner.Changed -= value;
    }

    public ListMenuModel<TItem> Inner => _inner;
    public Func<MenuInputAction, bool>? Extra { get; set; }
    public Func<IReadOnlyList<MenuHint>>? HintsOf { get; set; }
    public Func<string>? SummaryText { get; set; }
    public TItem? Selected => _inner.Selected;
    public int RowCount => _inner.RowCount;
    public int SelectedIndex => _inner.SelectedIndex;
    public int ScrollTop => _inner.ScrollTop;
    public int ViewRows => _inner.ViewRows;
    public string SearchText => _inner.SearchText;
    public bool IsSearching => _inner.IsSearching;
    public IReadOnlyList<string> Tabs => NoTabs;
    public int TabIndex => 0;
    public IReadOnlyList<string> SortNames => _inner.SortNames;
    public int SortIndex => _inner.SortIndex;
    public bool SortDescending => _inner.SortDescending;
    public bool IsComparing => false;
    public string CompareHeading => string.Empty;
    public IReadOnlyList<StatComparison> CompareRows => NoRows;
    public string Summary => SummaryText?.Invoke() ?? _inner.Summary;
    public string SortLabel => _inner.SortIndex < 0
        ? "Sort"
        : "Sort: " + _inner.SortName + (_inner.SortDescending ? " descending" : " ascending");
    public IReadOnlyList<MenuHint> Hints =>
        !_inner.IsSearching && HintsOf is { } hints ? hints() : _inner.Hints;

    public void SetViewRows(int rows) => _inner.SetViewRows(rows);
    public string RowText(int index) => index >= 0 && index < _inner.RowCount ? _display(_inner.Rows[index]) : string.Empty;
    public string RowDetail(int index) => _inner.RowDetail(index);
    public bool RowIsFavourite(int index) => false;
    public void SetSearch(string? text) => _inner.SetSearch(text);
    public void BeginSearch() => _inner.BeginSearch();
    public void EndSearch(bool clear) => _inner.EndSearch(clear);
    public void SelectTab(int index) { }
    public void SortBy(int index) => _inner.SortBy(index);
    public bool Select(int index) => _inner.Select(index);

    public bool Activate(int index)
    {
        if (!_inner.Select(index)) return false;
        _inner.EndSearch(false);
        return Extra?.Invoke(MenuInputAction.Accept) ?? false;
    }

    public bool ToggleFavouriteAt(int index) => false;

    public bool Handle(MenuInputAction action)
    {
        if (_inner.IsSearching || (action == MenuInputAction.Back && _inner.SearchText.Length > 0))
            return _inner.Handle(action);
        if (Extra?.Invoke(action) == true) return true;
        return action is not (MenuInputAction.TabPrev or MenuInputAction.TabNext
            or MenuInputAction.Favourite or MenuInputAction.Compare) && _inner.Handle(action);
    }
}
}
