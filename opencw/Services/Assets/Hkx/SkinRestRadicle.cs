using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Hkx;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public sealed record SkinRestShape(
    string Name, IReadOnlyList<NifXf?> BoneToGlobal, IReadOnlyList<NifXf?> SkinToBone, int[] Indices, float[] Weights);

public readonly record struct SkinRestResult(
    int Bones, int BonesOffBind, int Vertices, int VerticesChanged, int VerticesMoved, double LargestMove, bool Verified = false);

public sealed record SkinRestReport(
    bool SkinData, int SkinnedShapes, int Bones, int BonesOffBind, int Vertices, int VerticesChanged, int VerticesMoved,
    double LargestMove, int Unposed = 0)
{
    public bool Changed => VerticesChanged > 0;

    public bool Complete => SkinData && Unposed == 0;

    public string LogLine(string model) => FormattableString.Invariant(
        $"Skin rest pose: {model}: bones off bind {BonesOffBind}/{Bones}, vertices moved {VerticesMoved}/{Vertices}, largest move {LargestMove:0.###} units");
}

public static class SkinRestRadicle
{
    public static IReadOnlyList<SkinRestShape?>? ReadShapes(JObject geo, string nifPath)
    {
        if (geo["shapes"] is not JArray shapes) return null;
        return ReadShapes(LooseAssetBytes.ReadFile(nifPath), shapes.Count);
    }

    public static IReadOnlyList<SkinRestShape?>? ReadShapes(ReadOnlySpan<byte> nifBytes, int shapeCount)
    {
        if (nifBytes.IsEmpty || shapeCount <= 0) return null;
        var nif = NifFile.FromBytes(nifBytes);
        var drawn = nif.Shapes.Where(s => s.Positions.Length > 0 && s.Triangles.Length > 0).ToList();
        var (worlds, duplicates) = NodeWorlds(nif.Nodes);
        var result = new SkinRestShape?[shapeCount];
        for (var i = 0; i < result.Length && i < drawn.Count; i++)
            if (drawn[i].IsSkinned) result[i] = ShapeFor(drawn[i], worlds, duplicates);
        return result;
    }

    internal static SkinRestShape ShapeFor(string name, IReadOnlyList<(string Name, NifXf SkinToBone)> bones, int[] indices, float[] weights,
        Func<string, NifXf?> nodeToGlobal, Func<string, bool>? ambiguous = null)
    {
        var boneToGlobal = bones.Select(b => nodeToGlobal(b.Name)).ToArray();
        var first = Array.FindIndex(boneToGlobal, g => g != null);
        var reach = first < 0 ? bones.Count : first + 1;
        if (ambiguous != null && bones.Take(reach).Any(b => ambiguous(b.Name)))
            return new SkinRestShape(name, bones.Select(_ => (NifXf?)null).ToArray(), bones.Select(b => (NifXf?)b.SkinToBone).ToList(), indices, weights);
        if (first < 0) return new SkinRestShape(name, boneToGlobal, bones.Select(b => (NifXf?)b.SkinToBone).ToList(), indices, weights);
        var inverse = boneToGlobal[first]!.Compose(bones[first].SkinToBone).Inverse();
        return new SkinRestShape(name, boneToGlobal, bones.Select(b => (NifXf?)b.SkinToBone.Compose(inverse)).ToList(), indices, weights);
    }

    private static SkinRestShape ShapeFor(NifShape shape, IReadOnlyDictionary<string, NifXf?> worlds, ISet<string> duplicates) =>
        ShapeFor(RadicleNifMesh.Utf8(shape.Name),
            shape.Bones.Select(b => (Name: b.Name, SkinToBone: Xf(b.Rotation, b.Translation, b.Scale))).ToList(),
            shape.BoneIndices.Select(i => (int)i).ToArray(), shape.Weights, name => worlds.GetValueOrDefault(name), duplicates.Contains);

    private static (Dictionary<string, NifXf?> Worlds, HashSet<string> Duplicates) NodeWorlds(IReadOnlyList<NifNode> nodes)
    {
        var worlds = new Dictionary<string, NifXf?>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (!worlds.ContainsKey(node.Name)) worlds[node.Name] = World(node, nodes.Count);
            else
            {
                duplicates.Add(node.Name);
                worlds[node.Name] = null;
            }
        }
        return (worlds, duplicates);
    }

    private static NifXf? World(NifNode node, int limit)
    {
        var world = Xf(node.Rotation, node.Translation, node.Scale);
        var steps = 0;
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
        {
            if (++steps > limit) return null;
            world = Xf(parent.Rotation, parent.Translation, parent.Scale).Compose(world);
        }
        return world;
    }

    private static NifXf Xf(float[] rotation, System.Numerics.Vector3 translation, float scale) =>
        new(rotation.Select(v => (double)v).ToArray(), [translation.X, translation.Y, translation.Z], scale == 0f ? 1.0 : scale);
}
