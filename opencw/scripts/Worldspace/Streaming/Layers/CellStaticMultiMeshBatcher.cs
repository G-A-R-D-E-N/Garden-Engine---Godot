using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

namespace OpenCommonwealth;

public sealed record CellBatchStats(int EligibleMeshes, int BatchedMeshes, int MultiMeshNodesCreated, int ClutterClamped);

public readonly struct CellOptOptions
{
    public float MaxClutterEnd { get; init; }
    public float SmallShadowCullExtentMetres { get; init; }
    public bool DisableReflectionProbes { get; init; }
    public float LocalLightFadeBeginMetres { get; init; }
    public bool DisableMediaVolumes { get; init; }
    public float SmallPropCullExtentMetres { get; init; }
    public float SmallPropCullRangeMetres { get; init; }
    public bool FastTransmissionGlass { get; init; }
    public bool FastBaselinePbr { get; init; }
    public bool DisableBatching { get; init; }
    public IReadOnlySet<string>? ExcludedFormKeys { get; init; }
}

public static class CellStaticMultiMeshBatcher
{
    public const float DefaultClutterMaxEndMetres = 54.0f;
    public const float DefaultClutterFadeMarginMetres = 10.0f;
    private const string BatchNodePrefix = "__StaticBatch_";
    private const int MaxMultiSurfaceOverrides = 24;
    private const int BaselineVisRangeBinDm = 40;
    private const string TransmissionShaderToken = "openpbr_transmission";
    private const string FastGlassBasePath = "res://shaders/openpbr/openpbr_alpha_blend";

    private static readonly string[] InteractiveTokens =
    {
        "door", "container", "chest", "locker", "safe", "terminal",
        "workbench", "chair", "bed", "furniture", "vending", "activat",
        "actor", "npc", "turret", "marker", "switch", "button", "lever",
    };

    private const int MaxInteractiveNameCacheEntries = 4096;
    private static readonly Dictionary<string, bool> InteractiveSceneCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, bool> InteractiveNameCache = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<Mesh, Dictionary<ulong, WeakReference<Mesh>>> MultiSurfaceClones = new();
    private static readonly ConditionalWeakTable<ShaderMaterial, ShaderMaterial> FastGlassClones = new();
    private static readonly Dictionary<string, Shader?> FastGlassShaders = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<ShaderMaterial, ShaderMaterial> FastBaselinePbrClones = new();
    private static readonly Dictionary<string, Shader> FastBaselinePbrShaders = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<ShaderMaterial, ShaderMaterial> SimpleLightClones = new();
    private static readonly ConditionalWeakTable<ShaderMaterial, object> SimpleLightRejected = new();
    private static readonly object RejectedSentinel = new();
    private static readonly Dictionary<string, Shader?> SimpleLightShaders = new(StringComparer.Ordinal);
    private static StringName? _coatWeightParam;
    private static StringName? _fuzzWeightParam;
    private static StringName? _thinFilmWeightParam;
    private static StringName? _subsurfaceWeightParam;
    private static StringName? _specularHazeParam;
    private static StringName? _specularRetroParam;
    private static StringName? _specularAnisoParam;
    private static StringName? _softLightingParam;
    private static StringName? _backLightingParam;
    private static StringName? _rimPowerParam;
    private static StringName? _useHazeRetroTexParam;
    private static StringName? _useDiffuseAnisoTexParam;
    private static StringName? _enableParentMeta;
    private static StringName? _initiallyDisabledMeta;
    private static StringName? _formKeyMeta;
    private static StringName? _outsideAirGroup;
    private static StringName? _transmissionWeightParam;
    private static StringName? _geometryOpacityParam;
    private static StringName? _geometryOpacityRangeParam;
    private static StringName? _useTextureRangesParam;
    private static StringName? _useTransmissionTexParam;
    private static StringName? _transmissionTexParam;
    private static StringName? _transmissionRangeParam;
    private static StringName? _useBaseColorTexParam;
    private static StringName? _baseColorTexParam;
    private static StringName? _puppetsName;
    private static bool? _enabledOverride;

