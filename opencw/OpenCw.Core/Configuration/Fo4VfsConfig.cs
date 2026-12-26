using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services;

public sealed class Fo4ArchiveConfig
{
    public Fo4ArchiveConfig(IReadOnlyList<string> startUpArchives, IReadOnlyList<string> archiveList,
        IReadOnlyList<string> archiveList2, bool? invalidateOlderFiles,
        IReadOnlyList<string>? indexFiles = null, IReadOnlyList<string>? archive2List = null)
    {
        StartUpArchives = startUpArchives;
        ArchiveList = archiveList;
        ArchiveList2 = archiveList2;
        InvalidateOlderFiles = invalidateOlderFiles;
        IndexFiles = indexFiles ?? Array.Empty<string>();
        Archive2List = archive2List ?? Array.Empty<string>();
    }

    public IReadOnlyList<string> StartUpArchives { get; }
    public IReadOnlyList<string> ArchiveList { get; }
    public IReadOnlyList<string> ArchiveList2 { get; }
    public IReadOnlyList<string> IndexFiles { get; }
    public IReadOnlyList<string> Archive2List { get; }
    public bool? InvalidateOlderFiles { get; }
    public bool EffectiveLooseFirst => InvalidateOlderFiles ?? true;

    public IReadOnlyList<string> IniArchives => StartUpArchives.Concat(ArchiveList).Concat(ArchiveList2)
        .Concat(IndexFiles).Concat(Archive2List)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

public static class Fo4VfsConfig
{
    public const string GameMaster = "Fallout4.esm";

    public static readonly Fo4ArchiveConfig Default = new(Array.Empty<string>(), Array.Empty<string>(),
        Array.Empty<string>(), null);

    public static Fo4ArchiveConfig Parse(IEnumerable<string> lines)
    {
        IReadOnlyList<string> startUp = Array.Empty<string>();
        IReadOnlyList<string> list = Array.Empty<string>();
        IReadOnlyList<string> list2 = Array.Empty<string>();
        IReadOnlyList<string> indexFiles = Array.Empty<string>();
        IReadOnlyList<string> archive2 = Array.Empty<string>();
        bool? invalidate = null;
        var inArchive = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('['))
            {
                inArchive = line.Contains("Archive", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inArchive) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"');
            if (key.Equals("sResourceIndexFileList", StringComparison.OrdinalIgnoreCase)) indexFiles = SplitList(value);
            else if (key.Equals("sResourceArchive2List", StringComparison.OrdinalIgnoreCase)) archive2 = SplitList(value);
            else ApplyKey(key, value, ref startUp, ref list, ref list2, ref invalidate);
        }
        return new Fo4ArchiveConfig(startUp, list, list2, invalidate, indexFiles, archive2);
    }

    private static void ApplyKey(string key, string value, ref IReadOnlyList<string> startUp,
        ref IReadOnlyList<string> list, ref IReadOnlyList<string> list2, ref bool? invalidate)
    {
        if (key.Equals("sResourceStartUpArchiveList", StringComparison.OrdinalIgnoreCase)) startUp = SplitList(value);
        else if (key.Equals("sResourceArchiveList", StringComparison.OrdinalIgnoreCase)) list = SplitList(value);
        else if (key.Equals("sResourceArchiveList2", StringComparison.OrdinalIgnoreCase)) list2 = SplitList(value);
        else if (key.Equals("bInvalidateOlderFiles", StringComparison.OrdinalIgnoreCase))
            invalidate = ParseBool(value) ?? invalidate;
    }

    public static Fo4ArchiveConfig FromListed(IEnumerable<string> names, bool? invalidateOlderFiles) =>
        new(Array.Empty<string>(), SplitList(string.Join(',', names)), Array.Empty<string>(), invalidateOlderFiles);

    private static bool? ParseBool(string value)
    {
        if (bool.TryParse(value, out var parsed)) return parsed;
        if (int.TryParse(value, out var number)) return number != 0;
        return null;
    }

    private static List<string> SplitList(string value) => value.Split(',')
        .Select(part => part.Trim().Trim('"'))
        .Where(part => part.Length > 0)
        .Select(Path.GetFileName)
        .OfType<string>()
        .Where(part => !string.IsNullOrWhiteSpace(part))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public static Fo4ArchiveConfig FromFiles(IEnumerable<string> paths) =>
        Parse(paths.Where(File.Exists).SelectMany(File.ReadLines));

    public static IReadOnlyList<string> UserIniPaths()
    {
        var directory = Fo4IniPaths.DefaultDirectory();
        // "." means no Documents folder: keep reading My Games/Fallout4 under the working directory.
        var noDocuments = directory == "." && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Fo4IniPaths.DirectoryVariable));
        var paths = Fo4IniPaths.InDirectory(noDocuments ? Path.Combine("My Games", "Fallout4") : directory);
        return new[] { paths.Ini, paths.Custom };
    }

    public static Fo4ArchiveConfig LoadUserConfig() => FromFiles(UserIniPaths());

    public static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return string.Join('/', parts);
    }

    public static List<string> OrderedArchiveNames(IReadOnlyList<string> discoveredNames,
        IReadOnlyList<string> plugins, IReadOnlyList<string> iniArchives)
    {
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in discoveredNames) byName[Path.GetFileName(name)] = Path.GetFileName(name);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var master = Path.GetFileNameWithoutExtension(GameMaster);
        var listed = new HashSet<string>(iniArchives.Select(n => Path.GetFileName(n)), StringComparer.OrdinalIgnoreCase);
        if (plugins.Any(p => Path.GetFileName(p).Equals(GameMaster, StringComparison.OrdinalIgnoreCase)))
        {
            var masterArchives = PluginArchives(byName, master).ToList();
            var listedMaster = iniArchives.Select(n => Path.GetFileName(n))
                .Where(n => masterArchives.Contains(n, StringComparer.OrdinalIgnoreCase));
            foreach (var name in masterArchives.Where(n => !listed.Contains(n)).Concat(listedMaster))
                if (byName.TryGetValue(name, out var masterName) && added.Add(masterName)) order.Add(masterName);
        }
        foreach (var name in iniArchives)
            if (byName.TryGetValue(Path.GetFileName(name), out var iniName) && added.Add(iniName))
                order.Add(iniName);
        foreach (var plugin in plugins)
            foreach (var name in PluginArchives(byName, Path.GetFileNameWithoutExtension(plugin)))
                if (added.Add(name)) order.Add(name);
        return order;
    }

    private static IEnumerable<string> PluginArchives(Dictionary<string, string> byName, string stem)
    {
        var exact = byName.Keys.Where(n => n.Equals(stem + ".ba2", StringComparison.OrdinalIgnoreCase));
        var suffixed = byName.Keys
            .Where(n => n.StartsWith(stem + " - ", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal);
        return exact.Concat(suffixed);
    }
}
