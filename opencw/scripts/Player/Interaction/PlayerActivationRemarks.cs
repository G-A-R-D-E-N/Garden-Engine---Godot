using System.Linq;
using System.Text;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

/* Requires: main thread only. */
internal static class PlayerActivationRemarks
{
    private static (RadicleEnvironment Env, ILookup<string, string> Topics)? _cache;

    public static string? SubtypeFor(string baseType) => baseType switch
    {
        "Door" or "Container" => "PADR",
        "Terminal" => "PATR",
        "Furniture" => "PAFU",
        "Activator" => "PAAC",
        _ => null,
    };

    public static ILookup<string, string> TopicsBySubtype(RadicleEnvironment env) => env.WinnersOf("DIAL")
        .Select(record => (record, data: env.DialogueTopic(record)))
        .Where(t => t.data.Category == DialogueConversation.MiscCategory && t.data.SubtypeName is [(byte)'P', (byte)'A', ..])
        .Select(t => (Code: Encoding.ASCII.GetString(t.data.SubtypeName!), Key: RecordKey.Format(env.Info(t.record).FormKey), Priority: QuestPriority(env, t.data.Quest)))
        .OrderByDescending(t => t.Priority)
        .ToLookup(t => t.Code, t => t.Key);

    public static void Say(ISceneWorld? world, ActivationTarget target)
    {
        if (world is null || target.RefKey.Length == 0 || SubtypeFor(target.BaseType) is not { } subtype
            || SceneSpeechPlayer.IsActorTalking(SceneRuntime.PlayerRefKey))
            return;
        if (!PlayRecordAccess.TryReadRecords(records =>
                {
                    if (_cache is not { } cached || !ReferenceEquals(cached.Env, records.Environment))
                        _cache = cached = (records.Environment, TopicsBySubtype(records.Environment));
                    return cached.Topics[subtype].ToList();
                }, out var topics, ex => GD.PushWarning($"PlayerActivationRemarks.Say record read failed: {ex.Message}")))
            return;
        using (DialogueAim.At(target.RefKey))
            foreach (var topic in topics!)
                if (world.Speak($"player activation remark {subtype}", topic, SceneRuntime.PlayerRefKey, false).Status is SpeechStatus.Spoken or SpeechStatus.MissingAudio)
                    return;
    }

    private static int QuestPriority(RadicleEnvironment env, FormKey? quest) =>
        quest is { } key && env.Winner(key) is { } record
            && env.ReadPayload(record).Subrecords.FirstOrDefault(s => s.Signature == "DNAM") is { Bytes.Length: > 2 } data
            ? data.Bytes[2]
            : 0;
}
