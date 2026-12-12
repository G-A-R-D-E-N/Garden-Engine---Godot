using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Cloth;

internal static class RadicleClothAnimation
{
    internal static HashSet<string> ReadAnimatedBones(RecordClothAssetSource assets, NpcVisual visual, ClothSkeletonData skeleton)
    {
        var animated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AnimatedClipBytes(assets, visual) is not { } clip) return animated;
        try { CollectAnimatedTracks(clip.SkeletonBytes, clip.ClipBytes, skeleton, animated); }
        catch (Exception e) when (RadicleClothHairLog.IsRadicleFailure(e)) { RadicleClothHairLog.LogLoadFailure("animated bones", e); }
        return animated;
    }

    private static (byte[] SkeletonBytes, byte[] ClipBytes)? AnimatedClipBytes(RecordClothAssetSource assets, NpcVisual visual)
    {
        if (visual.IdleClipEntry is not { Length: > 0 } clipEntry) return null;
        if (visual.SkeletonHkxEntry is not { Length: > 0 } skeletonEntry) return null;
        if (assets.Read(skeletonEntry) is not { Length: > 0 } skeletonBytes) return null;
        if (assets.Read(clipEntry) is not { Length: > 0 } clipBytes) return null;
        return (skeletonBytes, clipBytes);
    }

    private static void CollectAnimatedTracks(byte[] skeletonBytes, byte[] clipBytes, ClothSkeletonData skeleton, HashSet<string> animated)
    {
        var sampled = HkxPlain.Sample(skeletonBytes, clipBytes, 0f, true);
        foreach (var track in sampled.Tracks)
        {
            if (track.Bone >= 0 && track.Bone < skeleton.BoneNames.Length)
                animated.Add(skeleton.BoneNames[track.Bone]);
        }
    }
}
