using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using Num = System.Numerics.Vector3;

namespace OpenCommonwealth;

public static class VertibirdFlightController
{
    public const float DefaultClearanceRayDepth = 160f;
    public const float DefaultClearanceRayHeight = 40f;

    public static event Action<DoorGunFireEvent>? DoorGunFired;

    public static bool Board(
        Node3D mountNode,
        Node3D riderNode,
        string mountRefKey,
        string riderRefKey,
        string? seatKey = null,
        bool isPlayer = false,
        Vector3? localSeatOffset = null,
        bool isVertibird = true)
    {
        if (!GodotObject.IsInstanceValid(mountNode) || !GodotObject.IsInstanceValid(riderNode)) return false;
        var offset = localSeatOffset ?? (mountNode.IsInsideTree() && riderNode.IsInsideTree()
            ? mountNode.ToLocal(riderNode.GlobalPosition)
            : Vector3.Zero);
        bool mounted = ActorMountState.Current.Mount(
            riderRefKey,
            mountRefKey,
            seatKey,
            isPlayer,
            ToNumerics(offset),
            Time.GetTicksMsec() * 0.001,
            isVertibird);
        if (!mounted) return false;

        if (ActorCombat.Of(mountNode)?.State is { } mountState)
        {
            mountState.IsMount = true;
            mountState.Rider = riderRefKey;
        }
        if (isPlayer && isVertibird && ScriptRuntimeAccess.Of(mountNode)?.Session is { } session
            && PapyrusReferenceLookup.TryOwner(riderNode, out var playerOwner))
        {
            PapyrusOwnerId? mountOwner = PapyrusReferenceLookup.TryOwner(mountNode, out var resolvedMount) ? resolvedMount : null;
            PlayerRemoteEvents.EnteredVertibird(session, playerOwner, mountOwner);
        }
        CarryRider(mountNode, riderNode, offset);
        return true;
    }

    public static bool Dismount(string riderRefKey)
    {
        var entry = ActorMountState.Current.EntryOf(riderRefKey);
        if (!ActorMountState.Current.Dismount(riderRefKey)) return false;
        if (entry is not null && ActorRegistry.Find(entry.MountKey)?.Node is { } mountNode
            && GodotObject.IsInstanceValid(mountNode)
            && ActorCombat.Of(mountNode)?.State is { } mountState
            && string.Equals(mountState.Rider, riderRefKey, StringComparison.OrdinalIgnoreCase))
        {
            mountState.Rider = null;
        }
        return true;
    }

    internal static bool IsFlyingMount(Node3D mountNode)
    {
        if (!GodotObject.IsInstanceValid(mountNode)) return false;
        if (mountNode.GetNodeOrNull<PackageRunner>("PackageRunner")?.Current?.Flight is not null)
            return true;
        if (!mountNode.HasMeta("fo4_base_form_key")) return false;
        var baseKey = mountNode.GetMeta("fo4_base_form_key").AsString();
        if (!GameLoader.TryParseKey(baseKey, out var npcKey)) return false;
        return PlayRecordAccess.TryReadRecords(records =>
            records.Winner(npcKey) is { } actor
            && records.Link(actor, "NPC_\\Race") is { } race
            && records.Link(race, "RACE\\BaseMovementDefaultsFly") is not null,
            out var flies,
            ex => GD.PushWarning($"[Vertibird] flight race check failed for {baseKey}: {ex.Message}")) && flies;
    }

