#if TOOLS
using System;
using Godot;
using OpenCommonwealth.Services.AssetLibrary;

namespace OpenCommonwealth.AssetBrowser;

internal sealed class AssetDiskImport(Func<string> targetFolder, Action reimport)
{
	internal void PickFiles()
	{
		var dialog = new EditorFileDialog
		{
			FileMode = EditorFileDialog.FileModeEnum.OpenFiles,
			Access = EditorFileDialog.AccessEnum.Filesystem,
			Title = "Import Files into " + targetFolder(),
		};
		EditorInterface.Singleton.GetBaseControl().AddChild(dialog);
		dialog.FilesSelected += files =>
		{
			CopyIntoCurrentFolder(files);
			dialog.QueueFree();
		};
		dialog.Canceled += dialog.QueueFree;
		dialog.PopupCentered(new Vector2I(900, 600));
	}

	internal void PickFolder()
	{
		var dialog = new EditorFileDialog
		{
			FileMode = EditorFileDialog.FileModeEnum.OpenDir,
			Access = EditorFileDialog.AccessEnum.Filesystem,
			Title = "Import Folder into " + targetFolder(),
		};
		EditorInterface.Singleton.GetBaseControl().AddChild(dialog);
		dialog.DirSelected += dir =>
		{
			CopyFolderIntoCurrent(dir);
			dialog.QueueFree();
		};
		dialog.Canceled += dialog.QueueFree;
		dialog.PopupCentered(new Vector2I(900, 600));
	}

	private void CopyIntoCurrentFolder(string[] absFiles)
	{
		AssetImportResult result = AssetImportCopy.CopyFiles(ProjectSettings.GlobalizePath(targetFolder()), absFiles);
		ReportImport(result, $"{result.Copied}/{absFiles.Length} file(s)");
		reimport();
	}

	private void CopyFolderIntoCurrent(string absDir)
	{
		AssetImportResult result = AssetImportCopy.CopyFolder(absDir, ProjectSettings.GlobalizePath(targetFolder()));
		ReportImport(result, $"folder '{new System.IO.DirectoryInfo(absDir).Name}' ({result.Copied} file(s))");
		reimport();
	}

	private void ReportImport(AssetImportResult result, string what)
	{
		foreach (string renamed in result.Renamed)
		{
			GD.Print($"Asset Browser import: name already in use, kept both: {renamed}");
		}
		foreach (string failure in result.Failed)
		{
			GD.PrintErr($"Asset Browser import: failed to copy {failure}");
		}
		if (result.Error != null)
		{
			GD.PrintErr($"Asset Browser import failed: {result.Error}");
			return;
		}
		GD.Print($"Asset Browser: imported {what} into {targetFolder()}");
	}
}
#endif
