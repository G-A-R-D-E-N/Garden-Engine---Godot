namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;

public sealed record QuestStartupInput(
    string Quest,
    bool StartGameEnabled,
    IReadOnlyList<string> Scripts,
    int Fragments,
    int Aliases,
    string Plugin = "",
    IReadOnlyList<string>? Unsupported = null,
    QuestStartupMetadata? Metadata = null,
    IReadOnlyList<QuestStartupStage>? Stages = null);

public enum QuestStartupState
{
    Ready,
    Blocked,
    Skipped,
}

public sealed record QuestStartupOutcome(string Quest, QuestStartupState State, string? Reason);

public sealed record QuestStartupPlan(
    IReadOnlyList<QuestStartupOutcome> Outcomes,
    IReadOnlyList<QuestStartupInput> Inputs,
    int Blocked,
    IReadOnlyList<string> Reasons);

public sealed record QuestStartupResult(bool Applied, int Started, int AttachedScripts, IReadOnlyList<string> Reasons,
    IReadOnlyList<QuestStartupOutcome> Blocked);

public sealed class QuestCleanupException(string message) : InvalidOperationException(message) { }

public sealed record QuestStartupValue(int? Integer, int? RealBits, bool? Boolean, string? Text,
    uint? ObjectFormId, short? Alias, uint? ElementCount, string? ObjectKey,
    IReadOnlyList<QuestStartupValue>? Elements = null, IReadOnlyList<QuestStartupStruct>? Structs = null);

public sealed record QuestStartupMember(string Name, byte Type, QuestStartupValue Value);

public sealed record QuestStartupStruct(IReadOnlyList<QuestStartupMember> Members);

public sealed record QuestStartupProperty(string Script, string Name, byte Type, byte Flags,
    QuestStartupValue Value, int Alias = -1);

public sealed record QuestStartupStage(int Index, bool IsStartup, int Fragments);

public sealed record QuestStartupFragment(ushort Stage, int StageIndex, string Script, string Function);

public sealed record QuestStartupAliasScript(int Alias, string Script);

public sealed record QuestStartupMetadata(IReadOnlyList<QuestStartupProperty> ScriptProperties,
    string FragmentScript, IReadOnlyList<QuestStartupProperty> FragmentProperties,
    IReadOnlyList<QuestStartupFragment> Fragments, IReadOnlyList<int> Aliases,
    IReadOnlyList<QuestStartupAliasScript> AliasScripts, IReadOnlyList<QuestStartupProperty> AliasProperties);

public sealed record NewGameConfig(string StartingQuest, string Worldspace, string Scene, string SpawnMarker,
    float X, float Y, float Z, float Heading)
{
    public static NewGameConfig Current { get; } = Read();

    public NewGameConfig WithLoadOrder(IReadOnlyList<string>? pluginNames) => WithGameSettings(UserIniLines(), pluginNames);

    public bool HasUserCharGenQuestOverride()
    {
        var value = UserIniLines().Select(line => line.Split('=', 2))
            .LastOrDefault(pair => pair.Length == 2 && pair[0].Trim().Equals("sCharGenQuest", StringComparison.OrdinalIgnoreCase))?[1].Trim();
        return uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var form) && form != 0;
    }

    public NewGameConfig WithGameSettings(IEnumerable<string> iniLines, IReadOnlyList<string>? pluginNames = null)
    {
        var value = iniLines.Select(line => line.Split('=', 2))
            .LastOrDefault(pair => pair.Length == 2 && pair[0].Trim().Equals("sCharGenQuest", StringComparison.OrdinalIgnoreCase))?[1].Trim();
        if (!uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var form) || form == 0)
            return this;
        var index = (int)(form >> 24);
        if (pluginNames is not { Count: > 0 } names || index >= names.Count) return this;
        var localId = form & OpenCommonwealth.Core.EngineFormKey.LocalIdMask;
        if (localId == 0) return this;
        var quest = $"{localId:X6}:{names[index]}";
        return string.Equals(quest, StartingQuest, StringComparison.OrdinalIgnoreCase)
            ? this
            : this with { StartingQuest = quest, SpawnMarker = "" };
    }

    public NewGameConfig WithDiscoveredQuest(string? discoveredQuest, string? discoveredMarker) =>
        this with { StartingQuest = discoveredQuest ?? StartingQuest, SpawnMarker = discoveredMarker ?? SpawnMarker };

    private static IEnumerable<string> UserIniLines()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Fallout4");
        return new[] { "Fallout4.ini", "Fallout4Custom.ini" }
            .Select(name => Path.Combine(folder, name))
            .Where(File.Exists)
            .SelectMany(File.ReadLines);
    }

    private static NewGameConfig Read()
    {
        using var stream = typeof(NewGameConfig).Assembly.GetManifestResourceStream("OpenCw.Papyrus.NewGame")
            ?? throw new InvalidOperationException("the new game settings are missing from the build");
        return JsonSerializer.Deserialize<NewGameConfig>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("the new game settings are empty");
    }
}

