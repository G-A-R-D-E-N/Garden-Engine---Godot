using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.AssetLibrary;

public static class AssetThumbnailKey
{
    public static string FileName(string path, long modifiedTime, params long[] extraStamps) =>
        Sha256Hex.OfText($"{path}|{modifiedTime}" + string.Concat(extraStamps.Select(stamp => $"|{stamp}")), 16) + ".png";
    public static string DependencyPath(string entry) =>
        entry.Split("::").FirstOrDefault(section => section.StartsWith("res://", StringComparison.Ordinal)) ?? "";
    public const int MaxDependencies = 512;

    public static long[] Stamps(string scenePath, Func<string, IEnumerable<string>> dependenciesOf, Func<string, long> modified, Func<string, long> length)
    {
        var stamps = new List<long> { length(scenePath) };
        var seen = new HashSet<string>(StringComparer.Ordinal) { scenePath };
        var pending = new Queue<string>();
        pending.Enqueue(scenePath);
        while (pending.Count > 0 && seen.Count <= MaxDependencies)
        {
            foreach (string entry in dependenciesOf(pending.Dequeue()))
            {
                string dependency = DependencyPath(entry);
                if (dependency.Length == 0 || !seen.Add(dependency)) continue;
                stamps.Add(modified(dependency));
                stamps.Add(length(dependency));
                pending.Enqueue(dependency);
            }
        }
        return stamps.ToArray();
    }
}
