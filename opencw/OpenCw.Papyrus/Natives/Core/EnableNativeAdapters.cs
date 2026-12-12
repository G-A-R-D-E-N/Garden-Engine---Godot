namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class EnableNativeAdapters(IScriptHost host, EvidenceGate gate, IEnableNativeHost enableHost)
{
    public EnableNativeAdapters(IScriptHost host, EvidenceGate gate, Action<string, bool> setEnabled,
        Action<string>? deleteReference = null, Func<string, bool>? isEnabled = null,
        Func<string, int, string?>? resolveAlias = null)
        : this(host, gate, new DelegateEnableHost(setEnabled, deleteReference, isEnabled, resolveAlias)) { }

    public const string SystemKey = "system.enable";
    private static readonly GameplayNativeFamily EnableFamily = Family("Enable");
    private static readonly GameplayNativeFamily DisableFamily = Family("Disable");
    private static readonly GameplayNativeFamily EnableNoWaitFamily = Family("EnableNoWait");
    private static readonly GameplayNativeFamily DisableNoWaitFamily = Family("DisableNoWait");
    private static readonly GameplayNativeFamily DeleteFamily = Family("Delete");
    private static readonly GameplayNativeFamily IsDisabledFamily = Family("IsDisabled");
    private static readonly GameplayNativeFamily IsEnabledFamily = Family("IsEnabled");

    public AdapterReport Bind()
    {
        var outcomes = new List<AdapterOutcome>();
        gate.Gate(SystemKey);
        foreach (var (family, enable) in new[] { (EnableFamily, true), (DisableFamily, false), (EnableNoWaitFamily, true), (DisableNoWaitFamily, false) })
        {
            outcomes.Add(host.TryRegisterNative(family.Native, (receiver, arguments) => Set(receiver, arguments, enable), NativeTargetKind.EngineObject)
                ? new AdapterOutcome(family, AdapterState.Bound, "bound to the receiver's Garden reference")
                : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        }
        if (enableHost.CanDelete)
            outcomes.Add(host.TryRegisterNative(DeleteFamily.Native, (receiver, arguments) => Delete(receiver, arguments), NativeTargetKind.EngineObject)
                ? new AdapterOutcome(DeleteFamily, AdapterState.Bound, "bound to the receiver's Garden reference removal")
                : new AdapterOutcome(DeleteFamily, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        if (enableHost.CanQueryEnabled)
        {
            outcomes.Add(host.TryRegisterNative(IsDisabledFamily.Native, (receiver, arguments) => QueryEnabled(receiver, arguments, invert: true), NativeTargetKind.EngineObject)
                ? new AdapterOutcome(IsDisabledFamily, AdapterState.Bound, "bound to the receiver's Garden enable state")
                : new AdapterOutcome(IsDisabledFamily, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
            outcomes.Add(host.TryRegisterNative(IsEnabledFamily.Native, (receiver, arguments) => QueryEnabled(receiver, arguments, invert: false), NativeTargetKind.EngineObject)
                ? new AdapterOutcome(IsEnabledFamily, AdapterState.Bound, "bound to the receiver's Garden enable state")
                : new AdapterOutcome(IsEnabledFamily, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        }
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private static GameplayNativeFamily Family(string name) =>
        new("enable", "Garden.Placement", SystemKey, new NativeId("ObjectReference", name));

    internal static string RefKey(PapyrusValue receiver, Func<string, int, string?>? resolveAlias = null) =>
        NativeReferenceKeys.RefKey(receiver, resolveAlias);

    internal static string ObjectKey(PapyrusValue receiver) =>
        NativeReferenceKeys.ObjectKey(receiver);

    private PapyrusValue Set(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool enable)
    {
        var refKey = RefKey(receiver, enableHost.CanResolveAlias ? enableHost.ResolveAlias : null);
        if (arguments.Count > 1 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Enable and Disable take at most one bool argument");
        enableHost.SetEnabled(refKey, enable);
        return PapyrusValue.None;
    }

    private PapyrusValue Delete(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = RefKey(receiver, enableHost.CanResolveAlias ? enableHost.ResolveAlias : null);
        if (arguments.Count != 0) throw new InvalidOperationException("Delete takes no arguments");
        enableHost.DeleteReference(refKey);
        return PapyrusValue.None;
    }

    private PapyrusValue QueryEnabled(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool invert)
    {
        var refKey = RefKey(receiver, enableHost.CanResolveAlias ? enableHost.ResolveAlias : null);
        if (arguments.Count != 0) throw new InvalidOperationException(invert ? "IsDisabled takes no arguments" : "IsEnabled takes no arguments");
        var enabled = enableHost.IsEnabled(refKey);
        return PapyrusValue.FromBool(invert ? !enabled : enabled);
    }
}
}
