using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;
using SlotState = OpenCommonwealth.Services.Worldspace.CellResidency.SlotState;

namespace OpenCommonwealth;

internal static class CellSlotLifecycle
{
    public static void RecomputeDesired(
        CellResidency cells,
        WorldspaceManifest manifest,
        Vector2I cell,
        int radius,
        int bucketSize,
        int epoch,
        int evictHysteresis,
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        Vector2I? keep = null)
    {
        PruneFailedRetries(failedRetries, cell, radius, bucketSize);

        var cellPlan = StreamRing.CellPlan(manifest, cell, radius, cells.Cells.Keys);
        var bucketPlan = StreamRing.BucketPlan(manifest, cell, radius, bucketSize, cells.Persistent.Keys);
        foreach (var key in cellPlan.Keep) cells.Refresh(cells.Cells, key, epoch);
        foreach (var key in bucketPlan.Keep) cells.Refresh(cells.Persistent, key, epoch);
        foreach (var load in cellPlan.Queue)
            EnsureQueued(cells, cells.Cells, load.Key, load.ResPath, false, load.Dist, epoch, failedRetries, retry: false);
        foreach (var load in bucketPlan.Queue)
            EnsureQueued(cells, cells.Persistent, load.Key, load.ResPath, true, load.Dist, epoch, failedRetries, retry: false);

        cells.MarkEvictions(cells.Cells, cell, false, bucketSize, radius, evictHysteresis, keep);
        cells.MarkEvictions(cells.Persistent, cell, true, bucketSize, radius, evictHysteresis, keep);
    }

    public static void RetryFailedCells(
        CellResidency cells,
        bool hasLastCell,
        Vector2I lastCell,
        int radius,
        int bucketSize,
        int epoch,
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries)
    {
        if (!hasLastCell || failedRetries.Count == 0) return;
        var now = Time.GetTicksMsec();
        var due = false;
        foreach (var retry in failedRetries.Values)
            if (!retry.Retried && now >= retry.Due) { due = true; break; }
        if (!due) return;
        List<(bool Persistent, Vector2I Key)>? expired = null;
        List<((bool Persistent, Vector2I Key) Key, string Path, ulong Due, int Dist)>? ready = null;
        foreach (var (key, retry) in failedRetries)
        {
            if (retry.Retried || now < retry.Due) continue;
            var dist = RetryDistance(key, lastCell, bucketSize);
            if (dist > radius)
            {
                (expired ??= new List<(bool, Vector2I)>()).Add(key);
                continue;
            }
            var slots = key.Persistent ? cells.Persistent : cells.Cells;
            if (slots.ContainsKey(key.Key)) continue;
            (ready ??= new List<((bool, Vector2I), string, ulong, int)>()).Add((key, retry.Path, retry.Due, dist));
        }
        if (expired != null)
            for (int i = 0; i < expired.Count; i++) failedRetries.Remove(expired[i]);
        if (ready != null)
        {
            for (int i = 0; i < ready.Count; i++)
            {
                var item = ready[i];
                failedRetries[item.Key] = (item.Path, item.Due, true);
                var slots = item.Key.Persistent ? cells.Persistent : cells.Cells;
                EnsureQueued(cells, slots, item.Key.Key, item.Path, item.Key.Persistent, item.Dist, epoch, failedRetries, retry: true);
            }
        }
    }

    public static int LifecycleDistance(Slot slot, bool hasLastCell, Vector2I lastCell, int bucketSize)
    {
        if (!hasLastCell) return 0;
        return slot.IsPersistent
            ? StreamRing.BucketDistance(slot.Key, lastCell, bucketSize)
            : WorldGrid.Chebyshev(slot.Key, lastCell);
    }

    public static Vector3 BucketOrigin(Vector2I bucket, int bucketSize) =>
        WorldGrid.CellOrigin(new Vector2I(bucket.X * bucketSize, bucket.Y * bucketSize));

