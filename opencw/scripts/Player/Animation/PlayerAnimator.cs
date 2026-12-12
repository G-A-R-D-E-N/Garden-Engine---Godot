using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed record PlayerMotionView
{
    public PlayerMotionView(
        Func<MoveMode> mode,
        Func<float> speedRatio,
        Func<Vector2> planarVelocity,
        Func<bool> isWalking,
        Func<Vector2> moveDirection,
        Func<float> crouchBlend)
    {
        Mode = mode;
        SpeedRatio = speedRatio;
        PlanarVelocity = planarVelocity;
        IsWalking = isWalking;
        MoveDirection = moveDirection;
        CrouchBlend = crouchBlend;
    }

    public Func<MoveMode> Mode { get; }

    public Func<float> SpeedRatio { get; }

    public Func<Vector2> PlanarVelocity { get; }

    public Func<bool> IsWalking { get; }

    public Func<Vector2> MoveDirection { get; }

    public Func<float> CrouchBlend { get; }
}

internal sealed record PlayerPoseView
{
    public PlayerPoseView(
        Func<bool> isSwimming,
        Func<string> cameraName,
        Func<string> bodySex,
        Func<bool> isCharGenCameraActive,
        Func<MoveDriver, bool> driveMovement)
    {
        IsSwimming = isSwimming;
        CameraName = cameraName;
        BodySex = bodySex;
        IsCharGenCameraActive = isCharGenCameraActive;
        DriveMovement = driveMovement;
    }

    public Func<bool> IsSwimming { get; }

    public Func<string> CameraName { get; }

    public Func<string> BodySex { get; }

    public Func<bool> IsCharGenCameraActive { get; }

    public Func<MoveDriver, bool> DriveMovement { get; }
}

internal sealed record PlayerCombatGateView
{
    public PlayerCombatGateView(
        Func<bool> canAttack,
        Func<bool> isWeaponDrawn,
        Func<bool>? isAiming,
        Func<bool>? isPipBoyOpen,
        Func<bool>? isReloading,
        Func<float> actionPoints)
    {
        CanAttack = canAttack;
        IsWeaponDrawn = isWeaponDrawn;
        IsAiming = isAiming;
        IsPipBoyOpen = isPipBoyOpen;
        IsReloading = isReloading;
        ActionPoints = actionPoints;
    }

    public Func<bool> CanAttack { get; }

    public Func<bool> IsWeaponDrawn { get; }

    public Func<bool>? IsAiming { get; }

    public Func<bool>? IsPipBoyOpen { get; }

    public Func<bool>? IsReloading { get; }

    public Func<float> ActionPoints { get; }
}

internal sealed record PlayerWeaponIdentityView
{
    public PlayerWeaponIdentityView(
        Func<int?>? animationType,
        Func<string?>? key,
        Func<UpperBodyLayerProfile>? profile)
    {
        AnimationType = animationType;
        Key = key;
        Profile = profile;
    }

    public Func<int?>? AnimationType { get; }

    public Func<string?>? Key { get; }

    public Func<UpperBodyLayerProfile>? Profile { get; }
}

internal sealed record PlayerWeaponEventView
{
    public PlayerWeaponEventView(
        Action<Action<PlayerWeaponAnimEvent>>? subscribe,
        Action<Action<PlayerWeaponAnimEvent>>? unsubscribe)
    {
        Subscribe = subscribe;
        Unsubscribe = unsubscribe;
    }

    public Action<Action<PlayerWeaponAnimEvent>>? Subscribe { get; }

    public Action<Action<PlayerWeaponAnimEvent>>? Unsubscribe { get; }
}

internal sealed record PlayerWeaponView
{
    public PlayerWeaponView(PlayerWeaponIdentityView identity, PlayerWeaponEventView handlers)
    {
        Identity = identity;
        Handlers = handlers;
    }

    public PlayerWeaponIdentityView Identity { get; }

    public PlayerWeaponEventView Handlers { get; }

