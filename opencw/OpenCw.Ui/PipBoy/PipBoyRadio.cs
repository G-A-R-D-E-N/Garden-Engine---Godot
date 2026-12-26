namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Lists;

public sealed class RadioListView : PipBoyListView<RadioStation>
{
    private readonly RadioModel _radio;

    public RadioListView(RadioModel radio)
        : base(radio.View)
    {
        _radio = radio;
        ConfigureHooks(new PipBoyListHooks<RadioStation>
        {
            Summary = () =>
            {
                if (_radio.Tape is { } tape) return "Playing holotape " + tape.Title;
                if (_radio.Playing is not { } station) return "Radio off";
                var text = "Playing " + station.Name;
                if (_radio.NowPlayingText is { Length: > 0 } now) text += " - " + now;
                return _radio.Muted ? text + " (muted)" : text;
            },
            AcceptLabel = () =>
                Selected is { } row && _radio.IsTapeRow(row) ? "Stop tape" : Selected?.Id == _radio.PlayingId ? "Stop" : "Play",
            TextOf = item =>
                _radio.IsTapeRow(item) || item.Id == _radio.PlayingId ? item.Name + " (playing)"
                : item.Enabled ? item.Name
                : item.Name + " (unavailable)",
            DetailOf = item => item.Description,
            OnAccept = _ => Emit(_radio.PlayCurrent()),
            SelectionChanged = () => _radio.ClearError(),
        });
    }

    public event Action<RadioEvent>? Command;

    public RadioModel Radio => _radio;

    public bool Next() => Emit(_radio.Next());

    public bool Prev() => Emit(_radio.Prev());

    public bool StopTape() => Emit(_radio.StopTape());

    public bool ToggleMute() => Emit(_radio.ToggleMute());

