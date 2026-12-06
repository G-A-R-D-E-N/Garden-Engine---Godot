using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Audio;

public interface IAudioSelectionHost
{
    int Pick(int count);
}

public interface ISoundVariationHost : IAudioSelectionHost
{
    double NextUnit();
    double FrequencyFactor(int shift);
}

public static class MusicPlaylist
{
    // Constraint: engine placeholder, the follow-up is any other file of the music type, UNVERIFIED against Fallout 4's music type timing.
    public static string? Next(IReadOnlyList<string> files, string? previous, IAudioSelectionHost host)
    {
        if (files.Count == 0) return null;
        var others = files.Where(f => !string.Equals(f, previous, StringComparison.OrdinalIgnoreCase)).ToList();
        var pool = others.Count > 0 ? others : files;
        return pool[host.Pick(pool.Count)];
    }
}

public sealed record SoundShotFacts(
    string Key,
    IReadOnlyList<string> Files,
    int FrequencyShift = 0,
    int FrequencyVariance = 0,
    double AttenuationDb = 0,
    double DbVariance = 0,
    bool Looping = false,
    string? Category = null,
    IReadOnlyList<SoundShotFacts>? Children = null);

public readonly record struct SoundShot(string File, int FileIndex, float Pitch, float VolumeDb, bool Looping);

public sealed class SoundVariationPool
{
    public const float SilentDb = -80f;

    private readonly Dictionary<string, int> _last = new(StringComparer.OrdinalIgnoreCase);

    public static SoundVariationPool Shared { get; } = new();

    public int? LastIndex(string key) => _last.TryGetValue(key, out var index) ? index : null;

    // Requires: the host picks within the count, supplies a unit draw, and maps shifts to pitch scales.
    public SoundShot? Plan(SoundShotFacts facts, ISoundVariationHost host, SoundCategoryMix? mix = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Children is { Count: > 0 } children)
        {
            int child = Math.Clamp(host.Pick(children.Count), 0, children.Count - 1);
            return Plan(children[child], host, mix);
        }
        if (facts.Files.Count == 0) return null;
        double categoryVolume = mix?.Volume(facts.Category) ?? 1.0;
        if (!(categoryVolume > 0)) return null;
        int index = Choose(facts, host);
        _last[facts.Key] = index;
        int variance = Math.Abs(facts.FrequencyVariance);
        int shift = Math.Clamp(facts.FrequencyShift + (int)Math.Round((Unit(host) * 2 - 1) * variance), -100, 100);
        double factor = host.FrequencyFactor(shift) * (mix?.Frequency(facts.Category) ?? 1.0);
        float pitch = double.IsFinite(factor) && factor > 0 ? (float)factor : 1f;
        double db = -Math.Abs(facts.AttenuationDb) - Unit(host) * Math.Abs(facts.DbVariance) + 20 * Math.Log10(categoryVolume);
        float volume = (float)Math.Max(SilentDb, db);
        return new SoundShot(facts.Files[index], index, pitch, volume, facts.Looping);
    }

    public void Clear() => _last.Clear();

    private int Choose(SoundShotFacts facts, IAudioSelectionHost host)
    {
        int count = facts.Files.Count;
        if (count == 1) return 0;
        int? previous = _last.TryGetValue(facts.Key, out var last) && last < count ? last : null;
        if (previous is not { } skip) return Math.Clamp(host.Pick(count), 0, count - 1);
        int draw = Math.Clamp(host.Pick(count), 0, count - 1);
        return draw == skip ? (draw + 1) % count : draw;
    }

    private static double Unit(ISoundVariationHost host)
    {
        double value = host.NextUnit();
        return double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5;
    }
}

public sealed record SoundCategoryFacts(string Key, string? Parent, double StaticVolume = 1.0, uint Flags = 0);

public sealed class SoundCategoryMix
{
    public const int MaxDepth = 32;

    private readonly Dictionary<string, SoundCategoryFacts> _facts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _volume = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _frequency = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _muted = new(StringComparer.OrdinalIgnoreCase);

    public static SoundCategoryMix Shared { get; } = new();

    public bool IsDefined(string key) => _facts.ContainsKey(key);

    public void Define(SoundCategoryFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (string.IsNullOrWhiteSpace(facts.Key)) return;
        _facts[facts.Key] = facts with { StaticVolume = Fraction(facts.StaticVolume) };
    }

    public void SetVolume(string key, double volume)
    {
        if (!string.IsNullOrWhiteSpace(key)) _volume[key] = Fraction(volume);
    }

    public void SetFrequency(string key, double factor)
    {
        if (!string.IsNullOrWhiteSpace(key)) _frequency[key] = double.IsFinite(factor) && factor > 0 ? factor : 1.0;
    }

    public void SetMuted(string key, bool muted)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        if (muted) _muted.Add(key);
        else _muted.Remove(key);
    }

    public IReadOnlyList<string> Chain(string? key)
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var at = key; !string.IsNullOrWhiteSpace(at) && chain.Count < MaxDepth && seen.Add(at!); at = _facts.TryGetValue(at!, out var facts) ? facts.Parent : null)
            chain.Add(at!);
        return chain;
    }

    public double Volume(string? key)
    {
        double volume = 1.0;
        foreach (var at in Chain(key))
        {
            if (_muted.Contains(at)) return 0;
            if (_facts.TryGetValue(at, out var facts)) volume *= facts.StaticVolume;
            if (_volume.TryGetValue(at, out var runtime)) volume *= runtime;
        }
        return volume;
    }

    public double Frequency(string? key)
    {
        double factor = 1.0;
        foreach (var at in Chain(key))
            if (_frequency.TryGetValue(at, out var runtime)) factor *= runtime;
        return factor;
    }

    public void Clear()
    {
        _facts.Clear();
        _volume.Clear();
        _frequency.Clear();
        _muted.Clear();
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
    int DensityPercent);

