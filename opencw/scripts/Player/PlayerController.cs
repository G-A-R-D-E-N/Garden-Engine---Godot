using System;
using Godot;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Vats;

namespace OpenCommonwealth;

public partial class PlayerController : CharacterBody3D, OpenCommonwealth.Core.ISaveInteractionParticipant
{
    [Export] public float MouseSensitivity = 0.003f;
    [Export] public float StickLookSpeed = 3.0f;
    [Export] public float Acceleration = 30f;
    [Export] public float Deceleration = 40f;
    [Export] public float JumpHeight = 1.0f;
    [Export] public float SpeedScale = 1.0f;
    [Export] public float AirControl = 0.25f;
    [Export] public float MaxActionPoints = 100f;
    [Export] public float SprintCost = 12f;
    [Export] public float ActionPointRecovery = 20f;
    [Export] public float ActionPointRecoveryDelay = 1f;
    [Export] public bool PowerArmor;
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
    [Export(PropertyHint.File, "*.tscn,*.scn")] public string CharacterModelPath = PlayerRigBakerMain.DefaultOutput;
    [Export(PropertyHint.File, "*.tscn,*.scn")] public string FirstPersonModelPath = PlayerRigBakerMain.FirstPersonOutput;
    [Export(PropertyHint.Dir)] public string CharacterClipDir = PlayerAnimator.ClipDir;
    [Export(PropertyHint.Dir)] public string FirstPersonClipDir = FirstPersonAnimator.ClipDir;

    [Signal] public delegate void JumpedEventHandler();
    [Signal] public delegate void LandedEventHandler();
    [Signal] public delegate void CrouchChangedEventHandler(bool crouched);
    [Signal] public delegate void AttackRequestedEventHandler();
    [Signal] public delegate void SwimmingChangedEventHandler(bool swimming);

    private readonly PlayerLocomotionState _locomotion = new();
    private readonly PlayerMovementState _motion = new();
    private readonly PlayerWaterTracker _water = new();
    private readonly PlayerSeatingCoordinator _seating = new();
    private PlayerCombatCoordinator? _combat;
    private PlayerActivationService? _activationService;
    private PlayerMovementService? _movementService;
    private PlayerIdentityService? _identityService;
    internal PlayerPowerArmorService? _powerArmorService;

    private PlayerInput _input = null!;
    internal CameraRig _rig = null!;
    private CollisionShape3D _collision = null!;
    internal CapsuleShape3D _capsule = null!;
    internal PlayerInteraction? _interaction;
    internal LootMenu? _loot;

    private ulong _dbgFrame;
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
    public bool IsAiming => _rig.IsAiming;
    public bool IsIronSights => _rig.Mode == CameraMode.IronSights;
    public bool IsWeaponDrawn => Combat.IsWeaponDrawn;
    public bool IsReloading => Combat.IsReloading;
    public int? WeaponAnimationType => Combat.WeaponAnimationType;
    public bool IsPipBoyOpen => GameUI.Current?.Menus.TopView is OpenCommonwealth.UI.PipBoy.PipBoyMenu;
    public bool IsWalking => _locomotion.CurrentTier() == MoveTier.Walk;
    public float ActionPoints { get => _locomotion.ActionPoints; internal set => _locomotion.ActionPoints = value; }
    public bool CanAttack => ControlsEnabled && !_locomotion.CursorFree && _loot?.IsOpen != true &&
        _rig.AllowsMovement && _rig.Mode != CameraMode.Free && !IsSwimming &&
        !PlayerControlLock.Current.IsDisabled(PlayerControlMask.Fighting);
    public int MoveModeIndex => (int)_locomotion.Mode;
    public float PlanarSpeed => (float)new Vector2((float)Velocity.X, (float)Velocity.Z).Length();
    public float SpeedRatio => _locomotion.TargetSpeed > 0.01f ? Mathf.Min(1f, PlanarSpeed / _locomotion.TargetSpeed) : 0f;
    public Vector2 MoveDirection => _locomotion.MoveDirection;
    public Vector2 PlanarVelocity => MovementService.LocalPlanarVelocity();
    public float VerticalSpeed => (float)Velocity.Y;
    public float CrouchBlend => StandHeight - CrouchHeight > 0.001f
        ? Mathf.Clamp((StandHeight - _capsule.Height) / (StandHeight - CrouchHeight), 0f, 1f)
        : 0f;
    public PlayerItems Items => PlayerItems.Current;
    public PowerArmorSession? PowerArmorSession { get; internal set; }
    public WeaponController Weapons => Combat.Weapons;
    public PlayerEquipment Equipment => Combat.Equipment;
    public IScopeSource ScopeSource => Combat.ScopeSource;
    public bool CanUseAnimationMovement => ControlsEnabled && !_locomotion.CursorFree && _loot?.IsOpen != true &&
        !IsSwimming && _rig != null && _rig.Mode is not (CameraMode.Free or CameraMode.Dialogue or CameraMode.Vats or CameraMode.CharGen);

