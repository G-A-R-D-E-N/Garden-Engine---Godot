using System;
using Godot;
using OpenCommonwealth.Session;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class ActorSounds
{
    public const int MaxVoices = 32;
    public const float MaxDistance = 40f;

    private static readonly SessionStampedLookup<string, SoundShotFacts?> ByEditorId = new(StringComparer.OrdinalIgnoreCase);
    private static int _voices;

    public static bool Play(Node3D source, AudioStream stream, float volumeDb = 0f, float pitch = 1f)
    {
        if (!GodotObject.IsInstanceValid(source) || !source.IsInsideTree() || _voices >= MaxVoices) return false;
        if (source.GetViewport()?.GetCamera3D() is { } listener && source.GlobalPosition.DistanceTo(listener.GlobalPosition) > MaxDistance) return false;
        var voice = new AudioStreamPlayer3D { Stream = stream, VolumeDb = volumeDb, PitchScale = pitch, MaxDistance = MaxDistance, Bus = MixBuses.Of(MixBuses.Effects) };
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
        try { source.AddChild(voice); }
        catch { Release(); voice.Free(); throw; }
        voice.Play();
        return true;
    }

    public static bool PlayEditorId(Node3D source, string editorId)
    {
        if (!GameLoader.HasLoadOrder || FactsOf(editorId) is not { } facts || SoundDescriptors.Plan(facts) is not { } shot) return false;
        if (GameAudio.Load(shot.File, false) is not { } stream) return false;
        return Play(source, stream, shot.VolumeDb, shot.Pitch);
    }

    private static SoundShotFacts? FactsOf(string editorId)
    {
        int sessionId = ByEditorId.EnterSession(GameLoader.SessionId);
        SoundShotFacts? facts = null;
        bool valid = false;
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere && !GameLoader.EnvLifetime.TryEnterReadLock(0)) return null;
        try
        {
            if (GameLoader.ActiveRecords is { } records && LoadSession.IsCurrent(records.Environment))
            {
                if (ByEditorId.TryGet(editorId, out var known)) return known;
                if (records.FindEditorId(editorId, "SNDR") is { } sndr) facts = SoundDescriptors.Read(records, sndr);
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
        ByEditorId.Store(editorId, facts, sessionId, GameLoader.SessionId, valid);
        return facts;
    }
}
