using System.Linq;
using System.Text;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

/* Requires: main thread only. */
internal static class CrimeLines
{
    private static (RecordSource Source, ILookup<string, string> Topics)? _cache;

    public static void Comment(CrimeEvent crime, string? speaker)
    {
        if (speaker is null || ActorRegistry.Player is not { } player || !CrimeLedger.Current.TakeComment(crime)) return;
        Say(player.Node, speaker, crime.Witnessed ? CrimeReactions.Line(crime.Kind) : CrimeReactions.ForgivenTheftLine);
    }

    public static void Say(Node player, string speaker, string code)
    {
        if (ScriptRuntimeAccess.Of(player)?.Session?.SceneWorld is not { } world
            || !PlayRecordAccess.TryReadRecords(Topics, out var topics, ex => GD.PushWarning($"CrimeLines record read failed: {ex.Message}"))) return;
        using (DialogueAim.At(PlayerIdentity.PlayerRefKey))
            foreach (var topic in topics![code])
                if (world.Speak("crime line", topic, speaker, false).Status is SpeechStatus.Spoken or SpeechStatus.MissingAudio)
                    return;
    }

    private static ILookup<string, string> Topics(RecordSource records)
    {
        if (_cache is not { } cached || !ReferenceEquals(cached.Source, records))
            _cache = cached = (records, records.WinnersOf("DIAL")
                .Select(record => (record, data: records.DialogueTopic(record)))
                .Where(topic => topic.data.SubtypeName is { Length: > 0 } name && CrimeReactions.IsLine(Encoding.ASCII.GetString(name)))
                .OrderByDescending(topic => PlayerActivationRemarks.QuestPriority(records, topic.data.Quest))
                .ToLookup(topic => Encoding.ASCII.GetString(topic.data.SubtypeName!), topic => RecordKey.Format(records.Info(topic.record).FormKey)));
        return cached.Topics;
    }
}
