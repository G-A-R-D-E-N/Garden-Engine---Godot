using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Hkx;

public interface IBehaviourGraphService
{
    bool SetAnimationVariableFloat(string refKey, string name, double value);
    bool SetAnimationVariableInt(string refKey, string name, int value);
    bool SetAnimationVariableBool(string refKey, string name, bool value);
    bool TryGetAnimationVariable(string refKey, string name, out double value);
    bool SendAnimationEvent(string refKey, string eventName);
    string? ActiveBehaviourClip(string refKey) => null;
    bool TryGetBehaviourVariable(string refKey, string name, out double value) =>
        TryGetAnimationVariable(refKey, name, out value);
}

public sealed class BehaviourVariableStore : IBehaviourGraphService
{
    private readonly Dictionary<string, BehaviourGraphEvaluator> _graphs = new(StringComparer.OrdinalIgnoreCase);

    public void Register(string refKey, BehaviourGraphEvaluator evaluator)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        ArgumentNullException.ThrowIfNull(evaluator);
        _graphs[refKey.Trim()] = evaluator;
    }

    public void Unregister(string refKey)
    {
        if (!string.IsNullOrWhiteSpace(refKey)) _graphs.Remove(refKey.Trim());
    }

    public BehaviourGraphEvaluator? GraphOf(string refKey) =>
        refKey is not null && _graphs.TryGetValue(refKey.Trim(), out var evaluator) ? evaluator : null;

    public bool SetAnimationVariableFloat(string refKey, string name, double value) =>
        GraphOf(refKey)?.TrySetVariable(name, value) == true;

    public bool SetAnimationVariableInt(string refKey, string name, int value) =>
        SetAnimationVariableFloat(refKey, name, value);

    public bool SetAnimationVariableBool(string refKey, string name, bool value) =>
        SetAnimationVariableFloat(refKey, name, value ? 1 : 0);

    public bool TryGetAnimationVariable(string refKey, string name, out double value)
    {
        value = 0;
        return GraphOf(refKey)?.TryGetVariable(name, out value) == true;
    }

    public bool SendAnimationEvent(string refKey, string eventName) =>
        GraphOf(refKey)?.SendEvent(eventName) == true;

    public string? ActiveBehaviourClip(string refKey) => GraphOf(refKey)?.ActiveClip(0);
}
