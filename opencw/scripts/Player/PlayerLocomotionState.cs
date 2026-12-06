using Godot;
using OpenCommonwealth.Services.Ui.Settings;

namespace OpenCommonwealth;

internal sealed class PlayerLocomotionState
{
    public bool AlwaysRun = true;
    public bool WalkModifier;
    public bool Crouched;
    public float CurrentEye = 1.6f;
    public MoveMode Mode = MoveMode.Run;
    public Vector2 MoveDirection;
    public float TargetSpeed;
    public bool WasGrounded = true;
    public bool WasCrouching;
    public bool BlockedFromStanding;
    public bool CursorFree;
    public bool InputBlocked;
    public float ActionPoints;
    public float RecoveryDelay;
    public bool SprintExhausted;

    public void Initialize(float standEyeHeight, float maxActionPoints, bool cursorFree)
    {
        CurrentEye = standEyeHeight;
        ActionPoints = Mathf.Max(0f, maxActionPoints);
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

    public void BlockInput(PlayerInput input, PlayerInteraction? interaction, CameraRig rig)
    {
        InputBlocked = true;
        input.SuppressHeldActions();
        interaction?.CancelInput();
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
        if (!allowsMovement) return Vector2.Zero;
        var move = intent.Move;
        if (move.LengthSquared() < 0.0001 && autoMove) move = new Vector2(0f, 1f);
        return move.LengthSquared() > 1.0 ? move.Normalized() : move;
    }

    public MoveMode ResolveMode(MovementIntent intent, bool isSwimming, bool isAiming, bool isOnFloor, bool allowsMovement, bool autoMove, bool runningBlocked, bool sprintingBlocked)
    {
        if (isSwimming) return MoveMode.Swim;
        if (!sprintingBlocked && intent.WantSprint && Wish(intent, allowsMovement, autoMove).Y > 0.1f && !BlockedFromStanding &&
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
        var selected = speeds.Select(isSwimming, Mode == MoveMode.Sneak, isAiming, powerArmor);
        var dir = move.LengthSquared() > 0.0 ? move.Normalized() : Vector2.Zero;
        return selected.Speed((float)dir.X, (float)dir.Y, CurrentTier()) * speedScale;
    }

    public void UpdateCrouch(float dt, CapsuleShape3D capsule, CollisionShape3D collision, CameraRig rig, float crouchHeight, float standHeight, float crouchEyeHeight, float standEyeHeight, float crouchSpeed)
    {
        bool crouched = Mode == MoveMode.Sneak || BlockedFromStanding;

        float targetHeight = crouched ? crouchHeight : standHeight;
        float height = Mathf.MoveToward(capsule.Height, targetHeight, crouchSpeed * dt);
        capsule.Height = height;
        collision.Position = new Vector3(0f, height * 0.5f, 0f);

        float targetEye = crouched ? crouchEyeHeight : standEyeHeight;
        CurrentEye = Mathf.MoveToward(CurrentEye, targetEye, crouchSpeed * dt);
        rig.SetEyeHeight(CurrentEye);
    }

    public void UpdateActionPoints(float dt, float planarSpeed, float maxActionPoints, float sprintCost, float recovery, float recoveryDelay, MovementSet speeds, bool isSwimming, bool isAiming, bool powerArmor, float speedScale)
    {
        if (Mode == MoveMode.Sprint && planarSpeed > 0.1f)
        {
            ActionPoints = Mathf.Max(0f, ActionPoints - Mathf.Max(0f, sprintCost) * dt);
            RecoveryDelay = Mathf.Max(0f, recoveryDelay);
            if (ActionPoints <= 0f)
            {
                SprintExhausted = true;
                Mode = AlwaysRun != WalkModifier ? MoveMode.Run : MoveMode.Walk;
                TargetSpeed = CurrentSpeed(MoveDirection, speeds, isSwimming, isAiming, powerArmor, speedScale);
            }
        }
        else if (RecoveryDelay > 0f) RecoveryDelay = Mathf.Max(0f, RecoveryDelay - dt);
        else ActionPoints = Mathf.Min(Mathf.Max(0f, maxActionPoints), ActionPoints + Mathf.Max(0f, recovery) * dt);
    }

    public void SpendActionPoints(float cost, float recoveryDelay)
    {
        if (!float.IsFinite(cost) || cost <= 0f) return;
        ActionPoints = Mathf.Max(0f, ActionPoints - cost);
        RecoveryDelay = Mathf.Max(0f, recoveryDelay);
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
        if (lookEnabled && driver != MoveDriver.AnimationDriven)
            yaw -= look.X * mouseSensitivity * rig.LookScale + stickLook.X * stickLookSpeed * rig.LookScale * dt;
        if (rig.YawLimit > 0f)
            yaw = Mathf.Clamp(yaw, rig.YawAnchor - rig.YawLimit, rig.YawAnchor + rig.YawLimit);
        body.Rotation = new Vector3(0f, (float)yaw, 0f);
        if (lookEnabled)
            rig.AddPitch(-(look.Y * mouseSensitivity + stickLook.Y * stickLookSpeed * dt) * SettingsEffects.PitchSign(invertY || GameSettings.InvertLook));
    }

    public void ReportState(bool isOnFloor, bool isSwimming, out bool landed, out bool? crouchChanged)
    {
        bool grounded = isOnFloor && !isSwimming;
        landed = grounded && !WasGrounded;
        WasGrounded = grounded;

        bool crouching = Mode == MoveMode.Sneak;
        if (crouching != WasCrouching)
        {
            WasCrouching = crouching;
            crouchChanged = crouching;
        }
        else crouchChanged = null;
    }
}
