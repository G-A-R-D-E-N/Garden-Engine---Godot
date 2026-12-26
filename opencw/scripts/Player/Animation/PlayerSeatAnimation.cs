using Godot;
using System;
using System.Collections.Generic;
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
    private NpcAnimationEvents? _events;
    private Action? _leave;
    private Action? _autoExit;
    private bool _treesOff;
    private CameraRig? _rig;
    private Func<AnimationGraphBridge?>? _bridge;
    private int _seatGeneration;

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(_playback is not null);
    }

    public override void _Ready() => SetProcess(_playback is not null);

    public override void _ExitTree()
    {
        SetProcess(false);
        _leave = null;
        _autoExit = null;
        DetachClipEvents();
        _playback = null;
        ResumePausedTrees();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _leave = null;
            _autoExit = null;
            DetachClipEvents();
            _playback = null;
            _treesOff = false;
            _paused.Clear();
        }
        base._Notification(what);
    }

    public static void Begin(Node3D player, CameraRig rig, Func<AnimationGraphBridge?> bridge, Node3D furniture, int slot, Action? onAutoExit = null)
    {
        if (!GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(furniture)) return;
        SeatAnimOf(player).StartSeatClip(player, rig, bridge, furniture, slot, skipEnter: false, onAutoExit);
    }

    public static void Reseat(Node3D player, CameraRig rig, Func<AnimationGraphBridge?> bridge, Node3D furniture, int slot, Action? onAutoExit = null)
    {
        if (!GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(furniture)) return;
        var self = SeatAnimOf(player);
        self._treesOff = false;
        self._paused.Clear();
        self.DetachClipEvents();
        self._playback = null;
        self.StartSeatClip(player, rig, bridge, furniture, slot, skipEnter: true, onAutoExit);
    }

    public static bool IsExitPending(Node3D player) =>
        GodotObject.IsInstanceValid(player) && player.GetNodeOrNull<PlayerSeatAnimation>(NodeName) is { } self
        && self._leave is not null && self.LivePlayback()?.State == FurnitureState.Exiting;

    public static FurnitureState StateOf(Node3D player) =>
        GodotObject.IsInstanceValid(player) && player.GetNodeOrNull<PlayerSeatAnimation>(NodeName) is { } self
        && self.LivePlayback() is { } playback ? playback.State : FurnitureState.None;

    public static bool TryExit(Node3D player, Action leave, bool quick = false) =>
        GodotObject.IsInstanceValid(player) && player.GetNodeOrNull<PlayerSeatAnimation>(NodeName) is { } self && self.HoldSeatPose(leave, quick);

    private static PlayerSeatAnimation SeatAnimOf(Node3D player)
    {
        if (player.GetNodeOrNull<PlayerSeatAnimation>(NodeName) is { } existing) return existing;
        var node = new PlayerSeatAnimation { Name = NodeName };
        player.AddChild(node);
        return node;
    }

    private FurniturePlayback? LivePlayback()
    {
        if (_playback is { } p && IsInstanceValid(p)) return p;
        ResumePausedTrees();
        _playback = null;
        _leave = null;
        SetProcess(false);
        return null;
    }

    private void ResumePausedTrees()
    {
        if (_treesOff)
        {
            if (_bridge?.Invoke() is { } bridge) bridge.Suspended = false;
            foreach (var tree in _paused)
                if (IsInstanceValid(tree)) tree.Active = true;
        }
        _treesOff = false;
        _paused.Clear();
    }

    private void AttachClipEvents(Node3D targetModel)
    {
        DetachClipEvents();
        _events = NpcAnimationEvents.Ensure(targetModel);
        _events.ClipEvent += OnSeatClipEvent;
    }

    private void DetachClipEvents()
    {
        if (_events is not null && IsInstanceValid(_events))
            _events.ClipEvent -= OnSeatClipEvent;
        _events = null;
    }

    private void OnSeatClipEvent(string eventName)
    {
        if (eventName is "ControlsDriven" or "AnimationDriven" or "AnimationDrivenAllowRotation")
            _bridge?.Invoke()?.ForwardMovementDriverEvent(eventName);
    }

    private void StartSeatClip(Node3D player, CameraRig rig, Func<AnimationGraphBridge?> bridge, Node3D furniture, int slot, bool skipEnter, Action? onAutoExit)
    {
        _rig = rig;
        _bridge = bridge;
        _autoExit = onAutoExit;
        if (player.GetNodeOrNull<Node3D>("Body/Model") is { } seated) ActorIdlePlayback.Stop(seated);
        LivePlayback()?.Reset();
        DetachClipEvents();
        _leave = null;
        _flow.Begin();
        SyncTrees();
        if (player.GetNodeOrNull<Node3D>("Body/Model") is not { } model || model.GetNodeOrNull<Skeleton3D>("Skeleton3D") is null) return;
        if (!player.HasMeta(BaseMeta) || !player.HasMeta(RefMeta)) return;
        string baseKey;
        string refKey;
        using (var baseMeta = player.GetMeta(BaseMeta))
            baseKey = baseMeta.AsString();
        using (var refMeta = player.GetMeta(RefMeta))
            refKey = refMeta.AsString();
        var identity = (baseKey, refKey);
        int generation = ++_seatGeneration;
        var targetModel = SelectFurnitureModel(player, rig, model);
        FurnitureClipSource.PrepareAsync(player, furniture, clips =>
        {
            if (clips is null || generation != _seatGeneration || !IsInstanceValid(this) || !IsInstanceValid(player) || !IsInstanceValid(targetModel))
                return;
            AttachClipEvents(targetModel);
            _playback = FurniturePlayback.Ensure(targetModel);
            _playback.Begin(clips, skipEnter);
            SetProcess(true);
            SyncTrees();
        }, identity, slot);
    }

    // Prefer the first-person arms rig when in 1P perspective and its skeleton can host clips; otherwise fall back to the 3P Body/Model rig.
    private static Node3D SelectFurnitureModel(Node3D player, CameraRig rig, Node3D thirdPersonModel)
    {
        if (IsInstanceValid(rig) && rig.Pov == CameraMode.FirstPerson
            && rig.Camera?.GetNodeOrNull<Node3D>("Arms") is { } arms
            && IsInstanceValid(arms)
            && arms.GetNodeOrNull<Skeleton3D>("Skeleton3D") is not null
            && arms.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName) is not null)
        {
            return arms;
        }
        return thirdPersonModel;
    }

    public void ResetSeat()
    {
        _seatGeneration++;
        _leave = null;
        _autoExit = null;
        DetachClipEvents();
        LivePlayback()?.Reset();
        SyncTrees();
        SetProcess(false);
    }

    private bool HoldSeatPose(Action leave, bool quick = false)
    {
        if (LivePlayback() is not { } playback)
        {
            _seatGeneration++;
            return false;
        }
        var held = _flow.Hold(playback.State, () =>
        {
            playback.RequestExit(quick);
            return playback.State;
        });
        if (held)
        {
            _leave = leave;
            SetProcess(true);
        }
        SyncTrees();
        return held;
    }

    public override void _Process(double delta)
    {
        if (LivePlayback() is not { } playback) return;
        var inFurniture = IsInstanceValid(_rig) && _rig!.Mode == CameraMode.Furniture;
        var tick = _flow.Tick(playback.State, inFurniture);
        if (tick == SeatTick.Abort && LivePlayback() is { } live) live.Reset();
        SyncTrees();
        if (playback.State == FurnitureState.None && _leave is null)
        {
            var autoExit = _autoExit;
            _autoExit = null;
            DetachClipEvents();
            SetProcess(false);
            autoExit?.Invoke();
            return;
        }
        if (tick != SeatTick.Complete) return;
        var leave = _leave;
        _leave = null;
        _autoExit = null;
        DetachClipEvents();
        SetProcess(false);
        leave?.Invoke();
    }

    // Invariant: the trees, the behaviour advance and the animator facing are off exactly while a seat clip plays, and only trees that were active come back.
    private void SyncTrees()
    {
        if (LivePlayback() is not { } playback) return;
        var playing = playback.State != FurnitureState.None;
        if (playing == _treesOff) return;
        if (!playback.IsInsideTree() || playback.GetParent() is not { } model || !IsInstanceValid(model))
        {
            if (!playing)
            {
                _treesOff = false;
                if (_bridge?.Invoke() is { } b) b.Suspended = false;
                foreach (var tree in _paused)
                    if (IsInstanceValid(tree)) tree.Active = true;
                _paused.Clear();
            }
            return;
        }
        _treesOff = playing;
        if (_bridge?.Invoke() is { } bridge) bridge.Suspended = playing;
        if (model.GetNodeOrNull<PlayerAnimator>("Animator") is { } animator) animator.Seated = playing;
        if (playing)
        {
            PauseActiveAnimationTrees(model, _paused);
            return;
        }
        foreach (var tree in _paused)
            if (IsInstanceValid(tree)) tree.Active = true;
        _paused.Clear();
    }

    private static void PauseActiveAnimationTrees(Node root, List<AnimationTree> paused)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is AnimationTree { Active: true } tree)
            {
                tree.Active = false;
                paused.Add(tree);
            }
            PauseActiveAnimationTrees(child, paused);
        }
    }
}
