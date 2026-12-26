using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public static class QuestAliasIds
{
    public static QuestStoredStructure WithAliasIds(this QuestStoredStructure structure) =>
        structure with { Aliases = structure.Aliases.Select(WithId).ToArray() };

    private static QuestStoredAlias WithId(QuestStoredAlias alias) =>
        alias is { Kind: Radicle.Interop.Native.QuestAliasKind.Collection, Id: null, CollectionEntries: [var entry, ..] }
            ? alias with { Kind = Radicle.Interop.Native.QuestAliasKind.Reference, Id = entry.Id }
            : alias;
}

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
            .Select(row => new QuestDefinition(row.Key, row.StartGameEnabled, row.Structure.WithAliasIds()))
            .ToList();
    }

    public QuestRuntimeData ReadRuntime(IRecordEnvironment env) => env.ReadQuestRuntime(Key);

    public IReadOnlyList<QuestRuntimePropertyEntry> ReadProperties(IRecordEnvironment env) => env.ReadQuestProperties(Key);

    // Requires: pluginIndex is the index of the plugin that holds the winning quest record.
    public IReadOnlyList<(ushort Stage, int Entry, string Text)> LogTexts(StringTables strings, int pluginIndex)
    {
        var resolve = TextLookup(strings, pluginIndex, "CNAM");
        var logs = new List<(ushort Stage, int Entry, string Text)>();
        foreach (var stage in Stages)
            for (var entry = 0; entry < stage.Logs.Count; entry++)
                if (ResolveText(stage.Logs[entry].Text, resolve) is { Length: > 0 } text)
                    logs.Add((stage.Index, entry, text));
        return logs;
    }

    public IReadOnlyList<(ushort Index, uint Flags, string Text)> ObjectiveTexts(StringTables strings, int pluginIndex)
    {
        var resolve = TextLookup(strings, pluginIndex, "NNAM");
        var objectives = new List<(ushort Index, uint Flags, string Text)>();
        foreach (var objective in Objectives)
            if (ResolveText(objective.Text, resolve) is { } text && !string.IsNullOrWhiteSpace(text))
                objectives.Add((objective.Index, objective.Flags, text));
        return objectives;
    }

    private static Func<uint, byte[]?> TextLookup(StringTables strings, int pluginIndex, string subrecord)
    {
        var source = StringTables.SourceFor("QUST", subrecord);
        return id => strings.Lookup(pluginIndex, source, id);
    }

    private static string? ResolveText(QuestStoredText? stored, Func<uint, byte[]?> lookup) =>
        stored switch
        {
            { StringId: { } id } => lookup(id) is { } bytes ? GameText.Decode(bytes) : null,
            { InlineBytes: { } inline } => GameText.Decode(inline),
            _ => null,
        };
}
