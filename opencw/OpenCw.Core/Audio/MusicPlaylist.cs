using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace OpenCommonwealth.Services.Audio;

public interface IAudioSelectionHost
{
    int PickIndex(int count);
}

public interface ISoundVariationHost : IAudioSelectionHost
{
    double NextVariationUnit();
    double FrequencyFactor(int shift);
    int SelectFile(int count, int draw, int? previous) => count > 1 && previous == draw ? (draw + 1) % count : draw;
    int? SelectRateFile(IReadOnlyList<SoundRateEntry> rateFiles, uint rpm) => null;
    bool Allows(string gate) => true;
}

public static class MusicPlaylist
{
    public static string? Next(IReadOnlyList<string> files, string? previous, IAudioSelectionHost host)
    {
        if (files.Count == 0) return null;
        int otherCount = 0;
        for (int i = 0; i < files.Count; i++)
        {
            if (!string.Equals(files[i], previous, StringComparison.OrdinalIgnoreCase))
                otherCount++;
        }
        if (otherCount == 0) return files[host.PickIndex(files.Count)];
        int target = host.PickIndex(otherCount);
        int seen = 0;
        for (int i = 0; i < files.Count; i++)
        {
            if (string.Equals(files[i], previous, StringComparison.OrdinalIgnoreCase)) continue;
            if (seen == target) return files[i];
            seen++;
        }
        return files[0];
    }
}

public readonly record struct SoundRateEntry(uint Rpm, string File);

public sealed record SoundShotFacts(
    string Key,
    IReadOnlyList<string> Files,
    int FrequencyShift = 0,
    int FrequencyVariance = 0,
    double AttenuationDb = 0,
    double DbVariance = 0,
    bool Looping = false,
    string? Category = null,
    IReadOnlyList<SoundShotFacts>? Children = null,
    IReadOnlyList<SoundRateEntry>? RateFiles = null,
    string? Gate = null,
    OutputModel? Output = null)
{
    public bool HasFiles => Files.Count > 0 || (Children is { Count: > 0 } && Children.Any(child => child.HasFiles));

    public bool GatesAllow(ISoundVariationHost host) =>
        (Gate is null || host.Allows(Gate)) && (Children is not { Count: > 0 } || Children.Any(child => child.GatesAllow(host)));

    public SoundShotFacts? WithoutRateOnly()
    {
        if (Children is not { Count: > 0 }) return Files.Count > 0 ? this : null;
        var kept = Children.Select(child => child.WithoutRateOnly()).OfType<SoundShotFacts>().ToArray();
        return kept.Length > 0 ? this with { Children = kept } : null;
    }

    public SoundShotFacts? Without(IReadOnlySet<string> files)
    {
        if (Children is not { Count: > 0 })
        {
            var left = Files.Where(file => !files.Contains(file)).ToArray();
            return left.Length > 0 ? this with { Files = left } : null;
        }
        var kept = Children.Select(child => child.Without(files)).OfType<SoundShotFacts>().ToArray();
        return kept.Length > 0 ? this with { Children = kept } : null;
    }
}

public readonly record struct SoundShot(string File, int FileIndex, float Pitch, float VolumeDb, bool Looping, string? Category = null,
    IReadOnlyList<string>? Gates = null, string? SourceKey = null);

public sealed class SoundVariationPool
{
    public const float SilentDb = -80f;

    private readonly object _gate = new();
    private readonly Dictionary<string, int> _last = new(StringComparer.OrdinalIgnoreCase);

    public static SoundVariationPool Shared { get; } = new();

    public int? LastIndex(string key)
    {
        lock (_gate) return _last.TryGetValue(key, out var index) ? index : null;
    }

    private readonly record struct PlannedCandidate(SoundShot Shot, double EffectiveDb, string? HistoryKey, int? HistoryIndex);

    public SoundShot? Plan(SoundShotFacts facts, ISoundVariationHost host, SoundCategoryMix? mix = null, uint? rpm = null, double? listenerDistanceMeters = null, bool allowOutOfRangeLoops = false)
    {
        if (Evaluate(facts, host, mix, rpm, listenerDistanceMeters, allowOutOfRangeLoops) is not { } winner)
            return null;
        if (winner.HistoryKey is { } key && winner.HistoryIndex is { } index)
            lock (_gate) _last[key] = index;
        return winner.Shot;
    }

