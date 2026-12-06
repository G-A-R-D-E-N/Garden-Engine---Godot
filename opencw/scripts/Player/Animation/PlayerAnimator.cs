using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

internal sealed record PlayerAnimationView(
    CharacterBody3D Body,
    Func<MoveMode> Mode,
    Func<float> SpeedRatio,
    Func<Vector2> MoveDirection,
    Func<Vector2> PlanarVelocity,
    Func<bool> IsWalking,
    Func<bool> IsSwimming,
    Func<float> ActionPoints,
    Func<bool> CanAttack,
    Func<bool> IsWeaponDrawn,
    Func<bool> IsCharGenCameraActive,
    Func<float> CrouchBlend,
    Func<string> CameraName,
    Func<string> BodySex,
    Func<MoveDriver, bool> DriveMovement,
    Action<Action, Action?, Action> Subscribe,
    Action<Action, Action?, Action> Unsubscribe,
    Func<bool>? IsAiming = null,
    Func<bool>? IsPipBoyOpen = null,
    Func<bool>? IsReloading = null,
    Func<int?>? WeaponAnimationType = null,
    Action<Action<PlayerWeaponAnimEvent>>? SubscribeWeaponAnim = null,
    Action<Action<PlayerWeaponAnimEvent>>? UnsubscribeWeaponAnim = null)
{
    public float PlanarSpeed() => (float)new Vector2((float)Body.Velocity.X, (float)Body.Velocity.Z).Length();
}

public partial class PlayerAnimator : Node
{
    public const string ClipFolder = NpcIdle.HumanClipFolder;
    public static string ClipDir => AssetCachePaths.Resolve(ClipFolder);

    private const float D = 0.70710677f;
    private static readonly (string Suffix, Vector2 Pos)[] Directions =
    {
        ("Forward", new Vector2(0, 1)), ("Backward", new Vector2(0, -1)),
        ("Left", new Vector2(-1, 0)), ("Right", new Vector2(1, 0)),
        ("ForwardLeft", new Vector2(-D, D)), ("ForwardRight", new Vector2(D, D)),
        ("BackwardLeft", new Vector2(-D, -D)), ("BackwardRight", new Vector2(D, -D)),
    };

    [Export] public float BlendSharpness = 10f;
    [Export] public float AirDelay = 0.15f;
    [Export] public float LandAfterAirTime = 0.3f;
    [Export] public double TurnThreshold = Mathf.Pi / 3.0;
    [Export] public float MoveFaceSharpness = 12f;

    private PlayerAnimationView _view = null!;
    private CharacterBody3D _body = null!;
    private readonly Action _jump;
    private readonly Action _attack;
    private readonly Action<PlayerWeaponAnimEvent> _weaponAnim;
    private readonly PlayerUpperBodyState _upperBody = new();
    private Skeleton3D _skeleton = null!;
    private AnimationTree _tree = null!;
    private AnimationLibrary _lib = null!;
    private string _clipDir = ClipDir;
    private Vector2 _blend;
    private float _gait, _sprint, _sneak, _air, _airTime;
    private Node3D _model = null!;
    private AnimationNodeBlendTree _graph = null!;
    private AnimationNodeAnimation _walkIdle = null!;
    private AnimationNodeAnimation _runIdle = null!;
    private string _standingIdle = PlayerFallbackClips.Required;
    private int? _weaponAnimType;
    private double _lastYaw, _lag, _turnRate;
    private bool _inPlaceJump;
    private bool _nextAttackB;
    private readonly HashSet<string> _missing = [];

    public bool Seated { get; set; }

    internal AnimationLibrary LoadedLibrary => _lib;

    public PlayerAnimator()
    {
        _jump = OnJumped;
        _attack = Attack;
        _weaponAnim = OnWeaponAnim;
    }

