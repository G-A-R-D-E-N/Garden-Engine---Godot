using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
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
    CharGenAppearanceState? StandbySpouseAppearance(string sex) => null;
    void ApplyStandbySpouseAppearance(CharGenAppearanceState spouseState);
}

public partial class PlayerController
{
    internal const string CharGenMirrorNodeName = ICharGenCameraPose.NodeName;
    internal const string CharGenMirrorExitInputLayerId = "CharGenMirrorExit";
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
    private float _looksLookYawDeg;
    private float _looksLookPitchDeg;
    private Node3D? _looksLookTarget;

    public bool IsCharGenCameraActive => _charGenCamera.IsActive;

    public bool IsCharGenMirrorExiting => CharGenMirror?.IsExitingMirror == true;

    internal bool IsCursorFree => _locomotion.CursorFree;

    public bool IsCharGenSexSwapInProgress =>
        CharGenMirror?.IsSwapping == true;

    internal bool IsSeatedOnFurniture => _seating.IsSeated;

    internal int SitState => SitStateFromFurniture(PlayerSeatAnimation.StateOf(this), _seating.IsSeated);

    internal static int SitStateFromFurniture(FurnitureState state, bool fallbackSeated)
    {
        if (state == FurnitureState.Entering) return 2;
        if (state == FurnitureState.Exiting) return 4;
        if (state == FurnitureState.Posed || fallbackSeated) return 3;
        return 0;
    }

    internal Node3D? SeatedFurniture => _seating.Furniture;

    internal static bool IsMirrorSequenceActive =>
        ActionOwner() is { } owner && owner._charGenCamera.RunsMirrorSequence(owner.IsSeatedOnFurniture, (CharGenSpouseFemaleRefKey ?? CharGenSpouseMaleRefKey) is not null);

    internal static bool IsAnyCharGenCameraActive =>
        ActionOwner() is { IsCharGenCameraActive: true };

    public CharGenAppearanceState? CurrentAppearance => _appearanceState;

    public string DisplayName { get; private set; } = string.Empty;

