using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Player;
using OpenCommonwealth.Services.Ui.Settings;

namespace OpenCommonwealth;

internal readonly record struct PlayerControlSnapshot(
    bool FightingDisabled,
    bool CamSwitchDisabled,
    bool RunningDisabled,
    bool SprintingDisabled,
    bool SneakingDisabled,
    bool LookingDisabled,
    bool ActivateDisabled,
    bool VatsDisabled,
    bool MovementDisabled);

internal sealed class PlayerLocomotionState
{
    private readonly PlayerStanceActionPointsState _state = new();

    public bool AlwaysRun = true;
    public bool WalkModifier;
    public bool Crouched;
    public float CurrentEye { get => _state.CurrentEye; set => _state.CurrentEye = value; }
    public MoveMode Mode = MoveMode.Run;
    public Vector2 MoveDirection;
    public float TargetSpeed;
    public bool WasGrounded { get => _state.WasGrounded; set => _state.WasGrounded = value; }
    public bool WasCrouching { get => _state.WasCrouching; set => _state.WasCrouching = value; }
    public bool BlockedFromStanding;
    public bool CursorFree;
    public bool InputBlocked;
    public Func<PlayerVitals?>? VitalsSource { get; set; }
    private PlayerVitals? Vitals => VitalsSource?.Invoke();
    public bool OverEncumbered;
    public float ActionPoints
    {
        get => Vitals is { } vitals ? (float)vitals.ActionPoints : _state.ActionPoints;
        set
        {
            if (Vitals is { } vitals)
            {
                var clamped = Math.Clamp((double)value, 0.0, vitals.EffectiveMaxActionPoints);
                var delta = clamped - vitals.ActionPoints;
                if (double.IsFinite(delta) && delta != 0.0 && (clamped == 0.0 || Math.Abs(delta) > 1e-6))
                    vitals.AddActionPoints(delta);
                _state.ActionPoints = (float)vitals.ActionPoints;
            }
            else
            {
                _state.ActionPoints = value;
            }
        }
    }
    public float RecoveryDelay { get => _state.RecoveryDelay; set => _state.RecoveryDelay = value; }
    public bool SprintExhausted { get => _state.SprintExhausted; set => _state.SprintExhausted = value; }
    public PlayerActionPointsSettings ActionPointSettings = PlayerActionPointsSettings.Unavailable;
    public float MaxActionPoints;
    public float EffectiveMaxActionPoints => Vitals is { } vitals ? (float)vitals.EffectiveMaxActionPoints : MaxActionPoints;

    public void Initialize(float standEyeHeight, float maxActionPoints, bool cursorFree)
    {
        _state.Initialize(standEyeHeight, maxActionPoints);
        MaxActionPoints = Mathf.Max(0f, maxActionPoints);
        CursorFree = cursorFree;
    }