public static class NewGameOpeningQuests
{
    public static IReadOnlySet<string> Of(IReadOnlyList<QuestDefinition>? quests, string? configuredQuest)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (quests is null) return found;
        foreach (var candidate in quests)
        {
            if (candidate.StartGameEnabled) found.Add(candidate.Key.ToString());
        }
        if (!string.IsNullOrWhiteSpace(configuredQuest)
            && quests.Any(candidate => string.Equals(candidate.Key.ToString(), configuredQuest, StringComparison.OrdinalIgnoreCase)))
            found.Add(configuredQuest!);
        return found;
    }

    public static string? ResolveQuest(IReadOnlyList<QuestDefinition>? quests, string? configuredQuest, Func<string, bool>? isQuestSignature = null)
    {
        var opening = Of(quests, configuredQuest);
        var configured = configuredQuest is not null && configuredQuest.Length > 0 && opening.Contains(configuredQuest)
            && (isQuestSignature is null || isQuestSignature(configuredQuest)) ? configuredQuest : null;
        return configured ?? (opening.Count == 1 ? opening.Single() : null);
    }
}

public sealed record QuestStartupDatabase(int FormatVersion, IReadOnlyList<QuestStartupInput> Inputs)
{
    public const int CurrentFormatVersion = 1;
    public static IReadOnlySet<string> OpeningQuests(IReadOnlyList<QuestDefinition>? quests, string? configuredQuest = null) =>
        NewGameOpeningQuests.Of(quests, configuredQuest ?? NewGameConfig.Current.StartingQuest);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static byte[] ToBytes(IReadOnlyList<QuestStartupInput> inputs) =>
        System.Text.Encoding.UTF8.GetBytes(new QuestStartupDatabase(CurrentFormatVersion, inputs).ToJson());

    public static QuestStartupDatabase FromJson(string json)
    {
        var data = JsonSerializer.Deserialize<QuestStartupDatabase>(json, Options)
            ?? throw new InvalidOperationException("the converted quest startup payload is null");
        data.Validate();
        return data;
    }

    internal void Validate()
    {
        if (FormatVersion != CurrentFormatVersion || Inputs is null
            || Inputs.Any(input => input is null || string.IsNullOrWhiteSpace(input.Quest)
                || input.Scripts is null || input.Scripts.Any(string.IsNullOrWhiteSpace)
                || input.Fragments < 0 || input.Aliases < 0 || !Complete(input)
                || input.Stages is { } stages && stages.Any(stage => stage is null || stage.Fragments < 0)))
            throw new InvalidOperationException("the converted quest startup payload has an unsupported version or shape");
    }

    private static bool Complete(QuestStartupInput input) => input.Metadata is { } metadata
        && metadata.ScriptProperties is not null && metadata.FragmentProperties is not null
        && metadata.Fragments is not null && metadata.Fragments.Count == input.Fragments
        && metadata.Aliases is not null && metadata.Aliases.Count == input.Aliases
        && metadata.AliasScripts is not null && metadata.AliasProperties is not null
        && metadata.FragmentScript is not null
        && metadata.Fragments.All(fragment => fragment is not null && fragment.Script is not null
            && fragment.Function is not null)
        && metadata.AliasScripts.All(script => script is not null && script.Script is not null)
        && metadata.ScriptProperties.Concat(metadata.FragmentProperties).Concat(metadata.AliasProperties)
            .All(property => property is not null && property.Script is not null
                && property.Name is not null && property.Value is not null
                && (property.Value.Structs?.All(item => item?.Members is not null
                    && item.Members.All(member => member?.Name is not null && member.Value is not null)) ?? true));
}

internal static class QuestStartupBinding
{
    internal static string? PreAttachRefusal(QuestStartupInput input, IScriptHost host,
        out Dictionary<string, Dictionary<string, PapyrusValue>> properties)
    {
        properties = new(StringComparer.OrdinalIgnoreCase);
        var missing = input.Scripts.Where(script => !host.HasScript(script)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0) return string.Join("; ", missing.Select(script => $"missing script {script}"));
        if (input.Scripts.Any(host.HasInvalidParentChain)) return "missing or cyclic parent chain in a quest script";
        return Prepare(input, out properties);
    }

