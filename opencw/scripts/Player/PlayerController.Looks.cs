using Godot;
using OpenCommonwealth.Services.Eye;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

public partial class PlayerController
{
    private static bool _pendingPapyrusCharGen;
    private readonly CharGenCameraState _charGenCamera = new();
    private float _savedBodyYaw;
    private bool _hasSavedBodyYaw;
    private CharGenAppearanceState? _appearanceState;
    private EyeAppearanceConfig _eyeAppearance = EyeAppearanceConfig.Vanilla;

    public bool IsCharGenCameraActive => _charGenCamera.IsActive;

    public CharGenAppearanceState? CurrentAppearance => _appearanceState;

    public EyeAppearanceConfig CurrentEyeAppearance => _eyeAppearance;

    public void ApplyEyeAppearance(EyeAppearanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _eyeAppearance = config;
        ApplyPendingEyeAppearance();
    }

    internal void ApplyPendingEyeAppearance()
    {
        GetNodeOrNull<Node3D>("Body/Model")?
            .GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController))?
            .ApplyAppearance(_eyeAppearance);
    }

    internal static void ApplyCharGenActive(bool active)
    {
        _pendingPapyrusCharGen = active;
        ActionOwner()?.SetCharGenPapyrusActive(active);
    }

    internal static void ApplyForceFirstPerson() => ActionOwner()?.ForceFirstPerson();

    public void ForceFirstPerson() => _rig?.ForceFirstPerson();

    public void SetCharGenPapyrusActive(bool active)
    {
        _charGenCamera.SetPapyrusActive(active);
        SyncCharGenCamera();
    }

    public void SetCharGenMenuActive(bool active)
    {
        _charGenCamera.SetMenuActive(active);
        SyncCharGenCamera();
    }

    public void OrbitCharGenCamera(float deltaRadians)
    {
        if (_rig == null || _rig.Mode != CameraMode.CharGen) return;
        _charGenCamera.Orbit(deltaRadians);
        _rig.OrbitCharGen(deltaRadians);
    }

    public void RotateCharGenCharacter(float deltaRadians)
    {
        if (!_charGenCamera.IsActive || !float.IsFinite(deltaRadians)) return;
        var yaw = _charGenCamera.RotateCharacter(deltaRadians);
        ApplyBodyTurntableYaw(yaw);
    }

    public void SetCharGenZoom(CharGenZoomMode mode)
    {
        _charGenCamera.SetZoom(mode);
        _rig?.RefreshCharGen();
    }

    public void TriggerCharGenSexPan(float direction)
    {
        _charGenCamera.TriggerSexPan(direction);
        _rig?.RefreshCharGen();
    }

    public void ApplyAppearanceState(CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _appearanceState = state;
        if (!string.Equals(BodySex, state.Sex, StringComparison.OrdinalIgnoreCase))
            SetBody(state.Sex);
        var eyeCfg = EyeAppearanceConfig.TryGetPreset(state.EyePresetId, out var preset)
            ? preset
            : EyeAppearanceConfig.Vanilla;
        ApplyEyeAppearance(eyeCfg);
    }

    private void ApplyBodyTurntableYaw(float yaw)
    {
        if (GetNodeOrNull<Node3D>("Body") is not { } body) return;
        if (!_hasSavedBodyYaw)
        {
            _savedBodyYaw = (float)body.Rotation.Y;
            _hasSavedBodyYaw = true;
        }
        var rot = body.Rotation;
        rot.Y = _savedBodyYaw + yaw;
        body.Rotation = rot;
    }

    private void RestoreBodyTurntableYaw()
    {
        if (!_hasSavedBodyYaw) return;
        if (GetNodeOrNull<Node3D>("Body") is { } body)
        {
            var rot = body.Rotation;
            rot.Y = _savedBodyYaw;
            body.Rotation = rot;
        }
        _hasSavedBodyYaw = false;
    }

    private void SyncPendingCharGenCamera()
    {
        if (_pendingPapyrusCharGen) SetCharGenPapyrusActive(true);
    }

    private void SyncCharGenCamera()
    {
        AnimationBridge?.SyncCharGenProcessMode(_charGenCamera.IsActive);
        if (_rig == null) return;
        if (_charGenCamera.IsActive)
        {
            if (_rig.Mode != CameraMode.CharGen) _rig.EnterCharGen(this, _charGenCamera);
            else _rig.RefreshCharGen();
            return;
        }
        RestoreBodyTurntableYaw();
        if (_rig.Mode == CameraMode.CharGen)
        {
            _rig.ForceFirstPerson();
            _rig.ExitTransient();
        }
    }

    public static string RigFor(string sex, bool prewar = false) =>
        prewar
            ? PlayerRigBakerMain.PrewarOutput(sex)
            : string.Equals(sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase)
                ? PlayerRigBakerMain.FemaleOutput
                : PlayerRigBakerMain.DefaultOutput;

    public static bool HasRig(string sex) =>
        ResourceLoader.Exists(RigFor(sex, prewar: false))
        || ResourceLoader.Exists(RigFor(sex, prewar: true))
        || PlayerRigBakerMain.CanBakeRuntimeRig();

    public bool IsPrewarBody =>
        CharacterModelPath == PlayerRigBakerMain.PrewarOutput(PlayerBodyLooks.Male)
        || CharacterModelPath == PlayerRigBakerMain.PrewarOutput(PlayerBodyLooks.Female);

    public string BodySex =>
        CharacterModelPath == PlayerRigBakerMain.FemaleOutput || CharacterModelPath == PlayerRigBakerMain.PrewarOutput(PlayerBodyLooks.Female)
            ? PlayerBodyLooks.Female : PlayerBodyLooks.Male;

    internal static string? CaptureBodySex() => ActionOwner()?.BodySex;

    internal static CharGenAppearanceState? CaptureAppearance() => ActionOwner()?.CurrentAppearance;

    internal static void ApplyBodySex(string? sex)
    {
        if (sex is not (PlayerBodyLooks.Male or PlayerBodyLooks.Female) || ActionOwner() is not { } player) return;
        if (player.BodySex != sex) player.SetBody(sex);
    }

    internal static void ApplySavedAppearance(CharGenAppearanceState? state)
    {
        if (ActionOwner() is not { } player) return;
        if (state is null) player._appearanceState = null;
        else player.ApplyAppearanceState(state);
    }

    public bool SetBody(string sex)
    {
        if (CameraModeName() == nameof(CameraMode.Furniture)) return false;
        var prewar = IsPrewarBody;
        var path = RigFor(sex, prewar);
        if (!PlayerRigBakerMain.EnsureRig(sex, prewar, out var baked))
        {
            if (!prewar) return false;
            path = RigFor(sex, prewar: false);
            if (!PlayerRigBakerMain.EnsureRig(sex, prewar: false, out baked)) return false;
        }
        return SetCharacterModel(path, baked);
    }

    public bool SetCharacterModel(string path, bool forceReload = false)
    {
        if (string.IsNullOrWhiteSpace(path) || !ResourceLoader.Exists(path) || GetNodeOrNull<Node3D>("Body") is not { } body) return false;
        var previous = CharacterModelPath;
        var old = body.GetNodeOrNull<Node3D>("Model");
        CharacterModelPath = path;
        if (old != null) body.RemoveChild(old);
        AttachCharacterModel(body, forceReload);
        if (body.GetNodeOrNull<Node3D>("Model") == null)
        {
            CharacterModelPath = previous;
            if (old != null) body.AddChild(old);
            return false;
        }
        old?.QueueFree();
        return true;
    }
}
