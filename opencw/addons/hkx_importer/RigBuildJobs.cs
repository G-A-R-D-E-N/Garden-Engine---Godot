#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Core.Hkx;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.Addons.HkxImporter;

internal sealed record RigBuildProgress(Action<string, int> Show, Action<int, string> Update);

internal sealed record RigBuildSink(RigBuildReport Report, Action<string> Log, RigBuildProgress Progress);

internal sealed record RigBuildRequest(
    string StagingDir,
    string DataDir,
    Ba2ScanIdentity AnimIdentity,
    List<string> MeshBa2s,
    List<string> SelectedActors,
    RigBuildSink Sink);

internal static class RigBuildJobs
{
    private sealed class ActorBuildContext
    {
        public required RigBuildRequest Request { get; init; }
        public required IReadOnlyList<EditorHkxEntry> AnimEntries { get; init; }
        public required EditorBa2Archive AnimArchive { get; init; }
        public required List<EditorBa2Scan<string>> MeshScans { get; init; }
        public required List<EditorBa2Archive> MeshArchives { get; init; }
        public required int TotalAnimsToConvert { get; init; }
        public int TotalProcessed { get; set; }
    }

    internal static void RunRigBuild(RigBuildRequest request)
    {
        var log = request.Sink.Log;
        string animBa2 = request.AnimIdentity.ArchivePath;
        log("[color=#a8e6a3]Preparing background build environment...[/color]");
        if (!request.AnimIdentity.Matches(animBa2))
            throw new InvalidOperationException("The animation archive changed after it was scanned; scan it again and rebuild.");

        var (animEntries, meshScans) = ScanArchives(animBa2, request.MeshBa2s, log);
        using var animArchive = EditorBa2Pipeline.Open(animBa2);
        var meshArchives = OpenMeshArchives(request.MeshBa2s);
        try
        {
            var (actorAnimations, totalAnimsToConvert) = CollectActorAnimations(request.SelectedActors, animEntries);
            request.Sink.Progress.Show("Converting Multi-Actor Rigs", totalAnimsToConvert);
            var ctx = new ActorBuildContext
            {
                Request = request,
                AnimEntries = animEntries,
                AnimArchive = animArchive,
                MeshScans = meshScans,
                MeshArchives = meshArchives,
                TotalAnimsToConvert = totalAnimsToConvert,
            };
            foreach (var actor in request.SelectedActors)
                BuildActorRig(ctx, actor, actorAnimations[actor]);
        }
        finally
        {
            foreach (var meshArchive in meshArchives) meshArchive.Dispose();
        }
    }

    private static (IReadOnlyList<EditorHkxEntry> AnimEntries, List<EditorBa2Scan<string>> MeshScans) ScanArchives(
        string animBa2, List<string> meshBa2s, Action<string> log)
    {
        log("Scanning archives for actor assets...");
        var animScan = EditorBa2Pipeline.ScanHkx(animBa2);
        if (!animScan.Succeeded) throw new IOException($"Animation archive scan failed: {animScan.Error}");
        var meshScans = new List<EditorBa2Scan<string>>(meshBa2s.Count);
        int meshEntryCount = 0;
        foreach (var meshBa2 in meshBa2s)
        {
            var meshScan = EditorBa2Pipeline.ScanMesh(meshBa2);
            if (!meshScan.Succeeded) throw new IOException($"Meshes archive scan failed: {meshScan.Error}");
            meshScans.Add(meshScan);
            meshEntryCount += meshScan.Entries.Count;
        }
        log($"Found {animScan.Entries.Count} animation entries and {meshEntryCount} mesh entries in archives.");
        return (animScan.Entries, meshScans);
    }

    private static List<EditorBa2Archive> OpenMeshArchives(List<string> meshBa2s)
    {
        var meshArchives = new List<EditorBa2Archive>(meshBa2s.Count);
        try
        {
            foreach (var meshBa2 in meshBa2s)
                meshArchives.Add(EditorBa2Pipeline.Open(meshBa2));
            return meshArchives;
        }
        catch
        {
            foreach (var meshArchive in meshArchives) meshArchive.Dispose();
            throw;
        }
    }

    private static (Dictionary<string, List<string>> ActorAnimations, int Total) CollectActorAnimations(
        List<string> selectedActors, IReadOnlyList<EditorHkxEntry> animEntries)
    {
        var actorAnimations = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        int total = 0;
        foreach (var actor in selectedActors)
        {
            var anims = animEntries
                .Where(e => !e.IsSkeleton && AnimLibraryNames.IsActorClip(e.RelativePath, actor))
                .Select(e => e.RelativePath)
                .ToList();
            actorAnimations[actor] = anims;
            total += anims.Count;
        }
        return (actorAnimations, total);
    }

