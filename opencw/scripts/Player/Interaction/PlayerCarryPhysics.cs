using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Physics;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PlayerCarryPhysics
{
    private readonly List<(CollisionObject3D Body, uint Layer, uint Mask)> _carriedCollision = new();
    private readonly List<Flight> _flying = new();
    private float _carryDistance;

    internal Node3D? Carried { get; private set; }

    private sealed class Flight
    {
        public Node3D Body = null!;
        public readonly Godot.Collections.Array<Rid> ExcludeRids = new();
        public Vector3 Velocity;
        public Vector3 Spin;
        public float Age;
    }

    internal static bool CanCarry(Node3D reference, float maxCarrySize)
    {
        if (!GodotObject.IsInstanceValid(reference)) return false;
        for (int i = 0; i < PlayerCarryRules.UncarriableGroups.Count; i++)
            if (reference.IsInGroup(PlayerCarryRules.UncarriableGroups[i])) return false;
        if (reference.IsInGroup("movable")) return true;

        var size = MeasureSize(reference);
        return PlayerCarryRules.CanCarrySize(size, maxCarrySize);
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
    }

    internal void TickCarry(
        CharacterBody3D player,
        CameraRig rig,
        MovementIntent intent,
        float dt,
        float carryMinDistance,
        float carryMaxDistance,
        float carryRotateSpeed,
        float carryStickRotateSpeed,
        float throwSpeed,
        float throwSpinSpeed,
        Action<Node3D> onDropped,
        Action<Node3D> onThrown,
        out bool dropped,
        out bool threw)
    {
        dropped = false;
        threw = false;
        var held = Carried;
        if (held == null || !GodotObject.IsInstanceValid(held))
        {
            Carried = null;
            RestoreCollision();
            return;
        }

        if (intent.WantThrow)
        {
            Throw(player, rig, held, throwSpeed, throwSpinSpeed);
            threw = true;
            onThrown(held);
            return;
        }
        if (!intent.HoldActivate)
        {
            Carried = null;
            RestoreCollision();
            ClutterBodies.ReleaseAfterCarry(held, Vector3.Zero);
            dropped = true;
            onDropped(held);
            return;
        }

        _carryDistance = Mathf.Clamp(_carryDistance + intent.CarryDistanceDelta, carryMinDistance, carryMaxDistance);

        if (!intent.RotateCarried) return;
        held.RotateY((float)(intent.Look.X * carryRotateSpeed + intent.LookStick.X * carryStickRotateSpeed * dt));
        held.RotateObjectLocal(Vector3.Right, (float)(intent.Look.Y * carryRotateSpeed + intent.LookStick.Y * carryStickRotateSpeed * dt));
    }

    internal void PostMove(World3D world3d, CameraRig rig, float gravity, float carryFollowSpeed, float dt)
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
        held.GlobalPosition = held.GlobalPosition.Lerp(target, PlayerCarryRules.ComputeFollowAlpha(carryFollowSpeed, dt));
    }

    private void Throw(CharacterBody3D player, CameraRig rig, Node3D held, float throwSpeed, float throwSpinSpeed)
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
            throwSpeed,
            new CarryVec3((float)player.Velocity.X, (float)player.Velocity.Y, (float)player.Velocity.Z));
        var spin = PlayerCarryRules.ComputeThrowSpin(throwSpinSpeed);
        var flight = new Flight
        {
            Body = held,
            Velocity = new Vector3(vel.X, vel.Y, vel.Z),
            Spin = new Vector3(spin.X, spin.Y, spin.Z),
        };
        ClutterBodies.ReleaseAfterCarry(held, flight.Velocity);
        flight.ExcludeRids.Add(player.GetRid());
        foreach (var node in Descendants(held))
            if (node is CollisionObject3D body) flight.ExcludeRids.Add(body.GetRid());
        RemoveFlight(held);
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

    private void SuspendCollision(Node3D reference)
    {
        foreach (var node in Descendants(reference))
            if (node is CollisionObject3D body)
            {
                _carriedCollision.Add((body, body.CollisionLayer, body.CollisionMask));
                body.CollisionLayer = 0;
                body.CollisionMask = 0;
            }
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

    private static float MeasureSize(Node3D reference)
    {
        float largest = 0f;
        foreach (var node in Descendants(reference))
            if (node is VisualInstance3D visual and not Light3D)
            {
                var extent = visual.GetAabb().Size;
                largest = PlayerCarryRules.ComputeLargestExtent(largest, (float)extent.X, (float)extent.Y, (float)extent.Z);
            }
        return largest;
    }

    private static IEnumerable<Node3D> Descendants(Node node)
    {
        if (node is Node3D self) yield return self;
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            foreach (var nested in Descendants(node.GetChild(i))) yield return nested;
    }
}