    private static StringName EnableParentMeta => _enableParentMeta ??= new StringName("fo4_enable_parent");
    private static StringName InitiallyDisabledMeta => _initiallyDisabledMeta ??= new StringName("fo4_initially_disabled");
    private static StringName TransmissionWeightParam => _transmissionWeightParam ??= new StringName("transmission_weight");
    private static StringName GeometryOpacityParam => _geometryOpacityParam ??= new StringName("geometry_opacity");
    private static StringName GeometryOpacityRangeParam => _geometryOpacityRangeParam ??= new StringName("geometry_opacity_texture_range");
    private static StringName UseTextureRangesParam => _useTextureRangesParam ??= new StringName("use_texture_ranges");
    private static StringName UseTransmissionTexParam => _useTransmissionTexParam ??= new StringName("use_transmission_color_weight_texture");
    private static StringName TransmissionTexParam => _transmissionTexParam ??= new StringName("transmission_color_weight_texture");
    private static StringName TransmissionRangeParam => _transmissionRangeParam ??= new StringName("transmission_weight_texture_range");
    private static StringName UseBaseColorTexParam => _useBaseColorTexParam ??= new StringName("use_base_color_opacity_texture");
    private static StringName BaseColorTexParam => _baseColorTexParam ??= new StringName("base_color_opacity_texture");
    private static StringName PuppetsName => _puppetsName ??= new StringName(NpcPuppetMeta.PuppetsName);

    public static bool Enabled
    {
        get => _enabledOverride ?? !string.Equals(System.Environment.GetEnvironmentVariable("OPENCW_STATIC_MULTIMESH_BATCH"), "0", StringComparison.Ordinal);
        set => _enabledOverride = value;
    }

    private static readonly string[] StaticCompoundTokens =
    {
        "doorframe", "doorway", "doorjamb", "halfdoor", "shippingcontainer", "cargocontainer", "metalcontainer",
        "bldgshell", "1x1door", "1x2door", "2x1door", "cordoor", "archdoor", "doorstatic", "plywooddoor", "wallintdoor", "comdoor",
    };

