using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceHost : IReferenceTransformHost
{
    private readonly Node _hostNode;
    private readonly Func<GameSession?> _getSession;
    private readonly Func<string, bool> _isPlayerReference;
    private readonly PapyrusReferenceMovementHost _movement = new();
    private readonly PapyrusScriptSoundHost _sounds = new();
    private readonly PapyrusReferenceAnimationHost _animations;
    private readonly PapyrusReferenceClock _clock = new();

    internal PapyrusReferenceHost(Node hostNode, Func<GameSession?> getSession, Func<string, bool> isPlayerReference, AttackTiming attackTiming)
    {
        _hostNode = hostNode;
        _getSession = getSession;
        _isPlayerReference = isPlayerReference;
        _animations = new PapyrusReferenceAnimationHost(attackTiming);
        Audio = new PapyrusReferenceAudioHost(hostNode, isPlayerReference, attackTiming);
    }

    internal PapyrusReferenceAudioHost Audio { get; }
    private GameSession? Session => _getSession();

    internal DeferredActivations? Activations { get; set; }

    internal ReferenceItemEvents? ItemEvents { get; set; }

    internal bool QueueManualPickup(string containerRefKey, string itemKey, int count, string? sourceRefKey, string? itemReference)
    {
        if (ItemEvents is null || string.IsNullOrWhiteSpace(containerRefKey) || string.IsNullOrWhiteSpace(itemKey)) return false;
        var dropped = ItemEvents.Dropped;
        ItemEvents.ItemMoved(sourceRefKey, containerRefKey, itemKey, count, itemReference);
        return ItemEvents.Dropped == dropped;
    }

    internal ReferenceAnimations AnimationPlayback => _animations.AnimationPlayback;

    internal AnimationEventRouter AnimationEvents => _animations.AnimationEvents;

    internal void TickAnimationPlayback(IScriptHost host, double delta) => _animations.Tick(host, delta);

    internal void ClearPoseSink() => _animations.ClearPoseSink();

    internal static Node3D? FindPlayer(Node node) => PapyrusReferenceLookup.FindPlayer(node);

    internal static MapMarkerState? ReadMapMarker(string key) => PapyrusReferenceLookup.ReadMapMarker(key);

    internal static (bool Definitive, MapMarkerState? State) TryReadMapMarker(string key) => PapyrusReferenceLookup.TryReadMapMarker(key);

    internal IReadOnlyList<DeferredActivations.PendingSnapshot>? CaptureActivations() => Activations?.CapturePending();

    internal void RestoreActivations(IReadOnlyList<DeferredActivations.PendingSnapshot>? saved) => Activations?.RestorePending(saved ?? []);

    internal bool QueueFastTravel(string key) =>
        _movement.QueueFastTravel(_hostNode.GetTree(), Session, _isPlayerReference, key);
    internal bool QueueScriptedFastTravel(string key) =>
        _movement.QueueScriptedFastTravel(_hostNode.GetTree(), Session, _isPlayerReference, key);

    internal bool ActivateDefault(string refKey, PapyrusValue activator, bool bypassBlock) =>
        PapyrusReferenceQueryHost.ActivateDefault(_hostNode, _isPlayerReference, refKey, activator, bypassBlock);

    internal void DrainFastTravel(GameSession session) => _movement.DrainFastTravel(_hostNode.GetTree(), session, _isPlayerReference);

    internal void ResetGameTimerClock() => _clock.Reset();

    internal void MarkGameClock(double hours) => _clock.Mark(hours);

    internal void ClearGameClock() => _clock.Clear();

    internal void ClearFastTravel() => _movement.ClearFastTravel();

    internal void ClearTranslations() => _movement.ClearTranslations();

    internal double? CaptureGameClock() => _clock.Capture();

    internal void RestoreGameClock(double? hours) => _clock.Restore(hours);

    internal object? CaptureTranslations() => _movement.CaptureTranslations();

    internal void RestoreTranslations(object? snapshot) => _movement.RestoreTranslations(snapshot);

    internal (double X, double Y, double Z)? ReferencePosition(string refKey) =>
        PapyrusReferenceLookup.ReferencePosition(_hostNode.GetTree(), Session, _isPlayerReference, refKey)
        ?? MovedReferenceNodes.PositionOf(refKey);

    internal bool MoveReference(string mover, string target, double[] offsets)
    {
        var tree = _hostNode.GetTree();
        bool Move() => _movement.MoveReference(tree, Session, _isPlayerReference, mover, target, offsets);
        if (_isPlayerReference(mover) || MovedReferenceNodes.Read(mover) is not { } placed) return Move();
        if (!Movable(placed)) return false;
        var node = ReferenceEnable.Find(mover);
        if (node is not null) MovedReferenceNodes.Stamp(node);
        var found = PapyrusReferenceLookup.TryResolveMoveTarget(tree, Session, _isPlayerReference, target, out var to);
        var moved = Move();
        if (!found) return moved;
        if (node is not null)
        {
            if (!moved) return false;
            MovedReferenceNodes.Keep(Session, placed, node, to.CellKey);
        }
        else
        {
            var at = to.Position / WorldScale.Fo4ToGodot;
            MovedReferenceNodes.Put(Session, placed, [at.X + offsets[0], -at.Z + offsets[1], at.Y + offsets[2]],
                to.Yaw is { } yaw ? [placed.Pose.Rx, placed.Pose.Ry, -yaw] : null, to.CellKey, detached: true);
        }
        ShowMoved(mover);
        return true;
    }

    public bool SetPosition(string refKey, double x, double y, double z)
    {
        var at = new Vector3((float)x, (float)z, -(float)y) * WorldScale.Fo4ToGodot;
        if (_isPlayerReference(refKey)) return PlacePlayer(at, null);
        if (LoadedActor(refKey) is { } actor)
        {
            actor.GlobalPosition = at;
            CompanionCarry.ScriptMoved(actor);
            return true;
        }
        if (MovedReferenceNodes.Read(refKey) is { } placed)
        {
            if (!Movable(placed)) return false;
            MovedReferenceNodes.Put(Session, placed, [x, y, z], null, null);
            ShowMoved(refKey);
            return true;
        }
        return Session is { } session && session.IsPersistent(refKey)
            && session.TrySetPersistentPosition(refKey, x, y, z,
                session.PersistentCellOf(refKey) ?? RadicleFormLookup.PlacementWithCell(refKey)?.CellKey);
    }

    public bool SetAngle(string refKey, double x, double y, double z)
    {
        double[] radians = [double.DegreesToRadians(x), double.DegreesToRadians(y), double.DegreesToRadians(z)];
        var yaw = -(float)radians[2];
        if (_isPlayerReference(refKey)) return PlacePlayer(null, yaw);
        if (LoadedActor(refKey) is { } actor)
        {
            actor.GlobalRotation = new Vector3(actor.GlobalRotation.X, yaw, actor.GlobalRotation.Z);
            return true;
        }
        if (MovedReferenceNodes.Read(refKey) is not { } placed || !Movable(placed)) return false;
        MovedReferenceNodes.Put(Session, placed, null, radians, null);
        ShowMoved(refKey);
        return true;
    }

    public bool SetScale(string refKey, double scale)
    {
        if (_isPlayerReference(refKey) || MovedReferenceNodes.Read(refKey) is not { } placed) return false;
        MovedReferences.Change(placed.Key, placed.BaseKey, placed.Pose, row => row with { Scale = MovedReferences.StoredScale(scale) });
        ShowMoved(refKey);
        return true;
    }

    public double? ScaleOf(string refKey) => MovedReferences.Find(refKey)?.Scale ?? MovedReferenceNodes.RecordScale(refKey);

    public string? ResolveAlias(string questKey, int aliasId) => Session?.ResolveQuestAlias?.Invoke(questKey, aliasId);

    public void Warn(string message) => PapyrusBinderLog.Warn(message);

    private void ShowMoved(string refKey)
    {
        if (ReferenceEnable.Find(refKey) is { } node) MovedReferenceNodes.Refresh(node, refKey);
        MovedReferenceNodes.Arrive(_hostNode.GetTree(), refKey);
    }

    private bool PlacePlayer(Vector3? at, float? yaw)
    {
        if (AutosaveCellResetHost.PlayerDead || FindPlayer(_hostNode.GetTree().Root) is not PlayerController player) return false;
        PapyrusReferenceMovementHost.TeleportPlayer(player, at ?? player.GlobalPosition, yaw ?? (float)player.GlobalRotation.Y, carryCompanions: false);
        return true;
    }

    private static Node3D? LoadedActor(string refKey) =>
        ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree() ? actor.Node : null;

    private static bool Movable(PlacedObject placed)
    {
        if (!placed.Movable) GD.PushWarning($"[Papyrus] {placed.Key}: a reference to a {placed.BaseSignature} base cannot be moved");
        return placed.Movable;
    }

    internal bool IsReference3DLoaded(string refKey) =>
        PapyrusReferenceLookup.IsReference3DLoaded(_hostNode.GetTree(), _isPlayerReference, refKey);

    internal bool? SeesReference(string viewer, string target, string viewerNode, string targetNode) =>
        LoadedPair(viewer, target)
            ? PapyrusStartupHookHost.HasDirectLos(_hostNode, _isPlayerReference, viewer, target, viewerNode, targetNode)
            : null;

    private bool LoadedPair(string viewer, string target) => IsReference3DLoaded(viewer) && IsReference3DLoaded(target);

    internal bool StartReferenceTranslation(string refKey, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotSpeed) =>
        StartReferenceTranslationInternal(refKey, x, y, z, rx, ry, rz, speed, maxRotSpeed, 0.0, useSpline: false);

    internal bool StartReferenceSplineTranslation(string refKey, double x, double y, double z, double rx, double ry, double rz, double tangentMagnitude, double speed, double maxRotSpeed) =>
        StartReferenceTranslationInternal(refKey, x, y, z, rx, ry, rz, speed, maxRotSpeed, tangentMagnitude, useSpline: true);

    internal bool StartReferenceTranslationToRef(string refKey, string targetRefKey, double speed, double maxRotSpeed) =>
        StartReferenceTranslationToRefInternal(refKey, targetRefKey, 0.0, speed, maxRotSpeed, useSpline: false);

    internal bool StartReferenceSplineTranslationToRef(string refKey, string targetRefKey, double tangentMagnitude, double speed, double maxRotSpeed) =>
        StartReferenceTranslationToRefInternal(refKey, targetRefKey, tangentMagnitude, speed, maxRotSpeed, useSpline: true);

    private bool StartReferenceTranslationInternal(string refKey, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotSpeed, double tangentMagnitude, bool useSpline)
    {
        var placed = _isPlayerReference(refKey) ? null : MovedReferenceNodes.Read(refKey);
        if (placed is not null && ReferenceEnable.Find(refKey) is { } node) MovedReferenceNodes.Stamp(node);
        var started = _movement.StartTranslation(refKey, x, y, z, rx, ry, rz, speed, maxRotSpeed, tangentMagnitude, useSpline);
        if (!started)
        {
            QueueTranslationFailed(refKey);
            return false;
        }
        if (placed is null) return true;
        // The target is stored at once so a save taken mid-motion restores the finished move.
        MovedReferenceNodes.Put(Session, placed, [x, y, z],
            [double.DegreesToRadians(rx), double.DegreesToRadians(ry), double.DegreesToRadians(rz)], null);
        return true;
    }

    private bool StartReferenceTranslationToRefInternal(string refKey, string targetRefKey, double tangentMagnitude, double speed, double maxRotSpeed, bool useSpline)
    {
        if (!_movement.TryResolveTranslationTarget(_hostNode.GetTree(), Session, _isPlayerReference, targetRefKey, out var target))
        {
            QueueTranslationFailed(refKey);
            return false;
        }
        return StartReferenceTranslationInternal(refKey, target.X, target.Y, target.Z, target.RxDeg, target.RyDeg, target.RzDeg, speed, maxRotSpeed, tangentMagnitude, useSpline);
    }

    private void QueueTranslationFailed(string refKey)
    {
        var session = Session;
        if (session is null || !TryOwnerByKey(refKey, out var owner)) return;
        Callable.From(() =>
        {
            if (ReferenceEquals(Session, session) && GodotObject.IsInstanceValid(_hostNode) && _hostNode.IsInsideTree())
                session.TranslationFailed(owner);
        }).CallDeferred();
    }

    internal void StopReferenceTranslation(string refKey)
    {
        _movement.StopTranslation(refKey);
        if (ReferenceEnable.Find(refKey) is { } node && MovedReferences.Find(refKey) is not null
            && MovedReferenceNodes.Read(refKey) is { } placed)
        {
            MovedReferenceNodes.Stamp(node);
            MovedReferenceNodes.Keep(Session, placed, node, null);
        }
    }

    internal void TickReferenceTranslations(double delta) =>
        _movement.TickTranslations(_hostNode.GetTree(), Session, delta, OnTranslationCompleted, OnTranslationAlmostCompleted, OnTranslationFailed);

    internal int PlayScriptSound(string soundKey, string? sourceKey) => PlayScriptSound(soundKey, sourceKey, out _);

    internal int PlayScriptSound(string soundKey, string? sourceKey, out AudioStreamPlayer? player) =>
        _sounds.Play(_hostNode, SoundSource(sourceKey), soundKey, sourceKey, out player);

    private Node3D? SoundSource(string? sourceKey) =>
        sourceKey is { Length: > 0 } key && !_isPlayerReference(key)
            ? PapyrusReferenceLookup.LiveTravelTarget(_hostNode.GetTree(), _isPlayerReference, key)
            : null;

    internal bool StopScriptSound(int instanceId) => _sounds.Stop(instanceId);

    internal void ClearScriptSounds() => _sounds.Clear();

    internal bool SetActorLookAt(string actorKey, string? targetKey) =>
        Ready() && PapyrusActorPresentationHost.SetLookAt(_hostNode.GetTree(), _isPlayerReference, actorKey, targetKey);

    internal bool SetActorHeadTracking(string actorKey, bool enabled) =>
        Ready() && PapyrusActorPresentationHost.SetHeadTracking(_hostNode.GetTree(), _isPlayerReference, actorKey, enabled);

    internal bool SetActorExpression(string actorKey, int moodIndex, double strength) =>
        Ready() && PapyrusActorPresentationHost.SetExpression(_hostNode.GetTree(), _isPlayerReference, actorKey, moodIndex, strength);

    internal bool ClearActorExpression(string actorKey) =>
        Ready() && PapyrusActorPresentationHost.ClearExpression(_hostNode.GetTree(), _isPlayerReference, actorKey);

    private bool Ready() => _hostNode.IsInsideTree();

    internal bool PlayActorIdle(string actorKey, string idleKey) =>
        PapyrusActorIdleHost.PlayActorIdle(_hostNode, _isPlayerReference, actorKey, idleKey);

    internal bool PlayActorIdleWithTarget(string actorKey, string idleKey, string targetKey) =>
        PapyrusActorIdleHost.PlayActorIdleWithTarget(_hostNode, _isPlayerReference, actorKey, idleKey, targetKey);

    internal IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey) =>
        PapyrusReferenceQueryHost.CombatTargetsOf(actorKey);

    internal bool IsWithinBuildableArea(string workshopKey, string targetKey) =>
        PapyrusReferenceQueryHost.IsWithinBuildableArea(_hostNode.GetTree(), Session, _isPlayerReference, workshopKey, targetKey);

    private void OnTranslationCompleted(Node3D node)
    {
        if (node.HasMeta("fo4_form_key")) MovedReferenceNodes.Refresh(node, node.GetMeta("fo4_form_key").AsString());
        if (Session is not null && PapyrusReferenceLookup.TryOwner(node, out var owner))
            Session.TranslationComplete(owner);
    }

    private void OnTranslationAlmostCompleted(Node3D node)
    {
        if (Session is not null && PapyrusReferenceLookup.TryOwner(node, out var owner))
            Session.TranslationAlmostComplete(owner);
    }

    private void OnTranslationFailed(string refKey, Node3D? node)
    {
        if (Session is null) return;
        if (node is not null && GodotObject.IsInstanceValid(node) && PapyrusReferenceLookup.TryOwner(node, out var liveOwner))
            Session.TranslationFailed(liveOwner);
        else if (TryOwnerByKey(refKey, out var owner))
            Session.TranslationFailed(owner);
    }

    private static bool TryOwnerByKey(string refKey, out OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId owner)
    {
        owner = default;
        var live = ReferenceEnable.Find(refKey) ?? ActorRegistry.Find(refKey)?.Node;
        if (live is not null && GodotObject.IsInstanceValid(live) && PapyrusReferenceLookup.TryOwner(live, out owner))
            return true;
        if (MovedReferenceNodes.Read(refKey) is { } placed)
        {
            owner = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference(placed.BaseKey, placed.Key);
            return true;
        }
        if (RadicleFormLookup.ActorBase(refKey) is { } baseKey)
        {
            owner = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference(baseKey, refKey);
            return true;
        }
        return false;
    }

    internal double? ElapsedGameHours() => _clock.ElapsedHours();
}
