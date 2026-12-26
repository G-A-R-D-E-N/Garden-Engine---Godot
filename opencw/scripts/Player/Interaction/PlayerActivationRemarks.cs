using System.Globalization;
using System.Linq;
using System.Text;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

/* Requires: main thread only. */
internal static class PlayerActivationRemarks
{
    private static (RecordSource Source, ILookup<string, string> Topics)? _cache;

    public static string? SubtypeFor(string baseType) => baseType switch
    {
        "Door" or "Container" => "PADR",
        "Terminal" => "PATR",
        "Furniture" => "PAFU",
        "Activator" => "PAAC",
        _ => null,
    };

    public static ILookup<string, string> TopicsBySubtype(RecordSource records) => records.WinnersOf("DIAL")
        .Select(record => (record, data: records.DialogueTopic(record)))
        .Where(t => t.data.Category == DialogueConversation.MiscCategory && t.data.SubtypeName is [(byte)'P', (byte)'A', ..])
        .Select(t => (Code: Encoding.ASCII.GetString(t.data.SubtypeName!), Key: RecordKey.Format(records.Info(t.record).FormKey), Priority: QuestPriority(records, t.data.Quest)))
        .OrderByDescending(t => t.Priority)
        .ToLookup(t => t.Code, t => t.Key);

    public static void Say(ISceneWorld? world, ActivationTarget target)
    {
        if (world is null || target.RefKey.Length == 0 || SubtypeFor(target.BaseType) is not { } subtype
            || SceneSpeechPlayer.IsActorTalking(SceneRuntime.PlayerRefKey))
            return;
        if (!PlayRecordAccess.TryReadRecords(records =>
                {
                    if (_cache is not { } cached || !ReferenceEquals(cached.Source, records))
                        _cache = cached = (records, TopicsBySubtype(records));
                    return cached.Topics[subtype].ToList();
                }, out var topics, ex => GD.PushWarning($"PlayerActivationRemarks.Say record read failed: {ex.Message}")))
            return;
        using (DialogueAim.At(target.RefKey))
            foreach (var topic in topics!)
                if (world.Speak($"player activation remark {subtype}", topic, SceneRuntime.PlayerRefKey, false).Status is SpeechStatus.Spoken or SpeechStatus.MissingAudio)
                    return;
    }

    internal static int QuestPriority(RecordSource records, Radicle.Interop.FormKey? quest) =>
        quest is { } key && records.Winner(key) is { } record
            && int.TryParse(records.GetField(record, "QUST\\Priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority)
            ? priority
            : 0;
}
