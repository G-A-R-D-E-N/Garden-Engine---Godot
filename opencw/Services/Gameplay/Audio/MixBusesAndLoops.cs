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

public static class UnderwaterMuffle
{
    private const string LoopUse = "UWLS";
    private static readonly string[] Buses = [MixBuses.Effects, MixBuses.Voice];
    private static readonly SessionRecordCache<string, SoundShotFacts> Facts = new("underwater loop");

    public static void Apply(float amount)
    {
        foreach (var bus in Buses)
        {
            int index = MixBuses.Index(bus);
            int slot = Slot(index);
            if (amount <= 0f)
            {
                if (slot >= 0) AudioServer.SetBusEffectEnabled(index, slot, false);
                continue;
            }
            AudioEffectLowPassFilter filter;
            if (slot >= 0) filter = (AudioEffectLowPassFilter)AudioServer.GetBusEffect(index, slot);
            else
            {
                filter = new AudioEffectLowPassFilter();
                AudioServer.AddBusEffect(index, filter);
                slot = AudioServer.GetBusEffectCount(index) - 1;
            }
            filter.CutoffHz = SoundOcclusionRules.LowPassCutoff(amount, SoundOcclusionRules.UnderwaterCutoffHz);
            AudioServer.SetBusEffectEnabled(index, slot, true);
        }
    }

    public static SoundShot? LoopShot() =>
        GameLoader.HasLoadOrder && Facts.Get(LoopUse, LoopFacts) is { } known ? SoundDescriptors.Plan(known) : null;

    private static SoundShotFacts? LoopFacts(RecordSource records)
    {
        var environment = records.Environment;
        foreach (var manager in records.WinnersOf("DOBJ"))
        {
            if (environment.DefaultObjectManager(manager).Find(LoopUse) is not { } key || records.Winner(key) is not { } sound) continue;
            var descriptor = environment.Info(sound).Signature switch
            {
                "SNDR" => sound,
                "SOUN" => records.Link(sound, "SOUN\\SoundDescriptor"),
                _ => null,
            };
            return descriptor is { } sndr ? SoundDescriptors.Read(records, sndr) : null;
        }
        return null;
    }

    private static int Slot(int bus)
    {
        for (int i = 0; i < AudioServer.GetBusEffectCount(bus); i++)
            if (AudioServer.GetBusEffect(bus, i) is AudioEffectLowPassFilter) return i;
        return -1;
    }
}

public readonly record struct RefSound(SoundShot Shot, float? RepeatMin, float? RepeatMax, float StaticAttenuationDb = 0f, float FadeStartMeters = 0f, float FadeEndMeters = 0f)
{
    public bool Repeats => LoopRules.Repeats(Shot.Looping, RepeatMin, RepeatMax);

    public OcclusionProfile Occlusion => OcclusionProfile.FromStaticAttenuation(StaticAttenuationDb);

    public float MaxDistance => FadeEndMeters > 0f && float.IsFinite(FadeEndMeters) ? FadeEndMeters : LoopRules.HearMeters;

    public float UnitSize => FadeStartMeters > 0f && float.IsFinite(FadeStartMeters) ? FadeStartMeters : 10f;
}

public static class RefLoopAudio
{
    public const string MarkerGroup = "sound_markers";

    private static readonly Dictionary<string, (string RefKey, AudioStreamPlayer3D? Player)> Players = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Silenced = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Unsounded = new(StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;

    public static Func<string, Node3D?> FindReference { get; set; } = static _ => null;

    public static bool Apply(string refKey, bool on)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        SyncSession();
        string key = PlayTravelRouter.NormalizeKey(refKey);
        if (!on)
        {
            if (FindReference(refKey)?.IsInGroup(MarkerGroup) == true) Silenced.Add(key);
            return Stop(refKey);
        }
        Silenced.Remove(key);
        if (Players.ContainsKey(key)) return true;
        if (RefSoundFile.Of(refKey) is not { } sound || FindReference(refKey) is not { } node || node.HasNode(SoundMarkerEmitter.NodeName)) return false;
        Players[key] = (refKey, null);
        LoopingRefs.Shared.Set(refKey, true);
        if (ListenerPosition() is { } listener && node.GlobalPosition.DistanceTo(listener) <= LoopRules.HearMeters && Voiced() < LoopRules.MaxLoops)
            Speak(key, node, sound);
        return true;
    }