    internal static string? ReplacementRefusal(QuestStartupInput input, IScriptHost host)
    {
        if (input.Unsupported is { Count: > 0 }) return string.Join("; ", input.Unsupported);
        if (PreAttachRefusal(input, host, out _) is { } refusal) return refusal;
        foreach (var alias in input.Metadata?.AliasScripts ?? [])
        {
            if (!host.HasScript(alias.Script)) return $"missing script {alias.Script}";
            if (host.HasInvalidParentChain(alias.Script)) return $"{alias.Script}: missing or cyclic parent chain";
            if (PrepareAliasScript(input, alias, out _) is { } failure) return $"{alias.Script}: {failure}";
        }
        return null;
    }

    internal static int AttachAliasScripts(QuestStartupInput input, IScriptHost host, List<ScriptInstance> instances, ref string? refusal)
    {
        if (input.Metadata?.AliasScripts is not { Count: > 0 } aliases) return 0;
        var attached = 0;
        foreach (var alias in aliases)
        {
            if (refusal is not null) break;
            if (!host.HasScript(alias.Script))
            {
                refusal = $"missing script {alias.Script}";
                break;
            }
            if (host.HasInvalidParentChain(alias.Script))
            {
                refusal = $"{alias.Script}: missing or cyclic parent chain";
                break;
            }
            if (PrepareAliasScript(input, alias, out var values) is { } bindFailure)
            {
                refusal = $"{alias.Script}: {bindFailure}";
                break;
            }
            var owner = PapyrusOwnerId.ForQuestAlias(input.Quest, alias.Alias);
            var instance = host.Attach(alias.Script, values, owner);
            instances.Add(instance);
            attached++;
            var initialization = host.Initialize(instance);
            if (initialization.Completed || initialization.Reason == VmStopReason.Waiting) continue;
            refusal = $"{alias.Script}: {initialization.Message ?? initialization.Key ?? initialization.Reason.ToString()}";
        }
        return attached;
    }

