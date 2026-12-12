using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus.Quest;

// Invariant: the script/fragment decode is per quest and on demand; ReadAll never runs it, and text stays raw until LogTexts.
public sealed record QuestDefinition(FormKey Key, bool StartGameEnabled, QuestStoredStructure Structure)
{
    public IReadOnlyList<QuestStoredStage> Stages => Structure.Stages;

    public IReadOnlyList<QuestStoredObjective> Objectives => Structure.Objectives;

    public IReadOnlyList<QuestStoredAlias> Aliases => Structure.Aliases;

    public static IReadOnlyList<QuestDefinition> ReadAll(IRecordEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return env.ReadQuestBulk()
            .Select(row => new QuestDefinition(row.Key, row.StartGameEnabled, row.Structure))
            .ToList();
    }

    public QuestRuntimeData ReadRuntime(IRecordEnvironment env) => env.ReadQuestRuntime(Key);

    public IReadOnlyList<QuestRuntimePropertyEntry> ReadProperties(IRecordEnvironment env) => env.ReadQuestProperties(Key);

    // Requires: pluginIndex is the index of the plugin that holds the winning quest record.
    public IReadOnlyList<(ushort Stage, string Text)> LogTexts(StringTables strings, int pluginIndex, Encoding encoding)
    {
        var resolve = TextLookup(strings, pluginIndex, "CNAM");
        var logs = new List<(ushort Stage, string Text)>();
        foreach (var stage in Stages)
            foreach (var log in stage.Logs)
                if (ResolveText(log.Text, resolve, encoding) is { Length: > 0 } text)
                    logs.Add((stage.Index, text));
        return logs;
    }

    public IReadOnlyList<(ushort Index, uint Flags, string Text)> ObjectiveTexts(StringTables strings, int pluginIndex, Encoding encoding)
    {
        var resolve = TextLookup(strings, pluginIndex, "NNAM");
        var objectives = new List<(ushort Index, uint Flags, string Text)>();
        foreach (var objective in Objectives)
            if (ResolveText(objective.Text, resolve, encoding) is { } text && !string.IsNullOrWhiteSpace(text))
                objectives.Add((objective.Index, objective.Flags, text));
        return objectives;
    }

    private static Func<uint, byte[]?> TextLookup(StringTables strings, int pluginIndex, string subrecord)
    {
        var source = StringTables.SourceFor("QUST", subrecord);
        return id => strings.Lookup(pluginIndex, source, id);
    }

    private static string? ResolveText(QuestStoredText? stored, Func<uint, byte[]?> lookup, Encoding encoding) =>
        stored switch
        {
            { StringId: { } id } => lookup(id) is { } bytes ? encoding.GetString(bytes) : null,
            { InlineBytes: { } inline } => encoding.GetString(inline),
            _ => null,
        };
}
