using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IActorCombatControl
{
    bool IsLive(string actorKey);
    bool Kill(string actorKey, string? killerKey);
    bool Resurrect(string actorKey);
    bool TryIsInCombat(string actorKey, out bool value);
    string? CombatTarget(string actorKey);
    bool StartCombat(string actorKey, string targetKey);
    void StopCombat(string actorKey);
    bool StopCombatAgainst(string actorKey);
    string? Killer(string actorKey);
    bool TryIsUnconscious(string actorKey, out bool value);
    bool SetUnconscious(string actorKey, bool unconscious, out bool changed);
}

public sealed class ActorCombatControlNativeAdapters(IScriptHost host, EvidenceGate gate, IActorCombatControl control)
{
    public const string SystemKey = "system.actorcombat";

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("actorcombat", SystemKey, "Actor", name);

    public static readonly GameplayNativeFamily KillFamily = Family("Kill");
    public static readonly GameplayNativeFamily ResurrectFamily = Family("Resurrect");
    public static readonly GameplayNativeFamily IsInCombatFamily = Family("IsInCombat");
    public static readonly GameplayNativeFamily GetCombatTargetFamily = Family("GetCombatTarget");
    public static readonly GameplayNativeFamily StopCombatFamily = Family("StopCombat");
    public static readonly GameplayNativeFamily StopCombatAlarmFamily = Family("StopCombatAlarm");
    public static readonly GameplayNativeFamily GetKillerFamily = Family("GetKiller");
    public static readonly GameplayNativeFamily IsUnconsciousFamily = Family("IsUnconscious");
    public static readonly GameplayNativeFamily SetUnconsciousFamily = Family("SetUnconscious");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "the live actor state, combat brain and aggro of the receiver",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(KillFamily, Kill),
        new NativeBinding.Native(ResurrectFamily, Resurrect),
        new NativeBinding.Native(IsInCombatFamily, IsInCombat),
        new NativeBinding.Native(GetCombatTargetFamily, GetCombatTarget),
        new NativeBinding.Native(StopCombatFamily, StopCombat),
        new NativeBinding.Native(StopCombatAlarmFamily, StopCombatAlarm),
        new NativeBinding.Native(GetKillerFamily, GetKiller),
        new NativeBinding.Native(IsUnconsciousFamily, IsUnconscious),
        new NativeBinding.Native(SetUnconsciousFamily, SetUnconscious));

    private static string Receiver(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, string name, int most)
    {
        if (arguments.Count > most) throw new InvalidOperationException($"Actor.{name} takes at most {most} arguments");
        return EnableNativeAdapters.RefKey(receiver);
    }

    private string Live(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, string name)
    {
        var key = Receiver(receiver, arguments, name, 0);
        return control.IsLive(key) ? key : throw new InvalidOperationException($"Actor.{name} reached no live actor state");
    }

    private static PapyrusValue Actor(string? key) =>
        key is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Actor" });

    private PapyrusValue Kill(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var key = Receiver(receiver, arguments, "Kill", 1);
        var killer = arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.None ? EnableNativeAdapters.RefKey(arguments[0]) : null;
        if (!control.Kill(key, killer)) throw new InvalidOperationException("Actor.Kill reached no live actor state");
        return PapyrusValue.None;
    }

    private PapyrusValue Resurrect(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (!control.Resurrect(Receiver(receiver, arguments, "Resurrect", 0))) throw new InvalidOperationException("Actor.Resurrect reached no live actor state");
        return PapyrusValue.None;
    }

    private PapyrusValue IsInCombat(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        PapyrusValue.FromBool(control.TryIsInCombat(Live(receiver, arguments, "IsInCombat"), out var value) && value);

    private PapyrusValue GetCombatTarget(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        Actor(control.CombatTarget(Live(receiver, arguments, "GetCombatTarget")));

    private PapyrusValue StopCombat(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        control.StopCombat(Live(receiver, arguments, "StopCombat"));
        return PapyrusValue.None;
    }

    private PapyrusValue StopCombatAlarm(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (!control.StopCombatAgainst(Receiver(receiver, arguments, "StopCombatAlarm", 0)))
            throw new InvalidOperationException("Actor.StopCombatAlarm reached no live actor state");
        return PapyrusValue.None;
    }

    private PapyrusValue GetKiller(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        Actor(control.Killer(Live(receiver, arguments, "GetKiller")));

    private PapyrusValue IsUnconscious(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        PapyrusValue.FromBool(control.TryIsUnconscious(Live(receiver, arguments, "IsUnconscious"), out var value) && value);

    private PapyrusValue SetUnconscious(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var key = Receiver(receiver, arguments, "SetUnconscious", 1);
        if (arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Bool) throw new InvalidOperationException("Actor.SetUnconscious takes a bool");
        var on = arguments.Count == 0 || arguments[0].Flag;
        if (!control.SetUnconscious(key, on, out var changed)) throw new InvalidOperationException("Actor.SetUnconscious reached no live actor state");
        return PapyrusValue.FromBool(changed);
    }
}
