namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using Numeric = global::System.Numerics.Vector3;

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

    public const uint NoSubTexturesFlag = 1u << 3;
    public const int SubImageCount = 4;

    public bool UsesSubImages => (Flags & NoSubTexturesFlag) == 0;

    public static (int X, int Y, int Width, int Height) SubImageRegion(int subImage, int width, int height)
    {
        int halfWidth = Math.Max(1, width / 2);
        int halfHeight = Math.Max(1, height / 2);
        int index = Math.Clamp(subImage, 0, SubImageCount - 1);
        return (Math.Min((index % 2) * halfWidth, width - halfWidth), Math.Min((index / 2) * halfHeight, height - halfHeight), halfWidth, halfHeight);
    }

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

public static class DecalProjection
{
    public static ((float X, float Y, float Z) X, (float X, float Y, float Z) Y, (float X, float Y, float Z) Z) Axes((float X, float Y, float Z) normal, float turnRadians)
    {
        var facing = new Numeric(normal.X, normal.Y, normal.Z);
        float length = facing.Length();
        var y = float.IsFinite(length) && length > 0 ? facing / length : Numeric.UnitY;
        var side = Numeric.Normalize(Numeric.Cross(MathF.Abs(y.Y) < 0.99f ? Numeric.UnitY : Numeric.UnitX, y));
        var ahead = Numeric.Cross(side, y);
        float turn = float.IsFinite(turnRadians) ? turnRadians : 0f;
        var x = side * MathF.Cos(turn) + ahead * MathF.Sin(turn);
        var z = Numeric.Cross(x, y);
        return ((x.X, x.Y, x.Z), (y.X, y.Y, y.Z), (z.X, z.Y, z.Z));
    }

    public static (float X, float Y, float Z) Size(float width, float height, float depth) =>
        (width, depth > 0 ? depth : Math.Min(width, height), height);

    public static float Turn(float sample) => Math.Clamp(sample, 0f, 1f) * MathF.Tau;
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
    bool Persistent,
    int SubImage = -1,
    int SlotIndex = -1)
{
    public const double DefaultFadeWindowSeconds = 2.0;

    public float FadeAlpha(double fadeWindowSeconds = DefaultFadeWindowSeconds)
    {
        if (Persistent || LifetimeSeconds <= 0.0 || !double.IsFinite(LifetimeSeconds)) return 1f;
        double remaining = LifetimeSeconds - AgeSeconds;
        if (remaining <= 0.0) return 0f;
        double window = double.IsFinite(fadeWindowSeconds) && fadeWindowSeconds > 0.0
            ? Math.Min(fadeWindowSeconds, LifetimeSeconds * 0.5)
            : Math.Min(DefaultFadeWindowSeconds, LifetimeSeconds * 0.5);
        if (window <= 0.0 || remaining >= window) return 1f;
        return (float)Math.Clamp(remaining / window, 0.0, 1.0);
    }
}

public sealed record DecalPoolSettings(int Capacity, double LifetimeSeconds)
{
    public static DecalPoolSettings Read(Func<string, double?> setting)
    {
        var capacity = (int)(setting?.Invoke("uMaxDecals:Decals") ?? 0);
        var lifetime = setting?.Invoke("fDecalLifetime:Display") ?? 0;
        return new DecalPoolSettings(capacity > 0 ? capacity : 256, lifetime > 0 ? lifetime : 0);
    }
}

public sealed record DecalLimits(bool Enabled, double MaxDistance, int PerFrame)
{
    public static DecalLimits Unlimited { get; } = new(true, double.PositiveInfinity, int.MaxValue);

    public static DecalLimits Read(Func<string, double?> setting) => new(
        setting("bDecals:Decals") != 0,
        setting("fDecalLOD0:Display") ?? Unlimited.MaxDistance,
        setting("iMaxDecalsPerFrame:Display") is { } perFrame ? (int)perFrame : Unlimited.PerFrame);
}

public sealed class DecalFrameBudget
{
    private ulong _frame;
    private int _made;

