#if TOOLS
using Godot;
using System;

namespace OpenCommonwealth;

[Tool]
public partial class AssetConverterRunnerPlugin : EditorPlugin
{
	private const string MenuItem = "Convert Game Data...";

	private static ConvertGameDataWindow? _window;

	public override void _EnterTree() => AddToolMenuItem(MenuItem, Callable.From(() => ShowDialog()));

	public override void _ExitTree()
	{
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

	internal static LineEdit AddPathRow(GridContainer grid, string label, string initialValue)
	{
		grid.AddChild(new Label { Text = label });

		var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		var field = new LineEdit { Text = initialValue, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		row.AddChild(field);

		var browseButton = new Button { Text = "...", CustomMinimumSize = new Vector2(28, 0), TooltipText = "Browse..." };
		browseButton.Pressed += () =>
		{
			var fileDialog = new EditorFileDialog
			{
				FileMode = EditorFileDialog.FileModeEnum.OpenDir,
				Access = EditorFileDialog.AccessEnum.Filesystem,
				CurrentDir = string.IsNullOrWhiteSpace(field.Text) ? "" : field.Text,
			};
			fileDialog.DirSelected += dir => { field.Text = dir; fileDialog.QueueFree(); };
			fileDialog.Canceled += fileDialog.QueueFree;
			EditorInterface.Singleton.GetBaseControl().AddChild(fileDialog);
			fileDialog.PopupCentered(new Vector2I(800, 600));
		};
		row.AddChild(browseButton);

		grid.AddChild(row);
		return field;
	}

	internal static LineEdit AddTextRow(GridContainer grid, string label, string initialValue)
	{
		grid.AddChild(new Label { Text = label });
		var field = new LineEdit { Text = initialValue, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		grid.AddChild(field);
		return field;
	}
}
#endif
