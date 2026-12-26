using System;
using System.Collections.Generic;
using Godot;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public sealed record WeatherLoopSound(SoundShotFacts Facts, bool Precipitation);

public sealed record WeatherSoundSet(IReadOnlyList<WeatherLoopSound> Loops, IReadOnlyList<SoundShotFacts> Thunder, uint? Flags = null);

public static class WeatherSounds
{
    private static readonly SessionRecordCache<string, WeatherSoundSet> Sets = new("weather sound", StringComparer.OrdinalIgnoreCase);

    public static WeatherSoundSet? SetOf(string? weatherKey)
    {
        if (string.IsNullOrWhiteSpace(weatherKey) || !GameLoader.HasLoadOrder) return null;
        return Sets.Get(weatherKey, records => Read(records, weatherKey));
    }

    public static bool TryPlayThunder(AudioStreamPlayer voice, string? weatherKey, float gainDb)
    {
        if (SetOf(weatherKey)?.Thunder is not { Count: > 0 } claps) return false;
        var facts = claps[Random.Shared.Next(claps.Count)];
        if (SoundDescriptors.Plan(facts) is not { } shot || GameAudio.Load(shot.File, shot.Looping) is not { } stream) return false;
        voice.Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld);
        voice.Stream = stream;
        voice.VolumeDb = gainDb + shot.VolumeDb;
        voice.PitchScale = shot.Pitch;
        voice.Play();
        return voice.Playing;
    }

    public static float ShelterAttenuationDb(float openSkyRatio, float precipExposure01, bool isInterior) =>
        RayTracedAcousticsSolver.EvaluateWeatherShelterAttenuationDb(openSkyRatio, precipExposure01, isInterior);

    public static float StepShelterDb(float currentShelterDb, float precipExposure01, float deltaSeconds)
    {
        bool isInterior = AcousticSpaceState.Shared.IsInterior;
        float openSky = RayTracedAudioEngine.Shared.IsEnvironmentTracingActive
            ? RayTracedAudioEngine.Shared.ListenerOpenSkyRatio
            : (isInterior ? 0f : precipExposure01);
        float targetDb = ShelterAttenuationDb(openSky, precipExposure01, isInterior);
        return RayTracedAcousticsSolver.SmoothExp(currentShelterDb, targetDb, deltaSeconds, 0.25f);
    }

    private static WeatherSoundSet? Read(RecordSource records, string weatherKey)
    {
        if (!GameLoader.TryParseKey(weatherKey, out var key) || records.Winner(key) is not { } weather) return null;
        if (!string.Equals(records.Info(weather).Signature, "WTHR", StringComparison.Ordinal)) return null;
        var loops = new List<WeatherLoopSound>();
        var thunder = new List<SoundShotFacts>();
        var decoded = CellAudioDoorway.DecodeWeather(records, weather);
        foreach (var entry in decoded.Sounds)
            if (entry.Sound is { } soundKey && records.Winner(soundKey) is { } sound && SoundDescriptors.ReadSound(records, sound) is { } facts)
            {
                if (WeaponWeatherSfxRules.IsThunder(entry.Type)) thunder.Add(facts);
                else loops.Add(new WeatherLoopSound(facts, WeaponWeatherSfxRules.IsPrecipitation(entry.Type)));
            }
        return new WeatherSoundSet(loops, thunder, decoded.Parameters?.Flags);
    }
}
