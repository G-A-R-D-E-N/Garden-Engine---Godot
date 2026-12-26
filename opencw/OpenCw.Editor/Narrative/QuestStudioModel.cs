using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.Narrative;

[Flags]
public enum QuestStageFlags : ushort
{
    None = 0,
    StartUpStage = 1 << 1,
    ShutDownStage = 1 << 2,
    KeepInstanceDataFromHereOn = 1 << 3,
}

public enum QuestAliasFillType
{
    Reference,
    UniqueActor,
    CreateReferenceToObject,
    Location,
    FindMatchingReference,
    ExternalAlias,
    ForcedReference,
}

[Flags]
public enum QuestAliasFlags : uint
{
    None = 0,
    Optional = 1 << 0,
    QuestObject = 1 << 1,
    AllowReuseInQuest = 1 << 2,
    AllowDead = 1 << 3,
    Protected = 1 << 4,
    Essential = 1 << 5,
    UsesStoredText = 1 << 6,
    InitialDisabled = 1 << 7,
}

public sealed class QuestHeader
{
    public string EditorId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public byte Priority { get; set; } = 50;
    public bool StartGameEnabled { get; set; }
    public bool RunOnce { get; set; }
    public bool AllowRepeatedStages { get; set; }

    public QuestHeader Clone() => new()
    {
        EditorId = EditorId,
        Name = Name,
        Priority = Priority,
        StartGameEnabled = StartGameEnabled,
        RunOnce = RunOnce,
        AllowRepeatedStages = AllowRepeatedStages,
    };
}

public sealed record QuestStageLog(string Text, string ConditionSummary = "");

public sealed class QuestStage
{
    public int Index { get; set; }
    public QuestStageFlags Flags { get; set; }
    public List<QuestStageLog> Logs { get; set; } = new();
    public string FragmentSource { get; set; } = string.Empty;
    public int? NextStageIndex { get; set; }

    public QuestStage Clone() => new()
    {
        Index = Index,
        Flags = Flags,
        Logs = Logs.ToList(),
        FragmentSource = FragmentSource,
        NextStageIndex = NextStageIndex,
    };
}

public sealed class QuestObjective
{
    public int Index { get; set; }
    public string DisplayText { get; set; } = string.Empty;
    public List<int> TargetAliasIds { get; set; } = new();
    public bool CompletedByDefault { get; set; }

    public QuestObjective Clone() => new()
    {
        Index = Index,
        DisplayText = DisplayText,
        TargetAliasIds = TargetAliasIds.ToList(),
        CompletedByDefault = CompletedByDefault,
    };
}

public sealed class QuestAlias
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public QuestAliasFillType FillType { get; set; } = QuestAliasFillType.Reference;
    public QuestAliasFlags Flags { get; set; }
    public FormKey? TargetFormKey { get; set; }

    public QuestAlias Clone() => new()
    {
        Id = Id,
        Name = Name,
        FillType = FillType,
        Flags = Flags,
        TargetFormKey = TargetFormKey,
    };
}

public sealed record QuestFlowchartEdge(int FromStageIndex, int ToStageIndex, string Label, bool IsInferred);

