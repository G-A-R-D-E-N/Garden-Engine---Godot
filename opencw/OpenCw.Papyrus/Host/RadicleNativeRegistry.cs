using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Generated;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using InteropNativeCall = Radicle.Interop.PapyrusNativeCall;
using InteropObjectRef = Radicle.Interop.PapyrusObjectRef;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;
using RNative = Radicle.Interop.Native;

namespace OpenCommonwealth.Services.Papyrus.Host;

internal sealed class UnresolvedArguments : IGeneratedDispatchGuard
{
    internal static readonly UnresolvedArguments Guard = new();

    public bool Allows(NativeId native, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) => true;
}

internal sealed class RadicleNativeRegistry
{
    private const int MaxParentDepth = PapyrusHostDefaults.FrameDepthLimit;
    private const int MaxPublishAttempts = 3;

    private sealed record NativeRegistration(
        Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> Body,
        NativeTargetKind Kind,
        string? RequiredScript);

    private sealed record PendingNative(NativeRegistration Registration, int Attempts);

    internal sealed record CoreDependencies(EvidenceGate Gate, InteropRuntime Runtime, RadicleValueAdapter Adapter);

    internal sealed record MetadataDependencies(RadiclePexMetadata Metadata, RadicleEnginePropertyBridge Properties);

    internal sealed record CallbackDependencies(
        Func<InteropObjectRef?, object?> Resolve,
        Func<int> GetCallbackDepth,
        Func<string, bool> HasScript,
        Func<ScriptInstance?>? GetInitializingInstance = null);

    private readonly EvidenceGate _gate;
    private readonly InteropRuntime _runtime;
    private readonly RadicleValueAdapter _adapter;
    private readonly RadiclePexMetadata _metadata;
    private readonly RadicleEnginePropertyBridge _properties;
    private readonly Func<InteropObjectRef?, object?> _resolve;
    private readonly Func<int> _getCallbackDepth;
    private readonly Func<string, bool> _hasScript;
    private readonly Func<ScriptInstance?> _getInitializingInstance;

    private readonly Dictionary<NativeId, NativeRegistration> _registrations = new();
    private readonly Dictionary<NativeId, PendingNative> _unpublished = new();
    private readonly Dictionary<NativeId, (NativeRegistration Registration, IEngineServices Services, IGeneratedDispatchGuard? Guard)> _generatedNatives = new();
    private readonly HashSet<NativeId> _builtInSkips = new();
    private readonly Dictionary<long, ulong> _latentTokens = new();
    private readonly HashSet<long> _usedTokens = new();

    private string? _lastNativeFailure;
    private long _failureStamp;

