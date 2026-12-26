using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Worldspace;

internal sealed record NativeStaticDiffs(int Unknown, int Names, int Transforms, int Groups, int Metas, int Fades)
{
    public int Duplicates { get; init; }
    public int Missing { get; init; }

    public bool Clean => Unknown == 0 && Duplicates == 0 && Missing == 0 && Names == 0 && Transforms == 0 && Groups == 0 && Metas == 0 && Fades == 0;
}

internal sealed record NativeStaticReport(int Built, NativeStaticDiffs Diffs, IReadOnlyDictionary<string, int> Divergent, IReadOnlyList<string> Samples)
{
    public bool Clean => Diffs.Clean;
}

internal static class NativeStaticBuildParity
{
    private const double OriginTolerance = 1e-3;
    private const double BasisTolerance = 1e-4;
    private const double FadeTolerance = 2e-3;
    private const int MaxSamples = 5;

    private static readonly string[] OwnedGroups = ["movable", "initially_disabled"];
    private static readonly string[] UnattributedSkipNames = ["no_facts", "left_out", "scene_missing", "not_node3d"];

    public static NativeStaticReport Compare(IReadOnlyList<PlacedRef> managed, Node3D root, float originX, float originY, int unattributedSkips = 0)
    {
        var byKey = new Dictionary<string, PlacedRef>(managed.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var r in managed) byKey.TryAdd(r.FormKey, r);
        var samples = new List<string>();
        var divergent = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int built = 0, unknown = 0, duplicates = 0, names = 0, transforms = 0, groups = 0, metas = 0, fades = 0;
        foreach (var child in root.GetChildren().OfType<Node3D>())
        {
            built++;
            var key = child.HasMeta("fo4_form_key") ? child.GetMeta("fo4_form_key").AsString() : "";
            if (!seen.Add(key))
            {
                duplicates++;
                Note(samples, $"duplicate {key}");
                continue;
            }
            if (!byKey.TryGetValue(key, out var r))
            {
                unknown++;
                Note(samples, $"native-only {key}");
                continue;
            }
            if (!NameMatches(child, r)) { names++; Note(samples, $"{key} name {child.Name}"); }
            if (TransformDifference(child, r, originX, originY) is { } t) { transforms++; Note(samples, $"{key} {t}"); }
            if (!GroupsMatch(child, r)) { groups++; Note(samples, $"{key} groups"); }
            if (MetaDifference(child, r) is { } m) { metas++; Note(samples, $"{key} meta {m}"); }
            if (FadeDifference(child, r) is { } f) { fades++; Note(samples, $"{key} fade {f}"); }
            foreach (var reason in Divergence(r)) divergent[reason] = divergent.GetValueOrDefault(reason) + 1;
        }
        var absent = byKey.Values.Count(r => !seen.Contains(r.FormKey) && NativeEmits(r));
        int missing = Math.Max(0, absent - unattributedSkips);
        if (missing > 0) Note(samples, $"missing {missing} eligible refs");
        return new NativeStaticReport(built, new NativeStaticDiffs(unknown, names, transforms, groups, metas, fades) { Duplicates = duplicates, Missing = missing }, divergent, samples);
    }

    internal static int UnattributedSkips(IReadOnlyDictionary<string, int> skipped) =>
        UnattributedSkipNames.Sum(name => skipped.GetValueOrDefault(name));

    private static bool NativeEmits(PlacedRef r)
    {
        if (r.RecordType != "PlacedObject" || r.BaseType is not ("Static" or "MovableStatic")) return false;
        if (string.IsNullOrWhiteSpace(r.ModelPath) || r.EditorMarker || r.DecalDiffuse != null || r.ScolParts is { Count: > 0 } || r.InitiallyDisabled) return false;
        var model = r.ModelPath.Replace('\\', '/').ToLowerInvariant().TrimStart('/');
        if (model.StartsWith("effects/", StringComparison.Ordinal)) return false;
        if (model.StartsWith("meshes/", StringComparison.Ordinal)) model = model[7..];
        return !model.StartsWith("lod/", StringComparison.Ordinal);
    }

