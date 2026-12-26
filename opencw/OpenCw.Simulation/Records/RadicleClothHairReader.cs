using System;
using System.Collections.Generic;
using System.Linq;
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
        return CalibrationFor(npc, level, seed) is { } calibration
            ? Chains(found, RadicleClothVisuals.ClothParts(found), calibration)
            : [];
    }

    public (ClothHairCalibration? Calibration, ClothChain[] Chains) ForMeshes(Record npc, ushort level, ulong seed, IReadOnlyList<string> meshEntries)
    {
        if (TryVisual(npc, level, seed, out var visual) is not { } found) return (null, []);
        var parts = RadicleClothVisuals.ClothParts(meshEntries).ToArray();
        if (parts.Length == 0 || RadicleClothCalibration.Calibrate(_assets, parts[0]) is not { } calibration) return (null, []);
        return (calibration, Chains(found, parts, calibration));
    }

    private ClothChain[] Chains(NpcVisual visual, IEnumerable<ClothAssetPart> parts, ClothHairCalibration calibration)
    {
        var skeleton = RadicleClothSkeleton.ReadSkeleton(_assets, visual);
        if (skeleton is null) return [];
        var animated = RadicleClothAnimation.ReadAnimatedBones(_assets, visual, skeleton);
        var chains = new List<ClothChain>();
        foreach (var part in parts)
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
