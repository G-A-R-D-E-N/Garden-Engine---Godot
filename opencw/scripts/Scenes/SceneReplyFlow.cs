using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class SceneReplyExchange
{
    public SpeechCompletion Done { get; } = new();

    public SceneChoiceExchange<Func<SpeechResult>> Queue { get; } = new();

    public DialogueSession? Wheel { get; set; }

    public SpeechCompletion? Line { get; set; }
}

internal sealed class SceneReplyFlow(SceneDialogueSelector selector, SceneWorld world)
{
    public DialogueSession Build(string scene, int phase, string? actor, string speakerKey, List<SceneReply> replies, SceneReplyExchange exchange)
    {
        var choices = new List<DialogueChoice>(replies.Count);
        for (int i = 0; i < replies.Count; i++) choices.Add(replies[i].Choice);
        var wheel = new DialogueSession(new DialogueNode($"scene:{scene}:{phase}", "", "", choices),
            walkedBeyond: () => selector.WalkedBeyondSceneSpeaker(speakerKey));
        var context = $"scene {scene} player reply";
        wheel.ChoiceSelected += (_, slot) => Select(wheel, exchange, replies, slot, context, actor);
        return wheel;
    }

    private void Select(DialogueSession wheel, SceneReplyExchange exchange, List<SceneReply> replies, int slot, string context, string? actor)
    {
        if (!SceneReplyCatalogue.TryFind(replies, slot, out var picked)) return;
        var challenge = selector.ChooseReply(picked.Option, picked.Line);
        exchange.Queue.MarkPicked();
        exchange.Done.Choice = slot;
        exchange.Queue.Enqueue(() => world.SpeakChosenLine(context, RecordKey.Format(picked.Option.Player.Key), SceneRuntime.PlayerRefKey, picked.Line.Key));
        if (picked.Option.Reply is { } followUp)
            exchange.Queue.Enqueue(() => world.Speak(context, RecordKey.Format(followUp.Key), actor));
        if (challenge is { } passed && wheel.State == DialogueState.Waiting && wheel.PlayChallengeResult(passed))
        {
            Action finish = () => wheel.Finish();
            wheel.ChallengeResultDone += finish;
            return;
        }
        wheel.Finish();
    }
}
