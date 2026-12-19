using System.Linq;
using Godot;
using OpenCommonwealth.Services.Physics;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.Services.Audio;

public static class FloorMaterials
{
    private const float Reach = 0.5f;

    private static readonly SessionRecordCache<string, string> Cache = new("floor material");

    public static string? Under(World3D world, Vector3 feet) =>
        FirstHit(world, feet + Vector3.Up * Reach, feet + Vector3.Down * Reach, PhysicsLayers.PlayerMask);

    public static string? Struck(World3D world, Vector3 from, Vector3 at)
    {
        var step = (at - from).Normalized() * Reach;
        return FirstHit(world, at - step, at + step, PhysicsLayers.FlightMask);
    }

    private static string? FirstHit(World3D world, Vector3 from, Vector3 to, uint mask)
    {
        using var query = PhysicsRayQueryParameters3D.Create(from, to, mask);
        using var hit = world.DirectSpaceState.IntersectRay(query);
        if (!hit.TryGetValue("collider", out var collider)) return null;
        for (var node = collider.AsGodotObject() as Node; node is not null; node = node.GetParent())
        {
            if (!node.HasMeta(NpcPuppetMeta.BaseKeyMeta)) continue;
            using var meta = node.GetMeta(NpcPuppetMeta.BaseKeyMeta);
            var baseKey = meta.AsString();
            return Cache.Get(baseKey, records => Read(records, baseKey));
        }
        return null;
    }

    private static string? Read(RecordSource records, string baseKey)
    {
        if (!GameLoader.TryParseKey(baseKey, out var key) || records.Winner(key) is not { } record
            || CellAudioDoorway.PrimaryModelPath(records, record) is not { Length: > 0 } model) return null;
        var clean = model.Replace('/', '\\').TrimStart('\\');
        var path = records.Locate("meshes\\" + clean) is not null ? "meshes\\" + clean : clean;
        if (records.Locate(path) is null || records.ReadArchive(path) is not { Length: > 0 } bytes) return null;
        var materials = PlainCollision.FromBytes(bytes).Shapes
            .SelectMany(shape => shape.TriangleMaterials.Length > 0 ? shape.TriangleMaterials : new[] { shape.Material })
            .Where(crc => crc != 0).Distinct().Take(2).ToArray();
        if (materials.Length != 1) return null;
        using var names = CellAudioDoorway.CollisionNames(records);
        return names.Material(materials[0]) is { } editorId && records.FindEditorId(editorId, "MATT") is { } matt
            ? records.Info(matt).FormKey.ToString()
            : null;
    }
}
