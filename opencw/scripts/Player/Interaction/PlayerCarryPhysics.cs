using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using CarryVec3 = OpenCommonwealth.Services.Physics.CarryVec3;
using PhysicsLayers = OpenCommonwealth.Services.Physics.PhysicsLayers;
using PlayerCarryRules = OpenCommonwealth.Services.Physics.PlayerCarryRules;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PlayerCarryPhysics
{
    private readonly List<(CollisionObject3D Body, uint Layer, uint Mask)> _carriedCollision = new();
    private readonly List<Flight> _flying = new();
    private float _carryDistance;
    private float _carryHalfSize;

    internal Node3D? Carried { get; private set; }

    private sealed class Flight
    {
        public Node3D Body = null!;
        public readonly Godot.Collections.Array<Rid> ExcludeRids = new();
        public Vector3 Velocity;
        public Vector3 Spin;
        public float Age;
    }

    private static readonly StringName MovableGroupSn = new("movable");
    private static readonly StringName CellFormKeyMetaSn = new("fo4_cell_form_key");
    private static readonly StringName LayerFormKeyMetaSn = new("fo4_layer_form_key");
    private static StringName[]? _uncarriableGroupSns;

    internal static bool CanCarry(Node3D reference, float maxCarrySize)
    {
        if (!GodotObject.IsInstanceValid(reference)) return false;
        if (reference.HasMeta(CellFormKeyMetaSn) || reference.HasMeta(LayerFormKeyMetaSn)) return false;
        var uncarriable = _uncarriableGroupSns ??= BuildUncarriableGroupNames();
        for (int i = 0; i < uncarriable.Length; i++)
            if (reference.IsInGroup(uncarriable[i])) return false;
        if (reference.IsInGroup(MovableGroupSn)) return true;

        var size = MeasureSize(reference, maxCarrySize);
        return PlayerCarryRules.CanCarrySize(size, maxCarrySize);
    }

    private static StringName[] BuildUncarriableGroupNames()
    {
        var names = new StringName[PlayerCarryRules.UncarriableGroups.Count];
        for (int i = 0; i < names.Length; i++)
            names[i] = new StringName(PlayerCarryRules.UncarriableGroups[i]);
        return names;
    }

    internal Node3D? CancelCarry()
    {
        var held = Carried;
        Carried = null;
        RestoreCollision();
        if (held != null && GodotObject.IsInstanceValid(held)) ClutterBodies.ReleaseAfterCarry(held, Vector3.Zero);
        return held != null && GodotObject.IsInstanceValid(held) ? held : null;
    }

    internal void BeginCarry(Node3D reference, float carryDistance)
    {
        if (!GodotObject.IsInstanceValid(reference)) return;
        if (_carriedCollision.Count > 0) RestoreCollision();
        Carried = reference;
        RemoveFlight(reference);
        SuspendCollision(reference);
        ClutterBodies.HoldForCarry(reference);
        _carryDistance = carryDistance;
        _carryHalfSize = MeasureSize(reference) * 0.5f;
    }

    internal CarryRotateAxis RotateAxis { get; private set; } = CarryRotateAxis.Yaw;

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
        if (held == null || !GodotObject.IsInstanceValid(held))
        {
            Carried = null;
            RestoreCollision();
            return;
        }

        if (intent.WantThrow)
        {
            Throw(player, rig, held, settings);
            events.Threw = true;
            events.OnThrown(held);
            return;
        }
        if (!intent.HoldGrab && !intent.HoldActivate)
        {
            Carried = null;
            RestoreCollision();
            ClutterBodies.ReleaseAfterCarry(held, Vector3.Zero);
            events.Dropped = true;
            events.OnDropped(held);
            return;
        }

        if (intent.CycleCarryAxis) RotateAxis = CarryRotateAxisSteps.Next(RotateAxis);

        _carryDistance = OpenCommonwealth.Services.Interaction.PlayerCarryRules.ZoomDistance(settings, _carryDistance, intent.CarryDistanceDelta);

        if (!intent.RotateCarried) return;
        var delta = OpenCommonwealth.Services.Interaction.PlayerCarryRules.RotationDelta(RotateAxis, (float)intent.Look.X, (float)intent.Look.Y, (float)intent.LookStick.X, (float)intent.LookStick.Y, dt, settings);
        if (delta.Y != 0f) held.RotateY(delta.Y);
        if (delta.X != 0f) held.RotateObjectLocal(Vector3.Right, delta.X);
        if (delta.Z != 0f) held.RotateObjectLocal(Vector3.Forward, delta.Z);
    }

    internal void PostMove(World3D world3d, CameraRig rig, float gravity, CarrySettings settings, float dt)
    {
        TickFlight(world3d, gravity, dt);

        var held = Carried;
        if (held == null || !GodotObject.IsInstanceValid(held) || !held.IsInsideTree())
        {
            if (held != null) { Carried = null; RestoreCollision(); }
            return;
        }

        if (!GodotObject.IsInstanceValid(rig) || !GodotObject.IsInstanceValid(rig.Camera))
            return;
        var rigPos = rig.GlobalPosition;
        var camBack = rig.Camera.GlobalTransform.Basis.Z;
        var followTarget = PlayerCarryRules.ComputeFollowTarget(
            new CarryVec3((float)rigPos.X, (float)rigPos.Y, (float)rigPos.Z),
            new CarryVec3((float)camBack.X, (float)camBack.Y, (float)camBack.Z),
            _carryDistance);
        Vector3 target = new(followTarget.X, followTarget.Y, followTarget.Z);
        if (GodotObject.IsInstanceValid(world3d) && world3d.DirectSpaceState is { } space)
            target = NearSide(space, rigPos, target, _carryHalfSize, rig.GetParent() as CollisionObject3D);
        held.GlobalPosition = held.GlobalPosition.Lerp(target, PlayerCarryRules.ComputeFollowAlpha(settings.FollowValue, dt));
    }

    internal static Vector3 NearSide(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, float halfSize, CollisionObject3D? holder)
    {
        using var query = PhysicsRayQueryParameters3D.Create(from, to, PhysicsLayers.FlightMask);
        if (holder != null) query.Exclude = new Godot.Collections.Array<Rid> { holder.GetRid() };
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return to;
        using var position = hit["position"];
        var reach = position.AsVector3() - from;
        return from + reach.LimitLength(Mathf.Max(0f, reach.Length() - halfSize));
    }

    private void Throw(CharacterBody3D player, CameraRig rig, Node3D held, CarrySettings settings)
    {
        Carried = null;
        RestoreCollision();
        if (!GodotObject.IsInstanceValid(held) || !GodotObject.IsInstanceValid(rig) || !GodotObject.IsInstanceValid(rig.Camera) || !GodotObject.IsInstanceValid(player))
        {
            GD.PushWarning("[Carry] throw skipped: carried node, camera rig, or player is no longer valid.");
            return;
        }
        var cam = rig.Camera.GlobalTransform;
        var forward = -cam.Basis.Z;
        var vel = PlayerCarryRules.ComputeThrowVelocity(
            new CarryVec3((float)forward.X, (float)forward.Y, (float)forward.Z),
            OpenCommonwealth.Services.Interaction.PlayerCarryRules.ThrowSpeedFor(settings),
            new CarryVec3((float)player.Velocity.X, (float)player.Velocity.Y, (float)player.Velocity.Z));
        var spin = PlayerCarryRules.ComputeThrowSpin(settings.ThrowSpinValue);
        var flight = new Flight
        {
            Body = held,
            Velocity = new Vector3(vel.X, vel.Y, vel.Z),
            Spin = new Vector3(spin.X, spin.Y, spin.Z),
        };
        RemoveFlight(held);
        if (ClutterBodies.ReleaseAfterCarry(held, flight.Velocity))
        {
            if (ClutterBodies.FindRigid(held) is { } rigid) rigid.AngularVelocity = flight.Spin;
            return;
        }
        flight.ExcludeRids.Add(player.GetRid());
        CollectCollisionRids(held, flight.ExcludeRids);
        _flying.Add(flight);
    }

    private void RemoveFlight(Node3D body)
    {
        for (int i = _flying.Count - 1; i >= 0; i--)
        {
            if (_flying[i].Body != body) continue;
            _flying[i].ExcludeRids.Clear();
            _flying.RemoveAt(i);
        }
    }

    private void TickFlight(World3D world3d, float gravity, float dt)
    {
        if (!GodotObject.IsInstanceValid(world3d) || world3d.DirectSpaceState is not { } space) return;
        for (var i = _flying.Count - 1; i >= 0; i--)
        {
            var flight = _flying[i];
            var flying = flight.Body;
            if (!GodotObject.IsInstanceValid(flying) || !flying.IsInsideTree())
            {
                flight.ExcludeRids.Clear();
                _flying.RemoveAt(i);
                continue;
            }

            PlayerCarryRules.StepFlight(
                new CarryVec3((float)flight.Velocity.X, (float)flight.Velocity.Y, (float)flight.Velocity.Z),
                gravity,
                dt,
                out var nextVelocity,
                out var displacement);
            flight.Velocity = new Vector3(nextVelocity.X, nextVelocity.Y, nextVelocity.Z);
            Vector3 from = flying.GlobalPosition;
            Vector3 step = new Vector3(displacement.X, displacement.Y, displacement.Z);
            flight.Age += dt;

            using var query = PhysicsRayQueryParameters3D.Create(from, from + step);
            query.Exclude = flight.ExcludeRids;
            query.CollisionMask = PhysicsLayers.FlightMask;
            var hit = space.IntersectRay(query);
            using (hit)
            {
                if (hit.Count > 0)
                {
                    using var posVar = hit["position"];
                    flying.GlobalPosition = posVar.AsVector3();
                    flight.ExcludeRids.Clear();
                    _flying.RemoveAt(i);
                    continue;
                }
            }

            flying.GlobalPosition = from + step;
            flying.Rotation += flight.Spin * dt;
            if (PlayerCarryRules.IsFlightExpired(flight.Age))
            {
                flight.ExcludeRids.Clear();
                _flying.RemoveAt(i);
            }
        }
    }

    private static void CollectCollisionRids(Node node, Godot.Collections.Array<Rid> rids)
    {
        if (node is CollisionObject3D body) rids.Add(body.GetRid());
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            CollectCollisionRids(node.GetChild(i), rids);
    }

    private void SuspendCollision(Node3D reference) => SuspendCollisionWalk(reference);

    private void SuspendCollisionWalk(Node node)
    {
        if (node is CollisionObject3D body)
        {
            _carriedCollision.Add((body, body.CollisionLayer, body.CollisionMask));
            body.CollisionLayer = 0;
            body.CollisionMask = 0;
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            SuspendCollisionWalk(node.GetChild(i));
    }

    private void RestoreCollision()
    {
        foreach (var (body, layer, mask) in _carriedCollision)
            if (GodotObject.IsInstanceValid(body))
            {
                body.CollisionLayer = layer;
                body.CollisionMask = mask;
            }
        _carriedCollision.Clear();
    }

    private static float MeasureSize(Node3D reference, float stopAbove = float.PositiveInfinity)
    {
        float largest = 0f;
        MeasureSizeWalk(reference, stopAbove, ref largest);
        return largest;
    }

    private static void MeasureSizeWalk(Node node, float stopAbove, ref float largest)
    {
        if (node is VisualInstance3D visual and not Light3D)
        {
            var extent = visual.GetAabb().Size;
            largest = PlayerCarryRules.ComputeLargestExtent(largest, (float)extent.X, (float)extent.Y, (float)extent.Z);
            if (largest > stopAbove) return;
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = node.GetChild(i);
            if (child.HasMeta(CellFormKeyMetaSn) || child.HasMeta(LayerFormKeyMetaSn)) continue;
            MeasureSizeWalk(child, stopAbove, ref largest);
            if (largest > stopAbove) return;
        }
    }
}
