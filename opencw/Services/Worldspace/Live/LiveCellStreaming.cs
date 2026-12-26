using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Worldspace;

internal sealed class LiveCellBuild
{
    public string CellKey { get; }
    public Node3D Root { get; }
    public List<Node> PendingChildren { get; }
    public int NextChildIndex { get; set; }
    public ExteriorOccluderEmitter.LiveOccluderMesh? Occluder { get; }
    public bool OccluderAttached { get; set; }
    public bool ClearFadeRanges { get; set; }
    internal bool ReplacementIndexBuilt { get; set; }
    internal Dictionary<string, Node3D>? ExistingPlainStatics { get; set; }
    internal HashSet<string>? NonReplaceableFormKeys { get; set; }

    public int PendingChildCount => Math.Max(0, PendingChildren.Count - NextChildIndex);
    public bool IsComplete => NextChildIndex >= PendingChildren.Count && (OccluderAttached || Occluder == null);

    public LiveCellBuild(string cellKey, Node3D root, List<Node> pendingChildren, ExteriorOccluderEmitter.LiveOccluderMesh? occluder = null)
    {
        CellKey = cellKey;
        Root = root;
        PendingChildren = pendingChildren;
        Occluder = occluder;
    }

    public static LiveCellBuild FromNative(NativeStaticBuild build, ExteriorOccluderEmitter.LiveOccluderMesh? occluder = null)
    {
        var pending = new List<Node>(build.Root.GetChildCount());
        for (int i = build.Root.GetChildCount() - 1; i >= 0; i--)
        {
            var child = build.Root.GetChild(i);
            build.Root.RemoveChild(child);
            pending.Add(child);
        }
        pending.Reverse();
        return new LiveCellBuild(build.CellKey, build.Root, pending, occluder);
    }

    public void ReleaseContainer()
    {
        PendingChildren.Clear();
        NextChildIndex = 0;
        OccluderAttached = true;
        ExistingPlainStatics = null;
        NonReplaceableFormKeys = null;
        if (GodotObject.IsInstanceValid(Root) && !Root.IsInsideTree())
            Root.Free();
    }

    public void FreeDetached()
    {
        for (int i = NextChildIndex; i < PendingChildren.Count; i++)
        {
            var child = PendingChildren[i];
            if (child != null && GodotObject.IsInstanceValid(child) && !child.IsInsideTree())
                child.Free();
        }
        PendingChildren.Clear();
        NextChildIndex = 0;
        ExistingPlainStatics = null;
        NonReplaceableFormKeys = null;
        if (GodotObject.IsInstanceValid(Root) && !Root.IsInsideTree())
            Root.Free();
    }
}

internal static class LiveCellStreaming
{
    public const string SettingName = "garden/worldspace/live_cell_streaming";
    public const int DefaultChildrenPerStep = 32;
    internal const string CarriedMeta = "fo4_carried";

    private static readonly Lazy<bool> _enabled = new(() => ProjectSettings.GetSetting(SettingName, false).AsBool());

    public static bool Enabled => _enabled.Value && NativeStaticBuildBridge.Available;

    public static bool CanStreamLive(bool settingEnabled, bool bridgeAvailable, bool isPersistent, bool hasWorldKey, bool hasCellKey) =>
        settingEnabled && bridgeAvailable && !isPersistent && hasWorldKey && hasCellKey;

    internal static bool IsNativePlainStatic(PlacedRef r) =>
        r.RecordType == "PlacedObject"
        && r.BaseType is "Static" or "MovableStatic"
        && !string.IsNullOrWhiteSpace(r.ModelPath)
        && !r.InitiallyDisabled
        && r.EnableParent == null
        && r.Teleport == null
        && r.Scripts is not { Count: > 0 }
        && r.ScriptsUnsupported != true
        && r.LinkedReferences is not { Count: > 0 }
        && !r.HasPrimitive
        && !r.MultiBoundPrimitive
        && !WorldRefRule.NotWorld(r)
        && !FullLodLayer.Includes(r.Flags, r.BaseType, r.ModelPath);

    internal static List<string> LeftOutOfNative(IReadOnlyList<PlacedRef> references, Func<string, bool> baseIsLive)
    {
        var keys = new List<string>();
        foreach (var r in references)
            if (!IsNativePlainStatic(r) || !baseIsLive(r.BaseFormKey))
                keys.Add(r.FormKey);
        return keys;
    }

    internal static float[,]? BuildOccluderHeights(CellLandscape? landscape)
    {
        const int verts = TerrainService.Verts;
        if (landscape?.Elevation is not { } elevation || elevation.Length != verts * verts)
            return null;
        var scaled = new float[verts, verts];
        float scale = (float)WorldScale.Fo4ToGodot;
        for (int y = 0; y < verts; y++)
            for (int x = 0; x < verts; x++)
                scaled[x, y] = elevation[y * verts + x] * scale;
        return scaled;
    }

