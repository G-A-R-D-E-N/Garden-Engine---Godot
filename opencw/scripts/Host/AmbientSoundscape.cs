using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

internal sealed class AmbientSoundscape
{
    private readonly Dictionary<string, Layer> _layers = new(StringComparer.OrdinalIgnoreCase);
    private float _offsetDb;
    private bool _rollDue;

    public static AmbientSoundscape Shared { get; } = new();

    public bool Want(IReadOnlyList<AmbientSound> sounds, float offsetDb)
    {
        var wanted = sounds.GroupBy(sound => sound.Facts.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        foreach (var (key, layer) in _layers)
        {
            bool listed = wanted.Remove(key, out var next);
            changed |= listed != layer.Listed;
            layer.Listed = listed;
            if (next is null) continue;
            (layer.Rules, layer.Failed) = (next, null);
            if (layer.Busy && layer.LoopStale) layer.Stop();
        }
        foreach (var (key, rules) in wanted) _layers[key] = new Layer { Rules = rules, Listed = true };
        _offsetDb = offsetDb;
        _rollDue = true;
        return changed || wanted.Count > 0;
    }

    public void Silence()
    {
        foreach (var layer in _layers.Values) layer.Listed = false;
    }

    public void Clear()
    {
        foreach (var layer in _layers.Values) layer.Stop();
        _layers.Clear();
    }

    public void Roll()
    {
        _rollDue = false;
        if (_layers.Count == 0) return;
        uint? weather = CurrentWeatherFlags();
        foreach (var layer in _layers.Values)
        {
            bool allowed = false;
            for (int i = 0; i < layer.Rules.Length; i++)
            {
                if (AmbientSoundRules.WeatherAllows(layer.Rules[i].Flags, weather))
                {
                    allowed = true;
                    break;
                }
            }
            layer.Allowed = allowed;
            if (!layer.Audible) continue;
            if (layer.Busy)
            {
                if (AmbientSoundRules.HasGate(layer.Facts) && !layer.GatesHold()) layer.Allowed = false;
                continue;
            }
            if (AmbientSoundRules.Pick(layer.Rules, weather, Random.Shared) is { } rule && SoundDescriptors.Plan(rule.Facts) is { } shot)
                layer.Open(shot, rule.Loop);
        }
    }

    public void Step(Node host, float seconds)
    {
        if (_rollDue) Roll();
        foreach (var (key, layer) in _layers)
        {
            layer.Attach(host, _offsetDb);
            layer.Fade(seconds, _offsetDb);
            if (!layer.Listed && !layer.Busy) _layers.Remove(key);
        }
    }

    private static uint? CurrentWeatherFlags() =>
        Lighting.EnvironmentController.Active is { } controller && controller.TryGetCurrentWeatherKey(out var key)
            ? WeatherSounds.SetOf(key)?.Flags
            : null;

    private sealed class Layer
    {
        private Task<ChunkedAudioStreamBuffer?>? _opening;
        private ChunkedStreamPlayer? _player;
        private SoundShot _shot;
        private bool _loop;
        private float _gain;
        private float _lastVolumeDb = float.NaN;
        private double _mix;

        public required AmbientSound[] Rules { get; set; }
        public SoundShotFacts Facts => Rules[0].Facts;
        public string? Failed { get; set; }
        public bool Listed { get; set; }
        public bool Allowed { get; set; }
        public bool Audible => Listed && Allowed;
        public bool Busy => _opening is not null || _player is not null;
        public bool LoopStale => AmbientSoundRules.LoopChanged(_loop, _shot.Looping, Rules);

        public void Open(SoundShot shot, bool looping)
        {
            if (shot.File == Failed) return;
            _shot = shot;
            _mix = SoundCategoryMix.Shared.Volume(shot.Category);
            bool loop = _loop = looping || shot.Looping;
            _opening = Task.Run(() => GameAudio.OpenStream(shot.File, loop));
        }

        public bool GatesHold()
        {
            var gates = _shot.Gates;
            if (gates is null) return true;
            for (int i = 0; i < gates.Count; i++)
                if (!Holds(gates[i])) return false;
            return true;
        }

        private static bool Holds(string gate) =>
            !Services.GameLoader.TryParseKey(gate, out var key) || SoundDescriptors.GateHolds(key);

        public void Attach(Node host, float offsetDb)
        {
            if (_opening is not { IsCompleted: true } done) return;
            _opening = null;
            var buffer = done.IsCompletedSuccessfully ? done.Result : null;
            if (!Audible)
            {
                buffer?.Dispose();
                return;
            }
            _gain = _loop ? 0f : 1f;
            float vol = VolumeDb(offsetDb);
            _lastVolumeDb = vol;
            _player = buffer is null ? null : ChunkedStreamPlayer.Play(host, buffer, _shot.File, vol, MixBuses.Effects);
            if (_player is not null)
            {
                _player.PitchScale = _shot.Pitch;
                _player.SetMeta(CategoryVoices.OwnedMixMeta, true);
                return;
            }
            Failed = _shot.File;
            GD.PushWarning($"[Audio] {_shot.File}: ambient playback did not start. {done.Exception?.GetBaseException().Message}");
        }

        public void Fade(float seconds, float offsetDb)
        {
            if (_player is null) return;
            _gain = AmbientSoundRules.Fade(_gain, Audible, seconds, CellAudioPreparation.DefaultFadeSeconds);
            if (!GodotObject.IsInstanceValid(_player) || !_player.Playing || (!Audible && _gain <= 0f))
            {
                Stop();
                return;
            }
            float vol = VolumeDb(offsetDb);
            if (vol != _lastVolumeDb)
            {
                _lastVolumeDb = vol;
                _player.VolumeDb = vol;
            }
        }

        public void Stop()
        {
            _opening?.ContinueWith(static done => done.Result?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
            _opening = null;
            if (_player is not null && GodotObject.IsInstanceValid(_player)) _player.Stop();
            _player = null;
            _lastVolumeDb = float.NaN;
        }

        private float VolumeDb(float offsetDb) =>
            Math.Max(SoundVariationPool.SilentDb, CellAudioTransition.AmbienceVolumeDb(_shot) + offsetDb + Mathf.LinearToDb(_gain)) + CategoryVoices.MixChangeDb(_shot.Category, _mix);
    }
}
