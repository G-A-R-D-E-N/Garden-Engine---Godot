using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Core.Hkx;

public enum BehaviourVariableKind
{
    Bool,
    Int32,
    Real,
    Unsupported,
}

public sealed record BehaviourVariableDefinition(string Name, BehaviourVariableKind Kind, double InitialValue);

public sealed record BehaviourStateDefinition(int Id, string Clip);

public sealed record BehaviourTransitionDefinition(int From, int To, string Event, string Condition, float Duration);

public sealed record BehaviourMachineDefinition(
    string Name,
    int StartState,
    IReadOnlyList<BehaviourStateDefinition> States,
    IReadOnlyList<BehaviourTransitionDefinition> Transitions);

public sealed record BehaviourGraphDefinition(
    IReadOnlyList<BehaviourVariableDefinition> Variables,
    IReadOnlyList<string> Events,
    IReadOnlyList<BehaviourMachineDefinition> Machines);

public sealed record BehaviourTransitionRaised(int MachineIndex, int From, int To, string Event, float Duration, int TransitionIndex);

public enum BehaviourDispatchResult
{
    Transitioned,
    NoEligibleTransition,
    AmbiguousTransition,
}

public sealed class BehaviourGraphEvaluator
{
    public const int AnyState = -1;

    private static readonly Regex ConditionPattern = new(
        @"^\s*(!?)([A-Za-z_]\w*)\s*(?:(==|!=|<=|>=|<|>)\s*(-?\d+(?:\.\d+)?))?\s*$",
        RegexOptions.Compiled);

    private readonly Dictionary<string, BehaviourVariableKind> _kinds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _initialValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _events = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MachineState> _machines = new();
    private readonly List<string> _issues = new();
    private IReadOnlyList<BehaviourTransitionRaised> _lastTransitions = Array.Empty<BehaviourTransitionRaised>();

    private sealed class MachineState(
        BehaviourMachineDefinition definition,
        Dictionary<int, string> clipByState,
        int startState)
    {
        public BehaviourMachineDefinition Definition { get; } = definition;
        public Dictionary<int, string> ClipByState { get; } = clipByState;
        public int StartState { get; } = startState;
        public int Current { get; set; } = startState;

        public MachineState Copy() => new(Definition, ClipByState, StartState);
    }

    private readonly record struct ParsedCondition(bool Negated, string Name, string Operator, double Operand);

    public BehaviourGraphEvaluator(BehaviourGraphDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        IndexVariables(definition.Variables);
        IndexEvents(definition.Events);
        IndexMachines(definition.Machines);
    }

    private BehaviourGraphEvaluator(BehaviourGraphEvaluator template)
    {
        _kinds = template._kinds;
        _initialValues = template._initialValues;
        _events = template._events;
        _issues = template._issues;
        _values = new Dictionary<string, double>(template._initialValues, StringComparer.OrdinalIgnoreCase);
        _pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _machines = template._machines.Select(machine => machine.Copy()).ToList();
        _lastTransitions = Array.Empty<BehaviourTransitionRaised>();
    }

    public BehaviourGraphEvaluator Fork() => new(this);

    public IReadOnlyList<string> Issues => _issues;

    public bool IsValid => _issues.Count == 0;

    public IReadOnlyList<string> VariableNames => _kinds.Keys.ToArray();

    public IReadOnlyList<string> EventNames => _events.ToArray();

    public int MachineCount => _machines.Count;

    public IReadOnlyList<BehaviourTransitionRaised> LastTransitions => _lastTransitions;

    public IReadOnlyList<string> PendingEvents => _pending.OrderBy(name => name, StringComparer.Ordinal).ToArray();

    public event Action<BehaviourTransitionRaised>? TransitionRaised;

    private void IndexVariables(IReadOnlyList<BehaviourVariableDefinition>? variables)
    {
        foreach (var variable in variables ?? Array.Empty<BehaviourVariableDefinition>())
        {
            if (variable is null || string.IsNullOrWhiteSpace(variable.Name))
            {
                _issues.Add("graph declares a variable without a name");
                continue;
            }
            if (!_kinds.TryAdd(variable.Name, variable.Kind))
            {
                _issues.Add($"graph declares variable '{variable.Name}' more than once");
                continue;
            }
            if (variable.Kind == BehaviourVariableKind.Unsupported) continue;
            double initial = variable.InitialValue;
            if (!double.IsFinite(initial))
            {
                _issues.Add($"variable '{variable.Name}' has a non-finite initial value");
                initial = 0;
            }
            initial = Coerce(variable.Kind, initial);
            _values[variable.Name] = initial;
            _initialValues[variable.Name] = initial;
        }
    }

