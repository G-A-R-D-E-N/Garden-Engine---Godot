using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Dialogs;

namespace OpenCommonwealth;

internal delegate int SceneSoundPlayback(string sound, string? source, out AudioStreamPlayer? player);

internal sealed class SceneSpeechPlayer
{
    private sealed record Pending(string Context, string Actor, DialogueNode Node, bool InPlayersHead = false, string? RadioQuest = null);
    private sealed record ActionQueue(string Context, string Actor, string? RadioQuest, SpeechQueue<Pending> Queue);
    private sealed record Playing(string Context, Node Host, string? RadioQuest);

    private readonly SceneSoundPlayback _playSound;
    private readonly Dictionary<string, (AudioStreamPlayer Player, SpeechCompletion Completion)> _sounds = new();
    private readonly List<ActionQueue> _pending = new();
    private readonly Dictionary<string, Playing> _playing = new();

    public SceneSpeechPlayer(SceneSoundPlayback playSound)
    {
        _playSound = playSound;
    }

    public SpeechResult PlaySound(string context, string sound)
    {
        StopSound(context);
        if (_playSound(sound, null, out var player) == 0 || player is null)
            return new(SpeechStatus.MissingAudio, 0, $"sound {sound} could not play");
        var completion = new SpeechCompletion();
        _sounds[context] = (player, completion);
        player.TreeExited += () =>
        {
            if (_sounds.TryGetValue(context, out var current) && current.Player == player)
                _sounds.Remove(context);
            completion.Complete();
        };
        return new(SpeechStatus.Spoken, 0, $"sound {sound} started", completion);
    }

    public SpeechResult Enqueue(
        string context,
        string actorKey,
        ActorIdentity identity,
        SelectedSceneLine line,
        bool inPlayersHead = false,
        string? radioQuest = null)
    {
        var voiceNode = inPlayersHead && (!identity.Node.IsInsideTree() || identity.Kind != ActorKind.Player) && ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node)
            ? player.Node
            : identity.Node;
        var voice = NpcVoice.For(voiceNode);
        bool isPlayer = radioQuest is null && identity.Kind == ActorKind.Player && !line.Recorded;
        double at = 0;
        int missing = 0;
        var queue = new SpeechQueue<Pending>();
        foreach (var index in line.Spoken)
        {
            var response = line.Data.Info.Responses[index];
            var node = new DialogueNode(line.Data.Key.ToString() + "." + response.Number, line.Speaker, line.Data.Texts[index]!, [], 0, true, true)
            {
                Voice = new VoiceRef(line.Data.Key, response.Number, isPlayer ? null : line.VoiceType, isPlayer, line.Data.Info.SharedInfo),
            };
            var voiced = voice.Prepare(node);
            bool clip = !ReferenceEquals(voiced, node);
            if (!clip) missing++;
            queue.Enqueue(new Pending(context, actorKey, voiced, inPlayersHead, radioQuest), voiced.SpeakingMs / 1000.0);
            at += voiced.SpeakingMs / 1000.0;
        }
        _pending.Add(new ActionQueue(context, actorKey, radioQuest, queue));
        var detail = $"info={line.Data.Key} responses={line.Spoken.Count} missingAudio={missing}";
        return new SpeechResult(missing == 0 ? SpeechStatus.Spoken : SpeechStatus.MissingAudio, at, detail, queue.Completion);
    }

    public void Tick(double delta)
    {
        foreach (var action in _pending.ToArray())
        {
            if (action.RadioQuest is { } quest && RadioBroadcaster.Shared.Route(quest) != RadioRoute.Broadcast)
            {
                StopSpeech(action.Context, action.Actor);
                continue;
            }
            action.Queue.Tick(delta, PlayPending);
            if (!action.Queue.Completion.Completed) continue;
            _pending.Remove(action);
            if (_playing.TryGetValue(action.Actor, out var playing) && playing.Context == action.Context)
                _playing.Remove(action.Actor);
        }
    }

    public void StopSpeech(string context, string actor)
    {
        StopSound(context);
        foreach (var action in _pending.Where(p => p.Actor == actor && p.Context == context).ToArray())
        {
            action.Queue.Cancel();
            _pending.Remove(action);
        }
        if (!_playing.TryGetValue(actor, out var playing) || playing.Context != context) return;
        _playing.Remove(actor);
        StopVoice(playing.Host);
    }

    public void ClearAll()
    {
        foreach (var context in _sounds.Keys.ToArray()) StopSound(context);
        foreach (var action in _pending) action.Queue.Cancel();
        _pending.Clear();
        var playing = _playing.Values.ToArray();
        _playing.Clear();
        foreach (var voice in playing) StopVoice(voice.Host);
    }

    private void StopSound(string context)
    {
        if (!_sounds.Remove(context, out var sound)) return;
        sound.Completion.Complete();
        if (!GodotObject.IsInstanceValid(sound.Player)) return;
        sound.Player.Stop();
        sound.Player.QueueFree();
    }

    private bool PlayPending(Pending pending, Action completion)
    {
        try
        {
            var identity = SceneActorLookup.FindActor(pending.Actor);
            var host = pending.InPlayersHead && ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node)
                ? player : identity;
            if (host is null || !GodotObject.IsInstanceValid(host.Node) || !pending.InPlayersHead && !SceneActorLookup.Speakable(host))
            {
                StopSpeech(pending.Context, pending.Actor);
                return false;
            }
            var voice = NpcVoice.For(host.Node);
            var started = voice.Play(pending.Node, completion);
            if (started)
            {
                foreach (var pair in _playing.Where(pair => ReferenceEquals(pair.Value.Host, host.Node)).ToArray())
                    _playing.Remove(pair.Key);
                _playing[pending.Actor] = new Playing(pending.Context, host.Node, pending.RadioQuest);
            }
            GameUI.Current?.Hud.Subtitles.Post(pending.Node.Line, pending.Node.SpeakerName, pending.Node.SpeakingMs / 1000.0);
            return started;
        }
        catch (Exception error)
        {
            GD.PushError($"[Scene] line for {pending.Actor} failed: {error.Message}");
            return false;
        }
    }

    private static void StopVoice(Node host)
    {
        try
        {
            if (GodotObject.IsInstanceValid(host)) host.GetNodeOrNull<NpcVoice>(NpcVoice.NodeName)?.Stop();
        }
        catch (Exception error)
        {
            GD.PushError($"[Scene] stopping a voice failed: {error.Message}");
        }
    }
}
