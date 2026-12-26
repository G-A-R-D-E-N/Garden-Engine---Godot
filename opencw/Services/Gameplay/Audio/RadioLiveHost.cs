using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth.Services.Audio;

internal sealed record RadioSound(AudioStream Stream, float VolumeDb = 0f, float Pitch = 1f);

public static class RadioLiveHost
{
    internal const float AudibleMeters = 200f;

    private sealed class WorldVoice
    {
        public AudioStreamPlayer3D? Broadcast;
        public AudioStreamPlayer3D? Static;
        public RadioNow<RadioSound>? Playing;
    }

    internal static RadioTimeline<RadioSound> OnAir { get; } = new();

    private static AudioStreamPlayer? _pipBoyTrack;
    private static RadioNow<RadioSound>? _pipBoyPlaying;
    private static AudioStreamPlayer? _pipBoyStatic;
    private static AudioStreamWav? _staticStream;
    private static readonly Dictionary<string, WorldVoice> World = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (long Serial, int TrackIndex)> StationTracks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Synced = new(StringComparer.Ordinal);
    private static readonly List<string> Stale = new();

    internal static bool IsWorldAudible(string refKey) =>
        !string.IsNullOrEmpty(refKey) && World.ContainsKey(refKey);

    public static int CurrentTrackIndex(RadioStationFacts station)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (station.Tracks is not { Count: > 0 } tracks) return 0;
        var now = OnAir.Current(station.Quest);
        if (now is null)
            return StationTracks.TryGetValue(station.Quest, out var last) ? ((last.TrackIndex % tracks.Count) + tracks.Count) % tracks.Count : 0;
        if (StationTracks.TryGetValue(station.Quest, out var current))
        {
            if (current.Serial == now.Serial)
                return ((current.TrackIndex % tracks.Count) + tracks.Count) % tracks.Count;
            int next = (current.TrackIndex + 1) % tracks.Count;
            StationTracks[station.Quest] = (now.Serial, next);
            return next;
        }
        StationTracks[station.Quest] = (now.Serial, 0);
        return 0;
    }

    public static void ResetTrackIndices() => StationTracks.Clear();

    public static RadioPlayback? SyncPipBoy(Node owner, RadioBroadcaster broadcaster, Func<string, Vector3?> transmitterPosition, Vector3 listener)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(broadcaster);
        ArgumentNullException.ThrowIfNull(transmitterPosition);
        if (broadcaster.Tuned is not { } tuned) { StopPipBoy(); return null; }
        if (broadcaster.StationOf(tuned) is not { } station) { StopPipBoy(); return null; }
        double? distance = transmitterPosition(station.Transmitter) is { } position
            ? listener.DistanceTo(position) * (double)WorldScale.UnitsPerMeter
            : null;
        double strength = station.Repeaters is { Count: > 0 }
            ? RadioSignal.BestStrength(station, listener.X * (double)WorldScale.UnitsPerMeter, -listener.Z * (double)WorldScale.UnitsPerMeter, distance)
            : (distance is { } d ? RadioSignal.Strength(station, d) : 1.0);
        var plan = RadioPlaybackPlanner.Plan(station, strength, broadcaster.Muted, CurrentTrackIndex(station));
        ApplyPipBoy(owner, station.Quest, plan);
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
        int trackIndex = receiver.TunedStation is { } station ? CurrentTrackIndex(station) : 0;
        var plan = receiver.TunedStation is { Repeaters.Count: > 0 } tunedStation
            ? receiver.PlanEffective(RadioSignal.BestStrength(tunedStation, receiverNode.GlobalPosition.X * (double)WorldScale.UnitsPerMeter, -receiverNode.GlobalPosition.Z * (double)WorldScale.UnitsPerMeter, distance), trackIndex)
            : receiver.Plan(distance, trackIndex);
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

    internal static void SetPaused(string station, string owner, bool paused)
    {
        if (!OnAir.SetPaused(station, owner, paused)) return;
        if (_pipBoyPlaying?.From(station, owner) == true && GodotObject.IsInstanceValid(_pipBoyTrack))
            _pipBoyTrack!.StreamPaused = paused;
        foreach (var voice in World.Values)
            if (voice.Playing?.From(station, owner) == true && GodotObject.IsInstanceValid(voice.Broadcast))
                voice.Broadcast!.StreamPaused = paused;
    }

    internal static void Cut(string station, string owner)
    {
        OnAir.Stop(station, owner);
        if (_pipBoyPlaying?.From(station, owner) == true && GodotObject.IsInstanceValid(_pipBoyTrack)) _pipBoyTrack!.Stop();
        foreach (var voice in World.Values)
            if (voice.Playing?.From(station, owner) == true && GodotObject.IsInstanceValid(voice.Broadcast)) voice.Broadcast!.Stop();
    }

    public static void StopPipBoy()
    {
        StopPlayer(_pipBoyTrack);
        StopPlayer(_pipBoyStatic);
        _pipBoyTrack = null;
        _pipBoyStatic = null;
        _pipBoyPlaying = null;
    }

    internal static void BeginWorldSync() => Synced.Clear();

    internal static void EndWorldSync()
    {
        Stale.Clear();
        foreach (var refKey in World.Keys)
            if (!Synced.Contains(refKey)) Stale.Add(refKey);
        foreach (var refKey in Stale) StopWorld(refKey);
        Stale.Clear();
    }

    public static void StopWorld()
    {
        Synced.Clear();
        EndWorldSync();
    }

    private static void StopWorld(string refKey)
    {
        if (string.IsNullOrEmpty(refKey) || !World.Remove(refKey, out var voice)) return;
        StopPlayer3D(voice.Broadcast);
        StopPlayer3D(voice.Static);
    }

    private static void ApplyPipBoy(Node owner, string quest, RadioPlayback? plan)
    {
        if (plan is null || plan.BroadcastGain <= 0 && plan.StaticGain <= 0) { StopPipBoy(); return; }
        if (OnAir.Current(quest) is not { } now)
        {
            _pipBoyTrack?.Stop();
            _pipBoyPlaying = null;
        }
        else
        {
            if (_pipBoyTrack is null || !GodotObject.IsInstanceValid(_pipBoyTrack))
            {
                _pipBoyTrack = MakePipBoyPlayer(owner, "RadioPipBoyTrack");
                _pipBoyPlaying = null;
            }
            _pipBoyTrack.VolumeDb = RadioPlaybackPlanner.GainDb(plan.BroadcastGain) + now.Clip.VolumeDb;
            if (_pipBoyPlaying?.Serial != now.Serial)
            {
                _pipBoyPlaying = now;
                _pipBoyTrack.Stream = now.Clip.Stream;
                _pipBoyTrack.PitchScale = now.Clip.Pitch;
                _pipBoyTrack.Play((float)(now.Offset * now.Clip.Pitch));
            }
            _pipBoyTrack.StreamPaused = now.Paused;
        }
        ApplyPipBoyStatic(owner, plan);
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
        if (!World.TryGetValue(refKey, out var voice)) World[refKey] = voice = new WorldVoice();
        Synced.Add(refKey);
        ApplyWorldBroadcast(receiverNode, voice, plan, OnAir.Current(receiver.TunedStation?.Quest));
        ApplyWorldStatic(receiverNode, voice, plan);
    }

    private static void ApplyWorldBroadcast(Node3D parent, WorldVoice voice, RadioPlayback plan, RadioNow<RadioSound>? now)
    {
        if (voice.Broadcast is not null && !GodotObject.IsInstanceValid(voice.Broadcast)) voice.Broadcast = null;
        if (now is null)
        {
            voice.Broadcast?.Stop();
            voice.Playing = null;
            return;
        }
        if (voice.Broadcast is null)
        {
            voice.Broadcast = MakeWorldPlayer(parent, "RadioWorld");
            voice.Playing = null;
        }
        var player = voice.Broadcast;
        float volume = RadioPlaybackPlanner.GainDb(plan.BroadcastGain) + now.Clip.VolumeDb;
        player.VolumeDb = volume;
        RayTracedAudioEngine.Shared.SetBaseVolumeDb(player, volume);
        if (voice.Playing?.Serial == now.Serial)
        {
            player.StreamPaused = now.Paused;
            return;
        }
        voice.Playing = now;
        player.Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld, isVoice: now.IsVoice);
        player.Stream = now.Clip.Stream;
        player.PitchScale = now.Clip.Pitch;
        player.Play((float)(now.Offset * now.Clip.Pitch));
        player.StreamPaused = now.Paused;
        VoiceOcclusion.Attach(player, 0f, OcclusionProfile.Default, AudioRayPriority.Tier2Standard);
    }

    private static AudioStreamPlayer3D MakeWorldPlayer(Node3D parent, string name)
    {
        var player = new AudioStreamPlayer3D
        {
            Name = name,
            Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld),
            MaxDistance = AudibleMeters,
            UnitSize = 10f,
        };
        parent.AddChild(player);
        VoiceOcclusion.Attach(player, 0f, OcclusionProfile.Default, AudioRayPriority.Tier2Standard);
        return player;
    }

    private static void ApplyWorldStatic(Node3D parent, WorldVoice voice, RadioPlayback plan)
    {
        if (voice.Static is not null && !GodotObject.IsInstanceValid(voice.Static)) voice.Static = null;
        if (plan.StaticGain <= 0)
        {
            if (voice.Static is not null)
            {
                voice.Static.VolumeDb = RadioPlaybackPlanner.SilentDb;
                RayTracedAudioEngine.Shared.SetBaseVolumeDb(voice.Static, RadioPlaybackPlanner.SilentDb);
            }
            return;
        }
        voice.Static ??= MakeWorldPlayer(parent, "RadioWorldStatic");
        if (!voice.Static.Playing) { voice.Static.Stream = StaticStream(); voice.Static.Play(); }
        float volume = RadioPlaybackPlanner.GainDb(plan.StaticGain);
        voice.Static.VolumeDb = volume;
        RayTracedAudioEngine.Shared.SetBaseVolumeDb(voice.Static, volume);
    }

    private static AudioStreamPlayer MakePipBoyPlayer(Node owner, string name)
    {
        var player = new AudioStreamPlayer { Name = name, Bus = MixBuses.ForClass(AudioSpatialClass.NonDiegeticPipBoy), VolumeDb = RadioPlaybackPlanner.SilentDb };
        owner.AddChild(player);
        return player;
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

    internal static RadioSound? LoadSound(string? soundId)
    {
        if (string.IsNullOrWhiteSpace(soundId)) return null;
        SoundShotFacts? facts = null;
        if (!PlayRecordAccess.TryReadActiveRecords(records =>
        {
            if (!GameLoader.TryParseKey(soundId, out var key) || records.Winner(key) is not { } record) return (SoundShotFacts?)null;
            return SoundDescriptors.ReadSound(records, record);
        }, out facts)) return null;
        if (facts is null) return null;
        return SoundDescriptors.Plan(facts) is { } shot && GameAudio.Load(shot.File, loop: false) is { } stream
            ? new RadioSound(stream, shot.VolumeDb, shot.Pitch)
            : null;
    }
}
