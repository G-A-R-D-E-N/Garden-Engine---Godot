using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Mcm;

namespace OpenCommonwealth.Services.Ui.GameEditor;

/// <summary>
/// Pure headless UI state machine for the Built-In Game Editor.
/// </summary>
public sealed class GameEditorModel
{
    public const int DefaultPageSize = 45;

    private static readonly GameEditorCategory[] CanonicalCategories =
    {
        new(
            GameEditorCategoryId.PlayerCheats,
            "Player & Cheats",
            "player",
            "God mode, movement speed, carry weight, vitals, and player overrides"),
        new(
            GameEditorCategoryId.SpecialPerks,
            "S.P.E.C.I.A.L. & Perks",
            "special",
            "Core attributes, level, experience, and perk add or remove actions"),
        new(
            GameEditorCategoryId.ItemsSpawner,
            "Items & Spawner",
            "items",
            "Search and spawn weapons, armor, aid, ammo, junk, and currency"),
        new(
            GameEditorCategoryId.WorldWeather,
            "World, Time & Weather",
            "world",
            "Timescale, time of day, weather presets, and climate overrides"),
        new(
            GameEditorCategoryId.CombatPhysics,
            "Combat & Physics",
            "combat",
            "Damage multipliers, VATS tuning, gravity, jump height, and AI flags"),
        new(
            GameEditorCategoryId.QuestsFactions,
            "Quests & Factions",
            "quests",
            "Start, stop, advance quest stages, and edit faction membership or rank"),
        new(
            GameEditorCategoryId.TeleportLocations,
            "Teleport & Locations",
            "teleport",
            "Move directly to cells, settlements, interiors, and named locations"),
        new(
            GameEditorCategoryId.GlobalsGmsts,
            "Globals & GMSTs",
            "globals",
            "Inspect and modify live global variables and game settings"),
        new(
            GameEditorCategoryId.ConsoleLog,
            "Console & Log",
            "console",
            "Execute console commands and inspect recent runtime change logs"),
    };

    private readonly IGameEditorBridge? _bridge;
    private readonly List<GameEditorItem> _items = new();
    private readonly List<GameEditorItem> _pagedItems = new();
    private readonly List<string> _consoleHistory = new();

    private IReadOnlyList<McmChangeLogEntry> _recentLogs = Array.Empty<McmChangeLogEntry>();

    public GameEditorModel(IGameEditorBridge? bridge = null, int pageSize = DefaultPageSize)
    {
        if (pageSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be greater than zero.");
        }

        _bridge = bridge;
        PageSize = pageSize;
        SelectedCategory = GameEditorCategoryId.PlayerCheats;
        SearchQuery = string.Empty;
        StatusMessage = string.Empty;
        Reload(preserveSelection: false);
    }

    public event Action? StateChanged;

    public IReadOnlyList<GameEditorCategory> Categories => CanonicalCategories;

    public GameEditorCategoryId SelectedCategory { get; private set; }

    public string SearchQuery { get; private set; }

    public int PageIndex { get; private set; }

    public int PageSize { get; }

    public int TotalPages { get; private set; } = 1;

    public IReadOnlyList<GameEditorItem> AllItems => _items;

    public IReadOnlyList<GameEditorItem> PagedItems => _pagedItems;

    public int SelectedIndex { get; private set; } = -1;

    public GameEditorItem? SelectedItem =>
        SelectedIndex >= 0 && SelectedIndex < _pagedItems.Count ? _pagedItems[SelectedIndex] : null;

    public string StatusMessage { get; private set; }

    public bool HasSessionModifications { get; private set; }

    public IReadOnlyList<string> ConsoleHistory => _consoleHistory;

    public IReadOnlyList<McmChangeLogEntry> RecentLogs => _recentLogs;

    public void SelectCategory(GameEditorCategoryId id)
    {
        if (SelectedCategory == id && _items.Count > 0)
        {
            return;
        }

        SelectedCategory = id;
        PageIndex = 0;
        Reload(preserveSelection: false);
        StateChanged?.Invoke();
    }

