using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public interface IAnimationBridgeSource : IIdleBridgeSource
{
    AnimationGraphBridge? AnimationBridge { get; }
    IIdleSuspendable? IIdleBridgeSource.IdleBridge => AnimationBridge;
}

public partial class AnimationGraphBridge : Node, IIdleSuspendable
{
    public const double FallbackRetrySeconds = 5.0;

    private PlayerAnimationView _view = null!;
    private CharacterBody3D _body = null!;
    private readonly Action _jump;
    private readonly Action _land;
    private readonly Action _attack;
    private readonly Action<PlayerWeaponAnimEvent> _weaponAnim;
    private Node3D _model = null!;
    private Skeleton3D? _skeleton;
    private readonly ActorWeaponAttachment _weaponAttachment = new();
    private string _clipDir = "";
    private bool _falling;
    private PlayerAnimator? _fallback;
    private double _retry = PlayerFallbackRetryPolicy.InitialCooldown(FallbackRetrySeconds);
    private readonly UnloadableClipStamps _badIdle = new();
    private readonly HashSet<string> _recordedBadIdlePaths = new(StringComparer.OrdinalIgnoreCase);
    private string RawIdlePath => _clipDir + PlayerFallbackClips.Required + ".res";
    public BehaviourRuntime? BehaviourGraph { get; private set; }
    public bool IsUsingBehavior => BehaviourGraph != null;
    public bool Suspended { get; set; }
    bool IIdleSuspendable.IdleSuspended { get => Suspended; set => Suspended = value; }
    public string FallbackReason { get; private set; } = "No converted behavior tree";
    public Vector3 RootMotionPosition => BehaviourGraph == null ? Vector3.Zero : _model.GlobalBasis * BehaviourGraph.RootMotionPosition;
    public Quaternion RootMotionRotation => BehaviourGraph?.RootMotionRotation ?? Quaternion.Identity;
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
        var trees = model.FindChildren("*", "AnimationTree", true, false);
        foreach (var child in trees) ((AnimationTree)child).Active = false;
        foreach (var child in trees)
        {
            var tree = (AnimationTree)child;
            var runtime = BehaviourRuntime.Attach(tree, out string reason);
            if (runtime == null) { bridge.FallbackReason = reason; continue; }
            bridge.BehaviourGraph = runtime;
            runtime.AnimationEvent += bridge.OnAnimationEvent;
            tree.Active = true;
            break;
        }
        if (bridge.BehaviourGraph == null) bridge._fallback = PlayerAnimator.Attach(view, model, clipDir);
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
        if (BehaviourGraph != null && IsInstanceValid(BehaviourGraph))
        {
            BehaviourGraph.ProcessMode = mode;
            if (IsInstanceValid(BehaviourGraph.Tree)) BehaviourGraph.Tree.ProcessMode = mode;
        }
        if (_fallback != null && IsInstanceValid(_fallback))
            _fallback.SyncProcessMode(charGenActive);
    }

    public bool SetVariable(string name, double value) => BehaviourGraph?.SetVariable(name, value) == true;
    public bool SetVariableFloat(string name, double value) => SetVariable(name, value);
    public bool SetVariableInt(string name, int value) => SetVariable(name, value);
    public bool SetVariableBool(string name, bool value) => SetVariable(name, value ? 1 : 0);
    public bool TryGetVariable(string name, out double value)
    {
        value = 0;
        return BehaviourGraph?.TryGetVariable(name, out value) == true;
    }
    public string? ActiveBehaviourClip => BehaviourGraph?.ActiveClip;
    public bool SendEvent(string name) => BehaviourGraph?.SendEvent(name) == true;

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
        if (!PlayerFallbackRetryPolicy.AdvanceCooldown(ref _retry, delta, FallbackRetrySeconds)) return;
        if (_model.GetNodeOrNull<Skeleton3D>("Skeleton3D") == null) return;
        string idlePath = PlayerAnimator.ResolveOnDiskClipPath(RawIdlePath);
        var (idleModified, idleLength) = PlayerAnimator.StampOfResolved(idlePath);
        if (PlayerAnimator.IsMissingClipFile(idlePath, idleModified, idleLength)) return;
        if (_badIdle.IsKnownBad(idlePath, idleModified, idleLength)) return;
        if (_fallback != null && IsInstanceValid(_fallback))
        {
            if (!_fallback.LateClipsAvailable) return;
            if (TryLoadIdleClip(idlePath, idleModified, idleLength, out var idle) is not true) return;
            var seated = _fallback.Seated;
            var retained = _fallback.LoadedLibrary;
            _fallback.Detach();
            _fallback = PlayerAnimator.Attach(_view, _model, _clipDir, idle, retained);
            if (_fallback != null) _fallback.Seated = seated;
            return;
        }
        if (TryLoadIdleClip(idlePath, idleModified, idleLength, out var first) is not true) return;
        _fallback = PlayerAnimator.Attach(_view, _model, _clipDir, first);
    }

    private bool? TryLoadIdleClip(string path, ulong modified, ulong length, out Animation idle)
    {
        idle = null!;
        bool exists = !PlayerAnimator.IsMissingClipFile(path, modified, length) && ResourceLoader.Exists(path);
        if (!exists)
        {
            modified = 0UL;
            length = 0UL;
        }
        bool knownBad = exists && _badIdle.IsKnownBad(path, modified, length);
        bool forceReload = exists && !knownBad && _recordedBadIdlePaths.Contains(path);
        var clip = exists && !knownBad ? PlayerAnimator.LoadPlayerClipResolved(path, forceReload) : null;
        var gate = IdleClipAttachGate.Decide(exists, _badIdle, path, modified, length, clip is not null);
        if (gate == null) return null;
        if (gate == false)
        {
            if (exists && !knownBad && clip is null)
            {
                _recordedBadIdlePaths.Add(path);
                GD.PushWarning($"[AnimationGraphBridge] {path} exists but is not a usable Animation; not retrying until it changes.");
            }
            return false;
        }
        _recordedBadIdlePaths.Remove(path);
        idle = clip!;
        return true;
    }

    public bool Advance(double delta)
    {
        if (BehaviourGraph != null && !IsInstanceValid(BehaviourGraph)) BehaviourGraph = null;
        if (BehaviourGraph == null && !Suspended) RetryFallback(delta);
        if (BehaviourGraph == null || Suspended) return false;
        if (BehaviourGraph.Advance(delta)) return true;
        if (BehaviourGraph.Failure.Length == 0) return false;
        FallbackReason = BehaviourGraph.Failure;
        if (IsInstanceValid(BehaviourGraph.Tree)) BehaviourGraph.Tree.Active = false;
        BehaviourGraph.AnimationEvent -= OnAnimationEvent;
        BehaviourGraph.QueueFree();
        BehaviourGraph = null;
        _retry = PlayerFallbackRetryPolicy.InitialCooldown(FallbackRetrySeconds);
        _fallback = PlayerAnimator.Attach(_view, _model, _clipDir);
        return false;
    }

    public void Reset()
    {
        BehaviourGraph?.Reset();
        _falling = false;
    }
    private void OnJump() => SendEvent("jump");
    private void OnLand() => SendEvent("land");
    private void OnAttack() => SendEvent("attack");
    private void OnWeaponAnim(PlayerWeaponAnimEvent kind)
    {
        var eventName = kind switch
        {
            PlayerWeaponAnimEvent.Equip => "equip",
            PlayerWeaponAnimEvent.Holster => "holster",
            PlayerWeaponAnimEvent.Fire or PlayerWeaponAnimEvent.PowerAttack or PlayerWeaponAnimEvent.Bash => "fire",
            PlayerWeaponAnimEvent.Reload => "reload",
            PlayerWeaponAnimEvent.MagIn => "reloadMagIn",
            PlayerWeaponAnimEvent.Bolt => "reloadBolt",
            PlayerWeaponAnimEvent.ReloadComplete => "reloadComplete",
            PlayerWeaponAnimEvent.ReloadCancel => "reloadCancel",
            PlayerWeaponAnimEvent.PipBoyRaise => "pipboyOpen",
            PlayerWeaponAnimEvent.PipBoyLower => "pipboyClose",
            _ => null,
        };
        if (eventName is not null) SendEvent(eventName);
    }
    private void OnAnimationEvent(string name)
    {
        ForwardMovementDriverEvent(name);
        ScriptRuntimeAccess.Of(this)?.AnimationEvents.Dispatch(PlayerIdentity.PlayerRefKey, name);
    }

    internal void ForwardMovementDriverEvent(string name)
    {
        if (name == "ControlsDriven") _view.DriveMovement(MoveDriver.ControlsDriven);
        else if (name == "AnimationDriven") _view.DriveMovement(MoveDriver.AnimationDriven);
        else if (name == "AnimationDrivenAllowRotation") _view.DriveMovement(MoveDriver.AnimationDrivenAllowRotation);
        AnimationEvent?.Invoke(name);
    }

    public override void _Process(double delta)
    {
        if (_body is null || !IsInstanceValid(_body) || _model is null || !IsInstanceValid(_model)) return;
        if (_skeleton is null || !IsInstanceValid(_skeleton))
            _skeleton = _model.GetNodeOrNull<Skeleton3D>("Skeleton3D") ?? FindSkeleton(_model);
        _weaponAttachment.Sync(_skeleton, _view.WeaponKey?.Invoke(), _view.IsWeaponDrawn(), _view.WeaponMods?.Invoke());
    }

    private static Skeleton3D? FindSkeleton(Node root)
    {
        foreach (var child in root.GetChildren())
        {
            if (child is Skeleton3D skeleton) return skeleton;
            if (FindSkeleton(child) is { } nested) return nested;
        }
        return null;
    }

    private bool _left;

    public override void _EnterTree()
    {
        if (!_left || !IsInstanceValid(_body)) return;
        _left = false;
        _view.Subscribe(_jump, _land, _attack);
        _view.SubscribeWeaponAnim?.Invoke(_weaponAnim);
        if (BehaviourGraph != null && IsInstanceValid(BehaviourGraph)) BehaviourGraph.AnimationEvent += OnAnimationEvent;
    }

    public override void _ExitTree()
    {
        _left = true;
        _weaponAttachment.Dispose();
        _skeleton = null;
        if (IsInstanceValid(_body))
        {
            _view.Unsubscribe(_jump, _land, _attack);
            _view.UnsubscribeWeaponAnim?.Invoke(_weaponAnim);
        }
        if (BehaviourGraph != null && IsInstanceValid(BehaviourGraph)) BehaviourGraph.AnimationEvent -= OnAnimationEvent;
    }
}
