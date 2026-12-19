using System;
using Godot;
using OpenCommonwealth.Core;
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
    private float MoveScale => SpeedScale * (float)PlayerLimbs.Current.MoveSpeedMult;
    [Export] public float AirControl = 0.25f;
    private readonly PlayerActionPointsDriver _actionPoints = new();
    public float MaxActionPoints => _actionPoints.MaxActionPoints;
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

    [Export] public float StepHeight = 0.45f;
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
    private PlayerSwimService? _swimService;
    private readonly PlayerSeatingCoordinator _seating = new();
    private OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge? _sleepWait;
    private readonly StaggerClock _staggerClock = new();
    private PlayerCombatCoordinator? _combat;
    private PlayerActivationService? _activationService;
    private PlayerMovementService? _movementService;
    private PlayerIdentityService? _identityService;
    internal PlayerPowerArmorService? _powerArmorService;
    internal PlayerLightHost? _playerLight;
    internal bool _savedFlashlightOn;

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
    internal double? _lastMoveHeading;
    public event Action<PlayerWeaponAnimEvent>? WeaponAnimationTriggered;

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
    public OpenCommonwealth.Services.Ui.Records.UpperBodyLayerProfile UpperBodyProfile => CombatCoordinator.UpperBodyProfile;
    public bool IsPipBoyOpen => PlayerUi.PipBoyOpenReader?.Invoke() == true;
    public bool IsFlashlightOn => _playerLight?.IsOn ?? _savedFlashlightOn;
    public bool IsWalking => _locomotion.CurrentTier() == MoveTier.Walk;
    public float ActionPoints { get => _locomotion.ActionPoints; internal set => _locomotion.ActionPoints = value; }
    public bool CanAttack => ControlsEnabled && !_locomotion.CursorFree && !ActivationService.IsLootOpen &&
        _rig.AllowsMovement && _rig.Mode != CameraMode.Free && !IsSwimming && !PlayerKnockedDown && !PlayerStaggered &&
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
    public WeaponController Weapons => CombatCoordinator.Weapons;
    public PlayerEquipment Equipment => CombatCoordinator.Equipment;
    public IScopeSource ScopeSource => CombatCoordinator.ScopeSource;
    public bool CanUseAnimationMovement => ControlsEnabled && !_locomotion.CursorFree && !ActivationService.IsLootOpen &&
        !IsSwimming && _rig != null && _rig.Mode is not (CameraMode.Free or CameraMode.Dialogue or CameraMode.Vats or CameraMode.CharGen);

    internal double _yaw { get => _motion.Yaw; set => _motion.Yaw = value; }
    internal bool PlayerSneaking => PlayerActivationService.IsPlayerSneaking(IsCrouching, IsSwimming, InPowerArmor);
    internal bool IsRunning => _locomotion.Mode == MoveMode.Run;

    private PlayerSwimService SwimService => _swimService ??= new PlayerSwimService(
        () => PlayerWeaponRecords.PlayerStatValue("Endurance") ?? 0,
        () => _locomotion.CurrentEye,
        () => GlobalPosition,
        () => _water.WaterTypeKey,
        amount => PlayerHealth.Current?.AddHealth(-amount),
        PlayerHealth.Irradiate);

    private PlayerCombatCoordinator CombatCoordinator => _combat ??= CreateCombatCoordinator();

    internal void CombatCoordinatorStopFireLoop() => _combat?.StopFireLoop();

    internal void PresentVatsShot() => CombatCoordinator.PresentVatsShot();

    private PlayerCombatCoordinator CreateCombatCoordinator()
    {
        var coordinator = new PlayerCombatCoordinator(new PlayerCombatHost { Owner = this, Rig = () => _rig, EyeHeight = () => _locomotion.CurrentEye, PowerArmor = () => ArmorSession, OnHitLanded = () => PlayerUi.HitLanded?.Invoke(), State = new PlayerCombatHostState { PlayerSneaking = () => PlayerSneaking, ActionPoints = () => ActionPoints, SpendActionPoints = cost => SpendActionPoints((float)cost) } });
        coordinator.WeaponAnimationTriggered += OnWeaponAnimationTriggered;
        coordinator.Equipment.ArmorChanged += QueueWornBodyRebuild;
        return coordinator;
    }

    private void OnWeaponAnimationTriggered(PlayerWeaponAnimEvent kind) => WeaponAnimationTriggered?.Invoke(kind);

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
        LookRelative: LookBy));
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
                () => UpperBodyProfile),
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
        if (_interaction is { } interaction) interaction.SetGravity(_motion.Gravity);
        bool cursorFree = Array.Exists(OS.GetCmdlineUserArgs(), a => a == "--nocapture");
        _actionPoints.Refresh(_locomotion, force: true);
        _locomotion.Initialize(StandEyeHeight, MaxActionPoints, cursorFree);
        RegisterActionOwner();
        _yaw = Rotation.Y;
        _playerLight ??= new PlayerLightHost(this);
        var body = GetNodeOrNull<Node3D>("Body");
        if (body != null)
            PlayerReadyRigLoader.QueueAttach(this, CharacterModelPath, () => { if (GodotObject.IsInstanceValid(body) && body.GetNodeOrNull<Node3D>("Model") == null) AttachCharacterModel(body); });
        _rig.Setup(body);
        SyncPendingCharGenCamera();
        PlayerReadyRigLoader.QueueAttach(this, FirstPersonModelPath, () => { if (GodotObject.IsInstanceValid(_rig) && _rig.Camera.GetNodeOrNull<Node3D>("Arms") == null) AttachFirstPersonArms(); });
        ActivationService.BuildActivation();
        Subscribe();
        IdentityService.TickIdentity();
        RestoreInteractionState();
        if (!cursorFree)
            Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public override void _ExitTree()
    {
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

    internal void ApplyExplosionKnockdown(int staggerMagnitude, KnockbackSettings knockback)
    {
        _staggerClock.UseSettings(knockback);
        _staggerClock.ApplyMagnitude(staggerMagnitude);
    }

    public override void _PhysicsProcess(double delta)
    {
        double safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampPhysicsDelta(delta);
        if (safeDelta <= 0.0) return;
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

    public override void _Notification(int what)
    {
        if (what == NotificationUnpaused && _input != null) DropHeldInput();
        if (what != NotificationApplicationFocusOut || _input == null) return;
        _locomotion.CursorFree = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _locomotion.BlockInput(_input, _interaction is { } interaction ? interaction.CancelInput : null, _rig);
    }

    private void AttachCharacterModel(Node3D body, bool forceReload = false)
    {
        if (PlayerRigBuilder.AttachModel(body, CharacterModelPath, forceReload, _eyeAppearance) is { } model)
            AnimationBridge = AnimationGraphBridge.Attach(AnimationView, model, CharacterClipDir);
    }

    private void AttachFirstPersonArms()
    {
        if (PlayerRigBuilder.AttachArms(_rig.Camera, FirstPersonModelPath) is { } arms
            && FirstPersonAnimator.Attach(AnimationView, arms, FirstPersonClipDir) == null)
            arms.QueueFree();
    }

    private void Subscribe()
    {
        _left = false;
        _water.EnsureRegistered(this, StandHeight);
        OpenCommonwealth.Core.SaveInteractionParticipants.Register(this);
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

    private static void SendGrab(Node3D held) => ScriptRuntimeAccess.Of(held)?.GrabStateChanged(held, true);

    private static void SendRelease(Node3D held) => ScriptRuntimeAccess.Of(held)?.GrabStateChanged(held, false);

    private void TickMovement(double delta)
    {
        if (_interaction is { } interaction) _input.WheelStepValue = interaction.Settings.WheelStepValue;
        var intent = _input.Poll();
        float dt = (float)delta;
        DebugTick();
        CombatCoordinator.TickVitals(dt);
        UpdateWater();
        TickSwim(dt);
        if (TickEarlyExits(ref intent, dt)) { CombatCoordinator.CancelThrow(); return; }
        TickMain(intent, dt);
    }
    private bool TickEarlyExits(ref MovementIntent intent, float dt)
    {
        if (GameUI.Current?.Menus.TopView is UI.Vats.VatsMenu)
        {
            BlockInput();
            IdleFrame(dt);
            return true;
        }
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
        if (!InLockedMode()) return false;
        if (intent.ActivateReleased || intent.ToggleVats) _rig.ExitTransient();
        _interaction?.CancelInput();
        IdleFrame(dt);
        UpdateActionPoints(dt);
        return true;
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
    private void TickToggles(MovementIntent intent, bool seated, PlayerControlSnapshot controls)
    {
        if (seated && intent.ActivateReleased && !controls.ActivateDisabled && !_seating.ExitBlocked(this)) LeaveSeat();
        if (intent.ToggleFlashlight && _playerLight is not null) { _playerLight.Toggle(); _savedFlashlightOn = _playerLight.IsOn; }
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
            CombatCoordinator.OpenVats(_interaction?.Settings.ActivateRangeValue ?? 0f, _interaction is { } interaction ? interaction.PickVatsTarget : null, () => ActionPoints, () => MaxActionPoints, SpendActionPoints);
        if (!BlockedForMotion(controls)) return true;
        _interaction?.CancelInput();
        IdleFrame(dt);
        UpdateActionPoints(dt);
        return false;
    }
    private bool BlockedForMotion(PlayerControlSnapshot controls) =>
        ActivationService.IsLootOpen || !_rig.AllowsMovement || controls.MovementDisabled || PlayerKnockedDown || PlayerStaggered;
    private void TickMotion(MovementIntent intent, float dt, bool wasCarrying, PlayerControlSnapshot controls)
    {
        if (_interaction?.Carried == null) _rig.Zoom(intent.CarryDistanceDelta);
        _locomotion.BlockedFromStanding = _capsule.Height < StandHeight && !MovementService.CanStand();
        if (!intent.WantSprint) _locomotion.SprintExhausted = false;
        var burdened = _burden.Blocked(dt);
        _locomotion.WalkModifier = burdened ? _locomotion.AlwaysRun : intent.WantWalk;
        _locomotion.Mode = _locomotion.ResolveMode(intent, IsSwimming, _rig.IsAiming, IsOnFloor(), _rig.AllowsMovement, _interaction?.AutoMove == true, controls.RunningDisabled || burdened, controls.SprintingDisabled || _burden.Overloaded);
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
    private void ApplyMotion(Vector2 move, MovementIntent intent, float dt)
    {
        if (IsSwimming) MovementService.ApplySwimming(move, intent.Elevate, dt);
        else if (Driver != MoveDriver.ControlsDriven) MovementService.ApplyRootMotion(dt);
        else
        {
            if (!intent.WantJump) MovementService.ClimbStep(move);
            MovementService.ApplyMotion(move, intent.WantJump, dt);
        }
    }

    private void IdleFrame(float dt)
    {
        _lastMoveHeading = null;
        _locomotion.SetIdleMode();
        if (CanUseAnimationMovement) MovementService.AdvanceAnimation(dt);
        if (CanUseAnimationMovement && Driver != MoveDriver.ControlsDriven) MovementService.ApplyRootMotion(dt);
        else
        {
            RequestMovementDriver(MoveDriver.ControlsDriven);
            AnimationBridge?.Reset();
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
        bool changed = _water.Update(GlobalPosition, StandHeight);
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
    }

    private void ReportState()
    {
        _locomotion.ReportState(IsOnFloor(), IsSwimming, out var landed, out var crouchChanged);
        if (landed)
        {
            EmitSignal(SignalName.Landed);
            FootstepEdge(OpenCommonwealth.Services.Combat.FootstepCategory.Landing);
        }
        if (crouchChanged is { } crouched) EmitSignal(SignalName.CrouchChanged, crouched);
    }

    private void FootstepEdge(OpenCommonwealth.Services.Combat.FootstepCategory category)
    {
        var steps = GetNodeOrNull<PerceptionFootsteps>(PerceptionFootsteps.NodeName);
        steps?.Edge(category, GlobalPosition);
        if (steps is null) CellAudio.Current?.PlayEdge(category, GlobalPosition);
    }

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

    public void TeleportTo(Vector3 position, float yaw)
    {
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
        UpdateWater();
        _rig.ResetView();
        if (left is not null) ScriptRuntimeAccess.Of(this)?.StoodUp(this, left);
    }

    public string CameraModeName() => _rig.Mode.ToString();
    public string CarriedName() => _interaction?.Carried?.Name ?? "";
    public Node3D? AimedAt(float range) => _interaction?.PickAt(range);
    public string AimedName() => _interaction?.Aimed?.Name ?? "";
    public ActivationPromptText? AimedPrompt() => ActivationService.AimedPrompt();
    public bool ActivateDefault(string key, bool bypassBlock) => ActivationService.ActivateDefault(key, bypassBlock);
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
            () => PlayerDialogueCoordinator.CanStartDialogue(this, _rig, InLockedMode()),
            target => PlayerDialogueCoordinator.EnterDialogueCamera(this, _rig, target, InLockedMode()),
            () => PlayerDialogueCoordinator.LeaveDialogueCamera(this, _rig));

    internal void SitAt(Node3D furniture) =>
        _seating.SitAt(this, _rig, furniture, () => _yaw, yaw => _yaw = yaw, TeleportTo, () => AnimationBridge);

    private bool InLockedMode() => _rig.Mode is CameraMode.Dialogue or CameraMode.Vats;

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
        _savedFlashlightOn = _playerLight?.IsOn ?? _savedFlashlightOn;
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
        PlayerControlLock.Current.CameraShakeHandler = ApplyCameraShake;
    }

    private void UnregisterActionOwner()
    {
        PlayerActionStateService.UnregisterActionOwner(this);
        if (ActionOwner() is null)
        {
            PlayerControlLock.Current.ForceFirstPersonHandler = null;
            PlayerControlLock.Current.CameraShakeHandler = null;
        }
    }
    internal static ControllerActionSnapshot? CaptureActionState() => PlayerActionStateService.CaptureActionState();
    internal static bool HasActionStateForAutosave() => PlayerActionStateService.HasActionStateForAutosave();
    internal static void ApplyActionState(ControllerActionSnapshot? snapshot) => PlayerActionStateService.ApplyActionState(snapshot);
}
