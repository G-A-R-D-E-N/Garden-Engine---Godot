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
using System.Threading;
using System.Threading.Tasks;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

public partial class CellAudio : Node
{
    private const string NodeName = "CellAudio";
    private DynamicMusicHost? _dynamicMusic;

    private bool DynamicMusicActive => _dynamicMusic is not null && GodotObject.IsInstanceValid(_dynamicMusic);

    private MusicLifecycle<MusicPlaybackHandle>? _music;
    private string? _musicKey;
    private string? _worldspaceKey;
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
    private readonly WeatherAmbience _weather = new();
    private Cue _scripted;
    private Cue _stinger;
    private static (ScriptMusicType? Type, float Seconds) _scriptedAt;
    private static (ScriptMusicType? Type, float Seconds) _stingerAt;
    private int _startGeneration;

    private static AcousticSpaceFacts? _lastSpace;

    public const long ClipStepQuietMs = 1000;
    private const float MinStepSpeed = 0.5f;
    private const float MusicBaseDb = -8f;
    private const float CalmSeconds = 8f;
    private const double ThreatPollSeconds = 0.25;

    public static CellAudio? Current { get; private set; }

    public string? SurfaceWorldspace { get; private set; }

    public static CellAudio? Attach(Node parent, Node cellRoot, PlayerController? player, string? worldspaceKey = null)
    {
        if (!cellRoot.HasMeta(CellCompiler.CellFormKeyMetadata)) return null;
        var key = CellAudioDoorway.Normalize(cellRoot.GetMeta(CellCompiler.CellFormKeyMetadata).AsString());
        if (key is null) return null;
        var wrld = CellAudioDoorway.Normalize(worldspaceKey);
        var audio = new CellAudio { Name = NodeName, ProcessMode = ProcessModeEnum.Always, _player = player };
        parent.AddChild(audio);
        audio.Start(key, wrld);
        return audio;
    }

    public bool TransitionTo(Node cellRoot, PlayerController? player, string? worldspaceKey = null)
    {
        if (!cellRoot.HasMeta(CellCompiler.CellFormKeyMetadata)) return false;
        var key = CellAudioDoorway.Normalize(cellRoot.GetMeta(CellCompiler.CellFormKeyMetadata).AsString());
        if (key is null) return false;
        if (player is not null) _player = player;
        var wrld = CellAudioDoorway.Normalize(worldspaceKey) ?? _worldspaceKey;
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
        Interlocked.Increment(ref _startGeneration);
        if (!ReferenceEquals(Current, this)) return;
        Current = null;
        AmbientSoundscape.Shared.Silence();
        if (AcousticSpaceState.Shared.Leave()) AcousticReverb.Apply(null);
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        Interlocked.Increment(ref _startGeneration);
        _music?.Stop();
        _combat?.Stop();
        _scripted.Playing?.Stop();
        _stinger.Playing?.Stop();
        if (_dynamicMusic is not null && GodotObject.IsInstanceValid(_dynamicMusic)) _dynamicMusic.QueueFree();
        _dynamicMusic = null;
        _rng.Dispose();
    }

    public void PlayStep(string tag, Node3D? source, ActorIdentity? walker = null)
    {
        if (source is null ? !PlayerStepping() : !IsInstanceValid(source) || !source.IsInsideTree()) return;
        var set = source is null ? PlayerFootstepSet() : walker is null ? null : ActorFootsteps.OfNpc(walker);
        var gait = StepGait(source, set);
        List<SoundShotFacts>? streams = null;
        if (set is null)
        {
            if (!_byTag.TryGetValue(tag, out streams) || streams.Count == 0) return;
        }
        else if (FootstepRules.ListedCategory(gait, listed => FootstepSets.HasTag(set, tag, listed)) is { } found) gait = found;
        else return;
        var played = StepPosition(source) is { } feet && SurfaceStep(tag, feet, gait, set) is { } surface && Sound(surface, source);
        if (!played && streams is not null) played = Sound(streams[_rng.RandiRange(0, streams.Count - 1)], source);
        if (played && source is null) _lastClipStep = (long)Time.GetTicksMsec();
    }