    public static string Line(Vector2I grid, NativeStaticBuild build, NativeStaticReport report, int managedCount, long nativeMs)
    {
        var skipped = string.Join(",", build.Skipped.Where(s => s.Value > 0).Select(s => $"{s.Key}={s.Value}"));
        var divergent = string.Join(",", report.Divergent.Select(s => $"{s.Key}={s.Value}"));
        var samples = report.Samples.Count > 0 ? $" first=[{string.Join("; ", report.Samples)}]" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"[live-cell-static] grid={grid.X},{grid.Y} native_refs={build.Count} built={report.Built} managed_refs={managedCount} unknown={report.Diffs.Unknown} duplicate={report.Diffs.Duplicates} missing={report.Diffs.Missing} name={report.Diffs.Names} transform={report.Diffs.Transforms} groups={report.Diffs.Groups} meta={report.Diffs.Metas} fade={report.Diffs.Fades} native_ms={nativeMs} skipped=[{skipped}] converter_differs=[{divergent}]{samples}");
    }

    private static void Note(List<string> samples, string text)
    {
        if (samples.Count < MaxSamples) samples.Add(text);
    }

    private static bool NameMatches(Node3D node, PlacedRef r)
    {
        var baseName = !string.IsNullOrEmpty(r.EditorId) && !CellSceneHelpers.IsAutoGeneratedEditorId(r.EditorId) ? r.EditorId : r.BaseEditorId ?? r.EditorId ?? "Ref";
        var wanted = CellListingAndPaths.SanitizeNodeName(string.IsNullOrEmpty(r.FormKey) ? baseName : $"{baseName}_{r.FormKey.Replace(':', '_')}");
        var actual = node.Name.ToString();
        return actual.Equals(wanted, StringComparison.OrdinalIgnoreCase) || actual.StartsWith(wanted + "_", StringComparison.OrdinalIgnoreCase);
    }

    private static string? TransformDifference(Node3D node, PlacedRef r, float originX, float originY)
    {
        var (basis, origin) = PlacedRefBasis.RefTransform(r, originX, originY);
        var actual = node.Transform;
        if ((actual.Origin - origin).Length() > OriginTolerance) return $"origin {actual.Origin} vs {origin}";
        for (int i = 0; i < 3; i++)
            if ((actual.Basis[i] - basis[i]).Length() > BasisTolerance) return $"basis {i}";
        return null;
    }

    private static bool GroupsMatch(Node3D node, PlacedRef r)
    {
        var expected = CellCompiler.PlacedGroups(r, default, null);
        foreach (var group in OwnedGroups)
            if (expected.Contains(group) != node.IsInGroup(group)) return false;
        return true;
    }

    private static string? MetaDifference(Node3D node, PlacedRef r)
    {
        foreach (var (key, expected) in new[] { ("fo4_form_key", r.FormKey), ("fo4_base_form_key", r.BaseFormKey), ("fo4_base_editor_id", r.BaseEditorId ?? ""), ("fo4_base_type", r.BaseType ?? "") })
        {
            var actual = node.HasMeta(key) ? node.GetMeta(key).AsString() : "";
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) return $"{key} {actual} vs {expected}";
        }
        return null;
    }

    private static string? FadeDifference(Node3D node, PlacedRef r)
    {
        if (node is not GeometryInstance3D geometry) return null;
        double expectedEnd = 0, expectedMargin = 0;
        if (!r.DistantLod && r.BoundsRadius > 0f)
        {
            var fade = ClutterFade.For(r.BoundsRadius * Math.Abs(r.Scale) * WorldScale.Fo4ToGodot);
            expectedEnd = fade.VisibilityRangeEnd;
            expectedMargin = fade.Margin;
        }
        if (Math.Abs(geometry.VisibilityRangeEnd - expectedEnd) > FadeTolerance || Math.Abs(geometry.VisibilityRangeEndMargin - expectedMargin) > FadeTolerance)
            return $"{geometry.VisibilityRangeEnd}/{geometry.VisibilityRangeEndMargin} vs {expectedEnd:0.###}/{expectedMargin:0.###}";
        return null;
    }

    private static IEnumerable<string> Divergence(PlacedRef r)
    {
        if (r.Layer != null) yield return "layer";
        if (r.EnableParent != null) yield return "enable_parent";
        if (PlacedRefSwap.Effective(r)?.Substitutions != null) yield return "material_swap";
        if (r.Foliage != null) yield return "foliage";
        if (r.StandIn != null) yield return "stand_in";
        if (r.LodProxy) yield return "lod_proxy";
        if (r.WaterType != null) yield return "water";
        if (r.Scripts is { Count: > 0 }) yield return "scripts";
        if (r.Ownership != null) yield return "ownership";
        if (r.LinkedReferences is { Count: > 0 }) yield return "linked_refs";
        if (!string.IsNullOrEmpty(r.BaseName)) yield return "base_name";
    }
}

internal static class NativeStaticBuildCheck
{
    public const string SettingName = "garden/worldspace/live_cell_static_build_check";
    private const int MaxConcurrent = 2;

    private readonly record struct Job(int Session, string WorldKey, string CellKey, Vector2I Grid, string MeshesDirRes, object Owner);

