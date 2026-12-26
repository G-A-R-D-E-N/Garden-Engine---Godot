using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Physics;
using Radicle.Interop;
using Vector3 = Godot.Vector3;
using Point = System.Numerics.Vector3;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct MeshSurface(string? Material);

public static class FloorMaterials
{
    private const float Reach = 0.5f;

    private sealed record ModelSurfaces(string? Only, Dictionary<SurfacePartKey, List<(Point At, string? Material)>> Parts);

    private static readonly SessionRecordCache<string, ModelSurfaces> Cache = new("floor material");
    private static readonly ConditionalWeakTable<ConcavePolygonShape3D, Point[]> Faces = new();

    public static MeshSurface? Under(World3D world, Vector3 feet) =>
        FirstHit(world, feet + Vector3.Up * Reach, feet + Vector3.Down * Reach, PhysicsLayers.PlayerMask);

    public static MeshSurface? Struck(World3D world, Vector3 from, Vector3 at)
    {
        var direction = (at - from).Normalized();
        return FirstHit(world, at - direction * Mathf.Min(Reach, from.DistanceTo(at)), at + direction * Reach, PhysicsLayers.FlightMask);
    }

    private static MeshSurface? FirstHit(World3D world, Vector3 from, Vector3 to, uint mask)
    {
        using var query = PhysicsRayQueryParameters3D.Create(from, to, mask);
        using var hit = world.DirectSpaceState.IntersectRay(query);
        if (!hit.TryGetValue("collider", out var collider)) return null;
        for (var node = collider.AsGodotObject() as Node; node is not null; node = node.GetParent())
        {
            if (!node.HasMeta(NpcPuppetMeta.BaseKeyMeta)) continue;
            using var meta = node.GetMeta(NpcPuppetMeta.BaseKeyMeta);
            var baseKey = meta.AsString();
            var model = Cache.Get(baseKey, records => Read(records, baseKey));
            if (model is null) return new MeshSurface(null);
            if (model.Only is { } only) return new MeshSurface(only);
            var part = collider.AsGodotObject() is CollisionObject3D body
                ? PartStruck(body, hit["shape"].AsInt32(), hit["position"].AsVector3())
                : null;
            return new MeshSurface(part is { } struck && model.Parts.TryGetValue(struck.Key, out var same)
                ? TriangleSurfaces.MaterialAt(same, struck.At)
                : null);
        }
        return null;
    }

    private static (SurfacePartKey Key, Point At)? PartStruck(CollisionObject3D body, int shape, Vector3 at)
    {
        if (body.ShapeOwnerGetOwner(body.ShapeFindOwner(shape)) is not CollisionShape3D node) return null;
        switch (node.Shape)
        {
            case BoxShape3D box:
                return (BoxKey(node.Transform.Basis, box.Size * 0.5f), ToPoint(node.Transform.Origin));
            case ConvexPolygonShape3D hull:
                return Part(node.Transform, TriangleSurfaces.Centre(hull.Points.Select(ToPoint).ToArray()));
            case ConcavePolygonShape3D mesh:
                var faces = Faces.GetValue(mesh, static m => m.GetFaces().Select(ToPoint).ToArray());
                var struck = TriangleSurfaces.Nearest(faces, ToPoint(node.GlobalTransform.AffineInverse() * at));
                if (struck < 0) return null;
                var first = struck * 3;
                return (TriangleSurfaces.TriangleKey(faces[first], faces[first + 1], faces[first + 2]),
                    ToPoint(node.Transform * ToVector(TriangleSurfaces.Centre(faces.AsSpan(first, 3)))));
            default:
                return null;
        }
    }

    private static (SurfacePartKey Key, Point At) Part(Transform3D placed, Point centre) =>
        (new SurfacePartKey(TriangleSurfaces.Key(centre)), ToPoint(placed * ToVector(centre)));

    private static SurfacePartKey BoxKey(Basis basis, Vector3 half) => TriangleSurfaces.BoxKey(
        ToPoint(basis * new Vector3(half.X, 0, 0)), ToPoint(basis * new Vector3(0, half.Y, 0)), ToPoint(basis * new Vector3(0, 0, half.Z)));