    private FootstepCategory StepGait(Node3D? source, string? set)
    {
        if (source is null)
            return _player is { } walking && IsInstanceValid(walking)
                ? FootstepRules.CategoryOf(walking.IsCrouching, walking.IsSprinting, walking.IsWalking)
                : FootstepCategory.Walking;
        return set is not null && source.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.State == NpcLocoState.Run
            ? FootstepCategory.Running : FootstepCategory.Walking;
    }

    private Vector3? StepPosition(Node3D? source) => source is not null
        ? source.GlobalPosition
        : _player is not null && IsInstanceValid(_player) && _player.IsInsideTree() ? _player.GlobalPosition : null;

    private string? PlayerFootstepSet() => _player is { } player && IsInstanceValid(player)
        ? (player.ArmorSession?.Occupied is { } frame ? ActorFootsteps.OfPowerArmor(frame) : null)
            ?? ActorFootsteps.OfPlayer(player.Equipment.Armor.Select(piece => piece.Id))
        : null;

    internal static string? SurfaceAt(Vector3 at) =>
        SurfaceMaterials.AtKey(at, Current?.SurfaceWorldspace, GameWater.Sample(at) is { Valid: true, InWater: true });

    internal static string? ImpactSurfaceAt(Vector3 from, Vector3 at) =>
        SurfaceOf(Current?.GetViewport() is { } view ? FloorMaterials.Struck(view.FindWorld3D(), from, at) : null, at);

    private static string? SurfaceOf(MeshSurface? mesh, Vector3 at) =>
        mesh is { } struck && GameWater.Sample(at) is not { Valid: true, InWater: true } ? struck.Material : SurfaceAt(at);

    private SoundShotFacts? SurfaceStep(string? tag, Vector3 feet, FootstepCategory category, string? set)
    {
        var material = SurfaceOf(FloorMaterials.Under(GetViewport().FindWorld3D(), feet), feet);
        if (FootstepSets.For(set, material, category) is not { } steps) return null;
        bool Fits(string? row) => tag is null
            ? FootstepRules.TagFits(category, row)
            : string.Equals(row, tag, StringComparison.OrdinalIgnoreCase);
        int matchCount = 0;
        for (int i = 0; i < steps.Count; i++)
            if (Fits(steps[i].Tag)) matchCount++;
        bool any = matchCount == 0 && tag is null && FootstepRules.MayUseAnyTag(category);
        if (any) matchCount = steps.Count;
        if (matchCount == 0) return null;
        int pick = _rng.RandiRange(0, matchCount - 1);
        for (int i = 0; i < steps.Count; i++)
        {
            if (!any && !Fits(steps[i].Tag)) continue;
            if (pick-- == 0) return steps[i].Facts;
        }
        return null;
    }

    public void PlayEdge(FootstepCategory category, Vector3 feet)
    {
        if (SurfaceStep(null, feet, category, PlayerFootstepSet()) is { } facts) Sound(facts, null);
    }

    private bool PlayerStepping() => _player is { } player && IsInstanceValid(player) && player.IsGrounded && player.PlanarSpeed >= MinStepSpeed;

    private bool Sound(SoundShotFacts facts, Node3D? source)
    {
        if (facts.WithoutRateOnly() is not { } playable) return !SoundDescriptors.GatesAllow(facts);
        if (SoundDescriptors.Plan(playable) is not { } shot) return true;
        if (GameAudio.Load(shot.File, false) is not { } stream) return false;
        var pitch = shot.Pitch;
        if (source is { } walker)
        {
            if (IsInstanceValid(walker)) ActorSounds.Play(walker, stream, -10f + shot.VolumeDb, pitch);
            return true;
        }
        if (_step is null || !IsInstanceValid(_step)) _step = NewPlayer(-10f, MixBuses.Effects);
        _step.VolumeDb = -10f + shot.VolumeDb;
        _step.Stream = stream;
        _step.PitchScale = pitch;
        _step.Play();
        return true;
    }

