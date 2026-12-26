using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;
using RadicleRecord = Radicle.Interop.Record;
using RadicleNpcVisual = Radicle.Interop.NpcVisual;
using RadicleNpcFaceGen = Radicle.Interop.NpcFaceGen;
using RadicleExceptionType = Radicle.Interop.RadicleException;
using RadicleRaceRow = Radicle.Interop.RaceSubgraphRow;

namespace OpenCommonwealth;

internal readonly record struct BakedRigResult(string ScenePath, PackedScene Scene);

internal readonly record struct NpcBakeSpec(RadicleKey Key, string NpcKey, ulong Seed, ushort Level, string? Outfit);

public static class NpcBakeAsyncPolicy
{
    public static bool ShouldWaitForThreadedPreload(bool ignoreStreamingHold, bool preloadTracked, ResourceLoader.ThreadLoadStatus status) =>
        !ignoreStreamingHold && preloadTracked && status == ResourceLoader.ThreadLoadStatus.InProgress;

    public static bool ShouldWaitForClipPreloads(bool ignoreStreamingHold, bool clipsInProgress) =>
        !ignoreStreamingHold && clipsInProgress;

    public static bool ShouldLaunchBackgroundBake(bool ignoreStreamingHold, bool needsBake, bool hasBakeSpec, bool asyncBakeInFlight) =>
        !ignoreStreamingHold && needsBake && hasBakeSpec && !asyncBakeInFlight;
}

internal static class NpcBakeQueue
{
    private readonly record struct PendingMarker(Node3D Marker, bool NeedsBake, string? PreloadPath = null, NpcBakeSpec? BakeSpec = null);

    private static readonly NpcBakeFailureLedger FailedBakes = new();
    private static readonly HashSet<string> PreloadedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> PreloadConsumers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, PackedScene> JustBakedScenes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Godot.Collections.Dictionary<string, PackedScene> UnsavedScenes = new();
    private static bool _saving;
    private static readonly ThreadedPreloadDrainQueue AbandonedRigPreloads = new();
    private static readonly SpawnRetryBudget SpawnRetries = new(2);
    private static readonly Queue<PendingMarker> PendingBakes = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node3D, object> QueuedMarkers = new();
    private static readonly System.Threading.SemaphoreSlim BackgroundBakeGate = new(1, 1);
    private static bool _pumping;
    private static bool _asyncBakeInFlight;
    internal static bool IsSynchronousPump { get; private set; }
    private static int _bakeGeneration;
    private static Func<Node3D, bool>? _pumpHandler;
    private static double _lastBakeMs = double.NegativeInfinity;
    private static ulong _nextIdlePumpMs;

    internal static bool DeferUnbakedDuringSoak { get; set; }

    internal static int PendingCount => PendingBakes.Count + (_asyncBakeInFlight ? 1 : 0);
    internal static string? LastFailedKey => FailedBakes.LastFailedKey;

    internal static void ResetLastFailure() => FailedBakes.ResetLastFailure();

    internal static string SeededPath(RadicleKey key, ulong seed) => NpcRigSharing.SeededPath(key, seed);

    internal static void CleanLegacy() => NpcRigSharing.CleanLegacy();

    internal static void Reset()
    {
        _bakeGeneration++;
        _asyncBakeInFlight = false;
        FailedBakes.Clear();
        while (UnsavedScenes.Count > 0) SaveOldestUnsaved();
        foreach (var scene in JustBakedScenes.Values)
            if (GodotObject.IsInstanceValid(scene)) scene.Dispose();
        JustBakedScenes.Clear();
        foreach (string path in PreloadedPaths)
            AbandonedRigPreloads.Abandon(path);
        PreloadedPaths.Clear();
        PreloadConsumers.Clear();
        DrainAbandonedRigPreloads();
        if (AbandonedRigPreloads.Count > 0 && !_pumping && Engine.GetMainLoop() is SceneTree tree)
        {
            tree.ProcessFrame += PumpFrame;
            _pumping = true;
        }
        SpawnRetries.Clear();
        NpcRigSharing.Reset();
    }

    internal static void ResetRetry(string baseKey) => SpawnRetries.Reset(baseKey);

    internal static bool IsQueued(Node3D marker) => QueuedMarkers.TryGetValue(marker, out _);

    internal static string? Wearable(string npcKey, string? outfit) => FailedBakes.Wearable(npcKey, outfit);

    internal static bool NeedsBake(string npcKey, ulong seed, string? outfit = null) =>
        !NpcRigBaker.Unavailable && !FailedBakes.HasFailed(npcKey) && PlayRecordAccess.TryParseFormKey(npcKey, out var key)
        && Path.GetFileName(key.Plugin) == key.Plugin && NpcRigSharing.CurrentPath(key, npcKey, seed, Wearable(npcKey, outfit)) == null;