    public static bool IsInteractiveName(string nameOrPath)
    {
        if (string.IsNullOrEmpty(nameOrPath)) return false;
        for (int i = 0; i < InteractiveTokens.Length; i++)
        {
            string token = InteractiveTokens[i];
            if (!nameOrPath.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
            if ((token == "door" || token == "container") && MatchesStaticCompound(nameOrPath))
                continue;
            return true;
        }
        return false;
    }

    private static bool MatchesStaticCompound(string nameOrPath)
    {
        for (int i = 0; i < StaticCompoundTokens.Length; i++)
            if (nameOrPath.Contains(StaticCompoundTokens[i], StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static (float End, float Margin) ClampClutterRange(float currentEnd, float currentMargin, float maxEnd = DefaultClutterMaxEndMetres, float minMargin = DefaultClutterFadeMarginMetres)
    {
        if (!(currentEnd > maxEnd)) return (currentEnd, currentMargin);
        float margin = Math.Max(currentMargin, Math.Min(minMargin, maxEnd * 0.25f));
        return (maxEnd, margin);
    }

    public static CellBatchStats OptimizeCell(Node3D cellRoot, CellOptOptions options = default)
    {
        if (!GodotObject.IsInstanceValid(cellRoot))
            return new CellBatchStats(0, 0, 0, 0);

        bool batchEnabled = Enabled && !options.DisableBatching;
        var groups = batchEnabled ? new Dictionary<BatchKey, List<(MeshInstance3D Mesh, Transform3D LocalTransform)>>() : null;
        int clamped = 0;
        int eligible = 0;
        float maxClutter = options.MaxClutterEnd > 0f ? options.MaxClutterEnd : DefaultClutterMaxEndMetres;
        var policy = new CellOptPolicy(options, maxClutter, batchEnabled, InActorBranch: false);
        WalkCell(cellRoot, cellRoot, Transform3D.Identity, policy, groups, ref clamped, ref eligible);

        if (!batchEnabled || groups == null || groups.Count == 0)
            return new CellBatchStats(eligible, 0, 0, clamped);

        if (cellRoot.GetParent() is WorldspaceStreamer hostRoot)
        {
            if (NearFieldMdiPool.Enabled && WorldStaticMultiMeshPool.Enabled)
                return NearFieldMdiPool.RegisterCell(hostRoot, cellRoot, groups, eligible, clamped);
            if (WorldStaticMultiMeshPool.Enabled)
                return WorldStaticMultiMeshPool.RegisterCell(hostRoot, cellRoot, groups, eligible, clamped);
        }

        int batched = 0;
        int created = 0;
        foreach (var (key, list) in groups)
        {
            if (list.Count < 2) continue;
            var mmi = BuildMultiMesh(list, key, created);
            cellRoot.AddChild(mmi);
            for (int i = 0; i < list.Count; i++)
                list[i].Mesh.Visible = false;
            batched += list.Count;
            created++;
        }
        return new CellBatchStats(eligible, batched, created, clamped);
    }

    private readonly record struct CellOptPolicy(
        CellOptOptions Options,
        float MaxClutterEnd,
        bool CanBatch,
        bool InActorBranch);

    public static void ApplyLocalLightDistanceFade(Light3D light, float fadeBeginMetres)
    {
        if (fadeBeginMetres <= 0f || light is not (OmniLight3D or SpotLight3D))
            return;
        float range = light is OmniLight3D omni ? (float)omni.OmniRange : (float)((SpotLight3D)light).SpotRange;
        float ownLength = LightingQuality.Settings.LocalLightFadeLengthMetres;
        bool byRange = ownLength <= 0f;
        float rangeScaledCap = byRange ? MathF.Max(10.0f, range * 5.0f) : fadeBeginMetres;
        float effectiveBegin = MathF.Max(MathF.Min(fadeBeginMetres, rangeScaledCap), range * 1.5f);
        if (light.DistanceFadeEnabled && light.DistanceFadeBegin > 0.0 && light.DistanceFadeBegin < effectiveBegin)
            effectiveBegin = (float)light.DistanceFadeBegin;
        light.DistanceFadeEnabled = true;
        light.DistanceFadeBegin = effectiveBegin;
        light.DistanceFadeShadow = MathF.Min(effectiveBegin, MathF.Max(byRange ? 10.0f : 18.0f, effectiveBegin * 0.72f));
        float desiredLength = byRange ? Math.Clamp(range * 1.5f, 3.0f, 10.0f) : ownLength;
        if (!byRange || light.DistanceFadeLength <= 0f || light.DistanceFadeLength > desiredLength)
            light.DistanceFadeLength = desiredLength;
    }

    private static bool IsActorBranchNode(Node node) =>
        node is CharacterBody3D or Skeleton3D or AnimationPlayer
        || node.HasMeta(NpcPuppetMeta.DynamicMeta);

    private static double ComputeWorldExtent(MeshInstance3D mi, in Transform3D localToCell)
    {
        if (mi.Mesh == null) return double.PositiveInfinity;
        Vector3 size = mi.Mesh.GetAabb().Size;
        double sx = size.X * localToCell.Basis.Column0.Length();
        double sy = size.Y * localToCell.Basis.Column1.Length();
        double sz = size.Z * localToCell.Basis.Column2.Length();
        return Math.Max(sx, Math.Max(sy, sz));
    }

    private static void WalkCell(
        Node3D cellRoot,
        Node node,
        Transform3D localToCell,
        CellOptPolicy policy,
        Dictionary<BatchKey, List<(MeshInstance3D Mesh, Transform3D LocalTransform)>>? groups,
        ref int clamped,
        ref int eligible)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node != cellRoot && node.Name == PuppetsName) return;
        if (node is ReflectionProbe rp)
        {
            if (policy.Options.DisableReflectionProbes) rp.Visible = false;
            return;
        }
        if (node is Light3D light)
        {
            ApplyLocalLightDistanceFade(light, policy.Options.LocalLightFadeBeginMetres);
            return;
        }
        if (node is StaticBody3D or CollisionShape3D or NavigationRegion3D or NavigationObstacle3D
            or Marker3D or AudioStreamPlayer3D or GpuParticles3D)
            return;
        if (node != cellRoot && node is Node3D n3dVis)
        {
            if (!n3dVis.Visible) return;
            if (policy.Options.DisableMediaVolumes && n3dVis.GetClass() == "MediumInstance3D")
            {
                n3dVis.Visible = false;
                return;
            }
        }

        if (node is GeometryInstance3D g && g.VisibilityRangeEnd > policy.MaxClutterEnd)
        {
            var (end, margin) = ClampClutterRange(g.VisibilityRangeEnd, g.VisibilityRangeEndMargin, policy.MaxClutterEnd);
            g.VisibilityRangeEnd = end;
            g.VisibilityRangeEndMargin = margin;
            if (g.VisibilityRangeFadeMode == GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled)
                g.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
            clamped++;
        }

        bool inActorBranch = policy.InActorBranch || (node != cellRoot && IsActorBranchNode(node));
        bool branchBatchable = policy.CanBatch && (node == cellRoot || !IsDynamicOrInteractiveBranch(node, policy.Options.ExcludedFormKeys));
        Transform3D curTransform = node == cellRoot
            ? localToCell
            : node is Node3D n3d ? localToCell * n3d.Transform : localToCell;

        if (node is MeshInstance3D mi)
        {
            if (mi.Mesh != null && mi.Mesh.GetSurfaceCount() == 0)
            {
                mi.Visible = false;
            }
            else
            {
                var opts = policy.Options;
                if (opts.FastTransmissionGlass)
                    SimplifyGlassMaterials(mi);
                if (opts.FastBaselinePbr)
                    SimplifyBaselinePbrMaterials(mi);
                SimplifySimpleLightMaterials(mi);
                bool canSmallPropCull = opts.SmallPropCullExtentMetres > 0f && opts.SmallPropCullRangeMetres > 0f && !inActorBranch && mi.Skeleton.IsEmpty && mi.VisibilityRangeEnd <= 0f;
                bool needExtent = (opts.SmallShadowCullExtentMetres > 0f && mi.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off) || canSmallPropCull;
                double extent = needExtent ? ComputeWorldExtent(mi, curTransform) : double.PositiveInfinity;
                if (opts.SmallShadowCullExtentMetres > 0f && mi.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off && extent < opts.SmallShadowCullExtentMetres)
                    mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                if (canSmallPropCull)
                    ApplySmallPropCulling(mi, opts, extent, ref clamped);

                if (branchBatchable && groups != null && TryGetBatchMaterial(mi, out var effectiveMat, out ulong surfaceHash))
                {
                    var key = MakeKey(mi, effectiveMat, surfaceHash, quantizeVisRange: true);
                    if (!groups.TryGetValue(key, out var list))
                        groups[key] = list = new List<(MeshInstance3D, Transform3D)>(4);
                    list.Add((mi, curTransform));
                    eligible++;
                }
            }
        }

        var childPolicy = policy with { CanBatch = branchBatchable, InActorBranch = inActorBranch };
        for (int i = 0, n = node.GetChildCount(); i < n; i++)
            WalkCell(cellRoot, node.GetChild(i), curTransform, childPolicy, groups, ref clamped, ref eligible);
    }

    private static bool IsDynamicOrInteractiveBranch(Node node, IReadOnlySet<string>? excludedFormKeys)
    {
        if (node is RigidBody3D or CharacterBody3D or AnimatableBody3D or AnimationPlayer or Skeleton3D or MultiMeshInstance3D or OccluderInstance3D)
            return true;
        if (node.IsInGroup(_outsideAirGroup ??= new StringName(OpenCommonwealth.Services.Lighting.InteriorLight.InteriorPortals.OutsideAirGroup)))
            return true;
        if (excludedFormKeys is { Count: > 0 } && node.HasMeta(_formKeyMeta ??= new StringName(DoorToggle.FormKeyMeta)))
        {
            using var meta = node.GetMeta(_formKeyMeta);
            if (excludedFormKeys.Contains(meta.AsString())) return true;
        }
        if (node.HasMeta(NpcPuppetMeta.DynamicMeta)
            || node.HasMeta(EnableParentMeta)
            || node.HasMeta(InitiallyDisabledMeta)
            || DestructibleHost.IsDestructible(node))
            return true;
        using (var script = node.GetScript())
            if (script.VariantType != Variant.Type.Nil) return true;
        string name = node.Name.ToString();
        if (name.StartsWith(BatchNodePrefix, StringComparison.Ordinal) || IsInteractiveNameCached(name)) return true;
        string scene = node.SceneFilePath;
        if (string.IsNullOrEmpty(scene)) return false;
        if (!InteractiveSceneCache.TryGetValue(scene, out bool interactive))
        {
            if (InteractiveSceneCache.Count >= MaxInteractiveNameCacheEntries) InteractiveSceneCache.Clear();
            InteractiveSceneCache[scene] = interactive = IsInteractiveName(scene);
        }
        return interactive;
    }

    private static bool IsInteractiveNameCached(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (InteractiveNameCache.TryGetValue(name, out bool interactive)) return interactive;
        interactive = IsInteractiveName(name);
        if (InteractiveNameCache.Count >= MaxInteractiveNameCacheEntries) InteractiveNameCache.Clear();
        InteractiveNameCache[name] = interactive;
        return interactive;
    }

    public static ulong ComputeSurfaceOverrideHash(ReadOnlySpan<ulong> overrideIds)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < overrideIds.Length; i++)
        {
            hash ^= (ulong)(i + 1) * 1099511628211UL;
            hash ^= overrideIds[i];
            hash *= 1099511628211UL;
        }
        return hash == 0UL ? 1UL : hash;
    }

