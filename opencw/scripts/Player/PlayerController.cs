using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Replication;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Player;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public partial class PlayerController : CharacterBody3D, OpenCommonwealth.Core.ISaveInteractionParticipant, IAnimationBridgeSource, IUiPlayer, IPlayerBody
{
    [Export] public float MouseSensitivity = 0.003f;
    [Export] public float StickLookSpeed = 3.0f;
    [Export] public float Acceleration = 30f;
    [Export] public float Deceleration = 40f;
    [Export] public float JumpHeight = 1.0f;
    [Export] public float SpeedScale = 1.0f;
    private float MoveScale => SpeedScale * PlayerMoveMultiplier();

    private float PlayerMoveMultiplier()
    {
        float? speedMult = null;
        var actors = ScriptRuntimeAccess.Of(this)?.Session?.Services?.ActorState;
        if (actors is not null)
        {
            if (actors.TryGetActorValue(PlayerIdentity.PlayerRefKey, "SpeedMult", out var direct) && double.IsFinite(direct.CurrentValue))
                speedMult = (float)direct.CurrentValue;
            else if (actors.ActorValueFormKey("SpeedMult") is { } key && actors.TryGetActorValue(PlayerIdentity.PlayerRefKey, key, out var mapped) && double.IsFinite(mapped.CurrentValue))
                speedMult = (float)mapped.CurrentValue;
        }
        var buff = speedMult.HasValue
            ? PlayerHealth.Current?.BuffExcludingSourcePrefix("SpeedMult", "active:") ?? 0.0
            : PlayerHealth.Current?.Buff("SpeedMult") ?? 0.0;
        if (double.IsFinite(buff) && buff != 0.0)
            speedMult = (speedMult ?? 100f) + (float)buff;

        float equippedWeight = PlayerEquippedWeight();
        return MovementSpeedModifiers.TotalMultiplier(
            equippedWeight,
            IsWeaponDrawn,
            speedMult,
            (float)PlayerLimbs.Current.MoveSpeedMult,
            NpcMovementSpeeds.EncumbranceSettings);
    }

    internal float PlayerEquippedWeight()
    {
        var items = OpenCommonwealth.UI.UiRecordSources.Current()?.Items;
        if (items is null) return 0f;
        var mods = PlayerWeaponRecords.ModRecords();
        double total = 0.0;
        var equipment = Equipment;
        foreach (var armor in equipment.Armor)
            total += ItemWeight(items, mods, armor.Id, armor.State);
        if (IsWeaponDrawn && equipment.Weapon is { } weapon)
            total += ItemWeight(items, mods, weapon.Id, weapon.State);
        return double.IsFinite(total) && total > 0.0 ? (float)total : 0f;
    }

    internal float PlayerWornArmorWeight()
    {
        var items = OpenCommonwealth.UI.UiRecordSources.Current()?.Items;
        if (items is null) return 0f;
        var mods = PlayerWeaponRecords.ModRecords();
        double total = 0.0;
        foreach (var armor in Equipment.Armor)
            total += ItemWeight(items, mods, armor.Id, armor.State);
        return double.IsFinite(total) && total > 0.0 ? (float)total : 0f;
    }

    private static double ItemWeight(IItemRecords items, IObjectModRecords? mods, string id, ItemState state)
    {
        var record = items.Find(id);
        if (record?.CarryWeight is not { } weight || !double.IsFinite(weight) || weight < 0.0) return 0.0;
        var formType = PlayerInventoryItems.FormTypeOf(record.Signature);
        var total = mods is null || state.Mods.Count == 0
            ? weight
            : ObjectModMath.FoldItem(weight, 0, ObjectModMath.RowsFor(state.Mods, mods, formType), formType).Weight;
        return double.IsFinite(total) && total > 0.0 ? total : 0.0;
    }
    [Export] public float AirControl = 0.25f;
    private readonly PlayerActionPointsDriver _actionPoints = new();
    public float MaxActionPoints => PlayerHealth.Current is { } vitals ? (float)vitals.EffectiveMaxActionPoints : _actionPoints.MaxActionPoints;
    public float SprintCost => _actionPoints.SprintCost;
    public float ActionPointRecovery => _actionPoints.ActionPointRecovery;
    public float ActionPointRecoveryDelay => _actionPoints.ActionPointRecoveryDelay;

    [Export] public bool InPowerArmor;
    [Export] public bool ControlsEnabled = true;
    [Export] public bool InvertY;
    [Export] public float ReverseDirectionThreshold = -1f;

    [Export] public float StandHeight = 1.8f;
    [Export] public float CrouchHeight = 1.0f;
    [Export] public float StandEyeHeight = 1.71f;
    [Export] public float CrouchEyeHeight = 0.9f;
    [Export] public float CrouchSpeed = 5f;

    [Export] public float StepHeight = 0.35f;
    [Export] public float MinStepHeight = 0.06f;
    [Export] public float StepProbe = 0.2f;
    [Export] public bool LogState = false;
    [Export(PropertyHint.File, "*.tscn,*.scn")] public string CharacterModelPath = PlayerRigBuilder.DefaultOutput;
    [Export(PropertyHint.File, "*.tscn,*.scn")] public string FirstPersonModelPath = PlayerRigBuilder.FirstPersonOutput;
    [Export(PropertyHint.Dir)] public string CharacterClipDir = PlayerAnimator.ClipDir;
    [Export(PropertyHint.Dir)] public string FirstPersonClipDir = FirstPersonAnimator.ClipDir;

    [Signal] public delegate void JumpedEventHandler();
    [Signal] public delegate void LandedEventHandler();
    [Signal] public delegate void CrouchChangedEventHandler(bool crouched);
    [Signal] public delegate void AttackRequestedEventHandler();
    [Signal] public delegate void SwimmingChangedEventHandler(bool swimming);

    private readonly PlayerLocomotionState _locomotion = new();
    private readonly PlayerMovementState _motion = new();
    private readonly PlayerRunBurden _burden = new();
    private TickStepClamper? _tickSteps;

    internal ITickStepService TickSteps => _tickSteps ??= new TickStepClamper { Config = UnifiedPlayRuntimeHost.ReadTickConfig() };
    private readonly PlayerWaterTracker _water = new();
    internal readonly PlayerFall _fall = new();
    private PlayerSwimService? _swimService;
    private readonly PlayerSeatingCoordinator _seating = new();
    private readonly PlayerVehicleCoordinator _vehicle = new();
    private OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge? _sleepWait;
    private readonly StaggerClock _staggerClock = new();
    private PlayerCombatCoordinator? _combat;
    private PlayerActivationService? _activationService;
    private PlayerMovementService? _movementService;
    private PlayerIdentityService? _identityService;
    internal PlayerPowerArmorService? _powerArmorService;
    internal PlayerLightHost? _playerLight;
    internal bool _savedFlashlightOn;
    internal bool _flashlightSuppressed;

    private PlayerInput _input = null!;
    internal CameraRig _rig = null!;
    private CollisionShape3D _collision = null!;
    internal CapsuleShape3D _capsule = null!;
    internal PlayerInteraction? _interaction;

    private ulong _dbgFrame;
    private int _jumpSession = -1;
    private float _jumpRetry;
    private bool _jumpWarned;
    private bool _left;
    private bool _wasPipBoyOpen;
    private Label3D? _networkNameplate;
    private NetPlayerStateFlags _replicatedFlags;
    private bool _replicatedWeaponDrawn;
    private bool _replicatedReloading;
    private bool _replicatedAiming;
    private bool _replicatedSwimming;
    private bool _replicatedPipBoyOpen;
    private string _replicatedBodySex = string.Empty;
    private string _replicatedAppearanceJson = string.Empty;
    private string _replicatedWeaponKey = string.Empty;
    private bool _hasLastGroundGroup;
    private uint _lastGroundCollisionGroup;
    internal double? _lastMoveHeading;
    public event Action<PlayerWeaponAnimEvent>? WeaponAnimationTriggered;
    public event Action<uint, uint>? GroundCollisionGroupChanged;

    public const float DefaultMaxBumperMassKg = 120f;

    public Vector3 AddMovingSurfaceVelocity(Vector3 surfaceVelocity, float maxInheritedSpeed = 12f)
    {
        var combined = PlayerMovementKinematics.ApplyMovingSurfaceVelocity(
            new System.Numerics.Vector3((float)Velocity.X, (float)Velocity.Y, (float)Velocity.Z),
            new System.Numerics.Vector3((float)surfaceVelocity.X, (float)surfaceVelocity.Y, (float)surfaceVelocity.Z),
            maxInheritedSpeed);
        var result = new Vector3(combined.X, combined.Y, combined.Z);
        Velocity = result;
        return result;
    }

    public static float CapBumperMass(float bodyMassKg, float maxBumperMassKg = DefaultMaxBumperMassKg) =>
        PlayerMovementKinematics.CapBumperMass(bodyMassKg, maxBumperMassKg);

    public bool UpdateGroundCollisionGroup(uint currentGroup)
    {
        bool reset = PlayerMovementKinematics.ShouldResetStickyCollisionGroup(
            _lastGroundCollisionGroup,
            currentGroup,
            _hasLastGroundGroup);
        uint previous = _lastGroundCollisionGroup;
        _lastGroundCollisionGroup = currentGroup;
        _hasLastGroundGroup = true;
        if (reset) GroundCollisionGroupChanged?.Invoke(previous, currentGroup);
        return reset;
    }

    public PlayerControlAuthority ControlAuthority { get; private set; } = PlayerControlAuthority.LocalPredicted;
    public PlayerId NetworkPlayerId { get; private set; } = PlayerId.Primary;
    public bool IsLocalPredicted => ControlAuthority == PlayerControlAuthority.LocalPredicted;
    public bool IsRemoteReplica => ControlAuthority == PlayerControlAuthority.RemoteReplicated;
    public bool IsServerAuthoritative => ControlAuthority == PlayerControlAuthority.ServerAuthoritative;
    public NetPlayerStateFlags ReplicatedFlags => _replicatedFlags;

    public MoveDriver Driver { get; private set; } = MoveDriver.ControlsDriven;
    public AnimationGraphBridge? AnimationBridge { get; private set; }
    public bool IsGrounded => IsOnFloor();
    public bool IsCrouching => _locomotion.Mode == MoveMode.Sneak;
    public bool IsSprinting => _locomotion.Mode == MoveMode.Sprint;
    public bool IsSwimming => _water.IsSwimming;
    public double Breath => SwimService.Meter.Breath;
    public double BreathMax => SwimService.Meter.Capacity;
    public bool BreathVisible => SwimService.Meter.Visible;
    public bool HeadSubmerged => SwimService.Meter.IsSubmerged;
    public bool IsIronSights => _rig.Mode == CameraMode.IronSights;
    public bool IsWeaponDrawn => CombatCoordinator.IsWeaponDrawn;
    public bool IsReloading => CombatCoordinator.IsReloading;
    public int? WeaponAnimationType => CombatCoordinator.WeaponAnimationType;
    public string? WeaponKey => CombatCoordinator.WeaponKey;
    public IReadOnlyList<string>? WeaponMods => CombatCoordinator.WeaponMods;
    public OpenCommonwealth.Services.Ui.Records.UpperBodyLayerProfile UpperBodyProfile => CombatCoordinator.UpperBodyProfile;
    public bool IsPipBoyOpen => PlayerUi.PipBoyOpenReader?.Invoke() == true;
    public bool IsFlashlightOn => _playerLight?.IsOn ?? _savedFlashlightOn;
    public bool IsWalking => _locomotion.CurrentTier() == MoveTier.Walk;
    public float ActionPoints { get => _locomotion.ActionPoints; internal set => _locomotion.ActionPoints = value; }
    public bool CanAttack => ControlsEnabled && !_locomotion.CursorFree && !ActivationService.IsLootOpen &&
        _rig.AllowsMovement && _rig.Mode != CameraMode.Free && !IsSwimming && !PlayerKnockedDown && !PlayerStaggered && !PlayerParalyzed &&
        !PlayerLocomotionState.ReadControls().FightingDisabled;
    public int MoveModeIndex => (int)_locomotion.Mode;
    public float PlanarSpeed => (float)new Vector2((float)Velocity.X, (float)Velocity.Z).Length();
    public float SpeedRatio => _locomotion.TargetSpeed > 0.01f ? Mathf.Min(1f, PlanarSpeed / _locomotion.TargetSpeed) : 0f;
    public Vector2 MoveDirection => _locomotion.MoveDirection;
    public Vector2 PlanarVelocity => MovementService.LocalPlanarVelocity();
    public float VerticalSpeed => (float)Velocity.Y;
    public float CrouchBlend => StandHeight - CrouchHeight > 0.001f
        ? Mathf.Clamp((StandHeight - _capsule.Height) / (StandHeight - CrouchHeight), 0f, 1f)
        : 0f;
    public PowerArmorSession? ArmorSession { get; internal set; }
    public IVehicleSource VehicleSource => _vehicle;
    public bool IsDriving => _vehicle.IsDriving;
    public WeaponController Weapons => CombatCoordinator.Weapons;
    public PlayerEquipment Equipment => CombatCoordinator.Equipment;
    public IScopeSource ScopeSource => CombatCoordinator.ScopeSource;
    public bool CanUseAnimationMovement => ControlsEnabled && !_locomotion.CursorFree && !ActivationService.IsLootOpen &&
        !IsSwimming && _rig != null && _rig.Mode is not (CameraMode.Free or CameraMode.Vats or CameraMode.CharGen or CameraMode.Death);

    internal double _yaw { get => _motion.Yaw; set => _motion.Yaw = value; }
    internal bool PlayerSneaking => PlayerActivationService.IsPlayerSneaking(IsCrouching, IsSwimming, InPowerArmor);
    internal bool IsThrowablesSuspended => !ControlsEnabled || _activationService?.IsLootOpen == true;
    internal bool IsRunning => _locomotion.Mode == MoveMode.Run;
    internal bool IsSeated => _seating.IsSeated;

    private PlayerSwimService SwimService => _swimService ??= new PlayerSwimService(
        () => PlayerWeaponRecords.PlayerStatValue("Endurance") ?? 0,
        () => _locomotion.CurrentEye,
        () => GlobalPosition,
        () => _water.WaterTypeKey,
        amount => PlayerHealth.Current?.AddHealth(-amount),
        PlayerHealth.Irradiate,
        () => PlayerWeaponRecords.PlayerEffectiveStatValue("WaterBreathing") > 0);

    private PlayerCombatCoordinator CombatCoordinator => _combat ??= CreateCombatCoordinator();

    internal void CombatCoordinatorStopFireLoop() => _combat?.StopFireLoop();

    internal void PresentVatsShot(Vector3? targetPosition = null) => CombatCoordinator.PresentVatsShot(targetPosition);

    private PlayerCombatCoordinator CreateCombatCoordinator()
    {
        var coordinator = new PlayerCombatCoordinator(new PlayerCombatHost { Owner = this, Rig = () => _rig, EyeHeight = () => _locomotion.CurrentEye, PowerArmor = () => ArmorSession, OnHitLanded = () => PlayerUi.HitLanded?.Invoke(), State = new PlayerCombatHostState { PlayerSneaking = () => PlayerSneaking, PlayerSprinting = () => IsSprinting, ActionPoints = () => ActionPoints, SpendActionPoints = cost => SpendActionPoints((float)cost) } });
        coordinator.WeaponAnimationTriggered += OnWeaponAnimationTriggered;
        coordinator.Equipment.ArmorChanged += QueueWornBodyRebuild;
        coordinator.Equipment.ArmorChanged += SyncPipBoyWearable;
        return coordinator;
    }

    internal void OnWeaponAnimationTriggered(PlayerWeaponAnimEvent kind) => WeaponAnimationTriggered?.Invoke(kind);

    private void OnInteractionActivatedForMineDisarm(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference) || !GodotObject.IsInstanceValid(this)) return;
        if (!ReferenceEquals(_interaction?.Aimed, reference)) return;
        var reach = _interaction.ActivateRange;
        PlayerThrowables.TryDisarmMineAt(reference, reach);
    }

    private void SyncPipBoyAnimation()
    {
        bool open = IsPipBoyOpen;
        if (open == _wasPipBoyOpen) return;
        _wasPipBoyOpen = open;
        OnWeaponAnimationTriggered(open ? PlayerWeaponAnimEvent.PipBoyRaise : PlayerWeaponAnimEvent.PipBoyLower);
    }
    private PlayerActivationService ActivationService => _activationService ??= new(new PlayerActivationContext(
        Body: this,
        Identity: IdentityService,
        AimedNode: () => _interaction?.Aimed,
        Sneaking: () => PlayerSneaking,
        PowerArmorSession: () => ArmorSession,
        SetPowerArmorSession: session => ArmorSession = session,
        SetPowerArmor: active => InPowerArmor = active,
        Notify: NotifyActivation,
        AllowsDoorTravel: AcceptDoorTravel,
        TravelThroughDoor: RequestDoorTravel,
        TeleportAction: TeleportTo,
        SeatAt: SitAt,
        SleepAt: OpenSleepAt,
        BeginTalk: TalkTo,
        LookRelative: LookBy,
        BeginPowerArmorEntry: (frameNode, commit) => PowerArmorEntryChoreography.Ensure(this, _rig, () => AnimationBridge).BeginEnter(frameNode, commit)));
    private PlayerMovementService MovementService => _movementService ??= new(new PlayerMovementContext(
        Body: this,
        State: _motion,
        Tuning: () => new PlayerMovementTuning(
            StandTall: StandHeight,
            StandEye: StandEyeHeight,
            Accel: Acceleration,
            Decel: Deceleration,
            AirSteer: AirControl,
            JumpRise: JumpHeight,
            StepAhead: StepProbe,
            StepMin: MinStepHeight,
            StepMax: StepHeight,
            ReverseAngle: ReverseDirectionThreshold),
        CameraBasis: () => _rig.Camera.GlobalBasis,
        CapsuleRadius: () => _capsule.Radius,
        WaterSurface: () => _water.Surface,
        SubmergedDepthMeters: () => SwimService.SubmergedDepthMeters,
        SpeedOfMove: CurrentSpeed,
        Thrust: (onFloor, dt) => _powerArmorService?.JetpackThrust(onFloor, dt),
        ActiveDriver: () => Driver,
        RequestDriver: RequestMovementDriver,
        GraphBridge: () => AnimationBridge,
        LastMoveHeading: () => _lastMoveHeading,
        SetLastMoveHeading: heading => _lastMoveHeading = heading,
        Jumped: () =>
        {
            EmitSignal(SignalName.Jumped);
            FootstepEdge(OpenCommonwealth.Services.Combat.FootstepCategory.Jumping);
        }));
    private PlayerAnimationView? _animationView;
    private PlayerAnimationView AnimationView => _animationView ??= new PlayerAnimationView(
        new PlayerRootView(
            this,
            new PlayerMovementView(
                new PlayerMotionView(
                    () => _locomotion.Mode,
                    () => SpeedRatio,
                    () => PlanarVelocity,
                    () => IsWalking,
                    () => MoveDirection,
                    () => CrouchBlend),
                () => IsSwimming),
            new PlayerCharacterView(new PlayerPoseView(
                () => IsSwimming,
                CameraModeName,
                () => BodySex,
                () => IsCharGenCameraActive,
                RequestMovementDriver)),
            new PlayerCombatView(new PlayerCombatGateView(
                () => CanAttack,
                () => IsWeaponDrawn,
                () => _rig.IsAiming || IsIronSights,
                () => IsPipBoyOpen,
                () => IsReloading,
                () => ActionPoints))),
        new PlayerAnimationEvents(
            new PlayerAnimationEventHandlers(
                (jumped, landed, attack) =>
                {
                    Jumped += jumped.Invoke;
                    if (landed is not null) Landed += landed.Invoke;
                    AttackRequested += attack.Invoke;
                },
                (jumped, landed, attack) =>
                {
                    Jumped -= jumped.Invoke;
                    if (landed is not null) Landed -= landed.Invoke;
                    AttackRequested -= attack.Invoke;
                }),
            () => ActionPoints))
    {
        Weapon = new PlayerWeaponView(
            new PlayerWeaponIdentityView(
                () => WeaponAnimationType,
                () => WeaponKey,
                () => UpperBodyProfile,
                () => WeaponMods),
            new PlayerWeaponEventView(
                handler => WeaponAnimationTriggered += handler,
                handler => WeaponAnimationTriggered -= handler))
        {
            FireSeconds = () => CombatCoordinator.CurrentTimings?.FireSeconds,
            ActionSeconds = kind => kind == PlayerWeaponAnimEvent.Reload ? CombatCoordinator.CurrentTimings?.ReloadSeconds : null,
        },
    };
    private PlayerIdentityService IdentityService => _identityService ??= new(this);

    public event Action<string>? ActivationNoticed;
    public event Action<Node3D, string?, Transform3D>? DoorTravelRequested;
    public Func<string?, bool>? DoorTravelAccepted;

    public override void _EnterTree()
    {
        PlayerThrowables.ClearThrowables();
        _water.Bind(this);
        PlayerUi.EnteredTree?.Invoke(this);
        if (_left) { Subscribe(); RegisterActionOwner(); }
    }

    public override void _Ready()
    {
        _input = GetNode<PlayerInput>("Input");
        _rig = GetNode<CameraRig>("CameraRig");
        _collision = GetNode<CollisionShape3D>("Collision");
        _capsule = (CapsuleShape3D)_collision.Shape.Duplicate();
        _collision.Shape = _capsule;
        _interaction = GetNodeOrNull<PlayerInteraction>("Interaction");

        _motion.Gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.8).AsDouble();
        RefreshJumpHeight();
        bool cursorFree = Array.Exists(OS.GetCmdlineUserArgs(), a => a == "--nocapture");
        _locomotion.VitalsSource = () => PlayerHealth.Current;
        _actionPoints.Refresh(_locomotion, force: true);
        _locomotion.Initialize(StandEyeHeight, MaxActionPoints, cursorFree);
        if (_rig != null && _rig.Camera != null && !IsLocalPredicted)
        {
            _rig.Camera.Current = false;
        }
        if (IsLocalPredicted)
        {
            RegisterActionOwner();
            if (!cursorFree)
                Input.MouseMode = Input.MouseModeEnum.Captured;
        }
        else if (_input != null)
        {
            _input.SetProcessInput(false);
            _input.SetProcessUnhandledInput(false);
        }
        _yaw = Rotation.Y;
        _playerLight ??= new PlayerLightHost(this);
        var body = GetNodeOrNull<Node3D>("Body");
        if (body != null)
            PlayerReadyRigLoader.QueueAttach(this, CharacterModelPath, () => { if (GodotObject.IsInstanceValid(body) && body.GetNodeOrNull<Node3D>("Model") == null) AttachCharacterModel(body); });
        _rig.Setup(body);
        if (!IsLocalPredicted && _rig.Camera != null)
        {
            _rig.Camera.Current = false;
        }
        SyncPendingCharGenCamera();
        if (IsLocalPredicted)
        {
            PlayerReadyRigLoader.QueueAttach(this, FirstPersonModelPath, () => { if (GodotObject.IsInstanceValid(_rig) && _rig.Camera.GetNodeOrNull<Node3D>("Arms") == null) AttachFirstPersonArms(); });
            ActivationService.BuildActivation();
            Subscribe();
            IdentityService.TickIdentity();
            RestoreInteractionState();
        }
        else
        {
            ActorRegistry.RegisterPlayer(this, NetworkPlayerId, isLocal: false, baseKey: PlayerIdentity.PlayerBaseKey);
        }
    }

    public override void _ExitTree()
    {
        if (_vehicle.IsDriving) _vehicle.Exit(this, _rig);
        PlayerThrowables.ClearThrowables();
        FurnitureOccupancy.Shared.Release(GetInstanceId());
        _left = true;
        UnregisterActionOwner();
        OpenCommonwealth.Core.SaveInteractionParticipants.Unregister(this);
        if (_interaction != null)
        {
            _interaction.Activated -= ActivationService.OnActivated;
            _interaction.ActivatedNothing -= ActivationService.OnActivatedNothing;
            _interaction.Activated -= OnInteractionActivatedForMineDisarm;
            _interaction.Grabbed -= SendGrab;
            _interaction.Dropped -= SendRelease;
            _interaction.Thrown -= SendRelease;
        }
        _activationService?.Unsubscribe();
        PlayerHit.HitLanded -= OnPlayerHitForQuickExit;
        _water.Dispose(this);
    }

    private void RefreshJumpHeight()
    {
        if (!PlayRecordAccess.HasRecords || PlayRecordAccess.RecordSessionId == _jumpSession) return;
        _jumpRetry -= 1f;
        if (_jumpRetry > 0f) return;
        _jumpSession = PlayRecordAccess.RecordSessionId;
        _jumpRetry = 1f;
        try
        {
            using var scope = new RecordReadScope();
            var jump = GravityAndJumpSettings.Read(new RadicleRecordReader(scope.Records), JumpHeight);
            if (!jump.FromRecords) return;
            JumpHeight = (float)jump.JumpHeightMeters;
            _jumpWarned = false;
        }
        catch (Exception e)
        {
            _jumpSession = -1;
            _jumpRetry = 60f;
            if (!_jumpWarned) { _jumpWarned = true; GD.PushWarning($"[Player] jump GMST read failed: {e.Message}"); }
        }
    }

    public bool PlayerKnockedDown => _staggerClock.State is StaggerState.KnockedDown or StaggerState.Recovering;

    public bool PlayerStaggered => _staggerClock.State == StaggerState.Staggered;

    public bool PlayerParalyzed => WeaponHitEffectsHost.IsPlayerParalyzed;

    internal void ApplyExplosionKnockdown(int staggerMagnitude, KnockbackSettings knockback)
    {
        _staggerClock.UseSettings(knockback);
        _staggerClock.ApplyMagnitude(staggerMagnitude);
    }

    public void ConfigureNetworkReplica(
        PlayerId playerId,
        PlayerControlAuthority authority,
        string? displayName = null,
        AccountPlatform platform = AccountPlatform.Local)
    {
        if (playerId.IsValid)
        {
            NetworkPlayerId = playerId;
        }
        ControlAuthority = authority;

        var isLocal = authority == PlayerControlAuthority.LocalPredicted;
        var refKey = PlayerIdentity.RefKeyFor(NetworkPlayerId);
        SetMeta(NpcPuppetMeta.RefKeyMeta, refKey);
        SetMeta(NpcPuppetMeta.BaseKeyMeta, PlayerIdentity.PlayerBaseKey);

        if (!isLocal)
        {
            if (_input is not null && GodotObject.IsInstanceValid(_input))
            {
                _input.SetProcessInput(false);
                _input.SetProcessUnhandledInput(false);
            }
            if (_rig is not null && GodotObject.IsInstanceValid(_rig) && _rig.Camera is not null && GodotObject.IsInstanceValid(_rig.Camera))
            {
                _rig.Camera.Current = false;
            }
            UnregisterActionOwner();
        }
        else if (IsInsideTree())
        {
            RegisterActionOwner();
        }

        if (IsInsideTree())
        {
            ActorRegistry.RegisterPlayer(this, NetworkPlayerId, isLocal: isLocal, baseKey: PlayerIdentity.PlayerBaseKey);
        }

        if (authority == PlayerControlAuthority.RemoteReplicated && !string.IsNullOrWhiteSpace(displayName))
        {
            EnsureNetworkNameplate(displayName.Trim(), platform);
        }
        else if (_networkNameplate is not null && GodotObject.IsInstanceValid(_networkNameplate))
        {
            _networkNameplate.Visible = false;
        }
    }

    public void ApplyReplicatedPose(
        in InterpolatedEntityPose pose,
        byte locomotionFlags,
        float aimPitchRad,
        NetPlayerStateFlags stateFlags)
    {
        if (!IsRemoteReplica)
        {
            return;
        }
        _replicatedFlags = stateFlags;
        _replicatedSwimming = (stateFlags & NetPlayerStateFlags.Swimming) != 0 || (locomotionFlags & (1 << 6)) != 0;
        _replicatedWeaponDrawn = (stateFlags & NetPlayerStateFlags.WeaponDrawn) != 0 || (locomotionFlags & (1 << 3)) != 0;
        _replicatedAiming = (stateFlags & NetPlayerStateFlags.Aiming) != 0 || (stateFlags & NetPlayerStateFlags.IronSights) != 0 || (locomotionFlags & (1 << 4)) != 0;
        _replicatedReloading = (stateFlags & NetPlayerStateFlags.Reloading) != 0 || (locomotionFlags & (1 << 5)) != 0;
        _replicatedPipBoyOpen = (stateFlags & NetPlayerStateFlags.PipBoyOpen) != 0;
        InPowerArmor = (stateFlags & NetPlayerStateFlags.PowerArmor) != 0;

        var isCrouching = (stateFlags & NetPlayerStateFlags.Crouching) != 0 || (locomotionFlags & (1 << 0)) != 0;
        var isSprinting = (stateFlags & NetPlayerStateFlags.Sprinting) != 0 || (locomotionFlags & (1 << 1)) != 0;

        if (double.IsFinite(pose.Position.X) && double.IsFinite(pose.Position.Y) && double.IsFinite(pose.Position.Z))
        {
            var nextPos = new Vector3((float)pose.Position.X, (float)pose.Position.Y, (float)pose.Position.Z);
            var deltaPos = nextPos - GlobalPosition;
            GlobalPosition = nextPos;
            var speed = float.IsFinite(pose.SpeedMps) ? Math.Max(0f, pose.SpeedMps) : 0f;
            if (speed > 0.01f && deltaPos.LengthSquared() > 1e-6f)
            {
                Velocity = deltaPos.Normalized() * speed;
            }
            else
            {
                Velocity = new Vector3(0f, Velocity.Y, 0f);
            }
        }

        if (double.IsFinite(pose.YawRad))
        {
            _yaw = pose.YawRad;
            Rotation = new Vector3(0f, (float)pose.YawRad, 0f);
        }

        _locomotion.Crouched = isCrouching;
        if (_replicatedSwimming)
        {
            _locomotion.Mode = MoveMode.Swim;
        }
        else if (isSprinting)
        {
            _locomotion.Mode = MoveMode.Sprint;
        }
        else if (isCrouching)
        {
            _locomotion.Mode = MoveMode.Sneak;
        }
        else if (pose.SpeedMps > 2.2f)
        {
            _locomotion.Mode = MoveMode.Run;
        }
        else
        {
            _locomotion.Mode = MoveMode.Walk;
        }

        _locomotion.TargetSpeed = Math.Max(0.1f, pose.SpeedMps);
        _ = aimPitchRad;
        if ((stateFlags & NetPlayerStateFlags.Jumped) != 0)
        {
            EmitSignal(SignalName.Jumped);
        }
        if ((stateFlags & NetPlayerStateFlags.Attacked) != 0)
        {
            EmitSignal(SignalName.AttackRequested);
            OnWeaponAnimationTriggered(PlayerWeaponAnimEvent.Fire);
        }
        if (_replicatedReloading)
        {
            OnWeaponAnimationTriggered(PlayerWeaponAnimEvent.Reload);
        }
    }

    public void ApplyReplicatedAppearance(
        string? bodySex,
        string? appearanceJson,
        string? equippedWeaponKey)
    {
        if (!string.IsNullOrWhiteSpace(bodySex))
        {
            _replicatedBodySex = bodySex.Trim();
        }
        if (appearanceJson is not null)
        {
            _replicatedAppearanceJson = appearanceJson;
        }
        if (equippedWeaponKey is not null)
        {
            var changed = !string.Equals(_replicatedWeaponKey, equippedWeaponKey, StringComparison.OrdinalIgnoreCase);
            _replicatedWeaponKey = equippedWeaponKey;
            if (changed)
            {
                OnWeaponAnimationTriggered(string.IsNullOrEmpty(equippedWeaponKey) ? PlayerWeaponAnimEvent.Holster : PlayerWeaponAnimEvent.Equip);
            }
        }
        _ = _replicatedBodySex;
        _ = _replicatedAppearanceJson;
    }

    public void ApplyServerInputCommand(PlayerInputCmdMessage cmd, double delta)
    {
        if (!IsServerAuthoritative)
        {
            return;
        }
        var safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampPhysicsDelta(delta > 0.0 ? delta : cmd.DeltaSeconds);
        if (safeDelta <= 0.0)
        {
            return;
        }
        var dt = (float)safeDelta;
        var intent = new MovementIntent
        {
            Move = new Vector2(Math.Clamp(cmd.MoveX, -1f, 1f), Math.Clamp(cmd.MoveY, -1f, 1f)),
            WantJump = (cmd.ButtonsMask & (1u << 0)) != 0u,
            WantSprint = (cmd.ButtonsMask & (1u << 1)) != 0u,
            ToggleSneak = (cmd.ButtonsMask & (1u << 2)) != 0u,
            FireHeld = (cmd.ButtonsMask & (1u << 3)) != 0u,
            WantIronSights = (cmd.ButtonsMask & (1u << 4)) != 0u,
            WantReload = (cmd.ButtonsMask & (1u << 5)) != 0u,
            Activate = (cmd.ButtonsMask & (1u << 6)) != 0u,
        };
        if (double.IsFinite(cmd.YawRad))
        {
            _yaw = cmd.YawRad;
            Rotation = new Vector3(0f, (float)cmd.YawRad, 0f);
        }
        if (intent.ToggleSneak)
        {
            _locomotion.Crouched = !_locomotion.Crouched;
        }
        if (intent.WantSprint)
        {
            _locomotion.Mode = MoveMode.Sprint;
        }
        else if (_locomotion.Crouched)
        {
            _locomotion.Mode = MoveMode.Sneak;
        }
        else if (intent.Move.LengthSquared() > 0.01f)
        {
            _locomotion.Mode = MoveMode.Run;
        }
        else
        {
            _locomotion.Mode = MoveMode.Walk;
        }
        _locomotion.MoveDirection = intent.Move;
        _locomotion.TargetSpeed = CurrentSpeed(intent.Move);
        if (!IsInsideTree())
        {
            return;
        }
        ApplyMotion(intent.Move, intent, dt);
        MovementService.AdvanceAnimation(dt);
    }

    private void EnsureNetworkNameplate(string displayName, AccountPlatform platform) =>
        NetSessionFlowHelper.EnsureNetworkNameplate(this, ref _networkNameplate, StandHeight, displayName, platform);

    public override void _PhysicsProcess(double delta)
    {
        double safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampPhysicsDelta(delta);
        if (safeDelta <= 0.0) return;
        if (IsRemoteReplica)
        {
            MovementService.AdvanceAnimation(safeDelta);
            return;
        }
        if (IsServerAuthoritative)
        {
            return;
        }
        RefreshJumpHeight();
        _playerLight ??= new PlayerLightHost(this);
        _playerLight.RefreshProfiles();
        _playerLight.SetInPowerArmor(InPowerArmor);
        var steps = TickSteps.Advance(safeDelta);
        for (int step = 0; step < steps.Count; step++)
            TickPhysicsStep(steps.Step);
    }

    private void TickPhysicsStep(double delta)
    {
        _staggerClock.Tick(delta);
        _motion.AnimationAdvanced = false;
        SyncPipBoyAnimation();
        IdentityService.TickIdentity();
        ActivationService.SyncChildActivationSubscription();
        TickMovement(delta);
        ArmorSession?.Tick(delta);
        if (!_motion.AnimationAdvanced) MovementService.AdvanceAnimation(delta);
        ActivationService.TickWalkInDoors();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.B, CtrlPressed: false, AltPressed: false }
            && ControlsEnabled && GameUI.Current is not { IsAnyMenuOpen: true })
        {
            if (WorkshopInteraction.TryOpenNearest(this, () => { _interaction?.RefreshAim(); return _interaction?.Aimed; }, LookBy))
                GetViewport().SetInputAsHandled();
        }
    }

    public override void _Notification(int what)
    {
        if (!IsLocalPredicted) return;
        if (what == NotificationUnpaused && _input != null) DropHeldInput();
        if (what != NotificationApplicationFocusOut || _input == null) return;
        _locomotion.CursorFree = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _locomotion.BlockInput(_input, _interaction is { } interaction ? interaction.CancelInput : null, _rig);
    }

    private void AttachCharacterModel(Node3D body, bool forceReload = false)
    {
        if (PlayerRigBuilder.AttachModel(body, CharacterModelPath, forceReload, _eyeAppearance) is { } model)
        {
            AnimationBridge = AnimationGraphBridge.Attach(AnimationView, model, CharacterClipDir);
            SyncPipBoyWearable();
        }
    }

    internal void ReplaceFirstPersonArms()
    {
        if (_rig.Camera.GetNodeOrNull<Node3D>("Arms") is { } old)
        {
            _rig.Camera.RemoveChild(old);
            old.QueueFree();
        }
        AttachFirstPersonArms();
    }

    private void AttachFirstPersonArms()
    {
        if (PlayerRigBuilder.AttachArms(_rig.Camera, FirstPersonModelPath) is not { } arms)
            return;
        if (FirstPersonAnimator.Attach(AnimationView, arms, FirstPersonClipDir) == null)
        {
            arms.QueueFree();
            return;
        }
        SyncPipBoyWearable();
    }

    private void Subscribe()
    {
        _left = false;
        _water.EnsureRegistered(this, StandHeight);
        OpenCommonwealth.Core.SaveInteractionParticipants.Register(this);
        PlayerHit.HitLanded -= OnPlayerHitForQuickExit;
        PlayerHit.HitLanded += OnPlayerHitForQuickExit;
        if (_interaction == null) return;
        _interaction.Activated -= ActivationService.OnActivated;
        _interaction.ActivatedNothing -= ActivationService.OnActivatedNothing;
        _interaction.Activated -= OnInteractionActivatedForMineDisarm;
        _interaction.Activated += ActivationService.OnActivated;
        _interaction.ActivatedNothing += ActivationService.OnActivatedNothing;
        _interaction.Activated += OnInteractionActivatedForMineDisarm;
        _interaction.Grabbed -= SendGrab;
        _interaction.Dropped -= SendRelease;
        _interaction.Thrown -= SendRelease;
        _interaction.Grabbed += SendGrab;
        _interaction.Dropped += SendRelease;
        _interaction.Thrown += SendRelease;
    }

    private void OnPlayerHitForQuickExit(Vector3 from)
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || _rig is null) return;
        _seating.TryQuickExitOnHit(this, _rig, TeleportTo);
    }

    private static void SendGrab(Node3D held) => ScriptRuntimeAccess.Of(held)?.GrabStateChanged(held, true);

    private static void SendRelease(Node3D held) => ScriptRuntimeAccess.Of(held)?.GrabStateChanged(held, false);

    private void TickMovement(double delta)
    {
        _input.WheelStepValue = CarrySettings.WheelStepMeters;
        var intent = _input.Poll();
        float dt = (float)delta;
        DebugTick();
        CombatCoordinator.TickVitals(dt);
        UpdateWater();
        TickSwim(dt);
        if (_vehicle.IsDriving)
        {
            if (GameUI.Current?.Menus.TopView is UI.Vats.VatsMenu || GameUI.Current?.IsModalOverlayOpen == true || !ControlsEnabled)
            { _interaction?.CancelInput(); return; }
            if (_locomotion.HandleCursor(_input, PlayerUi.EscapeOwned?.Invoke() == true, ref intent))
            { BlockInput(); return; }
            _interaction?.CancelInput();
            _vehicle.TickDriving(this, _rig, intent, dt);
            SubmitNetworkedInput(intent, dt);
            return;
        }
        if (TickEarlyExits(ref intent, dt)) { CombatCoordinator.CancelThrow(); SubmitNetworkedInput(intent, dt); return; }
        TickMain(intent, dt);
        SubmitNetworkedInput(intent, dt);
    }

    private void SubmitNetworkedInput(in MovementIntent intent, float dt) =>
        NetSessionFlowHelper.SubmitNetworkedInput(this, intent, dt, _yaw,
            _rig?.Camera is { } cam && GodotObject.IsInstanceValid(cam) ? cam.Rotation.X : 0.0, IsCrouching);

    public void ApplyAuthoritativeReconciliation(EngineVector3 serverPos, double serverYaw, uint ackTick) =>
        NetSessionFlowHelper.ApplyAuthoritativeReconciliation(this, serverPos, serverYaw, ackTick);
    private bool TickEarlyExits(ref MovementIntent intent, float dt)
    {
        if (GameUI.Current?.Menus.TopView is UI.Vats.VatsMenu)
        { BlockInput(); IdleFrame(dt, resetGraph: false); return true; }
        bool active = ControlsEnabled && !ActivationService.IsLootOpen;
        if (!active || GameUI.Current?.IsModalOverlayOpen == true)
        {
            if (active)
            {
                CombatCoordinator.TickWeapons(default, dt, false, false);
                _powerArmorService?.Tick(dt, default, ActionPoints);
            }
            else _combat?.InterruptAttacks();
            if (!active || _interaction?.Carried == null) BlockInput();
            IdleFrame(dt);
            UpdateActionPoints(dt);
            if (_rig.Mode == CameraMode.CharGen) _rig.PostMove(dt);
            return true;
        }
        if (_rig.Mode == CameraMode.CharGen)
        {
            BlockInput();
            IdleFrame(dt);
            UpdateActionPoints(dt);
            _rig.PostMove(dt);
            return true;
        }
        if (_locomotion.HandleCursor(_input, PlayerUi.EscapeOwned?.Invoke() == true, ref intent))
        {
            BlockInput();
            if (_rig.Mode != CameraMode.Free) IdleFrame(dt);
            UpdateActionPoints(dt);
            return true;
        }
        if (intent.ToggleFree) _rig.ToggleFree();
        if (_rig.Mode == CameraMode.Free) { TickFree(intent, dt); return true; }
        _rig.SetIronSights(intent.WantIronSights && !IsSwimming);
        SyncCameraProfile(intent, dt);
        if (!InLockedMode()) return false;
        if (_rig.Mode == CameraMode.Vats && (intent.ActivateReleased || intent.ToggleVats)) _rig.ExitTransient();
        _interaction?.CancelInput();
        IdleFrame(dt);
        UpdateActionPoints(dt);
        return true;
    }
    private void SyncCameraProfile(in MovementIntent intent, float dt)
    {
        var weapon = Weapons.Weapon;
        bool melee = weapon is { Kind: WeaponKind.Melee };
        _rig.SetThirdPersonProfile(new CameraThirdPersonProfile(
            WeaponDrawn: IsWeaponDrawn,
            Crouching: IsCrouching,
            Melee: melee,
            PowerArmor: InPowerArmor));
        _rig.SetSprinting(_locomotion.Mode == MoveMode.Sprint);
        if (weapon is { Kind: WeaponKind.Ranged })
        {
            var offset = new Vector3(
                weapon.Links.ZoomCameraOffsetX ?? 0f,
                weapon.Links.ZoomCameraOffsetY ?? 0f,
                weapon.Links.ZoomCameraOffsetZ ?? 0f);
            _rig.SetZoomProperties(weapon.ZoomFovMultiplier, offset, weapon.Links.ZoomImageSpaceModifierKey);
            float breathCost = _rig.UpdateScopeBreathHold(intent.WantSprint, weapon.HasScope, ActionPoints, dt);
            if (breathCost > 0f) SpendActionPoints(breathCost);
        }
        else
        {
            _rig.SetZoomProperties(null, Vector3.Zero, null);
            _rig.UpdateScopeBreathHold(false, false, 0f, dt);
        }
        bool hasMoveInput = intent.Move.LengthSquared() > 1e-4f || intent.WantJump || intent.WantThrow || intent.FireHeld;
        _rig.TickVanity(dt, hasMoveInput, Input.IsActionPressed(PlayerInput.TogglePov), (float)(intent.Look.X * MouseSensitivity), (float)(intent.Look.Y * MouseSensitivity));
    }
    private void BlockInput() =>
        _locomotion.BlockInput(_input, _interaction is { } interaction ? interaction.CancelInput : null, _rig);
    internal void RequestFlashlightToggle() => _input.RequestFlashlightToggle();
    private void DropHeldInput()
    {
        _combat?.InterruptAttacks();
        bool carrying = _interaction?.Carried != null;
        _input.SuppressHeldActions(carrying);
        if (!carrying) _interaction?.CancelInput();
    }
    private void TickFree(in MovementIntent intent, float dt)
    {
        RequestMovementDriver(MoveDriver.ControlsDriven);
        _interaction?.CancelInput();
        _locomotion.SetFreeModeIdle();
        Velocity = Vector3.Zero;
        _rig.TickFree(intent, dt);
        UpdateActionPoints(dt);
        ReportState();
    }
    private void TickMain(MovementIntent intent, float dt)
    {
        bool seated = _rig.Mode is CameraMode.Furniture or CameraMode.Mount;
        var controls = PlayerLocomotionState.ReadControls();
        TickToggles(intent, seated, controls);
        bool wasCarrying = TickLookAndInteract(intent, dt, seated, controls);
        if (!TickNoClipOrVats(intent, dt, seated, controls)) { CombatCoordinator.CancelThrow(); return; }
        TickMotion(intent, dt, wasCarrying, controls);
    }
    private bool CanToggleFlashlight()
    {
        if (ArmorSession?.InArmor == true)
            return true;
        var pipBoyId = OpenCommonwealth.Services.Ui.PipBoy.PipBoyWearableRules.ResolvePipBoyArmorId(OpenCommonwealth.UI.UiRecordSources.Current()?.Records);
        if (pipBoyId is null)
            return false;
        return Equipment.IsEquipped(pipBoyId) || OpenCommonwealth.Services.Ui.Trade.PlayerItems.Current.CountOf(pipBoyId) > 0;
    }

    private void TickToggles(MovementIntent intent, bool seated, PlayerControlSnapshot controls)
    {
        if (seated && intent.ActivateReleased && !controls.ActivateDisabled)
        {
            if (_vehicle.IsDriving) ExitVehicle();
            else if (!_seating.ExitBlocked(this)) LeaveSeat();
            else if (_seating.Furniture is { } blockedFurniture) ScriptRuntimeAccess.Of(this)?.ExitFurnitureBlocked(this, blockedFurniture);
        }
        if (intent.ToggleFlashlight && _playerLight is not null && (_playerLight.IsOn || CanToggleFlashlight())) { _playerLight.Toggle(); _savedFlashlightOn = _playerLight.IsOn; }
        if (intent.TogglePov && !controls.CamSwitchDisabled) _rig.TogglePov();
        if (!seated && intent.ToggleRun && !controls.RunningDisabled) _locomotion.ToggleRun();
        if (!seated && !IsSwimming && intent.ToggleSneak && !controls.SneakingDisabled) _locomotion.ToggleSneak();
    }
    private bool TickLookAndInteract(MovementIntent intent, float dt, bool seated, PlayerControlSnapshot controls)
    {
        bool rotateCarry = intent.RotateCarried && _interaction?.Carried != null;
        _locomotion.ApplyLook(this, _rig, intent.Look, intent.LookStick, dt, MouseSensitivity, StickLookSpeed, InvertY, Driver, !rotateCarry && !controls.LookingDisabled, ref _motion.Yaw);
        bool wasCarrying = _interaction?.Carried != null;
        if (!seated && !controls.ActivateDisabled) _interaction?.Tick(intent, dt);
        else if (controls.ActivateDisabled) _interaction?.CancelInput();
        return wasCarrying;
    }
    private bool TickNoClipOrVats(MovementIntent intent, float dt, bool seated, PlayerControlSnapshot controls)
    {
        if (NoClip)
        {
            MovementService.ApplyNoClip(_locomotion.Wish(intent, true, false), intent.Elevate, dt);
            ReportState();
            _rig.PostMove(dt);
            return false;
        }
        if (!seated && intent.ToggleVats && !controls.VatsDisabled)
            CombatCoordinator.OpenVats(CarrySettings.ActivateRangeMeters, _interaction is { } interaction ? interaction.PickVatsTarget : null, () => ActionPoints, () => MaxActionPoints, SpendActionPoints);
        if (!BlockedForMotion(controls)) return true;
        _interaction?.CancelInput();
        IdleFrame(dt);
        UpdateActionPoints(dt);
        return false;
    }

    internal bool TryOpenVats()
    {
        if (_seating.IsSeated || PlayerControlLock.Current.VatsDisabled) return false;
        CombatCoordinator.OpenVats(CarrySettings.ActivateRangeMeters, _interaction is { } interaction ? interaction.PickVatsTarget : null, () => ActionPoints, () => MaxActionPoints, SpendActionPoints);
        return GameUI.Current?.Menus.TopView is OpenCommonwealth.UI.Vats.VatsMenu;
    }
    private bool BlockedForMotion(PlayerControlSnapshot controls) =>
        ActivationService.IsLootOpen || !_rig.AllowsMovement || controls.MovementDisabled || PlayerKnockedDown || PlayerStaggered || PlayerParalyzed;
    private void TickMotion(MovementIntent intent, float dt, bool wasCarrying, PlayerControlSnapshot controls)
    {
        if (_interaction?.Carried == null) _rig.Zoom(intent.CarryDistanceDelta);
        _locomotion.BlockedFromStanding = _capsule.Height < StandHeight && !MovementService.CanStand();
        if (!intent.WantSprint) _locomotion.SprintExhausted = false;
        var burdened = _burden.Blocked(dt);
        _locomotion.OverEncumbered = _burden.Overloaded;
        _locomotion.WalkModifier = burdened ? _locomotion.AlwaysRun : intent.WantWalk;
        _locomotion.Mode = _locomotion.ResolveMode(intent, IsSwimming, _rig.IsAiming, IsOnFloor(), _rig.AllowsMovement, _interaction?.AutoMove == true, controls.RunningDisabled || burdened || _interaction?.HeavyCarry == true, controls.SprintingDisabled || _burden.Overloaded);
        _locomotion.UpdateCrouch(dt, _capsule, _collision, _rig, CrouchHeight, StandHeight, CrouchEyeHeight, StandEyeHeight, CrouchSpeed);
        Vector2 move = _locomotion.Wish(intent, _rig.AllowsMovement, _interaction?.AutoMove == true);
        MovementService.UpdateReversal(move);
        _locomotion.MoveDirection = move;
        _locomotion.TargetSpeed = CurrentSpeed(move);
        if (intent.WantThrow && CanAttack && !wasCarrying) EmitSignal(SignalName.AttackRequested);
        (_powerArmorService ??= new PlayerPowerArmorService(this, _rig, _locomotion, () => ArmorSession, ForceWalkForPowerLoss, handler => Jumped += handler.Invoke)).Tick(dt, intent, ActionPoints);
        CombatCoordinator.TickWeapons(intent, dt, wasCarrying, CanAttack);
        UpdateActionPoints(dt);
        MovementService.AdvanceAnimation(dt);
        ApplyMotion(move, intent, dt);
        ReportState();
        _rig.PostMove(dt);
        _interaction?.PostMove(dt);
    }
    private readonly OpenCommonwealth.Services.Worldspace.WorldspaceBorderGuard _borderGuard = new();
    private string? _borderWorldspacePath;
    private readonly System.Collections.Generic.Dictionary<string, OpenCommonwealth.Services.Physics.BreathMeter> _npcBreathMeters = new(StringComparer.OrdinalIgnoreCase);

    private static OpenCommonwealth.Services.Worldspace.BorderPoint[][] ReadBorderPolygons(string? worldspaceFormKey)
    {
        if (string.IsNullOrWhiteSpace(worldspaceFormKey) || !PlayRecordAccess.HasRecords) return [];
        const uint borderRegionFlag = 0x40u;
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
            var polygons = new System.Collections.Generic.List<OpenCommonwealth.Services.Worldspace.BorderPoint[]>();
            foreach (var regnKey in reader.Winners("REGN"))
            {
                if (!OpenCommonwealth.Services.GameLoader.TryParseKey(regnKey, out var fk) || records.Winner(fk) is not { } rec) continue;
                if ((records.Info(rec).RecordFlags & borderRegionFlag) == 0) continue;
                var regnWorld = records.LinkKey(rec, "REGN\\Worldspace")?.ToString();
                if (!string.Equals(regnWorld, worldspaceFormKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (!records.TryListSize(rec, "REGN\\AreaPointX", out var countX) || !records.TryListSize(rec, "REGN\\AreaPointY", out var countY)) continue;
                var count = Math.Min(countX, countY);
                if (count < 3) continue;
                var pts = new System.Collections.Generic.List<OpenCommonwealth.Services.Worldspace.BorderPoint>(count);
                for (int i = 0; i < count; i++)
                {
                    if (double.TryParse(records.GetField(rec, "REGN\\AreaPointX", i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
                        && double.TryParse(records.GetField(rec, "REGN\\AreaPointY", i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)
                        && double.IsFinite(x) && double.IsFinite(y))
                        pts.Add(new OpenCommonwealth.Services.Worldspace.BorderPoint(x, y));
                }
                if (pts.Count >= 3) polygons.Add(pts.ToArray());
            }
            return polygons.ToArray();
        }, out var result, ex => GD.PushWarning($"[Border] REGN read failed: {ex.Message}")) ? result : [];
    }

    private void ApplyMotion(Vector2 move, MovementIntent intent, float dt)
    {
        if (IsSwimming) MovementService.ApplySwimming(move, intent.Elevate, dt);
        else if (Driver != MoveDriver.ControlsDriven) MovementService.ApplyRootMotion(dt);
        else
        {
            if (!intent.WantJump) MovementService.ClimbStep(move);
            MovementService.ApplyMotion(move, intent.WantJump, dt);
        }
        EnforceWorldspaceBorder();
    }

    private void EnforceWorldspaceBorder()
    {
        if (NoClip || PlayTravelHost.CurrentInteriorCell is not null) return;
        WorldspaceStreamer? streamer = null;
        foreach (var candidate in WorldspaceStreamer.InTree)
            if (GodotObject.IsInstanceValid(candidate) && candidate.IsInsideTree()) { streamer = candidate; break; }
        if (streamer is null) return;
        if (_borderWorldspacePath != streamer.ManifestPath)
        {
            _borderWorldspacePath = streamer.ManifestPath;
            var manifest = OpenCommonwealth.Services.Worldspace.WorldspaceManifest.Load(streamer.ManifestPath, out _);
            if (manifest?.BoundsMin is { Length: >= 2 } min && manifest.BoundsMax is { Length: >= 2 } max)
            {
                const double cellSize = OpenCommonwealth.Services.Worldspace.WorldGrid.CellSizeFo4;
                _borderGuard.SetBounds(min[0] * cellSize, min[1] * cellSize, max[0] * cellSize, max[1] * cellSize);
            }
            else
                _borderGuard.SetBounds(0, 0, 0, 0);
            _borderGuard.SetBorderPolygons(ReadBorderPolygons(manifest?.FormKey));
            if (Fo4IniService.Instance.TryLoadLayered(Fo4IniPaths.DefaultDirectory(), out var ini))
                _borderGuard.Enabled = OpenCommonwealth.Services.Worldspace.WorldspaceBorderGuard.ReadEnabledFromIni(
                    key => ini.TryGetString("General", key, out var value) ? value : null);
        }
        if (!_borderGuard.HasBounds && !_borderGuard.HasPolygons) return;
        var local = streamer.ToLocal(GlobalPosition);
        double fo4X = local.X / OpenCommonwealth.Services.Worldspace.WorldGrid.Fo4ToGodot;
        double fo4Y = -local.Z / OpenCommonwealth.Services.Worldspace.WorldGrid.Fo4ToGodot;
        double now = Time.GetTicksMsec() / 1000.0;
        if (!_borderGuard.CheckAndClamp(fo4X, fo4Y, now, out var cx, out var cy, out var showMessage)) return;
        var clampedLocal = new Vector3((float)(cx * OpenCommonwealth.Services.Worldspace.WorldGrid.Fo4ToGodot), local.Y, (float)(-cy * OpenCommonwealth.Services.Worldspace.WorldGrid.Fo4ToGodot));
        GlobalPosition = streamer.ToGlobal(clampedLocal);
        if (showMessage) NotifyActivation(OpenCommonwealth.Services.Worldspace.WorldspaceBorderGuard.BlockedMessage);
    }

    private void IdleFrame(float dt, bool resetGraph = true)
    {
        _lastMoveHeading = null;
        _locomotion.SetIdleMode();
        if (CanUseAnimationMovement) MovementService.AdvanceAnimation(dt);
        if (CanUseAnimationMovement && Driver != MoveDriver.ControlsDriven) MovementService.ApplyRootMotion(dt);
        else
        {
            RequestMovementDriver(MoveDriver.ControlsDriven);
            if (resetGraph) AnimationBridge?.Reset();
            if (!_rig.AllowsMovement) Velocity = Vector3.Zero;
            else if (IsSwimming) MovementService.ApplySwimming(Vector2.Zero, 0f, dt);
            else MovementService.ApplyMotion(Vector2.Zero, false, dt);
        }
        ReportState();
        _rig.PostMove(dt);
        _interaction?.PostMove(dt);
    }

    private void UpdateActionPoints(float dt)
    {
        _actionPoints.Refresh(_locomotion, dt);
        _locomotion.UpdateActionPoints(dt, PlanarSpeed, Movement, IsSwimming, _rig.IsAiming, InPowerArmor, MoveScale);
    }

    private void UpdateWater()
    {
        bool wasInWater = _water.InWater;
        bool changed = _water.Update(GlobalPosition, StandHeight, InPowerArmor || ArmorSession?.InArmor == true);
        if (_water.InWater != wasInWater)
        {
            float speed = (float)(Math.Abs(Velocity.Y) + PlanarSpeed * 0.5);
            if (speed > 0.4f)
            {
                string splashId = _water.InWater ? "FSTSplashEnter" : "FSTSplashExit";
                OpenCommonwealth.Services.Audio.MenuSounds.PlayEditorId(this, splashId);
                FootstepEdge(OpenCommonwealth.Services.Combat.FootstepCategory.Swimming);
            }
        }
        if (!changed) return;
        if (IsSwimming)
        {
            _locomotion.Crouched = false;
            RequestMovementDriver(MoveDriver.ControlsDriven);
        }
        EmitSignal(SignalName.SwimmingChanged, IsSwimming);
    }

    private void TickSwim(float dt)
    {
        bool inWater = _water.InWater || _water.Surface > GlobalPosition.Y;
        double surface = SwimService.HeadSubmerged(_water.Surface) ? _water.Surface : double.NaN;
        SwimService.Tick(dt, surface, inWater);
        TickNpcWater(dt);
    }

    private void TickNpcWater(float dt)
    {
        if (dt <= 0f || !PlayRecordAccess.HasRecords) return;
        var settings = SwimService.Settings;
        var defaultWater = OpenCommonwealth.Services.Physics.WaterTypeInfo.Empty;
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || !actor.Node.IsInsideTree()) continue;
            var combat = ActorCombat.Of(actor.Node);
            if (combat is null || combat.State.IsDead) continue;
            var sample = GameWater.Sample(actor.Node.GlobalPosition);
            if (!sample.InWater)
            {
                if (_npcBreathMeters.TryGetValue(actor.RefKey, out var dry))
                    PlayerSwimService.TickNpcWaterContact(dry, dt, actor.Node.GlobalPosition.Y + StandEyeHeight, double.NaN, false, 5.0, defaultWater);
                continue;
            }
            if (!_npcBreathMeters.TryGetValue(actor.RefKey, out var meter))
                _npcBreathMeters[actor.RefKey] = meter = new OpenCommonwealth.Services.Physics.BreathMeter(settings);
            else
                meter.UseSettings(settings);
            var waterInfo = defaultWater;
            if (!string.IsNullOrWhiteSpace(sample.WaterTypeKey)
                && PlayRecordAccess.TryReadActiveRecords(r =>
                    OpenCommonwealth.Services.Ui.Records.WaterContactSpell.Read(new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(r), sample.WaterTypeKey),
                    out var spell, _ => { })
                && spell.Effects.Count > 0)
            {
                double dmg = 0, rad = 0;
                foreach (var eff in spell.Effects)
                    if (eff.Radiation) rad += eff.Magnitude; else dmg += eff.Magnitude;
                waterInfo = new OpenCommonwealth.Services.Physics.WaterTypeInfo(dmg, rad, spell.Flags);
            }
            var tick = PlayerSwimService.TickNpcWaterContact(meter, dt, actor.Node.GlobalPosition.Y + StandEyeHeight, sample.SurfaceY, true, 5.0, waterInfo);
            if (tick.DrowningDamage > 0)
                combat.State.Damage((float)tick.DrowningDamage, null, null, false);
        }
    }

    private void ReportState()
    {
        _locomotion.ReportState(IsOnFloor(), IsSwimming, out var landed, out var crouchChanged);
        _fall.Tick(this, _water.Surface, StandHeight);
        if (landed)
        {
            EmitSignal(SignalName.Landed);
            FootstepEdge(OpenCommonwealth.Services.Combat.FootstepCategory.Landing);
        }
        if (crouchChanged is { } crouched)
        {
            EmitSignal(SignalName.CrouchChanged, crouched);
            if (crouched && WeaponHitEffectsHost.Perks is { } sneakPerks && PapyrusRuntime.Find(this) is { } rt)
            {
                var playerKey = OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey;
                foreach (var spellForm in sneakPerks.SneakingSpells("Player"))
                    rt.ActiveMagicEffects.Delivered(playerKey, "sneak:perk", OpenCommonwealth.Services.Ui.Records.RecordKey.Format(spellForm), playerKey);
            }
        }
    }

    private void FootstepEdge(OpenCommonwealth.Services.Combat.FootstepCategory category)
    {
        var steps = GetNodeOrNull<PerceptionFootsteps>(PerceptionFootsteps.NodeName);
        steps?.Edge(category, GlobalPosition);
        if (steps is null) CellAudio.Current?.PlayEdge(category, GlobalPosition);
    }

    internal void NotifyClipFootstep(string tag) =>
        GetNodeOrNull<PerceptionFootsteps>(PerceptionFootsteps.NodeName)?.ClipStep(tag, GlobalPosition);

    private void DebugTick()
    {
        if (!LogState || ++_dbgFrame % 30 != 0) return;
        double spd = new Vector2((float)Velocity.X, (float)Velocity.Z).Length();
        GD.Print($"[PC] cam={_rig.Mode} move={_locomotion.Mode} spd={spd:0.00} aim={_interaction?.Aimed?.Name} carry={_interaction?.Carried?.Name} auto={_interaction?.AutoMove} onFloor={IsOnFloor()}");
    }

    public void LookBy(Vector2 relative)
    {
        var look = PlayerInput.ScaleLook(relative);
        _locomotion.ApplyLook(this, _rig, look, Vector2.Zero, 0f, MouseSensitivity, StickLookSpeed, InvertY, Driver, true, ref _motion.Yaw);
        _rig.PostMove(0f);
    }

    public bool NoClip { get; set; }

    internal void FaceToward(Vector3 point)
    {
        var offset = point - GlobalPosition;
        if (offset.X == 0 && offset.Z == 0) return;
        FaceYaw((float)Mathf.Atan2(-offset.X, -offset.Z));
    }

    internal void FaceYaw(float yaw)
    {
        _yaw = yaw;
        Rotation = new Vector3(0, yaw, 0);
        _rig.PostMove(0f);
    }

    public void TeleportTo(Vector3 position, float yaw)
    {
        if (_vehicle.IsDriving) ExitVehicle();
        PlayerThrowables.ClearThrowables();
        FurnitureOccupancy.Shared.Release(GetInstanceId());
        var left = _seating.ClearSeatReturn();
        _lastMoveHeading = null;
        RequestMovementDriver(MoveDriver.ControlsDriven);
        AnimationBridge?.Reset();
        GlobalPosition = position;
        _yaw = yaw;
        Rotation = new Vector3(0, yaw, 0);
        Velocity = Vector3.Zero;
        _interaction?.CancelInput();
        _locomotion.WasGrounded = false;
        _hasLastGroundGroup = false;
        _fall.Reset();
        UpdateWater();
        _rig.ResetView();
        if (left is not null) ScriptRuntimeAccess.Of(this)?.StoodUp(this, left);
    }

    public string CameraModeName() => _rig.Mode switch
    {
        CameraMode.FirstPerson => "FirstPerson",
        CameraMode.IronSights => "IronSights",
        CameraMode.ThirdPerson => "ThirdPerson",
        CameraMode.Free => "Free",
        CameraMode.CharGen => "CharGen",
        CameraMode.Dialogue => "Dialogue",
        CameraMode.Furniture => "Furniture",
        CameraMode.Mount => "Mount",
        CameraMode.Vats => "Vats",
        CameraMode.Vanity => "Vanity",
        CameraMode.Terminal => "Terminal",
        CameraMode.Workbench => "Workbench",
        _ => _rig.Mode.ToString(),
    };
    public string CarriedName() => _interaction?.Carried?.Name ?? "";
    public Node3D? AimedAt(float range) => _interaction?.PickAt(range);
    public string AimedName() => _interaction?.Aimed?.Name ?? "";
    public ActivationPromptText? AimedPrompt() => ActivationService.AimedPrompt();
    public bool ActivateDefault(string key, bool bypassBlock) => ActivationService.ActivateDefault(key, bypassBlock);

    internal bool HasLinkedActivationTarget(string key) => ActivationService.HasLinkedActivationTarget(key);
    public double AimedHoldProgress() => _interaction?.HoldProgress ?? 0;
    public bool AutoMoving() => _interaction?.AutoMove == true;
    public string MoveModeName() => _locomotion.Mode.ToString();
    public float HorizontalSpeed() => (float)new Vector2((float)Velocity.X, (float)Velocity.Z).Length();

    internal void NotifyActivation(string notice) => ActivationNoticed?.Invoke(notice);
    internal bool AcceptDoorTravel(string? key) => DoorTravelAccepted?.Invoke(key) == true;
    internal void RequestDoorTravel(Node3D door, string? cell, Transform3D landing) => DoorTravelRequested?.Invoke(door, cell, landing);
    internal float CurrentSpeed(Vector2 move)
    {
        var baseSpeed = _locomotion.CurrentSpeed(move, Movement, IsSwimming, _rig.IsAiming, InPowerArmor, MoveScale);
        if (!IsSwimming) return baseSpeed;
        var mult = SwimService.Settings.SwimSpeedMult(_locomotion.Mode == MoveMode.Sprint || _locomotion.Mode == MoveMode.Run);
        return mult > 0 ? baseSpeed * (float)mult : baseSpeed;
    }
    internal void ForceWalkForPowerLoss() => _locomotion.ForceWalk(Movement, IsSwimming, _rig.IsAiming, InPowerArmor, MoveScale);

    internal void TalkTo(Node3D node) =>
        PlayerDialogueCoordinator.TalkTo(
            node,
            ActivationService.NpcRouteOf(node),
            () => PlayerDialogueCoordinator.CanStartDialogue(this, _rig, InLockedMode() || _rig.Mode == CameraMode.Dialogue),
            target => PlayerDialogueCoordinator.EnterDialogueCamera(this, _rig, target, InLockedMode() || _rig.Mode == CameraMode.Dialogue),
            () => PlayerDialogueCoordinator.LeaveDialogueCamera(this, _rig));

    internal void SitAt(Node3D furniture) =>
        _seating.SitAt(this, _rig, furniture, () => _yaw, yaw => _yaw = yaw, TeleportTo, () => AnimationBridge);

    internal bool EnterVehicle(Node3D target) => _vehicle.EnterOrPromote(target, this, _rig);

    internal void ExitVehicle() => _vehicle.Exit(this, _rig);

    private bool InLockedMode() => _rig.Mode is CameraMode.Vats or CameraMode.Death;

    public bool RequestMovementDriver(MoveDriver requested)
    {
        if (requested is not (MoveDriver.ControlsDriven or MoveDriver.AnimationDriven or MoveDriver.AnimationDrivenAllowRotation)) return false;
        if (requested != MoveDriver.ControlsDriven && (AnimationBridge?.IsUsingBehavior != true || !CanUseAnimationMovement)) return false;
        if (Driver == requested) return true;
        Driver = requested;
        _lastMoveHeading = null;
        _motion.RootFallSpeed = 0;
        Velocity = Vector3.Zero;
        AnimationBridge?.Reset();
        return true;
    }

    public InventoryEquipBinding EquipBinding(UiDataSources sources, PipBoyHolotapeService? holotapes = null) => CombatCoordinator.EquipBinding(sources, holotapes);

    Node3D IUiPlayer.PlayerNode => this;
    bool IUiPlayer.HudSneaking => IsCrouching;
    bool IUiPlayer.HudFirstPerson => _rig.Mode is CameraMode.FirstPerson or CameraMode.IronSights;
    bool IUiPlayer.HudAiming => _rig.IsAiming;
    bool IUiPlayer.HudOnMount => _rig.Mode == CameraMode.Mount;
    float? IUiPlayer.HudEyeHeight => _locomotion.CurrentEye;
    Node3D? IUiPlayer.HudAimedNode(float range) => _interaction?.PickAimedActor(range);
    ActivationPromptText? IUiPlayer.HudPrompt() => AimedPrompt();
    string IUiPlayer.HudCarriedName() => CarriedName();
    double IUiPlayer.HudHoldProgress() => AimedHoldProgress();
    float IUiPlayer.HudActionPoints => ActionPoints;
    float IUiPlayer.HudMaxActionPoints => MaxActionPoints;
    double IUiPlayer.HudBreath => double.IsFinite(Breath) ? Breath : BreathMax;
    double IUiPlayer.HudBreathMax => BreathMax;
    bool IUiPlayer.HudBreathVisible => BreathVisible;
    WeaponController IUiPlayer.HudWeapons => Weapons;
    PlayerEquipment IUiPlayer.HudEquipment => Equipment;
    IScopeSource IUiPlayer.HudScopeSource => ScopeSource;
    PowerArmorSession? IUiPlayer.HudArmorSession => ArmorSession;
    InventoryEquipBinding IUiPlayer.HudEquipBinding(UiDataSources sources, PipBoyHolotapeService? holotapes = null) => EquipBinding(sources, holotapes);

    event Action<string> IUiPlayer.HudActivationNoticed
    {
        add => ActivationNoticed += value;
        remove => ActivationNoticed -= value;
    }

    float IUiPlayer.LookMouseSens
    {
        get => MouseSensitivity;
        set => MouseSensitivity = value;
    }

    bool IUiPlayer.LookInvertY
    {
        get => InvertY;
        set => InvertY = value;
    }

    (float MoveDead, float LookDead) IUiPlayer.StickDeadzones()
    {
        var input = GetNodeOrNull<PlayerInput>("Input");
        return (input?.MoveDeadzone ?? 0f, input?.LookDeadzone ?? 0f);
    }

    bool IUiPlayer.ApplyStickDeadzones(float move, float look)
    {
        if (GetNodeOrNull<PlayerInput>("Input") is not { } input) return false;
        input.MoveDeadzone = move;
        input.LookDeadzone = look;
        return true;
    }
    public void CaptureInteractionState()
    {
        CombatCoordinator.CaptureInteractionState();
        _savedFlashlightOn = _flashlightSuppressed || (_playerLight?.IsOn ?? _savedFlashlightOn);
    }
    public void RestoreInteractionState()
    {
        PlayerThrowables.ClearThrowables();
        CombatCoordinator.RestoreInteractionState();
        _playerLight ??= new PlayerLightHost(this);
        _playerLight.SetOn(_savedFlashlightOn);
    }

    public void SpendActionPoints(float cost) => _locomotion.SpendActionPoints(cost);

    private static PlayerController? ActionOwner() => PlayerActionStateService.ActionOwner() as PlayerController;
    private void RegisterActionOwner()
    {
        PlayerActionStateService.RegisterActionOwner(this, _locomotion, () => MaxActionPoints, () => ActionPointRecoveryDelay);
        PlayerControlLock.Current.ForceFirstPersonHandler = ApplyForceFirstPerson;
        PlayerControlLock.Current.ForceThirdPersonHandler = ApplyForceThirdPerson;
        PlayerControlLock.Current.CameraShakeHandler = ApplyCameraShake;
    }

    private void UnregisterActionOwner()
    {
        PlayerActionStateService.UnregisterActionOwner(this);
        if (ActionOwner() is null)
        {
            PlayerControlLock.Current.ForceFirstPersonHandler = null;
            PlayerControlLock.Current.ForceThirdPersonHandler = null;
            PlayerControlLock.Current.CameraShakeHandler = null;
        }
    }
    internal static ControllerActionSnapshot? CaptureActionState() => PlayerActionStateService.CaptureActionState();
    internal static bool HasActionStateForAutosave() => PlayerActionStateService.HasActionStateForAutosave();
    internal static void ApplyActionState(ControllerActionSnapshot? snapshot) => PlayerActionStateService.ApplyActionState(snapshot);
}
