namespace OpenCommonwealth
{
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

public partial class CellAudio : Node
{
    private const string NodeName = "CellAudio";

    private AudioStreamPlayer? _ambience;
    private ChunkedStreamPlayer? _streamedAmbience;
    private string? _ambientPath;
    private MusicLifecycle<MusicPlaybackHandle>? _music;
    private FormKey? _musicKey;
    private FormKey? _worldspaceKey;
    private bool _started;
    private bool _footstepsLoaded;
    private readonly List<string> _musicTracks = new();
    private AudioStreamPlayer? _step;
    private PlayerController? _player;
    private readonly List<SoundShotFacts> _steps = new();
    private readonly Dictionary<string, List<SoundShotFacts>> _byTag = new(StringComparer.OrdinalIgnoreCase);
    private readonly RandomNumberGenerator _rng = new();
    private double _sinceStep;
    private long _lastClipStep = -ClipStepQuietMs;
    private CombatMusicRules? _rules;
    private MusicLifecycle<MusicPlaybackHandle>? _combat;
    private MusicHost? _exploreHost;
    private MusicHost? _combatHost;
    private readonly List<string> _combatTracks = new();
    private double _sinceThreatPoll;
    private bool _threatened;
    private AudioStreamPlayer? _weatherAmbience;
    private string? _weatherAmbientKey;
    private MusicLifecycle<MusicPlaybackHandle>? _scripted;
    private ScriptMusicType? _scriptedType;
    private MusicHost? _scriptedHost;
    private static (ScriptMusicType? Type, float Seconds) _scriptedAt;

    private static RecordSource? _cachedFootstepRecords;
    private static AcousticSpaceFacts? _lastSpace;
    private static readonly List<SoundShotFacts> CachedSteps = new();
    private static readonly Dictionary<string, List<SoundShotFacts>> CachedByTag = new(StringComparer.OrdinalIgnoreCase);

    public const long ClipStepQuietMs = 1000;
    private const float MinStepSpeed = 0.5f;
    private const float MusicBaseDb = -8f;
    private const float CalmSeconds = 8f;
    private const float DefaultFadeSeconds = 3f;
    private const double ThreatPollSeconds = 0.25;

    public static CellAudio? Current { get; private set; }

    public FormKey? SurfaceWorldspace { get; private set; }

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

    public bool TransitionTo(Node cellRoot, PlayerController? player, string? worldspaceKey = null)
    {
        if (!cellRoot.HasMeta(CellCompiler.CellFormKeyMetadata)) return false;
        if (!GameLoader.TryParseKey(cellRoot.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), out var key)) return false;
        if (player is not null) _player = player;
        FormKey? wrld = !string.IsNullOrWhiteSpace(worldspaceKey) && GameLoader.TryParseKey(worldspaceKey, out var parsed)
            ? parsed
            : _worldspaceKey;
        Start(key, wrld);
        return true;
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
        if (what != NotificationPredelete) return;
        _streamedAmbience?.Stop();
        _streamedAmbience = null;
        _music?.Stop();
        _combat?.Stop();
        _scripted?.Stop();
        _rng.Dispose();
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
        else if (!IsInstanceValid(source) || !source.IsInsideTree()) return;
        Vector3? at = source is not null
            ? source.GlobalPosition
            : _player is not null && IsInstanceValid(_player) && _player.IsInsideTree() ? _player.GlobalPosition : null;
        var facts = at is { } feet ? SurfaceStep(tag, feet, FootstepCategory.Walking) : null;
        Sound(facts ?? streams[_rng.RandiRange(0, streams.Count - 1)], source);
    }

    internal static FormKey? SurfaceAt(Vector3 at) =>
        SurfaceMaterials.At(at, Current?.SurfaceWorldspace, GameWater.Sample(at) is { Valid: true, InWater: true });

    private SoundShotFacts? SurfaceStep(string? tag, Vector3 feet, FootstepCategory category)
    {
        var picked = SurfaceStepFacts(tag, feet, category);
        return picked?.Facts;
    }