    internal static bool NeedsRigPreload(string npcKey, ulong seed, string? outfit, out string? scenePath)
    {
        scenePath = null;
        if (!PlayRecordAccess.TryParseFormKey(npcKey, out var key) || Path.GetFileName(key.Plugin) != key.Plugin) return false;
        var path = NpcRigSharing.CurrentPath(key, npcKey, seed, Wearable(npcKey, outfit));
        if (path == null || ResourceLoader.HasCached(path)) return false;
        scenePath = path;
        return true;
    }

    internal static string? PreloadRigScene(string npcKey, ulong seed, string? outfit = null)
    {
        if (!PlayRecordAccess.TryParseFormKey(npcKey, out var key) || Path.GetFileName(key.Plugin) != key.Plugin) return null;
        var path = NpcRigSharing.CurrentPath(key, npcKey, seed, Wearable(npcKey, outfit));
        if (path == null || ResourceLoader.HasCached(path)) return null;
        bool reclaimed = AbandonedRigPreloads.Reclaim(path);
        if (!PreloadedPaths.Add(path)) return path;
        if (!reclaimed && ResourceLoader.LoadThreadedRequest(path, nameof(PackedScene)) != Error.Ok)
        {
            PreloadedPaths.Remove(path);
            return null;
        }
        return path;
    }

    internal static PackedScene? AcquireRigScene(RadicleKey key, string npcKey, ulong seed, ushort level, bool dynamic, string? outfit = null)
    {
        if (Wearable(npcKey, outfit) is { } clothes)
        {
            if (NpcRigSharing.DressedPath(key, clothes, seed) is { } path && LoadBakedScene(path) is { } cached) return cached;
            if (!NpcRigBaker.Unavailable && Bake(key, npcKey, seed, level, clothes) is { } dressed) return dressed;
            FailedBakes.RecordOutfitFailure(npcKey, clothes);
            GD.PrintErr($"[NpcSpawn] {key}: could not build the outfit {clothes}; showing the default clothes.");
        }
        if (NpcRigSharing.IsDependent(npcKey)) NpcRigSharing.RetireShared(key);
        var packed = LoadBakedScene(NpcRigSharing.SharedPath(key)) ?? LoadBakedScene(NpcRigSharing.SeededPath(key, seed));
        if (packed == null && (dynamic || !NpcRigBaker.Unavailable && !FailedBakes.HasFailed(npcKey)))
        {
            packed = Bake(key, npcKey, seed, level, null);
            if (packed == null)
                FailedBakes.RecordNpcFailure(npcKey);
        }
        return packed;
    }

    private static PackedScene? Bake(RadicleKey key, string npcKey, ulong seed, ushort level, string? outfit)
    {
        bool scatterEnabled;
        using (var scatterSetting = ProjectSettings.GetSetting("garden/skin/npc_scatter", false))
            scatterEnabled = scatterSetting.AsBool();
        using var _ = SkinScatterBake.ScopeEnabled(scatterEnabled);
        return NpcRigBaker.Bake(key, npcKey, seed, level, outfit)?.Scene;
    }

    internal static void RetrySpawn(Node3D marker, string? failedKey, string baseKey, Func<Node3D, bool> pumpHandler)
    {
        if (!GodotObject.IsInstanceValid(marker) || !marker.IsInsideTree()) return;
        if (!SpawnRetries.TryTake(baseKey))
        {
            GD.PrintErr($"[NpcSpawn] {marker.Name}: spawn failed {SpawnRetries.RetryLimit + 1} times; giving up (see the error above).");
            return;
        }
        FailedBakes.ClearFailure(failedKey);
        GD.Print($"[NpcSpawn] {marker.Name}: spawn failed; retry {SpawnRetries.Used(baseKey)} of {SpawnRetries.RetryLimit} queued.");
        EnqueueMarker(marker, pumpHandler);
    }

    internal static void EnqueueMarker(
        Node3D marker,
        Func<Node3D, bool> pumpHandler,
        bool needsBake = true,
        string? preloadPath = null,
        NpcBakeSpec? bakeSpec = null)
    {
        if (!GodotObject.IsInstanceValid(marker)) return;
        _pumpHandler = pumpHandler;
        if (QueuedMarkers.TryGetValue(marker, out _)) return;
        QueuedMarkers.Add(marker, new object());
        if (!string.IsNullOrEmpty(preloadPath))
            PreloadConsumers[preloadPath] = PreloadConsumers.TryGetValue(preloadPath, out var count) ? count + 1 : 1;
        PendingBakes.Enqueue(new PendingMarker(marker, needsBake, preloadPath, bakeSpec));
        _nextIdlePumpMs = 0;
        EnsurePumpConnected();
    }

    private static void EnsurePumpConnected()
    {
        if (!_pumping && Engine.GetMainLoop() is SceneTree tree) { tree.ProcessFrame += PumpFrame; _pumping = true; }
    }

