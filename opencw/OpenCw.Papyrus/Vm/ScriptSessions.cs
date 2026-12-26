namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System;
using System.Collections.Generic;


public sealed class AttachRetryQueue
{
    public const double MaxSeconds = 30;
    public const int Capacity = 256;

    private sealed record Entry(string Key, Func<string?> Attempt, double Age);

    private readonly List<Entry> _pending = new();

    public int Pending => _pending.Count;

    public int Abandoned { get; private set; }

    public int Recovered { get; private set; }

    public string? LastAbandonReason { get; private set; }

    // Invariant: an attempt returns null once attached, otherwise the reason the reference is not present yet.
    public bool Enqueue(string key, Func<string?> attempt)
    {
        if (_pending.Exists(entry => entry.Key == key)) return true;
        if (_pending.Count >= Capacity)
        {
            Abandoned++;
            LastAbandonReason = $"the attach retry queue is full, so {key} was not queued";
            return false;
        }
        _pending.Add(new Entry(key, attempt, 0));
        return true;
    }

    // Invariant: an entry that an earlier attempt removed or a Clear dropped does not run; the entry is found again by key after its attempt.
    public int Tick(double seconds)
    {
        if (_pending.Count == 0) return 0;
        var recovered = 0;
        foreach (var entry in _pending.ToArray())
        {
            if (!_pending.Contains(entry)) continue;
            string? reason;
            try { reason = entry.Attempt(); }
            catch (Exception failure)
            {
                if (_pending.Remove(entry)) Abandon($"{entry.Key}: {failure.Message}");
                continue;
            }
            var index = _pending.FindIndex(pending => pending.Key == entry.Key);
            if (index < 0)
            {
                if (reason is null) recovered++;
                continue;
            }
            if (reason is null)
            {
                _pending.RemoveAt(index);
                recovered++;
                continue;
            }
            var age = entry.Age + seconds;
            if (age >= MaxSeconds)
            {
                _pending.RemoveAt(index);
                Abandon($"{entry.Key}: still not present after {age:0.#} seconds: {reason}");
            }
            else _pending[index] = entry with { Age = age };
        }
        Recovered += recovered;
        return recovered;
    }

    public void Clear() => _pending.Clear();