    public static bool TryPrepareInstance(
        Slot slot,
        int epoch,
        int radius,
        bool hasLastCell,
        Vector2I lastCell,
        int bucketSize,
        bool ignoreClutterFade,
        bool flushReplaceOnce,
        WorldspaceManifest? manifest,
        Dictionary<Resource, int> sceneHolders,
        Action<Slot> discardSlot,
        Action<Slot> noteFailure,
        out Node3D inst)
    {
        inst = null!;
        if (slot.State != SlotState.Loading || slot.Loaded == null) return false;

        if (slot.Epoch != epoch || !StreamRing.Wanted(LifecycleDistance(slot, hasLastCell, lastCell, bucketSize), radius))
        {
            discardSlot(slot);
            return false;
        }

        if (slot.LiveBuild is { } live)
            live.ClearFadeRanges = ignoreClutterFade;
        Node? instance;
        try { instance = CellLoadPump.InstantiateSlot(slot, flushReplaceOnce, sceneHolders); }
        catch
        {
            discardSlot(slot);
            throw;
        }
        if (instance is not Node3D node3D)
        {
            GD.PrintErr($"WorldspaceStreamer: {slot.ResPath} root is not a Node3D; skipping.");
            noteFailure(slot);
            instance?.Free();
            discardSlot(slot);
            return false;
        }

        node3D.Position = slot.IsPersistent ? BucketOrigin(slot.Key, bucketSize) : WorldGrid.CellOrigin(slot.Key);
        if (!slot.IsPersistent && !node3D.HasMeta(CellCompiler.CellFormKeyMetadata)
            && manifest?.CellsByGrid.TryGetValue(slot.Key, out var manifestCell) == true
            && !string.IsNullOrWhiteSpace(manifestCell.FormKey))
            node3D.SetMeta(CellCompiler.CellFormKeyMetadata, manifestCell.FormKey);
        if (ignoreClutterFade) ClearVisibilityRanges(node3D);
        MuteUnwiredTriggerAreas(node3D);
        StreamedCellHooks.AdoptCell?.Invoke(node3D);
        inst = node3D;
        return true;
    }

    public static void BindIntegratedSlot(
        Node host,
        Slot slot,
        Node3D inst,
        bool spawnActors,
        bool runScripts,
        HashSet<string> failedCellLoads,
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        WorldspaceManifest? manifest = null,
        WorldspaceManifest? parentManifest = null,
        bool parentTerrain = false)
    {
        var sharedFormKeys = ReferenceEnable.SharedFormKeyBuffer;
        ReferenceEnable.Register(inst, sharedFormKeys, out bool collectedFormKeys);
        if (collectedFormKeys)
        {
            PackageRefIndex.RegisterCell(inst, sharedFormKeys);
            sharedFormKeys.Clear();
        }
        else
        {
            PackageRefIndex.RegisterCell(inst);
        }
        FxBinder.BindCell(inst, handBindings: !Lighting.LightingQuality.Settings.DisableExteriorMediaVolumes);
        slot.Root = inst;
        slot.TerrainMesh = slot.IsPersistent ? null : inst.GetNodeOrNull<MeshInstance3D>("Terrain");
        SharedEnvBakes.TakePlainGround(slot.TerrainMesh);
        slot.TerrainBody = slot.IsPersistent ? null : inst.GetNodeOrNull<StaticBody3D>("TerrainCollision");
        using (var terrainMesh = slot.TerrainMesh?.Mesh) slot.HasTerrain = terrainMesh != null;
        if (ParentTerrainPolicy.ShouldMountParentCollision(
                parentTerrain,
                manifest is { UsesParentLand: true },
                manifest?.Frame.IsNone == true,
                parentManifest != null && manifest?.ParentManifestResPath != null,
                slot.IsPersistent,
                slot.TerrainBody != null,
                slot.HasTerrain))
        {
            slot.TerrainBody = TryMountParentTerrainCollision(inst, manifest!.ParentManifestResPath!, slot.Key);
        }
        EnableTerrainBackfaceCollision(slot.TerrainBody);
        slot.State = SlotState.Resident;
        failedCellLoads.Remove(slot.ResPath);
        failedRetries.Remove((slot.IsPersistent, slot.Key));
        if (spawnActors && !Engine.IsEditorHint()) StreamedCellHooks.ResolveLeveled?.Invoke(inst);
        if (runScripts) ScriptRuntimeAccess.Of(host)?.AttachCellDeferred(slot.ResPath, inst);
        if (!slot.IsPersistent) StreamedCellHooks.AttachNav?.Invoke(inst, slot.ResPath);
    }

