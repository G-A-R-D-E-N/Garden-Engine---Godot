using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Ui.Looks;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PlayerFaceMorphApplier
{
    private readonly Dictionary<ulong, Mesh> _originalMeshes = new();
    private string? _lastFaceMorphKey;

    internal void ApplyFaceMorphs(
        Node3D model,
        IReadOnlyList<FaceMorphWeight> weights,
        Func<Node, IEnumerable<MeshInstance3D>> enumerateMeshes)
    {
        string key = model.GetInstanceId() + "|" + WeightsKey(weights);
        if (string.Equals(_lastFaceMorphKey, key, StringComparison.Ordinal))
            return;
        RestoreMorphedMeshes(model, enumerateMeshes);
        _lastFaceMorphKey = null;
        if (weights.Count == 0)
            return;
        var faces = new List<MeshInstance3D>();
        foreach (var mesh in enumerateMeshes(model))
        {
            if (PlayerAppearanceApplier.IsFaceHeadMesh(mesh, PlayerAppearanceApplier.FirstShaderMaterial(mesh)))
                faces.Add(mesh);
        }
        if (BakeFaces(faces, weights))
            _lastFaceMorphKey = key;
        else
            GD.PushWarning("[Appearance] face morphs could not be applied; will retry on next apply.");
    }

    private static string WeightsKey(IReadOnlyList<FaceMorphWeight> weights)
    {
        var parts = new List<string>(weights.Count);
        foreach (var weight in weights)
            parts.Add(weight.Name + ":" + weight.Weight.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ":" + weight.TriPath);
        parts.Sort(StringComparer.Ordinal);
        return string.Join("|", parts);
    }

    private void RestoreMorphedMeshes(Node3D model, Func<Node, IEnumerable<MeshInstance3D>> enumerateMeshes)
    {
        foreach (var mesh in enumerateMeshes(model))
        {
            if (_originalMeshes.TryGetValue(mesh.GetInstanceId(), out var original))
                mesh.Mesh = original;
        }
        _originalMeshes.Clear();
    }

    private bool BakeFaces(List<MeshInstance3D> faces, IReadOnlyList<FaceMorphWeight> weights)
    {
        if (weights[0].TriPath is not { } triPath)
        {
            GD.PushWarning("[Appearance] face morphs skipped: the race's face head part names no chargen morph file.");
            return false;
        }
        if (ReadTriBytes(triPath) is not { } triBytes)
        {
            GD.PushWarning($"[Appearance] face morphs skipped: {triPath} not found.");
            return false;
        }
        try
        {
            using var tri = NifFaceGenSupport.OpenTri(triBytes);
            if (tri is null)
            {
                GD.PushWarning($"[Appearance] face morphs skipped: {triPath} did not load.");
                return false;
            }
            var indices = new List<int>();
            var amounts = new List<float>();
            foreach (var weight in weights)
            {
                int index = tri.IndexOf(weight.Name);
                if (index < 0 || !float.IsFinite(weight.Weight) || weight.Weight == 0f)
                    continue;
                indices.Add(index);
                amounts.Add(weight.Weight);
            }
            bool applied = false;
            foreach (var mesh in faces)
                applied = indices.Count > 0 && BakeMesh(mesh, new FaceSculpt(tri, indices, amounts)) || applied;
            return applied;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            GD.PushWarning($"[Appearance] face morphs skipped: {ex.Message}");
            return false;
        }
    }

    private bool BakeMesh(MeshInstance3D mesh, FaceSculpt sculpt)
    {
        if (mesh.Mesh is not ArrayMesh source)
            return false;
        var built = JawShapeMesh.Bake(source, sculpt);
        if (built is null || !sculpt.Fitted)
        {
            GD.PushWarning($"[Appearance] face morphs skipped for {mesh.Name}: the morph file does not fit this mesh.");
            return false;
        }
        _originalMeshes[mesh.GetInstanceId()] = source;
        mesh.Mesh = built;
        return true;
    }

    private static byte[]? ReadTriBytes(string entry)
    {
        if (!NpcHeadParts.IsSafeEntry(entry))
            return null;
        string triPath = NpcHeadParts.NormalizeMeshEntry(entry);
        var bytes = TextureService.FindNifData(triPath)?.Read();
        if (bytes is { Length: > 0 })
            return bytes;
        if (!GameLoader.HasLoadOrder)
            return null;
        return PlayRecordAccess.TryReadRecords(
            records => records.ReadArchive(triPath),
            out var archived,
            ex => GD.PushWarning($"[Appearance] face morph tri read failed for {triPath}: {ex.Message}"))
            && archived is { Length: > 0 }
            ? archived
            : null;
    }

    private sealed class FaceSculpt(NifFaceGenSupport.FaceTriSource tri, IReadOnlyList<int> indices, IReadOnlyList<float> weights) : IShapeTarget
    {
        internal bool Fitted { get; private set; }

        public Vector3[] Build(int surface, int shape, Vector3[] vertices)
        {
            var map = NifFaceGenSupport.TryBuildTriVertexMap(vertices, tri.BasePositions);
            if (map is null || map.SourceVertex.Length != vertices.Length)
                return vertices;
            Fitted = true;
            var result = (Vector3[])vertices.Clone();
            for (int m = 0; m < indices.Count; m++)
                AddDeltas(map, tri.Deltas(indices[m]), weights[m], result);
            return result;
        }

        private static void AddDeltas(NifFaceGenSupport.TriVertexMap map, float[] deltas, float weight, Vector3[] result)
        {
            int ax = map.Axis[0], ay = map.Axis[1], az = map.Axis[2];
            int sx = map.Sign[0], sy = map.Sign[1], sz = map.Sign[2];
            float maxSq = NifFaceGenSupport.MaxFaceMorphDeltaMeters * NifFaceGenSupport.MaxFaceMorphDeltaMeters;
            for (int v = 0; v < result.Length; v++)
            {
                int src = map.SourceVertex[v] * 3;
                if (src + 2 >= deltas.Length)
                    continue;
                var delta = new Vector3(sx * deltas[src + ax], sy * deltas[src + ay], sz * deltas[src + az]);
                if (!delta.IsFinite())
                    continue;
                float lenSq = (float)delta.LengthSquared();
                if (lenSq > maxSq)
                    delta *= NifFaceGenSupport.MaxFaceMorphDeltaMeters / MathF.Sqrt(lenSq);
                result[v] += delta * weight;
            }
        }
    }
}
