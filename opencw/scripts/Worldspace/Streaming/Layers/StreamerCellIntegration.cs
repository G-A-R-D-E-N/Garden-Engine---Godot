using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        ProcessCellRevealCritical(root, waterLayer);
        ProcessCellCosmetics(root, runScripts: false);
    }

    public static void ProcessCellRevealCritical(Node root, WaterStreamingLayer waterLayer)
    {
        if (EditorMarkerHiding.RunInGame(Engine.IsEditorHint()))
            Lighting.EnvironmentController.HideEditorMarkers(root);
        DecalMaterialHydrator.Hydrate(root);
        GlassMaterialHydrator.Hydrate(root);
        NifVisibilityRestStateApplier.Apply(root);
        waterLayer.PruneHiddenBaseWater();
        VisitCellChildren(root, PlayerSolids.List, null, !waterLayer.HasWaterNode, waterLayer);
    }

    public static void ProcessCellCosmetics(Node root, bool runScripts)
    {
        for (int stage = 0; stage < DeferredCellActivationQueue.CosmeticStageCount; stage++)
            RunCellCosmeticStage(root, runScripts, stage);
    }

    public static void RunCellCosmeticStage(Node root, bool runScripts, int stage)
    {
        if (stage == 0)
        {
            PromoteClutter(root);
            return;
        }
        if (stage == 1)
        {
            NonskinSubsurfaceBinder.Bind(root);
            return;
        }
        if (stage == 2)
        {
            Services.Cloth.WorldClothHost.Attach(root);
            return;
        }
        if (stage == 3)
        {
            if (runScripts) Services.Audio.SoundMarkerEmitter.Bind(root);
            return;
        }
        if (root is not Node3D root3D || IsFarLodLayerNode(root3D)) return;
        if (stage == 4)
        {
            CellArchitecturalOccluderBuilder.BuildForCell(root3D);
            return;
        }
        if (stage == 5)
        {
            var q = Lighting.LightingQuality.Settings;
            float maxClutter = q.ClutterMaxEndMetres > 0f
                ? q.ClutterMaxEndMetres
                : CellStaticMultiMeshBatcher.DefaultClutterMaxEndMetres;
            CellStaticMultiMeshBatcher.OptimizeCell(
                root3D,
                new CellOptOptions
                {
                    MaxClutterEnd = maxClutter,
                    SmallShadowCullExtentMetres = q.SmallShadowCullExtentMetres,
                    DisableReflectionProbes = q.DisableExteriorReflectionProbes,
                    LocalLightFadeBeginMetres = q.LocalLightFadeBeginMetres,
                    DisableMediaVolumes = q.DisableExteriorMediaVolumes,
                    SmallPropCullExtentMetres = q.SmallPropCullExtentMetres,
                    SmallPropCullRangeMetres = q.SmallPropCullRangeMetres,
                    FastTransmissionGlass = q.FastTransmissionGlass,
                    FastBaselinePbr = q.FastBaselinePbr,
                });
        }
    }

    private static bool IsFarLodLayerNode(Node3D root)
    {
        string name = root.Name.ToString();
        return string.Equals(name, "FullLod", StringComparison.Ordinal)
            || string.Equals(name, "ParentFullLod", StringComparison.Ordinal);
    }

    private static void PromoteClutter(Node root)
    {
        if (!PlayRecordAccess.HasRecords)
        {
            ClutterBodies.Promote(root);
            PropConstraints.Attach(root);
            return;
        }
        PlayRecordAccess.TryReadRecords(
            records =>
            {
                ClutterBodies.Promote(root, new RadicleRecordReader(records));
                PropConstraints.Attach(root);
            },
            ex => GD.PushWarning($"[Streamer] clutter promotion failed: {ex.Message}"));
    }

    private static readonly string MeshesPrefix = CachePathCase.ProjectRoot + "/meshes/";

    private static bool IsWalkLeaf(Node child) =>
        child is CollisionShape3D or OccluderInstance3D or NavigationRegion3D
            or Light3D or ReflectionProbe or MultiMeshInstance3D;

    private static CellWalk.Step PlanCellChild(
        Node3D? item,
        string scene,
        string? parentFormKey,
        bool waterDone,
        WaterStreamingLayer waterLayer)
    {
        var formKey = item == null ? null : PlayerSolids.FormKey(item);
        bool hasScene = scene.Length > 0;
        bool hasItem = item != null;
        return CellWalk.Plan(new CellWalk.Item(
            hasItem,
            hasScene,
            hasItem && !hasScene && ShoreSolids.IsDecal(item!),
            hasItem && hasScene && ShoreSolids.IsBed(item!),
            hasItem && hasScene && ShoreSolids.Shelterable(item!),
            formKey,
            !waterDone && formKey != null && waterLayer.HasHiddenRef(formKey),
            !waterDone && hasScene && BaseGameWater.IsSceneModel(scene, MeshesPrefix)),
            parentFormKey, waterDone);
    }

    private static void VisitCellChildren(
        Node node,
        WalkThrough.List list,
        string? parentFormKey,
        bool waterDone,
        WaterStreamingLayer waterLayer)
    {
        bool hideMissingMeshes = EditorMarkerHiding.RunInGame(Engine.IsEditorHint());
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (IsWalkLeaf(child)) continue;
            if (hideMissingMeshes && Lighting.EnvironmentController.TryHideMissingMesh(child))
                continue;
            var item = child as Node3D;
            var scene = item?.SceneFilePath ?? "";
            var plan = PlanCellChild(item, scene, parentFormKey, waterDone, waterLayer);
            if (plan.HideWater) waterLayer.HideBaseWater(item!);
            if (plan.Shelter || plan.Loosen)
            {
                int tagged = 0, moved = 0;
                ShoreSolids.Visit(item!, plan.Shelter, plan.Loosen, ref tagged, ref moved);
            }
            if (plan.MovePlayer && !list.IsEmpty) PlayerSolids.Move(item!, scene, list, parentFormKey);
            var next = item ?? child;
            if (plan.Descend && next.GetChildCount() > 0) VisitCellChildren(next, list, plan.ChildParentFormKey, plan.WaterDone, waterLayer);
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
        if (root != null) DeferredCellActivationQueue.CancelRoot(root);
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
        foreach (var s in inflightSlots)
        {
            if (LiveCellBuildPool.Owns(s)) LiveCellBuildPool.Cancel(s);
            else abandoned.Add(s.ResPath);
        }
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
        DeferredCellActivationQueue.Drain(
            budgetMs,
            deferCosmetics: loadingMode && readyQueue.Count > 0,
            ProcessCellRevealCritical,
            SpawnActorsIn,
            StreamedCellHooks.NotifyCellRestoring,
            RunCellCosmeticStage);
        while (readyQueue.Count > 0 && budget.CanIntegrate)
        {
            double slotStartMs = budget.ElapsedIntegrationMilliseconds;
            var slot = readyQueue.Dequeue();
            if (!CellSlotLifecycle.TryPrepareInstance(
                slot, epoch, radius, hasLastCell, lastCell, bucketSize,
                ignoreClutterFade, flushReplaceOnce, manifest, sceneHolders,
                discardSlot, noteCellLoadFailure, out var inst))
                continue;
            var liveBuild = slot.LiveBuild;
            slot.LiveBuild = null;
            double instEndMs = budget.ElapsedIntegrationMilliseconds;
            host.AddChild(inst);
            var postArgs = new SlotPostProcessArgs(host, waterLayer, loadingMode, budget, budgetMs, spawnActors, map.Active);
            if (liveBuild is { IsComplete: false })
            {
                double mountMs = Math.Max(0.0, budget.ElapsedIntegrationMilliseconds - slotStartMs);
                CellLoadPump.ReleaseScene(slot, sceneHolders);
                EnqueueLiveSlot(slot, inst, liveBuild, in postArgs, discardSlot, activation =>
                {
                    if (!ShouldCompleteLiveSlot(host, slot, inst, discardSlot))
                        return;
                    bool activeMap = map.Active;
                    activation.MapActive = activeMap;
                    activation.RunScripts = !activeMap;
                    if (activeMap)
                    {
                        inst.SetMeta(SaveActorLedger.MapOnlyMeta, true);
                        showWholeForMap(inst);
                        map.Track(slot);
                    }
                    CellSlotLifecycle.BindIntegratedSlot(host, slot, inst, spawnActors && !activeMap, !activeMap, failedCellLoads, failedRetries, manifest, parentManifest, parentTerrain);
                    onHlodSlotIntegrated(slot);
                    onCellIntegrated?.Invoke(slot, mountMs);
                });
                budget.Integrated();
                continue;
            }
            liveBuild?.ReleaseContainer();
            if (map.Active)
            {
                inst.SetMeta(SaveActorLedger.MapOnlyMeta, true);
                showWholeForMap(inst);
                map.Track(slot);
            }
            double addEndMs = budget.ElapsedIntegrationMilliseconds;
            CellSlotLifecycle.BindIntegratedSlot(host, slot, inst, spawnActors && !map.Active, !map.Active, failedCellLoads, failedRetries, manifest, parentManifest, parentTerrain);
            onHlodSlotIntegrated(slot);
            double bindEndMs = budget.ElapsedIntegrationMilliseconds;
            var (treeEndMs, actorsEndMs) = FinishSlotPostProcess(inst, in postArgs);
            CellLoadPump.ReleaseScene(slot, sceneHolders);
            budget.Integrated();
            double totalMs = budget.ElapsedIntegrationMilliseconds - slotStartMs;
            if (totalMs >= 100.0)
            {
                GD.Print(
                    $"[WorldspaceStreamer] integrate {slot.ResPath}: total={totalMs:F0}ms " +
                    $"(inst={instEndMs - slotStartMs:F0} add={addEndMs - instEndMs:F0} bind={bindEndMs - addEndMs:F0} " +
                    $"tree={treeEndMs - bindEndMs:F0} actors={actorsEndMs - treeEndMs:F0})");
            }
            onCellIntegrated?.Invoke(slot, totalMs);
        }

        while (evictQueue.Count > 0 && budget.CanEvictWithinBudget(evictionsPerFrame, loadingMode, evictQueue.Count))
        {
            var slot = evictQueue.Dequeue();
            if (!slot.EvictMarked) continue;
            slot.EvictMarked = false;
            retireHlodSlot(slot);
            budget.Evicted();
        }

        double remainingPoolMs = budgetMs - budget.ElapsedIntegrationMilliseconds;
        if (loadingMode || remainingPoolMs > 0.25)
        {
            double poolBudgetMs = loadingMode ? 0.0 : Math.Clamp(remainingPoolMs, 0.25, 2.0);
            WorldStaticMultiMeshPool.FlushDirtyForHost(host, poolBudgetMs);
        }
        lastIntegrateMs = budget.ElapsedIntegrationMilliseconds;
    }

    internal static bool ShouldCompleteLiveSlot(
        Node3D host,
        Slot slot,
        Node3D inst,
        Action<Slot> discardSlot,
        Func<Slot, bool>? isSlotWanted = null)
    {
        if (!GodotObject.IsInstanceValid(inst) || slot.State != SlotState.Loading || !ReferenceEquals(slot.Root, inst))
        {
            DeferredCellActivationQueue.CancelRoot(inst);
            return false;
        }
        bool wanted = isSlotWanted != null
            ? isSlotWanted(slot)
            : host is not WorldspaceStreamer ws || ws.IsLiveSlotWanted(slot);
        if (!wanted)
        {
            DeferredCellActivationQueue.CancelRoot(inst);
            discardSlot(slot);
            return false;
        }
        return true;
    }

    private static void EnqueueLiveSlot(
        Slot slot,
        Node3D inst,
        LiveCellBuild liveBuild,
        in SlotPostProcessArgs postArgs,
        Action<Slot> discardSlot,
        Action<DeferredCellActivation> onComplete)
    {
        var host = postArgs.Host;
        slot.Root = inst;
        DeferredCellActivation? activation = null;
        activation = new DeferredCellActivation
        {
            Host = host,
            Root = inst,
            WaterLayer = postArgs.WaterLayer,
            SpawnActors = postArgs.SpawnActors,
            MapActive = postArgs.MapActive,
            RunScripts = !postArgs.MapActive,
            LiveBuild = liveBuild,
            CanContinueLiveAttach = () => ShouldCompleteLiveSlot(host, slot, inst, discardSlot),
            OnLiveComplete = () => onComplete(activation!),
        };
        DeferredCellActivationQueue.Enqueue(activation);
    }

    private readonly record struct SlotPostProcessArgs(
        Node3D Host,
        WaterStreamingLayer WaterLayer,
        bool LoadingMode,
        StreamingBudgetCoordinator Budget,
        double BudgetMs,
        bool SpawnActors,
        bool MapActive);

    private static (double TreeEndMs, double ActorsEndMs) FinishSlotPostProcess(Node3D inst, in SlotPostProcessArgs args)
    {
        if (DeferredCellActivationQueue.ShouldDeferPostProcess(args.LoadingMode, args.Budget.ElapsedIntegrationMilliseconds, args.BudgetMs))
        {
            DeferredCellActivationQueue.Enqueue(new DeferredCellActivation
            {
                Host = args.Host,
                Root = inst,
                WaterLayer = args.WaterLayer,
                SpawnActors = args.SpawnActors,
                MapActive = args.MapActive,
                RunScripts = !args.MapActive,
            });
            double now = args.Budget.ElapsedIntegrationMilliseconds;
            return (now, now);
        }

        ProcessCellRevealCritical(inst, args.WaterLayer);
        double treeEndMs = args.Budget.ElapsedIntegrationMilliseconds;
        if (!args.LoadingMode)
        {
            if (!Engine.IsEditorHint()) SavedCellObjects.RestoreCell(inst);
            DeferredCellActivationQueue.Enqueue(new DeferredCellActivation
            {
                Host = args.Host,
                Root = inst,
                WaterLayer = args.WaterLayer,
                SpawnActors = args.SpawnActors,
                MapActive = args.MapActive,
                RunScripts = !args.MapActive,
                TreeProcessed = true,
                ActorsSpawned = false,
                CosmeticStage = 0,
            });
            return (treeEndMs, treeEndMs);
        }

        SpawnActorsIn(inst, args.SpawnActors, args.MapActive);
        if (!Engine.IsEditorHint()) StreamedCellHooks.NotifyCellRestoring(inst);
        double actorsEndMs = args.Budget.ElapsedIntegrationMilliseconds;

        DeferredCellActivationQueue.Enqueue(new DeferredCellActivation
        {
            Host = args.Host,
            Root = inst,
            WaterLayer = args.WaterLayer,
            SpawnActors = args.SpawnActors,
            MapActive = args.MapActive,
            RunScripts = !args.MapActive,
            TreeProcessed = true,
            ActorsSpawned = true,
            CosmeticStage = 0,
        });

        return (treeEndMs, actorsEndMs);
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
