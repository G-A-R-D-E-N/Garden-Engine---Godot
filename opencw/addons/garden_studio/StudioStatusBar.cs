#if TOOLS
using System;
using Godot;

namespace OpenCommonwealth.Studio;

public sealed record StudioStatusSnapshot(
    string ProfileName,
    int LoadOrderCount,
    string ActivePluginName,
    bool IsDirty,
    int UndoDepth,
    int ValidationErrorCount,
    int ValidationWarningCount,
    bool StudioModeEnabled);

[Tool]
public partial class StudioStatusBar : PanelContainer
{
    private Button? _profilePill;
    private Button? _pluginPill;
    private Label? _undoLabel;
    private Button? _validationBadge;
    private Label? _modeLabel;

    public event Action? PluginPillPressed;
    public event Action? ValidationBadgePressed;

    public StudioStatusBar()
    {
        Name = "StudioStatusBar";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        AddThemeStyleboxOverride("panel", StudioTheme.StatusBarStyle());
        BuildUi();
    }

    private void BuildUi()
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        AddChild(row);

        _profilePill = new Button { Text = "Profile: Default (0 plugins)", TooltipText = "Active load order profile" };
        StudioTheme.ApplyPillButtonStyle(_profilePill, StudioTheme.TextMeta);
        _profilePill.Pressed += () => PluginPillPressed?.Invoke();
        row.AddChild(_profilePill);

        _pluginPill = new Button { Text = "Active: None", TooltipText = "Click to open Data Files & Active Plugin" };
        StudioTheme.ApplyPillButtonStyle(_pluginPill, StudioTheme.CatRecords);
        _pluginPill.Pressed += () => PluginPillPressed?.Invoke();
        row.AddChild(_pluginPill);

        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _undoLabel = new Label { Text = "Undo: 0" };
        _undoLabel.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
        _undoLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        row.AddChild(_undoLabel);

        row.AddChild(StudioTheme.VDivider());

        _validationBadge = new Button { Text = "0 errors", TooltipText = "Open validation diagnostics" };
        StudioTheme.ApplyPillButtonStyle(_validationBadge, StudioTheme.StatusOk);
        _validationBadge.Pressed += () => ValidationBadgePressed?.Invoke();
        row.AddChild(_validationBadge);

        row.AddChild(StudioTheme.VDivider());

        _modeLabel = new Label { Text = "STUDIO" };
        _modeLabel.AddThemeColorOverride("font_color", StudioTheme.AccentHover);
        _modeLabel.AddThemeFontOverride("font", StudioTheme.BoldFont());
        _modeLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
        row.AddChild(_modeLabel);
    }

    public void ApplySnapshot(StudioStatusSnapshot snapshot)
    {
        if (_profilePill != null)
        {
            string profile = string.IsNullOrWhiteSpace(snapshot.ProfileName) ? "Vanilla" : snapshot.ProfileName;
            _profilePill.Text = $"{profile}  •  {snapshot.LoadOrderCount} plugins";
        }

        if (_pluginPill != null)
        {
            bool hasPlugin = !string.IsNullOrWhiteSpace(snapshot.ActivePluginName);
            string dirtyMark = snapshot.IsDirty ? " *" : string.Empty;
            _pluginPill.Text = hasPlugin ? $"Active: {snapshot.ActivePluginName}{dirtyMark}" : "Active: None";
            Color tint = !hasPlugin
                ? StudioTheme.TextMuted
                : snapshot.IsDirty ? StudioTheme.StatusWarning : StudioTheme.StatusOk;
            StudioTheme.ApplyPillButtonStyle(_pluginPill, tint);
        }

        if (_undoLabel != null)
        {
            _undoLabel.Text = $"Undo: {snapshot.UndoDepth}";
        }

        if (_validationBadge != null)
        {
            if (snapshot.ValidationErrorCount > 0)
            {
                _validationBadge.Text = $"{snapshot.ValidationErrorCount} err / {snapshot.ValidationWarningCount} warn";
                StudioTheme.ApplyPillButtonStyle(_validationBadge, StudioTheme.StatusError);
            }
            else if (snapshot.ValidationWarningCount > 0)
            {
                _validationBadge.Text = $"{snapshot.ValidationWarningCount} warnings";
                StudioTheme.ApplyPillButtonStyle(_validationBadge, StudioTheme.StatusWarning);
            }
            else
            {
                _validationBadge.Text = "0 errors";
                StudioTheme.ApplyPillButtonStyle(_validationBadge, StudioTheme.StatusOk);
            }
        }

        if (_modeLabel != null)
        {
            _modeLabel.Text = snapshot.StudioModeEnabled ? "STUDIO" : "RAW GODOT";
            _modeLabel.AddThemeColorOverride("font_color",
                snapshot.StudioModeEnabled ? StudioTheme.AccentHover : StudioTheme.TextMuted);
        }
    }
}
#endif
