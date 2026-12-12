using Godot;
using OpenCommonwealth.Services.Ui.Settings;
using GodotFileAccess = Godot.FileAccess;

namespace OpenCommonwealth.UI.Settings;

public sealed class DiskFileStore : IFileStore
{
    private const string BackupSuffix = ".bak";

    private readonly string _directory;

    public DiskFileStore(string directory = "user://settings")
    {
        _directory = directory.TrimEnd('/');
    }

    public string? ReadAllText(string name)
    {
        if (!IsSafeName(name))
            return null;
        var path = _directory + "/" + name;
        if (!GodotFileAccess.FileExists(path))
            path += BackupSuffix;
        return GodotFileAccess.FileExists(path) ? GodotFileAccess.GetFileAsString(path) : null;
    }

    public bool WriteAllText(string name, string text)
    {
        if (!IsSafeName(name) || DirAccess.MakeDirRecursiveAbsolute(_directory) != Godot.Error.Ok)
            return false;
        var path = _directory + "/" + name;
        var temp = path + ".tmp";
        var backup = path + BackupSuffix;
        if (!StoreFile(temp, text))
        {
            DirAccess.RemoveAbsolute(temp);
            return false;
        }
        if (DirAccess.RenameAbsolute(temp, path) == Godot.Error.Ok)
        {
            DirAccess.RemoveAbsolute(backup);
            return true;
        }
        if (GodotFileAccess.FileExists(path))
        {
            DirAccess.RemoveAbsolute(backup);
            if (DirAccess.RenameAbsolute(path, backup) != Godot.Error.Ok)
            {
                DirAccess.RemoveAbsolute(temp);
                return false;
            }
        }
        if (DirAccess.RenameAbsolute(temp, path) == Godot.Error.Ok)
        {
            DirAccess.RemoveAbsolute(backup);
            return true;
        }
        if (GodotFileAccess.FileExists(backup))
            DirAccess.RenameAbsolute(backup, path);
        DirAccess.RemoveAbsolute(temp);
        return false;
    }

    private static bool StoreFile(string path, string text)
    {
        using var file = GodotFileAccess.Open(path, GodotFileAccess.ModeFlags.Write);
        if (file is null)
            return false;
        file.StoreString(text);
        file.Flush();
        var ok = file.GetError() == Godot.Error.Ok;
        file.Close();
        return ok;
    }

    private static bool IsSafeName(string name) =>
        name.Length > 0 && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0 && !name.Contains("..");
}
