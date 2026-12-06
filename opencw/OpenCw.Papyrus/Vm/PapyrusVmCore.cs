namespace OpenCommonwealth.Services.Papyrus.Vm
{
using OpenCommonwealth.Services.Papyrus.Owners;


public sealed record EngineObjectReference(string Identity)
{
    public EngineObjectReference(PapyrusOwnerId owner) : this(owner.Key) => Owner = owner;

    public PapyrusOwnerId? Owner { get; }

    // Invariant: the most derived script type the record is known to have; Radicle refuses a downcast from any other typed handle.
    public string? ScriptType { get; init; }
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{

public static class EvidenceKeys
{
    public const string Frames = "vm.frames.explicit_stack";
    public const string Return = "vm.control_flow.return";
    public const string Parameters = "vm.parameters.passing";
    public const string NativeTarget = "vm.native.target_contract";
    public const string Assignment = "vm.assignment.defaults";
    public const string Arithmetic = "vm.arithmetic.comparisons";
    public const string Types = "vm.types.casts_and_tests";
    public const string Dispatch = "vm.dispatch.property_and_function";
    public const string Arrays = "vm.arrays.semantics";
    public const string Structs = "vm.structs.semantics";
    public const string Waits = "vm.latent.waits";
    public const string States = "vm.states.gotostate";
    public const string Variables = "vm.variables.instance_storage";
    public const string OnInitBarrier = "vm.lifecycle.oninit_barrier";
    public const string EventDuringOnInit = "vm.lifecycle.event_during_oninit";
    public const string SchedulerBudget = "vm.scheduler.instruction_budget";
    public const string Host = "vm.host.single_script_host";
    public const string FailClosed = "vm.errors.fail_closed";
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
public enum EvidenceStatus
{
    Proven,
    Unproven,
    Contradicted,
    Approximated,
    EnginePolicy,
}
public sealed class EvidenceRegistry
{
    public const string SchemaName = "garden.papyrus.evidence-registry";

    private readonly Dictionary<string, EvidenceStatus> _statuses;

    private EvidenceRegistry(Dictionary<string, EvidenceStatus> statuses) => _statuses = statuses;

    public int Count => _statuses.Count;

    public static EvidenceRegistry Load(string json)
    {
        JsonNode root;
        try
        {
            root = JsonNode.Parse(json) ?? throw new FormatException("the evidence registry was empty");
        }
        catch (JsonException error)
        {
            throw new FormatException("the evidence registry is not valid JSON", error);
        }

        if (root is not JsonObject registry)
        {
            throw new FormatException("the evidence registry must be a JSON object");
        }
        if ((string?)registry["schema"] != SchemaName)
        {
            throw new FormatException($"the evidence registry schema must be {SchemaName}");
        }
        if (registry["rows"] is not JsonArray rows)
        {
            throw new FormatException("the evidence registry must carry a rows array");
        }

        var statuses = new Dictionary<string, EvidenceStatus>(StringComparer.Ordinal);
        foreach (var entry in rows)
        {
            if (entry is not JsonObject row)
            {
                continue;
            }
            var key = (string?)row["key"] ?? throw new FormatException("an evidence row has no key");
            var status = ParseStatus((string?)row["status"]);
            statuses[key] = status;
        }
        if (statuses.Count == 0)
        {
            throw new FormatException("the evidence registry has no rows");
        }
        return new EvidenceRegistry(statuses);
    }

    public bool TryStatus(string key, out EvidenceStatus status) => _statuses.TryGetValue(key, out status);

    public EvidenceStatus StatusFor(string key) =>
        _statuses.TryGetValue(key, out var status)
            ? status
            : throw new KeyNotFoundException($"the evidence registry has no row for {key}");

    public bool Has(string key) => _statuses.ContainsKey(key);

    private static EvidenceStatus ParseStatus(string? text) => text switch
    {
        "PROVEN" => EvidenceStatus.Proven,
        "UNPROVEN" => EvidenceStatus.Unproven,
        "CONTRADICTED" => EvidenceStatus.Contradicted,
        "APPROXIMATED" => EvidenceStatus.Approximated,
        "ENGINE_POLICY" => EvidenceStatus.EnginePolicy,
        _ => throw new FormatException($"unknown evidence status {text}"),
    };
}

public enum GateOutcome
{
    Allowed,
    Approximated,
    Stopped,
}

public sealed record GateDecision(GateOutcome Outcome, string Key, EvidenceStatus Status, string Reason)
{
    public bool Allowed => Outcome != GateOutcome.Stopped;
}

// Invariant: unproven, contradicted and unknown keys are allowed and counted as stops, never refused.
public sealed class EvidenceGate
{
    private readonly EvidenceRegistry _registry;
    private readonly Dictionary<string, int> _stops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _approximations = new(StringComparer.Ordinal);

    public EvidenceGate(EvidenceRegistry registry) => _registry = registry;

    public int StopCount { get; private set; }

    public int ApproximationCount { get; private set; }

    public IReadOnlyDictionary<string, int> Stops => _stops;

    public IReadOnlyDictionary<string, int> Approximations => _approximations;

    public GateDecision Gate(string key) => Gate(key, countApproximation: true);

    internal GateDecision Gate(string key, bool countApproximation)
    {
        if (!_registry.TryStatus(key, out var status))
        {
            StopCount++;
            Bump(_stops, key);
            return new GateDecision(GateOutcome.Allowed, key, EvidenceStatus.Unproven,
                "the evidence registry has no row for this key; allowed and counted");
        }

        switch (status)
        {
            case EvidenceStatus.Proven:
                return new GateDecision(GateOutcome.Allowed, key, status, "proven");
            case EvidenceStatus.EnginePolicy:
                return new GateDecision(GateOutcome.Allowed, key, status, "a deliberate Garden decision");
            case EvidenceStatus.Approximated:
                if (countApproximation)
                {
                    ApproximationCount++;
                    Bump(_approximations, key);
                }
                return new GateDecision(GateOutcome.Approximated, key, status,
                    "Garden implements this only in part and reports every reliance");
            default:
                StopCount++;
                Bump(_stops, key);
                return new GateDecision(GateOutcome.Allowed, key, status,
                    status == EvidenceStatus.Contradicted
                        ? "the measurement contradicts the hypothesis this relies on; allowed and counted"
                        : "the behavior is unproven; allowed and counted");
        }
    }

    private static void Bump(Dictionary<string, int> counters, string key) =>
        counters[key] = counters.TryGetValue(key, out var count) ? count + 1 : 1;
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System;
using System.Collections.Generic;

public interface INativeRegistrationTarget
{
    void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body,
        NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null);
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
public readonly record struct NativeId(string Script, string Function)
{
    public bool Equals(NativeId other) =>
        string.Equals(Script, other.Script, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Function, other.Function, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() =>
        HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Script ?? ""),
            StringComparer.OrdinalIgnoreCase.GetHashCode(Function ?? ""));

    public override string ToString() => $"{Script}.{Function}";
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System;
using System.Collections.Generic;
using System.Linq;
public sealed record NativeDescriptor(NativeId Native, NativeTargetKind Kind, string EvidenceKey);
public sealed class NativeSet
{
    public static readonly NativeId DebugTrace = new("Debug", "Trace");
    public static readonly NativeId DebugNotification = new("Debug", "Notification");
    public static readonly NativeId DebugMessageBox = new("Debug", "MessageBox");

    public const string TraceKey = "vm.native.debug_trace";
    public const string NotificationKey = "vm.native.debug_notification";
    public const string MessageBoxKey = "vm.native.debug_message_box";

    private readonly EvidenceGate _gate;
    private readonly Dictionary<NativeId, Entry> _natives = new();
    private readonly List<string> _traces = new();

    public NativeSet(EvidenceGate gate) => _gate = gate;

    public int Count => _natives.Count;

    public int Refusals { get; private set; }

    public IReadOnlyList<string> Traces => _traces;

    internal void RecordTrace(string line) => _traces.Add(line);

    public IReadOnlyList<NativeDescriptor> Descriptors =>
        _natives.Values.Select(entry => entry.Descriptor)
            .OrderBy(descriptor => descriptor.Native.ToString(), StringComparer.Ordinal)
            .ToList();

    public void Bind(NativeId name, NativeTargetKind kind, string evidenceKey,
        Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body)
    {
        if (string.IsNullOrWhiteSpace(evidenceKey))
        {
            throw new ArgumentException($"the native {name} must declare its evidence key", nameof(evidenceKey));
        }
        if (!_gate.Gate(evidenceKey).Allowed)
        {
            throw new InvalidOperationException($"the evidence registry does not allow binding {name}");
        }
        _natives[name] = new Entry(new NativeDescriptor(name, kind, evidenceKey), body);
    }
    public void BindBaseSet()
    {
        Bind(DebugTrace, NativeTargetKind.Static, TraceKey, arguments =>
        {
            _traces.Add(arguments.Count > 0 ? arguments[0].ToString() : "");
            return PapyrusValue.None;
        });
        Bind(DebugNotification, NativeTargetKind.Static, NotificationKey, arguments =>
        {
            _traces.Add("notification: " + (arguments.Count > 0 ? arguments[0].ToString() : ""));
            return PapyrusValue.None;
        });
        Bind(DebugMessageBox, NativeTargetKind.Static, MessageBoxKey, arguments =>
        {
            _traces.Add("messagebox: " + (arguments.Count > 0 ? arguments[0].ToString() : ""));
            return PapyrusValue.None;
        });
    }

    public void Install(INativeRegistrationTarget host)
    {
        foreach (var entry in _natives.Values)
        {
            host.RegisterNative(entry.Descriptor.Native, entry.Body, entry.Descriptor.Kind);
        }
    }
    public PapyrusValue Invoke(NativeId name, IReadOnlyList<PapyrusValue> arguments)
    {
        if (!_natives.TryGetValue(name, out var entry))
        {
            Refusals++;
            throw new InvalidOperationException($"the native set does not bind {name}");
        }
        var decision = _gate.Gate(entry.Descriptor.EvidenceKey);
        if (!decision.Allowed)
        {
            Refusals++;
            throw new InvalidOperationException($"{decision.Key}: {decision.Reason}");
        }
        return entry.Body(arguments);
    }

    private sealed record Entry(
        NativeDescriptor Descriptor,
        Func<IReadOnlyList<PapyrusValue>, PapyrusValue> Body);
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
public enum NativeTargetKind
{
    Static,
    ScriptInstance,
    EngineObject,
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System;


public sealed class NativeWait : Exception
{
    public const string Key = "vm.native.latent";

    public NativeWait(long token) : base($"waiting on token {token}")
    {
        if (token <= 0) throw new ArgumentOutOfRangeException(nameof(token));
        Token = token;
    }

    public long Token { get; }
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{

public static class PapyrusHostDefaults
{
    public const int StepBudget = 4096;
    public const int FrameDepthLimit = 256;
    public const int DefaultMaxParksPerEvent = 8;
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System.Globalization;
public readonly record struct PapyrusValue
{
    private PapyrusValue(PapyrusValueKind kind, long integer, double real, bool flag, string? text, object? reference,
        IReadOnlyList<PapyrusValue>? elements = null, IReadOnlyDictionary<string, PapyrusValue>? members = null)
    {
        Kind = kind;
        Integer = integer;
        Real = real;
        Flag = flag;
        Text = text;
        Reference = reference;
        Elements = elements;
        Members = members;
    }

    public PapyrusValueKind Kind { get; }

    public long Integer { get; }

    public double Real { get; }

    public bool Flag { get; }

    public string? Text { get; }

    public object? Reference { get; }

    public IReadOnlyList<PapyrusValue>? Elements { get; }

    public IReadOnlyDictionary<string, PapyrusValue>? Members { get; }

    public static PapyrusValue None => default;

    // Invariant: Papyrus Integer is 32-bit, so Integer always holds an int32; wider input wraps modulo 2^32 like Radicle's parseInteger and iadd.
    public static PapyrusValue FromInt(long value) => new(PapyrusValueKind.Int, unchecked((int)value), 0, false, null, null);

    public static PapyrusValue FromFloat(double value) => new(PapyrusValueKind.Float, 0, value, false, null, null);

    public static PapyrusValue FromBool(bool value) => new(PapyrusValueKind.Bool, 0, 0, value, null, null);

    public static PapyrusValue FromString(string value) =>
        new(PapyrusValueKind.String, 0, 0, false, value ?? "", null);

    public static PapyrusValue FromObject(object reference) =>
        new(PapyrusValueKind.Object, 0, 0, false, null, reference);

    public static PapyrusValue FromArray(IReadOnlyList<PapyrusValue> elements) =>
        new(PapyrusValueKind.Array, 0, 0, false, null, null, elements);

    public static PapyrusValue FromStruct(IReadOnlyDictionary<string, PapyrusValue> members) =>
        new(PapyrusValueKind.Struct, 0, 0, false, null, null, null, members);

    public override string ToString() => Kind switch
    {
        PapyrusValueKind.None => "None",
        PapyrusValueKind.Int => Integer.ToString(CultureInfo.InvariantCulture),
        PapyrusValueKind.Float => Real.ToString("R", CultureInfo.InvariantCulture),
        PapyrusValueKind.Bool => Flag ? "True" : "False",
        PapyrusValueKind.String => Text ?? "",
        PapyrusValueKind.Array => $"Array[{Elements?.Count ?? 0}]",
        PapyrusValueKind.Struct => $"Struct[{Members?.Count ?? 0}]",
        _ => Reference?.ToString() ?? "Object",
    };
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{
public enum PapyrusValueKind
{
    None,
    Int,
    Float,
    Bool,
    String,
    Object,
    Array,
    Struct,
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{

public sealed record VmResult(
    VmStopReason Reason,
    PapyrusValue Value,
    string? Key,
    string? Message,
    int Instructions)
{
    public bool Completed => Reason == VmStopReason.Completed;
}
}

namespace OpenCommonwealth.Services.Papyrus.Vm
{

public enum VmStopReason
{
    Completed,
    GateStopped,

    BudgetExhausted,
    Paused,
    ModelError,

    NativeFailed,
    FrameDepthExceeded,

    Waiting,
}
}