    private static readonly Lazy<bool> _enabled = new(() => ProjectSettings.GetSetting(SettingName, false).AsBool());
    private static readonly object Gate = new();
    private static readonly HashSet<(object Owner, int Session, string World, Vector2I Grid)> Checked = new();
    private static readonly Queue<Job> Pending = new();
    private static readonly List<(long Id, object Owner)> Tasks = new();
    private static int _running;

    public static bool Enabled => _enabled.Value && NativeStaticBuildBridge.Available;

    public static void ScheduleFromMainThread(WorldspaceManifest manifest, Vector2I grid, object owner)
    {
        if (manifest.FormKey is not { } worldKey || !manifest.CellsByGrid.TryGetValue(grid, out var cell) || cell.FormKey is not { } cellKey) return;
        int session = PlayRecordAccess.RecordSessionId;
        var meshesDirRes = AssetCachePaths.Root;
        lock (Gate)
        {
            if (!Checked.Add((owner, session, worldKey, grid))) return;
            CollectFinishedTasks();
            Pending.Enqueue(new Job(session, worldKey, cellKey, grid, meshesDirRes, owner));
            StartPending();
        }
    }

    public static void DrainOnTeardown(object owner)
    {
        List<long> tasks = new();
        lock (Gate)
        {
            var kept = new Queue<Job>();
            foreach (var job in Pending)
                if (!ReferenceEquals(job.Owner, owner)) kept.Enqueue(job);
            Pending.Clear();
            foreach (var job in kept) Pending.Enqueue(job);
            Checked.RemoveWhere(key => ReferenceEquals(key.Owner, owner));
            for (int i = Tasks.Count - 1; i >= 0; i--)
            {
                if (!ReferenceEquals(Tasks[i].Owner, owner)) continue;
                tasks.Add(Tasks[i].Id);
                Tasks.RemoveAt(i);
            }
        }
        foreach (var task in tasks) WorkerThreadPool.WaitForTaskCompletion(task);
    }

    private static void CollectFinishedTasks()
    {
        for (int i = Tasks.Count - 1; i >= 0; i--)
        {
            if (!WorkerThreadPool.IsTaskCompleted(Tasks[i].Id)) continue;
            WorkerThreadPool.WaitForTaskCompletion(Tasks[i].Id);
            Tasks.RemoveAt(i);
        }
    }

    private static void StartPending()
    {
        while (_running < MaxConcurrent && Pending.TryDequeue(out var job))
        {
            _running++;
            Tasks.Add((WorkerThreadPool.AddTask(Callable.From(() => Run(job)), false, "Garden live cell static build"), job.Owner));
        }
    }

    private static void Run(Job job)
    {
        try
        {
            PlayRecordAccess.TryReadActiveRecords(records => PlayRecordAccess.RecordSessionId == job.Session ? CheckLocked(records, job) : null, out string? line,
                ex => GD.PushWarning($"[live-cell-static] {job.Grid.X},{job.Grid.Y}: record read failed: {ex.Message}"));
            if (line != null) GD.Print(line);
        }
        finally
        {
            lock (Gate)
            {
                _running--;
                StartPending();
            }
        }
    }

    private static string? CheckLocked(RecordSource records, Job job)
    {
        var grid = job.Grid;
        if (!PlayRecordAccess.TryParseFormKey(job.WorldKey, out var world)) return $"[live-cell-static] grid={grid.X},{grid.Y} worldspace key {job.WorldKey} did not parse";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = NativeStaticBuildBridge.TryBuildUnderRecordLock(records, new NativeStaticBuildRequest(job.Session, world, grid, RadicleNativePath.ResolveLibraryPath(), job.MeshesDirRes));
        long nativeMs = clock.ElapsedMilliseconds;
        if (result.Error != null) return $"[live-cell-static] grid={grid.X},{grid.Y} native build failed: {result.Error}";
        if (result.Build is not { } build) return $"[live-cell-static] grid={grid.X},{grid.Y} native build returned no cell";
        try
        {
            var placed = CellService.ReadPlacedCell(job.CellKey, new RadicleRecordReader(records));
            if (placed.Error != null) return $"[live-cell-static] grid={grid.X},{grid.Y} managed read failed: {placed.Error}";
            var report = NativeStaticBuildParity.Compare(placed.References, build.Root, grid.X * WorldGrid.CellSizeFo4, grid.Y * WorldGrid.CellSizeFo4, NativeStaticBuildParity.UnattributedSkips(build.Skipped));
            return NativeStaticBuildParity.Line(grid, build, report, placed.References.Count, nativeMs);
        }
        finally
        {
            build.Root.Free();
        }
    }
}
