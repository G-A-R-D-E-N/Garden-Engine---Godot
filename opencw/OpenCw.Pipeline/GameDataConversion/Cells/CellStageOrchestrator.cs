using OpenCommonwealth.Services.Compression;

namespace OpenCommonwealth.Services.GameDataConversion.Cells;

public sealed class CellStageRequest
{
    public const int DefaultChunkSize = 256;

    public required string RootDirAbs { get; init; }
    public required string CellsDirAbs { get; init; }
    public required IReadOnlyList<string> CellIds { get; init; }
    public required Func<string, PlacedCell> ReadCell { get; init; }
    public required CellBuildOptions BuildOptions { get; init; }
    public Func<CellPreparedOutput, string?>? StampRoomLeaks { get; init; }
    public Func<string, NavmeshTscnRequest?>? BuildNavmeshRequest { get; init; }
    public Action<string>? OnProgress { get; init; }
    public Action<string>? OnError { get; init; }
    public Action<IReadOnlyList<string>>? BeforePublish { get; init; }
    public Func<bool>? Publish { get; init; }
    public string Fingerprint { get; init; } = "";
    public string OptionsKey { get; init; } = "";
    public string? ToppedUpListPath { get; init; }
    public int ChunkSize { get; init; } = DefaultChunkSize;
    public int Limit { get; init; } = -1;
    public bool Resume { get; init; }
    public bool Force { get; init; }
    public bool IsPartial { get; init; }
    public IReadOnlyCollection<string> RedoCellIds { get; init; } = [];
}

public sealed record CellStageOutcome(
    int Compiled,
    int Empty,
    int Failed,
    CellHoles Holes)
{
    public int ExitCode => BatchBroken || PublishFailed ? 1 : ConvertStageBatchExit.ExitCode(Failed, (long)Compiled + Empty + Kept);
    public bool PublishFailed { get; init; }
    public bool BatchBroken { get; init; }
    public int Kept { get; init; }
    public IReadOnlyList<string> WrittenScenes { get; init; } = [];
    public int LeftAsTheyAre { get; init; }
    public int Settled { get; init; }
    public int NotRecorded { get; init; }
}

public static class CellStageOrchestrator
{
    public const string StageKey = "cells";
    public const string OptionsStampFile = ".cells_options";

    public static CellStageOutcome RunInteriorBatch(CellStageRequest request, IGardenBakerCellsClient client)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(client);
        Directory.CreateDirectory(request.CellsDirAbs);
        ProcessTemp.SweepDeadInOnce(request.CellsDirAbs, CompiledCellFormat.TempSceneSuffix, unparsedIsLegacy: true);

        bool keepResume = ShouldKeepResume(request);
        if (!keepResume) StageProgress.Reset(ProgressRoot(request), StageKey);
        var resume = new CellResume(request.CellsDirAbs, keepResume);
        resume.Forget(request.RedoCellIds);
        string scope = request.Limit >= 0 || request.IsPartial ? "partial" : "all";
        bool toppedUp = !string.IsNullOrWhiteSpace(request.ToppedUpListPath)
            && ConvertCacheProbe.ListRunFinished(request.RootDirAbs, request.ToppedUpListPath);
        Func<string, bool> arrived = scene =>
            request.BuildOptions.SceneExists(scene)
            || request.BuildOptions.FileExists(Path.ChangeExtension(scene, ".none"));

