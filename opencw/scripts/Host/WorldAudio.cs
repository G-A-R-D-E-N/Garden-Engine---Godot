namespace OpenCommonwealth.Services.Audio
{
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

public partial class CellAudio : Node
{
    private const string NodeName = "CellAudio";

    private AudioStreamPlayer? _ambience;
    private MusicLifecycle<AudioStreamPlayer>? _music;
    private readonly List<string> _musicTracks = new();
    private AudioStreamPlayer? _step;
    private PlayerController? _player;
    private readonly List<SoundShotFacts> _steps = new();
    private readonly Dictionary<string, List<SoundShotFacts>> _byTag = new(StringComparer.OrdinalIgnoreCase);
    private readonly RandomNumberGenerator _rng = new();
    private double _sinceStep;
    private long _lastClipStep = -ClipStepQuietMs;

    public const long ClipStepQuietMs = 1000;
    private const float MinStepSpeed = 0.5f;

    public static CellAudio? Current { get; private set; }

    public static CellAudio? Attach(Node parent, Node cellRoot, PlayerController? player, string? worldspaceKey = null)
    {
        if (!cellRoot.HasMeta(CellCompiler.CellFormKeyMetadata)) return null;
        if (!GameLoader.TryParseKey(cellRoot.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), out var key)) return null;
        FormKey? wrld = !string.IsNullOrWhiteSpace(worldspaceKey) && GameLoader.TryParseKey(worldspaceKey, out var parsed) ? parsed : null;
        var audio = new CellAudio { Name = NodeName, ProcessMode = ProcessModeEnum.Always, _player = player };
        parent.AddChild(audio);
        audio.Start(key, wrld);
        return audio;
    }

    public override void _EnterTree()
    {
        ProcessMode = ProcessModeEnum.Always;
        Current = this;
    }

    public override void _ExitTree()
    {
        if (!ReferenceEquals(Current, this)) return;
        Current = null;
        if (AcousticSpaceState.Shared.Leave()) AcousticReverb.Apply(null);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete) _music?.Stop();
    }

    public bool HasStep(string tag) => _byTag.ContainsKey(tag);

    public void PlayStep(string tag, Node3D? source)
    {
        if (!_byTag.TryGetValue(tag, out var streams) || streams.Count == 0) return;
        if (source is null)
        {
            if (!PlayerStepping()) return;
            _lastClipStep = (long)Time.GetTicksMsec();
        }
        Sound(streams[_rng.RandiRange(0, streams.Count - 1)], source);
    }

    private bool PlayerStepping() => _player is { IsGrounded: true } player && player.PlanarSpeed >= MinStepSpeed;

    private void Sound(SoundShotFacts facts, Node3D? source)
    {
        if (SoundDescriptors.Plan(facts) is not { } shot || GameAudio.Load(shot.File, false) is not { } stream) return;
        var pitch = shot.Pitch;
        if (source is { } walker)
        {
            ActorSounds.Play(walker, stream, -10f + shot.VolumeDb, pitch);
            return;
        }
        _step ??= NewPlayer(-10f, MixBuses.Effects);
        _step.VolumeDb = -10f + shot.VolumeDb;
        _step.Stream = stream;
        _step.PitchScale = pitch;
        _step.Play();
    }

    public void Start(FormKey cellKey, FormKey? worldspaceKey = null)
    {
        try { StartInner(cellKey, worldspaceKey); }
        catch (Exception e) when (e is not OutOfMemoryException) { GD.PushWarning($"[Audio] cell audio failed: {e.Message}"); EngineLiveState.Readiness.Fail(Subsystem.Audio, e); }
    }

    private void StartInner(FormKey cellKey, FormKey? worldspaceKey = null)
    {
        var records = GameLoader.Records;
        var found = records.Winner(cellKey);
        if (found is not { } cell) { GD.PushWarning($"[Audio] cell {cellKey} not in the load order."); return; }
        var info = records.Environment.Cell(cell);

        var regions = new List<FormKey>();
        foreach (var reg in records.Environment.CellRegions(cell))
            if (reg is { } k && !regions.Contains(k)) regions.Add(k);
        if ((info.Worldspace ?? worldspaceKey) is { } wrldPosKey && _player is not null)
        {
            float fo4X = (float)(_player.GlobalPosition.X / WorldScale.Fo4ToGodot);
            float fo4Y = (float)(-_player.GlobalPosition.Z / WorldScale.Fo4ToGodot);
            foreach (var reg in records.Environment.RegionsAt(wrldPosKey, fo4X, fo4Y))
                if (reg is { } k && !regions.Contains(k)) regions.Add(k);
        }

        var space = AcousticSpaceOf(records, info.AcousticSpace);
        AcousticSpaceState.Shared.Enter(space);
        AcousticReverb.Apply(AcousticSpaceState.Shared.Reverb);
        var spaceShot = space?.LoopingSound is { } loopKey && GameLoader.TryParseKey(loopKey, out var loopForm) && records.Winner(loopForm) is { } loopSound
            && SoundDescriptors.Read(records, loopSound) is { } loopFacts ? SoundDescriptors.Plan(loopFacts) : null;
        if (space?.LoopingSound is null) spaceShot = RegionAmbienceShot(records, regions);
        var ambientPath = spaceShot?.File;
        _ambience = Play(ambientPath, loop: true, volumeDb: -6f + (spaceShot?.VolumeDb ?? 0f), bus: MixBuses.Effects, out var ambient);
        if (_ambience is not null) _ambience.PitchScale = spaceShot?.Pitch ?? 1f;
        var musicKey = info.MusicType ?? LocationMusic(records, info.Location) ?? RegionMusic(records, regions);
        if (musicKey == null && (info.Worldspace ?? worldspaceKey) is { } wrldKey && records.Winner(wrldKey) is { } wrld)
            musicKey = records.LinkKey(wrld, "WRLD\\Music");
        _musicTracks.Clear();
        _musicTracks.AddRange(MusicPaths(records, musicKey));
        BeginMusic(out var music);
        LoadFootsteps(records);
        var summary = $"space={space?.Key ?? "none"} reverb={(space?.Reverb is null ? "off" : "on")} ambience={ambient ?? "none"} music={music ?? "none"} tracks={_musicTracks.Count} regions={regions.Count} footsteps={_steps.Count} stepTags={_byTag.Count}";
        GD.Print($"[Audio] {cellKey}: {summary}");
    }

    public override void _PhysicsProcess(double delta)
    {
        if (GetTree().Paused || _player is null || _steps.Count == 0) return;
        if (!PlayerStepping()) { _sinceStep = 1.0; return; }
        if ((long)Time.GetTicksMsec() - _lastClipStep < ClipStepQuietMs) { _sinceStep = 0; return; }
        double interval = _player.IsSprinting ? 0.32 : _player.IsCrouching ? 0.7 : 0.48;
        _sinceStep += delta;
        if (_sinceStep < interval) return;
        _sinceStep = 0;
        Sound(_steps[_rng.RandiRange(0, _steps.Count - 1)], null);
    }

    private AudioStreamPlayer? Play(string? path, bool loop, float volumeDb, string bus, out string? played)
    {
        played = null;
        if (path is null) return null;
        AudioStreamPlayer? player = null;
        try
        {
            var stream = GameAudio.Load(path, loop);
            if (stream is null) return null;
            player = NewPlayer(volumeDb, bus);
            player.Stream = stream;
            player.Play();
            if (player.Playing) { played = path; return player; }
            GD.PushWarning($"[Audio] {path}: playback did not start.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Audio] {path}: {e.Message}");
        }
        player?.QueueFree();
        return null;
    }

    private AudioStreamPlayer NewPlayer(float volumeDb, string bus)
    {
        var player = new AudioStreamPlayer
        {
            VolumeDb = volumeDb,
            Bus = MixBuses.Of(bus),
            ProcessMode = ProcessModeEnum.Always,
        };
        AddChild(player);
        return player;
    }

    private static FormKey? RegionMusic(RecordSource records, List<FormKey> regions)
    {
        foreach (var key in regions)
            if (records.Winner(key) is { } reg && records.LinkKey(reg, "REGN\\Music") is { } music)
                return music;
        return null;
    }

    private static SoundShot? RegionAmbienceShot(RecordSource records, List<FormKey> regions)
    {
        foreach (var key in regions)
            if (records.Winner(key) is { } reg && SoundFacts(records, records.Link(reg, "REGN\\Sound")) is { } facts)
                return SoundDescriptors.Plan(facts);
        return null;
    }

    private static FormKey? LocationMusic(RecordSource records, FormKey? location)
    {
        for (int i = 0; i < 6 && location is { } key && records.Winner(key) is { } loc; i++)
        {
            if (records.LinkKey(loc, "LCTN\\Music") is { } music) return music;
            location = records.LinkKey(loc, "LCTN\\ParentLocation");
        }
        return null;
    }

    internal static AcousticSpaceFacts? AcousticSpaceOf(RecordSource records, FormKey? space)
    {
        if (space is not { } key || records.Winner(key) is not { } record) return null;
        try
        {
            bool interior = records.GetField(record, "ASPC\\IsInterior") is { } flag
                && (flag == "1" || flag.Equals("True", StringComparison.OrdinalIgnoreCase));
            double weatherDb = (SoundDescriptors.Number(records.GetField(record, "ASPC\\WeatherAttenuation")) ?? 0) / 100.0;
            var looping = records.LinkKey(record, "ASPC\\LoopingSound")?.ToString();
            var reverb = records.Link(record, "ASPC\\EnvironmentType") is { } revb ? ReverbOf(records, revb) : null;
            return new AcousticSpaceFacts(key.ToString(), interior, weatherDb, looping, reverb);
        }
        catch (RadicleException e)
        {
            GD.PushWarning($"[Audio] acoustic space {key}: {e.Message}");
            return null;
        }
    }

    private static ReverbFacts? ReverbOf(RecordSource records, Record revb)
    {
        int? Field(string name) => SoundDescriptors.Number(records.GetField(revb, "REVB\\" + name)) is { } value ? (int)Math.Round(value) : null;
        if (Field("DecayTime") is not { } decay) return null;
        return new ReverbFacts(decay, Field("HFReference") ?? 0, Field("RoomFilter") ?? 0, Field("RoomHFFilter") ?? 0,
            Field("Reflections") ?? 0, Field("ReverbAmp") ?? 0, Field("DecayHFRatio") ?? 100, Field("ReflectDelay") ?? 0,
            Field("ReverbDelay") ?? 0, Field("Diffusion") ?? 100, Field("Density") ?? 100);
    }

    private static List<string> MusicPaths(RecordSource records, FormKey? music)
    {
        if (music is not { } key || records.Winner(key) is not { } record) return [];
        return records.Environment.MusicType(record).Tracks
            .Where(t => t is not null)
            .Select(t => records.Winner(t!.Value))
            .Where(t => t is not null)
            .Select(t => t!.Value)
            .Select(t => records.GetField(t, "MUST\\TrackFileName"))
            .Where(file => file is { Length: > 0 })
            .ToList();
    }

    private void BeginMusic(out string? played)
    {
        played = null;
        var previous = _music;
        _music = null;
        previous?.Stop();
        if (_musicTracks.Count == 0) return;
        var host = new MusicHost(this);
        _music = new MusicLifecycle<AudioStreamPlayer>(_musicTracks.Count, host);
        _music.Start(Random.Shared.Next(_musicTracks.Count));
        played = host.Selected;
    }

    private sealed class MusicHost(CellAudio owner) : IMusicLifecycleHost<AudioStreamPlayer>
    {
        public string? Selected { get; private set; }

        public AudioStreamPlayer? Play(int index)
        {
            var player = owner.Play(owner._musicTracks[index], loop: false, volumeDb: -8f,
                bus: MixBuses.Music, out var selected);
            Selected = selected;
            return player;
        }

        public void Subscribe(AudioStreamPlayer player, IMusicFinishedListener listener) => player.Finished += listener.Finished;
        public void Unsubscribe(AudioStreamPlayer player, IMusicFinishedListener listener) => player.Finished -= listener.Finished;
        public void Release(AudioStreamPlayer player) => player.QueueFree();
        public void Exhausted() => GD.PushWarning("[Audio] no candidate music track could start playback.");
    }

    private void LoadFootsteps(RecordSource records)
    {
        var found = records.FindEditorId("DefaultFootstepSet", "FSTS") ?? records.WinnersOf("FSTS").Cast<Record?>().FirstOrDefault();
        if (found is not { } set) return;
        var steps = records.Environment.FootstepSet(set);
        var categories = new[] { steps.Walking, steps.Running, steps.Sprinting, steps.Sneaking };
        for (int i = 0; i < categories.Length; i++)
        {
            var perTag = new Dictionary<string, List<SoundShotFacts>>(StringComparer.OrdinalIgnoreCase);
            foreach (var step in categories[i])
            {
                if (LoadStep(records, step) is not { } loaded) continue;
                if (i == 0) _steps.Add(loaded.Facts);
                if (loaded.Tag is not { Length: > 0 } tag) continue;
                if (!perTag.TryGetValue(tag, out var list)) perTag[tag] = list = new List<SoundShotFacts>();
                list.Add(loaded.Facts);
            }
            foreach (var (tag, list) in perTag) _byTag.TryAdd(tag, list);
        }
    }

    private static (SoundShotFacts Facts, string? Tag)? LoadStep(RecordSource records, FormKey? step)
    {
        if (step is not { } key || records.Winner(key) is not { } footstep) return null;
        var info = records.Environment.Footstep(footstep);
        if (info.ImpactSet is not { } impactKey || records.Winner(impactKey) is not { } impactSet) return null;
        var impact = records.Link(impactSet, "IPDS\\Impact");
        var sound = impact is { } i ? records.Link(i, "IPCT\\Sound1") : null;
        return SoundFacts(records, sound) is { } facts ? (facts, info.Tag) : null;
    }

    private static SoundShotFacts? SoundFacts(RecordSource records, Record? sound)
    {
        if (sound is not { } record) return null;
        var descriptor = records.Environment.Info(record).Signature == "SOUN"
            ? records.Link(record, "SOUN\\SoundDescriptor") : record;
        return descriptor is { } sndr ? SoundDescriptors.Read(records, sndr) : null;
    }

}

public sealed class AnimationSounds(Func<string, Node3D?> nodeOf) : IAnimationEventConsumer
{
    public void Handle(ClassifiedAnimationEvent raised)
    {
        if (raised.Kind == AnimationEventKind.SoundPlay)
        {
            if (nodeOf(raised.RefKey) is { } speaker) ActorSounds.PlayEditorId(speaker, raised.Argument);
            return;
        }
        if (CellAudio.Current is not { } audio || !audio.HasStep(raised.Name)) return;
        if (IsPlayer(raised.RefKey)) audio.PlayStep(raised.Name, null);
        else if (nodeOf(raised.RefKey) is { } walker) audio.PlayStep(raised.Name, walker);
    }

    private static bool IsPlayer(string refKey) => string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase);
}
}
