#if TOOLS
using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Studio.Assets;
using OpenCommonwealth.Studio.Forms;
using OpenCommonwealth.Studio.ImportPipeline;
using OpenCommonwealth.Studio.Narrative;
using OpenCommonwealth.Studio.NativeMods;
using OpenCommonwealth.Studio.Scripting;
using OpenCommonwealth.Studio.VanillaBackport;

namespace OpenCommonwealth.Studio;

/// <summary>
/// Full-screen center workspace hosted on Godot's main screen ("Garden Studio").
/// Uses a clean, zero-squish single-focus tabbed layout: one focused tool fills the
/// full screen width and height at a time, with clean top sub-tabs to switch tasks
/// (no 3-column squeeze, no cramped stacked scroll boxes, no empty 3D grid).
/// </summary>
[Tool]
public partial class StudioCenterWorkspace : PanelContainer
{
    private readonly Label _titleLabel;
    private readonly Label _subtitleLabel;
    private readonly PanelContainer _accentStripe;
    private readonly HBoxContainer _subTabBar;
    private readonly MarginContainer _bodyHost;
    private readonly List<Control> _borrowedPanels = new();
    private readonly List<(Button Button, Control Page, HashSet<string> PanelIds)> _pages = new();
    private Color _activeAccent = Colors.White;