    private PlannedCandidate? Evaluate(SoundShotFacts facts, ISoundVariationHost host, SoundCategoryMix? mix, uint? rpm, double? listenerDistanceMeters, bool allowOutOfRangeLoops)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Gate is { } gate && !host.Allows(gate)) return null;
        int? rate = RateIndex(facts, host, rpm);
        if (rate is null && facts.Children is { Count: > 0 } all)
        {
            var picked = listenerDistanceMeters is not null
                ? EvaluateCompoundChild(all, host, mix, rpm, listenerDistanceMeters, allowOutOfRangeLoops)
                : (PickAllowedChild(all, host) is { } childFacts ? Evaluate(childFacts, host, mix, rpm, null, allowOutOfRangeLoops) : null);
            if (picked is not { } winner) return null;
            return facts.Gate is { } outer
                ? winner with { Shot = winner.Shot with { Gates = [outer, .. winner.Shot.Gates ?? []] } }
                : winner;
        }
        if (rate is null && facts.Files.Count == 0) return null;
        float fadeGain = 1f;
        bool hasFade = listenerDistanceMeters is { } distance && double.IsFinite(distance) && distance >= 0
            && facts.Output is { Fade.IsNone: false };
        if (hasFade)
        {
            fadeGain = facts.Output!.Fade.GainAt((float)listenerDistanceMeters!.Value);
            if (fadeGain <= 0f && !(allowOutOfRangeLoops && facts.Looping))
                return null;
        }
        double categoryVolume = mix?.Volume(facts.Category) ?? 1.0;
        if (!(categoryVolume > 0)) return null;
        int index;
        string file;
        string? historyKey = null;
        int? historyIndex = null;
        if (rate is { } rateIndex)
        {
            index = facts.Files.Count + rateIndex;
            file = facts.RateFiles![rateIndex].File;
        }
        else
        {
            index = Choose(facts, host);
            file = facts.Files[index];
            historyKey = facts.Key;
            historyIndex = index;
        }
        int variance = Math.Abs(facts.FrequencyVariance);
        int shift = Math.Clamp(facts.FrequencyShift + (int)Math.Round((Unit(host) * 2 - 1) * variance), -100, 100);
        double factor = host.FrequencyFactor(shift) * (mix?.Frequency(facts.Category) ?? 1.0);
        float pitch = double.IsFinite(factor) && factor > 0 ? (float)factor : 1f;
        double db = -Math.Abs(facts.AttenuationDb) - Unit(host) * Math.Abs(facts.DbVariance) + 20 * Math.Log10(categoryVolume);
        float volume = (float)Math.Max(SilentDb, db);
        double effectiveDb = hasFade
            ? (fadeGain > 0f ? volume + 20.0 * Math.Log10(fadeGain) : double.NegativeInfinity)
            : volume;
        var shot = new SoundShot(file, index, pitch, volume, facts.Looping, facts.Category, facts.Gate is { } own ? [own] : null, facts.Key);
        return new PlannedCandidate(shot, effectiveDb, historyKey, historyIndex);
    }

    public void Clear()
    {
        lock (_gate) _last.Clear();
    }

    private static SoundShotFacts? PickAllowedChild(IReadOnlyList<SoundShotFacts> all, ISoundVariationHost host)
    {
        int[]? rented = all.Count > 64 ? ArrayPool<int>.Shared.Rent(all.Count) : null;
        Span<int> indices = rented is not null ? rented.AsSpan(0, all.Count) : stackalloc int[all.Count];
        try
        {
            int count = 0;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Gate is not { } childGate || host.Allows(childGate))
                    indices[count++] = i;
            }
            if (count == 0) return null;
            int pick = Math.Clamp(host.PickIndex(count), 0, count - 1);
            return all[indices[pick]];
        }
        finally
        {
            if (rented is not null) ArrayPool<int>.Shared.Return(rented);
        }
    }

    private PlannedCandidate? EvaluateCompoundChild(IReadOnlyList<SoundShotFacts> all, ISoundVariationHost host, SoundCategoryMix? mix, uint? rpm, double? listenerDistanceMeters, bool allowOutOfRangeLoops)
    {
        PlannedCandidate? best = null;
        PlannedCandidate? bestOutOfRangeLoop = null;
        for (int i = 0; i < all.Count; i++)
        {
            if (Evaluate(all[i], host, mix, rpm, listenerDistanceMeters, allowOutOfRangeLoops) is not { } candidate) continue;
            if (double.IsFinite(candidate.EffectiveDb))
            {
                if (best is null || candidate.EffectiveDb > best.Value.EffectiveDb)
                    best = candidate;
            }
            else if (allowOutOfRangeLoops && candidate.Shot.Looping
                && (bestOutOfRangeLoop is null || candidate.Shot.VolumeDb > bestOutOfRangeLoop.Value.Shot.VolumeDb))
            {
                bestOutOfRangeLoop = candidate;
            }
        }
        return best ?? bestOutOfRangeLoop;
    }

    private static int? RateIndex(SoundShotFacts facts, ISoundVariationHost host, uint? rpm)
    {
        if (rpm is not { } fireRate || facts.RateFiles is not { Count: > 0 } rates) return null;
        return host.SelectRateFile(rates, fireRate) is { } pick && pick >= 0 && pick < rates.Count ? pick : null;
    }

    private int Choose(SoundShotFacts facts, ISoundVariationHost host)
    {
        int count = facts.Files.Count;
        if (count == 1) return 0;
        int? previous;
        lock (_gate) previous = _last.TryGetValue(facts.Key, out var last) && last < count ? last : null;
        int draw = Math.Clamp(host.PickIndex(count), 0, count - 1);
        return Math.Clamp(host.SelectFile(count, draw, previous), 0, count - 1);
    }

    private static double Unit(ISoundVariationHost host)
    {
        double value = host.NextVariationUnit();
        return double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5;
    }
}