    public void Start(string cellKey, string? worldspaceKey = null)
    {
        int gen = Interlocked.Increment(ref _startGeneration);
        var worldHint = worldspaceKey ?? _worldspaceKey;
        Vector3? playerPos = _player is not null && IsInstanceValid(_player) && _player.IsInsideTree() ? _player.GlobalPosition : null;
        var request = new CellAudioStartRequest
        {
            Generation = gen,
            CellKey = cellKey,
            WorldHint = worldHint,
            PlayerPos = playerPos,
            WasStarted = _started,
            CurrentMusicKey = _music is null ? null : _musicKey,
            NeedFootsteps = !_footstepsLoaded,
            NeedCombatTracks = _rules is null,
        };
        _ = Task.Run(() => RunBackgroundStart(request));
    }

    private bool IsStaleGeneration(int generation) => Volatile.Read(ref _startGeneration) != generation;

    private void RunBackgroundStart(CellAudioStartRequest request)
    {
        try
        {
            if (IsStaleGeneration(request.Generation)) return;
            var outcome = CellAudioPreparation.Prepare(request, IsStaleGeneration);
            if (IsStaleGeneration(request.Generation)) return;
            Callable.From(() => ApplyPreparedStart(request.Generation, request.CellKey, outcome)).CallDeferred();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            DeferStartFailure(request.Generation, e);
        }
    }

    private void DeferStartFailure(int generation, Exception error)
    {
        if (IsStaleGeneration(generation)) return;
        try
        {
            Callable.From(() => ApplyStartFailure(generation, error)).CallDeferred();
        }
        catch (Exception deferError) when (deferError is not OutOfMemoryException)
        {
            if (!IsStaleGeneration(generation)) EngineLiveState.Readiness.Fail(Subsystem.Audio, error);
            TryPushWarning($"[Audio] defer cell audio failure failed: {deferError.Message}; original: {error.Message}");
        }
    }

    private void ApplyStartFailure(int generation, Exception error)
    {
        if (IsStaleGeneration(generation) || !IsInstanceValid(this) || !IsInsideTree()) return;
        ReportStartFailure(error);
    }

