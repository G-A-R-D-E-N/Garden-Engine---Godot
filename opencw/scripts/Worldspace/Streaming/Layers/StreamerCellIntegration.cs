using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.FarShadow;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.Worldspace;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;
using SlotState = OpenCommonwealth.Services.Worldspace.CellResidency.SlotState;

namespace OpenCommonwealth;

internal static class StreamerCellIntegration
{
    public static void ProcessCellTree(Node root, WaterStreamingLayer waterLayer)
    {
        waterLayer.PruneHiddenBaseWater();
        VisitCellChildren(root, PlayerSolids.List, null, !waterLayer.HasWaterNode, waterLayer);
        PromoteClutter(root);
        NonskinSubsurfaceBinder.Bind(root);
    }

    private static void PromoteClutter(Node root)
    {
        if (!PlayRecordAccess.HasRecords)
        {
            ClutterBodies.Promote(root);
            return;
        }
        PlayRecordAccess.TryReadRecords(
            records => ClutterBodies.Promote(root, new RadicleRecordReader(records)),
            ex => GD.PushWarning($"[Streamer] clutter promotion failed: {ex.Message}"));
    }

    private static void VisitCellChildren(
        Node node,
        WalkThrough.List list,
        string? parentFormKey,
        bool waterDone,
        WaterStreamingLayer waterLayer)
    {
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            var item = child as Node3D;
            var scene = item?.SceneFilePath ?? "";
            var formKey = item == null ? null : PlayerSolids.FormKey(item);
            bool hasScene = scene.Length > 0;
            var plan = CellWalk.Plan(new CellWalk.Item(
                item != null,
                hasScene,
                item != null && !hasScene && ShoreSolids.IsDecal(item),
                hasScene && item != null && ShoreSolids.IsBed(item),
                hasScene && item != null && ShoreSolids.Shelterable(item),
                formKey,
                !waterDone && formKey != null && waterLayer.HasHiddenRef(formKey),
                !waterDone && hasScene && BaseGameWater.IsModel(scene.Replace(CachePathCase.ProjectRoot + "/meshes/", ""))),
                parentFormKey, waterDone);
            if (plan.HideWater) waterLayer.HideBaseWater(item!);
            if (plan.Shelter || plan.Loosen)
            {
                int tagged = 0, moved = 0;
                ShoreSolids.Visit(item!, plan.Shelter, plan.Loosen, ref tagged, ref moved);
            }
            if (plan.MovePlayer && !list.IsEmpty) PlayerSolids.Move(item!, scene, list, parentFormKey);
            if (plan.Descend) VisitCellChildren(item ?? child, list, plan.ChildParentFormKey, plan.WaterDone, waterLayer);
        }
    }

    public static void RememberResidentActors(Node[] residentSaveCells, bool isInsideTree, bool serializing)
    {
        if (Engine.IsEditorHint() || !isInsideTree || serializing) return;
        foreach (var root in residentSaveCells) StreamedCellHooks.NotifyCellRemembering(root);
    }

    public static void SpawnActorsIn(Node3D root, bool spawnActors, bool mapActive)
    {
        if (!spawnActors || mapActive || Engine.IsEditorHint()) return;
        try { StreamedCellHooks.SpawnActors?.Invoke(root); }
        catch (Exception ex) { GD.PrintErr($"[NpcSpawn] {root.Name}: {ex}"); }
    }

    public static void ReleaseActors(Node? root)
    {
        if (root != null && GodotObject.IsInstanceValid(root)) StreamedCellHooks.DespawnActors?.Invoke(root);
    }

    public static void HandOffInflight(
        List<string> abandoned,
        List<Slot> inflightSlots,
        Queue<Slot> readyQueue,
        bool anyLoading,
        Action<Slot> discardSlot)
    {
        EngineLiveState.SetWorldStreaming(anyLoading);
        foreach (var s in inflightSlots) abandoned.Add(s.ResPath);
        var inflight = inflightSlots.ToArray();
        inflightSlots.Clear();
        try
        {
            while (readyQueue.Count > 0) discardSlot(readyQueue.Dequeue());
            foreach (var s in inflight) discardSlot(s);
        }
        finally
        {
            OrphanCellLoads.Adopt(abandoned);
        }
    }

    public static void IntegrateAndEvict(
        Node3D host,
        StreamingBudgetCoordinator budget,
        bool loadingMode,
        int cellsPerFrame,
        double integrateBudgetMs,
        int evictionsPerFrame,
        Queue<Slot> readyQueue,
        Queue<Slot> evictQueue,
        int epoch,
        int radius,
        bool hasLastCell,
        Vector2I lastCell,
        int bucketSize,
        bool ignoreClutterFade,
        bool flushReplaceOnce,
        WorldspaceManifest? manifest,
        WorldspaceManifest? parentManifest,
        bool parentTerrain,
        Dictionary<Resource, int> sceneHolders,
        bool spawnActors,
        CellResidency.MapLead<GeometryInstance3D> map,
        HashSet<string> failedCellLoads,
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        WaterStreamingLayer waterLayer,
        Action<Node3D> showWholeForMap,
        Action<Slot> onHlodSlotIntegrated,
        Action<Slot> retireHlodSlot,
        Action<Slot> discardSlot,
        Action<Slot> noteCellLoadFailure,
        Action<Slot, double>? onCellIntegrated,
        out double lastIntegrateMs)
    {
        double budgetMs = loadingMode ? 100.0
            : FarShadowFrameShare.Shared.IntegrateMs((long)Engine.GetProcessFrames(), integrateBudgetMs);

        budget.BeginFrame(loadingMode, cellsPerFrame, budgetMs);
        while (readyQueue.Count > 0 && budget.CanIntegrate)
        {
            double slotStartMs = budget.ElapsedIntegrationMilliseconds;
            var slot = readyQueue.Dequeue();
            if (!CellSlotLifecycle.TryPrepareInstance(
                slot, epoch, radius, hasLastCell, lastCell, bucketSize,
                ignoreClutterFade, flushReplaceOnce, manifest, sceneHolders,
                discardSlot, noteCellLoadFailure, out var inst))
                continue;
            host.AddChild(inst);
            ProcessCellTree(inst, waterLayer);
            if (map.Active)
            {
                showWholeForMap(inst);
                map.Track(slot);
            }
            CellSlotLifecycle.BindIntegratedSlot(host, slot, inst, spawnActors && !map.Active, !map.Active, failedCellLoads, failedRetries, manifest, parentManifest, parentTerrain);
            onHlodSlotIntegrated(slot);
            SpawnActorsIn(inst, spawnActors, map.Active);
            if (!Engine.IsEditorHint()) StreamedCellHooks.NotifyCellRestoring(inst);
            CellLoadPump.ReleaseScene(slot, sceneHolders);
            budget.Integrated();
            onCellIntegrated?.Invoke(slot, budget.ElapsedIntegrationMilliseconds - slotStartMs);
        }
        lastIntegrateMs = budget.ElapsedIntegrationMilliseconds;

        while (evictQueue.Count > 0 && budget.CanEvict(evictionsPerFrame))
        {
            var slot = evictQueue.Dequeue();
            if (!slot.EvictMarked) continue;
            slot.EvictMarked = false;
            retireHlodSlot(slot);
            budget.Evicted();
        }
    }

    public static void NoteCellLoadFailure(
        Slot slot,
        HashSet<string> failedCellLoads,
        Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> failedRetries,
        bool hasLastCell,
        int epoch,
        int distance,
        int radius,
        ulong retryDelayMs)
    {
        failedCellLoads.Add(slot.ResPath);
        if (hasLastCell && slot.Epoch == epoch && distance <= radius)
            failedRetries.TryAdd((slot.IsPersistent, slot.Key), (slot.ResPath, Time.GetTicksMsec() + retryDelayMs, false));
    }

    public static IEnumerable<Node3D> ResidentRoots(Dictionary<Vector2I, Slot> cellSlots, Dictionary<Vector2I, Slot> persSlots)
    {
        foreach (var slot in cellSlots.Values)
            if (slot is { State: SlotState.Resident, Root: { } root } && GodotObject.IsInstanceValid(root)) yield return root;
        foreach (var slot in persSlots.Values)
            if (slot is { State: SlotState.Resident, Root: { } root } && GodotObject.IsInstanceValid(root)) yield return root;
    }

    public static Node3D? ResidentRootAt(Dictionary<Vector2I, Slot> cellSlots, Vector2I grid) =>
        cellSlots.TryGetValue(grid, out var slot) && slot is { State: SlotState.Resident, Root: { } root } && GodotObject.IsInstanceValid(root) ? root : null;
}
