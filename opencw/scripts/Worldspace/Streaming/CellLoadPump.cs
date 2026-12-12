using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Loader;
using Godot;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Ui.Streaming;
using OpenCommonwealth.Services.Worldspace;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;
using SlotState = OpenCommonwealth.Services.Worldspace.CellResidency.SlotState;

namespace OpenCommonwealth;

internal readonly struct CellLoadContext
{
    public required CellResidency LoadCells { get; init; }
    public required int LoadEpoch { get; init; }
    public required int LoadRadius { get; init; }
    public required int MaxInflight { get; init; }
    public required bool SynchronousFallback { get; init; }
    public required List<string> OrphanLoads { get; init; }
    public required Dictionary<string, ulong> RetrievedFrame { get; init; }
    public required Dictionary<Resource, int> SceneHolders { get; init; }
    public required Func<Slot, int> DistanceOf { get; init; }
    public required Func<string, bool> HeldByStalled { get; init; }
    public required Action<Slot> DiscardSlot { get; init; }
    public required Action<Slot> NoteFailure { get; init; }
    public required Action SubscribeOrphanPump { get; init; }
    public Func<string, ResourceLoader.ThreadLoadStatus>? LoadStatusOverride { get; init; }
    public Action<string>? DisposeFetchedOverride { get; init; }
    public Func<string, ResourceLoader.CacheMode, PackedScene?>? SyncLoadOverride { get; init; }
    public Action<Slot>? Dispatched { get; init; }
}