    internal static PlayerAnimator? Attach(PlayerAnimationView view, Node3D model, string? clipDir = null, Animation? requiredIdle = null, AnimationLibrary? retained = null)
    {
        clipDir ??= ClipDir;
        var skeleton = model.GetNodeOrNull<Skeleton3D>("Skeleton3D");
        if (skeleton == null)
        {
            GD.PushWarning($"[PlayerAnimator] {model.Name} has no Skeleton3D child; not animating it.");
            return null;
        }

        var lib = new AnimationLibrary();
        bool isFemale = string.Equals(view.BodySex(), PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase);
        var neutralIdle = LoadNeutralIdle(isFemale);
        if (neutralIdle is not null)
        {
            neutralIdle.LoopMode = Animation.LoopModeEnum.Linear;
            lib.AddAnimation(PlayerFallbackClips.NeutralIdle, neutralIdle);
        }
        var idle = requiredIdle ?? LoadClip(clipDir + PlayerFallbackClips.Required + ".res") ?? neutralIdle;
        if (idle is null)
        {
            GD.PushWarning($"[PlayerAnimator] Core clip {clipDir}{PlayerFallbackClips.Required}.res is missing; convert the H2H animations first.");
            return null;
        }
        idle.LoopMode = Animation.LoopModeEnum.Linear;
        lib.AddAnimation(PlayerFallbackClips.Required, idle);
        if (retained is not null)
            foreach (var name in retained.GetAnimationList())
            {
                string clipName = name.ToString();
                if (clipName != PlayerFallbackClips.Required && clipName != PlayerFallbackClips.NeutralIdle && retained.GetAnimation(name) is { } clip)
                    lib.AddAnimation(name, clip);
            }
        var missing = new HashSet<string>();
        foreach (var name in new[] { "SneakIdle", "WalkForward", "RunForward" })
            AddClip(lib, clipDir, name, loop: true, missing);

        foreach (var tree in model.FindChildren("*", "AnimationTree", true, false))
            ((AnimationTree)tree).Active = false;

        var animator = new PlayerAnimator { Name = "Animator", _view = view, _body = view.Body, _skeleton = skeleton, _lib = lib, _model = model, _clipDir = clipDir, _lastYaw = view.Body.Rotation.Y };
        animator._missing.UnionWith(missing);
        animator._tree = new AnimationTree
        {
            Name = "LocomotionTree",
            Active = true,
            RootMotionTrack = new NodePath("Skeleton3D:Root"),
            TreeRoot = animator.BuildGraph(),
        };
        animator._tree.AddAnimationLibrary("", lib);
        animator.SyncProcessMode(view.IsCharGenCameraActive());
        model.AddChild(animator._tree);
        model.AddChild(animator);
        animator.ApplyInitialPose();
        view.Subscribe(animator._jump, null, animator._attack);
        view.SubscribeWeaponAnim?.Invoke(animator._weaponAnim);
        return animator;
    }

    public void SyncProcessMode(bool charGenActive)
    {
        var mode = PlayerFallbackClips.ShouldProcessWhilePaused(charGenActive)
            ? ProcessModeEnum.Always
            : ProcessModeEnum.Inherit;
        ProcessMode = mode;
        if (IsInstanceValid(_tree))
            _tree.ProcessMode = mode;
        if (IsInstanceValid(_model) && _model.GetNodeOrNull<Skeleton3D>("Skeleton3D") is { } skeleton)
            skeleton.ProcessMode = mode;
    }

    private void ApplyInitialPose()
    {
        UpdateStandingIdle();
        foreach (var space in new[] { "walk", "run", "sneak", "sneakrun" })
            _tree.Set($"parameters/{space}/blend_position", Vector2.Zero);
        _tree.Set("parameters/gait/blend_amount", 0f);
        _tree.Set("parameters/sneakgait/blend_amount", 0f);
        _tree.Set("parameters/swimming/blend_amount", 0f);
        _tree.Set("parameters/swimmove/blend_amount", 0f);
        _tree.Set("parameters/sprinting/blend_amount", 0f);
        _tree.Set("parameters/sneaking/blend_amount", 0f);
        _tree.Set("parameters/airborne/blend_amount", 0f);
        _tree.Set("parameters/aimblend/blend_amount", 0f);
        _tree.Set("parameters/pipboyblend/blend_amount", 0f);
        _tree.Set("parameters/recoiladd/add_amount", 0f);
        _tree.Advance(0.0);
    }

