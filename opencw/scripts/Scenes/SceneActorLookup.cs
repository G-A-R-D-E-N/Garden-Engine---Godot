using Godot;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

internal static class SceneActorLookup
{
    private const string PlayerBaseKey = "000007:Fallout4.esm";

    public static bool SameForm(string? a, string? b) =>
        a is not null && b is not null && (a == b || GameLoader.TryParseKey(a, out var left) && GameLoader.TryParseKey(b, out var right) && left == right);

    public static ActorIdentity? FindActor(string actor) =>
        ActorRegistry.Find(actor) ?? (SameForm(actor, SceneRuntime.PlayerRefKey) ? ActorRegistry.Player : null);

    public static bool Speakable(ActorIdentity identity) =>
        GodotObject.IsInstanceValid(identity.Node) && identity.Node.IsInsideTree() && NpcPuppetSpawner.IsAlive(identity.Node)
        && NpcPuppetMeta.IsEnabled(identity.Node) && !ActorDetection.IsDead(identity);

    public static string? LiveOf(AliasFillDef fill)
    {
        if (fill.Specific)
            return ActorRegistry.Find(fill.Target)?.RefKey
                ?? (RadicleFormLookup.Resolve(fill.Target) is not null ? fill.Target : null);
        return ActorRegistry.Npcs().FirstOrDefault(npc => (SameForm(npc.NpcKey, fill.Target) || SameForm(npc.BaseKey, fill.Target)) && Fills(npc))?.RefKey;
    }

    public static (string NpcKey, string BaseKey, string RefKey)[] Living() =>
        ActorRegistry.Npcs().Where(Fills).Select(npc => (npc.NpcKey, npc.BaseKey, npc.RefKey)).ToArray();

    private static bool Fills(ActorIdentity npc) =>
        GodotObject.IsInstanceValid(npc.Node) && NpcPuppetSpawner.IsAlive(npc.Node) && NpcPuppetMeta.IsEnabled(npc.Node);

    public static bool TryResolveSpeaker(string? actor, bool inPlayersHead, out ActorIdentity? identity, out string speakerKey, out FormKey npc, out SpeechResult failure)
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
        if (string.IsNullOrWhiteSpace(npcText) && identity.Kind == ActorKind.Player) npcText = PlayerBaseKey;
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

    public static bool TryResolveTopicSpeakerNpc(IRecordSource source, Record topicRecord, out FormKey npc)
    {
        var env = source.Environment;
        foreach (var info in env.TopicChildren(topicRecord))
        {
            if (env.DialogueInfo(info).Speaker is { } speaker)
            {
                npc = speaker;
                return true;
            }
        }
        npc = default;
        return false;
    }

    public static bool TryResolveTalkingReference(
        IRecordSource source,
        Record topicRecord,
        string? actor,
        out Node3D? node,
        out string speakerKey,
        out FormKey npc,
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
        var env = source.Environment;
        if (!TryResolveTopicSpeakerNpc(source, topicRecord, out npc))
        {
            if (!GameLoader.TryParseKey(actor, out var placedKey) || env.Winner(placedKey) is not { } placed || env.PlacedReference(placed).Base is not { } baseKey)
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

    public static bool TryResolveRadioSpeaker(IRecordSource source, Record topicRecord, string? actor, out ActorIdentity? host, out string speakerKey, out FormKey npc, out SpeechResult failure)
    {
        var env = source.Environment;
        if (TryResolveSpeaker(actor, false, out host, out speakerKey, out npc, out failure)) return true;
        host = ActorRegistry.Player;
        speakerKey = actor ?? SceneRuntime.PlayerRefKey;
        npc = default;
        if (host is null || !GodotObject.IsInstanceValid(host.Node))
        {
            failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, "no player to host the radio broadcast");
            return false;
        }
        if (actor is not null && GameLoader.TryParseKey(actor, out var placedKey) && env.Winner(placedKey) is { } placed
            && env.PlacedReference(placed).Base is { } baseKey
            && SceneRecordReads.IsSignature(new RadicleRecordReader(source), RecordKey.Format(baseKey), "NPC_"))
        {
            npc = baseKey;
            failure = default!;
            return true;
        }
        if (TryResolveTopicSpeakerNpc(source, topicRecord, out npc))
        {
            failure = default!;
            return true;
        }
        failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, $"radio speaker {actor ?? "none"} does not resolve to a placed actor");
        return false;
    }

    public static string? ResolveAliasDisplayName(QuestAliasResolver aliases, GameSession session, IRecordSource source, string actorKey)
    {
        var env = source.Environment;
        var strings = source.Strings;
        foreach (var (quest, aliasId) in aliases.ActiveSlotsFor(actorKey))
        {
            if (session.QuestStages.StateOf(quest) != QuestState.Running) continue;
            var names = RadicleSceneSource.ReadAliasDisplayNames(RecordEnvironmentAdapter.Of(env), quest);
            if (!names.TryGetValue(aliasId, out var mesgKey))
                continue;
            var title = ResolveMesgTitle(source, mesgKey);
            if (!string.IsNullOrWhiteSpace(title)) return title.Trim();
        }
        return null;
    }

    private static string? ResolveMesgTitle(IRecordSource source, FormKey mesgKey)
    {
        var env = source.Environment;
        var reader = new RadicleRecordReader(source);
        if (!SceneRecordReads.IsSignature(reader, RecordKey.Format(mesgKey), "MESG"))
            return null;
        if (env.Winner(mesgKey) is not { } mesgRecord)
            return null;
        var title = env.Message(mesgRecord, source.Strings).Title;
        return string.IsNullOrWhiteSpace(title) ? SceneRecordReads.MessageTitle(reader, RecordKey.Format(mesgKey)) : title;
    }
}
