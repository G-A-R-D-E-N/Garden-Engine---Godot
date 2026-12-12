namespace OpenCommonwealth.Services.Vfx
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;

public readonly record struct VfxVolumeCandidate(string Key, double Distance, bool WasLive, int Bucket = 0);

public static class VfxVolumePoolSelector
{
    private static readonly Comparison<VfxVolumeCandidate> OrderByDistanceThenKey = CompareCandidates;

    public static double SelectClosest(
        List<VfxVolumeCandidate> candidates,
        double range,
        double keepExtra,
        int maxCount,
        List<string> selectedKeysOut)
    {
        selectedKeysOut.Clear();
        if (candidates is null || candidates.Count == 0 || maxCount <= 0 || !double.IsFinite(range) || range <= 0.0)
            return double.PositiveInfinity;

        double safeKeep = double.IsFinite(keepExtra) && keepExtra > 0.0 ? keepExtra : 0.0;
        candidates.Sort(OrderByDistanceThenKey);
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!double.IsFinite(candidate.Distance) || candidate.Distance < 0.0) continue;
            double limit = range + (candidate.WasLive ? safeKeep : 0.0);
            if (candidate.Distance >= limit) continue;
            if (selectedKeysOut.Count == maxCount) return candidate.Distance;
            selectedKeysOut.Add(candidate.Key);
        }
        return double.PositiveInfinity;
    }

    public static void SelectByBucket(
        List<VfxVolumeCandidate> candidates,
        double range,
        double keepExtra,
        int bucket0Max,
        int bucket1Max,
        List<string> selectedKeysOut)
    {
        selectedKeysOut.Clear();
        if (candidates is null || candidates.Count == 0 || !double.IsFinite(range) || range <= 0.0)
            return;

        double safeKeep = double.IsFinite(keepExtra) && keepExtra > 0.0 ? keepExtra : 0.0;
        candidates.Sort(OrderByDistanceThenKey);
        int count0 = 0;
        int count1 = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!double.IsFinite(candidate.Distance) || candidate.Distance < 0.0) continue;
            double limit = range + (candidate.WasLive ? safeKeep : 0.0);
            if (candidate.Distance >= limit) continue;
            if (candidate.Bucket == 0)
            {
                if (count0 >= bucket0Max) continue;
                count0++;
                selectedKeysOut.Add(candidate.Key);
            }
            else
            {
                if (count1 >= bucket1Max) continue;
                count1++;
                selectedKeysOut.Add(candidate.Key);
            }
        }
    }

    private static int CompareCandidates(VfxVolumeCandidate left, VfxVolumeCandidate right)
    {
        int dist = left.Distance.CompareTo(right.Distance);
        return dist != 0 ? dist : string.CompareOrdinal(left.Key, right.Key);
    }
}

public sealed class VfxParticlePool<THandle>
{
    public const int DefaultCapacity = 64;
    public const double DefaultLifetimeSeconds = 4.0;

    private readonly List<Slot> _slots;

    public VfxParticlePool(int capacity = DefaultCapacity)
    {
        Capacity = Math.Max(1, capacity);
        _slots = new List<Slot>(Capacity);
    }

    public int Capacity { get; }

    public int ActiveCount => _slots.Count;

    public bool TryAdd(THandle handle, double durationSeconds, double defaultDuration, out THandle? evicted)
    {
        evicted = default;
        if (handle is null) return false;
        double fallback = double.IsFinite(defaultDuration) && defaultDuration > 0.0 ? defaultDuration : DefaultLifetimeSeconds;
        double duration = double.IsFinite(durationSeconds) && durationSeconds > 0.0 ? durationSeconds : fallback;
        if (_slots.Count >= Capacity)
        {
            evicted = _slots[0].Handle;
            _slots.RemoveAt(0);
        }
        _slots.Add(new Slot(handle, 0.0, duration));
        return true;
    }

