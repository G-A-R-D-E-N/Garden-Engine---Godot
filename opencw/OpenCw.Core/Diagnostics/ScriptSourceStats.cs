using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth.Services;

public static class ScriptSourceStats
{
    private static readonly EnumerationOptions TopLevel = new() { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, AttributesToSkip = 0 };
    private static readonly EnumerationOptions Recursive = new() { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 };

    public static IReadOnlyList<string> Lines(IEnumerable<string> roots, IEnumerable<string>? archives = null)
    {
        var lines = new List<string>();
        var files = new List<string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            files.Clear();
            try
            {
                if (archives != null)
                    AddRootArchives(files, root, archives);
                foreach (var scripts in Directory.EnumerateDirectories(root, "scripts", TopLevel))
                    foreach (var pex in Directory.EnumerateFiles(scripts, "*.pex", Recursive))
                        files.Add(pex);
            }
            catch (DirectoryNotFoundException)
            {
                lines.Add($"{root}|changing");
                continue;
            }
            for (int i = 0; i < files.Count; i++)
            {
                string path = files[i];
                var info = new FileInfo(path);
                lines.Add(info.Exists ? $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : $"{path}|-1|0");
            }
        }
        lines.Sort(static (a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(a, b);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a, b);
        });
        return lines;
    }

    private static void AddRootArchives(List<string> files, string root, IEnumerable<string> archives)
    {
        var fullRoot = Path.GetFullPath(root);
        foreach (var archive in archives)
        {
            if (!string.IsNullOrWhiteSpace(archive) && string.Equals(Path.GetDirectoryName(Path.GetFullPath(archive)), fullRoot, StringComparison.OrdinalIgnoreCase))
                files.Add(archive);
        }
    }

    public static bool Match(IReadOnlyList<string>? recorded, IEnumerable<string> roots, IEnumerable<string>? archives = null)
    {
        if (recorded is null) return false;
        var current = Lines(roots, archives);
        if (recorded.Count != current.Count) return false;
        for (int i = 0; i < recorded.Count; i++)
            if (!string.Equals(recorded[i], current[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