internal static class CellLoadPump
{
    public static void Drain(
        List<string> paths,
        bool wait,
        Dictionary<string, ulong> retrievedFrame,
        Dictionary<Resource, int> sceneHolders,
        Action subscribeOrphanPump)
    {
        for (int i = paths.Count - 1; i >= 0; i--)
        {
            var path = paths[i];
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress && !wait) continue;
            if (status != ResourceLoader.ThreadLoadStatus.InvalidResource)
                DisposeFetched(path, retrievedFrame, sceneHolders, subscribeOrphanPump);
            paths.RemoveAt(i);
        }
    }

    public static bool RetrievedRecently(string path, Dictionary<string, ulong> retrievedFrame)
    {
        if (!retrievedFrame.TryGetValue(path, out var frame)) return false;
        if (Engine.GetProcessFrames() - frame <= 1) return true;
        retrievedFrame.Remove(path);
        return false;
    }

    public static void DisposeFetched(
        string path,
        Dictionary<string, ulong> retrievedFrame,
        Dictionary<Resource, int> sceneHolders,
        Action subscribeOrphanPump)
    {
        retrievedFrame[path] = Engine.GetProcessFrames();
        subscribeOrphanPump();
        var res = ResourceLoader.LoadThreadedGet(path);
        if (res != null && !sceneHolders.ContainsKey(res)) res.Dispose();
    }

    public static void HoldScene(Slot slot, PackedScene scene, Dictionary<Resource, int> sceneHolders)
    {
        slot.Loaded = scene;
        sceneHolders[scene] = sceneHolders.GetValueOrDefault(scene) + 1;
    }

    public static void ReleaseScene(Slot slot, Dictionary<Resource, int> sceneHolders)
    {
        var scene = slot.Loaded;
        slot.Loaded = null;
        if (scene == null) return;
        if (sceneHolders.TryGetValue(scene, out int holders) && holders > 1)
        {
            sceneHolders[scene] = holders - 1;
            return;
        }
        sceneHolders.Remove(scene);
        scene.Dispose();
    }

    public static Node? InstantiateSlot(Slot slot, bool flushReplaceOnce, Dictionary<Resource, int> sceneHolders)
    {
        try
        {
            if (slot.Loaded != null && GodotObject.IsInstanceValid(slot.Loaded))
                return ShadowSides.WithGlassTwins(SpecularHazeRetroBinder.Bound(slot.Loaded.Instantiate()));
        }
        catch (ObjectDisposedException ex)
        {
            GD.PushWarning($"WorldspaceStreamer: discarded scene for {slot.ResPath} mid-instantiate: {ex.Message}");
        }
        ReleaseScene(slot, sceneHolders);
        var mode = flushReplaceOnce ? ResourceLoader.CacheMode.Replace : ResourceLoader.CacheMode.Reuse;
        var fresh = ResourceLoader.Load<PackedScene>(slot.ResPath, cacheMode: mode);
        if (fresh != null) HoldScene(slot, fresh, sceneHolders);
        return ShadowSides.WithGlassTwins(SpecularHazeRetroBinder.Bound(slot.Loaded?.Instantiate()));
    }

    public static void PumpCellLoads(in CellLoadContext ctx, ref bool flushReplaceOnce)
    {
        Drain(ctx.OrphanLoads, wait: false, ctx.RetrievedFrame, ctx.SceneHolders, ctx.SubscribeOrphanPump);
        int fallbackCount = 0;

        PollInflight(in ctx);
        var cacheMode = flushReplaceOnce ? ResourceLoader.CacheMode.Replace : ResourceLoader.CacheMode.Reuse;
        DispatchQueued(in ctx, cacheMode, ref fallbackCount);

        if (flushReplaceOnce && ctx.LoadCells.LoadQueue.Count == 0 && ctx.OrphanLoads.Count == 0)
            flushReplaceOnce = false;
    }

    private static void PollInflight(in CellLoadContext ctx)
    {
        var inflight = ctx.LoadCells.Inflight;
        for (int i = inflight.Count - 1; i >= 0; i--)
        {
            var slot = inflight[i];
            var status = ctx.LoadStatusOverride?.Invoke(slot.ResPath) ?? ResourceLoader.LoadThreadedGetStatus(slot.ResPath);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;

            inflight.RemoveAt(i);
            if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                ctx.RetrievedFrame[slot.ResPath] = Engine.GetProcessFrames();
                ctx.SubscribeOrphanPump();
                var loaded = ResourceLoader.LoadThreadedGet(slot.ResPath);
                if (loaded is not PackedScene res)
                {
                    if (loaded != null && !ctx.SceneHolders.ContainsKey(loaded)) loaded.Dispose();
                    ctx.NoteFailure(slot);
                    ctx.DiscardSlot(slot);
                    continue;
                }
                HoldScene(slot, res, ctx.SceneHolders);
                ctx.LoadCells.ReadyQueue.Enqueue(slot);
            }
            else if (status == ResourceLoader.ThreadLoadStatus.InvalidResource)
            {
                if (!slot.Requeued)
                {
                    slot.Requeued = true;
                    slot.State = SlotState.Queued;
                    ctx.LoadCells.LoadQueue.Enqueue(slot, ctx.DistanceOf(slot));
                    continue;
                }
                GD.PrintErr($"WorldspaceStreamer: failed to load {slot.ResPath} (status {status}).");
                ctx.NoteFailure(slot);
                ctx.DiscardSlot(slot);
            }
            else
            {
                if (ctx.DisposeFetchedOverride != null) ctx.DisposeFetchedOverride(slot.ResPath);
                else DisposeFetched(slot.ResPath, ctx.RetrievedFrame, ctx.SceneHolders, ctx.SubscribeOrphanPump);
                if (!FallbackBudget.AttemptFailedThreadedSync(ctx.SynchronousFallback)
                    || slot.EvictMarked
                    || slot.Epoch != ctx.LoadEpoch
                    || !StreamRing.Wanted(ctx.DistanceOf(slot), ctx.LoadRadius))
                {
                    GD.PrintErr($"WorldspaceStreamer: failed to load {slot.ResPath} (status {status}).");
                    ctx.NoteFailure(slot);
                    ctx.DiscardSlot(slot);
                    continue;
                }
                slot.PendingFallback = true;
                slot.FallbackStatus = status;
                slot.State = SlotState.Queued;
                ctx.LoadCells.LoadQueue.Enqueue(slot, ctx.DistanceOf(slot));
            }
        }
    }

    private static void DispatchQueued(in CellLoadContext ctx, ResourceLoader.CacheMode cacheMode, ref int fallbackCount)
    {
        List<(Slot Slot, int Priority)>? held = null;
        while (ctx.LoadCells.Inflight.Count < ctx.MaxInflight && ctx.LoadCells.LoadQueue.TryDequeue(out var slot, out var priority))
        {
            if (slot.State != SlotState.Queued) continue;
            if (!StreamRing.Wanted(ctx.DistanceOf(slot), ctx.LoadRadius))
            {
                ctx.DiscardSlot(slot);
                continue;
            }
            if (slot.PendingFallback)
            {
                HandlePendingFallback(in ctx, slot, priority, ref fallbackCount, ref held);
                continue;
            }
            if ((ResourceLoader.LoadThreadedGetStatus(slot.ResPath) != ResourceLoader.ThreadLoadStatus.InvalidResource
                    && !(cacheMode == ResourceLoader.CacheMode.Reuse && ctx.HeldByStalled(slot.ResPath)))
                || (cacheMode == ResourceLoader.CacheMode.Replace && RetrievedRecently(slot.ResPath, ctx.RetrievedFrame)))
            {
                (held ??= new List<(Slot Slot, int Priority)>()).Add((slot, priority));
                continue;
            }

            var err = ResourceLoader.LoadThreadedRequest(slot.ResPath, "PackedScene", useSubThreads: false, cacheMode);
            if (err != Error.Ok)
            {
                if (TryRequestSyncFallback(in ctx, slot, priority, cacheMode, ref fallbackCount, ref held)) continue;
                GD.PrintErr($"WorldspaceStreamer: LoadThreadedRequest failed for {slot.ResPath}: {err}.");
                ctx.NoteFailure(slot);
                ctx.DiscardSlot(slot);
                continue;
            }

            slot.State = SlotState.Loading;
            slot.CacheMode = cacheMode;
            ctx.LoadCells.Inflight.Add(slot);
            ctx.Dispatched?.Invoke(slot);
        }

        if (held != null)
            foreach (var (heldSlot, heldPriority) in held) ctx.LoadCells.LoadQueue.Enqueue(heldSlot, heldPriority);
    }

    private static void HandlePendingFallback(
        in CellLoadContext ctx,
        Slot slot,
        int priority,
        ref int fallbackCount,
        ref List<(Slot Slot, int Priority)>? held)
    {
        if (slot.EvictMarked)
        {
            ctx.DiscardSlot(slot);
            return;
        }
        if (!FallbackBudget.AttemptFailedThreadedSync(ctx.SynchronousFallback))
        {
            GD.PrintErr($"WorldspaceStreamer: failed to load {slot.ResPath} and synchronous fallback is disabled.");
            ctx.NoteFailure(slot);
            ctx.DiscardSlot(slot);
            return;
        }
        var slots = slot.IsPersistent ? ctx.LoadCells.Persistent : ctx.LoadCells.Cells;
        bool current = slots.TryGetValue(slot.Key, out var currentSlot) && ReferenceEquals(currentSlot, slot);
        var decision = FallbackBudget.Decide(current, slot.Epoch == ctx.LoadEpoch, StreamRing.Wanted(ctx.DistanceOf(slot), ctx.LoadRadius), fallbackCount);
        if (decision == FallbackDecision.Discard)
        {
            ctx.DiscardSlot(slot);
            return;
        }
        if (decision == FallbackDecision.Defer)
        {
            (held ??= new List<(Slot Slot, int Priority)>()).Add((slot, priority));
            return;
        }
        fallbackCount++;
        slot.PendingFallback = false;
        var syncScene = ctx.SyncLoadOverride != null
            ? ctx.SyncLoadOverride(slot.ResPath, slot.CacheMode)
            : ResourceLoader.Load<PackedScene>(slot.ResPath, "PackedScene", slot.CacheMode);
        if (syncScene != null)
        {
            var threaded = slot.FallbackStatus.HasValue ? $" (status {slot.FallbackStatus.Value})" : "";
            GD.PushWarning($"WorldspaceStreamer: threaded load failed for {slot.ResPath}{threaded}; synchronous fallback succeeded (cache {slot.CacheMode}).");
            slot.FallbackStatus = null;
            slot.State = SlotState.Loading;
            HoldScene(slot, syncScene, ctx.SceneHolders);
            ctx.LoadCells.ReadyQueue.Enqueue(slot);
            return;
        }
        GD.PrintErr($"WorldspaceStreamer: synchronous fallback failed for {slot.ResPath}.");
        ctx.NoteFailure(slot);
        ctx.DiscardSlot(slot);
    }

    private static bool TryRequestSyncFallback(
        in CellLoadContext ctx,
        Slot slot,
        int priority,
        ResourceLoader.CacheMode cacheMode,
        ref int fallbackCount,
        ref List<(Slot Slot, int Priority)>? held)
    {
        if (!ctx.SynchronousFallback || slot.EvictMarked) return false;
        var slots = slot.IsPersistent ? ctx.LoadCells.Persistent : ctx.LoadCells.Cells;
        bool current = slots.TryGetValue(slot.Key, out var currentSlot) && ReferenceEquals(currentSlot, slot);
        var decision = FallbackBudget.Decide(current, slot.Epoch == ctx.LoadEpoch, StreamRing.Wanted(ctx.DistanceOf(slot), ctx.LoadRadius), fallbackCount);
        if (decision == FallbackDecision.Defer)
        {
            slot.PendingFallback = true;
            slot.CacheMode = cacheMode;
            (held ??= new List<(Slot Slot, int Priority)>()).Add((slot, priority));
            return true;
        }
        if (decision == FallbackDecision.Discard)
        {
            ctx.DiscardSlot(slot);
            return true;
        }
        fallbackCount++;
        var res = ResourceLoader.Load<PackedScene>(slot.ResPath, "PackedScene", cacheMode);
        if (res == null) return false;
        GD.PushWarning($"WorldspaceStreamer: LoadThreadedRequest failed for {slot.ResPath}; synchronous fallback succeeded (cache {cacheMode}).");
        slot.State = SlotState.Loading;
        HoldScene(slot, res, ctx.SceneHolders);
        ctx.LoadCells.ReadyQueue.Enqueue(slot);
        return true;
    }
}

