using System;
using System.IO;

namespace OpenCommonwealth.Core;

public static class InteriorNpcSpawnPolicy
{
    public const int DefaultSmallCellImmediateCap = 4;
    public const int DefaultDenseCellImmediateCount = 2;
    public const int DefaultPerFrameMaxSpawns = 2;
    public const double DefaultPerFrameBudgetMs = 4.0;
    public const int DefaultMaxPreloadWaitFrames = 180;

    public static bool ShouldTimeSliceCell(
        int markerCount,
        bool hasLiveTree,
        int smallCellImmediateCap = DefaultSmallCellImmediateCap) =>
        hasLiveTree && markerCount > Math.Max(0, smallCellImmediateCap);

    public static bool ShouldDeferInitialMarker(
        int totalMarkers,
        bool hasLiveTree,
        bool rigCachedInMemory,
        int spawnedSoFar,
        double elapsedMs,
        int smallCellImmediateCap = DefaultSmallCellImmediateCap,
        int denseCellImmediateCount = DefaultDenseCellImmediateCount,
        double frameBudgetMs = DefaultPerFrameBudgetMs)
    {
        if (!ShouldTimeSliceCell(totalMarkers, hasLiveTree, smallCellImmediateCap))
            return false;
        if (!rigCachedInMemory)
            return true;
        if (spawnedSoFar >= Math.Max(0, denseCellImmediateCount))
            return true;
        return spawnedSoFar > 0 && elapsedMs >= Math.Max(0.0, frameBudgetMs);
    }

    public static bool CanContinuePumpFrame(
        int spawnedThisFrame,
        double elapsedMs,
        int maxSpawnsPerFrame = DefaultPerFrameMaxSpawns,
        double frameBudgetMs = DefaultPerFrameBudgetMs)
    {
        if (spawnedThisFrame <= 0)
            return true;
        if (spawnedThisFrame >= Math.Max(1, maxSpawnsPerFrame))
            return false;
        return elapsedMs < Math.Max(0.0, frameBudgetMs);
    }

    public static bool ShouldWaitForPreload(
        bool inProgress,
        int waitFrames,
        int maxWaitFrames = DefaultMaxPreloadWaitFrames) =>
        inProgress && waitFrames < Math.Max(0, maxWaitFrames);
}

public static class NpcClipCachePolicy
{
    public const int MaxCachedEntries = 512;

    public static string? NormalizeKey(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
            return null;
        return entry.Trim().Replace('\\', '/');
    }

    public static string? SkeletonTag(string entry, string? skeletonEntry)
    {
        if (NormalizeKey(skeletonEntry) is not { } skeleton) return null;
        int at = entry.IndexOf("/animations/", StringComparison.OrdinalIgnoreCase);
        if (at >= 0 && skeleton.Equals($"meshes/actors/{entry[..at].Split('/')[^1]}/characterassets/skeleton.hkx", StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.ChangeExtension(skeleton, null).Replace('/', '_').ToLowerInvariant();
    }

    public static bool ShouldClearOnOverflow(int currentCount, int maxEntries = MaxCachedEntries) =>
        currentCount >= Math.Max(1, maxEntries);
}

public static class ColliderCachePolicy
{
    public static bool CanReuse(bool hasCached, long cachedStamp, long currentStamp) =>
        hasCached && cachedStamp == currentStamp;
}