    internal static string? CaptureDisplayName()
    {
        var name = ActionOwner()?.DisplayName;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public void SetDisplayName(string? name)
    {
        var cleaned = string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim();
        DisplayName = cleaned;
        if (cleaned.Length > 0)
            SetMeta(NpcPuppetMeta.DisplayNameMeta, cleaned);
        else if (HasMeta(NpcPuppetMeta.DisplayNameMeta))
            RemoveMeta(NpcPuppetMeta.DisplayNameMeta);
    }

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

    internal static void ApplyForceThirdPerson() => ActionOwner()?.ForceThirdPerson();

    internal static void ApplyCameraShake(double strength, double duration) => ActionOwner()?._rig?.Shake(strength, duration);

    public void ForceFirstPerson() => _rig?.ForceFirstPerson();

    public void ForceThirdPerson() => _rig?.ForceThirdPerson();

    public void SetCharGenPapyrusActive(bool active)
    {
        _charGenCamera.SetPapyrusActive(active);
        SyncCharGenCamera();
    }

    public void SetCharGenMenuActive(bool active)
    {
        // Ordering: Free, not QueueFree, so the skeleton mode is restored before SyncCharGenCamera sets its own.
        if (!active)
        {
            GetNodeOrNull($"Body/Model/Skeleton3D/{CharGenHeadTurn.NodeName}")?.Free();
            ClearLooksMenuLookTarget();
        }
        _charGenCamera.SetMenuActive(active);
        if (!active) CharGenSpouseFemaleRefKey = CharGenSpouseMaleRefKey = null;
        else
        {
            _looksLookYawDeg = 0f;
            _looksLookPitchDeg = 0f;
            UpdateLooksMenuLookTarget();
        }
        SyncCharGenCamera();
    }

    internal static void ClearAnyCharGenCameraImmediate()
    {
        _pendingPapyrusCharGen = false;
        ActionOwner()?.ClearCharGenCameraImmediate();
    }

    internal void ClearCharGenCameraImmediate()
    {
        GetNodeOrNull($"Body/Model/Skeleton3D/{CharGenHeadTurn.NodeName}")?.Free();
        ClearLooksMenuLookTarget();
        CharGenSpouseFemaleRefKey = CharGenSpouseMaleRefKey = null;
        CompleteCharGenMirrorExit(clearedByTravel: true);
        AnimationBridge?.SyncCharGenProcessMode(false);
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
        if (_looksLookTarget is not null && GodotObject.IsInstanceValid(_looksLookTarget))
            UpdateLooksMenuLookTarget();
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
        _looksLookYawDeg = 0f;
        _looksLookPitchDeg = 0f;
        CharGenHeadTurn.Reset(GetNodeOrNull<Skeleton3D>("Body/Model/Skeleton3D"));
        UpdateLooksMenuLookTarget();
        EnsureCharGenMirror(this).BeginSexSwap(direction > 0f);
        _rig?.RefreshCharGen();
    }

    public void ApplyAppearanceState(CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _appearanceState = state;
        SetDisplayName(state.PlayerName);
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
        SetDisplayName(state.PlayerName);
        VoiceFiles.LivePlayerFemale = string.Equals(state.Sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
        bool sexChanged = !string.Equals(BodySex, state.Sex, StringComparison.OrdinalIgnoreCase);
        if (sexChanged && SetBody(state.Sex))
            return;
        if (GetNodeOrNull<Node3D>("Body/Model") is { } model)
        {
            ulong modelId = model.GetInstanceId();
            string? initialPresetId = null;
            bool initialRigMatchesDefaultPreset = false;
            var candidate = state;
            if (_appliedAppearanceState is null && _appliedAppearanceModelId == 0)
            {
                initialPresetId = ResolveInitialPresetId(state.Sex);
                initialRigMatchesDefaultPreset = !IsWornBody
                    && string.Equals(CharacterModelPath, RigFor(state.Sex, IsPrewarBody), StringComparison.OrdinalIgnoreCase)
                    && PlayRecordAccess.LoadCharGenCatalog().IsOpeningLook(state);
                if (initialRigMatchesDefaultPreset)
                    candidate = state with { Extras = [] };
            }
            if (CharGenAppearanceEquality.CanSkipUnchangedRebake(
                _appliedAppearanceState,
                _appliedAppearanceModelId,
                modelId,
                candidate,
                initialPresetId,
                initialRigMatchesDefaultPreset))
            {
                _appliedAppearanceModelId = modelId;
                _appliedAppearanceState = state;
                var eyeCfg = EyeAppearanceConfig.TryGetPreset(state.EyePresetId, out var preset)
                    ? preset
                    : EyeAppearanceConfig.Vanilla;
                ApplyEyeAppearance(eyeCfg);
                return;
            }
        }
        ApplyPendingAppearance();
    }

    private static string? ResolveInitialPresetId(string sex)
    {
        var presets = PlayRecordAccess.LoadCharGenCatalog().PresetsFor(sex);
        return presets.Count > 0 ? presets[0].Id : null;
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
            ApplyEquipmentCulling();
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
            PlayerControlLock.Current.Disable(CharGenMirrorExitInputLayerId, PlayerControlMask.AllControls);
            if (!choreo.IsExitingMirror)
                choreo.BeginMirrorExit(CompleteCharGenMirrorExit);
            return;
        }
        CompleteCharGenMirrorExit();
    }

    private void CompleteCharGenMirrorExit() =>
        CompleteCharGenMirrorExit(clearedByTravel: false);

    private void CompleteCharGenMirrorExit(bool clearedByTravel)
    {
        CharGenMirror?.ReleaseMirror();
        RestoreBodyTurntableYaw();
        _pendingPapyrusCharGen = false;
        CharGenCamera.CompleteExit(
            _charGenCamera,
            clearedByTravel,
            _seating.IsSeated,
            _rig?.Mode == CameraMode.CharGen,
            restoreSeatReturn => _seating.LeaveSeat(this, _rig, TeleportTo, immediate: true, restoreReturnPose: restoreSeatReturn));
        if (_rig != null && _rig.Mode is CameraMode.CharGen or CameraMode.Furniture)
        {
            _rig.ForceFirstPerson();
            _rig.ExitTransient();
        }
        PlayerControlLock.Current.Delete(CharacterCreatorController.InputLayerId);
        PlayerControlLock.Current.Delete(CharGenMirrorExitInputLayerId);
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
        DialogueConversation.PlayerDisplayNameReader = CaptureDisplayName;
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
        {
            (_looksLookYawDeg, _looksLookPitchDeg) = CharGenHeadTurn.Drag(skeleton, body, dx, dy);
            UpdateLooksMenuLookTarget();
        }
    }

    bool IUiPlayer.CharGenSexSwapInProgress => IsCharGenSexSwapInProgress;

    bool IUiPlayer.CharGenInterruptBlocked => IsLooksMenuInterruptBlocked();

    void IUiPlayer.CharGenSpouseAppearance(CharGenAppearanceState state) =>
        CharGenMirror?.ApplyStandbySpouseAppearance(state);

    CharGenAppearanceState? IUiPlayer.CharGenSpouseAppearanceFor(string sex) =>
        CharGenMirror?.StandbySpouseAppearance(sex);

    public bool IsLooksMenuInterruptBlocked()
    {
        if ((IsCharGenSexSwapInProgress && IsMirrorSequenceActive) || CharGenMirror?.IsExitingMirror == true)
            return true;
        return AnimationBridge?.TryGetVariable("bDoNotInterrupt", out double blocked) == true && blocked != 0.0;
    }

    /// <summary>
    /// Updates the live LooksMenu look target marker and eye tracking.
    /// </summary>
    internal void UpdateLooksMenuLookTarget()
    {
        if (!IsInsideTree() || GetNodeOrNull<Node3D>("Body") is not { } body) return;
        var model = body.GetNodeOrNull<Node3D>("Model");
        Vector3 eyeOrigin = body.GlobalPosition + Vector3.Up * CharGenCamera.DefaultTargetHeight;
        if (model?.GetNodeOrNull<Skeleton3D>("Skeleton3D") is { } skel
            && OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.TryFindHeadBone(skel, out int headIdx, out _))
        {
            eyeOrigin = (skel.GlobalTransform * skel.GetBoneGlobalPose(headIdx)).Origin;
        }
        var (tx, ty, tz) = CharGenCamera.ComputeLookTarget(
            (float)eyeOrigin.X, (float)eyeOrigin.Y, (float)eyeOrigin.Z,
            (float)body.GlobalRotation.Y,
            _looksLookYawDeg,
            _looksLookPitchDeg);
        if (_looksLookTarget is null || !GodotObject.IsInstanceValid(_looksLookTarget))
        {
            _looksLookTarget = new Node3D { Name = "LooksMenuLookTarget" };
            AddChild(_looksLookTarget);
        }
        _looksLookTarget.GlobalPosition = new Vector3(tx, ty, tz);
        if (model?.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) is { } eyes)
            eyes.LookTarget = _looksLookTarget;
    }

