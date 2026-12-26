using System;
using Godot;
using OpenCommonwealth.Session;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct ActorSoundPlayback(
    float VolumeDb = 0f,
    float Pitch = 1f,
    float MaxDistance = ActorSounds.MaxDistance,
    bool SkipIfOutOfRange = true,
    float UnitSize = 10f,
    AudioRayPriority Priority = AudioRayPriority.Tier2Standard,
    bool WhilePaused = false)
{
    public OutputModel? Output { get; init; }
}

public static class ActorSounds
{
    public const int MaxVoices = 32;
    public const float MaxDistance = 40f;

    private static readonly SessionStampedLookup<string, (SoundShotFacts Facts, HearRange? Range)?> ByEditorId = new(StringComparer.OrdinalIgnoreCase);
    private static int _voices;

    public static bool Play(Node3D source, AudioStream stream, float volumeDb = 0f, float pitch = 1f, float maxDistance = MaxDistance) =>
        Spawn(source, new VoiceSpawn(null, stream, volumeDb, pitch, maxDistance)) is not null;

    public static bool Play(Node3D source, AudioStream stream, in ActorSoundPlayback playback) =>
        Spawn(source, new VoiceSpawn(null, stream, playback.VolumeDb, playback.Pitch, playback.MaxDistance, playback.SkipIfOutOfRange, playback.UnitSize, Priority: playback.Priority, WhilePaused: playback.WhilePaused, Output: playback.Output)) is not null;

    public static bool PlayAt(Node3D anchor, Vector3 position, AudioStream stream, float volumeDb = 0f, float pitch = 1f, float maxDistance = MaxDistance) =>
        Spawn(anchor, new VoiceSpawn(position, stream, volumeDb, pitch, maxDistance)) is not null;

    public static bool PlayAt(Node3D anchor, Vector3 position, AudioStream stream, in ActorSoundPlayback playback) =>
        Spawn(anchor, new VoiceSpawn(position, stream, playback.VolumeDb, playback.Pitch, playback.MaxDistance, playback.SkipIfOutOfRange, playback.UnitSize, Priority: playback.Priority, WhilePaused: playback.WhilePaused, Output: playback.Output)) is not null;

    public static SoundLoop? PlayLoop(Node3D source, AudioStream stream, float volumeDb = 0f, float pitch = 1f, float maxDistance = MaxDistance, bool skipIfOutOfRange = true, float unitSize = 10f) =>
        Spawn(source, new VoiceSpawn(null, stream, volumeDb, pitch, maxDistance, skipIfOutOfRange, unitSize)) is { } voice ? new SoundLoop(voice, volumeDb) : null;

    public static SoundLoop? PlayLoop(Node3D source, AudioStream stream, in ActorSoundPlayback playback) =>
        Spawn(source, new VoiceSpawn(null, stream, playback.VolumeDb, playback.Pitch, playback.MaxDistance, playback.SkipIfOutOfRange, playback.UnitSize, Priority: playback.Priority, WhilePaused: playback.WhilePaused, Output: playback.Output)) is { } voice ? new SoundLoop(voice, playback.VolumeDb) : null;



    internal static HearRange? RangeOf(Record sndr) =>
        PlayRecordAccess.TryReadActiveRecords(records => SoundDescriptors.Range(records, sndr), out var range) && (range is { MaxMeters: > 0f } || range is { Output: not null }) ? range : null;

    internal static SoundLoop? PlayRecord(Node3D source, Record sndr, HearRange range, AudioRayPriority priority = AudioRayPriority.Tier2Standard) =>
        PlayRecordAccess.TryReadActiveRecords(records => SoundDescriptors.Read(records, sndr), out var facts) && facts is not null
        && SoundDescriptors.Plan(facts, listenerDistanceMeters: ListenerDistance(source), allowOutOfRangeLoops: true) is { } shot && GameAudio.Load(shot.File, shot.Looping) is { } stream
            ? Spawn(source, new VoiceSpawn(null, stream, shot.VolumeDb, shot.Pitch, EffectiveMaxDistance(range), !shot.Looping,
                HearingDistance.Of(range.FullMeters, range.MaxMeters, range.MaxMeters).UnitMeters, range.Occlusion, priority, Output: range.Output)) is { } voice ? new SoundLoop(voice, shot.VolumeDb) : null
            : null;

    private static double? ListenerDistance(Node3D source) =>
        GodotObject.IsInstanceValid(source) && source.IsInsideTree() && source.GetViewport()?.GetCamera3D() is { } listener
            ? source.GlobalPosition.DistanceTo(listener.GlobalPosition)
            : null;

    private static float EffectiveMaxDistance(HearRange? range) =>
        range is { Output.Fade.IsNone: true } ? 0f : HearingDistance.Of(range?.FullMeters, range?.MaxMeters, MaxDistance).MaxMeters;

    private readonly record struct VoiceSpawn(Vector3? Position, AudioStream Stream, float VolumeDb, float Pitch, float MaxDistance, bool SkipIfOutOfRange = true, float UnitSize = 10f, OcclusionProfile? Profile = null, AudioRayPriority Priority = AudioRayPriority.Tier2Standard, bool WhilePaused = false, OutputModel? Output = null);

