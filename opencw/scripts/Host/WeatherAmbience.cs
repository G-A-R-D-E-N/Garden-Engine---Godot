namespace OpenCommonwealth
{
using Godot;
using OpenCommonwealth.Services.Audio;
using System;
using System.Collections.Generic;

internal sealed class WeatherAmbience
{
    private const float LoopBaseDb = -12f;

    private readonly List<(AudioStreamPlayer Player, float BaseDb)> _loops = new();
    private string? _key;
    private float _shelterDb;

    public void Follow(string? weatherKey, float precipExposure, float deltaSeconds, Func<float, AudioStreamPlayer> newPlayer)
    {
        if (!string.Equals(weatherKey, _key, StringComparison.OrdinalIgnoreCase))
        {
            _key = weatherKey;
            Start(newPlayer);
        }
        if (_loops.Count == 0) return;
        _shelterDb = WeatherSounds.StepShelterDb(_shelterDb, precipExposure, deltaSeconds);
        foreach (var (player, baseDb) in _loops)
            if (GodotObject.IsInstanceValid(player)) player.VolumeDb = baseDb + _shelterDb;
    }

    private void Start(Func<float, AudioStreamPlayer> newPlayer)
    {
        Stop();
        if (WeatherSounds.SetOf(_key) is not { } set) return;
        foreach (var facts in set.Loops)
        {
            if (SoundDescriptors.Plan(facts) is not { } shot || GameAudio.Load(shot.File, true) is not { } stream) continue;
            float baseDb = LoopBaseDb + shot.VolumeDb;
            var player = newPlayer(baseDb + _shelterDb);
            player.Stream = stream;
            player.PitchScale = shot.Pitch;
            player.Play();
            _loops.Add((player, baseDb));
        }
    }

    private void Stop()
    {
        foreach (var (player, _) in _loops)
            if (GodotObject.IsInstanceValid(player))
            {
                player.Stop();
                player.QueueFree();
            }
        _loops.Clear();
    }
}
}
