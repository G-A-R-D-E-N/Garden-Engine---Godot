using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using InteropEngineHandlers = Radicle.Interop.PapyrusEngineHandlers;
using InteropFormKey = Radicle.Interop.FormKey;
using InteropHostCallbacks = Radicle.Interop.PapyrusHostCallbacks;
using InteropNativeCall = Radicle.Interop.PapyrusNativeCall;
using InteropObjectRef = Radicle.Interop.PapyrusObjectRef;
using InteropOwner = Radicle.Interop.PapyrusOwner;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;
using InteropUnboundNative = Radicle.Interop.PapyrusUnboundNative;
using InteropStateReport = Radicle.Interop.PapyrusInstanceStateReport;
using RNative = Radicle.Interop.Native;

namespace OpenCommonwealth.Services.Papyrus.Host;

public sealed class RadicleScriptHost : IScriptHost, IScriptFunctionMetadata, IDisposable, IHostTypeMetadata, IQuestLifecycleHost, IGeneratedNativeHost
{
    public const int MaxHeldEvents = 64;
    private const int MaxRounds = 9;

    private readonly EvidenceGate _gate;
    private readonly HostObjectTable _table = new();
    private readonly RadiclePexMetadata _metadata = new();
    private readonly RadicleHostStateStore _stateStore = new();
    private readonly RadicleValueAdapter _adapter;
    private readonly InteropRuntime _runtime;
    private readonly RadicleEnginePropertyBridge _properties;
    private readonly RadicleNativeRegistry _natives;
    private readonly RadicleQuestStartRunner _quests;
    private readonly int _stepBudget;
    private readonly List<ScriptInstance> _instances = new();
    private readonly List<ulong> _orphans = new();
    private readonly List<string> _propertyRefusals = new();
    private readonly Dictionary<string, HostUnboundNative> _unboundNatives = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, ScriptInstance> _initTickets = new();
    private readonly Dictionary<ulong, ScriptInstance> _callers = new();
    internal ScriptInstance? InitializingInstance { get; set; }
    internal bool InNativeCallback => _callbackDepth > 0;
    private readonly HashSet<string> _initOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly LazyPexLoader _loader;
    private ulong _deferredInit;
    private ScriptOverrideRegistry? _overrides;
    private int _callbackDepth;
    private int _anonymousOwners;
    private bool _disposed;

    public RadicleScriptHost(EvidenceGate gate, IEnumerable<byte[]> pex,
        OnInitArrivalPolicy policy = OnInitArrivalPolicy.QueueAsApproximation, int stepBudget = PapyrusHostDefaults.StepBudget)
        : this(gate, pex, policy, stepBudget, lazyLoad: true)
    {
    }

