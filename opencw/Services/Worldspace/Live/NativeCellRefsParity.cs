using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Worldspace;

internal sealed record NativeParityReport(int Native, int Managed, int MissingInNative, int ExtraInNative, int FieldMismatches, IReadOnlyList<string> Samples)
{
    public bool Clean => MissingInNative == 0 && ExtraInNative == 0 && FieldMismatches == 0;
}

internal static class NativeCellRefsParity
{
    private const double PositionTolerance = 0.01;
    private const double AngleTolerance = 1e-4;
    private const double ScaleTolerance = 1e-4;
    private const int MaxSamples = 5;

    public static NativeParityReport Compare(IReadOnlyList<PlacedRef> managed, IReadOnlyList<NativeCellRef> native)
    {
        var byKey = new Dictionary<string, PlacedRef>(managed.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var r in managed) byKey.TryAdd(r.FormKey, r);
        var samples = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int extra = 0, mismatched = 0;
        foreach (var n in native)
        {
            if (!seen.Add(n.Key) || !byKey.TryGetValue(n.Key, out var m))
            {
                extra++;
                Note(samples, $"native-only {n.Key} {n.RecordType}");
                continue;
            }
            if (FieldDifference(m, n) is { } difference)
            {
                mismatched++;
                Note(samples, $"{n.Key} {difference}");
            }
        }
        int missing = 0;
        foreach (var key in byKey.Keys)
            if (!seen.Contains(key))
            {
                missing++;
                Note(samples, $"managed-only {key}");
            }
        return new NativeParityReport(native.Count, managed.Count, missing, extra, mismatched, samples);
    }

    public static string Line(Vector2I grid, NativeParityReport report, long nativeMs, long managedMs)
    {
        var samples = report.Samples.Count > 0 ? $" first=[{string.Join("; ", report.Samples)}]" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"[live-cell-parity] grid={grid.X},{grid.Y} native={report.Native} managed={report.Managed} missing_in_native={report.MissingInNative} extra_in_native={report.ExtraInNative} field_mismatch={report.FieldMismatches} native_ms={nativeMs} managed_ms={managedMs}{samples}");
    }

    private static void Note(List<string> samples, string text)
    {
        if (samples.Count < MaxSamples) samples.Add(text);
    }

    private static string? FieldDifference(PlacedRef m, NativeCellRef n)
    {
        if (!string.Equals(m.BaseFormKey, n.BaseKey, StringComparison.OrdinalIgnoreCase)) return $"base {m.BaseFormKey} vs {n.BaseKey}";
        if (!string.Equals(m.RecordType, n.RecordType, StringComparison.Ordinal)) return $"type {m.RecordType} vs {n.RecordType}";
        if (!string.Equals(NormalizeModel(m.ModelPath), NormalizeModel(n.ModelPath), StringComparison.Ordinal)) return $"model {m.ModelPath} vs {n.ModelPath}";
        if (Differs(m.Position.X, n.Position.X, PositionTolerance) || Differs(m.Position.Y, n.Position.Y, PositionTolerance) || Differs(m.Position.Z, n.Position.Z, PositionTolerance))
            return $"position {m.Position} vs {n.Position}";
        if (Differs(m.Rotation.X, n.Rotation.X, AngleTolerance) || Differs(m.Rotation.Y, n.Rotation.Y, AngleTolerance) || Differs(m.Rotation.Z, n.Rotation.Z, AngleTolerance))
            return $"rotation {m.Rotation} vs {n.Rotation}";
        if (Differs(m.Scale, n.Scale, ScaleTolerance)) return $"scale {m.Scale} vs {n.Scale}";
        if (m.InitiallyDisabled != n.InitiallyDisabled) return $"disabled {m.InitiallyDisabled} vs {n.InitiallyDisabled}";
        return null;
    }

    private static bool Differs(double a, double b, double tolerance) => Math.Abs(a - b) > tolerance;

    private static string NormalizeModel(string? path) => (path ?? "").Replace('\\', '/').ToLowerInvariant();
}

