using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.Services;

// Invariant: dependency-free; linked into OpenCw.Convert.Tests so the converter probe and the runtime gate stat the same files.
public static class ScriptSourceStats
{
    private static readonly EnumerationOptions TopLevel = new() { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, AttributesToSkip = 0 };
    private static readonly EnumerationOptions Recursive = new() { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 };

    // Requires: roots already normalized (ScriptCacheBuilder.NormalizeRoots); missing roots contribute nothing.
    public static IReadOnlyList<string> Lines(IEnumerable<string> roots)
    {
        var lines = new List<string>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.ba2", TopLevel)
                    .Concat(Directory.EnumerateDirectories(root, "scripts", TopLevel)
                        .SelectMany(scripts => Directory.EnumerateFiles(scripts, "*.pex", Recursive)))
                    .ToList();
            }
            catch (DirectoryNotFoundException)
            {
                lines.Add($"{root}|changing");
                continue;
            }
            foreach (var path in files)
            {
                var info = new FileInfo(path);
                lines.Add(info.Exists ? $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : $"{path}|-1|0");
            }
        }
        return lines.OrderBy(line => line, StringComparer.OrdinalIgnoreCase).ThenBy(line => line, StringComparer.Ordinal).ToList();
    }

    public static bool Match(IReadOnlyList<string>? recorded, IEnumerable<string> roots) =>
        recorded is not null && recorded.SequenceEqual(Lines(roots), StringComparer.OrdinalIgnoreCase);
}