    internal static void Pump(Func<Node3D, bool> pumpHandler)
    {
        _pumpHandler = pumpHandler;
        IsSynchronousPump = true;
        try
        {
            PumpStep(ignoreStreamingHold: true);
        }
        finally
        {
            IsSynchronousPump = false;
        }
    }

    private static void PumpFrame()
    {
        if (_nextIdlePumpMs == 0 || Time.GetTicksMsec() >= _nextIdlePumpMs) PumpStep(ignoreStreamingHold: false);
    }

    private static void ReleasePreloadConsumer(string? preloadPath, bool consumed)
    {
        if (string.IsNullOrEmpty(preloadPath)) return;
        if (PreloadConsumers.TryGetValue(preloadPath, out var count))
        {
            if (count > 1) { PreloadConsumers[preloadPath] = count - 1; return; }
            PreloadConsumers.Remove(preloadPath);
        }
        if (!consumed && PreloadedPaths.Remove(preloadPath))
            AbandonedRigPreloads.Abandon(preloadPath);
    }

    private static bool IsMarkerInvalid(Node3D marker) =>
        !GodotObject.IsInstanceValid(marker) || !marker.IsInsideTree();

    private static void PumpStep(bool ignoreStreamingHold)
    {
        DrainAbandonedRigPreloads();
        int toInspect = PendingBakes.Count;
        if (toInspect > 0)
        {
            bool streaming = !ignoreStreamingHold && EngineLiveState.IsWorldStreaming;
            bool soakDefer = !ignoreStreamingHold && DeferUnbakedDuringSoak;
            bool clipsPending = !ignoreStreamingHold && NpcIdleClipConverter.HasPendingClipPreloads();
            var sw = Stopwatch.StartNew();
            int processed = 0;
            int bakesThisFrame = 0;
            for (int i = 0; i < toInspect && PendingBakes.Count > 0; i++)
            {
                if (!NpcSpawnFrameBudget.CanContinuePump(processed, bakesThisFrame, sw.Elapsed.TotalMilliseconds))
                    break;
                var item = PendingBakes.Dequeue();
                if (TryDeferOrDispatchAsync(item, ignoreStreamingHold, streaming, soakDefer, clipsPending, ref bakesThisFrame))
                    continue;
                QueuedMarkers.Remove(item.Marker);
                bool handled = _pumpHandler?.Invoke(item.Marker) == true;
                ReleasePreloadConsumer(item.PreloadPath, consumed: handled);
                if (handled)
                {
                    processed++;
                    if (item.NeedsBake) { bakesThisFrame++; _lastBakeMs = Time.GetTicksMsec(); }
                    if (ignoreStreamingHold) break;
                }
            }
            _nextIdlePumpMs = !ignoreStreamingHold && processed == 0 && bakesThisFrame == 0 && PendingBakes.Count > 0 ? Time.GetTicksMsec() + 33UL : 0;
        }
        DisconnectPumpIfIdle();
    }

    private static void DisconnectPumpIfIdle()
    {
        if (PendingBakes.Count == 0 && AbandonedRigPreloads.Count == 0 && !_asyncBakeInFlight && _pumping && Engine.GetMainLoop() is SceneTree tree)
        { tree.ProcessFrame -= PumpFrame; _pumping = false; }
    }

    private static bool ShouldWaitForPreloads(PendingMarker item, bool ignoreStreamingHold, bool clipsPending) =>
        !item.NeedsBake && !ignoreStreamingHold
        && ((item.PreloadPath is { } p && PreloadedPaths.Contains(p)
                && NpcBakeAsyncPolicy.ShouldWaitForThreadedPreload(false, true, ResourceLoader.LoadThreadedGetStatus(p)))
            || NpcBakeAsyncPolicy.ShouldWaitForClipPreloads(false, clipsPending));

    private static bool TryDeferOrDispatchAsync(
        PendingMarker item, bool ignoreStreamingHold, bool streaming, bool soakDefer, bool clipsPending, ref int bakesThisFrame)
    {
        if (IsMarkerInvalid(item.Marker))
        {
            QueuedMarkers.Remove(item.Marker);
            ReleasePreloadConsumer(item.PreloadPath, consumed: false);
            return true;
        }
        if (ShouldWaitForPreloads(item, ignoreStreamingHold, clipsPending))
        {
            PendingBakes.Enqueue(item);
            return true;
        }
        double sinceBake = Time.GetTicksMsec() - _lastBakeMs;
        if (item.NeedsBake && NpcSpawnFrameBudget.ShouldDeferUnbakedBake(streaming, soakDefer, bakesThisFrame, sinceBake))
        {
            PendingBakes.Enqueue(item);
            return true;
        }
        if (!ignoreStreamingHold && item.NeedsBake && _asyncBakeInFlight)
        {
            PendingBakes.Enqueue(item);
            return true;
        }
        if (!item.NeedsBake || ignoreStreamingHold || item.BakeSpec is not { } spec)
            return false;
        if (!NeedsBake(spec.NpcKey, spec.Seed, spec.Outfit))
        {
            string? readyPath = PreloadRigScene(spec.NpcKey, spec.Seed, spec.Outfit);
            if (!string.IsNullOrEmpty(readyPath))
                PreloadConsumers[readyPath] = PreloadConsumers.TryGetValue(readyPath, out var count) ? count + 1 : 1;
            PendingBakes.Enqueue(new PendingMarker(item.Marker, NeedsBake: false, readyPath, BakeSpec: null));
            return true;
        }
        if (!NpcBakeAsyncPolicy.ShouldLaunchBackgroundBake(ignoreStreamingHold, item.NeedsBake, hasBakeSpec: true, _asyncBakeInFlight))
        {
            PendingBakes.Enqueue(item);
            return true;
        }
        if (!TryStartBackgroundBake(item.Marker, spec))
            return false;
        bakesThisFrame++;
        return true;
    }

