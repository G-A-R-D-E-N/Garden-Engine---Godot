using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Papyrus.LiveState;

namespace OpenCommonwealth;

internal static class InteriorNpcSpawnPump
{
    private sealed class PendingInteriorMarker(
        Node3D marker,
        Node3D puppets,
        string? preloadPath,
        string refKeyMeta,
        string baseKeyMeta,
        Func<Node3D, Node, bool, Node3D?> spawnMarker)
    {
        public Node3D Marker { get; } = marker;
        public Node3D Puppets { get; } = puppets;
        public string? PreloadPath { get; } = preloadPath;
        public string RefKeyMeta { get; } = refKeyMeta;
        public string BaseKeyMeta { get; } = baseKeyMeta;
        public Func<Node3D, Node, bool, Node3D?> SpawnMarker { get; } = spawnMarker;
        public int WaitFrames { get; set; }
    }

    private static readonly Queue<PendingInteriorMarker> PendingInteriorSpawns = new();
    private static readonly ConditionalWeakTable<Node3D, object> QueuedInteriorMarkers = new();
    private static readonly HashSet<string> ActiveRigPreloads = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ThreadedPreloadDrainQueue AbandonedInteriorPreloads = new();
    private static bool _interiorPumpHooked;
    private static bool _interiorLegacyCleaned;

    internal static int PendingInteriorCount => PendingInteriorSpawns.Count;