    private static void TryPushWarning(string message)
    {
        try { GD.PushWarning(message); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"{message} (GD.PushWarning failed: {e.Message})");
        }
    }

    private void ApplyPreparedStart(int gen, string cellKey, CellAudioStartOutcome outcome)
    {
        var prepared = outcome.Prepared;
        if (IsStaleGeneration(gen) || !IsInstanceValid(this) || !IsInsideTree()) return;
        if (outcome.Error is { } error)
        {
            _pendingExteriorGrid = null;
            _lastPolledExteriorCell = null;
            _lastStartedCellKey = null;
            ReportStartFailure(error);
            return;
        }
        if (outcome.NoLoadOrder)
        {
            _pendingExteriorGrid = null;
            _lastPolledExteriorCell = null;
            _lastStartedCellKey = null;
            GD.PushWarning($"[Audio] cell {cellKey} audio skipped: no active load order.");
            return;
        }
        if (prepared is null)
        {
            _pendingExteriorGrid = null;
            _lastPolledExteriorCell = null;
            _lastStartedCellKey = null;
            GD.PushWarning($"[Audio] cell {cellKey} not in the load order.");
            return;
        }
        ApplyPreparedState(prepared, cellKey);
    }

    private void ApplyPreparedState(PreparedCellAudio prepared, string? cellKey = null)
    {
        try
        {
            _worldspaceKey = prepared.ResolvedWorld;
            bool wasStarted = _started;
            bool spaceChanged = EnterAcousticSpace(prepared.Space, wasStarted);
            bool ambientChanged = AmbientSoundscape.Shared.Want(prepared.Ambient, ExteriorWeatherDb(prepared.Space));
            bool dynamicActive = ApplyPreparedDynamicMusic(prepared.Music);
            string? music = null;
            bool musicChanged = dynamicActive;
            if (!dynamicActive)
                musicChanged = ApplyPreparedMusic(prepared.Music, wasStarted, out music);
            SurfaceWorldspace = prepared.SurfaceWorld;
            if (!dynamicActive)
                ApplyCombatMusic(prepared.Music);
            ApplyFootsteps(prepared.Footsteps);
            _started = true;
            if (!string.IsNullOrWhiteSpace(cellKey)) _lastStartedCellKey = cellKey;
            if (_pendingExteriorGrid is not null)
            {
                _lastPolledExteriorCell = _pendingExteriorGrid;
                _pendingExteriorGrid = null;
            }
            if (!wasStarted || spaceChanged || ambientChanged || musicChanged)
                LogCellStart(prepared, music, musicChanged);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _pendingExteriorGrid = null;
            _lastPolledExteriorCell = null;
            _lastStartedCellKey = null;
            ReportStartFailure(e);
        }
    }

    private static void ReportStartFailure(Exception error)
    {
        GD.PushWarning($"[Audio] cell audio failed: {error.Message}");
        EngineLiveState.Readiness.Fail(Subsystem.Audio, error);
    }

    private void ApplyFootsteps(PreparedCellFootsteps? footsteps)
    {
        if (footsteps is null) return;
        _steps.Clear();
        _steps.AddRange(footsteps.Steps);
        _byTag.Clear();
        foreach (var (tag, list) in footsteps.ByTag) _byTag[tag] = list;
        _footstepsLoaded = true;
    }

    private bool EnterAcousticSpace(AcousticSpaceFacts? space, bool wasStarted)
    {
        bool interiorChanged = _lastSpace is not null && space is not null && _lastSpace.IsInterior != space.IsInterior;
        bool spaceChanged = AcousticSpaceState.Shared.Enter(space) || !wasStarted || interiorChanged;
        if (!spaceChanged && _lastSpace is not null && space is null) spaceChanged = false;
        _lastSpace = space;
        if (spaceChanged) ApplyAcousticSpace(space);
        if (spaceChanged && interiorChanged) RayTracedAudioEngine.Shared.OnSceneOrTeleportReset();
        return spaceChanged;
    }

    private void LogCellStart(PreparedCellAudio prepared, string? music, bool musicChanged)
    {
        GD.Print($"[Audio] {prepared.CellKey}: space={prepared.Space?.Key ?? "none"} reverb={(prepared.Space?.Reverb is null ? "off" : "on")} ambientSounds={prepared.Ambient.Count} music={music ?? (musicChanged ? "none" : "kept")} tracks={_musicTracks.Count} regions={prepared.RegionCount} footsteps={_steps.Count} stepTags={_byTag.Count}");
    }

    private static float ExteriorWeatherDb(AcousticSpaceFacts? space) =>
        space is { IsInterior: false } ? (float)AcousticSpaceState.Shared.ExteriorWeatherAttenuationDb : 0f;

    private bool ApplyPreparedMusic(PreparedCellMusic preparedMusic, bool wasStarted, out string? music)
    {
        music = null;
        bool musicChanged = CellAudioTransition.ShouldSwitchMusicKey(wasStarted, _musicKey, preparedMusic.MusicKey);
        if (!musicChanged) return false;
        _musicKey = preparedMusic.MusicKey;
        _musicTracks.Clear();
        _musicTracks.AddRange(preparedMusic.MusicTracks);
        BeginMusic(out music);
        return true;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (GetTree() is not { Paused: false } || _player is null || !IsInstanceValid(_player) || !_player.IsInsideTree()) return;
        var swimming = _player.IsSwimming;
        if (swimming ? _player.PlanarSpeed < MinStepSpeed : !PlayerStepping()) { _sinceStep = 1.0; return; }
        if ((long)Time.GetTicksMsec() - _lastClipStep < ClipStepQuietMs) { _sinceStep = 0; return; }
        var category = swimming ? FootstepCategory.Swimming : FootstepRules.CategoryOf(_player.IsCrouching, _player.IsSprinting, _player.IsWalking);
        _sinceStep += delta;
        if (_sinceStep < FootstepRules.IntervalSeconds(category)) return;
        _sinceStep = 0;
        var set = PlayerFootstepSet();
        var played = SurfaceStep(null, _player.GlobalPosition, category, set) is { } surface && Sound(surface, null);
        if (!played && set is null && !swimming && _steps.Count > 0) Sound(_steps[_rng.RandiRange(0, _steps.Count - 1)], null);
    }

    private double _sinceExteriorPoll;
    private string? _lastPolledExteriorCell;
    private string? _lastStartedCellKey;

    public override void _Process(double delta)
    {
        AcousticReverb.Step((float)delta);
        PollExteriorAcousticSpace(delta);
        PollWeatherAmbient((float)delta);
        FollowScriptMusic();
        if (DynamicMusicActive && (_music is null || !ScriptMusic.Shared.OnlyStingers)) return;
        if (_rules is not { } rules || !_started || GetTree() is not { Paused: false }) return;
        _sinceThreatPoll += delta;
        if (_sinceThreatPoll >= CombatThreat.MusicPollSeconds(ThreatPollSeconds))
        {
            _sinceThreatPoll = 0;
            _threatened = CombatThreat.PlayerFought();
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

    private string? _pendingExteriorGrid;

    private void PollExteriorAcousticSpace(double delta)
    {
        if (PlayTravelHost.CurrentInteriorCell is not null || _player is null || !IsInstanceValid(_player) || !_player.IsInsideTree())
            return;
        _sinceExteriorPoll += delta;
        if (_sinceExteriorPoll < 0.5) return;
        _sinceExteriorPoll = 0.0;
        var pos = _player.GlobalPosition;
        var cellGrid = new Vector2I(
            (int)Math.Floor(pos.X / OpenCommonwealth.Services.Worldspace.WorldGrid.CellSizeGodot),
            (int)Math.Floor(-pos.Z / OpenCommonwealth.Services.Worldspace.WorldGrid.CellSizeGodot));
        var gridKey = $"{cellGrid.X},{cellGrid.Y}";
        if (gridKey == _lastPolledExteriorCell) return;
        foreach (var streamer in WorldspaceStreamer.InTree)
        {
            if (!GodotObject.IsInstanceValid(streamer) || !streamer.IsInsideTree()) continue;
            var manifest = OpenCommonwealth.Services.Worldspace.WorldspaceManifest.Load(streamer.ManifestPath, out _);
            if (manifest is not null && manifest.CellsByGrid.TryGetValue(cellGrid, out var cellEntry) && !string.IsNullOrWhiteSpace(cellEntry.FormKey))
            {
                if (string.Equals(cellEntry.FormKey, _lastStartedCellKey, StringComparison.OrdinalIgnoreCase))
                {
                    _lastPolledExteriorCell = gridKey;
                }
                else
                {
                    _pendingExteriorGrid = gridKey;
                    Start(cellEntry.FormKey, _worldspaceKey ?? manifest.FormKey);
                }
            }
            break;
        }
    }

    public static bool CombatMusicActive =>
        Current is { } audio && (audio._rules is { Fighting: true } || (audio._dynamicMusic is { } dynamic && GodotObject.IsInstanceValid(dynamic) && dynamic.Director.Fighting));

    public static bool PlayStinger(string editorId, Action unplayable) =>
        GameLoader.HasLoadOrder
        && PlayRecordAccess.TryReadActiveRecords(records => records.FindEditorId(editorId, "MUSC") is { } music ? records.Info(music).FormKey.ToString() : null, out var key,
            e => GD.PushWarning($"[Audio] stinger {editorId}: {e.Message}"))
        && key is not null && SetScriptMusic(key, true, stinger: true, unplayable);

    public static bool SetScriptMusic(string musicTypeKey, bool active) => SetScriptMusic(musicTypeKey, active, stinger: false);

    private static bool SetScriptMusic(string musicTypeKey, bool active, bool stinger, Action? unplayable = null)
    {
        if (!active)
        {
            ScriptMusic.Shared.Remove(musicTypeKey);
            if (Current is { } currentAudio && currentAudio._dynamicMusic is not null) currentAudio._dynamicMusic.RemoveScripted(CellAudioDoorway.Normalize(musicTypeKey) ?? musicTypeKey);
            return true;
        }
        if (!GameLoader.HasLoadOrder) return false;
        var key = CellAudioDoorway.Normalize(musicTypeKey);
        if (key is null) return false;
        if (!PlayRecordAccess.TryReadActiveRecords(records => ScriptMusicOf(records, musicTypeKey, key), out var found,
                e => GD.PushWarning($"[Audio] script music {musicTypeKey}: {e.Message}")) || found is not { } request)
            return false;
        if (stinger)
        {
            var files = request.Facts.Tracks
                .Where(track => DynamicMusicHost.Holds(track.Key) && DynamicMusicHost.Holds(track.PaletteKey))
                .Select(track => track.FilePath).Where(file => file.Length > 0).ToList();
            if (files.Count == 0) return false;
            request.Type = request.Type with { PlaysOnce = true, Stinger = true, Tracks = files, Unplayable = unplayable };
        }
        if (!ScriptMusic.Shared.Admit(stinger, held => string.Equals(CellAudioDoorway.Normalize(held), key, StringComparison.OrdinalIgnoreCase), out var replaced))
            return false;
        if (!stinger && Current is { } audio)
        {
            var host = audio.EnsureDynamicMusic();
            audio.StopLegacyMusic();
            audio.SyncScriptedDirector(host);
            if (!host.AddScripted(request.Facts)) return false;
        }
        if (replaced is not null) ScriptMusic.Shared.Remove(replaced);
        return ScriptMusic.Shared.Add(request.Type) || !stinger;
    }

    private DynamicMusicHost EnsureDynamicMusic()
    {
        if (_dynamicMusic is null || !GodotObject.IsInstanceValid(_dynamicMusic))
            _dynamicMusic = DynamicMusicHost.Attach(this);
        return _dynamicMusic;
    }

    private void StopLegacyMusic()
    {
        _music?.Stop();
        _music = null;
        _exploreHost = null;
        _combat?.Stop();
        _combat = null;
        _combatHost = null;
        _rules?.Reset();
        _threatened = false;
        _scripted.Playing?.Stop();
        _scripted = default;
    }

    private bool ApplyPreparedDynamicMusic(PreparedCellMusic preparedMusic)
    {
        if (preparedMusic.DynamicAmbient is null && preparedMusic.DynamicCombat is null && ScriptMusic.Shared.OnlyStingers)
        {
            if (DynamicMusicActive)
            {
                _dynamicMusic!.SetAmbientType(null);
                _dynamicMusic.SetCombatType(null);
                if (_music is null) _musicKey = null;
            }
            return false;
        }
        StopLegacyMusic();
        var host = EnsureDynamicMusic();
        host.SetAmbientType(preparedMusic.DynamicAmbient);
        host.SetCombatType(preparedMusic.DynamicCombat);
        SyncScriptedDirector(host);
        host.Director.SetThreatened(CombatThreat.PlayerFought());
        return true;
    }

    private void SyncScriptedDirector(DynamicMusicHost host)
    {
        foreach (var type in ScriptMusic.Shared.OldestFirst())
        {
            if (type.Stinger || CellAudioDoorway.Normalize(type.Key) is not { } key) continue;
            if (!PlayRecordAccess.TryReadActiveRecords(records => MusicRecordReader.ReadMusicType(new RadicleRecordReader(records), key), out var facts, e => GD.PushWarning($"[Audio] script music facts {type.Key}: {e.Message}")) || facts is null)
                continue;
            host.AddScripted(facts);
        }
    }

    private static (ScriptMusicType Type, MusicTypeFacts Facts)? ScriptMusicOf(RecordSource records, string name, string key)
    {
        if (CellAudioDoorway.MusicType(records, key) is not { } header
            || MusicRecordReader.ReadMusicType(new RadicleRecordReader(records), key) is not { Tracks.Count: > 0 } facts)
            return null;
        bool once = (header.Flags & ScriptMusic.PlaysOneSelectionFlag) != 0;
        return (new ScriptMusicType(name, header.Priority ?? ushort.MaxValue, once, header.Tracks.ToList()), facts);
    }

    private struct Cue
    {
        public ScriptMusicType? Type;
        public MusicHost? Host;
        public MusicLifecycle<MusicPlaybackHandle>? Playing;
    }

    private void FollowScriptMusic()
    {
        var owns = Current is null || ReferenceEquals(Current, this);
        var changed = Follow(ref _scripted, ref _scriptedAt, owns && !DynamicMusicActive ? ScriptMusic.Shared.Top : null);
        changed |= Follow(ref _stinger, ref _stingerAt, owns ? ScriptMusic.Shared.TopStinger : null);
        if (!changed) return;
        _exploreHost?.Apply(Audible(_rules?.ExploreGain ?? 1f));
        _combatHost?.Apply(Audible(_rules?.CombatGain ?? 0f));
    }

    private bool Follow(ref Cue cue, ref (ScriptMusicType? Type, float Seconds) resume, ScriptMusicType? wanted)
    {
        if (ReferenceEquals(wanted, cue.Type))
        {
            if (wanted is not null && cue.Host?.Position is { } seconds) resume = (wanted, seconds);
            return false;
        }
        cue.Playing?.Stop();
        cue = new Cue { Type = wanted };
        if (wanted is null) return true;
        var host = new MusicHost(this, wanted.Tracks, () => 1f, () => ScriptMusic.Shared.Remove(wanted));
        cue.Host = host;
        cue.Playing = new MusicLifecycle<MusicPlaybackHandle>(wanted.Tracks.Count, host) { PlaysOnce = wanted.PlaysOnce, Unplayable = wanted.Unplayable };
        cue.Playing.Start(Random.Shared.Next(wanted.Tracks.Count));
        if (ReferenceEquals(resume.Type, wanted)) host.Seek(resume.Seconds);
        GD.Print($"[Audio] script music {wanted.Key}: {host.Selected ?? "no playable track"}");
        return true;
    }

    private static float Audible(float gain) => ScriptMusic.Shared.OnlyStingers ? gain : 0f;

    private void PollWeatherAmbient(float deltaSeconds)
    {
        var controller = Lighting.EnvironmentController.Active;
        var fade = controller is not null && controller.TryGetWeatherCrossfade(out var found) ? found : default;
        float exposure = controller is not null && _player is not null && IsInstanceValid(_player)
            ? (float)controller.PrecipitationExposureAt(_player.GlobalPosition) : 1f;
        _weather.Follow(fade, exposure, deltaSeconds, db => NewPlayer(db, MixBuses.Effects));
    }

    private void ApplyCombatMusic(PreparedCellMusic preparedMusic)
    {
        if (_rules is { } known)
        {
            known.ExploreFadeSeconds = preparedMusic.ExploreFadeSeconds;
            return;
        }
        if (preparedMusic.CombatTracks is not { Count: > 0 } || preparedMusic.CombatFadeSeconds is not { } cf) return;
        _combatTracks.Clear();
        _combatTracks.AddRange(preparedMusic.CombatTracks);
        _rules = new CombatMusicRules(cf, preparedMusic.ExploreFadeSeconds, CombatThreat.MusicStopSeconds(CalmSeconds));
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
        if (AudioSpatialPolicy.IsBypassBus(bus))
            AudioRayTelemetry.Shared.RecordNonDiegeticBypass(AudioSpatialPolicy.ClassifyBypassBus(bus));
        var player = new AudioStreamPlayer
        {
            VolumeDb = volumeDb,
            Bus = MixBuses.Of(bus),
            ProcessMode = ProcessModeEnum.Always,
        };
        AddChild(player);
        return player;
    }

    internal static AcousticSpaceFacts? AcousticSpaceOf(RecordSource records, string? space) =>
        CellAudioDoorway.AcousticSpace(records, space);

    internal static void ApplyAcousticSpace(AcousticSpaceFacts? space) => AcousticReverb.Apply(space?.Reverb is { } reverb ? ReverbMix.From(reverb) : null);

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
        if (CellAudio.Current is not { } audio || !GodotObject.IsInstanceValid(audio)) return;
        if (IsPlayerRef(raised.RefKey)) audio.PlayStep(raised.Name, null);
        else if (_nodeOf(raised.RefKey) is { } walker && GodotObject.IsInstanceValid(walker)) audio.PlayStep(raised.Name, walker, ActorRegistry.Find(raised.RefKey));
    }

    private static bool IsPlayerRef(string refKey) => string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase);
}
}