    internal RadicleNativeRegistry(CoreDependencies core, MetadataDependencies metadata, CallbackDependencies callbacks)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(callbacks);
        _gate = core.Gate;
        _runtime = core.Runtime;
        _adapter = core.Adapter;
        _metadata = metadata.Metadata;
        _properties = metadata.Properties;
        _resolve = callbacks.Resolve;
        _getCallbackDepth = callbacks.GetCallbackDepth;
        _hasScript = callbacks.HasScript;
        _getInitializingInstance = callbacks.GetInitializingInstance ?? (() => null);
    }

    internal int NativeTargetRefusals { get; private set; }
    internal int BuiltInSkips => _builtInSkips.Count;
    internal int RefusedCompletions { get; private set; }
    internal string? LastRegistrationFailure { get; private set; }
    internal string? LastNativeAnswer { get; set; }
    internal long FailureStamp => _failureStamp;

    internal string? LastNativeFailure
    {
        get => _lastNativeFailure;
        set { _lastNativeFailure = value; if (value is not null) _failureStamp++; }
    }

    internal HashSet<long> SnapshotLatentTokens() => new(_latentTokens.Keys);

    internal void PruneAddedTokens(HashSet<long> before)
    {
        foreach (var added in _latentTokens.Keys.Where(key => !before.Contains(key)).ToList())
            _latentTokens.Remove(added);
    }

    internal Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue>? RegisteredNative(NativeId native) =>
        _registrations.TryGetValue(native, out var registration) ? registration.Body : null;

    internal bool IsNativeRegistered(NativeId native) => _registrations.ContainsKey(native);

    internal void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body,
        NativeTargetKind kind, string? requiredScript)
    {
        if (SkipBuiltIn(native)) return;
        var registration = new NativeRegistration(body, kind, requiredScript);
        _registrations[native] = registration;
        Publish(native, registration);
    }

    internal bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body,
        NativeTargetKind kind, string? requiredScript)
    {
        if (SkipBuiltIn(native)) return true;
        var registration = new NativeRegistration(body, kind, requiredScript);
        if (!_registrations.TryAdd(native, registration)) return false;
        Publish(native, registration);
        return true;
    }

    internal void EnableGeneratedDispatch(IEngineServices services, IEnumerable<NativeId> natives, IGeneratedDispatchGuard? guard)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(natives);
        if (_getCallbackDepth() > 0) throw new InvalidOperationException("dispatch cannot change inside a native callback");
        foreach (var id in natives)
        {
            if (!_registrations.TryGetValue(id, out var registration))
            {
                if (_builtInSkips.Contains(id)) continue;
                throw new InvalidOperationException($"the native {id} has no registration");
            }
            _generatedNatives[id] = (registration, services, guard);
        }
    }

    internal void RegisterGeneratedNative(NativeId native, IEngineServices services, NativeTargetKind kind, string? requiredScript)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (_getCallbackDepth() > 0) throw new InvalidOperationException("dispatch cannot change inside a native callback");
        RegisterNative(native, (_, _) => throw new InvalidOperationException($"the generated native {native} is unavailable"), kind, requiredScript);
        if (!_builtInSkips.Contains(native)) EnableGeneratedDispatch(services, [native], null);
    }

    internal bool TryRegisterGeneratedNative(NativeId native, IEngineServices services, NativeTargetKind kind, string? requiredScript)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (_getCallbackDepth() > 0) throw new InvalidOperationException("dispatch cannot change inside a native callback");
        if (!TryRegisterNative(native, (_, _) => throw new InvalidOperationException($"the generated native {native} is unavailable"), kind, requiredScript))
            return false;
        EnableGeneratedDispatch(services, [native], null);
        return true;
    }

    private bool SkipBuiltIn(NativeId native)
    {
        if (_runtime.NativeBinding(native.Script, native.Function) != RNative.PapyrusNativeBinding.BuiltIn) return false;
        _builtInSkips.Add(native);
        return true;
    }

    internal bool CompleteLatent(long token, PapyrusValue value)
    {
        var accepted = _getCallbackDepth() == 0 && _latentTokens.TryGetValue(token, out var radicleToken)
            && _runtime.CompleteLatent(radicleToken, _adapter.ToRadicle(value));
        if (accepted) _latentTokens.Remove(token);
        else RefusedCompletions++;
        return accepted;
    }

    internal void ReplayUnpublished()
    {
        if (_getCallbackDepth() > 0) return;
        foreach (var (native, pending) in _unpublished.ToArray())
        {
            if (TryPublish(native, pending.Registration))
            {
                _unpublished.Remove(native);
                continue;
            }
            var attempts = pending.Attempts + 1;
            if (attempts >= MaxPublishAttempts) _unpublished.Remove(native);
            else _unpublished[native] = pending with { Attempts = attempts };
        }
    }

    internal bool Dispatch(InteropNativeCall call)
    {
        var name = $"{call.Script}.{call.Function}";
        var gate = _gate.Gate(EvidenceKeys.NativeTarget);
        if (!gate.Allowed) return Fail(call, RNative.PapyrusStatus.GateRefused, gate.Reason);
        var registration = FindRegistration(new NativeId(call.Script, call.Function), out var resolvedNative);
        if (registration is null)
            return Refuse(call, $"the native {name} is declared by the script library but the engine has no implementation for it");

        if (!ResolveTarget(call, name, registration, out var target, out var script))
            return false;

        try
        {
            var arguments = call.Args.Select(argument => _adapter.FromRadicle(argument)).ToArray();
            var hasGenerated = _generatedNatives.TryGetValue(resolvedNative, out var generated)
                && ReferenceEquals(generated.Registration, registration)
                && (generated.Guard is null || generated.Guard.Allows(resolvedNative, target, arguments));
            PapyrusValue result;
            if (hasGenerated)
            {
                var services = generated.Services;
                var unresolved = generated.Guard is UnresolvedArguments;
                /* Invariant: alias data natives need the alias identity, so an unfilled alias receiver must not be resolved. */
                var context = GeneratedContext(registration.Kind, target, script, services,
                    unresolved || (resolvedNative.Script == "ReferenceAlias" && AliasDataNativeAdapters.Adopted.Contains(resolvedNative)));
                var receiver = context.Receiver;
                var values = arguments.Select(argument => ToEngineValue(argument, services, unresolved, true)).ToList();
                if (registration.Kind != NativeTargetKind.Static
                    && !OpenCwPapyrusGeneratedRegistry.PapyrusNativeUsesContextReceiver(resolvedNative.Script, resolvedNative.Function))
                    values.Insert(0, receiver);
                if (!OpenCwPapyrusGeneratedRegistry.TryDispatchPapyrusNative(resolvedNative.Script, resolvedNative.Function, context, values, out var answer))
                    throw new InvalidOperationException($"the generated native {resolvedNative} is unavailable");
                result = NativeReferenceKeys.FromEngineValue(answer);
            }
            else result = registration.Body(target, arguments);

            if (call.SetResult(_adapter.ToRadicle(result, DeclaredType(call, result))))
            {
                LastNativeAnswer = $"{name} answered {(result.Kind == PapyrusValueKind.Object && result.Reference is EngineObjectReference answered ? answered.Identity + _properties.UntypedHandleNote(answered) : result.Kind.ToString())}";
                return true;
            }
            return Fail(call, RNative.PapyrusStatus.HostError, $"the native {name} result could not be set");
        }
        catch (NativeWait wait)
        {
            return Suspend(call, name, wait);
        }
        catch (Exception failure)
        {
            return Fail(call, RNative.PapyrusStatus.HostError, failure.Message);
        }
    }

    private bool ResolveTarget(InteropNativeCall call, string name, NativeRegistration registration,
        out PapyrusValue target, out ScriptInstance? script)
    {
        target = PapyrusValue.None;
        script = null;
        switch (registration.Kind)
        {
            case NativeTargetKind.ScriptInstance:
                if (_resolve(call.SelfRef) is not ScriptInstance instance)
                    return Refuse(call, $"the native {name} needs an attached script instance");
                if (registration.RequiredScript is { } needed && !_metadata.ScriptInherits(instance.ScriptName, needed))
                    return Refuse(call, $"the native {name} needs the script {needed}");
                target = PapyrusValue.FromObject(instance);
                script = instance;
                break;
            case NativeTargetKind.EngineObject:
                switch (_resolve(call.SelfRef))
                {
                    case EngineObjectReference engine:
                        target = PapyrusValue.FromObject(engine);
                        break;
                    case ScriptInstance { Owner: { } owner } attached:
                        var ownerDecision = _gate.Gate("owner.engine_identity");
                        if (!ownerDecision.Allowed)
                            return Fail(call, RNative.PapyrusStatus.GateRefused, $"{ownerDecision.Key}: {ownerDecision.Reason}");
                        target = PapyrusValue.FromObject(new EngineObjectReference(owner));
                        script = attached;
                        break;
                    default:
                        return Refuse(call, $"the native {name} needs an engine identity, not an attached script");
                }
                break;
        }
        return true;
    }

    private string? DeclaredType(InteropNativeCall call, PapyrusValue result)
    {
        if (result.Kind == PapyrusValueKind.Object && result.Reference is EngineObjectReference engine)
            return engine.ScriptType is { } known && _metadata.ContainsScript(known)
                ? _properties.TypeOfLookedUp(engine, known)
                : _metadata.FindNativeReturnType(call.Script, call.Function);
        return result.Kind == PapyrusValueKind.Array ? _metadata.FindNativeReturnType(call.Script, call.Function) : null;
    }

    private bool Suspend(InteropNativeCall call, string name, NativeWait wait)
    {
        var gate = _gate.Gate(NativeWait.Key);
        if (!gate.Allowed) return Abandon(call, wait, RNative.PapyrusStatus.GateRefused, gate.Reason);
        if (_latentTokens.ContainsKey(wait.Token) || !_usedTokens.Add(wait.Token))
            return Fail(call, RNative.PapyrusStatus.HostError,
                $"the native {name} reused latent token {wait.Token.ToString(CultureInfo.InvariantCulture)}");
        if (!call.TryBeginWait(out var token))
            return Abandon(call, wait, RNative.PapyrusStatus.HostError, $"the native {name} could not begin its latent wait");
        _latentTokens[wait.Token] = token;
        wait.Parked?.Invoke(call.CallerInstance);
        return true;
    }

    private bool Abandon(InteropNativeCall call, NativeWait wait, RNative.PapyrusStatus status, string reason)
    {
        wait.Refused?.Invoke();
        return Fail(call, status, reason);
    }

    private bool Refuse(InteropNativeCall call, string message)
    {
        NativeTargetRefusals++;
        return Fail(call, RNative.PapyrusStatus.HostError, message);
    }

    private bool Fail(InteropNativeCall call, RNative.PapyrusStatus status, string message)
    {
        LastNativeFailure = message;
        call.Fail(status);
        return false;
    }

    private NativeRegistration? FindRegistration(NativeId native, out NativeId resolved)
    {
        resolved = native;
        var script = native.Script;
        for (var depth = 0; depth < MaxParentDepth; ++depth)
        {
            resolved = new NativeId(script, native.Function);
            if (_registrations.TryGetValue(resolved, out var registration)) return registration;
            if (!_metadata.TryGetParent(script, out var parent) || string.IsNullOrEmpty(parent)) return null;
            script = parent;
        }
        return null;
    }

    private void Publish(NativeId native, NativeRegistration registration)
    {
        _unpublished.Remove(native);
        if (_getCallbackDepth() == 0 && TryPublish(native, registration)) return;
        if (_hasScript(native.Script))
            _unpublished[native] = new PendingNative(registration, _getCallbackDepth() == 0 ? 1 : 0);
        else
            LastRegistrationFailure = $"the library has no script named {native.Script}";
    }

    private bool TryPublish(NativeId native, NativeRegistration registration)
    {
        try
        {
            var flags = registration.Kind == NativeTargetKind.EngineObject
                ? RNative.PapyrusNativeFlags.MayWait | RNative.PapyrusNativeFlags.AcceptScriptInstance
                : RNative.PapyrusNativeFlags.MayWait;
            _runtime.RegisterNativeEx(native.Script, native.Function, (RNative.PapyrusNativeKind)(int)registration.Kind,
                registration.RequiredScript ?? string.Empty, (uint)flags);
            return true;
        }
        catch (Exception failure)
        {
            LastRegistrationFailure = failure.Message;
            return false;
        }
    }

    internal PapyrusNativeContext GeneratedContext(NativeTargetKind kind, PapyrusValue target, ScriptInstance? script, IEngineServices services, bool unresolved = false) =>
        GeneratedContext(kind, target, script, services, unresolved, _getInitializingInstance());

    internal static PapyrusNativeContext GeneratedContext(NativeTargetKind kind, PapyrusValue target, ScriptInstance? script, IEngineServices services, bool unresolved, ScriptInstance? caller) =>
        new(kind == NativeTargetKind.ScriptInstance ? EngineValue.None : ToEngineValue(target, services, unresolved), services, ScriptInstanceContext: script, CallerScriptInstanceContext: caller);

    internal static EngineValue ToEngineValue(PapyrusValue value, IEngineServices services, bool unresolved = false, bool argument = false) => value.Kind switch
    {
        PapyrusValueKind.None => EngineValue.None,
        PapyrusValueKind.Int => EngineValue.FromInt(value.Integer),
        PapyrusValueKind.Float => EngineValue.FromFloat(value.Real),
        PapyrusValueKind.Bool => EngineValue.FromBool(value.Flag),
        PapyrusValueKind.String => EngineValue.FromString(value.Text),
        PapyrusValueKind.Object => ObjectToEngineValue(value, services, unresolved, argument),
        PapyrusValueKind.Array => EngineValue.FromArray(value.Elements!.Select(element => ToEngineValue(element, services, unresolved, argument)).ToArray()),
        PapyrusValueKind.Struct => EngineValue.FromStruct(value.Members!.ToDictionary(pair => pair.Key, pair => ToEngineValue(pair.Value, services, unresolved, argument))),
        _ => throw new InvalidOperationException($"unsupported Papyrus value {value.Kind}"),
    };

    private static EngineValue ObjectToEngineValue(PapyrusValue value, IEngineServices services, bool unresolved, bool argument)
    {
        var engine = value.Reference is ScriptInstance { Owner: { } owner } ? PapyrusValue.FromObject(new EngineObjectReference(owner)) : value;
        var reference = engine.Reference as EngineObjectReference;
        var engineOwner = reference?.Owner;
        var identity = reference?.Identity ?? (value.Reference as ScriptInstance)?.ScriptName ?? "?";
        var ownerKind = engineOwner?.Kind.ToString();
        if (unresolved && (reference is null
            || engineOwner is { Kind: not (PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference or PapyrusOwnerKind.Form) }))
            return EngineValue.FromReference(new EngineRefHandle(string.Empty) { Identity = identity, OwnerKind = ownerKind, ScriptType = reference?.ScriptType });
        if (engineOwner is { Kind: PapyrusOwnerKind.QuestAlias })
            return EngineValue.FromReference(new EngineRefHandle(NativeReferenceKeys.RefKey(engine, (quest, alias) =>
            {
                var filled = services.QuestScenes.ResolveAlias(quest, alias.ToString(CultureInfo.InvariantCulture));
                return filled is null && argument
                    ? throw new InvalidOperationException($"the argument quest alias {quest}#{alias} is currently unfilled")
                    : filled;
            }), null, FormOwner: false) { Identity = identity, OwnerKind = ownerKind, ScriptType = reference?.ScriptType });
        var baseKey = engineOwner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } placed ? placed.BaseFormKey : null;
        bool? form = engineOwner is { } formOwner ? formOwner.Kind == PapyrusOwnerKind.Form : null;
        return EngineValue.FromReference(new EngineRefHandle(NativeReferenceKeys.ObjectKey(engine), baseKey, FormOwner: form) { Identity = identity, OwnerKind = ownerKind, ScriptType = reference?.ScriptType });
    }
}
