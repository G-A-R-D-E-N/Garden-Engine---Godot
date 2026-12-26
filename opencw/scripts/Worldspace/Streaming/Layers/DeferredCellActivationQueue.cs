using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class DeferredCellActivation
{
    public Node? Host { get; init; }
    public required Node3D Root { get; init; }
    public required WaterStreamingLayer WaterLayer { get; init; }
    public required bool SpawnActors { get; init; }
    public required bool MapActive { get; set; }
    public bool RunScripts { get; set; }
    public bool TreeProcessed { get; set; }
    public bool ActorsSpawned { get; set; }
    public int CosmeticStage { get; set; }
    public LiveCellBuild? LiveBuild { get; init; }
    public Func<bool>? CanContinueLiveAttach { get; init; }
    public Action? OnLiveComplete { get; init; }
    public bool CosmeticsProcessed => CosmeticStage >= DeferredCellActivationQueue.CosmeticStageCount;
}

public static class DeferredCellActivationQueue
{
    public const int CosmeticStageCount = 6;

    private static readonly Queue<DeferredCellActivation> Pending = new();

    public static int PendingCount => Pending.Count;

    public static int PendingCountForHost(Node host)
    {
        int count = 0;
        foreach (var item in Pending)
        {
            if (ReferenceEquals(item.Host, host))
                count++;
        }
        return count;
    }

    public static int PendingCriticalCountForHost(Node host)
    {
        int count = 0;
        foreach (var item in Pending)
        {
            if (ReferenceEquals(item.Host, host) && (!item.TreeProcessed || !item.ActorsSpawned))
                count++;
        }
        return count;
    }

    internal static void Enqueue(DeferredCellActivation item) => Pending.Enqueue(item);

    public static void Clear()
    {
        while (Pending.Count > 0) Pending.Dequeue().LiveBuild?.FreeDetached();
    }

    public static void ClearForHost(Node host)
    {
        if (Pending.Count == 0) return;
        int count = Pending.Count;
        for (int i = 0; i < count; i++)
        {
            var item = Pending.Dequeue();
            if (!ReferenceEquals(item.Host, host)) Pending.Enqueue(item);
            else item.LiveBuild?.FreeDetached();
        }
    }

    public static void CancelRoot(Node root)
    {
        if (Pending.Count == 0) return;
        int count = Pending.Count;
        for (int i = 0; i < count; i++)
        {
            var item = Pending.Dequeue();
            if (!ReferenceEquals(item.Root, root)) Pending.Enqueue(item);
            else item.LiveBuild?.FreeDetached();
        }
    }

    internal enum DrainStep { NotHandled, Continue, Break }

    internal static bool Drain(
        double budgetMs,
        bool deferCosmetics,
        Action<Node, WaterStreamingLayer> processTree,
        Action<Node3D, bool, bool> spawnActors,
        Action<Node3D> notifyRestoring,
        Action<Node, bool, int> processCosmeticStage)
    {
        if (Pending.Count == 0) return true;
        long startTicks = Stopwatch.GetTimestamp();
        int steps = 0;
        int deferred = 0;
        while (Pending.Count > 0 && (steps == 0 || Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds < budgetMs))
        {
            var item = Pending.Peek();
            var treeState = CheckItemTreeState(item, ref deferred);
            if (treeState == DrainStep.Continue) continue;
            if (treeState == DrainStep.Break) break;

            var liveStep = TryFinishLiveAttach(item, budgetMs, startTicks, ref steps, ref deferred);
            if (liveStep == DrainStep.Continue) continue;
            if (liveStep == DrainStep.Break) break;

            if (!item.TreeProcessed)
            {
                processTree(item.Root, item.WaterLayer);
                item.TreeProcessed = true;
                steps++;
                deferred = 0;
                continue;
            }
            if (!item.ActorsSpawned)
            {
                spawnActors(item.Root, item.SpawnActors, item.MapActive);
                if (!Engine.IsEditorHint()) notifyRestoring(item.Root);
                item.ActorsSpawned = true;
                steps++;
                deferred = 0;
                continue;
            }
            if (deferCosmetics) break;
            if (steps > 0 && Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds >= budgetMs * 0.5) break;
            if (!TryAdvanceCosmetics(item, processCosmeticStage, ref steps, ref deferred)) break;
        }
        return Pending.Count == 0;
    }

    private static DrainStep CheckItemTreeState(DeferredCellActivation item, ref int deferred)
    {
        if (!GodotObject.IsInstanceValid(item.Root) || (item.Host != null && !GodotObject.IsInstanceValid(item.Host)))
        {
            item.LiveBuild?.FreeDetached();
            Pending.Dequeue();
            return DrainStep.Continue;
        }
        if (item.Root.IsInsideTree()) return DrainStep.NotHandled;
        if (item.LiveBuild != null || (item.Host != null && !item.Host.IsInsideTree()))
        {
            deferred++;
            if (deferred >= Pending.Count) return DrainStep.Break;
            Pending.Enqueue(Pending.Dequeue());
            return DrainStep.Continue;
        }
        Pending.Dequeue();
        return DrainStep.Continue;
    }

    internal static DrainStep TryFinishLiveAttach(
        DeferredCellActivation item,
        double budgetMs,
        long startTicks,
        ref int steps,
        ref int deferred)
    {
        if (item.LiveBuild is not { } liveBuild || liveBuild.IsComplete) return DrainStep.NotHandled;
        if (item.CanContinueLiveAttach != null && !item.CanContinueLiveAttach())
        {
            liveBuild.FreeDetached();
            CancelRoot(item.Root);
            return DrainStep.Continue;
        }
        LiveCellStreaming.AttachChildBatch(item.Root, liveBuild, LiveCellStreaming.DefaultChildrenPerStep, budgetMs, startTicks);
        steps++;
        deferred = 0;
        if (!liveBuild.IsComplete) return DrainStep.Break;
        liveBuild.ReleaseContainer();
        item.OnLiveComplete?.Invoke();
        return DrainStep.Continue;
    }

    private static bool TryAdvanceCosmetics(
        DeferredCellActivation item,
        Action<Node, bool, int> processCosmeticStage,
        ref int steps,
        ref int deferred)
    {
        if (item.CosmeticStage >= CosmeticStageCount)
        {
            Pending.Dequeue();
            return true;
        }
        if (item.CosmeticStage == CosmeticStageCount - 1
            && item.Root.GetParent() is WorldspaceStreamer ws
            && !ws.LoadingMode
            && ws.IsCellFading(item.Root))
        {
            deferred++;
            if (deferred >= Pending.Count) return false;
            Pending.Enqueue(Pending.Dequeue());
            return true;
        }
        processCosmeticStage(item.Root, item.RunScripts, item.CosmeticStage);
        item.CosmeticStage++;
        steps++;
        deferred = 0;
        if (item.CosmeticStage >= CosmeticStageCount)
            Pending.Dequeue();
        return true;
    }

    public static bool ShouldDeferPostProcess(bool loadingMode, double elapsedMs, double budgetMs) =>
        !loadingMode && elapsedMs >= budgetMs;
}
