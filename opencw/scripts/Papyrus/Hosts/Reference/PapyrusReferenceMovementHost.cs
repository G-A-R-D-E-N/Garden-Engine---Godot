using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Placement;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceMovementHost
{
    private readonly Queue<string> _fastTravelRequests = new();
    private readonly Dictionary<string, (Node3D Node, ReferenceTranslationTrack Track, NavAabb? StartBounds)> _translations = new(StringComparer.OrdinalIgnoreCase);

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
                PapyrusRuntime.Find(player)?.PlayerSession.RaisePlayerTeleport((long)Engine.GetProcessFrames());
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

    internal object? CaptureTranslations() =>
        _translations.ToDictionary(entry => entry.Key, entry => (entry.Value.Node, entry.Value.Track, entry.Value.StartBounds), StringComparer.OrdinalIgnoreCase);

    internal void RestoreTranslations(object? snapshot)
    {
        _translations.Clear();
        if (snapshot is not Dictionary<string, (Node3D Node, ReferenceTranslationTrack Track, NavAabb? StartBounds)> saved) return;
        foreach (var entry in saved)
            if (GodotObject.IsInstanceValid(entry.Value.Node)) _translations[entry.Key] = entry.Value;
    }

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
            PapyrusRuntime.Find(player)?.PlayerSession.RaisePlayerTeleport((long)Engine.GetProcessFrames());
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
            var prevBounds = NavObstacleBinder.MeasureWorldBounds(placedNode);
            var offset = new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;
            placedNode.GlobalPosition = targetPos + offset;
            placedNode.GlobalRotation = new Vector3(placedNode.GlobalRotation.X, targetYaw, placedNode.GlobalRotation.Z);
            if (ActorRegistry.Find(mover) is null)
                NavService.NotifyNodeMoved(placedNode, PlayTravelRouter.NormalizeKey(mover), prevBounds);
            return true;
        }
        if (SpawnUnloadedActor(tree, isPlayerReference, mover, target, offsets)) return true;
        if (session?.IsPersistent(mover) == true && PapyrusReferenceLookup.TryResolveMoveTarget(tree, isPlayerReference, target, out var persistedPos, out _))
        {
            var offset = new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;
            var moved = persistedPos + offset;
            return session.TrySetPersistentPosition(mover, moved.X * WorldScale.UnitsPerMeter, -moved.Z * WorldScale.UnitsPerMeter, moved.Y * WorldScale.UnitsPerMeter);
        }
        return false;
    }

    // Requires: the puppet lives in the companion holder, which frees it on the next cell travel.
    private static bool SpawnUnloadedActor(SceneTree tree, Func<string, bool> isPlayerReference, string mover, string target, double[] offsets)
    {
        if (CompanionCarry.Holder is not { } holder || !holder.IsInsideTree() || !ActorEnableState.IsEnabled(mover)
            || RadicleFormLookup.ActorBase(mover) is not { } baseKey
            || RadicleFormLookup.PlacementWithCell(target) is not { } placed
            || !PlayTravelRouter.SpawnsUnloadedActor(PlayTravelHost.CurrentInteriorCell, placed.CellKey, placed.IsInterior)
            || !PapyrusReferenceLookup.TryResolveMoveTarget(tree, isPlayerReference, target, out var targetPos, out var targetYaw)) return false;
        var offset = new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;
        var puppet = NpcPuppetSpawner.Build(baseKey, baseKey, mover, NpcPuppetSpawner.SeedFor(mover), "MovedActor", holder,
            new Transform3D(new Basis(Vector3.Up, targetYaw), targetPos + offset), false);
        if (puppet is null) return false;
        NpcPuppetMeta.NotifyPuppetSpawned(puppet);
        return true;
    }

    internal bool StartTranslation(string refKey, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotSpeed)
    {
        var node = ReferenceEnable.Find(refKey) ?? ActorRegistry.Find(refKey)?.Node;
        if (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return false;
        StopTranslation(refKey);
        var start = node.GlobalPosition;
        var target = new Vector3((float)x, (float)z, -(float)y) * WorldScale.Fo4ToGodot;
        var speedMeters = (float)Math.Abs(speed) * WorldScale.Fo4ToGodot;
        var startBounds = NavObstacleBinder.MeasureWorldBounds(node);
        _translations[PlayTravelRouter.NormalizeKey(refKey)] = (node, new ReferenceTranslationTrack(start.X, start.Y, start.Z, target.X, target.Y, target.Z, speedMeters), startBounds);
        return true;
    }

    internal void StopTranslation(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        var key = PlayTravelRouter.NormalizeKey(refKey);
        if (!_translations.TryGetValue(key, out var active)) return;
        FinalizeTranslationNav(key, active.Node, active.StartBounds);
        _translations.Remove(key);
    }

    private static void FinalizeTranslationNav(string key, Node3D node, NavAabb? startBounds)
    {
        if (GodotObject.IsInstanceValid(node) && node.IsInsideTree() && !node.IsQueuedForDeletion() && ActorRegistry.Find(key) is null)
            NavService.NotifyNodeMoved(node, key, startBounds);
    }

    internal void TickTranslations(SceneTree tree, double delta, Action<Node3D> onCompleted)
    {
        if (_translations.Count == 0) return;
        var player = PapyrusReferenceLookup.FindPlayer(tree.Root) as PlayerController;
        List<(string Key, Node3D Node, NavAabb? PrevBounds)>? completed = null;
        foreach (var entry in _translations.ToList())
        {
            var (node, track, startBounds) = entry.Value;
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
                completed ??= new List<(string, Node3D, NavAabb?)>();
                completed.Add((entry.Key, node, startBounds));
            }
        }
        if (completed is null) return;
        foreach (var (key, node, startBounds) in completed)
        {
            FinalizeTranslationNav(key, node, startBounds);
            onCompleted(node);
        }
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