    private static Point ToPoint(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static Vector3 ToVector(Point p) => new(p.X, p.Y, p.Z);

    private static uint TriangleMaterial(PlainCollisionShape shape, int triangle) =>
        triangle < shape.TriangleMaterials.Length && shape.TriangleMaterials[triangle] != 0 ? shape.TriangleMaterials[triangle] : shape.Material;

    private static IEnumerable<uint> MaterialsOf(PlainCollisionShape shape) =>
        shape.Kind == PlainCollisionShapeKind.TriangleMesh
            ? Enumerable.Range(0, shape.Indices.Length / 3).Select(triangle => TriangleMaterial(shape, triangle))
            : [shape.Material];

    private static ModelSurfaces? Read(RecordSource records, string baseKey)
    {
        if (!GameLoader.TryParseKey(baseKey, out var key) || records.Winner(key) is not { } record
            || CellAudioDoorway.PrimaryModelPath(records, record) is not { Length: > 0 } model) return null;
        var clean = model.Replace('/', '\\').TrimStart('\\');
        var path = records.Locate("meshes\\" + clean) is not null ? "meshes\\" + clean : clean;
        if (records.Locate(path) is null || records.ReadArchive(path) is not { Length: > 0 } bytes) return null;
        var bodies = PlainCollision.FromBytes(bytes).Bodies.Where(body => body.Owner is not null).ToArray();
        using var names = CellAudioDoorway.CollisionNames(records);
        var materials = bodies.SelectMany(body => body.Shapes).SelectMany(MaterialsOf)
            .Where(crc => crc != 0).Distinct()
            .ToDictionary(crc => crc, crc => names.Material(crc) is { } editorId && records.FindEditorId(editorId, "MATT") is { } matt
                ? records.Info(matt).FormKey.ToString()
                : null);
        var parts = new Dictionary<SurfacePartKey, List<(Point At, string? Material)>>();
        if (materials.Count == 1) return new ModelSurfaces(materials.Values.First(), parts);
        void Add(SurfacePartKey geometry, Point at, uint crc)
        {
            if (!parts.TryGetValue(geometry, out var same)) parts[geometry] = same = new();
            same.Add((at, materials.GetValueOrDefault(crc)));
        }
        foreach (var body in bodies)
        {
            var transform = body.Owner!.Transform;
            var node = new Transform3D(CollisionService.ToBasis(transform.Rotation),
                new Vector3(transform.Translation.X, transform.Translation.Y, transform.Translation.Z));
            foreach (var shape in body.Shapes)
            {
                var points = new Point[shape.Points.Length / 3];
                for (var i = 0; i < points.Length; i++) points[i] = new Point(shape.Points[i * 3], shape.Points[i * 3 + 1], shape.Points[i * 3 + 2]);
                switch (shape.Kind)
                {
                    case PlainCollisionShapeKind.Box:
                        var turned = node.Basis * CollisionService.ToBasis(shape.Basis);
                        var half = new Vector3(shape.HalfExtents.X, shape.HalfExtents.Y, shape.HalfExtents.Z);
                        Add(BoxKey(turned, half), ToPoint(node * new Vector3(shape.Origin.X, shape.Origin.Y, shape.Origin.Z)), shape.Material);
                        break;
                    case PlainCollisionShapeKind.ConvexHull:
                        var centre = TriangleSurfaces.Centre(points);
                        Add(new SurfacePartKey(TriangleSurfaces.Key(centre)), ToPoint(node * ToVector(centre)), shape.Material);
                        break;
                    case PlainCollisionShapeKind.TriangleMesh:
                        for (var i = 0; i < shape.Indices.Length / 3; i++)
                        {
                            Point[] corners = [points[shape.Indices[i * 3]], points[shape.Indices[i * 3 + 1]], points[shape.Indices[i * 3 + 2]]];
                            var middle = TriangleSurfaces.Centre(corners);
                            Add(TriangleSurfaces.TriangleKey(corners[0], corners[1], corners[2]), ToPoint(node * ToVector(middle)), TriangleMaterial(shape, i));
                        }
                        break;
                }
            }
        }
        return new ModelSurfaces(null, parts);
    }
}
