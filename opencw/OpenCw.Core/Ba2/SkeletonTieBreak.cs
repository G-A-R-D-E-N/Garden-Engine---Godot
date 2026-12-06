using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ba2;

public sealed record SkeletonIdentity(string Name, int BoneCount);

public sealed record ClipBinding(string OriginalSkeletonName, int[] TrackBoneIndices);

public static class SkeletonTieBreak
{
    // Constraint: only Radicle-read facts decide; a tie that these facts leave open returns null so the caller reports it instead of guessing.
    public static string? Pick(IReadOnlyList<string> candidates, ClipBinding clip, Func<string, SkeletonIdentity?> identityOf)
    {
        if (clip.TrackBoneIndices.Length == 0 || clip.TrackBoneIndices.Any(i => i < 0)) return null;
        int highest = clip.TrackBoneIndices.Max();
        var fits = new List<(string Path, SkeletonIdentity Skeleton)>();
        foreach (var path in candidates)
        {
            if (identityOf(path) is not { } skeleton) return null;
            if (skeleton.BoneCount > highest) fits.Add((path, skeleton));
        }
        Narrow(fits, f => !string.IsNullOrEmpty(clip.OriginalSkeletonName)
            && f.Skeleton.Name.Equals(clip.OriginalSkeletonName, StringComparison.OrdinalIgnoreCase));
        return fits.Count == 1 ? fits[0].Path : null;
    }

    private static void Narrow(List<(string Path, SkeletonIdentity Skeleton)> fits, Func<(string Path, SkeletonIdentity Skeleton), bool> keep)
    {
        if (fits.Count < 2) return;
        var kept = fits.Where(keep).ToList();
        if (kept.Count == 0) return;
        fits.Clear();
        fits.AddRange(kept);
    }
}
