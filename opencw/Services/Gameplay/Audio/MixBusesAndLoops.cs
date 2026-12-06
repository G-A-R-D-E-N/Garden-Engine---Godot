using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Settings;

namespace OpenCommonwealth.Services.Audio;

public static class MixBuses
{
    public const string Music = SettingsEffects.MusicBus;
    public const string Voice = SettingsEffects.VoiceBus;
    public const string Effects = SettingsEffects.EffectsBus;

    public static int Index(string bus)
    {
        int index = AudioServer.GetBusIndex(bus);
        if (index >= 0) return index;
        AudioServer.AddBus();
        index = AudioServer.BusCount - 1;
        AudioServer.SetBusName(index, bus);
        AudioServer.SetBusSend(index, SettingsEffects.MasterBus);
        return index;
    }

    public static StringName Of(string bus)
    {
        Index(bus);
        return bus;
    }
}

public static class AcousticReverb
{
    private static readonly string[] Buses = [MixBuses.Effects, MixBuses.Voice];

    public static void Apply(ReverbMix? mix)
    {
        foreach (var bus in Buses)
        {
            int index = MixBuses.Index(bus);
            int slot = Slot(index);
            if (mix is not { } wanted)
            {
                if (slot >= 0) AudioServer.SetBusEffectEnabled(index, slot, false);
                continue;
            }
            AudioEffectReverb reverb;
            if (slot >= 0) reverb = (AudioEffectReverb)AudioServer.GetBusEffect(index, slot);
            else
            {
                reverb = new AudioEffectReverb();
                AudioServer.AddBusEffect(index, reverb);
                slot = AudioServer.GetBusEffectCount(index) - 1;
            }
            reverb.RoomSize = wanted.RoomSize;
            reverb.Damping = wanted.Damping;
            reverb.Spread = wanted.Spread;
            reverb.Wet = wanted.Wet;
            reverb.Dry = wanted.Dry;
            reverb.PredelayMsec = wanted.PredelayMs;
            AudioServer.SetBusEffectEnabled(index, slot, true);
        }
    }

    private static int Slot(int bus)
    {
        for (int i = 0; i < AudioServer.GetBusEffectCount(bus); i++)
            if (AudioServer.GetBusEffect(bus, i) is AudioEffectReverb) return i;
        return -1;
    }
}

public static class RefLoopAudio
{
    private const int MaxLoops = 8;
    private static readonly Dictionary<string, (string RefKey, AudioStreamPlayer? Player)> Players = new(StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;

    public static bool Apply(string refKey, bool on)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        SyncSession();
        if (!on) return Stop(refKey);
        if (Players.ContainsKey(PlayTravelRouter.NormalizeKey(refKey))) return true;
        if (RefSoundFile.Of(refKey) is not { Length: > 0 } file) return false;
        if (Players.Count >= MaxLoops)
        {
            GD.PushWarning($"[Audio] loop cap ({MaxLoops}) reached; {refKey} stays silent.");
            return false;
        }
        if (GameAudio.Load(file, loop: true) is not { } stream) return false;
        if (Engine.GetMainLoop() is not SceneTree tree || !GodotObject.IsInstanceValid(tree.Root)) return false;
        var player = new AudioStreamPlayer
        {
            Name = "RefLoop",
            Stream = stream,
            Bus = MixBuses.Of(MixBuses.Effects),
            ProcessMode = Node.ProcessModeEnum.Always,
            VolumeDb = -6f,
        };
        tree.Root.AddChild(player);
        player.Play();
        Players[PlayTravelRouter.NormalizeKey(refKey)] = (refKey, player);
        LoopingRefs.Shared.Set(refKey, true);
        GD.Print($"[Audio] loop {refKey} started ({file})");
        return true;
    }

    public static bool Stop(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        var found = Players.Remove(PlayTravelRouter.NormalizeKey(refKey), out var entry);
        if (!found) return false;
        var player = entry.Player;
        if (player is not null && GodotObject.IsInstanceValid(player))
        {
            player!.Stop();
            player.QueueFree();
            GD.Print($"[Audio] loop {entry.RefKey} stopped");
        }
        LoopingRefs.Shared.Set(entry.RefKey, false);
        return true;
    }

    public static bool IsPlaying(string refKey) => !string.IsNullOrWhiteSpace(refKey) && Players.ContainsKey(PlayTravelRouter.NormalizeKey(refKey));

    public static void StopAll()
    {
        foreach (var key in Players.Keys.ToArray()) Stop(key);
    }

    public static void SyncSession()
    {
        if (_session == GameLoader.SessionId) return;
        _session = GameLoader.SessionId;
        StopAll();
        LoopingRefs.Shared.Clear();
    }
}

public static class RefSoundFile
{
    public static string? Of(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey) || !GameLoader.HasLoadOrder || !GameLoader.TryParseKey(refKey, out var key)) return null;
        try
        {
            using var hold = LoadSession.Hold();
            if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment)) return null;
            if (records.Winner(key) is not { } placed) return null;
            var environment = records.Environment;
            if (environment.PlacedReference(placed).Base is not { } baseKey || records.Winner(baseKey) is not { } baseRecord) return null;
            var descriptor = environment.Info(baseRecord).Signature switch
            {
                "SNDR" => baseRecord,
                "SOUN" => records.Link(baseRecord, "SOUN\\SoundDescriptor"),
                _ => null,
            };
            return descriptor is { } sndr ? environment.SoundFiles(sndr).FirstOrDefault() : null;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }
}
