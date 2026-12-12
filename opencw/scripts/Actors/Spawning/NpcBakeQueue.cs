using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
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

namespace OpenCommonwealth;

internal readonly record struct BakedRigResult(string ScenePath, PackedScene Scene);

internal static class NpcBakeQueue
{
    private readonly record struct PendingMarker(Node3D Marker, bool NeedsBake);

    private static readonly NpcBakeFailureLedger FailedBakes = new();
    private static readonly HashSet<string> PreloadedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ThreadedPreloadDrainQueue AbandonedRigPreloads = new();
    private static readonly SpawnRetryBudget SpawnRetries = new(2);
    private static readonly Queue<PendingMarker> PendingBakes = new();
    private static readonly ConditionalWeakTable<Node3D, object> QueuedMarkers = new();
    private static bool _pumping;
    private static Func<Node3D, bool>? _pumpHandler;

    internal static int PendingCount => PendingBakes.Count;
    internal static string? LastFailedKey => FailedBakes.LastFailedKey;

    internal static void ResetLastFailure() => FailedBakes.ResetLastFailure();

    internal static string SeededPath(RadicleKey key, ulong seed) => NpcRigSharing.SeededPath(key, seed);

    internal static void CleanLegacy() => NpcRigSharing.CleanLegacy();

    internal static void Reset()
    {
        FailedBakes.Clear();
        foreach (string path in PreloadedPaths)
            AbandonedRigPreloads.Abandon(path);
        PreloadedPaths.Clear();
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

    internal static void PreloadRigScene(string npcKey, ulong seed, string? outfit = null)
    {
        if (!PlayRecordAccess.TryParseFormKey(npcKey, out var key) || Path.GetFileName(key.Plugin) != key.Plugin) return;
        var path = NpcRigSharing.CurrentPath(key, npcKey, seed, Wearable(npcKey, outfit));
        if (path == null || ResourceLoader.HasCached(path)) return;
        bool reclaimed = AbandonedRigPreloads.Reclaim(path);
        if (!PreloadedPaths.Add(path)) return;
        if (!reclaimed && ResourceLoader.LoadThreadedRequest(path, nameof(PackedScene)) != Error.Ok)
            PreloadedPaths.Remove(path);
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
        using (var scatterSetting = ProjectSettings.GetSetting("garden/skin/npc_scatter", false))
            SkinScatterBake.Enabled = scatterSetting.AsBool();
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

    internal static void EnqueueMarker(Node3D marker, Func<Node3D, bool> pumpHandler, bool needsBake = true)
    {
        if (!GodotObject.IsInstanceValid(marker)) return;
        _pumpHandler = pumpHandler;
        if (QueuedMarkers.TryGetValue(marker, out _)) return;
        QueuedMarkers.Add(marker, new object());
        PendingBakes.Enqueue(new PendingMarker(marker, needsBake));
        if (!_pumping && Engine.GetMainLoop() is SceneTree tree)
        {
            tree.ProcessFrame += PumpFrame;
            _pumping = true;
        }
    }

    internal static void Pump(Func<Node3D, bool> pumpHandler)
    {
        _pumpHandler = pumpHandler;
        PumpStep(ignoreStreamingHold: true);
    }

    private static void PumpFrame() => PumpStep(ignoreStreamingHold: false);

    private static void PumpStep(bool ignoreStreamingHold)
    {
        DrainAbandonedRigPreloads();
        int toInspect = PendingBakes.Count;
        if (toInspect > 0)
        {
            bool streaming = !ignoreStreamingHold && EngineLiveState.IsWorldStreaming;
            var sw = Stopwatch.StartNew();
            int processed = 0;
            int bakesThisFrame = 0;
            for (int i = 0; i < toInspect && PendingBakes.Count > 0; i++)
            {
                if (!NpcSpawnFrameBudget.CanContinuePump(processed, bakesThisFrame, sw.Elapsed.TotalMilliseconds))
                    break;
                var item = PendingBakes.Dequeue();
                if (item.NeedsBake && NpcSpawnFrameBudget.ShouldDeferUnbakedMarker(streaming, bakesThisFrame))
                {
                    PendingBakes.Enqueue(item);
                    continue;
                }
                QueuedMarkers.Remove(item.Marker);
                if (_pumpHandler?.Invoke(item.Marker) == true)
                {
                    processed++;
                    if (item.NeedsBake) bakesThisFrame++;
                    if (ignoreStreamingHold) break;
                }
            }
        }
        if (PendingBakes.Count == 0 && AbandonedRigPreloads.Count == 0 && _pumping && Engine.GetMainLoop() is SceneTree tree)
        {
            tree.ProcessFrame -= PumpFrame;
            _pumping = false;
        }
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
        using var resource = ResourceLoader.LoadThreadedGet(path);
    }

    private static PackedScene? LoadBakedScene(string path)
    {
        if (!NpcRigSharing.IsCurrentScene(path)) return null;
        if (PreloadedPaths.Remove(path)
            && ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.Loaded)
        {
            var loaded = ResourceLoader.LoadThreadedGet(path);
            if (loaded is PackedScene preloaded) return preloaded;
            loaded?.Dispose();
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

    internal static BakedRigResult? Bake(RadicleKey key, string npcKey, ulong seed, ushort level, string? outfit = null)
    {
        var fo4 = ToolPaths.Fallout4Root();
        if (fo4 == null) return MarkUnavailable("the Fallout 4 install was not found");
        string dataDir = Path.Combine(fo4, "Data");
        var request = new NpcBakeRequest(key, npcKey, seed, level, outfit);
        if (!TryReadBakePlan(request, out var plan)) return null;
        return BakeRigFromPlan(key, dataDir, plan, outfit);
    }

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
        if (!TryReadSkeletonEntry(request.Key, visual, out var skeletonEntry))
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
        return new NpcBakePlan(scenePath, skeletonEntry, visual, entries,
            NpcHeadParts.HairTintFromColorForm(decodedFaceGen?.HairColor),
            ActorFaceGenData.FromNpcFaceGen(decodedFaceGen, NpcHeadParts.TextureSetReader(records.Environment)));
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

    private static bool TryReadSkeletonEntry(RadicleKey key, RadicleNpcVisual visual, out string skeletonEntry)
    {
        skeletonEntry = visual.SkeletonHkxEntry ?? "";
        if (visual.SkeletonHkxEntry is { } entry && ActorRigAssembly.IsSafeEntry(entry))
        {
            skeletonEntry = entry;
            return true;
        }
        GD.Print($"[NpcSpawn] {key}: stub, Radicle returned no usable skeleton for race {visual.RaceEditorId ?? "?"}; no puppet.");
        foreach (var stub in visual.Stubs) GD.Print($"[NpcSpawn] {key}: stub, {stub}");
        return false;
    }

    private static BakedRigResult? BakeRigFromPlan(RadicleKey key, string dataDir, NpcBakePlan plan, string? outfit)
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
            return SaveBakedRig(key, dataDir, temp, plan, outfit, rig);
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception ex) { GD.Print($"[NpcSpawn] {key}: temp folder {temp} was not removed ({ex.Message})."); }
        }
    }

    private static BakedRigResult? SaveBakedRig(RadicleKey key, string dataDir, string temp, NpcBakePlan plan, string? outfit, ActorRig rig)
    {
        var clips = NpcIdle.ResolveClips(NpcClipSet.FromVisual(plan.Visual), plan.SkeletonEntry, dataDir, temp, plan.Visual.Female);
        NpcIdle.Ensure(clips, plan.SkeletonEntry, dataDir, temp);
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
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(plan.ScenePath.GetBaseDir()));
            NpcRigSharing.InvalidateScene(plan.ScenePath);
            err = ResourceSaver.Save(scene, plan.ScenePath, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok) { GD.PrintErr($"[NpcSpawn] {key}: save failed: {err}"); return null; }
            scene.TakeOverPath(plan.ScenePath);
            NpcRigSharing.StampScene(plan.ScenePath);
            if (plan.ScenePath == NpcRigSharing.SharedPath(key)) NpcRigSharing.RetireSeeded(key);
            else if (outfit == null) NpcRigSharing.RetireShared(key);
            GD.Print($"[NpcSpawn] Baked {plan.ScenePath} ({rig.Skinned} skinned meshes, race {plan.Visual.RaceEditorId ?? "?"}, female {plan.Visual.Female}).");
            transferred = true;
            return new BakedRigResult(plan.ScenePath, scene);
        }
        finally
        {
            if (!transferred) scene.Dispose();
        }
    }

    private readonly record struct NpcBakeRequest(
        RadicleKey Key,
        string NpcKey,
        ulong Seed,
        ushort Level,
        string? Outfit);

    private readonly record struct NpcBakePlan(
        string ScenePath,
        string SkeletonEntry,
        RadicleNpcVisual Visual,
        List<string> Entries,
        float[]? HairTint,
        ActorFaceGenData? FaceGen);
}
