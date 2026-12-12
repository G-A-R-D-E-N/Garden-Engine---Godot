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

internal static class RigBuildJobs
{
    internal static void RunRigBuild(string stagingDir, string dataDir, Ba2ScanIdentity animIdentity, string meshBa2, List<string> selectedActors,
        RigBuildReport report, Action<string> log, RigBuildProgress progress)
    {
        string animBa2 = animIdentity.ArchivePath;
        log("[color=#a8e6a3]Preparing background build environment...[/color]");
        if (!animIdentity.Matches(animBa2))
        {
            throw new InvalidOperationException("The animation archive changed after it was scanned; scan it again and rebuild.");
        }

        log("Scanning archives for actor assets...");
        var animScan = EditorBa2Pipeline.ScanHkx(animBa2);
        if (!animScan.Succeeded) throw new IOException($"Animation archive scan failed: {animScan.Error}");
        var meshScan = EditorBa2Pipeline.ScanMesh(meshBa2);
        if (!meshScan.Succeeded) throw new IOException($"Meshes archive scan failed: {meshScan.Error}");
        var animEntries = animScan.Entries;
        var meshEntries = meshScan.Entries;

        log($"Found {animEntries.Count} animation entries and {meshEntries.Count} mesh entries in archives.");

        using var animArchive = EditorBa2Pipeline.Open(animBa2);
        using var meshArchive = EditorBa2Pipeline.Open(meshBa2);

        var actorAnimations = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        int totalAnimsToConvert = 0;

        foreach (var actor in selectedActors)
        {
            var anims = animEntries
                .Where(e => !e.IsSkeleton && AnimLibraryNames.IsActorClip(e.RelativePath, actor))
                .Select(e => e.RelativePath)
                .ToList();

            actorAnimations[actor] = anims;
            totalAnimsToConvert += anims.Count;
        }

        progress.Show("Converting Multi-Actor Rigs", totalAnimsToConvert);
        int totalProcessed = 0;

        foreach (var actor in selectedActors)
        {
            log($"\n[color=#e6c8a3]Processing Actor: {actor.ToUpperInvariant()}[/color]...");

            string skelEntry = $"meshes/actors/{actor}/characterassets/skeleton.hkx";
            var skelMatch = animEntries.FirstOrDefault(e => e.RelativePath.Equals(skelEntry, StringComparison.OrdinalIgnoreCase));
            if (skelMatch == null)
            {
                skelMatch = animEntries.FirstOrDefault(e =>
                    e.RelativePath.Replace('\\', '/').Contains($"/actors/{actor}/", StringComparison.OrdinalIgnoreCase)
                    && e.RelativePath.EndsWith("skeleton.hkx", StringComparison.OrdinalIgnoreCase));
            }

            if (skelMatch == null)
            {
                report.Problem($"{actor}: skeleton not found, actor skipped");
                log($"[color=#ff7777]  Error: Skeleton not found for actor '{actor}', skipping.[/color]");
                totalProcessed += actorAnimations[actor].Count;
                continue;
            }

            string[] boneNames;
            byte[] skelBytes;
            EditorHkxPipeline.HkxSkeleton plainSkel;
            try
            {
                log($"  Extracting skeleton: {skelMatch.RelativePath}...");
                skelBytes = File.ReadAllBytes(animArchive.Extract(skelMatch.RelativePath, stagingDir));
                plainSkel = EditorHkxPipeline.ReadSkeleton(skelBytes);
                boneNames = plainSkel.SkeletonBoneNames;
            }
            catch (Exception ex)
            {
                report.Problem($"{actor}: skeleton could not be read: {ex.Message}");
                log($"[color=#ff7777]  Error: skeleton for '{actor}' could not be read: {ex.Message}[/color]");
                totalProcessed += actorAnimations[actor].Count;
                continue;
            }

            string? behaviorPath = ActorBehaviorEntry.Find(animEntries.Select(e => e.RelativePath), actor);
            string extractedBehavior = "";
            if (behaviorPath != null)
            {
                log($"  Extracting behavior tree: {behaviorPath}...");
                try
                {
                    extractedBehavior = animArchive.Extract(behaviorPath, stagingDir);
                }
                catch (Exception ex)
                {
                    report.Problem($"{actor}: behavior tree {behaviorPath} could not be extracted: {ex.Message}");
                    log($"[color=#ff7777]  Behavior tree extraction failed: {ex.Message}[/color]");
                }
            }
            else
            {
                report.Problem($"{actor}: no behavior.hkx in the animation archive, scene built without an animation tree");
                log($"[color=#ff7777]  No behavior.hkx found for '{actor}', its scene gets no animation tree.[/color]");
            }

            log($"  Scanning NIF meshes for '{actor}'...");
            var actorNifs = meshEntries
                .Where(e => e.Replace('\\', '/').Contains($"/actors/{actor}/", StringComparison.OrdinalIgnoreCase)
                            && e.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)
                            && !e.Contains("lod", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var extractedMeshPairs = new List<(string extractedPath, string entryPath)>();
            foreach (var nifEntry in actorNifs)
            {
                try
                {
                    extractedMeshPairs.Add((meshArchive.Extract(nifEntry, stagingDir), nifEntry));
                }
                catch (Exception ex)
                {
                    report.Problem($"{actor}: mesh {nifEntry} could not be extracted: {ex.Message}");
                    log($"[color=#ff7777]  Mesh extraction failed for {nifEntry}: {ex.Message}[/color]");
                }
            }
            log($"  Extracted {extractedMeshPairs.Count} body NIF meshes.");

            var anims = actorAnimations[actor];
            log($"  Converting {anims.Count} animations for '{actor}'...");

            int actorDone = 0;
            var conversion = HkxClipConverter.ConvertClips(anims, animIdentity, animArchive, stagingDir, skelBytes, boneNames, report, log, () =>
            {
                actorDone++;
                totalProcessed++;
                if (totalProcessed % 25 == 0 || totalProcessed == totalAnimsToConvert)
                {
                    progress.Update(totalProcessed, $"Converting '{actor}' ({actorDone}/{anims.Count})...");
                }
            });
            log($"  Animations compiled: {conversion.Converted} converted, {conversion.Reused} re-used, {conversion.Failed} failed.");

            string actorName = actor;
            MainThreadCall.Run(() => RigSceneAssembler.AssembleActorScenes(actorName, plainSkel, extractedMeshPairs, extractedBehavior, conversion.Libraries, dataDir, report, log));
        }
    }

    internal static void RunPlayerBuild(string stagingDir, string dataDir, Ba2ScanIdentity animIdentity, string meshBa2, RigBuildReport report, Action<string> log,
        RigBuildProgress progress)
    {
        string animBa2 = animIdentity.ArchivePath;
        log("[color=#a8e6a3]Preparing background build environment...[/color]");
        if (!animIdentity.Matches(animBa2))
        {
            throw new InvalidOperationException("The animation archive changed after the build started; run the build again.");
        }

        using var animArchive = EditorBa2Pipeline.Open(animBa2);
        using var meshArchive = EditorBa2Pipeline.Open(meshBa2);

        log("Extracting skeleton...");
        string skelEntry = $"{RigSceneAssembler.CharacterAssetsDir}/skeleton.hkx";
        var skelBytes = File.ReadAllBytes(animArchive.Extract(skelEntry, stagingDir));
        var plainSkel = EditorHkxPipeline.ReadSkeleton(skelBytes);
        log($"  Skeleton loaded: {plainSkel.SkeletonBoneNames.Length} bones.");

        log("Extracting male and female body and hands meshes...");
        var extractedMeshPairs = new List<(string extractedPath, string entryPath)>();
        foreach (var entry in RigSceneAssembler.PlayerGenders.SelectMany(g => new[] { g.Body, g.Hands }))
        {
            try
            {
                extractedMeshPairs.Add((meshArchive.Extract(entry, stagingDir), entry));
                log($"  Extracted mesh: {Path.GetFileName(entry)}");
            }
            catch (Exception ex)
            {
                report.Problem($"mesh {Path.GetFileName(entry)} could not be extracted: {ex.Message}");
                log($"[color=#ff7777]Mesh {Path.GetFileName(entry)} could not be extracted: {ex.Message}[/color]");
            }
        }

        log("Extracting human behavior graph...");
        string behaviorEntry = "meshes/actors/character/behaviors/MTBehavior.hkx";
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
            .Where(e => !e.IsSkeleton && e.RelativePath.Replace('\\', '/').Contains("character/animations/", StringComparison.OrdinalIgnoreCase))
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

        MainThreadCall.Run(() => RigSceneAssembler.AssembleActorScenes("character", plainSkel, extractedMeshPairs, extractedBehavior, conversion.Libraries, dataDir, report, log));
    }
}
#endif
