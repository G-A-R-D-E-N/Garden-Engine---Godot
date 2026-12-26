using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.Editor.Assets;

public enum AssetKind
{
    Mesh,
    Material,
    Texture,
    Audio,
    Animation,
    Interface,
    Script,
    Other,
}

public sealed record AssetEntry(
    string VirtualPath,
    string SourceArchive,
    AssetKind Kind,
    ulong SizeBytes,
    string Category)
{
    public bool IsLoose => string.IsNullOrWhiteSpace(SourceArchive);

    public string FileName => Path.GetFileName(VirtualPath.Replace('\\', '/'));

    public AssetDragPayload ToDragPayload() => AssetDrawerModel.BuildDragPayload(this);
}

public sealed record AssetDragPayload(
    string VirtualPath,
    string SourceArchive,
    AssetKind Kind,
    string MimeType);

/// <summary>
/// Unified BA2 archive and loose-file asset catalog with fast fuzzy search,
/// category filtering, and drag-and-drop payload metadata.
/// </summary>
public sealed class AssetDrawerModel
{
    private readonly List<AssetEntry> _entries = [];

    public IReadOnlyList<AssetEntry> Entries => _entries;

    public ulong TotalSizeBytes => _entries.Aggregate(0UL, (sum, entry) => sum + entry.SizeBytes);

    public void Clear() => _entries.Clear();

    public void SetEntries(IEnumerable<AssetEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries.Clear();
        _entries.AddRange(entries);
    }

    public void AddEntry(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries.Add(entry);
    }

    public void AddVirtualAsset(string virtualPath, string sourceArchive, ulong sizeBytes)
    {
        string normalized = NormalizePath(virtualPath);
        AssetKind kind = ClassifyKind(normalized);
        _entries.Add(new AssetEntry(normalized, sourceArchive ?? string.Empty, kind, sizeBytes, ClassifyCategory(kind)));
    }

    public int CountByKind(AssetKind kind) => _entries.Count(e => e.Kind == kind);

    public IReadOnlyList<AssetEntry> Filter(
        string? query = null,
        AssetKind? kindFilter = null,
        string? archiveFilter = null,
        bool looseOnly = false)
    {
        IEnumerable<AssetEntry> source = _entries;

        if (kindFilter.HasValue)
            source = source.Where(e => e.Kind == kindFilter.Value);

        if (looseOnly)
            source = source.Where(e => e.IsLoose);
        else if (!string.IsNullOrWhiteSpace(archiveFilter))
            source = source.Where(e => string.Equals(e.SourceArchive, archiveFilter, StringComparison.OrdinalIgnoreCase));

        string needle = (query ?? string.Empty).Trim().Replace('\\', '/').ToLowerInvariant();
        if (needle.Length == 0)
            return source.OrderBy(e => e.VirtualPath, StringComparer.OrdinalIgnoreCase).ToList();

        return source
            .Select(entry => (entry, score: ScoreEntry(entry, needle)))
            .Where(x => x.score >= 0)
            .OrderBy(x => x.score)
            .ThenBy(x => x.entry.VirtualPath, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.entry)
            .ToList();
    }

    public IReadOnlyList<string> GetSourceArchives() =>
        _entries
            .Where(e => !e.IsLoose)
            .Select(e => e.SourceArchive)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static AssetKind ClassifyKind(string virtualPath)
    {
        string ext = Path.GetExtension(virtualPath ?? string.Empty).ToLowerInvariant();
        if (ext is ".nif" or ".btr" or ".bto") return AssetKind.Mesh;
        if (ext is ".bgsm" or ".bgem") return AssetKind.Material;
        if (ext is ".dds" or ".png" or ".tga" or ".hdr") return AssetKind.Texture;
        if (ext is ".wav" or ".xwm" or ".xwma" or ".fuz" or ".lip" or ".ogg") return AssetKind.Audio;
        if (ext == ".hkx") return AssetKind.Animation;
        if (ext is ".swf" or ".gfx") return AssetKind.Interface;
        if (ext is ".pex" or ".psc") return AssetKind.Script;
        return AssetKind.Other;
    }

    public static string ClassifyCategory(AssetKind kind)
    {
        if (kind == AssetKind.Mesh) return "Meshes";
        if (kind == AssetKind.Material) return "Materials";
        if (kind == AssetKind.Texture) return "Textures";
        if (kind == AssetKind.Audio) return "Audio";
        if (kind == AssetKind.Animation) return "Animations";
        if (kind == AssetKind.Interface) return "UI";
        if (kind == AssetKind.Script) return "Scripts";
        return "Other";
    }

    public static AssetDragPayload BuildDragPayload(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string mime = "application/x-garden-asset";
        if (entry.Kind == AssetKind.Mesh) mime = "application/x-garden-mesh";
        else if (entry.Kind == AssetKind.Material) mime = "application/x-garden-material";
        else if (entry.Kind == AssetKind.Texture) mime = "application/x-garden-texture";
        else if (entry.Kind == AssetKind.Audio) mime = "application/x-garden-audio";
        else if (entry.Kind == AssetKind.Animation) mime = "application/x-garden-animation";
        else if (entry.Kind == AssetKind.Interface) mime = "application/x-garden-interface";
        else if (entry.Kind == AssetKind.Script) mime = "application/x-garden-script";
        return new AssetDragPayload(entry.VirtualPath, entry.SourceArchive, entry.Kind, mime);
    }

    public static string NormalizePath(string path) =>
        (path ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');

    public static int ScoreEntry(AssetEntry entry, string lowerNeedle)
    {
        string path = entry.VirtualPath.Replace('\\', '/').ToLowerInvariant();
        string fileName = Path.GetFileName(path);

        if (fileName == lowerNeedle || path == lowerNeedle) return 0;
        if (fileName.StartsWith(lowerNeedle, StringComparison.Ordinal)) return 1;
        if (fileName.Contains(lowerNeedle, StringComparison.Ordinal)) return 2;
        if (path.Contains(lowerNeedle, StringComparison.Ordinal)) return 3;

        // Ordered subsequence match across the filename first, then full path.
        if (IsSubsequence(fileName, lowerNeedle)) return 4;
        if (IsSubsequence(path, lowerNeedle)) return 5;
        return -1;
    }

    private static bool IsSubsequence(string haystack, string needle)
    {
        int ni = 0;
        for (int hi = 0; hi < haystack.Length && ni < needle.Length; hi++)
        {
            if (haystack[hi] == needle[ni]) ni++;
        }
        return ni == needle.Length;
    }
}