    private void ClearLooksMenuLookTarget()
    {
        if (GetNodeOrNull<Node3D>("Body/Model")?.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) is { } eyes
            && ReferenceEquals(eyes.LookTarget, _looksLookTarget))
        {
            eyes.LookTarget = null;
        }
        if (_looksLookTarget is not null && GodotObject.IsInstanceValid(_looksLookTarget))
        {
            _looksLookTarget.GetParent()?.RemoveChild(_looksLookTarget);
            _looksLookTarget.Free();
        }
        _looksLookTarget = null;
        _looksLookYawDeg = 0f;
        _looksLookPitchDeg = 0f;
    }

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
        if (state is null)
        {
            player._appearanceState = null;
            player.SetDisplayName(null);
        }
        else player.ApplyAppearanceState(string.IsNullOrWhiteSpace(state.PlayerName)
            ? state with { PlayerName = PlayRecordAccess.ReadDefaultPlayerName(state.Sex) }
            : state);
    }

    internal bool IsWornBody => _wornRigPath != null && CharacterModelPath == _wornRigPath;

    internal void SyncPipBoyWearable()
    {
        PipBoyWearable.Ensure(this).Sync();
        ApplyEquipmentCulling();
    }

    internal void RefreshWornBody()
    {
        SyncPipBoyWearable();
        if (!IsPrewarBody && Equipment.Armor.Count > 0) QueueWornBodyRebuild();
    }

    internal void ApplyEquipmentCulling()
    {
        if (GetNodeOrNull<Node3D>("Body/Model") is not { } model || !GodotObject.IsInstanceValid(model)) return;
        uint filledSlots = 0u;
        foreach (var armor in Equipment.Armor)
            filledSlots |= armor.Mask;
        OpenCommonwealth.Services.Hkx.NifSkinSegments.FixDisplayedHeadParts(model, filledSlots);
        bool hasPipboy = PipBoyWearable.Ensure(this).ShouldWearPipBoy();
        var culling = new OpenCommonwealth.Services.Hkx.BipedSkinCullingRequest(
            BipedObject: OpenCommonwealth.Services.Hkx.BipedSkinCullingRequest.BipedNone,
            FirstPerson: false,
            FirstPersonSlotsMask: uint.MaxValue,
            PipboySlot: 30,
            HasPipboy: hasPipboy);
        OpenCommonwealth.Services.Hkx.NifSkinSegments.ApplyBipedSkinParts(
            model,
            culling,
            filledSlots,
            static m => OpenCommonwealth.Services.Hkx.HeadPartVisibilityRules.ClassifyHeadPartMesh(m.Name.ToString())
                == OpenCommonwealth.Services.Hkx.HeadPartSlotKind.Other
                && PlayerAppearanceApplier.IsBodySkinMesh(m, PlayerAppearanceApplier.FirstShaderMaterial(m)));
        ActorClothHair.RefreshFor(model);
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
        else if (GetNodeOrNull<Node3D>("Body/Model") is { } rebuiltModel) ActorClothHair.RefreshFor(rebuiltModel);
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
        if (_seating.IsSeated && !_charGenCamera.IsActive) _seating.ReseatModel(this, _rig, () => AnimationBridge, TeleportTo);
        ApplyPendingAppearance();
        SyncPipBoyWearable();
        if (_charGenCamera.IsActive)
        {
            CharGenMirror?.OnPlayerModelSwapped();
            if (_charGenCamera.MenuActive) UpdateLooksMenuLookTarget();
            SyncCharGenCamera();
        }
        return true;
    }

    internal bool OpenSleepAt(Node3D bed)
    {
        if (!_seating.IsSeatedOn(bed)) SitAt(bed);
        if (!_seating.IsSeatedOn(bed))
        {
            NotifyActivation(OpenCommonwealth.Services.Ui.Dialogs.SleepWaitGate.MessageFor(
                OpenCommonwealth.Services.Ui.Dialogs.SleepWaitGate.BedOccupiedState, OpenCommonwealth.Services.Ui.Dialogs.WaitMode.Sleep));
            return true;
        }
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

    private bool _scriptOnlyCentred;

    internal bool StartScriptDialogueCamera(Node3D target)
    {
        bool camera = OpenCommonwealth.UI.Bootstrap.UiBootstrap.Instance?.Effects?.Snapshot.DialogueCamera ?? true;
        bool held = !IsInsideTree() || _rig.Mode is CameraMode.Vats or CameraMode.Free or CameraMode.Furniture or CameraMode.Mount or CameraMode.CharGen;
        bool turns = !held && !_seating.IsSeated;
        if (camera ? held : !turns) return false;
        if (turns) CenterOnDialogueTarget(target.GlobalPosition);
        if (camera) _rig.EnterDialogue(target);
        _scriptOnlyCentred = !camera;
        return true;
    }

    private void CenterOnDialogueTarget(Vector3 point)
    {
        var offset = point - GlobalPosition;
        if (offset.X == 0 && offset.Z == 0) return;
        _yaw = Mathf.Atan2(-offset.X, -offset.Z);
        Rotation = new Vector3(0, (float)_yaw, 0);
        _rig.PostMove(0f);
    }

    internal void StopScriptDialogueCamera()
    {
        if (!_scriptOnlyCentred) PlayerDialogueCoordinator.LeaveDialogueCamera(this, _rig);
        _scriptOnlyCentred = false;
    }

    internal static PlayerViewState? CaptureViewState() => ActionOwner() is { } player
        ? new PlayerViewState(player._locomotion.Crouched, player._rig.Pov == CameraMode.ThirdPerson, player.IsFlashlightOn || player._flashlightSuppressed)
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
        player._flashlightSuppressed = false;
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

    bool IUiPlayer.HudPipBoyLightActive => IsFlashlightOn;

    void IUiPlayer.SetHudPipBoyLight(bool on)
    {
        _flashlightSuppressed = !on;
        _savedFlashlightOn = on;
        _playerLight?.SetOn(on);
    }
}
