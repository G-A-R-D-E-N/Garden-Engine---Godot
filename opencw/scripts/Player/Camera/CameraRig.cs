using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

public partial class CameraRig : Node3D
{
    private static readonly Vector3 AxisX = new(1f, 0f, 0f);
    private static readonly Vector3 AxisFwd = new(0f, 0f, -1f);
    [Export] public float ThirdPersonDistance = 3.0f;
    [Export] public float ThirdPersonHeight = 0.4f;
    [Export] public float MinPitch = -1.4f;
    [Export] public float MaxPitch = 1.4f;
    [Export] public float FreeSpeed = 6f;
    private const float DefaultFreeFastScale = 4f;
    [Export] public float FreeFastMultiplier = DefaultFreeFastScale;
    [Export] public float FreeSensitivity = 0.003f;
    [Export] public float FreeStickLookSpeed = 3.0f;
    [Export] public float BlendSpeed = 6f;
    [Export] public float CameraRadius = 0.15f;
    [Export] public float MinThirdPersonDistance = 0.5f;
    [Export] public float MaxThirdPersonDistance = 6f;

    public CameraMode Mode { get; private set; } = CameraMode.FirstPerson;
    public CameraMode Pov { get; private set; } = CameraMode.FirstPerson;
    public bool AllowsMovement => !ChoreographyActive && Transition?.Active != true && CurrentPose().AllowsMovement;
    public bool ChoreographyActive { get; private set; }
    public float Pitch => (float)_pitch;
    public float LookScale => IsAiming ? 0.6f : CurrentPose().LookScale;
    public bool IsAiming => _ironSights && Mode is CameraMode.FirstPerson or CameraMode.ThirdPerson or CameraMode.IronSights;
    public float YawLimit => CurrentPose().YawLimit;
    public double YawAnchor { get; private set; }
    public Camera3D Camera => _camera;
    public PowerArmorCameraTransition? Transition { get; set; }

    private readonly CameraShakeImpulse _shake = new();
    private readonly CharGenCameraHost _charGen = new();
    private readonly ScopeStabilizationState _scopeStabilization = new();
    private readonly VanityOrbitState _vanity = new();
    private Camera3D _camera = null!;
    private Node3D? _body;
    private Node3D? _focus;
    private Node3D? _dialogueCounterpart;
    private double _pitch;
    private double _pendingYawKick;
    private float _eyeHeight = 1.71f;
    private double _freeYaw;
    private double _freePitch;
    private bool _ironSights;
    private bool _isSprinting;
    private CameraThirdPersonProfile _thirdPersonProfile;
    private float? _zoomFovMultiplier;
    private Vector3 _zoomCameraOffset;
    private string? _zoomImageSpaceModifierKey;
    private string? _appliedZoomIsmKey;
    private float _swayPhase;
    private float _workbenchYawOffset;
    private float _workbenchZoomDelta;
    private float _deathOrbitYaw;
    private float _deathZoomOffset;
    public const float DeathOrbitRadiansPerSecond = 0.22f;
    public const float DeathPullBackMetersPerSecond = 0.35f;
    public const float DeathMaxPullBackMeters = 2.0f;
    private DialogueCameraShot _dialogueShot = DialogueCameraShot.Frontal();
    private bool _furnitureThirdPerson;
    private bool _mountFirstPerson;
    private float _mountSpeedRatio;
    private float _mountChaseDistance = 5.8f;
    private float _mountChaseHeight = 2.15f;
    private Vector3 _mountCamPos;
    private bool _mountCamPrimed;
    private CameraMode? _transient;
    private CameraMode? _beforeFree;
    private Vector3 _blendedOffset;
    private bool _transitioning;
    private float _blendedFov = 75f;
    private Vector3 _choreoPos;
    private Vector3 _choreoLookAt;
    private float _choreoFov = 60f;
    private bool _killMoveCameraActive;

    public bool IsVanityActive => _vanity.Active;
    public float VanityYawOffset => _vanity.YawOffset;
    public float VanityPitchOffset => _vanity.PitchOffset;
    public bool IsHoldingBreath => _scopeStabilization.HoldingBreath;
    public string? ActiveZoomImageSpaceModifierKey => IsAiming ? _zoomImageSpaceModifierKey : null;
    public float? ActiveZoomFovMultiplier => _zoomFovMultiplier;

