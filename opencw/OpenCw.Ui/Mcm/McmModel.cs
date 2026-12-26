using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.Ui.Mcm;

public enum McmFilterMode
{
    AllUserMods = 0,
    McmConfigs,
    AutoExposed,
    Modified,
    AllIncludingBase,
}

public sealed record McmFolderGroup(
    string Id,
    string Title,
    string IconKey,
    bool IsCollapsed,
    IReadOnlyList<McmModEntry> Mods);

public sealed record McmHotkeyConflict(
    McmModEntry Mod,
    McmControl Control,
    int KeyCode,
    McmKeyModifiers Modifiers = McmKeyModifiers.None);

/// <summary>
/// Pure headless state machine for the two-pane Mod Configuration Menu.
/// </summary>
public sealed class McmModel
{
    private readonly List<McmModEntry> _allMods;
    private readonly IMcmValueBridge? _bridge;
    private readonly McmUiPrefsStore _prefs;
    private readonly Dictionary<McmControl, object?> _appliedValues = new();
    private readonly HashSet<McmControl> _pendingControls = new();

    private McmFilterMode _filterMode = McmFilterMode.AllUserMods;
    private McmColorTag? _colorFilter;
    private string? _categoryFilter;
    private string _searchQuery = string.Empty;
    private List<McmModEntry> _filteredMods = new();
    private List<McmFolderGroup> _folderGroups = new();

    public McmModel(IEnumerable<McmModEntry> mods, IMcmValueBridge? bridge = null, McmUiPrefsStore? prefs = null)
    {
        ArgumentNullException.ThrowIfNull(mods);
        _allMods = mods.ToList();
        _bridge = bridge;
        _prefs = prefs ?? new McmUiPrefsStore();

        HydrateInitialValues();
        RebuildFilteredMods(preserveSelection: false);
    }

    public event Action? StateChanged;
    public event Action<McmModEntry, McmControl, object?>? ValueChanged;

    public IReadOnlyList<McmModEntry> AllMods => _allMods;
    public IReadOnlyList<McmModEntry> FilteredMods => _filteredMods;
    public IReadOnlyList<McmFolderGroup> FolderGroups => _folderGroups;
    public McmUiPrefsStore Prefs => _prefs;

    public McmModEntry? SelectedMod { get; private set; }
    public McmPage? SelectedPage { get; private set; }
    public McmControl? SelectedControl { get; private set; }
    public bool IsCapturingHotkey { get; private set; }
    public bool HasPendingChanges => _pendingControls.Count > 0;

    public McmFilterMode FilterMode
    {
        get => _filterMode;
        set
        {
            if (_filterMode == value) return;
            _filterMode = value;
            RebuildFilteredMods(preserveSelection: true);
            StateChanged?.Invoke();
        }
    }

    public McmColorTag? ColorFilter
    {
        get => _colorFilter;
        set
        {
            if (_colorFilter == value) return;
            _colorFilter = value;
            RebuildFilteredMods(preserveSelection: true);
            StateChanged?.Invoke();
        }
    }

