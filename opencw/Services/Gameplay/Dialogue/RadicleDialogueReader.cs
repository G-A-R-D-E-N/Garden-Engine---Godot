using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth.Services.Dialogue;

internal sealed class DialogueTopicHeader(
    RadicleRecord topic,
    FormKey key,
    FormKey? quest,
    byte category,
    string subtype,
    float priority,
    string? editorId)
{
    private string? _menuName;
    private int _menuResolved;

    public RadicleRecord Topic { get; } = topic;

    public FormKey Key { get; } = key;

    public FormKey? Quest { get; } = quest;

    public byte Category { get; } = category;

    public string Subtype { get; } = subtype;

    public float Priority { get; } = priority;

    public string? EditorId { get; } = editorId;

    public bool DoAllBeforeRepeating { get; init; }

    public string? MenuName(StringTables strings)
    {
        if (Volatile.Read(ref _menuResolved) == 0)
        {
            _menuName = DialogueRules.MenuName(
                strings.ResolveName(Topic) is { } bytes ? GameText.Decode(bytes) : null,
                EditorId);
            Volatile.Write(ref _menuResolved, 1);
        }
        return _menuName;
    }
}

internal sealed record DialogueIndexEntry(
    DialogueTopicHeader TopicHeader,
    RadicleRecord Info,
    FormKey InfoKey,
    DialogueInfo Decoded,
    IReadOnlyList<InfoCondition> Conditions,
    int Ordinal = 0,
    ushort? GroupFlags = null,
    IReadOnlyList<InfoGroupLevel>? GroupChain = null);

internal sealed class RadicleDialogueReader
{
    internal const string ResponseTextSignature = "NAM1";
    internal const string PromptSignature = "RNAM";

    private const int ListDepth = 4;

    private readonly RecordSource _source;
    private readonly ConcurrentDictionary<FormKey, IReadOnlyList<FormKey>?> _lists = new();
    private readonly IRecordReader _records;
    private int _missingPlayerReported;

    public RadicleDialogueReader(RecordSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _records = new RadicleRecordReader(_source);
    }

    private RecordSource Records => _source;

    private StringTables Strings => _source.Strings;

    public DialogueTopicHeader HeaderOf(RadicleRecord topic, DialogueTopic data)
    {
        var info = Records.Info(topic);
        string subtype = data.SubtypeName is { Length: > 0 } name ? Encoding.ASCII.GetString(name) : string.Empty;
        return new DialogueTopicHeader(topic, info.FormKey, data.Quest, data.Category ?? 0, subtype, data.Priority ?? 0f, info.EditorId) { DoAllBeforeRepeating = ((data.Flags ?? 0) & 0x1) != 0 };
    }

    public List<DialogueIndexEntry> EntriesOf(DialogueTopicHeader topicHeader)
    {
        var entries = new List<DialogueIndexEntry>();
        foreach (var info in PlayRecordAccess.ReadTopicChildren(Records, topicHeader.Topic))
        {
            var decoded = PlayRecordAccess.ReadDialogueInfo(Records, info);
            var conditions = ConditionsOf(info, decoded.Conditions);
            entries.Add(new DialogueIndexEntry(topicHeader, info, Records.Info(info).FormKey, decoded, conditions));
        }
        return entries;
    }

    public DialogueIndexEntry WithGroupHead(
        DialogueIndexEntry entry,
        IReadOnlyDictionary<FormKey, DialogueIndexEntry> known)
    {
        if (entry.Decoded.InfoGroup is not { } firstGroup || firstGroup == entry.InfoKey)
            return entry;

        var ancestors = new List<(FormKey Key, IReadOnlyList<InfoCondition> Conditions, FormKey? Speaker, ushort Flags)>();
        var visited = new HashSet<FormKey> { entry.InfoKey };
        FormKey? current = firstGroup;
        while (current is { } group && visited.Add(group))
        {
            var head = known.TryGetValue(group, out var found)
                ? (found.Conditions, found.Decoded.Speaker, found.Decoded.Flags, found.Decoded.InfoGroup)
                : HeadOutsideIndex(group);
            if (head is not var (headConditions, headSpeaker, headFlags, parentGroup))
                break;
            ancestors.Add((group, headConditions, headSpeaker, headFlags ?? 0));
            current = parentGroup;
        }
        if (ancestors.Count == 0)
            return entry;

        // ancestors[0] is immediate parent, ancestors[^1] is outermost root group.
        var conditions = entry.Conditions;
        var speaker = entry.Decoded.Speaker;
        for (var i = 0; i < ancestors.Count; i++)
            (conditions, speaker) = DialogueRules.WithGroupHead(conditions, speaker, ancestors[i].Conditions, ancestors[i].Speaker);

        var chain = new InfoGroupLevel[ancestors.Count];
        for (var i = 0; i < ancestors.Count; i++)
            chain[i] = new InfoGroupLevel(ancestors[ancestors.Count - 1 - i].Key, ancestors[ancestors.Count - 1 - i].Flags);

        return entry with
        {
            Conditions = conditions,
            Decoded = entry.Decoded with { Speaker = speaker },
            GroupFlags = ancestors[0].Flags,
            GroupChain = chain,
        };
    }