    private void Abandon(string reason)
    {
        Abandoned++;
        LastAbandonReason = reason;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
using OpenCommonwealth.Services.Papyrus.Owners;


internal interface IScriptFunctionMetadata
{
    bool DefinesFunction(ulong hostId, string name);
    int? DeclaredParameterCount(ulong hostId, string name);
}

public sealed class ScriptInstance
{
    private readonly string _hostScriptName;
    private readonly IScriptFunctionMetadata _metadata;

    internal ScriptInstance(string scriptName, IScriptFunctionMetadata metadata,
        ulong hostId, IReadOnlyDictionary<string, PapyrusValue> properties,
        PapyrusOwnerId? owner)
    {
        ValidateOwner(owner);
        _hostScriptName = scriptName;
        _metadata = metadata;
        HostId = hostId;
        Properties = properties;
        Owner = owner;
    }

    public string ScriptName => _hostScriptName;

    public bool DefinesFunction(string name) => _metadata.DefinesFunction(HostId, name);

    internal ulong HostId { get; }

    internal int? DeclaredParameterCount(string name) => _metadata.DeclaredParameterCount(HostId, name);

    public IReadOnlyDictionary<string, PapyrusValue> Properties { get; }

    public PapyrusOwnerId? Owner { get; }

    public ScriptLifecycle Lifecycle { get; internal set; } = ScriptLifecycle.NotInitialized;

    public string? Failure { get; internal set; }

    internal Queue<(string Function, PapyrusValue[] Arguments)> Queued { get; } = new();

    public bool Detached { get; internal set; }

    internal bool Discarded { get; set; }

    internal bool Closed { get; set; }

    private static void ValidateOwner(PapyrusOwnerId? owner)
    {
        if (owner is { } identity && string.IsNullOrWhiteSpace(identity.BaseFormKey))
            throw new ArgumentException("a script owner needs a base form identity", nameof(owner));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{

public enum ScriptLifecycle
{
    NotInitialized,
    Initializing,
    Ready,

    Failed,
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System;
using System.Collections.Generic;
using System.Linq;


public enum OverrideOutcome
{
    NotRegistered,
    Declined,
    Handled,
    Refused,
}

public sealed record OverrideResult(OverrideOutcome Outcome, PapyrusValue Value, string? Reason)
{
    public static OverrideResult NotRegistered => new(OverrideOutcome.NotRegistered, PapyrusValue.None, null);

    public static OverrideResult Handled(PapyrusValue value) => new(OverrideOutcome.Handled, value, null);

    public static OverrideResult Declined(string? reason = null) =>
        new(OverrideOutcome.Declined, PapyrusValue.None, reason);

    public static OverrideResult Refused(string reason) => new(OverrideOutcome.Refused, PapyrusValue.None, reason);
}
public sealed record OverrideContext(ScriptInstance Instance, string Function, IReadOnlyList<PapyrusValue> Arguments);

public delegate OverrideResult OverrideHandler(OverrideContext context);
public sealed class ScriptOverrideRegistry
{
    public const string Key = "vm.overrides.synchronous";
    public const int AnyParameterCount = -1;

    private readonly EvidenceGate _gate;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public ScriptOverrideRegistry(EvidenceGate gate) => _gate = gate;

    internal event Action<string, string, int>? Registered;

    internal IEnumerable<(string Script, string Function, int ParamCount)> Entries =>
        _entries.Values
            .Select(entry => (Script: entry.Script, Function: entry.Function, ParamCount: entry.ParameterCount))
            .ToArray();

    public int Count => _entries.Count;

    public int HandledCount { get; private set; }

    public int DeclinedCount { get; private set; }

    public int RefusedCount { get; private set; }

    public int BypassedModdedCount { get; private set; }

    public Func<string, string?>? ActiveScriptSha256 { get; set; }

    public void Register(string script, string function, int parameterCount, OverrideHandler handler)
    {
        RegisterCore(script, function, parameterCount, handler, null);
    }

    public void RegisterVanillaOverride(
        string script,
        string function,
        int parameterCount,
        IEnumerable<string> allowedVanillaHashes,
        OverrideHandler handler)
    {
        var hashes = VanillaScriptOverrideGate.NormalizeHashes(allowedVanillaHashes);
        RegisterCore(script, function, parameterCount, handler, hashes);
    }

    public bool ShouldUseOverride(string script, string function, ReadOnlySpan<byte> pexBytes)
    {
        if (!_entries.TryGetValue(Name(script, function), out var entry))
            return false;
        return entry.AllowedVanillaHashes is null
            || VanillaScriptOverrideGate.ShouldUseOverride(pexBytes, entry.AllowedVanillaHashes);
    }

    private void RegisterCore(
        string script,
        string function,
        int parameterCount,
        OverrideHandler handler,
        IReadOnlySet<string>? allowedVanillaHashes)
    {
        var decision = _gate.Gate(Key);
        if (!decision.Allowed)
        {
            throw new InvalidOperationException($"{decision.Key}: {decision.Reason}");
        }
        if (string.IsNullOrWhiteSpace(script) || string.IsNullOrWhiteSpace(function))
        {
            throw new ArgumentException("an override needs a script and a function");
        }
        _entries[Name(script, function)] = new Entry(script, function, parameterCount, handler, allowedVanillaHashes);
        Registered?.Invoke(script, function, parameterCount);
    }
    public OverrideResult TryInvoke(ScriptInstance instance, string function,
        IReadOnlyList<PapyrusValue> arguments)
    {
        if (!_entries.TryGetValue(Name(instance.ScriptName, function), out var entry))
        {
            return OverrideResult.NotRegistered;
        }

        if (entry.AllowedVanillaHashes is not null)
        {
            var activeHash = ActiveScriptSha256?.Invoke(instance.ScriptName);
            if (!VanillaScriptOverrideGate.IsAllowed(activeHash, entry.AllowedVanillaHashes))
            {
                BypassedModdedCount++;
                DeclinedCount++;
                return OverrideResult.Declined(
                    $"vanilla override bypassed for {instance.ScriptName}.{function}: loaded .pex hash does not match allowed vanilla hashes");
            }
        }

        if (!instance.DefinesFunction(function))
        {
            RefusedCount++;
            return OverrideResult.Refused(
                $"the script {instance.ScriptName} does not define {function}, so an override must not run");
        }
        var declared = instance.DeclaredParameterCount(function);
        if ((declared is { } declaredCount && declaredCount != arguments.Count)
            || (entry.ParameterCount != AnyParameterCount && entry.ParameterCount != arguments.Count))
        {
            RefusedCount++;
            return OverrideResult.Refused(
                $"the override for {function} requires {declared?.ToString() ?? "an unknown number of"} declared arguments and a compatible registered count; received {arguments.Count}");
        }

        var result = entry.Handler(new OverrideContext(instance, function, arguments));
        switch (result.Outcome)
        {
            case OverrideOutcome.Handled:
                HandledCount++;
                break;
            case OverrideOutcome.Declined:
                DeclinedCount++;
                break;
            default:
                RefusedCount++;
                break;
        }
        return result;
    }

    private static string Name(string script, string function) => $"{script}.{function}";

    private sealed record Entry(
        string Script,
        string Function,
        int ParameterCount,
        OverrideHandler Handler,
        IReadOnlySet<string>? AllowedVanillaHashes);
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{

public enum OnInitArrivalPolicy
{
    Refuse,

    QueueAsApproximation,
}
}
