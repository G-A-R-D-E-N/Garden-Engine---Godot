using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth;

public partial class ActorIdlePlayback : Node
{
    public const string NodeName = "ActorIdlePlayback";
    public const string PlayerName = "ActorIdlePlayer";
    private const string IdlePlayerName = "IdlePlayer";

    private readonly List<AnimationTree> _paused = new();
    private AnimationPlayer _player = null!;
    private AnimationLibrary _library = null!;
    private AnimationPlayer? _pausedIdle;
    private Func<bool> _charGenActive = static () => false;
    private bool _runsWhilePaused;
    private bool _bridgeWasSuspended;
    private bool _animatorWasSeated;

    public bool Active { get; private set; }

    private static ActorIdlePlayback Ensure(Node3D model)
    {
        if (model.GetNodeOrNull<ActorIdlePlayback>(NodeName) is { } existing) return existing;
        var node = new ActorIdlePlayback { Name = NodeName, ProcessMode = ProcessModeEnum.Always };
        node._library = new AnimationLibrary();
        node._player = new AnimationPlayer { Name = PlayerName };
        node._player.AddAnimationLibrary("", node._library);
        model.AddChild(node);
        model.AddChild(node._player);
        return node;
    }

    public static void Play(Node3D model, string entry, Animation clip, Func<bool> charGenActive)
    {
        NpcAnimationEvents.Ensure(model);
        var playback = Ensure(model);
        var name = "idle_" + entry.Replace('/', '_');
        if (!playback._library.HasAnimation(name))
        {
            clip = (Animation)NpcAnimationEvents.Wire(clip).Duplicate();
            clip.LoopMode = Animation.LoopModeEnum.None;
            playback._library.AddAnimation(name, clip);
        }
        playback.Suspend(model);
        playback._charGenActive = charGenActive;
        playback.SyncPausedProcessing(charGenActive());
        playback._player.Stop();
        playback._player.Play(name);
    }

    public static void Stop(Node3D model)
    {
        if (model.GetNodeOrNull<ActorIdlePlayback>(NodeName) is { } playback) playback.Finish();
    }

    public override void _Process(double delta)
    {
        if (!Active) return;
        SyncPausedProcessing(_charGenActive());
        if (!_player.IsPlaying()) Finish();
    }

    private void SyncPausedProcessing(bool charGen)
    {
        if (charGen == _runsWhilePaused) return;
        _runsWhilePaused = charGen;
        var mode = charGen ? ProcessModeEnum.Always : ProcessModeEnum.Inherit;
        _player.ProcessMode = mode;
        if (GetParent().GetNodeOrNull<Skeleton3D>("Skeleton3D") is { } skeleton) skeleton.ProcessMode = mode;
    }

    private void Suspend(Node3D model)
    {
        if (Active) return;
        Active = true;
        if (Controller(model) is { AnimationBridge: { } bridge })
        {
            _bridgeWasSuspended = bridge.Suspended;
            bridge.Suspended = true;
        }
        if (model.GetNodeOrNull<PlayerAnimator>("Animator") is { } animator)
        {
            _animatorWasSeated = animator.Seated;
            animator.Seated = true;
        }
        foreach (var tree in model.FindChildren("*", "AnimationTree", true, false).Cast<AnimationTree>().Where(tree => tree.Active))
        {
            tree.Active = false;
            _paused.Add(tree);
        }
        if (model.GetNodeOrNull<AnimationPlayer>(IdlePlayerName) is { } idle && idle.IsPlaying())
        {
            idle.Pause();
            _pausedIdle = idle;
        }
    }

    private void Finish()
    {
        if (!Active) return;
        Active = false;
        _player.Stop();
        SyncPausedProcessing(false);
        var model = GetParent<Node3D>();
        if (!NpcPuppetMeta.IsAlive(model))
        {
            _paused.Clear();
            _pausedIdle = null;
            return;
        }
        if (Controller(model) is { AnimationBridge: { } bridge }) bridge.Suspended = _bridgeWasSuspended;
        if (model.GetNodeOrNull<PlayerAnimator>("Animator") is { } animator) animator.Seated = _animatorWasSeated;
        foreach (var tree in _paused)
            if (IsInstanceValid(tree)) tree.Active = true;
        _paused.Clear();
        if (_pausedIdle is { } idle && IsInstanceValid(idle)) idle.Play(NpcIdle.ClipName);
        _pausedIdle = null;
    }

    private static PlayerController? Controller(Node3D model) => model.GetParent()?.GetParent() as PlayerController;
}
