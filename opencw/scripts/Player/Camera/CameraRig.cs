using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

public partial class CameraRig : Node3D
{
    [Export] public float ThirdPersonDistance = 3.0f;
    [Export] public float ThirdPersonHeight = 0.4f;
    [Export] public float MinPitch = -1.4f;
    [Export] public float MaxPitch = 1.4f;
    [Export] public float FreeSpeed = 6f;
    [Export] public float FreeFastMultiplier = 4f;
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
    private CameraMode? _transient;
    private CameraMode? _beforeFree;
    private Vector3 _blendedOffset;
    private bool _transitioning;
    private float _blendedFov = 75f;

    public override void _Ready() => _camera = GetNode<Camera3D>("Camera3D");

    public void Setup(Node3D? body)
    {
        _body = body;
        _blendedOffset = CurrentPose().Offset;
        _blendedFov = CameraPoses.Scaled(CurrentPose().Fov);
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

    public void TogglePov()
    {
        if (_transient != null) return;
        Pov = Pov == CameraMode.ThirdPerson ? CameraMode.FirstPerson : CameraMode.ThirdPerson;
        ApplyMode();
    }

    public void ToggleFree()
    {
        if (Mode == CameraMode.Free) _transient = _beforeFree;
        else { _beforeFree = _transient; _transient = CameraMode.Free; }
        ApplyMode();
    }

    public void SetIronSights(bool on)
    {
        if (_ironSights == on) return;
        _ironSights = on;
        ApplyMode();
    }

    public void EnterDialogue(Node3D speaker) => EnterFocused(CameraMode.Dialogue, speaker);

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

    public void EnterFurniture(Node3D marker, double? yaw = null)
    {
        YawAnchor = yaw ?? marker.GlobalRotation.Y;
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
        _blendedFov = CameraPoses.Scaled(IsAiming ? CameraPoses.AimFov : pose.Fov);
        PostMove(0f);
    }

    public void PostMove(float dt)
    {
        _shake.Tick(dt);
        if (Mode == CameraMode.Free) return;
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
        _blendedOffset = _blendedOffset.MoveToward(pose.Offset, BlendSpeed * dt);
        _blendedFov = Mathf.MoveToward(_blendedFov, CameraPoses.Scaled(IsAiming ? CameraPoses.AimFov : pose.Fov), BlendSpeed * 10f * dt);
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
        ApplyShake();
    }

    public void TickFree(MovementIntent intent, float dt)
    {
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
        _focus = target;
        _transient = mode;
        LightingUnits.BumpHistoryResetSerial();
        ApplyMode();
    }

    private CameraPose CurrentPose() => CameraPoses.For(Mode, ThirdPersonDistance, ThirdPersonHeight);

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
        if (_body != null) _body.Visible = _transitioning || pose.BodyVisible;

        if (Mode == CameraMode.Free && cameraInTree)
        {
            _freeYaw = _camera!.GlobalRotation.Y;
            _freePitch = _camera.GlobalRotation.X;
        }
    }

    private void ApplyShake()
    {
        var amplitude = (float)_shake.Amplitude * 0.025f;
        var phase = (float)_shake.Elapsed * 35f;
        _camera.RotateObjectLocal(Vector3.Right, amplitude * Mathf.Sin(phase));
        _camera.RotateObjectLocal(Vector3.Forward, amplitude * Mathf.Sin(phase * 1.37f));
    }

    private void AimAtFocus()
    {
        if (_focus == null || !IsInstanceValid(_focus)) { ExitTransient(); return; }

        Vector3 pivot = GlobalPosition;
        Vector3 toFocus = _focus.GlobalPosition - pivot;
        toFocus.Y = 0f;
        if (toFocus.LengthSquared() < 0.0001f) toFocus = -GlobalTransform.Basis.Z;

        var facing = Basis.LookingAt(toFocus.Normalized(), Vector3.Up);
        _camera.GlobalPosition = pivot + facing * _blendedOffset;
        CharGenCameraHost.AvoidObstacles(this, _camera, CameraRadius);

        float targetHeight = Mode == CameraMode.Dialogue ? 1.35f : 0.4f;
        Vector3 lookAt = _focus.GlobalPosition + Vector3.Up * targetHeight;
        if (_camera.GlobalPosition.DistanceSquaredTo(lookAt) < 0.0001) return;
        _camera.LookAt(lookAt, Vector3.Up);
    }
}
