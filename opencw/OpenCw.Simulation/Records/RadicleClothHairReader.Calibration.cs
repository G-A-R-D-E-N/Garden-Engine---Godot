using System;
using OpenCommonwealth.Core.Cloth;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Cloth;

internal static class RadicleClothCalibration
{
    internal static ClothHairCalibration? Calibrate(RecordClothAssetSource assets, ClothAssetPart part)
    {
        var preset = ClothPresets.For(part.Classification.MaterialClass);
        byte[]? bytes = assets.Read(part.MeshEntry);
        float areaMass = AreaMass(bytes, preset);
        var capsule = bytes is { Length: > 0 } ? ReadCapsuleMass(bytes) : new ClothCapsuleData(null, string.Empty);
        return ClothHairChainBuilder.Calibrate(preset, capsule.FirstBodyMassKg, areaMass, capsule.SourceBodyKind);
    }

    private static float AreaMass(byte[]? bytes, ClothSimParams preset)
    {
        if (bytes is not { Length: > 0 } || RadicleClothSkin.ReadSkin(bytes) is not { } skin) return 0f;
        return ClothHairChainBuilder.LinkMassFromArea(skin.AreaM2, preset.ArealDensityKgM2, Math.Max(1, CountLinks(skin)));
    }

    private static int CountLinks(ClothSkinWeights skin) => Math.Min(skin.BoneIndices.Length, skin.BoneWeights.Length);

    private static ClothCapsuleData ReadCapsuleMass(byte[] bytes)
    {
        try
        {
            var plain = PlainCollision.FromBytes(bytes);
            foreach (var body in plain.Bodies)
            {
                if (body.Mass is { } mass && mass > 0f && float.IsFinite(mass))
                    return new ClothCapsuleData(mass, "capsule");
            }
            return new ClothCapsuleData(null, string.Empty);
        }
        catch (Exception e) when (RadicleClothHairLog.IsRadicleFailure(e)) { RadicleClothHairLog.LogLoadFailure("capsule", e); return new ClothCapsuleData(null, string.Empty); }
    }
}
