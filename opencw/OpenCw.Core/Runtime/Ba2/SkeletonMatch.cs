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
            string normPath = NormalizeSlashes(path);
            ReadOnlySpan<char> skelSpan = normPath.AsSpan();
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
            else if (shared == best && below == bestBelow && !ContainsNormalizedIgnoreCase(found, normPath))
                found.Add(path);
        }

        return found;
    }

    public static List<string> CandidatesWithBaseFallback(string animEntryPath, IReadOnlyCollection<string> skeletonPaths) =>
        PreferConventional(FolderCandidates(animEntryPath, skeletonPaths));

    private static List<string> PreferConventional(List<string> found)
    {
        var conventional = found.FindAll(path => HkxKindRules.IsConventionalSkeleton(NormalizeSlashes(path)));
        return conventional.Count > 0 ? conventional : found;
    }

    private static List<string> FolderCandidates(string animEntryPath, IReadOnlyCollection<string> skeletonPaths)
    {
        var found = Candidates(animEntryPath, skeletonPaths);
        if (!TryBaseActor(NormalizeSlashes(animEntryPath), out string dlcActorPrefix, out string basePath)) return found;
        foreach (var path in found)
        {
            if (NormalizeSlashes(path).StartsWith(dlcActorPrefix, StringComparison.OrdinalIgnoreCase)) return found;
        }
        var fromBase = Candidates(basePath, skeletonPaths);
        return fromBase.Count > 0 ? fromBase : found;
    }

    private static bool TryBaseActor(string normAnim, out string dlcActorPrefix, out string basePath)
    {
        const string actors = "meshes/actors/";
        dlcActorPrefix = basePath = "";
        if (!normAnim.StartsWith(actors, StringComparison.OrdinalIgnoreCase)) return false;
        int dlcEnd = normAnim.IndexOf('/', actors.Length);
        if (dlcEnd < 0 || !IsAddOnFolder(normAnim.AsSpan(actors.Length, dlcEnd - actors.Length))) return false;
        int actorEnd = normAnim.IndexOf('/', dlcEnd + 1);
        if (actorEnd < 0) return false;
        dlcActorPrefix = normAnim[..(actorEnd + 1)];
        basePath = actors + normAnim[(dlcEnd + 1)..];
        return true;
    }

    private static bool IsAddOnFolder(ReadOnlySpan<char> name)
    {
        int creationClub = name.IndexOf("fo4", StringComparison.OrdinalIgnoreCase);
        ReadOnlySpan<char> number = name.StartsWith("dlc", StringComparison.OrdinalIgnoreCase) ? name[3..]
            : creationClub > 0 ? name[(creationClub + 3)..]
            : default;
        return number.Length > 0 && number.IndexOfAnyExceptInRange('0', '9') < 0;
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

    private static string NormalizeSlashes(string path) =>
        path.Contains('\\') ? path.Replace('\\', '/') : path;

    private static bool ContainsNormalizedIgnoreCase(List<string> list, string normalizedValue)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (NormalizeSlashes(list[i]).Equals(normalizedValue, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

public enum HkxItemKind
{
    Skeleton,
    Clip,
    NotAnItem,
}

public readonly record struct HkxObjects(bool Skeleton, bool Animation, bool Project, bool Character, bool Behavior);

public static class HkxKindRules
{
    public static HkxItemKind Classify(string entry, HkxObjects objects)
    {
        if (objects.Skeleton) return HkxItemKind.Skeleton;
        if (objects.Animation) return HkxItemKind.Clip;
        if (objects.Project || objects.Character || objects.Behavior) return HkxItemKind.NotAnItem;
        return ByName(entry);
    }

    public static bool IsConventionalSkeleton(string entry) => entry.EndsWith("/skeleton.hkx", StringComparison.Ordinal);

    public static HkxItemKind ByName(string entry)
    {
        if (IsConventionalSkeleton(entry)) return HkxItemKind.Skeleton;
        bool behavior = entry.EndsWith("behavior.hkx", StringComparison.Ordinal) || entry.Contains("/behaviors/", StringComparison.Ordinal);
        return behavior ? HkxItemKind.NotAnItem : HkxItemKind.Clip;
    }
}
