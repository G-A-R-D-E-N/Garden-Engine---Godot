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
    private readonly Dictionary<ulong, string[]> _appliedMorphNames = new();
    private string? _lastFaceMorphKey;

    internal void ApplyFaceMorphs(
        Node3D model,
        IReadOnlyList<FaceMorphWeight> weights,
        Func<Node, IEnumerable<MeshInstance3D>> enumerateMeshes)
    {
        string key = WeightsKey(weights);
        if (string.Equals(_lastFaceMorphKey, key, StringComparison.Ordinal))
            return;
        RestoreMorphedMeshes(model, enumerateMeshes);
        if (weights.Count == 0)
        {
            _lastFaceMorphKey = null;
            return;
        }
        var faces = new List<MeshInstance3D>();
        foreach (var mesh in enumerateMeshes(model))
        {
            if (PlayerAppearanceApplier.IsFaceHeadMesh(mesh, PlayerAppearanceApplier.FirstShaderMaterial(mesh)))
                faces.Add(mesh);
        }
        bool applied = false;
        foreach (var mesh in faces)
            applied = ApplyFaceMorphsToMesh(mesh, weights) || applied;
        if (applied)
            _lastFaceMorphKey = key;
        else
            GD.PushWarning("[Appearance] face morphs could not be applied; will retry on next apply.");
    }

    private static string WeightsKey(IReadOnlyList<FaceMorphWeight> weights)
    {
        var parts = new List<string>(weights.Count);
        foreach (var weight in weights)
            parts.Add(weight.Name + ":" + weight.Weight.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        parts.Sort(StringComparer.Ordinal);
        return string.Join("|", parts);
    }

    private void RestoreMorphedMeshes(Node3D model, Func<Node, IEnumerable<MeshInstance3D>> enumerateMeshes)
    {
        foreach (var pair in _appliedMorphNames)
        {
            if (!_originalMeshes.TryGetValue(pair.Key, out var original))
                continue;
            foreach (var mesh in enumerateMeshes(model))
            {
                if (mesh.GetInstanceId() == pair.Key)
                    mesh.Mesh = original;
            }
        }
        _appliedMorphNames.Clear();
    }

    private bool ApplyFaceMorphsToMesh(MeshInstance3D mesh, IReadOnlyList<FaceMorphWeight> weights)
    {
        if (mesh.Mesh is not ArrayMesh arrayMesh)
            return false;
        if (ResolveTriBytes(mesh) is not { } triBytes)
        {
            GD.PushWarning($"[Appearance] face morphs skipped for {mesh.Name}: tri data unavailable.");
            return false;
        }
        try
        {
            using var tri = NifFaceGenSupport.OpenTri(triBytes);
            if (tri is null)
            {
                GD.PushWarning($"[Appearance] face morphs skipped for {mesh.Name}: tri load failed.");
                return false;
            }
            var applicable = new List<FaceMorphWeight>();
            var names = new List<string>();
            var indices = new List<int>();
            foreach (var weight in weights)
            {
                int index = tri.IndexOf(weight.Name);
                if (index < 0 || !float.IsFinite(weight.Weight) || weight.Weight == 0f)
                    continue;
                applicable.Add(weight);
                names.Add(weight.Name);
                indices.Add(index);
            }
            if (applicable.Count == 0)
                return false;
            ulong meshId = mesh.GetInstanceId();
            if (!_originalMeshes.ContainsKey(meshId))
                _originalMeshes[meshId] = mesh.Mesh;
            var target = new PlayerShapeTarget(tri, indices.ToArray());
            var built = JawShapeMesh.Build(arrayMesh, names.ToArray(), target);
            if (built is null)
            {
                GD.PushWarning($"[Appearance] face morphs skipped for {mesh.Name}: mesh build failed.");
                return false;
            }
            mesh.Mesh = built;
            for (int i = 0; i < applicable.Count; i++)
                mesh.SetBlendShapeValue(i, applicable[i].Weight);
            _appliedMorphNames[meshId] = names.ToArray();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            GD.PushWarning($"[Appearance] face morphs skipped for {mesh.Name}: {ex.Message}");
            return false;
        }
    }

    private static byte[]? ResolveTriBytes(MeshInstance3D mesh)
    {
        string? triPath = HeadMorphSources.TriPathFor(mesh.Name.ToString());
        if (triPath is null)
        {
            string trimmed = StripNumericSuffix(mesh.Name.ToString());
            if (!string.Equals(trimmed, mesh.Name.ToString(), StringComparison.Ordinal))
                triPath = HeadMorphSources.TriPathFor(trimmed);
        }
        if (triPath is null)
        {
            bool female = mesh.Name.ToString().Contains("Female", StringComparison.OrdinalIgnoreCase);
            triPath = "Meshes/Actors/Character/CharacterAssets/" + (female ? "BaseFemaleHead.tri" : "BaseMaleHead.tri");
        }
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

    private static string StripNumericSuffix(string name)
    {
        int sep = name.LastIndexOf('_');
        if (sep <= 0 || sep >= name.Length - 1)
            return name;
        for (int i = sep + 1; i < name.Length; i++)
        {
            if (!char.IsAsciiDigit(name[i]))
                return name;
        }
        return name[..sep];
    }

    private sealed class PlayerShapeTarget : IShapeTarget
    {
        private readonly NifFaceGenSupport.FaceTriSource _tri;
        private readonly int[] _indices;

        internal PlayerShapeTarget(NifFaceGenSupport.FaceTriSource tri, int[] indices)
        {
            _tri = tri;
            _indices = indices;
        }

        public Vector3[] Build(int surface, int shape, Vector3[] vertices)
        {
            int triIndex = shape >= 0 && shape < _indices.Length ? _indices[shape] : -1;
            if (triIndex < 0)
                return vertices;
            return BuildTarget(surface, triIndex, vertices);
        }

        private Vector3[] BuildTarget(int surface, int triIndex, Vector3[] vertices)
        {
            var map = NifFaceGenSupport.TryBuildTriVertexMap(vertices, _tri.BasePositions);
            if (map is null || map.SourceVertex.Length != vertices.Length)
                return vertices;
            var deltas = _tri.Deltas(triIndex);
            return ApplyDeltas(map, deltas, vertices);
        }

        private static Vector3[] ApplyDeltas(
            NifFaceGenSupport.TriVertexMap map,
            float[] deltas,
            Vector3[] vertices)
        {
            int ax = map.Axis[0], ay = map.Axis[1], az = map.Axis[2];
            int sx = map.Sign[0], sy = map.Sign[1], sz = map.Sign[2];
            float maxSq = NifFaceGenSupport.MaxFaceMorphDeltaMeters * NifFaceGenSupport.MaxFaceMorphDeltaMeters;
            var target = new Vector3[vertices.Length];
            for (int v = 0; v < vertices.Length; v++)
            {
                int src = map.SourceVertex[v] * 3;
                if (src + 2 >= deltas.Length)
                {
                    target[v] = vertices[v];
                    continue;
                }
                float dx = sx * deltas[src + ax];
                float dy = sy * deltas[src + ay];
                float dz = sz * deltas[src + az];
                if (!float.IsFinite(dx) || !float.IsFinite(dy) || !float.IsFinite(dz))
                {
                    target[v] = vertices[v];
                    continue;
                }
                float lenSq = dx * dx + dy * dy + dz * dz;
                if (lenSq > maxSq)
                {
                    float scale = NifFaceGenSupport.MaxFaceMorphDeltaMeters / MathF.Sqrt(lenSq);
                    dx *= scale;
                    dy *= scale;
                    dz *= scale;
                }
                target[v] = vertices[v] + new Vector3(dx, dy, dz);
            }
            return target;
        }
    }
}
