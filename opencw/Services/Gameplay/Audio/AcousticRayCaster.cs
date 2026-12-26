using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Physics;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth.Services.Audio;

internal readonly record struct AcousticRaySegment(Vector3 From, Vector3 At, float Distance, float Length);

internal sealed class AcousticRayCaster
{
    private const float DiffractionProbeOffsetMeters = 1.65f;
    private const int MaxMaterialCacheEntries = 2048;

    private static readonly Variant KeyCollider = "collider";
    private static readonly Variant KeyRid = "rid";
    private static readonly Variant KeyPosition = "position";
    private static readonly Variant KeyNormal = "normal";
    private static readonly StringName MetaAcousticMaterial = new("acoustic_material");
    private static readonly StringName MetaFo4Material = new("fo4_material");

    private readonly Dictionary<ulong, AcousticMaterialProps> _materialCache = new(256);
    private readonly Godot.Collections.Array<Rid> _skipRids = new();
    private readonly Godot.Collections.Array<Rid> _emptyExclude = new();
    private readonly PhysicsRayQueryParameters3D _rayQuery = new();
    private bool _excludeDirty = true;

    private void ResetExclude()
    {
        if (!_excludeDirty) return;
        _rayQuery.Exclude = _emptyExclude;
        _excludeDirty = false;
    }

    public void ClearMaterialCache() => _materialCache.Clear();

    public int TraceWallHits(
        PhysicsDirectSpaceState3D space, in AcousticRaySegment segment,
        int maxCasts, Span<AcousticRayHit> hitsOut, out int raysCast)
    {
        _skipRids.Clear();
        ResetExclude();
        _rayQuery.From = segment.From;
        _rayQuery.To = segment.From + (segment.At - segment.From) / segment.Distance * segment.Length;
        _rayQuery.CollisionMask = PhysicsLayers.PlayerMask;
        _rayQuery.CollideWithAreas = false;
        _rayQuery.CollideWithBodies = true;

        int found = 0;
        raysCast = 0;
        for (int i = 0; i < maxCasts; i++)
        {
            if (_skipRids.Count > 0) { _rayQuery.Exclude = _skipRids; _excludeDirty = true; }
            using var hit = space.IntersectRay(_rayQuery);
            raysCast++;
            if (hit.Count == 0) break;
            var rid = hit[KeyRid].AsRid();
            _skipRids.Add(rid);
            if (hit[KeyCollider].AsGodotObject() is not StaticBody3D body) continue;
            if (!hitsOut.IsEmpty && found < hitsOut.Length)
            {
                Vector3 pt = hit[KeyPosition].AsVector3();
                Vector3 normal = hit[KeyNormal].AsVector3();
                hitsOut[found] = new AcousticRayHit(ToNum(pt), ToNum(normal), (float)segment.From.DistanceTo(pt), ResolveColliderMaterial(rid, body), false);
            }
            found++;
        }
        return found;
    }

    public int ProbeDiffraction(
        PhysicsDirectSpaceState3D space, Vector3 listener, Vector3 source, Vector3 blockerPoint,
        int probeCount, Span<DiffractionPath> pathsOut, out int raysCast)
    {
        raysCast = 0;
        Vector3 forward = (source - listener).Normalized();
        Vector3 up = Math.Abs(forward.Y) > 0.95 ? Vector3.Right : Vector3.Up;
        Vector3 right = forward.Cross(up).Normalized();
        Vector3 trueUp = right.Cross(forward).Normalized();

        Span<Vector3> probes = stackalloc Vector3[4];
        probes[0] = blockerPoint + right * DiffractionProbeOffsetMeters;
        probes[1] = blockerPoint - right * DiffractionProbeOffsetMeters;
        probes[2] = blockerPoint + right * (DiffractionProbeOffsetMeters * 1.75f);
        probes[3] = blockerPoint + trueUp * DiffractionProbeOffsetMeters;

        int count = Math.Min(probeCount, Math.Min(probes.Length, pathsOut.Length));
        for (int i = 0; i < count; i++)
        {
            Vector3 p = probes[i];
            raysCast++;
            bool clear1 = !HasStaticBlocker(space, listener, p);
            bool clear2 = false;
            if (clear1)
            {
                raysCast++;
                clear2 = !HasStaticBlocker(space, p, source);
            }
            pathsOut[i] = new DiffractionPath(ToNum(p), (float)listener.DistanceTo(p), (float)p.DistanceTo(source), clear2);
        }
        return count;
    }

