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
            parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{weight.Name}:{weight.Weight:R}:{weight.Skew:R}:{weight.Scale:R}:{weight.Angle:R}:{weight.TriPath}"));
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
            var morphs = new List<(int Index, FaceMorphWeight Weight)>();
            foreach (var weight in weights)
            {
                int index = tri.IndexOf(weight.Name);
                if (index >= 0 && weight.IsActive)
                    morphs.Add((index, weight));
            }
            bool applied = false;
            foreach (var mesh in faces)
                applied = morphs.Count > 0 && BakeMesh(mesh, tri, morphs) || applied;
            return applied;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            GD.PushWarning($"[Appearance] face morphs skipped: {ex.Message}");
            return false;
        }
    }

    private bool BakeMesh(MeshInstance3D mesh, NifFaceGenSupport.FaceTriSource tri, IReadOnlyList<(int Index, FaceMorphWeight Weight)> morphs)
    {
        if (mesh.Mesh is not ArrayMesh source)
            return false;
        var sculpt = new FaceSculpt(tri, morphs, surface => source.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Index].AsInt32Array());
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

    private sealed class FaceSculpt(
        NifFaceGenSupport.FaceTriSource tri,
        IReadOnlyList<(int Index, FaceMorphWeight Weight)> morphs,
        Func<int, int[]> trianglesOf) : IShapeTarget
    {
        internal bool Fitted { get; private set; }

        public Vector3[] Build(int surface, int shape, Vector3[] vertices)
        {
            var map = NifFaceGenSupport.TryBuildTriVertexMap(vertices, tri.BasePositions);
            if (map is null || map.SourceVertex.Length != vertices.Length)
                return vertices;
            Fitted = true;
            var accumulated = new Vector3[vertices.Length];
            var seam = FaceMorphAsymmetry.SeamDistances(tri.BasePositions, TriTriangles(map, trianglesOf(surface)));
            foreach (var (index, weight) in morphs)
                AddDeltas(map, vertices, tri.Deltas(index), weight, seam, accumulated);
            NifFaceGenSupport.ClampDeltasByRmsNorm(accumulated, NifFaceGenSupport.MaxFaceMorphRmsMeters);
            var result = new Vector3[vertices.Length];
            for (int v = 0; v < vertices.Length; v++)
                result[v] = vertices[v] + accumulated[v];
            return result;
        }

        private static int[] TriTriangles(NifFaceGenSupport.TriVertexMap map, int[] triangles) =>
            Array.ConvertAll(triangles, vertex => map.SourceVertex[vertex]);

        private void AddDeltas(NifFaceGenSupport.TriVertexMap map, Vector3[] vertices, float[] deltas, FaceMorphWeight weight, float[] seam, Vector3[] accumulated)
        {
            bool hasPosition = weight.Weight != 0f || weight.Skew != 0f;
            bool hasRegionTransform = weight.Scale != 0f || weight.Angle != 0f;
            int ax = map.Axis[0], ay = map.Axis[1], az = map.Axis[2];
            int sx = map.Sign[0], sy = map.Sign[1], sz = map.Sign[2];
            float[]? magnitudes = hasRegionTransform ? new float[accumulated.Length] : null;
            float maxMag = 0f;
            for (int v = 0; v < accumulated.Length; v++)
            {
                int src = map.SourceVertex[v] * 3;
                if (src + 2 >= deltas.Length)
                    continue;
                var delta = new Vector3(sx * deltas[src + ax], sy * deltas[src + ay], sz * deltas[src + az]);
                if (!delta.IsFinite())
                    continue;
                if (hasPosition)
                    accumulated[v] += delta * FaceMorphAsymmetry.VertexWeight(weight.Weight, weight.Skew, tri.BasePositions[src], seam[map.SourceVertex[v]]);
                if (magnitudes is not null)
                {
                    float mag = (float)delta.Length();
                    magnitudes[v] = mag;
                    if (mag > maxMag) maxMag = mag;
                }
            }
            if (magnitudes is not null && maxMag > 1e-6f)
                AddScaleAndAngle(map, vertices, magnitudes, maxMag, weight, seam, accumulated);
        }

        private static void AddScaleAndAngle(
            NifFaceGenSupport.TriVertexMap map,
            Vector3[] vertices,
            float[] magnitudes,
            float maxMag,
            FaceMorphWeight weight,
            float[] seam,
            Vector3[] accumulated)
        {
            Vector3 centroid = Vector3.Zero;
            float weightSum = 0f;
            for (int v = 0; v < vertices.Length; v++)
            {
                float w = magnitudes[v] / maxMag;
                if (w <= 0f) continue;
                centroid += vertices[v] * w;
                weightSum += w;
            }
            if (weightSum <= 1e-6f) return;
            centroid /= weightSum;
            (float X, float Y, float Z) lateral = map.Axis[0] == 0 ? ((float)map.Sign[0], 0f, 0f)
                : map.Axis[1] == 0 ? (0f, (float)map.Sign[1], 0f)
                : (0f, 0f, (float)map.Sign[2]);
            for (int v = 0; v < vertices.Length; v++)
            {
                float influence = magnitudes[v] / maxMag;
                if (influence <= 0f) continue;
                float seamLock = FaceMorphAsymmetry.VertexWeight(1f, 0f, 0f, seam[map.SourceVertex[v]]);
                var offset = vertices[v] - centroid;
                var (tx, ty, tz) = FaceMorphWeights.TransformRegionVertex(
                    ((float)offset.X, (float)offset.Y, (float)offset.Z), weight.Scale, weight.Angle, influence, seamLock, lateral);
                accumulated[v] += new Vector3(tx - offset.X, ty - offset.Y, tz - offset.Z);
            }
        }
    }
}