    private void IndexEvents(IReadOnlyList<string>? events)
    {
        foreach (var name in events ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                _issues.Add("graph declares an event without a name");
                continue;
            }
            if (!_events.Add(name)) _issues.Add($"graph declares event '{name}' more than once");
        }
    }

    private void IndexMachines(IReadOnlyList<BehaviourMachineDefinition>? machines)
    {
        foreach (var machine in machines ?? Array.Empty<BehaviourMachineDefinition>())
        {
            if (machine is null)
            {
                _issues.Add("graph declares a missing state machine");
                continue;
            }
            _machines.Add(IndexMachine(machine));
        }
    }

    private MachineState IndexMachine(BehaviourMachineDefinition machine)
    {
        var states = machine.States ?? Array.Empty<BehaviourStateDefinition>();
        var transitions = machine.Transitions ?? Array.Empty<BehaviourTransitionDefinition>();
        var label = string.IsNullOrWhiteSpace(machine.Name) ? "state machine" : $"'{machine.Name}'";
        var clips = new Dictionary<int, string>();
        foreach (var state in states)
        {
            if (state is null)
            {
                _issues.Add($"{label} declares a missing state");
                continue;
            }
            if (!clips.TryAdd(state.Id, state.Clip ?? ""))
                _issues.Add($"{label} declares state {state.Id} more than once");
        }
        int start = ResolveStart(machine, clips, label);
        var normalized = new BehaviourMachineDefinition(machine.Name ?? "", start, states, transitions);
        ValidateTransitions(transitions, clips, label);
        return new MachineState(normalized, clips, start);
    }

    private int ResolveStart(BehaviourMachineDefinition machine, Dictionary<int, string> clips, string label)
    {
        if (clips.Count == 0)
        {
            _issues.Add($"{label} has no states");
            return AnyState;
        }
        if (clips.ContainsKey(machine.StartState)) return machine.StartState;
        _issues.Add($"{label} starts at state {machine.StartState}, which it does not declare");
        return clips.Keys.First();
    }

    private void ValidateTransitions(
        IReadOnlyList<BehaviourTransitionDefinition> transitions,
        Dictionary<int, string> clips,
        string label)
    {
        foreach (var transition in transitions)
        {
            if (transition is null)
            {
                _issues.Add($"{label} declares a missing transition");
                continue;
            }
            if (!clips.ContainsKey(transition.To))
                _issues.Add($"{label} transitions to undeclared state {transition.To}");
            if (transition.From != AnyState && !clips.ContainsKey(transition.From))
                _issues.Add($"{label} transitions from undeclared state {transition.From}");
            if (transition.Event is { Length: > 0 } && !_events.Contains(transition.Event))
                _issues.Add($"{label} waits for undeclared event '{transition.Event}'");
            ValidateCondition(transition.Condition, label);
            if (!float.IsFinite(transition.Duration) || transition.Duration < 0)
                _issues.Add($"{label} has a transition with an invalid duration");
        }
    }

    private void ValidateCondition(string? condition, string label)
    {
        if (condition is not { Length: > 0 }) return;
        if (!TryParseCondition(condition, out var parsed))
        {
            _issues.Add($"{label} has a malformed transition condition '{condition}'");
            return;
        }
        if (!_kinds.ContainsKey(parsed.Name))
            _issues.Add($"{label} condition '{condition}' reads undeclared variable '{parsed.Name}'");
    }

    private static double Coerce(BehaviourVariableKind kind, double value) => kind switch
    {
        BehaviourVariableKind.Bool => value == 0 ? 0 : 1,
        BehaviourVariableKind.Int32 => Math.Truncate(Math.Clamp(value, int.MinValue, int.MaxValue)),
        _ => value,
    };

    public bool HasVariable(string name) => name is not null && _kinds.ContainsKey(name);

    public bool HasEvent(string name) => name is not null && _events.Contains(name);

    public BehaviourVariableKind? KindOf(string name) =>
        name is not null && _kinds.TryGetValue(name, out var kind) ? kind : null;

    public bool TrySetVariable(string name, double value)
    {
        if (name is null || !double.IsFinite(value)) return false;
        if (!_values.ContainsKey(name)) return false;
        _values[name] = Coerce(_kinds[name], value);
        return true;
    }

    public bool TryGetVariable(string name, out double value)
    {
        value = 0;
        return name is not null && _values.TryGetValue(name, out value);
    }

    public bool SendEvent(string name)
    {
        if (name is null || !_events.Contains(name)) return false;
        _pending.Add(name);
        return true;
    }

    public void ClearPendingEvents() => _pending.Clear();

    public void Reset()
    {
        _values.Clear();
        foreach (var pair in _initialValues) _values[pair.Key] = pair.Value;
        _pending.Clear();
        _lastTransitions = Array.Empty<BehaviourTransitionRaised>();
        foreach (var machine in _machines) machine.Current = machine.StartState;
    }

    public int? CurrentState(int machineIndex) =>
        IsMachineIndex(machineIndex) ? _machines[machineIndex].Current : null;

    public bool SetCurrentState(int machineIndex, int stateId)
    {
        if (!IsMachineIndex(machineIndex)) return false;
        var machine = _machines[machineIndex];
        if (!machine.ClipByState.ContainsKey(stateId)) return false;
        machine.Current = stateId;
        return true;
    }

    public string? ActiveClip(int machineIndex)
    {
        if (!IsMachineIndex(machineIndex)) return null;
        var machine = _machines[machineIndex];
        return machine.ClipByState.TryGetValue(machine.Current, out var clip) ? clip : null;
    }

    private bool IsMachineIndex(int machineIndex) => (uint)machineIndex < (uint)_machines.Count;

    public IReadOnlyList<BehaviourTransitionRaised> Evaluate()
    {
        var raisedAll = new List<BehaviourTransitionRaised>();
        var consumedEvents = new List<string>();
        for (int i = 0; i < _machines.Count; i++)
        {
            if (_machines[i].ClipByState.Count == 0) continue;
            if (SelectMachineCore(i, _machines[i].Current, false, out var raised) != BehaviourDispatchResult.Transitioned || raised is null) continue;
            _machines[i].Current = raised.To;
            raisedAll.Add(raised);
            if (raised.Event.Length > 0) consumedEvents.Add(raised.Event);
        }
        foreach (var consumed in consumedEvents) _pending.Remove(consumed);
        _lastTransitions = raisedAll;
        foreach (var raised in raisedAll) TransitionRaised?.Invoke(raised);
        return raisedAll;
    }

    public BehaviourDispatchResult SelectMachine(int machineIndex, int currentStateId, out BehaviourTransitionRaised? raised) =>
        SelectMachineCore(machineIndex, currentStateId, true, out raised);

    private BehaviourDispatchResult SelectMachineCore(int machineIndex, int currentStateId, bool consumeEvent, out BehaviourTransitionRaised? raised)
    {
        raised = null;
        if (!IsMachineIndex(machineIndex)) return BehaviourDispatchResult.NoEligibleTransition;
        _machines[machineIndex].Current = _machines[machineIndex].ClipByState.ContainsKey(currentStateId)
            ? currentStateId
            : _machines[machineIndex].Current;
        var transitions = _machines[machineIndex].Definition.Transitions;
        BehaviourTransitionDefinition? chosen = null;
        int chosenIndex = -1;
        var destinations = new HashSet<(int To, float Duration)>();
        for (int i = 0; i < transitions.Count; i++)
        {
            var transition = transitions[i];
            if (transition is null || !IsEligible(transition, currentStateId)) continue;
            if (destinations.Add((transition.To, transition.Duration)) && destinations.Count > 1)
                return BehaviourDispatchResult.AmbiguousTransition;
            if (chosen is null) { chosen = transition; chosenIndex = i; }
        }
        if (chosen is null) return BehaviourDispatchResult.NoEligibleTransition;
        if (consumeEvent && chosen.Event is { Length: > 0 }) _pending.Remove(chosen.Event);
        int from = chosen.From == AnyState ? currentStateId : chosen.From;
        raised = new BehaviourTransitionRaised(machineIndex, from, chosen.To, chosen.Event ?? "", chosen.Duration, chosenIndex);
        return BehaviourDispatchResult.Transitioned;
    }

    private bool IsEligible(BehaviourTransitionDefinition transition, int currentStateId)
    {
        if (transition.From != AnyState && transition.From != currentStateId) return false;
        if (transition.Event is { Length: > 0 } && !_pending.Contains(transition.Event)) return false;
        return ConditionHolds(transition.Condition);
    }

    public bool EvaluateCondition(string? expression)
    {
        if (expression is null) return false;
        if (expression.Length == 0) return true;
        return TryParseCondition(expression, out var parsed) && Holds(parsed);
    }

    private bool ConditionHolds(string? expression)
    {
        if (expression is not { Length: > 0 }) return true;
        return TryParseCondition(expression, out var parsed) && Holds(parsed);
    }

    private bool Holds(ParsedCondition parsed)
    {
        if (!_values.TryGetValue(parsed.Name, out var value)) return false;
        if (parsed.Negated) value = value == 0 ? 1 : 0;
        if (parsed.Operator.Length == 0) return value != 0;
        return parsed.Operator switch
        {
            "==" => value == parsed.Operand,
            "!=" => value != parsed.Operand,
            "<" => value < parsed.Operand,
            ">" => value > parsed.Operand,
            "<=" => value <= parsed.Operand,
            ">=" => value >= parsed.Operand,
            _ => false,
        };
    }

    private static bool TryParseCondition(string expression, out ParsedCondition parsed)
    {
        parsed = default;
        var match = ConditionPattern.Match(expression);
        if (!match.Success) return false;
        double operand = match.Groups[4].Success
            ? double.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture)
            : 0;
        if (match.Groups[4].Success && !double.IsFinite(operand)) return false;
        parsed = new ParsedCondition(
            match.Groups[1].Value == "!",
            match.Groups[2].Value,
            match.Groups[3].Value,
            operand);
        return true;
    }
}