    public RadicleScriptHost(EvidenceGate gate, IEnumerable<byte[]> pex,
        OnInitArrivalPolicy policy, int stepBudget, bool lazyLoad)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(pex);
        _gate = gate;
        _stepBudget = stepBudget;
        _adapter = new RadicleValueAdapter(_table) { TypeMetadata = this };
        _table.TypeMetadata = this;
        _runtime = new InteropRuntime(new InteropHostCallbacks(
            Gate: key => gate.Gate(key).Allowed,
            Override: OverrideFromRuntime));
        _loader = new LazyPexLoader(_runtime, _metadata, () => !_disposed && _callbackDepth == 0, lazyLoad);
        _properties = new RadicleEnginePropertyBridge(
            _runtime, _table, _metadata, Resolve,
            message => _natives!.LastNativeFailure = message,
            answer => _natives!.LastNativeAnswer = answer,
            layerId => InputLayerReleased?.Invoke(layerId));
        _natives = new RadicleNativeRegistry(
            new(_gate, _runtime, _adapter),
            new(_metadata, _properties),
            new(Resolve, () => _callbackDepth, HasScript, () => InitializingInstance));
        _quests = new RadicleQuestStartRunner(_runtime, _table, Wrap, _stateStore.TrackIdentity, ToLifecycle);
        try
        {
            _loader.LoadInitial(pex);
            _runtime.SetEngineCallbacks(new InteropEngineHandlers(DispatchNative, _properties.ReadEngineProperty, _properties.WriteEngineProperty));
            _runtime.SetDiagnostics(OnUnboundNative);
            _runtime.SetCastHandler(_properties.CastEngineHandle);
            _runtime.SetMaxParks(PapyrusHostDefaults.DefaultMaxParksPerEvent);
            _runtime.SetOninitPolicy(policy == OnInitArrivalPolicy.QueueAsApproximation);
        }
        catch
        {
            _runtime.Dispose();
            throw;
        }
    }

    public int LoadedPexCount => _loader.LoadedCount;
    public int IndexedPexCount => _loader.IndexedCount;
    public bool IsScriptLoadedInVm(string name) => _loader.IsLoaded(name);
    internal void EnsureLoaded(string scriptName) => _loader.EnsureLoaded(scriptName);

    public bool HasReferenceIdentity(string key, Func<string, bool> isLiveDynamic) => _table.ContainsReference(key, isLiveDynamic);
    public Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue>? RegisteredNative(NativeId native) => _natives.RegisteredNative(native);
    public EvidenceGate Gate => _gate;
    public InteropRuntime Runtime => _runtime;
    public IReadOnlyList<ScriptInstance> Instances => _instances;

    public bool HasInstance(ScriptInstance instance) => _table.Contains(instance);
    public bool InstanceAttached(ulong handle) => _runtime.InstanceAttached(handle);
    public PapyrusValue ReadScriptProperty(ScriptInstance instance, string propertyName)
    {
        if (!_table.Contains(instance) || string.IsNullOrWhiteSpace(propertyName)) return PapyrusValue.None;
        var handle = _table.HandleOf(instance);
        if (_runtime.TryGetProperty(handle, propertyName, out var bound)) return _adapter.FromRadicle(bound);
        if (_metadata.TryGetDeclaredScalar(instance.ScriptName, propertyName, out var declared)
            && _runtime.TryGetVariable(handle, declared.AutoVariable, out var stored) && stored is not null)
            return _adapter.FromRadicle(stored);
        if (_runtime.TryGetVariable(handle, propertyName, out var raw)) return _adapter.FromRadicle(raw);
        return PapyrusValue.None;
    }
    public bool WriteScriptProperty(ScriptInstance instance, string propertyName, PapyrusValue value)
    {
        if (!_table.Contains(instance) || string.IsNullOrWhiteSpace(propertyName)) return false;
        var handle = _table.HandleOf(instance);
        var radicle = _adapter.ToRadicle(value, EventArgumentType(value));
        var targetName = _metadata.TryGetDeclaredScalar(instance.ScriptName, propertyName, out var declared)
            ? declared.AutoVariable
            : propertyName;
        _runtime.SetVariable(handle, targetName, radicle);
        return true;
    }
    public PapyrusValue CallScriptFunction(ScriptInstance instance, string functionName, IReadOnlyList<PapyrusValue> arguments)
    {
        if (!_table.Contains(instance) || string.IsNullOrWhiteSpace(functionName) || _callbackDepth > 0) return PapyrusValue.None;
        var args = arguments.Count == 0 ? Array.Empty<PapyrusValue>() : arguments.ToArray();
        return RunEvent(instance, functionName, args).Value;
    }
    public int WaitingCount => checked((int)_runtime.GetStats().Waiting);
    public int RefusedEvents { get; private set; }
    public IReadOnlyList<string> PropertyRefusals => _propertyRefusals;
    public int NativeTargetRefusals => _natives.NativeTargetRefusals;
    public int BuiltInSkips => _natives.BuiltInSkips;
    public IReadOnlyCollection<HostUnboundNative> UnboundNatives => _unboundNatives.Values;
    public int RefusedCompletions => _natives.RefusedCompletions;
    public RNative.PapyrusRuntimeStats Stats => _runtime.GetStats();
    public string? LastNativeFailure => _natives.LastNativeFailure;
    public string? LastRegistrationFailure => _natives.LastRegistrationFailure;
    public event Action<string>? InputLayerReleased;
    public int LateRestoredInstances => _stateStore.LateRestoredInstances;
    public int LateResolvedReferences => _stateStore.LateResolvedReferences;
    public IReadOnlyList<string> LateRestoreRefusals => _stateStore.LateRestoreRefusals;

    public ScriptOverrideRegistry? Overrides
    {
        get => _overrides;
        set
        {
            if (_callbackDepth > 0) throw new InvalidOperationException("the override registry cannot change inside a native callback");
            if (value is not null)
                foreach (var (script, function, parameterCount) in value.Entries)
                {
                    EnsureLoaded(script);
                    _runtime.RegisterOverride(script, function, parameterCount);
                }
            if (_overrides is not null) _overrides.Registered -= OnOverrideRegistered;
            _overrides = value;
            if (value is not null) value.Registered += OnOverrideRegistered;
        }
    }

    public string? LastFailureSummary
    {
        get
        {
            var parts = new List<string>();
            if (LastNativeFailure is not null) parts.Add($"native: {LastNativeFailure}");
            if (_propertyRefusals.Count > 0) parts.Add($"property: {_propertyRefusals[^1]}");
            if (!_disposed && _instances.Count > 0)
            {
                var id = _table.HandleOf(_instances[^1]);
                if (_runtime.Failure(id) is { } failure) parts.Add($"runtime: {failure}");
                if (_runtime.InstanceState(id) is { } state) parts.Add($"state: {state}");
            }
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
    }

    public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null,
        PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null)
    {
        ValidateAttach(scriptName, owner);
        IReadOnlyDictionary<string, PapyrusValue> values =
            properties ?? new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        var radicleProperties = BindAttachProperties(scriptName, values);
        var knownOwner = owner ?? stateIdentity;
        var identity = ResolveAttachIdentity(scriptName, knownOwner);
        var handle = _runtime.AttachWithProperties(scriptName, identity, radicleProperties);
        ScriptInstance instance;
        try { instance = Wrap(handle, scriptName, values, owner); }
        catch { _runtime.Detach(handle); throw; }
        if (knownOwner is not null) _stateStore.TrackIdentity(instance, identity);
        return instance;
    }

    private void ValidateAttach(string scriptName, PapyrusOwnerId? owner)
    {
        if (_callbackDepth > 0) throw new InvalidOperationException("a script cannot attach inside a native callback");
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptName);
        if (owner is { } checkedOwner && string.IsNullOrWhiteSpace(checkedOwner.BaseFormKey))
            throw new ArgumentException("a script owner needs a base form identity", nameof(owner));
        EnsureLoaded(scriptName);
        if (!_runtime.HasScript(scriptName))
            throw new KeyNotFoundException($"the library has no script named {scriptName}");
    }

    private InteropOwner ResolveAttachIdentity(string scriptName, PapyrusOwnerId? known) =>
        known is { } resolved
            ? RadicleValueAdapter.OwnerMap(resolved)
            : new InteropOwner(RNative.PapyrusOwnerKind.RuntimeInstance, "anon:" + scriptName,
                (++_anonymousOwners).ToString(CultureInfo.InvariantCulture));

    private Dictionary<string, object?> BindAttachProperties(string scriptName, IReadOnlyDictionary<string, PapyrusValue> values)
    {
        var radicleProperties = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in values)
        {
            if (property.Value.Reference is EngineObjectReference eng && !string.IsNullOrWhiteSpace(eng.ScriptType))
                EnsureLoaded(eng.ScriptType);
            if (!TryResolvePropertyType(scriptName, property.Key, property.Value, out var structType))
                continue;
            radicleProperties[property.Key] = _adapter.ToRadicle(property.Value, structType);
        }
        return radicleProperties;
    }

    private bool TryResolvePropertyType(string scriptName, string key, PapyrusValue value, out string? structType)
    {
        structType = null;
        if (value.Kind == PapyrusValueKind.Struct)
        {
            structType = _metadata.DeclaredPropertyType(scriptName, key);
            if (!structType.Contains('#') || structType.EndsWith("[]", StringComparison.Ordinal))
            {
                _propertyRefusals.Add($"{scriptName}.{key}: a struct value needs a struct property, declared {(structType.Length == 0 ? "unknown" : structType)}");
                return false;
            }
            return true;
        }
        if (value.Kind == PapyrusValueKind.Array)
        {
            var declared = _metadata.DeclaredPropertyType(scriptName, key);
            structType = declared.EndsWith("[]", StringComparison.Ordinal)
                && (declared.Contains('#') || _metadata.ContainsScript(declared[..^2])) ? declared : null;
            return true;
        }
        if (value.Reference is EngineObjectReference && _metadata.DeclaredPropertyType(scriptName, key) is { Length: > 0 } declaredType
            && _metadata.ContainsScript(declaredType))
            structType = declaredType;
        return true;
    }

    public void Discard(ScriptInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_callbackDepth > 0) throw new InvalidOperationException("a script cannot be discarded inside a native callback");
        if (!_table.Contains(instance)) return;
        _runtime.Detach(_table.HandleOf(instance));
        _table.Unregister(instance);
        _properties.UnregisterInstance(instance);
        _instances.Remove(instance);
        _stateStore.ForgetIdentity(instance);
        instance.Detached = true;
        instance.Discarded = true;
    }

    private ScriptInstance Wrap(ulong handle, string scriptName, IReadOnlyDictionary<string, PapyrusValue> values, PapyrusOwnerId? owner)
    {
        var instance = new ScriptInstance(scriptName, this, handle, values, owner);
        _table.Register(instance, handle);
        _instances.Add(instance);
        _properties.RegisterInstance(instance);
        _properties.ApplyHeld(instance);
        return instance;
    }

    bool IScriptFunctionMetadata.DefinesFunction(ulong hostId, string name) => _callbackDepth > 0 || _runtime.InstanceDeclares(hostId, name);
    int? IScriptFunctionMetadata.DeclaredParameterCount(ulong hostId, string name) => null;
    bool IHostTypeMetadata.ScriptInherits(string script, string required) => _metadata.ScriptInherits(script, required);
    string? IHostTypeMetadata.StructMemberType(string structType, string member) => _metadata.StructMemberType(structType, member);
    IReadOnlyDictionary<string, object?>? IHostTypeMetadata.StructDefaults(string structType) => _metadata.StructDefaults(structType);

    public VmResult Initialize(ScriptInstance instance)
    {
        try
        {
            var id = _table.HandleOf(instance);
            if (InitializeRefusal(instance) is { } refusal) return refusal;
            var previousInitializing = InitializingInstance;
            _natives.ReplayUnpublished();
            instance.Lifecycle = ScriptLifecycle.Initializing;
            InitializingInstance = instance;
            var tokensBefore = _natives.SnapshotLatentTokens();
            var earlier = _natives.LastNativeFailure;
            _natives.LastNativeFailure = null;
            _natives.LastNativeAnswer = null;
            var deferInit = PrepareDeferredInit(instance, id);
            RNative.PapyrusStatus status;
            try { status = _runtime.Initialize(id); }
            finally { _deferredInit = 0; InitializingInstance = previousInitializing; }
            if (deferInit && status == RNative.PapyrusStatus.Ok) return RunDeferredInit(instance, id);
            var during = _natives.LastNativeFailure;
            _natives.LastNativeFailure ??= earlier;
            if (status is RNative.PapyrusStatus.Latent or RNative.PapyrusStatus.Paused)
                return InitializeWaitRefusal(instance, tokensBefore);
            return FinishDirectInitialize(instance, id, status, during);
        }
        catch (Exception failure)
        {
            return FailInitialize(instance, failure.Message, failure.Message);
        }
    }

    private VmResult? InitializeRefusal(ScriptInstance instance)
    {
        var decision = _gate.Gate(EvidenceKeys.OnInitBarrier);
        if (!decision.Allowed) return new VmResult(VmStopReason.GateStopped, PapyrusValue.None, decision.Key, decision.Reason, 0);
        return instance.Lifecycle switch
        {
            ScriptLifecycle.Ready => new VmResult(VmStopReason.Completed, PapyrusValue.None, null, null, 0),
            ScriptLifecycle.Failed => new VmResult(VmStopReason.ModelError, PapyrusValue.None, EvidenceKeys.OnInitBarrier,
                $"the script {instance.ScriptName} failed OnInit and stays closed: {instance.Failure}", 0),
            ScriptLifecycle.Initializing => new VmResult(VmStopReason.ModelError, PapyrusValue.None, EvidenceKeys.OnInitBarrier, "initialization is already running", 0),
            _ when _callbackDepth > 0 => new VmResult(VmStopReason.ModelError, PapyrusValue.None, EvidenceKeys.OnInitBarrier, "a host call cannot run inside a native callback", 0),
            _ => null,
        };
    }

    private bool PrepareDeferredInit(ScriptInstance instance, ulong id)
    {
        var deferInit = _runtime.InstanceDeclares(id, "OnInit");
        if (deferInit && _initOverrides.Add(instance.ScriptName)) _runtime.RegisterOverride(instance.ScriptName, "OnInit", 0);
        _deferredInit = deferInit ? id : 0;
        return deferInit;
    }

    private VmResult InitializeWaitRefusal(ScriptInstance instance, HashSet<long> tokensBefore)
    {
        _natives.PruneAddedTokens(tokensBefore);
        return FailInitialize(instance, "OnInit cannot wait", "OnInit cannot wait", EvidenceKeys.OnInitBarrier);
    }

    private VmResult FinishDirectInitialize(ScriptInstance instance, ulong id, RNative.PapyrusStatus status, string? during)
    {
        instance.Lifecycle = ToLifecycle(_runtime.Lifecycle(id));
        instance.Failure = _runtime.Failure(id);
        if (instance.Lifecycle == ScriptLifecycle.Failed) ApplyDirectInitializeFailure(instance, status, during);
        else if (instance.Lifecycle == ScriptLifecycle.Ready) _stateStore.ApplyAwaitingRestore(_runtime, _table, instance, _callbackDepth);
        var stopped = Stop(status, 0);
        return instance.Lifecycle == ScriptLifecycle.Failed && stopped.Message is null
            ? stopped with { Message = $"{instance.ScriptName}: {instance.Failure}" }
            : stopped;
    }

    private void ApplyDirectInitializeFailure(ScriptInstance instance, RNative.PapyrusStatus status, string? during)
    {
        instance.Failure ??= status.ToString();
        if (during is not null) instance.Failure = $"{instance.Failure}: {during}";
        else if (_natives.LastNativeAnswer is not null) instance.Failure = $"{instance.Failure}: after the native {_natives.LastNativeAnswer}";
        RefusedEvents += instance.Queued.Count;
        instance.Queued.Clear();
    }

    private VmResult FailInitialize(ScriptInstance instance, string failure, string message, string? key = null)
    {
        instance.Lifecycle = ScriptLifecycle.Failed;
        instance.Failure = failure;
        RefusedEvents += instance.Queued.Count;
        instance.Queued.Clear();
        return new VmResult(VmStopReason.ModelError, PapyrusValue.None, key, message, 0);
    }

    private VmResult RunDeferredInit(ScriptInstance instance, ulong id)
    {
        instance.Failure = null;
        var since = _natives.FailureStamp;
        var previousInitializing = InitializingInstance;
        InitializingInstance = instance;
        VmResult result;
        try
        {
            var (ticket, status) = _runtime.CallFunction(id, "OnInit");
            if (ticket == 0) return FinishInit(instance, Named(Stop(status, 0), status, since));
            result = Pump(ticket, "OnInit", since);
            if (result.Reason is not (VmStopReason.Waiting or VmStopReason.BudgetExhausted)) return FinishInit(instance, result);
            _initTickets[ticket] = instance;
            return result with { Reason = VmStopReason.Waiting, Message = $"OnInit of {instance.ScriptName} is still running: {result.Message}" };
        }
        finally { InitializingInstance = previousInitializing; }
    }

    private VmResult FinishInit(ScriptInstance instance, VmResult result)
    {
        if (result.Completed)
        {
            instance.Lifecycle = ScriptLifecycle.Ready;
            try { _stateStore.ApplyAwaitingRestore(_runtime, _table, instance, _callbackDepth); }
            catch (Exception failure) { _stateStore.AddRefusal($"{instance.ScriptName}: {failure.GetType().Name}: {failure.Message}"); }
            while (instance.Queued.TryDequeue(out var held))
            {
                try { RunEvent(instance, held.Function, held.Arguments); }
                catch (Exception failure)
                {
                    RefusedEvents++;
                    _natives.LastNativeFailure = $"{instance.ScriptName}.{held.Function}: {failure.GetType().Name}: {failure.Message}";
                }
            }
            if (instance.Closed) instance.Detached = true;
            return result;
        }
        instance.Lifecycle = ScriptLifecycle.Failed;
        var reason = result.Message ?? result.Reason.ToString();
        instance.Failure = LastNativeFailure is null || reason.Contains(LastNativeFailure, StringComparison.Ordinal) ? reason : $"{reason}: {LastNativeFailure}";
        RefusedEvents += instance.Queued.Count;
        instance.Queued.Clear();
        return result with { Message = $"{instance.ScriptName}: {instance.Failure}" };
    }

    private void SweepInits()
    {
        foreach (var (ticket, instance) in _initTickets.ToArray())
        {
            try
            {
                var info = _runtime.CallResult(ticket, false);
                if (info.Found && info.State is RNative.PapyrusCallState.Waiting or RNative.PapyrusCallState.Pending) continue;
                _initTickets.Remove(ticket);
                _orphans.Remove(ticket);
                if (instance.Detached) continue;
                if (!info.Found) { FinishInit(instance, Budget("OnInit vanished before it finished")); continue; }
                var done = _runtime.CallResult(ticket, true);
                FinishInit(instance, info.State == RNative.PapyrusCallState.Done
                    ? new VmResult(VmStopReason.Completed, PapyrusValue.None, null, null, checked((int)done.Instructions))
                    : Named(Stop(done.Status, checked((int)done.Instructions)), done.Status, long.MaxValue, done.Detail));
            }
            catch (Exception failure)
            {
                _initTickets.Remove(ticket);
                _orphans.Remove(ticket);
                if (!instance.Detached && instance.Lifecycle == ScriptLifecycle.Initializing)
                    FinishInit(instance, new VmResult(VmStopReason.ModelError, PapyrusValue.None, null,
                        $"finishing OnInit of {instance.ScriptName} threw {failure.GetType().Name}: {failure.Message}", 0));
            }
        }
    }

    public bool IsRunning(ScriptInstance instance) => _initTickets.ContainsValue(instance) || _callers.ContainsValue(instance);

    public void KeepHeld(ScriptInstance instance, string function)
    {
        var kept = instance.Queued.Where(held => string.Equals(held.Function, function, StringComparison.OrdinalIgnoreCase)).ToArray();
        RefusedEvents += instance.Queued.Count - kept.Length;
        instance.Queued.Clear();
        foreach (var held in kept) instance.Queued.Enqueue(held);
    }

    public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments)
    {
        ulong ticket = 0;
        try
        {
            if (_callbackDepth > 0) return Rejected("a host call cannot run inside a native callback");
            var id = _table.HandleOf(instance);
            if (instance.Detached) return Rejected($"the script {instance.ScriptName} is detached, so the event was refused");
            if (instance.Lifecycle == ScriptLifecycle.Failed)
                return Rejected($"the script {instance.ScriptName} failed OnInit and stays closed", EvidenceKeys.OnInitBarrier);
            if (instance.Lifecycle == ScriptLifecycle.NotInitialized)
                return Rejected($"the script {instance.ScriptName} has not been initialized", EvidenceKeys.OnInitBarrier);
            if (!_runtime.InstanceDeclares(id, functionName))
                return Rejected($"the script {instance.ScriptName} has no event named {functionName}");
            if (instance.Lifecycle == ScriptLifecycle.Initializing && _initTickets.ContainsValue(instance))
            {
                if (instance.Closed) return Rejected($"the script {instance.ScriptName} is closed, so the event was refused");
                if (instance.Queued.Count >= MaxHeldEvents)
                    return Rejected($"the script {instance.ScriptName} is still in OnInit and {MaxHeldEvents} events are already held", EvidenceKeys.OnInitBarrier);
                instance.Queued.Enqueue((functionName, arguments));
                return new VmResult(VmStopReason.Waiting, PapyrusValue.None, null, $"{functionName} is held until {instance.ScriptName} finishes OnInit", 0);
            }

            _natives.ReplayUnpublished();
            _natives.LastNativeFailure = null;
            _natives.LastNativeAnswer = null;
            var since = _natives.FailureStamp;
            var (callTicket, status) = _runtime.CallFunction(id, functionName,
                arguments.Select(value => _adapter.ToRadicle(value, EventArgumentType(value))).ToArray());
            ticket = callTicket;
            if (ticket == 0) return Named(Stop(status, 0), status, since);
            var result = Pump(ticket, functionName, since);
            if (_orphans.Contains(ticket)) _callers[ticket] = instance;
            return result;
        }
        catch (Exception failure)
        {
            if (ticket != 0) _orphans.Add(ticket);
            RefusedEvents++;
            return new VmResult(VmStopReason.NativeFailed, PapyrusValue.None, null, failure.Message, 0);
        }
    }

    private string? EventArgumentType(PapyrusValue value)
    {
        if (value.Kind != PapyrusValueKind.Object || value.Reference is not EngineObjectReference engine) return null;
        var resolved = engine.ScriptType is { } named && _metadata.ContainsScript(named) ? _properties.TypeOfLookedUp(engine, named) : _table.KnownType(engine);
        if (!string.IsNullOrWhiteSpace(resolved)) EnsureLoaded(resolved);
        return resolved;
    }

    private VmResult Pump(ulong ticket, string functionName, long since)
    {
        try
        {
            for (var round = 0; round < MaxRounds; ++round)
            {
                var pending = _runtime.CallResult(ticket, false);
                if (!pending.Found) return Budget($"{functionName} vanished before it finished");
                switch (pending.State)
                {
                    case RNative.PapyrusCallState.Done:
                    {
                        var done = _runtime.CallResult(ticket, true);
                        return new VmResult(VmStopReason.Completed, _adapter.FromRadicle(done.Value), null, null, checked((int)done.Instructions));
                    }
                    case RNative.PapyrusCallState.Failed:
                    {
                        var failed = _runtime.CallResult(ticket, true);
                        return Named(Stop(failed.Status, checked((int)failed.Instructions)), failed.Status, since, failed.Detail);
                    }
                    case RNative.PapyrusCallState.Dropped:
                        _runtime.CallResult(ticket, true);
                        return Budget($"{functionName} was parked too long and dropped");
                    case RNative.PapyrusCallState.Waiting:
                        _orphans.Add(ticket);
                        return new VmResult(VmStopReason.Waiting, PapyrusValue.None, null, $"{functionName} waits on a native latent call", checked((int)pending.Instructions));
                    default:
                        if (_runtime.RunCall(ticket, _stepBudget) is null) { _orphans.Add(ticket); return Budget($"{functionName} is not ready to run"); }
                        break;
                }
            }
            _orphans.Add(ticket);
            return Budget($"{functionName} did not finish inside {MaxRounds} steps");
        }
        catch (Exception failure)
        {
            if (ticket != 0) _orphans.Add(ticket);
            RefusedEvents++;
            return new VmResult(VmStopReason.NativeFailed, PapyrusValue.None, null, failure.Message, 0);
        }
    }

    public int RunStep(int budget)
    {
        if (_callbackDepth > 0) return 0;
        try
        {
            _natives.ReplayUnpublished();
            var step = _runtime.Step(budget);
            SweepInits();
            SweepOrphans();
            return checked((int)step.Spent);
        }
        catch (Exception failure) { _natives.LastNativeFailure = failure.Message; return 0; }
    }

    public void Dispose()
    {
        if (_callbackDepth > 0) throw new InvalidOperationException("the host cannot be disposed inside a native callback");
        if (_disposed) return;
        _disposed = true;
        if (_overrides is not null) _overrides.Registered -= OnOverrideRegistered;
        _quests.Dispose();
        _runtime.Dispose();
    }

    public void InstallFormData(IRecordEnvironment? environment)
    {
        if (_callbackDepth > 0) throw new InvalidOperationException("form data cannot change inside a native callback");
        if (environment is null) _runtime.SetFormData(null, FormKeyOf, ObjectFor);
        else environment.BindRuntimeFormData(_runtime, FormKeyOf, ObjectFor);
    }

    private InteropFormKey? FormKeyOf(InteropObjectRef reference)
    {
        var key = _table.TryGetEngine(reference.Handle, out var engine) && engine is not null
            ? (engine.Owner is { } owner ? RecordKeyOf(owner) : engine.Identity)
            : (_table.TryGetInstance(reference.Handle, out var instance) && instance?.Owner is { } scriptOwner ? RecordKeyOf(scriptOwner) : null);
        return key is not null && Scenes.FormKeyComparer.TryParseKey(key, out var form) ? (InteropFormKey?)form : null;
    }

    private static string? RecordKeyOf(PapyrusOwnerId owner) => owner.Kind switch
    {
        PapyrusOwnerKind.Form => owner.BaseFormKey,
        PapyrusOwnerKind.PlacedReference => owner.Discriminator,
        _ => null,
    };

    private ulong? ObjectFor(InteropFormKey key) =>
        _table.Describe(new EngineObjectReference(PapyrusOwnerId.ForForm(key.ToString())) { ScriptType = "Location" }, "Location").Handle;

    private void OnUnboundNative(InteropUnboundNative unbound)
    {
        var key = $"{unbound.Script}.{unbound.Function}";
        if (_unboundNatives.TryGetValue(key, out var seen)) seen.Hits++;
        else _unboundNatives[key] = new HostUnboundNative(unbound.Script, unbound.Function, unbound.CallerScript.Length == 0 ? "-" : $"{unbound.CallerScript}.{unbound.CallerFunction}:{unbound.Line}") { Hits = 1 };
    }

    private void OnOverrideRegistered(string script, string function, int parameterCount)
    {
        EnsureLoaded(script);
        _runtime.RegisterOverride(script, function, parameterCount);
    }

    private bool OverrideFromRuntime(ulong instance, string function, IReadOnlyList<object?> arguments,
        out RNative.PapyrusOverrideOutcome outcome, out object? result)
    {
        outcome = RNative.PapyrusOverrideOutcome.Refused;
        result = null;
        if (function.Equals("OnInit", StringComparison.OrdinalIgnoreCase) && instance == _deferredInit && instance != 0)
        {
            outcome = RNative.PapyrusOverrideOutcome.Handled;
            return true;
        }
        var registry = _overrides;
        if (registry is null)
        {
            if (function.Equals("OnInit", StringComparison.OrdinalIgnoreCase)) outcome = RNative.PapyrusOverrideOutcome.NotRegistered;
            return false;
        }
        _callbackDepth++;
        try
        {
            if (!_table.TryGetInstance(instance, out var target) || target is null) target = _quests.TryAdopt(instance);
            if (target is null) return true;
            var invoked = registry.TryInvoke(target, function, arguments.Select(argument => _adapter.FromRadicle(argument)).ToArray());
            switch (invoked.Outcome)
            {
                case OverrideOutcome.NotRegistered: outcome = RNative.PapyrusOverrideOutcome.NotRegistered; return false;
                case OverrideOutcome.Declined: outcome = RNative.PapyrusOverrideOutcome.Declined; return true;
                case OverrideOutcome.Handled: outcome = RNative.PapyrusOverrideOutcome.Handled; result = _adapter.ToRadicle(invoked.Value); return true;
                default: return true;
            }
        }
        finally { _callbackDepth--; }
    }

    private bool DispatchNative(InteropNativeCall call)
    {
        _callbackDepth++;
        try { return _natives.Dispatch(call); }
        finally { _callbackDepth--; }
    }

    private object? Resolve(InteropObjectRef? reference)
    {
        if (reference is null) return null;
        try { return _table.Resolve(reference); }
        catch (KeyNotFoundException) { return _quests.TryAdopt(reference.Handle); }
    }

    private void SweepOrphans()
    {
        for (var index = _orphans.Count - 1; index >= 0; --index)
        {
            var info = _runtime.CallResult(_orphans[index], false);
            if (!info.Found) { _callers.Remove(_orphans[index]); _orphans.RemoveAt(index); continue; }
            if (info.State is RNative.PapyrusCallState.Waiting or RNative.PapyrusCallState.Pending) continue;
            _runtime.CallResult(_orphans[index], true);
            _callers.Remove(_orphans[index]);
            _orphans.RemoveAt(index);
        }
    }

    private VmResult Rejected(string message, string? key = null) { RefusedEvents++; return new VmResult(VmStopReason.ModelError, PapyrusValue.None, key, message, 0); }
    private static VmResult Budget(string message) => new(VmStopReason.BudgetExhausted, PapyrusValue.None, null, message, 0);
    private VmResult Named(VmResult result, RNative.PapyrusStatus status, long since, string? detail = null) =>
        result.Message is null && !result.Completed ? result with { Message = $"the VM stopped with status {status}{(detail is null ? "" : $" ({detail})")}{(_natives.LastNativeAnswer is null ? "" : $" after the native {_natives.LastNativeAnswer}")}{(LastNativeFailure is null || _natives.FailureStamp <= since ? "" : $"; native failure: {LastNativeFailure}")}" } : result;
    private static VmResult Stop(RNative.PapyrusStatus status, int instructions) =>
        status == RNative.PapyrusStatus.Ok ? new VmResult(VmStopReason.Completed, PapyrusValue.None, null, null, instructions) : RadicleValueAdapter.StatusMap(status, instructions);
    private static ScriptLifecycle ToLifecycle(RNative.PapyrusLifecycle lifecycle) => lifecycle switch
    {
        RNative.PapyrusLifecycle.NotInitialized => ScriptLifecycle.NotInitialized,
        RNative.PapyrusLifecycle.Initializing => ScriptLifecycle.Initializing,
        RNative.PapyrusLifecycle.Ready => ScriptLifecycle.Ready,
        RNative.PapyrusLifecycle.Failed => ScriptLifecycle.Failed,
        _ => throw new NotSupportedException($"Papyrus lifecycle {lifecycle} has no host form."),
    };

    public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null)
    {
        TrackNativeTypes(native, requiredScript);
        _natives.RegisterNative(native, (_, arguments) => body(arguments), kind, requiredScript);
    }
    public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null)
    {
        TrackNativeTypes(native, requiredScript);
        _natives.RegisterNative(native, body, kind, requiredScript);
    }
    public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null)
    {
        TrackNativeTypes(native, requiredScript);
        return _natives.TryRegisterNative(native, (_, arguments) => body(arguments), kind, requiredScript);
    }
    public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null)
    {
        TrackNativeTypes(native, requiredScript);
        return _natives.TryRegisterNative(native, body, kind, requiredScript);
    }
    public bool IsNativeRegistered(NativeId native) => _natives.IsNativeRegistered(native);
    public void EnableGeneratedDispatch(IEngineServices services, IEnumerable<NativeId> natives, IGeneratedDispatchGuard? guard = null)
    {
        var list = natives as IReadOnlyCollection<NativeId> ?? natives.ToArray();
        foreach (var native in list) _loader.RegisterEngineType(native.Script);
        _natives.EnableGeneratedDispatch(services, list, guard);
    }
    public void RegisterGeneratedNative(NativeId native, IEngineServices services, NativeTargetKind kind, string? requiredScript = null)
    {
        TrackNativeTypes(native, requiredScript);
        _natives.RegisterGeneratedNative(native, services, kind, requiredScript);
    }
    public bool TryRegisterGeneratedNative(NativeId native, IEngineServices services, NativeTargetKind kind, string? requiredScript = null)
    {
        TrackNativeTypes(native, requiredScript);
        return _natives.TryRegisterGeneratedNative(native, services, kind, requiredScript);
    }
    private void TrackNativeTypes(NativeId native, string? requiredScript)
    {
        _loader.RegisterEngineType(native.Script);
        if (!string.IsNullOrWhiteSpace(requiredScript)) _loader.RegisterEngineType(requiredScript);
    }
    public AdapterReport BindGeneratedNatives(EvidenceGate gate, IEngineServices services, string systemKey, string boundReason,
        NativeTargetKind kind, string? requiredScript, params GameplayNativeFamily[] natives)
    {
        var outcomes = new List<AdapterOutcome>();
        gate.Gate(systemKey);
        foreach (var family in natives)
        {
            outcomes.Add(TryRegisterGeneratedNative(family.Native, services, kind, requiredScript)
                ? new AdapterOutcome(family, AdapterState.Bound, boundReason)
                : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        }
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }
    public IReadOnlyList<HostUndispatchedEvent> UndispatchedEvents() => _disposed ? Array.Empty<HostUndispatchedEvent>() : _runtime.UndispatchedEvents()
        .Select(pending => new HostUndispatchedEvent(_table.TryGetInstance(pending.Instance, out var instance) && instance is not null ? instance.ScriptName : $"#{pending.Instance}", pending.Event))
        .ToList();
    public bool CompleteLatent(long token, PapyrusValue value) => _natives.CompleteLatent(token, value);
    public bool HasScript(string name) => _loader.ContainsIndexed(name) || (_callbackDepth == 0 && _runtime.HasScript(name)) || _metadata.ContainsScript(name);
    public bool HasInvalidParentChain(string name) => _metadata.HasInvalidParentChain(name);
    public bool ChainEndsInLoadedRoot(string script) => _metadata.ChainEndsInLoadedRoot(script);
    public bool? IsDeclaredGlobal(NativeId native) => _metadata.IsDeclaredGlobal(native);
    internal ulong? CastEngineHandle(InteropObjectRef target, string targetType)
    {
        EnsureLoaded(targetType);
        return _properties.CastEngineHandle(target, targetType);
    }
    public IReadOnlyList<HostScalarProperty> ReadScalarProperties(ScriptInstance instance) => _metadata.ReadScalarProperties(_runtime, _table, instance);
    public IReadOnlyList<HostScalarDeclaration> DeclaredScalarProperties(ScriptInstance instance) => _metadata.DeclaredScalarProperties(instance);
    internal void ReadEffectiveScalarProperties(ScriptInstance instance, Action<string, object?> sink) => _metadata.ReadEffectiveScalarProperties(_runtime, _table, instance, sink);
    public bool TryReadScalarProperty(ScriptInstance instance, string name, out object value) => _metadata.TryReadScalarProperty(_runtime, _table, instance, name, out value);
    public void WriteScalarProperty(ScriptInstance instance, string name, object value) => _metadata.WriteScalarProperty(_runtime, _table, instance, name, value, _callbackDepth);
    public HostQuestStart StartQuest(string quest, IReadOnlyList<string> scripts, IReadOnlyList<HostQuestProperty> properties, int fragments, int aliases, IReadOnlyDictionary<string, Dictionary<string, PapyrusValue>> values)
    {
        try
        {
            for (var i = 0; i < scripts.Count; ++i) EnsureLoaded(scripts[i]);
            for (var i = 0; i < properties.Count; ++i)
            {
                EnsureLoaded(properties[i].Script);
                if (!string.IsNullOrWhiteSpace(properties[i].Type)) EnsureLoaded(properties[i].Type);
            }
        }
        catch (Exception error)
        {
            return new HostQuestStart(false, Array.Empty<ScriptInstance>(), 0, $"{quest}: {error.Message}");
        }
        return _quests.StartQuest(quest, scripts, properties, fragments, aliases, values, _callbackDepth, _natives.ReplayUnpublished, _natives.SnapshotLatentTokens, _natives.PruneAddedTokens);
    }
    public void StopQuest(string quest) => _quests.StopQuest(quest);
    public HostStateCapture CaptureState() => _stateStore.CaptureState(_runtime, _table, _callbackDepth);
    public int StateRestores { get; private set; }

    public InteropStateReport RestoreState(string blob, IReadOnlyList<HostEngineHandle> engine, bool skipUnknown = true)
    {
        _loader.PreloadFromBlob(blob);
        StateRestores++;
        return _stateStore.RestoreState(_runtime, _table, blob, engine, skipUnknown, _callbackDepth);
    }
    public void DropRetainedState() => _stateStore.DropRetainedState();
    public ScriptReferenceReport ResolveReferences() => _stateStore.ResolveReferences(_runtime, _table, _callbackDepth);
}

public sealed record HostUndispatchedEvent(string Script, string Event);

public sealed record HostUnboundNative(string Script, string Function, string FirstCaller)
{
    public int Hits { get; set; }
    public bool Reported { get; set; }
}
