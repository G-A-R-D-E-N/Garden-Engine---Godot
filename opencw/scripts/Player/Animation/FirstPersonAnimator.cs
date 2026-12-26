using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public partial class FirstPersonAnimator : Node
{
    public static string ClipDir => PlayerRigBuilder.FirstPersonClipDir;

    [Export] public float BlendSharpness = 10f;
    [Export] public float AirDelay = 0.15f;
    [Export] public float LandAfterAirTime = 0.3f;

    private static readonly StringName ParamAttackActive = new("parameters/attackshot/active");
    private static readonly StringName ParamAttackRequest = new("parameters/attackshot/request");
    private static readonly StringName ParamActionActive = new("parameters/actionshot/active");
    private static readonly StringName ParamActionRequest = new("parameters/actionshot/request");
    private static readonly StringName ParamLandRequest = new("parameters/landshot/request");
    private static readonly StringName ParamJumpRequest = new("parameters/jumpshot/request");
    private static readonly StringName ParamMovingBlend = new("parameters/moving/blend_amount");
    private static readonly StringName ParamSprintingBlend = new("parameters/sprinting/blend_amount");
    private static readonly StringName ParamAirborneBlend = new("parameters/airborne/blend_amount");
    private static readonly StringName ParamAimBlend = new("parameters/aimblend/blend_amount");
    private static readonly StringName ParamPipBoyBlend = new("parameters/pipboyblend/blend_amount");
    private static readonly StringName ParamRecoilAdd = new("parameters/recoiladd/add_amount");

    private PlayerAnimationView _view = null!;
    private CharacterBody3D _body = null!;
    private readonly Action _jump;
    private readonly Action _attack;
    private readonly Action<PlayerWeaponAnimEvent> _weaponAnim;
    private readonly PlayerUpperBodyState _upperBody = new();
    private Node3D _arms = null!;
    private Skeleton3D _skeleton = null!;
    private readonly ActorWeaponAttachment _weaponAttachment = new();
    private readonly ActorAnimObjectAttachment _animObject = new();
    private AnimationTree _tree = null!;
    private AnimationLibrary _lib = null!;
    private string _clipDir = ClipDir;
    private AnimationNodeBlendTree _graph = null!;
    private int _cameraBone;
    private Basis _cameraRest;
    private float _move, _sprint, _air, _airTime;
    private int? _weaponAnimType;
    private string? _weaponFolderIdentity;
    private IReadOnlyList<string> _weaponFolders = PlayerWeaponClipResolver.WeaponFolders(null);
    private string _weaponPrimaryFolder = "h2h";
    private bool _nextAttackB;

    public FirstPersonAnimator()
    {
        _jump = OnJumped;
        _attack = Attack;
        _weaponAnim = OnWeaponAnim;
    }

    internal static FirstPersonAnimator? Attach(PlayerAnimationView view, Node3D arms, string? clipDir = null)
    {
        clipDir ??= ClipDir;
        var skeleton = arms.GetNodeOrNull<Skeleton3D>("Skeleton3D");
        int cameraBone = skeleton?.FindBone("Camera") ?? -1;
        if (skeleton == null || cameraBone < 0)
        {
            GD.PushWarning($"[FirstPersonAnimator] {arms.Name} has no Skeleton3D with a Camera bone; not animating it.");
            return null;
        }

        var lib = new AnimationLibrary();
        if (!AddClip(lib, clipDir, "idle", loop: true))
        {
            GD.PushWarning($"[FirstPersonAnimator] {clipDir}idle.res is missing; run bake_player_rig with --first-person.");
            return null;
        }

        foreach (var mesh in skeleton.FindChildren("*", "GeometryInstance3D", true, false))
            ((GeometryInstance3D)mesh).CastShadow = GeometryInstance3D.ShadowCastingSetting.On;

        var animator = new FirstPersonAnimator
        {
            Name = "Animator",
            ProcessMode = ProcessModeEnum.Always,
            _view = view, _body = view.Body, _arms = arms, _clipDir = clipDir, _skeleton = skeleton, _lib = lib,
            _cameraBone = cameraBone, _cameraRest = skeleton.GetBoneGlobalRest(cameraBone).Basis,
        };
        animator._tree = new AnimationTree
        {
            Name = "ArmsTree",
            ProcessMode = ProcessModeEnum.Always,
            CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual,
            TreeRoot = animator.BuildGraph(),
        };
        animator._tree.AddAnimationLibrary("", lib);
        arms.AddChild(animator._tree);
        arms.AddChild(animator);
        animator._tree.Advance(0.0);
        bool showArms = animator.UsesArms(view.IsPipBoyOpen?.Invoke() == true);
        animator._lastShowArms = showArms;
        arms.Visible = showArms;
        animator._tree.Active = showArms;
        view.Subscribe(animator._jump, null, animator._attack);
        view.SubscribeWeaponAnim?.Invoke(animator._weaponAnim);
        return animator;
    }

    private bool _left;

    // Constraint: a reparent (cell travel) re-enters the tree without a new Attach, so re-subscribe here.
    public override void _EnterTree()
    {
        if (!_left || !IsInstanceValid(_body)) return;
        _left = false;
        _view.Subscribe(_jump, null, _attack);
        _view.SubscribeWeaponAnim?.Invoke(_weaponAnim);
    }

    public override void _ExitTree()
    {
        _animObject.Dispose();
        _weaponAttachment.Dispose();
        RestoreHiddenWeapons();
        _pipBoyPauseActive = false;
        if (!IsInstanceValid(_body)) return;
        _left = true;
        _view.Unsubscribe(_jump, null, _attack);
        _view.UnsubscribeWeaponAnim?.Invoke(_weaponAnim);
    }

    private static bool AddClip(AnimationLibrary lib, string dir, string name, bool loop)
    {
        if (lib.HasAnimation(name)) return true;
        string path = dir + name + ".res";
        if (!ResourceLoader.Exists(path) || GD.Load<Animation>(path) is not { } clip) return false;
        if (loop) clip.LoopMode = Animation.LoopModeEnum.Linear;
        lib.AddAnimation(name, clip);
        return true;
    }

    private AnimationNodeAnimation Clip(string name, bool loop) =>
        new() { Animation = AddClip(_lib, _clipDir, name, loop) ? name : "idle" };

    private AnimationNodeBlendTree BuildGraph()
    {
        var g = _graph = new AnimationNodeBlendTree();
        g.AddNode("idle", Clip("idle", loop: true));
        g.AddNode("run", Clip("runforward", loop: true));
        g.AddNode("sprint", Clip("sprintforward", loop: true));
        g.AddNode("fall", Clip("jumpfall", loop: true));
        g.AddNode("jump", Clip("jumpstart", loop: false));
        g.AddNode("land", Clip("jumpland", loop: false));
        g.AddNode("attack", Clip("attacka", loop: false));
        AddClip(_lib, _clipDir, "attackb", loop: false);
        _weaponAnimType = _view.WeaponAnimationType?.Invoke();
        RefreshWeaponFolders(_view.WeaponKey?.Invoke(), _weaponAnimType, _view.WeaponMods?.Invoke());
        ApplyLocomotionClips(g, _weaponAnimType);
        string aimClip = ResolveWeaponLibraryClip("aim", _weaponAnimType, PlayerWeaponClipResolver.AimIdleClipNames(true), loop: true, fallback: "idle");
        string pipBoyClip = ResolveFolderLibraryClip("pipboy_idle", PlayerWeaponClipResolver.PipBoyFolderCandidates(), PlayerWeaponClipResolver.PipBoyIdleClipNames(true), loop: true, fallback: "idle");
        string recoilClip = ResolveWeaponLibraryClip("recoil", _weaponAnimType, PlayerWeaponClipResolver.RecoilClipNames(true), loop: false, fallback: "attacka");
        g.AddNode("aim", new AnimationNodeAnimation { Animation = aimClip });
        g.AddNode("pipboy", new AnimationNodeAnimation { Animation = pipBoyClip });
        g.AddNode("recoil", new AnimationNodeAnimation { Animation = recoilClip });
        g.AddNode("action", new AnimationNodeAnimation { Animation = "idle" });

        g.AddNode("moving", new AnimationNodeBlend2());
        g.AddNode("sprinting", new AnimationNodeBlend2());
        g.AddNode("airborne", new AnimationNodeBlend2());
        g.AddNode("jumpshot", new AnimationNodeOneShot { FadeInTime = 0.05, FadeOutTime = 0.2 });
        g.AddNode("landshot", new AnimationNodeOneShot { FadeInTime = 0.05, FadeOutTime = 0.2 });
        g.AddNode("aimblend", new AnimationNodeBlend2());
        g.AddNode("pipboyblend", new AnimationNodeBlend2());
        g.AddNode("recoiladd", new AnimationNodeAdd2());
        g.AddNode("attackshot", new AnimationNodeOneShot { FadeInTime = 0.05, FadeOutTime = 0.15 });
        g.AddNode("actionshot", new AnimationNodeOneShot { FadeInTime = 0.06, FadeOutTime = 0.15 });

        g.ConnectNode("moving", 0, "idle");
        g.ConnectNode("moving", 1, "run");
        g.ConnectNode("sprinting", 0, "moving");
        g.ConnectNode("sprinting", 1, "sprint");
        g.ConnectNode("airborne", 0, "sprinting");
        g.ConnectNode("airborne", 1, "fall");
        g.ConnectNode("jumpshot", 0, "airborne");
        g.ConnectNode("jumpshot", 1, "jump");
        g.ConnectNode("landshot", 0, "jumpshot");
        g.ConnectNode("landshot", 1, "land");
        g.ConnectNode("aimblend", 0, "landshot");
        g.ConnectNode("aimblend", 1, "aim");
        g.ConnectNode("pipboyblend", 0, "aimblend");
        g.ConnectNode("pipboyblend", 1, "pipboy");
        g.ConnectNode("recoiladd", 0, "pipboyblend");
        g.ConnectNode("recoiladd", 1, "recoil");
        g.ConnectNode("attackshot", 0, "recoiladd");
        g.ConnectNode("attackshot", 1, "attack");
        g.ConnectNode("actionshot", 0, "attackshot");
        g.ConnectNode("actionshot", 1, "action");
        g.ConnectNode("output", 0, "actionshot");
        return g;
    }

    private bool _attackPending;
    private bool _attackAwaitingAdvance;
    private bool _actionPending;
    private bool _actionAwaitingAdvance;
    private bool _hideWeaponForAction;

    public float PipBoyBlend => _upperBody.PipBoyBlend;

    public bool IsActionActive
    {
        get
        {
            if (!_actionPending || !IsInstanceValid(_tree)) return false;
            if (_actionAwaitingAdvance) return true;
            using var active = _tree.Get(ParamActionActive);
            if (active.AsBool()) return true;
            _actionPending = false;
            return false;
        }
    }

    public bool IsAttacking
    {
        get
        {
            if (!_attackPending || !IsInstanceValid(_tree)) return false;
            if (_attackAwaitingAdvance) return true;
            using var active = _tree.Get(ParamAttackActive);
            if (active.AsBool()) return true;
            _attackPending = false;
            return false;
        }
    }

    private bool CanUseArms() => (_view.CameraName() is "FirstPerson" or "IronSights") && !_view.IsSwimming() && !_view.IsCharGenCameraActive() && PlayerControlLock.Current.ShowFirstPersonGeometry;

    private bool UsesArms(bool pipBoyOpen) => CanUseArms() && (_view.IsWeaponDrawn() || pipBoyOpen || IsActionActive || IsAttacking);

    public void Attack()
    {
        if (!_view.IsWeaponDrawn() && !string.IsNullOrEmpty(_view.WeaponKey?.Invoke())) return;
        if (SwingsOnPress()) FireAttack(scaleToWeaponFire: false);
    }

    private bool SwingsOnPress() => PlayerWeaponClipResolver.SwingsOnPress(_view.WeaponKey?.Invoke(), _view.WeaponAnimationType?.Invoke());

    private void FireAttack(bool scaleToWeaponFire)
    {
        if (!IsInstanceValid(_tree) || !IsInstanceValid(_lib) || !IsInstanceValid(_graph) || !CanUseArms() || IsAttacking) return;
        string fallback = _nextAttackB && _lib.HasAnimation("attackb") ? "attackb" :
            _lib.HasAnimation("attacka") ? "attacka" : "idle";
        string clip = ResolveWeaponLibraryClip(
            _nextAttackB ? "fire_b" : "fire_a",
            _view.WeaponAnimationType?.Invoke(),
            PlayerWeaponClipResolver.ActionClipNames(PlayerWeaponAnimEvent.Fire, firstPerson: true, alternateAttack: _nextAttackB),
            loop: false,
            fallback: fallback);
        _nextAttackB = !_nextAttackB;
        ((AnimationNodeAnimation)_graph.GetNode("attack")).Animation = clip;
        if (scaleToWeaponFire)
            PlayerWeaponClipEvents.ApplyWeaponClipSpeed(_graph, _lib, "attack", PlayerWeaponAnimEvent.Fire, _view.ClipSeconds);
        else
            PlayerWeaponClipEvents.ResetClipTimeline(_graph, "attack");
        _tree.Set(ParamAttackRequest, (int)AnimationNodeOneShot.OneShotRequest.Fire);
        _attackPending = true;
        _attackAwaitingAdvance = true;
        _forceTreeAdvance = true;
    }

    private void OnWeaponAnim(PlayerWeaponAnimEvent kind)
    {
        if (!IsInstanceValid(_tree) || !IsInstanceValid(_lib) || !IsInstanceValid(_graph)) return;
        if (kind == PlayerWeaponAnimEvent.ReloadCancel)
        {
            _tree.Set(ParamActionRequest, (int)AnimationNodeOneShot.OneShotRequest.Abort);
            _actionPending = false;
            _actionAwaitingAdvance = false;
            if (_hideWeaponForAction && !_pipBoyPauseActive)
            {
                _hideWeaponForAction = false;
                _animObject.Hide();
                RestoreHiddenWeapons();
            }
            _forceTreeAdvance = true;
            if (!UsesArms(_pipBoyPauseActive)) _tree.Advance(0.0);
            return;
        }
        if (!CanUseArms()) return;
        if (kind == PlayerWeaponAnimEvent.Fire)
        {
            _upperBody.TriggerRecoil(1f);
            FireAttack(scaleToWeaponFire: SwingsOnPress());
            return;
        }
        bool isPipBoy = kind is PlayerWeaponAnimEvent.PipBoyRaise or PlayerWeaponAnimEvent.PipBoyLower;
        bool isStimpak = kind == PlayerWeaponAnimEvent.UseStimpak;
        IReadOnlyList<string> folders = isStimpak
            ? PlayerWeaponClipResolver.CommonFolderCandidates()
            : isPipBoy
                ? PlayerWeaponClipResolver.PipBoyFolderCandidates()
                : _weaponFolders;
        string key = isStimpak ? "common_stimpak" : isPipBoy ? $"pipboy_{kind}" : $"wpn_{_weaponPrimaryFolder}_{kind}";
        string clip = ResolveFolderLibraryClip(
            key,
            folders,
            PlayerWeaponClipResolver.ActionClipNames(kind, firstPerson: true),
            loop: false,
            fallback: "");
        if (string.IsNullOrEmpty(clip) || !_lib.HasAnimation(clip)) return;
        ((AnimationNodeAnimation)_graph.GetNode("action")).Animation = clip;
        PlayerWeaponClipEvents.ApplyWeaponClipSpeed(_graph, _lib, "action", kind, _view.ClipSeconds);
        _tree.Set(ParamActionRequest, (int)AnimationNodeOneShot.OneShotRequest.Fire);
        _actionPending = true;
        _actionAwaitingAdvance = true;
        if (isStimpak && !_pipBoyPauseActive)
        {
            _hideWeaponForAction = true;
            HideWeaponsDuringPipBoy();
            _animObject.ShowStimpak(_skeleton);
        }
        else if (_hideWeaponForAction && !_pipBoyPauseActive)
        {
            _hideWeaponForAction = false;
            _animObject.Hide();
            RestoreHiddenWeapons();
        }
        _forceTreeAdvance = true;
    }

    private void RefreshWeaponFolders(string? weaponKey, int? animType, IReadOnlyList<string>? modKeys)
    {
        var fallback = PlayerWeaponClipResolver.WeaponFolders(animType);
        if (string.IsNullOrWhiteSpace(weaponKey))
        {
            _weaponFolders = fallback;
            _weaponPrimaryFolder = fallback[0];
            _weaponFolderIdentity = $"{PlayRecordAccess.RecordSessionId}||{animType}";
            return;
        }
        var raceFolders = NpcWeaponClips.PlayerFirstPersonFolders(_body, weaponKey, modKeys);
        if (raceFolders.Count > 0)
        {
            var merged = new List<string>(raceFolders.Count + fallback.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in raceFolders) if (seen.Add(f)) merged.Add(f);
            foreach (string f in fallback) if (seen.Add(f)) merged.Add(f);
            _weaponFolders = merged;
            _weaponPrimaryFolder = raceFolders[0];
        }
        else
        {
            _weaponFolders = fallback;
            _weaponPrimaryFolder = fallback[0];
        }
        _weaponFolderIdentity = $"{PlayRecordAccess.RecordSessionId}|{weaponKey}|{animType}|{(modKeys is { Count: > 0 } ? string.Join(",", modKeys) : "")}";
    }

    private void SyncWeaponTypeClips()
    {
        int? current = _view.WeaponAnimationType?.Invoke();
        string? weaponKey = _view.WeaponKey?.Invoke();
        var modKeys = _view.WeaponMods?.Invoke();
        string identity = $"{PlayRecordAccess.RecordSessionId}|{weaponKey}|{current}|{(modKeys is { Count: > 0 } ? string.Join(",", modKeys) : "")}";
        if (identity == _weaponFolderIdentity) return;
        _weaponAnimType = current;
        RefreshWeaponFolders(weaponKey, current, modKeys);
        _weaponFolderIdentity = identity;
        ApplyLocomotionClips(_graph, current);
        string aimClip = ResolveWeaponLibraryClip("aim", current, PlayerWeaponClipResolver.AimIdleClipNames(true), loop: true, fallback: "idle");
        string recoilClip = ResolveWeaponLibraryClip("recoil", current, PlayerWeaponClipResolver.RecoilClipNames(true), loop: false, fallback: "attacka");
        ((AnimationNodeAnimation)_graph.GetNode("aim")).Animation = aimClip;
        ((AnimationNodeAnimation)_graph.GetNode("recoil")).Animation = recoilClip;
        PlayerWeaponClipEvents.ResetClipTimeline(_graph, "action");
        PlayerWeaponClipEvents.ResetClipTimeline(_graph, "attack");
    }

    private static readonly (string Node, PlayerLocomotionRole Role, string BaseClip, bool Loop)[] LocomotionNodes =
    [
        ("idle", PlayerLocomotionRole.Idle, "idle", true),
        ("run", PlayerLocomotionRole.Run, "runforward", true),
        ("sprint", PlayerLocomotionRole.Sprint, "sprintforward", true),
        ("fall", PlayerLocomotionRole.Fall, "jumpfall", true),
        ("jump", PlayerLocomotionRole.Jump, "jumpstart", false),
        ("land", PlayerLocomotionRole.Land, "jumpland", false),
    ];

    private readonly HashSet<string> _warnedFallbackClips = new(StringComparer.Ordinal);

    private void ApplyLocomotionClips(AnimationNodeBlendTree graph, int? animType)
    {
        string primary = _weaponPrimaryFolder;
        bool unarmed = primary == "h2h";
        var folders = _weaponFolders;
        foreach (var (node, role, baseClip, loop) in LocomotionNodes)
        {
            string fallback = _lib.HasAnimation(baseClip) ? baseClip : "idle";
            string clip = unarmed
                ? fallback
                : ResolveFolderLibraryClip($"wpn_{primary}_{node}", folders, PlayerWeaponClipResolver.LocomotionClipNames(role), loop, fallback, primary);
            ((AnimationNodeAnimation)graph.GetNode(node)).Animation = clip;
        }
    }

    private string ResolveWeaponLibraryClip(string suffix, int? animType, IReadOnlyList<string> clipNames, bool loop, string fallback)
    {
        string key = $"wpn_{_weaponPrimaryFolder}_{suffix}";
        return ResolveFolderLibraryClip(key, _weaponFolders, clipNames, loop, fallback);
    }

    private string ResolveFolderLibraryClip(string cacheKey, IReadOnlyList<string> folders, IReadOnlyList<string> clipNames, bool loop, string fallback, string? warnArmedFolder = null)
    {
        if (_lib.HasAnimation(cacheKey)) return cacheKey;
        string? resolved = PlayerWeaponClipResolver.ResolveFirstExisting(
            _clipDir,
            folders,
            clipNames,
            path => ResourceLoader.Exists(AssetCachePaths.OnDisk(path)));
        if (warnArmedFolder is not null && (resolved is null || resolved.Contains("/h2h/", StringComparison.OrdinalIgnoreCase)) && _warnedFallbackClips.Add(cacheKey))
            GD.PushWarning($"[FirstPersonAnimator] missing {warnArmedFolder} locomotion clip for '{cacheKey}'; falling back to h2h.");
        if (resolved is not null && PlayerAnimator.LoadPlayerClip(resolved) is { } clip)
        {
            if (loop) clip.LoopMode = Animation.LoopModeEnum.Linear;
            _lib.AddAnimation(cacheKey, clip);
            return cacheKey;
        }
        return !string.IsNullOrEmpty(fallback) && _lib.HasAnimation(fallback) ? fallback :
            string.IsNullOrEmpty(fallback) ? "" : "idle";
    }

    private void OnJumped()
    {
        if (!IsInstanceValid(_tree) || !UsesArms(_pipBoyPauseActive)) return;
        _tree.Set(ParamLandRequest, (int)AnimationNodeOneShot.OneShotRequest.Abort);
        _tree.Set(ParamJumpRequest, (int)AnimationNodeOneShot.OneShotRequest.Fire);
        _forceTreeAdvance = true;
        _airTime = AirDelay;
    }

    private float _lastMove = float.NaN;
    private float _lastSprint = float.NaN;
    private float _lastAir = float.NaN;
    private float _lastAim = float.NaN;
    private float _lastPipBoy = float.NaN;
    private float _lastRecoil = float.NaN;
    private bool? _lastShowArms;
    private bool _pipBoyPauseActive;
    private readonly List<Node3D> _hiddenDuringPipBoy = new();
    private double _treeAccum;
    private bool _forceTreeAdvance = true;

    private void SetTreeFloatIfChanged(StringName param, float value, ref float last)
    {
        if (MathF.Abs(value - last) <= 1e-5f) return;
        last = value;
        _tree.Set(param, value);
    }

    public override void _Process(double delta)
    {
        if (!IsInstanceValid(_arms) || !IsInstanceValid(_tree) || !IsInstanceValid(_body) || !IsInstanceValid(_skeleton)) return;
        bool pipBoyOpen = _view.IsPipBoyOpen?.Invoke() == true;
        bool pipBoyActive = pipBoyOpen || _upperBody.PipBoyBlend > 0.01f;
        SyncPipBoyPauseMode(pipBoyActive);
        if (GetTree().Paused && !pipBoyActive) return;
        if (!pipBoyActive) _weaponAttachment.Sync(_skeleton, _view.WeaponKey?.Invoke(), _view.IsWeaponDrawn(), _view.WeaponMods?.Invoke());
        bool showArms = UsesArms(pipBoyActive);
        if (_lastShowArms != showArms)
        {
            _lastShowArms = showArms;
            if (_arms.Visible != showArms) _arms.Visible = showArms;
            if (_tree.Active != showArms) _tree.Active = showArms;
            if (showArms) _forceTreeAdvance = true;
        }
        if (!showArms) return;

        float dt = (float)delta;
        float k = 1f - Mathf.Exp(-BlendSharpness * dt);
        if (!GetTree().Paused)
        {
            SyncWeaponTypeClips();

            if (_body.IsOnFloor())
            {
                if (_airTime >= LandAfterAirTime)
                {
                    _tree.Set(ParamLandRequest, (int)AnimationNodeOneShot.OneShotRequest.Fire);
                    _forceTreeAdvance = true;
                }
                _airTime = 0f;
            }
            else _airTime += dt;

            _move = Mathf.Lerp(_move, _view.PlanarSpeed() > 0.2f ? _view.SpeedRatio() : 0f, k);
            _sprint = Mathf.Lerp(_sprint, (_view.Mode() == MoveMode.Sprint) ? 1f : 0f, k);
            _air = Mathf.Lerp(_air, _airTime > AirDelay ? 1f : 0f, k);
            SetTreeFloatIfChanged(ParamMovingBlend, _move, ref _lastMove);
            SetTreeFloatIfChanged(ParamSprintingBlend, _sprint, ref _lastSprint);
            SetTreeFloatIfChanged(ParamAirborneBlend, _air, ref _lastAir);
        }

        var upperTargets = PlayerUpperBodyState.ComputeTargets(
            _view.IsWeaponDrawn(),
            _view.IsAiming?.Invoke() == true,
            pipBoyOpen,
            _view.IsSwimming(),
            _view.IsCharGenCameraActive());
        _upperBody.Step(dt, BlendSharpness, upperTargets);
        SetTreeFloatIfChanged(ParamAimBlend, _upperBody.AimBlend, ref _lastAim);
        SetTreeFloatIfChanged(ParamPipBoyBlend, _upperBody.PipBoyBlend, ref _lastPipBoy);
        SetTreeFloatIfChanged(ParamRecoilAdd, _upperBody.RecoilAdd, ref _lastRecoil);

        AdvanceArmsTree(delta);
    }

    private void SyncPipBoyPauseMode(bool pipBoyOpen)
    {
        if (_pipBoyPauseActive == pipBoyOpen) return;
        _pipBoyPauseActive = pipBoyOpen;
        var mode = pipBoyOpen ? ProcessModeEnum.Always : ProcessModeEnum.Inherit;
        _arms.ProcessMode = mode;
        _skeleton.ProcessMode = mode;
        if (_hideWeaponForAction && !IsActionActive && !pipBoyOpen)
        {
            _hideWeaponForAction = false;
            _animObject.Hide();
            RestoreHiddenWeapons();
        }
        if (pipBoyOpen)
        {
            _hideWeaponForAction = false;
            _animObject.Hide();
            if (UsesArms(pipBoyOpen))
            {
                _arms.Visible = true;
                _tree.Active = true;
                _lastShowArms = true;
            }
            _forceTreeAdvance = true;
            HideWeaponsDuringPipBoy();
            return;
        }
        RestoreHiddenWeapons();
    }

    private void HideWeaponsDuringPipBoy()
    {
        RestoreHiddenWeapons();
        int count = _skeleton.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            if (_skeleton.GetChild(i) is BoneAttachment3D { Visible: true } attach
                && !string.Equals(attach.Name, PipBoyWearable.AttachmentNodeName, StringComparison.Ordinal)
                && !string.Equals(attach.Name, ActorAnimObjectAttachment.AttachmentName, StringComparison.Ordinal))
            {
                attach.Visible = false;
                _hiddenDuringPipBoy.Add(attach);
            }
        }
    }

    private void RestoreHiddenWeapons()
    {
        for (int i = 0; i < _hiddenDuringPipBoy.Count; i++)
        {
            if (IsInstanceValid(_hiddenDuringPipBoy[i]))
                _hiddenDuringPipBoy[i].Visible = true;
        }
        _hiddenDuringPipBoy.Clear();
    }

    private void AdvanceArmsTree(double delta)
    {
        bool active = _move > 0.01f || _sprint > 0.01f || _air > 0.01f
            || _upperBody.AimBlend > 0.01f || _upperBody.PipBoyBlend > 0.01f || _upperBody.RecoilAdd > 0.01f || IsAttacking || IsActionActive;
        if (!PlayerAnimationCadence.TryConsume(ref _treeAccum, delta, PlayerAnimationCadence.ArmsInterval(active), _forceTreeAdvance, out double treeStep))
            return;
        _forceTreeAdvance = false;
        _tree.Advance(treeStep);
        _attackAwaitingAdvance = false;
        _actionAwaitingAdvance = false;
        if (_hideWeaponForAction && !IsActionActive && !_pipBoyPauseActive)
        {
            _hideWeaponForAction = false;
            _animObject.Hide();
            RestoreHiddenWeapons();
        }
        _arms.Transform = new Transform3D(_cameraRest, Vector3.Zero) * _skeleton.GetBoneGlobalPose(_cameraBone).AffineInverse();
    }
}
