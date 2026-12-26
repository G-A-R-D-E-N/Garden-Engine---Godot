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
    private const float BaselineIdleAcousticsStepSeconds = 0.1f;
    private const float AmbientStepSeconds = 1f / 30f;

    private float _acousticsClock = AcousticsStepSeconds;
    private float _ambientRealClock = AmbientStepSeconds;
    private float _ambientScaledClock;
    private ulong _lastAmbientUsec;
    private Vector3 _lastAcousticsPos;
    private bool _hasAcousticsPos;
    private float _waterClock;
    private float _reconcileClock;
    private float _radioClock;
    private long _radioPublished;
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
        SoundMarkerEmitter.SetExternalTicker(true);
    }

    public override void _ExitTree()
    {
        SoundMarkerEmitter.SetExternalTicker(false);
        if (_submerged)
        {
            _submerged = false;
            CategoryVoices.SetSubmerged(false);
        }
        UpdateUnderwaterVisuals(null, false);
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
        float seconds = (float)delta;
        StepAmbient(seconds);
        if (PrewarSanctuary.IsLoadingOverlayVisible) return;
        bool needCamera = AdvanceClocks(seconds, out bool runAcoustics, out bool runWater, out bool runReconcile, out bool runRadio);
        bool needMuffleStep = _submerged ? _amount < 1f : _amount > 0f;
        if (!needCamera && !needMuffleStep) return;

        var camera = needCamera ? ActiveCamera() : null;
        if (runAcoustics)
        {
            var tier = Lighting.LightingQuality.Settings.Tier;
            if (camera is not null
                && (tier == Services.Lighting.LightingTier.Baseline || tier == Services.Lighting.LightingTier.Standard)
                && _hasAcousticsPos
                && !RayTracedAudioEngine.Shared.HasPendingTrace(hasListener: true)
                && _acousticsClock < BaselineIdleAcousticsStepSeconds
                && camera.GlobalPosition.DistanceSquaredTo(_lastAcousticsPos) < 0.04)
            {
                runAcoustics = false;
            }
            if (runAcoustics)
            {
                float acousticsDelta = _acousticsClock;
                _acousticsClock = 0f;
                if (camera is not null)
                {
                    _lastAcousticsPos = camera.GlobalPosition;
                    _hasAcousticsPos = true;
                }
                TickRayTracedAcoustics(camera, acousticsDelta);
            }
        }
        if (runWater || needMuffleStep) StepWaterAndMuffle(camera, seconds, runWater);
        TickSlowSyncs(camera, runReconcile, runRadio);
    }

    private void StepAmbient(float seconds)
    {
        ulong nowUsec = Time.GetTicksUsec();
        if (_lastAmbientUsec != 0 && nowUsec >= _lastAmbientUsec)
            _ambientRealClock += (float)((nowUsec - _lastAmbientUsec) * 1e-6);
        _lastAmbientUsec = nowUsec;
        _ambientScaledClock += seconds;
        if (_ambientRealClock < AmbientStepSeconds) return;
        float ambientDelta = _ambientScaledClock;
        _ambientRealClock %= AmbientStepSeconds;
        _ambientScaledClock = 0f;
        AmbientSoundscape.Shared.Step(this, ambientDelta);
        SoundMarkerEmitter.TickActiveEmitters(ambientDelta);
    }

    private bool AdvanceClocks(float seconds, out bool runAcoustics, out bool runWater, out bool runReconcile, out bool runRadio)
    {
        _acousticsClock += seconds;
        _waterClock += seconds;
        _reconcileClock += seconds;
        _radioClock += seconds;

        var tier = Lighting.LightingQuality.Settings.Tier;
        float acousticsStep = tier == Services.Lighting.LightingTier.Baseline || tier == Services.Lighting.LightingTier.Standard
            ? BaselineAcousticsStepSeconds
            : AcousticsStepSeconds;
        runAcoustics = _acousticsClock >= acousticsStep || RayTracedAudioEngine.Shared.HasUntracedEmitter;
        runWater = _waterClock >= WaterSampleSeconds;
        runReconcile = _reconcileClock >= ReconcileSeconds;
        runRadio = _radioClock >= RadioSyncSeconds || _radioPublished != RadioLiveHost.OnAir.Published;
        return runAcoustics || runWater || runReconcile || runRadio;
    }

    private void TickSlowSyncs(Camera3D? camera, bool runReconcile, bool runRadio)
    {
        if (runReconcile)
        {
            _reconcileClock = 0f;
            if (!CategoryVoices.EffectsPaused) AmbientSoundscape.Shared.Roll();
            if (camera is not null && GetTree() is { } tree) RefLoopAudio.Reconcile(tree, camera.GlobalPosition);
        }
        if (runRadio)
        {
            _radioClock = 0f;
            _radioPublished = RadioLiveHost.OnAir.Published;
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
            bool submerged = camera is not null && GameWater.IsWet(camera.GlobalPosition);
            if (submerged != _submerged)
            {
                _submerged = submerged;
                CategoryVoices.SetSubmerged(submerged);
                UpdateUnderwaterVisuals(camera, submerged);
            }
        }
        float next = SoundOcclusionRules.Step(_amount, SoundOcclusionRules.Target(_submerged), seconds);
        if (next == _amount) return;
        _amount = next;
        UnderwaterMuffle.Apply(_amount);
        SyncLoop();
    }

    private static string? _activeUnderwaterImad;
    private static SoundLoop? _openSoundLoop;

    private static void StopOpenSound()
    {
        _openSoundLoop?.Stop();
        _openSoundLoop = null;
    }

    private static void UpdateUnderwaterVisuals(Camera3D? camera, bool submerged)
    {
        if (!submerged || camera is null)
        {
            if (_activeUnderwaterImad is not null)
            {
                PlayImageSpaceHost.Modifiers.Remove(_activeUnderwaterImad);
                _activeUnderwaterImad = null;
            }
            StopOpenSound();
            OpenCommonwealth.UI.Hud.UnderwaterCameraPost.SetState(OpenCommonwealth.UI.Hud.UnderwaterVisualState.AboveWater);
            return;
        }
        var sample = GameWater.Sample(camera.GlobalPosition);
        float fogAmount = 0.65f;
        float fogNear = 0.5f;
        float fogFar = 18.0f;
        var fogColor = new Color(0.08f, 0.24f, 0.26f, 1f);
        string? imageSpaceKey = null;
        bool imageSpaceIsImad = false;
        string? openSoundKey = null;
        float saturation = 1f, brightness = 1f, contrast = 1f, tintAmount = 0f;
        Color? tintColor = null;
        if (sample.Valid && PlayRecordAccess.HasRecords)
        {
            var waterKey = !string.IsNullOrWhiteSpace(sample.WaterTypeKey)
                ? sample.WaterTypeKey
                : ActorRegistry.Player is { Node: { } playerNode } ? PlayerWaterTracker.Of(playerNode)?.WaterTypeKey : null;
            if (!string.IsNullOrWhiteSpace(waterKey))
            {
                PlayRecordAccess.TryReadActiveRecords(records =>
                {
                    var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
                    imageSpaceKey = OpenCommonwealth.Services.Ui.Records.WaterContactSpell.ReadImageSpace(reader, waterKey);
                    openSoundKey = OpenCommonwealth.Services.Ui.Records.WaterContactSpell.ReadOpenSound(reader, waterKey);
                    if (!string.IsNullOrWhiteSpace(imageSpaceKey))
                    {
                        var sig = reader.Signature(imageSpaceKey);
                        if (string.Equals(sig, "IMAD", StringComparison.OrdinalIgnoreCase))
                        {
                            imageSpaceIsImad = true;
                        }
                        else if (string.Equals(sig, "IMGS", StringComparison.OrdinalIgnoreCase)
                            && OpenCommonwealth.Services.ImageSpaceEyeAdapt.Record(reader, imageSpaceKey) is { } imgs)
                        {
                            var g = imgs.Grade;
                            if (float.IsFinite(g.Saturation)) saturation = g.Saturation;
                            if (float.IsFinite(g.Brightness)) brightness = g.Brightness;
                            if (float.IsFinite(g.Contrast)) contrast = g.Contrast;
                            if (float.IsFinite(g.Tint.Amount)) tintAmount = g.Tint.Amount;
                            if (float.IsFinite(g.Tint.R) && float.IsFinite(g.Tint.G) && float.IsFinite(g.Tint.B))
                                tintColor = new Color(g.Tint.R, g.Tint.G, g.Tint.B, 1f);
                        }
                    }
                    if (OpenCommonwealth.Services.GameLoader.TryParseKey(waterKey, out var fk) && records.Environment.Winner(fk) is { } watrRec)
                    {
                        var visual = records.Environment.Water(watrRec).Visual;
                        if (visual is { } v)
                        {
                            fogAmount = Math.Clamp(v.FogUnderwaterAmount, 0.05f, 1.0f);
                            fogNear = Math.Max(0.1f, v.FogUnderwaterNear * OpenCommonwealth.Services.WorldScale.Fo4ToGodot);
                            fogFar = Math.Max(fogNear + 1.0f, v.FogUnderwaterFar * OpenCommonwealth.Services.WorldScale.Fo4ToGodot);
                            fogColor = new Color(v.FogUnderwaterColor.Red / 255f, v.FogUnderwaterColor.Green / 255f, v.FogUnderwaterColor.Blue / 255f, 1f);
                        }
                    }
                    return true;
                }, out _, _ => { });
            }
        }
        var targetImad = imageSpaceIsImad ? imageSpaceKey : null;
        if (!string.Equals(_activeUnderwaterImad, targetImad, StringComparison.OrdinalIgnoreCase))
        {
            if (_activeUnderwaterImad is not null) PlayImageSpaceHost.Modifiers.Remove(_activeUnderwaterImad);
            _activeUnderwaterImad = targetImad;
            if (_activeUnderwaterImad is not null)
            {
                PlayImageSpaceHost.EnsureResolver();
                PlayImageSpaceHost.Modifiers.Apply(_activeUnderwaterImad);
            }
        }
        StopOpenSound();
        if (!string.IsNullOrWhiteSpace(openSoundKey)
            && PlayRecordAccess.TryParseFormKey(openSoundKey, out var soundFk)
            && PlayRecordAccess.TryReadActiveRecords(r => r.Winner(soundFk), out var soundRec, _ => { })
            && soundRec is { } sndr
            && ActorSounds.RangeOf(sndr) is { } range)
            _openSoundLoop = ActorSounds.PlayRecord(camera, sndr, range);
        OpenCommonwealth.UI.Hud.UnderwaterCameraPost.SetState(new OpenCommonwealth.UI.Hud.UnderwaterVisualState(
            true, fogAmount, fogNear, fogFar, fogColor, imageSpaceKey, saturation, brightness, contrast, tintAmount, tintColor));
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
        RadioLiveHost.BeginWorldSync();
        PlacedRadios.Sync(GetTree(), listener);
        foreach (var station in RadioBroadcaster.Shared.Stations)
        {
            var node = ReferenceEnable.Find(station.Transmitter);
            if (node is null || PlacedRadios.Of(node) is not null) continue;
            if (!_stationArrays.TryGetValue(station.Transmitter, out var stations) || !ReferenceEquals(stations[0], station))
                _stationArrays[station.Transmitter] = stations = [station];
            var receiver = WorldRadioReceivers.GetOrAdd(station.Transmitter, stations);
            if (receiver.TunedTransmitter is null) receiver.Tune(station.Transmitter);
            var plan = receiver.IsOn ? RadioLiveHost.SyncWorld(node, station.Transmitter, receiver, node.GlobalPosition) : null;
            WorldRadioReceivers.RememberPlan(station.Transmitter, plan);
        }
        RadioLiveHost.EndWorldSync();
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
        if (!_loop.Playing && !_loop.StreamPaused) _loop.Play();
    }
}
