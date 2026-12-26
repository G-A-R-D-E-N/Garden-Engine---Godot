using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Interaction;

internal sealed class ImageSpaceCrossFadeTrack
{
    private readonly Dictionary<string, ImageSpaceSavedEntry> _fading = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _keyScratch = [];
    private string? _current;
    private double _weight;
    private double _startWeight;
    private double _currentElapsed;
    private string? _from;
    private double _fromWeight;
    private double _fromStartWeight;
    private double _fromElapsed;
    private double _duration;
    private double _elapsed;
    private bool _removing;

    public string? Current => _current;
    public double Weight => _weight;
    public string? Previous => _from;
    public double PreviousWeight => _fromWeight;
    public bool IsRemoving => _removing;

    public void AddActiveKeys(HashSet<string> keys)
    {
        if (_current is not null && (_weight > 0.0 || !_removing)) keys.Add(_current);
        if (_from is not null && _fromWeight > 0.0) keys.Add(_from);
        foreach (var entry in _fading.Values) if (entry.Weight > 0.0) keys.Add(entry.Key);
    }

    public bool IsActive(string modifierKey)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(_current, modifierKey) && (_weight > 0.0 || !_removing)) return true;
        if (StringComparer.OrdinalIgnoreCase.Equals(_from, modifierKey) && _fromWeight > 0.0) return true;
        return _fading.TryGetValue(modifierKey, out var fading) && fading.Weight > 0.0;
    }

    public double WeightOf(string modifierKey)
    {
        double weight = 0.0;
        if (StringComparer.OrdinalIgnoreCase.Equals(_current, modifierKey)) weight += _weight;
        if (StringComparer.OrdinalIgnoreCase.Equals(_from, modifierKey)) weight += _fromWeight;
        if (_fading.TryGetValue(modifierKey, out var fading)) weight += fading.Weight;
        return weight;
    }

    public void ApplyCrossFade(string modifierKey, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0.0)
        {
            Reset();
            _current = modifierKey;
            _currentElapsed = 0.0;
            _weight = 1.0;
            _startWeight = 1.0;
            return;
        }
        SnapshotFadingStartWeights();
        if (StringComparer.OrdinalIgnoreCase.Equals(_current, modifierKey))
        {
            _startWeight = _weight;
            _fromStartWeight = _fromWeight;
            _duration = duration;
            _elapsed = 0.0;
            _removing = false;
            return;
        }
        if (_from is not null && _fromWeight > 0.0)
            _fading[_from] = new(_from, _fromWeight, _fromWeight, _fromElapsed);
        if (_current is not null && _weight > 0.0)
        {
            _from = _current;
            _fromElapsed = _currentElapsed;
            _fromWeight = _weight;
            _fromStartWeight = _weight;
        }
        else
        {
            _from = null;
            _fromWeight = 0.0;
            _fromStartWeight = 0.0;
        }
        _current = modifierKey;
        if (_fading.Remove(modifierKey, out var resumed))
        {
            _currentElapsed = resumed.Elapsed;
            _weight = resumed.Weight;
        }
        else
        {
            _currentElapsed = 0.0;
            _weight = 0.0;
        }
        _startWeight = _weight;
        _duration = duration;
        _elapsed = 0.0;
        _removing = false;
    }

    public bool TryPopTo(string fromModifierKey, string? toModifierKey, double strength = 1.0)
    {
        bool owned = false;
        double weight = strength;
        if (StringComparer.OrdinalIgnoreCase.Equals(_current, fromModifierKey))
        {
            owned = true;
            weight = _weight > 0.0 ? _weight : strength;
            if (!string.IsNullOrWhiteSpace(toModifierKey))
            {
                _fading.Remove(toModifierKey);
                if (StringComparer.OrdinalIgnoreCase.Equals(_from, toModifierKey))
                {
                    weight = Math.Max(weight, _fromWeight);
                    _from = null;
                    _fromWeight = 0.0;
                    _fromStartWeight = 0.0;
                    _fromElapsed = 0.0;
                }
                _current = toModifierKey;
                _currentElapsed = 0.0;
                _weight = weight;
                _startWeight = weight;
                _removing = false;
                return true;
            }
            Remove(fromModifierKey);
            return true;
        }
        if (StringComparer.OrdinalIgnoreCase.Equals(_from, fromModifierKey))
        {
            owned = true;
            weight = _fromWeight > 0.0 ? _fromWeight : strength;
            if (!string.IsNullOrWhiteSpace(toModifierKey))
            {
                _fading.Remove(toModifierKey);
                if (StringComparer.OrdinalIgnoreCase.Equals(_current, toModifierKey))
                {
                    _weight = Math.Max(_weight, weight);
                    _startWeight = _weight;
                    _from = null;
                    _fromWeight = 0.0;
                    _fromStartWeight = 0.0;
                    _fromElapsed = 0.0;
                    _removing = false;
                    return true;
                }
                _from = toModifierKey;
                _fromElapsed = 0.0;
                _fromWeight = weight;
                _fromStartWeight = weight;
                return true;
            }
            Remove(fromModifierKey);
            return true;
        }
        if (_fading.Remove(fromModifierKey, out var fading))
        {
            owned = true;
            if (!string.IsNullOrWhiteSpace(toModifierKey))
            {
                double nextWeight = fading.Weight > 0.0 ? fading.Weight : strength;
                double nextStart = fading.StartWeight > 0.0 ? fading.StartWeight : strength;
                if (StringComparer.OrdinalIgnoreCase.Equals(_current, toModifierKey))
                {
                    _weight = Math.Max(_weight, nextWeight);
                    _startWeight = Math.Max(_startWeight, nextStart);
                    _removing = false;
                }
                else if (StringComparer.OrdinalIgnoreCase.Equals(_from, toModifierKey))
                {
                    _fromWeight = Math.Max(_fromWeight, nextWeight);
                    _fromStartWeight = Math.Max(_fromStartWeight, nextStart);
                }
                else
                {
                    _fading[toModifierKey] = new(toModifierKey, nextWeight, nextStart, 0.0);
                }
            }
        }
        return owned;
    }

    public void Remove(string modifierKey)
    {
        _fading.Remove(modifierKey);
        if (StringComparer.OrdinalIgnoreCase.Equals(_current, modifierKey))
        {
            _current = null;
            _weight = 0.0;
            _startWeight = 0.0;
            _removing = false;
            if (_from is null && _fading.Count == 0)
            {
                _duration = 0.0;
                _elapsed = 0.0;
            }
        }
        if (StringComparer.OrdinalIgnoreCase.Equals(_from, modifierKey))
        {
            _from = null;
            _fromWeight = 0.0;
            _fromStartWeight = 0.0;
        }
    }

    public void RemoveCrossFade(double duration)
    {
        if ((_current is null && _from is null && _fading.Count == 0) || !double.IsFinite(duration) || duration <= 0.0)
        {
            Reset();
            return;
        }
        _startWeight = _weight;
        _fromStartWeight = _fromWeight;
        SnapshotFadingStartWeights();
        _duration = duration;
        _elapsed = 0.0;
        _removing = true;
    }

    public void Tick(double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0.0) return;
        if (_fading.Count > 0)
        {
            _keyScratch.Clear();
            foreach (var key in _fading.Keys) _keyScratch.Add(key);
            for (int i = 0; i < _keyScratch.Count; i++)
            {
                var key = _keyScratch[i];
                _fading[key] = _fading[key] with { Elapsed = Math.Min(float.MaxValue, _fading[key].Elapsed + delta) };
            }
            _keyScratch.Clear();
        }
        if (_current is not null) _currentElapsed = Math.Min(float.MaxValue, _currentElapsed + delta);
        if (_from is not null) _fromElapsed = Math.Min(float.MaxValue, _fromElapsed + delta);
        if (_duration <= 0.0) return;
        _elapsed += delta;
        double t = Math.Clamp(_elapsed / _duration, 0.0, 1.0);
        if (_fading.Count > 0)
        {
            _keyScratch.Clear();
            foreach (var key in _fading.Keys) _keyScratch.Add(key);
            for (int i = 0; i < _keyScratch.Count; i++)
            {
                var key = _keyScratch[i];
                _fading[key] = _fading[key] with { Weight = _fading[key].StartWeight * (1.0 - t) };
            }
            _keyScratch.Clear();
        }
        if (_removing)
        {
            _weight = _startWeight * (1.0 - t);
            if (_from is not null) _fromWeight = _fromStartWeight * (1.0 - t);
            if (t >= 1.0) Reset();
            return;
        }
        if (_current is not null) _weight = _startWeight + (1.0 - _startWeight) * t;
        if (_from is not null) _fromWeight = _fromStartWeight * (1.0 - t);
        if (t >= 1.0)
        {
            _fading.Clear();
            _from = null;
            _fromWeight = 0.0;
            _fromStartWeight = 0.0;
            _duration = 0.0;
            _elapsed = 0.0;
        }
    }

    public void ExpireTimed(Func<string, double, ImageSpaceModifierProfile> resolve)
    {
        if (_fading.Count > 0)
        {
            _keyScratch.Clear();
            foreach (var pair in _fading)
            {
                var entry = pair.Value;
                var profile = resolve(entry.Key, entry.Elapsed);
                if (profile.Animatable && profile.Duration > 0.0 && entry.Elapsed >= profile.Duration) _keyScratch.Add(pair.Key);
            }
            for (int i = 0; i < _keyScratch.Count; i++) _fading.Remove(_keyScratch[i]);
            _keyScratch.Clear();
        }
        if (_from is not null)
        {
            var profile = resolve(_from, _fromElapsed);
            if (profile.Animatable && profile.Duration > 0.0 && _fromElapsed >= profile.Duration)
            {
                _from = null;
                _fromWeight = 0.0;
                _fromStartWeight = 0.0;
            }
        }
    }

    public void ExpireTimedCurrent(Func<string, double, ImageSpaceModifierProfile> resolve)
    {
        if (_current is null || _weight <= 0.0) return;
        var profile = resolve(_current, _currentElapsed);
        if (profile.Animatable && profile.Duration > 0.0 && _currentElapsed >= profile.Duration) Remove(_current);
    }

    public void Clear()
    {
        _currentElapsed = 0.0;
        _fromElapsed = 0.0;
        Reset();
    }

    public ImageSpaceSavedState ToSavedState(ImageSpaceSavedEntry[] applied)
    {
        var fading = _fading.Values.ToList();
        if (_from is not null)
            fading.Add(new(_from, _fromWeight, _fromStartWeight, _fromElapsed));
        return new ImageSpaceSavedState(1, applied, fading.ToArray(), _current, _weight,
            _startWeight, _currentElapsed, _duration, _elapsed, _removing);
    }

    public void Restore(ImageSpaceSavedState state)
    {
        Clear();
        foreach (var entry in state.Fading) _fading[entry.Key] = entry;
        _current = state.Current;
        _weight = state.CurrentWeight;
        _startWeight = state.CurrentStartWeight;
        _currentElapsed = state.CurrentElapsed;
        _duration = state.Duration;
        _elapsed = state.TransitionElapsed;
        _removing = state.Removing;
    }

    public void Accumulate(ref ImageSpaceBlendAccumulator acc, Func<string, double, ImageSpaceModifierProfile> resolve)
    {
        foreach (var entry in _fading.Values)
            if (entry.Weight > 0.0) acc.Add(resolve(entry.Key, entry.Elapsed), entry.Weight);
        if (_current is not null && _weight > 0.0)
            acc.Add(resolve(_current, _currentElapsed), _weight);
        if (_from is not null && _fromWeight > 0.0)
            acc.Add(resolve(_from, _fromElapsed), _fromWeight);
    }

    private void SnapshotFadingStartWeights()
    {
        if (_fading.Count == 0) return;
        _keyScratch.Clear();
        foreach (var key in _fading.Keys) _keyScratch.Add(key);
        for (int i = 0; i < _keyScratch.Count; i++)
        {
            var key = _keyScratch[i];
            _fading[key] = _fading[key] with { StartWeight = _fading[key].Weight };
        }
        _keyScratch.Clear();
    }

    private void Reset()
    {
        _fading.Clear();
        _current = null;
        _weight = 0.0;
        _startWeight = 0.0;
        _from = null;
        _fromWeight = 0.0;
        _fromStartWeight = 0.0;
        _duration = 0.0;
        _elapsed = 0.0;
        _removing = false;
    }
}
