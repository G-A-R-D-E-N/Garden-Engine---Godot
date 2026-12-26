using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.Narrative;

public enum SceneTimelineActionType
{
    Dialogue,
    Package,
    Timer,
    StartScene,
    PlayerDialogue,
    Radio,
    Move,
    Animation,
}

public sealed class SceneTimelineActor
{
    public int AliasId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public uint BehaviorFlags { get; set; }
}

public sealed class SceneTimelinePhase
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public List<CtdaConditionRow> StartConditions { get; set; } = new();
    public List<CtdaConditionRow> EndConditions { get; set; } = new();
}

public sealed class SceneTimelineAction
{
    public required string Id { get; init; }
    public int ActorAliasId { get; set; }
    public int StartPhase { get; set; }
    public int EndPhase { get; set; }
    public SceneTimelineActionType ActionType { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

public sealed record SceneOverlapIssue(
    int ActorAliasId,
    string FirstActionId,
    string SecondActionId,
    int OverlapStartPhase,
    int OverlapEndPhase,
    string Message);

/// <summary>
/// Pure C# editor model for SCEN multi-actor phase/action timelines with overlap validation
/// and Radicle <see cref="SceneDraft"/> export.
/// </summary>
public sealed class SceneTimelineModel
{
    private readonly List<SceneTimelineActor> _actors = new();
    private readonly List<SceneTimelinePhase> _phases = new();
    private readonly List<SceneTimelineAction> _actions = new();
    private int _nextActionId = 1;

    public string EditorId { get; set; } = "NewScene";
    public uint Flags { get; set; }
    public uint Index { get; set; }
    public IReadOnlyList<SceneTimelineActor> Actors => _actors;
    public IReadOnlyList<SceneTimelinePhase> Phases => _phases;
    public IReadOnlyList<SceneTimelineAction> Actions => _actions;
    public bool IsDirty { get; private set; }

    public event Action? Changed;

    public SceneTimelineModel(string editorId = "NewScene", uint flags = 0, uint index = 0)
    {
        EditorId = editorId;
        Flags = flags;
        Index = index;
    }

    public SceneTimelineActor AddActor(int aliasId, string displayName, uint behaviorFlags = 0)
    {
        if (_actors.Any(a => a.AliasId == aliasId))
            throw new InvalidOperationException($"Actor alias {aliasId} is already present in this scene.");

        var actor = new SceneTimelineActor
        {
            AliasId = aliasId,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? $"Alias_{aliasId}" : displayName.Trim(),
            BehaviorFlags = behaviorFlags,
        };
        _actors.Add(actor);
        _actors.Sort((a, b) => a.AliasId.CompareTo(b.AliasId));
        MarkDirty();
        return actor;
    }

    public bool RemoveActor(int aliasId)
    {
        int removed = _actors.RemoveAll(a => a.AliasId == aliasId);
        if (removed == 0) return false;

        _actions.RemoveAll(a => a.ActorAliasId == aliasId);
        MarkDirty();
        return true;
    }

    public SceneTimelinePhase AddPhase(
        string name,
        IEnumerable<CtdaConditionRow>? startConditions = null,
        IEnumerable<CtdaConditionRow>? endConditions = null)
    {
        var phase = new SceneTimelinePhase
        {
            Index = _phases.Count,
            Name = string.IsNullOrWhiteSpace(name) ? $"Phase {_phases.Count}" : name.Trim(),
            StartConditions = startConditions?.Select(c => c.Clone()).ToList() ?? new List<CtdaConditionRow>(),
            EndConditions = endConditions?.Select(c => c.Clone()).ToList() ?? new List<CtdaConditionRow>(),
        };
        _phases.Add(phase);
        MarkDirty();
        return phase;
    }

    public bool RemovePhase(int index)
    {
        if (index < 0 || index >= _phases.Count) return false;

        _phases.RemoveAt(index);
        for (int i = 0; i < _phases.Count; i++)
            _phases[i].Index = i;

        for (int i = _actions.Count - 1; i >= 0; i--)
        {
            var action = _actions[i];
            if (action.StartPhase == index && action.EndPhase == index)
            {
                _actions.RemoveAt(i);
                continue;
            }
            if (action.StartPhase > index) action.StartPhase--;
            if (action.EndPhase >= index) action.EndPhase--;
            if (_phases.Count == 0 || action.EndPhase < action.StartPhase)
                _actions.RemoveAt(i);
        }

        MarkDirty();
        return true;
    }

    public SceneTimelineAction AddAction(
        int actorAliasId,
        int startPhase,
        int endPhase,
        SceneTimelineActionType actionType,
        string label,
        string notes = "")
    {
        if (!_actors.Any(a => a.AliasId == actorAliasId))
            throw new InvalidOperationException($"Actor alias {actorAliasId} does not exist in this scene.");
        ValidatePhaseRange(startPhase, endPhase);

        var action = new SceneTimelineAction
        {
            Id = $"act_{_nextActionId++:D4}",
            ActorAliasId = actorAliasId,
            StartPhase = startPhase,
            EndPhase = endPhase,
            ActionType = actionType,
            Label = string.IsNullOrWhiteSpace(label) ? actionType.ToString() : label.Trim(),
            Notes = notes ?? string.Empty,
        };
        _actions.Add(action);
        MarkDirty();
        return action;
    }

    public bool UpdateAction(
        string actionId,
        int? startPhase = null,
        int? endPhase = null,
        SceneTimelineActionType? actionType = null,
        string? label = null,
        string? notes = null)
    {
        var action = _actions.FirstOrDefault(a => string.Equals(a.Id, actionId, StringComparison.Ordinal));
        if (action is null) return false;

        int nextStart = startPhase ?? action.StartPhase;
        int nextEnd = endPhase ?? action.EndPhase;
        ValidatePhaseRange(nextStart, nextEnd);

        action.StartPhase = nextStart;
        action.EndPhase = nextEnd;
        if (actionType.HasValue) action.ActionType = actionType.Value;
        if (label is not null) action.Label = label;
        if (notes is not null) action.Notes = notes;

        MarkDirty();
        return true;
    }

    public bool RemoveAction(string actionId)
    {
        int removed = _actions.RemoveAll(a => string.Equals(a.Id, actionId, StringComparison.Ordinal));
        if (removed == 0) return false;
        MarkDirty();
        return true;
    }

    public IReadOnlyList<SceneOverlapIssue> ValidateOverlaps()
    {
        var issues = new List<SceneOverlapIssue>();

        foreach (var group in _actions.GroupBy(a => a.ActorAliasId))
        {
            var sorted = group
                .OrderBy(a => a.StartPhase)
                .ThenBy(a => a.EndPhase)
                .ThenBy(a => a.Id, StringComparer.Ordinal)
                .ToList();

            for (int i = 0; i < sorted.Count; i++)
            {
                for (int j = i + 1; j < sorted.Count; j++)
                {
                    var first = sorted[i];
                    var second = sorted[j];
                    if (second.StartPhase > first.EndPhase)
                        break;

                    int overlapStart = Math.Max(first.StartPhase, second.StartPhase);
                    int overlapEnd = Math.Min(first.EndPhase, second.EndPhase);
                    string actorName = _actors.FirstOrDefault(a => a.AliasId == group.Key)?.DisplayName
                        ?? $"Alias_{group.Key}";

                    issues.Add(new SceneOverlapIssue(
                        group.Key,
                        first.Id,
                        second.Id,
                        overlapStart,
                        overlapEnd,
                        $"Actor '{actorName}' has overlapping actions '{first.Label}' and '{second.Label}' on phases {overlapStart}-{overlapEnd}."));
                }
            }
        }

        return issues;
    }

    public bool HasOverlapForAction(string actionId) =>
        ValidateOverlaps().Any(o =>
            string.Equals(o.FirstActionId, actionId, StringComparison.Ordinal) ||
            string.Equals(o.SecondActionId, actionId, StringComparison.Ordinal));

    public SceneDraft ToDraft() => new(EditorId, Flags, Index);

    public void MarkSaved()
    {
        IsDirty = false;
        Changed?.Invoke();
    }

    private void ValidatePhaseRange(int startPhase, int endPhase)
    {
        if (_phases.Count == 0)
            throw new InvalidOperationException("Add at least one phase before adding actions.");
        if (startPhase < 0 || startPhase >= _phases.Count)
            throw new ArgumentOutOfRangeException(nameof(startPhase), $"Start phase {startPhase} is out of bounds (0..{_phases.Count - 1}).");
        if (endPhase < startPhase || endPhase >= _phases.Count)
            throw new ArgumentOutOfRangeException(nameof(endPhase), $"End phase {endPhase} must be between {startPhase} and {_phases.Count - 1}.");
    }

    private void MarkDirty()
    {
        IsDirty = true;
        Changed?.Invoke();
    }
}
