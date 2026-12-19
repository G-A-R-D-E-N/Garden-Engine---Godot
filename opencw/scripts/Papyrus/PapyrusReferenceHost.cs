using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceHost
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
        ItemEvents.ItemAdded(containerRefKey, itemKey, count, sourceRefKey, itemReference);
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
        PapyrusReferenceLookup.ReferencePosition(_hostNode.GetTree(), Session, _isPlayerReference, refKey);

    internal bool MoveReference(string mover, string target, double[] offsets) =>
        _movement.MoveReference(_hostNode.GetTree(), Session, _isPlayerReference, mover, target, offsets);

    internal bool IsReference3DLoaded(string refKey) =>
        PapyrusReferenceLookup.IsReference3DLoaded(_hostNode.GetTree(), _isPlayerReference, refKey);

    internal bool? SeesReference(string viewer, string target, string viewerNode, string targetNode) =>
        LoadedPair(viewer, target)
            ? PapyrusStartupHookHost.HasDirectLos(_hostNode, _isPlayerReference, viewer, target, viewerNode, targetNode)
            : null;

    private bool LoadedPair(string viewer, string target) => IsReference3DLoaded(viewer) && IsReference3DLoaded(target);

    internal bool StartReferenceTranslation(string refKey, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotSpeed) =>
        _movement.StartTranslation(refKey, x, y, z, rx, ry, rz, speed, maxRotSpeed);

    internal void StopReferenceTranslation(string refKey) => _movement.StopTranslation(refKey);

    internal void TickReferenceTranslations(double delta) =>
        _movement.TickTranslations(_hostNode.GetTree(), delta, OnTranslationCompleted);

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
        if (Session is not null && PapyrusReferenceLookup.TryOwner(node, out var owner))
            Session.TranslationComplete(owner);
    }

    internal double? ElapsedGameHours() => _clock.ElapsedHours();
}