    private static void EnableTerrainBackfaceCollision(StaticBody3D? terrainBody)
    {
        if (terrainBody == null || !GodotObject.IsInstanceValid(terrainBody)) return;
        foreach (var child in terrainBody.GetChildren())
        {
            if (child is CollisionShape3D { Shape: ConcavePolygonShape3D concave } && !concave.BackfaceCollision)
                concave.BackfaceCollision = true;
        }
    }

    private static StaticBody3D? TryMountParentTerrainCollision(Node3D root, string parentManifestResPath, Vector2I grid)
    {
        string colPath = ParentTerrainPolicy.ParentCollisionResPath(parentManifestResPath.GetBaseDir(), grid.X, grid.Y);
        if (!ResourceLoader.Exists(colPath)) return null;
        var shape = ResourceLoader.Load<Shape3D>(colPath);
        if (shape == null) return null;
        var body = new StaticBody3D { Name = "ParentTerrainCollision" };
        body.AddChild(new CollisionShape3D { Name = "Shape", Shape = shape });
        root.AddChild(body);
        return body;
    }

    private static readonly StringName TriggerVolumesGroupSn = new("trigger_volumes");
    private static readonly StringName RoomMarkersGroupSn = new("room_markers");
    private static readonly StringName ActivatorsGroupSn = new("activators");
    private static readonly StringName TriggerBodyNameSn = new(CollisionService.TriggerBodyName);
    private static readonly NodePath TriggerBodyPath = new(CollisionService.TriggerBodyName);

    private static void MuteArea(Area3D area)
    {
        area.Monitoring = false;
        area.Monitorable = false;
        area.CollisionLayer = 0;
        area.CollisionMask = 0;
    }

