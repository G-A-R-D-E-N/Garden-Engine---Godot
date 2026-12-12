using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using System.Collections.Generic;
using System.IO;
using GodotFileAccess = Godot.FileAccess;

namespace OpenCommonwealth.UI.MainMenu;

public sealed class DiskSaveSource : ISaveSource
{
    private readonly string _directory;
    private readonly string _saveExtension;

    public DiskSaveSource(string directory = "user://saves", string saveExtension = ".sav")
    {
        _directory = directory.TrimEnd('/');
        _saveExtension = saveExtension.IndexOfAny(new[] { '/', '\\', ':' }) < 0 && !saveExtension.Contains("..") ? saveExtension : ".sav";
    }

    public IReadOnlyList<SaveSlotInfo> List()
    {
        var slots = new List<SaveSlotInfo>();
        if (!DirAccess.DirExistsAbsolute(_directory))
            return slots;
        foreach (var file in DirAccess.GetFilesAt(_directory))
        {
            if (!file.EndsWith(SaveInfoFile.Suffix, System.StringComparison.Ordinal))
                continue;
            var id = file[..^SaveInfoFile.Suffix.Length];
            if (ReadSlot(id) is { } info)
                slots.Add(info);
        }
        return slots;
    }

    public bool Delete(string id)
    {
        if (!SaveInfoFile.IsValidId(id) || ReadSlot(id) is not { } info)
            return false;
        var targets = new List<string> { _directory + "/" + id + _saveExtension };
        if (info.ThumbnailPath.Length > 0)
            targets.Add(info.ThumbnailPath);
        foreach (var path in targets)
        {
            if (GodotFileAccess.FileExists(path) && DirAccess.RemoveAbsolute(path) != Godot.Error.Ok)
                return false;
        }
        return DirAccess.RemoveAbsolute(SidecarPath(id)) == Godot.Error.Ok;
    }

    public SaveHealth Health(string id) => !SaveInfoFile.IsValidId(id) ? SaveHealth.Corrupt
        : GeSaveContainer.ProbeFile(ProjectSettings.GlobalizePath(_directory + "/" + id + _saveExtension)) switch
        {
            GeSaveStatus.Ok => SaveHealth.Ok,
            GeSaveStatus.UnsupportedVersion => SaveHealth.Obsolete,
            _ => SaveHealth.Corrupt,
        };

    public SaveSlotInfo? Info(string id) => SaveInfoFile.IsValidId(id) ? ReadSlot(id) : null;

    public bool Write(SaveSlotInfo info)
    {
        if (!SaveInfoFile.IsValidId(info.Id) || DirAccess.MakeDirRecursiveAbsolute(_directory) != Godot.Error.Ok)
            return false;
        return GeSaveContainer.WriteFile(ProjectSettings.GlobalizePath(SidecarPath(info.Id)), System.Text.Encoding.UTF8.GetBytes(SaveInfoFile.Serialize(info))) == null;
    }

    internal bool WriteSlot(SaveSlotInfo info, byte[] payload)
    {
        if (!SaveInfoFile.IsValidId(info.Id)) return false;
        var sidecar = ProjectSettings.GlobalizePath(SidecarPath(info.Id));
        try
        {
            var previous = File.Exists(sidecar) ? File.ReadAllBytes(sidecar) : null;
            if (!Write(info)) return false;
            var path = ProjectSettings.GlobalizePath(_directory + "/" + info.Id + _saveExtension);
            var error = GeSaveContainer.WriteFile(path, payload);
            if (error is null) return true;
            GD.PrintErr($"[Save] Could not write {info.Id}: {error}");
            if (previous is null) File.Delete(sidecar);
            else if (GeSaveContainer.WriteFile(sidecar, previous) is { } restoreError)
                GD.PrintErr($"[Save] Could not restore metadata for {info.Id}: {restoreError}");
        }
        catch (System.Exception ex) when (ex is IOException or System.UnauthorizedAccessException)
        {
            GD.PrintErr($"[Save] Could not update {info.Id}: {ex.Message}");
        }
        return false;
    }

    private string SidecarPath(string id) => _directory + "/" + SaveInfoFile.FileNameFor(id);

    private SaveSlotInfo? ReadSlot(string id)
    {
        var path = SidecarPath(id);
        return GodotFileAccess.FileExists(path) ? SaveInfoFile.TryParse(id, GodotFileAccess.GetFileAsString(path), _directory) : null;
    }
}