    public bool Take(DecalLimits limits, double distance, ulong frame)
    {
        if (!limits.Enabled || distance > limits.MaxDistance) return false;
        if (frame != _frame)
        {
            _frame = frame;
            _made = 0;
        }
        if (_made >= limits.PerFrame) return false;
        _made++;
        return true;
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
    private int _revision;
    private int _nextStaticSlot = -1;
    private int _nextDynamicSlot;

    public DecalPool(DecalPoolSettings settings)
    {
        _settings = settings ?? new DecalPoolSettings(256, 0);
    }

    public int Count => _live.Count;

    public int Capacity => Math.Max(1, _settings.Capacity);

    public int Revision => _revision;

    public IReadOnlyList<DecalPlacement> Live => _live;

    public DecalPlacement? Place(DecalSpec? spec, (float X, float Y, float Z) position, (float X, float Y, float Z) normal, float yawRadians, float sample, int subImage = -1)
    {
        if (spec is null || !spec.HasSize || !spec.HasTexture) return null;
        if (!Finite(position) || !Finite(normal)) return null;
        var size = spec.SizeAt(sample);
        if (!float.IsFinite(size.Width) || size.Width <= 0 || !float.IsFinite(size.Height) || size.Height <= 0) return null;
        float depth = float.IsFinite(size.Depth) && size.Depth > 0 ? size.Depth : 0f;
        DecalKind kind = spec.Kind;
        double lifetime = kind == DecalKind.Static ? 0 : _settings.LifetimeSeconds;
        int slotIndex;
        if (kind != DecalKind.Static)
        {
            slotIndex = -1;
            int dynamicCount = DynamicCount();
            while (dynamicCount >= Capacity)
            {
                int oldest = OldestDynamic();
                if (oldest < 0) break;
                if (slotIndex < 0) slotIndex = _live[oldest].SlotIndex;
                _live.RemoveAt(oldest);
                dynamicCount--;
            }
            if (dynamicCount >= Capacity) return null;
            if (slotIndex < 0)
                slotIndex = NextFreeDynamicSlot();
        }
        else
        {
            slotIndex = _nextStaticSlot--;
        }
        var placement = new DecalPlacement(spec, kind, NormalizePos(position), NormalizeDir(normal), size.Width, size.Height, depth, float.IsFinite(yawRadians) ? yawRadians : 0f, 0, lifetime, kind == DecalKind.Static, spec.UsesSubImages ? subImage : -1, slotIndex);
        _live.Add(placement);
        _revision++;
        return placement;
    }

    public void Advance(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0) return;
        bool changed = false;
        for (int i = _live.Count - 1; i >= 0; i--)
        {
            var current = _live[i];
            if (current.Persistent || current.LifetimeSeconds <= 0) continue;
            double age = current.AgeSeconds + deltaSeconds;
            if (age >= current.LifetimeSeconds)
            {
                _live.RemoveAt(i);
                changed = true;
                continue;
            }
            _live[i] = current with { AgeSeconds = age };
        }
        if (changed) _revision++;
    }

    public void ClearDynamic()
    {
        if (_live.RemoveAll(placement => !placement.Persistent) > 0) _revision++;
    }

    public void Clear()
    {
        if (_live.Count == 0) return;
        _live.Clear();
        _revision++;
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

    private int NextFreeDynamicSlot()
    {
        int cap = Capacity;
        for (int offset = 0; offset < cap; offset++)
        {
            int candidate = (_nextDynamicSlot + offset) % cap;
            bool inUse = false;
            for (int i = 0; i < _live.Count; i++)
            {
                if (!_live[i].Persistent && _live[i].SlotIndex == candidate)
                {
                    inUse = true;
                    break;
                }
            }
            if (!inUse)
            {
                _nextDynamicSlot = (candidate + 1) % cap;
                return candidate;
            }
        }
        int fallback = _nextDynamicSlot;
        _nextDynamicSlot = (fallback + 1) % cap;
        return fallback;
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

public sealed class DecalTextureCache<T>(Func<T, bool> isValid, Func<string, T?> loader) where T : class
{
    private readonly Dictionary<string, T?> _entries = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _entries.Count;

    public T? Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (_entries.TryGetValue(key, out var cached))
        {
            if (cached is null || isValid(cached)) return cached;
            _entries.Remove(key);
        }
        var loaded = loader(key);
        if (loaded is not null && !isValid(loaded)) loaded = null;
        _entries[key] = loaded;
        return loaded;
    }

    public void Clear() => _entries.Clear();
}
}