    private readonly ConcurrentDictionary<FormKey, (RadicleRecord Record, List<DialogueCondition> Rows)?> _questRows = new();

    public DialogueIndexEntry WithQuestConditions(DialogueIndexEntry entry, bool always = false)
    {
        if (entry.TopicHeader.Quest is not { } quest || QuestRowsOf(quest) is not var (record, rows))
            return entry;
        if (!always && !DialogueRules.TakesQuestConditions(entry.Decoded.Speaker, entry.Conditions, rows.Any(c => CrimeGoldConditions.Answers(c.Function))))
            return entry;
        return entry with { Conditions = [.. ConditionsOf(record, rows), .. entry.Conditions] };
    }

    private (RadicleRecord Record, List<DialogueCondition> Rows)? QuestRowsOf(FormKey quest) => _questRows.GetOrAdd(quest, key =>
    {
        if (Records.Winner(key) is not { } record
            || Records.ReadQuestStructure(key)?.Structure.ConditionLists.FirstOrDefault(list => list.Scope == Radicle.Interop.Native.QuestScope.Dialogue) is not { Supported: true } dialogue)
            return null;
        var rows = DialogueRules.EndingGroup(dialogue.Conditions.Select(c => new DialogueCondition(c.FlagsByte, c.ComparisonRaw, c.Function, c.Unknown2,
            c.Param1, c.Param2, c.RunOn, c.Reference, c.Unknown3, TextOf(c.Parameter1Bytes), TextOf(c.Parameter2Bytes))));
        return (record, rows);
    });

    private static string? TextOf(byte[]? bytes) => bytes is null ? null : Encoding.UTF8.GetString(bytes).TrimEnd('\0');

    private (IReadOnlyList<InfoCondition> Conditions, FormKey? Speaker, ushort? Flags, FormKey? ParentGroup)? HeadOutsideIndex(FormKey group)
    {
        if (Records.Winner(group) is not { } record || Records.Info(record).Signature != "INFO")
            return null;
        var decoded = PlayRecordAccess.ReadDialogueInfo(Records, record);
        return (ConditionsOf(record, decoded.Conditions), decoded.Speaker, decoded.Flags, decoded.InfoGroup);
    }

    public string SpeakerName(FormKey npc)
    {
        if (Records.Winner(npc) is not { } record) return "";
        if (Records.Info(record).Signature == "NPC_")
        {
            var templateSource = PlayRecordAccess.ReadNpcTemplateSource(Records, record, Radicle.Interop.Native.NpcTemplateSlot.BaseData);
            if (templateSource.Reason is Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc
                && Records.Winner(templateSource.Source) is { } owner
                && ResolveRecordName(owner) is { Length: > 0 } ownerName)
                return ownerName;
        }
        return ResolveRecordName(record) ?? "";
    }

    private string? ResolveRecordName(RadicleRecord record)
    {
        string? name = Strings.ResolveName(record) is { } bytes
            ? GameText.Decode(bytes).TrimEnd('\0')
            : Records.Info(record).NameText;
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        var shrt = PlayRecordAccess.ReadShortName(Records, record);
        var info = Records.Info(record);
        string? shortName = shrt.Kind == Radicle.Interop.Native.NameKind.Inline
            ? shrt.Text
            : shrt.Kind == Radicle.Interop.Native.NameKind.StringId && shrt.StringId != 0
                && Strings.Lookup(info.PluginIndex, StringTables.SourceFor(info.Signature, "SHRT"), shrt.StringId) is { } shrtBytes
                ? GameText.Decode(shrtBytes).TrimEnd('\0')
                : null;
        return shortName?.Trim() is { Length: > 0 } value ? value : null;
    }

    public DialogueTopicData TopicOf(FormKey key, IReadOnlyList<DialogueIndexEntry> entries, bool sceneTopic)
    {
        var header = entries[0].TopicHeader;
        string? menu = header.MenuName(Strings);
        bool playerTopic = sceneTopic || header.Category == DialogueConversation.PlayerCategory;
        var player = PlayRecordAccess.TryResolvePlayerBaseKey(Records, out var playerKey) ? playerKey : (FormKey?)null;
        if (player is null && Interlocked.Exchange(ref _missingPlayerReported, 1) == 0)
            global::OpenCommonwealth.Core.GardenLog.Warn("[Dialogue] the player's base NPC_ record is not in the load order; player-spoken lines are not recognised");
        var infos = entries.Select(e => InfoOf(e, header.Quest, playerTopic, menu is not null, player)).ToList();
        return new DialogueTopicData(key, menu, header.Category, header.Subtype, header.Priority, infos, header.DoAllBeforeRepeating);
    }

