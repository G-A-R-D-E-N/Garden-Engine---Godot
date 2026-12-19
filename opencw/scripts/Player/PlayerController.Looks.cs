using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Eye;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

internal interface ICharGenMirror : ICharGenCameraPose
{
    void BeginSexSwap(bool toFemale);
    void BeginMirrorExit(Action onComplete);
    void ReleaseMirror();
    void OnPlayerModelSwapped();
}

public partial class PlayerController
{
    internal const string CharGenMirrorNodeName = ICharGenCameraPose.NodeName;
    internal static Func<PlayerController, ICharGenMirror> EnsureCharGenMirror { get; set; } = null!;
    private ICharGenMirror? CharGenMirror => GetNodeOrNull<Node>(CharGenMirrorNodeName) as ICharGenMirror;

    private static bool _pendingPapyrusCharGen;
    internal static string? CharGenSpouseFemaleRefKey { get; set; }
    internal static string? CharGenSpouseMaleRefKey { get; set; }
    private readonly CharGenCameraState _charGenCamera = new();
    private float _savedBodyYaw;
    private bool _hasSavedBodyYaw;
    private CharGenAppearanceState? _appearanceState;
    private CharGenAppearanceState? _appliedAppearanceState;
    private ulong _appliedAppearanceModelId;
    private EyeAppearanceConfig _eyeAppearance = EyeAppearanceConfig.Vanilla;
    private string? _wornRigPath;
    private string _wornRigSex = PlayerBodyLooks.Male;
    private bool _wornRigQueued;

    public bool IsCharGenCameraActive => _charGenCamera.IsActive;

    public bool IsCharGenSexSwapInProgress =>
        CharGenMirror?.IsSwapping == true;

    internal bool IsSeatedOnFurniture => _seating.IsSeated;

    internal static bool IsMirrorSequenceActive =>
        ActionOwner() is { } owner && owner._charGenCamera.RunsMirrorSequence(owner.IsSeatedOnFurniture, (CharGenSpouseFemaleRefKey ?? CharGenSpouseMaleRefKey) is not null);

