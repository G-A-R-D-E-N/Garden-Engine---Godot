using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Hkx;

/// <summary>
/// Canonical case-insensitive bone resolution shared across eyes, voice/lip, hair,
/// head-tracking, and skinning so skeletons using either "Head" or "HEAD" never silently return -1.
/// </summary>
public static class ActorBoneLookup
{
    public const string CanonicalHeadBone = "Head";

    private static readonly string[] HeadBoneCandidates = ["Head", "HEAD"];
    private static readonly string[] NeckBoneCandidates = ["Neck", "NECK"];

    public static int FindBoneIndex(IReadOnlyList<string> boneNames, string targetName)
    {
        if (boneNames is null || string.IsNullOrWhiteSpace(targetName)) return -1;
        for (int i = 0; i < boneNames.Count; i++)
        {
            if (string.Equals(boneNames[i], targetName, StringComparison.Ordinal))
                return i;
        }
        for (int i = 0; i < boneNames.Count; i++)
        {
            if (string.Equals(boneNames[i], targetName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    public static int FindBoneIndex(IReadOnlyList<string> boneNames, params string[] candidates)
    {
        if (boneNames is null || candidates is null || candidates.Length == 0) return -1;
        for (int c = 0; c < candidates.Length; c++)
        {
            var candidate = candidates[c];
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            for (int i = 0; i < boneNames.Count; i++)
            {
                if (string.Equals(boneNames[i], candidate, StringComparison.Ordinal))
                    return i;
            }
        }
        for (int c = 0; c < candidates.Length; c++)
        {
            var candidate = candidates[c];
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            for (int i = 0; i < boneNames.Count; i++)
            {
                if (string.Equals(boneNames[i], candidate, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }

    public static bool TryFindHeadBone(IReadOnlyList<string> boneNames, out int index, out string boneName)
    {
        index = FindBoneIndex(boneNames, HeadBoneCandidates);
        if (index >= 0)
        {
            boneName = boneNames[index];
            return true;
        }
        boneName = string.Empty;
        return false;
    }

    public static int FindHeadBoneIndex(IReadOnlyList<string> boneNames) =>
        FindBoneIndex(boneNames, HeadBoneCandidates);

    public static int FindNeckBoneIndex(IReadOnlyList<string> boneNames) =>
        FindBoneIndex(boneNames, NeckBoneCandidates);

    public static bool TryFindHeadBone(Func<string, int> findExact, int boneCount, Func<int, string> getBoneName, out int index, out string boneName)
    {
        if (findExact is not null)
        {
            for (int i = 0; i < HeadBoneCandidates.Length; i++)
            {
                int found = findExact(HeadBoneCandidates[i]);
                if (found >= 0)
                {
                    index = found;
                    boneName = getBoneName is not null && found < boneCount ? getBoneName(found) : HeadBoneCandidates[i];
                    return true;
                }
            }
        }
        if (getBoneName is not null && boneCount > 0)
        {
            for (int i = 0; i < boneCount; i++)
            {
                var name = getBoneName(i);
                if (string.Equals(name, CanonicalHeadBone, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    boneName = name;
                    return true;
                }
            }
        }
        index = -1;
        boneName = string.Empty;
        return false;
    }

    public static int FindBoneIndex(Func<string, int> findExact, int boneCount, Func<int, string> getBoneName, params string[] candidates)
    {
        if (candidates is null || candidates.Length == 0) return -1;
        if (findExact is not null)
        {
            for (int c = 0; c < candidates.Length; c++)
            {
                var candidate = candidates[c];
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                int found = findExact(candidate);
                if (found >= 0) return found;
            }
        }
        if (getBoneName is not null && boneCount > 0)
        {
            for (int c = 0; c < candidates.Length; c++)
            {
                var candidate = candidates[c];
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                for (int i = 0; i < boneCount; i++)
                {
                    if (string.Equals(getBoneName(i), candidate, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
            }
        }
        return -1;
    }
}
