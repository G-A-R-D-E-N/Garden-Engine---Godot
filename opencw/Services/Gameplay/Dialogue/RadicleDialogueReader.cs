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

    public string? MenuName(StringTables strings)
    {
        if (Volatile.Read(ref _menuResolved) == 0)
        {
            _menuName = DialogueRules.MenuName(
                strings.ResolveName(Topic) is { } bytes ? GameLoader.Cp1252.GetString(bytes) : null,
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
    int Ordinal = 0);

internal sealed class RadicleDialogueReader(RecordSource source)
{
    internal const string ResponseTextSignature = "NAM1";
    internal const string PromptSignature = "RNAM";

    private const int ListDepth = 4;

    private readonly ConcurrentDictionary<FormKey, IReadOnlyList<FormKey>?> _lists = new();

    private RadicleEnvironment Env => source.Environment;

    private StringTables Strings => source.Strings;

    public DialogueTopicHeader HeaderOf(RadicleRecord topic, DialogueTopic data)
    {
        var info = Env.Info(topic);
        string subtype = data.SubtypeName is { Length: > 0 } name ? Encoding.ASCII.GetString(name) : string.Empty;
        return new DialogueTopicHeader(topic, info.FormKey, data.Quest, data.Category ?? 0, subtype, data.Priority ?? 0f, info.EditorId);
    }

    public List<DialogueIndexEntry> EntriesOf(DialogueTopicHeader topicHeader, FormKey? playerRef)
    {
        var entries = new List<DialogueIndexEntry>();
        foreach (var info in Env.TopicChildren(topicHeader.Topic))
        {
            var decoded = Env.DialogueInfo(info);
            var conditions = ConditionsOf(info, decoded.Conditions, playerRef);
            entries.Add(new DialogueIndexEntry(topicHeader, info, Env.Info(info).FormKey, decoded, conditions));
        }
        return entries;
    }

    public DialogueIndexEntry WithGroupHead(
        DialogueIndexEntry entry,
        IReadOnlyDictionary<FormKey, DialogueIndexEntry> known,
        FormKey? playerRef)
    {
        if (entry.Decoded.InfoGroup is not { } group || group == entry.InfoKey)
            return entry;
        var head = known.TryGetValue(group, out var found)
            ? (found.Conditions, found.Decoded.Speaker)
            : HeadOutsideIndex(group, playerRef);
        if (head is not var (headConditions, headSpeaker))
            return entry;
        var (conditions, speaker) = DialogueRules.WithGroupHead(entry.Conditions, entry.Decoded.Speaker, headConditions, headSpeaker);
        return entry with { Conditions = conditions, Decoded = entry.Decoded with { Speaker = speaker } };
    }

    private (IReadOnlyList<InfoCondition> Conditions, FormKey? Speaker)? HeadOutsideIndex(FormKey group, FormKey? playerRef)
    {
        if (Env.Winner(group) is not { } record || Env.Info(record).Signature != "INFO")
            return null;
        var decoded = Env.DialogueInfo(record);
        return (ConditionsOf(record, decoded.Conditions, playerRef), decoded.Speaker);
    }

    public string SpeakerName(FormKey npc)
    {
        if (Env.Winner(npc) is not { } record) return "";
        if (Env.Info(record).Signature == "NPC_")
        {
            var templateSource = Env.NpcTemplateSource(record, Radicle.Interop.Native.NpcTemplateSlot.BaseData);
            if (templateSource.Reason is Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc
                && Env.Winner(templateSource.Source) is { } owner
                && ResolveRecordName(owner) is { Length: > 0 } ownerName)
                return ownerName;
        }
        return ResolveRecordName(record) ?? "";
    }

    private string? ResolveRecordName(RadicleRecord record)
    {
        string? name = Strings.ResolveName(record) is { } bytes
            ? GameLoader.Cp1252.GetString(bytes).TrimEnd('\0')
            : Env.Info(record).NameText;
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        var shrt = Env.ShortName(record);
        var info = Env.Info(record);
        var shortName = shrt.Kind switch
        {
            Radicle.Interop.Native.NameKind.Inline => shrt.Text,
            Radicle.Interop.Native.NameKind.StringId when shrt.StringId != 0 =>
                Strings.Lookup(info.PluginIndex, StringTables.SourceFor(info.Signature, "SHRT"), shrt.StringId) is { } shrtBytes
                    ? GameLoader.Cp1252.GetString(shrtBytes).TrimEnd('\0')
                    : null,
            _ => null
        };
        return shortName?.Trim() is { Length: > 0 } value ? value : null;
    }

    public DialogueTopicData TopicOf(FormKey key, IReadOnlyList<DialogueIndexEntry> entries, bool sceneTopic)
    {
        var header = entries[0].TopicHeader;
        string? menu = header.MenuName(Strings);
        bool playerTopic = sceneTopic || header.Category == DialogueConversation.PlayerCategory;
        var infos = entries.Select(e => InfoOf(e, header.Quest, playerTopic, menu is not null)).ToList();
        return new DialogueTopicData(key, menu, header.Category, header.Subtype, header.Priority, infos);
    }

    public bool HasNonEmptyPrompt(DialogueIndexEntry entry) =>
        entry.Decoded.Prompt.Kind switch
        {
            Radicle.Interop.Native.NameKind.Absent => false,
            Radicle.Interop.Native.NameKind.Inline => !string.IsNullOrWhiteSpace(entry.Decoded.Prompt.Text),
            _ => !string.IsNullOrWhiteSpace(TextOf(entry.Info, PromptSignature, entry.Decoded.Prompt)),
        };

    public string? TextOf(RadicleRecord record, string subrecord, DialogueText text) =>
        text.Kind == Radicle.Interop.Native.NameKind.Inline
            ? text.Text
            : Strings.ResolveDialogueText(record, subrecord, text) is { } bytes
                ? GameLoader.Cp1252.GetString(bytes)
                : null;

    public List<InfoCondition> ConditionsOf(RadicleRecord record, IReadOnlyList<DialogueCondition> rows, FormKey? playerRef)
    {
        if (rows.Count == 0) return [];
        var typed = Env.ConditionParameters(record, rows.Select(c => OpenCommonwealth.ConditionFunctions.ToRadicle(c)).ToArray());
        return rows.Select((c, i) => DialogueRules.ConditionFrom(c, typed[i], ListMembers, playerRef, record)).ToList();
    }

    public string? ResultActions(DialogueInfoData info)
    {
        if (Env.Winner(info.Key) is not { } record)
            return "INFO winner not found";
        var found = new List<string>();
        foreach (var entry in RecordFieldSchema.For("INFO").Where(e =>
            e.Path.Contains("VMAD", StringComparison.OrdinalIgnoreCase)
            || e.Path.Contains("Script", StringComparison.OrdinalIgnoreCase)
            || e.Path.Contains("Fragment", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (Env.GetField(record, entry.Path) is { Length: > 0 } value)
                    found.Add($"{entry.Path}={value}");
            }
            catch (Exception ex)
            {
                found.Add($"{entry.Path}=unreadable({ex.Message})");
            }
        }
        return found.Count == 0 ? "no VMAD/script/fragment field has a value for this INFO" : string.Join("; ", found);
    }

    public static InfoVmadParse FragmentsOf(RadicleEnvironment env, RadicleRecord info, DialogueInfoResult? decoded = null)
    {
        try
        {
            return InfoVmad.Of(decoded ?? env.DialogueInfoResult(info), raw => env.ResolveFormId(info, raw) is { } key ? RecordKey.Format(key) : null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return InfoVmadParse.Failed($"the INFO fragment script could not be read: {ex.Message}");
        }
    }

    private DialogueInfoData InfoOf(DialogueIndexEntry entry, FormKey? quest, bool playerTopic, bool topicNamed)
    {
        var (spokenBy, decoded) = DialogueRules.WithSharedResponses(entry.Info, entry.Decoded, SharedInfoOf);
        var texts = decoded.Responses.Select(r => TextOf(spokenBy, ResponseTextSignature, r.Text)).ToList();
        string? prompt = TextOf(entry.Info, PromptSignature, entry.Decoded.Prompt);
        bool playerSpoken = playerTopic && (topicNamed || !string.IsNullOrWhiteSpace(prompt));
        return new DialogueInfoData(entry.InfoKey, decoded, texts, prompt, entry.Conditions, quest, playerSpoken, ResultOf(entry.Info));
    }

    private (RadicleRecord Record, DialogueInfo Info)? SharedInfoOf(FormKey key) =>
        Env.Winner(key) is { } record && Env.Info(record).Signature == "INFO"
            ? (record, Env.DialogueInfo(record))
            : null;

    private InfoResult ResultOf(RadicleRecord info)
    {
        var result = Env.DialogueInfoResult(info);
        bool vmad = result.FragmentState != Radicle.Interop.Native.InfoFragmentState.NoVmad;
        string? phase = result.StartScenePhase is { Length: > 0 } name ? name : null;
        return new InfoResult((int?)result.OnBeginStage, (int?)result.OnEndStage, vmad, phase, vmad ? FragmentsOf(Env, info, result) : null);
    }

    private IReadOnlyList<FormKey>? ListMembers(FormKey key) => _lists.GetOrAdd(key, k => ExpandList(k, 0));

    private IReadOnlyList<FormKey>? ExpandList(FormKey key, int depth)
    {
        if (Env.Winner(key) is not { } record || Env.Info(record).Signature != "FLST")
            return null;
        var members = new List<FormKey>();
        foreach (var member in source.LinkKeys(record, "FLST\\Items"))
        {
            if (depth < ListDepth && ExpandList(member, depth + 1) is { } nested)
                members.AddRange(nested);
            else
                members.Add(member);
        }
        return members;
    }
}
