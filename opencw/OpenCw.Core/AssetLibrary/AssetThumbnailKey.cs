using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenCommonwealth.Services.AssetLibrary;

public static class AssetThumbnailKey
{
    public static string FileName(string path, long modifiedTime, params long[] extraStamps)
    {
        var sb = new StringBuilder(path.Length + 32 + extraStamps.Length * 16);
        sb.Append(path).Append('|').Append(modifiedTime.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < extraStamps.Length; i++)
            sb.Append('|').Append(extraStamps[i].ToString(CultureInfo.InvariantCulture));
        return Sha256Hex.OfText(sb.ToString(), 16) + ".png";
    }

    public static string DependencyPath(string entry)
    {
        ReadOnlySpan<char> span = entry.AsSpan();
        while (true)
        {
            int sep = span.IndexOf("::", StringComparison.Ordinal);
            ReadOnlySpan<char> section = sep < 0 ? span : span[..sep];
            if (section.StartsWith("res://", StringComparison.Ordinal)) return section.ToString();
            if (sep < 0) return "";
            span = span[(sep + 2)..];
        }
    }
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
