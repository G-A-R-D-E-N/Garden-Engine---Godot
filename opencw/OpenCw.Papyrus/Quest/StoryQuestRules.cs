using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;
using QuestScope = Radicle.Interop.Native.QuestScope;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public static class StoryQuestRules
{
    private const string FlagsPath = "QUST\\Flags";
    private const string TypePath = "QUST\\Type";
    // Constraint: stage flag bits in the stored QUST stage record; the C# binding exposes the raw byte only.
    private const byte RunOnStopStage = 0x04;
    private const byte KeepInstanceStage = 0x08;

    public static bool IsRunOnce(IRecordEnvironment env, FormKey quest) =>
        env.Winner(quest) is not { } record
        || RecordFieldSchemaEx.ValueOf("QUST", FlagsPath, "Run Once") is not { } mask
        || !long.TryParse(env.GetField(record, FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags)
        || (flags & mask) != 0;

    public static QuestStageRules? StageRules(IRecordEnvironment env, FormKey quest)
    {
        if (env.Winner(quest) is not { } record || env.ReadQuestStructure(quest) is not { } read || !read.Structure.StagesSupported) return null;
        long.TryParse(env.GetField(record, FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags);
        bool Has(string name) => RecordFieldSchemaEx.ValueOf("QUST", FlagsPath, name) is { } mask && (flags & mask) != 0;
        var stages = read.Structure.Stages;
        var miscellaneous = RecordFieldSchemaEx.ValueOf("QUST", TypePath, "Miscellaneous") is { } misc
            && long.TryParse(env.GetField(record, TypePath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var type)
            && type == misc;
        return new(stages.Select(stage => (int)stage.Index).ToHashSet(), Has("Allow repeated stages"),
            stages.Where(stage => (stage.Flags & RunOnStopStage) != 0).Select(stage => (int)stage.Index).ToArray(),
            Has("Start Game Enabled"), miscellaneous,
            stages.Where(stage => (stage.Flags & KeepInstanceStage) != 0).Select(stage => (int)stage.Index).ToHashSet());
    }

    public static bool ConditionsPass(IRecordEnvironment env, FormKey quest, QuestConditionContext context)
    {
        if (env.Winner(quest) is not { } record || env.ReadQuestStructure(quest) is not { } read) return false;
        if (read.Structure.Unsupported.Any(entry => entry.Scope == QuestScope.StoryManager)) return false;
        return read.Structure.ConditionLists.Where(list => list.Scope == QuestScope.StoryManager)
            .All(list => list.Supported && (list.Conditions.Count == 0
                || QuestConditions.Verdict(env, record, quest, list.Conditions, context) == RuleVerdict.True));
    }

    public static RuleVerdict NodeVerdict(IRecordEnvironment env, FormKey node,
        IReadOnlyList<QuestStoredCondition> conditions, QuestConditionContext context) =>
        env.Winner(node) is { } record
            ? QuestConditions.Verdict(env, record, null, conditions, context)
            : RuleVerdict.Unevaluable;
}
