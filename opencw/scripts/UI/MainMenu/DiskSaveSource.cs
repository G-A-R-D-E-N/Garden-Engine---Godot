using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        foreach (var id in SlotIds(DirAccess.GetFilesAt(_directory), _saveExtension))
        {
            if (ReadSlot(id) is { } info)
                slots.Add(info);
        }
        return slots;
    }

    public bool Delete(string id)
    {
        if (!SaveInfoFile.IsValidId(id) || ReadSlot(id) is not { } info)
            return false;
        var targets = new List<string> { DataPath(id) };
        if (info.ThumbnailPath.Length > 0)
            targets.Add(info.ThumbnailPath);
        foreach (var path in targets)
        {
            if (GodotFileAccess.FileExists(path) && DirAccess.RemoveAbsolute(path) != Godot.Error.Ok)
                return false;
        }
        var sidecar = SidecarPath(id);
        return !GodotFileAccess.FileExists(sidecar) || DirAccess.RemoveAbsolute(sidecar) == Godot.Error.Ok;
    }

    public SaveHealth Health(string id) => !SaveInfoFile.IsValidId(id) ? SaveHealth.Corrupt
        : GeSaveContainer.ProbeFile(ProjectSettings.GlobalizePath(DataPath(id))) switch
        {
            GeSaveStatus.Ok => SaveHealth.Ok,
            GeSaveStatus.UnsupportedVersion => SaveHealth.Obsolete,
            _ => SaveHealth.Corrupt,
        };

    public SaveSlotInfo? Info(string id) => SaveInfoFile.IsValidId(id) ? ReadSlot(id) : null;

    public bool Reserved(string id) => SaveInfoFile.IsValidId(id) && GodotFileAccess.FileExists(DataPath(id) + ".bak");

    public bool Write(SaveSlotInfo info)
    {
        if (!SaveInfoFile.IsValidId(info.Id) || DirAccess.MakeDirRecursiveAbsolute(_directory) != Godot.Error.Ok)
            return false;
        return GeSaveContainer.WriteFile(ProjectSettings.GlobalizePath(SidecarPath(info.Id)), System.Text.Encoding.UTF8.GetBytes(SaveInfoFile.Serialize(info))) == null;
    }

    internal bool WriteSlot(SaveSlotInfo info, byte[] payload)
    {
        if (!SaveInfoFile.IsValidId(info.Id) || DirAccess.MakeDirRecursiveAbsolute(_directory) != Godot.Error.Ok)
            return false;
        var error = WriteDataThenInfo(
            ProjectSettings.GlobalizePath(DataPath(info.Id)), payload,
            ProjectSettings.GlobalizePath(SidecarPath(info.Id)), System.Text.Encoding.UTF8.GetBytes(SaveInfoFile.Serialize(info)));
        if (error is null) return true;
        GD.PrintErr($"[Save] Could not write {info.Id}: {error}");
        return false;
    }

    internal static string? WriteDataThenInfo(string dataPath, byte[] data, string infoPath, byte[] info,
        Func<string, byte[], string?>? write = null)
    {
        write ??= GeSaveContainer.WriteFile;
        var backup = dataPath + ".bak";
        // A leftover .bak may be the only copy of an older save: keep it until a write succeeds.
        var spare = File.Exists(backup) ? backup + ".retry" : backup;
        try
        {
            var existed = File.Exists(dataPath);
            if (existed) File.Copy(dataPath, spare, overwrite: true);
            var error = write(dataPath, data);
            if (error is null && (error = write(infoPath, info)) is not null)
            {
                if (existed) File.Move(spare, dataPath, overwrite: true);
                else File.Delete(dataPath);
            }
            if (existed) TryDelete(spare);
            if (error is null && spare != backup) TryDelete(backup);
            return error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"[Save] Could not delete {path}: {ex.Message}"); }
    }

    internal static IEnumerable<string> SlotIds(IEnumerable<string> files, string saveExtension) =>
        files.Select(file => file.EndsWith(SaveInfoFile.Suffix, StringComparison.Ordinal) ? file[..^SaveInfoFile.Suffix.Length]
                : file.EndsWith(saveExtension, StringComparison.OrdinalIgnoreCase) ? file[..^saveExtension.Length]
                : "")
            .Where(SaveInfoFile.IsValidId)
            .Distinct(StringComparer.Ordinal);

    internal static SaveSlotInfo Unlabelled(string id) =>
        new(id, id, "", 0, TimeSpan.Zero, "", DateTimeOffset.MinValue, "");

    private string DataPath(string id) => _directory + "/" + id + _saveExtension;

    private string SidecarPath(string id) => _directory + "/" + SaveInfoFile.FileNameFor(id);

    private SaveSlotInfo? ReadSlot(string id)
    {
        var path = SidecarPath(id);
        var info = GodotFileAccess.FileExists(path) ? SaveInfoFile.TryParse(id, GodotFileAccess.GetFileAsString(path), _directory) : null;
        return info ?? (GodotFileAccess.FileExists(DataPath(id)) ? Unlabelled(id) : null);
    }
}
