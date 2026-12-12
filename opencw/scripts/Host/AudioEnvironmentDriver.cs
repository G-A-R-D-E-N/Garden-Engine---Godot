using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

public partial class AudioEnvironmentDriver : Node
{
    private const float WaterSampleSeconds = 0.2f;
    private const float ReconcileSeconds = 1f;
    private const float RadioSyncSeconds = 0.25f;

    private float _waterClock;
    private float _reconcileClock;
    private float _radioClock;
    private bool _submerged;
    private float _amount;
    private AudioStreamPlayer? _loop;
    private ChunkedStreamPlayer? _streamedLoop;
    private SoundShot? _shot;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        RefLoopAudio.FindReference = ReferenceEnable.Find;
        VoiceOcclusion.SpatialAttacher = static (voice, lift, profile) => SpatialAudioHost.Attach(voice, lift, profile);
    }

    public override void _ExitTree()
    {
        _submerged = false;
        _shot = null;
        if (_amount > 0f)
        {
            _amount = 0f;
            UnderwaterMuffle.Apply(0f);
        }
        if (_loop is { } quiet && IsInstanceValid(quiet)) quiet.Stop();
    }

    public override void _Process(double delta)
    {
        float seconds = (float)delta;
        var rawCamera = GetViewport()?.GetCamera3D();
        var camera = rawCamera is not null && IsInstanceValid(rawCamera) && rawCamera.IsInsideTree() ? rawCamera : null;
        _waterClock += seconds;
        if (_waterClock >= WaterSampleSeconds)
        {
            _waterClock = 0f;
            _submerged = camera is not null && GameWater.IsWet(camera.GlobalPosition);
        }
        float next = SoundOcclusionRules.Step(_amount, SoundOcclusionRules.Target(_submerged), seconds);
        if (next != _amount)
        {
            _amount = next;
            UnderwaterMuffle.Apply(_amount);
            SyncLoop();
        }
        _reconcileClock += seconds;
        if (_reconcileClock >= ReconcileSeconds)
        {
            _reconcileClock = 0f;
            if (camera is not null && GetTree() is { } tree) RefLoopAudio.Reconcile(tree, camera.GlobalPosition);
        }
        _radioClock += seconds;
        if (_radioClock >= RadioSyncSeconds)
        {
            _radioClock = 0f;
            if (camera is not null) SyncRadio(camera.GlobalPosition);
        }
    }

    private void SyncRadio(Vector3 listener)
    {
        var broadcaster = RadioBroadcaster.Shared;
        var plan = RadioLiveHost.SyncPipBoy(this, broadcaster, id => ReferenceEnable.Find(id)?.GlobalPosition, listener, 0);
        if (plan is not null) WorldRadioReceivers.RememberPlan("pipboy", plan);
        SyncWorldReceivers(listener);
    }

    private void SyncWorldReceivers(Vector3 listener)
    {
        foreach (var station in RadioBroadcaster.Shared.Stations)
        {
            var node = ReferenceEnable.Find(station.Transmitter);
            var receiver = WorldRadioReceivers.GetOrAdd(station.Transmitter, [station]);
            if (receiver.TunedTransmitter is null) receiver.Tune(station.Transmitter);
            if (!receiver.IsOn)
            {
                var plan = RadioLiveHost.SyncWorld(null, station.Transmitter, receiver, listener, 0);
                WorldRadioReceivers.RememberPlan(station.Transmitter, plan);
                continue;
            }
            var worldPlan = RadioLiveHost.SyncWorld(node, station.Transmitter, receiver, listener, 0);
            WorldRadioReceivers.RememberPlan(station.Transmitter, worldPlan);
        }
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
            _streamedLoop = ChunkedStreamPlayer.Play(this, shot.File, loop: true, shot.VolumeDb + Mathf.LinearToDb(_amount), MixBuses.Effects);
            if (_streamedLoop is not null)
            {
                _streamedLoop.PitchScale = shot.Pitch;
                return;
            }
            if (GameAudio.Load(shot.File, loop: true) is not { } stream) return;
            _loop = new AudioStreamPlayer { Name = "UnderwaterLoop", Stream = stream, Bus = MixBuses.Of(MixBuses.Effects), PitchScale = shot.Pitch };
            AddChild(_loop);
        }
        _loop.VolumeDb = shot.VolumeDb + Mathf.LinearToDb(_amount);
        if (!_loop.Playing) _loop.Play();
    }
}