    internal static bool IsAnyCharGenCameraActive =>
        ActionOwner() is { IsCharGenCameraActive: true };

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
        if (active) VoiceFiles.LivePlayerFemale = null;
        _pendingPapyrusCharGen = active;
        ActionOwner()?.SetCharGenPapyrusActive(active);
    }

    internal static void ApplyForceFirstPerson() => ActionOwner()?.ForceFirstPerson();

    internal static void ApplyCameraShake(double strength, double duration) => ActionOwner()?._rig?.Shake(strength, duration);

    public void ForceFirstPerson() => _rig?.ForceFirstPerson();

    public void SetCharGenPapyrusActive(bool active)
    {
        _charGenCamera.SetPapyrusActive(active);
        SyncCharGenCamera();
    }

    public void SetCharGenMenuActive(bool active)
    {
        // Ordering: Free, not QueueFree, so the skeleton mode is restored before SyncCharGenCamera sets its own.
        if (!active) GetNodeOrNull($"Body/Model/Skeleton3D/{CharGenHeadTurn.NodeName}")?.Free();
        _charGenCamera.SetMenuActive(active);
        if (!active) CharGenSpouseFemaleRefKey = CharGenSpouseMaleRefKey = null;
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
        if (IsInsideTree() && GetTree().Paused)
            _charGenCamera.Tick(2.0f);
        _rig?.RefreshCharGen();
    }

    internal void TickCharGenCamera(float dt)
    {
        if (!_charGenCamera.IsActive || _rig == null || _rig.Mode != CameraMode.CharGen) return;
        _charGenCamera.Tick(dt);
        _rig.RefreshCharGen();
    }

    public void TriggerCharGenSexPan(float direction)
    {
        VoiceFiles.LivePlayerFemale = direction > 0f;
        _charGenCamera.ClearSexPan();
        RestoreBodyTurntableYaw();
        EnsureCharGenMirror(this).BeginSexSwap(direction > 0f);
        _rig?.RefreshCharGen();
    }

    public void ApplyAppearanceState(CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _appearanceState = state;
        VoiceFiles.LivePlayerFemale = string.Equals(state.Sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
        bool sexChanged = !string.Equals(BodySex, state.Sex, StringComparison.OrdinalIgnoreCase);
        if (sexChanged && SetBody(state.Sex))
            return;
        ApplyPendingAppearance();
    }

    public void RecordUnchangedAppearanceState(CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _appearanceState = state;
        VoiceFiles.LivePlayerFemale = string.Equals(state.Sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
        bool sexChanged = !string.Equals(BodySex, state.Sex, StringComparison.OrdinalIgnoreCase);
        if (sexChanged && SetBody(state.Sex))
            return;
        if (GetNodeOrNull<Node3D>("Body/Model") is { } model)
        {
            ulong modelId = model.GetInstanceId();
            bool alreadyApplied = modelId == _appliedAppearanceModelId && _appliedAppearanceState?.VisualEquals(state) == true;
            bool matchesDefaultRig = _appliedAppearanceState is null
                && state.VisualEquals(CharGenAppearanceState.Default(state.Sex, state.PlayerName));
            if (alreadyApplied || matchesDefaultRig)
            {
                var eyeCfg = EyeAppearanceConfig.TryGetPreset(state.EyePresetId, out var preset)
                    ? preset
                    : EyeAppearanceConfig.Vanilla;
                ApplyEyeAppearance(eyeCfg);
                return;
            }
        }
        ApplyPendingAppearance();
    }

    private void ApplyPendingAppearance()
    {
        if (_appearanceState is not { } state) return;
        var eyeCfg = EyeAppearanceConfig.TryGetPreset(state.EyePresetId, out var preset)
            ? preset
            : EyeAppearanceConfig.Vanilla;
        ApplyEyeAppearance(eyeCfg);
        if (GetNodeOrNull<Node3D>("Body/Model") is { } model)
        {
            ulong modelId = model.GetInstanceId();
            if (modelId == _appliedAppearanceModelId && _appliedAppearanceState?.VisualEquals(state) == true)
                return;
            PlayerAppearanceApplier.Apply(model, state);
            _appliedAppearanceModelId = modelId;
            _appliedAppearanceState = state;
        }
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
            EnsureCharGenMirror(this);
            if (_rig.Mode != CameraMode.CharGen) _rig.EnterCharGen(this, _charGenCamera);
            else _rig.RefreshCharGen();
            return;
        }
        if (CharGenMirror is { } choreo
            && _rig.Mode == CameraMode.CharGen)
        {
            if (!choreo.IsExitingMirror)
                choreo.BeginMirrorExit(CompleteCharGenMirrorExit);
            return;
        }
        CompleteCharGenMirrorExit();
    }

    private void CompleteCharGenMirrorExit()
    {
        CharGenMirror?.ReleaseMirror();
        RestoreBodyTurntableYaw();
        _pendingPapyrusCharGen = false;
        _charGenCamera.Reset();
        if (_seating.IsSeated && _rig?.Mode == CameraMode.CharGen)
            _seating.LeaveSeat(this, _rig, TeleportTo, immediate: true);
        if (_rig != null && _rig.Mode is CameraMode.CharGen or CameraMode.Furniture)
        {
            _rig.ForceFirstPerson();
            _rig.ExitTransient();
        }
        PlayerControlLock.Current.Delete(CharacterCreatorController.InputLayerId);
        PlayerControlLock.Current.ReleaseAllLayers();
        ControlsEnabled = true;
        if (GameUI.Current?.IsAnyMenuOpen != true && GameUI.Current?.IsModalOverlayOpen != true)
        {
            if (IsInsideTree()) GetTree().Paused = OpenCommonwealth.UI.Bootstrap.MovieGameHold.Active;
            if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--nocapture") < 0)
            {
                _locomotion.CursorFree = false;
                Input.MouseMode = Input.MouseModeEnum.Captured;
            }
        }
    }

    public static string RigFor(string sex, bool prewar = false) =>
        prewar
            ? PlayerRigBuilder.PrewarOutput(sex)
            : string.Equals(sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase)
                ? PlayerRigBuilder.FemaleOutput
                : PlayerRigBuilder.DefaultOutput;

    public static bool HasRig(string sex) =>
        ResourceLoader.Exists(RigFor(sex, prewar: false))
        || ResourceLoader.Exists(RigFor(sex, prewar: true))
        || PlayerRigBuilder.CanBakeRuntimeRig();

    public bool IsPrewarBody =>
        CharacterModelPath == PlayerRigBuilder.PrewarOutput(PlayerBodyLooks.Male)
        || CharacterModelPath == PlayerRigBuilder.PrewarOutput(PlayerBodyLooks.Female);

    public string BodySex =>
        CharacterModelPath == _wornRigPath ? _wornRigSex
        : CharacterModelPath == PlayerRigBuilder.FemaleOutput || CharacterModelPath == PlayerRigBuilder.PrewarOutput(PlayerBodyLooks.Female)
            ? PlayerBodyLooks.Female : PlayerBodyLooks.Male;

    internal static string? CaptureBodySex() => ActionOwner()?.BodySex;

    [ModuleInitializer]
    internal static void InstallBodySexReader()
    {
        PlayerUi.BodySexReader = CaptureBodySex;
    }

    string IUiPlayer.CharGenSex => BodySex;
    CharGenAppearanceState? IUiPlayer.CharGenAppearance => CurrentAppearance;
    bool IUiPlayer.CharGenRigAvailable(string sex) => HasRig(sex);
    void IUiPlayer.CharGenSexPan(float direction) => TriggerCharGenSexPan(direction);
    void IUiPlayer.CharGenTurn(float deltaRadians) => RotateCharGenCharacter(deltaRadians);
    void IUiPlayer.CharGenZoomTo(CharGenZoomMode mode) => SetCharGenZoom(mode);
    void IUiPlayer.CharGenMenuActive(bool active) => SetCharGenMenuActive(active);
    void IUiPlayer.CharGenPapyrusActive(bool active) => SetCharGenPapyrusActive(active);
    void IUiPlayer.CharGenHeadDrag(float dx, float dy)
    {
        if (GetNodeOrNull<Node3D>("Body") is { } body && body.GetNodeOrNull<Skeleton3D>("Model/Skeleton3D") is { } skeleton)
            CharGenHeadTurn.Drag(skeleton, body, dx, dy);
    }

    bool IUiPlayer.CharGenSexSwapInProgress => IsCharGenSexSwapInProgress;

    internal static CharGenAppearanceState? CaptureAppearance() => ActionOwner()?.CurrentAppearance;

    internal static void ApplyBodySex(string? sex)
    {
        if (sex is not (PlayerBodyLooks.Male or PlayerBodyLooks.Female) || ActionOwner() is not { } player) return;
        if (player.BodySex != sex) player.SetBody(sex);
    }

    /* Constraint: a save without a name takes the catalog default for its sex. */
    internal static void ApplySavedAppearance(CharGenAppearanceState? state)
    {
        if (ActionOwner() is not { } player) return;
        if (state is null) player._appearanceState = null;
        else player.ApplyAppearanceState(string.IsNullOrWhiteSpace(state.PlayerName)
            ? state with { PlayerName = PlayRecordAccess.ReadDefaultPlayerName(state.Sex) }
            : state);
    }

    internal bool IsWornBody => _wornRigPath != null && CharacterModelPath == _wornRigPath;

    internal void RefreshWornBody()
    {
        if (!IsPrewarBody && Equipment.Armor.Count > 0) QueueWornBodyRebuild();
    }

    private void QueueWornBodyRebuild()
    {
        if (_wornRigQueued) return;
        _wornRigQueued = true;
        Callable.From(RebuildWornBody).CallDeferred();
    }

    private bool IsPrewarRigPending =>
        GetNodeOrNull<PlayerRigLoadWaiter>(PlayerRigLoadWaiter.NodeName) is { IsPrewar: true } waiter && GodotObject.IsInstanceValid(waiter);

    private void RebuildWornBody()
    {
        _wornRigQueued = false;
        if (!GodotObject.IsInstanceValid(this) || IsPrewarBody || IsPrewarRigPending || !IsInsideTree() || !PlayerRigBuilder.CanBakeRuntimeRig() || GetNodeOrNull<Node3D>("Body") == null) return;
        if (CameraModeName() == nameof(CameraMode.Furniture) && !_charGenCamera.IsActive) return;
        var sex = BodySex;
        if (!PlayerRigBuilder.EnsureWornRig(sex, Equipment.Armor.Select(worn => worn.Id).ToArray(), out var path, out var baked)) return;
        if (!baked && CharacterModelPath == path) return;
        var (previousPath, previousSex) = (_wornRigPath, _wornRigSex);
        (_wornRigPath, _wornRigSex) = (path, sex);
        if (!SetCharacterModel(path, baked)) (_wornRigPath, _wornRigSex) = (previousPath, previousSex);
    }

    public bool SetBody(string sex)
    {
        if (CameraModeName() == nameof(CameraMode.Furniture) && !IsPrewarBody && !_charGenCamera.IsActive) return false;
        var prewar = IsPrewarBody;
        var path = RigFor(sex, prewar);
        if (!PlayerRigBuilder.EnsureRig(sex, prewar, out var baked))
        {
            if (!prewar) return false;
            path = RigFor(sex, prewar: false);
            if (!PlayerRigBuilder.EnsureRig(sex, prewar: false, out baked)) return false;
        }
        if (!SetCharacterModel(path, baked)) return false;
        RefreshWornBody();
        return true;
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
        if (_seating.IsSeated && !_charGenCamera.IsActive) _seating.ReseatModel(this, _rig, () => AnimationBridge);
        ApplyPendingAppearance();
        if (_charGenCamera.IsActive)
        {
            CharGenMirror?.OnPlayerModelSwapped();
            SyncCharGenCamera();
        }
        return true;
    }

    internal bool OpenSleepAt(Node3D bed)
    {
        if (!_seating.IsSeatedOn(bed)) SitAt(bed);
        if (!_seating.IsSeatedOn(bed)) return true; // taken bed: consume, or the fallback sleep menu opens
        if (SleepWait.OpenSleep(bed, OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge.BedKeyOf(bed) ?? "", out var blocked)) return true;
        LeaveSeat();
        return blocked;
    }

    internal void LeaveSeatAfterSleep() => LeaveSeat();

    private OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge SleepWait =>
        _sleepWait ??= new OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge(this);

    internal bool OpenWaitMenu() =>
        _rig.Mode is not (CameraMode.Mount or CameraMode.Free) && SleepWait.OpenWait();

    private void LeaveSeat() => _seating.LeaveSeat(this, _rig, TeleportTo);

    internal bool StartScriptDialogueCamera(Node3D target)
    {
        if (!IsInsideTree() || _rig.Mode is CameraMode.Vats or CameraMode.Free or CameraMode.Furniture or CameraMode.Mount or CameraMode.CharGen) return false;
        _rig.EnterDialogue(target);
        return true;
    }

    internal void StopScriptDialogueCamera() => PlayerDialogueCoordinator.LeaveDialogueCamera(this, _rig);

    internal static PlayerViewState? CaptureViewState() => ActionOwner() is { } player
        ? new PlayerViewState(player._locomotion.Crouched, player._rig.Pov == CameraMode.ThirdPerson, player.IsFlashlightOn)
        : null;

    internal static void ApplyViewState(PlayerViewState? saved)
    {
        if (saved is not { } view || ActionOwner() is not { } player) return;
        player._locomotion.Crouched = view.Sneaking;
        // A load that could not move the player leaves them seated; teleporting in place frees the seat as a move would.
        if (player._seating.IsSeated) player.TeleportTo(player.GlobalPosition, (float)player._yaw);
        // The load's teleport frees the seat but leaves the seat camera on, which would override either view.
        if (player._rig.Mode == CameraMode.Furniture) player._rig.ExitTransient();
        if (!view.ThirdPerson) player._rig.ForceFirstPerson();
        else if (player._rig.Pov != CameraMode.ThirdPerson) player._rig.ForceThirdPerson(announce: false);
        player._savedFlashlightOn = view.Light;
        player._playerLight?.SetOn(view.Light);
    }

    internal static VatsCritMeterState CaptureCritMeter() => ActionOwner()?.CombatCoordinator.CritMeter.Capture() ?? default;

    internal static void ApplyCritMeter(VatsCritMeterState saved)
    {
        if (ActionOwner() is not { } player) return;
        player.CombatCoordinator.EnsureCritMeterConfigured();
        var meter = player.CombatCoordinator.CritMeter;
        // Perk values are only known once VATS opens, so take the saved ones or Restore clamps saved crits away.
        if (saved.MaxBanked > 0) meter.Reconfigure(saved.Threshold, saved.MaxBanked);
        else
        {
            meter.ResetToBase();
            meter.Configure(meter.Threshold, Math.Max(meter.MaxBanked, saved.BankedCrits + (saved.ChargeIntoNext > 0 ? 1 : 0)));
        }
        meter.Restore(saved);
    }
}
