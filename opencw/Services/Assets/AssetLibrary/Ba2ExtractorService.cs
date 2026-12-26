using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Ui.Ba2;
using Ba2Archive = Radicle.Interop.Ba2Archive;

namespace OpenCommonwealth.Services.Ba2;

public sealed record Ba2Scan<T>(List<T> Entries, string? Error)
{
    public bool Succeeded => Error == null;
}

public class Ba2ExtractorService
{
    public class Ba2HkxEntry
    {
        public string RelativePath { get; set; } = "";
        public bool IsSkeleton { get; set; }
    }

    public static List<Ba2HkxEntry> GetBa2HkxEntries(string ba2Path) => ScanHkxEntries(ba2Path).Entries;

    public static List<string> GetBa2MeshEntries(string ba2Path) => ScanMeshEntries(ba2Path).Entries;

    public static Ba2Scan<Ba2HkxEntry> ScanHkxEntries(string ba2Path)
    {
        var raw = ListEntries(ba2Path, ".hkx", "Ba2Extractor.GetEntries");
        var entries = raw.Entries.Select(p => new Ba2HkxEntry { RelativePath = p, IsSkeleton = IsSkeletonPath(p) }).ToList();
        return new Ba2Scan<Ba2HkxEntry>(entries, raw.Error);
    }

    public static Ba2Scan<string> ScanMeshEntries(string ba2Path) => ListEntries(ba2Path, ".nif", "Ba2Extractor.GetMeshEntries");

    public static bool IsSkeletonPath(string entryPath) =>
        Path.GetFileName(entryPath.Replace('\\', '/')).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase);

    private static Ba2Scan<string> ListEntries(string ba2Path, string extension, string operation)
    {
        var results = new List<string>();
        if (!File.Exists(ba2Path)) return new Ba2Scan<string>(results, $"BA2 archive not found: {ba2Path}");

        try
        {
            using var reader = Ba2Archive.Open(ba2Path);
            foreach (var file in reader.Entries)
            {
                string pathStr = file.Path;
                if (pathStr.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(pathStr.Replace('\\', '/'));
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Exception(operation, ex);
            return new Ba2Scan<string>(results, ex.Message);
        }

        return new Ba2Scan<string>(results, null);
    }

    // Constraint: every runtime read of a game file resolves through the session's load order (loose overrides, then archives in order), never one hard-coded archive.
    public static byte[] ReadEntry(string entryPath) =>
        TextureService.FindDataFile(Fo4VfsConfig.Normalize(entryPath))?.Read()
        ?? throw new FileNotFoundException($"Entry '{entryPath}' is not in the load order's archives or loose files.");

    public static string ExtractEntry(string entryPath, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        string destPath = Path.Combine(outputDir, Path.GetFileName(entryPath.Replace('\\', '/')));
        File.WriteAllBytes(destPath, ReadEntry(entryPath));
        return destPath;
    }

    public static string ExtractEntryNative(string ba2Path, string entryPath, string outputDir)
    {
        using var extractor = new Ba2EntryExtractor(ba2Path);
        return extractor.Extract(entryPath, outputDir);
    }

    public static string? FindMatchingSkeletonInBa2(string animEntryPath, List<Ba2HkxEntry> allEntries) =>
        SkeletonMatch.Find(animEntryPath, SkeletonPaths(allEntries));

    public static List<string> SkeletonCandidatesInBa2(string animEntryPath, List<Ba2HkxEntry> allEntries) =>
        SkeletonMatch.Candidates(animEntryPath, SkeletonPaths(allEntries));

    private static IEnumerable<string> SkeletonPaths(List<Ba2HkxEntry> allEntries) =>
        allEntries.Where(e => e.IsSkeleton).Select(e => e.RelativePath);
}

public sealed class Ba2EntryExtractor : IDisposable
{
    private readonly string _ba2Path;
    private readonly Ba2Archive _reader;
    private Dictionary<string, int>? _index;

    public Ba2EntryExtractor(string ba2Path)
    {
        if (!File.Exists(ba2Path)) throw new FileNotFoundException($"BA2 archive not found: {ba2Path}");
        _ba2Path = ba2Path;
        _reader = Ba2Archive.Open(ba2Path);
    }

    public byte[] ReadBytes(string entryPath) => _reader.Extract(EntryNumber(entryPath));

    private int EntryNumber(string entryPath)
    {
        _index ??= BuildIndex();
        return _index.TryGetValue(Normalize(entryPath), out int entryNumber)
            ? entryNumber
            : throw new FileNotFoundException($"Entry '{entryPath}' not found in archive '{_ba2Path}'");
    }

    public string Extract(string entryPath, string outputDir)
    {
        string normEntry = Normalize(entryPath);
        int entryNumber = EntryNumber(entryPath);
        string destPath = Path.GetFullPath(Path.Combine(outputDir, normEntry.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathContainment.IsInside(outputDir, destPath))
        {
            throw new InvalidDataException($"Entry '{entryPath}' would be extracted outside '{outputDir}'");
        }

        byte[] bytes = _reader.Extract(entryNumber);
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        File.WriteAllBytes(destPath, bytes);
        return destPath;
    }

    public void Dispose() => _reader.Dispose();

    private Dictionary<string, int> BuildIndex()
    {
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, number) in _reader.Entries.Select((e, i) => (e.Path, i)))
        {
            index.TryAdd(Normalize(path), number);
        }
        return index;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim('/');
}