    public Func<double?>? FireSeconds { get; init; }

    public Func<PlayerWeaponAnimEvent, double?>? ActionSeconds { get; init; }

    public double? ClipSeconds(PlayerWeaponAnimEvent kind)
    {
        if (kind == PlayerWeaponAnimEvent.Fire) return FireSeconds?.Invoke();
        if (kind == PlayerWeaponAnimEvent.Reload) return ActionSeconds?.Invoke(kind);
        return null;
    }
}

internal sealed record PlayerAnimationEventHandlers
{
    public PlayerAnimationEventHandlers(
        Action<Action, Action?, Action> subscribe,
        Action<Action, Action?, Action> unsubscribe)
    {
        Subscribe = subscribe;
        Unsubscribe = unsubscribe;
    }

    public Action<Action, Action?, Action> Subscribe { get; }

    public Action<Action, Action?, Action> Unsubscribe { get; }
}

internal sealed record PlayerAnimationEvents
{
    public PlayerAnimationEvents(PlayerAnimationEventHandlers handlers, Func<float> actionPoints)
    {
        Handlers = handlers;
        ActionPoints = actionPoints;
    }

    public PlayerAnimationEventHandlers Handlers { get; }

    public Func<float> ActionPoints { get; }

    public Action<Action, Action?, Action> Subscribe => Handlers.Subscribe;

    public Action<Action, Action?, Action> Unsubscribe => Handlers.Unsubscribe;
}

internal sealed record PlayerMovementView
{
    public PlayerMovementView(PlayerMotionView motion, Func<bool> isSwimming)
    {
        Motion = motion;
        IsSwimming = isSwimming;
    }

    public PlayerMotionView Motion { get; }

    public Func<bool> IsSwimming { get; }

    public Func<MoveMode> Mode => Motion.Mode;

    public Func<float> SpeedRatio => Motion.SpeedRatio;

    public Func<Vector2> MoveDirection => Motion.MoveDirection;

    public Func<Vector2> PlanarVelocity => Motion.PlanarVelocity;

    public Func<bool> IsWalking => Motion.IsWalking;

    public Func<float> CrouchBlend => Motion.CrouchBlend;
}

internal sealed record PlayerCharacterView
{
    public PlayerCharacterView(PlayerPoseView pose)
    {
        Pose = pose;
    }

    public PlayerPoseView Pose { get; }

    public Func<string> CameraName => Pose.CameraName;

    public Func<string> BodySex => Pose.BodySex;

    public Func<bool> IsCharGenCameraActive => Pose.IsCharGenCameraActive;

    public Func<MoveDriver, bool> DriveMovement => Pose.DriveMovement;

    public Func<bool> IsSwimming => Pose.IsSwimming;
}

internal sealed record PlayerCombatView
{
    public PlayerCombatView(PlayerCombatGateView gates)
    {
        Gates = gates;
    }

    public PlayerCombatGateView Gates { get; }

    public Func<bool> CanAttack => Gates.CanAttack;

    public Func<bool> IsWeaponDrawn => Gates.IsWeaponDrawn;

    public Func<bool>? IsAiming => Gates.IsAiming;

    public Func<bool>? IsPipBoyOpen => Gates.IsPipBoyOpen;

    public Func<bool>? IsReloading => Gates.IsReloading;

    public Func<float> ActionPoints => Gates.ActionPoints;
}

internal sealed record PlayerRootView
{
    public PlayerRootView(CharacterBody3D body, PlayerMovementView movement, PlayerCharacterView character, PlayerCombatView combat)
    {
        Body = body;
        Movement = movement;
        Character = character;
        Combat = combat;
    }

    public CharacterBody3D Body { get; }

    public PlayerMovementView Movement { get; }

    public PlayerCharacterView Character { get; }

    public PlayerCombatView Combat { get; }
}

internal sealed record PlayerAnimationView
{
    public PlayerAnimationView(PlayerRootView root, PlayerAnimationEvents events)
    {
        Root = root;
        Events = events;
    }