public readonly record struct ReverbMix(float RoomSize, float Damping, float Spread, float Wet, float Dry, float PredelayMs)
{
    public const int MinDecayMs = 100;
    public const int MaxDecayMs = 20000;

    // Constraint: REVB to Godot AudioEffectReverb is an approximation, UNVERIFIED against the Fallout 4 mixer.
    public static ReverbMix From(ReverbFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        double decay = Math.Clamp(facts.DecayMs, MinDecayMs, MaxDecayMs);
        float room = (float)(Math.Log(decay / MinDecayMs) / Math.Log((double)MaxDecayMs / MinDecayMs));
        float hfRatio = Math.Clamp(facts.DecayHfRatioHundredths / 100f, 0.1f, 2f);
        float damping = Math.Clamp(1f - hfRatio / 2f, 0f, 1f);
        double wetDb = Math.Min(0, facts.RoomFilterDb + facts.ReverbAmpDecibels);
        float wet = (float)Math.Clamp(Math.Pow(10, wetDb / 20) * 0.5, 0, 0.5);
        float spread = Math.Clamp(facts.DiffusionPercent / 100f, 0f, 1f);
        float predelay = Math.Clamp(facts.ReverbDelayMs, 0, 500);
        return new ReverbMix(room, damping, spread, wet, 1f, predelay);
    }
}

public sealed record AcousticSpaceFacts(string Key, bool IsInterior, double WeatherAttenuationDb = 0, string? LoopingSound = null, ReverbFacts? Reverb = null);

public sealed class AcousticSpaceState
{
    public static AcousticSpaceState Shared { get; } = new();

    public AcousticSpaceFacts? Current { get; private set; }

    public ReverbMix? Reverb => Current?.Reverb is { } reverb ? ReverbMix.From(reverb) : null;

    public double WeatherAttenuationDb => Current is { } space ? -Math.Abs(space.WeatherAttenuationDb) : 0;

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

public sealed record RadioStationFacts(string Transmitter, string Quest, double Frequency);

public sealed class RadioBroadcaster
{
    public const double FrequencyTolerance = 0.05;

    private readonly Dictionary<string, RadioStationFacts> _byQuest = new(StringComparer.OrdinalIgnoreCase);

    public static RadioBroadcaster Shared { get; } = new();

    public string? Tuned { get; private set; }

    public double? TunedFrequency => Tuned is { } transmitter ? StationOf(transmitter)?.Frequency : null;

    public IReadOnlyCollection<RadioStationFacts> Stations => _byQuest.Values;

    public event Action<string?>? TunedChanged;

    public void Register(RadioStationFacts station)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (string.IsNullOrWhiteSpace(station.Transmitter) || string.IsNullOrWhiteSpace(station.Quest)) return;
        _byQuest[station.Quest] = station;
    }

    public bool Unregister(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest) || !_byQuest.Remove(quest, out var removed)) return false;
        if (Tuned is { } tuned && string.Equals(removed.Transmitter, tuned, StringComparison.OrdinalIgnoreCase) && StationOf(tuned) is null)
            Off();
        return true;
    }

    public void ReplaceStations(IEnumerable<RadioStationFacts> stations)
    {
        _byQuest.Clear();
        foreach (var station in stations) Register(station);
        if (Tuned is { } tuned && StationOf(tuned) is null) Off();
    }

    public RadioStationFacts? StationOf(string transmitter) =>
        _byQuest.Values.FirstOrDefault(s => string.Equals(s.Transmitter, transmitter, StringComparison.OrdinalIgnoreCase));

    public bool Tune(string? transmitter)
    {
        var wanted = string.IsNullOrWhiteSpace(transmitter) ? null : transmitter;
        if (string.Equals(Tuned, wanted, StringComparison.OrdinalIgnoreCase)) return false;
        Tuned = wanted;
        TunedChanged?.Invoke(wanted);
        return true;
    }

    public bool TuneFrequency(double megahertz)
    {
        if (!double.IsFinite(megahertz)) return false;
        var station = _byQuest.Values
            .Where(s => Math.Abs(s.Frequency - megahertz) <= FrequencyTolerance)
            .OrderBy(s => Math.Abs(s.Frequency - megahertz))
            .ThenBy(s => s.Transmitter, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return station is not null && Tune(station.Transmitter);
    }

    public bool Off() => Tune(null);

    public bool Muted { get; private set; }

    public bool SetMuted(bool muted)
    {
        if (Muted == muted) return false;
        Muted = muted;
        return true;
    }

    public RadioRoute Route(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest) || !_byQuest.TryGetValue(quest, out var station)) return RadioRoute.NotRadio;
        return !Muted && string.Equals(station.Transmitter, Tuned, StringComparison.OrdinalIgnoreCase) ? RadioRoute.Broadcast : RadioRoute.OffAir;
    }

    public void Clear()
    {
        _byQuest.Clear();
        Muted = false;
        Tune(null);
    }
}
