using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Placement;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceMovementHost
{
    private readonly Queue<string> _fastTravelRequests = new();
    private readonly Dictionary<string, (Node3D Node, ReferenceTranslationTrack Track)> _translations = new(StringComparer.OrdinalIgnoreCase);

    internal bool QueueFastTravel(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string key)
    {
        if (PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, key) is null
            && (session?.PersistentPositionOf(key) is not null || RadicleFormLookup.PlacementWithCell(key) is null))
            return false;
        _fastTravelRequests.Enqueue(key);
        return true;
    }

    internal void DrainFastTravel(SceneTree tree, GameSession session, Func<string, bool> isPlayerReference)
    {
        while (_fastTravelRequests.TryDequeue(out var destination))
        {
            if (PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, destination) is { } target
                && PapyrusReferenceLookup.FindPlayer(tree.Root) is PlayerController player)
            {
                player.TeleportTo(target.GlobalPosition, (float)target.GlobalRotation.Y);
            }
            else if (session.PersistentPositionOf(destination) is not null
                || !MoveReference(tree, session, isPlayerReference, PlayerIdentity.PlayerRefKey, destination, new double[3]))
            {
                GD.PushWarning($"[Papyrus] FastTravel to {destination} failed");
            }
        }
    }

    internal void ClearFastTravel() => _fastTravelRequests.Clear();

    internal void ClearTranslations() => _translations.Clear();

    internal bool MoveReference(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string mover, string target, double[] offsets)
    {
        if (isPlayerReference(mover))
        {
            if (PapyrusReferenceLookup.FindPlayer(tree.Root) is not PlayerController player) return false;
            if (RadicleFormLookup.PlacementWithCell(target) is not { } placed) return false;
            var at = new Vector3(placed.X + (float)offsets[0], placed.Z + (float)offsets[2], -(placed.Y + (float)offsets[1])) * WorldScale.Fo4ToGodot;
            var yaw = -placed.Heading;
            var route = PlayTravelRouter.PlanMove(PlayTravelHost.CurrentInteriorCell, placed.CellKey, placed.IsInterior, PlayTravelHost.CanTravel(placed.CellKey));
            if (route.Kind == MoveRouteKind.TravelToCell)
                return PlayTravelHost.TryTravel(route.TargetCellKey, new Transform3D(new Basis(Vector3.Up, yaw), at));
            if (route.Kind == MoveRouteKind.Refuse)
            {
                GD.PushWarning($"[Papyrus] MoveTo target {target} in cell {placed.CellKey ?? "(unknown)"} refused: no active travel host or compiled interior.");
                return false;
            }
            player.TeleportTo(at, yaw);
            return true;
        }
        if (ActorRegistry.Find(mover) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree())
        {
            if (!PapyrusReferenceLookup.TryResolveMoveTarget(tree, isPlayerReference, target, out var targetPos, out var targetYaw)) return false;
            var offset = new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;
            actor.Node.GlobalPosition = targetPos + offset;
            actor.Node.GlobalRotation = new Vector3(actor.Node.GlobalRotation.X, targetYaw, actor.Node.GlobalRotation.Z);
            return true;
        }
        if (ReferenceEnable.Find(mover) is { } placedNode)
        {
            if (!PapyrusReferenceLookup.TryResolveMoveTarget(tree, isPlayerReference, target, out var targetPos, out var targetYaw)) return false;
            var offset = new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;
            placedNode.GlobalPosition = targetPos + offset;
            placedNode.GlobalRotation = new Vector3(placedNode.GlobalRotation.X, targetYaw, placedNode.GlobalRotation.Z);
            return true;
        }
        if (session?.IsPersistent(mover) == true && PapyrusReferenceLookup.TryResolveMoveTarget(tree, isPlayerReference, target, out var persistedPos, out _))
        {
            var offset = new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;
            var moved = persistedPos + offset;
            return session.TrySetPersistentPosition(mover, moved.X * WorldScale.UnitsPerMeter, -moved.Z * WorldScale.UnitsPerMeter, moved.Y * WorldScale.UnitsPerMeter);
        }
        return false;
    }

    internal bool StartTranslation(string refKey, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotSpeed)
    {
        var node = ReferenceEnable.Find(refKey) ?? ActorRegistry.Find(refKey)?.Node;
        if (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return false;
        var start = node.GlobalPosition;
        var target = new Vector3((float)x, (float)z, -(float)y) * WorldScale.Fo4ToGodot;
        var speedMeters = (float)Math.Abs(speed) * WorldScale.Fo4ToGodot;
        _translations[PlayTravelRouter.NormalizeKey(refKey)] = (node, new ReferenceTranslationTrack(start.X, start.Y, start.Z, target.X, target.Y, target.Z, speedMeters));
        return true;
    }

    internal void StopTranslation(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        _translations.Remove(PlayTravelRouter.NormalizeKey(refKey));
    }

    internal void TickTranslations(SceneTree tree, double delta, Action<Node3D> onCompleted)
    {
        if (_translations.Count == 0) return;
        var player = PapyrusReferenceLookup.FindPlayer(tree.Root) as PlayerController;
        List<(string Key, Node3D Node)>? completed = null;
        foreach (var entry in _translations.ToList())
        {
            var (node, track) = entry.Value;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            {
                _translations.Remove(entry.Key);
                continue;
            }
            bool carryPlayer = player is not null && IsPlayerOnTranslatedPlatform(player, node);
            var step = track.Step(delta);
            node.GlobalPosition = new Vector3(step.X, step.Y, step.Z);
            if (carryPlayer && player is not null)
            {
                player.GlobalPosition += new Vector3(step.DeltaX, step.DeltaY, step.DeltaZ);
            }
            if (step.Completed)
            {
                _translations.Remove(entry.Key);
                completed ??= new List<(string, Node3D)>();
                completed.Add((entry.Key, node));
            }
        }
        if (completed is null) return;
        foreach (var (_, node) in completed)
            onCompleted(node);
    }

    private static bool IsPlayerOnTranslatedPlatform(PlayerController player, Node3D platform)
    {
        if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree() || !player.IsOnFloor()) return false;
        for (int i = 0; i < player.GetSlideCollisionCount(); i++)
        {
            var collision = player.GetSlideCollision(i);
            if (collision.GetCollider() is not Node collider) continue;
            bool belongs = collider == platform || platform.IsAncestorOf(collider);
            if (ReferenceTranslationTrack.IsRiderOnPlatform(true, belongs, collision.GetNormal().Dot(Vector3.Up),
                Math.Cos(player.FloorMaxAngle), player.Velocity.Y)) return true;
        }
        return false;
    }
}
