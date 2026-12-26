using Godot;
using System.Collections.Concurrent;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Compression;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Ba2;
using OpenCommonwealth.Services.Worldspace.Seamless;

namespace OpenCommonwealth;

public partial class ConvertStageMain : Node
{
    internal sealed record Args(string Stage, string Out, int Limit, bool Force)
    {
        public string? Mo2 { get; init; }
        public string? Profile { get; init; }
        public string? Data { get; init; }
        public string? Ba2 { get; init; }
        public string? Filter { get; init; }
    }

    public sealed record ClipWorkItem(string Name, Func<bool> Done, Func<object> Decode, Action<object> Save);

    private readonly record struct DecodedWorkItem(int Index, ClipWorkItem Item, bool Skipped, object? Decoded, Exception? Error);

    internal sealed class SourceGapException(string message) : HkxSourceGapException(message);

    internal static bool IsSourceGap(Exception ex) =>
        ex is HkxSourceGapException or Radicle.Interop.RadicleException { Status: Radicle.Interop.Native.Status.NotFound };

    public static int ComputeWorkerCount(int processorCount) => HkxAnimationPlanning.ComputeWorkerCount(processorCount);

    internal static int WorkerCount(ChildGuardOptions guard) => guard.Threads > 0 ? guard.Threads : ComputeWorkerCount(System.Environment.ProcessorCount);

    internal sealed record StageRunContext(Args Args, string RawOut, string OutDir, bool Partial, bool ResumeForced, ChildGuardOptions Guard, string Fingerprint, string AudioPackStamp = "");

    public override void _Ready()
    {
        base._Ready();
        int exitCode;
        try { exitCode = Run(OS.GetCmdlineUserArgs()); }
        catch (Exception ex) { GD.PrintErr($"[convert_stage] unhandled: {ex}"); exitCode = 1; }
        finally { TextureService.Shutdown(); }
        GetTree()?.Quit(exitCode);
    }

