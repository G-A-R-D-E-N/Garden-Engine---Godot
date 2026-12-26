using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.Narrative;

public enum CtdaComparisonOperator : byte
{
    Equal = 0,
    NotEqual = 1,
    GreaterThan = 2,
    GreaterOrEqual = 3,
    LessThan = 4,
    LessOrEqual = 5,
}

/// <summary>
/// Editable CTDA condition row mapping cleanly to <see cref="DialogueCondition"/>.
/// </summary>
public sealed class CtdaConditionRow
{
    public ushort Function { get; set; }
    public string FunctionName { get; set; } = string.Empty;
    public CtdaComparisonOperator Operator { get; set; } = CtdaComparisonOperator.Equal;
    public float Value { get; set; } = 1.0f;
    public int Param1 { get; set; }
    public int Param2 { get; set; }
    public uint RunOn { get; set; }
    public uint Reference { get; set; }
    public string? Parameter1String { get; set; }
    public string? Parameter2String { get; set; }
    public bool UseOr { get; set; }

    public DialogueCondition ToDialogueCondition()
    {
        byte flags = (byte)(((int)Operator << 5) | (UseOr ? 0x01 : 0x00));
        uint rawValue = BitConverter.SingleToUInt32Bits(Value);
        return new DialogueCondition(
            flags,
            rawValue,
            Function,
            Unknown2: 0,
            Param1,
            Param2,
            RunOn,
            Reference,
            Unknown3: 0,
            Parameter1String,
            Parameter2String);
    }

    public static CtdaConditionRow FromDialogueCondition(DialogueCondition condition, string? functionName = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var op = (CtdaComparisonOperator)((condition.FlagsByte >> 5) & 0x07);
        bool useOr = (condition.FlagsByte & 0x01) != 0;
        float val = BitConverter.UInt32BitsToSingle(condition.ComparisonRaw);
        return new CtdaConditionRow
        {
            Function = condition.Function,
            FunctionName = functionName ?? $"Func_{condition.Function}",
            Operator = Enum.IsDefined(op) ? op : CtdaComparisonOperator.Equal,
            Value = val,
            Param1 = condition.Param1,
            Param2 = condition.Param2,
            RunOn = condition.RunOn,
            Reference = condition.Reference,
            Parameter1String = condition.Parameter1String,
            Parameter2String = condition.Parameter2String,
            UseOr = useOr,
        };
    }

    public CtdaConditionRow Clone() => new()
    {
        Function = Function,
        FunctionName = FunctionName,
        Operator = Operator,
        Value = Value,
        Param1 = Param1,
        Param2 = Param2,
        RunOn = RunOn,
        Reference = Reference,
        Parameter1String = Parameter1String,
        Parameter2String = Parameter2String,
        UseOr = UseOr,
    };
}

public sealed class DialogueInfoNode
{
    public required string Id { get; init; }
    public FormKey? FormKey { get; set; }
    public string Prompt { get; set; } = string.Empty;
    public string ResponseText { get; set; } = string.Empty;
    public SceneEmotionType Emotion { get; set; } = SceneEmotionType.Neutral;
    public FormKey? EmotionFormKey { get; set; }
    public FormKey? SoundFormKey { get; set; }
    public int CameraTargetAlias { get; set; } = -1;
    public int CameraLocationAlias { get; set; } = -1;
    public ushort Flags { get; set; }
    public ushort ResetTimeEncoded { get; set; }
    public ushort InterruptPercent { get; set; }
    public string ScriptNotes { get; set; } = string.Empty;
    public string VoiceFile { get; set; } = string.Empty;
    public List<CtdaConditionRow> Conditions { get; } = new();

    public DialogueInfoDraft ToDraft()
    {
        var responseDraft = new DialogueResponseDraft(
            Text: ResponseText,
            ScriptNotes: string.IsNullOrEmpty(ScriptNotes) ? null : ScriptNotes,
            Emotion: EmotionFormKey,
            Sound: SoundFormKey,
            Number: 1,
            InterruptPercent: InterruptPercent,
            CameraTargetAlias: CameraTargetAlias,
            CameraLocationAlias: CameraLocationAlias);

        var conditions = Conditions.Count == 0
            ? null
            : Conditions.Select(c => c.ToDialogueCondition()).ToArray();

        return new DialogueInfoDraft(Flags, ResetTimeEncoded, new[] { responseDraft }, conditions);
    }
}

public sealed class DialogueTopicNode
{
    public required string Id { get; init; }
    public string EditorId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public float Priority { get; set; } = 50f;
    public FormKey? FormKey { get; set; }
    public FormKey? BranchFormKey { get; set; }
    public FormKey? KeywordFormKey { get; set; }
    public byte TopicFlags { get; set; }
    public byte Category { get; set; }
    public ushort Subtype { get; set; }
    public string? SubtypeName { get; set; }
    public List<DialogueInfoNode> Responses { get; } = new();

