using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Vfx;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed partial class DynamicDecalHost : Node3D
{
    public const string NodeName = "DynamicDecals";
    public const string EnabledSetting = "garden/decals/dynamic_enabled";
    public const string CapacitySetting = "garden/decals/dynamic_capacity";

    private readonly record struct SyncedDecalState(DecalPlacement Placement, Transform3D HostTransform, float FadeAlpha, Transform3D WorldTransform);
    private readonly record struct AttachedOffset(ulong TargetId, Transform3D LocalTransform);

    private readonly DecalTextureCache<Texture2D> _textures = new(GodotObject.IsInstanceValid, LoadTexture);
    private readonly DecalTextureCache<Texture2D> _normalTextures = new(GodotObject.IsInstanceValid, path => LoadTextureWithRole(path, TextureRole.Normal));
    private readonly DecalTextureCache<Texture2D> _ormTextures = new(GodotObject.IsInstanceValid, LoadOrmFromSmoothSpec);
    private readonly DecalTextureCache<Texture2D> _emissionTextures = new(GodotObject.IsInstanceValid, path => LoadTextureWithRole(path, TextureRole.Glow));
    private readonly Dictionary<(string Path, int SubImage), Texture2D> _subImages = [];
    private readonly Dictionary<int, Decal> _nodesBySlot = [];
    private readonly Dictionary<int, SyncedDecalState> _syncedBySlot = [];
    private readonly Dictionary<int, AttachedOffset> _attachments = [];
    private readonly HashSet<int> _liveSlotsScratch = [];
    private readonly List<int> _staleSlotsScratch = [];
    private readonly DecalFrameBudget _budget = new();
    private DecalPool _pool = new(new DecalPoolSettings(256, 0));
    private DecalRecordsLive? _records;
    private string? _cell;
    private int _syncedRevision = -1;
    private Transform3D _syncedHostTransform;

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
        if (_pool.Count == 0 && _nodesBySlot.Count == 0) return;
        _pool.Advance(delta);
        SyncNodes();
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        _textures.Clear();
        _normalTextures.Clear();
        _ormTextures.Clear();
        _emissionTextures.Clear();
        _subImages.Clear();
        _attachments.Clear();
        _syncedRevision = -1;
        base._ExitTree();
    }

    public bool PlaceImpact(string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface, Vector3 at, Vector3 normal, float? sample = null, Node3D? attachTo = null)
    {
        if (!Enabled() || !at.IsFinite() || !normal.IsFinite()) return false;
        var spec = ImpactSpec(weaponKey, attackerNpcKey, victimNpcKey, surface);
        bool placed = PlaceSpec(spec, at, normal, sample, attachTo);
        if (Records().ImpactModel(weaponKey, attackerNpcKey, victimNpcKey, surface) is { } fx)
            LiveVisualEffects.Active?.PlayWorldModel(fx.ModelPath, at, fx.DurationSeconds, normal);
        else
            LiveVisualEffects.Active?.PlayImpactArt(weaponKey, null, at, normal);
        return placed;
    }

    public bool PlaceExplosion(string explosionKey, Vector3 at, float? sample = null, Vector3? normal = null, string? surface = null)
    {
        if (!Enabled() || !at.IsFinite()) return false;
        var spec = Records().ExplosionSpec(explosionKey, surface);
        bool placed = PlaceSpec(spec, at, normal ?? Vector3.Up, sample);
        if (Records().ExplosionModel(explosionKey) is { } fx)
            LiveVisualEffects.Active?.PlayWorldModel(fx.ModelPath, at, fx.DurationSeconds);
        return placed;
    }

    public bool PlaceStatic(string txstKey, Vector3 at, Vector3 normal, float? width = null, float? height = null, float? depth = null, float yawRadians = 0f, Node3D? attachTo = null)
    {
        if (!Enabled() || string.IsNullOrWhiteSpace(txstKey) || !at.IsFinite() || !normal.IsFinite()) return false;
        var spec = Records().StaticSpec(txstKey);
        if (spec is null) return false;
        if (width.HasValue || height.HasValue || depth.HasValue)
        {
            spec = spec with
            {
                Width = width ?? spec.Width,
                Height = height ?? spec.Height,
                Depth = depth ?? spec.Depth,
            };
        }
        return PlaceSpec(spec, at, normal, 0.5f, attachTo, yawRadians);
    }

    public int PlaceImpactSet(string impactSetKey, Vector3 at, Vector3 normal, int count)
    {
        if (!Enabled() || string.IsNullOrWhiteSpace(impactSetKey) || !at.IsFinite() || !normal.IsFinite() || count <= 0)
            return 0;
        var spec = Records().ImpactSetSpec(impactSetKey, DecalKind.Blood);
        if (spec is null) return 0;
        int clamped = Math.Min(count, 8);
        int placed = 0;
        for (int i = 0; i < clamped; i++)
        {
            var jitter = i == 0 ? Vector3.Zero : new Vector3(
                (Random.Shared.NextSingle() - 0.5f) * 0.45f,
                0f,
                (Random.Shared.NextSingle() - 0.5f) * 0.45f);
            if (PlaceSpec(spec, at + jitter, normal)) placed++;
        }
        return placed;
    }

    public bool PlaceSpec(DecalSpec? spec, Vector3 at, Vector3 normal, float? sample = null, Node3D? attachTo = null, float? yawOverride = null)
    {
        if (!Enabled() || spec is null || !spec.HasSize || !spec.HasTexture || !at.IsFinite() || !normal.IsFinite()) return false;
        if (!_budget.Take(Records().Limits, CameraDistance(at), Engine.GetProcessFrames())) return false;
        float yaw = yawOverride ?? DecalProjection.Turn(Random.Shared.NextSingle());
        var placement = _pool.Place(spec, ((float)at.X, (float)at.Y, (float)at.Z), ((float)normal.X, (float)normal.Y, (float)normal.Z), yaw,
            sample ?? Random.Shared.NextSingle(), Random.Shared.Next(DecalSpec.SubImageCount));
        if (placement is null) return false;
        if (attachTo is not null && GodotObject.IsInstanceValid(attachTo) && attachTo.IsInsideTree())
        {
            var (x, y, z) = DecalProjection.Axes(placement.Normal, placement.YawRadians);
            var worldXform = new Transform3D(new Basis(ToGodot(x), ToGodot(y), ToGodot(z)), ToGodot(placement.Position));
            _attachments[placement.SlotIndex] = new AttachedOffset(attachTo.GetInstanceId(), attachTo.GlobalTransform.AffineInverse() * worldXform);
        }
        else
        {
            _attachments.Remove(placement.SlotIndex);
        }
        SyncNodes();
        return true;
    }

    private double CameraDistance(Vector3 at) =>
        IsInsideTree() && GetViewport().GetCamera3D() is { } camera ? camera.GlobalPosition.DistanceTo(at) / WorldScale.Fo4ToGodot : 0;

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
        foreach (var live in previous) _pool.Place(live.Spec, live.Position, live.Normal, live.YawRadians, 0.5f, live.SubImage);
        _syncedRevision = -1;
    }

    private DecalSpec? ImpactSpec(string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface) =>
        Records().ImpactSpec(weaponKey, attackerNpcKey, victimNpcKey, surface);

    private DecalRecordsLive Records()
    {
        if (_records is null || _records.SessionId != GameLoader.SessionId)
        {
            _textures.Clear();
            _subImages.Clear();
            _records = new DecalRecordsLive();
        }
        return _records;
    }

    private void SyncNodes()
    {
        var live = _pool.Live;
        var hostTransform = IsInsideTree() ? GlobalTransform : Transform;
        bool hasDynamicUpdate = _attachments.Count > 0 || HasFadingDecals(live);
        if (!hasDynamicUpdate && _syncedRevision == _pool.Revision && _syncedHostTransform == hostTransform && _nodesBySlot.Count == live.Count)
            return;
        _liveSlotsScratch.Clear();
        for (int i = 0; i < live.Count; i++)
        {
            var placement = live[i];
            int slot = placement.SlotIndex;
            _liveSlotsScratch.Add(slot);
            bool reused = _nodesBySlot.TryGetValue(slot, out var node) && GodotObject.IsInstanceValid(node);
            if (!reused) node = CreateNode(slot);
            var worldTransform = WorldTransformOf(placement);
            float fadeAlpha = placement.FadeAlpha();
            var nextState = new SyncedDecalState(placement, hostTransform, fadeAlpha, worldTransform);
            if (reused && _syncedBySlot.TryGetValue(slot, out var prev))
            {
                if (SameGeometry(prev, nextState))
                {
                    if (prev.WorldTransform != worldTransform)
                        node!.GlobalTransform = worldTransform;
                    float appliedAlpha = prev.FadeAlpha;
                    if (MathF.Abs(prev.FadeAlpha - fadeAlpha) >= 0.005f)
                    {
                        node!.Modulate = Tint(placement, fadeAlpha);
                        node.EmissionEnergy = fadeAlpha;
                        appliedAlpha = fadeAlpha;
                    }
                    _syncedBySlot[slot] = nextState with { FadeAlpha = appliedAlpha };
                    continue;
                }
            }
            Configure(node!, placement, worldTransform, fadeAlpha);
            _syncedBySlot[slot] = nextState;
        }
        _staleSlotsScratch.Clear();
        foreach (var slot in _nodesBySlot.Keys)
            if (!_liveSlotsScratch.Contains(slot))
                _staleSlotsScratch.Add(slot);
        for (int i = 0; i < _staleSlotsScratch.Count; i++)
        {
            int slot = _staleSlotsScratch[i];
            if (_nodesBySlot.Remove(slot, out var stale) && GodotObject.IsInstanceValid(stale))
                stale.QueueFree();
            _syncedBySlot.Remove(slot);
            _attachments.Remove(slot);
        }
        _syncedRevision = _pool.Revision;
        _syncedHostTransform = hostTransform;
    }

    private static bool HasFadingDecals(IReadOnlyList<DecalPlacement> live)
    {
        for (int i = 0; i < live.Count; i++)
            if (!live[i].Persistent && live[i].LifetimeSeconds > 0.0)
                return true;
        return false;
    }

    private Transform3D WorldTransformOf(DecalPlacement placement)
    {
        if (_attachments.TryGetValue(placement.SlotIndex, out var attached))
        {
            if (GodotObject.InstanceFromId(attached.TargetId) is Node3D target && GodotObject.IsInstanceValid(target) && target.IsInsideTree())
                return target.GlobalTransform * attached.LocalTransform;
            _attachments.Remove(placement.SlotIndex);
        }
        var (x, y, z) = DecalProjection.Axes(placement.Normal, placement.YawRadians);
        return new Transform3D(new Basis(ToGodot(x), ToGodot(y), ToGodot(z)), ToGodot(placement.Position));
    }

    private static Color Tint(DecalPlacement placement, float fadeAlpha)
    {
        var (r, g, b) = placement.Spec.Color ?? (1f, 1f, 1f);
        return new Color(r, g, b, fadeAlpha);
    }

    private static bool SameGeometry(SyncedDecalState a, SyncedDecalState b) =>
        ReferenceEquals(a.Placement.Spec, b.Placement.Spec)
        && a.Placement.Position == b.Placement.Position
        && a.Placement.Normal == b.Placement.Normal
        && a.Placement.Width == b.Placement.Width
        && a.Placement.Height == b.Placement.Height
        && a.Placement.Depth == b.Placement.Depth
        && a.Placement.YawRadians == b.Placement.YawRadians
        && a.Placement.SubImage == b.Placement.SubImage
        && a.HostTransform == b.HostTransform;

    private Decal CreateNode(int slot)
    {
        var created = new Decal { Name = $"Decal_{slot}" };
        AddChild(created);
        _nodesBySlot[slot] = created;
        return created;
    }

    private void Configure(Decal node, DecalPlacement placement, Transform3D worldTransform, float fadeAlpha)
    {
        node.GlobalTransform = worldTransform;
        node.Size = SizeMeters(placement);
        node.Modulate = Tint(placement, fadeAlpha);
        var (diffusePath, normalPath, ormPath, emissionPath) = ResolveMaterialMaps(placement.Spec);
        var albedo = TextureFor(diffusePath, placement.SubImage);
        node.TextureAlbedo = albedo is not null && GodotObject.IsInstanceValid(albedo) ? albedo : null;
        var normal = string.IsNullOrEmpty(normalPath) ? null : _normalTextures.Get(normalPath);
        node.TextureNormal = normal is not null && GodotObject.IsInstanceValid(normal) ? normal : null;
        var orm = string.IsNullOrEmpty(ormPath) ? null : _ormTextures.Get(ormPath);
        node.TextureOrm = orm is not null && GodotObject.IsInstanceValid(orm) ? orm : null;
        var emission = string.IsNullOrEmpty(emissionPath) ? null : _emissionTextures.Get(emissionPath);
        node.TextureEmission = emission is not null && GodotObject.IsInstanceValid(emission) ? emission : null;
        node.EmissionEnergy = fadeAlpha;
    }

    internal static (string Diffuse, string? Normal, string? Orm, string? Emission) ResolveMaterialMaps(DecalSpec spec)
    {
        string? diffuse = spec.Diffuse;
        string? normal = spec.Normal;
        string? orm = null;
        string? emission = null;
        if (!string.IsNullOrEmpty(spec.Material) && (IsMaterialFile(spec.Material)))
        {
            var resolved = TextureService.ResolveMaterial("", spec.Material, "");
            if (resolved is BgsmData bgsm)
            {
                if (string.IsNullOrEmpty(diffuse) && !string.IsNullOrEmpty(bgsm.DiffuseTexture))
                    diffuse = bgsm.DiffuseTexture;
                if (string.IsNullOrEmpty(normal) && !string.IsNullOrEmpty(bgsm.NormalTexture))
                    normal = bgsm.NormalTexture;
                if (!string.IsNullOrEmpty(bgsm.SmoothSpecTexture))
                    orm = bgsm.SmoothSpecTexture;
                if ((bgsm.EmitEnabled || bgsm.Glowmap) && !string.IsNullOrEmpty(bgsm.GlowTexture))
                    emission = bgsm.GlowTexture;
            }
            else if (resolved is BgemData bgem)
            {
                if (string.IsNullOrEmpty(diffuse) && !string.IsNullOrEmpty(bgem.BaseTexture))
                    diffuse = bgem.BaseTexture;
                if (string.IsNullOrEmpty(normal) && !string.IsNullOrEmpty(bgem.NormalTexture))
                    normal = bgem.NormalTexture;
            }
        }
        else if (string.IsNullOrEmpty(diffuse) && !string.IsNullOrEmpty(spec.Material))
        {
            diffuse = spec.Material;
        }
        return (diffuse ?? string.Empty, normal, orm, emission);
    }

    private static bool IsMaterialFile(string path) =>
        path.EndsWith(".bgsm", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".bgem", StringComparison.OrdinalIgnoreCase);

    private Texture2D? TextureFor(string path, int subImage)
    {
        if (string.IsNullOrEmpty(path) || IsMaterialFile(path)) return null;
        var whole = _textures.Get(path);
        if (subImage < 0 || whole is null) return whole;
        var key = (path, subImage);
        if (_subImages.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached)) return cached;
        var cut = CutSubImage(whole, subImage);
        if (cut is null) return whole;
        _subImages[key] = cut;
        return cut;
    }

    private static Texture2D? CutSubImage(Texture2D whole, int subImage)
    {
        using var image = whole.GetImage();
        if (image is null || image.IsEmpty()) return null;
        if (image.IsCompressed() && image.Decompress() != Error.Ok) return null;
        var (x, y, width, height) = DecalSpec.SubImageRegion(subImage, image.GetWidth(), image.GetHeight());
        using var region = image.GetRegion(new Rect2I(x, y, width, height));
        region.GenerateMipmaps();
        return TextureBuild.Compress(region, TextureRole.Albedo);
    }

    private static Texture2D? LoadTexture(string path) => LoadTextureWithRole(path, TextureRole.Albedo);

    private static Texture2D? LoadOrmFromSmoothSpec(string path)
    {
        if (string.IsNullOrEmpty(path) || IsMaterialFile(path)) return null;
        try
        {
            using var ddsImage = TextureBuild.LoadBlocks(TextureService.ResolveDdsPath("", path, ""), path, srgb: false);
            Image? working = ddsImage;
            Image? pngImage = null;
            if (working is null)
            {
                var pngPath = TextureService.GetTexturePngPath("", path, "");
                if (pngPath is null) return null;
                pngImage = Image.LoadFromFile(pngPath);
                working = pngImage;
            }
            using var disposePng = pngImage;
            if (working is null || working.IsEmpty()) return null;
            if (working.IsCompressed() && working.Decompress() != Error.Ok) return null;
            if (working.HasMipmaps()) working.ClearMipmaps();
            working.Convert(Image.Format.Rgb8);
            byte[] data = working.GetData();
            for (int i = 0; i + 2 < data.Length; i += 3)
            {
                byte smooth = data[i];
                byte spec = data[i + 1];
                data[i] = 255;
                data[i + 1] = (byte)(255 - smooth);
                data[i + 2] = spec;
            }
            using var orm = Image.CreateFromData(working.GetWidth(), working.GetHeight(), false, Image.Format.Rgb8, data);
            orm.GenerateMipmaps();
            return TextureBuild.Compress(orm, TextureRole.SmoothSpec);
        }
        catch (Exception ex) when (DecalRecordLookup.IsRadicleException(ex) || ex is InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static Texture2D? LoadTextureWithRole(string path, TextureRole role)
    {
        if (string.IsNullOrEmpty(path) || IsMaterialFile(path)) return null;
        try
        {
            var tex = TextureBuild.FromDds(TextureService.ResolveDdsPath("", path, ""), path, role);
            if (tex != null && GodotObject.IsInstanceValid(tex)) return tex;
            var pngPath = TextureService.GetTexturePngPath("", path, "");
            if (pngPath is null) return null;
            using var image = Image.LoadFromFile(pngPath);
            return image == null ? null : TextureBuild.Compress(image, role);
        }
        catch (Exception ex) when (DecalRecordLookup.IsRadicleException(ex) || ex is InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static Vector3 SizeMeters(DecalPlacement placement)
    {
        var (x, y, z) = DecalProjection.Size(placement.Width, placement.Height, placement.Depth);
        return new Vector3(Math.Max(0.02f, x * WorldScale.Fo4ToGodot), Math.Max(0.02f, y * WorldScale.Fo4ToGodot), Math.Max(0.02f, z * WorldScale.Fo4ToGodot));
    }

    private static Vector3 ToGodot((float X, float Y, float Z) value) => new(value.X, value.Y, value.Z);
}

internal sealed class DecalRecordsLive
{
    private readonly Dictionary<string, DecalSpec?> _impactCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DecalSpec?> _explosionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly VfxModelLookupCache _impactModelCache = new();
    private readonly VfxModelLookupCache _explosionModelCache = new();

    public int SessionId { get; } = GameLoader.SessionId;
    private static bool Available => GameLoader.HasLoadOrder;

    private DecalLimits? _limits;
    private bool _warnedPartialLimits;
    private const ulong LimitsRetryMs = 5000;
    private DecalLimits? _partialLimits;
    private ulong _limitsRetryAt;

    public DecalLimits Limits
    {
        get
        {
            if (_limits is not null) return _limits;
            if (_partialLimits is not null && Time.GetTicksMsec() < _limitsRetryAt) return _partialLimits;
            bool complete = false;
            int iniFailures = OpenCommonwealth.Services.Ui.Records.EngineSettingDefaults.IncompleteIniReads;
            if (!Available || !PlayRecordAccess.TryReadRecords(
                records => DecalRecordLookup.Limits(records, out complete),
                out var limits,
                ex => GD.PushWarning($"DynamicDecalHost.Limits record read failed: {ex.Message}"))
                || limits is null) return DecalLimits.Unlimited;
            if (!complete && !_warnedPartialLimits)
            {
                GD.PushWarning("DynamicDecalHost.Limits: some records could not be read; fallbacks are used until they can");
                _warnedPartialLimits = true;
            }
            if (complete && iniFailures == OpenCommonwealth.Services.Ui.Records.EngineSettingDefaults.IncompleteIniReads) _limits = limits;
            else (_partialLimits, _limitsRetryAt) = (limits, Time.GetTicksMsec() + LimitsRetryMs);
            return limits;
        }
    }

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

    public DecalSpec? ExplosionSpec(string explosionKey, string? surface = null)
    {
        if (!Available) return null;
        string cacheKey = string.IsNullOrEmpty(surface) ? explosionKey : $"{explosionKey}|{surface}";
        if (_explosionCache.TryGetValue(cacheKey, out var cached)) return cached;
        if (!PlayRecordAccess.TryReadRecords(
            records => DecalRecordLookup.ExplosionSpec(records, explosionKey, surface),
            out var spec, ex => GD.PushWarning($"DynamicDecalHost.ExplosionSpec record read failed: {ex.Message}"))) return null;
        _explosionCache[cacheKey] = spec;
        return spec;
    }

    public DecalSpec? StaticSpec(string txstKey)
    {
        if (!Available) return null;
        if (_explosionCache.TryGetValue($"txst|{txstKey}", out var cached)) return cached;
        if (!PlayRecordAccess.TryReadRecords(
            records => DecalRecordLookup.StaticSpec(records, txstKey),
            out var spec, ex => GD.PushWarning($"DynamicDecalHost.StaticSpec record read failed: {ex.Message}"))) return null;
        _explosionCache[$"txst|{txstKey}"] = spec;
        return spec;
    }

    public DecalSpec? ImpactSetSpec(string impactSetKey, DecalKind kind)
    {
        if (!Available || string.IsNullOrWhiteSpace(impactSetKey)) return null;
        string cacheKey = $"ipds:{(int)kind}:{impactSetKey}";
        if (_impactCache.TryGetValue(cacheKey, out var cached)) return cached;
        if (!PlayRecordAccess.TryReadRecords(
            records => DecalRecordLookup.ImpactSetSpec(records, impactSetKey, kind),
            out var spec, ex => GD.PushWarning($"DynamicDecalHost.ImpactSetSpec record read failed: {ex.Message}"))) return null;
        _impactCache[cacheKey] = spec;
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
