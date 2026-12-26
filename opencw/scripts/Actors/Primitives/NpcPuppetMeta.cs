using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Physics;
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

    /* Requires: the puppet is inside the tree and already placed, so global visual bounds are valid. */
    public static StaticBody3D? Attach(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        if (puppet.GetNodeOrNull(BodyName) is StaticBody3D existing) return existing;
        puppet.AddToGroup(ActorsGroup);
        var (height, radius, centre) = Measure(puppet);
        var body = new StaticBody3D { Name = BodyName, CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.PickOnly) | PhysicsLayers.Bit(PhysicsLayers.CombatActor) | PhysicsLayers.TriggerActorMask, CollisionMask = 0 };
        body.AddChild(new CollisionShape3D { Name = ShapeName, Shape = new CapsuleShape3D { Height = height, Radius = radius }, Position = centre });
        puppet.AddChild(body);
        return body;
    }

    public static void RefitToStanding(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (puppet.GetNodeOrNull<StaticBody3D>(BodyName)?.GetNodeOrNull<CollisionShape3D>(ShapeName) is not { } shape) return;
        var (height, radius, centre) = Measure(puppet);
        shape.Shape = new CapsuleShape3D { Height = height, Radius = radius };
        shape.Position = centre;
    }

    public static bool FitToCorpse(Node3D puppet, Skeleton3D skeleton)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(skeleton) || !puppet.IsInsideTree() || !skeleton.IsInsideTree()) return false;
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
        var boxSize = NpcPickBodyRules.ComputeCorpseBoxSize((float)bounds.Size.X, (float)bounds.Size.Y, (float)bounds.Size.Z);
        shape.Shape = new BoxShape3D { Size = new Vector3(boxSize.X, boxSize.Y, boxSize.Z) };
        shape.Position = bounds.GetCenter();
        return true;
    }

    private static (float Height, float Radius, Vector3 Centre) Measure(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree())
        {
            GD.PushWarning($"[NpcPickBody] {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "freed puppet")} is not in the scene tree; pick body uses the default standing capsule.");
            var fallback = NpcPickBodyRules.DefaultStandingCapsule();
            return (fallback.Height, fallback.Radius, new Vector3(fallback.CenterX, fallback.CenterY, fallback.CenterZ));
        }
        var inverse = puppet.GlobalTransform.AffineInverse();
        Aabb? bounds = null;
        MergeMeshBounds(puppet, inverse, ref bounds);
        if (bounds is not { } box)
        {
            var fallback = NpcPickBodyRules.DefaultStandingCapsule();
            return (fallback.Height, fallback.Radius, new Vector3(fallback.CenterX, fallback.CenterY, fallback.CenterZ));
        }
        var center = box.GetCenter();
        var spec = NpcPickBodyRules.ComputeStandingCapsule(
            (float)box.Size.X, (float)box.Size.Y, (float)box.Size.Z,
            (float)center.X, (float)center.Y, (float)center.Z);
        return (spec.Height, spec.Radius, new Vector3(spec.CenterX, spec.CenterY, spec.CenterZ));
    }

    private static void MergeMeshBounds(Node root, Transform3D inverse, ref Aabb? bounds)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is MeshInstance3D { Mesh: not null } mesh && mesh.IsInsideTree())
            {
                var local = inverse * mesh.GetGlobalTransform() * mesh.GetAabb();
                bounds = bounds is { } sum ? sum.Merge(local) : local;
            }
            MergeMeshBounds(child, inverse, ref bounds);
        }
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
    public const string DisplayNameMeta = "display_name";

    public static event System.Action<Node3D>? PuppetSpawned;

    internal static System.Func<Node?, bool>? CombatControlsOverride { get; set; }
    internal static System.Func<Node?, bool>? CompanionControlsOverride { get; set; }
    internal static System.Func<Node, System.Func<string, bool>?>? TeammatePredicateOverride { get; set; }
    internal static System.Func<Node, string, bool>? SceneBoundOverride { get; set; }

    internal static void NotifyPuppetSpawned(Node3D puppet) => PuppetSpawned?.Invoke(puppet);

    internal static bool IsCombatControlling(Node? puppet) => CombatControlsOverride?.Invoke(puppet) == true;

    internal static bool IsCompanionControlling(Node? puppet) => CompanionControlsOverride?.Invoke(puppet) == true;

    internal static System.Func<string, bool>? TeammatePredicate(Node scope) => TeammatePredicateOverride?.Invoke(scope);

    internal static bool IsSceneBound(Node node, string refKey) => SceneBoundOverride?.Invoke(node, refKey) == true;

    private static StringName? _refKeyMetaSn;
    private static StringName? _enabledMetaSn;
    private static StringName? _aliveMetaSn;
    private static StringName? _baseKeyMetaSn;
    private static StringName? _resolvedMetaSn;

    internal static StringName RefKeyMetaSn => _refKeyMetaSn ??= new(RefKeyMeta);
    private static StringName EnabledMetaSn => _enabledMetaSn ??= new(EnabledMeta);
    private static StringName AliveMetaSn => _aliveMetaSn ??= new(AliveMeta);
    private static StringName BaseKeyMetaSn => _baseKeyMetaSn ??= new(BaseKeyMeta);
    private static StringName ResolvedMetaSn => _resolvedMetaSn ??= new(ResolvedMeta);

    public static bool IsEnabled(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        using var meta = puppet.GetMeta(EnabledMetaSn, true);
        return meta.AsBool();
    }

    public static bool IsAlive(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        using var meta = puppet.GetMeta(AliveMetaSn, true);
        return meta.AsBool();
    }

    public static string BaseKeyOf(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference)) return string.Empty;
        using var baseMeta = reference.GetMeta(BaseKeyMetaSn, "");
        using var resolvedMeta = reference.GetMeta(ResolvedMetaSn, "");
        return SpawnIdentity.KeyOf(baseMeta.AsString(), resolvedMeta.AsString());
    }

    public static ulong SeedFor(string placedRefKey) => NpcPickBodyRules.SeedFor(placedRefKey);

    internal static ulong StaggerMillis(string placedRefKey) => NpcPickBodyRules.StaggerMillis(placedRefKey);
}