    private (SoundShotFacts Facts, double? SoundLevel)? SurfaceStepFacts(string? tag, Vector3 feet, FootstepCategory category)
    {
        if (SurfaceAt(feet) is not { } material || FootstepSets.WithLevel(material, category) is not { } steps) return null;
        int matchCount = 0;
        for (int i = 0; i < steps.Count; i++)
            if (tag is null || string.Equals(steps[i].Tag, tag, StringComparison.OrdinalIgnoreCase)) matchCount++;
        if (matchCount == 0) return null;
        int pick = _rng.RandiRange(0, matchCount - 1);
        for (int i = 0; i < steps.Count; i++)
        {
            if (tag is not null && !string.Equals(steps[i].Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
            if (pick-- == 0) return (steps[i].Facts, steps[i].SoundLevel);
        }
        return null;
    }

    public void PlayEdge(FootstepCategory category, Vector3 feet)
    {
        var picked = SurfaceStepFacts(null, feet, category);
        if (picked is { } row) Sound(row.Facts, null);
    }

    private bool PlayerStepping() => _player is { } player && IsInstanceValid(player) && player.IsGrounded && player.PlanarSpeed >= MinStepSpeed;

    private void Sound(SoundShotFacts facts, Node3D? source)
    {
        if (SoundDescriptors.Plan(facts) is not { } shot || GameAudio.Load(shot.File, false) is not { } stream) return;
        var pitch = shot.Pitch;
        if (source is { } walker)
        {
            if (IsInstanceValid(walker)) ActorSounds.Play(walker, stream, -10f + shot.VolumeDb, pitch);
            return;
        }
        if (_step is null || !IsInstanceValid(_step)) _step = NewPlayer(-10f, MixBuses.Effects);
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
        if (records.Winner(cellKey) is not { } cell) { GD.PushWarning($"[Audio] cell {cellKey} not in the load order."); return; }
        var info = records.Environment.Cell(cell);
        var resolvedWorld = info.Worldspace ?? worldspaceKey ?? _worldspaceKey;
        _worldspaceKey = resolvedWorld;
        var regions = CollectCellRegions(records, cell, resolvedWorld);
        bool wasStarted = _started;
        var space = AcousticSpaceOf(records, info.AcousticSpace);
        bool spaceChanged = EnterAcousticSpace(space, wasStarted);
        bool ambientChanged = ApplyCellAmbience(records, space, regions, wasStarted, out var ambient);
        var musicKey = ResolveCellMusicKey(records, info, regions, resolvedWorld);
        bool musicChanged = ApplyCellMusic(records, musicKey, wasStarted, out var music);
        SurfaceWorldspace = info.Grid is null ? null : resolvedWorld;
        if (SurfaceWorldspace is { } surfaceWorld) SurfaceMaterials.Warm(surfaceWorld);
        InitCombatMusic(records, musicKey);
        EnsureFootsteps(records);
        _started = true;
        if (!wasStarted || spaceChanged || ambientChanged || musicChanged)
            LogCellStart(cellKey, space, ambient, music, musicChanged, regions.Count);
    }

    private bool EnterAcousticSpace(AcousticSpaceFacts? space, bool wasStarted)
    {
        bool interiorChanged = _lastSpace is not null && space is not null && _lastSpace.IsInterior != space.IsInterior;
        bool spaceChanged = AcousticSpaceState.Shared.Enter(space) || !wasStarted || interiorChanged;
        if (!spaceChanged && _lastSpace is not null && space is null) spaceChanged = false;
        _lastSpace = space;
        if (spaceChanged) ApplyAcousticSpace(space);
        return spaceChanged;
    }

    private void EnsureFootsteps(RecordSource records)
    {
        if (_footstepsLoaded) return;
        LoadFootsteps(records);
        _footstepsLoaded = true;
    }

    private void LogCellStart(FormKey cellKey, AcousticSpaceFacts? space, string? ambient, string? music, bool musicChanged, int regionCount)
    {
        GD.Print($"[Audio] {cellKey}: space={space?.Key ?? "none"} reverb={(space?.Reverb is null ? "off" : "on")} ambience={ambient ?? "none"} music={music ?? (musicChanged ? "none" : "kept")} tracks={_musicTracks.Count} regions={regionCount} footsteps={_steps.Count} stepTags={_byTag.Count}");
    }

    private List<FormKey> CollectCellRegions(RecordSource records, Record cell, FormKey? resolvedWorld)
    {
        var regions = new List<FormKey>();
        foreach (var reg in records.Environment.CellRegions(cell))
            if (reg is { } k && !regions.Contains(k)) regions.Add(k);
        if (resolvedWorld is not { } wrldPosKey || _player is null) return regions;
        float fo4X = (float)(_player.GlobalPosition.X / WorldScale.Fo4ToGodot);
        float fo4Y = (float)(-_player.GlobalPosition.Z / WorldScale.Fo4ToGodot);
        foreach (var reg in records.Environment.RegionsAt(wrldPosKey, fo4X, fo4Y))
            if (reg is { } k && !regions.Contains(k)) regions.Add(k);
        return regions;
    }

    private static float ExteriorWeatherDb(AcousticSpaceFacts? space) =>
        space is { IsInterior: false } ? (float)AcousticSpaceState.Shared.ExteriorWeatherAttenuationDb : 0f;

    private bool ApplyCellAmbience(RecordSource records, AcousticSpaceFacts? space, List<FormKey> regions, bool wasStarted, out string? ambient)
    {
        var spaceShot = ResolveAmbienceShot(records, space, regions);
        ambient = _ambientPath;
        float ambienceDb = CellAudioTransition.AmbienceVolumeDb(spaceShot) + ExteriorWeatherDb(space);
        bool hasLiveAmbience = HasLiveAmbience();
        bool ambientChanged = CellAudioTransition.ShouldSwitchTrack(wasStarted, _ambientPath, spaceShot?.File, hasLiveAmbience);
        UpdateAmbiencePlayer(spaceShot, ambienceDb, ambientChanged, ref ambient);
        return ambientChanged;
    }

    private bool HasLiveAmbience() =>
        (_ambience is not null && GodotObject.IsInstanceValid(_ambience) && _ambience.Playing)
        || (_streamedAmbience is not null && GodotObject.IsInstanceValid(_streamedAmbience) && _streamedAmbience.Playing);

    private SoundShot? ResolveAmbienceShot(RecordSource records, AcousticSpaceFacts? space, List<FormKey> regions)
    {
        if (space?.LoopingSound is not { } loopKey) return RegionAmbienceShot(records, regions);
        if (!GameLoader.TryParseKey(loopKey, out var loopForm) || records.Winner(loopForm) is not { } loopSound) return null;
        return SoundDescriptors.Read(records, loopSound) is { } loopFacts ? SoundDescriptors.Plan(loopFacts) : null;
    }

    private void UpdateAmbiencePlayer(SoundShot? spaceShot, float ambienceDb, bool ambientChanged, ref string? ambient)
    {
        float pitch = spaceShot?.Pitch ?? 1f;
        if (ambientChanged)
        {
            StopAmbiencePlayers();
            _ambientPath = spaceShot?.File;
            _streamedAmbience = PlayStreamed(_ambientPath, loop: true, volumeDb: ambienceDb, bus: MixBuses.Effects, out ambient);
            if (_streamedAmbience is not null)
            {
                _streamedAmbience.PitchScale = pitch;
                return;
            }
            _ambience = Play(_ambientPath, loop: true, volumeDb: ambienceDb, bus: MixBuses.Effects, out ambient);
            if (_ambience is not null) _ambience.PitchScale = pitch;
            return;
        }
        if (_streamedAmbience is not null && GodotObject.IsInstanceValid(_streamedAmbience))
        {
            _streamedAmbience.VolumeDb = ambienceDb;
            _streamedAmbience.PitchScale = pitch;
            return;
        }
        if (_ambience is not null && GodotObject.IsInstanceValid(_ambience))
        {
            _ambience.VolumeDb = ambienceDb;
            _ambience.PitchScale = pitch;
        }
    }

    private void StopAmbiencePlayers()
    {
        if (_ambience is not null && GodotObject.IsInstanceValid(_ambience))
        {
            _ambience.Stop();
            _ambience.QueueFree();
        }
        _ambience = null;
        _streamedAmbience?.Stop();
        _streamedAmbience = null;
    }

    private FormKey? ResolveCellMusicKey(RecordSource records, CellInfo info, List<FormKey> regions, FormKey? resolvedWorld)
    {
        var musicKey = info.MusicType ?? LocationMusic(records, info.Location) ?? RegionMusic(records, regions);
        if (musicKey == null && resolvedWorld is { } wrldKey && records.Winner(wrldKey) is { } wrld)
            musicKey = records.LinkKey(wrld, "WRLD\\Music");
        return musicKey;
    }

    private bool ApplyCellMusic(RecordSource records, FormKey? musicKey, bool wasStarted, out string? music)
    {
        music = null;
        bool musicChanged = CellAudioTransition.ShouldSwitchMusicKey(wasStarted, _musicKey?.ToString(), musicKey?.ToString());
        if (!musicChanged) return false;
        _musicKey = musicKey;
        _musicTracks.Clear();
        _musicTracks.AddRange(MusicPaths(records, musicKey));
        BeginMusic(out music);
        return true;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (GetTree() is not { Paused: false } || _player is null || !IsInstanceValid(_player) || !_player.IsInsideTree() || _steps.Count == 0) return;
        if (!PlayerStepping()) { _sinceStep = 1.0; return; }
        if ((long)Time.GetTicksMsec() - _lastClipStep < ClipStepQuietMs) { _sinceStep = 0; return; }
        var category = FootstepRules.CategoryOf(_player.IsCrouching, _player.IsSprinting, _player.IsWalking);
        _sinceStep += delta;
        if (_sinceStep < FootstepRules.IntervalSeconds(category)) return;
        _sinceStep = 0;
        Sound(SurfaceStep(null, _player.GlobalPosition, category) ?? _steps[_rng.RandiRange(0, _steps.Count - 1)], null);
    }

    public override void _Process(double delta)
    {
        FollowScriptMusic();
        PollWeatherAmbient();
        if (_rules is not { } rules || !_started || GetTree() is not { Paused: false }) return;
        _sinceThreatPoll += delta;
        if (_sinceThreatPoll >= ThreatPollSeconds)
        {
            _sinceThreatPoll = 0;
            _threatened = CombatThreat.PlayerTargeted();
        }
        var raised = rules.Step((float)delta, _threatened);
        if ((raised & CombatMusicEvents.CombatStarted) != 0 && _combatTracks.Count > 0)
        {
            _combatHost = new MusicHost(this, _combatTracks, () => Audible(rules.CombatGain));
            _combat = new MusicLifecycle<MusicPlaybackHandle>(_combatTracks.Count, _combatHost);
            _combat.Start(Random.Shared.Next(_combatTracks.Count));
        }
        if ((raised & CombatMusicEvents.CombatReleased) != 0)
        {
            _combat?.Stop();
            _combat = null;
            _combatHost = null;
        }
        _exploreHost?.Apply(Audible(rules.ExploreGain));
        _combatHost?.Apply(Audible(rules.CombatGain));
    }

    public static bool SetScriptMusic(string musicTypeKey, bool active)
    {
        if (!active)
        {
            ScriptMusic.Shared.Remove(musicTypeKey);
            return true;
        }
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(musicTypeKey, out var key)) return false;
        if (!PlayRecordAccess.TryReadActiveRecords(records => ScriptMusicOf(records, musicTypeKey, key), out var type,
                e => GD.PushWarning($"[Audio] script music {musicTypeKey}: {e.Message}")) || type is null)
            return false;
        ScriptMusic.Shared.Add(type);
        return true;
    }

    private static ScriptMusicType? ScriptMusicOf(RecordSource records, string name, FormKey key)
    {
        if (records.Winner(key) is not { } record || MusicPaths(records, key) is not { Count: > 0 } tracks) return null;
        var facts = records.Environment.MusicType(record);
        bool once = ((facts.Flags ?? 0) & ScriptMusic.PlaysOneSelectionFlag) != 0;
        return new ScriptMusicType(name, facts.Priority ?? ushort.MaxValue, once, tracks);
    }

    private void FollowScriptMusic()
    {
        var wanted = Current is null || ReferenceEquals(Current, this) ? ScriptMusic.Shared.Top : null;
        if (ReferenceEquals(wanted, _scriptedType))
        {
            if (wanted is not null && _scriptedHost?.Position is { } seconds) _scriptedAt = (wanted, seconds);
            return;
        }
        _scriptedType = wanted;
        _scripted?.Stop();
        _scripted = null;
        _scriptedHost = null;
        if (wanted is not null)
        {
            _scriptedHost = new MusicHost(this, wanted.Tracks, () => 1f, () => ScriptMusic.Shared.Remove(wanted.Key));
            _scripted = new MusicLifecycle<MusicPlaybackHandle>(wanted.Tracks.Count, _scriptedHost) { PlaysOnce = wanted.PlaysOnce };
            _scripted.Start(Random.Shared.Next(wanted.Tracks.Count));
            if (ReferenceEquals(_scriptedAt.Type, wanted)) _scriptedHost.Seek(_scriptedAt.Seconds);
            GD.Print($"[Audio] script music {wanted.Key}: {_scriptedHost.Selected ?? "no playable track"}");
        }
        _exploreHost?.Apply(Audible(_rules?.ExploreGain ?? 1f));
        _combatHost?.Apply(Audible(_rules?.CombatGain ?? 0f));
    }

    private static float Audible(float gain) => ScriptMusic.Shared.Top is null ? gain : 0f;

    private void PollWeatherAmbient()
    {
        var controller = Lighting.EnvironmentController.Active;
        string? key = controller is not null && controller.TryGetCurrentWeatherKey(out var found) ? found : null;
        if (string.Equals(key, _weatherAmbientKey, StringComparison.OrdinalIgnoreCase)) return;
        if (_weatherAmbientKey is not null && key is null) StopWeatherAmbient();
        _weatherAmbientKey = key;
        if (key is not null) StartWeatherAmbient(key);
    }

    private void StartWeatherAmbient(string weatherKey)
    {
        StopWeatherAmbient();
        if (WeatherSounds.FactsOf(weatherKey, WeatherSfxCue.Ambient) is not { } facts) return;
        if (SoundDescriptors.Plan(facts) is not { } shot || GameAudio.Load(shot.File, true) is not { } stream) return;
        _weatherAmbience = NewPlayer(-12f + shot.VolumeDb, MixBuses.Effects);
        _weatherAmbience.Stream = stream;
        _weatherAmbience.PitchScale = shot.Pitch;
        _weatherAmbience.Play();
        if (!_weatherAmbience.Playing) StopWeatherAmbient();
    }

    private void StopWeatherAmbient()
    {
        if (_weatherAmbience is { } player && GodotObject.IsInstanceValid(player))
        {
            player.Stop();
            player.QueueFree();
        }
        _weatherAmbience = null;
    }

    private void InitCombatMusic(RecordSource records, FormKey? exploreKey)
    {
        if (_rules is { } known)
        {
            known.ExploreFadeSeconds = FadeOf(records, exploreKey) ?? DefaultFadeSeconds;
            return;
        }
        var dobj = records.WinnersOf("DOBJ").Cast<Record?>().FirstOrDefault();
        if (dobj is not { } defaults || records.Environment.DefaultObjectManager(defaults)?.Find("BTMS") is not { } combatKey) return;
        _combatTracks.Clear();
        _combatTracks.AddRange(MusicPaths(records, combatKey));
        if (_combatTracks.Count == 0) return;
        _rules = new CombatMusicRules(FadeOf(records, combatKey) ?? DefaultFadeSeconds, FadeOf(records, exploreKey) ?? DefaultFadeSeconds, CalmSeconds);
    }

    private static float? FadeOf(RecordSource records, FormKey? music) =>
        music is { } key && records.Winner(key) is { } record ? records.Environment.MusicType(record).FadeDuration : null;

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

    private ChunkedStreamPlayer? PlayStreamed(string? path, bool loop, float volumeDb, string bus, out string? played)
    {
        played = null;
        if (path is null) return null;
        try
        {
            var streamer = ChunkedStreamPlayer.Play(this, path, loop, volumeDb, bus);
            if (streamer is null) return null;
            played = path;
            return streamer;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Audio] {path}: {e.Message}");
            return null;
        }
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
            if (records.Winner(key) is { } reg && SoundDescriptors.ReadSound(records, records.Link(reg, "REGN\\Sound")) is { } facts)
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
        if (space is not { } key) return null;
        return AcousticRecords.Of(new RadicleRecordReader(records), key.ToString());
    }

