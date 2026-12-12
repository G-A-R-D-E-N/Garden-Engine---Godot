using System;
using Godot;

namespace OpenCommonwealth.Services.Audio;

public static class RadioLiveHost
{
    private static AudioStreamPlayer? _pipBoyVoice;
    private static AudioStreamPlayer? _pipBoyMusic;
    private static AudioStreamPlayer? _pipBoyStatic;
    private static AudioStreamPlayer3D? _worldPlayer;
    private static AudioStreamPlayer3D? _worldStatic;
    private static AudioStreamWav? _staticStream;
    private static string? _pipBoySoundId;
    private static string? _worldSoundId;
    private static string? _worldRefKey;

    public static RadioPlayback? SyncPipBoy(Node owner, RadioBroadcaster broadcaster, Func<string, Vector3?> transmitterPosition, Vector3 listener, int trackIndex)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(broadcaster);
        ArgumentNullException.ThrowIfNull(transmitterPosition);
        if (broadcaster.Tuned is not { } tuned) { StopPipBoy(clear: true); return null; }
        if (broadcaster.StationOf(tuned) is not { } station) { StopPipBoy(clear: true); return null; }
        double? distance = transmitterPosition(station.Transmitter) is { } position
            ? listener.DistanceTo(position) * (double)WorldScale.UnitsPerMeter
            : null;
        var plan = RadioPlaybackPlanner.PlanPipBoy(station, distance, broadcaster.Muted, trackIndex);
        ApplyPipBoy(owner, plan);
        return plan;
    }

    public static RadioPlayback? SyncWorld(Node3D? receiverNode, string refKey, WorldRadioReceiver receiver, Vector3 listener, int trackIndex)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (receiverNode is null || !GodotObject.IsInstanceValid(receiverNode) || string.IsNullOrWhiteSpace(refKey))
        {
            StopWorld();
            return null;
        }
        double distance = listener.DistanceTo(receiverNode.GlobalPosition) * (double)WorldScale.UnitsPerMeter;
        var plan = receiver.Plan(distance, trackIndex);
        ApplyWorld(receiverNode, refKey, plan, receiver);
        return plan;
    }

    public static bool ToggleWorldReceiver(Node3D? receiverNode, string refKey, WorldRadioReceiver receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (receiverNode is null || !GodotObject.IsInstanceValid(receiverNode)) return false;
        receiver.Toggle();
        _worldRefKey = refKey;
        if (!receiver.IsOn) StopWorld();
        return receiver.IsOn;
    }

    public static void StopPipBoy(bool clear = true)
    {
        StopPlayer(_pipBoyVoice);
        StopPlayer(_pipBoyMusic);
        StopPlayer(_pipBoyStatic);
        _pipBoyVoice = null;
        _pipBoyMusic = null;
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

    private static void ApplyPipBoy(Node owner, RadioPlayback? plan)
    {
        if (plan is null || plan.BroadcastGain <= 0 && plan.StaticGain <= 0) { StopPipBoy(); return; }
        var stream = LoadSound(plan.SoundId);
        if (stream is not null && plan.SoundId is { } soundId && soundId != _pipBoySoundId)
        {
            _pipBoySoundId = soundId;
            EnsurePipBoyPlayers(owner);
            var player = plan.Track?.IsDjCommentary == true ? (_pipBoyVoice ??= MakePlayer(owner, MixBuses.Voice, "RadioPipBoyVoice")) : (_pipBoyMusic ??= MakePlayer(owner, MixBuses.Music, "RadioPipBoyMusic"));
            PlayOn(player, stream, plan.Track?.IsDjCommentary == true, plan.BroadcastGain);
        }
        else if (_pipBoyVoice is not null) _pipBoyVoice.VolumeDb = RadioPlaybackPlanner.GainDb(plan.BroadcastGain);
        else if (_pipBoyMusic is not null) _pipBoyMusic.VolumeDb = RadioPlaybackPlanner.GainDb(plan.BroadcastGain);
        ApplyPipBoyStatic(owner, plan);
    }

    private static void EnsurePipBoyPlayers(Node owner)
    {
        _pipBoyVoice ??= MakePlayer(owner, MixBuses.Voice, "RadioPipBoyVoice");
        _pipBoyMusic ??= MakePlayer(owner, MixBuses.Music, "RadioPipBoyMusic");
    }

    private static void ApplyPipBoyStatic(Node owner, RadioPlayback plan)
    {
        if (plan.StaticGain <= 0)
        {
            if (_pipBoyStatic is not null) _pipBoyStatic.VolumeDb = RadioPlaybackPlanner.SilentDb;
            return;
        }
        _pipBoyStatic ??= MakePlayer(owner, MixBuses.Effects, "RadioPipBoyStatic");
        if (!_pipBoyStatic.Playing) { _pipBoyStatic.Stream = StaticStream(); _pipBoyStatic.Play(); }
        _pipBoyStatic.VolumeDb = RadioPlaybackPlanner.GainDb(plan.StaticGain);
    }

    private static void ApplyWorld(Node3D receiverNode, string refKey, RadioPlayback? plan, WorldRadioReceiver receiver)
    {
        _worldRefKey = refKey;
        if (plan is null || !receiver.IsOn || plan.BroadcastGain <= 0 && plan.StaticGain <= 0) { StopWorld(); return; }
        var stream = LoadSound(plan.SoundId);
        if (stream is not null && plan.SoundId is { } soundId && soundId != _worldSoundId)
        {
            _worldSoundId = soundId;
            (_worldPlayer, _worldStatic) = EnsureWorldPlayers(receiverNode);
            PlayOn3D(_worldPlayer, stream, plan);
        }
        else if (_worldPlayer is not null)
        {
            _worldPlayer.VolumeDb = RadioPlaybackPlanner.GainDb(plan.BroadcastGain);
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
                Bus = MixBuses.Of(MixBuses.Music),
                MaxDistance = 200f,
                UnitSize = 10f,
            };
            parent.AddChild(_worldPlayer);
        }
        return (_worldPlayer, _worldStatic ??= MakeStatic3D(parent));
    }

    private static AudioStreamPlayer3D MakeStatic3D(Node3D parent)
    {
        var player = new AudioStreamPlayer3D
        {
            Name = "RadioWorldStatic",
            Bus = MixBuses.Of(MixBuses.Effects),
            MaxDistance = 200f,
            UnitSize = 10f,
        };
        parent.AddChild(player);
        return player;
    }

    private static void ApplyWorldStatic(Node3D parent, RadioPlayback plan)
    {
        if (plan.StaticGain <= 0)
        {
            if (_worldStatic is not null) _worldStatic.VolumeDb = RadioPlaybackPlanner.SilentDb;
            return;
        }
        _worldStatic ??= MakeStatic3D(parent);
        if (!_worldStatic.Playing) { _worldStatic.Stream = StaticStream(); _worldStatic.Play(); }
        _worldStatic.VolumeDb = RadioPlaybackPlanner.GainDb(plan.StaticGain);
    }

    private static AudioStreamPlayer MakePlayer(Node owner, string bus, string name)
    {
        var player = new AudioStreamPlayer { Name = name, Bus = MixBuses.Of(bus), VolumeDb = RadioPlaybackPlanner.SilentDb };
        owner.AddChild(player);
        return player;
    }

    private static void PlayOn(AudioStreamPlayer? player, AudioStream stream, bool isDj, double gain)
    {
        if (player is null) return;
        player.Bus = MixBuses.Of(isDj ? MixBuses.Voice : MixBuses.Music);
        player.Stream = stream;
        player.VolumeDb = RadioPlaybackPlanner.GainDb(gain);
        player.Play();
    }

    private static void PlayOn3D(AudioStreamPlayer3D player, AudioStream stream, RadioPlayback plan)
    {
        player.Bus = MixBuses.Of(plan.Track?.IsDjCommentary == true ? MixBuses.Voice : MixBuses.Music);
        player.Stream = stream;
        player.VolumeDb = RadioPlaybackPlanner.GainDb(plan.BroadcastGain);
        player.MaxDistance = 200f;
        player.UnitSize = 10f;
        player.Play();
        VoiceOcclusion.Attach(player);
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
    }

    private static void StopPlayer3D(AudioStreamPlayer3D? player)
    {
        if (player is null || !GodotObject.IsInstanceValid(player)) return;
        player.Stop();
        player.Stream = null;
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
