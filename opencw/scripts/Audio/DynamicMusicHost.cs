namespace OpenCommonwealth
{
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using System;
using System.Collections.Generic;
using System.Linq;

public sealed partial class DynamicMusicHost : Node, IMusicFinishedListener
{
    private const float MusicBaseDb = -8f;
    private const double ThreatPollSeconds = 0.25;
    private const double PlaybackPollSeconds = 0.1;

    private readonly Dictionary<string, int> _lastTrack = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unloadable = new(StringComparer.OrdinalIgnoreCase);
    private AudioStreamPlayer? _player;
    private (MusicTypeFacts? Finale, MusicTypeFacts? Scripted, bool Fighting, MusicTypeFacts? Combat, MusicTypeFacts? Ambient) _lastDirectorState;
    private bool _hasEvaluatedState;
    private readonly List<(AudioStreamPlayer Player, float Gain, float FadeSeconds, bool Background)> _outgoing = [];
    private MusicTypeFacts? _playingType;
    private bool _playingBackground;
    private float _gain;
    private float _fadeIn;
    private string? _playingKey;
    private MusicTypeFacts? _silentType;
    private double _silenceLeft;
    private (int Load, ulong Play) _session;
    private static ((int Load, ulong Play) Session, string Key, string Track, string? Palette, float Position)? _resume;
    private bool _fresh = true;
    private MusicTrackFacts? _track;
    private float _fadeInSeconds;
    private bool _tail;
    private bool _dead;
    private string? _deathKey;

    public MusicDirector Director { get; } = new();

    public string? CurrentFile { get; private set; }

    private double _sinceThreatPoll;
    private double _sincePlaybackPoll;
    private ulong _lastPlaybackPollUsec;
    private float _lastAppliedVolumeDb = float.NaN;

    public static DynamicMusicHost Attach(Node parent)
    {
        var host = new DynamicMusicHost { Name = "DynamicMusic" };
        parent.AddChild(host);
        return host;
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
    }

    public override void _Process(double delta)
    {
        FollowPlayerDeath();
        if (GetTree().Paused && !_dead) return;
        _sinceThreatPoll += delta;
        if (_sinceThreatPoll >= CombatThreat.MusicPollSeconds(ThreatPollSeconds))
        {
            _sinceThreatPoll = 0;
            Director.CalmSeconds = CombatThreat.MusicStopSeconds(MusicDirector.DefaultCalmSeconds);
            Director.SetThreatened(CombatThreat.PlayerFought());
            if (Director.Unblock(_hasAllowedTrack ??= HasAllowedTrack)) _hasEvaluatedState = false;
        }
        if (_silentType is { } silent && !(_dead && silent.Key == _deathKey) && (_silenceLeft -= delta) <= 0) TrackEnded(silent);
        Director.Step((float)delta);
        ApplyGains((float)delta);
        FollowTop();
        ulong nowUsec = Time.GetTicksUsec();
        if (_lastPlaybackPollUsec != 0 && nowUsec >= _lastPlaybackPollUsec)
            _sincePlaybackPoll += (nowUsec - _lastPlaybackPollUsec) * 1e-6;
        _lastPlaybackPollUsec = nowUsec;
        double pollInterval = PlaybackPollInterval();
        if (_sincePlaybackPoll >= pollInterval)
        {
            _sincePlaybackPoll = 0;
            CrossfadeTrack();
            RememberPosition();
        }
    }

    private double PlaybackPollInterval()
    {
        if (_dead || _track is not { } track || Director.Top is not { PlaysOnce: false, CutsIn: false } type)
            return PlaybackPollSeconds;
        float fade = track.FadeOutSeconds > 0f ? track.FadeOutSeconds : type.FadeDurationSeconds;
        return fade > 0f ? Math.Min(PlaybackPollSeconds, fade * 0.5) : PlaybackPollSeconds;
    }

    private void FollowPlayerDeath()
    {
        bool dead = PlayerHealth.Current is { Health: <= 0 };
        if (dead == _dead) return;
        _dead = dead;
        if (!dead)
        {
            if (_deathKey is not { } key) return;
            _deathKey = null;
            if (!ScriptMusic.Shared.OldestFirst().Any(held => string.Equals(CellAudioDoorway.Normalize(held.Key), key, StringComparison.OrdinalIgnoreCase)))
                Director.RemoveScripted(key);
            else if (_playingKey == key && _playingType is { } ended && _player is { Playing: false })
                TrackEnded(ended);
            return;
        }
        _resume = null;
        if (!PlayRecordAccess.TryReadActiveRecords(records => CellAudioDoorway.DefaultDeathMusic(records) is { } music
                    ? MusicRecordReader.ReadMusicType(new RadicleRecordReader(records), music) : null, out var type,
                e => GD.PushWarning($"[Audio] death music: {e.Message}")) || type is null)
            return;
        _deathKey = type.Key;
        Director.AddScripted(type);
    }

    private void CrossfadeTrack()
    {
        if (_dead || _track is not { } track || _player is not { Playing: true } player) return;
        if (Director.Top is not { PlaysOnce: false, CutsIn: false } type
            || !string.Equals(type.Key, _playingKey, StringComparison.OrdinalIgnoreCase)) return;
        float fade = track.FadeOutSeconds > 0f ? track.FadeOutSeconds : type.FadeDurationSeconds;
        double length = player.Stream.GetLength();
        if (fade <= 0f || length <= fade * 2f || length - player.GetPlaybackPosition() > fade) return;
        PlayNext(type, fade);
    }

    private void RememberPosition()
    {
        if (_dead || _playingKey is not { } key || _track is not { } track || _player is not { Playing: true } player) return;
        _resume = (_session, key, track.Key, track.PaletteKey, player.GetPlaybackPosition());
    }

    private (int Load, ulong Play) PlaySession => (GameLoader.SessionId, PapyrusRuntime.Find(this)?.GetInstanceId() ?? 0);

    public void SetAmbientType(MusicTypeFacts? type) => Director.SetAmbient(type);

    public void SetCombatType(MusicTypeFacts? type) => Director.SetCombat(type);

    public bool AddScripted(MusicTypeFacts type) => Director.AddScripted(type);

    public void RemoveScripted(string key) => Director.RemoveScripted(key);

    public void PlayFinale(MusicTypeFacts type) => Director.PlayFinale(type);

    public static MusicTypeFacts? CompleteFinishedTrack(MusicDirector director, ScriptMusic scriptMusic, MusicTypeFacts? finishedType)
    {
        ArgumentNullException.ThrowIfNull(director);
        ArgumentNullException.ThrowIfNull(scriptMusic);
        var retired = director.RetireCompletedOneShot(finishedType);
        if (retired is not null) scriptMusic.Remove(retired.Key);
        return retired;
    }

    public void NotifyTrackFinished(MusicTypeFacts type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.PlaysOnce && ReferenceEquals(Director.ScriptedTop, type))
        {
            TrackEnded(type);
        }
    }

    void IMusicFinishedListener.Finished()
    {
    }

    private void ApplyGains(float delta)
    {
        if (_pendingTailDelay > 0f && _pendingTailOwner is { } tailOwner && _pendingTailTrack is { } tailTrack)
        {
            _pendingTailDelay -= delta;
            if (_pendingTailDelay <= 0f)
            {
                bool contextValid = !Director.Fighting
                    && ReferenceEquals(_playingType, tailOwner)
                    && ReferenceEquals(_track, tailTrack)
                    && (Director.Top is null || ReferenceEquals(Director.Top, Director.Ambient));
                if (contextValid && GameAudio.Load(tailTrack.FinaleFile, false) is { } tailStream)
                    LaunchCombatTail(tailOwner, tailTrack, tailStream);
                else
                {
                    ClearPendingTail();
                    _tail = false;
                }
            }
        }
        for (int i = _outgoing.Count - 1; i >= 0; i--)
        {
            var (player, gain, fade, background) = _outgoing[i];
            gain = MusicDirector.Move(gain, 0f, delta, fade);
            if (gain > 0f && player.Playing)
            {
                player.VolumeDb = CombatMusicRules.VolumeDb(MusicBaseDb, gain * Director.DuckFor(background));
                _outgoing[i] = (player, gain, fade, background);
                continue;
            }
            Discard(player);
            _outgoing.RemoveAt(i);
        }
        if (CurrentFile is null || _player is not { } current || !IsInstanceValid(current)) return;
        if (Director.Top is not { } wanted || !string.Equals(wanted.Key, _playingKey, StringComparison.OrdinalIgnoreCase))
            return;
        _fadeIn = MusicDirector.Move(_fadeIn, 1f, delta, _fadeInSeconds);
        _gain = MathF.Min(_fadeIn, Director.GainFor(wanted));
        float volumeDb = CombatMusicRules.VolumeDb(MusicBaseDb, _gain);
        if (float.IsNaN(_lastAppliedVolumeDb) || MathF.Abs(volumeDb - _lastAppliedVolumeDb) > 0.001f)
        {
            current.VolumeDb = volumeDb;
            _lastAppliedVolumeDb = volumeDb;
        }
    }

    private void FollowTop()
    {
        var state = (Director.FinaleType, Director.ScriptedTop, Director.Fighting, Director.CombatType, Director.Ambient);
        if (_hasEvaluatedState
            && ReferenceEquals(state.FinaleType, _lastDirectorState.Finale)
            && ReferenceEquals(state.ScriptedTop, _lastDirectorState.Scripted)
            && state.Fighting == _lastDirectorState.Fighting
            && ReferenceEquals(state.CombatType, _lastDirectorState.Combat)
            && ReferenceEquals(state.Ambient, _lastDirectorState.Ambient))
            return;
        _lastDirectorState = state;
        _hasEvaluatedState = true;
        var wanted = Director.Top;
        if (_tail && (wanted is null || ReferenceEquals(wanted, Director.Ambient))) return;
        if (StartCombatTail(wanted)) return;
        if (wanted is null) FadeOutCurrent(_playingType?.FadeDurationSeconds ?? 0f);
        else if (!string.Equals(wanted.Key, _playingKey, StringComparison.OrdinalIgnoreCase)) PlayNext(wanted, null);
    }

    private float _pendingTailDelay;
    private MusicTypeFacts? _pendingTailOwner;
    private MusicTrackFacts? _pendingTailTrack;

    private bool StartCombatTail(MusicTypeFacts? wanted)
    {
        if (Director.Fighting || !ReferenceEquals(wanted, Director.Ambient) || _player is not { Playing: true }
            || _track is not { FinaleFile.Length: > 0 } track || _playingType is not { } owner
            || !string.Equals(owner.Key, Director.CombatType?.Key, StringComparison.OrdinalIgnoreCase)
            || GameAudio.Load(track.FinaleFile, false) is not { } stream)
            return false;
        float delay = OpenCommonwealth.Services.Audio.MusicCuePlanner.NextCueDelay(track.CuePoints, _player.GetPlaybackPosition());
        if (delay > 0.05f && delay <= 4.0f)
        {
            _pendingTailDelay = delay;
            _pendingTailOwner = owner;
            _pendingTailTrack = track;
            _tail = true;
            return true;
        }
        LaunchCombatTail(owner, track, stream);
        return true;
    }

    private void ClearPendingTail()
    {
        _pendingTailDelay = 0f;
        _pendingTailOwner = null;
        _pendingTailTrack = null;
    }

    private void LaunchCombatTail(MusicTypeFacts owner, MusicTrackFacts track, AudioStream stream)
    {
        FadeOutCurrent(0f);
        Start(owner, track with { FilePath = track.FinaleFile, FinaleFile = "" }, stream, 0f);
        _playingKey = null;
        _tail = true;
        ClearPendingTail();
        _gain = 1f;
        if (_player is { } player)
        {
            float volumeDb = CombatMusicRules.VolumeDb(MusicBaseDb, _gain);
            player.VolumeDb = volumeDb;
            _lastAppliedVolumeDb = volumeDb;
        }
    }

    private void PlayNext(MusicTypeFacts type, float? crossfade)
    {
        var session = PlaySession;
        int held = ResumeIndex(type, session, out float position);
        int next = PickTrack(type, held, out AudioStream? stream);
        if (next < 0)
        {
            BlockUnplayable(type);
            return;
        }
        _fresh = false;
        _session = session;
        _lastTrack[type.Key] = next;
        bool replacing = FadeOutCurrent(crossfade ?? (type.CutsIn ? 0f : _playingType?.FadeDurationSeconds ?? 0f));
        var track = type.Tracks[next];
        if (stream is null)
        {
            GoSilent(type, track);
            return;
        }
        Start(type, track, stream, replacing && !type.CutsIn ? crossfade ?? type.FadeDurationSeconds : 0f);
        if (next == held) _player?.Seek(position);
    }

    private int ResumeIndex(MusicTypeFacts type, (int Load, ulong Play) session, out float position)
    {
        position = 0f;
        if (!_fresh || _resume is not { } saved || saved.Session != session || session.Play == 0
            || !string.Equals(saved.Key, type.Key, StringComparison.OrdinalIgnoreCase)) return -1;
        for (int i = 0; i < type.Tracks.Count; i++)
            if (type.Tracks[i].Key == saved.Track && type.Tracks[i].PaletteKey == saved.Palette)
            {
                position = saved.Position;
                return i;
            }
        return -1;
    }

    private int PickTrack(MusicTypeFacts type, int held, out AudioStream? stream)
    {
        while (true)
        {
            int next = held >= 0 && Allowed(type.Tracks[held])
                ? held
                : type.NextTrack(_lastTrack.GetValueOrDefault(type.Key, -1), Allowed, Random.Shared.Next);
            stream = null;
            if (next < 0) return next;
            var file = type.Tracks[next].FilePath;
            if (file.Length == 0 || (stream = GameAudio.Load(file, false)) is not null) return next;
            _unloadable.Add(file);
        }
    }

    private void BlockUnplayable(MusicTypeFacts type)
    {
        if (string.Equals(type.Key, _playingKey, StringComparison.OrdinalIgnoreCase)) return;
        Director.Block(type);
        _hasEvaluatedState = false;
    }

    private void GoSilent(MusicTypeFacts type, MusicTrackFacts track)
    {
        _playingKey = type.Key;
        _silentType = type;
        _track = track;
        _resume = null;
        _silenceLeft = track.DurationSeconds;
    }

    private Func<MusicTypeFacts, bool>? _hasAllowedTrack;

    private bool HasAllowedTrack(MusicTypeFacts type)
    {
        for (int i = 0; i < type.Tracks.Count; i++)
            if (Allowed(type.Tracks[i])) return true;
        return false;
    }

    private bool Allowed(MusicTrackFacts track) =>
        !_unloadable.Contains(track.FilePath) && Holds(track.Key) && Holds(track.PaletteKey);

    internal static bool Holds(string? trackKey) =>
        !GameLoader.TryParseKey(trackKey ?? "", out var key) || SoundDescriptors.GateHolds(key);

    private void Start(MusicTypeFacts owner, MusicTrackFacts track, AudioStream stream, float fadeInSeconds)
    {
        var player = new AudioStreamPlayer
        {
            Name = "Music",
            Stream = stream,
            Bus = MixBuses.ForClass(AudioSpatialClass.NonDiegeticMusic),
            ProcessMode = ProcessModeEnum.Always,
        };
        _fadeInSeconds = fadeInSeconds;
        _fadeIn = fadeInSeconds > 0f ? 0f : 1f;
        _gain = MathF.Min(_fadeIn, Director.GainFor(owner));
        float volumeDb = CombatMusicRules.VolumeDb(MusicBaseDb, _gain);
        player.VolumeDb = volumeDb;
        _lastAppliedVolumeDb = volumeDb;
        _sincePlaybackPoll = 0;
        _lastPlaybackPollUsec = Time.GetTicksUsec();
        AddChild(player);
        _player = player;
        _playingType = owner;
        _playingBackground = Director.IsBackground(owner);
        _track = track;
        player.Finished += () =>
        {
            if (!ReferenceEquals(_player, player) || (_dead && owner.Key == _deathKey)) return;
            TrackEnded(owner);
        };
        player.Play();
        CurrentFile = track.FilePath;
        _playingKey = owner.Key;
    }

    private void TrackEnded(MusicTypeFacts owner)
    {
        CompleteFinishedTrack(Director, ScriptMusic.Shared, owner);
        CurrentFile = null;
        _playingKey = null;
        _silentType = null;
        _track = null;
        _tail = false;
        ClearPendingTail();
        _resume = null;
        _hasEvaluatedState = false;
        _lastAppliedVolumeDb = float.NaN;
    }

    private bool FadeOutCurrent(float fade)
    {
        bool wasPlaying = false;
        if (_player is { } player && IsInstanceValid(player))
        {
            wasPlaying = player.Playing;
            if (wasPlaying && MusicDirector.Move(_gain, 0f, 0f, fade) > 0f) _outgoing.Add((player, _gain, fade, _playingBackground));
            else Discard(player);
        }
        _player = null;
        _playingType = null;
        _lastAppliedVolumeDb = float.NaN;
        CurrentFile = null;
        _playingKey = null;
        _silentType = null;
        _track = null;
        _tail = false;
        ClearPendingTail();
        return wasPlaying;
    }

    private static void Discard(AudioStreamPlayer player)
    {
        player.Stop();
        player.QueueFree();
    }

    public override void _ExitTree()
    {
        FadeOutCurrent(0f);
        foreach (var (player, _, _, _) in _outgoing) Discard(player);
        _outgoing.Clear();
    }
}
}