    public int Advance(double deltaSeconds, List<THandle> expiredOut)
    {
        expiredOut.Clear();
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0.0 || _slots.Count == 0) return 0;
        for (int i = _slots.Count - 1; i >= 0; i--)
        {
            var slot = _slots[i];
            double age = slot.Age + deltaSeconds;
            if (age >= slot.Duration)
            {
                expiredOut.Add(slot.Handle);
                _slots.RemoveAt(i);
            }
            else
            {
                _slots[i] = new Slot(slot.Handle, age, slot.Duration);
            }
        }
        return expiredOut.Count;
    }

    public int Clear(List<THandle> clearedOut)
    {
        clearedOut.Clear();
        int count = _slots.Count;
        for (int i = 0; i < count; i++)
            clearedOut.Add(_slots[i].Handle);
        _slots.Clear();
        return count;
    }

    private readonly record struct Slot(THandle Handle, double Age, double Duration);
}

public static class VfxImpactResolver
{
    public const double DefaultImpactDurationSeconds = 2.0;
    public const double DefaultExplosionDurationSeconds = 3.5;

    public static bool IsFiniteVector(EngineVector3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    public static ParticleEffectEvent? ForImpact(
        IRecordReader reader,
        string impactKey,
        EngineVector3 position,
        EngineVector3 normal,
        double defaultDurationSeconds = DefaultImpactDurationSeconds)
    {
        if (reader is null || string.IsNullOrWhiteSpace(impactKey) || reader.Signature(impactKey) != "IPCT")
            return null;
        if (!IsFiniteVector(position) || !IsFiniteVector(normal))
            return null;
        var model = VfxSchemaScalars.Scalar(reader, "IPCT", impactKey, "Model", "ModelPath", "NifModel");
        if (string.IsNullOrWhiteSpace(model)) return null;
        double duration = PositiveScalar(reader, "IPCT", impactKey, "EffectDuration", "Duration") ?? defaultDurationSeconds;
        return new ParticleEffectEvent(model, impactKey, null, position, normal, duration);
    }

    public static ParticleEffectEvent? ForExplosion(
        IRecordReader reader,
        string explosionKey,
        EngineVector3 position,
        double defaultDurationSeconds = DefaultExplosionDurationSeconds)
    {
        if (reader is null || string.IsNullOrWhiteSpace(explosionKey) || reader.Signature(explosionKey) != "EXPL")
            return null;
        if (!IsFiniteVector(position))
            return null;
        var model = VfxSchemaScalars.Scalar(reader, "EXPL", explosionKey, "Model", "ModelPath", "NifModel");
        if (!string.IsNullOrWhiteSpace(model))
            return new ParticleEffectEvent(model, explosionKey, null, position, new EngineVector3(0, 0, 1), defaultDurationSeconds);
        var impactSet = VfxSchemaScalars.Link(reader, "EXPL", explosionKey, "ImpactDataSet", "ImpactSet");
        if (impactSet is null) return null;
        var impactKey = VfxSchemaScalars.Link(reader, "IPDS", impactSet, "Impact", "DefaultImpact");
        return impactKey is not null ? ForImpact(reader, impactKey, position, new EngineVector3(0, 0, 1), defaultDurationSeconds) : null;
    }

    private static double? PositiveScalar(IRecordReader reader, string signature, string key, params string[] tokens)
    {
        var raw = VfxSchemaScalars.Scalar(reader, signature, key, tokens);
        if (raw is not null
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value)
            && value > 0.0)
        {
            return value;
        }
        return null;
    }
}

public sealed class VfxModelLookupCache
{
    private const int MaxWarnedKeys = 512;
    private readonly Dictionary<string, (string ModelPath, double DurationSeconds)?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _warnedFailures = new(StringComparer.OrdinalIgnoreCase);

    public bool ShouldWarnFailure(string cacheKey) =>
        _warnedFailures.Count < MaxWarnedKeys && _warnedFailures.Add(cacheKey);

    public (string ModelPath, double DurationSeconds)? GetOrResolve(
        string cacheKey,
        bool hasLoadOrder,
        Func<((string ModelPath, double DurationSeconds)? Value, bool Succeeded)> resolve)
    {
        if (!hasLoadOrder) return null;
        if (_cache.TryGetValue(cacheKey, out var cached)) return cached;
        var (value, succeeded) = resolve();
        if (!succeeded) return null;
        _warnedFailures.Remove(cacheKey);
        _cache[cacheKey] = value;
        return value;
    }
}
}
