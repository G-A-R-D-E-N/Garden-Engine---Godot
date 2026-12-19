using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth.Services.AssetLibrary;

public sealed class AssetImportResult
{
    public int Copied { get; set; }
    public List<string> Renamed { get; } = new();
    public List<string> Failed { get; } = new();
    public string? Error { get; set; }
}

public static class AssetImportCopy
{
    public const string StagingPrefix = ".garden-import-";

    public static AssetImportResult CopyFiles(string destDir, IEnumerable<string> sources)
    {
        var result = new AssetImportResult();
        foreach (string source in sources)
        {
            try
            {
                string fileName = Path.GetFileName(source);
                string name = UniqueName(destDir, fileName, PathExists);
                File.Copy(source, Path.Combine(destDir, name), overwrite: false);
                if (name != fileName) result.Renamed.Add($"{fileName} -> {name}");
                result.Copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Failed.Add($"{source}: {ex.Message}");
            }
        }
        return result;
    }
    public static AssetImportResult CopyFolder(string sourceDir, string destParent)
    {
        var result = new AssetImportResult();
        string name = new DirectoryInfo(sourceDir).Name;
        if (!TryResolveReal(sourceDir, out string realSource) | !TryResolveReal(destParent, out string realDest))
        {
            result.Error = $"A link on the path of '{sourceDir}' or its destination could not be resolved, so the destination cannot be shown to lie outside it.";
            return result;
        }
        if (IsInsideOrSame(realSource, realDest))
        {
            result.Error = $"The destination folder is inside '{sourceDir}'; choose a folder outside it.";
            return result;
        }
        string staging = "";
        try
        {
            var files = new List<string>();
            var dirs = new List<string>();
            Snapshot(sourceDir, "", files, dirs);
            staging = Path.Combine(destParent, $"{StagingPrefix}{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            foreach (string dir in dirs) Directory.CreateDirectory(Path.Combine(staging, dir));
            foreach (string file in files)
            {
                File.Copy(Path.Combine(sourceDir, file), Path.Combine(staging, file), overwrite: false);
                result.Copied++;
            }
            while (true)
            {
                string unique = UniqueName(destParent, name, PathExists);
                string destination = Path.Combine(destParent, unique);
                try { Directory.Move(staging, destination); }
                catch (IOException) when (PathExists(destination)) { continue; }
                staging = "";
                if (unique != name) result.Renamed.Add($"{name} -> {unique}");
                break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Error = ex.Message;
            result.Copied = 0;
            if (staging.Length > 0) DeleteQuiet(staging);
        }
        return result;
    }
    public static string UniqueName(string directory, string name, Func<string, bool> exists)
    {
        if (!exists(Path.Combine(directory, name))) return name;
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        for (int n = 2; ; n++)
        {
            string candidate = $"{stem} ({n}){extension}";
            if (!exists(Path.Combine(directory, candidate))) return candidate;
        }
    }
    public static bool IsInsideOrSame(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string pathFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (pathFull.Equals(rootFull, comparison)) return true;
        string rootWithSeparator = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        return pathFull.StartsWith(rootWithSeparator, comparison);
    }
    public static string ResolveReal(string path) => ResolveReal(path, 32, out _);

    public static bool TryResolveReal(string path, out string resolved)
    {
        resolved = ResolveReal(path, 32, out bool exact);
        return exact;
    }
    private static string ResolveReal(string path, int hops, out bool exact)
    {
        exact = true;
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? "";
        string current = root;
        foreach (string part in full.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                string? target = new DirectoryInfo(current).ResolveLinkTarget(true)?.FullName;
                if (target == null) continue;
                if (hops <= 0)
                {
                    exact = false;
                    return full;
                }
                current = ResolveReal(target, hops - 1, out bool inner);
                exact &= inner;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                exact = false;
            }
        }
        return current;
    }
    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void Snapshot(string dir, string relative, List<string> files, List<string> dirs)
    {
        foreach (string file in Directory.GetFiles(dir))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
            files.Add(Path.Combine(relative, Path.GetFileName(file)));
        }
        foreach (string sub in Directory.GetDirectories(dir))
        {
            if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) != 0) continue;
            string rel = Path.Combine(relative, Path.GetFileName(sub));
            dirs.Add(rel);
            Snapshot(sub, rel, files, dirs);
        }
    }
    private static void DeleteQuiet(string path)
    {
        try
        {
            Directory.Delete(path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
