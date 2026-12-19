using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class DeferredCellActivation
{
    public required Node3D Root { get; init; }
    public required WaterStreamingLayer WaterLayer { get; init; }
    public required bool SpawnActors { get; init; }
    public required bool MapActive { get; init; }
    public bool RunScripts { get; init; }
    public bool TreeProcessed { get; set; }
    public bool ActorsSpawned { get; set; }
    public int CosmeticStage { get; set; }
    public bool CosmeticsProcessed => CosmeticStage >= DeferredCellActivationQueue.CosmeticStageCount;
}

public static class DeferredCellActivationQueue
{
    public const int CosmeticStageCount = 6;

    private static readonly Queue<DeferredCellActivation> Pending = new();

    public static int PendingCount => Pending.Count;

    internal static void Enqueue(DeferredCellActivation item) => Pending.Enqueue(item);

    public static void Clear() => Pending.Clear();

    internal static bool Drain(
        double budgetMs,
        bool loadingMode,
        Action<Node, WaterStreamingLayer> processTree,
        Action<Node3D, bool, bool> spawnActors,
        Action<Node3D> notifyRestoring,
        Action<Node, bool, int> processCosmeticStage)
    {
        if (Pending.Count == 0) return true;
        long startTicks = Stopwatch.GetTimestamp();
        int steps = 0;
        while (Pending.Count > 0 && (steps == 0 || Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds < budgetMs))
        {
            var item = Pending.Peek();
            if (!GodotObject.IsInstanceValid(item.Root) || !item.Root.IsInsideTree())
            {
                Pending.Dequeue();
                continue;
            }
            if (!item.TreeProcessed)
            {
                processTree(item.Root, item.WaterLayer);
                item.TreeProcessed = true;
                steps++;
                continue;
            }
            if (!item.ActorsSpawned)
            {
                spawnActors(item.Root, item.SpawnActors, item.MapActive);
                if (!Engine.IsEditorHint()) notifyRestoring(item.Root);
                item.ActorsSpawned = true;
                steps++;
                continue;
            }
            if (loadingMode)
                break;
            if (item.CosmeticStage < CosmeticStageCount)
            {
                processCosmeticStage(item.Root, item.RunScripts, item.CosmeticStage);
                item.CosmeticStage++;
                steps++;
                if (item.CosmeticStage >= CosmeticStageCount)
                    Pending.Dequeue();
                continue;
            }
            Pending.Dequeue();
        }
        return Pending.Count == 0;
    }

    public static bool ShouldDeferPostProcess(bool loadingMode, double elapsedMs, double budgetMs) =>
        !loadingMode && elapsedMs >= budgetMs;
}