    internal static int SpawnInterior(
        Node cellRoot,
        string markerGroup,
        string puppetsName,
        ushort spawnLevel,
        string baseTypeMeta,
        string baseKeyMeta,
        string refKeyMeta,
        string resolvedMeta,
        string chosenScriptsMeta,
        PuppetBuilder buildPuppet,
        Func<Node3D, Node, bool, Node3D?> spawnMarker,
        Func<Node, int> fallbackSpawnAll)
    {
        if (!GodotObject.IsInstanceValid(cellRoot))
        {
            GD.PushWarning("[NpcSpawn] interior spawn skipped: cell root is no longer valid.");
            return 0;
        }
        var markers = new List<Node3D>();
        NpcSpawnDiagnostics.CollectMarkers(cellRoot, markers, markerGroup);
        if (LeveledSpawnHost.AttachCell(cellRoot))
        {
            NpcLeveledResolver.ClearPinsForMarkers(cellRoot, markers, refKeyMeta);
            if (cellRoot.HasMeta(NpcSpawnCellSession.LeveledResolvedLevelMeta))
                cellRoot.RemoveMeta(NpcSpawnCellSession.LeveledResolvedLevelMeta);
        }
        spawnLevel = LeveledSpawnHost.LevelForCell(cellRoot, spawnLevel);
        if (!InteriorNpcSpawnPolicy.ShouldTimeSliceCell(markers.Count, cellRoot.IsInsideTree()))
            return fallbackSpawnAll(cellRoot);

        if (cellRoot.HasNode(puppetsName))
            return 0;

        try
        {
            NpcBakeQueue.Reset();
            NpcSpawnStats.Reset();
            NpcSpawnAttachments.ResetAnimationLedger();
            NpcRigBaker.Reset();
            if (cellRoot.GetTree() is { } cellTree)
                CompanionCarry.Ensure(cellTree, buildPuppet);
            else
                GD.PushWarning($"[NpcSpawn] cell {cellRoot.Name} has no scene tree; companion carry not set up for this interior spawn.");
            NpcLeveledResolver.ResolveMarkers(markers, spawnLevel, baseTypeMeta, baseKeyMeta, refKeyMeta, chosenScriptsMeta);
            EngineLiveState.Readiness.Pending(Subsystem.Actors);
            if (!_interiorLegacyCleaned)
            {
                NpcBakeQueue.CleanLegacy();
                _interiorLegacyCleaned = true;
            }

            var puppets = new Node3D { Name = puppetsName };
            cellRoot.AddChild(puppets);

            var sw = Stopwatch.StartNew();
            int spawned = 0;
            int queued = 0;
            for (int i = 0; i < markers.Count; i++)
            {
                var marker = markers[i];
                using var markerRefVar = marker.GetMeta(refKeyMeta, "");
                if (!NpcSpawnCellSession.IsMarkerEnabled(marker)
                    || NpcSpawnCellSession.SkipsMarker(markerRefVar.AsString()))
                {
                    var skippedPuppet = spawnMarker(marker, puppets, true);
                    NpcSpawnDiagnostics.TraceMarker(marker, skippedPuppet, NpcBakeQueue.IsQueued(marker), refKeyMeta, baseKeyMeta, baseTypeMeta, resolvedMeta);
                    NpcSpawnCellSession.RecordSpawnedPuppet(marker, skippedPuppet, refKeyMeta, baseKeyMeta);
                    continue;
                }

                string? rigPath = TryResolveCurrentRigPath(marker, spawnLevel, baseTypeMeta, baseKeyMeta, refKeyMeta);
                bool rigCached = rigPath is not null && ResourceLoader.HasCached(rigPath);
                if (!InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(markers.Count, true, rigCached, spawned, sw.Elapsed.TotalMilliseconds))
                {
                    var puppet = spawnMarker(marker, puppets, true);
                    if (puppet is not null) spawned++;
                    NpcSpawnDiagnostics.TraceMarker(marker, puppet, NpcBakeQueue.IsQueued(marker), refKeyMeta, baseKeyMeta, baseTypeMeta, resolvedMeta);
                    NpcSpawnCellSession.RecordSpawnedPuppet(marker, puppet, refKeyMeta, baseKeyMeta);
                    continue;
                }

                if (rigPath is not null && !rigCached)
                    RequestRigPreload(rigPath);
                EnqueueInteriorMarker(marker, puppets, rigPath, refKeyMeta, baseKeyMeta, spawnMarker);
                queued++;
            }

            if (EngineLiveState.Readiness.StatusOf(Subsystem.Actors).State == ReadyState.Pending)
                EngineLiveState.Readiness.Ready(Subsystem.Actors);
            NpcSpawnAttachments.BindCellPuppets(cellRoot, puppets);
            GD.Print($"[NpcSpawn] {spawned} of {markers.Count} NPC marker(s) spawned, {queued} queued for timed interior spawn.");
            return spawned;
        }
        catch (Exception ex)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Actors, ex);
            throw;
        }
    }

    private static string? TryResolveCurrentRigPath(
        Node3D marker,
        ushort spawnLevel,
        string baseTypeMeta,
        string baseKeyMeta,
        string refKeyMeta)
    {
        using var baseTypeVar = marker.GetMeta(baseTypeMeta, "");
        using var baseKeyVar = marker.GetMeta(baseKeyMeta, "");
        string baseType = baseTypeVar.AsString();
        string baseKey = baseKeyVar.AsString();
        string refKey;
        if (marker.HasMeta(refKeyMeta))
        {
            using var refKeyVar = marker.GetMeta(refKeyMeta);
            refKey = refKeyVar.AsString();
        }
        else
            refKey = marker.GetPath().ToString();
        if (NpcLeveledResolver.ChoiceOf(baseType, baseKey, refKey, spawnLevel) is not { } choice || choice.BaseType != "Npc")
            return null;
        if (!GameLoader.TryParseKey(choice.NpcKey, out var key) || Path.GetFileName(key.Plugin) != key.Plugin)
            return null;
        var outfit = NpcBakeQueue.Wearable(choice.NpcKey, NpcPuppetSpawner.OutfitFor(marker, refKey));
        return NpcRigSharing.CurrentPath(key, choice.NpcKey, NpcPuppetMeta.SeedFor(refKey), outfit);
    }

    private static void RequestRigPreload(string path)
    {
        if (ResourceLoader.HasCached(path)) return;
        bool reclaimed = AbandonedInteriorPreloads.Reclaim(path);
        if (!ActiveRigPreloads.Add(path)) return;
        if (!reclaimed && ResourceLoader.LoadThreadedRequest(path, nameof(PackedScene)) != Error.Ok)
            ActiveRigPreloads.Remove(path);
    }

    private static void EnqueueInteriorMarker(
        Node3D marker,
        Node3D puppets,
        string? preloadPath,
        string refKeyMeta,
        string baseKeyMeta,
        Func<Node3D, Node, bool, Node3D?> spawnMarker)
    {
        if (QueuedInteriorMarkers.TryGetValue(marker, out _))
            return;
        QueuedInteriorMarkers.Add(marker, new object());
        PendingInteriorSpawns.Enqueue(new PendingInteriorMarker(marker, puppets, preloadPath, refKeyMeta, baseKeyMeta, spawnMarker));
        if (!_interiorPumpHooked && Engine.GetMainLoop() is SceneTree tree)
        {
            tree.ProcessFrame += PumpInteriorFrame;
            _interiorPumpHooked = true;
        }
    }

    private static void PumpInteriorFrame()
    {
        DrainAbandonedInteriorPreloads();
        int toInspect = PendingInteriorSpawns.Count;
        if (toInspect > 0)
        {
            var sw = Stopwatch.StartNew();
            int spawnedThisFrame = 0;
            for (int i = 0; i < toInspect && PendingInteriorSpawns.Count > 0; i++)
            {
                if (!InteriorNpcSpawnPolicy.CanContinuePumpFrame(spawnedThisFrame, sw.Elapsed.TotalMilliseconds))
                    break;
                var item = PendingInteriorSpawns.Dequeue();
                if (!GodotObject.IsInstanceValid(item.Marker) || !item.Marker.IsInsideTree()
                    || !GodotObject.IsInstanceValid(item.Puppets) || !item.Puppets.IsInsideTree())
                {
                    QueuedInteriorMarkers.Remove(item.Marker);
                    AbandonInteriorPreloadIfUnused(item.PreloadPath);
                    continue;
                }

                PackedScene? pinnedScene = null;
                if (item.PreloadPath is { } path && ActiveRigPreloads.Contains(path))
                {
                    var status = ResourceLoader.LoadThreadedGetStatus(path);
                    if (InteriorNpcSpawnPolicy.ShouldWaitForPreload(status == ResourceLoader.ThreadLoadStatus.InProgress, item.WaitFrames))
                    {
                        item.WaitFrames++;
                        PendingInteriorSpawns.Enqueue(item);
                        continue;
                    }
                    if (status == ResourceLoader.ThreadLoadStatus.InProgress)
                    {
                        AbandonInteriorPreloadIfUnused(path);
                    }
                    else
                    {
                        ActiveRigPreloads.Remove(path);
                        if (status == ResourceLoader.ThreadLoadStatus.Loaded)
                        {
                            var loaded = ResourceLoader.LoadThreadedGet(path);
                            if (loaded is PackedScene scene) pinnedScene = scene;
                            else loaded?.Dispose();
                        }
                    }
                }

                using (pinnedScene)
                {
                    QueuedInteriorMarkers.Remove(item.Marker);
                    var puppet = item.SpawnMarker(item.Marker, item.Puppets, true);
                    if (puppet is not null)
                    {
                        NpcSpawnCellSession.RecordSpawnedPuppet(item.Marker, puppet, item.RefKeyMeta, item.BaseKeyMeta);
                        NonskinSubsurfaceBinder.Bind(puppet);
                        spawnedThisFrame++;
                    }
                }
            }
        }

        if (PendingInteriorSpawns.Count == 0 && AbandonedInteriorPreloads.Count == 0 && _interiorPumpHooked && Engine.GetMainLoop() is SceneTree tree)
        {
            tree.ProcessFrame -= PumpInteriorFrame;
            _interiorPumpHooked = false;
        }
    }

    private static void AbandonInteriorPreloadIfUnused(string? preloadPath)
    {
        if (string.IsNullOrEmpty(preloadPath) || !ActiveRigPreloads.Contains(preloadPath))
            return;
        foreach (var pending in PendingInteriorSpawns)
            if (string.Equals(pending.PreloadPath, preloadPath, StringComparison.OrdinalIgnoreCase))
                return;
        ActiveRigPreloads.Remove(preloadPath);
        AbandonedInteriorPreloads.Abandon(preloadPath);
    }

    private static void DrainAbandonedInteriorPreloads()
    {
        if (AbandonedInteriorPreloads.Count == 0) return;
        AbandonedInteriorPreloads.Drain(PollInteriorPreloadStatus, DisposeAbandonedInteriorPreload);
    }

    private static ThreadedLoadPollStatus PollInteriorPreloadStatus(string path)
    {
        var status = ResourceLoader.LoadThreadedGetStatus(path);
        if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            return ThreadedLoadPollStatus.InProgress;
        return status == ResourceLoader.ThreadLoadStatus.Loaded
            ? ThreadedLoadPollStatus.Loaded
            : ThreadedLoadPollStatus.FailedOrInvalid;
    }

    private static void DisposeAbandonedInteriorPreload(string path)
    {
        using var resource = ResourceLoader.LoadThreadedGet(path);
    }
}
