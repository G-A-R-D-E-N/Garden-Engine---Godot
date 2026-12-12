using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using Radicle.Interop;

namespace OpenCommonwealth;

public partial class ConvertStageMain : Node
{
    internal sealed record Args(string Stage, string Out, string? Mo2, string? Profile, string? Data, int Limit, bool Force, string? Ba2, string? Filter);

    private sealed record ClipWorkItem(string Name, Func<bool> Done, Func<object> Decode, Action<object> Save);

    public override void _Ready()
    {
        base._Ready();
        int exitCode;
        try { exitCode = Run(OS.GetCmdlineUserArgs()); }
        catch (Exception ex) { GD.PrintErr($"[convert_stage] unhandled: {ex}"); exitCode = 1; }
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
                case "--limit": if (int.TryParse(Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) limit = l; break;
                case "--force": force = true; break;
            }
        }
        return new Args(stage, output, mo2, profile, data, limit, force, ba2, filter);
    }

    private static int Run(string[] raw)
    {
        var a = ParseArgs(raw);
        if (a.Stage is not ("hkx" or "ba2")) { GD.PrintErr($"[convert_stage] --stage takes hkx or ba2 (got '{a.Stage}' from: {string.Join(' ', raw)})."); return 1; }
        ChildGuard.Start(raw);
        var guard = ChildGuard.Parse(raw);
        var outDir = ProjectSettings.GlobalizePath(string.IsNullOrWhiteSpace(a.Out) ? AssetCachePaths.Root : a.Out);
        ProjectSettings.SetSetting("garden/assets/cache_root", outDir);

        var source = a.Stage == "ba2" && !string.IsNullOrWhiteSpace(a.Ba2) ? null : GameDataSource.Require(a.Mo2, a.Profile, a.Data, ToolPaths.Fallout4Root);
        var fingerprint = ConvertFingerprint.Records(source) ?? "";
        (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) assets = source is null ? ([], null, null, Fo4VfsConfig.Default) : AssetRoots(source);
        if (assets.Failure is { } failure)
        {
            GD.PrintErr($"[convert_stage] {a.Stage}: {failure}");
            return 1;
        }
        var (entries, read, dispose) = OpenInput(a, source, assets);
        using var _ = dispose;
        bool partial = a.Limit > 0 || !string.IsNullOrEmpty(a.Filter) || (a.Stage == "ba2" && !string.IsNullOrEmpty(a.Ba2));
        var work = ClipWork(a, outDir, entries, read);
        GD.Print($"[convert_stage] {a.Stage}: {work.Count} outputs planned under {outDir}");
        return Batch(a.Stage, outDir, work, partial, a.Limit, a.Force, raw.Contains("--resume-forced"), guard, fingerprint);
    }

    private static (List<string> Entries, Func<string, byte[]?> Read, IDisposable Dispose) OpenInput(Args a, GameDataSource? src,
        (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) assets)
    {
        if (src is null)
        {
            var archive = AssetResolver.OpenRoots(Array.Empty<string>(), new[] { a.Ba2! });
            var entries = archive.List().Select(e => Norm(e.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return (entries, p => archive.Read(p.Replace('/', '\\')), archive);
        }
        var resolver = AssetResolver.OpenRoots(assets.Roots, assets.Archives ?? []);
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
        var config = GameLoader.ActiveVfsConfig();
        try { return (roots, GameLoader.ArchiveOrder(dataRoots, plugins.loadOrder, config), null, config); }
        catch (Exception ex)
        {
            DebugLog.Exception("ConvertStageMain.AssetRoots", ex);
            return (roots, null, $"archive order of {dataRoots.Count} data roots (first {dataRoots[0]}): {ex.Message}", config);
        }
    }

    private static string Norm(string p) => p.Replace('\\', '/').Trim('/').ToLowerInvariant();

    private static bool IsClip(string e) =>
        e.EndsWith(".hkx", StringComparison.Ordinal) && !e.EndsWith("/skeleton.hkx", StringComparison.Ordinal)
        && !e.EndsWith("behavior.hkx", StringComparison.Ordinal) && !e.Contains("/behaviors/", StringComparison.Ordinal);

    private static string? ActorOf(string e)
    {
        const string prefix = "meshes/actors/";
        if (!e.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var slash = e.IndexOf('/', prefix.Length);
        return slash < 0 ? null : e[prefix.Length..slash];
    }

    private static List<ClipWorkItem> ClipWork(Args a, string outDir, List<string> entries, Func<string, byte[]?> read)
    {
        bool owned(string e) => !string.IsNullOrEmpty(a.Ba2) || ((ActorOf(e) == "character") == (a.Stage == "hkx"));
        var hkx = entries.Where(e => e.EndsWith(".hkx", StringComparison.Ordinal) && owned(e))
            .Where(e => string.IsNullOrEmpty(a.Filter) || e.Contains(a.Filter, StringComparison.OrdinalIgnoreCase)).ToList();
        var allSkeletons = entries.Where(e => e.EndsWith("/skeleton.hkx", StringComparison.Ordinal))
            .Select(e => new Ba2ExtractorService.Ba2HkxEntry { RelativePath = e, IsSkeleton = true }).ToList();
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
                return (bytes, RadicleHkxPlain.Skeleton(bytes));
            })).Value;

        string Dest(string res) => Path.Combine(outDir, CachePathCase.Spell(outDir, res).Replace('/', Path.DirectorySeparatorChar));
        var work = new List<ClipWorkItem>();
        foreach (var entry in hkx.Where(e => e.EndsWith("/skeleton.hkx", StringComparison.Ordinal)))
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
        foreach (var entry in hkx.Where(IsClip))
        {
            var candidates = Ba2ExtractorService.SkeletonCandidatesInBa2(entry, allSkeletons);
            var dest = Dest(Path.ChangeExtension(entry, ".res"));
            work.Add(new ClipWorkItem(Path.GetRelativePath(outDir, dest), () => File.Exists(dest),
                () =>
                {
                    var clip = ReadLocked(entry) ?? throw new FileNotFoundException(entry);
                    var skeletonEntry = candidates.Count < 2 ? candidates.FirstOrDefault() : RadicleHkxPlain.PickSkeleton(candidates, clip, c => Skeleton(c).File);
                    if (skeletonEntry == null) throw new InvalidDataException($"no skeleton for {entry}");
                    var (file, plain) = Skeleton(skeletonEntry);
                    return (RadicleHkxPlain.Clip(file, clip, false), plain.BoneNames);
                },
                decoded =>
                {
                    var (plainClip, boneNames) = ((PlainClip, string[]))decoded;
                    using var anim = PlainRigBuilder.Clip(plainClip, boneNames);
                    SaveResource(anim, dest);
                }));
        }
        return work.OrderBy(w => w.Name, StringComparer.Ordinal).ToList();
    }

    private static void SaveResource(Resource res, string abs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        ProcessTemp.WriteThenMove(abs, temp =>
        {
            var err = ResourceSaver.Save(res, temp, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok) throw new IOException($"save {abs}: {err}");
        });
    }

    private static int Batch(string key, string outDir, List<ClipWorkItem> work, bool partial, int limit, bool force, bool resumeForced, ChildGuardOptions guard, string fingerprint)
    {
        long total = work.Count, failed = 0, made = 0, done = 0;
        var scope = partial ? "partial" : "all";
        var previous = resumeForced && force ? StageProgress.Read(outDir, key) : null;
        if (resumeForced && (previous == null || previous.Running || previous.Total != total || previous.Fingerprint != fingerprint || previous.Scope != scope || previous.Cursor < 0 || previous.Cursor > total))
            throw new InvalidOperationException("forced conversion progress is unavailable or does not match this run");
        long cursor = previous?.Cursor ?? 0;
        done = previous?.Done ?? 0;
        failed = previous?.Failed ?? 0;
        var clock = Stopwatch.StartNew();
        long lastReport = 0;
        var firstFailure = previous?.Note ?? "";
        void Report(bool running) => StageProgress.Write(outDir, key, new StageProgressData(done, total, failed, running, scope, firstFailure, fingerprint, cursor));
        Report(true);
        int workers = Math.Clamp(System.Environment.ProcessorCount, 2, 8);
        int batchSize = workers * 4;
        var batch = new List<ClipWorkItem>(batchSize);
        int idx = (int)cursor;
        while (idx < work.Count)
        {
            if (limit > 0 && (force ? done : made) >= limit) break;
            if (made > 0 && ChildGuard.NearCeiling(ChildGuard.WorkingSetMb(), guard.MaxMemoryMb))
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                if (ChildGuard.NearCeiling(ChildGuard.WorkingSetMb(), guard.MaxMemoryMb))
                {
                    Report(false);
                    GD.Print($"[convert_stage] {key}: {done}/{total}; restarting to release memory ({ChildGuard.WorkingSetMb():N0} MB)");
                    return ChildExit.ChunkDone;
                }
            }
            batch.Clear();
            while (idx < work.Count && batch.Count < batchSize)
            {
                if (limit > 0 && (force ? done + batch.Count : made + batch.Count) >= limit) break;
                var w = work[idx++];
                if (!force && w.Done()) { done++; cursor++; continue; }
                batch.Add(w);
            }
            if (batch.Count == 0) break;
            var decoded = new object?[batch.Count];
            var errors = new Exception?[batch.Count];
            Parallel.For(0, batch.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
            {
                try { decoded[i] = batch[i].Decode(); }
                catch (Exception ex) { errors[i] = ex; }
            });
            for (int i = 0; i < batch.Count; i++)
            {
                var w = batch[i];
                try
                {
                    if (errors[i] != null) throw errors[i]!;
                    w.Save(decoded[i]!);
                    done++;
                    made++;
                }
                catch (Exception ex)
                {
                    failed++;
                    if (firstFailure.Length == 0) firstFailure = $"{w.Name}: {ex.Message}";
                    GD.PrintErr($"[convert_stage] {key}: {w.Name} failed: {ex.Message}");
                }
                cursor++;
                if (clock.ElapsedMilliseconds - lastReport >= 30000 || (made + failed) % 50 == 0)
                {
                    lastReport = clock.ElapsedMilliseconds;
                    Report(true);
                    GD.Print($"[convert_stage] {key}: {done}/{total} ({failed} failed, {ChildGuard.WorkingSetMb():N0} MB)");
                }
            }
        }
        Report(false);
        GD.Print($"[convert_stage] {key}: finished {done}/{total}, {made} converted this run, {failed} failed");
        return ConvertStageBatchExit.ExitCode(failed, done);
    }
}