/// <summary>
/// Pure C# editor model for a QUST record with stages, objectives, aliases,
/// dirty tracking, reset snapshot, and computed flowchart edges.
/// </summary>
public sealed class QuestStudioModel
{
    private static readonly Regex SetStageRegex = new(
        @"\bSetStage\s*\(\s*(\d+)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private QuestHeader _header;
    private List<QuestStage> _stages;
    private List<QuestObjective> _objectives;
    private List<QuestAlias> _aliases;
    private Snapshot _snapshot;

    public QuestHeader Header => _header;
    public IReadOnlyList<QuestStage> Stages => _stages;
    public IReadOnlyList<QuestObjective> Objectives => _objectives;
    public IReadOnlyList<QuestAlias> Aliases => _aliases;
    public IReadOnlyList<QuestFlowchartEdge> FlowchartEdges { get; private set; } = Array.Empty<QuestFlowchartEdge>();
    public bool IsDirty { get; private set; }

    public event Action? Changed;

    public QuestStudioModel(
        QuestHeader? header = null,
        IEnumerable<QuestStage>? stages = null,
        IEnumerable<QuestObjective>? objectives = null,
        IEnumerable<QuestAlias>? aliases = null)
    {
        _header = header?.Clone() ?? new QuestHeader();
        _stages = stages?.Select(s => s.Clone()).OrderBy(s => s.Index).ToList() ?? new List<QuestStage>();
        _objectives = objectives?.Select(o => o.Clone()).OrderBy(o => o.Index).ToList() ?? new List<QuestObjective>();
        _aliases = aliases?.Select(a => a.Clone()).OrderBy(a => a.Id).ToList() ?? new List<QuestAlias>();
        _snapshot = CaptureSnapshot();
        RecomputeEdges();
    }

    public void UpdateHeader(
        string? editorId = null,
        string? name = null,
        byte? priority = null,
        bool? startGameEnabled = null,
        bool? runOnce = null,
        bool? allowRepeatedStages = null)
    {
        bool changed = false;
        if (editorId is not null && !string.Equals(_header.EditorId, editorId, StringComparison.Ordinal))
        {
            _header.EditorId = editorId;
            changed = true;
        }
        if (name is not null && !string.Equals(_header.Name, name, StringComparison.Ordinal))
        {
            _header.Name = name;
            changed = true;
        }
        if (priority.HasValue && _header.Priority != priority.Value)
        {
            _header.Priority = priority.Value;
            changed = true;
        }
        if (startGameEnabled.HasValue && _header.StartGameEnabled != startGameEnabled.Value)
        {
            _header.StartGameEnabled = startGameEnabled.Value;
            changed = true;
        }
        if (runOnce.HasValue && _header.RunOnce != runOnce.Value)
        {
            _header.RunOnce = runOnce.Value;
            changed = true;
        }
        if (allowRepeatedStages.HasValue && _header.AllowRepeatedStages != allowRepeatedStages.Value)
        {
            _header.AllowRepeatedStages = allowRepeatedStages.Value;
            changed = true;
        }

        if (changed)
            MarkDirty();
    }

    public QuestStage AddStage(
        int index,
        QuestStageFlags flags = QuestStageFlags.None,
        string? fragmentSource = null,
        int? nextStageIndex = null)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Stage index cannot be negative.");
        if (_stages.Any(s => s.Index == index))
            throw new InvalidOperationException($"Stage {index} already exists.");

        var stage = new QuestStage
        {
            Index = index,
            Flags = flags,
            FragmentSource = fragmentSource ?? string.Empty,
            NextStageIndex = nextStageIndex,
        };
        _stages.Add(stage);
        _stages.Sort((a, b) => a.Index.CompareTo(b.Index));
        RecomputeEdges();
        MarkDirty();
        return stage;
    }

    public bool RemoveStage(int index)
    {
        int removed = _stages.RemoveAll(s => s.Index == index);
        if (removed == 0) return false;

        foreach (var stage in _stages)
        {
            if (stage.NextStageIndex == index)
                stage.NextStageIndex = null;
        }

        RecomputeEdges();
        MarkDirty();
        return true;
    }

    public bool UpdateStage(
        int index,
        QuestStageFlags? flags = null,
        string? fragmentSource = null,
        int? nextStageIndex = null,
        bool clearNextStage = false)
    {
        var stage = _stages.FirstOrDefault(s => s.Index == index);
        if (stage is null) return false;

        bool changed = false;
        if (flags.HasValue && stage.Flags != flags.Value)
        {
            stage.Flags = flags.Value;
            changed = true;
        }
        if (fragmentSource is not null && !string.Equals(stage.FragmentSource, fragmentSource, StringComparison.Ordinal))
        {
            stage.FragmentSource = fragmentSource;
            changed = true;
        }
        if (clearNextStage && stage.NextStageIndex.HasValue)
        {
            stage.NextStageIndex = null;
            changed = true;
        }
        else if (nextStageIndex.HasValue && stage.NextStageIndex != nextStageIndex)
        {
            stage.NextStageIndex = nextStageIndex;
            changed = true;
        }

        if (!changed) return false;

        RecomputeEdges();
        MarkDirty();
        return true;
    }

    public bool AddStageLog(int stageIndex, string text, string conditionSummary = "")
    {
        var stage = _stages.FirstOrDefault(s => s.Index == stageIndex);
        if (stage is null) return false;

        stage.Logs.Add(new QuestStageLog(text ?? string.Empty, conditionSummary ?? string.Empty));
        MarkDirty();
        return true;
    }

    public QuestObjective AddObjective(
        int index,
        string displayText,
        IEnumerable<int>? targetAliasIds = null,
        bool completedByDefault = false)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Objective index cannot be negative.");
        if (_objectives.Any(o => o.Index == index))
            throw new InvalidOperationException($"Objective {index} already exists.");