    private static bool TryGetBatchMaterial(MeshInstance3D mi, out Material? effectiveOverride, out ulong surfaceOverrideHash)
    {
        effectiveOverride = null;
        surfaceOverrideHash = 0UL;
        if (!mi.Visible || mi.Mesh == null) return false;
        if (!mi.Skeleton.IsEmpty || mi.GetBlendShapeCount() > 0) return false;
        if (mi.HasMeta(SolidGlassTable.ShadowTwinMeta)) return false;
        if (mi.MaterialOverlay != null) return false;
        if (mi.MaterialOverride != null)
        {
            effectiveOverride = mi.MaterialOverride;
            return true;
        }
        int overrideCount = mi.GetSurfaceOverrideMaterialCount();
        if (overrideCount == 0) return true;
        int surfaceCount = mi.Mesh.GetSurfaceCount();
        if (surfaceCount == 1)
        {
            effectiveOverride = mi.GetSurfaceOverrideMaterial(0);
            return true;
        }
        if (overrideCount > MaxMultiSurfaceOverrides || surfaceCount > MaxMultiSurfaceOverrides)
            return !HasAnySurfaceOverride(mi, overrideCount);
        Span<ulong> ids = stackalloc ulong[overrideCount];
        bool anyOverride = false;
        for (int s = 0; s < overrideCount; s++)
        {
            var ov = mi.GetSurfaceOverrideMaterial(s);
            if (ov != null)
            {
                anyOverride = true;
                ids[s] = ov.GetRid().Id;
            }
            else
            {
                ids[s] = 0UL;
            }
        }
        if (anyOverride)
            surfaceOverrideHash = ComputeSurfaceOverrideHash(ids);
        return true;
    }

