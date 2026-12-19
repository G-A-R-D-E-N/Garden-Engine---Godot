using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Dialogs;

namespace OpenCommonwealth;

internal delegate int SceneSoundPlayback(string sound, string? source, out AudioStreamPlayer? player);

internal sealed class SceneSpeechPlayer
{
    private sealed record PendingSpeech(string Context, string Actor, DialogueNode Node, bool InPlayersHead = false, string? RadioQuest = null);
    private sealed record ActionQueue(string Context, string Actor, string? RadioQuest, SpeechQueue<PendingSpeech> Queue, Action? Finished);
    private sealed record PlayingSpeech(string Context, Node Host, string? RadioQuest);

    private readonly SceneSoundPlayback _playSound;
    private readonly Dictionary<string, (AudioStreamPlayer Player, SpeechCompletion Completion, Action OnExited)> _sounds = new();
    private readonly List<ActionQueue> _pending = new();
    private readonly List<ActionQueue> _tickScratch = new();
    private readonly List<string> _keyScratch = new();
    private readonly List<PlayingSpeech> _playingScratch = new();
    private readonly Dictionary<string, PlayingSpeech> _playing = new();
    private static readonly ConcurrentDictionary<string, byte> ActiveSpeakers = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsActorTalking(string actorKey) =>
        !string.IsNullOrWhiteSpace(actorKey) && ActiveSpeakers.ContainsKey(actorKey.Trim());

    internal static int ActiveSpeechCount { get; private set; }
    internal static int SpokenCount { get; private set; }
    internal static string? LastSpeaker { get; private set; }
    internal static string? LastSpeakerName { get; private set; }
    internal static string? LastLine { get; private set; }
    internal static string? LastInfo { get; private set; }
    internal static string? LastContext { get; private set; }

    public SceneSpeechPlayer(SceneSoundPlayback playSound)
    {
        _playSound = playSound;
    }

    public SpeechResult PlaySound(string context, string sound)
    {
        StopSound(context);
        if (_playSound(sound, null, out var player) == 0 || player is null || !GodotObject.IsInstanceValid(player))
            return new(SpeechStatus.MissingAudio, 0, $"sound {sound} could not play");
        var completion = new SpeechCompletion();
        Action onExited = null!;
        onExited = () =>
        {
            if (GodotObject.IsInstanceValid(player))
                player.TreeExited -= onExited;
            if (_sounds.TryGetValue(context, out var current) && current.Player == player)
                _sounds.Remove(context);
            completion.Complete();
        };
        _sounds[context] = (player, completion, onExited);
        player.TreeExited += onExited;
        return new(SpeechStatus.Spoken, 0, $"sound {sound} started", completion);
    }

