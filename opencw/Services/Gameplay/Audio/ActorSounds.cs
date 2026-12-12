using System;
using Godot;
using OpenCommonwealth.Session;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.Services.Audio;

public static class ActorSounds
{
    public const int MaxVoices = 32;
    public const float MaxDistance = 40f;

    private static readonly SessionStampedLookup<string, (SoundShotFacts Facts, HearRange? Range)?> ByEditorId = new(StringComparer.OrdinalIgnoreCase);
    private static int _voices;

    public static bool Play(Node3D source, AudioStream stream, float volumeDb = 0f, float pitch = 1f, float maxDistance = MaxDistance) =>
        Spawn(source, new VoiceSpawn(null, stream, volumeDb, pitch, maxDistance)) is not null;

    public static bool PlayAt(Node3D anchor, Vector3 position, AudioStream stream, float volumeDb = 0f, float pitch = 1f, float maxDistance = MaxDistance) =>
        Spawn(anchor, new VoiceSpawn(position, stream, volumeDb, pitch, maxDistance)) is not null;

    public static SoundLoop? PlayLoop(Node3D source, AudioStream stream, float volumeDb = 0f, float pitch = 1f, float maxDistance = MaxDistance, bool skipIfOutOfRange = true, float unitSize = 10f) =>
        Spawn(source, new VoiceSpawn(null, stream, volumeDb, pitch, maxDistance, skipIfOutOfRange, unitSize)) is { } voice ? new SoundLoop(voice) : null;



    internal static HearRange? RangeOf(Record sndr) =>
        PlayRecordAccess.TryReadActiveRecords(records => SoundDescriptors.Range(records, sndr), out var range) ? range : null;

    internal static SoundLoop? PlayRecord(Node3D source, Record sndr, HearRange range) =>
        PlayRecordAccess.TryReadActiveRecords(records => SoundDescriptors.Read(records, sndr), out var facts) && facts is not null
        && SoundDescriptors.Plan(facts) is { } shot && GameAudio.Load(shot.File, shot.Looping) is { } stream
            ? Spawn(source, new VoiceSpawn(null, stream, shot.VolumeDb, shot.Pitch, range.MaxMeters, !shot.Looping,
                range.FullMeters > 0 ? range.FullMeters : 10f, range.Occlusion)) is { } voice ? new SoundLoop(voice) : null
            : null;

    private readonly record struct VoiceSpawn(Vector3? Position, AudioStream Stream, float VolumeDb, float Pitch, float MaxDistance, bool SkipIfOutOfRange = true, float UnitSize = 10f, OcclusionProfile? Profile = null);

    private static AudioStreamPlayer3D? Spawn(Node3D anchor, VoiceSpawn spawn)
    {
        if (!GodotObject.IsInstanceValid(anchor) || !anchor.IsInsideTree() || _voices >= MaxVoices) return null;
        var at = spawn.Position ?? anchor.GlobalPosition;
        if (spawn.SkipIfOutOfRange && anchor.GetViewport()?.GetCamera3D() is { } listener && at.DistanceTo(listener.GlobalPosition) > spawn.MaxDistance) return null;
        float safeUnit = spawn.UnitSize > 0f && float.IsFinite(spawn.UnitSize) ? spawn.UnitSize : 10f;
        var voice = new AudioStreamPlayer3D { Stream = spawn.Stream, VolumeDb = spawn.VolumeDb, PitchScale = spawn.Pitch, MaxDistance = spawn.MaxDistance, UnitSize = safeUnit, Bus = MixBuses.Of(MixBuses.Effects), TopLevel = spawn.Position is not null };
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
        voice.Play();
        VoiceOcclusion.Attach(voice, spawn.Position is null ? SoundOcclusionRules.ActorLiftMeters : 0f, spawn.Profile ?? OcclusionProfile.Default);
        return voice;
    }

    public static bool PlayEditorId(Node3D source, string editorId)
    {
        if (!GameLoader.HasLoadOrder || KnownOf(editorId) is not { } known || SoundDescriptors.Plan(known.Facts) is not { } shot) return false;
        if (GameAudio.Load(shot.File, false) is not { } stream) return false;
        var (max, unit) = HearingDistance.Of(known.Range?.FullMeters, known.Range?.MaxMeters, MaxDistance);
        return Spawn(source, new VoiceSpawn(null, stream, shot.VolumeDb, shot.Pitch, max, UnitSize: unit, Profile: known.Range?.Occlusion)) is not null;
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

public sealed class SoundLoop(AudioStreamPlayer3D voice)
{
    public bool IsPlaying => GodotObject.IsInstanceValid(voice) && voice.Playing;

    public void OnEnded(Action ended)
    {
        if (GodotObject.IsInstanceValid(voice)) voice.TreeExited += ended;
    }

    public void Stop()
    {
        if (!GodotObject.IsInstanceValid(voice)) return;
        voice.Stop();
        voice.QueueFree();
    }
}