    private static void BuildActorRig(ActorBuildContext ctx, string actor, List<string> anims)
    {
        var req = ctx.Request;
        var sink = req.Sink;
        sink.Log($"\n[color=#e6c8a3]Processing Actor: {actor.ToUpperInvariant()}[/color]...");

        if (!TryExtractActorSkeleton(ctx, actor, out var skelBytes, out var plainSkel))
        {
            ctx.TotalProcessed += anims.Count;
            return;
        }

        string extractedBehavior = ExtractActorBehavior(ctx, actor);
        var extractedMeshPairs = ExtractActorMeshes(ctx, actor);
        sink.Log($"  Converting {anims.Count} animations for '{actor}'...");

        int actorDone = 0;
        var conversion = HkxClipConverter.ConvertClips(anims, req.AnimIdentity, ctx.AnimArchive, req.StagingDir, skelBytes, plainSkel.SkeletonBoneNames, sink.Report, sink.Log, () =>
        {
            actorDone++;
            ctx.TotalProcessed++;
            if (ctx.TotalProcessed % 25 == 0 || ctx.TotalProcessed == ctx.TotalAnimsToConvert)
                sink.Progress.Update(ctx.TotalProcessed, $"Converting '{actor}' ({actorDone}/{anims.Count})...");
        });
        sink.Log($"  Animations compiled: {conversion.Converted} converted, {conversion.Reused} re-used, {conversion.Failed} failed.");
        MainThreadCall.Run(() => RigSceneAssembler.AssembleActorScenes(actor, plainSkel, extractedMeshPairs, extractedBehavior, conversion.Libraries, req.DataDir, sink.Report, sink.Log));
    }

    private static bool TryExtractActorSkeleton(ActorBuildContext ctx, string actor, out byte[] skelBytes, out EditorHkxPipeline.HkxSkeleton plainSkel)
    {
        skelBytes = Array.Empty<byte>();
        plainSkel = default!;
        var sink = ctx.Request.Sink;
        string skelEntry = $"meshes/actors/{actor}/characterassets/skeleton.hkx";
        var skelMatch = ctx.AnimEntries.FirstOrDefault(e => e.RelativePath.Equals(skelEntry, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(skelMatch.RelativePath))
        {
            skelMatch = ctx.AnimEntries.FirstOrDefault(e =>
                e.RelativePath.Replace('\\', '/').Contains($"/actors/{actor}/", StringComparison.OrdinalIgnoreCase)
                && e.RelativePath.EndsWith("skeleton.hkx", StringComparison.OrdinalIgnoreCase));
        }
        if (string.IsNullOrEmpty(skelMatch.RelativePath))
        {
            sink.Report.Problem($"{actor}: skeleton not found, actor skipped");
            sink.Log($"[color=#ff7777]  Error: Skeleton not found for actor '{actor}', skipping.[/color]");
            return false;
        }
        try
        {
            sink.Log($"  Extracting skeleton: {skelMatch.RelativePath}...");
            skelBytes = File.ReadAllBytes(ctx.AnimArchive.Extract(skelMatch.RelativePath, ctx.Request.StagingDir));
            plainSkel = EditorHkxPipeline.ReadSkeleton(skelBytes);
            return true;
        }
        catch (Exception ex)
        {
            sink.Report.Problem($"{actor}: skeleton could not be read: {ex.Message}");
            sink.Log($"[color=#ff7777]  Error: skeleton for '{actor}' could not be read: {ex.Message}[/color]");
            return false;
        }
    }

    private static string ExtractActorBehavior(ActorBuildContext ctx, string actor)
    {
        var sink = ctx.Request.Sink;
        string? behaviorPath = ActorBehaviorEntry.Find(ctx.AnimEntries.Select(e => e.RelativePath), actor);
        if (behaviorPath == null)
        {
            sink.Report.Problem($"{actor}: no behavior.hkx in the animation archive, scene built without an animation tree");
            sink.Log($"[color=#ff7777]  No behavior.hkx found for '{actor}', its scene gets no animation tree.[/color]");
            return "";
        }
        sink.Log($"  Extracting behavior tree: {behaviorPath}...");
        try
        {
            return ctx.AnimArchive.Extract(behaviorPath, ctx.Request.StagingDir);
        }
        catch (Exception ex)
        {
            sink.Report.Problem($"{actor}: behavior tree {behaviorPath} could not be extracted: {ex.Message}");
            sink.Log($"[color=#ff7777]  Behavior tree extraction failed: {ex.Message}[/color]");
            return "";
        }
    }

    private static List<(string extractedPath, string entryPath)> ExtractActorMeshes(ActorBuildContext ctx, string actor)
    {
        var sink = ctx.Request.Sink;
        sink.Log($"  Scanning NIF meshes for '{actor}'...");
        var extractedMeshPairs = new List<(string extractedPath, string entryPath)>();
        var extractedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int meshIndex = 0; meshIndex < ctx.MeshArchives.Count; meshIndex++)
        {
            var actorNifs = ctx.MeshScans[meshIndex].Entries
                .Where(e => e.Replace('\\', '/').Contains($"/actors/{actor}/", StringComparison.OrdinalIgnoreCase)
                            && e.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)
                            && !e.Contains("lod", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var nifEntry in actorNifs)
            {
                if (!extractedPaths.Add(nifEntry.Replace('\\', '/'))) continue;
                try
                {
                    extractedMeshPairs.Add((ctx.MeshArchives[meshIndex].Extract(nifEntry, ctx.Request.StagingDir), nifEntry));
                }
                catch (Exception ex)
                {
                    sink.Report.Problem($"{actor}: mesh {nifEntry} could not be extracted: {ex.Message}");
                    sink.Log($"[color=#ff7777]  Mesh extraction failed for {nifEntry}: {ex.Message}[/color]");
                }
            }
        }
        sink.Log($"  Extracted {extractedMeshPairs.Count} body NIF meshes.");
        return extractedMeshPairs;
    }

