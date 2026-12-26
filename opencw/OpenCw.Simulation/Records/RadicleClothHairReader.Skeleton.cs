using System;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Cloth;

internal static class RadicleClothSkeleton
{
    internal static ClothSkeletonData? ReadSkeleton(RecordClothAssetSource assets, NpcVisual visual)
    {
        if (visual.SkeletonHkxEntry is not { Length: > 0 } entry) return null;
        if (assets.Read(entry) is not { Length: > 0 } bytes) return null;
        try { return SkeletonFromBytes(bytes); }
        catch (Exception e) when (RadicleClothHairLog.IsRadicleFailure(e)) { RadicleClothHairLog.LogLoadFailure("skeleton", e); return null; }
    }

    private static ClothSkeletonData? SkeletonFromBytes(byte[] bytes)
    {
        var bones = HkxFile.FromBytes(bytes).Skeleton?.Bones;
        if (bones is null || bones.Length == 0) return null;
        var rest = HkxPlain.SkeletonRest(bytes);
        if (rest.Length != bones.Length) return null;
        var names = new string[bones.Length];
        var parents = new int[bones.Length];
        var translations = new ClothVec3[bones.Length];
        for (int i = 0; i < bones.Length; i++)
        {
            names[i] = bones[i].Name;
            parents[i] = bones[i].ParentIndex;
            var t = rest[i].Translation;
            translations[i] = new ClothVec3(t.X, t.Y, t.Z);
        }
        return new ClothSkeletonData(names, parents, translations);
    }
}
