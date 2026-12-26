using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Menus;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class InteractionSounds
{
    public static void Play(Node host, string baseKey, InteractionSound sound, string baseType = "")
    {
        if (InteractionSoundMap.FieldPath(sound, baseType) is not { } path || !GameLoader.HasLoadOrder || !GameLoader.TryParseKey(baseKey, out var key)) return;
        Record? found = null;
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere && !GameLoader.EnvLifetime.TryEnterReadLock(0)) return;
        try
        {
            if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment)) return;
            if (records.Winner(key) is { } record && records.Link(record, path) is { } sndr) found = sndr;
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            GD.PushWarning($"[Audio] {sound} {baseKey}: {e.Message}");
        }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
        if (found is not { } descriptor) return;
        if (host is Node3D worldHost && ActorSounds.RangeOf(descriptor) is { } range)
        {
            ActorSounds.PlayRecord(worldHost, descriptor, range, AudioRayPriority.Tier2Standard);
            return;
        }
        MenuSounds.PlayRecord(host, descriptor);
    }

    public static void PlayDoorAt(Node3D door, string baseKey, bool open)
    {
        var sound = open ? InteractionSound.DoorOpen : InteractionSound.DoorClose;
        if (InteractionSoundMap.FieldPath(sound) is not { } path || !GameLoader.HasLoadOrder || !GameLoader.TryParseKey(baseKey, out var key)) return;
        if (!PlayRecordAccess.TryReadActiveRecords<Record?>(records => records.Winner(key) is { } record ? records.Link(record, path) : null,
                out var sndr, e => GD.PushWarning($"[Audio] {sound} {baseKey}: {e.Message}")) || sndr is not { } found) return;
        if (ActorSounds.RangeOf(found) is { } range)
            ActorSounds.PlayRecord(door, found, range, AudioRayPriority.Tier2Standard);
        else
            MenuSounds.PlayRecord(door, found);
    }
}

public static class MenuSounds
{
    private static readonly IReadOnlyDictionary<string, string> FallbackUiPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["UIMenuFocus"] = "Sound/FX/UI/General/UI_General_Focus.xwm",
        ["UIMenuOK"] = "Sound/FX/UI/General/UI_General_OK.xwm",
        ["UIMenuCancel"] = "Sound/FX/UI/General/UI_General_Cancel.xwm",
        ["UIMenuPrevNext"] = "Sound/FX/UI/General/UI_General_Focus.xwm",
    };

    internal const int MaxVoices = 16;
    private static readonly VoiceLimit Voices = new(MaxVoices);

    public static void Play(Node host, string name)
    {
        if (MenuSoundMap.EditorId(name) is { } editorId) PlayEditorId(host, editorId);
    }

    public static AudioStreamPlayer? PlayEditorId(Node host, string editorId, bool loop = false) =>
        PlayEditorId(host, editorId, loop, AudioSpatialClass.NonDiegeticUi);

    public static AudioStreamPlayer? PlayFormKey(Node host, string soundKey, AudioSpatialClass spatialClass = AudioSpatialClass.NonDiegeticUi)
    {
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(soundKey, out var key)) return null;
        if (!PlayRecordAccess.TryReadActiveRecords<Record?>(records => records.Winner(key),
                out var sndr, e => GD.PushWarning($"[Audio] sound {soundKey}: {e.Message}")) || sndr is not { } found) return null;
        return PlayRecord(host, found, spatialClass);
    }

    public static AudioStreamPlayer? PlayEditorId(Node host, string editorId, bool loop, AudioSpatialClass spatialClass)
    {
        try
        {
            AudioStreamWav? stream = null;
            SoundShot? shot = null;
            bool suppressed = false;
            bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
            if (lockHere && !GameLoader.EnvLifetime.TryEnterReadLock(0)) return null;
            try
            {
                if (GameLoader.ActiveRecords is { } records && LoadSession.IsCurrent(records.Environment) &&
                    records.FindEditorId(editorId, "SNDR") is { } sndr &&
                    SoundDescriptors.Read(records, sndr) is { } facts)
                {
                    shot = SoundDescriptors.Plan(facts);
                    suppressed = shot is null;
                    if (shot is { } planned) stream = GameAudio.Load(planned.File, loop);
                }
            }
            finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
            if (stream is null && !suppressed && FallbackUiPaths.TryGetValue(editorId, out var fallbackPath))
            {
                shot = null;
                stream = GameAudio.Load(fallbackPath, false);
            }
            return stream is not null ? PlayStream(host, stream, shot, spatialClass) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Audio] menu sound {editorId}: {e.Message}");
            return null;
        }
    }

    internal static AudioStreamPlayer? PlayRecord(Node host, Record sndr, AudioSpatialClass spatialClass = AudioSpatialClass.NonDiegeticUi)
    {
        AudioStreamWav? stream = null;
        SoundShot? shot = null;
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere && !GameLoader.EnvLifetime.TryEnterReadLock(0)) return null;
        try
        {
            if (GameLoader.ActiveRecords is { } records && LoadSession.IsCurrent(records.Environment) &&
                SoundDescriptors.Read(records, sndr) is { } facts)
            {
                shot = SoundDescriptors.Plan(facts);
                if (shot is { } planned) stream = GameAudio.Load(planned.File, false);
            }
        }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
        return stream is not null && shot is not null ? PlayStream(host, stream, shot, spatialClass) : null;
    }

    private static AudioStreamPlayer? PlayStream(Node host, AudioStreamWav stream, SoundShot? shot, AudioSpatialClass spatialClass)
    {
        if (!host.IsInsideTree())
        {
            GD.PushWarning("[Audio] menu sound dropped: the host is not in the scene tree.");
            return null;
        }
        if (!Voices.TryTake())
        {
            GD.PushWarning($"[Audio] menu sound voice cap ({MaxVoices}) reached; dropping playback.");
            return null;
        }
        var safeClass = AudioSpatialPolicy.IsRayTraced(spatialClass) ? AudioSpatialClass.NonDiegeticUi : spatialClass;
        var player = new AudioStreamPlayer
        {
            Stream = stream,
            Bus = MixBuses.ForClass(safeClass),
            ProcessMode = Node.ProcessModeEnum.Always,
            VolumeDb = shot?.VolumeDb ?? 0f,
            PitchScale = shot?.Pitch ?? 1f,
        };
        player.Finished += player.QueueFree;
        player.TreeExited += Voices.Release;
        try { host.AddChild(player); }
        catch { Voices.Release(); player.Free(); throw; }
        player.Play();
        if (player.Playing) return player;
        player.QueueFree();
        return null;
    }
}
