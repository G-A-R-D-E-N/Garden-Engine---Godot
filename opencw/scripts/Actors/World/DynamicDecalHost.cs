using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Vfx;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed partial class DynamicDecalHost : Node3D
{
    public const string NodeName = "DynamicDecals";
    public const string EnabledSetting = "garden/decals/dynamic_enabled";
    public const string CapacitySetting = "garden/decals/dynamic_capacity";

    private readonly record struct SyncedDecalState(DecalPlacement Placement, Transform3D HostTransform);

    private readonly Dictionary<string, Texture2D?> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Decal> _nodes = [];
    private readonly List<SyncedDecalState> _synced = [];
    private DecalPool _pool = new(new DecalPoolSettings(256, 0));
    private DecalRecordsLive? _records;
    private string? _cell;

    public static DynamicDecalHost Attach(Node3D parent)
    {
        if (parent.GetNodeOrNull<DynamicDecalHost>(NodeName) is { } existing) return existing;
        var host = new DynamicDecalHost { Name = NodeName };
        parent.AddChild(host);
        return host;
    }

    public static DynamicDecalHost? Current(Node? context)
    {
        for (Node? node = context; node != null; node = node.GetParent())
        {
            if (node is DynamicDecalHost host && GodotObject.IsInstanceValid(host)) return host;
            if (node.GetNodeOrNull<DynamicDecalHost>(NodeName) is { } child && GodotObject.IsInstanceValid(child)) return child;
        }
        if (context?.GetTree()?.CurrentScene is { } scene && scene.GetNodeOrNull<DynamicDecalHost>(NodeName) is { } sceneHost) return sceneHost;
        return null;
    }

    public static DynamicDecalHost Ensure(Node? context)
    {
        if (Current(context) is { } existing) return existing;
        Node? parent = context?.GetTree()?.CurrentScene ?? context;
        if (parent is Node3D node3d) return Attach(node3d);
        throw new InvalidOperationException("DynamicDecalHost needs a Node3D or current scene parent.");
    }

    public int LiveCount => _pool.Count;

    public DecalPool Pool => _pool;

    public override void _Ready()
    {
        base._Ready();
        _cell = PlayTravelHost.CurrentInteriorCell;
        RebuildPool();
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        if (delta <= 0 || !double.IsFinite(delta)) return;
        string? currentCell = PlayTravelHost.CurrentInteriorCell;
        if (!string.Equals(_cell, currentCell, StringComparison.Ordinal))
        {
            _cell = currentCell;
            ClearDynamic();
            return;
        }
        if (_pool.Count == 0 && _nodes.Count == 0) return;
        _pool.Advance(delta);
        SyncNodes();
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        base._ExitTree();
    }

    public bool PlaceImpact(string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface, Vector3 at, Vector3 normal, float sample = 0.5f)
    {
        if (!Enabled() || !at.IsFinite() || !normal.IsFinite()) return false;
        var spec = ImpactSpec(weaponKey, attackerNpcKey, victimNpcKey, surface);
        bool placed = PlaceSpec(spec, at, normal, sample);
        if (Records().ImpactModel(weaponKey, attackerNpcKey, victimNpcKey, surface) is { } fx)
            LiveVisualEffects.Active?.PlayWorldModel(fx.ModelPath, at, fx.DurationSeconds);
        return placed;
    }

    public bool PlaceExplosion(string explosionKey, Vector3 at, float radiusUnits, float sample = 0.5f)
    {
        if (!Enabled() || !at.IsFinite()) return false;
        var spec = ExplosionSpec(explosionKey, radiusUnits);
        bool placed = PlaceSpec(spec, at, Vector3.Up, sample);
        if (Records().ExplosionModel(explosionKey) is { } fx)
            LiveVisualEffects.Active?.PlayWorldModel(fx.ModelPath, at, fx.DurationSeconds);
        return placed;
    }

    public bool PlaceSpec(DecalSpec? spec, Vector3 at, Vector3 normal, float sample = 0.5f)
    {
        if (!Enabled() || spec is null || !at.IsFinite() || !normal.IsFinite()) return false;
        var placement = _pool.Place(spec, ((float)at.X, (float)at.Y, (float)at.Z), ((float)normal.X, (float)normal.Y, (float)normal.Z), YawOf(normal), sample);
        if (placement is null) return false;
        SyncNodes();
        return true;
    }

    public void ClearDynamic()
    {
        _pool.ClearDynamic();
        SyncNodes();
    }

    public void ClearAll()
    {
        _pool.Clear();
        SyncNodes();
    }

    private bool Enabled() => ProjectSettings.GetSetting(EnabledSetting, true).AsBool();

    private void RebuildPool()
    {
        var settings = Records().PoolSettings;
        int capacity = ProjectSettings.GetSetting(CapacitySetting, settings.Capacity).AsInt32();
        int want = capacity > 0 ? capacity : settings.Capacity;
        var previous = new List<DecalPlacement>(_pool.Live);
        _pool = new DecalPool(new DecalPoolSettings(want, settings.LifetimeSeconds));
        foreach (var live in previous) _pool.Place(live.Spec, live.Position, live.Normal, live.YawRadians, 0.5f);
    }

    private DecalSpec? ImpactSpec(string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface) =>
        Records().ImpactSpec(weaponKey, attackerNpcKey, victimNpcKey, surface);

    private DecalSpec? ExplosionSpec(string explosionKey, float radiusUnits)
    {
        if (!float.IsFinite(radiusUnits) || radiusUnits <= 0) return null;
        var spec = Records().ExplosionSpec(explosionKey);
        return spec is null ? null : spec with { Width = radiusUnits * 2f, Height = radiusUnits * 2f };
    }

    private DecalRecordsLive Records()
    {
        if (_records is null || _records.SessionId != GameLoader.SessionId)
        {
            _textures.Clear();
            _records = new DecalRecordsLive();
        }
        return _records;
    }

    private void SyncNodes()
    {
        var live = _pool.Live;
        var hostTransform = IsInsideTree() ? GlobalTransform : Transform;
        for (int i = 0; i < live.Count; i++)
        {
            var placement = live[i];
            bool reused = i < _nodes.Count && GodotObject.IsInstanceValid(_nodes[i]);
            var node = NodeAt(i);
            var nextState = new SyncedDecalState(placement, hostTransform);
            if (reused && i < _synced.Count)
            {
                var prev = _synced[i];
                if (SameGeometry(prev, nextState)) continue;
            }
            Configure(node, placement);
            if (i < _synced.Count) _synced[i] = nextState;
            else _synced.Add(nextState);
        }
        for (int i = _nodes.Count - 1; i >= live.Count; i--)
        {
            var stale = _nodes[i];
            if (GodotObject.IsInstanceValid(stale)) stale.QueueFree();
            _nodes.RemoveAt(i);
        }
        if (_synced.Count > live.Count)
            _synced.RemoveRange(live.Count, _synced.Count - live.Count);
    }

    private static Color Tint(DecalPlacement placement)
    {
        var (r, g, b) = placement.Spec.Range?.MinColor ?? (1f, 1f, 1f);
        return new Color(r, g, b);
    }

    private static bool SameGeometry(SyncedDecalState a, SyncedDecalState b) =>
        ReferenceEquals(a.Placement.Spec, b.Placement.Spec)
        && a.Placement.Position == b.Placement.Position
        && a.Placement.Normal == b.Placement.Normal
        && a.Placement.Width == b.Placement.Width
        && a.Placement.Height == b.Placement.Height
        && a.Placement.Depth == b.Placement.Depth
        && a.Placement.YawRadians == b.Placement.YawRadians
        && a.HostTransform == b.HostTransform;

    private Decal NodeAt(int index)
    {
        if (index < _nodes.Count && GodotObject.IsInstanceValid(_nodes[index])) return _nodes[index];
        var created = new Decal { Name = $"Decal{index}" };
        AddChild(created);
        if (index < _nodes.Count) _nodes[index] = created;
        else _nodes.Add(created);
        return created;
    }

    private void Configure(Decal node, DecalPlacement placement)
    {
        Vector3 normal = ToGodot(placement.Normal);
        Vector3 position = ToGodot(placement.Position);
        Vector3 extent = ExtentMeters(placement);
        node.GlobalPosition = position + normal * Math.Max(0.01f, extent.Z * 0.25f);
        node.GlobalRotation = RotationOf(normal, placement.YawRadians);
        node.Size = extent * 2f;
        node.Modulate = Tint(placement);
        node.TextureAlbedo = TextureFor(placement.Spec);
    }

    private Texture2D? TextureFor(DecalSpec spec)
    {
        string key = spec.Diffuse ?? spec.Material ?? string.Empty;
        if (key.Length == 0) return null;
        if (_textures.TryGetValue(key, out var cached)) return cached;
        var loaded = LoadTexture(key);
        _textures[key] = loaded;
        return loaded;
    }

    private static Texture2D? LoadTexture(string path)
    {
        try
        {
            using var albedo = TextureBuild.FromDds(TextureService.ResolveDdsPath("", path, ""), path, TextureRole.Albedo);
            if (albedo != null) return albedo;
            var pngPath = TextureService.GetTexturePngPath("", path, "");
            if (pngPath is null) return null;
            using var image = Image.LoadFromFile(pngPath);
            return image == null ? null : TextureBuild.Compress(image, TextureRole.Albedo);
        }
        catch (Exception ex) when (DecalRecordLookup.IsRadicleException(ex) || ex is InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static Vector3 ExtentMeters(DecalPlacement placement)
    {
        float w = placement.Width * WorldScale.Fo4ToGodot;
        float h = placement.Height * WorldScale.Fo4ToGodot;
        float d = placement.Depth > 0 ? placement.Depth * WorldScale.Fo4ToGodot : Math.Min(w, h);
        return new Vector3(Math.Max(0.01f, w * 0.5f), Math.Max(0.01f, h * 0.5f), Math.Max(0.01f, d * 0.5f));
    }

    private static Vector3 ToGodot((float X, float Y, float Z) value) => new(value.X, value.Y, value.Z);

    private static float YawOf(Vector3 normal) => normal.LengthSquared() <= 0 ? 0f : MathF.Atan2((float)normal.X, (float)normal.Z);

    private static Vector3 RotationOf(Vector3 normal, float yawRadians)
    {
        if (normal.LengthSquared() <= 0) return new Vector3(0f, yawRadians, 0f);
        var dir = normal.Normalized();
        float pitch = MathF.Asin(Math.Clamp((float)dir.Y, -1f, 1f));
        float yaw = MathF.Atan2((float)dir.X, (float)dir.Z);
        return new Vector3(pitch, yaw + yawRadians, 0f);
    }
}

internal sealed class DecalRecordsLive
{
    private readonly Dictionary<string, DecalSpec?> _impactCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DecalSpec?> _explosionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly VfxModelLookupCache _impactModelCache = new();
    private readonly VfxModelLookupCache _explosionModelCache = new();

    public int SessionId { get; } = GameLoader.SessionId;
    private static bool Available => GameLoader.HasLoadOrder;

    public DecalPoolSettings PoolSettings
    {
        get
        {
            if (!Available) return new DecalPoolSettings(256, 0);
            return PlayRecordAccess.TryReadRecords(
                DecalRecordLookup.PoolSettings,
                out var settings,
                ex => GD.PushWarning($"DynamicDecalHost.PoolSettings record read failed: {ex.Message}"))
                ? settings
                : new DecalPoolSettings(256, 0);
        }
    }

    public DecalSpec? ImpactSpec(string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface)
    {
        if (!Available) return null;
        string cacheKey = $"{weaponKey}|{attackerNpcKey}|{victimNpcKey}|{surface}";
        if (_impactCache.TryGetValue(cacheKey, out var cached)) return cached;
        if (!PlayRecordAccess.TryReadRecords(
            records => DecalRecordLookup.ImpactSpec(records, weaponKey, attackerNpcKey, victimNpcKey, surface),
            out var spec, ex => GD.PushWarning($"DynamicDecalHost.ImpactSpec record read failed: {ex.Message}"))) return null;
        _impactCache[cacheKey] = spec;
        return spec;
    }

    public DecalSpec? ExplosionSpec(string explosionKey)
    {
        if (!Available) return null;
        if (_explosionCache.TryGetValue(explosionKey, out var cached)) return cached;
        if (!PlayRecordAccess.TryReadRecords(
            records => DecalRecordLookup.ExplosionSpec(records, explosionKey),
            out var spec, ex => GD.PushWarning($"DynamicDecalHost.ExplosionSpec record read failed: {ex.Message}"))) return null;
        _explosionCache[explosionKey] = spec;
        return spec;
    }

    public (string ModelPath, double DurationSeconds)? ImpactModel(string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface)
    {
        string cacheKey = $"{weaponKey}|{attackerNpcKey}|{victimNpcKey}|{surface}";
        return _impactModelCache.GetOrResolve(cacheKey, Available, () =>
        {
            bool ok = PlayRecordAccess.TryReadRecords(
                records => DecalRecordLookup.ImpactModel(records, weaponKey, attackerNpcKey, victimNpcKey, surface),
                out var resolved, ex =>
            {
                if (_impactModelCache.ShouldWarnFailure(cacheKey))
                    GD.PushWarning($"DynamicDecalHost.ImpactModel record read failed: {ex.Message}");
            });
            return (resolved, ok);
        });
    }

    public (string ModelPath, double DurationSeconds)? ExplosionModel(string explosionKey) =>
        _explosionModelCache.GetOrResolve(explosionKey, Available, () =>
        {
            bool ok = PlayRecordAccess.TryReadRecords(
                records => DecalRecordLookup.ExplosionModel(records, explosionKey),
                out var resolved, ex =>
            {
                if (_explosionModelCache.ShouldWarnFailure(explosionKey))
                    GD.PushWarning($"DynamicDecalHost.ExplosionModel record read failed: {ex.Message}");
            });
            return (resolved, ok);
        });
}