    internal double _yaw { get => _motion.Yaw; set => _motion.Yaw = value; }
    internal bool PlayerSneaking => NpcStates.IsSneaking(IsCrouching ? NpcStates.SneakingStance : 0, IsSwimming, PowerArmor);
    internal bool IsRunning => _locomotion.Mode == MoveMode.Run;
    internal VatsCritMeter CritMeter => Combat.CritMeter;

    private PlayerCombatCoordinator Combat => _combat ??= CreateCombatCoordinator();

    private PlayerCombatCoordinator CreateCombatCoordinator()
    {
        var coordinator = new PlayerCombatCoordinator(this, () => _rig, () => _locomotion.CurrentEye, () => PowerArmorSession, SpawnDrop);
        coordinator.WeaponAnimationTriggered += OnWeaponAnimationTriggered;
        return coordinator;
    }

    private void OnWeaponAnimationTriggered(PlayerWeaponAnimEvent kind) => WeaponAnimationTriggered?.Invoke(kind);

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
        Loot: () => _loot,
        Sneaking: () => PlayerSneaking,
        PowerArmorSession: () => PowerArmorSession,
        SetPowerArmorSession: session => PowerArmorSession = session,
        SetPowerArmor: active => PowerArmor = active,
        Notify: NotifyActivation,
        AllowsDoorTravel: AcceptDoorTravel,
        TravelThroughDoor: RequestDoorTravel,
        Teleport: TeleportTo,
        SitAt: SitAt,
        TalkTo: TalkTo));
    private PlayerMovementService MovementService => _movementService ??= new(new PlayerMovementContext(
        Body: this,
        State: _motion,
        Tuning: () => new PlayerMovementTuning(
            StandHeight: StandHeight,
            StandEyeHeight: StandEyeHeight,
            Acceleration: Acceleration,
            Deceleration: Deceleration,
            AirControl: AirControl,
            JumpHeight: JumpHeight,
            StepProbe: StepProbe,
            MinStepHeight: MinStepHeight,
            StepHeight: StepHeight,
            ReverseDirectionThreshold: ReverseDirectionThreshold),
        CameraBasis: () => _rig.Camera.GlobalBasis,
        CapsuleRadius: () => _capsule.Radius,
        WaterSurface: () => _water.Surface,
        CurrentSpeed: CurrentSpeed,
        JetpackThrust: (onFloor, dt) => _powerArmorService?.JetpackThrust(onFloor, dt),
        Driver: () => Driver,
        RequestDriver: RequestMovementDriver,
        AnimationBridge: () => AnimationBridge,
        LastMoveHeading: () => _lastMoveHeading,
        SetLastMoveHeading: heading => _lastMoveHeading = heading,
        Jumped: () => EmitSignal(SignalName.Jumped)));
    private PlayerAnimationView? _animationView;
    private PlayerAnimationView AnimationView => _animationView ??= new(
        Body: this,
        Mode: () => _locomotion.Mode,
        SpeedRatio: () => SpeedRatio,
        MoveDirection: () => MoveDirection,
        PlanarVelocity: () => PlanarVelocity,
        IsWalking: () => IsWalking,
        IsSwimming: () => IsSwimming,
        ActionPoints: () => ActionPoints,
        CanAttack: () => CanAttack,
        IsWeaponDrawn: () => IsWeaponDrawn,
        IsCharGenCameraActive: () => IsCharGenCameraActive,
        CrouchBlend: () => CrouchBlend,
        CameraName: CameraModeName,
        BodySex: () => BodySex,
        DriveMovement: RequestMovementDriver,
        Subscribe: (jumped, landed, attack) =>
        {
            Jumped += jumped.Invoke;
            if (landed is not null) Landed += landed.Invoke;
            AttackRequested += attack.Invoke;
        },
        Unsubscribe: (jumped, landed, attack) =>
        {
            Jumped -= jumped.Invoke;
            if (landed is not null) Landed -= landed.Invoke;
            AttackRequested -= attack.Invoke;
        },
        IsAiming: () => IsAiming || IsIronSights,
        IsPipBoyOpen: () => IsPipBoyOpen,
        IsReloading: () => IsReloading,
        WeaponAnimationType: () => WeaponAnimationType,
        SubscribeWeaponAnim: handler => WeaponAnimationTriggered += handler,
        UnsubscribeWeaponAnim: handler => WeaponAnimationTriggered -= handler);
    private PlayerIdentityService IdentityService => _identityService ??= new(this);

    public event Action<string>? ActivationNoticed;
    public event Action<Node3D, string?, Transform3D>? DoorTravelRequested;
    public Func<string?, bool>? DoorTravelAccepted;
    public static Action<PlayerController>? EnteredTree;
    public static Func<bool>? EscapeOwned;
    public static Action? HitLanded;

    public override void _EnterTree()
    {
        _water.Bind(this);
        EnteredTree?.Invoke(this);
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
        _loot = GetNodeOrNull<LootMenu>("LootMenu");

        _motion.Gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.8).AsDouble();
        bool cursorFree = Array.Exists(OS.GetCmdlineUserArgs(), a => a == "--nocapture");
        _locomotion.Initialize(StandEyeHeight, MaxActionPoints, cursorFree);
        RegisterActionOwner();
        _yaw = Rotation.Y;
        var body = GetNodeOrNull<Node3D>("Body");
        if (body != null) AttachCharacterModel(body);
        _rig.Setup(body);
        SyncPendingCharGenCamera();
        AttachFirstPersonArms();
        ActivationService.BuildActivation();
        Subscribe();
        IdentityService.TickIdentity();
        RestoreInteractionState();
        if (!cursorFree)
            Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public override void _ExitTree()
    {
        FurnitureOccupancy.Shared.Release(GetInstanceId());
        _left = true;
        UnregisterActionOwner();
        OpenCommonwealth.Core.SaveInteractionParticipants.Unregister(this);
        if (_interaction != null)
        {
            _interaction.Activated -= ActivationService.OnActivated;
            _interaction.ActivatedNothing -= ActivationService.OnActivatedNothing;
        }
        _activationService?.Unsubscribe();
        _water.Dispose(this);
    }

    public override void _PhysicsProcess(double delta)
    {
        _motion.AnimationAdvanced = false;
        SyncPipBoyAnimation();
        IdentityService.TickIdentity();
        ActivationService.SyncChildActivationSubscription();
        TickMovement(delta);
        PowerArmorSession?.Tick(delta);
        if (!_motion.AnimationAdvanced) MovementService.AdvanceAnimation(delta);
    }

    public override void _Notification(int what)
    {
        if (what != NotificationApplicationFocusOut || _input == null) return;
        _locomotion.CursorFree = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _locomotion.BlockInput(_input, _interaction, _rig);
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
        _interaction.Activated += ActivationService.OnActivated;
        _interaction.ActivatedNothing += ActivationService.OnActivatedNothing;
    }

    private void TickMovement(double delta)
    {
        var intent = _input.Poll();
        float dt = (float)delta;
        DebugTick();
        Combat.TickVitals(dt);

        UpdateWater();
        if (!ControlsEnabled || _loot?.IsOpen == true)
        {
            _locomotion.BlockInput(_input, _interaction, _rig);
            Idle(dt);
            UpdateActionPoints(dt);
            return;
        }

        if (_locomotion.HandleCursor(_input, EscapeOwned?.Invoke() == true, ref intent))
        {
            _locomotion.BlockInput(_input, _interaction, _rig);
            if (_rig.Mode != CameraMode.Free) Idle(dt);
            UpdateActionPoints(dt);
            return;
        }

        if (intent.ToggleFree) _rig.ToggleFree();
        if (_rig.Mode == CameraMode.Free)
        {
            RequestMovementDriver(MoveDriver.ControlsDriven);
            _interaction?.CancelInput();
            _locomotion.SetFreeModeIdle();
            Velocity = Vector3.Zero;
            _rig.TickFree(intent, dt);
            UpdateActionPoints(dt);
            ReportState();
            return;
        }

        _rig.SetIronSights(intent.WantIronSights && !IsSwimming);
        if (_rig.Mode == CameraMode.CharGen)
        {
            _interaction?.CancelInput();
            Idle(dt);
            UpdateActionPoints(dt);
            return;
        }

        if (InLockedMode())
        {
            if (intent.ActivateReleased || intent.ToggleVats) _rig.ExitTransient();
            _interaction?.CancelInput();
            Idle(dt);
            UpdateActionPoints(dt);
            return;
        }

        bool seated = _rig.Mode is CameraMode.Furniture or CameraMode.Mount;
        var controls = PlayerControlLock.Current;
        if (seated && intent.ActivateReleased && !controls.ActivateDisabled) LeaveSeat();

        if (intent.TogglePov && !controls.IsDisabled(PlayerControlMask.CamSwitch)) _rig.TogglePov();
        if (!seated && intent.ToggleRun && !controls.IsDisabled(PlayerControlMask.Running)) _locomotion.ToggleRun();
        if (!seated && !IsSwimming && intent.ToggleSneak && !controls.IsDisabled(PlayerControlMask.Sneaking)) _locomotion.ToggleSneak();

        bool rotateCarry = intent.RotateCarried && _interaction?.Carried != null;
        _locomotion.ApplyLook(this, _rig, intent.Look, intent.LookStick, dt, MouseSensitivity, StickLookSpeed, InvertY, Driver, !rotateCarry && !controls.LookingDisabled, ref _motion.Yaw);

        bool wasCarrying = _interaction?.Carried != null;
        if (!seated && !controls.ActivateDisabled)
            _interaction?.Tick(intent, dt);
        else if (controls.ActivateDisabled)
            _interaction?.CancelInput();
        if (!seated && intent.ToggleVats && !controls.IsDisabled(PlayerControlMask.Vats))
            Combat.TryOpenVats(_interaction, (aimed, done, focused) => VatsLauncher.Start(new VatsPlayer(this, () => Weapons, CritMeter, () => ActionPoints, () => MaxActionPoints, SpendActionPoints), _rig.Camera, aimed, done, focused: focused));

        if (_loot?.IsOpen == true || !_rig.AllowsMovement || controls.MovementDisabled)
        {
            _interaction?.CancelInput();
            Idle(dt);
            UpdateActionPoints(dt);
            return;
        }
        if (_interaction?.Carried == null) _rig.Zoom(intent.CarryDistanceDelta);
        _locomotion.BlockedFromStanding = _capsule.Height < StandHeight && !MovementService.CanStand();
        if (!intent.WantSprint) _locomotion.SprintExhausted = false;
        _locomotion.WalkModifier = intent.WantWalk;
        bool runningBlocked = PlayerControlLock.Current.IsDisabled(PlayerControlMask.Running);
        bool sprintingBlocked = runningBlocked || PlayerControlLock.Current.IsDisabled(PlayerControlMask.Sprinting);
        _locomotion.Mode = _locomotion.ResolveMode(intent, IsSwimming, _rig.IsAiming, IsOnFloor(), _rig.AllowsMovement, _interaction?.AutoMove == true, runningBlocked, sprintingBlocked);
        _locomotion.UpdateCrouch(dt, _capsule, _collision, _rig, CrouchHeight, StandHeight, CrouchEyeHeight, StandEyeHeight, CrouchSpeed);

        Vector2 move = _locomotion.Wish(intent, _rig.AllowsMovement, _interaction?.AutoMove == true);
        MovementService.UpdateReversal(move);
        _locomotion.MoveDirection = move;
        _locomotion.TargetSpeed = CurrentSpeed(move);
        if (intent.WantThrow && CanAttack && !wasCarrying)
            EmitSignal(SignalName.AttackRequested);
        (_powerArmorService ??= new PlayerPowerArmorService(this, _rig, _locomotion, () => PowerArmorSession, ForceWalkForPowerLoss, handler => Jumped += handler.Invoke)).Tick(dt, intent);
        Combat.TickWeapons(intent, dt, wasCarrying, CanAttack);
        UpdateActionPoints(dt);
        MovementService.AdvanceAnimation(dt);
        if (IsSwimming) MovementService.ApplySwimming(move, intent.Elevate, dt);
        else if (Driver != MoveDriver.ControlsDriven) MovementService.ApplyRootMotion(dt);
        else
        {
            if (!intent.WantJump) MovementService.ClimbStep(move);
            MovementService.ApplyMotion(move, intent.WantJump, dt);
        }
        ReportState();

        _rig.PostMove(dt);
        _interaction?.PostMove(dt);
    }

    private void Idle(float dt)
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

    private void UpdateActionPoints(float dt) =>
        _locomotion.UpdateActionPoints(dt, PlanarSpeed, MaxActionPoints, SprintCost, ActionPointRecovery, ActionPointRecoveryDelay, Movement, IsSwimming, _rig.IsAiming, PowerArmor, SpeedScale);

    private void UpdateWater()
    {
        if (!_water.Update(GlobalPosition, StandHeight)) return;
        if (IsSwimming)
        {
            _locomotion.Crouched = false;
            RequestMovementDriver(MoveDriver.ControlsDriven);
        }
        EmitSignal(SignalName.SwimmingChanged, IsSwimming);
    }

    private void ReportState()
    {
        _locomotion.ReportState(IsOnFloor(), IsSwimming, out var landed, out var crouchChanged);
        if (landed) EmitSignal(SignalName.Landed);
        if (crouchChanged is { } crouched) EmitSignal(SignalName.CrouchChanged, crouched);
    }

    private void DebugTick()
    {
        if (!LogState || ++_dbgFrame % 30 != 0) return;
        double spd = new Vector2((float)Velocity.X, (float)Velocity.Z).Length();
        GD.Print($"[PC] cam={_rig.Mode} move={_locomotion.Mode} spd={spd:0.00} aim={_interaction?.Aimed?.Name} carry={_interaction?.Carried?.Name} auto={_interaction?.AutoMove} onFloor={IsOnFloor()}");
    }

    public void LookBy(Vector2 relative)
    {
        var look = GameSettings.ScaleLook(relative);
        _locomotion.ApplyLook(this, _rig, look, Vector2.Zero, 0f, MouseSensitivity, StickLookSpeed, InvertY, Driver, true, ref _motion.Yaw);
        _rig.PostMove(0f);
    }

    public void TeleportTo(Vector3 position, float yaw)
    {
        FurnitureOccupancy.Shared.Release(GetInstanceId());
        _seating.Clear();
        _lastMoveHeading = null;
        RequestMovementDriver(MoveDriver.ControlsDriven);
        AnimationBridge?.Reset();
        GlobalPosition = position;
        _yaw = yaw;
        Rotation = new Vector3(0f, yaw, 0f);
        Velocity = Vector3.Zero;
        _interaction?.CancelInput();
        _locomotion.WasGrounded = false;
        UpdateWater();
        _rig.ResetView();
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
    internal float CurrentSpeed(Vector2 move) => _locomotion.CurrentSpeed(move, Movement, IsSwimming, _rig.IsAiming, PowerArmor, SpeedScale);
    internal void ForceWalkForPowerLoss() => _locomotion.ForceWalk(Movement, IsSwimming, _rig.IsAiming, PowerArmor, SpeedScale);

    internal void TalkTo(Node3D node) =>
        PlayerDialogueCoordinator.TalkTo(
            node,
            ActivationService.NpcRouteOf(node),
            () => PlayerDialogueCoordinator.CanStartDialogue(this, _rig, InLockedMode()),
            target => PlayerDialogueCoordinator.EnterDialogueCamera(this, _rig, target, InLockedMode()),
            () => PlayerDialogueCoordinator.LeaveDialogueCamera(this, _rig));

    internal void SitAt(Node3D furniture) =>
        _seating.SitAt(this, _rig, furniture, () => _yaw, yaw => _yaw = yaw, TeleportTo, () => AnimationBridge);

    private void LeaveSeat() => _seating.LeaveSeat(this, _rig, TeleportTo);

    internal bool StartScriptDialogueCamera(Node3D target)
    {
        if (!IsInsideTree() || _rig.Mode is CameraMode.Vats or CameraMode.Free or CameraMode.Furniture or CameraMode.Mount or CameraMode.CharGen) return false;
        _rig.EnterDialogue(target);
        return true;
    }

    internal void StopScriptDialogueCamera() => PlayerDialogueCoordinator.LeaveDialogueCamera(this, _rig);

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

    public InventoryEquipBinding EquipBinding(UiDataSources sources) => Combat.EquipBinding(sources);
    public void CaptureInteractionState() => Combat.CaptureInteractionState();
    public void RestoreInteractionState() => Combat.RestoreInteractionState();
    private bool SpawnDrop(DroppedItem drop) => PlayerDropService.Spawn(this, _rig.Camera, drop);

    public void SpendActionPoints(float cost) => _locomotion.SpendActionPoints(cost, ActionPointRecoveryDelay);

    private static PlayerController? ActionOwner() => PlayerActionStateService.ActionOwner() as PlayerController;
    private void RegisterActionOwner() => PlayerActionStateService.RegisterActionOwner(this, _locomotion, () => MaxActionPoints, () => ActionPointRecoveryDelay);
    private void UnregisterActionOwner() => PlayerActionStateService.UnregisterActionOwner(this);
    internal static ControllerActionSnapshot? CaptureActionState() => PlayerActionStateService.CaptureActionState();
    internal static bool HasActionStateForAutosave() => PlayerActionStateService.HasActionStateForAutosave();
    internal static void ApplyActionState(ControllerActionSnapshot? snapshot) => PlayerActionStateService.ApplyActionState(snapshot);
}