    internal static void RunPlayerBuild(string stagingDir, string dataDir, Ba2ScanIdentity animIdentity, List<string> meshBa2s, RigBuildReport report, Action<string> log,
        RigBuildProgress progress)
    {
        string animBa2 = animIdentity.ArchivePath;
        log("[color=#a8e6a3]Preparing background build environment...[/color]");
        if (!animIdentity.Matches(animBa2))
        {
            throw new InvalidOperationException("The animation archive changed after the build started; run the build again.");
        }

        using var animArchive = EditorBa2Pipeline.Open(animBa2);
        var meshArchives = new List<EditorBa2Archive>();
        try
        {
            foreach (var meshBa2 in meshBa2s)
                meshArchives.Add(EditorBa2Pipeline.Open(meshBa2));
        }
        catch
        {
            foreach (var meshArchive in meshArchives) meshArchive.Dispose();
            throw;
        }
        try
        {

        log("Extracting skeleton...");
        string skelEntry = $"{RigSceneAssembler.CharacterAssetsDir}/skeleton.hkx";
        string playerActor = ActorEntryRouting.ActorOf(skelEntry) ?? throw new InvalidOperationException($"Player actor could not be routed from skeleton entry '{skelEntry}'");
        var skelBytes = File.ReadAllBytes(animArchive.Extract(skelEntry, stagingDir));
        var plainSkel = EditorHkxPipeline.ReadSkeleton(skelBytes);
        log($"  Skeleton loaded: {plainSkel.SkeletonBoneNames.Length} bones.");

        log("Extracting male and female body and hands meshes...");
        var extractedMeshPairs = new List<(string extractedPath, string entryPath)>();
        foreach (var entry in RigSceneAssembler.PlayerGenders.SelectMany(g => new[] { g.Body, g.Hands }))
        {
            bool extracted = false;
            Exception? lastError = null;
            foreach (var meshArchive in meshArchives)
            {
                try
                {
                    extractedMeshPairs.Add((meshArchive.Extract(entry, stagingDir), entry));
                    log($"  Extracted mesh: {Path.GetFileName(entry)}");
                    extracted = true;
                    lastError = null;
                    break;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }
            if (!extracted)
            {
                var message = lastError?.Message ?? "no mesh archive was searched";
                report.Problem($"mesh {Path.GetFileName(entry)} could not be extracted: {message}");
                log($"[color=#ff7777]Mesh {Path.GetFileName(entry)} could not be extracted: {message}[/color]");
            }
        }

        log("Extracting human behavior graph...");
        string behaviorEntry = $"meshes/actors/{playerActor}/behaviors/MTBehavior.hkx";
        string extractedBehavior = "";
        try
        {
            extractedBehavior = animArchive.Extract(behaviorEntry, stagingDir);
        }
        catch (Exception ex)
        {
            report.Problem($"MTBehavior.hkx could not be extracted, behavior integration skipped: {ex.Message}");
            log($"[color=#ff7777]MTBehavior.hkx could not be extracted, behavior integration skipped: {ex.Message}[/color]");
        }

        log("Scanning BA2 for all character animations...");
        var scan = EditorBa2Pipeline.ScanHkx(animBa2);
        if (!scan.Succeeded) throw new IOException($"Animation archive scan failed: {scan.Error}");
        var animEntriesList = scan.Entries
            .Where(e => !e.IsSkeleton && AnimLibraryNames.IsActorClip(e.RelativePath, playerActor))
            .Select(e => e.RelativePath)
            .ToList();
        log($"  Found {animEntriesList.Count} character animations in BA2.");

        progress.Show("Converting Animations", animEntriesList.Count);

        log("Converting animations (re-using clips whose stamp still matches)...");
        int processed = 0;
        var conversion = HkxClipConverter.ConvertClips(animEntriesList, animIdentity, animArchive, stagingDir, skelBytes, plainSkel.SkeletonBoneNames, report, log, () =>
        {
            processed++;
            if (processed % 50 == 0 || processed == animEntriesList.Count)
            {
                progress.Update(processed, $"Processed {processed}/{animEntriesList.Count} animations...");
            }
        });
        log($"  Animation conversion complete: {conversion.Converted} converted, {conversion.Reused} reused from cache, {conversion.Failed} failed.");

        MainThreadCall.Run(() => RigSceneAssembler.AssembleActorScenes(playerActor, plainSkel, extractedMeshPairs, extractedBehavior, conversion.Libraries, dataDir, report, log));
        }
        finally
        {
            foreach (var meshArchive in meshArchives) meshArchive.Dispose();
        }
    }
}
#endif
