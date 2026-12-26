#if TOOLS
using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth.Studio.Forms;

public sealed record MasterRowInfo(string Filename, bool IsLight, bool IsPresent, string Note = "");

/// <summary>
/// Displays active plugin master dependencies, ESL light-flag status,
/// and one-click Radicle validation/cleaning action hooks.
/// </summary>
[Tool]
public partial class MastersAndCleanDock : VBoxContainer
{
    public const string PanelId = "garden_studio.masters_clean";

    private readonly Label _pluginNameLabel;
    private readonly Label _lightBadge;
    private readonly Label _statusPill;
    private readonly Tree _mastersTree;
    private readonly Tree _logTree;

    private readonly Button _validateButton;
    private readonly Button _cleanItmButton;
    private readonly Button _cleanMastersButton;
    private readonly Button _compactEslButton;

    public event Action? ValidateRequested;
    public event Action? CleanItmRequested;
    public event Action? CleanUnusedMastersRequested;
    public event Action? CompactToEslRequested;

    public MastersAndCleanDock()
    {
        Name = "MastersAndCleanDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        // Summary header card
        var summaryCard = StudioTheme.CardPanel(10);
        var summaryRow = new HBoxContainer();
        summaryRow.AddThemeConstantOverride("separation", StudioTheme.Px(8));

        _pluginNameLabel = StudioTheme.SectionTitle("No active plugin");
        _pluginNameLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        summaryRow.AddChild(_pluginNameLabel);

        _lightBadge = StudioTheme.BadgeTag("FULL", StudioTheme.CategoryAccent(StudioCategory.RecordsData));
        summaryRow.AddChild(_lightBadge);

        _statusPill = StudioTheme.StatusPill("Idle");
        summaryRow.AddChild(_statusPill);

        summaryCard.AddChild(summaryRow);
        AddChild(summaryCard);

        // Masters table
        AddChild(StudioTheme.SectionTitle("Masters"));
        _mastersTree = new Tree
        {
            HideRoot = true,
            ColumnTitlesVisible = true,
            Columns = 4,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(120)),
        };
        _mastersTree.SetColumnTitle(0, "#");
        _mastersTree.SetColumnTitle(1, "Plugin");
        _mastersTree.SetColumnTitle(2, "Flag");
        _mastersTree.SetColumnTitle(3, "Status");
        _mastersTree.SetColumnExpand(0, false);
        _mastersTree.SetColumnExpand(1, true);
        _mastersTree.SetColumnExpand(2, false);
        _mastersTree.SetColumnExpand(3, false);
        _mastersTree.SetColumnCustomMinimumWidth(0, StudioTheme.Px(34));
        _mastersTree.SetColumnCustomMinimumWidth(2, StudioTheme.Px(52));
        _mastersTree.SetColumnCustomMinimumWidth(3, StudioTheme.Px(74));
        StudioTheme.StyleGrid(_mastersTree);
        AddChild(_mastersTree);

        // Actions
        AddChild(StudioTheme.SectionTitle("Validation & Cleanup"));
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _validateButton = StudioTheme.PrimaryButton("Validate");
        _validateButton.CustomMinimumSize = new Vector2(StudioTheme.Px(90), StudioTheme.Px(28));
        _validateButton.Pressed += () => ValidateRequested?.Invoke();
        actions.AddChild(_validateButton);

        _cleanItmButton = StudioTheme.SecondaryButton("Clean ITM");
        _cleanItmButton.Pressed += () => CleanItmRequested?.Invoke();
        actions.AddChild(_cleanItmButton);

        _cleanMastersButton = StudioTheme.SecondaryButton("Clean Masters");
        _cleanMastersButton.Pressed += () => CleanUnusedMastersRequested?.Invoke();
        actions.AddChild(_cleanMastersButton);

        _compactEslButton = StudioTheme.SecondaryButton("Compact ESL");
        _compactEslButton.Pressed += () => CompactToEslRequested?.Invoke();
        actions.AddChild(_compactEslButton);

        AddChild(actions);

        // Output log
        AddChild(StudioTheme.SectionTitle("Report"));
        _logTree = new Tree
        {
            HideRoot = true,
            Columns = 1,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(90)),
        };
        StudioTheme.StyleGrid(_logTree);
        AddChild(_logTree);

        SetActionsEnabled(false);
    }

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Masters & Clean",
        IconName = "records",
        Category = StudioCategory.Diagnostics,
        DefaultSlot = EditorDock.DockSlot.Bottom,
        Workspaces = [StudioWorkspaceId.FormsAndData, StudioWorkspaceId.AssetsAndPackaging],
        Factory = () => new MastersAndCleanDock(),
        Order = 30,
    };

    public void SetPluginState(
        string? pluginName,
        bool isLight,
        bool isReadOnly,
        IReadOnlyList<MasterRowInfo> masters)
    {
        var hasPlugin = !string.IsNullOrWhiteSpace(pluginName);
        _pluginNameLabel.Text = hasPlugin ? pluginName!.ToUpperInvariant() : "NO ACTIVE PLUGIN";
        _lightBadge.Text = isLight ? "ESL" : "FULL";
        _statusPill.Text = !hasPlugin ? "Idle" : isReadOnly ? "Read-Only" : $"{masters.Count} master(s)";

        _mastersTree.Clear();
        var root = _mastersTree.CreateItem();
        for (var i = 0; i < masters.Count; i++)
        {
            var m = masters[i];
            var item = _mastersTree.CreateItem(root);
            item.SetText(0, i.ToString("X2"));
            item.SetText(1, m.Filename);
            item.SetText(2, m.IsLight ? "ESL" : "FULL");
            item.SetText(3, m.IsPresent ? "OK" : "Missing");
            item.SetCustomColor(3, m.IsPresent ? StudioTheme.StatusOk : StudioTheme.StatusError);
            if (!string.IsNullOrEmpty(m.Note))
                item.SetTooltipText(1, m.Note);
        }

        SetActionsEnabled(hasPlugin && !isReadOnly);
    }

    public void ShowReport(string summary, IReadOnlyList<string> lines, bool hasErrors = false)
    {
        _statusPill.Text = summary;
        _logTree.Clear();
        var root = _logTree.CreateItem();
        foreach (var line in lines)
        {
            var item = _logTree.CreateItem(root);
            item.SetText(0, line);
            if (hasErrors)
                item.SetCustomColor(0, StudioTheme.StatusError);
        }
    }

    private void SetActionsEnabled(bool writable)
    {
        _validateButton.Disabled = !writable;
        _cleanItmButton.Disabled = !writable;
        _cleanMastersButton.Disabled = !writable;
        _compactEslButton.Disabled = !writable;
    }
}
#endif
