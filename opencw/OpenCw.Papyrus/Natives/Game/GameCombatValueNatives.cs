using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IActorValueFormLookup
{
    string? FormKeyOf(string editorId);
}

public sealed class GameCombatValueNativeAdapters(IScriptHost host, EvidenceGate gate, IActorValueFormLookup forms)
{
    public const string SystemKey = ActorCombatControlNativeAdapters.SystemKey;
    public static readonly GameplayNativeFamily HealthFamily = NativeBinding.Family("actorcombat", SystemKey, "Game", "GetHealthAV");
    public static readonly GameplayNativeFamily LuckFamily = NativeBinding.Family("actorcombat", SystemKey, "Game", "GetLuckAV");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "the AVIF record of that editor id in the loaded plugins",
        NativeTargetKind.Static, null,
        new NativeBinding.Native(HealthFamily, (_, arguments) => Form("Health", arguments)),
        new NativeBinding.Native(LuckFamily, (_, arguments) => Form("Luck", arguments)));

    private PapyrusValue Form(string editorId, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException($"Game.Get{editorId}AV takes no arguments");
        return forms.FormKeyOf(editorId) is { } key
            ? PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "ActorValue" })
            : throw new InvalidOperationException($"no AVIF record named {editorId} is loaded");
    }
}
