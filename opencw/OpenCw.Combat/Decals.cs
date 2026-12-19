namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;

public enum DecalKind
{
    Static,
    Impact,
    Blood,
    Explosion,
}

public sealed record DecalSpec(
    string TextureSetKey,
    string? Diffuse,
    string? Normal,
    string? Material,
    DecalKind Kind,
    float Width,
    float Height,
    float Depth,
    float Shininess,
    float ParallaxScale,
    uint Flags,
    (float R, float G, float B)? Color,
    (float MinWidth, float MaxWidth, float MinHeight, float MaxHeight, float MinDepth, float MaxDepth, (float R, float G, float B)? MinColor, (float R, float G, float B)? MaxColor, uint PlacementFlags)? Range)
{
    public bool HasSize => SizeAt(0.5f) is { Width: var w, Height: var h } && float.IsFinite(w) && w > 0 && float.IsFinite(h) && h > 0;

    public bool HasTexture => Diffuse is { Length: > 0 } || Material is { Length: > 0 };

    public (float Width, float Height, float Depth) SizeAt(float sample)
    {
        float t = float.IsFinite(sample) ? Math.Clamp(sample, 0f, 1f) : 0f;
        if (Range is not { } range) return (Width, Height, Depth);
        return (Bound(range.MinWidth, range.MaxWidth, t, Width), Bound(range.MinHeight, range.MaxHeight, t, Height), Bound(range.MinDepth, range.MaxDepth, t, Depth));
    }

    private static float Bound(float min, float max, float t, float fallback)
    {
        bool hasMin = float.IsFinite(min) && min > 0;
        bool hasMax = float.IsFinite(max) && max > 0;
        if (!hasMin && !hasMax) return fallback;
        if (hasMin && hasMax) return max < min ? min : min + (max - min) * t;
        return hasMin ? min : max;
    }
}

public sealed record DecalPlacement(
    DecalSpec Spec,
    DecalKind Kind,
    (float X, float Y, float Z) Position,
    (float X, float Y, float Z) Normal,
    float Width,
    float Height,
    float Depth,
    float YawRadians,
    double AgeSeconds,
    double LifetimeSeconds,
    bool Persistent);

public sealed record DecalPoolSettings(int Capacity, double LifetimeSeconds)
{
    public static DecalPoolSettings Read(Func<string, double?> setting)
    {
        var capacity = (int)(setting?.Invoke("uMaxDecals:Decals") ?? 0);
        var lifetime = setting?.Invoke("fDecalLifetime:Display") ?? 0;
        return new DecalPoolSettings(capacity > 0 ? capacity : 256, lifetime > 0 ? lifetime : 0);
    }
}

public interface IDecalRecords
{
    DecalSpec? ForImpact(string impactKey);

    DecalSpec? ForStatic(string txstKey);

    string? TextureSetOf(string recordKey);

    DecalPoolSettings PoolSettings { get; }
}

public sealed class DecalPool
{
    private readonly List<DecalPlacement> _live = [];
    private readonly DecalPoolSettings _settings;

    public DecalPool(DecalPoolSettings settings)
    {
        _settings = settings ?? new DecalPoolSettings(256, 0);
    }

    public int Count => _live.Count;

    public int Capacity => Math.Max(1, _settings.Capacity);

    public IReadOnlyList<DecalPlacement> Live => _live;

    public DecalPlacement? Place(DecalSpec? spec, (float X, float Y, float Z) position, (float X, float Y, float Z) normal, float yawRadians, float sample)
    {
        if (spec is null || !spec.HasSize || !spec.HasTexture) return null;
        if (!Finite(position) || !Finite(normal)) return null;
        var size = spec.SizeAt(sample);
        if (!float.IsFinite(size.Width) || size.Width <= 0 || !float.IsFinite(size.Height) || size.Height <= 0) return null;
        float depth = float.IsFinite(size.Depth) && size.Depth > 0 ? size.Depth : 0f;
        DecalKind kind = spec.Kind;
        double lifetime = kind == DecalKind.Static ? 0 : _settings.LifetimeSeconds;
        var placement = new DecalPlacement(spec, kind, NormalizePos(position), NormalizeDir(normal), size.Width, size.Height, depth, float.IsFinite(yawRadians) ? yawRadians : 0f, 0, lifetime, kind == DecalKind.Static);
        if (kind != DecalKind.Static)
        {
            int dynamicCount = DynamicCount();
            while (dynamicCount >= Capacity)
            {
                int oldest = OldestDynamic();
                if (oldest < 0) break;
                _live.RemoveAt(oldest);
                dynamicCount--;
            }
            if (dynamicCount >= Capacity) return null;
        }
        _live.Add(placement);
        return placement;
    }

    public void Advance(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0) return;
        for (int i = _live.Count - 1; i >= 0; i--)
        {
            var current = _live[i];
            if (current.Persistent) continue;
            double age = current.AgeSeconds + deltaSeconds;
            double lifetime = current.LifetimeSeconds;
            if (lifetime > 0 && age >= lifetime)
            {
                _live.RemoveAt(i);
                continue;
            }
            _live[i] = current with { AgeSeconds = age };
        }
    }

    public void ClearDynamic()
    {
        _live.RemoveAll(placement => !placement.Persistent);
    }

    public void Clear()
    {
        _live.Clear();
    }

    private int DynamicCount()
    {
        int count = 0;
        for (int i = 0; i < _live.Count; i++)
            if (!_live[i].Persistent) count++;
        return count;
    }

    private int OldestDynamic()
    {
        for (int i = 0; i < _live.Count; i++)
            if (!_live[i].Persistent) return i;
        return -1;
    }

    private static bool Finite((float X, float Y, float Z) value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static (float X, float Y, float Z) NormalizePos((float X, float Y, float Z) value) => value;

    private static (float X, float Y, float Z) NormalizeDir((float X, float Y, float Z) value)
    {
        float length = MathF.Sqrt(value.X * value.X + value.Y * value.Y + value.Z * value.Z);
        if (!float.IsFinite(length) || length <= 0) return (0f, 1f, 0f);
        return (value.X / length, value.Y / length, value.Z / length);
    }
}
}