    public void SetSearch(string? query)
    {
        var normalized = string.IsNullOrWhiteSpace(query) ? string.Empty : query.Trim();
        if (string.Equals(SearchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        SearchQuery = normalized;
        PageIndex = 0;
        Reload(preserveSelection: false);
        StateChanged?.Invoke();
    }

    public bool NextPage()
    {
        if (PageIndex >= TotalPages - 1)
        {
            return false;
        }

        PageIndex++;
        RebuildPage(preserveItemId: null);
        StateChanged?.Invoke();
        return true;
    }

    public bool PrevPage()
    {
        if (PageIndex <= 0)
        {
            return false;
        }

        PageIndex--;
        RebuildPage(preserveItemId: null);
        StateChanged?.Invoke();
        return true;
    }

    public bool SelectItem(int index)
    {
        if (index < 0 || index >= _pagedItems.Count)
        {
            return false;
        }

        SelectedIndex = index;
        StateChanged?.Invoke();
        return true;
    }

    public bool ToggleSelected()
    {
        var item = SelectedItem;
        if (item == null || item.Kind != GameEditorControlKind.Toggle)
        {
            return false;
        }

        var next = !ToBool(item.CurrentValue);
        return ApplyToggleInternal(item, next);
    }

    public bool StepSelected(double delta)
    {
        var item = SelectedItem;
        if (item == null)
        {
            return false;
        }

        if (item.Kind == GameEditorControlKind.Toggle)
        {
            var next = delta == 0 ? !ToBool(item.CurrentValue) : delta > 0;
            return ApplyToggleInternal(item, next);
        }

        if (item.Kind == GameEditorControlKind.Stepper && item.SafeOptions.Count > 0)
        {
            var currentIndex = ResolveOptionIndex(item, item.CurrentValue);
            var step = delta == 0 ? 0 : (int)Math.Round(delta);
            var nextIndex = Math.Clamp(currentIndex + step, 0, item.SafeOptions.Count - 1);
            return ApplyOptionInternal(item, nextIndex);
        }

        if (item.Kind == GameEditorControlKind.Slider || item.Kind == GameEditorControlKind.Stepper)
        {
            var effectiveStep = item.Step > 0 ? item.Step : 1.0;
            var current = ToDouble(item.CurrentValue, item.Min);
            var next = current + delta * effectiveStep;
            if (item.Max > item.Min)
            {
                next = Math.Clamp(next, item.Min, item.Max);
            }

            return ApplyNumberInternal(item, next);
        }

        return false;
    }

    public bool SetItemValue(string id, object? value)
    {
        var item = FindItemById(id);
        if (item == null)
        {
            StatusMessage = $"Item not found: {id}";
            return false;
        }

        if (item.Kind == GameEditorControlKind.Toggle)
        {
            return ApplyToggleInternal(item, ToBool(value));
        }

        if (item.Kind == GameEditorControlKind.Stepper && item.SafeOptions.Count > 0)
        {
            var optionIndex = ResolveOptionIndex(item, value);
            return ApplyOptionInternal(item, optionIndex);
        }

        if (item.Kind == GameEditorControlKind.Slider || item.Kind == GameEditorControlKind.Stepper)
        {
            var number = ToDouble(value, ToDouble(item.CurrentValue, item.Min));
            if (item.Max > item.Min)
            {
                number = Math.Clamp(number, item.Min, item.Max);
            }

            return ApplyNumberInternal(item, number);
        }

        StatusMessage = $"{item.Label} cannot accept a direct value.";
        return false;
    }

    public GameEditorActionResult RunItemAction(string id, string? argument = null)
    {
        var item = FindItemById(id);
        if (item == null)
        {
            var missing = new GameEditorActionResult(false, $"Item not found: {id}");
            StatusMessage = missing.Message;
            StateChanged?.Invoke();
            return missing;
        }

        if (_bridge == null)
        {
            var unavailable = new GameEditorActionResult(false, "Game editor bridge is unavailable.");
            StatusMessage = unavailable.Message;
            StateChanged?.Invoke();
            return unavailable;
        }

        var result = _bridge.ExecuteAction(item, argument);
        StatusMessage = result.Message;
        if (result.Succeeded)
        {
            HasSessionModifications = true;
            RefreshLogs();
        }

        StateChanged?.Invoke();
        return result;
    }

    public bool ResetSelected()
    {
        var item = SelectedItem;
        if (item == null || !item.IsInteractive)
        {
            return false;
        }

        if (_bridge == null || !_bridge.ResetItem(item))
        {
            StatusMessage = $"Failed to reset {item.Label}.";
            StateChanged?.Invoke();
            return false;
        }

        var updated = item with { CurrentValue = item.DefaultValue, IsModified = false };
        ReplaceItem(updated);
        HasSessionModifications = true;
        StatusMessage = $"Reset {item.Label} to default.";
        RefreshLogs();
        StateChanged?.Invoke();
        return true;
    }

    public GameEditorActionResult RunConsole(string command)
    {
        var trimmed = command == null ? string.Empty : command.Trim();
        if (trimmed.Length == 0)
        {
            var empty = new GameEditorActionResult(false, "Enter a console command.");
            StatusMessage = empty.Message;
            StateChanged?.Invoke();
            return empty;
        }

        _consoleHistory.Add(trimmed);
        if (_bridge == null)
        {
            var unavailable = new GameEditorActionResult(false, "Game editor bridge is unavailable.");
            StatusMessage = unavailable.Message;
            StateChanged?.Invoke();
            return unavailable;
        }

        var result = _bridge.RunConsoleCommand(trimmed);
        StatusMessage = result.Message;
        if (result.Succeeded)
        {
            HasSessionModifications = true;
        }

        RefreshLogs();
        StateChanged?.Invoke();
        return result;
    }

    public void Refresh()
    {
        Reload(preserveSelection: true);
        StateChanged?.Invoke();
    }

    private void Reload(bool preserveSelection)
    {
        var previousId = preserveSelection ? SelectedItem?.Id : null;
        _items.Clear();

        if (_bridge != null)
        {
            var loaded = _bridge.LoadCategoryItems(SelectedCategory, SearchQuery);
            if (loaded != null)
            {
                for (var i = 0; i < loaded.Count; i++)
                {
                    _items.Add(loaded[i]);
                }
            }
        }

        TotalPages = Math.Max(1, (_items.Count + PageSize - 1) / PageSize);
        if (PageIndex >= TotalPages)
        {
            PageIndex = TotalPages - 1;
        }
        if (PageIndex < 0)
        {
            PageIndex = 0;
        }

        RebuildPage(previousId);
        RefreshLogs();
    }

    private void RebuildPage(string? preserveItemId)
    {
        _pagedItems.Clear();
        var start = PageIndex * PageSize;
        var count = Math.Min(PageSize, Math.Max(0, _items.Count - start));
        for (var i = 0; i < count; i++)
        {
            _pagedItems.Add(_items[start + i]);
        }

        if (_pagedItems.Count == 0)
        {
            SelectedIndex = -1;
            return;
        }

        if (!string.IsNullOrEmpty(preserveItemId))
        {
            var matched = _pagedItems.FindIndex(item => string.Equals(item.Id, preserveItemId, StringComparison.OrdinalIgnoreCase));
            if (matched >= 0)
            {
                SelectedIndex = matched;
                return;
            }
        }

        SelectedIndex = 0;
    }

    private void RefreshLogs()
    {
        if (_bridge != null)
        {
            _recentLogs = _bridge.GetRecentLogs() ?? Array.Empty<McmChangeLogEntry>();
            return;
        }

        _recentLogs = McmChangeLogger.Current.RecentEntries;
    }

    private bool ApplyToggleInternal(GameEditorItem item, bool value)
    {
        if (_bridge == null || !_bridge.ApplyToggle(item, value))
        {
            StatusMessage = $"Failed to set {item.Label}.";
            StateChanged?.Invoke();
            return false;
        }

        var modified = !Equals(value, ToBool(item.DefaultValue));
        ReplaceItem(item with { CurrentValue = value, IsModified = modified });
        HasSessionModifications = true;
        StatusMessage = $"{item.Label}: {(value ? "ON" : "OFF")}";
        RefreshLogs();
        StateChanged?.Invoke();
        return true;
    }

    private bool ApplyNumberInternal(GameEditorItem item, double value)
    {
        if (_bridge == null || !_bridge.ApplyNumber(item, value))
        {
            StatusMessage = $"Failed to update {item.Label}.";
            StateChanged?.Invoke();
            return false;
        }

        var defaultNumber = ToDouble(item.DefaultValue, value);
        var modified = Math.Abs(value - defaultNumber) > 1e-6;
        ReplaceItem(item with { CurrentValue = value, IsModified = modified });
        HasSessionModifications = true;
        var formatted = string.IsNullOrEmpty(item.ValueFormat)
            ? value.ToString("0.###", CultureInfo.InvariantCulture)
            : value.ToString(item.ValueFormat, CultureInfo.InvariantCulture);
        StatusMessage = $"{item.Label}: {formatted}";
        RefreshLogs();
        StateChanged?.Invoke();
        return true;
    }

    private bool ApplyOptionInternal(GameEditorItem item, int optionIndex)
    {
        var options = item.SafeOptions;
        if (options.Count == 0)
        {
            return false;
        }

        var clamped = Math.Clamp(optionIndex, 0, options.Count - 1);
        if (_bridge == null || !_bridge.ApplyOption(item, clamped))
        {
            StatusMessage = $"Failed to update {item.Label}.";
            StateChanged?.Invoke();
            return false;
        }

        var defaultIndex = ResolveOptionIndex(item, item.DefaultValue);
        var modified = clamped != defaultIndex;
        ReplaceItem(item with { CurrentValue = clamped, IsModified = modified });
        HasSessionModifications = true;
        StatusMessage = $"{item.Label}: {options[clamped]}";
        RefreshLogs();
        StateChanged?.Invoke();
        return true;
    }

    private GameEditorItem? FindItemById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _items.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private void ReplaceItem(GameEditorItem updated)
    {
        var fullIndex = _items.FindIndex(item => string.Equals(item.Id, updated.Id, StringComparison.OrdinalIgnoreCase));
        if (fullIndex >= 0)
        {
            _items[fullIndex] = updated;
        }

        var pageIndex = _pagedItems.FindIndex(item => string.Equals(item.Id, updated.Id, StringComparison.OrdinalIgnoreCase));
        if (pageIndex >= 0)
        {
            _pagedItems[pageIndex] = updated;
        }
    }

    private static bool ToBool(object? value)
    {
        if (value is bool b)
        {
            return b;
        }
        if (value is int i)
        {
            return i != 0;
        }
        if (value is long l)
        {
            return l != 0;
        }
        if (value is double d)
        {
            return Math.Abs(d) > 1e-6;
        }
        if (value is float f)
        {
            return Math.Abs(f) > 1e-6f;
        }
        if (value is string s)
        {
            var trimmed = s.Trim();
            if (bool.TryParse(trimmed, out var parsed))
            {
                return parsed;
            }
            if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric))
            {
                return Math.Abs(numeric) > 1e-6;
            }
            return string.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static double ToDouble(object? value, double fallback)
    {
        if (value is double d)
        {
            return d;
        }
        if (value is float f)
        {
            return f;
        }
        if (value is int i)
        {
            return i;
        }
        if (value is long l)
        {
            return l;
        }
        if (value is bool b)
        {
            return b ? 1.0 : 0.0;
        }
        if (value is string s && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return fallback;
    }

    private static int ResolveOptionIndex(GameEditorItem item, object? value)
    {
        var options = item.SafeOptions;
        if (options.Count == 0)
        {
            return 0;
        }

        if (value is int i)
        {
            return Math.Clamp(i, 0, options.Count - 1);
        }
        if (value is long l)
        {
            return Math.Clamp((int)l, 0, options.Count - 1);
        }
        if (value is double d)
        {
            return Math.Clamp((int)Math.Round(d), 0, options.Count - 1);
        }
        if (value is string s)
        {
            var trimmed = s.Trim();
            for (var idx = 0; idx < options.Count; idx++)
            {
                if (string.Equals(options[idx], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return idx;
                }
            }
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return Math.Clamp(parsed, 0, options.Count - 1);
            }
        }

        return 0;
    }
}