    internal static void MuteUnwiredTriggerAreas(Node node)
    {
        uint pickLayer = PhysicsLayers.Bit(PhysicsLayers.PickOnly);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (child is Area3D area)
            {
                if (area.IsInGroup(RoomMarkersGroupSn) || area.Name == TriggerBodyNameSn)
                {
                    MuteArea(area);
                    continue;
                }
                if (area.IsInGroup(TriggerVolumesGroupSn))
                {
                    area.Monitoring = false;
                    area.CollisionMask = 0;
                    bool pickable = area.IsInGroup(ActivatorsGroupSn);
                    area.Monitorable = pickable;
                    area.CollisionLayer = pickable ? pickLayer : 0u;
                    continue;
                }
            }
            if (child is StaticBody3D or MeshInstance3D)
            {
                if (child.GetChildCount() > 0 && child.GetNodeOrNull<Area3D>(TriggerBodyPath) is { } trigger)
                    MuteArea(trigger);
                continue;
            }
            if (child is CollisionShape3D or MultiMeshInstance3D or Light3D or OccluderInstance3D)
                continue;
            if (child.GetChildCount() > 0)
                MuteUnwiredTriggerAreas(child);
        }
    }

    public static void DiscardSlot(
        Node host,
        CellResidency cells,
        Slot slot,
        Dictionary<Resource, int> sceneHolders,
        Action<Node?> releaseActors,
        Action<Slot> onSlotDiscarded)
    {
        if (slot.Root is { } root && GodotObject.IsInstanceValid(root))
        {
            if (!Engine.IsEditorHint()) StreamedCellHooks.NotifyCellRemembering(root);
            ScriptRuntimeAccess.Of(host)?.DetachCell(root);
            ReferenceEnable.Forget(root);
            PackageRefIndex.Forget(root);
        }
        releaseActors(slot.Root);
        onSlotDiscarded(slot);
        var dict = slot.IsPersistent ? cells.Persistent : cells.Cells;
        if (dict.TryGetValue(slot.Key, out var cur) && ReferenceEquals(cur, slot))
            dict.Remove(slot.Key);
        slot.TerrainMesh = null;
        slot.TerrainBody = null;
        if (slot.Root != null)
        {
            if (GodotObject.IsInstanceValid(slot.Root)) slot.Root.QueueFree();
            slot.Root = null;
        }
        LiveCellBuildPool.Cancel(slot);
        slot.LiveBuild?.FreeDetached();
        slot.LiveBuild = null;
        CellLoadPump.ReleaseScene(slot, sceneHolders);
    }

    public static void BumpEpoch(
        CellResidency cells,
        ref int epoch,
        ref bool hasLastCell,
        ref bool needsRecompute,
        Action<Slot> discardSlot)
    {
        epoch++;
        cells.LoadQueue.Clear();
        while (cells.ReadyQueue.Count > 0) discardSlot(cells.ReadyQueue.Dequeue());
        DropQueuedSlots(cells.Cells);
        DropQueuedSlots(cells.Persistent);
        hasLastCell = false;
        needsRecompute = true;
    }

    public static void DiscardMountedLoadingSlots(CellResidency cells, Action<Slot> discardSlot)
    {
        DiscardMountedLoadingFrom(cells.Cells, discardSlot);
        DiscardMountedLoadingFrom(cells.Persistent, discardSlot);
    }

    private static void DiscardMountedLoadingFrom(Dictionary<Vector2I, Slot> slots, Action<Slot> discardSlot)
    {
        List<Slot>? loading = null;
        foreach (var slot in slots.Values)
            if (slot.State == SlotState.Loading && slot.Root != null)
                (loading ??= new List<Slot>()).Add(slot);
        if (loading == null) return;
        for (int i = 0; i < loading.Count; i++) discardSlot(loading[i]);
    }

    public static void ClearAll(
        Node host,
        CellResidency cells,
        List<string> abandoned,
        HashSet<string> failedCellLoads,
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        Dictionary<Resource, int> sceneHolders,
        Action<Node?> releaseActors,
        Action clearHlodPresence,
        Action handOffAbandoned,
        ref bool hasLastCell,
        ref bool needsRecompute,
        ref double lastIntegrateMs)
    {
        StreamedCellHooks.ResetActorBake?.Invoke();
        DeferredCellActivationQueue.ClearForHost(host);
        ParkPapyrusCells(host, cells);
        clearHlodPresence();
        ReleaseResidentSlots(cells.Cells, sceneHolders, releaseActors);
        ReleaseResidentSlots(cells.Persistent, sceneHolders, releaseActors);
        PackageRefIndex.Clear();
        foreach (var s in cells.ReadyQueue)
        {
            s.LiveBuild?.FreeDetached();
            s.LiveBuild = null;
            CellLoadPump.ReleaseScene(s, sceneHolders);
        }
        cells.Cells.Clear();
        cells.Persistent.Clear();
        cells.LoadQueue.Clear();
        cells.ReadyQueue.Clear();
        foreach (var s in cells.Inflight)
        {
            if (LiveCellBuildPool.Owns(s)) LiveCellBuildPool.Cancel(s);
            else abandoned.Add(s.ResPath);
        }
        cells.Inflight.Clear();
        handOffAbandoned();
        cells.EvictQueue.Clear();
        failedCellLoads.Clear();
        failedRetries.Clear();
        hasLastCell = false;
        needsRecompute = true;
        lastIntegrateMs = 0;
    }

    public static void ParkPapyrusCells(Node host, CellResidency cells)
    {
        var runtime = ScriptRuntimeAccess.Of(host);
        foreach (var slot in cells.Cells.Values)
            if (slot.State == SlotState.Resident && slot.Root is not null) runtime?.DetachCell(slot.Root);
        foreach (var slot in cells.Persistent.Values)
            if (slot.State == SlotState.Resident && slot.Root is not null) runtime?.DetachCell(slot.Root);
    }

    public static void ReattachPapyrusCells(Node host, CellResidency cells)
    {
        var runtime = ScriptRuntimeAccess.Of(host);
        foreach (var slot in cells.Cells.Values)
            if (slot.State == SlotState.Resident && slot.Root is not null) runtime?.AttachCell(slot.ResPath, slot.Root);
        foreach (var slot in cells.Persistent.Values)
            if (slot.State == SlotState.Resident && slot.Root is not null) runtime?.AttachCell(slot.ResPath, slot.Root);
    }

    private static void EnsureQueued(
        CellResidency cells,
        Dictionary<Vector2I, Slot> slots,
        Vector2I key,
        string resPath,
        bool persistent,
        int dist,
        int epoch,
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        bool retry)
    {
        if (!retry && failedRetries.ContainsKey((persistent, key))) return;
        cells.EnsureQueued(slots, key, resPath, persistent, dist, epoch);
    }

    private static int RetryDistance((bool Persistent, Vector2I Key) key, Vector2I cell, int bucketSize) =>
        key.Persistent ? StreamRing.BucketDistance(key.Key, cell, bucketSize) : WorldGrid.Chebyshev(key.Key, cell);

    private static void ReleaseResidentSlots(
        Dictionary<Vector2I, Slot> slots,
        Dictionary<Resource, int> sceneHolders,
        Action<Node?> releaseActors)
    {
        foreach (var s in slots.Values)
        {
            var root = s.Root;
            bool validRoot = root is not null && GodotObject.IsInstanceValid(root);
            if (validRoot)
            {
                if (!Engine.IsEditorHint()) StreamedCellHooks.NotifyCellRemembering(root!);
                ReferenceEnable.Forget(root!);
            }
            releaseActors(validRoot ? root : null);
            s.TerrainMesh = null;
            s.TerrainBody = null;
            if (validRoot) root!.QueueFree();
            s.Root = null;
            s.LiveBuild?.FreeDetached();
            s.LiveBuild = null;
            CellLoadPump.ReleaseScene(s, sceneHolders);
        }
    }

    private static void PruneFailedRetries(
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        Vector2I cell,
        int radius,
        int bucketSize)
    {
        List<(bool Persistent, Vector2I Key)>? stale = null;
        foreach (var key in failedRetries.Keys)
            if (RetryDistance(key, cell, bucketSize) > radius)
                (stale ??= new List<(bool, Vector2I)>()).Add(key);
        if (stale != null)
            for (int i = 0; i < stale.Count; i++) failedRetries.Remove(stale[i]);
    }

    private static void ClearVisibilityRanges(Node root)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!GodotObject.IsInstanceValid(node)) continue;
            if (node is GeometryInstance3D g)
            {
                g.VisibilityRangeEnd = 0;
                g.VisibilityRangeEndMargin = 0;
            }
            for (int i = 0, count = node.GetChildCount(); i < count; i++)
            {
                var child = node.GetChild(i);
                if (GodotObject.IsInstanceValid(child)) stack.Push(child);
            }
        }
    }

    private static void DropQueuedSlots(Dictionary<Vector2I, Slot> slots)
    {
        List<Vector2I>? remove = null;
        foreach (var kv in slots)
            if (kv.Value.State == SlotState.Queued)
                (remove ??= new List<Vector2I>()).Add(kv.Key);
        if (remove != null)
            foreach (var k in remove)
            {
                var slot = slots[k];
                LiveCellBuildPool.Cancel(slot);
                slot.LiveBuild?.FreeDetached();
                slot.LiveBuild = null;
                slots.Remove(k);
            }
    }
}
