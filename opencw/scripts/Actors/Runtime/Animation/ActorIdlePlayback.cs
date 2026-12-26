using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Idles;

namespace OpenCommonwealth;

internal interface IIdlePausable
{
    void SetIdlePaused(bool paused);
}

public interface IIdleSuspendable
{
    bool IdleSuspended { get; set; }
}

public interface IIdleBridgeSource
{
    IIdleSuspendable? IdleBridge { get; }
}

public partial class ActorIdlePlayback : Node
{
    public const string NodeName = "ActorIdlePlayback";
    public const string PlayerName = "ActorIdlePlayer";
    private const string IdlePlayerName = "IdlePlayer";
    internal const string FurnitureNodeName = "FurniturePlayback";

    private readonly List<AnimationTree> _paused = new();
    private AnimationPlayer _player = null!;
    private AnimationLibrary _library = null!;
    private AnimationPlayer? _pausedIdle;
    private Func<bool> _charGenActive = static () => false;
    private bool _runsWhilePaused;
    private bool _bridgeWasSuspended;
    private bool _animatorWasSuspended;
    private Action? _finished;
    internal static readonly IdleTurns Turns = new();

    public bool Active { get; private set; }

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(Active);
    }

    public override void _ExitTree()
    {
        if (Active) Finish();
        else
        {
            SetProcess(false);
            _runsWhilePaused = false;
            _paused.Clear();
            _pausedIdle = null;
        }
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _paused.Clear();
            _pausedIdle = null;
        }
        base._Notification(what);
    }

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

    public static void Play(Node3D model, string entry, Animation clip, Func<bool> charGenActive, Action? finished = null)
    {
        if (!GodotObject.IsInstanceValid(model) || clip is null) return;
        NpcAnimationEvents.Ensure(model);
        var playback = Ensure(model);
        if (!GodotObject.IsInstanceValid(playback._player) || !GodotObject.IsInstanceValid(playback._library)) return;
        var name = "idle_" + entry.Replace('/', '_');
        if (!playback._library.HasAnimation(name))
            playback._library.AddAnimation(name, NpcAnimationEvents.Wire(clip, Animation.LoopModeEnum.None));
        playback.Suspend(model);
        playback._charGenActive = charGenActive;
        playback.SyncPausedProcessing(charGenActive());
        playback._player.Stop();
        playback._player.Play(name);
        playback._finished = finished;
        Turns.Advance(model.GetInstanceId());
    }

    public static void Stop(Node3D model)
    {
        if (!GodotObject.IsInstanceValid(model)) return;
        Turns.Advance(model.GetInstanceId());
        if (model.GetNodeOrNull<ActorIdlePlayback>(NodeName) is { } playback) playback.Finish();
    }

    public override void _Process(double delta)
    {
        if (!Active)
        {
            SetProcess(false);
            return;
        }
        if (!IsInstanceValid(_player))
        {
            Finish();
            return;
        }
        SyncPausedProcessing(_charGenActive());
        if (_player.IsPlaying()) return;
        var finished = _finished;
        Finish(completedCleanly: true);
        finished?.Invoke();
    }

    private void SyncPausedProcessing(bool charGen)
    {
        if (charGen == _runsWhilePaused) return;
        _runsWhilePaused = charGen;
        var mode = charGen ? ProcessModeEnum.Always : ProcessModeEnum.Inherit;
        if (IsInstanceValid(_player)) _player.ProcessMode = mode;
        var parent = GetParent();
        if (IsInstanceValid(parent) && parent.GetNodeOrNull<Skeleton3D>("Skeleton3D") is { } skeleton)
            skeleton.ProcessMode = mode;
    }

    private void Suspend(Node3D model)
    {
        if (Active) return;
        Active = true;
        SetProcess(true);
        if (Bridge(model) is { } bridge)
        {
            _bridgeWasSuspended = bridge.IdleSuspended;
            bridge.IdleSuspended = true;
        }
        if (Animator(model) is { } animator)
        {
            _animatorWasSuspended = animator.IdleSuspended;
            animator.IdleSuspended = true;
        }
        PauseLocomotion(model);
        (model.GetNodeOrNull<Node>(FurnitureNodeName) as IIdlePausable)?.SetIdlePaused(true);
    }

    // Invariant: animation nodes rebuilt during a scripted idle start playing, so they are paused again here.
    internal void HoldRebuilt()
    {
        if (Active && GetParentOrNull<Node3D>() is { } model) PauseLocomotion(model);
    }

    private void PauseLocomotion(Node3D model)
    {
        PauseActiveTreesRecursive(model);
        if (model.GetNodeOrNull<AnimationPlayer>(IdlePlayerName) is { } idle && idle.IsPlaying())
        {
            idle.Pause();
            _pausedIdle = idle;
        }
    }

    private void PauseActiveTreesRecursive(Node node)
    {
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = node.GetChild(i);
            if (!IsInstanceValid(child)) continue;
            if (child is AnimationTree tree && tree.Active)
            {
                tree.Active = false;
                _paused.Add(tree);
            }
            PauseActiveTreesRecursive(child);
        }
    }

    private void Finish(bool completedCleanly = false)
    {
        if (!Active) return;
        Active = false;
        _finished = null;
        SetProcess(false);
        if (IsInstanceValid(_player)) _player.Stop();
        SyncPausedProcessing(false);
        var model = GetParentOrNull<Node3D>();
        if (model is null || !IsInstanceValid(model) || model.IsQueuedForDeletion() || !NpcPuppetMeta.IsAlive(model))
        {
            _paused.Clear();
            _pausedIdle = null;
            return;
        }
        if (Bridge(model) is { } bridge) bridge.IdleSuspended = _bridgeWasSuspended;
        if (Animator(model) is { } animator) animator.IdleSuspended = _animatorWasSuspended;
        foreach (var tree in _paused)
            if (IsInstanceValid(tree)) tree.Active = true;
        _paused.Clear();
        if (_pausedIdle is { } idle && IsInstanceValid(idle)) idle.Play(NpcIdle.ClipName);
        _pausedIdle = null;
        (model.GetNodeOrNull<Node>(FurnitureNodeName) as IIdlePausable)?.SetIdlePaused(false);
        if (completedCleanly) NpcAnimationEvents.Ensure(model).Raise("IdleStop");
    }

    private static IIdleSuspendable? Bridge(Node3D model) => (model.GetParent()?.GetParent() as IIdleBridgeSource)?.IdleBridge;

    private static IIdleSuspendable? Animator(Node3D model) => model.GetNodeOrNull<Node>("Animator") as IIdleSuspendable;
}
