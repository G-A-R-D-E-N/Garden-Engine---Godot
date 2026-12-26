using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    public const string EffectsDry = AudioBusNames.EffectsDry;
    public const string Ui = AudioBusNames.Ui;
    public const string PipBoy = AudioBusNames.PipBoy;
    public const string Voice2D = AudioBusNames.Voice2D;
    public const string Underwater = AudioBusNames.Underwater;
    public const string Movie = AudioBusNames.Movie;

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

    public static StringName ForClass(AudioSpatialClass spatialClass, bool isVoice = false)
    {
        string bus = AudioSpatialPolicy.BusFor(spatialClass, isVoice);
        if (!AudioSpatialPolicy.IsRayTraced(spatialClass))
            AudioRayTelemetry.Shared.RecordNonDiegeticBypass(spatialClass);
        return Of(bus);
    }

    public static void EnsureAllBuses()
    {
        Index(Music);
        Index(Effects);
        Index(EffectsDry);
        Index(Voice);
        Index(Ui);
        Index(PipBoy);
        Index(Voice2D);
        Index(Underwater);
        Index(Movie);
    }

    public static void SyncBypassBusVolumes()
    {
        MirrorVolume(Effects, EffectsDry);
        MirrorVolume(Effects, Ui);
        MirrorVolume(Effects, Underwater);
        MirrorVolume(Voice, Voice2D);
        MirrorVolume(Voice, Movie);
        MirrorVolume(Music, PipBoy);
    }

    public static int BusEffectCount(string bus)
    {
        int idx = AudioServer.GetBusIndex(bus);
        return idx >= 0 ? AudioServer.GetBusEffectCount(idx) : 0;
    }

    private static void MirrorVolume(string sourceBus, string targetBus)
    {
        int src = AudioServer.GetBusIndex(sourceBus);
        if (src < 0) return;
        int dst = Index(targetBus);
        float vol = AudioServer.GetBusVolumeDb(src);
        if (MathF.Abs(AudioServer.GetBusVolumeDb(dst) - vol) > 0.05f)
            AudioServer.SetBusVolumeDb(dst, vol);
    }
}

public static class AcousticReverb
{
    private static readonly string[] Buses = [MixBuses.Effects, MixBuses.Voice];
    private static ReverbMix? _target;
    private static ReverbMix? _current;
    private const float BlendRate = 3.5f;

    public static void Apply(ReverbMix? mix, bool immediate = false)
    {
        _target = mix;
        if (mix is null)
        {
            _current = null;
            ApplyNow(null);
            return;
        }
        if (immediate || _current is null)
        {
            _current = mix;
            ApplyNow(mix);
        }
    }

