using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

public partial class AudioEnvironmentDriver : Node
{
    private const float WaterSampleSeconds = 0.2f;
    private const float ReconcileSeconds = 1f;
    private const float RadioSyncSeconds = 0.25f;
    private const float AcousticsStepSeconds = 1f / 60f;
    private const float BaselineAcousticsStepSeconds = 1f / 30f;

    private float _acousticsClock = AcousticsStepSeconds;
    private float _waterClock;
    private float _reconcileClock;
    private float _radioClock;
    private bool _submerged;
    private float _amount;
    private AudioStreamPlayer? _loop;
    private ChunkedStreamPlayer? _streamedLoop;
    private SoundShot? _shot;
    private readonly Dictionary<string, RadioStationFacts[]> _stationArrays = new(StringComparer.OrdinalIgnoreCase);

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        MixBuses.EnsureAllBuses();
        RefLoopAudio.FindReference = ReferenceEnable.Find;
        VoiceOcclusion.SpatialAttacher = static (voice, lift, profile) => SpatialAudioHost.Attach(voice, lift, profile);
        VoiceOcclusion.SpatialPriorityAttacher = static (voice, lift, profile, priority) => SpatialAudioHost.Attach(voice, lift, profile, priority);
    }

    public override void _ExitTree()
    {
        _submerged = false;
        _shot = null;
        AmbientSoundscape.Shared.Clear();
        if (_amount > 0f)
        {
            _amount = 0f;
            UnderwaterMuffle.Apply(0f);
        }
        RayTracedAudioEngine.Shared.OnSceneOrTeleportReset();
        if (_loop is { } quiet && IsInstanceValid(quiet)) quiet.Stop();
    }

    public override void _Process(double delta)
    {
        AmbientSoundscape.Shared.Step(this, (float)delta);
        if (PrewarSanctuary.IsLoadingOverlayVisible) return;
        float seconds = (float)delta;
        bool needCamera = AdvanceClocks(seconds, out bool runAcoustics, out bool runWater, out bool runReconcile, out bool runRadio);
        bool needMuffleStep = _submerged ? _amount < 1f : _amount > 0f;
        if (!needCamera && !needMuffleStep) return;

        var camera = needCamera ? ActiveCamera() : null;
        if (runAcoustics)
        {
            float acousticsDelta = _acousticsClock;
            _acousticsClock = 0f;
            TickRayTracedAcoustics(camera, acousticsDelta);
        }
        if (runWater || needMuffleStep) StepWaterAndMuffle(camera, seconds, runWater);
        TickSlowSyncs(camera, runReconcile, runRadio);
    }

    private bool AdvanceClocks(float seconds, out bool runAcoustics, out bool runWater, out bool runReconcile, out bool runRadio)
    {
        _acousticsClock += seconds;
        _waterClock += seconds;
        _reconcileClock += seconds;
        _radioClock += seconds;

        float acousticsStep = Lighting.LightingQuality.Settings.Tier == Services.Lighting.LightingTier.Baseline
            ? BaselineAcousticsStepSeconds
            : AcousticsStepSeconds;
        runAcoustics = _acousticsClock >= acousticsStep;
        runWater = _waterClock >= WaterSampleSeconds;
        runReconcile = _reconcileClock >= ReconcileSeconds;
        runRadio = _radioClock >= RadioSyncSeconds;
        return runAcoustics || runWater || runReconcile || runRadio;
    }

    private void TickSlowSyncs(Camera3D? camera, bool runReconcile, bool runRadio)
    {
        if (runReconcile)
        {
            _reconcileClock = 0f;
            AmbientSoundscape.Shared.Roll();
            if (camera is not null && GetTree() is { } tree) RefLoopAudio.Reconcile(tree, camera.GlobalPosition);
        }
        if (runRadio)
        {
            _radioClock = 0f;
            if (camera is not null) SyncRadio(camera.GlobalPosition);
        }
    }

    private Camera3D? ActiveCamera()
    {
        var rawCamera = GetViewport()?.GetCamera3D();
        return rawCamera is not null && IsInstanceValid(rawCamera) && rawCamera.IsInsideTree() ? rawCamera : null;
    }

    private void StepWaterAndMuffle(Camera3D? camera, float seconds, bool sampleWater)
    {
        if (sampleWater)
        {
            _waterClock = 0f;
            _submerged = camera is not null && GameWater.IsWet(camera.GlobalPosition);
        }
        float next = SoundOcclusionRules.Step(_amount, SoundOcclusionRules.Target(_submerged), seconds);
        if (next == _amount) return;
        _amount = next;
        UnderwaterMuffle.Apply(_amount);
        SyncLoop();
    }

    private static void TickRayTracedAcoustics(Camera3D? camera, float seconds)
    {
        if (camera is null)
        {
            RayTracedAudioEngine.Shared.Tick(null, Vector3.Zero, seconds, 1f, hasListener: false);
            return;
        }
        var space = camera.GetWorld3D()?.DirectSpaceState;
        float precipExposure = Lighting.EnvironmentController.Active is { } env
            ? (float)env.PrecipitationExposureAt(camera.GlobalPosition)
            : 1f;
        RayTracedAudioEngine.Shared.Tick(space, camera.GlobalPosition, seconds, precipExposure, hasListener: true);
    }

    private void SyncRadio(Vector3 listener)
    {
        var broadcaster = RadioBroadcaster.Shared;
        var plan = RadioLiveHost.SyncPipBoy(this, broadcaster, id => ReferenceEnable.Find(id)?.GlobalPosition, listener);
        if (plan is not null) WorldRadioReceivers.RememberPlan("pipboy", plan);
        SyncWorldReceivers(listener);
    }

    private void SyncWorldReceivers(Vector3 listener)
    {
        if (PlacedRadios.Sync(GetTree(), listener)) return;
        var playing = false;
        foreach (var station in RadioBroadcaster.Shared.Stations)
        {
            var node = ReferenceEnable.Find(station.Transmitter);
            if (node is null || PlacedRadios.Of(node) is not null) continue;
            if (!_stationArrays.TryGetValue(station.Transmitter, out var stations) || !ReferenceEquals(stations[0], station))
                _stationArrays[station.Transmitter] = stations = [station];
            var receiver = WorldRadioReceivers.GetOrAdd(station.Transmitter, stations);
            if (receiver.TunedTransmitter is null) receiver.Tune(station.Transmitter);
            var plan = receiver.IsOn ? RadioLiveHost.SyncWorld(node, station.Transmitter, receiver, listener) : null;
            playing |= plan is not null;
            WorldRadioReceivers.RememberPlan(station.Transmitter, plan);
        }
        if (!playing) RadioLiveHost.StopWorld();
    }

    private void SyncLoop()
    {
        if (_amount <= 0f)
        {
            _shot = null;
            _streamedLoop?.Stop();
            _streamedLoop = null;
            if (_loop is { } quiet && IsInstanceValid(quiet)) quiet.Stop();
            return;
        }
        _shot ??= UnderwaterMuffle.LoopShot();
        if (_shot is not { } shot) return;
        if (_streamedLoop is not null && IsInstanceValid(_streamedLoop))
        {
            _streamedLoop.VolumeDb = shot.VolumeDb + Mathf.LinearToDb(_amount);
            _streamedLoop.PitchScale = shot.Pitch;
            return;
        }
        if (_loop is null || !IsInstanceValid(_loop))
        {
            _streamedLoop = ChunkedStreamPlayer.Play(this, shot.File, loop: true, shot.VolumeDb + Mathf.LinearToDb(_amount), MixBuses.Underwater);
            if (_streamedLoop is not null)
            {
                _streamedLoop.PitchScale = shot.Pitch;
                return;
            }
            if (GameAudio.Load(shot.File, loop: true) is not { } stream) return;
            _loop = new AudioStreamPlayer { Name = "UnderwaterLoop", Stream = stream, Bus = MixBuses.ForClass(AudioSpatialClass.NonDiegeticUnderwater), PitchScale = shot.Pitch };
            AddChild(_loop);
        }
        _loop.VolumeDb = shot.VolumeDb + Mathf.LinearToDb(_amount);
        if (!_loop.Playing) _loop.Play();
    }
}
