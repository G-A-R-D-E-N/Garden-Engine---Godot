using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus.Events;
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
    public bool AllowsMovement => Transition?.Active != true && CurrentPose().AllowsMovement;
    public float LookScale => IsAiming ? 0.6f : CurrentPose().LookScale;
    public bool IsAiming => _ironSights && Mode is CameraMode.FirstPerson or CameraMode.ThirdPerson or CameraMode.IronSights;
    public float YawLimit => CurrentPose().YawLimit;
    public double YawAnchor { get; private set; }
    public Camera3D Camera => _camera;
    public PowerArmorCameraTransition? Transition { get; set; }

    private readonly CameraShakeImpulse _shake = new();
    private readonly CharGenCameraHost _charGen = new();
    private Camera3D _camera = null!;
    private Node3D? _body;
    private Node3D? _focus;
    private double _pitch;
    private float _eyeHeight = 1.71f;
    private double _freeYaw;
    private double _freePitch;
    private bool _ironSights;
    private DialogueCameraShot _dialogueShot = DialogueCameraShot.Frontal();
    private bool _furnitureThirdPerson;
    private CameraMode? _transient;
    private CameraMode? _beforeFree;
    private Vector3 _blendedOffset;
    private bool _transitioning;
    private float _blendedFov = 75f;

    public override void _Ready() => _camera = GetNode<Camera3D>("Camera3D");

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        _charGen.Release();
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

    public void Kick(double radians)
    {
        if (!double.IsFinite(radians)) return;
        _pitch = Mathf.Clamp(_pitch + radians, (double)MinPitch, (double)MaxPitch);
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
        if (_transient != null) return;
        Pov = Pov == CameraMode.ThirdPerson ? CameraMode.FirstPerson : CameraMode.ThirdPerson;
        if (Pov == CameraMode.ThirdPerson) PapyrusRuntime.Find(this)?.PlayerSession.Raise(TutorialEvents.ThirdPersonEntered);
        ApplyMode();
    }

    public void ToggleFree()
    {
        if (_transient == CameraMode.CharGen) return;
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

    public void EnterDialogue(Node3D speaker, DialogueCameraShot? shot = null)
    {
        if (shot is { } value && value.Exit)
        {
            ExitTransient();
            return;
        }
        _dialogueShot = shot ?? DialogueCameraShot.Frontal();
        EnterFocused(CameraMode.Dialogue, speaker);
    }

    public bool CutToSpeaker(Node3D speaker, DialogueCameraShot shot)
    {
        if (Mode != CameraMode.Dialogue || shot.Exit) return false;
        if (!GodotObject.IsInstanceValid(speaker)) return false;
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

    public void EnterMount(Node3D mount) => EnterFocused(CameraMode.Mount, mount);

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
        _furnitureThirdPerson = false;
        ApplyMode();
    }

    public void Zoom(float delta)
    {
        if (Mode != CameraMode.ThirdPerson) return;
        ThirdPersonDistance = Mathf.Clamp(ThirdPersonDistance - delta,
            MinThirdPersonDistance, Mathf.Max(MinThirdPersonDistance, MaxThirdPersonDistance));
    }

    public void ResetView()
    {
        var pose = CurrentPose();
        _blendedOffset = pose.Offset;
        _blendedFov = CameraPoses.Scaled(IsAiming ? CameraPoses.AimFov : pose.PoseFovDeg);
        PostMove(0f);
    }

    public void PostMove(float dt)
    {
        _shake.Tick(dt);
        if (Mode == CameraMode.Free || _camera == null || !IsInstanceValid(_camera)) return;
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
        var targetOffset = Mode == CameraMode.Dialogue ? DialogueOffset() : pose.Offset;
        _blendedOffset = _blendedOffset.MoveToward(targetOffset, BlendSpeed * dt);
        var targetFov = Mode == CameraMode.Dialogue ? _dialogueShot.FovDeg : pose.PoseFovDeg;
        _blendedFov = Mathf.MoveToward(_blendedFov, CameraPoses.Scaled(IsAiming ? CameraPoses.AimFov : targetFov), BlendSpeed * 10f * dt);
        _camera.Fov = _blendedFov;
        Position = new Vector3(0f, _eyeHeight, 0f);

        if (Mode == CameraMode.CharGen)
        {
            if (!_charGen.TickAndPosition(dt, this, _camera, _focus, CameraRadius)) ExitTransient();
            return;
        }
        if (pose.AimsAtFocus) { AimAtFocus(); ApplyShake(); return; }

        Rotation = new Vector3((float)_pitch, 0f, 0f);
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

    private CameraPose CurrentPose() => CameraPoses.For(Mode, ThirdPersonDistance, ThirdPersonHeight, _furnitureThirdPerson);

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

    private void AimAtFocus()
    {
        if (_focus == null || !IsInstanceValid(_focus)) { ExitTransient(); return; }
        if (_camera == null || !IsInstanceValid(_camera) || !_camera.IsInsideTree() || !IsInsideTree() || !_focus.IsInsideTree()) return;

        Vector3 pivot = GlobalPosition;
        Vector3 toFocus = _focus.GlobalPosition - pivot;
        toFocus.Y = 0f;
        if (toFocus.LengthSquared() < 0.0001f) toFocus = -GlobalTransform.Basis.Z;

        var facing = Basis.LookingAt(toFocus.Normalized(), Vector3.Up);
        _camera.GlobalPosition = pivot + facing * _blendedOffset;
        CharGenCameraHost.AvoidObstacles(this, _camera, CameraRadius);

        float targetHeight = Mode == CameraMode.Dialogue ? _dialogueShot.LookHeight : 0.4f;
        Vector3 lookAt = _focus.GlobalPosition + Vector3.Up * targetHeight;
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
    public bool WantReload;
    public bool WantDraw;
    public bool RotateCarried;
    public bool HoldGrab;
    public bool CycleCarryAxis;
    public bool WantIronSights;
    public bool ToggleAutoMove;
    public bool ToggleVats;
    public bool ToggleFlashlight;
}