    public bool HandleCursor(PlayerInput input, bool ownsEscape, ref MovementIntent intent)
    {
        if (Input.IsKeyPressed(Key.Escape) && !ownsEscape)
        {
            CursorFree = true;
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
        else if (Input.IsMouseButtonPressed(MouseButton.Left) && CursorFree)
        {
            CursorFree = false;
            Input.MouseMode = Input.MouseModeEnum.Captured;
            intent = default;
            input.SuppressHeldActions();
        }

        if (CursorFree) return true;
        if (InputBlocked)
        {
            InputBlocked = false;
            input.SuppressHeldActions();
            intent = default;
        }
        return false;
    }

    public void BlockInput(PlayerInput input, Action? cancelInteraction, CameraRig rig)
    {
        InputBlocked = true;
        input.SuppressHeldActions();
        cancelInteraction?.Invoke();
        rig.SetIronSights(false);
    }

    public void SetFreeModeIdle()
    {
        Mode = Crouched ? MoveMode.Sneak : MoveMode.Walk;
        MoveDirection = Vector2.Zero;
        TargetSpeed = 0f;
    }

    public void SetIdleMode()
    {
        Mode = Crouched || BlockedFromStanding ? MoveMode.Sneak : MoveMode.Walk;
        MoveDirection = Vector2.Zero;
        TargetSpeed = 0f;
    }

    public void ToggleRun() => AlwaysRun = !AlwaysRun;

    public void ToggleSneak() => Crouched = !Crouched;

    public Vector2 Wish(MovementIntent intent, bool allowsMovement, bool autoMove)
    {
        var (x, y) = PlayerStanceActionPointsState.ResolveWish((float)intent.Move.X, (float)intent.Move.Y, allowsMovement, autoMove);
        return new Vector2(x, y);
    }

    public MoveMode ResolveMode(MovementIntent intent, bool isSwimming, bool isAiming, bool isOnFloor, bool allowsMovement, bool autoMove, bool runningBlocked, bool sprintingBlocked)
    {
        if (isSwimming) return MoveMode.Swim;
        if (!sprintingBlocked && !OverEncumbered && intent.WantSprint && Wish(intent, allowsMovement, autoMove).Y > 0.1f && !BlockedFromStanding &&
            !isAiming && isOnFloor && !SprintExhausted && ActionPoints > 0f)
        {
            Crouched = false;
            return MoveMode.Sprint;
        }
        if (Crouched || BlockedFromStanding) return MoveMode.Sneak;
        if (runningBlocked) return MoveMode.Walk;
        return AlwaysRun != intent.WantWalk ? MoveMode.Run : MoveMode.Walk;
    }

    public MoveTier CurrentTier() => Mode switch
    {
        MoveMode.Sprint => MoveTier.Sprint,
        MoveMode.Walk => MoveTier.Walk,
        MoveMode.Sneak => AlwaysRun != WalkModifier ? MoveTier.Run : MoveTier.Walk,
        _ => MoveTier.Run,
    };

    public float CurrentSpeed(Vector2 move, MovementSet speeds, bool isSwimming, bool isAiming, bool powerArmor, float speedScale)
    {
        var selected = speeds.ForStance(isSwimming, Mode == MoveMode.Sneak, isAiming, powerArmor);
        var dir = move.LengthSquared() > 0.0 ? move.Normalized() : Vector2.Zero;
        return selected.Speed((float)dir.X, (float)dir.Y, CurrentTier()) * speedScale;
    }

    public void UpdateCrouch(float dt, CapsuleShape3D capsule, CollisionShape3D collision, CameraRig rig, float crouchHeight, float standHeight, float crouchEyeHeight, float standEyeHeight, float crouchSpeed)
    {
        bool crouched = Mode == MoveMode.Sneak || BlockedFromStanding;
        var heights = new PlayerCrouchHeights(crouchHeight, standHeight, crouchEyeHeight, standEyeHeight, crouchSpeed);
        float height = _state.StepCrouch(dt, crouched, capsule.Height, heights);
        capsule.Height = height;
        collision.Position = new Vector3(0f, height * 0.5f, 0f);
        rig.SetEyeHeight(CurrentEye);
    }

    public void UpdateActionPoints(float dt, float planarSpeed, MovementSet speeds, bool isSwimming, bool isAiming, bool powerArmor, float speedScale)
    {
        var tick = PlayerActionPointsCalculator.Tick(
            ActionPoints,
            RecoveryDelay,
            dt,
            Mode == MoveMode.Sprint && planarSpeed > 0.1f,
            ActionPointSettings,
            EffectiveMaxActionPoints);
        ActionPoints = tick.ActionPoints;
        RecoveryDelay = tick.RecoveryDelay;
        if (!tick.DrainedToEmpty) return;
        SprintExhausted = true;
        Mode = AlwaysRun != WalkModifier ? MoveMode.Run : MoveMode.Walk;
        TargetSpeed = CurrentSpeed(MoveDirection, speeds, isSwimming, isAiming, powerArmor, speedScale);
    }

    public void SpendActionPoints(float cost)
    {
        var tick = PlayerActionPointsCalculator.Spend(ActionPoints, RecoveryDelay, cost, ActionPointSettings, EffectiveMaxActionPoints);
        ActionPoints = tick.ActionPoints;
        RecoveryDelay = tick.RecoveryDelay;
    }

    public void ForceWalk(MovementSet speeds, bool isSwimming, bool isAiming, bool powerArmor, float speedScale)
    {
        Mode = MoveMode.Walk;
        TargetSpeed = CurrentSpeed(MoveDirection, speeds, isSwimming, isAiming, powerArmor, speedScale);
    }

    public void ApplyLook(
        Node3D body,
        CameraRig rig,
        Vector2 look,
        Vector2 stickLook,
        float dt,
        float mouseSensitivity,
        float stickLookSpeed,
        bool invertY,
        MoveDriver driver,
        bool lookEnabled,
        ref double yaw)
    {
        var (lookX, lookY) = OpenCommonwealth.Core.Mods.RawMouseInputPolicy.Current.ScaleDelta((float)look.X, (float)look.Y);
        if (lookEnabled && driver != MoveDriver.AnimationDriven)
            yaw -= lookX * mouseSensitivity * rig.LookScale + stickLook.X * stickLookSpeed * rig.LookScale * dt;
        yaw += rig.ConsumeYawKick();
        if (rig.YawLimit > 0f)
            yaw = Mathf.Clamp(yaw, rig.YawAnchor - rig.YawLimit, rig.YawAnchor + rig.YawLimit);
        body.Rotation = new Vector3(0f, (float)yaw, 0f);
        if (lookEnabled)
            rig.AddPitch(-(lookY * mouseSensitivity + stickLook.Y * stickLookSpeed * dt) * SettingsEffects.PitchSign(invertY || PlayerUi.InvertLookReader?.Invoke() == true));
    }

    public void ReportState(bool isOnFloor, bool isSwimming, out bool landed, out bool? crouchChanged) =>
        _state.ReportState(isOnFloor, isSwimming, Mode == MoveMode.Sneak, out landed, out crouchChanged);

    public static PlayerControlSnapshot ReadControls()
    {
        var controls = PlayerControlLock.Current;
        bool runningDisabled = controls.IsDisabled(PlayerControlMask.Running);
        return new PlayerControlSnapshot(
            FightingDisabled: controls.IsDisabled(PlayerControlMask.Fighting),
            CamSwitchDisabled: controls.IsDisabled(PlayerControlMask.CamSwitch),
            RunningDisabled: runningDisabled,
            SprintingDisabled: runningDisabled || controls.IsDisabled(PlayerControlMask.Sprinting),
            SneakingDisabled: controls.IsDisabled(PlayerControlMask.Sneaking),
            LookingDisabled: controls.LookingDisabled,
            ActivateDisabled: controls.ActivateDisabled,
            VatsDisabled: controls.IsDisabled(PlayerControlMask.Vats),
            MovementDisabled: controls.MovementDisabled);
    }
}
