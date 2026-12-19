using System;
using Godot;

namespace OpenCommonwealth.Services.Audio;

public static class RadioLiveHost
{
    internal const float AudibleMeters = 200f;
    private static AudioStreamPlayer? _pipBoyTrack;
    private static (string Transmitter, int Index) _pipBoyHeard;
    private static (string Transmitter, int Index) _worldHeard;
    private static AudioStreamPlayer? _pipBoyStatic;
    private static AudioStreamPlayer3D? _worldPlayer;
    private static AudioStreamPlayer3D? _worldStatic;
    private static AudioStreamWav? _staticStream;
    private static string? _pipBoySoundId;
    private static string? _worldSoundId;
    private static string? _worldRefKey;

    public static RadioPlayback? SyncPipBoy(Node owner, RadioBroadcaster broadcaster, Func<string, Vector3?> transmitterPosition, Vector3 listener)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(broadcaster);
        ArgumentNullException.ThrowIfNull(transmitterPosition);
        if (broadcaster.Tuned is not { } tuned) { StopPipBoy(clear: true); return null; }
        if (broadcaster.StationOf(tuned) is not { } station) { StopPipBoy(clear: true); return null; }
        double? distance = transmitterPosition(station.Transmitter) is { } position
            ? listener.DistanceTo(position) * (double)WorldScale.UnitsPerMeter
            : null;
        var plan = RadioPlaybackPlanner.PlanPipBoy(station, distance, broadcaster.Muted, RadioRotation.Shared.IndexOf(station.Transmitter));
        ApplyPipBoy(owner, plan);
        return plan;
    }

    public static RadioPlayback? SyncWorld(Node3D? receiverNode, string refKey, WorldRadioReceiver receiver, Vector3? transmitter, double volume = 1.0)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (receiverNode is null || !GodotObject.IsInstanceValid(receiverNode) || string.IsNullOrWhiteSpace(refKey))
        {
            StopWorld(refKey);
            return null;
        }
        double? distance = transmitter is { } position
            ? receiverNode.GlobalPosition.DistanceTo(position) * (double)WorldScale.UnitsPerMeter
            : null;
        var plan = receiver.Plan(distance, RadioRotation.Shared.IndexOf(receiver.TunedTransmitter));
        if (plan is not null) plan = plan with { BroadcastGain = plan.BroadcastGain * volume, StaticGain = plan.StaticGain * volume };
        ApplyWorld(receiverNode, refKey, plan, receiver);
        return plan;
    }

    public static bool ToggleWorldReceiver(Node3D? receiverNode, string refKey, WorldRadioReceiver receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (receiverNode is null || !GodotObject.IsInstanceValid(receiverNode)) return false;
        receiver.Toggle();
        if (!receiver.IsOn) StopWorld(refKey);
        return receiver.IsOn;
    }

    public static void StopPipBoy(bool clear = true)
    {
        StopPlayer(_pipBoyTrack);
        StopPlayer(_pipBoyStatic);
        _pipBoyTrack = null;
        _pipBoyStatic = null;
        if (clear) _pipBoySoundId = null;
    }

    public static void StopWorld()
    {
        StopPlayer3D(_worldPlayer);
        StopPlayer3D(_worldStatic);
        _worldPlayer = null;
        _worldStatic = null;
        _worldSoundId = null;
        _worldRefKey = null;
    }

    private static void StopWorld(string refKey)
    {
        if (string.Equals(_worldRefKey, refKey, StringComparison.Ordinal)) StopWorld();
    }

    public static bool ShouldLoadNextSound(string? plannedSoundId, string? activeSoundId) =>
        !string.IsNullOrWhiteSpace(plannedSoundId) && !string.Equals(plannedSoundId, activeSoundId, StringComparison.Ordinal);

    private static void ApplyPipBoy(Node owner, RadioPlayback? plan)
    {
        if (plan is null || plan.BroadcastGain <= 0 && plan.StaticGain <= 0) { StopPipBoy(); return; }
        if (plan.Track is not null && string.IsNullOrWhiteSpace(plan.SoundId)) RadioRotation.Shared.Skip(plan.Transmitter);
        else if (ShouldLoadNextSound(plan.SoundId, (plan.Transmitter, RadioRotation.Shared.IndexOf(plan.Transmitter)) == _pipBoyHeard ? _pipBoySoundId : null))
        {
            if (LoadSound(plan.SoundId) is { } stream)
            {
                _pipBoySoundId = plan.SoundId;
                _pipBoyHeard = (plan.Transmitter, RadioRotation.Shared.IndexOf(plan.Transmitter));
                if (_pipBoyTrack is null)
                {
                    _pipBoyTrack = MakePipBoyPlayer(owner, "RadioPipBoyTrack");
                    _pipBoyTrack.Finished += PipBoyTrackFinished;
                }
                PlayOn(_pipBoyTrack, stream, plan.BroadcastGain);
            }
            else RadioRotation.Shared.Skip(plan.Transmitter);
        }
        else if (_pipBoyTrack is not null) _pipBoyTrack.VolumeDb = RadioPlaybackPlanner.GainDb(plan.BroadcastGain);
        ApplyPipBoyStatic(owner, plan);
    }

    private static void PipBoyTrackFinished()
    {
        RadioRotation.Shared.Finished(_pipBoyHeard.Transmitter, _pipBoyHeard.Index);
        _pipBoySoundId = null;
    }

    private static void WorldTrackFinished()
    {
        RadioRotation.Shared.Finished(_worldHeard.Transmitter, _worldHeard.Index);
        _worldSoundId = null;
    }

    private static void ApplyPipBoyStatic(Node owner, RadioPlayback plan)
    {
        if (plan.StaticGain <= 0)
        {
            if (_pipBoyStatic is not null) _pipBoyStatic.VolumeDb = RadioPlaybackPlanner.SilentDb;
            return;
        }
        _pipBoyStatic ??= MakePipBoyPlayer(owner, "RadioPipBoyStatic");
        if (!_pipBoyStatic.Playing) { _pipBoyStatic.Stream = StaticStream(); _pipBoyStatic.Play(); }
        _pipBoyStatic.VolumeDb = RadioPlaybackPlanner.GainDb(plan.StaticGain);
    }

    private static void ApplyWorld(Node3D receiverNode, string refKey, RadioPlayback? plan, WorldRadioReceiver receiver)
    {
        if (plan is null || !receiver.IsOn || plan.BroadcastGain <= 0 && plan.StaticGain <= 0) { StopWorld(refKey); return; }
        if (_worldRefKey != refKey || _worldPlayer is not null && !GodotObject.IsInstanceValid(_worldPlayer)) StopWorld();
        _worldRefKey = refKey;
        if (plan.Track is not null && string.IsNullOrWhiteSpace(plan.SoundId)) RadioRotation.Shared.Skip(plan.Transmitter);
        else if (ShouldLoadNextSound(plan.SoundId, (plan.Transmitter, RadioRotation.Shared.IndexOf(plan.Transmitter)) == _worldHeard ? _worldSoundId : null))
        {
            if (LoadSound(plan.SoundId) is { } stream)
            {
                _worldSoundId = plan.SoundId;
                _worldHeard = (plan.Transmitter, RadioRotation.Shared.IndexOf(plan.Transmitter));
                (_worldPlayer, _worldStatic) = EnsureWorldPlayers(receiverNode);
                PlayOn3D(_worldPlayer, stream, plan);
            }
            else RadioRotation.Shared.Skip(plan.Transmitter);
        }
        else if (_worldPlayer is not null)
        {
            float vol = RadioPlaybackPlanner.GainDb(plan.BroadcastGain);
            _worldPlayer.VolumeDb = vol;
            RayTracedAudioEngine.Shared.SetBaseVolumeDb(_worldPlayer, vol);
        }
        ApplyWorldStatic(receiverNode, plan);
    }

    private static (AudioStreamPlayer3D Player, AudioStreamPlayer3D Static) EnsureWorldPlayers(Node3D parent)
    {
        if (_worldPlayer is null || !GodotObject.IsInstanceValid(_worldPlayer))
        {
            _worldPlayer = new AudioStreamPlayer3D
            {
                Name = "RadioWorld",
                Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld),
                MaxDistance = AudibleMeters,
                UnitSize = 10f,
            };
            _worldPlayer.Finished += WorldTrackFinished;
            parent.AddChild(_worldPlayer);
            VoiceOcclusion.Attach(_worldPlayer, 0f, OcclusionProfile.Default, AudioRayPriority.Tier2Standard);
        }
        return (_worldPlayer, _worldStatic ??= MakeStatic3D(parent));
    }

    private static AudioStreamPlayer3D MakeStatic3D(Node3D parent)
    {
        var player = new AudioStreamPlayer3D
        {
            Name = "RadioWorldStatic",
            Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld),
            MaxDistance = AudibleMeters,
            UnitSize = 10f,
        };
        parent.AddChild(player);
        VoiceOcclusion.Attach(player, 0f, OcclusionProfile.Default, AudioRayPriority.Tier2Standard);
        return player;
    }

    private static void ApplyWorldStatic(Node3D parent, RadioPlayback plan)
    {
        if (plan.StaticGain <= 0)
        {
            if (_worldStatic is not null)
            {
                _worldStatic.VolumeDb = RadioPlaybackPlanner.SilentDb;
                RayTracedAudioEngine.Shared.SetBaseVolumeDb(_worldStatic, RadioPlaybackPlanner.SilentDb);
            }
            return;
        }
        _worldStatic ??= MakeStatic3D(parent);
        if (!_worldStatic.Playing) { _worldStatic.Stream = StaticStream(); _worldStatic.Play(); }
        float vol = RadioPlaybackPlanner.GainDb(plan.StaticGain);
        _worldStatic.VolumeDb = vol;
        RayTracedAudioEngine.Shared.SetBaseVolumeDb(_worldStatic, vol);
    }

    private static AudioStreamPlayer MakePipBoyPlayer(Node owner, string name)
    {
        var player = new AudioStreamPlayer { Name = name, Bus = MixBuses.ForClass(AudioSpatialClass.NonDiegeticPipBoy), VolumeDb = RadioPlaybackPlanner.SilentDb };
        owner.AddChild(player);
        return player;
    }

    private static void PlayOn(AudioStreamPlayer? player, AudioStream stream, double gain)
    {
        if (player is null) return;
        player.Bus = MixBuses.ForClass(AudioSpatialClass.NonDiegeticPipBoy);
        player.Stream = stream;
        player.VolumeDb = RadioPlaybackPlanner.GainDb(gain);
        player.Play();
    }

    private static void PlayOn3D(AudioStreamPlayer3D player, AudioStream stream, RadioPlayback plan)
    {
        player.Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld, isVoice: plan.Track?.IsDjCommentary == true);
        player.Stream = stream;
        float vol = RadioPlaybackPlanner.GainDb(plan.BroadcastGain);
        player.VolumeDb = vol;
        RayTracedAudioEngine.Shared.SetBaseVolumeDb(player, vol);
        player.MaxDistance = AudibleMeters;
        player.UnitSize = 10f;
        player.Play();
        VoiceOcclusion.Attach(player, 0f, OcclusionProfile.Default, AudioRayPriority.Tier2Standard);
    }

    private static AudioStreamWav StaticStream()
    {
        if (_staticStream is not null) return _staticStream;
        var pcm = new byte[22050 * 2];
        var rng = new Random(1234567);
        for (int i = 0; i < pcm.Length; i += 2)
        {
            short sample = (short)rng.Next(short.MinValue, short.MaxValue);
            pcm[i] = (byte)(sample & 0xFF);
            pcm[i + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return _staticStream = new AudioStreamWav
        {
            Data = pcm,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = 22050,
            Stereo = false,
            LoopMode = AudioStreamWav.LoopModeEnum.Forward,
            LoopBegin = 0,
            LoopEnd = pcm.Length / 2,
        };
    }

    private static void StopPlayer(AudioStreamPlayer? player)
    {
        if (player is null || !GodotObject.IsInstanceValid(player)) return;
        player.Stop();
        player.Stream = null;
        player.QueueFree();
    }

    private static void StopPlayer3D(AudioStreamPlayer3D? player)
    {
        if (player is null || !GodotObject.IsInstanceValid(player)) return;
        RayTracedAudioEngine.Shared.Unregister(player.GetInstanceId());
        player.Stop();
        player.Stream = null;
        player.QueueFree();
    }

    private static AudioStreamWav? LoadSound(string? soundId)
    {
        if (string.IsNullOrWhiteSpace(soundId)) return null;
        SoundShotFacts? facts = null;
        if (!PlayRecordAccess.TryReadActiveRecords(records =>
        {
            if (!GameLoader.TryParseKey(soundId, out var key) || records.Winner(key) is not { } record) return (SoundShotFacts?)null;
            return SoundDescriptors.ReadSound(records, record);
        }, out facts)) return null;
        if (facts is null) return null;
        return SoundDescriptors.Plan(facts) is { } shot ? GameAudio.Load(shot.File, shot.Looping) : null;
    }
}