internal static class OrphanCellLoads
{
    internal static readonly List<string> PendingPaths = new();
    internal static readonly Dictionary<string, ulong> RetrievedFrame = new();
    internal static readonly Dictionary<Resource, int> SceneHolders = new(ReferenceEqualityComparer.Instance);
    private static readonly List<string> ExpiredFrames = new();
    private static bool _orphanUnloadHooked;

    internal static bool PumpConnected =>
        Engine.GetMainLoop() is SceneTree tree && tree.IsConnected(SceneTree.SignalName.ProcessFrame, Callable.From(DrainOnFrame));

    internal static void Drain(List<string> paths, bool wait) =>
        CellLoadPump.Drain(paths, wait, RetrievedFrame, SceneHolders, SubscribePump);

    internal static void Adopt(List<string> abandoned)
    {
        Drain(abandoned, wait: false);
        PendingPaths.AddRange(abandoned);
        abandoned.Clear();
        if (PendingPaths.Count > 0) SubscribePump();
    }

    internal static void DrainForSerialize()
    {
        Drain(PendingPaths, wait: true);
        if (RetrievedFrame.Count == 0) UnsubscribePump();
    }

    internal static void SubscribePump()
    {
        if (!_orphanUnloadHooked
            && AssemblyLoadContext.GetLoadContext(typeof(OrphanCellLoads).Assembly) is { IsCollectible: true } context)
            HookUnload(context);
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        var pump = Callable.From(DrainOnFrame);
        if (!tree.IsConnected(SceneTree.SignalName.ProcessFrame, pump)) tree.Connect(SceneTree.SignalName.ProcessFrame, pump);
    }

    internal static void HookUnload(AssemblyLoadContext context)
    {
        _orphanUnloadHooked = true;
        context.Unloading += _ => DrainForUnload();
    }

    private static void UnsubscribePump()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        var pump = Callable.From(DrainOnFrame);
        if (tree.IsConnected(SceneTree.SignalName.ProcessFrame, pump)) tree.Disconnect(SceneTree.SignalName.ProcessFrame, pump);
    }

    private static void DrainOnFrame()
    {
        Drain(PendingPaths, wait: false);
        var frame = Engine.GetProcessFrames();
        ExpiredFrames.Clear();
        foreach (var entry in RetrievedFrame)
            if (frame - entry.Value > 1) ExpiredFrames.Add(entry.Key);
        for (int i = 0; i < ExpiredFrames.Count; i++) RetrievedFrame.Remove(ExpiredFrames[i]);
        ExpiredFrames.Clear();
        if (PendingPaths.Count == 0 && RetrievedFrame.Count == 0) UnsubscribePump();
    }

    private static void DrainForUnload()
    {
        Drain(PendingPaths, wait: true);
        RetrievedFrame.Clear();
        UnsubscribePump();
    }
}
