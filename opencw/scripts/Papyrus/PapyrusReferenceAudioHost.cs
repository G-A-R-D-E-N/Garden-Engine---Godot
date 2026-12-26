using System;
using Godot;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceAudioHost(Node hostNode, Func<string, bool> isPlayerReference, AttackTiming attackTiming)
{
    private readonly PapyrusScriptSoundHost _sounds = new();
    private readonly PapyrusReferenceAnimationHost _animations = new(attackTiming);

    internal ReferenceAnimations AnimationPlayback => _animations.AnimationPlayback;

    internal AnimationEventRouter AnimationEvents => _animations.AnimationEvents;

    internal void TickAnimationPlayback(IScriptHost host, double delta) => _animations.Tick(host, delta);

    internal void ClearPoseSink() => _animations.ClearPoseSink();

    internal int PlayScriptSound(string soundKey, string? sourceKey) => PlayScriptSound(soundKey, sourceKey, out _);

    internal int PlayScriptSound(string soundKey, string? sourceKey, out AudioStreamPlayer? player) =>
        _sounds.Play(hostNode, SoundSource(sourceKey), soundKey, sourceKey, out player);

    private Node3D? SoundSource(string? sourceKey) =>
        sourceKey is { Length: > 0 } key && !isPlayerReference(key) ? PapyrusReferenceLookup.LiveTravelTarget(hostNode.GetTree(), isPlayerReference, key) : null;

    internal bool StopScriptSound(int instanceId) => _sounds.Stop(instanceId);

    internal bool SetScriptSoundVolume(int instanceId, float volume) => _sounds.SetVolume(instanceId, volume);

    internal void ClearScriptSounds() => _sounds.Clear();

    internal bool SetActorLookAt(string actorKey, string? targetKey) =>
        hostNode.IsInsideTree() && PapyrusActorPresentationHost.SetLookAt(hostNode.GetTree(), isPlayerReference, actorKey, targetKey);

    internal bool PlayActorIdle(string actorKey, string idleKey) =>
        PapyrusActorIdleHost.PlayActorIdle(hostNode, isPlayerReference, actorKey, idleKey);

    internal bool PlayActorIdleAction(string actorKey, string actionKey, string? targetKey) =>
        PapyrusActorIdleHost.PlayActorIdleAction(hostNode, isPlayerReference, actorKey, actionKey, targetKey);

    internal bool PlayActorIdleWithTarget(string actorKey, string idleKey, string targetKey) =>
        PapyrusActorIdleHost.PlayActorIdleWithTarget(hostNode, isPlayerReference, actorKey, idleKey, targetKey);
}
