using System;

namespace OpenCommonwealth.Editor.Studio;

/// <summary>
/// Cross-panel selection and workspace synchronization bus for Garden Studio.
/// </summary>
public sealed class StudioSelectionBus
{
    public string? SelectedFormKey { get; private set; }
    public string? SelectedCellFormKey { get; private set; }
    public string? ActivePluginName { get; private set; }
    public string? ActiveWorkspaceId { get; private set; }

    public event Action<string?>? FormSelected;
    public event Action<string?>? CellSelected;
    public event Action<string?>? ActivePluginChanged;
    public event Action<string?>? WorkspaceChanged;

    public void SelectForm(string? formKey)
    {
        var normalized = Normalize(formKey);
        if (string.Equals(SelectedFormKey, normalized, StringComparison.OrdinalIgnoreCase)) return;
        SelectedFormKey = normalized;
        FormSelected?.Invoke(SelectedFormKey);
    }

    public void SelectCell(string? cellFormKey)
    {
        var normalized = Normalize(cellFormKey);
        if (string.Equals(SelectedCellFormKey, normalized, StringComparison.OrdinalIgnoreCase)) return;
        SelectedCellFormKey = normalized;
        CellSelected?.Invoke(SelectedCellFormKey);
    }

    public void SetActivePlugin(string? pluginName)
    {
        var normalized = Normalize(pluginName);
        if (string.Equals(ActivePluginName, normalized, StringComparison.OrdinalIgnoreCase)) return;
        ActivePluginName = normalized;
        ActivePluginChanged?.Invoke(ActivePluginName);
    }

    public void SetWorkspace(string? workspaceId)
    {
        var normalized = Normalize(workspaceId);
        if (string.Equals(ActiveWorkspaceId, normalized, StringComparison.Ordinal)) return;
        ActiveWorkspaceId = normalized;
        WorkspaceChanged?.Invoke(ActiveWorkspaceId);
    }

    public void ClearSelection()
    {
        SelectForm(null);
        SelectCell(null);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
