using System;
using Godot;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class WeatherSounds
{
    private static readonly SessionRecordCache<string, SoundShotFacts> Facts = new("weather sound", StringComparer.OrdinalIgnoreCase);

    public static SoundShotFacts? FactsOf(string? weatherKey, WeatherSfxCue cue)
    {
        if (string.IsNullOrWhiteSpace(weatherKey) || !GameLoader.HasLoadOrder) return null;
        return Facts.Get($"wthr|{weatherKey}|{cue}", records => WeatherFacts(records, weatherKey, cue));
    }

    public static bool TryPlayThunder(AudioStreamPlayer voice, string? weatherKey, float gainDb)
    {
        if (FactsOf(weatherKey, WeatherSfxCue.Thunder) is not { } facts) return false;
        if (SoundDescriptors.Plan(facts) is not { } shot || GameAudio.Load(shot.File, shot.Looping) is not { } stream) return false;
        voice.Stream = stream;
        voice.VolumeDb = gainDb + shot.VolumeDb;
        voice.PitchScale = shot.Pitch;
        voice.Play();
        return voice.Playing;
    }

    private static SoundShotFacts? WeatherFacts(RecordSource records, string weatherKey, WeatherSfxCue cue)
    {
        if (!GameLoader.TryParseKey(weatherKey, out var key) || records.Winner(key) is not { } weather) return null;
        if (!string.Equals(records.Environment.Info(weather).Signature, "WTHR", StringComparison.Ordinal)) return null;
        var field = WeaponWeatherSfxRules.PickWeatherField(SoundDescriptors.SchemaPaths("WTHR"), cue);
        return field is { } path ? SoundDescriptors.ReadSound(records, records.Link(weather, path)) : null;
    }
}
