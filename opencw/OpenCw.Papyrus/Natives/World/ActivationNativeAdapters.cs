namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;


public sealed class ActivationNativeAdapters(IScriptHost host, EvidenceGate gate, IActivationNativeHost activationHost)
{
    public ActivationNativeAdapters(IScriptHost host, EvidenceGate gate, Action<string, bool, bool> setBlock,
        Func<string, bool> isBlocked, Func<string, int, string?>? resolveAlias = null)
        : this(host, gate, new DelegateActivationHost(setBlock, isBlocked, resolveAlias)) { }


    public const string SystemKey = "system.activation";
    public static readonly GameplayNativeFamily BlockFamily =
        new("activation", "Garden.Interaction", SystemKey, new NativeId("ObjectReference", "BlockActivation"));
    public static readonly GameplayNativeFamily IsBlockedFamily =
        new("activation", "Garden.Interaction", SystemKey, new NativeId("ObjectReference", "IsActivationBlocked"));

    public AdapterReport Bind()
    {
        var outcomes = new List<AdapterOutcome>();
        gate.Gate(SystemKey);
        outcomes.Add(host.TryRegisterNative(BlockFamily.Native, Block, NativeTargetKind.EngineObject)
            ? new AdapterOutcome(BlockFamily, AdapterState.Bound, "bound to the receiver's Garden reference")
            : new AdapterOutcome(BlockFamily, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        outcomes.Add(host.TryRegisterNative(IsBlockedFamily.Native, IsBlocked, NativeTargetKind.EngineObject)
            ? new AdapterOutcome(IsBlockedFamily, AdapterState.Bound, "bound to the receiver's Garden reference")
            : new AdapterOutcome(IsBlockedFamily, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private PapyrusValue Block(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver, activationHost.CanResolveAlias ? activationHost.ResolveAlias : null);
        if (arguments.Count > 2 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("BlockActivation takes up to two bool arguments");
        activationHost.SetBlocked(refKey, arguments.Count < 1 || arguments[0].Flag, arguments.Count > 1 && arguments[1].Flag);
        return PapyrusValue.None;
    }

    private PapyrusValue IsBlocked(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver, activationHost.CanResolveAlias ? activationHost.ResolveAlias : null);
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        return PapyrusValue.FromBool(activationHost.IsBlocked(refKey));
    }
}
}
