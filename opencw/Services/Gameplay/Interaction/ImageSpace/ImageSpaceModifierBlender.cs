using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Interaction;

public sealed class ImageSpaceModifierBlender
{
    private sealed class AppliedInstance(string key, double strength, double elapsed, bool persistent = false)
    {
        public string Key { get; } = key;
        public double Strength { get; set; } = strength;
        public double Elapsed { get; set; } = elapsed;
        public bool Persistent { get; } = persistent;
    }

    public const string SectionName = "image.space.modifiers.json";
    private readonly ImageSpaceCrossFadeTrack _crossFade = new();
    private readonly List<AppliedInstance> _instances = [];
    private readonly Dictionary<string, ImageSpaceModifierProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSpaceModifierProfile> _resolvedProfiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Radicle.Interop.ImageSpaceModifier?> _resolvedModifiers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, double, ImageSpaceModifierProfile> _resolveProfile;
    private Func<string, ImageSpaceModifierProfile?>? _profileResolver;
    private Func<string, Radicle.Interop.ImageSpaceModifier?>? _modifierResolver;

    public ImageSpaceModifierBlender() => _resolveProfile = ResolveProfile;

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
            for (int i = 0; i < _instances.Count; i++)
                if (_instances[i].Strength > 0.0) keys.Add(_instances[i].Key);
            _crossFade.AddActiveKeys(keys);
            return keys.Count;
        }
    }

    public int ActiveInstanceCount(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return 0;
        int count = 0;
        for (int i = 0; i < _instances.Count; i++)
            if (_instances[i].Strength > 0.0 && StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey))
                count++;
        return count;
    }

    public void RegisterProfile(string modifierKey, ImageSpaceModifierProfile profile)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        _profiles[modifierKey] = profile;
    }

    public bool IsActive(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return false;
        for (int i = 0; i < _instances.Count; i++)
            if (_instances[i].Strength > 0.0 && StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey))
                return true;
        return _crossFade.IsActive(modifierKey);
    }

    public double WeightOf(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return 0.0;
        double weight = 0.0;
        for (int i = 0; i < _instances.Count; i++)
            if (StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey))
                weight += _instances[i].Strength;
        return weight + _crossFade.WeightOf(modifierKey);
    }

    public bool IsTimedProfile(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return false;
        var profile = ResolveProfile(modifierKey, 0.0);
        return profile.Animatable && profile.Duration > 0.0;
    }

    public double PersistentWeightOf(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return 0.0;
        double weight = 0.0;
        for (int i = 0; i < _instances.Count; i++)
            if (_instances[i].Persistent && StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey))
                weight += _instances[i].Strength;
        return weight;
    }

    public void SetPersistent(string modifierKey, double strength)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        double clamped = Sanitize(strength);
        if (clamped <= 0.0)
        {
            RemovePersistent(modifierKey);
            return;
        }
        for (int i = 0; i < _instances.Count; i++)
        {
            if (!_instances[i].Persistent || !StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey)) continue;
            _instances[i].Strength = clamped;
            _instances[i].Elapsed = 0.0;
            return;
        }
        _instances.Add(new AppliedInstance(modifierKey, clamped, 0.0, persistent: true));
    }

    public void RemovePersistent(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        for (int i = _instances.Count - 1; i >= 0; i--)
            if (_instances[i].Persistent && StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey))
                _instances.RemoveAt(i);
    }

    public void Apply(string modifierKey, double strength = 1.0) => Apply(modifierKey, strength, stack: false);

    public void Apply(string modifierKey, double strength, bool stack)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        double clamped = Sanitize(strength);
        if (clamped <= 0.0)
        {
            RemoveInstances(modifierKey);
            return;
        }
        var profile = ResolveProfile(modifierKey, 0.0);
        bool canStack = stack || (profile.Animatable && profile.Duration > 0.0);
        if (!canStack)
        {
            for (int i = 0; i < _instances.Count; i++)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey)) continue;
                _instances[i].Strength = clamped;
                _instances[i].Elapsed = 0.0;
                return;
            }
        }
        _instances.Add(new AppliedInstance(modifierKey, clamped, 0.0));
    }

    public void ApplyCrossFade(string modifierKey, double fadeDuration = 1.0)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        _crossFade.ApplyCrossFade(modifierKey, Sanitize(fadeDuration));
    }

    public void PopTo(string fromModifierKey, string? toModifierKey, double strength = 1.0)
    {
        double clamped = Sanitize(strength);
        if (_crossFade.TryPopTo(fromModifierKey, toModifierKey, clamped))
        {
            RemoveInstances(fromModifierKey);
            return;
        }
        RemoveInstances(fromModifierKey);
        if (!string.IsNullOrWhiteSpace(toModifierKey)) Apply(toModifierKey, clamped);
    }

    public void Remove(string modifierKey)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        RemoveInstances(modifierKey);
        _crossFade.Remove(modifierKey);
    }

    public void RemoveCrossFade(double fadeDuration = 1.0) =>
        _crossFade.RemoveCrossFade(Sanitize(fadeDuration));

    public void Tick(double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0.0) return;
        for (int i = 0; i < _instances.Count; i++)
            _instances[i].Elapsed = Math.Min(float.MaxValue, _instances[i].Elapsed + delta);
        ExpireTimed();
        _crossFade.ExpireTimed(_resolveProfile);
        _crossFade.Tick(delta);
        _crossFade.ExpireTimedCurrent(_resolveProfile);
    }

    private void ExpireTimed()
    {
        for (int i = _instances.Count - 1; i >= 0; i--)
        {
            var entry = _instances[i];
            if (entry.Strength <= 0.0)
            {
                _instances.RemoveAt(i);
                continue;
            }
            var profile = ResolveProfile(entry.Key, entry.Elapsed);
            if (profile.Animatable && profile.Duration > 0.0 && entry.Elapsed >= profile.Duration)
                _instances.RemoveAt(i);
        }
    }

    private void RemoveInstances(string modifierKey)
    {
        _blurCenterOverrides.Remove(modifierKey);
        for (int i = _instances.Count - 1; i >= 0; i--)
            if (StringComparer.OrdinalIgnoreCase.Equals(_instances[i].Key, modifierKey))
                _instances.RemoveAt(i);
    }

    private readonly Dictionary<string, (double X, double Y)> _blurCenterOverrides = new(StringComparer.OrdinalIgnoreCase);

    public void SetOverrideBlurCenter(string modifierKey, double centerX, double centerY)
    {
        if (string.IsNullOrWhiteSpace(modifierKey)) return;
        _blurCenterOverrides[modifierKey] = (Math.Clamp(centerX, 0.0, 1.0), Math.Clamp(centerY, 0.0, 1.0));
    }

    public void Clear()
    {
        _instances.Clear();
        _blurCenterOverrides.Clear();
        ClearResolvedProfiles();
        _crossFade.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var applied = _instances.Select(entry => new ImageSpaceSavedEntry(entry.Key, entry.Strength, entry.Strength, entry.Elapsed)).ToArray();
        bool hasDuplicates = applied.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != applied.Length;
        var state = _crossFade.ToSavedState(applied) with { Version = hasDuplicates ? 2 : 1 };
        return new Dictionary<string, byte[]> { [SectionName] = ImageSpaceModifierPersistence.Serialize(state) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var bytes)) { Clear(); return; }
        var state = ImageSpaceModifierPersistence.DeserializeAndValidate(bytes);
        Clear();
        foreach (var entry in state.Applied) _instances.Add(new AppliedInstance(entry.Key, entry.Weight, entry.Elapsed));
        _crossFade.Restore(state);
    }

    public ImageSpaceBlendState Evaluate()
    {
        var acc = new ImageSpaceBlendAccumulator();
        for (int i = 0; i < _instances.Count; i++)
        {
            var entry = _instances[i];
            if (entry.Strength > 0.0) acc.Add(ResolveProfile(entry.Key, entry.Elapsed), entry.Strength);
        }
        _crossFade.Accumulate(ref acc, ResolveProfile);
        return acc.Build();
    }

    private ImageSpaceModifierProfile ApplyBlurOverride(string modifierKey, ImageSpaceModifierProfile profile) =>
        _blurCenterOverrides.TryGetValue(modifierKey, out var center)
            ? profile with { RadialBlurCenterX = center.X, RadialBlurCenterY = center.Y }
            : profile;

    private ImageSpaceModifierProfile ResolveProfile(string modifierKey, double elapsed)
    {
        if (_profiles.TryGetValue(modifierKey, out var registered)) return ApplyBlurOverride(modifierKey, registered);
        if (_modifierResolver is { } modifierResolver)
        {
            if (!_resolvedModifiers.TryGetValue(modifierKey, out var modifier))
            {
                modifier = modifierResolver(modifierKey);
                _resolvedModifiers[modifierKey] = modifier;
            }
            if (modifier is not null)
                return ApplyBlurOverride(modifierKey, ImageSpaceModifierProfile.FromRadicle(modifier, modifier.Animatable ? (float)elapsed : 0f));
        }
        if (_resolvedProfiles.TryGetValue(modifierKey, out var cached)) return ApplyBlurOverride(modifierKey, cached);
        if (_profileResolver is { } resolver)
        {
            var resolved = resolver(modifierKey) ?? ImageSpaceModifierProfile.Neutral;
            _resolvedProfiles[modifierKey] = resolved;
            return ApplyBlurOverride(modifierKey, resolved);
        }
        return ApplyBlurOverride(modifierKey, ImageSpaceModifierProfile.Neutral);
    }

    private static double Sanitize(double value) => double.IsFinite(value) ? Math.Max(0.0, value) : 0.0;
}