    private static AudioStreamPlayer3D? Spawn(Node3D anchor, VoiceSpawn spawn)
    {
        if (!GodotObject.IsInstanceValid(anchor) || !anchor.IsInsideTree() || _voices >= MaxVoices) return null;
        var at = spawn.Position ?? anchor.GlobalPosition;
        if (spawn.SkipIfOutOfRange && anchor.GetViewport()?.GetCamera3D() is { } listener && at.DistanceTo(listener.GlobalPosition) > (spawn.Output?.Fade.Reach ?? spawn.MaxDistance)) return null;
        float safeUnit = spawn.UnitSize > 0f && float.IsFinite(spawn.UnitSize) ? spawn.UnitSize : 10f;
        var voice = new AudioStreamPlayer3D { Stream = spawn.Stream, VolumeDb = spawn.VolumeDb, PitchScale = spawn.Pitch, MaxDistance = spawn.MaxDistance, UnitSize = safeUnit, Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld), TopLevel = spawn.Position is not null, ProcessMode = spawn.WhilePaused ? Node.ProcessModeEnum.Always : Node.ProcessModeEnum.Inherit };
        var counted = true;
        void Release()
        {
            if (!counted) return;
            counted = false;
            _voices--;
        }
        voice.Finished += () =>
        {
            Release();
            voice.QueueFree();
        };
        voice.TreeExited += Release;
        _voices++;
        try { anchor.AddChild(voice); }
        catch { Release(); voice.Free(); throw; }
        if (spawn.Position is { } point) voice.GlobalPosition = point;
        DistanceFadeNode.Apply(voice, spawn.Output);
        voice.Play();
        VoiceOcclusion.Attach(voice, spawn.Position is null ? SoundOcclusionRules.ActorLiftMeters : 0f, spawn.Profile ?? OcclusionProfile.Default, spawn.Priority);
        return voice;
    }

    public static bool PlayEditorId(Node3D source, string editorId) => PlayEditorIdInternal(source, null, editorId);

    public static bool PlayEditorIdAt(Node3D anchor, Vector3 position, string editorId) => PlayEditorIdInternal(anchor, position, editorId);

    private static bool PlayEditorIdInternal(Node3D source, Vector3? position, string editorId)
    {
        if (!GameLoader.HasLoadOrder || KnownOf(editorId) is not { } known
            || SoundDescriptors.Plan(known.Facts, listenerDistanceMeters: ListenerDistance(source)) is not { } shot) return false;
        if (GameAudio.Load(shot.File, false) is not { } stream) return false;
        var (_, unit) = HearingDistance.Of(known.Range?.FullMeters, known.Range?.MaxMeters, MaxDistance);
        float max = EffectiveMaxDistance(known.Range);
        return Spawn(source, new VoiceSpawn(position, stream, shot.VolumeDb, shot.Pitch, max, UnitSize: unit, Profile: known.Range?.Occlusion, Output: known.Range?.Output)) is not null;
    }

    private static (SoundShotFacts Facts, HearRange? Range)? KnownOf(string editorId)
    {
        int sessionId = ByEditorId.EnterSession(GameLoader.SessionId);
        (SoundShotFacts Facts, HearRange? Range)? found = null;
        bool valid = false;
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere && !GameLoader.EnvLifetime.TryEnterReadLock(0)) return null;
        try
        {
            if (GameLoader.ActiveRecords is { } records && LoadSession.IsCurrent(records.Environment))
            {
                if (ByEditorId.TryGet(editorId, out var known)) return known;
                if (AudioRecordRows.DescriptorEditorId(new RadicleRecordReader(records), editorId) is { } descriptorId
                    && Ui.Records.RecordKey.TryParse(descriptorId, out var plugin, out var localId)
                    && records.Winner(new FormKey(plugin, localId)) is { } sndr
                    && SoundDescriptors.Read(records, sndr) is { } facts)
                    found = (facts, SoundDescriptors.Range(records, sndr));
                valid = true;
            }
        }
        catch (ObjectDisposedException e)
        {
            GD.PushWarning($"[Audio] animation sound {editorId}: {e.Message}");
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException)
        {
            GD.PushWarning($"[Audio] animation sound {editorId}: {e.Message}");
            valid = true;
        }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
        ByEditorId.Store(editorId, found, sessionId, GameLoader.SessionId, valid);
        return found;
    }
}

public sealed class SoundLoop(AudioStreamPlayer3D voice, float recordDb) : Papyrus.Natives.IScriptSoundLevel
{
    public bool IsPlaying => GodotObject.IsInstanceValid(voice) && voice.Playing;

    public void OnEnded(Action ended)
    {
        if (GodotObject.IsInstanceValid(voice)) voice.TreeExited += ended;
    }

    public void SetVolume(float volume)
    {
        if (!GodotObject.IsInstanceValid(voice)) return;
        var db = recordDb + Papyrus.Natives.ScriptSoundHandles.GainDb(volume);
        voice.VolumeDb = db;
        RayTracedAudioEngine.Shared.SetBaseVolumeDb(voice, db);
        VoiceOcclusion.SetBaseVolumeDb(voice, db);
    }

    public void Stop()
    {
        if (!GodotObject.IsInstanceValid(voice)) return;
        voice.Stop();
        voice.QueueFree();
    }
}