    private static bool HasAnySurfaceOverride(MeshInstance3D mi, int overrideCount)
    {
        for (int s = 0; s < overrideCount; s++)
            if (mi.GetSurfaceOverrideMaterial(s) != null)
                return true;
        return false;
    }

    private static void SimplifyGlassMaterials(MeshInstance3D mi) =>
        RemapShaderMaterials(mi, TryGetFastGlassMaterial);

    private static void SimplifyBaselinePbrMaterials(MeshInstance3D mi) =>
        RemapShaderMaterials(mi, TryGetFastBaselinePbrMaterial);

    private static void SimplifySimpleLightMaterials(MeshInstance3D mi) =>
        RemapShaderMaterials(mi, TryGetSimpleLightMaterial);

    private static void RemapShaderMaterials(MeshInstance3D mi, Func<ShaderMaterial, ShaderMaterial?> remap)
    {
        if (mi.MaterialOverride is ShaderMaterial ov && remap(ov) is { } fastOv)
            mi.MaterialOverride = fastOv;
        if (mi.Mesh == null) return;
        int surfCount = mi.Mesh.GetSurfaceCount();
        int ovCount = mi.GetSurfaceOverrideMaterialCount();
        for (int s = 0; s < surfCount; s++)
        {
            Material? mat = s < ovCount ? mi.GetSurfaceOverrideMaterial(s) : null;
            mat ??= mi.Mesh.SurfaceGetMaterial(s);
            if (mat is ShaderMaterial sm && remap(sm) is { } fastMat)
                mi.SetSurfaceOverrideMaterial(s, fastMat);
        }
    }

