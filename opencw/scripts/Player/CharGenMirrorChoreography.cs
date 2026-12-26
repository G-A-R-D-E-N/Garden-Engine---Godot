using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Eye;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed partial class CharGenMirrorChoreography : Node, ICharGenMirror
{
    public const string NodeName = PlayerController.CharGenMirrorNodeName;
    public const float WipeTriggerSeconds = CharGenMirrorChoreographyState.WipeTriggerSeconds;
    public const float WipeDurationSeconds = CharGenMirrorChoreographyState.WipeDurationSeconds;
    public const float SwapDurationSeconds = CharGenMirrorChoreographyState.SwapDurationSeconds;
    public const float SwapClipTimeoutSeconds = CharGenMirrorChoreographyState.SwapClipTimeoutSeconds;
    public const float PostSwapCrossfadeSeconds = CharGenMirrorChoreographyState.PostSwapCrossfadeSeconds;
    public const float ExitHandoffDurationSeconds = CharGenMirrorChoreographyState.ExitHandoffDurationSeconds;

    private const string FallbackMistNodeName = "CharGenMirrorMistFallback";
    private const string MirrorPlayerName = "MirrorChoreoPlayer";

    private static readonly Vector3 StandbyLocalOffset = new(0.38f, 0f, 0.72f);

    private readonly List<AnimationTree> _pausedTrees = new();
    private readonly List<AnimationPlayer> _pausedIdlePlayers = new();

    private PlayerController? _player;
    private Node3D? _spouseFemale;
    private Node3D? _spouseMale;
    private CharGenAppearanceState? _pendingFemaleSpouseAppearance;
    private CharGenAppearanceState? _pendingMaleSpouseAppearance;
    private string? _resolvedFemaleKey;
    private string? _resolvedMaleKey;
    private string? _resolvedDoorwayFemaleKey;
    private string? _resolvedDoorwayMaleKey;
    private bool _spouseKeysResolved;
    private bool _spouseKeysHadRecords;
    private Transform3D _spouseMaleHome;
    private bool _spouseMaleWasVisible;
    private Node3D? _fallbackMist;
    private readonly List<Node> _pausedSpouseDrivers = new();
    private Action? _exitCompleteCallback;

    private readonly CharGenMirrorChoreographyState _state = new();
    private bool _clipsPrepared;
    private bool _bridgeWasSuspended;
    private bool _suspendedPlayerBridge;
    private bool _swapTickPlayerIsFemale;
    private Func<bool>? _swapClipsStillRunning;

    public bool IsSwapping => _state.IsSwapping;
    public float SwapProgress => _state.SwapProgress;
    public bool IsExitingMirror => _state.IsExitingMirror;
    public float ExitHandoffProgress => _state.ExitHandoffProgress;
    public string? ActivePlayerClip { get; private set; }
    public string? ActiveStandbyClip { get; private set; }

    internal static bool MirrorWipeTriggered { get; private set; }
    internal static double MirrorElapsedSeconds { get; private set; }

    [ModuleInitializer]
    internal static void InstallOnPlayer() => PlayerController.EnsureCharGenMirror = Ensure;

    public static CharGenMirrorChoreography Ensure(PlayerController player)
    {
        if (player.GetNodeOrNull<CharGenMirrorChoreography>(NodeName) is { } existing)
            return existing;
        var node = new CharGenMirrorChoreography { Name = NodeName, ProcessMode = ProcessModeEnum.Always, _player = player };
        player.AddChild(node);
        return node;
    }

    public void BeginSexSwap(bool toFemale)
    {
        if (!PlayerController.IsMirrorSequenceActive)
        {
            _state.ClearSwap();
            ResetPlayerBodyOffset();
            SyncStandbySpouseVisibility(toFemale);
            return;
        }
        _state.BeginSexSwap();
        ResetPlayerBodyOffset();
        SyncStandbySpouseVisibility(toFemale);
    }

    public CharGenAppearanceState? StandbySpouseAppearance(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase)
            ? _pendingFemaleSpouseAppearance
            : _pendingMaleSpouseAppearance;

    public void ApplyStandbySpouseAppearance(CharGenAppearanceState spouseState)
    {
        if (spouseState is null) return;
        bool spouseIsFemale = string.Equals(spouseState.Sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
        if (spouseIsFemale)
            _pendingFemaleSpouseAppearance = spouseState;
        else
            _pendingMaleSpouseAppearance = spouseState;
        var spouseNode = spouseIsFemale ? _spouseFemale : _spouseMale;
        if (spouseNode is not null && GodotObject.IsInstanceValid(spouseNode))
            ApplySpouseAppearance(spouseNode, spouseState);
    }

    private static void ApplySpouseAppearance(Node3D spouseNode, CharGenAppearanceState spouseState)
    {
        PlayerAppearanceApplier.Apply(spouseNode, spouseState);
        var eyeCfg = EyeAppearanceConfig.TryGetPreset(spouseState.EyePresetId, out var preset)
            ? preset
            : EyeAppearanceConfig.Vanilla;
        spouseNode.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController))?.ApplyAppearance(eyeCfg);
    }

    public void OnPlayerModelSwapped()
    {
        if (!_state.MirrorHeld || _player is null || !GodotObject.IsInstanceValid(_player)) return;
        bool playerIsFemale = IsPlayerFemale();
        ResetPlayerBodyOffset();
        SyncStandbySpouseVisibility(playerIsFemale);
        UpdatePairedPositions(0f, playerIsFemale);
        if (_state.ConsumeSwapPending())
        {
            StartSwapClips(playerIsFemale);
            return;
        }
        _state.PlayerClipPlaying = PlayFrontIdle(playerIsFemale, 0.15f);
    }

    public void BeginMirrorExit(Action onComplete)
    {
        if (_state.IsExitingMirror)
        {
            _exitCompleteCallback = onComplete;
            return;
        }
        _state.BeginMirrorExit();
        _exitCompleteCallback = onComplete;
        bool playerIsFemale = IsPlayerFemale();
        if (TryPlayExitSwap(playerIsFemale)) return;
        string exitClip = CharGenMirrorClips.Exit(playerIsFemale);
        _state.PlayerClipPlaying = TryPlayMirrorClip(PlayerModel(), exitClip, loop: false, crossfade: 0.18f);
        _state.SetExitDuration(_state.PlayerClipPlaying ? ClipSeconds(exitClip) : ExitHandoffDurationSeconds, isExitSwap: false);
    }

    private bool TryPlayExitSwap(bool playerIsFemale)
    {
        var (playerClip, standbyClip) = CharGenMirrorClips.ExitSwap(playerIsFemale);
        var standby = ActiveStandbyNode(playerIsFemale);
        if (standby is null || !NpcIdle.HasClip(playerClip) || !NpcIdle.HasClip(standbyClip)) return false;

        _state.WipeTriggered = true;
        SyncStandbySpouseVisibility(playerIsFemale);
        if (!TryPlayMirrorClip(standby, standbyClip, loop: false, crossfade: 0.18f)
            || !TryPlayMirrorClip(PlayerModel(), playerClip, loop: false, crossfade: 0.18f))
        {
            GD.PushWarning($"[CharGenMirror] exit swap clip failed ({standbyClip} / {playerClip}); using the single exit clip");
            StopMirrorPlayer(standby);
            _state.WipeTriggered = false;
            SyncStandbySpouseVisibility(playerIsFemale);
            return false;
        }
        ActiveStandbyClip = standbyClip;
        ActivePlayerClip = playerClip;
        _state.PlayerClipPlaying = true;
        _state.SetExitDuration(MathF.Max(ClipSeconds(playerClip), ClipSeconds(standbyClip)), isExitSwap: true);
        return true;
    }

    private void PlaceAtExitSwapEnd()
    {
        if (_player is null || !_state.ConsumeExitSwapPlaying()) return;
        var playerModel = PlayerModel();
        var standby = ActiveStandbyNode(IsPlayerFemale());
        if (standby is null || ComWorldPosition(playerModel) is not { } playerCom || ComWorldPosition(standby) is not { } standbyCom)
        {
            GD.PushWarning("[CharGenMirror] exit swap end: no COM bone on player or spouse; spouse returns to the standby offset");
            return;
        }
        standby.GlobalPosition = new Vector3(standbyCom.X, standby.GlobalPosition.Y, standbyCom.Z);
        _state.StandbyPlacedByClip = false;
        _player.GlobalPosition = new Vector3(playerCom.X, _player.GlobalPosition.Y, playerCom.Z);
    }

    private void RaiseExitEvents()
    {
        if (IsPlayerFemale() && !RaisePlayerEvents(CharGenMirrorClips.FemaleChoiceExit))
            GD.PushWarning($"[CharGenMirror] ChargenSkeletonReset not raised: no player model or no animation events from {CharGenMirrorClips.FemaleChoiceExit}");
    }

    private bool RaisePlayerEvents(string entry) =>
        PlayerModel() is { } model && NpcIdle.LoadClip(entry) is { } clip && NpcAnimationEvents.Ensure(model).RaiseAll(clip);

    private static Vector3? ComWorldPosition(Node3D? model)
    {
        if (FindSkeleton(model) is not { } skel) return null;
        int idx = skel.FindBone("COM");
        return idx < 0 ? null : skel.GlobalTransform * skel.GetBoneGlobalPose(idx).Origin;
    }

    private static float ClipSeconds(string entry)
    {
        double length = NpcIdle.LoadClip(entry)?.Length ?? 0.0;
        return double.IsFinite(length) && length > 0.0 ? (float)length : ExitHandoffDurationSeconds;
    }

    public void ReleaseMirror()
    {
        if (!_state.IsActive) return;
        _state.Release();
        _exitCompleteCallback = null;
        MirrorWipeTriggered = false;
        MirrorElapsedSeconds = 0.0;

        bool playerIsFemale = IsPlayerFemale();
        RestoreStandbyOnRelease(playerIsFemale);
        _state.StandbyPlacedByClip = false;
        StopMirrorPlayerAtNode(PlayerModel());
        StopMirrorPlayerAtNode(_spouseFemale);
        StopMirrorPlayerAtNode(_spouseMale);
        RestoreSuspendedAnimators();
        ResetPlayerBodyOffset();

        foreach (var driver in _pausedSpouseDrivers)
            if (GodotObject.IsInstanceValid(driver)) driver.SetProcess(true);
        _pausedSpouseDrivers.Clear();
        if (_spouseFemale is not null && GodotObject.IsInstanceValid(_spouseFemale))
            _spouseFemale.Visible = true;
        if (_spouseMale is not null && GodotObject.IsInstanceValid(_spouseMale))
        {
            if (CharGenMirrorChoreographyState.ShouldRestoreMaleSpouseHome(playerIsFemale))
            {
                if (_spouseMale.IsInsideTree())
                    _spouseMale.GlobalTransform = _spouseMaleHome;
                else
                    GD.PushWarning("[CharGenMirror] ReleaseMirror skipped male spouse home transform restore because node is detached from the tree.");
            }
            _spouseMale.Visible = playerIsFemale || _spouseMaleWasVisible;
        }
        _spouseFemale = _spouseMale = null;
        _pendingFemaleSpouseAppearance = _pendingMaleSpouseAppearance = null;
        _resolvedFemaleKey = _resolvedMaleKey = null;
        _resolvedDoorwayFemaleKey = _resolvedDoorwayMaleKey = null;
        _spouseKeysResolved = false;
        _spouseKeysHadRecords = false;
        if (_fallbackMist is not null && GodotObject.IsInstanceValid(_fallbackMist))
        {
            _fallbackMist.QueueFree();
            _fallbackMist = null;
        }
    }

    private void RestoreStandbyOnRelease(bool playerIsFemale)
    {
        if (!_state.StandbyPlacedByClip) return;
        var standby = ActiveStandbyNode(playerIsFemale);
        if (_player is not null && GodotObject.IsInstanceValid(_player) && _player.IsInsideTree()
            && standby is not null && GodotObject.IsInstanceValid(standby) && standby.IsInsideTree())
        {
            var releaseBasis = _player.GlobalTransform.Basis.Orthonormalized();
            standby.GlobalPosition = _player.GlobalPosition
                + releaseBasis.X * StandbyLocalOffset.X + releaseBasis.Z * StandbyLocalOffset.Z;
            return;
        }
        GD.PushWarning("[CharGenMirror] ReleaseMirror skipped standby reposition because player or standby spouse is detached or invalid.");
    }

    public override void _ExitTree()
    {
        if (_state.IsActive)
            ReleaseMirror();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete && _state.IsActive)
            ReleaseMirror();
        base._Notification(what);
    }

    public override void _Process(double delta)
    {
        if (_player is null || !GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree())
            return;

        float dt = CharGenMirrorChoreographyState.ClampDelta(delta);

        if (_state.IsExitingMirror)
        {
            if (_state.AdvanceExit(dt))
            {
                PlaceAtExitSwapEnd();
                RaiseExitEvents();
                var callback = _exitCompleteCallback;
                _exitCompleteCallback = null;
                _state.FinishExit();
                callback?.Invoke();
            }
            return;
        }

        if (!PlayerController.IsMirrorSequenceActive)
        {
            if (_state.MirrorHeld) ReleaseMirror();
            else if (_state.IsSwapping) _state.ClearSwap();
            return;
        }

        bool playerIsFemale = IsPlayerFemale();
        if (!_state.MirrorHeld)
        {
            _state.BeginMirrorHold();
            MirrorWipeTriggered = false;
            MirrorElapsedSeconds = 0.0;
            EnsureMirrorMist();
            PrepareSinkFacegenClips();
            EnsureSpouses(report: true);
            SyncStandbySpouseVisibility(playerIsFemale);
            UpdatePairedPositions(0f, playerIsFemale);
            StartMirrorIdles(playerIsFemale);
        }
        else
        {
            bool acquiredSpouse = EnsureSpouses();
            SyncStandbySpouseVisibility(playerIsFemale);
            if (acquiredSpouse && !_state.SwapClipsActive)
            {
                UpdatePairedPositions(0f, playerIsFemale);
                StartMirrorIdles(playerIsFemale);
            }
        }

        if (_state.AdvanceMirrorClock(dt, PrewarSanctuary.IsLoadingOverlayVisible))
            MirrorElapsedSeconds = _state.MirrorElapsed;

        if (_state.TryTriggerWipe(playerIsFemale, out bool startMaleWipe))
        {
            MirrorWipeTriggered = true;
            if (startMaleWipe) StartMaleWipeClips();
        }

        if (_state.IsWiping && _state.StepWipe(dt, _state.PlayerClipPlaying && IsMirrorPlayerPlaying(PlayerModel()), playerIsFemale))
            StartMirrorIdles(playerIsFemale);

        UpdatePairedPositions(dt, playerIsFemale);
        TickSwapClips(dt, playerIsFemale);

        if (GetTree()?.Paused == true && _player.IsCharGenCameraActive)
            _player.TickCharGenCamera(dt);
    }

    private void PrepareSinkFacegenClips()
    {
        if (_clipsPrepared) return;
        _clipsPrepared = true;
        try
        {
            NpcIdle.PrepareClips(CharGenMirrorClips.All, ActorRigAssembly.HumanSkeletonEntry);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[CharGenMirror] sinkfacegen clip preparation failed: {ex.Message}");
        }
    }

    private bool PlayFrontIdle(bool playerIsFemale, float crossfade)
    {
        var model = PlayerModel();
        foreach (var clip in new[] { CharGenMirrorClips.Front(playerIsFemale), NpcIdle.RelaxedIdle(playerIsFemale) })
        {
            if (!TryPlayMirrorClip(model, clip, loop: true, crossfade)) continue;
            ActivePlayerClip = clip;
            return true;
        }
        ActivePlayerClip = null;
        return false;
    }

    private void StartMirrorIdles(bool playerIsFemale, float crossfade = 0.25f)
    {
        _state.PlayerClipPlaying = PlayFrontIdle(playerIsFemale, crossfade);

        var standby = ActiveStandbyNode(playerIsFemale);
        string sinkIdle = CharGenMirrorClips.Standby(!playerIsFemale);
        string genericIdle = NpcIdle.RelaxedIdle(!playerIsFemale);
        _state.StandbyPlacedByClip = true;
        if (TryPlayMirrorClip(standby, sinkIdle, loop: true, crossfade))
            ActiveStandbyClip = sinkIdle;
        else if (TryPlayMirrorClip(standby, genericIdle, loop: true, crossfade))
        {
            _state.StandbyPlacedByClip = false;
            ActiveStandbyClip = genericIdle;
        }
        else
        {
            _state.StandbyPlacedByClip = false;
            ActiveStandbyClip = null;
        }
    }

    private void StartMaleWipeClips()
    {
        _state.PlayerClipPlaying = TryPlayMirrorClip(PlayerModel(), CharGenMirrorClips.Wipe(false), loop: false, crossfade: 0.15f);
        string spouseWipe = CharGenMirrorClips.Wipe(true);
        if (!TryPlayMirrorClip(_spouseFemale, spouseWipe, loop: false, crossfade: 0f)) return;
        _state.StandbyPlacedByClip = true;
        ActiveStandbyClip = spouseWipe;
    }

    private void StartSwapClips(bool playerIsFemale)
    {
        string playerClip = CharGenMirrorClips.Swap(playerIsFemale, toFemale: playerIsFemale);
        _state.PlayerClipPlaying = TryPlayMirrorClip(PlayerModel(), playerClip, loop: false, crossfade: 0.15f);
        ActivePlayerClip = _state.PlayerClipPlaying ? playerClip : null;
        string swapEvents = CharGenMirrorClips.Swap(actorFemale: false, toFemale: true);
        if (playerIsFemale && !RaisePlayerEvents(swapEvents))
            GD.PushWarning($"[CharGenMirror] swap events not raised: no player model or no animation events from {swapEvents}");

        var standby = ActiveStandbyNode(playerIsFemale);
        string standbyClip = CharGenMirrorClips.Swap(!playerIsFemale, toFemale: playerIsFemale);
        bool standbyPlaying = TryPlayMirrorClip(standby, standbyClip, loop: false, crossfade: 0f);
        _state.StandbyPlacedByClip = standbyPlaying;
        ActiveStandbyClip = standbyPlaying ? standbyClip : null;

        if (_state.BeginSwapClips(_state.PlayerClipPlaying || standbyPlaying)) StartMirrorIdles(playerIsFemale);
    }

    private void TickSwapClips(float dt, bool playerIsFemale)
    {
        _swapTickPlayerIsFemale = playerIsFemale;
        var action = _state.StepSwapClips(dt, _swapClipsStillRunning ??= SwapClipsStillRunning);
        if (action == SwapClipStepAction.FallbackIdle) StartMirrorIdles(playerIsFemale);
        else if (action == SwapClipStepAction.PostSwapIdle) StartMirrorIdles(playerIsFemale, PostSwapCrossfadeSeconds);
    }

    private bool SwapClipsStillRunning() =>
        IsMirrorPlayerPlaying(PlayerModel()) || IsMirrorPlayerPlaying(ActiveStandbyNode(_swapTickPlayerIsFemale));

    private void SuspendModelAnimators(Node3D? model)
    {
        if (model is null || !GodotObject.IsInstanceValid(model)) return;
        if (model == PlayerModel() && _player?.AnimationBridge is { } bridge && !_suspendedPlayerBridge)
        {
            _bridgeWasSuspended = bridge.Suspended;
            bridge.Suspended = true;
            _suspendedPlayerBridge = true;
        }
        if (model.GetNodeOrNull<Skeleton3D>("Skeleton3D") is { } skeleton)
            skeleton.ProcessMode = ProcessModeEnum.Always;
        PauseActiveTreesRecursive(model, _pausedTrees);
        if (model.GetNodeOrNull<AnimationPlayer>("IdlePlayer") is { } idle && idle.IsPlaying())
        {
            idle.Pause();
            if (!_pausedIdlePlayers.Contains(idle)) _pausedIdlePlayers.Add(idle);
        }
    }

    private static void PauseActiveTreesRecursive(Node root, List<AnimationTree> pausedTrees)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is AnimationTree { Active: true } tree)
            {
                tree.Active = false;
                if (!pausedTrees.Contains(tree)) pausedTrees.Add(tree);
            }
            PauseActiveTreesRecursive(child, pausedTrees);
        }
    }

    private void RestoreSuspendedAnimators()
    {
        if (_suspendedPlayerBridge && _player?.AnimationBridge is { } bridge)
            bridge.Suspended = _bridgeWasSuspended;
        _suspendedPlayerBridge = false;

        foreach (var tree in _pausedTrees)
            if (GodotObject.IsInstanceValid(tree)) tree.Active = true;
        _pausedTrees.Clear();

        foreach (var idle in _pausedIdlePlayers)
            if (GodotObject.IsInstanceValid(idle)) idle.Play(NpcIdle.ClipName);
        _pausedIdlePlayers.Clear();
    }

    private bool TryPlayMirrorClip(Node3D? model, string entry, bool loop, float crossfade)
    {
        if (model is null || !GodotObject.IsInstanceValid(model) || !model.IsInsideTree()) return false;
        var clip = NpcIdle.LoadClip(entry);
        if (clip is null) return false;

        SuspendModelAnimators(model);
        NpcAnimationEvents.Ensure(model);
        var player = model.GetNodeOrNull<AnimationPlayer>(MirrorPlayerName);
        AnimationLibrary library;
        if (player is null)
        {
            library = new AnimationLibrary();
            player = new AnimationPlayer { Name = MirrorPlayerName, ProcessMode = ProcessModeEnum.Always };
            player.AddAnimationLibrary("", library);
            model.AddChild(player);
        }
        else
        {
            player.ProcessMode = ProcessModeEnum.Always;
            library = player.GetAnimationLibrary("");
        }

        string animName = "mirror_" + entry.Replace('/', '_');
        if (!library.HasAnimation(animName))
        {
            var copy = (Animation)NpcAnimationEvents.Wire(clip).Duplicate();
            copy.LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            library.AddAnimation(animName, copy);
        }
        player.Play(animName, customBlend: crossfade);
        return true;
    }

    private static bool IsMirrorPlayerPlaying(Node3D? model) =>
        model is not null && GodotObject.IsInstanceValid(model)
        && model.GetNodeOrNull<AnimationPlayer>(MirrorPlayerName) is { } player
        && player.IsPlaying();

    private static void StopMirrorPlayer(Node3D? model)
    {
        if (model is null || !GodotObject.IsInstanceValid(model)) return;
        if (model.GetNodeOrNull<AnimationPlayer>(MirrorPlayerName) is { } player)
            player.Stop();
    }

    private static void StopMirrorPlayerAtNode(Node3D? model)
    {
        StopMirrorPlayer(model);
        if (FindSkeleton(model) is not { } skel) return;
        int idx = skel.FindBone("COM");
        if (idx < 0) return;
        Vector3 rest = skel.GetBoneRest(idx).Origin;
        Vector3 pose = skel.GetBonePosePosition(idx);
        skel.SetBonePosePosition(idx, new Vector3(rest.X, pose.Y, rest.Z));
    }

    private static Skeleton3D? FindSkeleton(Node3D? model)
    {
        if (model is null || !GodotObject.IsInstanceValid(model) || !model.IsInsideTree()) return null;
        return model.GetNodeOrNull<Skeleton3D>("Skeleton3D")
            ?? model.FindChild("Skeleton3D", true, false) as Skeleton3D;
    }

    private bool IsPlayerFemale() =>
        _player is not null && string.Equals(_player.BodySex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase);

    private Node3D? PlayerModel() => _player?.GetNodeOrNull<Node3D>("Body/Model");

    private Node3D? ActiveStandbyNode(bool playerIsFemale) => playerIsFemale ? _spouseMale : _spouseFemale;

    private void EnsureMirrorMist()
    {
        if (_player is null || GetTree()?.CurrentScene is not Node root) return;
        if (_fallbackMist is not null && GodotObject.IsInstanceValid(_fallbackMist)) return;
        if (HasMirrorMistRecursive(root)) return;

        var path = AssetCachePaths.Resolve("meshes/effects/fxcameraattachchargenmirror.scn");
        if (!ResourceLoader.Exists(path)) return;
        using var mistScene = GD.Load<PackedScene>(path);
        if (mistScene?.Instantiate() is not Node3D mistSource) return;

        mistSource.Name = FallbackMistNodeName;
        mistSource.Visible = true;
        root.AddChild(mistSource);
        CharGenMirrorMist.Attach(mistSource, mistSource);
        _fallbackMist = mistSource;
    }

    private static bool HasMirrorMistRecursive(Node root)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child.Name.ToString().EndsWith("_MirrorMist", StringComparison.Ordinal))
                return true;
            if (HasMirrorMistRecursive(child))
                return true;
        }
        return false;
    }

    private bool EnsureSpouses(bool report = false)
    {
        bool needFemale = !GodotObject.IsInstanceValid(_spouseFemale);
        bool needMale = !GodotObject.IsInstanceValid(_spouseMale);
        if (!needFemale && !needMale && !report)
            return false;

        string? doorwayFemale = PlayerController.CharGenSpouseFemaleRefKey;
        string? doorwayMale = PlayerController.CharGenSpouseMaleRefKey;
        var records = ActiveRecords();
        bool hasRecords = records is not null;
        bool inputsChanged = !_spouseKeysResolved
            || (hasRecords && !_spouseKeysHadRecords)
            || !string.Equals(doorwayFemale, _resolvedDoorwayFemaleKey, StringComparison.Ordinal)
            || !string.Equals(doorwayMale, _resolvedDoorwayMaleKey, StringComparison.Ordinal);

        if (inputsChanged || report)
        {
            _resolvedFemaleKey = CharGenMirrorSpouses.ResolveFemale(records, doorwayFemale);
            _resolvedMaleKey = CharGenMirrorSpouses.ResolveMale(records, doorwayMale);
            _resolvedDoorwayFemaleKey = doorwayFemale;
            _resolvedDoorwayMaleKey = doorwayMale;
            _spouseKeysResolved = true;
            _spouseKeysHadRecords = hasRecords;
            if (report)
            {
                ReportSpouseKey(doorwayFemale, _resolvedFemaleKey, "SpouseFemale");
                ReportSpouseKey(doorwayMale, _resolvedMaleKey, "SpouseMale");
            }
        }

        bool acquired = false;
        if (needFemale && AcquireSpouse(_resolvedFemaleKey) is { } female)
        {
            _spouseFemale = female;
            if (_pendingFemaleSpouseAppearance is { } pendingFemale)
                ApplySpouseAppearance(female, pendingFemale);
            acquired = true;
        }
        if (needMale && AcquireSpouse(_resolvedMaleKey) is { } male)
        {
            _spouseMale = male;
            _spouseMaleHome = male.GlobalTransform;
            _spouseMaleWasVisible = male.Visible;
            if (_pendingMaleSpouseAppearance is { } pendingMale)
                ApplySpouseAppearance(male, pendingMale);
            acquired = true;
        }
        return acquired;
    }

    private static void ReportSpouseKey(string? given, string? resolved, string aliasEditorId)
    {
        if (resolved is null)
            GD.PushWarning($"[CharGenMirror] no spouse reference for {aliasEditorId} (menu key {given ?? "none"}); that spouse stays out of the mirror scene");
        else if (!string.IsNullOrWhiteSpace(given) && !string.Equals(given, resolved, StringComparison.Ordinal))
            GD.PushWarning($"[CharGenMirror] menu spouse key {given} is not a reference; using {resolved} from {aliasEditorId}");
    }

    private static IRecordReader? ActiveRecords() =>
        UiRecordSources.Current()?.Records;

    private Node3D? AcquireSpouse(string? key)
    {
        if (key is null || ActorRegistry.Find(key)?.Node is not { } spouse || !GodotObject.IsInstanceValid(spouse))
            return null;
        if (spouse.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { } runner)
        {
            runner.RestartAfterLoad();
            runner.SetProcess(false);
            _pausedSpouseDrivers.Add(runner);
        }
        if (spouse.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } loco)
        {
            loco.SetVelocity(Vector3.Zero);
            loco.SetProcess(false);
            _pausedSpouseDrivers.Add(loco);
        }
        return spouse;
    }

    private void SyncStandbySpouseVisibility(bool playerIsFemale)
    {
        if (_spouseFemale is not null && GodotObject.IsInstanceValid(_spouseFemale))
            _spouseFemale.Visible = _state.ShouldShowFemaleSpouse(playerIsFemale);
        if (_spouseMale is not null && GodotObject.IsInstanceValid(_spouseMale))
            _spouseMale.Visible = playerIsFemale;
    }

    private void UpdatePairedPositions(float dt, bool playerIsFemale)
    {
        if (_player is null) return;

        _state.StepSwapBlend(dt);

        var basis = _player.GlobalTransform.Basis.Orthonormalized();
        var right = basis.X;
        var back = basis.Z;
        var origin = _player.GlobalPosition;

        if (_player.GetNodeOrNull<Node3D>("Body") is { } body)
        {
            body.Position = Vector3.Zero;
            if (body.GetNodeOrNull<Node3D>("Model") is { } model)
                model.Rotation = Vector3.Zero;
        }

        var standby = ActiveStandbyNode(playerIsFemale);
        if (standby is not null && GodotObject.IsInstanceValid(standby))
        {
            if (_state.StandbyPlacedByClip)
            {
                standby.GlobalPosition = origin;
                standby.GlobalRotation = new Vector3(0f, (float)_player.GlobalRotation.Y, 0f);
            }
            else
            {
                standby.GlobalPosition = origin + right * StandbyLocalOffset.X + back * StandbyLocalOffset.Z;
                Vector3 lookTarget = _player.GetViewport()?.GetCamera3D() is { } cam && GodotObject.IsInstanceValid(cam)
                    ? cam.GlobalPosition
                    : origin - back * 1.2f;
                Vector3 toMirror = lookTarget - origin;
                toMirror.Y = 0f;
                float faceYaw = toMirror.LengthSquared() > 1e-4f
                    ? MathF.Atan2(-(float)toMirror.X, -(float)toMirror.Z)
                    : (float)_player.GlobalRotation.Y;
                standby.GlobalRotation = new Vector3(0f, faceYaw, 0f);
            }
        }
    }

    private void ResetPlayerBodyOffset()
    {
        if (_player is not null && GodotObject.IsInstanceValid(_player)
            && _player.GetNodeOrNull<Node3D>("Body") is { } body)
        {
            body.Position = Vector3.Zero;
        }
    }
}