    public static bool Stop(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        var found = Players.Remove(PlayTravelRouter.NormalizeKey(refKey), out var entry);
        if (!found) return false;
        if (Free(entry.Player)) GD.Print($"[Audio] loop {entry.RefKey} stopped");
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
        Silenced.Clear();
        Unsounded.Clear();
        LoopingRefs.Shared.Clear();
    }

    public static void Reconcile(SceneTree tree, Vector3 listener)
    {
        SyncSession();
        if (!GameLoader.HasLoadOrder) return;
        int voiced = 0;
        foreach (var key in Players.Keys.ToArray())
        {
            var (refKey, player) = Players[key];
            var node = FindReference(refKey);
            if (node is not null && (node.HasNode(SoundMarkerEmitter.NodeName) || node.IsInGroup(MarkerGroup) && !MarkerEnabled(node, refKey)))
            {
                Stop(refKey);
                continue;
            }
            float distance = node is null ? float.PositiveInfinity : (float)node.GlobalPosition.DistanceTo(listener);
            if (player is not null && LoopRules.ShouldDrop(distance))
            {
                Free(player);
                Players[key] = (refKey, null);
                player = null;
            }
            if (player is not null) voiced++;
        }
        var near = new List<(string Key, float Distance)>();
        var fresh = new Dictionary<string, (string RefKey, Node3D Node)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, entry) in Players)
            if (entry.Player is null && FindReference(entry.RefKey) is { } held) near.Add((key, (float)held.GlobalPosition.DistanceTo(listener)));
        foreach (var candidate in tree.GetNodesInGroup(MarkerGroup))
        {
            if (candidate is not Node3D marker || !marker.IsInsideTree()) continue;
            string refKey = marker.GetMeta(CellTscnWriter.FormKeyMeta, "").AsString();
            if (refKey.Length == 0) continue;
            string key = PlayTravelRouter.NormalizeKey(refKey);
            if (Players.ContainsKey(key) || Silenced.Contains(key) || Unsounded.Contains(key) || marker.HasNode(SoundMarkerEmitter.NodeName) || !MarkerEnabled(marker, refKey)) continue;
            fresh[key] = (refKey, marker);
            near.Add((key, (float)marker.GlobalPosition.DistanceTo(listener)));
        }
        foreach (var key in LoopRules.Admit(near, LoopRules.MaxLoops - voiced))
        {
            if (fresh.TryGetValue(key, out var added))
            {
                if (RefSoundFile.Of(added.RefKey, out bool settled) is not { } sound)
                {
                    if (settled) Unsounded.Add(key);
                    continue;
                }
                Players[key] = (added.RefKey, null);
                Speak(key, added.Node, sound);
            }
            else if (Players.TryGetValue(key, out var held) && FindReference(held.RefKey) is { } node && RefSoundFile.Of(held.RefKey) is { } known)
                Speak(key, node, known);
        }
    }

    private static bool MarkerEnabled(Node3D node, string refKey) =>
        ActorEnableState.StateOf(refKey) ?? node.ProcessMode != Node.ProcessModeEnum.Disabled;

    private static int Voiced() => Players.Values.Count(entry => entry.Player is not null);

    private static Vector3? ListenerPosition() =>
        Engine.GetMainLoop() is SceneTree { Root: { } root } && GodotObject.IsInstanceValid(root) && root.GetViewport().GetCamera3D() is { } camera ? camera.GlobalPosition : null;

    private static bool Free(AudioStreamPlayer3D? player)
    {
        if (player is null || !GodotObject.IsInstanceValid(player)) return false;
        player.Stop();
        player.QueueFree();
        return true;
    }

    private static void Speak(string key, Node3D node, RefSound sound)
    {
        var shot = sound.Shot;
        if (GameAudio.Load(shot.File, loop: !sound.Repeats) is not { } stream) return;
        var player = new AudioStreamPlayer3D
        {
            Name = "RefLoop",
            Stream = stream,
            Bus = MixBuses.Of(MixBuses.Effects),
            ProcessMode = Node.ProcessModeEnum.Always,
            VolumeDb = shot.VolumeDb,
            PitchScale = shot.Pitch,
            MaxDistance = sound.MaxDistance,
            UnitSize = sound.UnitSize,
        };
        player.TreeExited += () =>
        {
            if (Players.TryGetValue(key, out var entry) && ReferenceEquals(entry.Player, player)) Players[key] = (entry.RefKey, null);
            if (GodotObject.IsInstanceValid(player) && !player.IsQueuedForDeletion()) player.QueueFree();
        };
        if (sound.Repeats) player.Finished += () => Replay(player, sound);
        node.AddChild(player);
        player.Play();
        VoiceOcclusion.Attach(player, 0f, sound.Occlusion);
        string refKey = Players[key].RefKey;
        Players[key] = (refKey, player);
        GD.Print($"[Audio] loop {refKey} started ({shot.File})");
    }

    private static void Replay(AudioStreamPlayer3D player, RefSound sound)
    {
        if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return;
        float delay = LoopRules.RepeatDelay(sound.RepeatMin ?? 0f, sound.RepeatMax ?? 0f, Random.Shared.NextDouble());
        player.GetTree().CreateTimer(delay, processAlways: true).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(player) && player.IsInsideTree()) player.Play();
        };
    }
}

