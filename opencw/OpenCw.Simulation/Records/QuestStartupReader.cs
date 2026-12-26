using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using QuestStartupInput = OpenCommonwealth.Services.Papyrus.Quest.QuestStartupInput;

namespace OpenCommonwealth.Services.Papyrus;

public static class RadicleQuestStartupCore
{
    private static readonly ConcurrentDictionary<string, byte> UnsupportedReported = new();
    private static readonly ConditionalWeakTable<RadicleEnvironment, IReadOnlyList<QuestDefinition>> QuestTables = new();

    public static IReadOnlyList<QuestDefinition> Table(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return QuestTables.GetValue(env, static environment => QuestDefinition.ReadAll(RecordEnvironmentAdapter.Of(environment)));
    }

    public static IReadOnlyList<string> LiveQuestOwners(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return env.WinnersOf("QUST").Select(quest => env.Info(quest).FormKey.ToString()).ToList();
    }

    public static IReadOnlyList<string> PluginPathsOf(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return env.Plugins.Select(plugin => plugin.Path).ToList();
    }

    public static void ReadQuestTable(RadicleEnvironment env) => Table(env);

    public static IReadOnlySet<string> OpeningQuestsOf(RadicleEnvironment env)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in Table(env))
        {
            if (definition.StartGameEnabled) found.Add(definition.Key.ToString());
        }
        if (NewGameStartReader.OpeningQuest(env) is { } opening) found.Add(opening);
        return found;
    }

    public static string? DiscoveredStartMarker(RadicleEnvironment env, string? questKey = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        var quest = questKey ?? NewGameStartReader.OpeningQuest(env);
        return quest is null ? null : StartMarkerOf(env, quest);
    }

    public static IReadOnlyList<QuestStartupInput> Build(RadicleEnvironment env, IReadOnlySet<string>? alsoQuests = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        alsoQuests ??= OpeningQuestsOf(env);

        var inputs = new List<QuestStartupInput>();
        foreach (var definition in Table(env))
        {
            if (Decode(env, definition, alsoQuests) is { } input) inputs.Add(input);
        }

        return inputs.OrderBy(input => input.Quest, StringComparer.Ordinal).ToList();
    }

    public static QuestStartupInput? BuildOne(RadicleEnvironment env, string quest)
    {
        ArgumentNullException.ThrowIfNull(env);
        var definition = ReadOne(RecordEnvironmentAdapter.Of(env), quest);
        return definition is null ? null : Decode(env, definition, new HashSet<string>(StringComparer.Ordinal) { quest });
    }

    public static IReadOnlyList<QuestStartupInput> BuildFor(RadicleEnvironment env, IReadOnlySet<string> quests)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(quests);
        if (quests.Count == 0) return Array.Empty<QuestStartupInput>();

        var records = RecordEnvironmentAdapter.Of(env);
        var inputs = new List<QuestStartupInput>();
        foreach (var quest in quests)
        {
            if (ReadOne(records, quest) is not { } definition) continue;
            if (Decode(env, definition, quests) is { } input) inputs.Add(input);
        }

        return inputs.OrderBy(input => input.Quest, StringComparer.Ordinal).ToList();
    }

    private static QuestDefinition? ReadOne(IRecordEnvironment records, string quest)
    {
        if (!RecordKey.TryParse(quest, out var plugin, out var local)) return null;
        var formKey = new FormKey(plugin, local);
        if (records.Winner(formKey) is not { } record || records.Info(record).Signature != "QUST") return null;
        if (records.ReadQuestStructure(formKey) is not { } facts) return null;
        return new QuestDefinition(formKey, false, facts.Structure);
    }

    public static string? StartMarkerOf(RadicleEnvironment env, string questKey)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (!RecordKey.TryParse(questKey, out var plugin, out var local)) return null;
        var formKey = new FormKey(plugin, local);
        if (env.Winner(formKey) is not { } record || env.Info(record).Signature != "QUST") return null;
        var data = RecordEnvironmentAdapter.Of(env).ReadQuestRuntime(formKey);
        foreach (var property in data.ScriptProperties.Concat(data.FragmentProperties))
        {
            if (!property.Name.EndsWith("PlayerStartMarker", StringComparison.Ordinal)
                && !property.Name.EndsWith("PlayerStartMarker01", StringComparison.Ordinal))
                continue;
            if (property.Value.ObjectFormId is { } id && id != 0 && property.Value.Alias == -1
                && env.ResolveFormId(record, id) is { } key)
                return key.ToString();
        }
        return null;
    }

    private static QuestStartupInput? Decode(RadicleEnvironment env, QuestDefinition definition, IReadOnlySet<string>? alsoQuests)
    {
        var key = definition.Key;
        var record = env.Winner(key) ?? throw new InvalidOperationException($"quest bulk row {key} is not an env winner");
        var data = definition.ReadRuntime(RecordEnvironmentAdapter.Of(env));
        if (data.Unsupported.Count > 0)
        {
            var message = $"quest startup: Radicle reported unsupported data for {key}: {string.Join("; ", data.Unsupported)}";
            if (UnsupportedReported.TryAdd(message, 0)) Console.Error.WriteLine(message);
        }
        if (!data.StartGameEnabled && data.Unsupported.Count == 0 && alsoQuests?.Contains(key.ToString()) != true)
            return null;

        var owned = data.Scripts
            .Where(script => script.Alias == Radicle.Interop.QuestRuntime.QuestOwnedAlias)
            .Select(script => script.Script)
            .ToList();
        var unsupported = data.Unsupported.ToList();
        var metadata = Metadata(data, env, record, unsupported);
        var stages = definition.Stages.Select(stage => new QuestStartupStage(stage.Index, stage.IsStartup,
            data.Fragments.Count(fragment => fragment.Stage == stage.Index))).ToArray();
        return new QuestStartupInput(key.ToString(), data.StartGameEnabled, owned, data.Fragments.Count,
            data.Aliases.Count, key.Plugin, unsupported, metadata, stages);
    }

    private static QuestStartupMetadata Metadata(QuestRuntimeData data, RadicleEnvironment env, Record record,
        List<string> unsupported)
    {
        static QuestStartupValue Element(ScriptElement element) => new(element.Integer, BitConverter.SingleToInt32Bits(element.Real),
            element.Boolean, element.Text, null, element.Alias, null, element.Object?.ToString());
        QuestStartupValue Value(QuestRuntimeValue value, string property)
        {
            string? key = null;
            if (value.ObjectFormId is { } id && value.Alias == -1 && id != 0)
            {
                try
                {
                    key = env.ResolveFormId(record, id)?.ToString();
                    if (key is null) unsupported.Add($"{property}: object FormID {id:X8} did not resolve (source:RadicleEnvironment.ResolveFormId)");
                }
                catch (RadicleException error)
                {
                    unsupported.Add($"{property}: object FormID {id:X8} did not resolve (source:RadicleEnvironment.ResolveFormId): {error.Message}");
                }
            }
            return new QuestStartupValue(value.Integer, value.Real is { } real
                ? BitConverter.SingleToInt32Bits(real) : null, value.Boolean, value.Text,
                value.ObjectFormId, value.Alias, value.ElementCount, key,
                value.Elements?.Select(Element).ToArray(),
                value.Structs?.Select(item => new QuestStartupStruct(item.Members.Select(member =>
                    new QuestStartupMember(member.Name, member.Type, Element(member.Value))).ToArray())).ToArray());
        }
        QuestStartupProperty Property(QuestRuntimeProperty property) =>
            new(property.Script, property.Name, property.Type, property.Flags,
                Value(property.Value, $"{property.Script}.{property.Name}"));
        return new QuestStartupMetadata(data.ScriptProperties.Select(Property).ToArray(), data.FragmentScript,
            data.FragmentProperties.Select(Property).ToArray(), data.Fragments.Select(fragment =>
                new QuestStartupFragment(fragment.Stage, fragment.StageIndex, fragment.Script, fragment.Function)).ToArray(),
            data.Aliases.ToArray(), data.AliasScripts.Select(script =>
                new QuestStartupAliasScript(script.Alias, script.Script)).ToArray(),
            data.AliasScriptProperties.Select(property => new QuestStartupProperty(property.Script, property.Name,
                property.Type, property.Flags, Value(property.Value,
                    $"alias {property.Alias} {property.Script}.{property.Name}"), property.Alias)).ToArray());
    }
}