    public bool HasNonEmptyPrompt(DialogueIndexEntry entry) =>
        entry.Decoded.Prompt.Kind != Radicle.Interop.Native.NameKind.Absent
        && (entry.Decoded.Prompt.Kind == Radicle.Interop.Native.NameKind.Inline
            ? !string.IsNullOrWhiteSpace(entry.Decoded.Prompt.Text)
            : !string.IsNullOrWhiteSpace(TextOf(entry.Info, PromptSignature, entry.Decoded.Prompt)));

    public string? TextOf(RadicleRecord record, string subrecord, DialogueText text) =>
        text.Kind == Radicle.Interop.Native.NameKind.Inline
            ? text.Text
            : Strings.ResolveDialogueText(record, subrecord, text) is { } bytes
                ? GameText.Decode(bytes)
                : null;

    public List<InfoCondition> ConditionsOf(RadicleRecord record, IReadOnlyList<DialogueCondition> rows)
    {
        if (rows.Count == 0) return [];
        var typed = PlayRecordAccess.ReadTypedConditions(Records, record, rows);
        return rows.Select((c, i) => DialogueRules.ConditionFrom(c, typed[i], ListMembers, record)).ToList();
    }

    public string? ResultActions(DialogueInfoData info) =>
        DialogueRecordReads.ResultActions(_records, info.Key,
            DialogueRecordReads.ResultFieldPaths(RecordFieldSchema.For("INFO").Select(entry => entry.Path)));

    public static InfoVmadParse FragmentsOf(RecordSource records, RadicleRecord info, DialogueInfoResult? decoded = null)
    {
        try
        {
            return InfoVmad.Of(decoded ?? PlayRecordAccess.ReadDialogueInfoResult(records, info), raw => PlayRecordAccess.ResolveFormId(records, info, raw) is { } key ? RecordKey.Format(key) : null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return InfoVmadParse.Failed($"the INFO fragment script could not be read: {ex.Message}");
        }
    }

    private DialogueInfoData InfoOf(DialogueIndexEntry entry, FormKey? quest, bool playerTopic, bool topicNamed, FormKey? player)
    {
        var (decoded, texts) = ResponsesOf(entry.Info, entry.Decoded);
        string? prompt = TextOf(entry.Info, PromptSignature, entry.Decoded.Prompt);
        bool playerSpoken = DialogueRules.IsPlayerSpoken(playerTopic, topicNamed, !string.IsNullOrWhiteSpace(prompt), entry.TopicHeader.Subtype, entry.Conditions, player);
        return new DialogueInfoData(entry.InfoKey, decoded, texts, prompt, entry.Conditions, quest, playerSpoken, ResultOf(entry.Info), entry.GroupFlags, entry.GroupChain);
    }

    public (DialogueInfo Info, List<string?> Texts) ResponsesOf(RadicleRecord info, DialogueInfo decoded) =>
        DialogueRules.ResponsesOf(info, decoded, SharedInfoOf, (record, text) => TextOf(record, ResponseTextSignature, text));

    private (RadicleRecord Record, DialogueInfo Info)? SharedInfoOf(FormKey key) =>
        Records.Winner(key) is { } record && Records.Info(record).Signature == "INFO"
            ? (record, PlayRecordAccess.ReadDialogueInfo(Records, record))
            : null;

    private InfoResult ResultOf(RadicleRecord info)
    {
        var result = PlayRecordAccess.ReadDialogueInfoResult(Records, info);
        bool vmad = result.FragmentState != Radicle.Interop.Native.InfoFragmentState.NoVmad;
        string? phase = result.StartScenePhase is { Length: > 0 } name ? name : null;
        return new InfoResult((int?)result.OnBeginStage, (int?)result.OnEndStage, vmad, phase, vmad ? FragmentsOf(Records, info, result) : null);
    }

    private IReadOnlyList<FormKey>? ListMembers(FormKey key) => _lists.GetOrAdd(key, k => ExpandList(k, 0));

    private IReadOnlyList<FormKey>? ExpandList(FormKey key, int depth)
    {
        if (Records.Winner(key) is not { } record || Records.Info(record).Signature != "FLST")
            return null;
        var members = new List<FormKey>();
        foreach (var member in _source.LinkKeys(record, "FLST\\Items"))
        {
            if (depth < ListDepth && ExpandList(member, depth + 1) is { } nested)
                members.AddRange(nested);
            else
                members.Add(member);
        }
        return members;
    }
}