    internal static void ApplyAcousticSpace(AcousticSpaceFacts? space) => AcousticReverb.Apply(space?.Reverb is { } reverb ? ReverbMix.From(reverb) : null);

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
        var host = new MusicHost(this, _musicTracks, () => Audible(_rules?.ExploreGain ?? 1f));
        _exploreHost = host;
        _music = new MusicLifecycle<MusicPlaybackHandle>(_musicTracks.Count, host);
        _music.Start(Random.Shared.Next(_musicTracks.Count));
        played = host.Selected;
    }

    private sealed class MusicHost : IMusicLifecycleHost<MusicPlaybackHandle>
    {
        private readonly CellAudio _owner;
        private readonly IReadOnlyList<string> _tracks;
        private readonly Func<float> _gain;
        private readonly Action? _ended;

        public MusicHost(CellAudio owner, IReadOnlyList<string> tracks, Func<float> gain, Action? ended = null)
        {
            _owner = owner;
            _tracks = tracks;
            _gain = gain;
            _ended = ended;
        }

        public string? Selected { get; private set; }
        private MusicPlaybackHandle? _current;

        public MusicPlaybackHandle? Play(int index)
        {
            var path = _tracks[index];
            var streamer = _owner.PlayStreamed(path, loop: false, volumeDb: CombatMusicRules.VolumeDb(MusicBaseDb, _gain()),
                bus: MixBuses.Music, out var selected);
            if (streamer is not null)
            {
                Selected = selected;
                _current = MusicPlaybackHandle.Streamed(streamer);
                return _current;
            }
            var player = _owner.Play(path, loop: false, volumeDb: CombatMusicRules.VolumeDb(MusicBaseDb, _gain()),
                bus: MixBuses.Music, out selected);
            Selected = selected;
            _current = player is null ? null : MusicPlaybackHandle.Cached(player);
            return _current;
        }

        public float? Position => _current?.PositionSeconds;

        public void Seek(float seconds)
        {
            if (_current is { } player) player.Seek(seconds);
        }

        public void Apply(float level)
        {
            if (_current is not null) _current.VolumeDb = CombatMusicRules.VolumeDb(MusicBaseDb, level);
        }

        public void Subscribe(MusicPlaybackHandle player, IMusicFinishedListener listener) => player.Subscribe(listener);
        public void Unsubscribe(MusicPlaybackHandle player, IMusicFinishedListener listener) => player.Unsubscribe(listener);
        public void Release(MusicPlaybackHandle player)
        {
            if (ReferenceEquals(_current, player)) _current = null;
            player.Release();
        }
        public void Exhausted()
        {
            if (_ended is null) GD.PushWarning("[Audio] no candidate music track could start playback.");
            else _ended();
        }
    }

    private void LoadFootsteps(RecordSource records)
    {
        if (!ReferenceEquals(_cachedFootstepRecords, records))
        {
            CachedSteps.Clear();
            CachedByTag.Clear();
            var found = records.FindEditorId("DefaultFootstepSet", "FSTS") ?? records.WinnersOf("FSTS").Cast<Record?>().FirstOrDefault();
            if (found is { } set)
            {
                var typed = records.Environment.FootstepSet(set);
                var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
                var sounds = new OpenCommonwealth.Services.Ui.Records.SurfaceImpactSounds(reader);
                var categories = GaitSteps(sounds, typed.Walking, typed.Running, typed.Sprinting, typed.Sneaking);
                for (int i = 0; i < categories.Count; i++)
                {
                    var perTag = new Dictionary<string, List<SoundShotFacts>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var step in categories[i])
                    {
                        if (LoadStep(records, step) is not { } loaded) continue;
                        if (i == 0) CachedSteps.Add(loaded.Facts);
                        if (loaded.Tag is not { Length: > 0 } tag) continue;
                        if (!perTag.TryGetValue(tag, out var list)) perTag[tag] = list = new List<SoundShotFacts>();
                        list.Add(loaded.Facts);
                    }
                    foreach (var (tag, list) in perTag) CachedByTag.TryAdd(tag, list);
                }
            }
            _cachedFootstepRecords = records;
        }
        _steps.Clear();
        _steps.AddRange(CachedSteps);
        _byTag.Clear();
        foreach (var (tag, list) in CachedByTag) _byTag[tag] = list;
    }

    private static IReadOnlyList<IReadOnlyList<FormKey?>> GaitSteps(OpenCommonwealth.Services.Ui.Records.SurfaceImpactSounds sounds, IReadOnlyList<FormKey?> walking, IReadOnlyList<FormKey?> running, IReadOnlyList<FormKey?> sprinting, IReadOnlyList<FormKey?> sneaking)
    {
        var rows = new List<IReadOnlyList<FormKey?>>
        {
            walking, running, sprinting, sneaking,
        };
        foreach (var category in new[] { FootstepCategory.Jumping, FootstepCategory.Landing })
        {
            var extra = sounds.StepsFor(null, category).Select(row => ParseKey(row.Step)).ToList();
            rows.Add(extra);
        }
        return rows;
    }

    private static FormKey? ParseKey(string key) => GameLoader.TryParseKey(key, out var form) ? form : null;

    private static (SoundShotFacts Facts, string? Tag)? LoadStep(RecordSource records, FormKey? step)
    {
        if (step is not { } key || records.Winner(key) is not { } footstep) return null;
        var info = records.Environment.Footstep(footstep);
        if (info.ImpactSet is not { } impactKey || records.Winner(impactKey) is not { } impactSet) return null;
        var impact = records.Link(impactSet, "IPDS\\Impact");
        var sound = impact is { } i ? records.Link(i, "IPCT\\Sound1") : null;
        return SoundDescriptors.ReadSound(records, sound) is { } facts ? (facts, info.Tag) : null;
    }

}

public sealed class AnimationSounds : IAnimationEventConsumer
{
    private readonly Func<string, Node3D?> _nodeOf;

    public AnimationSounds(Func<string, Node3D?> nodeOf)
    {
        _nodeOf = nodeOf;
    }

    public void Handle(ClassifiedAnimationEvent raised)
    {
        if (raised.Kind == AnimationEventKind.SoundPlay)
        {
            if (_nodeOf(raised.RefKey) is { } speaker && GodotObject.IsInstanceValid(speaker)) ActorSounds.PlayEditorId(speaker, raised.Argument);
            return;
        }
        if (CellAudio.Current is not { } audio || !GodotObject.IsInstanceValid(audio) || !audio.HasStep(raised.Name)) return;
        if (IsPlayerRef(raised.RefKey)) audio.PlayStep(raised.Name, null);
        else if (_nodeOf(raised.RefKey) is { } walker && GodotObject.IsInstanceValid(walker)) audio.PlayStep(raised.Name, walker);
    }

    private static bool IsPlayerRef(string refKey) => string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase);
}
}
