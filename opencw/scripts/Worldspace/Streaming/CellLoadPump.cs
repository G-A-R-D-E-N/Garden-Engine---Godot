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
    public WorldspaceManifest? ParityManifest { get; init; }
    public object? ParityOwner { get; init; }
    public bool LiveStreamingEnabled { get; init; }
    public Func<string, bool>? ClaimNeighbourPreload { get; init; }
    public Func<int>? PreloadsLoading { get; init; }
}

internal static class CellLoadPump
{
    internal const int MaxThreadedRetries = 3;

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
            if (PriorityCellLoads.Orphaned(path))
            {
                if (!wait && !PriorityCellLoads.Done(path)) continue;
                PriorityCellLoads.Release(path, sceneHolders);
            }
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
            if (PriorityCellLoads.Owns(slot))
            {
                if (!PriorityCellLoads.Done(slot.ResPath)) continue;
                inflight.RemoveAt(i);
                AdoptPriorityLoad(in ctx, slot);
                continue;
            }
            if (LiveCellBuildPool.Owns(slot))
            {
                if (!LiveCellBuildPool.Done(slot)) continue;
                inflight.RemoveAt(i);
                AdoptLiveCell(in ctx, slot);
                continue;
            }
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
                slot.ThreadedRetries = 0;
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
            if (ctx.ParityManifest is { } parity && !slot.IsPersistent)
            {
                if (NativeCellParityCheck.Enabled) NativeCellParityCheck.ScheduleFromMainThread(parity, slot.Key);
                if (NativeStaticBuildCheck.Enabled && ctx.ParityOwner is { } owner) NativeStaticBuildCheck.ScheduleFromMainThread(parity, slot.Key, owner);
            }
            if (TryAdoptPreloadedSlot(in ctx, slot, cacheMode))
                continue;
            if (ctx.LoadCells.Inflight.Count + (ctx.PreloadsLoading?.Invoke() ?? 0) >= ctx.MaxInflight)
            {
                (held ??= new List<(Slot Slot, int Priority)>()).Add((slot, priority));
                continue;
            }
            if (TryBeginLiveCell(in ctx, slot))
                continue;
            var route = PriorityCellLoads.Route(slot, cacheMode, ctx.LoadStatusOverride != null, ctx.MaxInflight);
            if (MustHold(in ctx, slot, cacheMode) || route == PriorityRoute.Hold)
            {
                (held ??= new List<(Slot Slot, int Priority)>()).Add((slot, priority));
                continue;
            }
            if (route == PriorityRoute.Priority)
            {
                PriorityCellLoads.Begin(slot, ctx.LoadCells.Inflight);
                MarkLoading(in ctx, slot, cacheMode);
                continue;
            }

            slot.PriorityRefused = false;
            var err = ResourceLoader.LoadThreadedRequest(slot.ResPath, "PackedScene", useSubThreads: false, cacheMode);
            if (err != Error.Ok)
            {
                if (TryRequestSyncFallback(in ctx, slot, priority, cacheMode, ref fallbackCount, ref held)) continue;
                GD.PrintErr($"WorldspaceStreamer: LoadThreadedRequest failed for {slot.ResPath}: {err}.");
                ctx.NoteFailure(slot);
                ctx.DiscardSlot(slot);
                continue;
            }

