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
        int highest = HighestBone(clip.TrackBoneIndices);
        if (highest < 0) return null;

        bool hasOriginalName = !string.IsNullOrEmpty(clip.OriginalSkeletonName);
        int fitCount = 0;
        string? singleFit = null;
        int nameMatchCount = 0;
        string? singleNameMatch = null;
        bool anyUnreadable = false;
        for (int i = 0; i < candidates.Count; i++)
        {
            string path = candidates[i];
            if (identityOf(path) is not { } skeleton)
            {
                anyUnreadable = true;
                continue;
            }
            if (skeleton.BoneCount <= highest) continue;
            fitCount++;
            singleFit = path;
            if (hasOriginalName && skeleton.Name.Equals(clip.OriginalSkeletonName, StringComparison.OrdinalIgnoreCase))
            {
                nameMatchCount++;
                singleNameMatch = path;
            }
        }

        if (nameMatchCount == 1) return singleNameMatch;
        return fitCount == 1 && !anyUnreadable ? singleFit : null;
    }

    public static string? PickByName(IReadOnlyList<string> skeletons, ClipBinding clip, Func<string, SkeletonIdentity?> identityOf)
    {
        int highest = HighestBone(clip.TrackBoneIndices);
        if (highest < 0 || string.IsNullOrEmpty(clip.OriginalSkeletonName)) return null;

        int matchCount = 0;
        string? match = null;
        for (int i = 0; i < skeletons.Count; i++)
        {
            if (identityOf(skeletons[i]) is not { } skeleton) continue;
            if (skeleton.BoneCount <= highest) continue;
            if (!skeleton.Name.Equals(clip.OriginalSkeletonName, StringComparison.OrdinalIgnoreCase)) continue;
            matchCount++;
            match = skeletons[i];
        }
        return matchCount == 1 ? match : null;
    }

    public static string? PickNamed(IReadOnlyList<string> named, ClipBinding clip, Func<string, SkeletonIdentity?> identityOf)
    {
        int needed = HighestBone(clip.TrackBoneIndices) + 1;
        if (needed == 0) return null;
        var fits = new List<(string Path, int Bones)>(named.Count);
        foreach (string path in named)
        {
            if (identityOf(path) is not { } skeleton) return null;
            if (skeleton.BoneCount >= needed) fits.Add((path, skeleton.BoneCount));
        }
        if (fits.Count > 1) fits.RemoveAll(fit => fit.Bones != needed);
        return fits.Count == 1 ? fits[0].Path : null;
    }

    public static string? Choose(
        IReadOnlyList<string> folderCandidates,
        IReadOnlyList<string> allSkeletons,
        ClipBinding? clip,
        Func<string, SkeletonIdentity?> identityOf,
        IReadOnlyList<string>? raceSkeletons = null)
    {
        if (folderCandidates.Count == 1) return folderCandidates[0];
        if (clip is null) return null;
        string? picked = folderCandidates.Count == 0
            ? PickByName(allSkeletons, clip, identityOf)
            : Pick(folderCandidates, clip, identityOf);
        return picked ?? (raceSkeletons is null ? null : PickNamed(raceSkeletons, clip, identityOf));
    }

    private static int HighestBone(int[] indices)
    {
        if (indices.Length == 0 || indices[0] < 0) return -1;
        int highest = indices[0];
        for (int i = 1; i < indices.Length; i++)
        {
            if (indices[i] < 0) return -1;
            if (indices[i] > highest) highest = indices[i];
        }
        return highest;
    }
}
