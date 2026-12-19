#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services;

namespace OpenCommonwealth.Editor;

internal static class EditorArchiveResolver
{
    private static readonly object CacheGate = new();
    private static string? _cachedAnimKey;
    private static List<string>? _cachedAnimArchives;
    private static string? _cachedMeshKey;
    private static List<string>? _cachedMeshArchives;

    public static List<string> LoadOrderArchives()
    {
        if (GameLoader.HasLoadOrder && GameLoader.DataRoots.Count > 0)
        {
            if (GameLoader.AssetRoots(GameLoader.DataRoots[0]) is { } assets && assets.Archives is { Count: > 0 } archives)
                return archives;
        }
        var root = ToolPaths.Fallout4Root();
        if (string.IsNullOrWhiteSpace(root)) return new List<string>();
        var dataFolder = Path.Combine(root, "Data");
        if (!Directory.Exists(dataFolder)) return new List<string>();
        var vanilla = GameLoader.VanillaAssetRoots(dataFolder);
        return vanilla.Archives ?? new List<string>();
    }

    public static List<string> AnimationArchives()
    {
        var loadOrder = LoadOrderArchives();
        var key = $"{GameLoader.SessionId}|{string.Join('|', loadOrder)}";
        lock (CacheGate)
        {
            if (_cachedAnimKey == key && _cachedAnimArchives is not null)
                return new List<string>(_cachedAnimArchives);
        }
        var archives = new List<string>();
        foreach (var path in loadOrder)
        {
            var scan = EditorBa2Pipeline.ScanHkx(path);
            if (scan.Succeeded && scan.Entries.Any(entry => !entry.IsSkeleton)) archives.Add(path);
        }
        lock (CacheGate)
        {
            _cachedAnimKey = key;
            _cachedAnimArchives = archives;
        }
        return new List<string>(archives);
    }

    public static List<string> MeshArchives(IReadOnlyList<string> animationBasenames)
    {
        var loadOrder = LoadOrderArchives();
        var key = $"{GameLoader.SessionId}|{string.Join('|', loadOrder)}||{string.Join('|', animationBasenames)}";
        lock (CacheGate)
        {
            if (_cachedMeshKey == key && _cachedMeshArchives is not null)
                return new List<string>(_cachedMeshArchives);
        }
        var archives = new List<string>();
        foreach (var path in loadOrder)
        {
            if (animationBasenames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)) continue;
            var scan = EditorBa2Pipeline.ScanMesh(path);
            if (scan.Succeeded && scan.Entries.Count > 0) archives.Add(path);
        }
        lock (CacheGate)
        {
            _cachedMeshKey = key;
            _cachedMeshArchives = archives;
        }
        return new List<string>(archives);
    }
}
#endif