    public PlayerRootView Root { get; }

    public PlayerAnimationEvents Events { get; }

    public PlayerWeaponView? Weapon { get; init; }

    public CharacterBody3D Body => Root.Body;

    public PlayerMovementView Movement => Root.Movement;

    public PlayerCharacterView Character => Root.Character;

    public PlayerCombatView Combat => Root.Combat;

    public Func<MoveMode> Mode => Movement.Mode;

    public Func<float> SpeedRatio => Movement.SpeedRatio;

    public Func<Vector2> MoveDirection => Movement.MoveDirection;

    public Func<Vector2> PlanarVelocity => Movement.PlanarVelocity;

    public Func<bool> IsWalking => Movement.IsWalking;

    public Func<bool> IsSwimming => Movement.IsSwimming;

    public Func<float> CrouchBlend => Movement.CrouchBlend;

    public Func<float> ActionPoints => Events.ActionPoints;

    public Func<bool> CanAttack => Combat.CanAttack;

    public Func<bool> IsWeaponDrawn => Combat.IsWeaponDrawn;

    public Func<bool> IsCharGenCameraActive => Character.IsCharGenCameraActive;

    public Func<string> CameraName => Character.CameraName;

    public Func<string> BodySex => Character.BodySex;

    public Func<MoveDriver, bool> DriveMovement => Character.DriveMovement;

    public Action<Action, Action?, Action> Subscribe => Events.Subscribe;

    public Action<Action, Action?, Action> Unsubscribe => Events.Unsubscribe;

    public Func<bool>? IsAiming => Combat.IsAiming;

    public Func<bool>? IsPipBoyOpen => Combat.IsPipBoyOpen;

    public Func<bool>? IsReloading => Combat.IsReloading;

    public Func<int?>? WeaponAnimationType => Weapon?.Identity.AnimationType;

    public Func<string?>? WeaponKey => Weapon?.Identity.Key;

    public Func<UpperBodyLayerProfile>? UpperBodyProfile => Weapon?.Identity.Profile;

    public Action<Action<PlayerWeaponAnimEvent>>? SubscribeWeaponAnim => Weapon?.Handlers.Subscribe;

    public Action<Action<PlayerWeaponAnimEvent>>? UnsubscribeWeaponAnim => Weapon?.Handlers.Unsubscribe;

    public double? ClipSeconds(PlayerWeaponAnimEvent kind) => Weapon?.ClipSeconds(kind);

    public float PlanarSpeed() => (float)new Vector2((float)Body.Velocity.X, (float)Body.Velocity.Z).Length();
}

public partial class PlayerAnimator : Node, IIdleSuspendable
{
    public const string ClipFolder = NpcIdle.HumanClipFolder;
    public static string ClipDir => PlayerRigBuilder.ThirdPersonClipDir;

