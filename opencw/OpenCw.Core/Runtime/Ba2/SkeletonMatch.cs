using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Ba2;

public static class SkeletonMatch
{
    public static string? Find(string animEntryPath, IEnumerable<string> skeletonPaths)
    {
        var candidates = Candidates(animEntryPath, skeletonPaths);
        return candidates.Count == 1 ? candidates[0] : null;
    }

    public static List<string> Candidates(string animEntryPath, IEnumerable<string> skeletonPaths)
    {
        string normAnim = animEntryPath.Contains('\\') ? animEntryPath.Replace('\\', '/') : animEntryPath;
        int required = normAnim.StartsWith("meshes/actors/", StringComparison.OrdinalIgnoreCase) ? 3 : 2;
        int best = required - 1, bestBelow = int.MaxValue;
        var found = new List<string>();
        ReadOnlySpan<char> animSpan = normAnim.AsSpan();

        foreach (var path in skeletonPaths)
        {
            ReadOnlySpan<char> skelSpan = path.AsSpan();
            int shared = SharedDirectories(animSpan, skelSpan);
            if (shared < required) continue;
            int below = CountSlashes(skelSpan) - shared;
            if (shared > best || (shared == best && below < bestBelow))
            {
                best = shared;
                bestBelow = below;
                found.Clear();
                found.Add(path);
            }
            else if (shared == best && below == bestBelow && !ContainsIgnoreCase(found, path))
                found.Add(path);
        }

        return found;
    }

    private static int SharedDirectories(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        int aStart = 0;
        int bStart = 0;
        int match = 0;
        while (true)
        {
            int aRel = a[aStart..].IndexOf('/');
            int bRel = b[bStart..].IndexOf('/');
            if (aRel < 0 || bRel < 0) break;
            if (!a.Slice(aStart, aRel).Equals(b.Slice(bStart, bRel), StringComparison.OrdinalIgnoreCase)) break;
            match++;
            aStart += aRel + 1;
            bStart += bRel + 1;
        }
        return match;
    }

    private static int CountSlashes(ReadOnlySpan<char> s)
    {
        int count = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '/') count++;
        }
        return count;
    }

    private static bool ContainsIgnoreCase(List<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Equals(value, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
