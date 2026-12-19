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

    private PlayerAnimationView _view = null!;
    private CharacterBody3D _body = null!;
    private readonly Action _jump;
    private readonly Action _attack;
    private readonly Action<PlayerWeaponAnimEvent> _weaponAnim;
    private readonly PlayerUpperBodyState _upperBody = new();
    private Node3D _arms = null!;
    private Skeleton3D _skeleton = null!;
    private AnimationTree _tree = null!;
    private AnimationLibrary _lib = null!;
    private string _clipDir = ClipDir;
    private AnimationNodeBlendTree _graph = null!;
    private int _cameraBone;
    private Basis _cameraRest;
    private float _move, _sprint, _air, _airTime;
    private int? _weaponAnimType;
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
            Name = "Animator", _view = view, _body = view.Body, _arms = arms, _clipDir = clipDir, _skeleton = skeleton, _lib = lib,
            _cameraBone = cameraBone, _cameraRest = skeleton.GetBoneGlobalRest(cameraBone).Basis,
        };
        animator._tree = new AnimationTree { Name = "ArmsTree", TreeRoot = animator.BuildGraph() };
        animator._tree.AddAnimationLibrary("", lib);
        arms.AddChild(animator._tree);
        arms.AddChild(animator);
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

    public bool IsAttacking => IsInstanceValid(_tree) && _tree.Get("parameters/attackshot/active").AsBool();

    private bool UsesArms() => (_view.CameraName() is "FirstPerson" or "IronSights") && !_view.IsSwimming() && PlayerControlLock.Current.ShowFirstPersonGeometry;

    public void Attack()
    {
        if (SwingsOnPress()) FireAttack(scaleToWeaponFire: false);
    }

    private bool SwingsOnPress() => PlayerWeaponClipResolver.SwingsOnPress(_view.WeaponKey?.Invoke(), _view.WeaponAnimationType?.Invoke());

    private void FireAttack(bool scaleToWeaponFire)
    {
        if (!IsInstanceValid(_tree) || !IsInstanceValid(_lib) || !IsInstanceValid(_graph) || !UsesArms() || IsAttacking) return;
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
        _tree.Set("parameters/attackshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
    }

    private void OnWeaponAnim(PlayerWeaponAnimEvent kind)
    {
        if (!IsInstanceValid(_tree) || !IsInstanceValid(_lib) || !IsInstanceValid(_graph) || !UsesArms()) return;
        if (kind == PlayerWeaponAnimEvent.Fire)
        {
            _upperBody.TriggerRecoil(1f);
            FireAttack(scaleToWeaponFire: SwingsOnPress());
            return;
        }
        bool isPipBoy = kind is PlayerWeaponAnimEvent.PipBoyRaise or PlayerWeaponAnimEvent.PipBoyLower;
        int? animType = _view.WeaponAnimationType?.Invoke();
        IReadOnlyList<string> folders = isPipBoy
            ? PlayerWeaponClipResolver.PipBoyFolderCandidates()
            : PlayerWeaponClipResolver.WeaponFolders(animType);
        string key = isPipBoy ? $"pipboy_{kind}" : $"wpn_{PlayerWeaponClipResolver.PrimaryFolder(animType)}_{kind}";
        string clip = ResolveFolderLibraryClip(
            key,
            folders,
            PlayerWeaponClipResolver.ActionClipNames(kind, firstPerson: true),
            loop: false,
            fallback: "");
        if (string.IsNullOrEmpty(clip) || !_lib.HasAnimation(clip)) return;
        ((AnimationNodeAnimation)_graph.GetNode("action")).Animation = clip;
        PlayerWeaponClipEvents.ApplyWeaponClipSpeed(_graph, _lib, "action", kind, _view.ClipSeconds);
        _tree.Set("parameters/actionshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
    }

    private void SyncWeaponTypeClips()
    {
        int? current = _view.WeaponAnimationType?.Invoke();
        if (current == _weaponAnimType) return;
        _weaponAnimType = current;
        string aimClip = ResolveWeaponLibraryClip("aim", current, PlayerWeaponClipResolver.AimIdleClipNames(true), loop: true, fallback: "idle");
        string recoilClip = ResolveWeaponLibraryClip("recoil", current, PlayerWeaponClipResolver.RecoilClipNames(true), loop: false, fallback: "attacka");
        ((AnimationNodeAnimation)_graph.GetNode("aim")).Animation = aimClip;
        ((AnimationNodeAnimation)_graph.GetNode("recoil")).Animation = recoilClip;
        PlayerWeaponClipEvents.ResetClipTimeline(_graph, "action");
        PlayerWeaponClipEvents.ResetClipTimeline(_graph, "attack");
    }

    private string ResolveWeaponLibraryClip(string suffix, int? animType, IReadOnlyList<string> clipNames, bool loop, string fallback)
    {
        string key = $"wpn_{PlayerWeaponClipResolver.PrimaryFolder(animType)}_{suffix}";
        return ResolveFolderLibraryClip(key, PlayerWeaponClipResolver.WeaponFolders(animType), clipNames, loop, fallback);
    }

    private string ResolveFolderLibraryClip(string cacheKey, IReadOnlyList<string> folders, IReadOnlyList<string> clipNames, bool loop, string fallback)
    {
        if (_lib.HasAnimation(cacheKey)) return cacheKey;
        string? resolved = PlayerWeaponClipResolver.ResolveFirstExisting(
            _clipDir,
            folders,
            clipNames,
            path => ResourceLoader.Exists(AssetCachePaths.OnDisk(path)));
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
        if (!IsInstanceValid(_tree) || !UsesArms()) return;
        _tree.Set("parameters/landshot/request", (int)AnimationNodeOneShot.OneShotRequest.Abort);
        _tree.Set("parameters/jumpshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
        _airTime = AirDelay;
    }

    public override void _Process(double delta)
    {
        if (!IsInstanceValid(_arms) || !IsInstanceValid(_tree) || !IsInstanceValid(_body) || !IsInstanceValid(_skeleton)) return;
        _arms.Visible = UsesArms();
        _tree.Active = _arms.Visible;
        if (!_arms.Visible) return;

        float dt = (float)delta;
        float k = 1f - Mathf.Exp(-BlendSharpness * dt);
        SyncWeaponTypeClips();

        if (_body.IsOnFloor())
        {
            if (_airTime >= LandAfterAirTime)
                _tree.Set("parameters/landshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
            _airTime = 0f;
        }
        else _airTime += dt;

        _move = Mathf.Lerp(_move, _view.PlanarSpeed() > 0.2f ? _view.SpeedRatio() : 0f, k);
        _sprint = Mathf.Lerp(_sprint, (_view.Mode() == MoveMode.Sprint) ? 1f : 0f, k);
        _air = Mathf.Lerp(_air, _airTime > AirDelay ? 1f : 0f, k);
        _tree.Set("parameters/moving/blend_amount", _move);
        _tree.Set("parameters/sprinting/blend_amount", _sprint);
        _tree.Set("parameters/airborne/blend_amount", _air);

        var upperTargets = PlayerUpperBodyState.ComputeTargets(
            _view.IsWeaponDrawn(),
            _view.IsAiming?.Invoke() == true,
            _view.IsPipBoyOpen?.Invoke() == true,
            _view.IsSwimming(),
            _view.IsCharGenCameraActive());
        _upperBody.Step(dt, BlendSharpness, upperTargets);
        _tree.Set("parameters/aimblend/blend_amount", _upperBody.AimBlend);
        _tree.Set("parameters/pipboyblend/blend_amount", _upperBody.PipBoyBlend);
        _tree.Set("parameters/recoiladd/add_amount", _upperBody.RecoilAdd);

        _arms.Transform = new Transform3D(_cameraRest, Vector3.Zero) * _skeleton.GetBoneGlobalPose(_cameraBone).AffineInverse();
    }
}
