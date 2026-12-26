using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class SceneChoicePrompt
{
    private readonly SceneWorld _world;
    private readonly SceneDialogueSelector _selector;
    private readonly SceneReplyFlow _flow;
    private readonly List<SceneReplyExchange> _exchanges = new();
    private readonly List<SceneReplyExchange> _tickScratch = new();

    public SceneChoicePrompt(GameSession session, SceneWorld world)
    {
        _world = world;
        _selector = new SceneDialogueSelector(session);
        _flow = new SceneReplyFlow(_selector, world);
    }

    public SpeechCompletion? Ask(string scene, int phase, string? actor)
    {
        if (!SceneActorLookup.TryResolveSpeaker(actor, false, out _, out var speakerKey, out var npc, out _))
            return null;
        if (_selector.WalkedBeyondSceneSpeaker(speakerKey))
            return null;
        Radicle.Interop.FormKey? reference = GameLoader.TryParseKey(speakerKey, out var parsed) ? parsed : null;
        if (!TryReadReplies(scene, phase, npc, reference, out var replies)) return null;
        var exchange = new SceneReplyExchange();
        var wheel = _flow.Build(scene, phase, actor, speakerKey, replies, exchange);
        if (!Open(wheel, scene, phase, exchange)) return null;
        if (!string.IsNullOrWhiteSpace(speakerKey))
            EngineLiveState.Store.MarkTalkedToPC(speakerKey);
        exchange.Wheel = wheel;
        _exchanges.Add(exchange);
        return exchange.Done;
    }

    public void Tick(double delta)
    {
        if (_exchanges.Count == 0) return;
        _tickScratch.Clear();
        _tickScratch.AddRange(_exchanges);
        try
        {
            for (int i = 0; i < _tickScratch.Count; i++)
                Advance(_tickScratch[i], delta);
        }
        finally
        {
            _tickScratch.Clear();
        }
    }

    public void Clear()
    {
        if (_exchanges.Count == 0) return;
        for (int i = 0; i < _exchanges.Count; i++) _exchanges[i].Done.Complete();
        Tick(0);
    }

    private bool TryReadReplies(string scene, int phase, Radicle.Interop.FormKey npc, Radicle.Interop.FormKey? reference, out List<SceneReply> replies)
    {
        replies = [];
        if (!PlayRecordAccess.TryReadRecords(_ => _selector.Replies(_world, scene, phase, npc, reference), out var found,
                ex => GD.PushWarning($"SceneChoicePrompt.Ask record read failed: {ex.Message}")))
            return false;
        replies = found;
        return replies.Count > 0;
    }

    private void Advance(SceneReplyExchange exchange, double delta)
    {
        if (exchange.Done.Completed)
        {
            if (exchange.Wheel is { State: DialogueState.ChallengeResult }) return;
            _exchanges.Remove(exchange);
            exchange.Wheel?.Abort();
            return;
        }
        bool lineCompleted = exchange.Line is { Completed: true };
        if (!exchange.Queue.TryAdvance(delta, lineCompleted, out var speak, out bool finished))
        {
            if (finished) exchange.Done.Complete();
            return;
        }
        var result = speak!();
        if (result.EndsScene) exchange.Done.EndsScene = true;
        exchange.Line = result.Completion;
        exchange.Queue.ApplyOutcome(result.EndsScene, result.Status == SpeechStatus.MissingAudio, result.Seconds, result.Completion is not null);
    }

    private bool Open(DialogueSession wheel, string scene, int phase, SceneReplyExchange exchange)
    {
        if (!NpcDialoguePort.Current.OpenDialogue(wheel, outcome =>
            {
                if (exchange.Queue.Picked || exchange.Done.Completed) return;
                GD.PushWarning($"[Scene] {scene} phase {phase}: the reply wheel closed without a reply ({outcome}).");
                exchange.Done.Complete();
            }))
        {
            GD.PushWarning($"[Scene] {scene} phase {phase}: the reply wheel could not be opened.");
            return false;
        }
        return true;
    }
}