    internal static int AttachChildBatch(Node3D targetRoot, LiveCellBuild build, int maxPerStep, double budgetMs, long startTicks)
    {
        if (!GodotObject.IsInstanceValid(targetRoot)) return 0;
        EnsureReplacementIndex(targetRoot, build);
        if (!build.OccluderAttached)
        {
            build.OccluderAttached = true;
            if (build.Occluder != null)
                ExteriorOccluderEmitter.AttachLiveOccluder(targetRoot, build.Occluder);
        }
        int attached = 0;
        int processed = 0;
        int limit = Math.Max(1, maxPerStep);
        while (build.NextChildIndex < build.PendingChildren.Count && processed < limit)
        {
            if (processed > 0 && Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds >= budgetMs)
                break;
            var child = build.PendingChildren[build.NextChildIndex++];
            if (child == null || !GodotObject.IsInstanceValid(child)) continue;
            processed++;
            if (!TryPrepareLiveChild(targetRoot, build, child))
            {
                child.Free();
                continue;
            }
            if (build.ClearFadeRanges) ClearVisibilityRanges(child);
            targetRoot.AddChild(child);
            attached++;
        }
        return attached;
    }

    private static void EnsureReplacementIndex(Node3D targetRoot, LiveCellBuild build)
    {
        if (build.ReplacementIndexBuilt) return;
        build.ReplacementIndexBuilt = true;
        if (targetRoot.GetChildCount() == 0) return;
        var replaceable = new Dictionary<string, Node3D>(StringComparer.OrdinalIgnoreCase);
        var preserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0, count = targetRoot.GetChildCount(); i < count; i++)
        {
            var child = targetRoot.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Node3D node3D && IsReplaceablePlainStatic(node3D))
            {
                var key = node3D.GetMeta("fo4_form_key").AsString();
                if (!replaceable.TryAdd(key, node3D))
                    preserved.Add(key);
                continue;
            }
            CollectPreservedFormKeys(child, preserved);
        }
        foreach (var key in preserved) replaceable.Remove(key);
        build.ExistingPlainStatics = replaceable;
        build.NonReplaceableFormKeys = preserved;
    }

    private static void CollectPreservedFormKeys(Node node, HashSet<string> preserved)
    {
        if (node is Node3D n && n.HasMeta("fo4_form_key"))
        {
            var key = n.GetMeta("fo4_form_key").AsString();
            if (!string.IsNullOrEmpty(key)) preserved.Add(key);
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (GodotObject.IsInstanceValid(child)) CollectPreservedFormKeys(child, preserved);
        }
    }

    private static bool TryPrepareLiveChild(Node3D targetRoot, LiveCellBuild build, Node child)
    {
        if (!child.HasMeta("fo4_form_key")) return true;
        var key = child.GetMeta("fo4_form_key").AsString();
        if (string.IsNullOrEmpty(key)) return true;
        if (build.NonReplaceableFormKeys?.Contains(key) == true) return false;
        if (build.ExistingPlainStatics == null || !build.ExistingPlainStatics.Remove(key, out var existing)
            || !GodotObject.IsInstanceValid(existing) || existing.HasMeta(CarriedMeta))
            return false;
        CopyWrittenOverrides(existing, child);
        existing.GetParent()?.RemoveChild(existing);
        existing.QueueFree();
        return true;
    }

    private static void CopyWrittenOverrides(Node3D written, Node native)
    {
        if (written is VisualInstance3D writtenVisual && native is VisualInstance3D nativeVisual)
            nativeVisual.Layers = writtenVisual.Layers;
        if (written.IsInGroup("movable") && !native.IsInGroup("movable"))
            native.AddToGroup("movable");
        foreach (var key in AllowedPlainStaticMeta)
            if (written.HasMeta(key) && !native.HasMeta(key))
                native.SetMeta(key, written.GetMeta(key));
        if (written is GeometryInstance3D writtenGeometry && native is GeometryInstance3D nativeGeometry)
        {
            nativeGeometry.VisibilityRangeEnd = writtenGeometry.VisibilityRangeEnd;
            nativeGeometry.VisibilityRangeEndMargin = writtenGeometry.VisibilityRangeEndMargin;
            nativeGeometry.VisibilityRangeFadeMode = writtenGeometry.VisibilityRangeFadeMode;
        }
    }

    internal static bool IsReplaceablePlainStatic(Node3D node)
    {
        if (node is Light3D or StaticBody3D or Area3D or Marker3D or OccluderInstance3D or NavigationRegion3D)
            return false;
        if (!node.HasMeta("fo4_form_key") || !node.HasMeta("fo4_base_type"))
            return false;
        var baseType = node.GetMeta("fo4_base_type").AsString();
        if (!string.Equals(baseType, "Static", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(baseType, "MovableStatic", StringComparison.OrdinalIgnoreCase))
            return false;
        if (node.SceneFilePath?.Contains(".swap-", StringComparison.OrdinalIgnoreCase) == true)
            return false;
        foreach (var group in PreservedGroups)
            if (node.IsInGroup(group)) return false;
        foreach (var meta in node.GetMetaList())
        {
            if (!AllowedPlainStaticMeta.Contains(meta.ToString()))
                return false;
        }
        return true;
    }

    private static readonly string[] PreservedGroups =
        ["initially_disabled", "foliage", "stand_in", "lod_proxy", "editor_marker", "coc_marker"];

    private static readonly HashSet<string> AllowedPlainStaticMeta = new(StringComparer.OrdinalIgnoreCase)
    {
        "fo4_form_key",
        "fo4_base_form_key",
        "fo4_base_editor_id",
        "fo4_base_type",
    };

    private static void ClearVisibilityRanges(Node root)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!GodotObject.IsInstanceValid(node)) continue;
            if (node is GeometryInstance3D geometry)
            {
                geometry.VisibilityRangeEnd = 0;
                geometry.VisibilityRangeEndMargin = 0;
            }
            for (int i = 0, count = node.GetChildCount(); i < count; i++)
            {
                var child = node.GetChild(i);
                if (GodotObject.IsInstanceValid(child)) stack.Push(child);
            }
        }
    }
}

