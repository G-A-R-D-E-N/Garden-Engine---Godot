#if TOOLS
using Godot;

namespace OpenCommonwealth.AssetBrowser;

[Tool]
public partial class AssetBrowserPlugin : EditorPlugin
{
	private AssetBrowserPanel? _panel;
	private EditorDock? _dock;

	public override void _EnterTree()
	{
		_panel = new AssetBrowserPanel();
		_dock = new EditorDock { Title = "Assets", DefaultSlot = EditorDock.DockSlot.Bottom };
		_dock.AddChild(_panel);
		AddDock(_dock);
	}

	public override void _ExitTree()
	{
		if (_dock != null)
		{
			RemoveDock(_dock);
			_dock.QueueFree();
			_dock = null;
			_panel = null;
		}
	}
}
#endif
