using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

internal static class HkxArchiveIndex
{
    private static readonly object Gate = new();
    private static int _sessionId = -1;
    private static Task<string[]>? _buildTask;
    private static string[]? _sortedPaths;

    internal static void PrewarmAsync(int sessionId)
    {
        if (!GameLoader.HasLoadOrder) return;
        lock (Gate)
        {
            if (_sessionId == sessionId && (_sortedPaths is not null || _buildTask is not null))
                return;
            _sessionId = sessionId;
            _sortedPaths = null;
            _buildTask = Task.Run(() => BuildIndex(sessionId));
        }
    }

    internal static IReadOnlyList<string> ListUnder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !GameLoader.HasLoadOrder)
            return Array.Empty<string>();

        string normalized = NormalizeFolder(folder);
        if (!normalized.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(normalized, "meshes", StringComparison.OrdinalIgnoreCase))
        {
            return GameLoader.RadicleArchives.List(normalized + "/", ".hkx").Select(l => l.Path).ToArray();
        }

        string[] paths = GetOrBuild(GameLoader.SessionId);
        if (paths.Length == 0)
            return Array.Empty<string>();

        string prefix = normalized + "/";
        int idx = Array.BinarySearch(paths, prefix, StringComparer.OrdinalIgnoreCase);
        if (idx < 0) idx = ~idx;

        int end = idx;
        while (end < paths.Length && paths[end].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            end++;

        int count = end - idx;
        if (count == 0)
            return Array.Empty<string>();

        var result = new string[count];
        Array.Copy(paths, idx, result, 0, count);
        return result;
    }

    private static string[] GetOrBuild(int sessionId)
    {
        Task<string[]> task;
        lock (Gate)
        {
            if (_sessionId == sessionId && _sortedPaths is not null)
                return _sortedPaths;
            if (_sessionId != sessionId || _buildTask is null)
            {
                _sessionId = sessionId;
                _sortedPaths = null;
                _buildTask = Task.Run(() => BuildIndex(sessionId));
            }
            task = _buildTask;
        }

        var built = task.GetAwaiter().GetResult();
        lock (Gate)
        {
            if (_sessionId == sessionId)
                _sortedPaths = built;
        }
        return built;
    }

    private static string[] BuildIndex(int sessionId)
    {
        if (!GameLoader.HasLoadOrder || GameLoader.SessionId != sessionId)
            return Array.Empty<string>();
        var list = GameLoader.RadicleArchives.List("meshes/", ".hkx");
        var paths = new string[list.Count];
        for (int i = 0; i < list.Count; i++)
            paths[i] = list[i].Path.Replace('\\', '/');
        Array.Sort(paths, StringComparer.OrdinalIgnoreCase);
        return paths;
    }

    private static string NormalizeFolder(string folder) =>
        folder.Replace('\\', '/').Trim().TrimEnd('/');
}
