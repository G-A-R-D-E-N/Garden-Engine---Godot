using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public partial class FurniturePlayback : Node, IIdlePausable
{
    public const string NodeName = ActorIdlePlayback.FurnitureNodeName;
    public const string PlayerName = "FurniturePlayer";
    private const string IdlePlayerName = "IdlePlayer";

    private readonly FurnitureSequence _sequence = new();
    private AnimationPlayer _player = null!;
    private AnimationLibrary _library = null!;
    private bool _active;
    private bool _pausedForIdle;
    private bool _exiting;
    private Action? _posed;

    public FurnitureState State => _sequence.State;

    public override void _EnterTree() => _exiting = false;

    public override void _ExitTree()
    {
        _exiting = true;
        _pausedForIdle = false;
        _active = false;
        if (_sequence.State != FurnitureState.None)
        {
            _sequence.RequestExit(true);
            _sequence.Finished();
        }
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        if (IsInstanceValid(_player)) _player.AnimationFinished -= OnFinished;
        _posed = null;
    }

    private bool IsDisposedOrExiting() => !IsInstanceValid(this) || _exiting || IsQueuedForDeletion();

    // Invariant: the player is a direct child of the puppet, because clip track paths resolve from the player's parent.
    public static FurniturePlayback Ensure(Node3D puppet)
    {
        if (puppet.GetNodeOrNull<FurniturePlayback>(NodeName) is { } existing) return existing;
        var node = new FurniturePlayback { Name = NodeName };
        node._library = new AnimationLibrary();
        node._player = new AnimationPlayer { Name = PlayerName };
        node._player.AddAnimationLibrary("", node._library);
        node._player.AnimationFinished += node.OnFinished;
        puppet.AddChild(node);
        puppet.AddChild(node._player);
        return node;
    }

    public bool Begin(FurnitureClips clips, bool skipEnter = false)
    {
        if (IsDisposedOrExiting() || GetParentOrNull<Node3D>() is not { } puppet || !IsInstanceValid(puppet)) return false;
        if (_sequence.State != FurnitureState.None || !AllClipsLoadable(clips)) return false;
        _pausedForIdle = false;
        _posed = null;
        if (clips.Sync is { } sync && NpcIdle.LoadClip(sync) is null) clips = clips with { Sync = null };
        NpcAnimationEvents.Ensure(puppet);
        ActorIdlePlayback.Stop(puppet);
        _sequence.Begin(clips, skipEnter);
        Show();
        return _sequence.State != FurnitureState.None;
    }

    // Invariant: the callback runs once, when the actor is first posed.
    public void WhenPosed(Action posed)
    {
        _posed = posed;
        RaisePosed();
    }

    public void PlaySync()
    {
        if (!IsDisposedOrExiting() && _sequence.StartSync()) Show();
    }

    private void RaisePosed()
    {
        if (_sequence.State != FurnitureState.Posed || _posed is not { } posed) return;
        _posed = null;
        posed();
    }

    public void RequestExit(bool quick)
    {
        _pausedForIdle = false;
        _sequence.RequestExit(quick);
        if (IsDisposedOrExiting())
        {
            _active = false;
            _sequence.Finished();
            return;
        }
        if (GetParentOrNull<Node3D>() is { } puppet && IsInstanceValid(puppet)) ActorIdlePlayback.Stop(puppet);
        Show();
    }

    public void Reset()
    {
        _pausedForIdle = false;
        if (_sequence.State == FurnitureState.None) return;
        if (IsDisposedOrExiting())
        {
            _active = false;
            _sequence.RequestExit(true);
            _sequence.Finished();
            return;
        }
        if (GetParentOrNull<Node3D>() is { } puppet && IsInstanceValid(puppet)) ActorIdlePlayback.Stop(puppet);
        _sequence.RequestExit(true);
        _sequence.Finished();
        if (IsInsideTree()) Show();
    }

    public void SetIdlePaused(bool paused)
    {
        if (IsDisposedOrExiting() || !IsInstanceValid(_player))
        {
            _pausedForIdle = false;
            return;
        }
        if (paused)
        {
            if (_sequence.State == FurnitureState.None || !_player.IsPlaying()) return;
            _pausedForIdle = true;
            _player.Pause();
            return;
        }
        if (!_pausedForIdle) return;
        _pausedForIdle = false;
        if (_sequence.State == FurnitureState.None || _sequence.Current is not { } entry) return;
        var name = ClipName(entry);
        if (_player.AssignedAnimation == name) _player.Play();
        else Show();
    }

    private void OnFinished(StringName name)
    {
        if (IsDisposedOrExiting()) return;
        if (_sequence.Current is not { } entry || name != ClipName(entry)) return;
        _sequence.Finished();
        Show();
        RaisePosed();
    }

    private void Show()
    {
        if (IsDisposedOrExiting() || !IsInstanceValid(_player) || !IsInstanceValid(_library))
        {
            _active = false;
            _pausedForIdle = false;
            return;
        }
        Sync();
        if (_sequence.Current is not { } entry || NpcIdle.LoadClip(entry) is not { } clip)
        {
            _player.Stop();
            if (_sequence.State is FurnitureState.Entering or FurnitureState.Exiting)
            {
                _sequence.Finished();
                Show();
            }
            return;
        }
        string name = ClipName(entry);
        if (!_library.HasAnimation(name))
        {
            var loopMode = _sequence.Loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            _library.AddAnimation(name, NpcAnimationEvents.Wire(clip, loopMode));
        }
        _player.Play(name);
    }

    // Requires: the animation name has no '/', since AnimationPlayer reads it as library/animation.
    private static string ClipName(string entry) => "furniture_" + entry.Replace('/', '_');

    private static bool AllClipsLoadable(FurnitureClips clips)
    {
        foreach (var entry in clips.Entries())
            if (NpcIdle.LoadClip(entry.Entry) is null) return false;
        return true;
    }

    // Invariant: the locomotion tree and the idle player are switched only on a state transition, so a repeated call does not restart the idle clip.
    private void Sync()
    {
        bool active = _sequence.State != FurnitureState.None;
        if (active == _active) return;
        var puppet = GetParentOrNull<Node3D>();
        if (puppet is null || !IsInstanceValid(puppet) || !NpcPuppetMeta.IsAlive(puppet)) return;
        _active = active;
        Switch(puppet, active);
    }

    // Invariant: animation nodes rebuilt during furniture use start playing, so they are switched off again here.
    internal void HoldRebuilt()
    {
        if (_active && GetParentOrNull<Node3D>() is { } puppet) Switch(puppet, active: true);
    }

    private static void Switch(Node3D puppet, bool active)
    {
        if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion && IsInstanceValid(locomotion.Tree)) locomotion.Tree.Active = !active;
        if (puppet.GetNodeOrNull<AnimationPlayer>(IdlePlayerName) is { } idle && IsInstanceValid(idle))
        {
            if (active) idle.Pause();
            else if (idle.HasAnimation(NpcIdle.ClipName)) idle.Play(NpcIdle.ClipName);
        }
    }
}