    private static bool TryStartBackgroundBake(Node3D marker, NpcBakeSpec spec)
    {
        if (NpcRigBaker.Unavailable || FailedBakes.HasFailed(spec.NpcKey)) return false;
        var fo4 = ToolPaths.Fallout4Root();
        if (fo4 == null) return false;
        string dataDir = Path.Combine(fo4, "Data");
        bool scatterEnabled;
        using (var scatterSetting = ProjectSettings.GetSetting("garden/skin/npc_scatter", false))
            scatterEnabled = scatterSetting.AsBool();
        _asyncBakeInFlight = true;
        int generation = _bakeGeneration;
        QueuedMarkers.TryGetValue(marker, out var opToken);
        _ = System.Threading.Tasks.Task.Run(() => RunBackgroundNpcBake(marker, spec, dataDir, scatterEnabled, generation, opToken));
        return true;
    }

    private static void RunBackgroundNpcBake(Node3D marker, NpcBakeSpec spec, string dataDir, bool scatterEnabled, int generation, object? opToken)
    {
        var prevPriority = System.Threading.Thread.CurrentThread.Priority;
        System.Threading.Thread.CurrentThread.Priority = System.Threading.ThreadPriority.Lowest;
        NpcRigBaker.PreparedNpcRig? prepared = null;
        Exception? prepareError = null;
        BackgroundBakeGate.Wait();
        try
        {
            if (generation == _bakeGeneration)
            {
                using var _ = SkinScatterBake.ScopeEnabled(scatterEnabled);
                ActorRigAssembly.DeferNeckSeamWeld = true;
                OpenCommonwealth.Services.Materials.OpenPbr.GiEmission.DeferReads = true;
                try { prepared = NpcRigBaker.PrepareBake(spec.Key, spec.NpcKey, spec.Seed, spec.Level, spec.Outfit, dataDir); }
                finally { OpenCommonwealth.Services.Materials.OpenPbr.GiEmission.DeferReads = false; ActorRigAssembly.DeferNeckSeamWeld = false; }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            prepareError = ex;
            GD.PrintErr($"[NpcSpawn] background bake failed for {spec.Key}: {ex.Message}");
        }
        finally
        {
            BackgroundBakeGate.Release();
            System.Threading.Thread.CurrentThread.Priority = prevPriority;
        }
        Callable.From(() => FinishBackgroundNpcBake(marker, spec, prepared, prepareError, generation, opToken)).CallDeferred();
    }

    private static void FinishBackgroundNpcBake(Node3D marker, NpcBakeSpec spec, NpcRigBaker.PreparedNpcRig? prepared, Exception? prepareError, int generation, object? opToken)
    {
        if (generation != _bakeGeneration)
        {
            prepared?.DisposeRoot();
            ReleaseOwnedMarker(marker, opToken);
            if (GodotObject.IsInstanceValid(marker) && marker.IsInsideTree() && _pumpHandler is not null)
                EnqueueMarker(marker, _pumpHandler);
            return;
        }
        _asyncBakeInFlight = false;
        _nextIdlePumpMs = 0;
        _lastBakeMs = Time.GetTicksMsec();
        bool markerAlive = GodotObject.IsInstanceValid(marker) && marker.IsInsideTree();
        string? bakedPath = null;
        Exception? error = prepareError;
        try
        {
            if (!markerAlive)
            {
                prepared?.DisposeRoot();
                return;
            }
            if (error is not null)
                NpcSpawnCellSession.FailActorReadiness(error);
            else if (prepared is { } ready)
                bakedPath = TryCommitPreparedForMarker(ready);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            prepared?.DisposeRoot();
            error = ex;
            GD.PrintErr($"[NpcSpawn] {marker.Name}: background commit failed: {ex.Message}");
            NpcSpawnCellSession.FailActorReadiness(ex);
        }
        finally
        {
            ReleaseOwnedMarker(marker, opToken);
        }
        SettleFinishedBackgroundMarker(marker, spec, bakedPath, error);
    }

    private static void ReleaseOwnedMarker(Node3D marker, object? opToken)
    {
        if (opToken is null || (QueuedMarkers.TryGetValue(marker, out var cur) && ReferenceEquals(cur, opToken)))
            QueuedMarkers.Remove(marker);
    }

    private static string? TryCommitPreparedForMarker(NpcRigBaker.PreparedNpcRig ready)
    {
        long weldStart = Stopwatch.GetTimestamp();
        ActorRigAssembly.WeldRigNeckSeam(ready.Rig.Root);
        NifSkinConverter.ApplyDeferredGi(ready.Rig.Root);
        NpcIdleClipConverter.PreloadClips(ready.Clips);
        if (NpcRigBaker.CommitPrepared(ready, Stopwatch.GetElapsedTime(weldStart).TotalMilliseconds, deferSave: true) is not { } result) return null;
        if (JustBakedScenes.Remove(result.ScenePath, out var stale) && GodotObject.IsInstanceValid(stale)) stale.Dispose();
        JustBakedScenes[result.ScenePath] = result.Scene;
        UnsavedScenes[result.ScenePath] = result.Scene;
        if (!_saving && Engine.GetMainLoop() is SceneTree tree) { tree.ProcessFrame += SaveUnsavedFrame; _saving = true; }
        return result.ScenePath;
    }

    private static void SaveUnsavedFrame()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        if (UnsavedScenes.Count == 0)
        {
            tree.ProcessFrame -= SaveUnsavedFrame;
            _saving = false;
            return;
        }
        if (Services.Interaction.DeferredSceneSavePolicy.ShouldSaveOne(UnsavedScenes.Count, tree.Paused)) SaveOldestUnsaved();
    }

