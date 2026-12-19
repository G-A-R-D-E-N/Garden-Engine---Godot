namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum ActorMovementQuery
{
    Sneaking,
    Running,
    Sprinting,
    WeaponDrawn,
}

public interface IActorMovementHost
{
    bool TryGet(string actorKey, ActorMovementQuery query, out bool value);
}

public sealed class ActorMovementNativeAdapters(IScriptHost host, EvidenceGate gate, IActorMovementHost movement)
{
    public const string SystemKey = "system.actormovement";

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("actormovement", SystemKey, "Actor", name);

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "player locomotion mode; no other actor has a movement mode",
        NativeTargetKind.EngineObject, null,
        Query("IsSneaking", ActorMovementQuery.Sneaking), Query("IsRunning", ActorMovementQuery.Running), Query("IsSprinting", ActorMovementQuery.Sprinting));

    private NativeBinding.Native Query(string name, ActorMovementQuery query) => new(Family(name), (receiver, arguments) =>
    {
        if (arguments.Count != 0) throw new InvalidOperationException($"Actor.{name} takes no arguments");
        var key = EnableNativeAdapters.RefKey(receiver);
        return movement.TryGet(key, query, out var value)
            ? PapyrusValue.FromBool(value)
            : throw new InvalidOperationException($"Actor.{name} is answered for the player only; {key} has no movement mode");
    });
}
}