        var objective = new QuestObjective
        {
            Index = index,
            DisplayText = displayText ?? string.Empty,
            TargetAliasIds = targetAliasIds?.Distinct().ToList() ?? new List<int>(),
            CompletedByDefault = completedByDefault,
        };
        _objectives.Add(objective);
        _objectives.Sort((a, b) => a.Index.CompareTo(b.Index));
        MarkDirty();
        return objective;
    }

    public bool RemoveObjective(int index)
    {
        int removed = _objectives.RemoveAll(o => o.Index == index);
        if (removed == 0) return false;
        MarkDirty();
        return true;
    }

    public QuestAlias AddAlias(
        int id,
        string name,
        QuestAliasFillType fillType = QuestAliasFillType.Reference,
        QuestAliasFlags flags = QuestAliasFlags.None,
        FormKey? targetFormKey = null)
    {
        if (id < 0)
            throw new ArgumentOutOfRangeException(nameof(id), "Alias ID cannot be negative.");
        if (_aliases.Any(a => a.Id == id))
            throw new InvalidOperationException($"Alias {id} already exists.");

        var alias = new QuestAlias
        {
            Id = id,
            Name = name ?? string.Empty,
            FillType = fillType,
            Flags = flags,
            TargetFormKey = targetFormKey,
        };
        _aliases.Add(alias);
        _aliases.Sort((a, b) => a.Id.CompareTo(b.Id));
        MarkDirty();
        return alias;
    }

    public bool RemoveAlias(int id)
    {
        int removed = _aliases.RemoveAll(a => a.Id == id);
        if (removed == 0) return false;

        foreach (var objective in _objectives)
            objective.TargetAliasIds.Remove(id);

        MarkDirty();
        return true;
    }

    public IReadOnlyList<QuestFlowchartEdge> ComputeFlowchartEdges()
    {
        var validIndices = _stages.Select(s => s.Index).ToHashSet();
        var edges = new List<QuestFlowchartEdge>();
        var seen = new HashSet<(int From, int To)>();

        foreach (var stage in _stages)
        {
            if (stage.NextStageIndex.HasValue && validIndices.Contains(stage.NextStageIndex.Value))
            {
                var key = (stage.Index, stage.NextStageIndex.Value);
                if (seen.Add(key))
                    edges.Add(new QuestFlowchartEdge(stage.Index, stage.NextStageIndex.Value, "Next", IsInferred: false));
            }

            if (!string.IsNullOrWhiteSpace(stage.FragmentSource))
            {
                foreach (Match match in SetStageRegex.Matches(stage.FragmentSource))
                {
                    if (int.TryParse(match.Groups[1].Value, out int target) &&
                        target != stage.Index &&
                        validIndices.Contains(target))
                    {
                        var key = (stage.Index, target);
                        if (seen.Add(key))
                            edges.Add(new QuestFlowchartEdge(stage.Index, target, $"SetStage({target})", IsInferred: true));
                    }
                }
            }
        }

        return edges
            .OrderBy(e => e.FromStageIndex)
            .ThenBy(e => e.ToStageIndex)
            .ToList();
    }

    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(_header.EditorId))
            issues.Add("Quest EditorId is required.");

        if (_stages.Count > 0 && !_stages.Any(s => s.Flags.HasFlag(QuestStageFlags.StartUpStage)))
            issues.Add("No stage is marked as StartUpStage.");

        var aliasIds = _aliases.Select(a => a.Id).ToHashSet();
        foreach (var objective in _objectives)
        {
            foreach (int targetId in objective.TargetAliasIds)
            {
                if (!aliasIds.Contains(targetId))
                    issues.Add($"Objective {objective.Index} references missing alias ID {targetId}.");
            }
        }

        return issues;
    }

    public void MarkSaved()
    {
        _snapshot = CaptureSnapshot();
        IsDirty = false;
        Changed?.Invoke();
    }

    public void Reset()
    {
        _header = _snapshot.Header.Clone();
        _stages = _snapshot.Stages.Select(s => s.Clone()).ToList();
        _objectives = _snapshot.Objectives.Select(o => o.Clone()).ToList();
        _aliases = _snapshot.Aliases.Select(a => a.Clone()).ToList();
        IsDirty = false;
        RecomputeEdges();
        Changed?.Invoke();
    }

    internal void MarkDirtyExternally() => MarkDirty();

    private void RecomputeEdges() => FlowchartEdges = ComputeFlowchartEdges();

    private void MarkDirty()
    {
        IsDirty = true;
        Changed?.Invoke();
    }

    private Snapshot CaptureSnapshot() => new(
        _header.Clone(),
        _stages.Select(s => s.Clone()).ToList(),
        _objectives.Select(o => o.Clone()).ToList(),
        _aliases.Select(a => a.Clone()).ToList());

    private sealed record Snapshot(
        QuestHeader Header,
        List<QuestStage> Stages,
        List<QuestObjective> Objectives,
        List<QuestAlias> Aliases);
}