    public DialogueTopicDraft ToDraft() => new(
        EditorId: string.IsNullOrEmpty(EditorId) ? null : EditorId,
        Name: string.IsNullOrEmpty(Name) ? null : Name,
        Priority: Priority,
        Branch: BranchFormKey,
        Keyword: KeywordFormKey,
        TopicFlags: TopicFlags,
        Category: Category,
        Subtype: Subtype,
        SubtypeName: SubtypeName);
}

public sealed class DialogueBranchNode
{
    public required string Id { get; init; }
    public string EditorId { get; set; } = string.Empty;
    public uint Category { get; set; }
    public uint Flags { get; set; }
    public FormKey? FormKey { get; set; }
    public List<DialogueTopicNode> Topics { get; } = new();

    public DialogueBranchDraft ToDraft() => new(
        EditorId: string.IsNullOrEmpty(EditorId) ? null : EditorId,
        Category: Category,
        Flags: Flags);
}

public sealed record DialogueExportBundle(
    IReadOnlyList<DialogueBranchDraft> Branches,
    IReadOnlyList<(string BranchEditorId, DialogueTopicDraft Topic)> Topics,
    IReadOnlyList<(string TopicEditorId, DialogueInfoDraft Info)> Infos);

/// <summary>
/// Pure C# editor model for DLBR -> DIAL -> INFO hierarchies, CTDA conditions,
/// voice/FUZ preview paths, and Radicle draft export.
/// </summary>
public sealed class DialogueStudioModel
{
    private readonly List<DialogueBranchNode> _branches = new();
    private int _nextId = 1;

    public IReadOnlyList<DialogueBranchNode> Branches => _branches;
    public bool IsDirty { get; private set; }

    public event Action? Changed;

    public DialogueBranchNode AddBranch(string editorId, uint category = 0, uint flags = 0, FormKey? formKey = null)
    {
        if (string.IsNullOrWhiteSpace(editorId))
            throw new ArgumentException("Branch EditorId is required.", nameof(editorId));

        var branch = new DialogueBranchNode
        {
            Id = AllocateId("dlbr"),
            EditorId = editorId.Trim(),
            Category = category,
            Flags = flags,
            FormKey = formKey,
        };
        _branches.Add(branch);
        MarkDirty();
        return branch;
    }

    public bool RemoveBranch(string branchId)
    {
        int removed = _branches.RemoveAll(b => string.Equals(b.Id, branchId, StringComparison.Ordinal));
        if (removed == 0) return false;
        MarkDirty();
        return true;
    }

    public DialogueTopicNode AddTopic(
        string branchId,
        string editorId,
        string name,
        float priority = 50f,
        byte category = 0,
        ushort subtype = 0,
        string? subtypeName = null,
        FormKey? formKey = null)
    {
        var branch = FindBranch(branchId)
            ?? throw new KeyNotFoundException($"Dialogue branch '{branchId}' not found.");
        if (string.IsNullOrWhiteSpace(editorId))
            throw new ArgumentException("Topic EditorId is required.", nameof(editorId));

        var topic = new DialogueTopicNode
        {
            Id = AllocateId("dial"),
            EditorId = editorId.Trim(),
            Name = name ?? string.Empty,
            Priority = priority,
            Category = category,
            Subtype = subtype,
            SubtypeName = subtypeName,
            FormKey = formKey,
            BranchFormKey = branch.FormKey,
        };
        branch.Topics.Add(topic);
        MarkDirty();
        return topic;
    }

    public bool RemoveTopic(string branchId, string topicId)
    {
        var branch = FindBranch(branchId);
        if (branch is null) return false;

        int removed = branch.Topics.RemoveAll(t => string.Equals(t.Id, topicId, StringComparison.Ordinal));
        if (removed == 0) return false;
        MarkDirty();
        return true;
    }

    public DialogueInfoNode AddResponse(
        string branchId,
        string topicId,
        string prompt,
        string responseText,
        SceneEmotionType emotion = SceneEmotionType.Neutral,
        int cameraTargetAlias = -1,
        string voiceFile = "",
        FormKey? formKey = null)
    {
        var topic = FindTopic(branchId, topicId)
            ?? throw new KeyNotFoundException($"Dialogue topic '{topicId}' not found in branch '{branchId}'.");

        var info = new DialogueInfoNode
        {
            Id = AllocateId("info"),
            FormKey = formKey,
            Prompt = prompt ?? string.Empty,
            ResponseText = responseText ?? string.Empty,
            Emotion = emotion,
            CameraTargetAlias = cameraTargetAlias,
            VoiceFile = voiceFile ?? string.Empty,
        };
        topic.Responses.Add(info);
        MarkDirty();
        return info;
    }

