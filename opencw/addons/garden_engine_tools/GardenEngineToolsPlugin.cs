#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

[Tool]
public partial class GardenEngineToolsPlugin : EditorPlugin
{
    private const string ScreenName = "Garden Engine Tools";

    private static GardenEngineToolsPlugin? _instance;
    private VBoxContainer? _screenHost;
    private EditorDock? _dock;
    private EditorDock? _browserDock;
    private Control? _cellBackBar;
    private Control? _launcherBar;
    private GardenEngineToolsMenu? _homeMenu;
    private EditorDataToolbar? _toolbar;
    private CellViewerTool? _cellViewerTool;
    private bool _showingCellViewer;

    public override void _EnterTree()
    {
        _instance = this;
        GpakCacheMounts.MountDefaultCache();
        _screenHost = BuildScreenHost();
        _screenHost.VisibilityChanged += OnScreenVisibilityChanged;

        _dock = new EditorDock
        {
            Title = ScreenName,
            DockIcon = EditorInterface.Singleton.GetBaseControl().GetThemeIcon("Tools", "EditorIcons"),
            DefaultSlot = EditorDock.DockSlot.MainScreen,
            AvailableLayouts = EditorDock.DockLayout.MainScreen,
        };
        _dock.AddChild(_screenHost);
        AddDock(_dock);

        _cellViewerTool = new CellViewerTool(OpenCellViewer);
        GardenEngineToolRegistry.Register(_cellViewerTool);

        _homeMenu = new GardenEngineToolsMenu();
        EditorInterface.Singleton.GetBaseControl().AddChild(_homeMenu);

        _toolbar = new EditorDataToolbar();
        AddControlToContainer(CustomControlContainer.Toolbar, _toolbar);

        _browserDock = new EditorDock { Title = "Object Browser", IconName = "Object" };
        _browserDock.SetDefaultSlot(EditorDock.DockSlot.LeftUl);
        _browserDock.AddChild(new ObjectBrowser());
        AddDock(_browserDock);
    }

    public override void _ExitTree()
    {
        if (_instance == this) _instance = null;
        EditorGatewayHost.WaitForSave();
        EditorGatewayHost.WriteRecovery("The Garden Engine Tools plugin closed");

        if (_cellViewerTool != null) GardenEngineToolRegistry.Unregister(_cellViewerTool);
        _cellViewerTool = null;

        if (_screenHost != null && IsInstanceValid(_screenHost))
        {
            _screenHost.VisibilityChanged -= OnScreenVisibilityChanged;
            CellViewerPlugin.DetachFrom(_screenHost);
            _screenHost.QueueFree();
        }
        _screenHost = null;
        if (_dock != null && IsInstanceValid(_dock))
        {
            RemoveDock(_dock);
            _dock.QueueFree();
        }
        _dock = null;
        _cellBackBar = null;
        _launcherBar = null;

        if (_homeMenu != null && IsInstanceValid(_homeMenu))
            _homeMenu.QueueFree();
        _homeMenu = null;

        if (_toolbar != null && IsInstanceValid(_toolbar))
        {
            RemoveControlFromContainer(CustomControlContainer.Toolbar, _toolbar);
            _toolbar.QueueFree();
        }
        _toolbar = null;

        if (_browserDock != null && IsInstanceValid(_browserDock))
        {
            RemoveDock(_browserDock);
            _browserDock.QueueFree();
        }
        _browserDock = null;
    }

    public static void OpenCellViewer()
    {
        if (_instance == null || !IsInstanceValid(_instance))
        {
            GD.PushWarning("Cell Viewer needs the Garden Engine Tools plugin enabled; it has no screen to show in.");
            return;
        }

        _instance._showingCellViewer = true;
        _instance._homeMenu?.Hide();
        _instance.SyncScreen(true);
    }