            MarkLoading(in ctx, slot, cacheMode);
        }

        if (held != null)
            foreach (var (heldSlot, heldPriority) in held) ctx.LoadCells.LoadQueue.Enqueue(heldSlot, heldPriority);
    }

    private static bool MustHold(in CellLoadContext ctx, Slot slot, ResourceLoader.CacheMode cacheMode)
    {
        bool joinStalled = cacheMode == ResourceLoader.CacheMode.Reuse && ctx.HeldByStalled(slot.ResPath);
        bool busy = ResourceLoader.LoadThreadedGetStatus(slot.ResPath) != ResourceLoader.ThreadLoadStatus.InvalidResource
            || PriorityCellLoads.Running(slot.ResPath);
        return (busy && !joinStalled)
            || (cacheMode == ResourceLoader.CacheMode.Replace && RetrievedRecently(slot.ResPath, ctx.RetrievedFrame));
    }

    private static void MarkLoading(in CellLoadContext ctx, Slot slot, ResourceLoader.CacheMode cacheMode)
    {
        slot.State = SlotState.Loading;
        slot.CacheMode = cacheMode;
        ctx.LoadCells.Inflight.Add(slot);
        ctx.Dispatched?.Invoke(slot);
    }

    private static bool TryBeginLiveCell(in CellLoadContext ctx, Slot slot)
    {
        if (slot.LiveBuildAttempted || ctx.ParityManifest is not { } manifest || ctx.ParityOwner is not { } owner)
            return false;
        bool hasCellKey = manifest.CellsByGrid.TryGetValue(slot.Key, out var cell) && !string.IsNullOrWhiteSpace(cell.FormKey);
        if (!LiveCellStreaming.CanStreamLive(ctx.LiveStreamingEnabled, NativeStaticBuildBridge.Available, slot.IsPersistent, !string.IsNullOrWhiteSpace(manifest.FormKey), hasCellKey))
            return false;
        if (!LiveCellBuildPool.Begin(slot, manifest, slot.Key, owner, PlayRecordAccess.RecordSessionId, ctx.LoadCells.Inflight))
            return false;
        ctx.Dispatched?.Invoke(slot);
        return true;
    }

    private static void AdoptLiveCell(in CellLoadContext ctx, Slot slot)
    {
        var live = LiveCellBuildPool.Take(slot);
        if (live == null)
        {
            slot.State = SlotState.Queued;
            ctx.LoadCells.LoadQueue.Enqueue(slot, ctx.DistanceOf(slot));
            return;
        }
        if (slot.EvictMarked || slot.Epoch != ctx.LoadEpoch || !StreamRing.Wanted(ctx.DistanceOf(slot), ctx.LoadRadius))
        {
            live.FreeDetached();
            ctx.DiscardSlot(slot);
            return;
        }
        slot.LiveBuild = live;
        slot.State = SlotState.Queued;
        ctx.LoadCells.LoadQueue.Enqueue(slot, ctx.DistanceOf(slot));
    }

    private static void AdoptPriorityLoad(in CellLoadContext ctx, Slot slot)
    {
        if (PriorityCellLoads.Take(slot, ctx.SceneHolders) is not { } scene)
        {
            slot.State = SlotState.Queued;
            ctx.LoadCells.LoadQueue.Enqueue(slot, ctx.DistanceOf(slot));
            return;
        }
        slot.ThreadedRetries = 0;
        HoldScene(slot, scene, ctx.SceneHolders);
        ctx.LoadCells.ReadyQueue.Enqueue(slot);
    }

    private static bool TryAdoptPreloadedSlot(in CellLoadContext ctx, Slot slot, ResourceLoader.CacheMode cacheMode)
    {
        if (cacheMode != ResourceLoader.CacheMode.Reuse
            || (ctx.ClaimNeighbourPreload?.Invoke(slot.ResPath) != true
                && !UI.Bootstrap.NewGamePreloadSession.ClaimPreloadedCell(slot.ResPath)))
            return false;
        var status = ctx.LoadStatusOverride?.Invoke(slot.ResPath) ?? ResourceLoader.LoadThreadedGetStatus(slot.ResPath);
        if (status == ResourceLoader.ThreadLoadStatus.InProgress
            || status == ResourceLoader.ThreadLoadStatus.Failed)
        {
            slot.State = SlotState.Loading;
            slot.CacheMode = cacheMode;
            ctx.LoadCells.Inflight.Add(slot);
            ctx.Dispatched?.Invoke(slot);
            return true;
        }
        if (status != ResourceLoader.ThreadLoadStatus.Loaded)
            return false;
        ctx.RetrievedFrame[slot.ResPath] = Engine.GetProcessFrames();
        ctx.SubscribeOrphanPump();
        var loaded = ResourceLoader.LoadThreadedGet(slot.ResPath);
        if (loaded is PackedScene res)
        {
            slot.State = SlotState.Loading;
            slot.CacheMode = cacheMode;
            HoldScene(slot, res, ctx.SceneHolders);
            ctx.LoadCells.ReadyQueue.Enqueue(slot);
            ctx.Dispatched?.Invoke(slot);
            return true;
        }
        if (loaded != null && !ctx.SceneHolders.ContainsKey(loaded)) loaded.Dispose();
        return false;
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
        if (ctx.SyncLoadOverride == null)
        {
            if (slot.ThreadedRetries >= MaxThreadedRetries)
            {
                GD.PushWarning($"WorldspaceStreamer: async retry exhausted ({MaxThreadedRetries} attempts) for {slot.ResPath}; giving up.");
                ctx.NoteFailure(slot);
                ctx.DiscardSlot(slot);
                return;
            }
            slot.ThreadedRetries++;
            var retryErr = ResourceLoader.LoadThreadedRequest(slot.ResPath, "PackedScene", useSubThreads: false, slot.CacheMode);
            if (retryErr == Error.Ok)
            {
                slot.PendingFallback = false;
                slot.FallbackStatus = null;
                slot.State = SlotState.Loading;
                ctx.LoadCells.Inflight.Add(slot);
                ctx.Dispatched?.Invoke(slot);
                return;
            }
            GD.PrintErr($"WorldspaceStreamer: async retry {slot.ThreadedRetries}/{MaxThreadedRetries} failed for {slot.ResPath}: {retryErr} (blocking sync fallback suppressed).");
            ctx.NoteFailure(slot);
            ctx.DiscardSlot(slot);
            return;
        }
        fallbackCount++;
        slot.PendingFallback = false;
        var syncScene = ctx.SyncLoadOverride(slot.ResPath, slot.CacheMode);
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
        if (ctx.SyncLoadOverride == null)
        {
            if (slot.ThreadedRetries >= MaxThreadedRetries) return false;
            slot.PendingFallback = true;
            slot.CacheMode = cacheMode;
            (held ??= new List<(Slot Slot, int Priority)>()).Add((slot, priority));
            return true;
        }
        fallbackCount++;
        var res = ctx.SyncLoadOverride(slot.ResPath, cacheMode);
        if (res == null) return false;
        GD.PushWarning($"WorldspaceStreamer: LoadThreadedRequest failed for {slot.ResPath}; synchronous fallback succeeded (cache {cacheMode}).");
        slot.State = SlotState.Loading;
        HoldScene(slot, res, ctx.SceneHolders);
        ctx.LoadCells.ReadyQueue.Enqueue(slot);
        return true;
    }
}

