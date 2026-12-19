using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Interaction;

public sealed class ImageSpaceModifierBlender
{
    public const string SectionName = "image.space.modifiers.json";
    private readonly ImageSpaceCrossFadeTrack _crossFade = new();
    private readonly Dictionary<string, double> _applied = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _appliedElapsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSpaceModifierProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSpaceModifierProfile> _resolvedProfiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Radicle.Interop.ImageSpaceModifier?> _resolvedModifiers = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, ImageSpaceModifierProfile?>? _profileResolver;
    private Func<string, Radicle.Interop.ImageSpaceModifier?>? _modifierResolver;

    public static ImageSpaceModifierBlender Current { get; } = new();

    public Func<string, ImageSpaceModifierProfile?>? ProfileResolver
    {
        get => _profileResolver;
        set { _profileResolver = value; _resolvedProfiles.Clear(); }
    }

    public Func<string, Radicle.Interop.ImageSpaceModifier?>? ModifierResolver
    {
        get => _modifierResolver;
        set { _modifierResolver = value; _resolvedModifiers.Clear(); }
    }

    public void ClearResolvedProfiles()
    {
        _resolvedProfiles.Clear();
        _resolvedModifiers.Clear();
    }

    public string? CurrentCrossFade => _crossFade.Current;
    public double CrossFadeWeight => _crossFade.Weight;
    public string? PreviousCrossFade => _crossFade.Previous;
    public double PreviousCrossFadeWeight => _crossFade.PreviousWeight;
    public bool IsCrossFadeRemoving => _crossFade.IsRemoving;

    public int ActiveCount
    {
        get
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _applied)
                if (pair.Value > 0.0) keys.Add(pair.Key);
            _crossFade.AddActiveKeys(keys);
            return keys.Count;
        }
    }

    public void RegisterProfile(string modifierKey, ImageSpaceModifierProfile profile)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        _profiles[modifierKey] = profile;
    }

    public bool IsActive(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return false;
        if (_applied.TryGetValue(modifierKey, out var strength) && strength > 0.0) return true;
        return _crossFade.IsActive(modifierKey);
    }

    public double WeightOf(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return 0.0;
        double weight = _applied.TryGetValue(modifierKey, out var applied) ? applied : 0.0;
        return weight + _crossFade.WeightOf(modifierKey);
    }

    public void Apply(string modifierKey, double strength = 1.0)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        double clamped = Sanitize(strength);
        if (clamped <= 0.0)
        {
            _applied.Remove(modifierKey);
            _appliedElapsed.Remove(modifierKey);
            return;
        }
        _applied[modifierKey] = clamped;
        _appliedElapsed[modifierKey] = 0.0;
    }

    public void ApplyCrossFade(string modifierKey, double fadeDuration = 1.0)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        _crossFade.ApplyCrossFade(modifierKey, Sanitize(fadeDuration));
    }

    public void PopTo(string fromModifierKey, string? toModifierKey, double strength = 1.0)
    {
        Remove(fromModifierKey);
        if (!string.IsNullOrWhiteSpace(toModifierKey)) Apply(toModifierKey, strength);
    }

    public void Remove(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        _applied.Remove(modifierKey);
        _appliedElapsed.Remove(modifierKey);
        _crossFade.Remove(modifierKey);
    }

    public void RemoveCrossFade(double fadeDuration = 1.0) =>
        _crossFade.RemoveCrossFade(Sanitize(fadeDuration));

    public void Tick(double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0.0) return;
        foreach (var key in _appliedElapsed.Keys.ToArray())
            _appliedElapsed[key] = Math.Min(float.MaxValue, _appliedElapsed[key] + delta);
        ExpireTimed();
        _crossFade.ExpireTimed(ResolveProfile);
        _crossFade.Tick(delta);
        _crossFade.ExpireTimedCurrent(ResolveProfile);
    }

    private void ExpireTimed()
    {
        foreach (var pair in _applied.ToArray())
        {
            if (pair.Value <= 0.0) continue;
            var profile = ResolveProfile(pair.Key, _appliedElapsed[pair.Key]);
            if (profile.Duration > 0.0 && _appliedElapsed[pair.Key] >= profile.Duration)
            {
                _applied.Remove(pair.Key);
                _appliedElapsed.Remove(pair.Key);
            }
        }
    }

    public void Clear()
    {
        _applied.Clear();
        _appliedElapsed.Clear();
        ClearResolvedProfiles();
        _crossFade.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var applied = _applied.Select(pair => new ImageSpaceSavedEntry(pair.Key, pair.Value, pair.Value, _appliedElapsed[pair.Key])).ToArray();
        var state = _crossFade.ToSavedState(applied);
        return new Dictionary<string, byte[]> { [SectionName] = ImageSpaceModifierPersistence.Serialize(state) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var bytes)) { Clear(); return; }
        var state = ImageSpaceModifierPersistence.DeserializeAndValidate(bytes);
        Clear();
        foreach (var entry in state.Applied) { _applied.Add(entry.Key, entry.Weight); _appliedElapsed.Add(entry.Key, entry.Elapsed); }
        _crossFade.Restore(state);
    }

    public ImageSpaceBlendState Evaluate()
    {
        var acc = new ImageSpaceBlendAccumulator();
        foreach (var pair in _applied)
            if (pair.Value > 0.0) acc.Add(ResolveProfile(pair.Key, _appliedElapsed[pair.Key]), pair.Value);
        _crossFade.Accumulate(ref acc, ResolveProfile);
        return acc.Build();
    }

    private ImageSpaceModifierProfile ResolveProfile(string modifierKey, double elapsed)
    {
        if (_profiles.TryGetValue(modifierKey, out var registered)) return registered;
        if (_modifierResolver is { } modifierResolver)
        {
            if (!_resolvedModifiers.TryGetValue(modifierKey, out var modifier))
            {
                modifier = modifierResolver(modifierKey);
                _resolvedModifiers[modifierKey] = modifier;
            }
            if (modifier is not null)
                return ImageSpaceModifierProfile.FromRadicle(modifier, modifier.Animatable ? (float)elapsed : 0f);
        }
        if (_resolvedProfiles.TryGetValue(modifierKey, out var cached)) return cached;
        if (_profileResolver is { } resolver)
        {
            var resolved = resolver(modifierKey) ?? ImageSpaceModifierProfile.Neutral;
            _resolvedProfiles[modifierKey] = resolved;
            return resolved;
        }
        return ImageSpaceModifierProfile.Neutral;
    }

    private static double Sanitize(double value) => double.IsFinite(value) ? Math.Max(0.0, value) : 0.0;
}
