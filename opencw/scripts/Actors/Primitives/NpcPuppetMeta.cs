using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using PapyrusOwnerId = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId;
using PhysicsLayers = OpenCommonwealth.Services.Physics.PhysicsLayers;

namespace OpenCommonwealth;

public enum ActorKind
{
    Npc,
    Player,
}

public sealed record ActorIdentity(ActorKind Kind, string RefKey, string BaseKey, PapyrusOwnerId? Owner, Node3D Node)
{
    /* Invariant: BaseKey is the placed base (the leveled list for a leveled marker) and owns saves; NpcKey is the NPC_ the actor resolved to and answers record reads about the actor. */
    public string NpcKey { get; init; } = BaseKey;
}

public static class NpcPickBody
{
    public const string BodyName = "PickBody";
    public const string ShapeName = "PickShape";
    public const string ActorsGroup = "actors";

    private const float MinHeight = 0.6f, MaxHeight = 4f, DefaultHeight = 1.8f, DefaultRadius = 0.35f, MaxRadius = 0.4f;
    private const float MinCorpseExtent = 0.3f, CorpsePadding = 0.15f;

    /* Requires: the puppet is inside the tree and already placed, so global visual bounds are valid. */
    public static StaticBody3D? Attach(Node3D puppet)
    {
        if (puppet.GetNodeOrNull(BodyName) is StaticBody3D existing) return existing;
        puppet.AddToGroup(ActorsGroup);
        var (height, radius, centre) = Measure(puppet);
        var body = new StaticBody3D { Name = BodyName, CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.PickOnly) | PhysicsLayers.Bit(PhysicsLayers.CombatActor), CollisionMask = 0 };
        body.AddChild(new CollisionShape3D { Name = ShapeName, Shape = new CapsuleShape3D { Height = height, Radius = radius }, Position = centre });
        puppet.AddChild(body);
        return body;
    }

    public static void RefitToStanding(Node3D puppet)
    {
        if (puppet.GetNodeOrNull<StaticBody3D>(BodyName)?.GetNodeOrNull<CollisionShape3D>(ShapeName) is not { } shape) return;
        var (height, radius, centre) = Measure(puppet);
        shape.Shape = new CapsuleShape3D { Height = height, Radius = radius };
        shape.Position = centre;
    }

    public static bool FitToCorpse(Node3D puppet, Skeleton3D skeleton)
    {
        if (puppet.GetNodeOrNull(BodyName) is not StaticBody3D body) return false;
        if (body.GetNodeOrNull<CollisionShape3D>(ShapeName) is not { } shape) return false;
        if (skeleton.GetBoneCount() == 0) return false;
        var toPuppet = puppet.GlobalTransform.AffineInverse() * skeleton.GlobalTransform;
        Aabb? fallen = null;
        for (int bone = 0; bone < skeleton.GetBoneCount(); bone++)
        {
            var point = toPuppet * skeleton.GetBoneGlobalPose(bone).Origin;
            fallen = fallen is { } box ? box.Expand(point) : new Aabb(point, Vector3.Zero);
        }
        if (fallen is not { } bounds) return false;
        shape.Shape = new BoxShape3D { Size = (bounds.Size + Vector3.One * (2f * CorpsePadding)).Max(new Vector3(MinCorpseExtent, MinCorpseExtent, MinCorpseExtent)) };
        shape.Position = bounds.GetCenter();
        return true;
    }

    private static (float Height, float Radius, Vector3 Centre) Measure(Node3D puppet)
    {
        var inverse = puppet.GlobalTransform.AffineInverse();
        Aabb? bounds = null;
        foreach (var node in puppet.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mesh = (MeshInstance3D)node;
            if (mesh.Mesh == null) continue;
            var local = inverse * mesh.GetGlobalTransform() * mesh.GetAabb();
            bounds = bounds is { } sum ? sum.Merge(local) : local;
        }
        if (bounds is not { } box || box.Size.Y < MinHeight || box.Size.Y > MaxHeight)
            return (DefaultHeight, DefaultRadius, new Vector3(0f, DefaultHeight / 2f, 0f));
        float radius = (float)Mathf.Clamp(Mathf.Max(box.Size.X, box.Size.Z) / 2f, 0.2f, MaxRadius);
        return ((float)box.Size.Y, radius, box.GetCenter());
    }
}

public static class NpcPuppetMeta
{
    public const string MarkerGroup = "npc_spawns";
    public const string PuppetsName = "NpcPuppets";
    public const string MarkerMeta = "fo4_marker";
    public const string IdleMeta = "fo4_idle_clip";
    public const string ClipsMeta = "fo4_clips";
    public const string SkeletonMeta = "fo4_skeleton_entry";
    public const string StubsMeta = "fo4_stubs";
    public const string DynamicMeta = "fo4_dynamic_ref";
    public const string ResolvedMeta = "fo4_resolved_npc_key";
    public const string RefKeyMeta = CellTscnWriter.FormKeyMeta;
    public const string EnabledMeta = "fo4_enabled";
    public const string AliveMeta = "fo4_alive";
    public const string BaseKeyMeta = "fo4_base_form_key";
    public const string BaseNameMeta = "fo4_base_name";

    public static event System.Action<Node3D>? PuppetSpawned;

    internal static void NotifyPuppetSpawned(Node3D puppet) => PuppetSpawned?.Invoke(puppet);

    public static bool IsEnabled(Node puppet) => puppet.GetMeta(EnabledMeta, true).AsBool();

    public static bool IsAlive(Node puppet) => puppet.GetMeta(AliveMeta, true).AsBool();

    public static string BaseKeyOf(Node3D reference) =>
        SpawnIdentity.KeyOf(reference.GetMeta(BaseKeyMeta, "").AsString(), reference.GetMeta(ResolvedMeta, "").AsString());

    public static ulong SeedFor(string placedRefKey)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in placedRefKey) hash = (hash ^ c) * 1099511628211UL;
        return hash;
    }
}
