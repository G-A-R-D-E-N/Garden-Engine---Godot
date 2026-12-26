#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Core.Hkx;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.Addons.HkxImporter;

internal static class HkxClipConverter
{
    private const string AnimStampMeta = "hkx_stamp";

    internal sealed record ClipSource(IReadOnlyList<string> Entries, Ba2ScanIdentity Identity, EditorBa2Archive Archive);
    internal sealed record ClipSkeleton(byte[] Bytes, string[] BoneNames);
    internal sealed record ClipConversion(Dictionary<string, AnimationLibrary> Libraries, int Converted, int Reused, int Failed);

    private static Godot.Animation LoadOrConvertClip(string animResPath, string stamp, byte[] clipBytes,
        byte[] skelBytes, string[] boneNames, out bool reused)
    {
        reused = false;
        if (ResourceLoader.Exists(animResPath))
        {
            try
            {
                var cached = ResourceLoader.Load<Godot.Animation>(animResPath);
                if (cached != null)
                {
                    if (cached.GetMeta(AnimStampMeta, "").AsString() == stamp)
                    {
                        reused = true;
                        return cached;
                    }
                    cached.Dispose();
                }
            }
            catch (Exception)
            {
            }
        }
        using var anim = EditorHkxPipeline.BuildClip(EditorHkxPipeline.ReadClip(skelBytes, clipBytes), boneNames);
        anim.SetMeta(AnimStampMeta, stamp);
        EditorHkxPipeline.SaveResource(anim, animResPath);
        return ResourceLoader.Load<Godot.Animation>(animResPath, "", ResourceLoader.CacheMode.Replace)
            ?? throw new IOException($"Saved {animResPath} but could not load it back");
    }

    internal static ClipConversion ConvertClips(ClipSource source, ClipSkeleton skeleton, RigBuildReport report, Action<string> log, Action onClipDone)
    {
        var (animEntries, identity, archive) = source;
        var (skelBytes, boneNames) = skeleton;
        var libraries = new Dictionary<string, AnimationLibrary>(StringComparer.OrdinalIgnoreCase);
        var libNames = new AnimLibraryNames();
        string skeletonKey = AnimationCacheStamp.SkeletonKey(skelBytes);
        int converted = 0;
        int reusedCount = 0;
        int failed = 0;
        foreach (string animEntry in animEntries)
        {
            try
            {
                string libName = libNames.For(animEntry);
                if (!libraries.TryGetValue(libName, out var animLib))
                {
                    animLib = new AnimationLibrary();
                    libraries[libName] = animLib;
                }
                string animResPath = EditorAssetCache.Resolve("clipcache/" + Path.ChangeExtension(animEntry, "res").Replace('\\', '/'));
                string animName = Path.GetFileNameWithoutExtension(animEntry);
                var clipBytes = archive.ReadBytes(animEntry);
                string stamp = AnimationCacheStamp.For(identity, animEntry, skeletonKey, clipBytes);
                var clip = LoadOrConvertClip(animResPath, stamp, clipBytes, skelBytes, boneNames, out bool reused);
                Error addError = animLib.AddAnimation(animName, clip);
                if (addError != Error.Ok)
                {
                    failed++;
                    report.Problem($"{animEntry}: library '{libName}' refused the clip ({addError})");
                    log($"  [color=#ff6b6b]FAILED {animEntry}: library '{libName}' refused the clip ({addError})[/color]");
                }
                else if (reused)
                {
                    reusedCount++;
                }
                else
                {
                    converted++;
                }
            }
            catch (Exception ex)
            {
                failed++;
                report.Problem($"{animEntry}: {ex.Message}");
                log($"  [color=#ff6b6b]FAILED {animEntry}: {ex.Message}[/color]");
            }
            onClipDone();
        }
        return new ClipConversion(libraries, converted, reusedCount, failed);
    }
}
#endif
