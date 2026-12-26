using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct RaceAnimationFolders(IReadOnlyList<string> SkeletonModels, IReadOnlyList<string> AnimationPaths);

public static class SubgraphSkeletons
{
    public static Dictionary<string, List<string>> ByAnimationFolder(IEnumerable<RaceAnimationFolders> races, IEnumerable<string> skeletons)
    {
        var present = new HashSet<string>(skeletons, StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var race in races)
        {
            var found = race.SkeletonModels
                .Select(model => Path.ChangeExtension(MeshEntry(model), ".hkx"))
                .Where(present.Contains)
                .ToList();
            foreach (var path in race.AnimationPaths)
            {
                string folder = MeshEntry(path);
                if (!folders.TryGetValue(folder, out var set))
                    folders[folder] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.UnionWith(found);
            }
        }
        return folders
            .Where(folder => folder.Value.Count > 0)
            .ToDictionary(folder => folder.Key, folder => folder.Value.Order(StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
    }

    public static List<string>? For(string clipEntry, IReadOnlyDictionary<string, List<string>> byFolder) =>
        byFolder.GetValueOrDefault(clipEntry[..Math.Max(0, clipEntry.LastIndexOf('/'))]);

    public static List<string>? ForUnresolved(string clipEntry, IReadOnlyList<string> candidates, Lazy<Dictionary<string, List<string>>> byFolder) =>
        candidates.Count == 1 ? null : For(clipEntry, byFolder.Value);

    private static string MeshEntry(string recordPath) =>
        "meshes/" + recordPath.Replace('\\', '/').Trim('/').ToLowerInvariant();
}
