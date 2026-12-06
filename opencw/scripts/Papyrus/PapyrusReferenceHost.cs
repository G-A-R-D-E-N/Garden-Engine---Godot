using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceHost(Node hostNode, Func<GameSession?> getSession, Func<string, bool> isPlayerReference)
{
    private readonly PapyrusReferenceMovementHost _movement = new();
    private readonly PapyrusScriptSoundHost _sounds = new();
    private double? _lastGameHours;

    private GameSession? Session => getSession();

    internal DeferredActivations? Activations { get; set; }

    internal ReferenceItemEvents? ItemEvents { get; set; }

    internal static Node3D? FindPlayer(Node node) => PapyrusReferenceLookup.FindPlayer(node);

    internal static MapMarkerState? ReadMapMarker(string key) => PapyrusReferenceLookup.ReadMapMarker(key);

    internal bool QueueFastTravel(string key) =>
        _movement.QueueFastTravel(hostNode.GetTree(), Session, isPlayerReference, key);

    internal bool ActivateDefault(string refKey, PapyrusValue activator, bool bypassBlock) =>
        PapyrusReferenceQueryHost.ActivateDefault(hostNode, isPlayerReference, refKey, activator, bypassBlock);

    internal void DrainFastTravel(GameSession session) => _movement.DrainFastTravel(hostNode.GetTree(), session, isPlayerReference);

    internal void ResetGameTimerClock() => _lastGameHours = EnvironmentController.Active?.Clock.TotalHours;

    internal void MarkGameClock(double hours) => _lastGameHours ??= hours;

    internal void ClearGameClock() => _lastGameHours = null;

    internal void ClearFastTravel() => _movement.ClearFastTravel();

    internal void ClearTranslations() => _movement.ClearTranslations();

    internal (double X, double Y, double Z)? ReferencePosition(string refKey) =>
        PapyrusReferenceLookup.ReferencePosition(hostNode.GetTree(), Session, isPlayerReference, refKey);

    internal bool MoveReference(string mover, string target, double[] offsets) =>
        _movement.MoveReference(hostNode.GetTree(), Session, isPlayerReference, mover, target, offsets);

    internal bool IsReference3DLoaded(string refKey) =>
        PapyrusReferenceLookup.IsReference3DLoaded(hostNode.GetTree(), isPlayerReference, refKey);

    internal bool StartReferenceTranslation(string refKey, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotSpeed) =>
        _movement.StartTranslation(refKey, x, y, z, rx, ry, rz, speed, maxRotSpeed);

    internal void StopReferenceTranslation(string refKey) => _movement.StopTranslation(refKey);

    internal void TickReferenceTranslations(double delta) =>
        _movement.TickTranslations(hostNode.GetTree(), delta, OnTranslationCompleted);

    internal int PlayScriptSound(string soundKey, string? sourceKey) => PlayScriptSound(soundKey, sourceKey, out _);

    internal int PlayScriptSound(string soundKey, string? sourceKey, out AudioStreamPlayer? player) =>
        _sounds.Play(hostNode, soundKey, sourceKey, out player);

    internal bool StopScriptSound(int instanceId) => _sounds.Stop(instanceId);

    internal void ClearScriptSounds() => _sounds.Clear();

    internal bool PlayActorIdle(string actorKey, string idleKey) =>
        PapyrusActorIdleHost.PlayActorIdle(hostNode, isPlayerReference, actorKey, idleKey);

    internal bool PlayActorIdleWithTarget(string actorKey, string idleKey, string targetKey) =>
        PapyrusActorIdleHost.PlayActorIdleWithTarget(hostNode, isPlayerReference, actorKey, idleKey, targetKey);

    internal IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey) =>
        PapyrusReferenceQueryHost.CombatTargetsOf(actorKey);

    internal bool IsWithinBuildableArea(string workshopKey, string targetKey) =>
        PapyrusReferenceQueryHost.IsWithinBuildableArea(hostNode.GetTree(), Session, isPlayerReference, workshopKey, targetKey);

    private void OnTranslationCompleted(Node3D node)
    {
        if (Session is not null && PapyrusReferenceLookup.TryOwner(node, out var owner))
            Session.TranslationComplete(owner);
    }

    internal double? ElapsedGameHours()
    {
        if (EnvironmentController.Active?.Clock is not { } clock) { _lastGameHours = null; return null; }
        var now = clock.TotalHours;
        var hours = _lastGameHours is { } last ? Math.Max(0, now - last) : 0;
        _lastGameHours = now;
        return hours;
    }
}
