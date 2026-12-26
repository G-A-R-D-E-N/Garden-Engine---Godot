#if TOOLS
using System;
using Godot;
using OpenCommonwealth.Editor.NativeMods;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.NativeMods;

/// <summary>
/// Welcoming Garden Studio quick-start dock with one-click workflow cards
/// that jump straight into the right workspace and dock, plus a plain-English tip bar.
/// </summary>
[Tool]
public partial class StudioWelcomeDock : VBoxContainer
{
    public const string PanelId = "garden_studio.welcome_home";

    private readonly Label _tipHeadline;
    private readonly Label _tipHint;

    /// <summary>
    /// Raised when the user clicks a quick-start card.
    /// </summary>
    public event Action<StudioQuickAction>? QuickActionTriggered;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Quick Start",
        IconName = "studio",
        FallbackEditorIcon = "Home",
        Category = StudioCategory.RecordsData,
        DefaultSlot = EditorDock.DockSlot.Bottom,
        Workspaces = [StudioWorkspaceId.GardenMods],
        Order = 5,
        Factory = () => new StudioWelcomeDock(),
    };

    public StudioWelcomeDock()
    {
        Name = "StudioWelcomeDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        headerRow.AddChild(StudioTheme.SectionTitle("Garden Studio Quick-Start", StudioCategory.AssetsAudio));

        var subtitle = new Label
        {
            Text = "Jump straight into a workflow — no hunting through menus.",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        subtitle.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        subtitle.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        headerRow.AddChild(subtitle);
        AddChild(headerRow);

        var grid = new GridContainer
        {
            Columns = 3,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        grid.AddThemeConstantOverride("h_separation", StudioTheme.Px(8));
        grid.AddThemeConstantOverride("v_separation", StudioTheme.Px(8));
        AddChild(grid);

        foreach (var action in StudioWelcomeModel.DefaultQuickActions())
        {
            var captured = action;
            var category = ParseCategory(action.Category);
            var accent = StudioTheme.CategoryAccent(category);
            string iconName = IconForCategory(category);
            var card = StudioTheme.ActionCard(
                action.Title,
                action.Subtitle,
                iconName,
                accent,
                () => QuickActionTriggered?.Invoke(captured));
            grid.AddChild(card);
        }

        // Plain-English workspace tip bar
        var tipBar = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        tipBar.AddThemeStyleboxOverride(
            "panel",
            StudioTheme.Padded(StudioTheme.SurfaceElevated, StudioTheme.BorderSoft, 1, 4, 10, 6));

        var tipRow = new HBoxContainer();
        tipRow.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        tipBar.AddChild(tipRow);

        tipRow.AddChild(StudioTheme.BadgeTag("TIP", StudioTheme.StatusInfo));

        _tipHeadline = new Label();
        _tipHeadline.AddThemeFontOverride("font", StudioTheme.BoldFont());
        _tipHeadline.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _tipHeadline.AddThemeColorOverride("font_color", StudioTheme.TextTitle);
        tipRow.AddChild(_tipHeadline);

        _tipHint = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _tipHint.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _tipHint.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        tipRow.AddChild(_tipHint);

        AddChild(tipBar);
        SetWorkspaceTip(StudioWorkspaceId.GardenMods);
    }

    public void SetWorkspaceTip(StudioWorkspaceId workspaceId)
    {
        var tip = StudioWelcomeModel.GetTipForWorkspace(workspaceId.ToString());
        _tipHeadline.Text = tip.Headline;
        _tipHint.Text = tip.FriendlyHint;
    }

    private static StudioCategory ParseCategory(string category)
    {
        if (category == "World3D") return StudioCategory.World3D;
        if (category == "RecordsData") return StudioCategory.RecordsData;
        if (category == "ScriptsUi") return StudioCategory.ScriptsUi;
        if (category == "AssetsAudio") return StudioCategory.AssetsAudio;
        if (category == "Diagnostics") return StudioCategory.Diagnostics;
        return StudioCategory.RecordsData;
    }

    private static string IconForCategory(StudioCategory category)
    {
        if (category == StudioCategory.World3D) return "world";
        if (category == StudioCategory.RecordsData) return "records";
        if (category == StudioCategory.ScriptsUi) return "narrative";
        if (category == StudioCategory.AssetsAudio) return "assets";
        if (category == StudioCategory.Diagnostics) return "studio";
        return "studio";
    }
}
#endif