    private static void SaveOldestUnsaved()
    {
        string? path = null;
        foreach (var key in UnsavedScenes.Keys) { path = key; break; }
        if (path is null) return;
        var scene = UnsavedScenes[path];
        UnsavedScenes.Remove(path);
        long start = Stopwatch.GetTimestamp();
        if (Services.Interaction.DeferredSceneSavePolicy.SaveOne(path, NpcRigSharing.IsCurrentScene, p => NpcRigBaker.SaveBaked(p, scene), NpcRigBaker.DropFailedSave))
            GD.Print($"[NpcSpawn] Saved {path} in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0}ms.");
    }

    private static string MarkerBaseKey(Node3D marker, string fallback)
    {
        if (!marker.HasMeta(NpcPuppetMeta.BaseKeyMeta)) return fallback;
        using var meta = marker.GetMeta(NpcPuppetMeta.BaseKeyMeta);
        string raw = meta.AsString();
        return raw.Length > 0 ? raw : fallback;
    }

    private static void SettleFinishedBackgroundMarker(Node3D marker, NpcBakeSpec spec, string? bakedPath, Exception? commitError)
    {
        if (!GodotObject.IsInstanceValid(marker) || !marker.IsInsideTree()) return;
        string baseKey = MarkerBaseKey(marker, spec.NpcKey);
        if (commitError is not null)
        {
            if (_pumpHandler is not null) RetrySpawn(marker, null, baseKey, _pumpHandler);
            return;
        }
        if (bakedPath is null && spec.Outfit is null)
        {
            FailedBakes.RecordNpcFailure(spec.NpcKey);
            NpcSpawnCellSession.FailActorReadiness($"{marker.Name}: no puppet, the rig for {spec.NpcKey} could not be built");
            if (_pumpHandler is not null) RetrySpawn(marker, spec.NpcKey, baseKey, _pumpHandler);
            return;
        }
        if (bakedPath is null && spec.Outfit is not null)
        {
            FailedBakes.RecordOutfitFailure(spec.NpcKey, spec.Outfit);
            bool baseNeedsBake = NeedsBake(spec.NpcKey, spec.Seed, outfit: null);
            string? basePreload = baseNeedsBake ? null : PreloadRigScene(spec.NpcKey, spec.Seed, outfit: null);
            NpcBakeSpec? baseSpec = baseNeedsBake ? spec with { Outfit = null } : null;
            if (!string.IsNullOrEmpty(basePreload))
                PreloadConsumers[basePreload] = PreloadConsumers.TryGetValue(basePreload, out var count) ? count + 1 : 1;
            QueuedMarkers.Add(marker, new object());
            PendingBakes.Enqueue(new PendingMarker(marker, baseNeedsBake, basePreload, baseSpec));
            EnsurePumpConnected();
            return;
        }
        QueuedMarkers.Add(marker, new object());
        PendingBakes.Enqueue(new PendingMarker(marker, NeedsBake: false, bakedPath, BakeSpec: null));
        EnsurePumpConnected();
    }

    private static void DrainAbandonedRigPreloads()
    {
        if (AbandonedRigPreloads.Count == 0) return;
        AbandonedRigPreloads.Drain(PollBakePreloadStatus, DisposeAbandonedBakePreload);
    }

