namespace OpenCommonwealth
{
using Godot;
using OpenCommonwealth.Services.Audio;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class WeatherAmbience
{
    private const float LoopBaseDb = -12f;
    private const float RemixStep = 0.005f;

    private readonly Dictionary<string, (AudioStreamPlayer Player, float BaseDb, string? Category, double Mix, float Gain)> _loops = new(StringComparer.OrdinalIgnoreCase);
    private WeatherCrossfade? _mixed;
    private float _shelterDb;

    public void Follow(in WeatherCrossfade fade, float precipExposure, float deltaSeconds, Func<float, AudioStreamPlayer> newPlayer)
    {
        if (_mixed is not { } mixed || Changed(mixed, fade)) Mix(fade, newPlayer);
        if (_loops.Count == 0) return;
        _shelterDb = WeatherSounds.StepShelterDb(_shelterDb, precipExposure, deltaSeconds);
        foreach (var (player, baseDb, category, mix, gain) in _loops.Values)
            if (GodotObject.IsInstanceValid(player)) player.VolumeDb = baseDb + CategoryVoices.MixChangeDb(category, mix) + _shelterDb + Mathf.LinearToDb(gain);
    }

    private static bool Changed(in WeatherCrossfade old, in WeatherCrossfade next) =>
        !string.Equals(old.FromKey, next.FromKey, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(old.ToKey, next.ToKey, StringComparison.OrdinalIgnoreCase)
        || (next.ToKey is not null && Math.Abs(old.Progress - next.Progress) >= RemixStep);

    private void Mix(in WeatherCrossfade fade, Func<float, AudioStreamPlayer> newPlayer)
    {
        var from = WeatherSounds.SetOf(fade.FromKey);
        var to = WeatherSounds.SetOf(fade.ToKey);
        _mixed = (fade.FromKey is not null && from is null) || (fade.ToKey is not null && to is null) ? null : fade;
        var outgoing = from?.Loops ?? [];
        var incoming = fade.ToKey is null ? null : to?.Loops ?? [];
        var gains = WeatherLoopMix.Gains(outgoing.Select(Entry), incoming?.Select(Entry), fade);

        foreach (var key in _loops.Keys.Where(key => !gains.ContainsKey(key)).ToList()) Remove(key);
        foreach (var loop in outgoing.Concat(incoming ?? []))
        {
            var key = loop.Facts.Key;
            if (!gains.TryGetValue(key, out var gain)) continue;
            if (_loops.TryGetValue(key, out var held))
            {
                _loops[key] = (held.Player, held.BaseDb, held.Category, held.Mix, gain);
                continue;
            }
            if (SoundDescriptors.Plan(loop.Facts) is not { } shot || GameAudio.Load(shot.File, true) is not { } stream) continue;
            float baseDb = LoopBaseDb + shot.VolumeDb;
            var player = newPlayer(baseDb + _shelterDb + Mathf.LinearToDb(gain));
            player.Stream = stream;
            player.PitchScale = shot.Pitch;
            player.SetMeta(CategoryVoices.OwnedMixMeta, true);
            player.Play();
            _loops[key] = (player, baseDb, shot.Category, SoundCategoryMix.Shared.Volume(shot.Category), gain);
        }
    }

    private static WeatherLoopEntry Entry(WeatherLoopSound loop) => new(loop.Facts.Key, loop.Precipitation);

    private void Remove(string key)
    {
        if (!_loops.Remove(key, out var loop) || !GodotObject.IsInstanceValid(loop.Player)) return;
        loop.Player.Stop();
        loop.Player.QueueFree();
    }
}
}