public static class SoundCategoryFlags
{
    public const uint MuteWhenSubmerged = 1u << 0;
    public const uint ShouldAppearOnMenu = 1u << 1;
    public const uint PauseInMenuImmediate = MenuAudioPause.ImmediateFlag;
    public const uint PauseInMenuFade = MenuAudioPause.FadeFlag;
    public const uint StartMenuOnly = MenuAudioPause.StartMenuFlag;
}

public sealed record SoundCategoryFacts(string Key, string? Parent, double StaticVolume = 1.0, uint Flags = 0, double DefaultMenuVolume = 1.0);

public sealed class SoundCategoryMix
{
    public const int MaxDepth = 32;

    private readonly object _gate = new();
    private readonly Dictionary<string, SoundCategoryFacts> _facts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _volume = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _parentAttenuation = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _snapshot = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _frequency = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _muted = new(StringComparer.OrdinalIgnoreCase);
    private readonly SnapshotTransition _snapshotTransition = new();
    private bool _inMenu;
    private bool _inStartMenu;
    private bool _submerged;

    public static SoundCategoryMix Shared { get; } = new();

    public bool InMenu
    {
        get { lock (_gate) return _inMenu; }
        set { lock (_gate) _inMenu = value; }
    }

    public bool InStartMenu
    {
        get { lock (_gate) return _inStartMenu; }
        set { lock (_gate) _inStartMenu = value; }
    }

    public bool Submerged
    {
        get { lock (_gate) return _submerged; }
        set { lock (_gate) _submerged = value; }
    }

    public bool SnapshotTransitionActive
    {
        get { lock (_gate) return _snapshotTransition.Active; }
    }

    public bool IsDefined(string key)
    {
        lock (_gate) return _facts.ContainsKey(key);
    }

    public uint Flags(string key)
    {
        lock (_gate) return _facts.TryGetValue(key, out var facts) ? facts.Flags : 0;
    }

    public double DefaultMenuVolume(string key)
    {
        lock (_gate) return _facts.TryGetValue(key, out var facts) ? facts.DefaultMenuVolume : 1.0;
    }

    public void Define(SoundCategoryFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (string.IsNullOrWhiteSpace(facts.Key)) return;
        lock (_gate) _facts[facts.Key] = facts with
        {
            StaticVolume = Fraction(facts.StaticVolume),
            DefaultMenuVolume = Fraction(facts.DefaultMenuVolume),
        };
    }