    public StudioCenterWorkspace()
    {
        Name = "GardenStudioCenterWorkspace";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.090f, 0.105f, 0.135f, 1.0f),
        });

        var root = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        root.AddThemeConstantOverride("separation", 0);
        AddChild(root);

        // Clean plain-English workspace header + sub-tab switcher in one compact bar
        var headerCard = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        headerCard.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.115f, 0.135f, 0.172f, 1.0f),
            BorderColor = new Color(0.20f, 0.24f, 0.31f, 1.0f),
            BorderWidthBottom = 1,
            ContentMarginLeft = StudioTheme.Px(18),
            ContentMarginRight = StudioTheme.Px(18),
            ContentMarginTop = StudioTheme.Px(10),
            ContentMarginBottom = StudioTheme.Px(10),
        });

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", StudioTheme.Px(14));

        _accentStripe = new PanelContainer
        {
            CustomMinimumSize = new Vector2(StudioTheme.Px(4), StudioTheme.Px(34)),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        headerRow.AddChild(_accentStripe);

        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        textCol.AddThemeConstantOverride("separation", StudioTheme.Px(2));

        _titleLabel = new Label { Text = "Garden Studio" };
        _titleLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(15));
        _titleLabel.AddThemeColorOverride("font_color", Colors.White);
        textCol.AddChild(_titleLabel);

        _subtitleLabel = new Label { Text = "Select a workspace above to begin." };
        _subtitleLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(12));
        _subtitleLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        textCol.AddChild(_subtitleLabel);
        headerRow.AddChild(textCol);

        _subTabBar = new HBoxContainer
        {
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        _subTabBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        headerRow.AddChild(_subTabBar);

        headerCard.AddChild(headerRow);
        root.AddChild(headerCard);

        // Full-width, full-height active tool stage
        _bodyHost = new MarginContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _bodyHost.AddThemeConstantOverride("margin_left", StudioTheme.Px(14));
        _bodyHost.AddThemeConstantOverride("margin_right", StudioTheme.Px(14));
        _bodyHost.AddThemeConstantOverride("margin_top", StudioTheme.Px(12));
        _bodyHost.AddThemeConstantOverride("margin_bottom", StudioTheme.Px(12));
        root.AddChild(_bodyHost);
    }

    public static bool UsesFullScreenCenter(StudioWorkspaceId workspace) =>
        workspace == StudioWorkspaceId.GardenMods ||
        workspace == StudioWorkspaceId.FormsAndData ||
        workspace == StudioWorkspaceId.QuestAndNarrative ||
        workspace == StudioWorkspaceId.Scripting ||
        workspace == StudioWorkspaceId.AssetsAndPackaging;

    public void ReturnAllPanelsToDocks(
        Dictionary<string, (EditorDock Dock, StudioPanelDescriptor Descriptor)> mountedDocks,
        Dictionary<string, Control> panelControls)
    {
        foreach (var (id, control) in panelControls)
        {
            if (!IsInstanceValid(control)) continue;
            if (!mountedDocks.TryGetValue(id, out var entry) || !IsInstanceValid(entry.Dock)) continue;
            if (control.GetParent() != entry.Dock)
            {
                control.GetParent()?.RemoveChild(control);
                entry.Dock.AddChild(control);
            }
        }
        _borrowedPanels.Clear();
        _pages.Clear();
        ClearChildren(_subTabBar);
        ClearChildren(_bodyHost);
    }

    public void ShowWorkspace(
        StudioWorkspaceId workspace,
        Dictionary<string, (EditorDock Dock, StudioPanelDescriptor Descriptor)> mountedDocks,
        Dictionary<string, Control> panelControls)
    {
        ReturnAllPanelsToDocks(mountedDocks, panelControls);

        var spec = StudioWorkspacePresets.Get(workspace);
        var accent = StudioTheme.CategoryAccent(spec.Category);
        _activeAccent = accent;
        _titleLabel.Text = spec.Label;
        _subtitleLabel.Text = GetFriendlyGuide(workspace);
        _accentStripe.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = accent,
            CornerRadiusTopLeft = 2,
            CornerRadiusTopRight = 2,
            CornerRadiusBottomLeft = 2,
            CornerRadiusBottomRight = 2,
        });

        if (workspace == StudioWorkspaceId.AssetsAndPackaging)
        {
            AddPage("3D Model Viewer & Assets", BuildTwoColumn(
                panelControls,
                leftId: NifHkxSwfStudioDock.PanelId,
                leftTitle: "3D Model & Material Studio",
                rightId: AssetContentDrawerDock.PanelId,
                rightTitle: "Fallout 4 Asset Browser (Click any .nif to preview in 3D)",
                leftRatio: 0.62f), accent, NifHkxSwfStudioDock.PanelId, AssetContentDrawerDock.PanelId);
            AddPage("BA2 Archives & Release Packager", BuildSingleFullScreen(
                panelControls,
                ArchiveAudioPackageDock.PanelId,
                "BA2 Archives, Audio & Release Packager"), accent, ArchiveAudioPackageDock.PanelId);
        }
        else if (workspace == StudioWorkspaceId.GardenMods)
        {
            AddPage("1. My Garden Mods", BuildSingleFullScreen(
                panelControls,
                GardenModManagerDock.PanelId,
                "Create or Manage Native Garden Mods"), accent, GardenModManagerDock.PanelId);
            AddPage("2. Import from Blender", BuildSingleFullScreen(
                panelControls,
                BlenderImportDock.PanelId,
                "Import 3D Characters, Weapons, Armor & Props from Blender"), accent, BlenderImportDock.PanelId);
            AddPage("3. Export to Vanilla FO4", BuildSingleFullScreen(
                panelControls,
                VanillaBackportDock.PanelId,
                "Export Ready-to-Install Vanilla Fallout 4 Mod (.zip)"), accent, VanillaBackportDock.PanelId);
            AddPage("Quick-Start Guide", BuildSingleFullScreen(
                panelControls,
                StudioWelcomeDock.PanelId,
                "Garden Studio Quick-Start"), accent, StudioWelcomeDock.PanelId);
        }
        else if (workspace == StudioWorkspaceId.FormsAndData)
        {
            AddPage("Records & Conflicts", BuildTwoColumn(
                panelControls,
                leftId: ObjectWindowDock.PanelId,
                leftTitle: "Object Window (Fallout 4 Records)",
                rightId: RecordStudioDock.PanelId,
                rightTitle: "Record Conflict Matrix & Field Editor",
                leftRatio: 0.36f), accent, ObjectWindowDock.PanelId, RecordStudioDock.PanelId);
            AddPage("Plugins & Load Order", BuildTwoColumn(
                panelControls,
                leftId: GardenStudioPlugin.DataFilesPanelId,
                leftTitle: "Active Plugin & Load Order",
                rightId: MastersAndCleanDock.PanelId,
                rightTitle: "Masters & Plugin Validation",
                leftRatio: 0.55f), accent, GardenStudioPlugin.DataFilesPanelId, MastersAndCleanDock.PanelId);
        }
        else if (workspace == StudioWorkspaceId.QuestAndNarrative)
        {
            AddPage("1. Quest Studio", BuildSingleFullScreen(
                panelControls,
                QuestStudioDock.PanelId,
                "Quest Data, Stages, Objectives & Aliases"), accent, QuestStudioDock.PanelId);
            AddPage("2. Dialogue Studio", BuildSingleFullScreen(
                panelControls,
                DialogueStudioDock.PanelId,
                "Dialogue Branches, Responses & CTDA Conditions"), accent, DialogueStudioDock.PanelId);
            AddPage("3. Scene Timeline", BuildSingleFullScreen(
                panelControls,
                SceneTimelineDock.PanelId,
                "Multi-Actor Scene Timeline"), accent, SceneTimelineDock.PanelId);
        }
        else if (workspace == StudioWorkspaceId.Scripting)
        {
            AddPage("1. Papyrus Code", BuildSingleFullScreen(
                panelControls,
                PapyrusStudioDock.PanelId,
                "Native Papyrus Script Editor & Diagnostics"), accent, PapyrusStudioDock.PanelId);
            AddPage("2. Visual Blueprints", BuildSingleFullScreen(
                panelControls,
                BlueprintGraphDock.PanelId,
                "Visual Blueprint Node Graph"), accent, BlueprintGraphDock.PanelId);
            AddPage("3. Behavior Graphs", BuildSingleFullScreen(
                panelControls,
                BehaviorGraphStudioDock.PanelId,
                "HKX Behavior Graph Inspector"), accent, BehaviorGraphStudioDock.PanelId);
        }

        if (_pages.Count > 0)
        {
            SelectPage(0, accent);
        }
    }

    public void SelectSubTabByPanelId(string panelId)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            if (_pages[i].PanelIds.Contains(panelId))
            {
                SelectPage(i, _activeAccent);
                return;
            }
        }
    }

    private void AddPage(string tabLabel, Control page, Color accent, params string[] panelIds)
    {
        int index = _pages.Count;
        var btn = new Button
        {
            Text = tabLabel,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(30)),
            FocusMode = FocusModeEnum.None,
        };
        btn.AddThemeFontSizeOverride("font_size", StudioTheme.Px(12));
        btn.Pressed += () => SelectPage(index, accent);
        _subTabBar.AddChild(btn);

        page.Visible = false;
        _bodyHost.AddChild(page);
        _pages.Add((btn, page, new HashSet<string>(panelIds, StringComparer.Ordinal)));
    }

    private void SelectPage(int index, Color accent)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            bool active = i == index;
            _pages[i].Page.Visible = active;
            var btn = _pages[i].Button;
            btn.AddThemeStyleboxOverride("normal", new StyleBoxFlat
            {
                BgColor = active ? accent : new Color(0.16f, 0.19f, 0.24f, 1.0f),
                CornerRadiusTopLeft = 5,
                CornerRadiusTopRight = 5,
                CornerRadiusBottomLeft = 5,
                CornerRadiusBottomRight = 5,
                ContentMarginLeft = StudioTheme.Px(12),
                ContentMarginRight = StudioTheme.Px(12),
                ContentMarginTop = StudioTheme.Px(5),
                ContentMarginBottom = StudioTheme.Px(5),
            });
            btn.AddThemeColorOverride("font_color", active ? Colors.White : new Color(0.78f, 0.83f, 0.90f, 1.0f));
        }
    }

    private Control BuildSingleFullScreen(Dictionary<string, Control> panels, string panelId, string title) =>
        WrapPanel(panels, panelId, title, 1.0f);

    private Control BuildTwoColumn(
        Dictionary<string, Control> panels,
        string leftId,
        string leftTitle,
        string rightId,
        string rightTitle,
        float leftRatio)
    {
        var split = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        split.AddThemeConstantOverride("separation", StudioTheme.Px(12));
        split.AddChild(WrapPanel(panels, leftId, leftTitle, leftRatio));
        split.AddChild(WrapPanel(panels, rightId, rightTitle, 1.0f - leftRatio));
        return split;
    }

    private Control WrapPanel(Dictionary<string, Control> panels, string panelId, string title, float stretchRatio)
    {
        var card = new PanelContainer
        {
            Name = $"Card_{panelId}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = stretchRatio,
        };
        card.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.122f, 0.142f, 0.178f, 1.0f),
            BorderColor = new Color(0.22f, 0.26f, 0.33f, 1.0f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = StudioTheme.Px(12),
            ContentMarginRight = StudioTheme.Px(12),
            ContentMarginTop = StudioTheme.Px(10),
            ContentMarginBottom = StudioTheme.Px(12),
        });

        var col = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        col.AddThemeConstantOverride("separation", StudioTheme.Px(8));

        var heading = new Label { Text = title };
        heading.AddThemeFontSizeOverride("font_size", StudioTheme.Px(13));
        heading.AddThemeColorOverride("font_color", new Color(0.90f, 0.93f, 0.98f, 1.0f));
        col.AddChild(heading);

        col.AddChild(new HSeparator());

        if (panels.TryGetValue(panelId, out var control) && IsInstanceValid(control))
        {
            control.GetParent()?.RemoveChild(control);
            control.Visible = true;
            control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            control.SizeFlagsVertical = SizeFlags.ExpandFill;
            col.AddChild(control);
            _borrowedPanels.Add(control);
        }

        card.AddChild(col);
        return card;
    }

    private static bool ContainsPanel(Node root, string panelId)
    {
        if (root.Name == $"Card_{panelId}") return true;
        foreach (Node child in root.GetChildren())
        {
            if (ContainsPanel(child, panelId)) return true;
        }
        return false;
    }

    private static void ClearChildren(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static string GetFriendlyGuide(StudioWorkspaceId workspace)
    {
        if (workspace == StudioWorkspaceId.AssetsAndPackaging)
            return "Preview Fallout 4 3D models & materials at full size, browse all 1,500+ meshes, or pack BA2 releases using the tabs on the right.";
        if (workspace == StudioWorkspaceId.GardenMods)
            return "Switch between full-screen tools on the right: Create a Garden Mod, Import 3D Assets from Blender, or Export to Vanilla Fallout 4 (.zip).";
        if (workspace == StudioWorkspaceId.FormsAndData)
            return "Browse Fallout 4 records & edit overrides cleanly, or switch to Plugins & Load Order on the right.";
        if (workspace == StudioWorkspaceId.QuestAndNarrative)
            return "Focus on one narrative tool at a time: Quest Studio, Dialogue Studio, or Scene Timeline.";
        if (workspace == StudioWorkspaceId.Scripting)
            return "Focus on Papyrus Code, Visual Blueprints, or HKX Behavior Graphs at full width.";
        return "Garden Studio workspace.";
    }
}
#endif