internal sealed class LiveCellJob
{
    public object Owner { get; }
    public int Session { get; }
    public string WorldKey { get; }
    public string CellKey { get; }
    public Vector2I Grid { get; }
    public string MeshesDirRes { get; }
    public long TaskId { get; set; }
    private LiveCellBuild? _result;
    public LiveCellBuild? Result
    {
        get => Volatile.Read(ref _result);
        set => Volatile.Write(ref _result, value);
    }
    public string? Error { get; set; }

    private int _cancelled;

    public bool IsCancelled => Volatile.Read(ref _cancelled) != 0;

    public LiveCellJob(object owner, int session, string worldKey, string cellKey, Vector2I grid, string meshesDirRes)
    {
        Owner = owner;
        Session = session;
        WorldKey = worldKey;
        CellKey = cellKey;
        Grid = grid;
        MeshesDirRes = meshesDirRes;
    }

    public bool TryCancel() => Interlocked.Exchange(ref _cancelled, 1) == 0;

    public LiveCellBuild? TakeResult() => Interlocked.Exchange(ref _result, null);

    public void DiscardResult() => Interlocked.Exchange(ref _result, null)?.FreeDetached();
}

internal static class LiveCellBuildPool
{
    private static readonly object Gate = new();
    private static readonly Dictionary<CellResidency.Slot, LiveCellJob> Jobs = new(ReferenceEqualityComparer.Instance);

    public static bool Owns(CellResidency.Slot slot)
    {
        lock (Gate) return Jobs.ContainsKey(slot);
    }

    public static bool Done(CellResidency.Slot slot)
    {
        LiveCellJob? job;
        lock (Gate)
        {
            if (!Jobs.TryGetValue(slot, out job)) return true;
        }
        return WorkerThreadPool.IsTaskCompleted(job.TaskId);
    }

    public static bool Begin(
        CellResidency.Slot slot,
        WorldspaceManifest manifest,
        Vector2I grid,
        object owner,
        int session,
        List<CellResidency.Slot> inflight)
    {
        if (manifest.FormKey is not { } worldKey || !manifest.CellsByGrid.TryGetValue(grid, out var cell) || cell.FormKey is not { } cellKey)
            return false;
        var job = new LiveCellJob(owner, session, worldKey, cellKey, grid, AssetCachePaths.Root);
        List<LiveCellJob>? reaped;
        lock (Gate)
        {
            reaped = DetachCompletedCancelledLocked();
            Jobs[slot] = job;
            job.TaskId = WorkerThreadPool.AddTask(Callable.From(() => RunJob(job)), false, "Garden live cell build");
        }
        if (reaped != null)
            foreach (var done in reaped)
            {
                WorkerThreadPool.WaitForTaskCompletion(done.TaskId);
                done.DiscardResult();
            }
        slot.LiveBuildAttempted = true;
        slot.State = CellResidency.SlotState.Loading;
        inflight.Add(slot);
        return true;
    }

