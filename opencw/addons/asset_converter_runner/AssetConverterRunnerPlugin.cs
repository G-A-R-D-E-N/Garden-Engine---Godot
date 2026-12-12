#if TOOLS
using Godot;
using System;

namespace OpenCommonwealth;

[Tool]
public partial class AssetConverterRunnerPlugin : EditorPlugin
{
	private const string MenuItem = "Convert Game Data...";

	private static ConvertGameDataWindow? _window;

	public override void _EnterTree()
	{
		AddToolMenuItem(MenuItem, Callable.From(() => ShowDialog()));
		WorldspacePanel.RunMissingLodNifs = (mo2, profile, dataFolder, listPath) =>
			ShowDialog().RunMissingLodNifs(mo2, profile, dataFolder, listPath);
	}

	public override void _ExitTree()
	{
		WorldspacePanel.RunMissingLodNifs = null;
		RemoveToolMenuItem(MenuItem);
		if (GodotObject.IsInstanceValid(_window)) _window!.QueueFree();
		_window = null;
	}

	public static ConvertGameDataWindow ShowDialog(Action? onFinished = null)
	{
		if (!GodotObject.IsInstanceValid(_window))
		{
			_window = new ConvertGameDataWindow();
			EditorInterface.Singleton.GetBaseControl().AddChild(_window);
		}

		var window = _window!; // IsInstanceValid isn't a null check to the compiler
		if (onFinished != null) window.SetOnFinished(onFinished);
		window.SelectMeshTab();
		PopupClamped(window, new Vector2I(900, 640));
		return window;
	}

	private static void PopupClamped(Window dialog, Vector2I desired)
	{
		var usable = DisplayServer.ScreenGetUsableRect(DisplayServer.WindowGetCurrentScreen()).Size;
		var size = new Vector2I(
			Math.Min(desired.X, Math.Max(320, usable.X - 80)),
			Math.Min(desired.Y, Math.Max(240, usable.Y - 80)));
		dialog.PopupCentered(size);
	}
}
#endif
