using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceAnimationHost(AttackTiming attackTiming)
{
    private readonly ReferencePoseSink _poseSink = new(new NifAnimationClipSource());
    private TelevisionScreenSink? _tvSink;
    private ReferenceAnimations? _animationPlayback;
    private AnimationEventRouter? _animationEvents;

    internal ReferenceAnimations AnimationPlayback => _animationPlayback ??= CreatePlayback();

    private ReferenceAnimations CreatePlayback()
    {
        var playback = new ReferenceAnimations(
            new TelevisionAnimationClipSource(_poseSink.Clips),
            _tvSink ??= new TelevisionScreenSink(_poseSink));
        playback.Raised += PlayReferenceSound;
        playback.Warn = message => GD.PushWarning($"[Animation] {message}");
        return playback;
    }

    private static void PlayReferenceSound(ReferenceAnimationEvent raised)
    {
        if (AnimationEventNames.Classify(raised.Text, out var sound) != AnimationEventKind.SoundPlay
            || ResolveSoundNode(raised.RefKey) is not null || NifAnimationClipSource.NodeOf(raised.RefKey) is not { } node) return;
        var part = AnimationEventNames.SoundNode(raised.Text);
        var at = part is null ? null : node.FindChild(part, true, false) as Node3D;
        if (part is not null && at is null && MissingSoundNodes.Add(part))
            GD.PushWarning($"[Audio] sound node {part} not found under {raised.RefKey}; playing {sound} from the reference");
        ActorSounds.PlayEditorId(at ?? node, sound);
    }

    private static readonly System.Collections.Generic.HashSet<string> MissingSoundNodes = new(StringComparer.OrdinalIgnoreCase);

    internal AnimationEventRouter AnimationEvents =>
        _animationEvents ??= CreateAnimationEvents(AnimationPlayback, attackTiming);

    internal void Tick(IScriptHost host, double delta) =>
        AnimationPlayback.Deliver(host, delta);

    internal void ClearPoseSink()
    {
        _tvSink?.Clear();
        _poseSink.Clear();
    }

    private static AnimationEventRouter CreateAnimationEvents(ReferenceAnimations playback, AttackTiming timing)
    {
        var router = new AnimationEventRouter(message => GD.PushWarning($"[Anim] {message}"));
        router.Add(new PapyrusAnimationConsumer(playback, message => GD.PrintErr($"[NpcSpawn] {message}")));
        router.Add(timing);
        router.Add(new AnimationSounds(ResolveSoundNode));
        return router;
    }

    private static Node3D? ResolveSoundNode(string refKey) =>
        string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase)
            ? ActorRegistry.Player?.Node
            : ActorRegistry.Find(refKey)?.Node;
}

internal sealed class PapyrusReferenceClock
{
    private double? _lastGameHours;

    internal void Reset() =>
        _lastGameHours = EnvironmentController.Active?.Clock.TotalHours;

    internal void Mark(double hours) =>
        _lastGameHours ??= hours;

    internal void Clear() =>
        _lastGameHours = null;

    internal double? Capture() => _lastGameHours;

    internal void Restore(double? hours) => _lastGameHours = hours;

    internal double? ElapsedHours()
    {
        if (EnvironmentController.Active?.Clock is not { } clock)
        {
            _lastGameHours = null;
            return null;
        }
        var now = clock.TotalHours;
        var hours = _lastGameHours is { } last ? Math.Max(0, now - last) : 0;
        _lastGameHours = now;
        return hours;
    }
}