    private bool Emit(RadioEvent? result)
    {
        if (result is not null) Command?.Invoke(result);
        Refresh();
        return result is not null;
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Lists;

public sealed record RadioBroadcastTrack(string TopicId, string? InfoId = null, string? SoundId = null, string? Text = null, bool IsMusicTrack = false, bool IsDjCommentary = false);

public readonly record struct RadioTuning
{
    private readonly double? _frequency;

    public RadioTuning(double? frequency = null) => _frequency = frequency;

    public double? Frequency => _frequency;
}

public readonly record struct RadioSignalProfile
{
    private readonly double? _minWeakDistance;
    private readonly double? _maxWeakDistance;
    private readonly bool _ignoresDistance;

    public RadioSignalProfile(double? minWeakDistance = null, double? maxWeakDistance = null, bool ignoresDistance = false)
    {
        _minWeakDistance = minWeakDistance;
        _maxWeakDistance = maxWeakDistance;
        _ignoresDistance = ignoresDistance;
    }

    public double? MinWeakDistance => _minWeakDistance;

    public double? MaxWeakDistance => _maxWeakDistance;

    public bool IgnoresDistance => _ignoresDistance;

    public double Strength(double distanceFo4Units)
    {
        if (_ignoresDistance) return 1.0;
        if (_minWeakDistance is not { } min || _maxWeakDistance is not { } max) return 1.0;
        if (min <= 0 && max <= 0) return 1.0;
        if (max < min) return 1.0;
        double outer = max == min ? min + 1.0 : max;
        if (!double.IsFinite(distanceFo4Units) || distanceFo4Units <= min) return 1.0;
        if (distanceFo4Units >= outer) return 0.0;
        return (outer - distanceFo4Units) / (outer - min);
    }

    public bool IsAudibleAt(double distanceFo4Units) => Strength(distanceFo4Units) > 0;
}

public readonly record struct RadioTransmitterPosition
{
    private readonly double? _x;
    private readonly double? _y;

    public RadioTransmitterPosition(double? x = null, double? y = null)
    {
        _x = x;
        _y = y;
    }

    public double? X => _x;

    public double? Y => _y;
}

public sealed record RadioStationPresentation
{
    public RadioStationPresentation(string description = "", bool enabled = true)
    {
        Description = description ?? string.Empty;
        Enabled = enabled;
    }

    public string Description { get; }

    public bool Enabled { get; }
}

public readonly record struct RadioRepeater(
    double X,
    double Y,
    double? MinWeakDistance = null,
    double? MaxWeakDistance = null,
    bool IgnoresDistance = false);

public sealed record RadioStationBroadcast
{
    public RadioStationBroadcast(RadioTuning tuning = default, RadioSignalProfile signal = default,
        RadioTransmitterPosition transmitter = default, IReadOnlyList<RadioBroadcastTrack>? tracks = null,
        IReadOnlyList<RadioRepeater>? repeaters = null)
    {
        Tuning = tuning;
        Signal = signal;
        Transmitter = transmitter;
        Tracks = tracks;
        Repeaters = repeaters;
    }

    public RadioTuning Tuning { get; }

    public RadioSignalProfile Signal { get; }

    public RadioTransmitterPosition Transmitter { get; }

    public IReadOnlyList<RadioBroadcastTrack>? Tracks { get; }

    public IReadOnlyList<RadioRepeater>? Repeaters { get; }
}

public sealed record RadioStation
{
    public RadioStation(string id, string name, RadioStationPresentation presentation, RadioStationBroadcast broadcast)
    {
        Id = id;
        Name = name;
        Presentation = presentation;
        Broadcast = broadcast;
    }

    public RadioStation(string id, string name, string description = "", bool Enabled = true, double? Frequency = null)
        : this(id, name, new RadioStationPresentation(description, Enabled), new RadioStationBroadcast(new RadioTuning(Frequency)))
    {
    }

    public string Id { get; }

    public string Name { get; }

    public RadioStationPresentation Presentation { get; }

    public RadioStationBroadcast Broadcast { get; }

    public string Description => Presentation.Description;

    public bool Enabled => Presentation.Enabled;

    public double? Frequency => Broadcast.Tuning.Frequency;

    public double? MinWeakDistance => Broadcast.Signal.MinWeakDistance;

    public double? MaxWeakDistance => Broadcast.Signal.MaxWeakDistance;

    public bool IgnoresDistance => Broadcast.Signal.IgnoresDistance;

    public IReadOnlyList<RadioBroadcastTrack>? Tracks => Broadcast.Tracks;

    public double? TransmitterX => Broadcast.Transmitter.X;

    public double? TransmitterY => Broadcast.Transmitter.Y;

    public IReadOnlyList<RadioRepeater>? Repeaters => Broadcast.Repeaters;

    public double? DistanceFo4(double listenerX, double listenerY)
    {
        if (Broadcast.Transmitter.X is not { } tx || Broadcast.Transmitter.Y is not { } ty) return null;
        if (!double.IsFinite(tx + ty + listenerX + listenerY)) return null;
        var dx = tx - listenerX;
        var dy = ty - listenerY;
        var squared = dx * dx + dy * dy;
        return double.IsFinite(squared) ? Math.Sqrt(squared) : null;
    }

    public double SignalStrength(double distanceFo4Units) => Broadcast.Signal.Strength(distanceFo4Units);

    public double BestSignalStrength(double listenerX, double listenerY)
    {
        if (IgnoresDistance) return 1.0;
        double best = DistanceFo4(listenerX, listenerY) is { } direct
            ? SignalStrength(direct)
            : (Repeaters is { Count: > 0 } ? 0.0 : 1.0);
        if (Repeaters is { Count: > 0 } repeaters)
        {
            for (int i = 0; i < repeaters.Count; i++)
            {
                var rep = repeaters[i];
                if (!double.IsFinite(rep.X + rep.Y + listenerX + listenerY)) continue;
                var dx = rep.X - listenerX;
                var dy = rep.Y - listenerY;
                var sq = dx * dx + dy * dy;
                if (!double.IsFinite(sq)) continue;
                var profile = new RadioSignalProfile(
                    rep.MinWeakDistance ?? MinWeakDistance,
                    rep.MaxWeakDistance ?? MaxWeakDistance,
                    rep.IgnoresDistance || IgnoresDistance);
                var strength = profile.Strength(Math.Sqrt(sq));
                if (strength > best) best = strength;
            }
        }
        return best;
    }

    public bool IsAudibleAt(double distanceFo4Units) => Broadcast.Signal.IsAudibleAt(distanceFo4Units);

    public bool IsAudibleAtPosition(double listenerX, double listenerY) => BestSignalStrength(listenerX, listenerY) > 0;
}

public sealed record RadioTape(string Id, string Title, int Part = 0, int Parts = 0);

public sealed record RadioProgress(int Track, int TrackCount, double ElapsedSeconds);

public enum RadioEventKind
{
    Play,
    Stop,
    Mute,
    Unmute,
    StopTape,
}

public sealed record RadioEvent(RadioEventKind Kind, string? StationId = null, string? TapeId = null);

public sealed class RadioModel : IPipBoyTabSource
{
    public const string TapePrefix = "tape:";
    public const string Unavailable = "That station is not available.";
    private readonly List<RadioStation> _stations;
    private readonly List<RadioStation> _rows = new();

    public RadioModel(IEnumerable<RadioStation> stations)
    {
        _stations = stations.ToList();
        Arrange();
        View = new MenuList<RadioStation>(_rows, s => s.Id, s => s.Name + " " + s.Description) { Wrap = true };
    }

    public MenuList<RadioStation> View { get; }

    public PipBoyTab Tab => PipBoyTab.Radio;

    public string? CurrentKey => View.Current?.Id;

    public string? PlayingId { get; private set; }

    public RadioStation? Playing => PlayingId is null ? null : _stations.Find(s => s.Id == PlayingId);

    public RadioTape? Tape { get; private set; }

    public RadioProgress? Progress { get; private set; }

    public string? Error { get; private set; }

    public string? NowPlayingText { get; private set; }

    public bool Muted { get; private set; }

    public double? ListenerDistanceFo4Units { get; private set; }

    public double? SignalStrength
    {
        get
        {
            if (Playing is not { } station) return null;
            if (_listener is { } at && (station.Repeaters is { Count: > 0 } || ListenerDistanceFo4Units is null))
                return station.BestSignalStrength(at.X, at.Y);
            return ListenerDistanceFo4Units is { } distance ? station.SignalStrength(distance) : null;
        }
    }

    public bool InRange => Playing is { Enabled: true } && (SignalStrength is not { } strength || strength > 0);

    public bool IsAudible => !Muted && (SignalStrength is not { } strength || strength > 0);

    public bool IsStationInRange(RadioStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (!station.Enabled) return false;
        if (_listener is { } at && (station.Repeaters is { Count: > 0 } || station.TransmitterX is not null && station.TransmitterY is not null))
            return station.IsAudibleAtPosition(at.X, at.Y);
        if (station.Id == PlayingId && ListenerDistanceFo4Units is { } distance)
            return station.IsAudibleAt(distance);
        return true;
    }

    public double StaticGain => Muted || Playing is null ? 0.0 : 1.0 - (SignalStrength ?? 1.0);

    public double BroadcastGain => Muted || Playing is null ? 0.0 : SignalStrength ?? 1.0;

    public void SetListenerDistance(double? distanceFo4Units) => ListenerDistanceFo4Units = distanceFo4Units is { } distance && double.IsFinite(distance) && distance >= 0 ? distance : null;

    private (double X, double Y)? _listener;

    public void SetListenerPosition(double x, double y)
    {
        _listener = (x, y);
        SetListenerDistance(Playing?.DistanceFo4(x, y));
    }

    public void Reset()
    {
        PlayingId = null;
        Tape = null;
        Progress = null;
        Error = null;
        NowPlayingText = null;
        Muted = false;
        ListenerDistanceFo4Units = null;
        _listener = null;
        Rebuild();
    }

    public bool SyncTuned(string? transmitterId)
    {
        if (transmitterId is null) return Stop() is not null;
        if (PlayingId == transmitterId) return false;
        return Play(transmitterId) is not null;
    }

    public IReadOnlyList<RadioBroadcastTrack> PlayingTracks => Playing?.Tracks ?? Array.Empty<RadioBroadcastTrack>();

    public IReadOnlyList<RadioStation> Stations => _stations;

    public bool IsTapeRow(RadioStation row) => Tape is { } tape && row.Id == TapePrefix + tape.Id;

    public IReadOnlyList<string> NowPlayingLines
    {
        get
        {
            var lines = new List<string>();
            if (Tape is { } tape)
            {
                lines.Add("HOLOTAPE");
                lines.Add(tape.Title);
                if (tape.Parts > 0) lines.Add(string.Create(CultureInfo.InvariantCulture, $"PART {tape.Part} / {tape.Parts}"));
            }
            else if (Playing is { } station)
            {
                lines.Add("NOW PLAYING");
                lines.Add(station.Name);
                if (station.Frequency is { } frequency && double.IsFinite(frequency))
                    lines.Add("FREQ " + frequency.ToString("0.0", CultureInfo.InvariantCulture));
                if (SignalStrength is { } strength)
                {
                    lines.Add("SIGNAL " + ((int)Math.Round(strength * 100)).ToString(CultureInfo.InvariantCulture) + "%");
                    lines.Add(strength <= 0 ? "STATIC" : "BROADCAST " + ((int)Math.Round(strength * 100)).ToString(CultureInfo.InvariantCulture) + "%");
                }
                if (Progress is { TrackCount: > 0 } progress)
                    lines.Add(string.Create(CultureInfo.InvariantCulture, $"TRACK {progress.Track} / {progress.TrackCount}"));
                if (NowPlayingText is { Length: > 0 } text) lines.Add(text);
            }
            else
            {
                lines.Add("RADIO OFF");
                return lines;
            }
            if (Progress is { } elapsed && double.IsFinite(elapsed.ElapsedSeconds) && elapsed.ElapsedSeconds >= 0)
            {
                var seconds = (int)elapsed.ElapsedSeconds;
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:00}:{seconds % 60:00}"));
            }
            return lines;
        }
    }

    public void SetSearch(string? query) => View.SetSearch(query);

    public RadioEvent? Play(string id)
    {
        var station = _stations.Find(s => s.Id == id);
        if (station is null || PlayingId == id) return null;
        if (!station.Enabled)
        {
            Error = Unavailable;
            return null;
        }
        PlayingId = id;
        SetListenerDistance(_listener is { } at ? station.DistanceFo4(at.X, at.Y) : null);
        NowPlayingText = null;
        Progress = null;
        Error = null;
        Rebuild();
        return new RadioEvent(RadioEventKind.Play, id);
    }

    public RadioEvent? PlayCurrent()
    {
        if (View.Current is not { } row) return null;
        if (IsTapeRow(row)) return StopTape();
        return PlayingId == row.Id ? Stop() : Play(row.Id);
    }

    public RadioEvent? Stop()
    {
        if (PlayingId is null) return null;
        var id = PlayingId;
        PlayingId = null;
        NowPlayingText = null;
        Progress = null;
        Error = null;
        Rebuild();
        return new RadioEvent(RadioEventKind.Stop, id);
    }

    public RadioEvent? StopTape() =>
        Tape is { } tape ? new RadioEvent(RadioEventKind.StopTape, null, tape.Id) : null;

    public RadioEvent? Next() => Step(1);

    public RadioEvent? Prev() => Step(-1);

    public RadioEvent? ToggleMute() => SetMuted(!Muted);

    public RadioEvent? SetMuted(bool muted)
    {
        if (Muted == muted) return null;
        Muted = muted;
        return new RadioEvent(muted ? RadioEventKind.Mute : RadioEventKind.Unmute, PlayingId);
    }

    public void ClearError() => Error = null;

    public void SetNowPlaying(string? text) => NowPlayingText = PlayingId is null ? null : text;

    public void SetProgress(RadioProgress? progress) => Progress = progress;

    public void SetTape(RadioTape? tape)
    {
        if (Tape?.Id != tape?.Id) Progress = null;
        Tape = tape;
        Rebuild();
    }

    public void Upsert(RadioStation station)
    {
        var index = _stations.FindIndex(s => s.Id == station.Id);
        if (index >= 0) _stations[index] = station;
        else _stations.Add(station);
        Rebuild();
    }

    public bool Remove(string id)
    {
        if (PlayingId == id) Stop();
        var removed = _stations.RemoveAll(s => s.Id == id) > 0;
        if (removed) Rebuild();
        return removed;
    }

    public bool Select(string key)
    {
        var station = _stations.Find(s => s.Id == key);
        if (station is null) return false;
        var target = _rows.Find(r => r.Id == key);
        if (target is null && station.Name.Trim() is { Length: > 0 } trimmed)
            target = _rows.Find(r => !IsTapeRow(r) && string.Equals(r.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
        if (target is null) return false;
        if (!View.Visible.Contains(target)) View.SetSearch(null);
        return View.SelectVisible(View.Visible.ToList().FindIndex(s => s.Id == target.Id));
    }

    public IReadOnlyList<PipBoySearchHit> Search(IReadOnlyList<string> tokens) =>
        Ordered().Where(s => ListSearch.Matches(s.Name + " " + s.Description, tokens))
                 .Select(s => new PipBoySearchHit(PipBoyTab.Radio, s.Id, s.Name, s.Description))
                 .ToArray();

    private IEnumerable<RadioStation> Ordered()
    {
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var station in _stations
            .OrderBy(s => !s.Enabled)
            .ThenBy(s => s.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => !string.Equals(s.Id, PlayingId, StringComparison.Ordinal))
            .ThenBy(s => s.Id, StringComparer.Ordinal))
        {
            var key = station.Name.Trim();
            if (key.Length == 0 || seenNames.Add(key))
                yield return station;
        }
    }

    private void Arrange()
    {
        _rows.Clear();
        if (Tape is { } tape) _rows.Add(new RadioStation(TapePrefix + tape.Id, tape.Title, "Holotape"));
        _rows.AddRange(Ordered());
    }

    private void Rebuild()
    {
        Arrange();
        View.Refresh();
    }

    private RadioEvent? Step(int delta)
    {
        var order = Ordered().Where(s => s.Enabled).ToList();
        if (order.Count == 0) return null;
        var index = order.FindIndex(s => s.Id == PlayingId);
        var next = index < 0
            ? (delta >= 0 ? 0 : order.Count - 1)
            : ((index + delta) % order.Count + order.Count) % order.Count;
        return Play(order[next].Id);
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;

public static class RadioStations
{
    public const string FrequencyPath = "REFR\\RadioFrequency";
    public const string MinWeakDistancePath = "REFR\\RadioMinWeakDistance";
    public const string MaxWeakDistancePath = "REFR\\RadioMaxWeakDistance";
    public const string RadioFlagsPath = "REFR\\RadioFlags";
    public const string TransmitterXPath = "REFR\\PositionX";
    public const string TransmitterYPath = "REFR\\PositionY";
    public const string IsRadioFlag = "Is a Radio";
    public const string IgnoresDistanceFlag = "Ignores Distance Checks";

    public static IReadOnlyList<RadioStation> Build(IRecordReader records, IEnumerable<string> questIds)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(questIds);
        var stations = new Dictionary<string, RadioStation>(StringComparer.Ordinal);
        foreach (var quest in questIds)
        {
            var tracks = BroadcastTracks(records, quest);
            foreach (var alias in records.AliasDisplays(quest))
            {
                if (alias.Reference is not { } transmitter || stations.ContainsKey(transmitter))
                    continue;
                var receiver = records.RadioReceiver(transmitter);
                double frequency;
                double? minWeak = null, maxWeak = null;
                var ignores = false;
                if (receiver is not null)
                {
                    frequency = receiver.Frequency;
                    minWeak = receiver.MinWeakDistance;
                    maxWeak = receiver.MaxWeakDistance;
                    ignores = receiver.IgnoresDistance;
                }
                else
                {
                    if (!double.TryParse(records.Scalar(transmitter, FrequencyPath), NumberStyles.Float, CultureInfo.InvariantCulture, out frequency)
                        || !double.IsFinite(frequency))
                        continue;
                    minWeak = Number(records, transmitter, MinWeakDistancePath);
                    maxWeak = Number(records, transmitter, MaxWeakDistancePath);
                    ignores = Flag(records, transmitter, RadioFlagsPath, IgnoresDistanceFlag);
                }
                minWeak = minWeak is { } lo && double.IsFinite(lo) && lo >= 0 ? lo : null;
                maxWeak = maxWeak is { } hi && double.IsFinite(hi) && hi >= 0 ? hi : null;
                if (records.Name(alias.Display) is not { Length: > 0 } name)
                    continue;
                var tx = Number(records, transmitter, TransmitterXPath);
                var ty = Number(records, transmitter, TransmitterYPath);
                var repeaters = ReadRepeaters(records, transmitter);
                stations[transmitter] = new RadioStation(transmitter, name, new RadioStationPresentation(),
                    new RadioStationBroadcast(new RadioTuning(frequency), new RadioSignalProfile(minWeak, maxWeak, ignores),
                        new RadioTransmitterPosition(tx, ty), tracks, repeaters));
            }
        }
        return [.. stations.Values];
    }

    private static RadioRepeater[]? ReadRepeaters(IRecordReader records, string transmitter)
    {
        var links = records.FormLinks(transmitter, "XLKR");
        if (links.Count == 0) return null;
        List<RadioRepeater>? list = null;
        for (int i = 0; i < links.Count; i++)
        {
            var repId = links[i];
            if (string.IsNullOrWhiteSpace(repId)) continue;
            var rx = Number(records, repId, TransmitterXPath);
            var ry = Number(records, repId, TransmitterYPath);
            if (rx is not { } x || ry is not { } y) continue;
            var rec = records.RadioReceiver(repId);
            var minW = rec?.MinWeakDistance ?? Number(records, repId, MinWeakDistancePath);
            var maxW = rec?.MaxWeakDistance ?? Number(records, repId, MaxWeakDistancePath);
            var ign = rec?.IgnoresDistance ?? Flag(records, repId, RadioFlagsPath, IgnoresDistanceFlag);
            minW = minW is { } lo && double.IsFinite(lo) && lo >= 0 ? lo : null;
            maxW = maxW is { } hi && double.IsFinite(hi) && hi >= 0 ? hi : null;
            (list ??= new List<RadioRepeater>()).Add(new RadioRepeater(x, y, minW, maxW, ign));
        }
        return list?.ToArray();
    }

    public static IReadOnlyList<RadioBroadcastTrack> BroadcastTracks(IRecordReader records, string questId)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.RadioBroadcasts(questId) is { } rows)
            return rows.Select(row => new RadioBroadcastTrack(row.Topic, row.Info, row.Sound, row.Text, row.IsMusicTrack, row.IsDjCommentary)).ToArray();
        return Array.Empty<RadioBroadcastTrack>();
    }

    private static double? Number(IRecordReader records, string id, string path) =>
        double.TryParse(records.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static bool Flag(IRecordReader records, string id, string path, string flagName) =>
        Number(records, id, path) is { } bits && Radicle.Interop.RecordFieldSchemaEx.ValueOf("REFR", path, flagName) is { } mask && ((long)bits & mask) != 0;
}
}
