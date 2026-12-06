using System;
using System.Collections.Generic;
using System.Linq;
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
}

internal sealed record CellBinding(string Cell, string Reference, string Script);

public sealed record ActivationResult(bool Reached, VmResult? Result, string? Reason)
{
    public static ActivationResult Refused(string reason) => new(false, null, reason);
}

public sealed class CellScriptSession
{
    private readonly IScriptHost _host;
    private readonly Dictionary<string, List<ScriptInstance>> _byReference = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CellBinding> _byCell = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Reference, ScriptInstance Instance)>> _parked = new(StringComparer.Ordinal);

    public CellScriptSession(IScriptHost host) => _host = host;

    public IScriptHost Host => _host;

    public int BoundInstances => _byReference.Values.Sum(list => list.Count);

    public int ParkedInstances => _parked.Values.Sum(list => list.Count);

    public int Activations { get; private set; }

    public int ReusedInstances { get; private set; }

    public int RefusedActivations { get; private set; }

    public ScriptInstance Bind(string cell, string reference, string scriptName,
        IReadOnlyDictionary<string, PapyrusValue>? properties = null, PapyrusOwnerId? owner = null)
    {
        if (owner is { } identity && identity.Key != reference)
            throw new ArgumentException("the cell reference does not match its script owner", nameof(owner));
        if (_parked.Values.Any(list => list.Any(entry => entry.Reference == reference)))
            throw new InvalidOperationException($"the reference {reference} is parked; reattach its cell before binding");
        if (_byCell.TryGetValue(reference, out var binding) && binding.Cell != cell)
            throw new InvalidOperationException($"the reference {reference} is already attached to {binding.Cell}");
        if (_byReference.TryGetValue(reference, out var instances)
            && instances.Any(entry => string.Equals(entry.ScriptName, scriptName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"the reference {reference} already has script {scriptName}");
        var instance = _host.Attach(scriptName, properties, owner);
        if (instances is null) _byReference[reference] = instances = new List<ScriptInstance>();
        instances.Add(instance);
        _byCell[reference] = new CellBinding(cell, reference, scriptName);
        return instance;
    }

    public void Unbind(string reference, ScriptInstance instance)
    {
        if (!_byReference.TryGetValue(reference, out var instances) || !instances.Remove(instance)) return;
        if (instances.Count == 0)
        {
            _byReference.Remove(reference);
            _byCell.Remove(reference);
        }
        _host.Discard(instance);
    }

    public ScriptInstance? InstanceFor(string reference) =>
        _byReference.TryGetValue(reference, out var instances) ? instances.FirstOrDefault() : null;

    public IReadOnlyList<ScriptInstance> DetachCell(string cell, Func<string, bool>? keepPersistent = null)
    {
        var bound = _byCell.Where(entry => entry.Value.Cell == cell && keepPersistent?.Invoke(entry.Key) != true)
            .Select(entry => entry.Key).ToList();
        var parked = _parked.TryGetValue(cell, out var existing)
            ? existing : new List<(string Reference, ScriptInstance Instance)>(bound.Count);
        foreach (var reference in bound)
        {
            if (!_byReference.TryGetValue(reference, out var instances))
            {
                continue;
            }
            foreach (var instance in instances)
            {
                parked.Add((reference, instance));
                instance.Detached = true;
            }
            _byReference.Remove(reference);
            _byCell.Remove(reference);
        }
        if (parked.Count != 0) _parked[cell] = parked;
        return parked.Select(entry => entry.Instance).ToList();
    }

    public IReadOnlyList<ScriptInstance> ReattachReference(string cell, string reference) =>
        ReattachCell(cell, new HashSet<string>(StringComparer.Ordinal) { reference });

    public IReadOnlyList<ScriptInstance> ReattachCell(string cell, IReadOnlySet<string>? admitted = null)
    {
        if (!_parked.TryGetValue(cell, out var parked))
        {
            return Array.Empty<ScriptInstance>();
        }
        var restored = parked.Where(entry => admitted is null || admitted.Contains(entry.Reference)).ToArray();
        foreach (var (reference, instance) in restored)
        {
            if (!_byReference.TryGetValue(reference, out var instances))
                _byReference[reference] = instances = new List<ScriptInstance>();
            instances.Add(instance);
            _byCell[reference] = new CellBinding(cell, reference, instance.ScriptName);
            instance.Detached = false;
            ReusedInstances++;
        }
        parked.RemoveAll(entry => admitted is null || admitted.Contains(entry.Reference));
        if (parked.Count == 0) _parked.Remove(cell);
        return restored.Select(entry => entry.Instance).ToList();
    }

    public ActivationResult Activate(string reference, string function, params PapyrusValue[] arguments)
    {
        if (!_byReference.TryGetValue(reference, out var instances))
        {
            RefusedActivations++;
            var reason = _parked.Values.Any(list => list.Count > 0)
                ? $"the reference {reference} is parked, so its cell is not attached"
                : $"the reference {reference} is not bound to this session";
            return ActivationResult.Refused(reason);
        }
        if (instances.Count != 1)
        {
            RefusedActivations++;
            return ActivationResult.Refused("a reference with multiple scripts must use owner event delivery");
        }
        Activations++;
        return new ActivationResult(true, _host.RunEvent(instances[0], function, arguments), null);
    }

    public int Tick(int budget) => _host.RunStep(budget);
}