    private static ThreadedLoadPollStatus PollBakePreloadStatus(string path)
    {
        var status = ResourceLoader.LoadThreadedGetStatus(path);
        if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            return ThreadedLoadPollStatus.InProgress;
        return status == ResourceLoader.ThreadLoadStatus.Loaded
            ? ThreadedLoadPollStatus.Loaded
            : ThreadedLoadPollStatus.FailedOrInvalid;
    }

    private static void DisposeAbandonedBakePreload(string path)
    {
        ResourceLoader.LoadThreadedGet(path)?.Dispose();
    }

    private static PackedScene? LoadBakedScene(string path)
    {
        if (JustBakedScenes.Remove(path, out var justBaked) && GodotObject.IsInstanceValid(justBaked))
            return justBaked;
        if (UnsavedScenes.TryGetValue(path, out var unsaved))
        {
            if (GodotObject.IsInstanceValid(unsaved) && NpcRigSharing.IsCurrentScene(path)) return unsaved;
            UnsavedScenes.Remove(path);
        }
        if (!NpcRigSharing.IsCurrentScene(path)) return null;
        if (PreloadedPaths.Contains(path))
        {
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            PreloadedPaths.Remove(path);
            if (status == ResourceLoader.ThreadLoadStatus.Loaded || status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                var loaded = ResourceLoader.LoadThreadedGet(path);
                if (loaded is PackedScene preloaded) return preloaded;
                loaded?.Dispose();
            }
        }
        return GD.Load<PackedScene>(path);
    }
}

internal static class NpcRigBaker
{
    internal static bool Unavailable { get; private set; }

    internal static void Reset() => Unavailable = false;

    private static BakedRigResult? MarkUnavailable(string reason)
    {
        if (!Unavailable) GD.Print($"[NpcSpawn] cannot build NPC rigs: {reason}. Markers that have no baked scene stay inert.");
        Unavailable = true;
        return null;
    }

    internal sealed class PreparedNpcRig(RadicleKey key, string? outfit, NpcBakePlan plan, ActorRig rig, NpcClipSet clips)
    {
        public RadicleKey Key { get; } = key;
        public string? Outfit { get; } = outfit;
        public NpcBakePlan Plan { get; } = plan;
        public ActorRig Rig { get; } = rig;
        public NpcClipSet Clips { get; } = clips;

        public void DisposeRoot()
        {
            if (GodotObject.IsInstanceValid(Rig.Root)) Rig.Root.Free();
        }
    }

    internal static BakedRigResult? Bake(RadicleKey key, string npcKey, ulong seed, ushort level, string? outfit = null)
    {
        var fo4 = ToolPaths.Fallout4Root();
        if (fo4 == null) return MarkUnavailable("the Fallout 4 install was not found");
        string dataDir = Path.Combine(fo4, "Data");
        return PrepareBake(key, npcKey, seed, level, outfit, dataDir) is { } prepared
            ? CommitPrepared(prepared)
            : null;
    }

    internal static PreparedNpcRig? PrepareBake(RadicleKey key, string npcKey, ulong seed, ushort level, string? outfit, string dataDir)
    {
        var request = new NpcBakeRequest(key, npcKey, seed, level, outfit);
        if (!TryReadBakePlan(request, out var plan)) return null;
        return PrepareRigFromPlan(key, dataDir, plan, outfit);
    }

    internal static bool TryCollectBakePlan(RadicleKey key, string npcKey, ulong seed, ushort level, string? outfit, out NpcBakePlan plan) =>
        TryReadBakePlan(new NpcBakeRequest(key, npcKey, seed, level, outfit), out plan);

    private static bool TryReadBakePlan(NpcBakeRequest request, out NpcBakePlan plan)
    {
        plan = default;
        NpcBakePlan? read = null;
        var ok = PlayRecordAccess.TryReadRecords(records => ReadBakePlan(records, request), out read, ex => GD.PrintErr($"[NpcSpawn] {request.Key}: {ex.GetType().Name}: {ex.Message}; no puppet."));
        if (!ok || read is not { } found) return false;
        plan = found;
        return true;
    }

    private static NpcBakePlan? ReadBakePlan(RecordSource records, NpcBakeRequest request)
    {
        var reader = new RadicleRecordReader(records);
        var id = RecordKey.Format(request.Key);
        if (!BakerRecordFacts.IsNpc(reader, id) || records.Winner(request.Key) is not { } record)
        {
            GD.PrintErr($"[NpcSpawn] {request.Key}: no winning NPC_ record in the load order; no puppet.");
            return null;
        }
        var visual = BakerRecordFacts.NpcVisual(records, record, request.Level, request.Seed);
        if (!TryReadSkeletonEntry(records, request.Key, visual, out var skeletonEntry))
            return null;
        if (!TryResolveBakeScenePath(records, request, record, ref visual, out var scenePath))
            return null;
        return BuildBakePlan(records, request, record, visual, scenePath, skeletonEntry);
    }

