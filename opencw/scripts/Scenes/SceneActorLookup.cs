using Godot;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Quest;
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
        && NpcPuppetSpawner.IsEnabled(identity.Node) && !ActorDetection.IsDead(identity);

    public static string? LiveOf(AliasFillDef fill)
    {
        if (fill.Specific)
            return ActorRegistry.Find(fill.Target)?.RefKey
                ?? (RadicleFormLookup.Resolve(fill.Target) is not null ? fill.Target : null);
        return ActorRegistry.Npcs().FirstOrDefault(npc => (SameForm(npc.NpcKey, fill.Target) || SameForm(npc.BaseKey, fill.Target)) && GodotObject.IsInstanceValid(npc.Node)
            && NpcPuppetSpawner.IsAlive(npc.Node) && NpcPuppetSpawner.IsEnabled(npc.Node))?.RefKey;
    }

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
        string npcText = identity.Node.GetMeta(NpcPuppetSpawner.ResolvedMeta, identity.BaseKey).AsString();
        if (string.IsNullOrWhiteSpace(npcText) && identity.Kind == ActorKind.Player) npcText = PlayerBaseKey;
        if (!GameLoader.TryParseKey(npcText, out npc))
        {
            failure = new SpeechResult(SpeechStatus.NoLine, 0, $"actor {npcText} does not resolve");
            return false;
        }
        failure = default!;
        return true;
    }

    public static bool TryResolveRadioSpeaker(RadicleEnvironment env, string? actor, out ActorIdentity? host, out string speakerKey, out FormKey npc, out SpeechResult failure)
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
        if (actor is null || !GameLoader.TryParseKey(actor, out var placedKey) || env.Winner(placedKey) is not { } placed
            || env.PlacedReference(placed).Base is not { } baseKey)
        {
            failure = new SpeechResult(SpeechStatus.ActorAbsent, 0, $"radio speaker {actor ?? "none"} does not resolve to a placed actor");
            return false;
        }
        npc = baseKey;
        failure = default!;
        return true;
    }

    public static string? ResolveAliasDisplayName(QuestAliasResolver aliases, GameSession session, RadicleEnvironment env, StringTables? strings, string actorKey)
    {
        foreach (var (quest, aliasId) in aliases.ActiveSlotsFor(actorKey))
        {
            if (session.QuestStages.StateOf(quest) != QuestState.Running) continue;
            var names = RadicleSceneSource.ReadAliasDisplayNames(env, quest);
            if (!names.TryGetValue(aliasId, out var mesgKey) || env.Winner(mesgKey) is not { } mesgRecord || env.Info(mesgRecord).Signature != "MESG")
                continue;
            var title = env.Message(mesgRecord, strings).Title;
            if (!string.IsNullOrWhiteSpace(title)) return title.Trim();
        }
        return null;
    }
}
