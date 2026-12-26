#if TOOLS
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ba2;

namespace OpenCommonwealth.Editor;

internal readonly record struct EditorHkxEntry(string RelativePath, bool IsSkeleton);

internal sealed record EditorBa2Scan<T>(List<T> Entries, string? Error)
{
    public bool Succeeded => Error == null;
}

internal sealed class EditorBa2Archive : IDisposable
{
    private readonly Ba2EntryExtractor _archive;

    internal EditorBa2Archive(string path) => _archive = new Ba2EntryExtractor(path);

    public string Extract(string entryPath, string outputDir) => _archive.Extract(entryPath, outputDir);

    public byte[] ReadBytes(string entryPath) => _archive.ReadBytes(entryPath);

    public void Dispose() => _archive.Dispose();
}

internal static class EditorBa2Pipeline
{
    public static EditorBa2Scan<EditorHkxEntry> ScanHkx(string path)
    {
        var scan = Ba2ExtractorService.ScanHkxEntries(path);
        var entries = new List<EditorHkxEntry>(scan.Entries.Count);
        for (var i = 0; i < scan.Entries.Count; i++)
        {
            var entry = scan.Entries[i];
            entries.Add(new EditorHkxEntry(entry.RelativePath, entry.IsSkeleton));
        }
        return new EditorBa2Scan<EditorHkxEntry>(entries, scan.Error);
    }

    public static EditorBa2Scan<string> ScanMesh(string path)
    {
        var scan = Ba2ExtractorService.ScanMeshEntries(path);
        return new EditorBa2Scan<string>(scan.Entries, scan.Error);
    }

    public static EditorBa2Archive Open(string path) => new(path);

    public static List<string> SkeletonCandidates(string animEntry, IReadOnlyList<EditorHkxEntry> entries)
    {
        var ba2Entries = new List<Ba2ExtractorService.Ba2HkxEntry>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            ba2Entries.Add(new Ba2ExtractorService.Ba2HkxEntry
            {
                RelativePath = entry.RelativePath,
                IsSkeleton = entry.IsSkeleton,
            });
        }
        return Ba2ExtractorService.SkeletonCandidatesInBa2(animEntry, ba2Entries);
    }
}
#endif