    internal static Args ParseArgs(string[] raw)
    {
        string stage = "", output = "";
        string? mo2 = null, profile = null, data = null, ba2 = null, filter = null;
        int limit = -1;
        bool force = false;
        for (var i = 0; i < raw.Length; i++)
        {
            string Next() => i + 1 < raw.Length ? raw[++i] : "";
            switch (raw[i])
            {
                case "--stage": stage = Next().ToLowerInvariant(); break;
                case "--out": output = Next(); break;
                case "--mo2": mo2 = Next(); break;
                case "--profile": profile = Next(); break;
                case "--data-folder": data = Next(); break;
                case "--ba2": ba2 = Next(); break;
                case "--filter": filter = Next(); break;
                case "--limit": if (int.TryParse(Next(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l)) limit = l; break;
                case "--force": force = true; break;
            }
        }
        return new Args(stage, output, limit, force) { Mo2 = mo2, Profile = profile, Data = data, Ba2 = ba2, Filter = filter };
    }

    private static int Run(string[] raw)
    {
        var a = ParseArgs(raw);
        if (!IsStage(a.Stage)) { GD.PrintErr($"[convert_stage] --stage takes hkx, ba2, audio, or seamless (got '{a.Stage}' from: {string.Join(' ', raw)})."); return 1; }
        ChildGuard.Start(raw);
        var guard = ChildGuard.Parse(raw);
        var rawOut = string.IsNullOrWhiteSpace(a.Out) ? AssetCachePaths.Root : a.Out;
        var outDir = ProjectSettings.GlobalizePath(rawOut);
        ProjectSettings.SetSetting("garden/assets/cache_root", outDir);
        if (a.Stage == "seamless") return RunSeamless(a, outDir);

        var source = a.Stage == "ba2" && !string.IsNullOrWhiteSpace(a.Ba2) ? null : GameDataSource.Require(a.Mo2, a.Profile, a.Data, ToolPaths.Fallout4Root);
        var fingerprint = ConvertFingerprint.Records(source) ?? "";
        (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) assets = source is null ? ([], null, null, Fo4VfsConfig.Default) : AssetRoots(source);
        if (assets.Failure is { } failure)
        {
            GD.PrintErr($"[convert_stage] {a.Stage}: {failure}");
            return 1;
        }
        bool partial = a.Limit > 0 || !string.IsNullOrEmpty(a.Filter) || (a.Stage == "ba2" && !string.IsNullOrEmpty(a.Ba2));
        string audioStamp = a.Stage == "audio" && source is not null
            ? AudioCacheLayout.ComputePackStamp(AudioCacheLayout.ActiveCodec(), source.DataRoots().Where(Directory.Exists).ToList(), (IReadOnlyList<string>?)assets.Archives ?? Array.Empty<string>())
            : "";
        string? inputStamp = a.Stage is "hkx" or "ba2" && !partial && source is not null
            ? AnimationPackPublish.ComputeInputStamp(assets.Roots.Where(Directory.Exists).ToArray(), (assets.Archives ?? []).Where(File.Exists).ToArray())
            : null;
        if (inputStamp is not null && File.Exists(AnimationPackPublish.InputStampPath(outDir, a.Stage))
            && !AnimationPackPublish.InputStampMatches(outDir, a.Stage, inputStamp))
            a = a with { Force = true };
        var ctx = new StageRunContext(a, rawOut, outDir, partial, raw.Contains("--resume-forced"), guard, fingerprint, audioStamp);
        GD.Print($"[convert_stage] C++ fast paths: audioBa2Batch={GardenBakerAudioBridge.SupportsBa2AudioBatchToGpak()}, animPackBatch={GardenBakerAudioBridge.SupportsResourcesBatchToGpak()}");
        if (a.Stage == "audio")
            return ConvertStageCppBatch.RunAudioPack(ctx, assets);

        var (entries, read, dispose) = OpenInput(a, source, assets);
        using var _ = dispose;
        bool rebuilt = a.Force;
        if (ConvertStageCppBatch.TryRunAnimationsPack(ctx, entries, read, out int exitCode, out bool reused))
            rebuilt = !reused;
        else
        {
            AnimationCacheLayout.PrepareLooseFallback(outDir, a.Stage, partial);
            var work = ClipWork(a, outDir, entries, read, WorkerCount(ctx.Guard));
            GD.Print($"[convert_stage] {a.Stage}: {work.Count} outputs planned under {outDir}");
            exitCode = Batch(ctx, work, allowChunkRestart: true).ExitCode;
        }
        if (exitCode == 0 && rebuilt && inputStamp is not null && StageProgress.Read(outDir, a.Stage) is { } built && built.Failed <= built.SourceGaps)
            AnimationPackPublish.WriteInputStamp(outDir, a.Stage, inputStamp);
        return exitCode;
    }

    private static bool IsStage(string? stage) => stage is "hkx" or "ba2" or "audio" or "seamless";

    private static int RunSeamless(Args a, string outDir)
    {
        var source = GameDataSource.Require(a.Mo2, a.Profile, a.Data, ToolPaths.Fallout4Root);
        GD.Print($"[convert_stage] seamless: {source.LoadingLine}");
        try { source.Load(); }
        catch (Exception ex)
        {
            GD.PrintErr($"[convert_stage] seamless: {source.FailureLine(ex)}");
            return 1;
        }
        if (SeamlessDoorRecords.ReadDoorLinks() is not { } links)
        {
            GD.PrintErr("[convert_stage] seamless: no game environment after loading the plugins.");
            return 1;
        }
        return SeamlessStageRunner.Run(
            links,
            outDir,
            SeamlessInteriorPrestreamer.BakeCacheRegistries,
            msg => GD.Print($"[convert_stage] seamless: {msg}"));
    }

    private static (List<string> Entries, Func<string, byte[]?> Read, IDisposable Dispose) OpenInput(Args a, GameDataSource? src,
        (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) assets)
    {
        if (src is null)
        {
            var archive = Radicle.Interop.AssetResolver.OpenRoots(Array.Empty<string>(), new[] { a.Ba2! });
            var entries = archive.List().Select(e => Norm(e.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return (entries, p => archive.Read(p.Replace('/', '\\')), archive);
        }
        var resolver = Radicle.Interop.AssetResolver.OpenRoots(assets.Roots, assets.Archives ?? []);
        var prefix = "meshes\\actors\\";
        var listed = resolver.List(prefix).Select(e => Norm(e.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (listed, p => resolver.Read(p.Replace('/', '\\')), resolver);
    }

    internal static (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) AssetRoots(GameDataSource src)
    {
        if (!src.IsMo2) return GameLoader.VanillaAssetRoots(src.DataFolder);
        var plugins = Mo2ProfileLoader.ResolvePlugins(src.Mo2Path!, src.Profile!, src.DataFolder);
        var dataRoots = src.DataRoots();
        var roots = dataRoots.AsEnumerable().Reverse().ToList();
        var config = ConvertOrchestratorRules.ActiveVfsConfig(src.Mo2Path, src.Profile);
        try { return (roots, GameLoader.ArchiveOrder(dataRoots, plugins.loadOrder, config), null, config); }
        catch (Exception ex)
        {
            DebugLog.Exception("ConvertStageMain.AssetRoots", ex);
            return (roots, null, $"archive order of {dataRoots.Count} data roots (first {dataRoots[0]}): {ex.Message}", config);
        }
    }

    private static string Norm(string p) => p.Replace('\\', '/').Trim('/').ToLowerInvariant();

    public const string HkxAnimationsPackFileName = ConvertStageCppBatch.HkxAnimationsPackFileName;
    public const string Ba2AnimationsPackFileName = ConvertStageCppBatch.Ba2AnimationsPackFileName;
    public static string AnimationPackFileName(string stage) => ConvertStageCppBatch.AnimationPackFileName(stage);
    public static string AnimationVirtualPath(string relativePath) => ConvertStageCppBatch.AnimationVirtualPath(relativePath);

    internal static string? ActorOf(string e) => AnimationBakerWavePlan.ActorOf(e);

    private static List<ClipWorkItem> ClipWork(Args a, string outDir, List<string> entries, Func<string, byte[]?> read, int workers)
    {
        bool owned(string e) => !string.IsNullOrEmpty(a.Ba2) || ((ActorOf(e) == "character") == (a.Stage == "hkx"));
        bool wanted(string e) => owned(e) && (string.IsNullOrEmpty(a.Filter) || e.Contains(a.Filter, StringComparison.OrdinalIgnoreCase));
        var plan = ConvertStageCppBatch.PlanHkx(entries, wanted, read, workers);
        var readLock = new object();
        byte[]? ReadLocked(string entry)
        {
            lock (readLock) return read(entry);
        }
        var skeletonCache = new ConcurrentDictionary<string, Lazy<(byte[] File, PlainSkeleton Plain)>>(StringComparer.Ordinal);

        (byte[] File, PlainSkeleton Plain) Skeleton(string entry) =>
            skeletonCache.GetOrAdd(entry, key => new Lazy<(byte[] File, PlainSkeleton Plain)>(() =>
            {
                var bytes = ReadLocked(key) ?? throw new FileNotFoundException($"skeleton {key} is not in the game data");
                return (bytes, RadicleHkxPlain.TrySkeleton(bytes) ?? throw new SourceGapException($"{key} holds no skeleton"));
            })).Value;

        string Dest(string res) => Path.Combine(outDir, CachePathCase.Spell(res).Replace('/', Path.DirectorySeparatorChar));
        var work = new List<ClipWorkItem>();
        foreach (var entry in plan.Skeletons)
        {
            var scene = Dest(ActorRigAssembly.SkeletonScenePath(entry, p => p));
            work.Add(new ClipWorkItem(Path.GetRelativePath(outDir, scene), () => File.Exists(scene),
                () => Skeleton(entry).Plain,
                decoded =>
                {
                    var node = PlainRigBuilder.Skeleton((PlainSkeleton)decoded);
                    using var packed = new PackedScene();
                    var err = packed.Pack(node);
                    node.Free();
                    if (err != Error.Ok) throw new IOException($"pack {entry}: {err}");
                    SaveResource(packed, scene);
                }));
        }
        foreach (var entry in plan.Clips)
        {
            var candidates = SkeletonMatch.CandidatesWithBaseFallback(entry, plan.AllSkeletons);
            var dest = Dest(Path.ChangeExtension(entry, ".res"));
            work.Add(new ClipWorkItem(Path.GetRelativePath(outDir, dest), () => File.Exists(dest),
                () =>
                {
                    var clip = ReadLocked(entry) ?? throw new FileNotFoundException(entry);
                    var skeletonEntry = ConvertStageCppBatch.ChooseSkeleton(candidates, plan.AllSkeletons, clip, c => Skeleton(c).File);
                    if (skeletonEntry == null) throw new SourceGapException($"no skeleton for {entry}");
                    var (file, plain) = Skeleton(skeletonEntry);
                    return (RadicleHkxPlain.Clip(file, clip, false), plain.BoneNames);
                },
                decoded =>
                {
                    var (plainClip, boneNames) = ((PlainClip, string[]))decoded;
                    NativeClipFiles.SaveOne(dest, plainClip, boneNames);
                }));
        }
        return work.OrderBy(w => w.Name, StringComparer.Ordinal).ToList();
    }

    internal static int FinalizeAudioPack(StageRunContext ctx, GpakWriter writer, string packPath, int exitCode, StageProgressData finalProgress)
    {
        if (exitCode != 0 || writer.GetEntryCount() == 0)
        {
            writer.Abort();
            StageProgress.Write(ctx.OutDir, "audio", finalProgress with { Running = false });
            return exitCode;
        }

        PublishSignal.Announce();
        if (!ctx.Partial)
            File.Delete(AudioCacheLayout.PackStampPath(ctx.OutDir));

        var finishErr = writer.Finish();
        if (finishErr != Error.Ok)
        {
            GD.PrintErr($"[convert_stage] audio: failed to finish {packPath}: {finishErr}");
            writer.Abort();
            StageProgress.Write(ctx.OutDir, "audio", finalProgress with { Running = false, Failed = Math.Max(1, finalProgress.Failed), Note = $"finish failed: {finishErr}" });
            return 1;
        }

        var publishRequest = new AudioStampPublishRequest(ctx.OutDir, ctx.AudioPackStamp, ctx.Partial, finalProgress, writer.GetWrittenChunks());
        if (!AudioPackPublish.FinalizePublishedPacks(
                publishRequest,
                m => GD.PushWarning($"[convert_stage] audio: {m}"),
                note => GD.PrintErr($"[convert_stage] audio: {note}")))
            return 1;
        GD.Print($"[convert_stage] audio: wrote {writer.GetEntryCount():N0} entries ({writer.GetUniqueBlobCount():N0} unique blobs, {writer.GetTotalUncompressedBytes():N0} bytes) across {writer.GetWrittenChunks().Length} chunk(s) at {packPath}");
        return 0;
    }

    internal static bool PartialOverlayAllowed(StageRunContext ctx)
    {
#pragma warning disable GRD004 // own pack stamp
        return AudioPackPublish.PartialOverlayAllowed(ctx.OutDir, ctx.AudioPackStamp);
#pragma warning restore GRD004
    }

    internal static bool IsAudioPackUpToDate(StageRunContext ctx, string packPath)
    {
#pragma warning disable GRD004 // own pack stamp
        return AudioPackPublish.IsUpToDate(
            ctx.Args.Force,
            ctx.Partial,
            ctx.OutDir,
            packPath,
            ctx.Fingerprint,
            ctx.AudioPackStamp,
            (path, verifyBlobs) => GpakArchive.Verify(path, verifyBlobs: verifyBlobs));
#pragma warning restore GRD004
    }

    internal static void SaveResource(Resource res, string abs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        ProcessTemp.WriteThenMove(abs, temp =>
        {
            var err = ResourceSaver.Save(res, temp, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok) throw new IOException($"save {abs}: {err}");
        });
    }

    private sealed class BatchState(long total, string scope, StageProgressData? previous)
    {
        public long Total { get; } = total;
        public string Scope { get; } = scope;
        public long Cursor { get; set; } = previous?.Cursor ?? 0;
        public int NextIndex { get; set; } = (int)(previous?.Cursor ?? 0);
        public long Done { get; set; } = previous?.Done ?? 0;
        public long Failed { get; set; } = previous?.Failed ?? 0;
        public long SourceGaps { get; set; } = previous?.SourceGaps ?? 0;
        public long Made { get; set; }
        public long LastReport { get; set; }
        public string FirstFailure { get; set; } = previous?.Note ?? "";
        public System.Diagnostics.Stopwatch Clock { get; } = System.Diagnostics.Stopwatch.StartNew();

        public StageProgressData Snapshot(string fingerprint, bool running) =>
            new(Done, Total, Failed, running) { Scope = Scope, Note = FirstFailure, Fingerprint = fingerprint, Cursor = Cursor, SourceGaps = SourceGaps };
    }

    public sealed record StreamingBatchOptions
    {
        public required string Stage { get; init; }
        public int Limit { get; init; } = -1;
        public bool Force { get; init; }
        public bool Partial { get; init; }
        public bool ResumeForced { get; init; }
        public long MaxMemoryMb { get; init; }
        public string Fingerprint { get; init; } = "";
        public bool AllowChunkRestart { get; init; }
        public int Workers { get; init; } = 2;
    }

    public sealed record StreamingBatchHooks
    {
        public required Func<StageProgressData?> ReadProgress { get; init; }
        public required Action<StageProgressData> WriteProgress { get; init; }
        public required Func<long> WorkingSetMb { get; init; }
        public required Action CollectGc { get; init; }
        public required Action<string> Log { get; init; }
        public required Action<string> LogErr { get; init; }
    }

    private static (int ExitCode, StageProgressData FinalProgress) Batch(StageRunContext ctx, List<ClipWorkItem> work, bool allowChunkRestart) =>
        RunStreamingBatch(
            work,
            new StreamingBatchOptions
            {
                Stage = ctx.Args.Stage,
                Limit = ctx.Args.Limit,
                Force = ctx.Args.Force,
                Partial = ctx.Partial,
                ResumeForced = ctx.ResumeForced,
                MaxMemoryMb = ctx.Guard.MaxMemoryMb,
                Fingerprint = ctx.Fingerprint,
                AllowChunkRestart = allowChunkRestart,
                Workers = WorkerCount(ctx.Guard),
            },
            new StreamingBatchHooks
            {
                ReadProgress = () => StageProgress.Read(ctx.OutDir, ctx.Args.Stage),
                WriteProgress = data => StageProgress.Write(ctx.OutDir, ctx.Args.Stage, data),
                WorkingSetMb = ChildGuard.WorkingSetMb,
                CollectGc = () => { GC.Collect(); GC.WaitForPendingFinalizers(); },
                Log = msg => GD.Print(msg),
                LogErr = msg => GD.PrintErr(msg),
            });

    private sealed class StreamingDispatch(IReadOnlyList<ClipWorkItem> work, BatchState initialState, StreamingBatchOptions options)
    {
        private readonly object _lock = new();
        private int _nextIndex = initialState.NextIndex;
        private long _done = initialState.Done;
        private long _made = initialState.Made;
        private int _inFlight;
        private bool _stop;

        public bool TryClaimNext(out int index, out ClipWorkItem? item, out bool skipped)
        {
            lock (_lock)
            {
                while (!_stop && _nextIndex < work.Count)
                {
                    if (WaitForLimitSlotLocked())
                        continue;
                    if (_stop || _nextIndex >= work.Count)
                        break;

                    index = _nextIndex++;
                    item = work[index];
                    if (!options.Force && item.Done())
                    {
                        skipped = true;
                        return true;
                    }
                    _inFlight++;
                    skipped = false;
                    return true;
                }
            }
            index = -1;
            item = null;
            skipped = false;
            return false;
        }

        private bool WaitForLimitSlotLocked()
        {
            if (options.Limit <= 0) return false;
            long counted = options.Force ? _done : _made;
            if (counted >= options.Limit)
            {
                _stop = true;
                Monitor.PulseAll(_lock);
                return false;
            }
            if (counted + _inFlight < options.Limit) return false;
            Monitor.Wait(_lock);
            return true;
        }

        public void RecordSkipped(long done)
        {
            lock (_lock)
            {
                _done = done;
                if (options.Limit <= 0) return;
                if (options.Force && _done >= options.Limit) _stop = true;
                Monitor.PulseAll(_lock);
            }
        }

        public void RecordCompleted(long done, long made)
        {
            lock (_lock)
            {
                _inFlight--;
                _done = done;
                _made = made;
                if (options.Limit <= 0) return;
                if ((options.Force ? _done : _made) >= options.Limit) _stop = true;
                Monitor.PulseAll(_lock);
            }
        }

        public void RequestStop()
        {
            lock (_lock)
            {
                _stop = true;
                Monitor.PulseAll(_lock);
            }
        }
    }

    public static (int ExitCode, StageProgressData FinalProgress) RunStreamingBatch(
        IReadOnlyList<ClipWorkItem> work,
        StreamingBatchOptions options,
        StreamingBatchHooks hooks)
    {
        int workerCount = Math.Max(1, options.Workers);
        var state = LoadBatchState(work.Count, options, hooks.ReadProgress);
        hooks.WriteProgress(state.Snapshot(options.Fingerprint, running: true));

        if (state.NextIndex >= work.Count || ReachedLimit(options, state))
            return FinishBatch(state, options, hooks);

        using var decodedQueue = new BlockingCollection<DecodedWorkItem>(Math.Max(workerCount * 4, 32));
        var dispatch = new StreamingDispatch(work, state, options);
        var allWorkers = StartDecodeWorkers(workerCount, dispatch, decodedQueue);
        var completeTask = allWorkers.ContinueWith(_ => decodedQueue.CompleteAdding(), TaskScheduler.Default);

        bool restartTriggered = ConsumeDecodedStream(state, dispatch, decodedQueue, options, hooks);

        completeTask.GetAwaiter().GetResult();
        allWorkers.GetAwaiter().GetResult();

        if (restartTriggered && state.Cursor < work.Count && !ReachedLimit(options, state))
        {
            hooks.WriteProgress(state.Snapshot(options.Fingerprint, running: false));
            hooks.Log($"[convert_stage] {options.Stage}: {state.Done}/{state.Total}; restarting to release memory ({hooks.WorkingSetMb():N0} MB)");
            return (ChildExit.ChunkDone, state.Snapshot(options.Fingerprint, running: false));
        }

        return FinishBatch(state, options, hooks);
    }

    private static Task StartDecodeWorkers(int workerCount, StreamingDispatch dispatch, BlockingCollection<DecodedWorkItem> decodedQueue)
    {
        var workerTasks = new Task[workerCount];
        for (int w = 0; w < workerCount; w++)
            workerTasks[w] = Task.Run(() => RunDecodeWorker(dispatch, decodedQueue));
        return Task.WhenAll(workerTasks);
    }

    private static void RunDecodeWorker(StreamingDispatch dispatch, BlockingCollection<DecodedWorkItem> decodedQueue)
    {
        while (dispatch.TryClaimNext(out int idx, out var item, out bool skipped))
        {
            if (skipped)
            {
                decodedQueue.Add(new DecodedWorkItem(idx, item!, Skipped: true, Decoded: null, Error: null));
                continue;
            }
            object? decoded = null;
            Exception? error = null;
            try { decoded = item!.Decode(); }
            catch (Exception ex) { error = ex; }
            decodedQueue.Add(new DecodedWorkItem(idx, item!, Skipped: false, Decoded: decoded, Error: error));
        }
    }

    private static bool ConsumeDecodedStream(
        BatchState state,
        StreamingDispatch dispatch,
        BlockingCollection<DecodedWorkItem> decodedQueue,
        StreamingBatchOptions options,
        StreamingBatchHooks hooks)
    {
        int cursorWatermark = state.NextIndex;
        var completedAhead = new HashSet<int>();
        int gcCooldownSaves = Math.Max(Math.Max(1, options.Workers) * 2, 16);
        int savesSinceGc = gcCooldownSaves;
        bool restartTriggered = false;

        foreach (var result in decodedQueue.GetConsumingEnumerable())
        {
            if (result.Skipped)
            {
                state.Done++;
                AdvanceCursor(state, result.Index, ref cursorWatermark, completedAhead);
                dispatch.RecordSkipped(state.Done);
                continue;
            }

            bool saved = SaveDecodedItem(options.Stage, state, result, hooks.LogErr);
            AdvanceCursor(state, result.Index, ref cursorWatermark, completedAhead);
            dispatch.RecordCompleted(state.Done, state.Made);
            if (saved) savesSinceGc++;

            MaybeReportProgress(state, options, hooks);
            if (!restartTriggered && ShouldTriggerMemoryRestart(state, options, gcCooldownSaves, ref savesSinceGc, hooks))
            {
                restartTriggered = true;
                dispatch.RequestStop();
            }
        }
        return restartTriggered;
    }

    private static void AdvanceCursor(BatchState state, int idx, ref int cursorWatermark, HashSet<int> completedAhead)
    {
        if (idx == cursorWatermark)
        {
            cursorWatermark++;
            while (completedAhead.Remove(cursorWatermark))
                cursorWatermark++;
        }
        else
        {
            completedAhead.Add(idx);
        }
        state.Cursor = cursorWatermark;
    }

    private static bool SaveDecodedItem(string stage, BatchState state, DecodedWorkItem result, Action<string> logErr)
    {
        try
        {
            if (result.Error != null) throw result.Error;
            result.Item.Save(result.Decoded!);
            state.Done++;
            state.Made++;
            return true;
        }
        catch (Exception ex)
        {
            state.Failed++;
            if (stage is "hkx" or "ba2" && IsSourceGap(ex)) state.SourceGaps++;
            if (state.FirstFailure.Length == 0) state.FirstFailure = $"{result.Item.Name}: {ex.Message}";
            logErr($"[convert_stage] {stage}: {result.Item.Name} failed: {ex.Message}");
            return false;
        }
    }

    private static void MaybeReportProgress(BatchState state, StreamingBatchOptions options, StreamingBatchHooks hooks)
    {
        if (state.Clock.ElapsedMilliseconds - state.LastReport < 30000 && (state.Made + state.Failed) % 50 != 0)
            return;
        state.LastReport = state.Clock.ElapsedMilliseconds;
        hooks.WriteProgress(state.Snapshot(options.Fingerprint, running: true));
        hooks.Log($"[convert_stage] {options.Stage}: {state.Done}/{state.Total} ({state.Failed} failed, {hooks.WorkingSetMb():N0} MB)");
    }

    private static bool ShouldTriggerMemoryRestart(BatchState state, StreamingBatchOptions options, int gcCooldownSaves, ref int savesSinceGc, StreamingBatchHooks hooks)
    {
        if (state.Made <= 0 || options.MaxMemoryMb <= 0 || savesSinceGc < gcCooldownSaves) return false;
        if (!ChildGuard.NearCeiling(hooks.WorkingSetMb(), options.MaxMemoryMb)) return false;
        hooks.CollectGc();
        savesSinceGc = 0;
        return options.AllowChunkRestart && ChildGuard.NearCeiling(hooks.WorkingSetMb(), options.MaxMemoryMb);
    }

    private static (int ExitCode, StageProgressData FinalProgress) FinishBatch(BatchState state, StreamingBatchOptions options, StreamingBatchHooks hooks)
    {
        hooks.WriteProgress(state.Snapshot(options.Fingerprint, running: false));
        hooks.Log($"[convert_stage] {options.Stage}: finished {state.Done}/{state.Total}, {state.Made} converted this run, {state.Failed} failed");
        return (ConvertStageBatchExit.ExitCode(Math.Max(0, state.Failed - state.SourceGaps), state.Done), state.Snapshot(options.Fingerprint, running: false));
    }

    private static BatchState LoadBatchState(int total, StreamingBatchOptions options, Func<StageProgressData?> readProgress)
    {
        var scope = options.Partial ? "partial" : "all";
        var previous = options.ResumeForced && options.Force ? readProgress() : null;
        if (options.ResumeForced && options.Force && !CanResumeForced(previous, total, options.Fingerprint, scope))
            throw new InvalidOperationException("forced conversion progress is unavailable or does not match this run");
        return new BatchState(total, scope, previous);
    }

    private static bool CanResumeForced(StageProgressData? previous, int total, string fingerprint, string scope) =>
        previous != null && !previous.Running && previous.Total == total
        && previous.Fingerprint == fingerprint && previous.Scope == scope
        && previous.Cursor >= 0 && previous.Cursor <= total;

    private static bool ReachedLimit(StreamingBatchOptions options, BatchState state) =>
        options.Limit > 0 && (options.Force ? state.Done : state.Made) >= options.Limit;
}
