using System;
using Godot;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public partial class AnimationGraphBridge : Node
{
    public const double FallbackRetrySeconds = 5.0;

    private PlayerAnimationView _view = null!;
    private CharacterBody3D _body = null!;
    private readonly Action _jump;
    private readonly Action _land;
    private readonly Action _attack;
    private readonly Action<PlayerWeaponAnimEvent> _weaponAnim;
    private Node3D _model = null!;
    private string _clipDir = "";
    private bool _falling;
    private PlayerAnimator? _fallback;
    private double _retry;
    private readonly UnloadableClipStamps _badIdle = new();
    private string IdlePath => AssetCachePaths.OnDisk(_clipDir + PlayerFallbackClips.Required + ".res");
    public BehaviourRuntime? Runtime { get; private set; }
    public bool IsUsingBehavior => Runtime != null;
    public bool Suspended { get; set; }
    public string FallbackReason { get; private set; } = "No converted behavior tree";
    public Vector3 RootMotionPosition => Runtime == null ? Vector3.Zero : _model.GlobalBasis * Runtime.RootMotionPosition;
    public Quaternion RootMotionRotation => Runtime?.RootMotionRotation ?? Quaternion.Identity;
    public event Action<string>? AnimationEvent;

    public AnimationGraphBridge()
    {
        _jump = OnJump;
        _land = OnLand;
        _attack = OnAttack;
        _weaponAnim = OnWeaponAnim;
    }

    internal static AnimationGraphBridge Attach(PlayerAnimationView view, Node3D model, string clipDir)
    {
        var bridge = new AnimationGraphBridge { Name = "AnimationGraphBridge", _view = view, _body = view.Body, _model = model, _clipDir = clipDir };
        model.AddChild(bridge);
        foreach (var child in model.FindChildren("*", "AnimationTree", true, false)) ((AnimationTree)child).Active = false;
        foreach (var child in model.FindChildren("*", "AnimationTree", true, false))
        {
            var tree = (AnimationTree)child;
            var runtime = BehaviourRuntime.Attach(tree, out string reason);
            if (runtime == null) { bridge.FallbackReason = reason; continue; }
            bridge.Runtime = runtime;
            runtime.AnimationEvent += bridge.OnAnimationEvent;
            tree.Active = true;
            break;
        }
        if (bridge.Runtime == null) bridge._fallback = PlayerAnimator.Attach(view, model, clipDir);
        bridge.SyncCharGenProcessMode(view.IsCharGenCameraActive());
        view.Subscribe(bridge._jump, bridge._land, bridge._attack);
        view.SubscribeWeaponAnim?.Invoke(bridge._weaponAnim);
        return bridge;
    }

    public void SyncCharGenProcessMode(bool charGenActive)
    {
        var mode = PlayerFallbackClips.ShouldProcessWhilePaused(charGenActive)
            ? ProcessModeEnum.Always
            : ProcessModeEnum.Inherit;
        ProcessMode = mode;
        if (Runtime != null && IsInstanceValid(Runtime))
        {
            Runtime.ProcessMode = mode;
            if (IsInstanceValid(Runtime.Tree)) Runtime.Tree.ProcessMode = mode;
        }
        if (_fallback != null && IsInstanceValid(_fallback))
            _fallback.SyncProcessMode(charGenActive);
    }

    public bool SetVariable(string name, double value) => Runtime?.SetVariable(name, value) == true;
    public bool SendEvent(string name) => Runtime?.SendEvent(name) == true;

    public void Publish()
    {
        SetVariable("speed", _view.PlanarSpeed());
        SetVariable("speedRatio", _view.SpeedRatio());
        SetVariable("directionX", _view.MoveDirection().X);
        SetVariable("directionY", _view.MoveDirection().Y);
        SetVariable("verticalSpeed", (float)_body.Velocity.Y);
        SetVariable("grounded", _body.IsOnFloor() ? 1 : 0);
        SetVariable("sneaking", (_view.Mode() == MoveMode.Sneak) ? 1 : 0);
        SetVariable("sprinting", (_view.Mode() == MoveMode.Sprint) ? 1 : 0);
        SetVariable("moveMode", (int)_view.Mode());
        SetVariable("walking", _view.IsWalking() ? 1 : 0);
        SetVariable("swimming", _view.IsSwimming() ? 1 : 0);
        SetVariable("actionPoints", _view.ActionPoints());
        SetVariable("canAttack", _view.CanAttack() ? 1 : 0);
        SetVariable("isAiming", _view.IsAiming?.Invoke() == true ? 1 : 0);
        SetVariable("isPipBoyOpen", _view.IsPipBoyOpen?.Invoke() == true ? 1 : 0);
        SetVariable("isReloading", _view.IsReloading?.Invoke() == true ? 1 : 0);
        SetVariable("weaponType", _view.WeaponAnimationType?.Invoke() ?? 0);
        SetVariable("gait", (_view.Mode() == MoveMode.Sprint) ? 2 : _view.IsWalking() ? 0 : 1);
        bool falling = !_body.IsOnFloor() && !_view.IsSwimming() && (float)_body.Velocity.Y < -0.1f;
        if (falling && !_falling) SendEvent("fall");
        _falling = falling;
    }

    private void RetryFallback(double delta)
    {
        _retry -= delta;
        if (_retry > 0) return;
        _retry = FallbackRetrySeconds;
        if (_model.GetNodeOrNull<Skeleton3D>("Skeleton3D") == null) return;
        string idlePath = IdlePath;
        if (ResourceLoader.Exists(idlePath))
        {
            var (modified, length) = PlayerAnimator.StampOf(idlePath);
            if (_badIdle.IsKnownBad(idlePath, modified, length)) return;
        }
        if (_fallback != null && IsInstanceValid(_fallback))
        {
            if (!_fallback.LateClipsAvailable) return;
            if (TryLoadIdleClip(out var idle) is not true) return;
            var seated = _fallback.Seated;
            var retained = _fallback.LoadedLibrary;
            _fallback.Detach();
            _fallback = PlayerAnimator.Attach(_view, _model, _clipDir, idle, retained);
            if (_fallback != null) _fallback.Seated = seated;
            return;
        }
        if (TryLoadIdleClip(out var first) is not true) return;
        _fallback = PlayerAnimator.Attach(_view, _model, _clipDir, first);
    }

    private bool? TryLoadIdleClip(out Animation idle)
    {
        idle = null!;
        string path = IdlePath;
        bool exists = ResourceLoader.Exists(path);
        var (modified, length) = exists ? PlayerAnimator.StampOf(path) : (0UL, 0UL);
        bool knownBad = exists && _badIdle.IsKnownBad(path, modified, length);
        var clip = exists && !knownBad ? PlayerAnimator.LoadClip(path) : null;
        switch (IdleClipAttachGate.Decide(exists, _badIdle, path, modified, length, clip is not null))
        {
            case null: return null;
            case false:
                if (exists && !knownBad && clip is null)
                    GD.PushWarning($"[AnimationGraphBridge] {path} exists but is not a usable Animation; not retrying until it changes.");
                return false;
        }
        idle = clip!;
        return true;
    }

    public bool Advance(double delta)
    {
        if (Runtime == null && !Suspended) RetryFallback(delta);
        if (Runtime == null || Suspended) return false;
        if (Runtime.Advance(delta)) return true;
        if (Runtime.Failure.Length == 0) return false;
        FallbackReason = Runtime.Failure;
        Runtime.Tree.Active = false;
        Runtime.AnimationEvent -= OnAnimationEvent;
        Runtime.QueueFree();
        Runtime = null;
        _fallback = PlayerAnimator.Attach(_view, _model, _clipDir);
        return false;
    }

    public void Reset()
    {
        Runtime?.Reset();
        _falling = false;
    }
    private void OnJump() => SendEvent("jump");
    private void OnLand() => SendEvent("land");
    private void OnAttack() => SendEvent("attack");
    private void OnWeaponAnim(PlayerWeaponAnimEvent kind) => SendEvent(kind switch
    {
        PlayerWeaponAnimEvent.Equip => "equip",
        PlayerWeaponAnimEvent.Holster => "holster",
        PlayerWeaponAnimEvent.Fire => "fire",
        PlayerWeaponAnimEvent.Reload => "reload",
        PlayerWeaponAnimEvent.PipBoyRaise => "pipboyOpen",
        PlayerWeaponAnimEvent.PipBoyLower => "pipboyClose",
        _ => "attack",
    });
    private void OnAnimationEvent(string name)
    {
        switch (name)
        {
            case "ControlsDriven": _view.DriveMovement(MoveDriver.ControlsDriven); break;
            case "AnimationDriven": _view.DriveMovement(MoveDriver.AnimationDriven); break;
            case "AnimationDrivenAllowRotation": _view.DriveMovement(MoveDriver.AnimationDrivenAllowRotation); break;
        }
        AnimationEvent?.Invoke(name);
        PlayHost.RuntimeOf(this)?.AnimationEvents.Dispatch(PlayerIdentity.PlayerRefKey, name);
    }

    private bool _left;

    // Constraint: a reparent (cell travel) re-enters the tree without a new Attach, so re-subscribe here.
    public override void _EnterTree()
    {
        if (!_left) return;
        _left = false;
        _view.Subscribe(_jump, _land, _attack);
        _view.SubscribeWeaponAnim?.Invoke(_weaponAnim);
        if (Runtime != null) Runtime.AnimationEvent += OnAnimationEvent;
    }

    public override void _ExitTree()
    {
        _left = true;
        _view.Unsubscribe(_jump, _land, _attack);
        _view.UnsubscribeWeaponAnim?.Invoke(_weaponAnim);
        if (Runtime != null) Runtime.AnimationEvent -= OnAnimationEvent;
    }
}