    private const float DiagUnit = 0.70710677f;
    private static readonly (string Suffix, Vector2 Pos)[] Directions =
    {
        ("Forward", new Vector2(0, 1)), ("Backward", new Vector2(0, -1)),
        ("Left", new Vector2(-1, 0)), ("Right", new Vector2(1, 0)),
        ("ForwardLeft", new Vector2(-DiagUnit, DiagUnit)), ("ForwardRight", new Vector2(DiagUnit, DiagUnit)),
        ("BackwardLeft", new Vector2(-DiagUnit, -DiagUnit)), ("BackwardRight", new Vector2(DiagUnit, -DiagUnit)),
    };
    private static readonly string[] CoreLocomotionClips = ["SneakIdle", "WalkForward", "RunForward"];
    private static readonly string[] ExtraLocomotionClips =
    [
        "JumpInPlace", "JumpInPlaceFall", "JumpInPlaceLand",
        "RelaxedTurnInPlaceRight90_NonLooping", "RelaxedTurnInPlaceLeft180_NonLooping", "RelaxedTurnInPlaceRight180_NonLooping",
    ];
    private static readonly StringName[] BlendSpacePositionParams =
    [
        new("parameters/walk/blend_position"),
        new("parameters/run/blend_position"),
        new("parameters/sneak/blend_position"),
        new("parameters/sneakrun/blend_position"),
    ];
    private static readonly PlayerClipSessionCache<Animation> PlayerClipCache = new();
    private static readonly HashSet<string> AttemptedNeutralIdleEntries = new(StringComparer.OrdinalIgnoreCase);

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
    private readonly PlayerLocomotionBlendState _locomotion = new();
    private readonly PlayerFacingTracker _facing = new();
    private Node3D _model = null!;
    private AnimationNodeBlendTree _graph = null!;
    private AnimationNodeAnimation _walkIdle = null!;
    private AnimationNodeAnimation _runIdle = null!;
    private string _standingIdle = PlayerFallbackClips.Required;
    private int? _weaponAnimType;
    internal UpperBodyLayerProfile CurrentProfile => _view.UpperBodyProfile?.Invoke() ?? UpperBodyLayerProfile.Unread;
    private AnimationNodeOneShot _attackShot = null!;
    private AnimationNodeOneShot _actionShot = null!;
    private bool _hasUpperBodyFilter = true;
    private UpperBodyLayerProfile? _syncedProfile;
    private double _profileFadeIn = 0.05;
    private double _profileFadeOut = 0.15;
    private bool _inPlaceJump;
    private bool _nextAttackB;
    private readonly HashSet<string> _missing = [];

    public bool Seated { get; set; }
    bool IIdleSuspendable.IdleSuspended { get => Seated; set => Seated = value; }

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
        var idle = requiredIdle ?? LoadPlayerClip(clipDir + PlayerFallbackClips.Required + ".res") ?? neutralIdle;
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
        foreach (var name in CoreLocomotionClips)
            AddClip(lib, clipDir, name, loop: true, missing);

        DeactivateAnimationTrees(model);