    private static bool TryResolveBakeScenePath(RecordSource records, NpcBakeRequest request, RadicleRecord record, ref RadicleNpcVisual visual, out string scenePath)
    {
        scenePath = "";
        if (request.Outfit != null)
        {
            if (NpcRigSharing.DressedPath(request.Key, request.Outfit, request.Seed) is not { } dressedPath
                || NpcOutfitSwap.Dress(records, record, visual, request.Outfit, request.Level, request.Seed) is not { } dressed)
                return false;
            visual = dressed;
            scenePath = dressedPath;
            return true;
        }
        var shared = NpcRigSharing.IsShared(request.NpcKey, visual, probe => BakerRecordFacts.NpcVisual(records, record, request.Level, probe));
        scenePath = shared ? NpcRigSharing.SharedPath(request.Key) : NpcRigSharing.SeededPath(request.Key, request.Seed);
        return true;
    }

    private static NpcBakePlan BuildBakePlan(RecordSource records, NpcBakeRequest request, RadicleRecord record, RadicleNpcVisual visual, string scenePath, string skeletonEntry)
    {
        var entries = NpcHeadParts.ResolveEntries(records.Environment, record, visual, request.Level, request.Seed,
            entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null,
            unsafeEntry => GD.PrintErr($"[NpcSpawn] {request.Key}: mesh entry '{unsafeEntry}' is not a relative archive path; skipped."));
        var decodedFaceGen = SafeFaceGen(records, record, request.Level, request.Seed, request.Key);
        var hairRamp = HairColorRamp.Reader(records);
        return new NpcBakePlan(scenePath, skeletonEntry, visual, entries,
            NpcHeadParts.HairTintFromColorForm(decodedFaceGen?.HairColor, hairRamp),
            ActorFaceGenData.FromNpcFaceGen(decodedFaceGen, NpcHeadParts.TextureSetReader(records.Environment), hairRamp),
            SafeRaceRows(records, visual, request.Key));
    }

    private static IReadOnlyList<RadicleRaceRow>? SafeRaceRows(RecordSource records, RadicleNpcVisual visual, RadicleKey key)
    {
        if (visual.Race is not { } race) return null;
        try { return FurnitureClipDirs.RaceChain(k => FurnitureRaceClipLookup.ReadRace(records, k), race); }
        catch (Exception ex) when (ex is RadicleExceptionType or InvalidOperationException)
        {
            GD.PrintErr($"[NpcSpawn] {key}: race animation rows did not read ({ex.Message})");
            return null;
        }
    }

    private static RadicleNpcFaceGen? SafeFaceGen(RecordSource records, RadicleRecord record, ushort level, ulong seed, RadicleKey key)
    {
        try { return BakerRecordFacts.NpcFaceGen(records, record, level, seed); }
        catch (Exception ex) when (ex is RadicleExceptionType or InvalidOperationException)
        {
            GD.Print($"[NpcSpawn] {key}: FaceGen decode fallback ({ex.Message})");
            return null;
        }
    }

    private static bool TryReadSkeletonEntry(RecordSource records, RadicleKey key, RadicleNpcVisual visual, out string skeletonEntry)
    {
        skeletonEntry = visual.SkeletonHkxEntry ?? "";
        if (visual.SkeletonHkxEntry is { } entry && ActorRigAssembly.IsSafeEntry(entry))
        {
            static TextureService.DataFile? Find(string path) => TextureService.FindDataFile(Fo4VfsConfig.Normalize(path));
            var archives = GameLoader.HasLoadOrder ? GameLoader.RadicleArchives : null;
            if (Find(entry) == null && OpenCommonwealth.Services.GameDataConversion.RadicleRigHairRecordDoorway.Create(records.Environment).BehaviourRigEntry(visual, path => Find(path)?.Read(), archives) is { } rig)
                skeletonEntry = rig;
            return true;
        }
        GD.Print($"[NpcSpawn] {key}: stub, Radicle returned no usable skeleton for race {visual.RaceEditorId ?? "?"}; no puppet.");
        foreach (var stub in visual.Stubs) GD.Print($"[NpcSpawn] {key}: stub, {stub}");
        return false;
    }