public sealed record WizardStageInput(
    int Index,
    string LogEntry = "",
    QuestStageFlags Flags = QuestStageFlags.None,
    string FragmentSource = "");

public sealed record WizardObjectiveInput(
    int Index,
    string DisplayText,
    IReadOnlyList<int>? TargetAliasIds = null);

public sealed record WizardAliasInput(
    int Id,
    string Name,
    QuestAliasFillType FillType = QuestAliasFillType.Reference,
    QuestAliasFlags Flags = QuestAliasFlags.None,
    FormKey? TargetFormKey = null);

/// <summary>
/// Generates a complete, validated <see cref="QuestStudioModel"/> from New Quest Wizard inputs.
/// </summary>
public sealed class NewQuestWizardModel
{
    public string EditorId { get; set; } = string.Empty;
    public string QuestName { get; set; } = string.Empty;
    public byte Priority { get; set; } = 50;
    public bool StartGameEnabled { get; set; } = true;
    public bool RunOnce { get; set; }
    public bool AllowRepeatedStages { get; set; }
    public List<WizardStageInput> InitialStages { get; set; } = new();
    public List<WizardObjectiveInput> InitialObjectives { get; set; } = new();
    public List<WizardAliasInput> Aliases { get; set; } = new();

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(EditorId))
            errors.Add("EditorId is required.");
        else if (EditorId.Any(char.IsWhiteSpace))
            errors.Add("EditorId must not contain whitespace.");

        if (string.IsNullOrWhiteSpace(QuestName))
            errors.Add("QuestName is required.");

        var dupStages = InitialStages.GroupBy(s => s.Index).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupStages.Count > 0)
            errors.Add($"Duplicate stage indices: {string.Join(", ", dupStages)}.");

        var dupObjectives = InitialObjectives.GroupBy(o => o.Index).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupObjectives.Count > 0)
            errors.Add($"Duplicate objective indices: {string.Join(", ", dupObjectives)}.");

        var dupAliases = Aliases.GroupBy(a => a.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupAliases.Count > 0)
            errors.Add($"Duplicate alias IDs: {string.Join(", ", dupAliases)}.");

        var aliasIds = Aliases.Select(a => a.Id).ToHashSet();
        foreach (var obj in InitialObjectives)
        {
            if (obj.TargetAliasIds is null) continue;
            foreach (int targetId in obj.TargetAliasIds)
            {
                if (!aliasIds.Contains(targetId))
                    errors.Add($"Objective {obj.Index} references unknown alias ID {targetId}.");
            }
        }

        return errors;
    }

    public QuestStudioModel Build()
    {
        var errors = Validate();
        if (errors.Count > 0)
            throw new InvalidOperationException($"Cannot build quest: {string.Join(" ", errors)}");

        var header = new QuestHeader
        {
            EditorId = EditorId.Trim(),
            Name = QuestName.Trim(),
            Priority = Priority,
            StartGameEnabled = StartGameEnabled,
            RunOnce = RunOnce,
            AllowRepeatedStages = AllowRepeatedStages,
        };

        var orderedStages = InitialStages.OrderBy(s => s.Index).ToList();
        var stages = new List<QuestStage>(orderedStages.Count);
        for (int i = 0; i < orderedStages.Count; i++)
        {
            var input = orderedStages[i];
            var flags = input.Flags;
            if (i == 0 && !orderedStages.Any(s => s.Flags.HasFlag(QuestStageFlags.StartUpStage)))
                flags |= QuestStageFlags.StartUpStage;

            var stage = new QuestStage
            {
                Index = input.Index,
                Flags = flags,
                FragmentSource = input.FragmentSource ?? string.Empty,
                NextStageIndex = i + 1 < orderedStages.Count ? orderedStages[i + 1].Index : null,
            };
            if (!string.IsNullOrWhiteSpace(input.LogEntry))
                stage.Logs.Add(new QuestStageLog(input.LogEntry.Trim()));

            stages.Add(stage);
        }

        var objectives = InitialObjectives
            .OrderBy(o => o.Index)
            .Select(o => new QuestObjective
            {
                Index = o.Index,
                DisplayText = o.DisplayText.Trim(),
                TargetAliasIds = o.TargetAliasIds?.Distinct().ToList() ?? new List<int>(),
            })
            .ToList();

        var aliases = Aliases
            .OrderBy(a => a.Id)
            .Select(a => new QuestAlias
            {
                Id = a.Id,
                Name = a.Name.Trim(),
                FillType = a.FillType,
                Flags = a.Flags,
                TargetFormKey = a.TargetFormKey,
            })
            .ToList();

        var model = new QuestStudioModel(header, stages, objectives, aliases);
        model.MarkDirtyExternally();
        return model;
    }
}
