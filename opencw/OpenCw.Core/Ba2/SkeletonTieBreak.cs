using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ba2;

public sealed record SkeletonIdentity(string Name, int BoneCount);

public sealed record ClipBinding(string OriginalSkeletonName, int[] TrackBoneIndices);

public static class SkeletonTieBreak
{
    // Constraint: only Radicle-read facts decide; a tie that these facts leave open returns null so the caller reports it instead of guessing.
    public static string? Pick(IReadOnlyList<string> candidates, ClipBinding clip, Func<string, SkeletonIdentity?> identityOf)
    {
        int[] indices = clip.TrackBoneIndices;
        if (indices.Length == 0) return null;
        int highest = indices[0];
        if (highest < 0) return null;
        for (int i = 1; i < indices.Length; i++)
        {
            int idx = indices[i];
            if (idx < 0) return null;
            if (idx > highest) highest = idx;
        }

        bool hasOriginalName = !string.IsNullOrEmpty(clip.OriginalSkeletonName);
        int fitCount = 0;
        string? singleFit = null;
        int nameMatchCount = 0;
        string? singleNameMatch = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            string path = candidates[i];
            if (identityOf(path) is not { } skeleton) return null;
            if (skeleton.BoneCount <= highest) continue;
            fitCount++;
            singleFit = path;
            if (hasOriginalName && skeleton.Name.Equals(clip.OriginalSkeletonName, StringComparison.OrdinalIgnoreCase))
            {
                nameMatchCount++;
                singleNameMatch = path;
            }
        }

        if (fitCount == 1) return singleFit;
        return fitCount > 1 && nameMatchCount == 1 ? singleNameMatch : null;
    }
}