    public SpeechResult Enqueue(
        string context,
        string actorKey,
        ActorIdentity identity,
        SelectedSceneLine line,
        bool inPlayersHead = false,
        string? radioQuest = null,
        Action? finished = null)
    {
        bool identityValid = GodotObject.IsInstanceValid(identity.Node);
        var voiceNode = inPlayersHead && (!identityValid || !identity.Node.IsInsideTree() || identity.Kind != ActorKind.Player) && ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node)
            ? player.Node
            : identity.Node;
        bool isPlayer = radioQuest is null && identity.Kind == ActorKind.Player && !line.Recorded;
        return EnqueueCore(context, actorKey, voiceNode, isPlayer, line, inPlayersHead, radioQuest, finished);
    }

    public SpeechResult EnqueueOnNode(
        string context,
        string actorKey,
        Node3D hostNode,
        SelectedSceneLine line,
        bool inPlayersHead = false,
        string? radioQuest = null,
        Action? finished = null) =>
        EnqueueCore(context, actorKey, hostNode, false, line, inPlayersHead, radioQuest, finished);

    private SpeechResult EnqueueCore(
        string context,
        string actorKey,
        Node3D voiceNode,
        bool isPlayer,
        SelectedSceneLine line,
        bool inPlayersHead,
        string? radioQuest,
        Action? finished)
    {
        if (!GodotObject.IsInstanceValid(voiceNode))
            return new SpeechResult(SpeechStatus.ActorAbsent, 0, "voice host is no longer valid");
        var voice = NpcVoice.For(voiceNode);
        double at = 0;
        int missing = 0;
        var queue = new SpeechQueue<PendingSpeech>();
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
            queue.Enqueue(new PendingSpeech(context, actorKey, voiced, inPlayersHead, radioQuest), voiced.SpeakingMs / 1000.0);
            at += voiced.SpeakingMs / 1000.0;
        }
        _pending.Add(new ActionQueue(context, actorKey, radioQuest, queue, finished));
        var detail = $"info={line.Data.Key} responses={line.Spoken.Count} missingAudio={missing}";
        return new SpeechResult(missing == 0 ? SpeechStatus.Spoken : SpeechStatus.MissingAudio, at, detail, queue.Completion);
    }

    public void Tick(double delta)
    {
        if (_pending.Count == 0)
        {
            ActiveSpeechCount = _playing.Count;
            return;
        }
        _tickScratch.Clear();
        _tickScratch.AddRange(_pending);
        try
        {
            for (int i = 0; i < _tickScratch.Count; i++)
            {
                var action = _tickScratch[i];
                if (action.RadioQuest is { } quest && RadioBroadcaster.Shared.Route(quest) != RadioRoute.Broadcast)
                {
                    StopSpeech(action.Context, action.Actor);
                    continue;
                }
                action.Queue.Tick(delta, PlayPending);
                if (!action.Queue.Completion.Completed) continue;
                if (!_pending.Remove(action)) continue;
                if (_playing.TryGetValue(action.Actor, out var playing) && playing.Context == action.Context)
                {
                    _playing.Remove(action.Actor);
                    ActiveSpeakers.TryRemove(action.Actor, out _);
                }
                try
                {
                    action.Finished?.Invoke();
                }
                catch (Exception error)
                {
                    GD.PushError($"[Scene] end of line for {action.Actor} failed: {error.Message}");
                }
            }
        }
        finally
        {
            _tickScratch.Clear();
        }
        ActiveSpeechCount = _playing.Count;
    }

    public void StopSpeech(string context, string actor)
    {
        StopSound(context);
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var action = _pending[i];
            if (action.Actor != actor || action.Context != context) continue;
            _pending.RemoveAt(i);
            action.Queue.Cancel();
        }
        if (!_playing.TryGetValue(actor, out var playing) || playing.Context != context) return;
        _playing.Remove(actor);
        ActiveSpeakers.TryRemove(actor, out _);
        ActiveSpeechCount = _playing.Count;
        StopVoice(playing.Host);
    }

    public void ClearAll()
    {
        if (_sounds.Count > 0)
        {
            _keyScratch.Clear();
            foreach (var context in _sounds.Keys) _keyScratch.Add(context);
            for (int i = 0; i < _keyScratch.Count; i++) StopSound(_keyScratch[i]);
            _keyScratch.Clear();
        }
        for (int i = 0; i < _pending.Count; i++) _pending[i].Queue.Cancel();
        _pending.Clear();
        _playingScratch.Clear();
        foreach (var voice in _playing.Values) _playingScratch.Add(voice);
        _playing.Clear();
        ActiveSpeakers.Clear();
        ActiveSpeechCount = 0;
        for (int i = 0; i < _playingScratch.Count; i++) StopVoice(_playingScratch[i].Host);
        _playingScratch.Clear();
    }

    private void StopSound(string context)
    {
        if (!_sounds.Remove(context, out var sound)) return;
        sound.Completion.Complete();
        if (!GodotObject.IsInstanceValid(sound.Player)) return;
        sound.Player.TreeExited -= sound.OnExited;
        sound.Player.Stop();
        sound.Player.QueueFree();
    }

    private bool PlayPending(PendingSpeech pending, Action completion)
    {
        try
        {
            if (SpeechHost(pending) is not { } hostNode)
            {
                StopSpeech(pending.Context, pending.Actor);
                return false;
            }
            var voice = NpcVoice.For(hostNode);
            var started = voice.Play(pending.Node, completion, pending.RadioQuest is not null);
            if (started)
            {
                _keyScratch.Clear();
                foreach (var pair in _playing)
                    if (ReferenceEquals(pair.Value.Host, hostNode)) _keyScratch.Add(pair.Key);
                for (int i = 0; i < _keyScratch.Count; i++)
                {
                    var key = _keyScratch[i];
                    _playing.Remove(key);
                    ActiveSpeakers.TryRemove(key, out _);
                }
                _keyScratch.Clear();
                _playing[pending.Actor] = new PlayingSpeech(pending.Context, hostNode, pending.RadioQuest);
                ActiveSpeakers[pending.Actor] = 1;
                ActiveSpeechCount = _playing.Count;
                SpokenCount++;
                LastSpeaker = pending.Actor;
                LastSpeakerName = pending.Node.SpeakerName;
                LastLine = pending.Node.Line;
                LastInfo = pending.Node.Voice?.Info.ToString();
                LastContext = pending.Context;
            }
            if (pending.RadioQuest is null && GameUI.Current is { } ui && GodotObject.IsInstanceValid(ui))
                ui.Hud.Subtitles.Post(pending.Node.Line, pending.Node.SpeakerName, pending.Node.SpeakingMs / 1000.0, conversation: true);
            return started;
        }
        catch (Exception error)
        {
            GD.PushError($"[Scene] line for {pending.Actor} failed: {error.Message}");
            return false;
        }
    }

    private static Node3D? SpeechHost(PendingSpeech pending)
    {
        if (pending.InPlayersHead && ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node)) return player.Node;
        if (SceneActorLookup.FindActor(pending.Actor) is { } identity && GodotObject.IsInstanceValid(identity.Node) && (pending.InPlayersHead || SceneActorLookup.Speakable(identity)))
            return identity.Node;
        return ReferenceEnable.Find(pending.Actor) is { } refNode && GodotObject.IsInstanceValid(refNode) && refNode.IsInsideTree() && ActorEnableState.IsEnabled(pending.Actor) != false
            ? refNode
            : null;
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