    public bool UpdateResponse(
        string branchId,
        string topicId,
        string infoId,
        string? prompt = null,
        string? responseText = null,
        SceneEmotionType? emotion = null,
        int? cameraTargetAlias = null,
        string? voiceFile = null,
        string? scriptNotes = null)
    {
        var info = FindResponse(branchId, topicId, infoId);
        if (info is null) return false;

        bool changed = false;
        if (prompt is not null && !string.Equals(info.Prompt, prompt, StringComparison.Ordinal))
        {
            info.Prompt = prompt;
            changed = true;
        }
        if (responseText is not null && !string.Equals(info.ResponseText, responseText, StringComparison.Ordinal))
        {
            info.ResponseText = responseText;
            changed = true;
        }
        if (emotion.HasValue && info.Emotion != emotion.Value)
        {
            info.Emotion = emotion.Value;
            changed = true;
        }
        if (cameraTargetAlias.HasValue && info.CameraTargetAlias != cameraTargetAlias.Value)
        {
            info.CameraTargetAlias = cameraTargetAlias.Value;
            changed = true;
        }
        if (voiceFile is not null && !string.Equals(info.VoiceFile, voiceFile, StringComparison.Ordinal))
        {
            info.VoiceFile = voiceFile;
            changed = true;
        }
        if (scriptNotes is not null && !string.Equals(info.ScriptNotes, scriptNotes, StringComparison.Ordinal))
        {
            info.ScriptNotes = scriptNotes;
            changed = true;
        }

        if (!changed) return false;
        MarkDirty();
        return true;
    }

    public bool RemoveResponse(string branchId, string topicId, string infoId)
    {
        var topic = FindTopic(branchId, topicId);
        if (topic is null) return false;

        int removed = topic.Responses.RemoveAll(r => string.Equals(r.Id, infoId, StringComparison.Ordinal));
        if (removed == 0) return false;
        MarkDirty();
        return true;
    }

    public bool AddCondition(string branchId, string topicId, string infoId, CtdaConditionRow condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var info = FindResponse(branchId, topicId, infoId);
        if (info is null) return false;

        info.Conditions.Add(condition.Clone());
        MarkDirty();
        return true;
    }

    public bool RemoveCondition(string branchId, string topicId, string infoId, int conditionIndex)
    {
        var info = FindResponse(branchId, topicId, infoId);
        if (info is null || conditionIndex < 0 || conditionIndex >= info.Conditions.Count)
            return false;

        info.Conditions.RemoveAt(conditionIndex);
        MarkDirty();
        return true;
    }

    public DialogueExportBundle ExportDrafts()
    {
        var branchDrafts = new List<DialogueBranchDraft>(_branches.Count);
        var topicDrafts = new List<(string BranchEditorId, DialogueTopicDraft Topic)>();
        var infoDrafts = new List<(string TopicEditorId, DialogueInfoDraft Info)>();

        foreach (var branch in _branches)
        {
            branchDrafts.Add(branch.ToDraft());
            foreach (var topic in branch.Topics)
            {
                topicDrafts.Add((branch.EditorId, topic.ToDraft()));
                foreach (var info in topic.Responses)
                    infoDrafts.Add((topic.EditorId, info.ToDraft()));
            }
        }

        return new DialogueExportBundle(branchDrafts, topicDrafts, infoDrafts);
    }

    public static string BuildFuzPreviewPath(
        string pluginName,
        string voiceType,
        FormKey? infoFormKey,
        byte responseNumber = 1)
    {
        string plugin = string.IsNullOrWhiteSpace(pluginName) ? "Mod.esp" : pluginName.Trim();
        string voice = string.IsNullOrWhiteSpace(voiceType) ? "DefaultVoice" : voiceType.Trim();
        string formHex = infoFormKey.HasValue
            ? $"{infoFormKey.Value.LocalId:X8}"
            : "00000000";
        return $"Sound/Voice/{plugin}/{voice}/{formHex}_{responseNumber}.fuz";
    }

    public void MarkSaved()
    {
        IsDirty = false;
        Changed?.Invoke();
    }

    public DialogueBranchNode? FindBranch(string branchId) =>
        _branches.FirstOrDefault(b => string.Equals(b.Id, branchId, StringComparison.Ordinal));

    public DialogueTopicNode? FindTopic(string branchId, string topicId) =>
        FindBranch(branchId)?.Topics.FirstOrDefault(t => string.Equals(t.Id, topicId, StringComparison.Ordinal));

    public DialogueInfoNode? FindResponse(string branchId, string topicId, string infoId) =>
        FindTopic(branchId, topicId)?.Responses.FirstOrDefault(r => string.Equals(r.Id, infoId, StringComparison.Ordinal));

    private string AllocateId(string prefix) => $"{prefix}_{_nextId++:D4}";

    private void MarkDirty()
    {
        IsDirty = true;
        Changed?.Invoke();
    }
}
