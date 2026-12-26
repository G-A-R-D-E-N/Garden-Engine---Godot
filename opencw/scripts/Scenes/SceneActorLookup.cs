using System.Collections.Generic;
using Godot;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class SceneActorLookup
{

    public static bool SameForm(string? a, string? b) =>
        a is not null && b is not null && (a == b || GameLoader.TryParseKey(a, out var left) && GameLoader.TryParseKey(b, out var right) && left == right);

    public static ActorIdentity? FindActor(string actor) =>
        ActorRegistry.Find(actor) ?? (SameForm(actor, SceneRuntime.PlayerRefKey) ? ActorRegistry.Player : null);

    public static bool Speakable(ActorIdentity identity) =>
        GodotObject.IsInstanceValid(identity.Node) && identity.Node.IsInsideTree() && NpcPuppetSpawner.IsAlive(identity.Node)
        && NpcPuppetMeta.IsEnabled(identity.Node) && !ActorDetection.IsDead(identity);

    private static readonly Dictionary<string, bool> SpecificFormExistsCache = new(System.StringComparer.OrdinalIgnoreCase);
    private static int _specificCacheSession = int.MinValue;
    private static readonly Dictionary<string, ActorIdentity> LiveNpcByKey = new(System.StringComparer.OrdinalIgnoreCase);
    private static long _liveNpcVersion = -1;
    private static int _liveNpcEnableVersion = -1;
    private static ulong _liveNpcFrame = ulong.MaxValue;

    internal static void InvalidateLiveNpcIndex() => _liveNpcFrame = ulong.MaxValue;

    private static bool SpecificFormExists(string target)
    {
        int session = GameLoader.SessionId;
        if (_specificCacheSession != session)
        {
            SpecificFormExistsCache.Clear();
            _specificCacheSession = session;
        }
        if (SpecificFormExistsCache.TryGetValue(target, out bool exists))
            return exists;
        exists = RadicleFormLookup.Resolve(target) is not null;
        if (exists)
            SpecificFormExistsCache[target] = true;
        return exists;
    }

    private static void EnsureLiveNpcIndex()
    {
        long version = ActorRegistry.Version;
        int enableVersion = ActorEnableState.Version;
        ulong frame = Engine.GetProcessFrames();
        if (_liveNpcVersion == version && _liveNpcEnableVersion == enableVersion && _liveNpcFrame == frame)
            return;
        LiveNpcByKey.Clear();
        var npcs = ActorRegistry.Npcs();
        for (int i = 0; i < npcs.Length; i++)
        {
            var npc = npcs[i];
            if (!Fills(npc)) continue;
            if (!string.IsNullOrEmpty(npc.NpcKey)) LiveNpcByKey.TryAdd(npc.NpcKey, npc);
            if (!string.IsNullOrEmpty(npc.BaseKey)) LiveNpcByKey.TryAdd(npc.BaseKey, npc);
        }
        _liveNpcVersion = version;
        _liveNpcEnableVersion = enableVersion;
        _liveNpcFrame = frame;
    }

    public static string? LiveOf(AliasFillDef fill)
    {
        if (fill.Specific)
            return ActorRegistry.Find(fill.Target)?.RefKey
                ?? (SpecificFormExists(fill.Target) ? fill.Target : null);
        EnsureLiveNpcIndex();
        if (LiveNpcByKey.TryGetValue(fill.Target, out var direct) && Fills(direct))
            return direct.RefKey;
        var npcs = ActorRegistry.Npcs();
        for (int i = 0; i < npcs.Length; i++)
        {
            var npc = npcs[i];
            if ((SameForm(npc.NpcKey, fill.Target) || SameForm(npc.BaseKey, fill.Target)) && Fills(npc))
                return npc.RefKey;
        }
        return null;
    }

    public static (string NpcKey, string BaseKey, string RefKey)[] Living() => Keys(Fills);

    public static (string NpcKey, string BaseKey, string RefKey)[] Placed() =>
        Keys(npc => GodotObject.IsInstanceValid(npc.Node) && NpcPuppetMeta.IsEnabled(npc.Node));

    private static (string NpcKey, string BaseKey, string RefKey)[] Keys(System.Func<ActorIdentity, bool> counts) =>
        ActorRegistry.Npcs().Where(counts).Select(npc => (npc.NpcKey, npc.BaseKey, npc.RefKey)).ToArray();

    private static string ResolvedPlayerBaseKey() =>
        PlayRecordAccess.TryReadRecords(records => PlayerIdentity.ResolveBaseKey(new RadicleRecordReader(records)), out var resolved, ex => GD.PushWarning($"SceneActorLookup player base record read failed: {ex.Message}"))
            ? resolved ?? PlayerIdentity.PlayerBaseKey
            : PlayerIdentity.PlayerBaseKey;

    private static bool Fills(ActorIdentity npc) =>
        GodotObject.IsInstanceValid(npc.Node) && NpcPuppetSpawner.IsAlive(npc.Node) && NpcPuppetMeta.IsEnabled(npc.Node);

    public static bool TryResolveSpeaker(string? actor, bool inPlayersHead, out ActorIdentity? identity, out string speakerKey, out Radicle.Interop.FormKey npc, out SpeechResult failure)
    {
        identity = actor is not null ? FindActor(actor) : null;
        speakerKey = actor ?? SceneRuntime.PlayerRefKey;
        npc = default;
        if (inPlayersHead)
        {
            if (identity is null || !GodotObject.IsInstanceValid(identity.Node))
                identity = ActorRegistry.Player;
            if (identity is null || !GodotObject.IsInstanceValid(identity.Node))
            {
                failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, "no live actor for the alias");
                return false;
            }
        }
        else if (identity is null || !Speakable(identity))
        {
            failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, "no live actor for the alias");
            return false;
        }
        string npcText;
        using (var resolvedMeta = identity.Node.GetMeta(NpcPuppetSpawner.ResolvedMeta, identity.BaseKey))
            npcText = resolvedMeta.AsString();
        if (string.IsNullOrWhiteSpace(npcText) && identity.Kind == ActorKind.Player) npcText = ResolvedPlayerBaseKey();
        if (!GameLoader.TryParseKey(npcText, out npc))
        {
            failure = new SpeechResult(SpeechStatus.NoLine, 0, $"actor {npcText} does not resolve");
            return false;
        }
        failure = default!;
        return true;
    }

    public static bool IsLiveReference(string key) =>
        ReferenceEnable.Find(key) is { } node && GodotObject.IsInstanceValid(node) && node.IsInsideTree()
        && ActorEnableState.IsEnabled(key) != false;

    public static bool TryResolveTopicSpeakerNpc(RecordSource records, Radicle.Interop.Record topicRecord, out Radicle.Interop.FormKey npc)
    {
        foreach (var info in records.TopicChildren(topicRecord))
        {
            if (records.DialogueInfo(info).Speaker is { } speaker)
            {
                npc = speaker;
                return true;
            }
        }
        npc = default;
        return false;
    }

    public static bool TryResolveTalkingReference(
        RecordSource records,
        Radicle.Interop.Record topicRecord,
        string? actor,
        out Node3D? node,
        out string speakerKey,
        out Radicle.Interop.FormKey npc,
        out SpeechResult failure)
    {
        node = null;
        speakerKey = actor ?? "";
        npc = default;
        if (string.IsNullOrWhiteSpace(actor) || ReferenceEnable.Find(actor) is not { } found
            || !GodotObject.IsInstanceValid(found) || !found.IsInsideTree() || ActorEnableState.IsEnabled(actor) == false)
        {
            failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, "no live reference for the alias");
            return false;
        }
        if (!TryResolveTopicSpeakerNpc(records, topicRecord, out npc))
        {
            if (!GameLoader.TryParseKey(actor, out var placedKey) || records.Winner(placedKey) is not { } placed || records.PlacedReference(placed).Base is not { } baseKey)
            {
                failure = new SpeechResult(SpeechStatus.NoLine, 0, $"talking reference {actor} has no INFO speaker and no base form");
                return false;
            }
            npc = baseKey;
        }
        node = found;
        failure = default!;
        return true;
    }

    public static bool TryResolveRadioSpeaker(RecordSource records, Radicle.Interop.Record topicRecord, string? actor, out ActorIdentity? host, out string speakerKey, out Radicle.Interop.FormKey npc, out SpeechResult failure)
    {
        if (TryResolveSpeaker(actor, false, out host, out speakerKey, out npc, out failure)) return true;
        host = ActorRegistry.Player;
        speakerKey = actor ?? SceneRuntime.PlayerRefKey;
        npc = default;
        if (host is null || !GodotObject.IsInstanceValid(host.Node))
        {
            failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, "no player to host the radio broadcast");
            return false;
        }
        if (actor is not null && GameLoader.TryParseKey(actor, out var placedKey) && records.Winner(placedKey) is { } placed
            && records.PlacedReference(placed).Base is { } baseKey
            && SceneRecordReads.IsSignature(new RadicleRecordReader(records), RecordKey.Format(baseKey), "NPC_"))
        {
            npc = baseKey;
            failure = default!;
            return true;
        }
        if (TryResolveTopicSpeakerNpc(records, topicRecord, out npc))
        {
            failure = default!;
            return true;
        }
        failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, $"radio speaker {actor ?? "none"} does not resolve to a placed actor");
        return false;
    }

    public static string? ResolveAliasDisplayName(QuestAliasResolver aliases, GameSession session, RecordSource records, Radicle.Interop.StringTables? strings, string actorKey)
    {
        foreach (var (quest, aliasId) in aliases.ActiveSlotsFor(actorKey, hold: false))
        {
            if (session.QuestStages.StateOf(quest) != QuestState.Running) continue;
            var names = records.AliasDisplayNames(quest);
            if (!names.TryGetValue(aliasId, out var mesgKey))
                continue;
            var title = ResolveMesgTitle(records, strings, mesgKey);
            if (!string.IsNullOrWhiteSpace(title)) return title.Trim();
        }
        return null;
    }

    private static string? ResolveMesgTitle(RecordSource records, Radicle.Interop.StringTables? strings, Radicle.Interop.FormKey mesgKey)
    {
        var reader = new RadicleRecordReader(records);
        if (!SceneRecordReads.IsSignature(reader, RecordKey.Format(mesgKey), "MESG"))
            return null;
        if (records.Winner(mesgKey) is not { } mesgRecord)
            return null;
        var title = records.Message(mesgRecord, strings).Title;
        return string.IsNullOrWhiteSpace(title) ? SceneRecordReads.MessageTitle(reader, RecordKey.Format(mesgKey)) : title;
    }
}