    private static ShaderMaterial? TryGetFastBaselinePbrMaterial(ShaderMaterial sm)
    {
        string? targetPath = BaselinePbrShaderMap.TryMapShaderPath(sm.Shader?.ResourcePath);
        if (targetPath == null)
            return null;
        if (FastBaselinePbrClones.TryGetValue(sm, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;
        if (!FastBaselinePbrShaders.TryGetValue(targetPath, out var fastShader))
        {
            var loaded = ResourceLoader.Load<Shader>(targetPath);
            if (loaded == null)
            {
                GD.PushError($"[CellStaticMultiMeshBatcher] Failed to load fast baseline PBR shader: {targetPath}");
                return null;
            }
            FastBaselinePbrShaders[targetPath] = fastShader = loaded;
        }
        var clone = (ShaderMaterial)sm.Duplicate(false);
        clone.Shader = fastShader;
        FastBaselinePbrClones.AddOrUpdate(sm, clone);
        return clone;
    }

    private static ShaderMaterial? TryGetSimpleLightMaterial(ShaderMaterial sm)
    {
        string? targetPath = SimpleLightShaderMap.TryMapShaderPath(sm.Shader?.ResourcePath);
        if (targetPath == null)
            return null;
        if (SimpleLightClones.TryGetValue(sm, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;
        if (SimpleLightRejected.TryGetValue(sm, out _))
            return null;
        var flags = new SimpleLightMaterialFlags
        {
            CoatWeight = ReadFloatParam(sm, _coatWeightParam ??= new StringName("coat_weight"), 0f),
            FuzzWeight = ReadFloatParam(sm, _fuzzWeightParam ??= new StringName("fuzz_weight"), 0f),
            ThinFilmWeight = ReadFloatParam(sm, _thinFilmWeightParam ??= new StringName("thin_film_weight"), 0f),
            SubsurfaceWeight = ReadFloatParam(sm, _subsurfaceWeightParam ??= new StringName("subsurface_weight"), 0f),
            SpecularHaze = ReadFloatParam(sm, _specularHazeParam ??= new StringName("specular_haze"), 0f),
            SpecularRetroreflectivity = ReadFloatParam(sm, _specularRetroParam ??= new StringName("specular_retroreflectivity"), 0f),
            SpecularAnisotropy = ReadFloatParam(sm, _specularAnisoParam ??= new StringName("specular_roughness_anisotropy"), 0f),
            SoftLightingEnabled = ReadBoolParam(sm, _softLightingParam ??= new StringName("soft_lighting_enabled")),
            BackLightingWeight = ReadFloatParam(sm, _backLightingParam ??= new StringName("back_lighting_weight"), 0f),
            RimPower = ReadFloatParam(sm, _rimPowerParam ??= new StringName("rim_power"), 0f),
            UseHazeRetroTexture = ReadBoolParam(sm, _useHazeRetroTexParam ??= new StringName("use_haze_retro_texture")),
            UseDiffuseAnisoPackedTexture = ReadBoolParam(sm, _useDiffuseAnisoTexParam ??= new StringName("use_diffuse_roughness_anisotropy_base_weight_coat_weight_texture")),
            UseTextureRanges = ReadBoolParam(sm, UseTextureRangesParam),
        };
        if (!SimpleLightShaderMap.IsSimpleMaterial(flags))
        {
            SimpleLightRejected.AddOrUpdate(sm, RejectedSentinel);
            return null;
        }
        if (!SimpleLightShaders.TryGetValue(targetPath, out var simpleShader))
        {
            simpleShader = ResourceLoader.Load<Shader>(targetPath);
            SimpleLightShaders[targetPath] = simpleShader;
            if (simpleShader == null)
                GD.PushError($"[CellStaticMultiMeshBatcher] Failed to load simple light OpenPBR shader: {targetPath}");
        }
        if (simpleShader == null)
            return null;
        var clone = (ShaderMaterial)sm.Duplicate(false);
        clone.Shader = simpleShader;
        SimpleLightClones.AddOrUpdate(sm, clone);
        return clone;
    }

    private static ShaderMaterial? TryGetFastGlassMaterial(ShaderMaterial sm)
    {
        string path = sm.Shader?.ResourcePath ?? string.Empty;
        if (path.IndexOf(TransmissionShaderToken, StringComparison.OrdinalIgnoreCase) < 0)
            return null;
        if (FastGlassClones.TryGetValue(sm, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;
        if (!TryResolveTransmissionCoverage(sm, out bool hasCoverageTex, out Vector2 twRange))
            return null;
        string targetPath = FastGlassBasePath
            + (path.Contains("_double_sided", StringComparison.OrdinalIgnoreCase) ? "_double_sided" : string.Empty)
            + (path.Contains("_emissive", StringComparison.OrdinalIgnoreCase) ? "_emissive" : string.Empty)
            + ".gdshader";
        if (!FastGlassShaders.TryGetValue(targetPath, out var fastShader))
            FastGlassShaders[targetPath] = fastShader = ResourceLoader.Load<Shader>(targetPath);
        if (fastShader == null) return null;

        float tw = ReadFloatParam(sm, TransmissionWeightParam, 0f);
        float op = ReadFloatParam(sm, GeometryOpacityParam, 1f);
        var clone = (ShaderMaterial)sm.Duplicate(false);
        clone.Shader = fastShader;
        if (hasCoverageTex || tw > 0.01f)
            ApplyFastGlassOpacity(sm, clone, op, tw, hasCoverageTex, twRange);
        FastGlassClones.AddOrUpdate(sm, clone);
        return clone;
    }

    private static void ApplySmallPropCulling(MeshInstance3D mi, in CellOptOptions opts, double extent, ref int clamped)
    {
        if (extent < opts.SmallPropCullExtentMetres)
        {
            mi.VisibilityRangeEnd = opts.SmallPropCullRangeMetres;
            mi.VisibilityRangeEndMargin = 8.0f;
            mi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
            clamped++;
            return;
        }
        if (extent < opts.SmallPropCullExtentMetres * 2.0f)
        {
            mi.VisibilityRangeEnd = opts.SmallPropCullRangeMetres * 1.65f;
            mi.VisibilityRangeEndMargin = 10.0f;
            mi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
            clamped++;
        }
    }

    private static bool TryResolveTransmissionCoverage(ShaderMaterial source, out bool hasCoverageTex, out Vector2 twRange)
    {
        hasCoverageTex = false;
        twRange = default;
        if (!ReadBoolParam(source, UseTransmissionTexParam))
            return true;
        if (!ReadBoolParam(source, UseBaseColorTexParam))
            return false;
        using var transTexVar = source.GetShaderParameter(TransmissionTexParam);
        using var baseTexVar = source.GetShaderParameter(BaseColorTexParam);
        if (transTexVar.AsGodotObject() is not Resource transRes || baseTexVar.AsGodotObject() is not Resource baseRes)
            return false;
        if (transRes.GetRid() != baseRes.GetRid())
            return false;
        hasCoverageTex = true;
        using var twRangeVar = source.GetShaderParameter(TransmissionRangeParam);
        twRange = twRangeVar.VariantType == Variant.Type.Vector2 ? twRangeVar.AsVector2() : new Vector2(0f, 1f);
        return true;
    }

    private static void ApplyFastGlassOpacity(ShaderMaterial source, ShaderMaterial clone, float scalarOpacity, float transmissionWeight, bool hasCoverageTex, Vector2 twRange)
    {
        float factor = 1.0f - transmissionWeight * 0.72f;
        clone.SetShaderParameter(GeometryOpacityParam, Math.Clamp(scalarOpacity * factor, 0.18f, 1.0f));
        if (!ReadBoolParam(source, UseTextureRangesParam))
            return;
        using var rangeVar = source.GetShaderParameter(GeometryOpacityRangeParam);
        Vector2 range = rangeVar.VariantType == Variant.Type.Vector2 ? rangeVar.AsVector2() : new Vector2(0f, 1f);
        double factorX = hasCoverageTex ? 1.0 - twRange.X * 0.72 : factor;
        double factorY = hasCoverageTex ? 1.0 - twRange.Y * 0.72 : factor;
        var scaled = new Vector2(
            range.X > 0.0 ? Math.Clamp(range.X * factorX, 0.18, 1.0) : 0.0,
            range.Y > 0.0 ? Math.Clamp(range.Y * factorY, 0.18, 1.0) : 0.0);
        clone.SetShaderParameter(GeometryOpacityRangeParam, scaled);
    }

    private static bool ReadBoolParam(ShaderMaterial sm, StringName name)
    {
        using var v = sm.GetShaderParameter(name);
        return v.VariantType == Variant.Type.Bool && v.AsBool();
    }

    private static float ReadFloatParam(ShaderMaterial sm, StringName name, float fallback)
    {
        using var v = sm.GetShaderParameter(name);
        return v.VariantType switch
        {
            Variant.Type.Float => (float)v.AsDouble(),
            Variant.Type.Int => v.AsInt64(),
            _ => fallback,
        };
    }

    public static int QuantizeDm(float metres, bool quantize)
    {
        int dm = Mathf.RoundToInt(metres * 10f);
        if (!quantize || metres <= 0f) return dm;
        if (metres < 2f) return 1;
        return ((dm + BaselineVisRangeBinDm / 2) / BaselineVisRangeBinDm) * BaselineVisRangeBinDm;
    }

    private static BatchKey MakeKey(MeshInstance3D mi, Material? effectiveOverride, ulong surfaceOverrideHash, bool quantizeVisRange) => new(
        mi.Mesh!.GetRid(),
        effectiveOverride?.GetRid() ?? default,
        surfaceOverrideHash,
        mi.CastShadow,
        mi.Layers,
        mi.GIMode,
        mi.VisibilityRangeFadeMode,
        QuantizeDm(mi.VisibilityRangeBegin, quantizeVisRange),
        QuantizeDm(mi.VisibilityRangeEnd, quantizeVisRange),
        Mathf.RoundToInt(mi.Transparency * 100f));

    public static float[] PackTransformBuffer(ReadOnlySpan<Transform3D> transforms)
    {
        var buffer = new float[transforms.Length * 12];
        for (int i = 0; i < transforms.Length; i++)
            WriteTransform(buffer, i * 12, transforms[i]);
        return buffer;
    }

    internal static void WriteTransform(float[] buffer, int o, in Transform3D t)
    {
        buffer[o] = (float)t.Basis.Row0.X;
        buffer[o + 1] = (float)t.Basis.Row0.Y;
        buffer[o + 2] = (float)t.Basis.Row0.Z;
        buffer[o + 3] = (float)t.Origin.X;
        buffer[o + 4] = (float)t.Basis.Row1.X;
        buffer[o + 5] = (float)t.Basis.Row1.Y;
        buffer[o + 6] = (float)t.Basis.Row1.Z;
        buffer[o + 7] = (float)t.Origin.Y;
        buffer[o + 8] = (float)t.Basis.Row2.X;
        buffer[o + 9] = (float)t.Basis.Row2.Y;
        buffer[o + 10] = (float)t.Basis.Row2.Z;
        buffer[o + 11] = (float)t.Origin.Z;
    }

    private static Mesh ResolveBatchMesh(MeshInstance3D first, ulong surfaceOverrideHash)
    {
        var baseMesh = first.Mesh!;
        if (surfaceOverrideHash == 0UL) return baseMesh;
        var map = MultiSurfaceClones.GetOrCreateValue(baseMesh);
        if (map.TryGetValue(surfaceOverrideHash, out var weak) && weak.TryGetTarget(out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;
        if (map.Count >= 16) PruneDeadClones(map);
        var cloned = (Mesh)baseMesh.Duplicate(false);
        int count = Math.Min(first.GetSurfaceOverrideMaterialCount(), cloned.GetSurfaceCount());
        for (int s = 0; s < count; s++)
            if (first.GetSurfaceOverrideMaterial(s) is { } ov)
                cloned.SurfaceSetMaterial(s, ov);
        map[surfaceOverrideHash] = new WeakReference<Mesh>(cloned);
        return cloned;
    }

    private static void PruneDeadClones(Dictionary<ulong, WeakReference<Mesh>> map)
    {
        List<ulong>? dead = null;
        foreach (var (k, v) in map)
            if (!v.TryGetTarget(out var m) || !GodotObject.IsInstanceValid(m))
                (dead ??= new List<ulong>(4)).Add(k);
        if (dead == null) return;
        for (int i = 0; i < dead.Count; i++) map.Remove(dead[i]);
    }

    internal static MultiMeshInstance3D CreateMultiMeshNode(
        MeshInstance3D first,
        BatchKey key,
        float[] buffer,
        int instanceCount,
        string name)
    {
        var effectiveOverride = first.MaterialOverride
            ?? (first.Mesh != null && first.Mesh.GetSurfaceCount() == 1 && first.GetSurfaceOverrideMaterialCount() > 0
                ? first.GetSurfaceOverrideMaterial(0)
                : null);
        var mesh = ResolveBatchMesh(first, key.SurfaceOverrideHash);
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = mesh,
            InstanceCount = instanceCount,
            Buffer = buffer,
        };

        var mmi = new MultiMeshInstance3D
        {
            Name = name,
            Multimesh = mm,
            MaterialOverride = effectiveOverride,
            CastShadow = key.CastShadow,
            Layers = key.Layers,
            GIMode = key.GiMode,
            VisibilityRangeBeginMargin = first.VisibilityRangeBeginMargin,
            VisibilityRangeEndMargin = first.VisibilityRangeEndMargin,
            VisibilityRangeFadeMode = key.FadeMode,
            Transparency = first.Transparency,
        };
        ApplyPaddedVisibilityRange(mmi, first.VisibilityRangeBegin, first.VisibilityRangeEnd);
        return mmi;
    }

    internal static void ApplyPaddedVisibilityRange(MultiMeshInstance3D mmi, float baseBegin, float baseEnd)
    {
        if (mmi.Multimesh == null) return;
        float halfDiag = (float)(mmi.Multimesh.GetAabb().Size.Length() * 0.5);
        mmi.VisibilityRangeBegin = baseBegin > 0f ? MathF.Max(0f, baseBegin - halfDiag) : 0f;
        mmi.VisibilityRangeEnd = baseEnd > 0f ? baseEnd + halfDiag : 0f;
    }

    private static MultiMeshInstance3D BuildMultiMesh(List<(MeshInstance3D Mesh, Transform3D LocalTransform)> items, BatchKey key, int index)
    {
        var buffer = new float[items.Count * 12];
        for (int i = 0; i < items.Count; i++)
            WriteTransform(buffer, i * 12, items[i].LocalTransform);
        return CreateMultiMeshNode(items[0].Mesh, key, buffer, items.Count, BatchNodePrefix + index);
    }

    internal readonly record struct BatchKey(
        Rid MeshRid,
        Rid MaterialOverrideRid,
        ulong SurfaceOverrideHash,
        GeometryInstance3D.ShadowCastingSetting CastShadow,
        uint Layers,
        GeometryInstance3D.GIModeEnum GiMode,
        GeometryInstance3D.VisibilityRangeFadeModeEnum FadeMode,
        int VisBeginDm,
        int VisEndDm,
        int TransparencyPct);
}
