namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum ActorBaseFlag
{
    Essential,
    Protected,
    Invulnerable,
    Unique,
}

public interface IActorBaseHost
{
    bool TryGetFlag(string baseKey, ActorBaseFlag flag, out bool value);
    bool TrySetFlag(string baseKey, ActorBaseFlag flag, bool value);
}

public sealed class ActorBaseNativeAdapters(IScriptHost host, EvidenceGate gate, IActorBaseHost actors)
{
    public const string SystemKey = "system.actorbase";

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("actorbase", SystemKey, "ActorBase", name);

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "base actor ACBS flags read from the NPC record and overridden in the live spawn path",
        NativeTargetKind.EngineObject, null,
        Setter("SetEssential", ActorBaseFlag.Essential), Setter("SetProtected", ActorBaseFlag.Protected), Setter("SetInvulnerable", ActorBaseFlag.Invulnerable),
        Getter("IsEssential", ActorBaseFlag.Essential), Getter("IsProtected", ActorBaseFlag.Protected), Getter("IsInvulnerable", ActorBaseFlag.Invulnerable),
        Getter("IsUnique", ActorBaseFlag.Unique));

    private NativeBinding.Native Setter(string name, ActorBaseFlag flag) => new(Family(name), (receiver, arguments) =>
    {
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException($"ActorBase.{name} takes at most one bool argument");
        var key = EnableNativeAdapters.ObjectKey(receiver);
        if (!actors.TrySetFlag(key, flag, arguments.Count == 0 || arguments[0].Flag))
            throw new InvalidOperationException($"ActorBase.{name} found no NPC record for {key}");
        return PapyrusValue.None;
    });

    private NativeBinding.Native Getter(string name, ActorBaseFlag flag) => new(Family(name), (receiver, arguments) =>
    {
        if (arguments.Count != 0) throw new InvalidOperationException($"ActorBase.{name} takes no arguments");
        var key = EnableNativeAdapters.ObjectKey(receiver);
        return actors.TryGetFlag(key, flag, out var value)
            ? PapyrusValue.FromBool(value)
            : throw new InvalidOperationException($"ActorBase.{name} found no NPC record for {key}");
    });
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public interface IActorRecordFacts
{
    bool TryLevelOf(string actorKey, out int level);
    bool TryRaceOf(string key, out string? race);
    bool TrySexOf(string baseKey, out int sex);
    bool TryIsChild(string actorKey, out bool child);
    bool TryLeveledBaseOf(string actorKey, out string? baseKey);
}

public sealed class ActorRecordNativeAdapters(IScriptHost host, EvidenceGate gate, IActorRecordFacts facts)
{
    public const string SystemKey = "system.actorrecord";

    private static GameplayNativeFamily Family(string script, string name) => NativeBinding.Family("actorrecord", SystemKey, script, name);

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "level from the live actor state, race, sex and leveled base from the NPC_ the actor spawned from",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(Family("Actor", "GetLevel"), GetLevel),
        new NativeBinding.Native(Family("Actor", "GetRace"), (receiver, arguments) => GetRace("Actor.GetRace", receiver, arguments, true)),
        new NativeBinding.Native(Family("ActorBase", "GetRace"), (receiver, arguments) => GetRace("ActorBase.GetRace", receiver, arguments, false)),
        new NativeBinding.Native(Family("ActorBase", "GetSex"), GetSex),
        new NativeBinding.Native(Family("Actor", "IsChild"), IsChild),
        new NativeBinding.Native(Family("Actor", "GetLeveledActorBase"), GetLeveledActorBase));

    private PapyrusValue GetLevel(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var key = Key("Actor.GetLevel", receiver, arguments, true);
        return facts.TryLevelOf(key, out var level) ? PapyrusValue.FromInt(level) : throw Unreadable("Actor.GetLevel", key);
    }

    private PapyrusValue GetRace(string name, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool reference)
    {
        var key = Key(name, receiver, arguments, reference);
        return facts.TryRaceOf(key, out var race) ? Form(race, "Race") : throw Unreadable(name, key);
    }

    private PapyrusValue GetSex(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var key = Key("ActorBase.GetSex", receiver, arguments, false);
        return facts.TrySexOf(key, out var sex) ? PapyrusValue.FromInt(sex) : throw Unreadable("ActorBase.GetSex", key);
    }

    private PapyrusValue IsChild(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var key = Key("Actor.IsChild", receiver, arguments, true);
        return facts.TryIsChild(key, out var child) ? PapyrusValue.FromBool(child) : throw Unreadable("Actor.IsChild", key);
    }

    private PapyrusValue GetLeveledActorBase(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var key = Key("Actor.GetLeveledActorBase", receiver, arguments, true);
        return facts.TryLeveledBaseOf(key, out var baseKey) ? Form(baseKey, "ActorBase") : throw Unreadable("Actor.GetLeveledActorBase", key);
    }

    private static string Key(string name, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool reference)
    {
        if (arguments.Count != 0) throw new InvalidOperationException($"{name} takes no arguments");
        return reference ? EnableNativeAdapters.RefKey(receiver) : EnableNativeAdapters.ObjectKey(receiver);
    }

    private static InvalidOperationException Unreadable(string name, string key) =>
        new($"{name} cannot read {key}: no live actor or NPC_ record answers for it");

    private static PapyrusValue Form(string? key, string scriptType) =>
        key is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = scriptType });
}
}