    private static List<LiveCellJob>? DetachCompletedCancelledLocked()
    {
        List<CellResidency.Slot>? keys = null;
        List<LiveCellJob>? reaped = null;
        foreach (var (slot, job) in Jobs)
        {
            if (!job.IsCancelled || !WorkerThreadPool.IsTaskCompleted(job.TaskId)) continue;
            (keys ??= new List<CellResidency.Slot>()).Add(slot);
            (reaped ??= new List<LiveCellJob>()).Add(job);
        }
        if (keys != null)
            foreach (var key in keys) Jobs.Remove(key);
        return reaped;
    }

    public static LiveCellBuild? Take(CellResidency.Slot slot)
    {
        LiveCellJob? job;
        lock (Gate)
        {
            if (!Jobs.Remove(slot, out job)) return null;
        }
        WorkerThreadPool.WaitForTaskCompletion(job.TaskId);
        if (job.IsCancelled)
        {
            job.DiscardResult();
            return null;
        }
        return job.TakeResult();
    }

    public static void Cancel(CellResidency.Slot slot)
    {
        LiveCellJob? job;
        lock (Gate)
        {
            if (!Jobs.TryGetValue(slot, out job)) return;
            job.TryCancel();
            if (!WorkerThreadPool.IsTaskCompleted(job.TaskId)) return;
            Jobs.Remove(slot);
        }
        WorkerThreadPool.WaitForTaskCompletion(job.TaskId);
        job.DiscardResult();
    }

    public static void DrainOwner(object owner)
    {
        var owned = new List<LiveCellJob>();
        lock (Gate)
        {
            var keys = new List<CellResidency.Slot>();
            foreach (var (slot, job) in Jobs)
            {
                if (!ReferenceEquals(job.Owner, owner)) continue;
                job.TryCancel();
                owned.Add(job);
                keys.Add(slot);
            }
            foreach (var key in keys) Jobs.Remove(key);
        }
        foreach (var job in owned)
        {
            WorkerThreadPool.WaitForTaskCompletion(job.TaskId);
            job.DiscardResult();
        }
    }

    private static void RunJob(LiveCellJob job)
    {
        if (job.IsCancelled) return;
        LiveCellBuild? built = null;
        try
        {
            PlayRecordAccess.TryReadActiveRecords(
                records => PlayRecordAccess.RecordSessionId == job.Session && !job.IsCancelled ? BuildLocked(records, job) : null,
                out built,
                ex => job.Error = ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            job.Error = ex.Message;
        }
        if (built == null)
        {
            if (!job.IsCancelled && !string.IsNullOrEmpty(job.Error))
                GD.PushWarning($"[live-cell] cell {job.CellKey} fell back to its .tscn: {job.Error}");
            return;
        }
        if (job.IsCancelled)
        {
            built.FreeDetached();
            return;
        }
        job.Result = built;
        if (job.IsCancelled) job.DiscardResult();
    }

    private static LiveCellBuild? BuildLocked(RecordSource records, LiveCellJob job)
    {
        if (!PlayRecordAccess.TryParseFormKey(job.WorldKey, out var world))
        {
            job.Error = $"worldspace key {job.WorldKey} did not parse";
            return null;
        }
        var reader = new RadicleRecordReader(records);
        var placed = CellService.ReadPlacedCell(job.CellKey, reader);
        if (placed.Error != null)
        {
            job.Error = placed.Error;
            return null;
        }
        var env = RadicleRecordReader.RequireEnvironment(reader);
        var leftOut = LiveCellStreaming.LeftOutOfNative(placed.References,
            id => PlayRecordAccess.TryParseFormKey(id, out var key) && env.Winner(key) is { } winner && !env.Info(winner).Deleted);
        if (job.IsCancelled) return null;
        var request = new NativeStaticBuildRequest(job.Session, world, job.Grid, RadicleNativePath.ResolveLibraryPath(), job.MeshesDirRes, leftOut);
        var result = NativeStaticBuildBridge.TryBuildUnderRecordLock(records, request);
        if (result.Error != null || result.Build is not { } nativeBuild)
        {
            job.Error = result.Error ?? "native build returned no cell";
            return null;
        }
        if (job.IsCancelled)
        {
            nativeBuild.Root.Free();
            return null;
        }
        ExteriorOccluderEmitter.LiveOccluderMesh? occluder = null;
        try
        {
            if (!job.IsCancelled)
            {
                var heights = LiveCellStreaming.BuildOccluderHeights(CellService.ReadLandscape(reader, job.CellKey));
                var triangles = new ReferenceTriangles(job.MeshesDirRes) { PreferRadicleNif = true };
                occluder = ExteriorOccluderEmitter.TryBuildLiveOccluder(
                    placed.References, job.Grid.X * WorldGrid.CellSizeFo4, job.Grid.Y * WorldGrid.CellSizeFo4, heights, triangles);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DebugLog.Exception("LiveCellBuildPool", ex);
        }
        return LiveCellBuild.FromNative(nativeBuild, occluder);
    }
}
