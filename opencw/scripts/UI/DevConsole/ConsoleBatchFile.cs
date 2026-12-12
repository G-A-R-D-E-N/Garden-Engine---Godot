using Godot;
using System;
using System.IO;

namespace OpenCommonwealth.UI.DevConsole;

internal static class ConsoleBatchFile
{
    private const string Directory = "user://console";
    public static string[]? Read(string name)
    {
        if (!IsSafeName(name)) return null;
        var file = Path.GetFileNameWithoutExtension(name);
        if (!File.Exists(ProjectSettings.GlobalizePath(PathFor(file)))) file += ".txt";
        var path = ProjectSettings.GlobalizePath(PathFor(file));
        return File.Exists(path) ? File.ReadAllLines(path) : null;
    }
    private static string PathFor(string file) => Directory + "/" + file;
    private static bool IsSafeName(string name) =>
        name.Length > 0 && name == Path.GetFileName(name) && Path.GetExtension(name) is "" or ".txt"
            && !name.Contains("..", StringComparison.Ordinal)
            && name.IndexOfAny([':', '\\', '/']) < 0;
}