    public static void Step(float delta)
    {
        if (_target is not { } target || _current is not { } current) return;
        float t = Math.Clamp(delta * BlendRate, 0f, 1f);
        var next = new ReverbMix(
            Lerp(current.RoomSize, target.RoomSize, t),
            Lerp(current.Damping, target.Damping, t),
            Lerp(current.Spread, target.Spread, t),
            Lerp(current.Wet, target.Wet, t),
            Lerp(current.Dry, target.Dry, t),
            Lerp(current.PredelayMs, target.PredelayMs, t),
            Lerp(current.RoomFilter, target.RoomFilter, t),
            Lerp(current.RoomHfFilter, target.RoomHfFilter, t),
            Lerp(current.HfReferenceHz, target.HfReferenceHz, t));
        _current = next;
        ApplyNow(next);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static void ApplyNow(ReverbMix? mix)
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
            reverb.Damping = Math.Clamp(wanted.Damping + (wanted.RoomHfFilter < 0 ? Math.Clamp(-wanted.RoomHfFilter / 2000f, 0f, 0.5f) : 0f), 0f, 1f);
            reverb.Spread = wanted.Spread;
            reverb.Wet = wanted.Wet;
            reverb.Dry = wanted.Dry;
            reverb.PredelayMsec = wanted.PredelayMs;
            if (wanted.RoomFilter < 0)
                reverb.Hipass = Math.Clamp(-wanted.RoomFilter / 5000f, 0f, 0.35f);
            else
                reverb.Hipass = 0f;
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
    private static readonly string[] Buses = [MixBuses.Effects, MixBuses.EffectsDry, MixBuses.Voice];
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

public readonly record struct RefSound(SoundShot Shot, float? RepeatMin, float? RepeatMax, float StaticAttenuationDb = 0f, float FadeStartMeters = 0f, float FadeEndMeters = 0f, OutputModel? Output = null)
{
    public bool Repeats => LoopRules.Repeats(Shot.Looping, RepeatMin, RepeatMax);

    public OcclusionProfile Occlusion => OcclusionProfile.FromStaticAttenuation(StaticAttenuationDb);

    public float MaxDistance => FadeEndMeters > 0f && float.IsFinite(FadeEndMeters) ? FadeEndMeters : LoopRules.HearMeters;

    public float UnitSize => FadeStartMeters > 0f && float.IsFinite(FadeStartMeters) ? FadeStartMeters : 10f;
}

public static class RefLoopAudio
{
    public const string MarkerGroup = "sound_markers";
    private static readonly StringName MarkerGroupSn = new(MarkerGroup);
    private static readonly StringName FormKeyMetaSn = new(CellTscnWriter.FormKeyMeta);
    private static readonly NodePath EmitterNodePath = new(SoundMarkerEmitter.NodeName);
    private static readonly SemaphoreSlim LoopLoadConcurrency = new(2, 2);

    private static readonly Dictionary<string, (string RefKey, AudioStreamPlayer3D? Player, float Reach)> Players = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Silenced = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Unsounded = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LoadingKeys = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> ReconcileKeys = new();
    private static readonly List<(string Key, float Distance, float Reach)> ReconcileNear = new();
    private static readonly Dictionary<string, (string RefKey, Node3D Node)> ReconcileFresh = new(StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;
    private static int _choiceRevision;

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
        if (WorldRadioReceivers.ScriptChoices.Any(choice => !choice.Value && PlayTravelRouter.KeysEqual(choice.Key, refKey))) return false;
        Silenced.Remove(key);
        if (Players.ContainsKey(key)) return true;
        if (FindReference(refKey) is not { } node || node.HasNode(SoundMarkerEmitter.NodeName)) return false;
        double? distance = ListenerPosition() is { } listener ? node.GlobalPosition.DistanceTo(listener) : null;
        if (RefSoundFile.Of(refKey, out _, out bool temporarySilence, distance) is not { } sound)
        {
            if (!temporarySilence) return false;
            Players[key] = (refKey, null, 0f);
            LoopingRefs.Shared.Set(refKey, true);
            return true;
        }
        float reach = AuthoredReach(sound);
        Players[key] = (refKey, null, reach);
        LoopingRefs.Shared.Set(refKey, true);
        if (distance is { } d && d <= Math.Max(LoopRules.HearMeters, reach) && Voiced() < LoopRules.MaxLoops)
            Speak(key, node, sound);
        return true;
    }

    public static void Choose(string refKey, bool on)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        bool applied = Apply(refKey, on);
        string key = PlayTravelRouter.NormalizeKey(refKey);
        if (!on) Silenced.Add(key);
        else if (!applied && FindReference(refKey) is null && (RefSoundFile.Of(refKey, out bool settled) is not null || !settled))
            Players[key] = (refKey, null, 0f);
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

    public static bool IsSilenced(string refKey) => Silenced.Contains(PlayTravelRouter.NormalizeKey(refKey));

    public static bool IsPlaying(string refKey) => !string.IsNullOrWhiteSpace(refKey) && Players.ContainsKey(PlayTravelRouter.NormalizeKey(refKey));

    public static void StopAll()
    {
        foreach (var key in Players.Keys.ToArray()) Stop(key);
    }

    public static void SyncSession()
    {
        if (_session == GameLoader.SessionId && _choiceRevision == WorldRadioReceivers.ChoiceRevision) return;
        if (_session != GameLoader.SessionId)
        {
            RadioLiveHost.StopPipBoy();
            RadioLiveHost.StopWorld();
        }
        _session = GameLoader.SessionId;
        _choiceRevision = WorldRadioReceivers.ChoiceRevision;
        StopAll();
        Silenced.Clear();
        Unsounded.Clear();
        LoadingKeys.Clear();
        LoopingRefs.Shared.Clear();
        foreach (var (refKey, on) in WorldRadioReceivers.ScriptChoices) Choose(refKey, on);
    }

    public static void Reconcile(SceneTree tree, Vector3 listener)
    {
        SyncSession();
        if (!GameLoader.HasLoadOrder) return;
        int voiced = PruneActiveLoops(listener);
        GatherCandidateLoops(tree, listener);
        AdmitCandidateLoops(Math.Max(0, LoopRules.MaxLoops - voiced - LoadingKeys.Count), listener);
        ReconcileNear.Clear();
        ReconcileFresh.Clear();
    }

    private static int PruneActiveLoops(Vector3 listener)
    {
        int voiced = 0;
        ReconcileKeys.Clear();
        foreach (var k in Players.Keys) ReconcileKeys.Add(k);
        for (int i = 0; i < ReconcileKeys.Count; i++)
        {
            string key = ReconcileKeys[i];
            if (!Players.TryGetValue(key, out var current)) continue;
            var (refKey, player, reach) = current;
            var node = FindReference(refKey);
            if (node is not null && (node.HasNode(EmitterNodePath) || node.IsInGroup(MarkerGroupSn) && !MarkerEnabled(node, refKey)))
            {
                Stop(refKey);
                continue;
            }
            float distance = node is null ? float.PositiveInfinity : (float)node.GlobalPosition.DistanceTo(listener);
            float dropLimit = float.IsPositiveInfinity(reach)
                ? float.PositiveInfinity
                : reach > LoopRules.HearMeters ? reach * 1.25f : LoopRules.DropMeters;
            if (player is not null && (!float.IsFinite(distance) || distance > dropLimit))
            {
                Free(player);
                Players[key] = (refKey, null, reach);
                player = null;
            }
            if (player is not null) voiced++;
        }
        ReconcileKeys.Clear();
        return voiced;
    }

    private static void GatherCandidateLoops(SceneTree tree, Vector3 listener)
    {
        ReconcileNear.Clear();
        ReconcileFresh.Clear();
        foreach (var (key, entry) in Players)
            if (entry.Player is null && !LoadingKeys.Contains(key) && FindReference(entry.RefKey) is { } held)
                ReconcileNear.Add((key, (float)held.GlobalPosition.DistanceTo(listener), entry.Reach));
        if (tree.GetNodeCountInGroup(MarkerGroupSn) == 0) return;
        foreach (var candidate in tree.GetNodesInGroup(MarkerGroupSn))
            TryQueueFreshMarker(candidate, listener);
    }

    private static void TryQueueFreshMarker(Node candidate, Vector3 listener)
    {
        if (candidate is not Node3D marker || !marker.IsInsideTree() || !marker.HasMeta(FormKeyMetaSn)) return;
        string refKey;
        using (var meta = marker.GetMeta(FormKeyMetaSn)) refKey = meta.AsString();
        if (refKey.Length == 0) return;
        string key = PlayTravelRouter.NormalizeKey(refKey);
        if (Players.ContainsKey(key) || LoadingKeys.Contains(key) || Silenced.Contains(key) || Unsounded.Contains(key)) return;
        if (marker.HasNode(EmitterNodePath) || !MarkerEnabled(marker, refKey)) return;
        ReconcileFresh[key] = (refKey, marker);
        ReconcileNear.Add((key, (float)marker.GlobalPosition.DistanceTo(listener), 0f));
    }

    private static void AdmitCandidateLoops(int slots, Vector3 listener)
    {
        foreach (var key in LoopRules.Admit(ReconcileNear, slots))
        {
            if (ReconcileFresh.TryGetValue(key, out var added))
            {
                double distance = added.Node.GlobalPosition.DistanceTo(listener);
                if (RefSoundFile.Of(added.RefKey, out bool settled, out bool temporarySilence, distance) is not { } sound)
                {
                    if (settled && !temporarySilence) Unsounded.Add(key);
                    continue;
                }
                Players[key] = (added.RefKey, null, AuthoredReach(sound));
                SpeakAsync(key, added.Node, sound);
            }
            else if (Players.TryGetValue(key, out var held) && FindReference(held.RefKey) is { } node
                && RefSoundFile.Of(held.RefKey, out _, node.GlobalPosition.DistanceTo(listener)) is { } known)
                SpeakAsync(key, node, known);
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

    private static void SpeakAsync(string key, Node3D node, RefSound sound)
    {
        if (!LoadingKeys.Add(key)) return;
        int session = _session;
        var shot = sound.Shot;
        bool loop = !sound.Repeats;
        _ = Task.Run(() =>
        {
            AudioStreamWav? stream = null;
            LoopLoadConcurrency.Wait();
            try { stream = GameAudio.Load(shot.File, loop: loop); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GD.PushWarning($"[Audio] async loop load failed ({shot.File}): {e.Message}");
            }
            finally { LoopLoadConcurrency.Release(); }
            Callable.From(() => CompleteSpeakAsync(session, key, node, sound, stream)).CallDeferred();
        });
    }

    private static void CompleteSpeakAsync(int session, string key, Node3D node, RefSound sound, AudioStreamWav? stream)
    {
        if (session != _session) return;
        LoadingKeys.Remove(key);
        if (stream is null) return;
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || node.HasNode(EmitterNodePath)) return;
        if (!Players.TryGetValue(key, out var current) || current.Player is not null) return;
        if (node.IsInGroup(MarkerGroupSn) && !MarkerEnabled(node, current.RefKey)) return;
        if (Voiced() >= LoopRules.MaxLoops) return;
        AttachLoopPlayer(key, node, sound, stream);
    }

    private static void Speak(string key, Node3D node, RefSound sound)
    {
        if (GameAudio.Load(sound.Shot.File, loop: !sound.Repeats) is not { } stream) return;
        AttachLoopPlayer(key, node, sound, stream);
    }

    private static void AttachLoopPlayer(string key, Node3D node, RefSound sound, AudioStreamWav stream)
    {
        var shot = sound.Shot;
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
            if (Players.TryGetValue(key, out var entry) && ReferenceEquals(entry.Player, player)) Players[key] = (entry.RefKey, null, entry.Reach);
            if (GodotObject.IsInstanceValid(player) && !player.IsQueuedForDeletion()) player.QueueFree();
        };
        if (sound.Repeats) player.Finished += () => Replay(player, sound);
        node.AddChild(player);
        DistanceFadeNode.Apply(player, sound.Output);
        player.Play();
        VoiceOcclusion.Attach(player, 0f, sound.Occlusion, AudioRayPriority.Tier3Ambient);
        string refKey = Players[key].RefKey;
        Players[key] = (refKey, player, AuthoredReach(sound));
        GD.Print($"[Audio] loop {refKey} started ({shot.File})");
    }

    private static float AuthoredReach(RefSound sound) =>
        sound.Output is { Fade.OutEnd: <= 0f } ? float.PositiveInfinity
        : sound.Output is { Fade.OutEnd: > 0f } output ? Math.Max(sound.MaxDistance, output.Fade.OutEnd)
        : sound.MaxDistance;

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
    public static RefSound? Of(string refKey) => Of(refKey, out _, out _, null);

    public static RefSound? Of(string refKey, out bool settled, double? listenerDistanceMeters = null) =>
        Of(refKey, out settled, out _, listenerDistanceMeters);

    public static RefSound? Of(string refKey, out bool settled, out bool temporarySilence, double? listenerDistanceMeters = null)
    {
        settled = GameLoader.HasLoadOrder;
        temporarySilence = false;
        if (!settled || string.IsNullOrWhiteSpace(refKey) || !GameLoader.TryParseKey(refKey, out var key)) return null;
        try
        {
            using var hold = LoadSession.Hold();
            if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment))
            {
                settled = false;
                return null;
            }
            return ReadPlacedSound(records, key, listenerDistanceMeters, out temporarySilence);
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            settled = e is Radicle.Interop.RadicleException;
            return null;
        }
    }

    private static RefSound? ReadPlacedSound(RecordSource records, Radicle.Interop.FormKey key, double? listenerDistanceMeters, out bool temporarySilence)
    {
        temporarySilence = false;
        if (records.Winner(key) is not { } placed) return null;
        if (records.PlacedReference(placed).Base is not { } baseKey || records.Winner(baseKey) is not { } baseRecord) return null;
        var descriptor = ResolveDescriptor(records, baseRecord, out var repeat);
        if (descriptor is not { } sndr || SoundDescriptors.Read(records, sndr) is not { } facts) return null;
        if (SoundDescriptors.Plan(facts, listenerDistanceMeters: listenerDistanceMeters) is not { } shot)
        {
            temporarySilence = facts.HasFiles;
            return null;
        }
        var range = SoundDescriptors.Range(records, sndr);
        return new RefSound(shot, repeat?.MinTime, repeat?.MaxTime, range?.StaticAttenuationDb ?? 0f, range?.FullMeters ?? 0f, range?.MaxMeters ?? 0f, range?.Output);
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