    private static PreparedNpcRig? PrepareRigFromPlan(RadicleKey key, string dataDir, NpcBakePlan plan, string? outfit)
    {
        string temp = Path.Combine(Path.GetTempPath(), "OCNpcRig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            GameLoader.EnsureAssetRoots(dataDir);
            if (plan.Entries.Count == 0)
            {
                GD.Print($"[NpcSpawn] {key}: stub, no body parts from Radicle for race {plan.Visual.RaceEditorId ?? "?"}; no puppet.");
                foreach (var stub in plan.Visual.Stubs) GD.Print($"[NpcSpawn] {key}: stub, {stub}");
                return null;
            }
            var tint = plan.Visual.SkinTint is { Length: >= 3 } skinTint ? skinTint : null;
            var rig = ActorRigAssembly.Build($"Npc_{key.LocalId:X8}", plan.SkeletonEntry, ActorRigAssembly.SkeletonScenePath(plan.SkeletonEntry),
                plan.Entries, tint, dataDir, temp, TextureService.ResolveNif, plan.HairTint, plan.FaceGen);
            if (rig == null) { GD.PrintErr($"[NpcSpawn] {key}: no skinned meshes came out of {plan.Entries.Count} part(s); no puppet."); return null; }
            var clips = NpcIdle.ResolveClips(NpcClipSet.FromVisual(plan.Visual), plan.SkeletonEntry, dataDir, temp, plan.Visual.Female, plan.RaceRows);
            NpcIdle.Ensure(clips, plan.SkeletonEntry, dataDir, temp);
            foreach (string clipEntry in clips.Entries) NpcIdle.LoadClip(clipEntry);
            return new PreparedNpcRig(key, outfit, plan, rig, clips);
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception ex) { GD.Print($"[NpcSpawn] {key}: temp folder {temp} was not removed ({ex.Message})."); }
        }
    }

    internal static BakedRigResult? CommitPrepared(PreparedNpcRig prepared, double weldMs = 0, bool deferSave = false)
    {
        long packStart = Stopwatch.GetTimestamp();
        var key = prepared.Key;
        var plan = prepared.Plan;
        var rig = prepared.Rig;
        var clips = prepared.Clips;
        rig.Root.SetMeta(NpcPuppetMeta.IdleMeta, clips.Idle ?? "");
        rig.Root.SetMeta(NpcPuppetMeta.ClipsMeta, clips.Serialize());
        rig.Root.SetMeta(NpcPuppetMeta.SkeletonMeta, plan.SkeletonEntry);
        rig.Root.SetMeta(NpcPuppetMeta.StubsMeta, string.Join('\n', plan.Visual.Stubs));
        var scene = new PackedScene();
        bool transferred = false;
        try
        {
            var err = scene.Pack(rig.Root);
            rig.Root.Free();
            if (err != Error.Ok) { GD.PrintErr($"[NpcSpawn] {key}: pack failed: {err}"); return null; }
            long saveStart = Stopwatch.GetTimestamp();
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(plan.ScenePath.GetBaseDir()));
            NpcRigSharing.InvalidateScene(plan.ScenePath);
            if (deferSave)
            {
                scene.TakeOverPath(plan.ScenePath);
                NpcRigSharing.MarkUnsaved(plan.ScenePath);
            }
            else if (!SaveBaked(plan.ScenePath, scene)) return null;
            long saveEnd = Stopwatch.GetTimestamp();
            if (plan.ScenePath == NpcRigSharing.SharedPath(key)) NpcRigSharing.RetireSeeded(key);
            else if (prepared.Outfit == null) NpcRigSharing.RetireShared(key);
            string save = deferSave ? "deferred" : $"{Stopwatch.GetElapsedTime(saveStart, saveEnd).TotalMilliseconds:F0}ms";
            GD.Print($"[NpcSpawn] Baked {plan.ScenePath} ({rig.Skinned} skinned meshes, race {plan.Visual.RaceEditorId ?? "?"}, female {plan.Visual.Female}; " +
                $"weld={weldMs:F0}ms pack={Stopwatch.GetElapsedTime(packStart, saveStart).TotalMilliseconds:F0}ms save={save}).");
            transferred = true;
            return new BakedRigResult(plan.ScenePath, scene);
        }
        finally
        {
            if (!transferred) scene.Dispose();
        }
    }

    internal static bool SaveBaked(string path, PackedScene scene)
    {
        try
        {
            var err = ResourceSaver.Save(scene, path, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok)
            {
                GD.PrintErr($"[NpcSpawn] {path}: save failed: {err}");
                return false;
            }
            scene.TakeOverPath(path);
            NpcRigSharing.StampScene(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"[NpcSpawn] {path}: save failed: {ex.Message}");
            return false;
        }
    }

    internal static void DropFailedSave(string path)
    {
        try
        {
            NpcRigSharing.InvalidateScene(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"[NpcSpawn] {path}: stamp cleanup failed: {ex.Message}");
        }
    }

    private readonly record struct NpcBakeRequest(
        RadicleKey Key,
        string NpcKey,
        ulong Seed,
        ushort Level,
        string? Outfit);

    internal readonly record struct NpcBakePlan(
        string ScenePath,
        string SkeletonEntry,
        RadicleNpcVisual Visual,
        List<string> Entries,
        float[]? HairTint,
        ActorFaceGenData? FaceGen,
        IReadOnlyList<RadicleRaceRow>? RaceRows = null);
}