    internal static string? Prepare(QuestStartupInput input,
        out Dictionary<string, Dictionary<string, PapyrusValue>> scripts)
    {
        scripts = new(StringComparer.OrdinalIgnoreCase);
        foreach (var script in input.Scripts)
            if (string.IsNullOrWhiteSpace(script)
                || !scripts.TryAdd(script, new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase)))
                return "duplicate or empty quest script attachments are unsupported";
        if (input.Metadata is null) return null;
        foreach (var group in input.Metadata.ScriptProperties.GroupBy(property => property.Script, StringComparer.OrdinalIgnoreCase))
        {
            if (!scripts.TryGetValue(group.Key, out var values))
                return $"quest properties name an unattached script {group.Key}";
            if (BindProperties(input.Quest, group, values) is { } failure) return failure;
        }
        return null;
    }

    private static PapyrusValue? AliasValue(string quest, QuestStartupProperty property)
    {
        static PapyrusValue Handle(string quest, QuestStartupValue value, short alias) =>
            PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(value.ObjectKey ?? quest, alias)));
        var value = property.Value;
        if (property.Type == 1 && value.Alias is { } single && single != -1) return Handle(quest, value, single);
        if (property.Type == 11 && value.Elements is { Count: > 0 } elements && elements.All(element => element.Alias is { } alias && alias != -1))
            return PapyrusValue.FromArray(elements.Select(element => Handle(quest, element, element.Alias!.Value)).ToList());
        return null;
    }

    internal static string? PrepareFragmentScript(QuestStartupInput input, out Dictionary<string, PapyrusValue> values)
    {
        values = new(StringComparer.OrdinalIgnoreCase);
        if (input.Metadata is null) return null;
        return BindProperties(input.Quest, input.Metadata.FragmentProperties, values);
    }

    internal static string? PrepareAliasScript(QuestStartupInput input, QuestStartupAliasScript alias,
        out Dictionary<string, PapyrusValue> values)
    {
        values = new(StringComparer.OrdinalIgnoreCase);
        if (input.Metadata is null) return null;
        var properties = input.Metadata.AliasProperties
            .Where(property => property.Alias == alias.Alias
                && string.Equals(property.Script, alias.Script, StringComparison.OrdinalIgnoreCase));
        return BindProperties(input.Quest, properties, values);
    }

    private static string? BindProperties(string quest, IEnumerable<QuestStartupProperty> properties, Dictionary<string, PapyrusValue> values)
    {
        var aliasValues = new List<(string Name, PapyrusValue Value)>();
        var shapes = new List<VmadValueShape>();
        foreach (var property in properties)
        {
            if (property.Type == 0) continue;
            if (AliasValue(quest, property) is { } alias) aliasValues.Add((property.Name, alias));
            else shapes.Add(Shape(property));
        }
        var bound = VmadValueBinder.Bind(PapyrusOwnerId.ForForm(quest), shapes);
        if (bound.Unsupported != 0) return string.Join("; ", bound.UnsupportedShapes);
        foreach (var (name, value) in bound.Properties.Select(property => (property.Name, property.Value)).Concat(aliasValues))
            if (string.IsNullOrWhiteSpace(name) || !values.TryAdd(name, value))
                return "duplicate or empty property names are unsupported";
        return null;
    }

    internal static bool TryLifecycleProperties(QuestStartupInput input, out List<HostQuestProperty> properties)
    {
        properties = new();
        if (input.Metadata is null) return false;
        foreach (var property in input.Metadata.ScriptProperties)
        {
            var value = property.Value;
            var converted = property.Type switch
            {
                2 when value.Text is not null => new HostQuestProperty(property.Script, property.Name, "String", Text: value.Text),
                3 when value.Integer is { } integer => new HostQuestProperty(property.Script, property.Name, "Int", Integer: integer),
                4 when value.RealBits is { } bits => new HostQuestProperty(property.Script, property.Name, "Float", Real: BitConverter.Int32BitsToSingle(bits)),
                5 when value.Boolean is { } flag => new HostQuestProperty(property.Script, property.Name, "Bool", Boolean: flag),
                _ => null,
            };
            if (converted is null) return false;
            properties.Add(converted);
        }
        return true;
    }

    private static VmadValueShape Shape(QuestStartupProperty property)
    {
        var value = property.Value;
        return property.Type switch
        {
            1 => new(property.Name, "Object", HasAlias: value.Alias != -1, Object: value.ObjectKey),
            2 when value.Text is not null => new(property.Name, "String", Text: value.Text),
            3 => new(property.Name, "Int", Integer: value.Integer),
            4 => new(property.Name, "Float", Real: value.RealBits is { } bits ? BitConverter.Int32BitsToSingle(bits) : null),
            5 => new(property.Name, "Bool", Boolean: value.Boolean),
            >= 11 and <= 15 when value.Elements is { } elements => new(property.Name, "Array", ElementCount: elements.Count,
                ElementType: ElementTypes[property.Type - 11], Elements: elements.Select(element => Element(property.Type, element)).ToList()),
            7 when value.Structs is { Count: 1 } structs => new(property.Name, "Struct", ElementCount: structs[0].Members.Count,
                Members: structs[0].Members.Select(Member).ToList()),
            17 when value.Structs is { } structs => new(property.Name, "Array", ElementCount: structs.Count, ElementType: "Struct",
                Elements: structs.Select(item => new VmadValueShape("", "Struct", ElementCount: item.Members.Count,
                    Members: item.Members.Select(Member).ToList())).ToList()),
            7 or 17 => new(property.Name, $"unsupported quest property type {property.Type}: Radicle did not decode its members"),
            >= 11 and <= 15 => new(property.Name, $"unsupported quest property type {property.Type}: Radicle did not decode its elements"),
            _ => new(property.Name, $"unsupported quest property type {property.Type}"),
        };
    }

    private static VmadValueShape Member(QuestStartupMember member) => member.Type switch
    {
        1 => new(member.Name, "Object", HasAlias: member.Value.Alias is { } alias && alias != -1, Object: member.Value.ObjectKey, Alias: member.Value.Alias),
        2 => new(member.Name, "String", Text: member.Value.Text),
        3 => new(member.Name, "Int", Integer: member.Value.Integer),
        4 => new(member.Name, "Float", Real: member.Value.RealBits is { } bits ? BitConverter.Int32BitsToSingle(bits) : null),
        5 => new(member.Name, "Bool", Boolean: member.Value.Boolean),
        _ => new(member.Name, $"unsupported struct member type {member.Type}"),
    };

    private static readonly string[] ElementTypes = { "Object", "String", "Int", "Float", "Bool" };

    private static VmadValueShape Element(byte arrayType, QuestStartupValue value) => (arrayType - 11) switch
    {
        0 => new("", "Object", HasAlias: value.Alias is { } alias && alias != -1, Object: value.ObjectKey, Alias: value.Alias),
        1 => new("", "String", Text: value.Text),
        2 => new("", "Int", Integer: value.Integer),
        3 => new("", "Float", Real: value.RealBits is { } bits ? BitConverter.Int32BitsToSingle(bits) : null),
        _ => new("", "Bool", Boolean: value.Boolean),
    };
}
}