        var state = new BatchExecutionState(request, client, resume, scope)
        {
            ToppedUp = toppedUp,
            Arrived = arrived,
            ChunkSize = Math.Max(1, request.ChunkSize),
        };
        WriteStageProgress(state, running: true, note: "");
        StampOptions(ProgressRoot(request), request.OptionsKey);
        bool completed = false, publishFailed = false;
        try
        {
            ExecuteLoop(state);
            bool publishable = Publishable(state);
            bool completeAll = publishable && state.Scope == "all" && state.Failed == 0;
            if (publishable) request.BeforePublish?.Invoke(state.FailedIds);
            if (completeAll) CellPackLayout.WriteCompletedFormatStamp(request.CellsDirAbs);
            try
            {
                publishFailed = publishable && request.Publish?.Invoke() == false;
            }
            catch
            {
                if (completeAll) CellPackLayout.ClearCompletedFormatStamp(request.CellsDirAbs);
                throw;
            }
            if (publishFailed && completeAll) CellPackLayout.ClearCompletedFormatStamp(request.CellsDirAbs);
            // A resume can unpack removed files from the old pack, so these are recorded only once it is replaced.
            if (request.Publish == null || (publishable && !publishFailed))
                foreach (string cellId in state.Removed)
                    resume.RecordSafe(cellId, new CellHoles(), state.ToppedUp);
            completed = true;
        }
        finally
        {
            string note = !completed ? "cells stage aborted by exception"
                : publishFailed ? "cells.gpak pack failed"
                : state.Failed > 0 ? FailureNote(state.FailedIds)
                : resume.Settled > 0 ? $"{resume.Settled} cell(s) keep their holes" : "";
            int failed = !completed || publishFailed ? Math.Max(state.Failed, 1) : state.Failed;
            if (completed) WriteStageProgress(state, running: false, note: note, failedOverride: failed);
            else try { WriteStageProgress(state, running: false, note: note, failedOverride: failed); } catch (Exception ex) when (ex is not OutOfMemoryException) { state.Request.OnError?.Invoke($"progress write failed after abort: {ex.Message}"); }
        }
        return new CellStageOutcome(state.Compiled, state.Empty, state.Failed, state.RunHoles)
        {
            BatchBroken = state.BatchBroken, PublishFailed = publishFailed, Kept = state.Kept, WrittenScenes = state.WrittenScenes, LeftAsTheyAre = resume.LeftAsTheyAre, Settled = resume.Settled, NotRecorded = resume.NotRecorded,
        };
    }

    private static bool Publishable(BatchExecutionState state) =>
        !state.BatchBroken && ConvertStageBatchExit.ExitCode(state.Failed, (long)state.Compiled + state.Empty + state.Kept) == 0;

    public static void WriteCompiledSceneAtomic(string outDirAbs, string fileName, string sceneText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outDirAbs);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(sceneText);
        Directory.CreateDirectory(outDirAbs);
        string outPath = Path.Combine(outDirAbs, $"{fileName}.tscn");
        string tempStem = Path.Combine(outDirAbs, $".{fileName}");
        string tempPath = ProcessTemp.PathFor(tempStem, CompiledCellFormat.TempSceneSuffix);
        try
        {
            File.WriteAllText(tempPath, sceneText);
            ProcessTemp.MoveWithRetry(tempPath, outPath);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    public static List<GpakWriteEntry>? CollectPackEntries(string cellsDirAbs, long maxTotalBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cellsDirAbs);
        if (!Directory.Exists(cellsDirAbs)) return null;
        var files = CellPackWriter.CollectFiles(cellsDirAbs, out _);
        return CellPackWriter.TryCollectBoundedEntries(files, maxTotalBytes);
    }

    public static void EmitPackEntries(string cellsDirAbs, Action<string, byte[], bool> addEntry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cellsDirAbs);
        ArgumentNullException.ThrowIfNull(addEntry);
        var files = CellPackWriter.CollectFiles(cellsDirAbs, out _);
        CellPackWriter.EmitEntries(files, addEntry);
    }

    public static FileStream? LockWriter(string cellsDirAbs)
    {
        Directory.CreateDirectory(cellsDirAbs);
        return GrassStageWriter.AcquireStageLock(cellsDirAbs, ".cells_lock");
    }

    public static bool OptionsMatch(string progressRoot, string optionsKey)
    {
        string path = Path.Combine(progressRoot, OptionsStampFile);
        return string.Equals(File.Exists(path) ? File.ReadAllText(path) : "", optionsKey, StringComparison.Ordinal);
    }

    public static string OptionsKey(bool noWater, bool noRoomProbes, bool keepDuplicates, string? interiorLight,
        IReadOnlyList<string>? archives = null)
    {
        var key = $"water={!noWater}|probes={!noRoomProbes}|dupes={!keepDuplicates}|light={interiorLight?.Trim() ?? ""}|nav={NavmeshDefaults.Version}";
        return key + ArchivesPart(archives);
    }

    private const string ArchivesMarker = "|archives=";
    private const string NavMarker = "|nav=";

    public static bool NavVersionChanged(string progressRoot)
    {
        string path = Path.Combine(progressRoot, OptionsStampFile);
        if (!File.Exists(path))
            return File.Exists(StageProgress.PathFor(progressRoot, StageKey));
        string stamp = File.ReadAllText(path);
        int at = stamp.IndexOf(NavMarker, StringComparison.Ordinal);
        if (at < 0)
            return true;
        int end = stamp.IndexOf('|', at + NavMarker.Length);
        return !string.Equals(end < 0 ? stamp[at..] : stamp[at..end], $"{NavMarker}{NavmeshDefaults.Version}", StringComparison.Ordinal);
    }

    private static string ArchivesPart(IReadOnlyList<string>? archives) =>
        archives is null ? "" : $"{ArchivesMarker}{string.Join(',', archives).ToLowerInvariant()}";

    public static bool ArchiveListChanged(string progressRoot, IReadOnlyList<string> archives)
    {
        string path = Path.Combine(progressRoot, OptionsStampFile);
        if (!File.Exists(path))
            return false;
        string stamp = File.ReadAllText(path);
        int at = stamp.IndexOf(ArchivesMarker, StringComparison.Ordinal);
        if (at < 0)
            return false;
        // Later options follow the archive list, so it ends at the next separator.
        int end = stamp.IndexOf('|', at + ArchivesMarker.Length);
        return !string.Equals(end < 0 ? stamp[at..] : stamp[at..end], ArchivesPart(archives), StringComparison.Ordinal);
    }

    public static string FixtureShellsPath(string projectDir) => Path.Combine(projectDir, "data", "lighting", "fixture_shells_v42.tsv");

    // Empty without a table, so such a run keeps the plain options key.
    public static string FixtureShellsKey(string? projectDir) =>
        !string.IsNullOrWhiteSpace(projectDir) && File.Exists(FixtureShellsPath(projectDir))
            ? $"|shells={Sha256Hex.Of(File.ReadAllBytes(FixtureShellsPath(projectDir)), 8)}"
            : "";

    public static bool LacksFixtureShells(string progressRoot, string? projectDir)
    {
        string key = FixtureShellsKey(projectDir);
        if (key.Length == 0) return false;
        string stamp = Path.Combine(progressRoot, OptionsStampFile);
        try
        {
            return !File.Exists(stamp) || !File.ReadAllText(stamp).EndsWith(key, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static bool OptionsAllowResume(string progressRoot, string optionsKey) =>
        !File.Exists(Path.Combine(progressRoot, OptionsStampFile)) || OptionsMatch(progressRoot, optionsKey);

    public static void StampOptions(string progressRoot, string optionsKey) =>
        File.WriteAllText(Path.Combine(progressRoot, OptionsStampFile), optionsKey);

    private static string FailureNote(List<string> failedIds) =>
        $"{failedIds.Count} cell(s) failed: {string.Join(", ", failedIds.Take(20))}{(failedIds.Count > 20 ? ", ..." : "")}";

    private static bool ShouldKeepResume(CellStageRequest request)
    {
        if (request.Force || !request.Resume || string.IsNullOrEmpty(request.Fingerprint))
            return false;
        var prior = StageProgress.Read(ProgressRoot(request), StageKey);
        return prior != null && string.Equals(prior.Fingerprint, request.Fingerprint, StringComparison.Ordinal)
            && OptionsMatch(ProgressRoot(request), request.OptionsKey);
    }

    public static string ProgressRoot(string rootDirAbs, string cellsDirAbs) =>
        CellPackLayout.IsDefaultFolder(rootDirAbs, cellsDirAbs) ? rootDirAbs : cellsDirAbs;

    private static string ProgressRoot(CellStageRequest request) => ProgressRoot(request.RootDirAbs, request.CellsDirAbs);

    private static void ExecuteLoop(BatchExecutionState state)
    {
        var ids = state.Request.CellIds;
        int limit = state.Request.Resume ? state.Request.Limit : -1;
        int attempted = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            string cellId = ids[i];
            if (state.Resume.Done(cellId))
            {
                state.Kept++;
                continue;
            }
            if (state.Resume.StillMissingTheSame(cellId, state.Arrived))
            {
                state.Resume.RecordSkippedSameMissing(state.ToppedUp);
                state.Kept++;
                continue;
            }
            if (limit >= 0 && attempted >= limit) break;
            attempted++;
            PrepareOne(state, cellId);
            if (state.Pending.Count >= state.ChunkSize)
                FlushChunk(state);
        }
        if (state.Pending.Count > 0)
            FlushChunk(state);
    }

    private static void PrepareOne(BatchExecutionState state, string cellId)
    {
        try
        {
            var cell = state.Request.ReadCell(cellId);
            if (cell.Error != null)
            {
                state.Fail(cellId, cell.Error);
                return;
            }
            if (cell.References.Count == 0 && cell.UndecodableCount > 0)
            {
                state.Fail(cellId, $"{cell.UndecodableCount} placed reference(s) could not be decoded");
                return;
            }
            if (cell.References.Count == 0)
            {
                string formKey = string.IsNullOrWhiteSpace(cell.CellFormKey) ? cellId : cell.CellFormKey;
                string fileName = CellBatchPayloadBuilder.ResolveCellFileName(cell, state.Request.CellsDirAbs, formKey, state.ReservedStems);
                bool removed = false;
                foreach (string extension in new[] { ".tscn", NavmeshDefaults.Extension })
                {
                    string stale = Path.Combine(state.Request.CellsDirAbs, fileName + extension);
                    if (!File.Exists(stale)) continue;
                    File.Delete(stale);
                    removed = true;
                }
                state.Empty++;
                var emptyHoles = new CellHoles();
                state.RunHoles.Add(emptyHoles);
                if (removed) state.Removed.Add(cellId);
                else state.Resume.RecordSafe(cellId, emptyHoles, state.ToppedUp);
                return;
            }
            var prepared = CellBatchPayloadBuilder.BuildCell(cell, cellId, state.Request.BuildOptions, state.ReservedStems);
            state.Pending.Add(prepared);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            state.Fail(cellId, ex.Message);
        }
    }

    private static void FlushChunk(BatchExecutionState state)
    {
        var specs = state.Pending.Select(p => p.Spec).ToArray();
        string requestJson = CellBatchPayloadBuilder.BuildBatchRequestJson(specs);
        var call = state.Client.CompileCellBatch(requestJson);
        var parsed = CellBakerJson.ParseCellBatch(call);
        var byStem = new Dictionary<string, CellBatchCompiledItem>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < parsed.Cells.Length; i++)
            byStem[parsed.Cells[i].Stem] = parsed.Cells[i];
        if (!state.Pending.Any(p => byStem.ContainsKey(p.FileName))) state.BatchBroken = true;

        for (int i = 0; i < state.Pending.Count; i++)
            FinalizeItem(state, state.Pending[i], parsed, byStem);

        state.Pending.Clear();
        state.ReservedStems.Clear();
        WriteStageProgress(state, running: true, note: "");
    }

    private static void FinalizeItem(
        BatchExecutionState state,
        CellPreparedOutput prepared,
        CellBatchCompileResult batch,
        Dictionary<string, CellBatchCompiledItem> byStem)
    {
        try
        {
            var (ok, tscn, error) = ResolveTscn(prepared, batch, byStem);
            if (!ok)
            {
                state.Fail(prepared.CellId, error);
                return;
            }
            string staleNav = NavmeshSidecarPath(state, prepared);
            if (File.Exists(staleNav)) File.Delete(staleNav);
            WriteCompiledSceneAtomic(state.Request.CellsDirAbs, prepared.FileName, tscn);
            state.WrittenScenes.Add(prepared.OutAbsPath);
            FinalizeSidecars(state, prepared);
            state.Compiled++;
            state.RunHoles.Add(prepared.Holes);
            state.Resume.RecordSafe(prepared.CellId, prepared.Holes, state.ToppedUp);
            state.Request.OnProgress?.Invoke($"  -> {prepared.OutAbsPath}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            state.Fail(prepared.CellId, ex.Message);
        }
    }

    private static (bool Ok, string Tscn, string Error) ResolveTscn(
        CellPreparedOutput prepared,
        CellBatchCompileResult batch,
        Dictionary<string, CellBatchCompiledItem> byStem)
    {
        if (byStem.TryGetValue(prepared.FileName, out var item))
        {
            if (item.Ok && !string.IsNullOrEmpty(item.Tscn))
                return (true, item.Tscn, "");
            return (false, "", string.IsNullOrEmpty(item.Error) ? "cell compile item failed" : item.Error);
        }
        string err = string.IsNullOrEmpty(batch.EffectiveError)
            ? $"batch response missing stem '{prepared.FileName}'"
            : batch.EffectiveError;
        return (false, "", err);
    }

    private static string NavmeshSidecarPath(BatchExecutionState state, CellPreparedOutput prepared) =>
        Path.Combine(state.Request.CellsDirAbs, prepared.FileName + NavmeshDefaults.Extension);

    private static void FinalizeSidecars(BatchExecutionState state, CellPreparedOutput prepared)
    {
        if (prepared.HasRooms && state.Request.StampRoomLeaks != null)
        {
            string? summary = state.Request.StampRoomLeaks(prepared);
            if (!string.IsNullOrEmpty(summary)) state.Request.OnProgress?.Invoke($"  {summary}");
        }
        string navPath = NavmeshSidecarPath(state, prepared);
        var navReq = state.Request.BuildNavmeshRequest?.Invoke(prepared.FormKey);
        if (navReq == null) return;
        string navJson = CellAuxiliaryPayloads.BuildNavmeshRequestJson(navReq);
        var navResult = CellBakerJson.ParseNavmesh(state.Client.EmitNavmeshTscn(navJson));
        if (!navResult.Ok || !CellAuxiliaryPayloads.WriteNavmeshSidecar(navPath, navResult))
            throw new InvalidOperationException($"navmesh emit failed: {navResult.EffectiveError}");
    }

    private static void WriteStageProgress(BatchExecutionState state, bool running, string note, int? failedOverride = null)
    {
        var data = new StageProgressData(state.Resume.DoneCount, state.Request.CellIds.Count, failedOverride ?? state.Failed, running)
        {
            Scope = state.Scope,
            Note = note,
            Fingerprint = state.Request.Fingerprint,
        };
        StageProgress.Write(ProgressRoot(state.Request), StageKey, data);
    }

    private sealed class BatchExecutionState(
        CellStageRequest request,
        IGardenBakerCellsClient client,
        CellResume resume,
        string scope)
    {
        public CellStageRequest Request { get; } = request;
        public IGardenBakerCellsClient Client { get; } = client;
        public CellResume Resume { get; } = resume;
        public string Scope { get; } = scope;
        public bool ToppedUp { get; init; }
        public required Func<string, bool> Arrived { get; init; }
        public int ChunkSize { get; init; }
        public CellHoles RunHoles { get; } = new();
        public List<CellPreparedOutput> Pending { get; } = [];
        public List<string> WrittenScenes { get; } = [];
        public HashSet<string> ReservedStems { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Compiled { get; set; }
        public int Empty { get; set; }
        public int Kept { get; set; }
        public bool BatchBroken { get; set; }
        public List<string> Removed { get; } = [];
        public List<string> FailedIds { get; } = [];
        public int Failed => FailedIds.Count;

        public void Fail(string cellId, string error)
        {
            FailedIds.Add(cellId);
            Request.OnError?.Invoke($"FAILED {cellId}: {error}");
        }
    }
}