    public override void _Ready()
    {
        _camera = GetNode<Camera3D>("Camera3D");
        PairedKillMoveHost.KillMoveCameraRequested += OnKillMoveCameraRequested;
        PairedKillMoveHost.KillMoveCameraEnded += OnKillMoveCameraEnded;
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        PairedKillMoveHost.KillMoveCameraRequested -= OnKillMoveCameraRequested;
        PairedKillMoveHost.KillMoveCameraEnded -= OnKillMoveCameraEnded;
        SyncZoomImageSpaceModifier(null);
        _charGen.Release();
    }

    private void OnKillMoveCameraRequested(Node3D attacker, Node3D victim, bool lethal)
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
        if (_body is not null && !ReferenceEquals(_body, attacker) && !ReferenceEquals(_body, victim)) return;
        if (!GodotObject.IsInstanceValid(attacker) || !GodotObject.IsInstanceValid(victim) || !attacker.IsInsideTree() || !victim.IsInsideTree()) return;
        var aPos = attacker.GlobalPosition;
        var vPos = victim.GlobalPosition;
        var mid = (aPos + vPos) * 0.5f + Vector3.Up * 1.35f;
        var axis = vPos - aPos;
        axis.Y = 0f;
        var side = axis.LengthSquared() > 1e-4f ? new Vector3(-axis.Z, 0f, axis.X).Normalized() : Vector3.Right;
        float dist = lethal ? 2.4f : 2.8f;
        var camPos = mid + side * dist + Vector3.Up * 0.45f;
        _killMoveCameraActive = true;
        SetChoreography(camPos, mid, lethal ? 50f : 55f);
    }

    private void OnKillMoveCameraEnded()
    {
        if (!_killMoveCameraActive) return;
        _killMoveCameraActive = false;
        ClearChoreography();
    }

    public void Setup(Node3D? body)
    {
        _body = body;
        _blendedOffset = CurrentPose().Offset;
        _blendedFov = CameraPoses.Scaled(CurrentPose().PoseFovDeg);
        ApplyMode();
    }

    public void SetEyeHeight(float eye) => _eyeHeight = eye;

    public void Shake(double strength, double duration) => _shake.Start(strength, duration);

    public void AddPitch(double delta) =>
        _pitch = Mathf.Clamp(_pitch + delta * LookScale, (double)MinPitch, (double)MaxPitch);

    public void Kick(double radians) => Kick(radians, 0.0);

    public void Kick(double pitch, double yaw)
    {
        if (double.IsFinite(pitch))
            _pitch = Mathf.Clamp(_pitch + pitch, (double)MinPitch, (double)MaxPitch);
        if (double.IsFinite(yaw))
            _pendingYawKick += yaw;
    }

    public double ConsumeYawKick()
    {
        var kick = _pendingYawKick;
        _pendingYawKick = 0.0;
        return kick;
    }

    public void ForceFirstPerson()
    {
        Pov = CameraMode.FirstPerson;
        _ironSights = false;
        ApplyMode();
    }

    public void ForceThirdPerson(bool announce = true)
    {
        Pov = CameraMode.ThirdPerson;
        if (announce) PapyrusRuntime.Find(this)?.PlayerSession.Raise(TutorialEvents.ThirdPersonEntered);
        ApplyMode();
    }

    public void TogglePov()
    {
        if (Mode == CameraMode.Mount)
        {
            _mountFirstPerson = !_mountFirstPerson;
            _mountCamPrimed = false;
            ApplyMode();
            return;
        }
        if (_transient != null) return;
        Pov = Pov == CameraMode.ThirdPerson ? CameraMode.FirstPerson : CameraMode.ThirdPerson;
        if (Pov == CameraMode.ThirdPerson) PapyrusRuntime.Find(this)?.PlayerSession.Raise(TutorialEvents.ThirdPersonEntered);
        ApplyMode();
    }

    public void ToggleFree()
    {
        if (_transient is CameraMode.CharGen or CameraMode.Death) return;
        if (Mode == CameraMode.Free) _transient = _beforeFree;
        else { _beforeFree = _transient; _transient = CameraMode.Free; }
        ApplyMode();
    }

    public void SetIronSights(bool on)
    {
        if (_ironSights == on) return;
        _ironSights = on;
        PapyrusRuntime.Find(this)?.PlayerSession.Raise(on ? TutorialEvents.IronSightsEntered : TutorialEvents.IronSightsExited);
        ApplyMode();
    }

    public void SetThirdPersonProfile(CameraThirdPersonProfile profile)
    {
        float span = Mathf.Max(0.01f, MaxThirdPersonDistance - MinThirdPersonDistance);
        float zoom = Mathf.Clamp((ThirdPersonDistance - MinThirdPersonDistance) / span, 0f, 1f);
        _thirdPersonProfile = profile with { ZoomFraction = zoom };
    }

    public void SetSprinting(bool sprinting) => _isSprinting = sprinting;

    public void SetZoomProperties(float? fovMultiplier, Vector3 cameraOffset, string? imageSpaceModifierKey = null)
    {
        _zoomFovMultiplier = fovMultiplier is { } m && float.IsFinite(m) && m > 0f ? m : null;
        _zoomCameraOffset = cameraOffset.IsFinite() ? cameraOffset : Vector3.Zero;
        _zoomImageSpaceModifierKey = string.IsNullOrWhiteSpace(imageSpaceModifierKey) ? null : imageSpaceModifierKey;
        SyncZoomImageSpaceModifier(ActiveZoomImageSpaceModifierKey);
    }

    private void SyncZoomImageSpaceModifier(string? key)
    {
        if (string.Equals(_appliedZoomIsmKey, key, StringComparison.OrdinalIgnoreCase)) return;
        if (_appliedZoomIsmKey is { } oldKey)
            PlayImageSpaceHost.Modifiers.Remove(oldKey);
        _appliedZoomIsmKey = key;
        if (key is { } newKey)
            PlayImageSpaceHost.Modifiers.Apply(newKey, 1.0);
    }

    public float UpdateScopeBreathHold(bool wantsHoldBreath, bool hasScope, float availableAp, float dt)
    {
        var effectiveDt = dt;
        if (wantsHoldBreath && hasScope && IsAiming && WeaponHitEffectsHost.Perks is { } perks)
        {
            var breathFactor = perks.ScopeHoldBreath("Player", 1.0);
            if (double.IsFinite(breathFactor) && breathFactor > 0.0) effectiveDt = (float)(dt / breathFactor);
        }
        var stability = _scopeStabilization.Update(wantsHoldBreath, hasScope && IsAiming, availableAp, effectiveDt);
        if (hasScope && IsAiming && WeaponHitEffectsHost.Perks is { } stabPerks)
            stability = (float)stabPerks.ApplyOr(OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModAimStability, "Player", stability);
        return stability;
    }

    public bool TickVanity(float dt, bool hasMovementInput, bool povHeld, float lookX, float lookY, float idleTimeout = VanityOrbitState.DefaultIdleTimeoutSeconds)
    {
        bool inThird = _transient is null && Pov == CameraMode.ThirdPerson;
        return _vanity.Tick(dt, inThird, hasMovementInput, povHeld, lookX, lookY, idleTimeout);
    }

    public void EnterTerminal(Node3D terminal)
    {
        if (!GodotObject.IsInstanceValid(terminal)) return;
        EnterFocused(CameraMode.Terminal, terminal);
        SnapStationPose();
    }

    public void EnterWorkbench(Node3D station)
    {
        if (!GodotObject.IsInstanceValid(station)) return;
        _workbenchYawOffset = 0f;
        _workbenchZoomDelta = 0f;
        EnterFocused(CameraMode.Workbench, station);
        SnapStationPose();
    }

    public void EnterDeath(Node3D body)
    {
        if (!GodotObject.IsInstanceValid(body)) return;
        _deathOrbitYaw = 0f;
        _deathZoomOffset = 0f;
        EnterFocused(CameraMode.Death, body);
        ResetView();
    }

    private void SnapStationPose()
    {
        if (_camera == null || !IsInstanceValid(_camera) || _focus == null || !IsInstanceValid(_focus)) return;
        var pose = CurrentPose();
        _blendedOffset = Mode == CameraMode.Workbench
            ? pose.Offset + new Vector3(0f, 0f, _workbenchZoomDelta)
            : pose.Offset;
        _blendedFov = CameraPoses.Scaled(CameraPoseRules.ResolveTargetFov(pose.PoseFovDeg, IsAiming, _zoomFovMultiplier, _isSprinting));
        if (Mathf.Abs((float)_camera.Fov - _blendedFov) > 1e-4f)
            _camera.Fov = _blendedFov;
        Position = new Vector3(0f, _eyeHeight, 0f);
        if (pose.AimsAtFocus) AimAtFocus();
    }

    public void OrbitWorkbench(float deltaYawRadians, float deltaZoomMeters = 0f)
    {
        if (Mode != CameraMode.Workbench) return;
        if (float.IsFinite(deltaYawRadians)) _workbenchYawOffset += deltaYawRadians;
        if (float.IsFinite(deltaZoomMeters)) _workbenchZoomDelta = Mathf.Clamp(_workbenchZoomDelta + deltaZoomMeters, -0.7f, 1.5f);
    }

    public void EnterDialogue(Node3D speaker, DialogueCameraShot? shot = null)
    {
        if (shot is { } value && value.Exit)
        {
            ExitTransient();
            return;
        }
        _dialogueCounterpart = speaker;
        _dialogueShot = shot ?? DialogueCameraShot.Frontal();
        EnterFocused(CameraMode.Dialogue, speaker);
    }

    public bool CutToSpeaker(Node3D speaker, DialogueCameraShot shot, Node3D? pivotFrom = null)
    {
        if (Mode != CameraMode.Dialogue || shot.Exit) return false;
        if (!GodotObject.IsInstanceValid(speaker)) return false;
        if (pivotFrom is not null && GodotObject.IsInstanceValid(pivotFrom))
            _dialogueCounterpart = pivotFrom;
        _focus = speaker;
        _dialogueShot = shot;
        _blendedOffset = DialogueOffset();
        return true;
    }

    public DialogueCameraShot CurrentDialogueShot => _dialogueShot;

    public void EnterVats(Node3D target)
    {
        if (_transient == CameraMode.Vats)
        {
            _focus = target;
            return;
        }
        EnterFocused(CameraMode.Vats, target);
    }

    public void Reanchor(double yaw) => YawAnchor = yaw;

    public void ApplyFreeFov()
    {
        if (Mode == CameraMode.Free && _camera != null && IsInstanceValid(_camera)) _camera.Fov = _blendedFov = CameraPoses.BaseFov;
    }

    public void EnterMount(Node3D mount)
    {
        _mountFirstPerson = false;
        _mountCamPrimed = false;
        _mountSpeedRatio = 0f;
        EnterFocused(CameraMode.Mount, mount);
    }

    public void SetMountFirstPerson(bool firstPerson)
    {
        _mountFirstPerson = firstPerson;
        _mountCamPrimed = false;
    }

    public bool IsMountFirstPerson => _mountFirstPerson;

    public void SetMountSpeed(double speedMph, double maxSpeedMph) =>
        _mountSpeedRatio = maxSpeedMph > 1.0 ? Mathf.Clamp((float)(speedMph / maxSpeedMph), 0f, 1f) : 0f;

    public void SetMountFraming(float distance, float height)
    {
        _mountChaseDistance = Mathf.Max(3.2f, distance);
        _mountChaseHeight = Mathf.Max(1.0f, height);
    }

    public void EnterFurniture(Node3D marker, double? yaw = null, bool forceThirdPerson = false)
    {
        if (!IsInstanceValid(marker)) return;
        YawAnchor = yaw ?? (marker.IsInsideTree() ? marker.GlobalRotation.Y : marker.Rotation.Y);
        _furnitureThirdPerson = forceThirdPerson || Pov == CameraMode.ThirdPerson;
        if (Mode == CameraMode.CharGen) return;
        EnterFocused(CameraMode.Furniture, marker);
    }

    public void EnterCharGen(Node3D subject, CharGenCameraState? state = null)
    {
        _charGen.PrepareEnter(state);
        EnterFocused(CameraMode.CharGen, subject);
        _charGen.EnsureLightRig(this, subject, CameraRadius);
        ResetView();
    }

    public void OrbitCharGen(float deltaRadians)
    {
        if (Mode != CameraMode.CharGen) return;
        if (!_charGen.Orbit(deltaRadians, this, _camera, _focus, CameraRadius)) ExitTransient();
    }

    public void RefreshCharGen()
    {
        if (Mode != CameraMode.CharGen) return;
        if (!_charGen.PositionCamera(this, _camera, _focus, CameraRadius)) ExitTransient();
    }

    public void ExitTransient()
    {
        if (_transient == null) return;
        _charGen.Release();
        LightingUnits.BumpHistoryResetSerial();
        _transient = null;
        _focus = null;
        _dialogueCounterpart = null;
        _furnitureThirdPerson = false;
        _mountFirstPerson = false;
        _mountCamPrimed = false;
        _mountSpeedRatio = 0f;
        ApplyMode();
    }

    public void Zoom(float delta)
    {
        if (Mode != CameraMode.ThirdPerson) return;
        ThirdPersonDistance = Mathf.Clamp(ThirdPersonDistance - delta,
            MinThirdPersonDistance, Mathf.Max(MinThirdPersonDistance, MaxThirdPersonDistance));
    }

    private float? _pipBoyFovOverride;

    public void SetPipBoyFovOverride(float? verticalFovDeg)
    {
        _pipBoyFovOverride = verticalFovDeg is { } v && float.IsFinite(v) ? Math.Clamp(v, 15f, 120f) : null;
        if (_camera is not null && IsInstanceValid(_camera))
        {
            var target = _pipBoyFovOverride ?? CameraPoses.Scaled(IsAiming ? CameraPoses.AimFov : CurrentPose().PoseFovDeg);
            _blendedFov = target;
            _camera.Fov = target;
        }
    }

    public void ResetView()
    {
        var pose = CurrentPose();
        _blendedOffset = pose.Offset;
        _blendedFov = CameraPoses.Scaled(CameraPoseRules.ResolveTargetFov(pose.PoseFovDeg, IsAiming, _zoomFovMultiplier, _isSprinting));
        PostMove(0f);
    }

    public void SetChoreography(Vector3 worldPos, Vector3 lookAt, float fovDeg = 60f)
    {
        ChoreographyActive = true;
        _choreoPos = worldPos;
        _choreoLookAt = lookAt;
        _choreoFov = fovDeg;
        ApplyChoreography();
    }

    public void ClearChoreography()
    {
        if (!ChoreographyActive) return;
        ChoreographyActive = false;
        LightingUnits.BumpHistoryResetSerial();
        ApplyMode();
        ResetView();
    }

    private void ApplyChoreography()
    {
        if (_camera == null || !IsInstanceValid(_camera) || !_camera.IsInsideTree()) return;
        _camera.TopLevel = true;
        _camera.GlobalPosition = _choreoPos;
        if (Mathf.Abs((float)_camera.Fov - _choreoFov) > 1e-4f) _camera.Fov = _choreoFov;
        if (_choreoPos.DistanceSquaredTo(_choreoLookAt) > 1e-4f) _camera.LookAt(_choreoLookAt, Vector3.Up);
        if (_body != null && IsInstanceValid(_body)) _body.Visible = true;
    }

    public void PostMove(float dt)
    {
        _shake.Tick(dt);
        if (Mode == CameraMode.Free || _camera == null || !IsInstanceValid(_camera)) return;
        if (ChoreographyActive) { ApplyChoreography(); return; }
        if (_focus != null && !IsInstanceValid(_focus)) ExitTransient();
        Transition?.Tick(dt);
        var transitioning = Transition?.Active == true;
        if (transitioning != _transitioning)
        {
            _transitioning = transitioning;
            ApplyMode();
        }
        var (up, back) = Transition?.Offset ?? (0.0, 0.0);
        var pose = CurrentPose();
        if (Mode == CameraMode.Death && float.IsFinite(dt) && dt > 0f)
        {
            _deathOrbitYaw += DeathOrbitRadiansPerSecond * dt;
            _deathZoomOffset = Mathf.Min(DeathMaxPullBackMeters, _deathZoomOffset + DeathPullBackMetersPerSecond * dt);
        }
        var targetOffset = Mode == CameraMode.Dialogue
            ? DialogueOffset()
            : Mode == CameraMode.Workbench
                ? pose.Offset + new Vector3(0f, 0f, _workbenchZoomDelta)
                : Mode == CameraMode.Death
                    ? pose.Offset + new Vector3(0f, _deathZoomOffset * 0.35f, _deathZoomOffset)
                    : IsAiming
                        ? pose.Offset + _zoomCameraOffset
                        : pose.Offset;
        _blendedOffset = _blendedOffset.MoveToward(targetOffset, BlendSpeed * dt);
        var baseTargetFov = Mode == CameraMode.Dialogue ? _dialogueShot.FovDeg : pose.PoseFovDeg;
        var resolvedFov = CameraPoseRules.ResolveTargetFov(baseTargetFov, IsAiming, _zoomFovMultiplier, _isSprinting);
        var desiredFov = _pipBoyFovOverride ?? CameraPoses.Scaled(resolvedFov);
        _blendedFov = Mathf.MoveToward(_blendedFov, desiredFov, BlendSpeed * 10f * dt);
        if (Mathf.Abs((float)_camera.Fov - _blendedFov) > 1e-4f)
            _camera.Fov = _blendedFov;
        Position = new Vector3(0f, _eyeHeight, 0f);

        if (Mode == CameraMode.CharGen)
        {
            if (!_charGen.TickAndPosition(dt, this, _camera, _focus, CameraRadius)) ExitTransient();
            return;
        }
        if (Mode == CameraMode.Mount)
        {
            UpdateMountCamera(dt);
            ApplyShake();
            return;
        }
        if (pose.AimsAtFocus) { AimAtFocus(); ApplyShake(); return; }

        if (_vanity.Active && Mode == CameraMode.ThirdPerson)
        {
            Rotation = new Vector3(Mathf.Clamp((float)_pitch + _vanity.PitchOffset, MinPitch, MaxPitch), _vanity.YawOffset, 0f);
        }
        else
        {
            float swayPitch = 0f;
            float swayYaw = 0f;
            if (IsAiming && _zoomFovMultiplier is > 1.25f)
            {
                _swayPhase += dt;
                float amp = _scopeStabilization.SwayAmplitude;
                swayPitch = amp * Mathf.Sin(_swayPhase * 1.15f);
                swayYaw = amp * Mathf.Cos(_swayPhase * 0.77f);
            }
            else
            {
                _scopeStabilization.Reset();
            }
            Rotation = new Vector3((float)_pitch + swayPitch, swayYaw, 0f);
        }
        _camera.Position = _blendedOffset + new Vector3(0f, (float)up, (float)back);
        _camera.Rotation = Vector3.Zero;
        CharGenCameraHost.AvoidObstacles(this, _camera, CameraRadius);
        if (_body != null && IsInstanceValid(_body))
            _body.Visible = CameraPoses.ShouldShowBody(pose, _transitioning, (float)GlobalPosition.DistanceTo(_camera.GlobalPosition));
        ApplyShake();
    }

    public void TickFree(MovementIntent intent, float dt)
    {
        if (_camera == null || !IsInstanceValid(_camera) || !_camera.IsInsideTree()) return;
        _freeYaw -= intent.Look.X * FreeSensitivity + intent.LookStick.X * FreeStickLookSpeed * dt;
        _freePitch = Mathf.Clamp(
            _freePitch - (intent.Look.Y * FreeSensitivity + intent.LookStick.Y * FreeStickLookSpeed * dt),
            MinPitch, MaxPitch);
        _camera.GlobalRotation = new Vector3((float)_freePitch, (float)_freeYaw, 0f);

        Vector3 dir = _camera.GlobalTransform.Basis * new Vector3(intent.Move.X, 0f, -intent.Move.Y);
        dir += Vector3.Up * intent.Elevate;
        if (dir == Vector3.Zero) return;

        float speed = FreeSpeed * (intent.WantSprint ? FreeFastMultiplier : 1f);
        _camera.GlobalPosition += dir.Normalized() * speed * dt;
    }

    private void EnterFocused(CameraMode mode, Node3D target)
    {
        if (_transient == CameraMode.CharGen && mode != CameraMode.CharGen) _charGen.Release();
        _focus = target;
        _transient = mode;
        LightingUnits.BumpHistoryResetSerial();
        ApplyMode();
    }

    private CameraPose CurrentPose() => CameraPoses.For(Mode, ThirdPersonDistance, ThirdPersonHeight, _thirdPersonProfile, _furnitureThirdPerson);

    private Vector3 DialogueOffset()
    {
        var shot = _dialogueShot;
        return new Vector3(shot.Side, shot.Height, shot.Back);
    }

    private void ApplyMode()
    {
        Mode = _transient ?? (_ironSights && Pov == CameraMode.FirstPerson ? CameraMode.IronSights : Pov);
        var pose = CurrentPose();
        var cameraInTree = _camera != null && IsInstanceValid(_camera) && _camera.IsInsideTree();
        var cameraTransform = cameraInTree ? _camera!.GlobalTransform : default;
        if (_camera != null && IsInstanceValid(_camera))
        {
            _camera.TopLevel = Mode == CameraMode.Free || pose.AimsAtFocus;
            if (_camera.TopLevel && cameraInTree) _camera.GlobalTransform = cameraTransform;
        }
        if (_body != null && IsInstanceValid(_body))
            _body.Visible = CameraPoses.ShouldShowBody(pose, _transitioning, (float)_blendedOffset.Length());

        if (Mode == CameraMode.Free && cameraInTree)
        {
            _freeYaw = _camera!.GlobalRotation.Y;
            _freePitch = _camera.GlobalRotation.X;
        }
    }

    private void ApplyShake()
    {
        if (_camera == null || !IsInstanceValid(_camera)) return;
        var amplitude = (float)_shake.Amplitude * 0.025f;
        var phase = (float)_shake.Elapsed * 35f;
        _camera.RotateObjectLocal(AxisX, amplitude * Mathf.Sin(phase));
        _camera.RotateObjectLocal(AxisFwd, amplitude * Mathf.Sin(phase * 1.37f));
    }

    private void UpdateMountCamera(float dt)
    {
        if (_focus is not IDriveableVehicle vehicle || !IsInstanceValid(vehicle.Node))
        {
            AimAtFocus();
            return;
        }

        _camera.TopLevel = true;
        if (_mountFirstPerson)
        {
            float targetFov = CameraPoses.Scaled(76f + _mountSpeedRatio * 10f);
            _blendedFov = Mathf.MoveToward(_blendedFov, targetFov, BlendSpeed * 12f * dt);
            _camera.Fov = _blendedFov;
            _camera.GlobalPosition = vehicle.CockpitEyeWorldPosition;
            var eyeBasis = vehicle.Node.GlobalTransform.Basis.Orthonormalized()
                * new Basis(Vector3.Right, Mathf.Clamp((float)_pitch, -0.45f, 0.35f));
            _camera.GlobalBasis = eyeBasis;
            _mountCamPrimed = false;
            return;
        }

        Vector3 back = vehicle.Node.GlobalTransform.Basis.Z;
        back.Y = 0f;
        if (back.LengthSquared() < 0.0001f) back = Vector3.Back;
        back = back.Normalized();

        Vector3 pivot = vehicle.Node.GlobalPosition + Vector3.Up * MathF.Max(1.25f, _mountChaseHeight * 0.5f);
        Vector3 desired = vehicle.Node.GlobalPosition + back * _mountChaseDistance + Vector3.Up * _mountChaseHeight;
        if (!_mountCamPrimed || dt <= 0f)
        {
            _mountCamPos = desired;
            _mountCamPrimed = true;
        }
        else
        {
            _mountCamPos = _mountCamPos.Lerp(desired, 1f - Mathf.Exp(-7.5f * dt));
        }

        Vector3 resolvedPos = _mountCamPos;
        var space = GetWorld3D()?.DirectSpaceState;
        if (space != null && vehicle.Node is CollisionObject3D vehicleCol)
        {
            var ray = PhysicsRayQueryParameters3D.Create(pivot, _mountCamPos);
            var exclude = new Godot.Collections.Array<Rid> { vehicleCol.GetRid() };
            if (GetParentOrNull<CollisionObject3D>() is { } playerCol)
                exclude.Add(playerCol.GetRid());
            ray.Exclude = exclude;
            ray.CollisionMask = PhysicsLayers.PlayerMask;
            var hit = space.IntersectRay(ray);
            if (hit.Count > 0)
            {
                Vector3 hitPos = hit["position"].AsVector3();
                Vector3 dir = (hitPos - pivot).Normalized();
                resolvedPos = hitPos - dir * MathF.Max(CameraRadius, 0.25f);
            }
        }

        float chaseFov = CameraPoses.Scaled(75f + _mountSpeedRatio * 14f);
        _blendedFov = Mathf.MoveToward(_blendedFov, chaseFov, BlendSpeed * 12f * dt);
        _camera.Fov = _blendedFov;
        _camera.GlobalPosition = resolvedPos;
        float lookHeight = MathF.Max(1.05f, _mountChaseHeight * 0.35f);
        Vector3 lookAt = vehicle.Node.GlobalPosition + Vector3.Up * lookHeight - back * MathF.Min(12f, _mountChaseDistance * 0.3f);
        if (_camera.GlobalPosition.DistanceSquaredTo(lookAt) >= 0.0001f)
            _camera.LookAt(lookAt, Vector3.Up);
    }

    private void AimAtFocus()
    {
        if (_focus == null || !IsInstanceValid(_focus)) { ExitTransient(); return; }
        if (_camera == null || !IsInstanceValid(_camera) || !_camera.IsInsideTree() || !IsInsideTree() || !_focus.IsInsideTree()) return;

        Vector3 pivot = Mode == CameraMode.Dialogue && _dialogueShot.LookAtPlayer
            && _dialogueCounterpart is { } counterpart && GodotObject.IsInstanceValid(counterpart) && counterpart.IsInsideTree()
            ? counterpart.GlobalPosition + Vector3.Up * _eyeHeight
            : GlobalPosition;
        Vector3 toFocus = _focus.GlobalPosition - pivot;
        toFocus.Y = 0f;
        if (toFocus.LengthSquared() < 0.0001f) toFocus = -GlobalTransform.Basis.Z;

        var facing = Basis.LookingAt(toFocus.Normalized(), Vector3.Up);
        if (Mode == CameraMode.Workbench)
            facing = facing.Rotated(Vector3.Up, _workbenchYawOffset);
        else if (Mode == CameraMode.Death)
            facing = facing.Rotated(Vector3.Up, _deathOrbitYaw);
        _camera.GlobalPosition = (Mode == CameraMode.Death ? _focus.GlobalPosition : pivot) + facing * _blendedOffset;
        CharGenCameraHost.AvoidObstacles(this, _camera, CameraRadius);

        float targetHeight = Mode == CameraMode.Dialogue ? _dialogueShot.LookHeight : Mode == CameraMode.Death ? 0.7f : 0.4f;
        Vector3 lookAt = _focus.GlobalPosition + Vector3.Up * targetHeight;
        if (_body != null && IsInstanceValid(_body))
            _body.Visible = CameraPoses.ShouldShowBody(CurrentPose(), _transitioning, (float)GlobalPosition.DistanceTo(_camera.GlobalPosition));
        if (_camera.GlobalPosition.DistanceSquaredTo(lookAt) < 0.0001) return;
        _camera.LookAt(lookAt, Vector3.Up);
    }
}

public struct MovementIntent
{
    public Vector2 Move;
    public Vector2 Look;
    public Vector2 LookStick;
    public float Elevate;
    public float CarryDistanceDelta;
    public bool WantJump;
    public bool WantSprint;
    public bool WantWalk;
    public bool ToggleSneak;
    public bool ToggleRun;
    public bool TogglePov;
    public bool ToggleFree;
    public bool Activate;
    public bool HoldActivate;
    public bool ActivateReleased;
    public bool WantThrow;
    public bool FireHeld;
    public bool FireReleased;
    public bool ThrowableHeld;
    public bool ThrowableReleased;
    public bool WantBash;
    public bool WantReload;
    public bool ReadyReleased;
    public bool WantDraw;
    public bool RotateCarried;
    public bool HoldGrab;
    public bool CycleCarryAxis;
    public bool WantIronSights;
    public bool ToggleAutoMove;
    public bool ToggleVats;
    public bool ToggleFlashlight;
}
