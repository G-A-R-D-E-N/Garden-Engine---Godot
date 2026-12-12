#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.Addons.HkxImporter;

internal sealed record Ba2ImportJob(string Archive, List<string> Entries, List<EditorHkxEntry> ArchiveEntries,
    string TargetRes, string TargetAbs, bool SaveSkeleton, bool PreserveDirs, bool ExportLibrary);

internal static class Ba2AnimationImport
{
    private sealed class FlatOutputInventory(IReadOnlyDictionary<string, string> owners, string targetRes, string targetAbs) : IFlatOutputInventory
    {
        public string? RecordedOwner(string destination) => owners.GetValueOrDefault(destination);
        public bool DestinationExists(string destination) => File.Exists(FlatOutputNames.UnderAbsolute(targetRes, targetAbs, destination));
    }

    internal static void Run(Ba2ImportJob job, Action<string> log)
    {
        string? stagingDir = null;
        try
        {
            stagingDir = StagingDirectory.Create("FO4HkxStage_");
            using var archive = EditorBa2Pipeline.Open(job.Archive);

            var skelCache  = new Dictionary<string, (byte[] Bytes, string[] Bones, EditorHkxPipeline.HkxSkeleton Plain)>(StringComparer.OrdinalIgnoreCase);
            var savedSkeletons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string ownersPath = Path.Combine(job.TargetAbs, ".flatowners");
            var recordedOwners = FlatOwnerLedger.Load(ownersPath);
            var flatNames  = new FlatOutputNames(new FlatOutputInventory(recordedOwners, job.TargetRes, job.TargetAbs));
            int saved = 0;
            int failed = 0;

            foreach (string animEntry in job.Entries)
            {
                log($"\n[color=#e6c8a3]{animEntry}[/color]");
                try
                {
                    string extractedAnim = archive.Extract(animEntry, stagingDir);

                    var candidates = EditorBa2Pipeline.SkeletonCandidates(animEntry, job.ArchiveEntries);
                    string? skelEntry = candidates.Count < 2 ? candidates.FirstOrDefault()
                        : EditorHkxPipeline.PickSkeleton(candidates, File.ReadAllBytes(extractedAnim),
                            c => skelCache.TryGetValue(c, out var cached) ? cached.Bytes : File.ReadAllBytes(archive.Extract(c, stagingDir)));
                    if (skelEntry == null) throw new InvalidOperationException("No matching skeleton.hkx was found in the archive for this animation.");

                    if (!skelCache.TryGetValue(skelEntry, out var skel))
                    {
                        string extractedSkel = archive.Extract(skelEntry, stagingDir);

                        var skelBytes = File.ReadAllBytes(extractedSkel);
                        var plainSkel = EditorHkxPipeline.ReadSkeleton(skelBytes);
                        skel = (skelBytes, plainSkel.SkeletonBoneNames, plainSkel);
                        skelCache[skelEntry] = skel;
                    }
                    if (job.SaveSkeleton && !savedSkeletons.Contains(skelEntry))
                    {
                        string skelDst = job.PreserveDirs
                            ? MainThreadCall.Run(() => EditorHkxPipeline.PreserveFallout4Path(skelEntry, job.TargetRes, ".tscn"))
                            : flatNames.Claim($"{job.TargetRes}/skeletons/{Path.GetFileNameWithoutExtension(skelEntry)}.tscn".Replace('\\', '/'), skelEntry);
                        skelDst = skelDst.Replace('\\', '/');
                        MainThreadCall.Run(() =>
                        {
                            EditorHkxPipeline.SaveSkeletonScene(skel.Plain, skelDst);
                            if (!ResourceLoader.Exists(skelDst))
                                throw new IOException($"Skeleton scene was not written to {skelDst}");
                        });
                        savedSkeletons.Add(skelEntry);
                        log($"  Skeleton saved: [color=#a8e6a3]{skelDst}[/color]");
                    }

                    var plainClip = EditorHkxPipeline.ReadClip(skel.Bytes, File.ReadAllBytes(extractedAnim));
                    var animData = MainThreadCall.Run(() => EditorHkxPipeline.BuildClip(plainClip, skel.Bones));
                    log($"  {plainClip.KeyCount} keys over {plainClip.ClipSeconds:0.###}s, {plainClip.TrackCount} bone tracks, {plainClip.EventCount} events");

                    string ext = job.ExportLibrary ? ".res" : ".anim";
                    string animDst = job.PreserveDirs
                        ? MainThreadCall.Run(() => EditorHkxPipeline.PreserveFallout4Path(animEntry, job.TargetRes, ext))
                        : flatNames.Claim($"{job.TargetRes}/animations/{Path.GetFileNameWithoutExtension(animEntry)}{ext}".Replace('\\', '/'), animEntry);
                    animDst = animDst.Replace('\\', '/');

                    var libraryName = Path.GetFileNameWithoutExtension(animEntry);
                    string savedAnimPath = MainThreadCall.Run(() =>
                    {
                        string written = job.ExportLibrary
                            ? EditorHkxPipeline.SaveLibrary(animData, libraryName, animDst)
                            : EditorHkxPipeline.SaveResource(animData, animDst);
                        if (!ResourceLoader.Exists(written))
                            throw new IOException($"Animation was not written to {written}");
                        return written;
                    });

                    saved++;
                    log($"  [color=#a8e6a3]Saved: {savedAnimPath}[/color]");
                }
                catch (Exception ex)
                {
                    failed++;
                    log($"  [color=#ff7777]Failed: {ex.Message}[/color]");
                }
            }

            if (flatNames.Owners.Count > 0)
            {
                try { FlatOwnerLedger.Save(ownersPath, flatNames.Owners); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log($"[color=#ffcc66]Warning: could not record which archive entry owns each flat output ({ex.Message}); a later import may overwrite them.[/color]");
                }
            }
            log(failed == 0
                ? $"[color=#a8e6a3]\nAll done: {saved} saved.[/color]"
                : $"[color=#ff7777]\nFinished with problems: {saved} saved, {failed} failed.[/color]");
        }
        catch (Exception ex)
        {
            log($"[color=#ff7777]Batch import failed: {ex.Message}[/color]");
        }
        finally
        {
            if (stagingDir != null)
            {
                string? cleanupError = StagingDirectory.TryDelete(stagingDir);
                if (cleanupError != null) log($"[color=#ffcc66]Warning: could not remove temporary files in {stagingDir}: {cleanupError}[/color]");
            }
        }
    }
}
#endif
