using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace OpenCommonwealth;

public enum NpcAnimationState
{
    Locomotion,
    IdleOnly,
    BindPose,
}

public sealed record NpcAnimationReport(NpcAnimationState State, IReadOnlyList<string> Reasons)
{
    public override string ToString() => Reasons.Count == 0 ? State.ToString() : $"{State}: {string.Join("; ", Reasons)}";
}

// Requires: no Godot or Radicle types, so the unit tests can link this file.
public static class NpcAnimationFallback
{
    public const string AnimationStateMeta = "fo4_animation_state";

    public static NpcAnimationReport Classify(string? idle, bool idleConverted, bool hasWalkOrRun, bool walkOrRunConverted, bool locomotionAttached, bool idlePlayerAttached)
    {
        if (locomotionAttached) return new NpcAnimationReport(NpcAnimationState.Locomotion, []);
        var reasons = new List<string>();
        if (string.IsNullOrEmpty(idle)) reasons.Add("no idle clip is named for this actor");
        else if (!idleConverted) reasons.Add($"idle clip {idle} is not converted");
        if (!hasWalkOrRun) reasons.Add("the clip set has no walk or run clip");
        else if (!walkOrRunConverted) reasons.Add("no walk or run clip is converted");
        return new NpcAnimationReport(idlePlayerAttached ? NpcAnimationState.IdleOnly : NpcAnimationState.BindPose, reasons);
    }
}

// Requires: main thread; cleared by NpcPuppetSpawner.ResetBakeState.
public static class NpcAnimationLedger
{
    private static readonly Dictionary<NpcAnimationState, int> Counts = new();
    private static readonly Dictionary<string, int> Reasons = new();

    public static void Record(NpcAnimationReport report)
    {
        Counts[report.State] = Count(report.State) + 1;
        foreach (var reason in report.Reasons) Reasons[reason] = Reasons.GetValueOrDefault(reason) + 1;
    }

    public static int Count(NpcAnimationState state) => Counts.GetValueOrDefault(state);

    public static int Fallbacks => Count(NpcAnimationState.IdleOnly) + Count(NpcAnimationState.BindPose);

    public static string Summary()
    {
        string header = $"locomotion={Count(NpcAnimationState.Locomotion)} idleOnly={Count(NpcAnimationState.IdleOnly)} bindPose={Count(NpcAnimationState.BindPose)}";
        if (Reasons.Count == 0) return header;
        var sorted = new List<(string Key, int Value)>(Reasons.Count);
        foreach (var kv in Reasons) sorted.Add((kv.Key, kv.Value));
        sorted.Sort(static (a, b) =>
        {
            int cmp = b.Value.CompareTo(a.Value);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Key, b.Key);
        });
        var sb = new StringBuilder(header.Length + sorted.Count * 32 + 12);
        sb.Append(header).Append(" reasons=[");
        for (int i = 0; i < sorted.Count; i++)
        {
            if (i > 0) sb.Append("; ");
            sb.Append(sorted[i].Value).Append("x ").Append(sorted[i].Key);
        }
        sb.Append(']');
        return sb.ToString();
    }

    public static void Reset()
    {
        Counts.Clear();
        Reasons.Clear();
    }
}

public static class NpcSpawnFrameBudget
{
    public const double DefaultFrameBudgetMs = 2.5;
    public const double DefaultCellSpawnBudgetMs = 4.0;
    public const int DefaultMinImmediatePerCell = 2;
    public const int DefaultMaxBakesPerFrame = 1;
    public const double DefaultMinBakeIntervalMs = 500.0;

    public static bool ShouldDeferCellMarker(
        bool deferBakes,
        int spawnedInCell,
        double elapsedMs,
        double budgetMs = DefaultFrameBudgetMs,
        int minImmediate = DefaultMinImmediatePerCell) =>
        deferBakes && spawnedInCell >= minImmediate && elapsedMs >= budgetMs;

    public static bool ShouldDeferSpawnedMarker(
        bool deferBakes,
        int spawnedInCell,
        double elapsedMs,
        double budgetMs = DefaultCellSpawnBudgetMs) =>
        deferBakes && spawnedInCell >= 1 && elapsedMs >= budgetMs;

    public static bool ShouldDeferUnbakedMarker(
        bool worldStreaming,
        int bakesThisFrame,
        int maxBakesPerFrame = DefaultMaxBakesPerFrame) =>
        worldStreaming || bakesThisFrame >= maxBakesPerFrame;

    public static bool ShouldDeferUnbakedBake(
        bool worldStreaming,
        bool soakActive,
        int bakesThisFrame,
        double msSinceLastBake,
        int maxBakesPerFrame = DefaultMaxBakesPerFrame,
        double minBakeIntervalMs = DefaultMinBakeIntervalMs) =>
        worldStreaming || soakActive || bakesThisFrame >= maxBakesPerFrame || msSinceLastBake < minBakeIntervalMs;

    public static bool CanContinuePump(
        int processedCount,
        int bakesThisFrame,
        double elapsedMs,
        double budgetMs = DefaultFrameBudgetMs,
        int maxBakesPerFrame = DefaultMaxBakesPerFrame) =>
        processedCount == 0 || (bakesThisFrame < maxBakesPerFrame && elapsedMs < budgetMs);
}

public sealed class LoopModeSlotCache<TKey, TValue>
    where TKey : class
    where TValue : class
{
    private sealed class SlotPair
    {
        public TValue? NonLoop;
        public TValue? Loop;
    }

    private readonly ConditionalWeakTable<TKey, SlotPair> _slots = new();

    public TValue GetOrAdd(TKey key, bool loop, Func<TValue, bool> isValid, Func<TKey, bool, TValue> factory)
    {
        var pair = _slots.GetOrCreateValue(key);
        var cached = loop ? pair.Loop : pair.NonLoop;
        if (cached is not null && isValid(cached)) return cached;
        var built = factory(key, loop);
        if (loop) pair.Loop = built;
        else pair.NonLoop = built;
        return built;
    }
}
