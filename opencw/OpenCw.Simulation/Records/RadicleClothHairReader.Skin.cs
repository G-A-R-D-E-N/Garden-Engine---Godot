using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Cloth;

internal static class RadicleClothSkin
{
    internal static ClothSkinWeights? ReadSkin(RecordClothAssetSource assets, ClothAssetPart part) =>
        assets.Read(part.MeshEntry) is { Length: > 0 } bytes ? ReadSkin(bytes) : null;

    internal static ClothSkinWeights? ReadSkin(byte[] bytes)
    {
        try
        {
            var mesh = NifMesh.Read(bytes, WorldScale.Fo4UnitsPerMeter);
            var (names, boneIndices, boneWeights) = SkinBindings(mesh);
            if (names.Length == 0) return null;
            var (positions, indices) = Geometry(mesh);
            return new ClothSkinWeights(names, boneIndices, boneWeights,
                ClothHairChainBuilder.MeshArea(positions, indices));
        }
        catch (Exception e) when (RadicleClothHairLog.IsRadicleFailure(e)) { RadicleClothHairLog.LogLoadFailure("skin mesh", e); return null; }
    }

    private static (string[] Names, int[] BoneIndices, float[] BoneWeights) SkinBindings(NifMesh mesh)
    {
        string[] names = [];
        int[] boneIndices = [];
        float[] boneWeights = [];
        foreach (var skinPart in mesh.Parts)
        {
            if (skinPart.Skin is not { } skin) continue;
            names = skin.BoneNames.Select(Decode).ToArray();
            boneIndices = skin.BoneIndices.Select(i => (int)i).ToArray();
            boneWeights = skin.BoneWeights;
        }
        return (names, boneIndices, boneWeights);
    }

    private static (List<ClothVec3> Positions, List<int> Indices) Geometry(NifMesh mesh)
    {
        var positions = new List<ClothVec3>();
        var indices = new List<int>();
        foreach (var skinPart in mesh.Parts) AppendPart(skinPart, positions, indices);
        return (positions, indices);
    }

    internal static string Decode(string latin1)
    {
        foreach (char c in latin1)
            if (c >= 0x80)
                return Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(latin1));
        return latin1;
    }

    private static void AppendPart(NifMeshPart part, List<ClothVec3> positions, List<int> indices)
    {
        int offset = positions.Count;
        for (int i = 0; i + 2 < part.Positions.Length; i += 3)
            positions.Add(new ClothVec3(part.Positions[i], part.Positions[i + 1], part.Positions[i + 2]));
        foreach (int index in part.Indices)
        {
            int value = offset + (int)index;
            if (value >= 0) indices.Add(value);
        }
    }
}