    private static Animation? LoadNeutralIdle(bool female)
    {
        string entry = PlayerFallbackClips.RelaxedIdleEntry(female);
        string path = NpcIdle.ClipPath(entry);
        if (LoadClip(path) is { } existing) return existing;
        if (ToolPaths.Fallout4Root() is { } fo4)
        {
            string dataDir = Path.Combine(fo4, "Data");
            GameLoader.EnsureAssetRoots(dataDir);
            NpcIdle.Ensure([(entry, true)], ActorRigAssembly.HumanSkeletonEntry, dataDir, Path.GetTempPath());
            if (LoadClip(path) is { } converted) return converted;
        }
        if (female)
        {
            string malePath = NpcIdle.ClipPath(PlayerFallbackClips.RelaxedIdleEntry(false));
            if (LoadClip(malePath) is { } maleExisting) return maleExisting;
        }
        return null;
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

    private readonly UnloadableClipStamps _unloadable = new();

    public bool LateClipsAvailable => _missing.Any(CanLoadNow);

    // Constraint: a file that exists but is not a usable Animation is retried only after its modified time or length changes, so the 5s retry never re-reads it.
    private bool CanLoadNow(string path)
    {
        var (modified, length) = StampOf(path);
        if (_unloadable.IsKnownBad(path, modified, length)) return false;
        if (LoadClip(path) != null) return true;
        _unloadable.Record(path, modified, length);
        return false;
    }

    internal static (ulong Modified, ulong Length) StampOf(string path) =>
        UnloadableClipStamps.Stat(ProjectSettings.GlobalizePath(AssetCachePaths.OnDisk(path)));

    public void Detach()
    {
        _model.RemoveChild(_tree);
        _tree.QueueFree();
        _model.RemoveChild(this);
        QueueFree();
    }

    private static bool AddClip(AnimationLibrary lib, string dir, string name, bool loop, HashSet<string>? missing = null)
    {
        if (lib.HasAnimation(name)) return true;
        string path = dir + name + ".res";
        if (LoadClip(path) is not { } clip)
        {
            missing?.Add(path);
            return false;
        }
        if (loop) clip.LoopMode = Animation.LoopModeEnum.Linear;
        lib.AddAnimation(name, clip);
        return true;
    }

    internal static Animation? LoadClip(string path)
    {
        path = AssetCachePaths.OnDisk(path);
        if (!ResourceLoader.Exists(path)) return null;
        try { return ResourceLoader.Load<Animation>(path, "", ResourceLoader.CacheMode.Ignore); }
        catch (Exception error) when (error is InvalidCastException or InvalidOperationException) { return null; }
    }

    private AnimationNodeBlendTree BuildGraph()
    {
        var g = _graph = new AnimationNodeBlendTree();
        _standingIdle = PlayerFallbackClips.StandingIdleClip(
            _view.IsWeaponDrawn(),
            _view.IsCharGenCameraActive(),
            _lib.HasAnimation(PlayerFallbackClips.NeutralIdle));
        g.AddNode("walk", Space(_standingIdle, "Walk", out _walkIdle));
        g.AddNode("run", Space(_standingIdle, "Run", out _runIdle));
        g.AddNode("sneak", Space("SneakIdle", "SneakWalk", out _));
        g.AddNode("sneakrun", Space("SneakIdle", "SneakRun", out _));
        g.AddNode("sprint", Clip("SprintForward", PlayerFallbackClips.FirstAvailable(clip => _lib.HasAnimation(clip), "RunForward", "WalkForward"), loop: true));
        g.AddNode("fall", Clip("JumpRunFall", "Idle", loop: true));
        g.AddNode("jump", Clip("JumpRun", "Idle", loop: false));
        g.AddNode("land", Clip("JumpRunLand", "Idle", loop: false));
        g.AddNode("turn", Clip("RelaxedTurnInPlaceLeft90_NonLooping", "Idle", loop: false));
        g.AddNode("attack", Clip("AttackStandingA", "Idle", loop: false));
        AddClip(_lib, _clipDir, "AttackStandingB", loop: false, _missing);
        _weaponAnimType = _view.WeaponAnimationType?.Invoke();
        string aimClip = ResolveWeaponLibraryClip("aim", _weaponAnimType, PlayerWeaponClipResolver.AimIdleClipNames(false), loop: true, fallback: _standingIdle);
        string pipBoyClip = ResolveFolderLibraryClip("pipboy_idle", PlayerWeaponClipResolver.PipBoyFolderCandidates(), PlayerWeaponClipResolver.PipBoyIdleClipNames(false), loop: true, fallback: _standingIdle);
        string recoilClip = ResolveWeaponLibraryClip("recoil", _weaponAnimType, PlayerWeaponClipResolver.RecoilClipNames(false), loop: false, fallback: "AttackStandingA");
        g.AddNode("aim", new AnimationNodeAnimation { Animation = aimClip });
        g.AddNode("pipboy", new AnimationNodeAnimation { Animation = pipBoyClip });
        g.AddNode("recoil", new AnimationNodeAnimation { Animation = recoilClip });
        g.AddNode("action", new AnimationNodeAnimation { Animation = _standingIdle });
        string swimDir = AssetCachePaths.Resolve("meshes/actors/character/animations/mt/neutral/");
        AddClip(_lib, swimDir, "SwimIdle", loop: true, _missing);
        AddClip(_lib, swimDir, "SwimForward", loop: true, _missing);
        g.AddNode("swimidle", new AnimationNodeAnimation { Animation = _lib.HasAnimation("SwimIdle") ? "SwimIdle" : "Idle" });
        g.AddNode("swimforward", new AnimationNodeAnimation { Animation = _lib.HasAnimation("SwimForward") ? "SwimForward" : "Idle" });
        foreach (var name in new[] { "JumpInPlace", "JumpInPlaceFall", "JumpInPlaceLand", "RelaxedTurnInPlaceRight90_NonLooping",
                                     "RelaxedTurnInPlaceLeft180_NonLooping", "RelaxedTurnInPlaceRight180_NonLooping" })
            AddClip(_lib, _clipDir, name, loop: name == "JumpInPlaceFall", _missing);

        var aimBlend = new AnimationNodeBlend2();
        var pipBoyBlend = new AnimationNodeBlend2();
        var recoilAdd = new AnimationNodeAdd2();
        var attackShot = new AnimationNodeOneShot { FadeInTime = 0.05, FadeOutTime = 0.15 };
        var actionShot = new AnimationNodeOneShot { FadeInTime = 0.08, FadeOutTime = 0.15 };
        UpperBodyBoneMask.ApplyToNode(aimBlend, _skeleton);
        UpperBodyBoneMask.ApplyToNode(pipBoyBlend, _skeleton);
        UpperBodyBoneMask.ApplyToNode(recoilAdd, _skeleton);
        UpperBodyBoneMask.ApplyToNode(attackShot, _skeleton);
        UpperBodyBoneMask.ApplyToNode(actionShot, _skeleton);

        g.AddNode("gait", new AnimationNodeBlend2());
        g.AddNode("sprinting", new AnimationNodeBlend2());
        g.AddNode("sneaking", new AnimationNodeBlend2());
        g.AddNode("sneakgait", new AnimationNodeBlend2());
        g.AddNode("swimmove", new AnimationNodeBlend2());
        g.AddNode("swimming", new AnimationNodeBlend2());
        g.AddNode("airborne", new AnimationNodeBlend2());
        g.AddNode("jumpshot", new AnimationNodeOneShot { FadeInTime = 0.05, FadeOutTime = 0.25 });
        g.AddNode("landshot", new AnimationNodeOneShot { FadeInTime = 0.05, FadeOutTime = 0.2 });
        g.AddNode("turnshot", new AnimationNodeOneShot { FadeInTime = 0.15, FadeOutTime = 0.25 });
        g.AddNode("aimblend", aimBlend);
        g.AddNode("pipboyblend", pipBoyBlend);
        g.AddNode("recoiladd", recoilAdd);
        g.AddNode("attackshot", attackShot);
        g.AddNode("actionshot", actionShot);

        g.ConnectNode("gait", 0, "walk");
        g.ConnectNode("gait", 1, "run");
        g.ConnectNode("sprinting", 0, "gait");
        g.ConnectNode("sprinting", 1, "sprint");
        g.ConnectNode("sneaking", 0, "sprinting");
        g.ConnectNode("sneakgait", 0, "sneak");
        g.ConnectNode("sneakgait", 1, "sneakrun");
        g.ConnectNode("sneaking", 1, "sneakgait");
        g.ConnectNode("airborne", 0, "sneaking");
        g.ConnectNode("airborne", 1, "fall");
        g.ConnectNode("jumpshot", 0, "airborne");
        g.ConnectNode("jumpshot", 1, "jump");
        g.ConnectNode("landshot", 0, "jumpshot");
        g.ConnectNode("landshot", 1, "land");
        g.ConnectNode("turnshot", 0, "landshot");
        g.ConnectNode("turnshot", 1, "turn");
        g.ConnectNode("swimmove", 0, "swimidle");
        g.ConnectNode("swimmove", 1, "swimforward");
        g.ConnectNode("swimming", 0, "turnshot");
        g.ConnectNode("swimming", 1, "swimmove");
        g.ConnectNode("aimblend", 0, "swimming");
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

    private AnimationNodeBlendSpace2D Space(string idle, string prefix, out AnimationNodeAnimation idleNode)
    {
        var space = new AnimationNodeBlendSpace2D();
        idleNode = Clip(idle, PlayerFallbackClips.Required, loop: true);
        space.AddBlendPoint(idleNode, Vector2.Zero, -1, "Idle");
        string fallback = AddClip(_lib, _clipDir, prefix + "Forward", loop: true, _missing) ? prefix + "Forward" : PlayerFallbackClips.FirstAvailable(clip => _lib.HasAnimation(clip), idle);
        foreach (var (suffix, pos) in Directions)
            space.AddBlendPoint(Clip(prefix + suffix, fallback, loop: true), pos, -1, suffix);
        return space;
    }

    private void UpdateStandingIdle()
    {
        string targetIdle = PlayerFallbackClips.StandingIdleClip(
            _view.IsWeaponDrawn(),
            _view.IsCharGenCameraActive(),
            _lib.HasAnimation(PlayerFallbackClips.NeutralIdle));
        if (targetIdle == _standingIdle) return;
        _standingIdle = targetIdle;
        _walkIdle.Animation = targetIdle;
        _runIdle.Animation = targetIdle;
    }

    private AnimationNodeAnimation Clip(string name, string fallback, bool loop) =>
        new() { Animation = AddClip(_lib, _clipDir, name, loop, _missing) ? name : fallback };

    private void SetClip(string node, string name, string fallback)
    {
        ((AnimationNodeAnimation)_graph.GetNode(node)).Animation = _lib.HasAnimation(name) ? name : fallback;
    }

    private void OnJumped()
    {
        _inPlaceJump = _view.PlanarSpeed() < 0.5f;
        string kind = _inPlaceJump ? "JumpInPlace" : "JumpRun";
        SetClip("jump", kind, "Idle");
        SetClip("fall", kind + "Fall", "JumpRunFall");
        SetClip("land", kind + "Land", "JumpRunLand");
        _tree.Set("parameters/landshot/request", (int)AnimationNodeOneShot.OneShotRequest.Abort);
        _tree.Set("parameters/jumpshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
        _airTime = AirDelay;
    }

    private void Attack()
    {
        if (_tree.Get("parameters/attackshot/active").AsBool()) return;
        string fallback = _nextAttackB && _lib.HasAnimation("AttackStandingB") ? "AttackStandingB" : "AttackStandingA";
        string clip = ResolveWeaponLibraryClip(
            _nextAttackB ? "fire_b" : "fire_a",
            _view.WeaponAnimationType?.Invoke(),
            PlayerWeaponClipResolver.ActionClipNames(PlayerWeaponAnimEvent.Fire, firstPerson: false, alternateAttack: _nextAttackB),
            loop: false,
            fallback: fallback);
        if (!_lib.HasAnimation(clip)) return;
        SetClip("attack", clip, PlayerFallbackClips.Required);
        _nextAttackB = !_nextAttackB;
        _tree.Set("parameters/attackshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
    }

    private void OnWeaponAnim(PlayerWeaponAnimEvent kind)
    {
        if (kind == PlayerWeaponAnimEvent.Fire)
        {
            _upperBody.TriggerRecoil(1f);
            Attack();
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
            PlayerWeaponClipResolver.ActionClipNames(kind, firstPerson: false),
            loop: false,
            fallback: "");
        if (string.IsNullOrEmpty(clip) || !_lib.HasAnimation(clip)) return;
        SetClip("action", clip, _standingIdle);
        _tree.Set("parameters/actionshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
    }

    private void SyncWeaponTypeClips()
    {
        int? current = _view.WeaponAnimationType?.Invoke();
        if (current == _weaponAnimType) return;
        _weaponAnimType = current;
        string aimClip = ResolveWeaponLibraryClip("aim", current, PlayerWeaponClipResolver.AimIdleClipNames(false), loop: true, fallback: _standingIdle);
        string recoilClip = ResolveWeaponLibraryClip("recoil", current, PlayerWeaponClipResolver.RecoilClipNames(false), loop: false, fallback: "AttackStandingA");
        SetClip("aim", aimClip, _standingIdle);
        SetClip("recoil", recoilClip, PlayerFallbackClips.Required);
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
        if (resolved is not null && LoadClip(resolved) is { } clip)
        {
            if (loop) clip.LoopMode = Animation.LoopModeEnum.Linear;
            _lib.AddAnimation(cacheKey, clip);
            return cacheKey;
        }
        return !string.IsNullOrEmpty(fallback) && _lib.HasAnimation(fallback) ? fallback :
            string.IsNullOrEmpty(fallback) ? "" : PlayerFallbackClips.Required;
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        float k = 1f - Mathf.Exp(-BlendSharpness * dt);
        UpdateStandingIdle();
        SyncWeaponTypeClips();

        Vector2 planar = _view.PlanarVelocity();
        Vector2 target = planar.LengthSquared() > 0.0001f ? planar.Normalized() * _view.SpeedRatio() : Vector2.Zero;
        _blend = _blend.Lerp(target, k);

        bool grounded = _body.IsOnFloor() || _view.IsSwimming() || _view.IsCharGenCameraActive();
        if (grounded)
        {
            if (_airTime >= LandAfterAirTime)
                _tree.Set("parameters/landshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
            _airTime = 0f;
        }
        else _airTime += dt;

        _gait = Mathf.Lerp(_gait, _view.IsWalking() ? 0f : 1f, k);
        _sprint = Mathf.Lerp(_sprint, (_view.Mode() == MoveMode.Sprint) ? 1f : 0f, k);
        _sneak = Mathf.Lerp(_sneak, Mathf.Max(_view.CrouchBlend(), (_view.Mode() == MoveMode.Sneak) ? 1f : 0f), k);
        _air = Mathf.Lerp(_air, _airTime > AirDelay ? 1f : 0f, k);

        foreach (var space in new[] { "walk", "run", "sneak", "sneakrun" })
            _tree.Set($"parameters/{space}/blend_position", _blend);
        _tree.Set("parameters/gait/blend_amount", _gait);
        _tree.Set("parameters/sneakgait/blend_amount", _gait);
        _tree.Set("parameters/swimming/blend_amount", _view.IsSwimming() ? 1f : 0f);
        _tree.Set("parameters/swimmove/blend_amount", _view.SpeedRatio());
        _tree.Set("parameters/sprinting/blend_amount", _sprint);
        _tree.Set("parameters/sneaking/blend_amount", _sneak);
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

        UpdateFacing(dt, grounded);
    }

    private void UpdateFacing(float dt, bool grounded)
    {
        if (Seated || _view.IsCharGenCameraActive())
        {
            _lag = 0.0;
            _lastYaw = _body.Rotation.Y;
            _model.Rotation = new Vector3(_model.Rotation.X, 0f, _model.Rotation.Z);
            return;
        }
        double yaw = _body.Rotation.Y;
        _lag = Mathf.Wrap(_lag - Mathf.AngleDifference(_lastYaw, yaw), -Mathf.Pi, Mathf.Pi);
        _lastYaw = yaw;

        bool turning = _tree.Get("parameters/turnshot/active").AsBool();
        bool idle = grounded && _view.PlanarSpeed() < 0.2f && _view.CameraName() != "FirstPerson";
        if (!idle)
        {
            if (turning) _tree.Set("parameters/turnshot/request", (int)AnimationNodeOneShot.OneShotRequest.FadeOut);
            _lag = Mathf.Lerp(_lag, 0f, 1f - Mathf.Exp(-MoveFaceSharpness * dt));
        }
        else if (turning)
            _lag = Mathf.MoveToward(_lag, 0f, _turnRate * dt);
        else if (Mathf.Abs(_lag) > TurnThreshold)
        {
            string side = _lag < 0f ? "Left" : "Right";
            string angle = Mathf.Abs(_lag) > Mathf.Pi * 0.75f ? "180" : "90";
            string clip = $"RelaxedTurnInPlace{side}{angle}_NonLooping";
            SetClip("turn", clip, "Idle");
            float length = _lib.HasAnimation(clip) ? (float)_lib.GetAnimation(clip).Length : 0.5f;
            _turnRate = Mathf.Abs(_lag) / Mathf.Max(0.2, length - 0.15);
            _tree.Set("parameters/turnshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
        }

        _model.Rotation = new Vector3(_model.Rotation.X, _lag, _model.Rotation.Z);
    }
}