    public string? CategoryFilter
    {
        get => _categoryFilter;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (string.Equals(_categoryFilter, normalized, StringComparison.OrdinalIgnoreCase)) return;
            _categoryFilter = normalized;
            RebuildFilteredMods(preserveSelection: true);
            StateChanged?.Invoke();
        }
    }

    public bool GroupByFolders
    {
        get => _prefs.GroupByFolders;
        set
        {
            if (_prefs.GroupByFolders == value) return;
            _prefs.SetGroupByFolders(value);
            _prefs.Save();
            RebuildFolderGroups();
            StateChanged?.Invoke();
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            var normalized = value ?? string.Empty;
            if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal)) return;
            _searchQuery = normalized;
            RebuildFilteredMods(preserveSelection: true);
            StateChanged?.Invoke();
        }
    }

    public McmColorTag GetModColor(string modId) => _prefs.GetColor(modId);

    public void SetModColor(string modId, McmColorTag color)
    {
        if (_prefs.GetColor(modId) == color) return;
        _prefs.SetColor(modId, color);
        _prefs.Save();
        if (_colorFilter.HasValue)
        {
            RebuildFilteredMods(preserveSelection: true);
        }
        StateChanged?.Invoke();
    }

    public bool IsModPinned(string modId) => _prefs.IsPinned(modId);

    public bool ToggleModPin(string modId)
    {
        var pinned = _prefs.TogglePin(modId);
        _prefs.Save();
        RebuildFilteredMods(preserveSelection: true);
        StateChanged?.Invoke();
        return pinned;
    }

    public McmCategoryDef GetModCategory(McmModEntry mod) => McmCategorizer.Categorize(mod, _prefs);

    public void SetModCategory(string modId, string? categoryId)
    {
        var current = _prefs.GetCategoryOverride(modId);
        var normalized = string.IsNullOrWhiteSpace(categoryId) ? null : categoryId.Trim();
        if (string.Equals(current, normalized, StringComparison.OrdinalIgnoreCase)) return;
        _prefs.SetCategoryOverride(modId, normalized);
        _prefs.Save();
        RebuildFilteredMods(preserveSelection: true);
        StateChanged?.Invoke();
    }

    public void ToggleFolderCollapsed(string folderId)
    {
        _prefs.ToggleFolderCollapsed(folderId);
        _prefs.Save();
        RebuildFolderGroups();
        StateChanged?.Invoke();
    }

    public void ExpandAllFolders()
    {
        if (_prefs.CollapsedFolders.Count == 0) return;
        _prefs.CollapsedFolders.Clear();
        _prefs.Save();
        RebuildFolderGroups();
        StateChanged?.Invoke();
    }

    public void CollapseAllFolders()
    {
        var changed = false;
        foreach (var category in McmCategorizer.AllCategories)
        {
            if (!_prefs.IsFolderCollapsed(category.Id))
            {
                _prefs.SetFolderCollapsed(category.Id, true);
                changed = true;
            }
        }
        if (!changed) return;
        _prefs.Save();
        RebuildFolderGroups();
        StateChanged?.Invoke();
    }

    public void ClearFilters()
    {
        var changed = !string.IsNullOrEmpty(_searchQuery)
            || _colorFilter.HasValue
            || _categoryFilter is not null;
        if (!changed) return;
        _searchQuery = string.Empty;
        _colorFilter = null;
        _categoryFilter = null;
        RebuildFilteredMods(preserveSelection: true);
        StateChanged?.Invoke();
    }

    public void SelectMod(string modId)
    {
        var target = _filteredMods.FirstOrDefault(m => string.Equals(m.ModId, modId, StringComparison.OrdinalIgnoreCase));
        if (target is not null) SelectMod(target);
    }

    public void SelectModAt(int index)
    {
        if (index < 0 || index >= _filteredMods.Count) return;
        SelectMod(_filteredMods[index]);
    }

    public void SelectMod(McmModEntry? mod)
    {
        if (ReferenceEquals(SelectedMod, mod)) return;
        IsCapturingHotkey = false;
        SelectedMod = mod;
        SelectedPage = mod?.Pages.FirstOrDefault();
        SelectedControl = FirstSelectableControl(SelectedPage);
        StateChanged?.Invoke();
    }

    public void SelectPage(string pageId)
    {
        if (SelectedMod is null) return;
        var target = SelectedMod.Pages.FirstOrDefault(p => string.Equals(p.Id, pageId, StringComparison.OrdinalIgnoreCase));
        if (target is not null) SelectPage(target);
    }

    public void SelectPageAt(int index)
    {
        if (SelectedMod is null || index < 0 || index >= SelectedMod.Pages.Count) return;
        SelectPage(SelectedMod.Pages[index]);
    }

    public void SelectPage(McmPage? page)
    {
        if (ReferenceEquals(SelectedPage, page)) return;
        IsCapturingHotkey = false;
        SelectedPage = page;
        SelectedControl = FirstSelectableControl(page);
        StateChanged?.Invoke();
    }

    public void SelectControl(string controlId)
    {
        if (SelectedPage is null) return;
        var target = SelectedPage.Controls.FirstOrDefault(c => string.Equals(c.Id, controlId, StringComparison.OrdinalIgnoreCase));
        if (target is not null) SelectControl(target);
    }

    public void SelectControlAt(int index)
    {
        if (SelectedPage is null || index < 0 || index >= SelectedPage.Controls.Count) return;
        SelectControl(SelectedPage.Controls[index]);
    }

    public void SelectControl(McmControl? control)
    {
        if (ReferenceEquals(SelectedControl, control)) return;
        IsCapturingHotkey = false;
        SelectedControl = control;
        StateChanged?.Invoke();
    }

    public void BeginHotkeyCapture()
    {
        if (SelectedControl is null || SelectedControl.Kind != McmControlKind.Hotkey || !IsControlEnabled(SelectedControl))
        {
            return;
        }
        IsCapturingHotkey = true;
        StateChanged?.Invoke();
    }

    public void CancelHotkeyCapture()
    {
        if (!IsCapturingHotkey) return;
        IsCapturingHotkey = false;
        StateChanged?.Invoke();
    }

    public bool CommitHotkey(int keyCode, McmKeyModifiers modifiers = McmKeyModifiers.None)
    {
        if (!IsCapturingHotkey || SelectedControl is null || SelectedControl.Kind != McmControlKind.Hotkey)
        {
            return false;
        }
        IsCapturingHotkey = false;
        var cleanMods = keyCode > 0
            ? modifiers & (McmKeyModifiers.Shift | McmKeyModifiers.Ctrl | McmKeyModifiers.Alt)
            : McmKeyModifiers.None;
        object value = keyCode <= 0
            ? 0
            : cleanMods == McmKeyModifiers.None
                ? keyCode
                : new McmKeybindBinding(keyCode, cleanMods).Encode();
        var updated = SetControlValue(SelectedControl, value);
        StateChanged?.Invoke();
        return updated;
    }

    /// <summary>
    /// Evaluates FO4 MCM <c>groupControl</c> / <c>groupCondition</c> enable-gating.
    /// Supports positive/negative integers, inverted strings (<c>!group</c>, <c>-1</c>),
    /// named group keys, boolean literals, and multi-condition arrays.
    /// </summary>
    public bool IsControlEnabled(McmControl control, McmModEntry? mod = null)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control.GroupConditions.Count == 0 && control.GroupCondition == 0)
            return true;

        var targetMod = mod ?? SelectedMod;
        if (targetMod is null) return true;

        if (control.GroupConditions.Count > 0)
        {
            foreach (var rawCondition in control.GroupConditions)
            {
                if (!EvaluateSingleGroupCondition(rawCondition, targetMod))
                    return false;
            }
            return true;
        }

        return EvaluateSingleGroupCondition(control.GroupCondition.ToString(CultureInfo.InvariantCulture), targetMod);
    }

    private bool EvaluateSingleGroupCondition(string rawCondition, McmModEntry targetMod)
    {
        if (string.IsNullOrWhiteSpace(rawCondition)) return true;
        var trimmed = rawCondition.Trim();
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;

        var invert = false;
        string groupKey;
        if (trimmed[0] == '!')
        {
            invert = true;
            groupKey = trimmed[1..].Trim();
        }
        else if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
        {
            if (numeric == 0) return true;
            invert = numeric < 0;
            groupKey = Math.Abs(numeric).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            groupKey = trimmed;
        }

        if (groupKey.Length == 0) return true;

        var hasNumericId = int.TryParse(groupKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericId);
        bool MatchesController(McmControl c) =>
            (!string.IsNullOrWhiteSpace(c.GroupControlKey) && string.Equals(c.GroupControlKey, groupKey, StringComparison.OrdinalIgnoreCase))
            || (hasNumericId && c.GroupControl == numericId);

        McmControl? controller = null;
        if (SelectedPage is not null)
        {
            controller = SelectedPage.Controls.FirstOrDefault(MatchesController);
        }
        controller ??= targetMod.Pages
            .SelectMany(p => p.Controls)
            .FirstOrDefault(MatchesController);

        if (controller is null) return true;

        var isTruthy = IsTruthy(controller.CurrentValue);
        return invert ? !isTruthy : isTruthy;
    }

    /// <summary>
    /// Returns all other Hotkey controls across the catalog that share the same non-zero bound key code and modifiers.
    /// </summary>
    public IReadOnlyList<McmHotkeyConflict> GetHotkeyConflicts(McmControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control.Kind != McmControlKind.Hotkey) return Array.Empty<McmHotkeyConflict>();
        var binding = McmKeybindBinding.Decode(control.CurrentValue);
        if (!binding.IsBound) return Array.Empty<McmHotkeyConflict>();

        var conflicts = new List<McmHotkeyConflict>();
        foreach (var mod in _allMods)
        {
            foreach (var page in mod.Pages)
            {
                foreach (var other in page.Controls)
                {
                    if (ReferenceEquals(other, control) || other.Kind != McmControlKind.Hotkey) continue;
                    var otherBinding = McmKeybindBinding.Decode(other.CurrentValue);
                    if (otherBinding == binding)
                        conflicts.Add(new McmHotkeyConflict(mod, other, binding.KeyCode, binding.Modifiers));
                }
            }
        }
        return conflicts;
    }

    public bool HasHotkeyConflict(McmControl control) => GetHotkeyConflicts(control).Count > 0;

    /// <summary>
    /// Re-reads live values from the bridge for all non-pending controls (e.g. after Papyrus <c>MCM.RefreshMenu()</c>).
    /// </summary>
    public void RefreshFromBridge()
    {
        if (_bridge is null)
        {
            StateChanged?.Invoke();
            return;
        }

        foreach (var mod in _allMods)
        {
            foreach (var page in mod.Pages)
            {
                foreach (var control in page.Controls)
                {
                    if (!control.IsInteractive || _pendingControls.Contains(control)) continue;
                    var live = ReadFromBridge(mod, control);
                    if (live is not null)
                    {
                        control.CurrentValue = CoerceValue(control, live);
                    }
                    control.IsModified = !ValuesEqual(control.CurrentValue, control.DefaultValue);
                    _appliedValues[control] = control.CurrentValue;
                }
            }
        }

        if (_filterMode == McmFilterMode.Modified)
        {
            RebuildFilteredMods(preserveSelection: true);
        }
        StateChanged?.Invoke();
    }

    private static readonly Regex PrintfFormatRegex = new(
        @"%(?<flags>[-+ 0#]*)(?<width>\d*)(?:\.(?<prec>\d+))?(?<spec>[dfgiuxX%])",
        RegexOptions.Compiled);

    private static readonly Regex PythonStyleBraceRegex = new(
        @"\{0:\.(?<prec>\d+)f\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Safely formats a slider value using a Fallout 4 MCM <c>formatString</c>
    /// (supports <c>{0}%</c>, <c>{0}x</c>, <c>{0} sec</c>, <c>{0:F1}</c>, <c>{0:.1f}</c>,
    /// and printf-style <c>%.1f</c> / <c>%d%%</c>) without ever throwing <see cref="FormatException"/>.
    /// </summary>
    public static string FormatSliderValue(McmControl control, double value)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!double.IsFinite(value)) value = 0.0;

        var fmt = control.ValueFormat;
        if (!string.IsNullOrWhiteSpace(fmt))
        {
            // Normalize Python/FO4 "{0:.1f}" -> "{0:F1}"
            var normalized = PythonStyleBraceRegex.Replace(fmt, m => $"{{0:F{m.Groups["prec"].Value}}}");

            // Handle printf-style format strings when there are no "{0" placeholders
            if (!normalized.Contains("{0", StringComparison.Ordinal) && normalized.Contains('%'))
            {
                var replaced = false;
                var printfResult = PrintfFormatRegex.Replace(normalized, m =>
                {
                    var spec = m.Groups["spec"].Value;
                    if (spec == "%") return "%";
                    replaced = true;
                    var prec = m.Groups["prec"].Value;
                    return spec switch
                    {
                        "d" or "i" or "u" => ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture),
                        "x" => ((long)Math.Round(value)).ToString("x", CultureInfo.InvariantCulture),
                        "X" => ((long)Math.Round(value)).ToString("X", CultureInfo.InvariantCulture),
                        _ => !string.IsNullOrEmpty(prec) && int.TryParse(prec, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)
                            ? value.ToString($"F{Math.Clamp(p, 0, 6)}", CultureInfo.InvariantCulture)
                            : value.ToString("0.##", CultureInfo.InvariantCulture),
                    };
                });
                if (replaced) return printfResult;
            }

            try
            {
                if (normalized.Contains("{0", StringComparison.Ordinal))
                    return string.Format(CultureInfo.InvariantCulture, normalized, value);
            }
            catch (FormatException)
            {
                // Fall back to safe numeric formatting below.
            }
        }

        return Math.Abs(value - Math.Round(value)) < 1e-5
            ? ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public bool SetControlValue(McmControl control, object? value, bool applyImmediately = false)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!control.IsInteractive) return false;
        var ownerMod = FindOwningMod(control) ?? SelectedMod;
        if (ownerMod is null) return false;
        if (!IsControlEnabled(control, ownerMod)) return false;

        var coerced = CoerceValue(control, value);
        if (ValuesEqual(control.CurrentValue, coerced)) return false;

        control.CurrentValue = coerced;
        control.IsModified = !ValuesEqual(control.CurrentValue, control.DefaultValue);

        if (applyImmediately && _bridge is not null)
        {
            if (WriteThroughBridge(ownerMod, control, coerced))
            {
                _appliedValues[control] = coerced;
                _pendingControls.Remove(control);
            }
            else
            {
                _pendingControls.Add(control);
            }
        }
        else
        {
            if (_appliedValues.TryGetValue(control, out var applied) && ValuesEqual(applied, coerced))
            {
                _pendingControls.Remove(control);
            }
            else
            {
                _pendingControls.Add(control);
            }
        }

        if (_filterMode == McmFilterMode.Modified)
        {
            RebuildFilteredMods(preserveSelection: true);
        }

        ValueChanged?.Invoke(ownerMod, control, coerced);
        StateChanged?.Invoke();
        return true;
    }

    public bool StepValue(int delta)
    {
        if (delta == 0 || SelectedControl is null || !IsControlEnabled(SelectedControl)) return false;

        if (SelectedControl.Kind is McmControlKind.Slider)
        {
            var current = ToDouble(SelectedControl.CurrentValue, SelectedControl.Min);
            var step = SelectedControl.Step > 0 ? SelectedControl.Step : 1.0;
            var next = Math.Clamp(current + (delta * step), SelectedControl.Min, SelectedControl.Max);
            // Avoid floating-point drift on decimal steps.
            next = Math.Round(next, 6, MidpointRounding.AwayFromZero);
            object boxed = (SelectedControl.SourceKind is McmValueSourceKind.ModSettingInt or McmValueSourceKind.PropertyValueInt
                || (SelectedControl.SourceKind == McmValueSourceKind.GameSetting && SelectedControl.IsIntegerGameSetting))
                ? (int)Math.Round(next)
                : next;
            return SetControlValue(SelectedControl, boxed);
        }
        else if (SelectedControl.Kind is McmControlKind.Stepper || SelectedControl.Kind is McmControlKind.Dropdown)
        {
            if (SelectedControl.Options.Count == 0) return false;
            var current = ToInt(SelectedControl.CurrentValue, 0);
            var count = SelectedControl.Options.Count;
            var next = ((current + delta) % count + count) % count;
            return SetControlValue(SelectedControl, next);
        }
        else if (SelectedControl.Kind is McmControlKind.Switcher)
        {
            if ((delta & 1) == 0) return false;
            return SetControlValue(SelectedControl, !IsTruthy(SelectedControl.CurrentValue));
        }
        else
        {
            return false;
        }
    }

    public bool ToggleSelected()
    {
        if (SelectedControl is null || !IsControlEnabled(SelectedControl)) return false;

        return SelectedControl.Kind switch
        {
            McmControlKind.Switcher => SetControlValue(SelectedControl, !IsTruthy(SelectedControl.CurrentValue)),
            McmControlKind.Stepper or McmControlKind.Dropdown => StepValue(1),
            McmControlKind.Button => TriggerSelectedAction(),
            McmControlKind.Hotkey => ToggleHotkeyCapture(),
            _ => false,
        };
    }

    public bool TriggerSelectedAction()
    {
        if (SelectedMod is null || SelectedControl is null || SelectedControl.ActionDef is null) return false;
        if (!IsControlEnabled(SelectedControl, SelectedMod)) return false;
        if (_bridge is null) return false;
        return _bridge.InvokeAction(SelectedMod, SelectedControl, SelectedControl.ActionDef);
    }

    public bool ResetSelectedControl()
    {
        if (SelectedControl is null || !SelectedControl.IsInteractive) return false;
        return SetControlValue(SelectedControl, SelectedControl.DefaultValue);
    }

    public int ResetSelectedMod()
    {
        if (SelectedMod is null) return 0;
        var changed = 0;
        foreach (var page in SelectedMod.Pages)
        {
            foreach (var control in page.Controls)
            {
                if (!control.IsInteractive) continue;
                if (ValuesEqual(control.CurrentValue, control.DefaultValue)) continue;
                control.CurrentValue = control.DefaultValue;
                control.IsModified = false;
                if (_appliedValues.TryGetValue(control, out var applied) && ValuesEqual(applied, control.CurrentValue))
                {
                    _pendingControls.Remove(control);
                }
                else
                {
                    _pendingControls.Add(control);
                }
                ValueChanged?.Invoke(SelectedMod, control, control.CurrentValue);
                changed++;
            }
        }
        if (changed > 0)
        {
            if (_filterMode == McmFilterMode.Modified)
            {
                RebuildFilteredMods(preserveSelection: true);
            }
            StateChanged?.Invoke();
        }
        return changed;
    }

    public int ApplyAll()
    {
        if (_pendingControls.Count == 0) return 0;
        var appliedCount = 0;
        foreach (var control in _pendingControls.ToArray())
        {
            var ownerMod = FindOwningMod(control);
            var ok = true;
            if (ownerMod is not null && _bridge is not null)
            {
                ok = WriteThroughBridge(ownerMod, control, control.CurrentValue);
            }
            if (!ok) continue;
            _appliedValues[control] = control.CurrentValue;
            _pendingControls.Remove(control);
            appliedCount++;
        }
        StateChanged?.Invoke();
        return appliedCount;
    }

    public int DiscardChanges()
    {
        if (_pendingControls.Count == 0) return 0;
        var reverted = 0;
        foreach (var control in _pendingControls.ToArray())
        {
            if (_appliedValues.TryGetValue(control, out var original))
            {
                control.CurrentValue = original;
                control.IsModified = !ValuesEqual(original, control.DefaultValue);
                reverted++;
            }
        }
        _pendingControls.Clear();
        IsCapturingHotkey = false;
        if (_filterMode == McmFilterMode.Modified)
        {
            RebuildFilteredMods(preserveSelection: true);
        }
        StateChanged?.Invoke();
        return reverted;
    }

    private bool ToggleHotkeyCapture()
    {
        if (IsCapturingHotkey)
        {
            CancelHotkeyCapture();
        }
        else
        {
            BeginHotkeyCapture();
        }
        return true;
    }

    private void HydrateInitialValues()
    {
        foreach (var mod in _allMods)
        {
            foreach (var page in mod.Pages)
            {
                foreach (var control in page.Controls)
                {
                    if (!control.IsInteractive) continue;
                    var live = _bridge is not null ? ReadFromBridge(mod, control) : null;
                    if (live is not null)
                    {
                        control.CurrentValue = CoerceValue(control, live);
                    }
                    else if (control.CurrentValue is null)
                    {
                        control.CurrentValue = control.DefaultValue;
                    }
                    control.IsModified = !ValuesEqual(control.CurrentValue, control.DefaultValue);
                    _appliedValues[control] = control.CurrentValue;
                }
            }
        }
    }

    private object? ReadFromBridge(McmModEntry mod, McmControl control)
    {
        if (_bridge is null) return null;
        return control.SourceKind switch
        {
            McmValueSourceKind.ModSettingBool or McmValueSourceKind.ModSettingInt
                or McmValueSourceKind.ModSettingFloat or McmValueSourceKind.ModSettingString
                => _bridge.ReadModSetting(mod.ModId, control.Id, control.SourceKind),
            McmValueSourceKind.GlobalValue when !string.IsNullOrEmpty(control.SourceForm)
                => _bridge.ReadGlobalValue(control.SourceForm),
            McmValueSourceKind.GameSetting
                => _bridge.ReadGameSetting(ResolveGameSettingName(control)),
            McmValueSourceKind.PropertyValueBool or McmValueSourceKind.PropertyValueInt
                or McmValueSourceKind.PropertyValueFloat or McmValueSourceKind.PropertyValueString
                when !string.IsNullOrEmpty(control.SourceForm) && !string.IsNullOrEmpty(control.PropertyName)
                => _bridge.ReadPropertyValue(control.SourceForm, control.ActionDef?.Script, control.PropertyName, control.SourceKind),
            McmValueSourceKind.ModIni when !string.IsNullOrEmpty(control.SourceForm)
                => _bridge.ReadModConfig(mod.ModId, control.SourceForm, control.Id, control.SourceKind),
            McmValueSourceKind.ModIni
                => _bridge.ReadModIni(mod.ModId, control.Id),
            McmValueSourceKind.ModToml or McmValueSourceKind.ModJson
                => _bridge.ReadModConfig(mod.ModId, control.SourceForm ?? string.Empty, control.Id, control.SourceKind),
            McmValueSourceKind.Hotkey
                => _bridge.ReadKeybindBinding(mod.ModId, control.Id) is { IsBound: true } b
                    ? (b.Modifiers == McmKeyModifiers.None ? (object)b.KeyCode : b.Encode())
                    : 0,
            _ => null,
        };
    }

    private bool WriteThroughBridge(McmModEntry mod, McmControl control, object? value)
    {
        if (_bridge is null) return false;
        if (control.SourceKind is McmValueSourceKind.ModSettingBool || control.SourceKind is McmValueSourceKind.ModSettingInt || control.SourceKind is McmValueSourceKind.ModSettingFloat || control.SourceKind is McmValueSourceKind.ModSettingString)
        {
            _bridge.WriteModSetting(mod.ModId, control.Id, control.SourceKind, value);
            return true;
        }
        else if ((control.SourceKind is McmValueSourceKind.GlobalValue && (!string.IsNullOrEmpty(control.SourceForm))))
        {
            _bridge.WriteGlobalValue(control.SourceForm, (float)ToDouble(value, 0));
            return true;
        }
        else if (control.SourceKind is McmValueSourceKind.GameSetting)
        {
            _bridge.WriteGameSetting(ResolveGameSettingName(control), value);
            return true;
        }
        else if (control.SourceKind is McmValueSourceKind.PropertyValueBool || control.SourceKind is McmValueSourceKind.PropertyValueInt || control.SourceKind is McmValueSourceKind.PropertyValueFloat || control.SourceKind is McmValueSourceKind.PropertyValueString)
        {
            if (string.IsNullOrEmpty(control.SourceForm) || string.IsNullOrEmpty(control.PropertyName))
                return false;
            return _bridge.WritePropertyValue(control.SourceForm, control.ActionDef?.Script, control.PropertyName, control.SourceKind, value);
        }
        else if ((control.SourceKind is McmValueSourceKind.ModIni && (!string.IsNullOrEmpty(control.SourceForm))))
        {
            _bridge.WriteModConfig(
                mod.ModId,
                control.SourceForm,
                control.Id,
                control.SourceKind,
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
            return true;
        }
        else if (control.SourceKind is McmValueSourceKind.ModIni)
        {
            _bridge.WriteModIni(mod.ModId, control.Id, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
            return true;
        }
        else if (control.SourceKind is McmValueSourceKind.ModToml || control.SourceKind is McmValueSourceKind.ModJson)
        {
            _bridge.WriteModConfig(
                mod.ModId,
                control.SourceForm ?? string.Empty,
                control.Id,
                control.SourceKind,
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
            return true;
        }
        else if (control.SourceKind is McmValueSourceKind.Hotkey)
        {
            _bridge.WriteKeybindBinding(mod.ModId, control.Id, McmKeybindBinding.Decode(value));
            return true;
        }
        return false;
    }

    private void RebuildFilteredMods(bool preserveSelection)
    {
        var query = _searchQuery.Trim();
        _filteredMods = _allMods
            .Where(MatchesFilter)
            .Where(MatchesColorFilter)
            .Where(MatchesCategoryFilter)
            .Where(m => MatchesSearch(m, query))
            .ToList();

        RebuildFolderGroups();

        if (preserveSelection && SelectedMod is not null && _filteredMods.Contains(SelectedMod))
        {
            return;
        }

        SelectedMod = _filteredMods.FirstOrDefault();
        SelectedPage = SelectedMod?.Pages.FirstOrDefault();
        SelectedControl = FirstSelectableControl(SelectedPage);
        IsCapturingHotkey = false;
    }

    private void RebuildFolderGroups()
    {
        var groups = new List<McmFolderGroup>();
        if (_filteredMods.Count == 0)
        {
            _folderGroups = groups;
            return;
        }

        if (!_prefs.GroupByFolders)
        {
            groups.Add(new McmFolderGroup("all", "All Mods", "list", false, _filteredMods.ToList()));
            _folderGroups = groups;
            return;
        }

        var autoExpand = !string.IsNullOrWhiteSpace(_searchQuery);
        var pinnedMods = new List<McmModEntry>();
        var buckets = new Dictionary<string, List<McmModEntry>>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in _filteredMods)
        {
            if (_prefs.IsPinned(mod.ModId))
            {
                pinnedMods.Add(mod);
                continue;
            }

            var category = McmCategorizer.Categorize(mod, _prefs);
            if (!buckets.TryGetValue(category.Id, out var list))
            {
                list = new List<McmModEntry>();
                buckets[category.Id] = list;
            }
            list.Add(mod);
        }

        if (pinnedMods.Count > 0)
        {
            var isCollapsed = !autoExpand && _prefs.IsFolderCollapsed(McmCategorizer.PinnedId);
            groups.Add(new McmFolderGroup(
                McmCategorizer.Pinned.Id,
                McmCategorizer.Pinned.Title,
                McmCategorizer.Pinned.IconKey,
                isCollapsed,
                pinnedMods));
        }

        foreach (var category in McmCategorizer.AllCategories)
        {
            if (string.Equals(category.Id, McmCategorizer.PinnedId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!buckets.TryGetValue(category.Id, out var list) || list.Count == 0) continue;

            var isCollapsed = !autoExpand && _prefs.IsFolderCollapsed(category.Id);
            groups.Add(new McmFolderGroup(category.Id, category.Title, category.IconKey, isCollapsed, list));
        }

        _folderGroups = groups;
    }

    private bool MatchesFilter(McmModEntry mod) => _filterMode switch
    {
        McmFilterMode.AllUserMods => !mod.IsBaseMaster,
        McmFilterMode.McmConfigs => mod.HasMcmJson,
        McmFilterMode.AutoExposed => !mod.HasMcmJson && !mod.IsBaseMaster,
        McmFilterMode.Modified => mod.HasModifiedControls,
        McmFilterMode.AllIncludingBase => true,
        _ => true,
    };

    private bool MatchesColorFilter(McmModEntry mod) =>
        !_colorFilter.HasValue || _prefs.GetColor(mod.ModId) == _colorFilter.Value;

    private bool MatchesCategoryFilter(McmModEntry mod)
    {
        if (_categoryFilter is null) return true;
        if (string.Equals(_categoryFilter, McmCategorizer.PinnedId, StringComparison.OrdinalIgnoreCase))
        {
            return _prefs.IsPinned(mod.ModId);
        }
        return string.Equals(McmCategorizer.Categorize(mod, _prefs).Id, _categoryFilter, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesSearch(McmModEntry mod, string query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        if (ContainsIgnoreCase(mod.DisplayName, query) ||
            ContainsIgnoreCase(mod.PluginFileName, query) ||
            ContainsIgnoreCase(mod.ModId, query) ||
            ContainsIgnoreCase(McmCategorizer.Categorize(mod, _prefs).Title, query))
        {
            return true;
        }
        foreach (var page in mod.Pages)
        {
            if (ContainsIgnoreCase(page.Title, query)) return true;
            foreach (var control in page.Controls)
            {
                if (ContainsIgnoreCase(control.Text, query) ||
                    ContainsIgnoreCase(control.Id, query) ||
                    ContainsIgnoreCase(control.HelpText, query))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private McmModEntry? FindOwningMod(McmControl control) =>
        _allMods.FirstOrDefault(m => m.Pages.Any(p => p.Controls.Contains(control)));

    private static McmControl? FirstSelectableControl(McmPage? page) =>
        page?.Controls.FirstOrDefault(c => c.IsInteractive) ?? page?.Controls.FirstOrDefault();

    private static string ResolveGameSettingName(McmControl control) =>
        !string.IsNullOrWhiteSpace(control.PropertyName) ? control.PropertyName
        : !string.IsNullOrWhiteSpace(control.SourceForm) ? control.SourceForm
        : control.Id;

    private static bool ContainsIgnoreCase(string? source, string needle) =>
        !string.IsNullOrEmpty(source) && source.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

    private static object? CoerceValue(McmControl control, object? value) => control.Kind switch
    {
        McmControlKind.Switcher => IsTruthy(value),
        McmControlKind.Slider when control.SourceKind is McmValueSourceKind.ModSettingInt or McmValueSourceKind.PropertyValueInt
            || (control.SourceKind == McmValueSourceKind.GameSetting && control.IsIntegerGameSetting)
            => (int)Math.Round(Math.Clamp(ToDouble(value, control.Min), control.Min, control.Max)),
        McmControlKind.Slider
            => Math.Clamp(ToDouble(value, control.Min), control.Min, control.Max),
        McmControlKind.Stepper or McmControlKind.Dropdown
            => control.Options.Count > 0 ? Math.Clamp(ToInt(value, 0), 0, control.Options.Count - 1) : ToInt(value, 0),
        McmControlKind.Hotkey => CoerceHotkeyValue(value),
        _ => value,
    };

    private static object CoerceHotkeyValue(object? value)
    {
        var binding = McmKeybindBinding.Decode(value);
        if (!binding.IsBound) return 0;
        return binding.Modifiers == McmKeyModifiers.None ? binding.KeyCode : binding.Encode();
    }

    private static bool IsTruthy(object? value) => value switch
    {
        null => false,
        bool b => b,
        int i => i != 0,
        long l => l != 0,
        float f => Math.Abs(f) > float.Epsilon,
        double d => Math.Abs(d) > double.Epsilon,
        string s => s.Trim() is { Length: > 0 } t &&
                    !t.Equals("false", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("off", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("no", StringComparison.OrdinalIgnoreCase) &&
                    !(double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && Math.Abs(parsed) <= double.Epsilon),
        _ => true,
    };

    private static int ToInt(object? value, int fallback) => value switch
    {
        int i => i,
        long l => unchecked((int)l),
        float f => (int)Math.Round(f),
        double d => (int)Math.Round(d),
        bool b => b ? 1 : 0,
        string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i,
        _ => fallback,
    };

    private static double ToDouble(object? value, double fallback) => value switch
    {
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        bool b => b ? 1.0 : 0.0,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => fallback,
    };

    private static bool ValuesEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a is double da && b is double db) return Math.Abs(da - db) < 1e-6;
        if (a is float fa && b is float fb) return Math.Abs(fa - fb) < 1e-5f;
        if (a is double d1 && b is float f1) return Math.Abs(d1 - f1) < 1e-5;
        if (a is float f2 && b is double d2) return Math.Abs(f2 - d2) < 1e-5;
        return Equals(a, b);
    }
}
