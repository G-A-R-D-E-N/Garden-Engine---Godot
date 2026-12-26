using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials.OpenPbr;

namespace OpenCommonwealth;

internal static class NativeClipFiles
{
    internal readonly record struct ClipFile(string AbsPath, PlainClip Plain, string[] BoneNames);

    internal static long EstimateBytes(PlainClip clip) => ConvertStageAnimPackV1.EstimateClipBytes(clip);

    internal static long BatchBudgetBytes => ConvertStageAnimPackV1.MaxV1EstimatedBytes;

    internal static string?[] Save(IReadOnlyList<ClipFile> clips)
    {
        if (!GardenAnimLooseCacheBridge.SupportsCompileAnimationClips())
            throw new NotSupportedException(
                "GardenTextureBaker.compile_animation_clips_v1 is not available in this Godot binary. " +
                "Update the Godot engine to a build containing it (the C# PlainRigBuilder.Clip save path has been removed).");
        var errors = new string?[clips.Count];
        var entries = new List<AnimGpakBatchEntry>(clips.Count);
        var slots = new List<int>(clips.Count);
        for (int i = 0; i < clips.Count; i++)
        {
            var clip = clips[i];
            if (ConvertStageAnimPackV1.TryBuildAnimGpakClipEntry(clip.AbsPath, clip.Plain, clip.BoneNames, out var entry, out var error, out _, allowEmptyTracks: true))
            {
                entries.Add(entry);
                slots.Add(i);
            }
            else
            {
                errors[i] = error;
            }
        }

        var results = GardenAnimLooseCacheBridge.CompileAnimationClips(entries, compressResource: true);
        if (results.Length != entries.Count)
            throw new InvalidDataException($"The native clip compiler returned {results.Length} results for {entries.Count} clips.");
        for (int j = 0; j < results.Length; j++)
        {
            int slot = slots[j];
            if (!results[j].Ok || results[j].Bytes.Length == 0)
            {
                errors[slot] = results[j].Error.Length > 0 ? results[j].Error : "the native clip compiler returned no bytes";
                continue;
            }
            try
            {
                string abs = clips[slot].AbsPath;
                Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                ProcessTemp.WriteThenMove(abs, temp => File.WriteAllBytes(temp, results[j].Bytes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors[slot] = $"save {clips[slot].AbsPath}: {ex.Message}";
            }
        }
        return errors;
    }

    internal static void SaveOne(string absPath, PlainClip clip, string[] boneNames)
    {
        if (Save([new ClipFile(absPath, clip, boneNames)])[0] is { } error)
            throw new IOException(error);
    }
}