    public void SetVolume(string key, double volume)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate) _volume[key] = Fraction(volume);
    }

    public void SetParentAttenuation(string key, double multiplier)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate) _parentAttenuation[key] = Fraction(multiplier);
    }

    public void SetSnapshotMultiplier(string key, double multiplier)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate) _snapshot[key] = Fraction(multiplier);
    }

    public void BeginSnapshotTransition(IReadOnlyDictionary<string, double> targets, double durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(targets);
        lock (_gate)
        {
            _snapshotTransition.Start(targets, Math.Max(0, durationSeconds));
            if (durationSeconds <= 0)
                _snapshotTransition.Step(0, SetSnapshotMultiplierLocked);
        }
    }

    public void StepSnapshotTransition(double deltaSeconds)
    {
        lock (_gate) _snapshotTransition.Step(deltaSeconds, SetSnapshotMultiplierLocked);
    }

    private void SetSnapshotMultiplierLocked(string key, double multiplier)
    {
        if (!string.IsNullOrWhiteSpace(key)) _snapshot[key] = Fraction(multiplier);
    }

    public void SetFrequency(string key, double factor)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate) _frequency[key] = double.IsFinite(factor) && factor > 0 ? factor : 1.0;
    }

    public void SetMuted(string key, bool muted)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate)
        {
            if (muted) _muted.Add(key);
            else _muted.Remove(key);
        }
    }

    [InlineArray(MaxDepth)]
    private struct ChainBuffer
    {
        private string? _item;
    }

    public IReadOnlyList<string> Chain(string? key)
    {
        lock (_gate)
        {
            ChainBuffer buffer = default;
            int count = CollectChain(key, buffer);
            if (count == 0) return Array.Empty<string>();
            var chain = new string[count];
            for (int i = 0; i < count; i++) chain[i] = buffer[i]!;
            return chain;
        }
    }

    public double Volume(string? key)
    {
        lock (_gate)
        {
            ChainBuffer buffer = default;
            int count = CollectChain(key, buffer);
            double volume = 1.0;
            for (int i = 0; i < count; i++)
            {
                var at = buffer[i]!;
                if (_muted.Contains(at)) return 0;
                if (_facts.TryGetValue(at, out var facts))
                {
                    if (_submerged && (facts.Flags & SoundCategoryFlags.MuteWhenSubmerged) != 0) return 0;
                    if (_inMenu && (facts.Flags & SoundCategoryFlags.PauseInMenuImmediate) != 0) return 0;
                    if (_inStartMenu && (facts.Flags & SoundCategoryFlags.StartMenuOnly) != 0) return 0;
                    volume *= facts.StaticVolume;
                    if (_inMenu && facts.DefaultMenuVolume < 1.0) volume *= facts.DefaultMenuVolume;
                }
                if (_volume.TryGetValue(at, out var runtime)) volume *= runtime;
                if (_parentAttenuation.TryGetValue(at, out var parentAttn)) volume *= parentAttn;
                if (_snapshot.TryGetValue(at, out var snap)) volume *= snap;
            }
            return volume;
        }
    }

    public double Frequency(string? key)
    {
        lock (_gate)
        {
            ChainBuffer buffer = default;
            int count = CollectChain(key, buffer);
            double factor = 1.0;
            for (int i = 0; i < count; i++)
            {
                if (_frequency.TryGetValue(buffer[i]!, out var runtime)) factor *= runtime;
            }
            return factor;
        }
    }

    private int CollectChain(string? key, Span<string?> buffer)
    {
        int count = 0;
        for (var at = key; !string.IsNullOrWhiteSpace(at) && count < buffer.Length; at = _facts.TryGetValue(at!, out var facts) ? facts.Parent : null)
        {
            if (ContainsIgnoreCase(buffer.Slice(0, count), at!)) break;
            buffer[count++] = at!;
        }
        return count;
    }

    private static bool ContainsIgnoreCase(ReadOnlySpan<string?> items, string value)
    {
        for (int i = 0; i < items.Length; i++)
        {
            if (string.Equals(items[i], value, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _facts.Clear();
            _volume.Clear();
            _parentAttenuation.Clear();
            _snapshot.Clear();
            _frequency.Clear();
            _muted.Clear();
            _snapshotTransition.Reset();
            _inMenu = false;
            _inStartMenu = false;
            _submerged = false;
        }
    }

    private static double Fraction(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1.0;
}

public sealed record ReverbFacts(
    int DecayMs,
    int HfReferenceHz,
    int RoomFilterDb,
    int RoomHfFilterDb,
    int ReflectionsDb,
    int ReverbAmpDecibels,
    int DecayHfRatioHundredths,
    int ReflectDelay,
    int ReverbDelayMs,
    int DiffusionPercent,
    int DensityPercent,
    int EarlyDelayMs = 0,
    int LateDelayMs = 0,
    int ReverbLevelDb = 0);

public readonly record struct ReverbMix(
    float RoomSize,
    float Damping,
    float Spread,
    float Wet,
    float Dry,
    float PredelayMs,
    float RoomFilter = 0f,
    float RoomHfFilter = 0f,
    float HfReferenceHz = 0f)
{
    public const int MinDecayMs = 100;
    public const int MaxDecayMs = 20000;

    public static ReverbMix From(ReverbFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        double decay = Math.Clamp(facts.DecayMs, MinDecayMs, MaxDecayMs);
        float room = (float)(Math.Log(decay / MinDecayMs) / Math.Log((double)MaxDecayMs / MinDecayMs));
        float hfRatio = Math.Clamp(facts.DecayHfRatioHundredths / 100f, 0.1f, 2f);
        float damping = Math.Clamp(1f - hfRatio / 2f, 0f, 1f);
        int levelDb = facts.ReverbLevelDb != 0 ? facts.ReverbLevelDb : facts.ReverbAmpDecibels;
        double wetDb = Math.Min(0, facts.RoomFilterDb + levelDb);
        float density = Math.Clamp(facts.DensityPercent / 100f, 0f, 1f);
        float wet = (float)Math.Clamp(Math.Pow(10, wetDb / 20) * 0.5 * density, 0, 0.5);
        float spread = Math.Clamp(facts.DiffusionPercent / 100f, 0f, 1f);
        float predelay = Math.Clamp(Math.Max(facts.ReverbDelayMs, Math.Max(facts.EarlyDelayMs, facts.LateDelayMs)), 0, 500);
        return new ReverbMix(room, damping, spread, wet, 1f, predelay, facts.RoomFilterDb, facts.RoomHfFilterDb, facts.HfReferenceHz);
    }
}

public sealed record AcousticSpaceFacts(string Key, bool IsInterior, double WeatherAttenuationDb = 0, string? LoopingSound = null, ReverbFacts? Reverb = null, string? RegionSound = null);

public sealed class AcousticSpaceState
{
    public static AcousticSpaceState Shared { get; } = new();

    public AcousticSpaceFacts? Current { get; private set; }

    public ReverbMix? Reverb => Current?.Reverb is { } reverb ? ReverbMix.From(reverb) : null;

    public double WeatherAttenuationDb => Current is { } space ? -Math.Abs(space.WeatherAttenuationDb) : 0;

    public double ExteriorWeatherAttenuationDb => Current is { IsInterior: false } ? WeatherAttenuationDb : 0;

    public bool IsInterior => Current is { IsInterior: true };

    public event Action<AcousticSpaceFacts?>? Changed;

    public bool Enter(AcousticSpaceFacts? space)
    {
        if (Equals(Current, space)) return false;
        Current = space;
        Changed?.Invoke(space);
        return true;
    }

    public bool Leave() => Enter(null);
}

public enum RadioRoute
{
    NotRadio,
    Broadcast,
    OffAir,
}

public sealed record RadioBroadcastTrack(string TopicId, string? InfoId = null, string? SoundId = null, string? Text = null, bool IsMusicTrack = false, bool IsDjCommentary = false);

public readonly record struct RadioRepeaterFacts(
    double X,
    double Y,
    double? MinWeakDistance = null,
    double? MaxWeakDistance = null,
    bool IgnoresDistance = false);

public sealed record RadioStationFacts(string Transmitter, string Quest, double Frequency,
    double? MinWeakDistance = null, double? MaxWeakDistance = null, bool IgnoresDistance = false,
    IReadOnlyList<RadioBroadcastTrack>? Tracks = null,
    double? TransmitterX = null, double? TransmitterY = null,
    IReadOnlyList<RadioRepeaterFacts>? Repeaters = null);

public static class RadioSignal
{
    public static double Strength(double? minWeakDistance, double? maxWeakDistance, bool ignoresDistance, double distanceFo4Units)
    {
        if (ignoresDistance) return 1.0;
        if (minWeakDistance is not { } min || maxWeakDistance is not { } max) return 1.0;
        if (min <= 0 && max <= 0) return 1.0;
        if (max < min) return 1.0;
        double outer = max == min ? min + 1.0 : max;
        if (!double.IsFinite(distanceFo4Units) || distanceFo4Units <= min) return 1.0;
        if (distanceFo4Units >= outer) return 0.0;
        return (outer - distanceFo4Units) / (outer - min);
    }

    public static double Strength(RadioStationFacts station, double distanceFo4Units) =>
        Strength(station.MinWeakDistance, station.MaxWeakDistance, station.IgnoresDistance, distanceFo4Units);

    public static double BestStrength(RadioStationFacts station, double listenerX, double listenerY, double? directDistanceFo4Units = null)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (station.IgnoresDistance) return 1.0;
        double best = 0.0;
        double? mainDistance = directDistanceFo4Units ?? Distance2D(station.TransmitterX, station.TransmitterY, listenerX, listenerY);
        if (mainDistance is { } direct)
            best = Strength(station, direct);
        else if (station.Repeaters is not { Count: > 0 })
            return 1.0;
        if (station.Repeaters is { Count: > 0 } repeaters)
        {
            for (int i = 0; i < repeaters.Count; i++)
            {
                var rep = repeaters[i];
                if (Distance2D(rep.X, rep.Y, listenerX, listenerY) is not { } repDist) continue;
                double repStrength = Strength(
                    rep.MinWeakDistance ?? station.MinWeakDistance,
                    rep.MaxWeakDistance ?? station.MaxWeakDistance,
                    rep.IgnoresDistance || station.IgnoresDistance,
                    repDist);
                if (repStrength > best) best = repStrength;
            }
        }
        return best;
    }

    public static double? Distance2D(double? x, double? y, double listenerX, double listenerY)
    {
        if (x is not { } tx || y is not { } ty) return null;
        if (!double.IsFinite(tx + ty + listenerX + listenerY)) return null;
        double dx = tx - listenerX;
        double dy = ty - listenerY;
        double squared = dx * dx + dy * dy;
        return double.IsFinite(squared) ? Math.Sqrt(squared) : null;
    }

    public static bool IsAudible(RadioStationFacts station, double distanceFo4Units) => Strength(station, distanceFo4Units) > 0;
}

public sealed class RadioBroadcaster
{
    public const double FrequencyTolerance = 0.05;

    private readonly Dictionary<string, RadioStationFacts> _byQuest = new(StringComparer.OrdinalIgnoreCase);

    public static RadioBroadcaster Shared { get; } = new();

    private string? _lastTuned;

    public string? LastTuned => _lastTuned;

    public void Remember(string? transmitter) => _lastTuned = transmitter;

    public string? Tuned { get; private set; }

    public double? TunedFrequency => Tuned is { } transmitter ? StationOf(transmitter)?.Frequency : null;

    public IReadOnlyCollection<RadioStationFacts> Stations => _byQuest.Values;

    public event Action<string?>? TunedChanged;

    public void Register(RadioStationFacts station)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (string.IsNullOrWhiteSpace(station.Transmitter) || string.IsNullOrWhiteSpace(station.Quest)) return;
        _byQuest[$"{station.Quest}\n{station.Transmitter}"] = station;
    }

    public bool Unregister(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest) || StationFor(quest) is null) return false;
        ReplaceQuest(quest, []);
        return true;
    }

    public void ReplaceQuest(string quest, IEnumerable<RadioStationFacts> stations)
    {
        var tunedWasListed = Tuned is { } tuned && StationOf(tuned) is not null;
        foreach (var key in _byQuest.Where(pair => string.Equals(pair.Value.Quest, quest, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToArray())
            _byQuest.Remove(key);
        foreach (var station in stations) Register(station);
        if (tunedWasListed) OffIfGone();
    }

    private void OffIfGone()
    {
        if (Tuned is { } tuned && StationOf(tuned) is null) Off();
    }

    private RadioStationFacts? StationFor(string? quest) => _byQuest.Values
        .Where(station => string.Equals(station.Quest, quest, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(station => string.Equals(station.Transmitter, Tuned, StringComparison.OrdinalIgnoreCase))
        .FirstOrDefault();

    public void ReplaceStations(IEnumerable<RadioStationFacts> stations)
    {
        _byQuest.Clear();
        foreach (var station in stations) Register(station);
        OffIfGone();
    }

    public RadioStationFacts? StationOf(string transmitter)
    {
        foreach (var station in _byQuest.Values)
        {
            if (string.Equals(station.Transmitter, transmitter, StringComparison.OrdinalIgnoreCase))
                return station;
        }
        return null;
    }

    public bool Tune(string? transmitter)
    {
        var wanted = string.IsNullOrWhiteSpace(transmitter) ? null : transmitter;
        if (string.Equals(Tuned, wanted, StringComparison.OrdinalIgnoreCase)) return false;
        Tuned = wanted;
        _lastTuned = wanted ?? _lastTuned;
        TunedChanged?.Invoke(wanted);
        return true;
    }

    public bool TuneFrequency(double megahertz)
    {
        if (!double.IsFinite(megahertz)) return false;
        RadioStationFacts? best = null;
        double bestDiff = double.PositiveInfinity;
        foreach (var station in _byQuest.Values)
        {
            double diff = Math.Abs(station.Frequency - megahertz);
            if (diff > FrequencyTolerance) continue;
            if (best is null || diff < bestDiff || (diff == bestDiff && StringComparer.OrdinalIgnoreCase.Compare(station.Transmitter, best.Transmitter) < 0))
            {
                best = station;
                bestDiff = diff;
            }
        }
        return best is not null && Tune(best.Transmitter);
    }

    public bool Off() => Tune(null);

    public bool Resume() => _lastTuned is { } last && StationOf(last) is not null && Tune(last);

    public bool InRange(double megahertz, Func<string, double?> distanceFo4Of) => _byQuest.Values.Any(station =>
        Math.Abs(station.Frequency - megahertz) <= FrequencyTolerance
        && (distanceFo4Of(station.Transmitter) is not { } distance || RadioSignal.IsAudible(station, distance)));

    public bool Muted { get; private set; }

    public bool SetMuted(bool muted)
    {
        if (Muted == muted) return false;
        Muted = muted;
        return true;
    }

    public RadioRoute Route(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest) || StationFor(quest) is not { } station) return RadioRoute.NotRadio;
        return !Muted && string.Equals(station.Transmitter, Tuned, StringComparison.OrdinalIgnoreCase) ? RadioRoute.Broadcast : RadioRoute.OffAir;
    }

    public RadioRoute RouteAt(string? quest, double distanceFo4Units)
    {
        if (string.IsNullOrWhiteSpace(quest) || StationFor(quest) is not { } station) return RadioRoute.NotRadio;
        if (Muted || !string.Equals(station.Transmitter, Tuned, StringComparison.OrdinalIgnoreCase)) return RadioRoute.OffAir;
        return RadioSignal.IsAudible(station, distanceFo4Units) ? RadioRoute.Broadcast : RadioRoute.OffAir;
    }

    public double SignalStrength(string? transmitter, double distanceFo4Units) =>
        transmitter is { } key && StationOf(key) is { } station ? RadioSignal.Strength(station, distanceFo4Units) : 0.0;

    public double SignalStrengthAt(string? transmitter, double listenerX, double listenerY, double? directDistanceFo4Units = null) =>
        transmitter is { } key && StationOf(key) is { } station ? RadioSignal.BestStrength(station, listenerX, listenerY, directDistanceFo4Units) : 0.0;

    public bool IsAvailableAt(string? transmitter, double listenerX, double listenerY) =>
        SignalStrengthAt(transmitter, listenerX, listenerY) > 0.0;

    public bool InRangeAt(double megahertz, double listenerX, double listenerY) => _byQuest.Values.Any(station =>
        Math.Abs(station.Frequency - megahertz) <= FrequencyTolerance
        && RadioSignal.BestStrength(station, listenerX, listenerY) > 0.0);

    public RadioRoute RouteAtPosition(string? quest, double listenerX, double listenerY, double? directDistanceFo4Units = null)
    {
        if (string.IsNullOrWhiteSpace(quest) || StationFor(quest) is not { } station) return RadioRoute.NotRadio;
        if (Muted || !string.Equals(station.Transmitter, Tuned, StringComparison.OrdinalIgnoreCase)) return RadioRoute.OffAir;
        return RadioSignal.BestStrength(station, listenerX, listenerY, directDistanceFo4Units) > 0.0 ? RadioRoute.Broadcast : RadioRoute.OffAir;
    }

    public bool IsUntuned(string? quest) => Route(quest) == RadioRoute.OffAir;

    public void Clear()
    {
        _byQuest.Clear();
        Muted = false;
        Tune(null);
        _lastTuned = null;
    }
}