    public bool HasStaticBlocker(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to)
    {
        if (from.DistanceSquaredTo(to) < 0.04f) return false;
        _skipRids.Clear();
        ResetExclude();
        _rayQuery.From = from;
        _rayQuery.To = to;
        _rayQuery.CollisionMask = PhysicsLayers.PlayerMask;
        _rayQuery.CollideWithAreas = false;
        _rayQuery.CollideWithBodies = true;
        for (int i = 0; i < SoundOcclusionRules.MaxCasts; i++)
        {
            if (_skipRids.Count > 0) { _rayQuery.Exclude = _skipRids; _excludeDirty = true; }
            using var hit = space.IntersectRay(_rayQuery);
            if (hit.Count == 0) return false;
            if (hit[KeyCollider].AsGodotObject() is StaticBody3D) return true;
            _skipRids.Add(hit[KeyRid].AsRid());
        }
        return false;
    }

    public bool TraceSingle(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, out Vector3 point, out Vector3 normal, out AcousticMaterialProps material)
    {
        _skipRids.Clear();
        ResetExclude();
        _rayQuery.From = from;
        _rayQuery.To = to;
        _rayQuery.CollisionMask = PhysicsLayers.PlayerMask;
        _rayQuery.CollideWithAreas = false;
        _rayQuery.CollideWithBodies = true;
        for (int i = 0; i < SoundOcclusionRules.MaxCasts; i++)
        {
            if (_skipRids.Count > 0) { _rayQuery.Exclude = _skipRids; _excludeDirty = true; }
            using var hit = space.IntersectRay(_rayQuery);
            if (hit.Count == 0) break;
            var rid = hit[KeyRid].AsRid();
            if (hit[KeyCollider].AsGodotObject() is StaticBody3D body)
            {
                point = hit[KeyPosition].AsVector3();
                normal = hit[KeyNormal].AsVector3();
                material = ResolveColliderMaterial(rid, body);
                return true;
            }
            _skipRids.Add(rid);
        }
        point = default;
        normal = default;
        material = default;
        return false;
    }

    private AcousticMaterialProps ResolveColliderMaterial(Rid rid, StaticBody3D body)
    {
        ulong key = rid.Id;
        if (_materialCache.TryGetValue(key, out var cached)) return cached;
        if (_materialCache.Count >= MaxMaterialCacheEntries) _materialCache.Clear();

        var props = ResolveFromAncestors(body);
        if (props.Kind == AcousticMaterialKind.Default && body.GetParent() is { } parent)
        {
            string? meshHint = FindSiblingMeshHint(parent);
            if (!string.IsNullOrEmpty(meshHint)) props = AcousticMaterialTable.ResolveByTag(meshHint.AsSpan());
        }
        _materialCache[key] = props;
        return props;
    }

    private static AcousticMaterialProps ResolveFromAncestors(Node start)
    {
        Node? cursor = start;
        for (int depth = 0; depth < 4 && cursor is not null; depth++, cursor = cursor.GetParent())
        {
            string? acousticMeta = ReadMetaText(cursor, MetaAcousticMaterial);
            string? fo4MatMeta = ReadMetaText(cursor, MetaFo4Material);
            var props = AcousticMaterialTable.ResolveByTags(acousticMeta, fo4MatMeta);
            if (props.Kind != AcousticMaterialKind.Default) return props;
        }
        return AcousticMaterialTable.Get(AcousticMaterialKind.Default);
    }

    private static string? ReadMetaText(Node node, StringName key)
    {
        if (!node.HasMeta(key)) return null;
        using var meta = node.GetMeta(key);
        return meta.AsString();
    }

    private static string? FindSiblingMeshHint(Node parent)
    {
        int count = Math.Min(parent.GetChildCount(), 6);
        for (int i = 0; i < count; i++)
        {
            if (parent.GetChild(i) is not MeshInstance3D mesh) continue;
            var mat = mesh.GetActiveMaterial(0);
            if (mat is not null && !string.IsNullOrEmpty(mat.ResourceName)) return mat.ResourceName;
            if (mat is not null && !string.IsNullOrEmpty(mat.ResourcePath)) return mat.ResourcePath;
            if (mat is ShaderMaterial { Shader: { } shader } && !string.IsNullOrEmpty(shader.ResourcePath)) return shader.ResourcePath;
        }
        return null;
    }

    private static NumVec3 ToNum(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
