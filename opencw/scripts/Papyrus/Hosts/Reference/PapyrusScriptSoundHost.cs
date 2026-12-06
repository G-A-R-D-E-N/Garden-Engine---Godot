using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth;

internal sealed class PapyrusScriptSoundHost
{
    private readonly ScriptSoundHandles _scriptSounds = new();

    internal int Play(Node parent, string soundKey, string? sourceKey, out AudioStreamPlayer? player)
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
            player = MenuSounds.PlayRecord(parent, sound);
            if (player is null)
                return 0;
            var activePlayer = player;
            var instanceId = _scriptSounds.Add(() => { activePlayer.Stop(); activePlayer.QueueFree(); });
            activePlayer.TreeExited += () => _scriptSounds.Forget(instanceId);
            GD.Print($"[Audio] Papyrus Sound.Play started {soundKey} (instance={instanceId}, source={sourceKey ?? "none"})");
            return instanceId;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Audio] Papyrus Sound.Play {soundKey}: {e.Message}");
            return 0;
        }
    }

    internal bool Stop(int instanceId) => _scriptSounds.Stop(instanceId);

    internal void Clear() => _scriptSounds.Clear();
}