public static class RefSoundFile
{
    public static RefSound? Of(string refKey) => Of(refKey, out _);

    public static RefSound? Of(string refKey, out bool settled)
    {
        settled = GameLoader.HasLoadOrder;
        if (!settled || string.IsNullOrWhiteSpace(refKey) || !GameLoader.TryParseKey(refKey, out var key)) return null;
        try
        {
            using var hold = LoadSession.Hold();
            if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment))
            {
                settled = false;
                return null;
            }
            return ReadPlacedSound(records, key);
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            settled = e is Radicle.Interop.RadicleException;
            return null;
        }
    }

    private static RefSound? ReadPlacedSound(RecordSource records, Radicle.Interop.FormKey key)
    {
        if (records.Winner(key) is not { } placed) return null;
        if (records.PlacedReference(placed).Base is not { } baseKey || records.Winner(baseKey) is not { } baseRecord) return null;
        var descriptor = ResolveDescriptor(records, baseRecord, out var repeat);
        if (descriptor is not { } sndr || SoundDescriptors.Read(records, sndr) is not { } facts || SoundDescriptors.Plan(facts) is not { } shot) return null;
        var range = SoundDescriptors.Range(records, sndr);
        return new RefSound(shot, repeat?.MinTime, repeat?.MaxTime, range?.StaticAttenuationDb ?? 0f, range?.FullMeters ?? 0f, range?.MaxMeters ?? 0f);
    }

    private static Radicle.Interop.Record? ResolveDescriptor(RecordSource records, Radicle.Interop.Record baseRecord, out Radicle.Interop.SoundRepeat? repeat)
    {
        repeat = null;
        var signature = records.Info(baseRecord).Signature;
        if (signature == "SNDR") return baseRecord;
        if (signature != "SOUN") return null;
        var marker = records.SoundMarker(baseRecord);
        repeat = marker.Repeat;
        return marker.Descriptor is { } descriptorKey ? records.Winner(descriptorKey) : null;
    }
}
