#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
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

    public void Dispose() => _archive.Dispose();
}

internal static class EditorBa2Pipeline
{
    public static EditorBa2Scan<EditorHkxEntry> ScanHkx(string path)
    {
        var scan = Ba2ExtractorService.ScanHkxEntries(path);
        return new EditorBa2Scan<EditorHkxEntry>(
            scan.Entries.Select(entry => new EditorHkxEntry(entry.RelativePath, entry.IsSkeleton)).ToList(),
            scan.Error);
    }

    public static EditorBa2Scan<string> ScanMesh(string path)
    {
        var scan = Ba2ExtractorService.ScanMeshEntries(path);
        return new EditorBa2Scan<string>(scan.Entries, scan.Error);
    }

    public static EditorBa2Archive Open(string path) => new(path);

    public static List<string> SkeletonCandidates(string animEntry, IReadOnlyList<EditorHkxEntry> entries) =>
        Ba2ExtractorService.SkeletonCandidatesInBa2(animEntry, entries
            .Select(entry => new Ba2ExtractorService.Ba2HkxEntry
            {
                RelativePath = entry.RelativePath,
                IsSkeleton = entry.IsSkeleton,
            })
            .ToList());
}
#endif
