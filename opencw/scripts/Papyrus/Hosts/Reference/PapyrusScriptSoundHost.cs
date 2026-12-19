using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth;

internal sealed class PapyrusScriptSoundHost
{
    private readonly ScriptSoundHandles _scriptSounds = new();

    internal int Play(Node parent, Node3D? source, string soundKey, string? sourceKey, out AudioStreamPlayer? player)
    {
        player = null;
        if (string.IsNullOrWhiteSpace(soundKey) || !GameLoader.HasLoadOrder || !GameLoader.TryParseKey(soundKey, out var key))
            return 0;
        if (!PlayRecordAccess.TryReadActiveRecords<Radicle.Interop.Record?>(records =>
            {
                if (records.Winner(key) is not { } record) return null;
                return records.Info(record).Signature == "SOUN" && records.Link(record, "SOUN\\SoundDescriptor") is { } descriptor
                    ? descriptor
                    : record;
            }, out var sndr, ex => GD.PushWarning($"PapyrusScriptSoundHost.Play record read failed: {ex.Message}"))
            || sndr is not { } sound)
            return 0;
        try
        {
            var range = source is not null ? ActorSounds.RangeOf(sound) : null;
            var instanceId = range is { } heard ? PlayAt(source!, sound, heard) : PlayFlat(parent, sound, out player);
            if (instanceId == 0)
                return 0;
            GD.Print($"[Audio] Papyrus Sound.Play started {soundKey} (instance={instanceId}, source={sourceKey ?? "none"}, positional={range is not null})");
            return instanceId;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Audio] Papyrus Sound.Play {soundKey}: {e.Message}");
            return 0;
        }
    }

    private int PlayFlat(Node parent, Radicle.Interop.Record sndr, out AudioStreamPlayer? flat)
    {
        flat = MenuSounds.PlayRecord(parent, sndr, AudioSpatialClass.NonDiegeticUi);
        if (flat is not { } player)
            return 0;
        var instanceId = _scriptSounds.Add(() => { player.Stop(); player.QueueFree(); }, new FlatLevel(player));
        player.TreeExited += () => _scriptSounds.Forget(instanceId);
        return instanceId;
    }

    private int PlayAt(Node3D source, Radicle.Interop.Record sndr, HearRange range)
    {
        if (ActorSounds.PlayRecord(source, sndr, range, AudioRayPriority.Tier2Standard) is not { } voice)
        {
            GD.Print($"[Audio] Papyrus Sound.Play {sndr} at {source.Name}: not started (out of range, voice limit, or no playable file)");
            return 0;
        }
        var instanceId = _scriptSounds.Add(voice.Stop, voice);
        voice.OnEnded(() => _scriptSounds.Forget(instanceId));
        return instanceId;
    }

    internal bool Stop(int instanceId) => _scriptSounds.Stop(instanceId);

    internal bool SetVolume(int instanceId, float volume) => _scriptSounds.SetVolume(instanceId, volume);

    internal void Clear() => _scriptSounds.Clear();

    private sealed class FlatLevel(AudioStreamPlayer player) : IScriptSoundLevel
    {
        private readonly float _recordDb = player.VolumeDb;

        public void SetVolume(float volume) => player.VolumeDb = _recordDb + ScriptSoundHandles.GainDb(volume);
    }
}