internal static class PriorityCellLoads
{
    private sealed class Load
    {
        public long Task;
        public Resource? Result;
    }

    private static readonly PriorityLoadLedger<Slot> Ledger = new();
    private static readonly Func<object, bool> FinishedCheck = Finished;
    private static int _poolThreads;

    internal static bool Running(string path) => Ledger.Running(path);

    internal static bool Owns(Slot slot) => Ledger.Owns(slot.ResPath, slot);

    internal static bool Orphaned(string path) => Ledger.Orphaned(path);

    internal static bool Done(string path) => Ledger.Find(path) is { } load && Finished(load);

    internal static PriorityRoute Route(Slot slot, ResourceLoader.CacheMode cacheMode, bool overridden, int maxInflight) =>
        Ledger.Route(slot.ResPath, cacheMode == ResourceLoader.CacheMode.Reuse, overridden, slot.PriorityRefused,
            FallbackBudget.PriorityCap(maxInflight, PoolThreads()), FinishedCheck);

    internal static void Begin(Slot slot, List<Slot> inflight)
    {
        var path = slot.ResPath;
        var load = new Load();
        load.Task = WorkerThreadPool.AddTask(Callable.From(() => { load.Result = ResourceLoader.Load(path, "PackedScene", ResourceLoader.CacheMode.Reuse); }), true, "Garden cell load");
        Ledger.Add(path, slot, inflight, load);
    }

    internal static PackedScene? Take(Slot slot, Dictionary<Resource, int> holders)
    {
        if (Finish(slot.ResPath, holders) is { } scene) return scene;
        slot.PriorityRefused = true;
        GD.PushWarning($"WorldspaceStreamer: priority load of {slot.ResPath} returned no scene; retrying with the threaded loader.");
        return null;
    }

    internal static void Release(string path, Dictionary<Resource, int> holders)
    {
        if (Finish(path, holders) is { } scene && !holders.ContainsKey(scene)) scene.Dispose();
    }

    internal static void Orphan() => Ledger.Orphan();

    internal static void ReleaseAll(Dictionary<Resource, int> holders)
    {
        foreach (var path in Ledger.Paths()) Release(path, holders);
    }

    private static PackedScene? Finish(string path, Dictionary<Resource, int> holders)
    {
        if (Ledger.Remove(path) is not Load load) return null;
        WorkerThreadPool.WaitForTaskCompletion(load.Task);
        if (load.Result is PackedScene scene) return scene;
        if (load.Result != null && !holders.ContainsKey(load.Result)) load.Result.Dispose();
        return null;
    }

    private static bool Finished(object load) => load is Load running && WorkerThreadPool.IsTaskCompleted(running.Task);

    private static int PoolThreads()
    {
        if (_poolThreads > 0) return _poolThreads;
        int threads = ProjectSettings.GetSetting("threading/worker_pool/max_threads").AsInt32();
        _poolThreads = threads > 0 ? threads : OS.GetProcessorCount();
        return _poolThreads;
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
        PriorityCellLoads.Orphan();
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
        PriorityCellLoads.ReleaseAll(SceneHolders);
        RetrievedFrame.Clear();
        UnsubscribePump();
    }
}