        var animator = new PlayerAnimator { Name = "Animator", _view = view, _body = view.Body, _skeleton = skeleton, _lib = lib, _model = model, _clipDir = clipDir };
        animator._facing.Initialize(view.Body.Rotation.Y);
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
        foreach (var param in BlendSpacePositionParams)
            _tree.Set(param, Vector2.Zero);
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
        if (LoadPlayerClip(path) is { } existing) return existing;
        if (!AttemptedNeutralIdleEntries.Contains(entry) && ToolPaths.Fallout4Root() is { } fo4)
        {
            AttemptedNeutralIdleEntries.Add(entry);
            string dataDir = Path.Combine(fo4, "Data");
            GameLoader.EnsureAssetRoots(dataDir);
            NpcIdle.Ensure([(entry, true)], ActorRigAssembly.HumanSkeletonEntry, dataDir, Path.GetTempPath());
            if (LoadPlayerClip(path, forceReload: true) is { } converted) return converted;
        }
        if (female)
        {
            string malePath = NpcIdle.ClipPath(PlayerFallbackClips.RelaxedIdleEntry(false));
            if (LoadPlayerClip(malePath) is { } maleExisting) return maleExisting;
        }
        return null;
    }

    private bool _left;

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(_body is not null && IsInstanceValid(_body));
        if (!_left || _view is null || !IsInstanceValid(_body)) return;
        _left = false;
        _view.Subscribe(_jump, null, _attack);
        _view.SubscribeWeaponAnim?.Invoke(_weaponAnim);
    }

    public override void _ExitTree()
    {
        DetachSubscriptions();
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
            DetachSubscriptions();
        base._Notification(what);
    }

    private void DetachSubscriptions()
    {
        if (_left || _view is null || !IsInstanceValid(_body)) return;
        _left = true;
        _view.Unsubscribe(_jump, null, _attack);
        _view.UnsubscribeWeaponAnim?.Invoke(_weaponAnim);
    }

    private static void DeactivateAnimationTrees(Node root)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is AnimationTree tree) tree.Active = false;
            DeactivateAnimationTrees(child);
        }
    }

    private readonly UnloadableClipStamps _unloadable = new();

    public bool LateClipsAvailable => _missing.Any(CanLoadNow);

    private bool CanLoadNow(string path)
    {
        string onDisk = ResolveOnDiskClipPath(path);
        var (modified, length) = StampOfResolved(onDisk);
        if (_unloadable.IsKnownBad(path, modified, length)) return false;
        if (PlayerClipCachePolicy.IsMissingDiskFile(onDisk, modified, length))
        {
            _unloadable.Record(path, modified, length);
            return false;
        }
        if (LoadPlayerClipResolved(onDisk, forceReload: true) != null)
        {
            PlayerClipCache.StoreResolvedPath(path, onDisk);
            return true;
        }
        _unloadable.Record(path, modified, length);
        return false;
    }

    internal static string ResolveOnDiskClipPath(string path, bool forceReload = false)
    {
        if (!forceReload && PlayerClipCache.TryGetResolvedPath(path, out string? cached) && cached is not null)
            return cached;
        return AssetCachePaths.OnDisk(path);
    }

    internal static (ulong Modified, ulong Length) StampOf(string path) =>
        StampOfResolved(ResolveOnDiskClipPath(path));

    internal static (ulong Modified, ulong Length) StampOfResolved(string resolvedPath) =>
        UnloadableClipStamps.Stat(ProjectSettings.GlobalizePath(resolvedPath));

    public void Detach()
    {
        if (_tree is not null && IsInstanceValid(_tree))
        {
            if (_model is not null && IsInstanceValid(_model) && _tree.GetParent() == _model)
                _model.RemoveChild(_tree);
            _tree.QueueFree();
        }
        if (_model is not null && IsInstanceValid(_model) && GetParent() == _model)
            _model.RemoveChild(this);
        if (IsInstanceValid(this))
            QueueFree();
    }

    private static bool AddClip(AnimationLibrary lib, string dir, string name, bool loop, HashSet<string>? missing = null)
    {
        if (lib.HasAnimation(name)) return true;
        string path = dir + name + ".res";
        if (LoadPlayerClip(path) is not { } clip)
        {
            missing?.Add(path);
            return false;
        }
        if (loop) clip.LoopMode = Animation.LoopModeEnum.Linear;
        lib.AddAnimation(name, clip);
        return true;
    }

    internal static Animation? LoadPlayerClip(string path, bool forceReload = false)
    {
        string onDisk = ResolveOnDiskClipPath(path, forceReload);
        if (forceReload)
            PlayerClipCache.InvalidatePath(path, onDisk);
        var clip = LoadPlayerClipResolved(onDisk, forceReload);
        if (clip is not null)
            PlayerClipCache.StoreResolvedPath(path, onDisk);
        return clip;
    }

    internal static Animation? LoadPlayerClipResolved(string resolvedPath, bool forceReload = false)
    {
        if (forceReload)
            PlayerClipCache.InvalidatePath(resolvedPath);
        else if (PlayerClipCache.TryGetClip(resolvedPath, out Animation? cached) && cached is not null)
        {
            if (GodotObject.IsInstanceValid(cached))
                return cached;
            PlayerClipCache.InvalidatePath(resolvedPath);
        }
        var (modified, length) = StampOfResolved(resolvedPath);
        if (PlayerClipCachePolicy.IsMissingDiskFile(resolvedPath, modified, length))
            return null;
        if (!ResourceLoader.Exists(resolvedPath))
            return null;
        var cacheMode = PlayerClipCachePolicy.ResolveLoadMode(forceReload) == PlayerClipLoadMode.ReplaceResourceCache
            ? ResourceLoader.CacheMode.Replace
            : ResourceLoader.CacheMode.Reuse;
        try
        {
            var loaded = ResourceLoader.Load<Animation>(resolvedPath, "", cacheMode);
            if (loaded is not null)
                PlayerClipCache.StoreClip(resolvedPath, loaded);
            return loaded;
        }
        catch (Exception error) when (error is InvalidCastException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static bool PlayerClipExistsPublic(string path) => PlayerClipExists(path);

    private static bool PlayerClipExists(string path)
    {
        if (PlayerClipCache.TryGetResolvedPath(path, out string? cachedPath)
            && cachedPath is not null
            && PlayerClipCache.TryGetClip(cachedPath, out Animation? cachedClip)
            && cachedClip is not null
            && GodotObject.IsInstanceValid(cachedClip))
            return true;
        string onDisk = ResolveOnDiskClipPath(path);
        var (modified, length) = StampOfResolved(onDisk);
        if (PlayerClipCachePolicy.IsMissingDiskFile(onDisk, modified, length))
            return false;
        bool exists = ResourceLoader.Exists(onDisk);
        if (exists)
            PlayerClipCache.StoreResolvedPath(path, onDisk);
        return exists;
    }

    private static bool ApplyUpperBodyBoneMasks(Skeleton3D skeleton, params AnimationNode[] nodes)
    {
        var bones = UpperBodyBoneMask.Collect(skeleton);
        bool enabled = PlayerUpperBodyState.ShouldApplyWeaponLayers(bones.Count);
        if (!enabled) GD.PushWarning($"[PlayerAnimator] Upper-body bone mask is empty for skeleton '{skeleton?.Name ?? "null"}'; skipping upper-body weapon layers.");
        foreach (var node in nodes)
        {
            foreach (string bone in bones) node.SetFilterPath(new NodePath($"Skeleton3D:{bone}"), true);
            node.FilterEnabled = enabled;
        }
        return enabled;
    }

    private AnimationNodeBlendTree BuildGraph()
    {
        var g = _graph = new AnimationNodeBlendTree();
        _standingIdle = PlayerFallbackClips.StandingIdleClip(
            _view.IsWeaponDrawn(),
            _view.IsCharGenCameraActive(),
            _lib.HasAnimation(PlayerFallbackClips.NeutralIdle));
        g.AddNode("walk", BlendSpaceNode(_standingIdle, "Walk", out _walkIdle));
        g.AddNode("run", BlendSpaceNode(_standingIdle, "Run", out _runIdle));
        g.AddNode("sneak", BlendSpaceNode("SneakIdle", "SneakWalk", out _));
        g.AddNode("sneakrun", BlendSpaceNode("SneakIdle", "SneakRun", out _));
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
        foreach (var name in ExtraLocomotionClips)
            AddClip(_lib, _clipDir, name, loop: name == "JumpInPlaceFall", _missing);

        var aimBlend = new AnimationNodeBlend2();
        var pipBoyBlend = new AnimationNodeBlend2();
        var recoilAdd = new AnimationNodeAdd2();
        var attackShot = new AnimationNodeOneShot { FadeInTime = 0.05, FadeOutTime = 0.15 };
        var actionShot = new AnimationNodeOneShot { FadeInTime = 0.08, FadeOutTime = 0.15 };
        _attackShot = attackShot;
        _actionShot = actionShot;
        (_profileFadeIn, _profileFadeOut) = ProfileFades(CurrentProfile);
        ApplyAttackShotFades();
        ApplyActionShotFades();
        _syncedProfile = CurrentProfile;
        _hasUpperBodyFilter = ApplyUpperBodyBoneMasks(_skeleton, aimBlend, pipBoyBlend, recoilAdd, attackShot, actionShot);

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
        g.ConnectNode("output", 0, _hasUpperBodyFilter ? "actionshot" : "swimming");
        return g;
    }

    private AnimationNodeBlendSpace2D BlendSpaceNode(string idle, string prefix, out AnimationNodeAnimation idleNode)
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
        var jump = PlayerLocomotionBlendState.SelectJumpClips(_view.PlanarSpeed());
        _inPlaceJump = jump.InPlace;
        SetClip("jump", jump.JumpClip, "Idle");
        SetClip("fall", jump.FallClip, "JumpRunFall");
        SetClip("land", jump.LandClip, "JumpRunLand");
        _tree.Set("parameters/landshot/request", (int)AnimationNodeOneShot.OneShotRequest.Abort);
        _tree.Set("parameters/jumpshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
        _locomotion.MarkJumpAir(AirDelay);
    }

    private bool ReadTreeBool(StringName param)
    {
        if (_tree is null || !IsInstanceValid(_tree)) return false;
        using var value = _tree.Get(param);
        return value.AsBool();
    }

    private void Attack() => FireAttack(scaleToWeaponFire: false);

    private void FireAttack(bool scaleToWeaponFire)
    {
        if (!_hasUpperBodyFilter || ReadTreeBool("parameters/attackshot/active")) return;
        string fallback = _nextAttackB && _lib.HasAnimation("AttackStandingB") ? "AttackStandingB" : "AttackStandingA";
        string clip = ResolveWeaponLibraryClip(
            _nextAttackB ? "fire_b" : "fire_a",
            _view.WeaponAnimationType?.Invoke(),
            PlayerWeaponClipResolver.ActionClipNames(PlayerWeaponAnimEvent.Fire, firstPerson: false, alternateAttack: _nextAttackB),
            loop: false,
            fallback: fallback);
        if (!_lib.HasAnimation(clip)) return;
        SetClip("attack", clip, PlayerFallbackClips.Required);
        if (scaleToWeaponFire)
            PlayerWeaponClipEvents.ApplyWeaponClipSpeed(_graph, _lib, "attack", PlayerWeaponAnimEvent.Fire, _view.ClipSeconds);
        else
            PlayerWeaponClipEvents.ResetClipTimeline(_graph, "attack");
        _nextAttackB = !_nextAttackB;
        _tree.Set("parameters/attackshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
    }

    private void OnWeaponAnim(PlayerWeaponAnimEvent kind)
    {
        if (!_hasUpperBodyFilter) return;
        if (kind == PlayerWeaponAnimEvent.Fire)
        {
            _upperBody.TriggerRecoil(1f);
            FireAttack(scaleToWeaponFire: true);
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
        PlayerWeaponClipEvents.ApplyWeaponClipSpeed(_graph, _lib, "action", kind, _view.ClipSeconds);
        _tree.Set("parameters/actionshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
    }

    private static (double FadeIn, double FadeOut) ProfileFades(UpperBodyLayerProfile profile)
    {
        double duration = profile.DurationFor("fire", 0);
        bool authored = duration > 0;
        return (authored ? Math.Min(0.08, duration * 0.25) : 0.05, authored ? Math.Min(0.15, duration * 0.25) : 0.15);
    }

    private void ApplyAttackShotFades()
    {
        if (_attackShot is null) return;
        _attackShot.FadeInTime = _profileFadeIn;
        _attackShot.FadeOutTime = _profileFadeOut;
    }

    private void ApplyActionShotFades()
    {
        if (_actionShot is null) return;
        _actionShot.FadeInTime = 0.08;
        _actionShot.FadeOutTime = 0.15;
    }

    private void SyncProfileFades()
    {
        var profile = CurrentProfile;
        if (profile == _syncedProfile) return;
        _syncedProfile = profile;
        var fades = ProfileFades(profile);
        if (Math.Abs(fades.FadeIn - _profileFadeIn) < 1e-9 && Math.Abs(fades.FadeOut - _profileFadeOut) < 1e-9) return;
        (_profileFadeIn, _profileFadeOut) = fades;
        ApplyAttackShotFades();
        ApplyActionShotFades();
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
            PlayerClipExists);
        if (resolved is not null && LoadPlayerClip(resolved) is { } clip)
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
        if (_body is null || !IsInstanceValid(_body) || _tree is null || !IsInstanceValid(_tree) || _model is null || !IsInstanceValid(_model))
            return;
        float dt = (float)delta;
        UpdateStandingIdle();
        SyncWeaponTypeClips();
        SyncProfileFades();

        Vector2 planar = _view.PlanarVelocity();
        bool grounded = _body.IsOnFloor() || _view.IsSwimming() || _view.IsCharGenCameraActive();
        var mode = _view.Mode();
        float sneakTarget = Mathf.Max(_view.CrouchBlend(), mode == MoveMode.Sneak ? 1f : 0f);
        var locomotionInput = new PlayerLocomotionInput(
            (float)planar.X,
            (float)planar.Y,
            _view.SpeedRatio(),
            grounded,
            _view.IsWalking(),
            mode == MoveMode.Sprint,
            sneakTarget);
        if (_locomotion.Step(dt, BlendSharpness, AirDelay, LandAfterAirTime, locomotionInput))
            _tree.Set("parameters/landshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);

        var blend = new Vector2(_locomotion.BlendX, _locomotion.BlendY);
        foreach (var param in BlendSpacePositionParams)
            _tree.Set(param, blend);
        _tree.Set("parameters/gait/blend_amount", _locomotion.Gait);
        _tree.Set("parameters/sneakgait/blend_amount", _locomotion.Gait);
        _tree.Set("parameters/swimming/blend_amount", _view.IsSwimming() ? 1f : 0f);
        _tree.Set("parameters/swimmove/blend_amount", _view.SpeedRatio());
        _tree.Set("parameters/sprinting/blend_amount", _locomotion.Sprint);
        _tree.Set("parameters/sneaking/blend_amount", _locomotion.Sneak);
        _tree.Set("parameters/airborne/blend_amount", _locomotion.Air);

        if (_hasUpperBodyFilter)
        {
            var upperTargets = PlayerUpperBodyState.ComputeTargets(_view.IsWeaponDrawn(), _view.IsAiming?.Invoke() == true, _view.IsPipBoyOpen?.Invoke() == true, _view.IsSwimming(), _view.IsCharGenCameraActive());
            _upperBody.Step(dt, BlendSharpness, upperTargets);
            _tree.Set("parameters/aimblend/blend_amount", _upperBody.AimBlend);
            _tree.Set("parameters/pipboyblend/blend_amount", _upperBody.PipBoyBlend);
            _tree.Set("parameters/recoiladd/add_amount", _upperBody.RecoilAdd);
        }

        UpdateFacing(dt, grounded);
    }

    private void UpdateFacing(float dt, bool grounded)
    {
        if (Seated || _view.IsCharGenCameraActive())
        {
            _facing.Reset(_body.Rotation.Y);
            _model.Rotation = new Vector3(_model.Rotation.X, 0f, _model.Rotation.Z);
            return;
        }
        bool turning = ReadTreeBool("parameters/turnshot/active");
        var step = _facing.Step(
            new PlayerFacingInput(_body.Rotation.Y, dt, grounded, _view.PlanarSpeed(), _view.CameraName(), turning),
            new PlayerFacingConfig(TurnThreshold, MoveFaceSharpness));
        if (step.Action == PlayerFacingAction.FadeOutAndLerp && turning)
            _tree.Set("parameters/turnshot/request", (int)AnimationNodeOneShot.OneShotRequest.FadeOut);
        else if (step.Action == PlayerFacingAction.StartTurn && step.TurnClipName is { } clip)
        {
            SetClip("turn", clip, "Idle");
            float length = _lib.HasAnimation(clip)
                ? (float)_lib.GetAnimation(clip).Length
                : PlayerFacingTracker.FallbackTurnClipLength;
            _facing.BeginTurn(length);
            _tree.Set("parameters/turnshot/request", (int)AnimationNodeOneShot.OneShotRequest.Fire);
        }

        _model.Rotation = new Vector3(_model.Rotation.X, _facing.Lag, _model.Rotation.Z);
    }
}
