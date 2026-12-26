#if TOOLS
using Godot;

namespace OpenCommonwealth;

[Tool]
public partial class CellViewerPlugin : EditorPlugin
{
    // The main screen holds a TabContainer so the interior cell browser and the worldspace section
    // sit side by side (TabContainer takes each tab title from its child node's Name).
    private static CellViewerPlugin? _instance;

    private TabContainer? _tabs;
    private CellViewerPanel? _panel;
    private WorldspacePanel? _worldspace;
    private CellLayersPanel? _layers;
    private EditorDock? _layersDock;
    private ReferenceInspectorDock? _referenceInspector;
    private EditorDock? _referenceDock;
    private CellAutoCompile? _autoCompile;

    public static bool IsActive => _instance != null && IsInstanceValid(_instance);

    public static void SetScreenVisible(bool visible)
    {
        if (_instance?._tabs != null && IsInstanceValid(_instance._tabs))
            _instance._tabs.Visible = visible;
    }

    // The Garden Engine Tools dock fills the main screen, so the tabs live inside its host instead.
    public static void AttachTo(Control host)
    {
        var tabs = _instance?._tabs;
        if (tabs == null || !IsInstanceValid(tabs) || tabs.GetParent() == host) return;
        tabs.GetParent()?.RemoveChild(tabs);
        host.AddChild(tabs);
    }

    public static void DetachFrom(Control host)
    {
        var tabs = _instance?._tabs;
        if (tabs == null || !IsInstanceValid(tabs) || tabs.GetParent() != host) return;
        tabs.Visible = false;
        host.RemoveChild(tabs);
    }

    public override void _EnterTree()
    {
        var enabled = ProjectSettings.GetSetting("editor_plugins/enabled").AsStringArray();
        if (System.Array.IndexOf(enabled, "res://addons/garden_engine_tools/plugin.cfg") < 0)
        {
            GD.PushWarning("Cell Viewer requires the Garden Engine Tools plugin (Project Settings > Plugins); it is inactive until that is enabled.");
            return;
        }
        _instance = this;
        // The editor main screen is a VBoxContainer, and containers ignore anchor presets, so this
        // has to fill by size flags or the tabs get their minimum height and overflow the screen.
        _tabs = new TabContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };

        _panel = new CellViewerPanel { Name = "Cells" };
        _tabs.AddChild(_panel);

        _worldspace = new WorldspacePanel { Name = "Worldspaces" };
        _tabs.AddChild(_worldspace);

        // Not parented yet: AttachTo parents it into the Garden Engine Tools screen when the viewer is first opened.
        _tabs.Visible = false;

        _layers = new CellLayersPanel();
        _layersDock = new EditorDock { Title = "Cell Layers", IconName = "Node3D" };
        _layersDock.SetDefaultSlot(EditorDock.DockSlot.RightBl);
        _layersDock.AddChild(_layers);
        AddDock(_layersDock);

        _referenceInspector = new ReferenceInspectorDock();
        _referenceDock = new EditorDock { Title = "Reference", IconName = "Node3D" };
        _referenceDock.SetDefaultSlot(EditorDock.DockSlot.RightUl);
        _referenceDock.AddChild(_referenceInspector);
        AddDock(_referenceDock);

        _autoCompile = new CellAutoCompile();
        _autoCompile.Finished += () => { if (_layers != null && IsInstanceValid(_layers)) _layers.Refresh(); };
        EditorInterface.Singleton.GetBaseControl().AddChild(_autoCompile);

        SceneChanged += OnSceneChanged;
    }

    // The layers dock has no refresh button - it repopulates whenever the editor switches to another
    // cell, and on the tick after, because a scene the editor has only just swapped in is not fully
    // built when this fires.
    private void OnSceneChanged(Node sceneRoot)
    {
        if (_layers == null || !IsInstanceValid(_layers)) return;
        _layers.Refresh();
        _layers.CallDeferred(CellLayersPanel.MethodName.Refresh);
    }

    public override void _ExitTree()
    {
        if (_instance == this) _instance = null;
        SceneChanged -= OnSceneChanged;

        if (_tabs != null && IsInstanceValid(_tabs))
            _tabs.QueueFree();
        _tabs = null;
        _panel = null;
        _worldspace = null;

        if (_layersDock != null && IsInstanceValid(_layersDock))
        {
            RemoveDock(_layersDock);
            _layersDock.QueueFree();
        }
        _layersDock = null;
        _layers = null;

        if (_referenceDock != null && IsInstanceValid(_referenceDock))
        {
            RemoveDock(_referenceDock);
            _referenceDock.QueueFree();
        }
        _referenceDock = null;
        _referenceInspector = null;

        if (_autoCompile != null && IsInstanceValid(_autoCompile))
            _autoCompile.QueueFree();
        _autoCompile = null;
    }
}
#endif
