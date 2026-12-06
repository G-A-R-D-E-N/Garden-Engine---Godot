using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

public partial class PlayerSeatAnimation : Node
{
    public const string NodeName = "SeatAnimation";
    private const string BaseMeta = "fo4_base_form_key";
    private const string RefMeta = "fo4_form_key";

    private readonly PlayerSeatFlow _flow = new();
    private readonly List<AnimationTree> _paused = new();
    private FurniturePlayback? _playback;
    private Action? _leave;
    private bool _treesOff;
    private CameraRig? _rig;
    private Func<AnimationGraphBridge?>? _bridge;

    // Requires: main thread, before the player is moved to the seat, because the clip side is picked from the player's current position.
    public static void Begin(Node3D player, CameraRig rig, Func<AnimationGraphBridge?> bridge, Node3D furniture, int slot) => Of(player).Start(player, rig, bridge, furniture, slot);

    // Requires: main thread; returns true while the exit clip holds the leave, and leave runs once the clip ends.
    public static bool TryExit(Node3D player, Action leave) =>
        player.GetNodeOrNull<PlayerSeatAnimation>(NodeName) is { } self && self.Hold(leave);

    private static PlayerSeatAnimation Of(Node3D player)
    {
        if (player.GetNodeOrNull<PlayerSeatAnimation>(NodeName) is { } existing) return existing;
        var node = new PlayerSeatAnimation { Name = NodeName };
        player.AddChild(node);
        return node;
    }

    private void Start(Node3D player, CameraRig rig, Func<AnimationGraphBridge?> bridge, Node3D furniture, int slot)
    {
        _rig = rig;
        _bridge = bridge;
        if (player.GetNodeOrNull<Node3D>("Body/Model") is { } seated) ActorIdlePlayback.Stop(seated);
        _playback?.Reset();
        _leave = null;
        _flow.Begin();
        SyncTrees();
        if (player.GetNodeOrNull<Node3D>("Body/Model") is not { } model || model.GetNodeOrNull<Skeleton3D>("Skeleton3D") is null) return;
        if (!player.HasMeta(BaseMeta) || !player.HasMeta(RefMeta)) return;
        var identity = (player.GetMeta(BaseMeta).AsString(), player.GetMeta(RefMeta).AsString());
        if (FurnitureClipSource.Prepare(player, furniture, identity, slot) is not { } clips) return;
        NpcAnimationEvents.Ensure(model);
        _playback = FurniturePlayback.Ensure(model);
        _playback.Begin(clips);
        SyncTrees();
    }

    public void ResetSeat()
    {
        _leave = null;
        _playback?.Reset();
        SyncTrees();
    }

    private bool Hold(Action leave)
    {
        if (_playback is not { } playback) return false;
        var held = _flow.Hold(playback.State, () =>
        {
            playback.RequestExit(false);
            return playback.State;
        });
        if (held) _leave = leave;
        SyncTrees();
        return held;
    }

    public override void _Process(double delta)
    {
        if (_playback is not { } playback) return;
        var seated = _rig?.Mode == CameraMode.Furniture;
        var tick = _flow.Tick(playback.State, seated);
        if (tick == SeatTick.Abort) playback.Reset();
        SyncTrees();
        if (tick != SeatTick.Complete) return;
        var leave = _leave;
        _leave = null;
        leave?.Invoke();
    }

    // Invariant: the trees, the behaviour advance and the animator facing are off exactly while a seat clip plays, and only trees that were active come back.
    private void SyncTrees()
    {
        if (_playback is not { } playback) return;
        var playing = playback.State != FurnitureState.None;
        if (playing == _treesOff) return;
        _treesOff = playing;
        var model = playback.GetParent();
        if (_bridge?.Invoke() is { } bridge) bridge.Suspended = playing;
        if (model.GetNodeOrNull<PlayerAnimator>("Animator") is { } animator) animator.Seated = playing;
        if (playing)
        {
            foreach (var tree in model.FindChildren("*", "AnimationTree", true, false).Cast<AnimationTree>().Where(tree => tree.Active))
            {
                tree.Active = false;
                _paused.Add(tree);
            }
            return;
        }
        foreach (var tree in _paused)
            if (IsInstanceValid(tree)) tree.Active = true;
        _paused.Clear();
    }
}