    private void OnScreenVisibilityChanged()
    {
        if (_screenHost == null || !IsInstanceValid(_screenHost)) return;
        bool visible = _screenHost.IsVisibleInTree();
        if (!visible)
        {
            _showingCellViewer = false;
            if (_cellBackBar != null && IsInstanceValid(_cellBackBar)) _cellBackBar.Visible = false;
            CellViewerPlugin.SetScreenVisible(false);
            _homeMenu?.Hide();
            return;
        }

        if (_cellBackBar != null && IsInstanceValid(_cellBackBar)) _cellBackBar.Visible = _showingCellViewer;
        if (_launcherBar != null && IsInstanceValid(_launcherBar)) _launcherBar.Visible = !_showingCellViewer;
        if (_screenHost != null && _showingCellViewer) CellViewerPlugin.AttachTo(_screenHost);
        CellViewerPlugin.SetScreenVisible(_showingCellViewer);
        if (!_showingCellViewer && _homeMenu != null && IsInstanceValid(_homeMenu))
            _homeMenu.Open();
    }

    private void SyncScreen(bool visible)
    {
        if (_screenHost != null && IsInstanceValid(_screenHost))
        {
            if (visible && _showingCellViewer) CellViewerPlugin.AttachTo(_screenHost);
            if (visible) _dock?.MakeVisible();
        }
        if (_cellBackBar != null && IsInstanceValid(_cellBackBar))
            _cellBackBar.Visible = visible && _showingCellViewer;
        if (_launcherBar != null && IsInstanceValid(_launcherBar))
            _launcherBar.Visible = visible && !_showingCellViewer;
        CellViewerPlugin.SetScreenVisible(visible && _showingCellViewer);
    }

    private VBoxContainer BuildScreenHost()
    {
        var root = new VBoxContainer
        {
            Name = ScreenName,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        root.AddThemeConstantOverride("separation", 0);

        var backBar = new PanelContainer { Visible = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        backBar.AddThemeStyleboxOverride("panel", EditorUx.Padded(EditorUx.Surface, EditorUx.BorderSoft, 0, 0, 8));
        var backRow = new HBoxContainer();
        backRow.AddThemeConstantOverride("separation", EditorUx.Px(10));
        backBar.AddChild(backRow);

        var toolsBtn = EditorUx.SecondaryButton("Garden Engine Tools Menu");
        toolsBtn.CustomMinimumSize = new Vector2(EditorUx.Px(130), EditorUx.Px(26));
        toolsBtn.Pressed += () => _homeMenu?.Open();
        backRow.AddChild(toolsBtn);

        var cellTitle = new Label { Text = "Cell Viewer & Worldspaces", VerticalAlignment = VerticalAlignment.Center };
        cellTitle.AddThemeColorOverride("font_color", EditorUx.TextTitle);
        cellTitle.AddThemeFontOverride("font", EditorUx.BoldFont());
        backRow.AddChild(cellTitle);
        _cellBackBar = backBar;
        root.AddChild(backBar);

        var launcher = new CenterContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        var launchBtn = EditorUx.PrimaryButton("Open Garden Engine Tools Menu");
        launchBtn.CustomMinimumSize = new Vector2(EditorUx.Px(200), EditorUx.Px(36));
        launchBtn.Pressed += () => _homeMenu?.Open();
        launcher.AddChild(launchBtn);
        _launcherBar = launcher;
        root.AddChild(launcher);
        return root;
    }

    public override string _GetPluginName() => ScreenName;

    public override string _GetUnsavedStatus(string forScene) => EditorGatewayHost.UnsavedStatus(forScene);

    public override void _SaveExternalData() => EditorGatewayHost.SaveExternalData();

    // The game reads the plugin from disk, so a save that is still checking finishes before Play.
    public override bool _Build()
    {
        if (EditorGatewayHost.WaitForSave()) return true;
        EditorGatewayHost.ShowError("saving the plugin failed, so Play was stopped: the game would load the plugin without your edits. The Output panel says why; fix it and save again, or undo the edits.");
        return false;
    }
}
#endif
