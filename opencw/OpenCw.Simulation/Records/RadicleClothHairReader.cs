using System;
using System.Collections.Generic;
using OpenCommonwealth.Core.Cloth;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Cloth;

public sealed class RadicleClothHairReader
{
    private readonly RecordClothAssetSource _assets;
    private readonly Func<Record, ushort, ulong, NpcVisual> _visualFor;

    public RadicleClothHairReader(RecordClothAssetSource assets, Func<Record, ushort, ulong, NpcVisual> visualFor)
    {
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _visualFor = visualFor ?? throw new ArgumentNullException(nameof(visualFor));
    }

    public RadicleClothHairReader(RecordClothAssetSource assets) : this(assets, assets.VisualFor) { }

    internal static string Decode(string latin1) => RadicleClothSkin.Decode(latin1);

    internal static bool IsRadicleFailure(Exception e) => RadicleClothHairLog.IsRadicleFailure(e);

    public ClothHairCalibration? CalibrationFor(Record npc, ushort level, ulong seed)
    {
        if (TryVisual(npc, level, seed, out var visual) is not { } found) return null;
        var part = RadicleClothVisuals.FirstClothPart(found);
        if (part is null) return null;
        return RadicleClothCalibration.Calibrate(_assets, part);
    }

    public ClothChain[] ChainsFor(Record npc, ushort level, ulong seed)
    {
        if (TryVisual(npc, level, seed, out var visual) is not { } found) return [];
        var skeleton = RadicleClothSkeleton.ReadSkeleton(_assets, found);
        if (skeleton is null) return [];
        var animated = RadicleClothAnimation.ReadAnimatedBones(_assets, found, skeleton);
        var calibration = CalibrationFor(npc, level, seed);
        if (calibration is null) return [];
        var chains = new List<ClothChain>();
        foreach (var part in RadicleClothVisuals.ClothParts(found))
        {
            if (RadicleClothSkin.ReadSkin(_assets, part) is not { } skin) continue;
            var weighted = ClothHairChainBuilder.WeightedBones(skin.BoneNames, skin.BoneIndices, skin.BoneWeights);
            chains.AddRange(ClothHairChainBuilder.BuildLagChains(
                skeleton.BoneNames, skeleton.Parents, skeleton.RestTranslationsMeters,
                weighted, animated, calibration));
        }
        return chains.ToArray();
    }

    private NpcVisual? TryVisual(Record npc, ushort level, ulong seed, out NpcVisual visual) =>
        RadicleClothVisuals.TryVisual(_visualFor, npc, level, seed, out visual);
}
