using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Pure view-model backing the unified Garden Engine Mods &amp; Settings menu.
/// Handles category tabs, search filtering, entry selection, feature toggles,
/// live setting edits, persistence saving, and reset-to-defaults.
/// </summary>
public sealed class EngineModsMenuModel
{
    public static readonly IReadOnlyList<EngineModCategory> Categories = new[]
    {
        EngineModCategory.All,
        EngineModCategory.Workshop,
        EngineModCategory.Vehicles,
        EngineModCategory.F4se,
        EngineModCategory.Engine,
        EngineModCategory.InstalledMods,
    };

    private readonly EngineModRegistry _registry;
    private readonly EngineModsPrefStore? _prefs;
    private EngineModCategory _selectedCategory = EngineModCategory.All;
    private string _searchQuery = string.Empty;
    private int _selectedEntryIndex;

    public EngineModsMenuModel(EngineModRegistry registry, EngineModsPrefStore? prefs = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _prefs = prefs;
        _registry.Changed += OnRegistryChanged;
    }

    public event Action? Changed;

    public EngineModRegistry Registry => _registry;

    public EngineModCategory SelectedCategory => _selectedCategory;

    public string SearchQuery => _searchQuery;

    public IReadOnlyList<EngineModEntry> FilteredEntries
    {
        get
        {
            var items = _registry.InCategory(_selectedCategory);
            if (string.IsNullOrWhiteSpace(_searchQuery))
                return items;
            var query = _searchQuery.Trim();
            return items
                .Where(e => e.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
    }

    public int SelectedEntryIndex => ClampIndex(_selectedEntryIndex, FilteredEntries.Count);

    public EngineModEntry? SelectedEntry
    {
        get
        {
            var list = FilteredEntries;
            if (list.Count == 0) return null;
            return list[ClampIndex(_selectedEntryIndex, list.Count)];
        }
    }

    public bool SelectCategory(EngineModCategory category)
    {
        if (_selectedCategory == category) return false;
        _selectedCategory = category;
        _selectedEntryIndex = 0;
        Changed?.Invoke();
        return true;
    }

    public void SetSearchQuery(string? query)
    {
        var normalized = query ?? string.Empty;
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
            return;
        _searchQuery = normalized;
        _selectedEntryIndex = 0;
        Changed?.Invoke();
    }

    public bool SelectEntry(int index)
    {
        var count = FilteredEntries.Count;
        if (count == 0) return false;
        var clamped = ClampIndex(index, count);
        if (clamped == _selectedEntryIndex) return false;
        _selectedEntryIndex = clamped;
        Changed?.Invoke();
        return true;
    }

    public bool SelectEntryById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var list = FilteredEntries;
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase))
            {
                _selectedEntryIndex = i;
                Changed?.Invoke();
                return true;
            }
        }
        return false;
    }

    public void MoveSelection(int delta)
    {
        var count = FilteredEntries.Count;
        if (count == 0 || delta == 0) return;
        _selectedEntryIndex = ((_selectedEntryIndex + delta) % count + count) % count;
        Changed?.Invoke();
    }

    public bool ToggleSelectedEntry()
    {
        var entry = SelectedEntry;
        if (entry is null || !entry.CanToggle) return false;
        entry.Toggle();
        _prefs?.Save();
        Changed?.Invoke();
        return true;
    }

    public bool SetEntryEnabled(string entryId, bool enabled)
    {
        var entry = _registry.FindById(entryId);
        if (entry is null || !entry.CanToggle) return false;
        entry.SetEnabled(enabled);
        _prefs?.Save();
        Changed?.Invoke();
        return true;
    }

    public bool StepSetting(string entryId, string settingId, int direction)
    {
        var setting = FindSetting(entryId, settingId);
        if (setting is null) return false;
        setting.StepValue(direction);
        _prefs?.Save();
        Changed?.Invoke();
        return true;
    }

    public bool SetSettingValue(string entryId, string settingId, EngineModValue value)
    {
        var setting = FindSetting(entryId, settingId);
        if (setting is null) return false;
        setting.SetValue(value);
        _prefs?.Save();
        Changed?.Invoke();
        return true;
    }

    public bool ResetSelectedEntry()
    {
        var entry = SelectedEntry;
        if (entry is null) return false;
        entry.ResetToDefaults();
        _prefs?.Save();
        Changed?.Invoke();
        return true;
    }

    public void ResetAll()
    {
        _registry.ResetAllToDefaults();
        _prefs?.Save();
        Changed?.Invoke();
    }

    public void Save() => _prefs?.Save();

    public void Dispose() => _registry.Changed -= OnRegistryChanged;

    private EngineModSetting? FindSetting(string entryId, string settingId)
    {
        var entry = _registry.FindById(entryId);
        if (entry is null) return null;
        return entry.Settings.FirstOrDefault(s =>
            string.Equals(s.Id, settingId, StringComparison.OrdinalIgnoreCase));
    }

    private void OnRegistryChanged()
    {
        _selectedEntryIndex = ClampIndex(_selectedEntryIndex, FilteredEntries.Count);
        Changed?.Invoke();
    }

    private static int ClampIndex(int index, int count)
    {
        if (count <= 0) return 0;
        if (index < 0) return 0;
        if (index >= count) return count - 1;
        return index;
    }
}