internal static class NativeCellParityCheck
{
    public const string SettingName = "garden/worldspace/live_cell_parity_check";
    private const int MaxConcurrent = 2;

    private readonly record struct Job(int Session, string WorldKey, string CellKey, Vector2I Grid);

    private static readonly Lazy<bool> _enabled = new(() => ProjectSettings.GetSetting(SettingName, false).AsBool());
    private static readonly object Gate = new();
    private static readonly HashSet<(int Session, string World, Vector2I Grid)> Checked = new();
    private static readonly Queue<Job> Pending = new();
    private static readonly List<long> Tasks = new();
    private static int _running;

    public static bool Enabled => _enabled.Value && NativeCellRefsBridge.Available;

    public static void ScheduleFromMainThread(WorldspaceManifest manifest, Vector2I grid)
    {
        if (manifest.FormKey is not { } worldKey || !manifest.CellsByGrid.TryGetValue(grid, out var cell) || cell.FormKey is not { } cellKey) return;
        int session = PlayRecordAccess.RecordSessionId;
        lock (Gate)
        {
            if (!Checked.Add((session, worldKey, grid))) return;
            CollectFinishedTasks();
            Pending.Enqueue(new Job(session, worldKey, cellKey, grid));
            StartPending();
        }
    }

    public static void DrainOnTeardown()
    {
        long[] tasks;
        lock (Gate)
        {
            foreach (var job in Pending) Checked.Remove((job.Session, job.WorldKey, job.Grid));
            Pending.Clear();
            tasks = Tasks.ToArray();
            Tasks.Clear();
        }
        foreach (var task in tasks) WorkerThreadPool.WaitForTaskCompletion(task);
    }

    private static void CollectFinishedTasks()
    {
        for (int i = Tasks.Count - 1; i >= 0; i--)
        {
            if (!WorkerThreadPool.IsTaskCompleted(Tasks[i])) continue;
            WorkerThreadPool.WaitForTaskCompletion(Tasks[i]);
            Tasks.RemoveAt(i);
        }
    }

    private static void StartPending()
    {
        while (_running < MaxConcurrent && Pending.TryDequeue(out var job))
        {
            _running++;
            Tasks.Add(WorkerThreadPool.AddTask(Callable.From(() => Run(job)), false, "Garden live cell parity"));
        }
    }

    private static void Run(Job job)
    {
        try
        {
            PlayRecordAccess.TryReadActiveRecords(records => PlayRecordAccess.RecordSessionId == job.Session ? CheckLocked(records, job) : null, out string? line,
                ex => GD.PushWarning($"[live-cell-parity] {job.Grid.X},{job.Grid.Y}: record read failed: {ex.Message}"));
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
        if (!PlayRecordAccess.TryParseFormKey(job.WorldKey, out var world)) return $"[live-cell-parity] grid={grid.X},{grid.Y} worldspace key {job.WorldKey} did not parse";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var read = NativeCellRefsBridge.TryReadUnderRecordLock(LoadSession.NativeEnvironmentPointer(records), world, grid, RadicleNativePath.ResolveLibraryPath());
        long nativeMs = clock.ElapsedMilliseconds;
        if (read.Error != null) return $"[live-cell-parity] grid={grid.X},{grid.Y} native read failed: {read.Error}";
        if (read.Cell is not { } native) return $"[live-cell-parity] grid={grid.X},{grid.Y} native read returned no cell";
        clock.Restart();
        var placed = CellService.ReadPlacedCell(job.CellKey, new RadicleRecordReader(records));
        long managedMs = clock.ElapsedMilliseconds;
        if (placed.Error != null) return $"[live-cell-parity] grid={grid.X},{grid.Y} managed read failed: {placed.Error}";
        var report = NativeCellRefsParity.Compare(placed.References, native.Refs);
        var line = NativeCellRefsParity.Line(grid, report, nativeMs, managedMs);
        return string.Equals(native.CellKey, job.CellKey, StringComparison.OrdinalIgnoreCase) ? line : $"{line} cell_key_differs native={native.CellKey} manifest={job.CellKey}";
    }
}
