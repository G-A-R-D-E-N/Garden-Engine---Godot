using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Effects;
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
        foreach (var (key, retry) in failedRetries.ToArray())
        {
            if (retry.Retried || now < retry.Due) continue;
            var dist = RetryDistance(key, lastCell, bucketSize);
            if (dist > radius) { failedRetries.Remove(key); continue; }
            var slots = key.Persistent ? cells.Persistent : cells.Cells;
            if (slots.ContainsKey(key.Key)) continue;
            failedRetries[key] = (retry.Path, retry.Due, true);
            EnsureQueued(cells, slots, key.Key, retry.Path, key.Persistent, dist, epoch, failedRetries, retry: true);
        }
    }

    public static int Distance(Slot slot, bool hasLastCell, Vector2I lastCell, int bucketSize)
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

        if (slot.Epoch != epoch || !StreamRing.Wanted(Distance(slot, hasLastCell, lastCell, bucketSize), radius))
        {
            discardSlot(slot);
            return false;
        }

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
        EnvironmentController.Active?.AdoptCell(node3D);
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
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries)
    {
        ReferenceEnable.Register(inst);
        FxBinder.BindCell(inst);
        slot.Root = inst;
        slot.TerrainMesh = slot.IsPersistent ? null : inst.GetNodeOrNull<MeshInstance3D>("Terrain");
        slot.TerrainBody = slot.IsPersistent ? null : inst.GetNodeOrNull<StaticBody3D>("TerrainCollision");
        using (var terrainMesh = slot.TerrainMesh?.Mesh) slot.HasTerrain = terrainMesh != null;
        slot.State = SlotState.Resident;
        failedCellLoads.Remove(slot.ResPath);
        failedRetries.Remove((slot.IsPersistent, slot.Key));
        if (spawnActors && !Engine.IsEditorHint()) NpcPuppetSpawner.ResolveLeveled(inst);
        if (runScripts) PlayHost.RuntimeOf(host)?.AttachCell(slot.ResPath, inst);
        if (!slot.IsPersistent) NavService.AttachCell(inst, slot.ResPath);
    }

    public static void DiscardSlot(
        Node host,
        CellResidency cells,
        Slot slot,
        Dictionary<Resource, int> sceneHolders,
        Action<Node?> releaseActors,
        Action<Slot> onSlotDiscarded)
    {
        if (!Engine.IsEditorHint() && slot.Root is { } root && GodotObject.IsInstanceValid(root)) StreamedCellHooks.NotifyCellRemembering(root);
        if (slot.Root is not null) PlayHost.RuntimeOf(host)?.DetachCell(slot.Root);
        releaseActors(slot.Root);
        onSlotDiscarded(slot);
        var dict = slot.IsPersistent ? cells.Persistent : cells.Cells;
        if (dict.TryGetValue(slot.Key, out var cur) && ReferenceEquals(cur, slot))
            dict.Remove(slot.Key);
        if (slot.Root != null) { slot.Root.QueueFree(); slot.Root = null; }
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
        NpcPuppetSpawner.ResetBakeState();
        ParkPapyrusCells(host, cells);
        clearHlodPresence();
        foreach (var s in cells.Cells.Values)
        {
            releaseActors(s.Root);
            s.Root?.QueueFree();
            CellLoadPump.ReleaseScene(s, sceneHolders);
        }
        foreach (var s in cells.Persistent.Values)
        {
            releaseActors(s.Root);
            s.Root?.QueueFree();
            CellLoadPump.ReleaseScene(s, sceneHolders);
        }
        foreach (var s in cells.ReadyQueue) CellLoadPump.ReleaseScene(s, sceneHolders);
        cells.Cells.Clear();
        cells.Persistent.Clear();
        cells.LoadQueue.Clear();
        cells.ReadyQueue.Clear();
        foreach (var s in cells.Inflight) abandoned.Add(s.ResPath);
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
        var runtime = PlayHost.RuntimeOf(host);
        foreach (var slot in cells.Cells.Values)
            if (slot.Root is not null) runtime?.DetachCell(slot.Root);
        foreach (var slot in cells.Persistent.Values)
            if (slot.Root is not null) runtime?.DetachCell(slot.Root);
    }

    public static void ReattachPapyrusCells(Node host, CellResidency cells)
    {
        var runtime = PlayHost.RuntimeOf(host);
        foreach (var slot in cells.Cells.Values)
            if (slot.Root is not null) runtime?.AttachCell(slot.ResPath, slot.Root);
        foreach (var slot in cells.Persistent.Values)
            if (slot.Root is not null) runtime?.AttachCell(slot.ResPath, slot.Root);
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

    private static void PruneFailedRetries(
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        Vector2I cell,
        int radius,
        int bucketSize)
    {
        foreach (var key in failedRetries.Keys.ToArray())
            if (RetryDistance(key, cell, bucketSize) > radius) failedRetries.Remove(key);
    }

    private static void ClearVisibilityRanges(Node root)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is GeometryInstance3D g)
            {
                g.VisibilityRangeEnd = 0;
                g.VisibilityRangeEndMargin = 0;
            }
            foreach (var child in node.GetChildren()) stack.Push(child);
        }
    }

    private static void DropQueuedSlots(Dictionary<Vector2I, Slot> slots)
    {
        List<Vector2I>? remove = null;
        foreach (var kv in slots)
            if (kv.Value.State == SlotState.Queued)
                (remove ??= new List<Vector2I>()).Add(kv.Key);
        if (remove != null)
            foreach (var k in remove) slots.Remove(k);
    }
}
