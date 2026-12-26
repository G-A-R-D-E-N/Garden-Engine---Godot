using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;

namespace OpenCommonwealth.Services.Papyrus.Vm;

public sealed record HostQuestProperty(string Script, string Name, string Type, string? Text = null, int? Integer = null, double? Real = null, bool? Boolean = null);

public sealed record HostQuestStart(bool Applied, IReadOnlyList<ScriptInstance> Instances, int AttachedScripts, string? Reason, string? CleanupFailure = null);

public interface IQuestLifecycleHost
{
    bool ChainEndsInLoadedRoot(string script);

    HostQuestStart StartQuest(string quest, IReadOnlyList<string> scripts, IReadOnlyList<HostQuestProperty> properties,
        int fragments, int aliases, IReadOnlyDictionary<string, Dictionary<string, PapyrusValue>> values);

    void StopQuest(string quest);
}

public interface IScriptHost : INativeRegistrationTarget
{
    EvidenceGate Gate { get; }

    ScriptOverrideRegistry? Overrides { get; set; }

    IReadOnlyList<ScriptInstance> Instances { get; }

    bool HasInstance(ScriptInstance instance) => Instances.Contains(instance);

    bool InstanceAttached(ulong handle) => true;

    bool IsRunning(ScriptInstance instance) => false;

    int WaitingCount { get; }

    ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null,
        PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null);

    void Discard(ScriptInstance instance);

    VmResult Initialize(ScriptInstance instance);

    VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments);

    void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body,
        NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null);

    bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body,
        NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null);

    bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body,
        NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null);

    bool? IsDeclaredGlobal(NativeId native) => null;

    bool HasScript(string name);

    bool HasInvalidParentChain(string name);

    int RunStep(int budget);

    bool CompleteLatent(long token, PapyrusValue value);

    PapyrusValue ReadScriptProperty(ScriptInstance instance, string propertyName) => PapyrusValue.None;

    bool WriteScriptProperty(ScriptInstance instance, string propertyName, PapyrusValue value) => false;

    PapyrusValue CallScriptFunction(ScriptInstance instance, string functionName, IReadOnlyList<PapyrusValue> arguments) => PapyrusValue.None;
}