    internal static bool TryBeginMountedTravel(SceneTree tree, Func<string, bool> isPlayerReference, Vector3 destination)
    {
        var entry = ActorMountState.Current.EntryOf(PlayerIdentity.PlayerRefKey);
        if (entry is null || !ActorMountState.Current.AllowsFlying(entry.MountKey)) return false;
        if (PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, entry.MountKey) is not { } mountNode)
            return false;
        return BeginFastTravel(mountNode, entry.MountKey, destination) is not null;
    }

    public static void AttachDoorGun(string mountRefKey, string weaponKey) =>
        ActorMountState.Current.AttachDoorGun(mountRefKey, weaponKey);

    public static bool TryFireDoorGun(string riderRefKey, Vector3 aimDirection)
    {
        if (!ActorMountState.Current.RecordDoorGunShot(riderRefKey, ToNumerics(aimDirection), out var fired) || fired is null)
            return false;
        DoorGunFired?.Invoke(fired);
        return true;
    }

    public static VertibirdTravelRoute? BeginFastTravel(
        Node3D mountNode,
        string mountRefKey,
        Vector3 destination,
        float speedMetersPerSecond = VertibirdTravelRoute.DefaultCruiseSpeedMetersPerSecond,
        float cruiseAltitudeMeters = VertibirdTravelRoute.DefaultCruiseAltitudeMeters,
        IReadOnlyList<Vector3>? intermediateWaypoints = null)
    {
        if (!GodotObject.IsInstanceValid(mountNode) || !mountNode.IsInsideTree()) return null;
        List<Num>? waypoints = null;
        if (intermediateWaypoints is { Count: > 0 })
        {
            waypoints = new List<Num>(intermediateWaypoints.Count);
            for (int i = 0; i < intermediateWaypoints.Count; i++)
                waypoints.Add(ToNumerics(intermediateWaypoints[i]));
        }
        return ActorMountState.Current.BeginTravelRoute(
            mountRefKey,
            ToNumerics(mountNode.GlobalPosition),
            ToNumerics(destination),
            speedMetersPerSecond,
            cruiseAltitudeMeters,
            waypoints);
    }

    public static bool TickMount(Node3D mountNode, string mountRefKey, float delta)
    {
        if (!GodotObject.IsInstanceValid(mountNode) || !mountNode.IsInsideTree()) return false;
        var state = ActorMountState.Current;
        if (state.RouteOf(mountRefKey) is null || !state.AllowsFlying(mountRefKey))
        {
            CarryMountedRiders(mountNode, mountRefKey);
            return false;
        }
        float? ground = SampleGroundHeight(mountNode, mountNode.GlobalPosition);
        if (state.StepTravelRoute(mountRefKey, delta, ground) is not { } step) return false;
        mountNode.GlobalPosition = new Vector3(step.Position.X, step.Position.Y, step.Position.Z);
        ApplyOrientation(mountNode, step.YawRadians, step.PitchRadians, step.RollRadians);
        CarryMountedRiders(mountNode, mountRefKey);
        return step.Arrived;
    }

    public static void CarryMountedRiders(Node3D mountNode, string mountRefKey)
    {
        var riders = ActorMountState.Current.RidersOf(mountRefKey);
        if (riders.Count == 0 || !GodotObject.IsInstanceValid(mountNode) || !mountNode.IsInsideTree()) return;
        for (int i = 0; i < riders.Count; i++)
        {
            var entry = riders[i];
            var riderNode = entry.IsPlayer
                ? ActorRegistry.Player?.Node
                : ActorRegistry.Find(entry.RiderKey)?.Node;
            if (riderNode is null || !GodotObject.IsInstanceValid(riderNode) || !riderNode.IsInsideTree()) continue;
            var localOffset = new Vector3(entry.LocalSeatOffset.X, entry.LocalSeatOffset.Y, entry.LocalSeatOffset.Z);
            CarryRider(mountNode, riderNode, localOffset);
        }
    }

    public static void ApplyOrientation(Node3D node, float yawRadians, float pitchRadians, float rollRadians)
    {
        if (!float.IsFinite(yawRadians) || !float.IsFinite(pitchRadians) || !float.IsFinite(rollRadians)) return;
        node.GlobalRotation = new Vector3(pitchRadians, yawRadians, rollRadians);
    }

    public static float? SampleGroundHeight(Node3D node, Vector3 at)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return null;
        var world = node.GetWorld3D();
        if (world?.DirectSpaceState is not { } space) return null;
        var from = new Vector3(at.X, at.Y + DefaultClearanceRayHeight, at.Z);
        var to = new Vector3(at.X, at.Y - DefaultClearanceRayDepth, at.Z);
        using var query = PhysicsRayQueryParameters3D.Create(from, to);
        var exclude = new Godot.Collections.Array<Rid>();
        CollectColliderRids(node, exclude);
        query.Exclude = exclude;
        var hit = space.IntersectRay(query);
        if (hit.Count == 0 || !hit.TryGetValue("position", out var pos)) return null;
        var point = pos.AsVector3();
        return double.IsFinite(point.Y) ? (float)point.Y : null;
    }

    private static void CollectColliderRids(Node node, Godot.Collections.Array<Rid> exclude)
    {
        if (node is CollisionObject3D body) exclude.Add(body.GetRid());
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectColliderRids(node.GetChild(i), exclude);
    }

    private static void CarryRider(Node3D mountNode, Node3D riderNode, Vector3 localSeatOffset)
    {
        riderNode.GlobalPosition = mountNode.ToGlobal(localSeatOffset);
    }

    private static Num ToNumerics(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
