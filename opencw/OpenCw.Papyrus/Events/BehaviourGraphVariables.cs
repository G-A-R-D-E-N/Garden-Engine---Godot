namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Core.Hkx;

public sealed record BehaviourVariableInfo(string Name, string Kind, double InitialValue, Vector4? InitialVector = null);

public sealed record BehaviourTransitionInfo(int From, int To, string Event, string Condition, float Duration);

public sealed class ReferenceBehaviourGraphVariables
{
    private static readonly IReadOnlyList<BehaviourStateDefinition> NoStates = Array.Empty<BehaviourStateDefinition>();

    private readonly Dictionary<string, BehaviourVariableInfo> _variables;
    private readonly Dictionary<string, Vector4> _vectorValues;
    private readonly Dictionary<string, Vector4> _initialVectors;
    private readonly List<BehaviourTransitionInfo> _transitions;
    private readonly BehaviourGraphEvaluator _evaluator;

    private ReferenceBehaviourGraphVariables(
        IEnumerable<BehaviourVariableInfo> variables,
        IEnumerable<string> events,
        IEnumerable<BehaviourTransitionInfo> transitions)
    {
        _variables = new Dictionary<string, BehaviourVariableInfo>(StringComparer.Ordinal);
        _vectorValues = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        _initialVectors = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        _transitions = new List<BehaviourTransitionInfo>();
        foreach (var variable in variables)
        {
            if (variable is null || string.IsNullOrWhiteSpace(variable.Name)) continue;
            if (_variables.TryAdd(variable.Name, variable) && IsVectorKind(variable.Kind) &&
                variable.InitialVector is { } v && IsFinite(v))
            {
                _vectorValues[variable.Name] = v;
                _initialVectors[variable.Name] = v;
            }
        }
        foreach (var transition in transitions)
            if (transition is not null) _transitions.Add(transition);
        _evaluator = BuildEvaluator(InitialSources(), events, _transitions);
    }

    private ReferenceBehaviourGraphVariables(ReferenceBehaviourGraphVariables source)
    {
        _variables = source._variables;
        _initialVectors = source._initialVectors;
        _vectorValues = new Dictionary<string, Vector4>(source._vectorValues, StringComparer.Ordinal);
        _transitions = source._transitions;
        _evaluator = source._evaluator.Fork();
    }

    public IReadOnlyList<BehaviourVariableInfo> Variables => _variables.Values.ToArray();

    public IReadOnlyList<string> Events => _evaluator.EventNames;

    public IReadOnlyList<BehaviourTransitionInfo> Transitions => _transitions;

    public static ReferenceBehaviourGraphVariables Empty { get; } = new(
        Array.Empty<BehaviourVariableInfo>(),
        Array.Empty<string>(),
        Array.Empty<BehaviourTransitionInfo>());

    public static ReferenceBehaviourGraphVariables From(
        IEnumerable<BehaviourVariableInfo> variables,
        IEnumerable<string> events,
        IEnumerable<BehaviourTransitionInfo> transitions) =>
        new(variables, events, transitions);

    public static ReferenceBehaviourGraphVariables CopyOf(ReferenceBehaviourGraphVariables source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new(source);
    }

    public bool HasVariable(string name) => _evaluator.HasVariable(name);

    public bool HasEvent(string name) => _evaluator.HasEvent(name);

    public string? KindOf(string name)
    {
        if (name is not null && _variables.TryGetValue(name, out var info) && IsVectorKind(info.Kind))
            return info.Kind;
        return _evaluator.KindOf(name)?.ToString();
    }

    public bool TrySetVariable(string name, double value) => _evaluator.TrySetVariable(name, value);

    public bool TryGetVariable(string name, out double value) => _evaluator.TryGetVariable(name, out value);

    public bool TrySetVectorVariable(string name, Vector4 value)
    {
        if (name is null || !IsFinite(value) || !_variables.TryGetValue(name, out var info) || !IsVectorKind(info.Kind))
            return false;
        _vectorValues[name] = value;
        return true;
    }

    public bool TryGetVectorVariable(string name, out Vector4 value)
    {
        value = default;
        return name is not null && _vectorValues.TryGetValue(name, out value);
    }

    public bool SendEvent(string name) => _evaluator.SendEvent(name);

    public BehaviourTransitionInfo? SelectTransition(int currentState)
    {
        if (_evaluator.SelectMachine(0, currentState, out var raised) != BehaviourDispatchResult.Transitioned || raised is null)
            return null;
        int index = raised.TransitionIndex;
        return index >= 0 && index < _transitions.Count ? _transitions[index] : null;
    }

    public void RestoreEvent(BehaviourTransitionInfo transition)
    {
        if (transition is { Event.Length: > 0 } raised) _evaluator.SendEvent(raised.Event);
    }

    public BehaviourGraphEvaluator ToEvaluator(
        int startState,
        IReadOnlyDictionary<int, string> sequences)
    {
        var states = sequences
            .Select(pair => new BehaviourStateDefinition(pair.Key, pair.Value))
            .ToList();
        var transitions = _transitions
            .Select(transition => new BehaviourTransitionDefinition(
                transition.From, transition.To, transition.Event, transition.Condition, transition.Duration))
            .ToList();
        var machine = new BehaviourMachineDefinition("", startState, states, transitions);
        return new BehaviourGraphEvaluator(new BehaviourGraphDefinition(
            CurrentSources().ToList(),
            Events,
            new[] { machine }));
    }

    public void Reset()
    {
        _evaluator.Reset();
        _vectorValues.Clear();
        foreach (var pair in _initialVectors) _vectorValues[pair.Key] = pair.Value;
    }

    private static bool IsVectorKind(string kind) =>
        kind is "Vector3" or "Vector4" or "Quaternion";

    private static bool IsFinite(Vector4 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);

    private static BehaviourGraphEvaluator BuildEvaluator(
        IEnumerable<BehaviourVariableDefinition> variables,
        IEnumerable<string> events,
        IEnumerable<BehaviourTransitionInfo> transitions)
    {
        var machine = new BehaviourMachineDefinition(
            "",
            BehaviourGraphEvaluator.AnyState,
            NoStates,
            transitions
                .Select(transition => new BehaviourTransitionDefinition(
                    transition.From, transition.To, transition.Event, transition.Condition, transition.Duration))
                .ToList());
        return new BehaviourGraphEvaluator(new BehaviourGraphDefinition(
            variables.ToList(),
            events.Where(name => !string.IsNullOrWhiteSpace(name)).ToArray(),
            new[] { machine }));
    }

    private IEnumerable<BehaviourVariableDefinition> InitialSources() =>
        _variables.Values.Select(variable => new BehaviourVariableDefinition(
            variable.Name,
            ParseKind(variable.Kind),
            variable.InitialValue));

    private IEnumerable<BehaviourVariableDefinition> CurrentSources() =>
        _variables.Values.Select(variable => new BehaviourVariableDefinition(
            variable.Name,
            ParseKind(variable.Kind),
            _evaluator.TryGetVariable(variable.Name, out var value) ? value : variable.InitialValue));

    private static BehaviourVariableKind ParseKind(string kind) => kind switch
    {
        "Bool" => BehaviourVariableKind.Bool,
        "Int32" => BehaviourVariableKind.Int32,
        "Real" => BehaviourVariableKind.Real,
        _ => BehaviourVariableKind.Unsupported,
    };
}
}
