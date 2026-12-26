using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using NVector3 = System.Numerics.Vector3;
using PhysicsLayers = OpenCommonwealth.Services.Physics.PhysicsLayers;
using PlayerCarryRules = OpenCommonwealth.Services.Physics.PlayerCarryRules;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PlayerCarryPhysics
{
    private PhysicsBody3D? _body;
    private ActorRagdoll? _ragdoll;
    private float _mass;
    private float _limbMass;
    private int _collisionLayer = -1;
    private CarryGrabMode _grabMode = CarryGrabMode.ZKey;
    private Vector3 _grabPoint;
    private Basis _fromCamera = Basis.Identity;
    private float _distance;
    private float _minDistance;
    private float _halfSize;
    private float _heldSeconds;
    private bool _rotated;

    private readonly OpenCommonwealth.Services.Interaction.PlayerCarryRules.CarryLifecycleEvents<Node3D> _lifecycle = new();

    internal event Action<Node3D>? Grabbed
    {
        add => _lifecycle.Grabbed += value;
        remove => _lifecycle.Grabbed -= value;
    }

    internal event Action<Node3D>? Released
    {
        add => _lifecycle.Released += value;
        remove => _lifecycle.Released -= value;
    }

    internal void ClearEventHandlers() => _lifecycle.Clear();

    internal Node3D? Carried { get; private set; }

    internal float CarriedMass => Carried is not null ? _mass : 0f;

    internal CarryRotateAxis RotateAxis { get; private set; } = CarryRotateAxis.Yaw;

    private static readonly StringName CellFormKeyMetaSn = new("fo4_cell_form_key");
    private static readonly StringName LayerFormKeyMetaSn = new("fo4_layer_form_key");
    private static readonly StringName CollisionLayerMetaSn = new(CollisionService.LayerMeta);
    private static readonly StringName ActiveProjectileMetaSn = new("oc_active_projectile");
    private static readonly StringName ActiveProjectileGroupSn = new("active_projectiles");
    private static readonly StringName ProjectilesGroupSn = new("projectiles");
    private static readonly StringName ThrowableBodyNameSn = new("ThrowableBody");
    private static readonly NodePath ThrowableBodyPath = new("ThrowableBody");

    internal static bool CanCarry(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference) || IsActiveProjectile(reference)) return false;
        return IsCorpse(reference) || ClutterOf(reference) is not null;
    }

    private static bool IsActiveProjectile(Node3D reference)
    {
        if (reference.Name == ThrowableBodyNameSn || reference.GetNodeOrNull<RigidBody3D>(ThrowableBodyPath) != null)
            return true;
        if (reference.IsInGroup(ActiveProjectileGroupSn) || reference.IsInGroup(ProjectilesGroupSn))
            return true;
        if (reference.HasMeta(ActiveProjectileMetaSn))
        {
            using var meta = reference.GetMeta(ActiveProjectileMetaSn);
            if (meta.VariantType == Variant.Type.Bool && meta.AsBool())
                return true;
        }
        return false;
    }

    private static int ReadCollisionLayer(Node body, Node reference)
    {
        if (body.HasMeta(CollisionLayerMetaSn))
        {
            using var meta = body.GetMeta(CollisionLayerMetaSn);
            if (meta.VariantType == Variant.Type.Int) return (int)meta.AsInt64();
        }
        if (reference.HasMeta(CollisionLayerMetaSn))
        {
            using var meta = reference.GetMeta(CollisionLayerMetaSn);
            if (meta.VariantType == Variant.Type.Int) return (int)meta.AsInt64();
        }
        return -1;
    }

    private static bool IsCorpse(Node3D reference) =>
        GodotObject.IsInstanceValid(reference) && reference.IsInGroup(NpcPickBody.ActorsGroup) && reference.IsVisibleInTree()
        && NpcDialogue.CanLoot(reference) && ActorRagdoll.FindSkeletonFor(reference) is not null;

    private static RigidBody3D? ClutterOf(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference)) return null;
        if (reference.HasMeta(CellFormKeyMetaSn) || reference.HasMeta(LayerFormKeyMetaSn)) return null;
        foreach (var group in PlayerCarryRules.UncarriableGroups)
            if (reference.IsInGroup(group)) return null;
        return reference.HasMeta(ClutterBodies.SpecMeta) ? ClutterBodies.FindRigid(reference) : null;
    }

    internal Node3D? CancelCarry()
    {
        var held = Carried;
        Release(Vector3.Zero);
        return held != null && GodotObject.IsInstanceValid(held) ? held : null;
    }

    /* Returns false when the object is heavier than maxMass. */
    internal bool BeginCarry(Node3D reference, CharacterBody3D player, CameraRig rig, float minDistance, float reach, float maxMass, CarryGrabMode grabMode = CarryGrabMode.ZKey)
    {
        if (!GodotObject.IsInstanceValid(reference) || !OpenCommonwealth.Services.Interaction.PlayerCarryRules.CanGrabBody(IsActiveProjectile(reference)))
            return true;
        var corpse = IsCorpse(reference);
        PhysicsBody3D body;
        if (corpse)
        {
            if (ActorRagdoll.BeginDrag(reference, maxMass, out var tooHeavy) is not { } ragdoll) return !tooHeavy;
            var parts = ragdoll.Bodies.ToList();
            _mass = parts.Sum(part => (float)part.Mass);
            if (parts.MaxBy(part => part.Mass) is not { } heaviest)
            {
                ragdoll.EndDrag();
                return true;
            }
            _ragdoll = ragdoll;
            _limbMass = (float)heaviest.Mass;
            body = heaviest;
        }
        else
        {
            if (ClutterOf(reference) is not { } rigid) return true;
            if (!OpenCommonwealth.Services.Interaction.PlayerCarryRules.FitsMass((float)rigid.Mass, maxMass)) return false;
            if (!ClutterBodies.HoldForCarry(reference)) return true;
            _mass = (float)rigid.Mass;
            _limbMass = _mass;
            body = rigid;
        }
        Carried = reference;
        _grabMode = grabMode;
        _collisionLayer = ReadCollisionLayer(body, reference);
        reference.SetMeta(Services.Worldspace.LiveCellStreaming.CarriedMeta, true);
        _body = body;
        _heldSeconds = 0f;
        _rotated = false;
        _halfSize = corpse ? 0f : MeasureSize(reference) * 0.5f;
        var camera = rig.Camera.GlobalTransform.Basis.Orthonormalized();
        var eye = rig.GlobalPosition;
        var contact = body.GlobalPosition;
        if (!corpse)
        {
            using var query = PhysicsRayQueryParameters3D.Create(eye, eye - camera.Z * reach, PhysicsLayers.ReachMask);
            query.Exclude = new Godot.Collections.Array<Rid> { player.GetRid() };
            using var hit = reference.GetWorld3D().DirectSpaceState.IntersectRay(query);
            if (hit.Count > 0 && hit["collider"].As<GodotObject>() == body) contact = hit["position"].AsVector3();
        }
        var localGrab = body.GlobalBasis.Orthonormalized().Inverse() * (contact - body.GlobalPosition);
        if (corpse)
        {
            var localUp = body.GlobalBasis.Orthonormalized().Inverse() * player.UpDirection;
            var offset = OpenCommonwealth.Services.Interaction.PlayerCarryRules.RagdollGrabPivotOffset(
                new NVector3((float)localGrab.X, (float)localGrab.Y, (float)localGrab.Z),
                new NVector3((float)localUp.X, (float)localUp.Y, (float)localUp.Z));
            localGrab = new Vector3(offset.X, offset.Y, offset.Z);
        }
        _grabPoint = localGrab;
        _fromCamera = camera.Inverse() * body.GlobalBasis.Orthonormalized();
        float controllerClearance = (player is PlayerController pc && pc._capsule is not null ? (float)pc._capsule.Radius : 0.3f) + 0.075f;
        _minDistance = MathF.Max(minDistance, controllerClearance);
        _distance = MathF.Max(_minDistance, (float)eye.DistanceTo(contact));
        _lifecycle.RaiseGrabbed(reference);
        return true;
    }

    private Vector3 Velocity
    {
        get => _body is PhysicalBone3D bone ? bone.LinearVelocity : ((RigidBody3D)_body!).LinearVelocity;
        set
        {
            if (_body is PhysicalBone3D bone) bone.LinearVelocity = value;
            else ((RigidBody3D)_body!).LinearVelocity = value;
        }
    }

    internal sealed class CarryEvents
    {
        public Action<Node3D> OnDropped = _ => { };
        public Action<Node3D> OnThrown = _ => { };
        public bool Dropped;
        public bool Threw;
    }

    internal void TickCarry(
        CharacterBody3D player,
        CameraRig rig,
        MovementIntent intent,
        float dt,
        CarrySettings settings,
        CarryEvents events)
    {
        events.Dropped = false;
        events.Threw = false;
        var held = Carried;
        if (held == null || !GodotObject.IsInstanceValid(held) || !GodotObject.IsInstanceValid(_body))
        {
            Release(Vector3.Zero);
            if (held == null || !GodotObject.IsInstanceValid(held)) return;
            events.Dropped = true;
            events.OnDropped(held);
            return;
        }

        var rotatedWhileReady = _rotated && !intent.WantReload;
        if (!intent.RotateCarried) _rotated = false;
        if (intent.ReadyReleased && !rotatedWhileReady)
        {
            var forward = -rig.Camera.GlobalTransform.Basis.Z;
            var speed = OpenCommonwealth.Services.Interaction.PlayerCarryRules.ThrowImpulse(settings, _heldSeconds) * WorldScale.Fo4ToGodot;
            Release(Velocity + forward * speed);
            events.Threw = true;
            events.OnThrown(held);
            return;
        }
        if (!intent.HoldGrab && !intent.HoldActivate)
        {
            Release(Velocity);
            events.Dropped = true;
            events.OnDropped(held);
            return;
        }

        if (intent.CycleCarryAxis) RotateAxis = CarryRotateAxisSteps.Next(RotateAxis);

        _distance = OpenCommonwealth.Services.Interaction.PlayerCarryRules.ZoomDistance(_distance, intent.CarryDistanceDelta, _minDistance);

        if (!intent.RotateCarried) return;
        var delta = OpenCommonwealth.Services.Interaction.PlayerCarryRules.RotationDelta(RotateAxis, (float)intent.Look.X, (float)intent.Look.Y, (float)intent.LookStick.X, (float)intent.LookStick.Y, dt);
        if (delta.X != 0 || delta.Y != 0 || delta.Z != 0) _rotated = true;
        _fromCamera = new Basis(Vector3.Up, delta.Y) * new Basis(Vector3.Right, delta.X) * new Basis(Vector3.Forward, delta.Z) * _fromCamera;
    }

    internal Node3D? PostMove(CharacterBody3D player, CameraRig rig, CarrySettings settings, float dt)
    {
        var held = Carried;
        if (held == null) return null;
        if (!GodotObject.IsInstanceValid(held) || !held.IsInsideTree() || !GodotObject.IsInstanceValid(_body))
        {
            Release(Vector3.Zero);
            return GodotObject.IsInstanceValid(held) ? held : null;
        }
        if (!GodotObject.IsInstanceValid(rig) || !GodotObject.IsInstanceValid(rig.Camera) || dt <= 0f) return null;
        var body = _body!;
        if (StandsOn(player, body))
        {
            Release(Vector3.Zero);
            return held;
        }
        _heldSeconds += dt;
        var camera = rig.Camera.GlobalTransform.Basis.Orthonormalized();
        var eye = rig.GlobalPosition;
        var target = NearSide(held.GetWorld3D().DirectSpaceState, eye, eye - camera.Z * _distance, _halfSize, player, body);
        var basis = body.GlobalBasis.Orthonormalized();
        var error = target - (body.GlobalPosition + basis * _grabPoint);
        var preset = ResolveSpringPreset(settings);
        Velocity = Spring(error, Velocity, dt, preset);
        if (body is not RigidBody3D rigid) return null;

        var turn = (camera * _fromCamera * basis.Inverse()).GetRotationQuaternion();
        if (turn.W < 0) turn = -turn;
        var angle = turn.GetAngle();
        var turnError = angle > 1e-4f ? turn.GetAxis() * angle : Vector3.Zero;
        rigid.AngularVelocity = Spring(turnError, rigid.AngularVelocity, dt, preset);
        return null;
    }

    private CarrySpringPreset ResolveSpringPreset(CarrySettings settings)
    {
        var isRagdoll = _ragdoll is not null;
        var preset = settings.PresetFor(_grabMode, isRagdoll);
        if (isRagdoll)
            preset = OpenCommonwealth.Services.Interaction.PlayerCarryRules.ScaleForLimbMass(preset, _limbMass, _mass);
        return OpenCommonwealth.Services.Interaction.PlayerCarryRules.ApplyLayerSoftening(preset, _collisionLayer);
    }

    private static Vector3 Spring(Vector3 error, Vector3 velocity, float dt, CarrySpringPreset preset)
    {
        var next = CarrySpring.Step(
            new NVector3((float)error.X, (float)error.Y, (float)error.Z),
            new NVector3((float)velocity.X, (float)velocity.Y, (float)velocity.Z),
            dt, preset);
        return new Vector3(next.X, next.Y, next.Z);
    }

    private static bool StandsOn(CharacterBody3D player, PhysicsBody3D body)
    {
        for (var i = 0; i < player.GetSlideCollisionCount(); i++)
        {
            var collision = player.GetSlideCollision(i);
            if (collision.GetCollider() == body && collision.GetNormal().AngleTo(player.UpDirection) <= player.FloorMaxAngle)
                return true;
        }
        return false;
    }

    internal static Vector3 NearSide(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, float halfSize, CollisionObject3D? holder, CollisionObject3D? held = null)
    {
        using var query = PhysicsRayQueryParameters3D.Create(from, to, PhysicsLayers.FlightMask);
        var exclude = new Godot.Collections.Array<Rid>();
        if (holder != null) exclude.Add(holder.GetRid());
        if (held != null) exclude.Add(held.GetRid());
        query.Exclude = exclude;
        using var hit = space.IntersectRay(query);
        Vector3 clamped = to;
        if (hit.Count > 0)
        {
            using var position = hit["position"];
            var reach = position.AsVector3() - from;
            clamped = from + reach.LimitLength(Mathf.Max(0f, reach.Length() - halfSize));
        }
        if (halfSize > 0.01f)
        {
            using var floorQuery = PhysicsRayQueryParameters3D.Create(clamped, clamped + Vector3.Down * halfSize, PhysicsLayers.FlightMask);
            floorQuery.Exclude = exclude;
            using var floorHit = space.IntersectRay(floorQuery);
            if (floorHit.Count > 0)
            {
                using var floorPos = floorHit["position"];
                double minY = floorPos.AsVector3().Y + halfSize;
                if (clamped.Y < minY)
                {
                    using var ceilingQuery = PhysicsRayQueryParameters3D.Create(
                        clamped,
                        new Vector3(clamped.X, minY + halfSize, clamped.Z),
                        PhysicsLayers.FlightMask);
                    ceilingQuery.Exclude = exclude;
                    using var ceilingHit = space.IntersectRay(ceilingQuery);
                    if (ceilingHit.Count > 0)
                    {
                        using var ceilingPos = ceilingHit["position"];
                        double maxY = ceilingPos.AsVector3().Y - halfSize;
                        clamped.Y = Math.Max(clamped.Y, Math.Min(minY, maxY));
                    }
                    else
                    {
                        clamped.Y = minY;
                    }
                }
            }
        }
        return clamped;
    }

    private void Release(Vector3 velocity)
    {
        var held = Carried;
        var ragdoll = _ragdoll;
        Carried = null;
        _ragdoll = null;
        _limbMass = 0f;
        _collisionLayer = -1;
        _grabMode = CarryGrabMode.ZKey;
        if (ragdoll is not null)
        {
            if (GodotObject.IsInstanceValid(_body)) Velocity = velocity;
            if (GodotObject.IsInstanceValid(ragdoll)) ragdoll.EndDrag();
        }
        else if (held != null && GodotObject.IsInstanceValid(held)) ClutterBodies.ReleaseAfterCarry(held, velocity);
        _body = null;
        if (held != null && GodotObject.IsInstanceValid(held)) _lifecycle.RaiseReleased(held);
    }

    private static float MeasureSize(Node3D reference)
    {
        float largest = 0f;
        MeasureSizeWalk(reference, ref largest);
        return largest;
    }

    private static void MeasureSizeWalk(Node node, ref float largest)
    {
        if (node is VisualInstance3D visual and not Light3D)
        {
            var extent = visual.GetAabb().Size;
            largest = PlayerCarryRules.ComputeLargestExtent(largest, (float)extent.X, (float)extent.Y, (float)extent.Z);
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = node.GetChild(i);
            if (child.HasMeta(CellFormKeyMetaSn) || child.HasMeta(LayerFormKeyMetaSn)) continue;
            MeasureSizeWalk(child, ref largest);
        }
    }
}
