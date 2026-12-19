using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;
using QuestStartupInput = OpenCommonwealth.Services.Papyrus.Quest.QuestStartupInput;

namespace OpenCommonwealth.Services.Papyrus;

public static partial class RadicleQuestStartup
{
    private static readonly ConcurrentDictionary<string, byte> UnsupportedReported = new();
    private static readonly ConditionalWeakTable<RadicleEnvironment, IReadOnlyList<QuestDefinition>> QuestTables = new();

    private static IReadOnlyList<QuestDefinition> Table(RadicleEnvironment env) =>
        QuestTables.GetValue(env, static environment => QuestDefinition.ReadAll(RecordEnvironmentAdapter.Of(environment)));

    public static void ReadQuestTable(RadicleEnvironment env) => Table(env);

    private static IReadOnlySet<string> OpeningQuestsOf(RadicleEnvironment env)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in Table(env))
        {
            if (definition.StartGameEnabled) found.Add(definition.Key.ToString());
        }
        var configured = NewGameConfig.Current.WithLoadOrder(env.Plugins.Select(plugin => plugin.Filename).ToList());
        if (Table(env).Any(definition => string.Equals(definition.Key.ToString(), configured.StartingQuest, StringComparison.OrdinalIgnoreCase)))
            found.Add(configured.StartingQuest);
        return found;
    }

    public static string? DiscoveredStartMarker(RadicleEnvironment env, string? questKey = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        var quest = questKey ?? OpeningQuestOf(env);
        return quest is null ? null : StartMarkerOf(env, quest);
    }

    public static IReadOnlySet<string> OpeningQuestsOfReader(OpenCommonwealth.Services.Ui.Records.IRecordReader? reader)
    {
        var quests = ReadWinnersOf(reader);
        var configured = reader is null ? NewGameConfig.Current.StartingQuest
            : NewGameConfig.Current.WithLoadOrder(reader.Winners("QUST").Select(PluginOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList()).StartingQuest;
        return NewGameOpeningQuests.Of(quests, configured);
    }

    public static string? ResolveOpeningQuest(OpenCommonwealth.Services.Ui.Records.IRecordReader? reader)
    {
        if (reader is null) return null;
        var configured = NewGameConfig.Current.StartingQuest;
        if (!NewGameConfig.Current.HasUserCharGenQuestOverride()
            && !string.IsNullOrWhiteSpace(configured)
            && reader.Signature(configured) == "QUST")
            return configured;
        var quests = ReadWinnersOf(reader);
        var fromLoadOrder = NewGameConfig.Current.WithLoadOrder(
            quests.Select(q => q.Key.Plugin).Distinct(StringComparer.OrdinalIgnoreCase).ToList()).StartingQuest;
        return NewGameOpeningQuests.ResolveQuest(quests, fromLoadOrder,
            key => reader.Signature(key) == "QUST");
    }

    public static string? DiscoveredStartMarkerFromReader(OpenCommonwealth.Services.Ui.Records.IRecordReader? reader, string? questKey = null)
    {
        if (reader is null) return null;
        var quest = questKey ?? ResolveOpeningQuest(reader);
        if (quest is null) return null;
        return PlayerStartMarkerOf(reader, quest);
    }

    private static IReadOnlyList<QuestDefinition> ReadWinnersOf(OpenCommonwealth.Services.Ui.Records.IRecordReader? reader) =>
        reader?.Winners("QUST").Select(key => new QuestDefinition(ParseKey(key), StartGameEnabledOf(reader, key), EmptyStructure(key))).ToList()
        ?? new List<QuestDefinition>();

    private static bool StartGameEnabledOf(OpenCommonwealth.Services.Ui.Records.IRecordReader reader, string questKey)
    {
        var raw = reader.Scalar(questKey, "QUST\\Flags") ?? reader.Text(questKey, "StartGameEnabled");
        return TryFlag(raw) is { } flag ? flag
            : reader.EditorId(questKey) is { } editorId && editorId.StartsWith("SQ", StringComparison.OrdinalIgnoreCase);
    }

    private static bool? TryFlag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (bool.TryParse(raw.Trim(), out var flag)) return flag;
        if (long.TryParse(raw.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var bits)) return (bits & 1) != 0;
        if (long.TryParse(raw.Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hex)) return (hex & 1) != 0;
        return null;
    }

    private static Radicle.Interop.FormKey ParseKey(string key) =>
        OpenCommonwealth.Services.Ui.Records.RecordKey.TryParse(key, out var plugin, out var local) ? new(plugin, local) : new("", 0);

    private static string PluginOf(string key) =>
        OpenCommonwealth.Services.Ui.Records.RecordKey.TryParse(key, out var plugin, out _) ? plugin : "";

    private static QuestStoredStructure EmptyStructure(string questKey) =>
        new(PluginOf(questKey), false, false, false, Array.Empty<QuestStoredStage>(),
            Array.Empty<QuestStoredObjective>(), Array.Empty<QuestStoredAlias>(),
            Array.Empty<QuestStoredConditionList>(), Array.Empty<QuestStoredUnsupported>());

    private static string? PlayerStartMarkerOf(OpenCommonwealth.Services.Ui.Records.IRecordReader reader, string questKey)
    {
        var raw = reader.Text(questKey, "PlayerStartMarker") ?? reader.Text(questKey, "PlayerStartMarker01");
        return raw is not null && reader.Signature(raw) is "REFR" or "ACHR" ? raw : null;
    }

    private static string? OpeningQuestOf(RadicleEnvironment env)
    {
        var opening = OpeningQuestsOf(env);
        var configured = NewGameConfig.Current.WithLoadOrder(env.Plugins.Select(plugin => plugin.Filename).ToList()).StartingQuest;
        return opening.Contains(configured) ? configured : opening.Count == 1 ? opening.Single() : null;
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
        if (!OpenCommonwealth.Services.Ui.Records.RecordKey.TryParse(quest, out var plugin, out var local)) return null;
        var formKey = new FormKey(plugin, local);
        if (records.Winner(formKey) is not { } record || records.Info(record).Signature != "QUST") return null;
        if (records.ReadQuestStructure(formKey) is not { } facts) return null;
        return new QuestDefinition(formKey, false, facts.Structure);
    }

    public static string? StartMarkerOf(RadicleEnvironment env, string questKey)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (!OpenCommonwealth.Services.Ui.Records.RecordKey.TryParse(questKey, out var plugin, out var local)) return null;
        var formKey = new Radicle.Interop.FormKey(plugin, local);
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
        {
            return null;
        }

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
                catch (RadicleException error) when (error.Status != Radicle.Interop.Native.Status.ParseError)
                {
                    unsupported.Add($"{property}: object FormID {id:X8} did not resolve (source:RadicleEnvironment.ResolveFormId): {error.Message}");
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
