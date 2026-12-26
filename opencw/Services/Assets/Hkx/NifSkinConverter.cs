namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;
using RigFaceRules = OpenCommonwealth.Services.GameDataConversion.RigFaceRules;

public static class NifSkinConverter
{
    public const string DismemberCapMeta = "dismember_cap";
    public const string HeadHairLayerMeta = RigFaceRules.HeadHairLayerMeta;
    public const string HeadHairStrip = RigFaceRules.HeadHairStrip;
    public const string HeadHairCard = RigFaceRules.HeadHairCard;
    private const string PathTracingSetting = "rendering/global_illumination/path_tracing/enabled";

    public static Fo4SpecularOptions SpecularOptions { get; set; } = Fo4SpecularOptions.Default;

    private readonly record struct CachedPlainNif(byte[] Bytes, PlainNifMesh Plain);

    private static readonly BoundedResourceCache<string, CachedPlainNif> _plainNifCache =
        new(128, StringComparer.OrdinalIgnoreCase);
    private static readonly object _plainNifGate = new();
    private static int _plainNifSession = -1;

    private static readonly object _giAlbedoGate = new();
    private static int _giAlbedoSession = -1;
    private static Materials.OpenPbr.GiAlbedo.ToneCache _sharedGiToneCache = new();

    public sealed record FaceGenInfo(bool Female, string? Race, float[]? SkinTint);

    internal static void ClearFastPathCaches()
    {
        lock (_plainNifGate) _plainNifCache.Clear();
        lock (_giAlbedoGate) _sharedGiToneCache = new Materials.OpenPbr.GiAlbedo.ToneCache();
    }

    public static string BuildPlainNifCacheKey(string nifPath, string resolved, bool audit, string? looseFingerprint) =>
        $"{nifPath}|{resolved}|{(audit ? 'a' : 'n')}|{looseFingerprint ?? ""}";

    private static void ApplySharedGiAlbedo(List<MeshInstance3D> meshInstances)
    {
        if (GiEmission.DeferReads || meshInstances.Count == 0) return;
        Materials.OpenPbr.GiAlbedo.ToneCache tones;
        lock (_giAlbedoGate)
        {
            int session = GameLoader.SessionId;
            if (session != _giAlbedoSession)
            {
                _sharedGiToneCache = new Materials.OpenPbr.GiAlbedo.ToneCache();
                _giAlbedoSession = session;
            }
            tones = _sharedGiToneCache;
        }
        var gi = new Materials.OpenPbr.GiAlbedo(toneCache: tones);
        foreach (var meshInstance in meshInstances) gi.CollectTree(meshInstance);
        gi.ApplyTones();
    }

    private static byte[] ReadNifBytes(string nifPath, string resolved) =>
        TextureService.FindNifData(nifPath)?.Read() ?? LooseAssetBytes.ReadFile(resolved);

    public static List<MeshInstance3D> ConvertNif(string nifPath, string outDirRes, string outDirAbs, bool withSkin, string dataRoot = "",
        float[]? skinTint = null, bool audit = false, float[]? hairTint = null, ActorFaceGenData? faceGen = null, string? meshEntry = null)
    {
        var meshInstances = new List<MeshInstance3D>();
        GameLoader.EnsureAssetRoots(dataRoot);

        var resolved = TextureService.ResolveNif(nifPath) ?? nifPath;
        if (!TryReadPlainNif(nifPath, resolved, audit, out var nifBytes, out var plain))
            return meshInstances;

        var shapes = BuildShapeArray(plain, nifBytes, faceGen);
        var skeletonBones = plain.Parts.Where(part => part.Skin is not null).SelectMany(part => part.Skin!.BoneNames).ToArray();
        bool humanSkeleton = NifSkinBoneMapper.IsHumanSkeleton(skeletonBones);

        var pieces = new Dictionary<JObject, List<PalettePiece>>(ReferenceEqualityComparer.Instance);
        var surfaces = new List<(JObject Shape, ArrayMesh Mesh, int Surface, PalettePiece Piece, string ShapeName)>();
        var (triBytes, textureSet) = ResolveFaceGenInputs(nifPath, meshEntry, faceGen);
        var segmentTables = withSkin ? NifSkinSegments.Read(nifBytes, plain.Parts, resolved) : new Dictionary<int, BodySegmentTable>();

        var faceGenKey = meshEntry ?? nifPath;
        var prepared = new PreparedPart?[plain.Parts.Length];
        var preparedPositions = new List<float[]?>(plain.Parts.Length);
        for (int p = 0; p < plain.Parts.Length; p++)
        {
            prepared[p] = PreparePart(plain.Parts[p], (JObject)shapes[p], resolved, faceGen, faceGenKey, triBytes);
            preparedPositions.Add(prepared[p]?.Positions);
        }
        var skinArrays = NifSkinArraysBridge.Build(plain.Parts, preparedPositions);
        for (int p = 0; p < plain.Parts.Length; p++)
        {
            if (prepared[p] is not { } part || skinArrays[p] is not { } arrays) continue;
            meshInstances.Add(BuildPartMesh(plain.Parts[p], (JObject)shapes[p], part, arrays, resolved, dataRoot, withSkin, humanSkeleton, pieces, surfaces,
                segmentTables.GetValueOrDefault(plain.Parts[p].Block), textureSet));
        }

        var cubeBakes = CubemapBake.TryBuild(shapes, resolved, pieces, "NifSkinConverter.CubemapBake:" + nifPath,
            adjustDef: textureSet == null ? null : textureSet.ApplyTo);
        try
        {
            foreach (var (shape, mesh, surface, piece, shapeName) in surfaces)
            {
                CubemapBake.ShapeBakes? bakes = null;
                cubeBakes?.ByShape.TryGetValue(shape, out bakes);
                var tint = NifFaceGenSupport.PieceSkinTint(piece.Def, skinTint, hairTint, faceGen?.FacialHairTint);
                var faceLayers = NifFaceGenSupport.PieceFaceTintLayers(piece.Def, faceGen);
                var material = NifSkinMaterialBuilder.BuildMaterial(
                    piece.Def, bakes, piece.Id, resolved, outDirRes, outDirAbs, dataRoot, tint, faceLayers,
                    SkinScatterBake.ShapeKey(resolved, shapeName), SpecularOptions,
                    (path, role) => GetOrCreateSharedTexture(path, resolved, outDirAbs, role, dataRoot));
                ApplyMaterialToSurface(mesh, surface, material);
            }
        }
        finally
        {
            SkinScatterBake.EndNif(resolved);
        }
        foreach (var meshInstance in meshInstances)
            meshInstance.CastShadow = ShadowSides.For(meshInstance.Mesh);
        ApplySharedGiAlbedo(meshInstances);

        return meshInstances;
    }

    private static bool TryReadPlainNif(string nifPath, string resolved, bool audit, out byte[] nifBytes, out PlainNifMesh plain)
    {
        nifBytes = Array.Empty<byte>();
        plain = default!;
        string? looseFp = File.Exists(resolved) ? CacheDependencies.Fingerprint(resolved) : null;
        string cacheKey = BuildPlainNifCacheKey(nifPath, resolved, audit, looseFp);
        if (TryGetCachedPlainNif(cacheKey, out var cached))
        {
            nifBytes = cached.Bytes;
            plain = cached.Plain;
            return plain.Parts.Length > 0;
        }
        if (TextureService.FindNifData(nifPath) is null && looseFp == null)
        {
            GD.PrintErr($"NifSkinConverter: NIF file not found: {resolved}");
            return false;
        }
        try
        {
            nifBytes = ReadNifBytes(nifPath, resolved);
            plain = RadicleNifMesh.ReadMesh(nifBytes, audit);
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException
            or OverflowException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"NifSkinConverter: Radicle could not read {resolved}: {e.Message}");
            return false;
        }
        if (RadicleNifMesh.AuditLine(resolved, plain.Audit, out _, out _) is { } auditLine)
        {
            GD.PrintErr($"NifSkinConverter: {auditLine}");
            DebugLog.Warn("NifAudit", auditLine);
        }
        if (plain.Parts.Length == 0)
        {
            GD.PrintErr($"NifSkinConverter: No shapes found in NIF: {resolved}");
            return false;
        }
        StoreCachedPlainNif(cacheKey, new CachedPlainNif(nifBytes, plain));
        return true;
    }

    private static bool TryGetCachedPlainNif(string cacheKey, out CachedPlainNif cached)
    {
        lock (_plainNifGate)
        {
            int session = GameLoader.SessionId;
            if (session != _plainNifSession)
            {
                _plainNifCache.Clear();
                _plainNifSession = session;
            }
            return _plainNifCache.TryGet(cacheKey, out cached);
        }
    }

    private static void StoreCachedPlainNif(string cacheKey, CachedPlainNif entry)
    {
        lock (_plainNifGate)
        {
            int session = GameLoader.SessionId;
            if (session != _plainNifSession)
            {
                _plainNifCache.Clear();
                _plainNifSession = session;
            }
            _plainNifCache.Set(cacheKey, entry);
        }
    }

    private static JArray BuildShapeArray(PlainNifMesh plain, byte[] nifBytes, ActorFaceGenData? faceGen)
    {
        var shapes = new JArray();
        foreach (var part in plain.Parts)
            shapes.Add(MaterialResolver.ShapeFromPlain(part, part.Material >= 0 ? plain.Materials[part.Material] : null));
        RadicleHairTint.ApplyToShapes(nifBytes, shapes);
        NifFaceGenSupport.ApplyHairRemap(shapes, faceGen?.HairRemap);
        return shapes;
    }

    private static (byte[]? TriBytes, HeadPartTextures? TextureSet) ResolveFaceGenInputs(
        string nifPath, string? meshEntry, ActorFaceGenData? faceGen)
    {
        var key = meshEntry ?? nifPath;
        var triBytes = faceGen?.MorphWeights is { Count: > 0 } ? NifFaceGenSupport.ResolveTriBytes(key, faceGen) : null;
        return (triBytes, faceGen?.TextureSetFor(key));
    }

    internal static void ApplyDeferredGi(Node3D root)
    {
        var meshes = new List<MeshInstance3D>();
        foreach (var mi in root.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>())
        {
            if (mi.Mesh is not ArrayMesh am) continue;
            for (int s = 0; s < am.GetSurfaceCount(); s++)
            {
                if (am.SurfaceGetMaterial(s) is ShaderMaterial shader)
                {
                    GiEmission.WriteMaterial(shader);
                    GiEmission.WriteForSurface(shader, am, s, out _);
                }
            }
            meshes.Add(mi);
        }
        ApplySharedGiAlbedo(meshes);
    }

    private static void ApplyMaterialToSurface(ArrayMesh mesh, int surface, Material? material)
    {
        if (material != null) mesh.SurfaceSetMaterial(surface, material);
        if (!GiEmission.DeferReads && material is ShaderMaterial shader) GiEmission.WriteForSurface(shader, mesh, surface, out _);
    }

    private readonly record struct PreparedPart(string ShapeName, Fo4MaterialDef? Lit, float[] Positions);

    private static PreparedPart? PreparePart(
        PlainNifPart part,
        JObject shape,
        string resolved,
        ActorFaceGenData? faceGen,
        string faceGenKey,
        byte[]? triBytes)
    {
        var shapeName = part.Name.Length == 0 ? "Shape" : part.Name;
        if (shapeName.Contains("EditorMarker", StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrEmpty(part.Warning)) GD.PrintErr($"NifSkinConverter: {resolved} shape '{part.Name}': {part.Warning}");
        var lit = NifSkinMaterialBuilder.LitMaterial(shape, resolved, () => MaterialResolver.Resolve(shape, resolved));
        if (lit != null && HiddenShapes.DrawsNothing(lit)) return null;
        if (part.Positions.Length == 0 || part.Indices.Length == 0) return null;

        var positions = part.Positions;
        if (triBytes != null && faceGen?.MorphWeights is { Count: > 0 } morphWeights
            && NifFaceGenSupport.TryApplyTriMorphs(triBytes, morphWeights, positions) is { } morphed)
            positions = morphed;
        if (faceGen?.FaceBoneMorphs is { Count: > 0 }
            && FaceBoneMorphApplier.TryApply(faceGenKey, faceGen, part.Positions, positions) is { } boneMorphed)
            positions = boneMorphed;
        return new PreparedPart(shapeName, lit, positions);
    }

    private static MeshInstance3D BuildPartMesh(
        PlainNifPart part,
        JObject shape,
        PreparedPart prepared,
        NifSkinArrays native,
        string resolved,
        string dataRoot,
        bool withSkin,
        bool humanSkeleton,
        Dictionary<JObject, List<PalettePiece>> pieces,
        List<(JObject Shape, ArrayMesh Mesh, int Surface, PalettePiece Piece, string ShapeName)> surfaces,
        BodySegmentTable? segments = null,
        HeadPartTextures? textureSet = null)
    {
        var (shapeName, lit, _) = prepared;
        var trisFlat = native.Tris;
        var (arrays, verts, uvs, vcolors, godotSkin) = BuildSurfaceArrays(part, native, withSkin, humanSkeleton);

        var arrMesh = new ArrayMesh();
        var def = lit ?? MaterialResolver.Resolve(shape, resolved);
        textureSet?.ApplyTo(def);
        SkinScatterBake.BeginShape(resolved, shapeName, def, verts, uvs, trisFlat);
        var diffuseSize = def.PaletteRedVaries || EffectPalette.Applies(def)
            ? PaletteDecoder.DiffuseSize(def, resolved, dataRoot) : null;
        var shapePieces = PaletteBake.Split(def, trisFlat, vcolors?.Select(c => c.R).ToArray(), part.Uv0, verts, diffuseSize,
            vcolors?.Select(c => c.A).ToArray());
        pieces[shape] = shapePieces;
        bool castsShadow = false;
        bool fastWholeSegments = segments is not null
            && shapePieces is [{ Def.PaletteAtlas: null } wholePiece]
            && wholePiece.Tris.Length == part.Indices.Length;
        var remappedSurfaceTables = segments is not null && !fastWholeSegments
            ? new List<(int Surface, BodySegmentTable Table)>(shapePieces.Count)
            : null;
        bool anyRemapFailed = false;
        foreach (var piece in shapePieces)
        {
            int[]? overrideTris = null;
            BodySegmentTable? pieceSegments = null;
            if (remappedSurfaceTables is not null && segments is not null)
            {
                if (BodySegmentTable.RemapPiece(segments, trisFlat, piece.Tris, piece.Def.PaletteAtlas?.Tris) is { } remapped)
                {
                    pieceSegments = remapped.Table;
                    overrideTris = remapped.OrderedRemappedTris ?? remapped.OrderedTris;
                }
                else
                {
                    anyRemapFailed = true;
                }
            }
            int surface = PaletteBake.AddSurface(arrMesh, arrays, trisFlat.Length, piece, overrideTris);
            if (surface < 0) continue;
            if (pieceSegments is not null && remappedSurfaceTables is not null)
                remappedSurfaceTables.Add((surface, pieceSegments));
            if (piece.Id.Length > 0) arrMesh.SurfaceSetName(surface, $"{shapeName}#{piece.Id}");
            if (NifSkinMaterialBuilder.ShouldCastSkinnedShadow(piece.Def)) castsShadow = true;
            surfaces.Add((shape, arrMesh, surface, piece, shapeName));
        }
        if (!castsShadow) arrMesh.SetMeta(ShadowCasting.MeshMetaKey, false);

        var meshInstance = new MeshInstance3D { Name = shapeName, Mesh = arrMesh };
        if (HeadHairLayer(def) is { } hairLayer) meshInstance.SetMeta(HeadHairLayerMeta, hairLayer);
        if (godotSkin != null)
        {
            meshInstance.Skin = godotSkin;
            meshInstance.Skeleton = new NodePath("Skeleton3D");
        }
        if (part.DismemberCap)
        {
            meshInstance.Visible = false;
            meshInstance.SetMeta(DismemberCapMeta, true);
        }
        if (segments is not null)
        {
            if (fastWholeSegments)
            {
                NifSkinSegments.Attach(meshInstance, segments);
            }
            else if (remappedSurfaceTables is { Count: > 0 } && !anyRemapFailed)
            {
                if (arrMesh.GetSurfaceCount() == 1 && remappedSurfaceTables.Count == 1)
                    NifSkinSegments.Attach(meshInstance, remappedSurfaceTables[0].Table);
                else
                {
                    int surfaceCount = arrMesh.GetSurfaceCount();
                    foreach (var (surfaceIndex, table) in remappedSurfaceTables)
                        NifSkinSegments.AttachSurface(meshInstance, surfaceCount, surfaceIndex, table);
                }
            }
            else
            {
                RecordSplitSegmentSkip();
                if (!SuppressSplitSegmentWarnings)
                    GD.PushWarning($"NifSkinConverter: {resolved} shape '{part.Name}' was split or remapped; body segments not attached.");
            }
        }
        return meshInstance;
    }

    private static int _splitSegmentSkipCount;
    private static volatile bool _suppressSplitSegmentWarnings;

    public static bool SuppressSplitSegmentWarnings
    {
        get => _suppressSplitSegmentWarnings;
        set => _suppressSplitSegmentWarnings = value;
    }

    public static int SplitSegmentSkipCount => System.Threading.Volatile.Read(ref _splitSegmentSkipCount);

    public static void RecordSplitSegmentSkip() => System.Threading.Interlocked.Increment(ref _splitSegmentSkipCount);

    public static int ResetSplitSegmentSkipCount() => System.Threading.Interlocked.Exchange(ref _splitSegmentSkipCount, 0);

    public static string? HeadHairLayer(Fo4MaterialDef def) => RigFaceRules.HeadHairLayer(def);

    public static bool RigHidesHairStrips(IEnumerable<string> visibleHairLayers) =>
        visibleHairLayers.Contains(HeadHairCard, StringComparer.Ordinal);

    public static int HideHairStripsUnderPathTracing(Node rig)
    {
        if (!LightingQuality.Settings.HairBlendedStripsHiddenUnderPathTracing) return 0;
        using (var pathTracing = ProjectSettings.GetSetting(PathTracingSetting, false))
            if (!pathTracing.AsBool()) return 0;
        var layered = new List<(MeshInstance3D Mesh, string Layer)>();
        foreach (var mesh in rig.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>())
        {
            if (!mesh.Visible || !mesh.HasMeta(HeadHairLayerMeta)) continue;
            using var layer = mesh.GetMeta(HeadHairLayerMeta);
            layered.Add((mesh, layer.AsString()));
        }
        if (!RigHidesHairStrips(layered.Select(l => l.Layer))) return 0;
        var strips = layered.Where(l => l.Layer == HeadHairStrip).Select(l => l.Mesh).ToList();
        foreach (var strip in strips) strip.Visible = false;
        if (strips.Count > 0)
            GD.Print($"HAIR_PT_STRIPS_HIDDEN rig={rig.Name} count={strips.Count} shapes={string.Join(",", strips.Select(s => s.Name.ToString()))}");
        return strips.Count;
    }

    private static (Godot.Collections.Array Arrays, Vector3[] Verts, Vector2[]? Uvs, Color[]? VColors, Skin? GodotSkin) BuildSurfaceArrays(
        PlainNifPart part, NifSkinArrays native, bool withSkin, bool humanSkeleton)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = native.Vertices;
        if (native.Normals != null) arrays[(int)Mesh.ArrayType.Normal] = native.Normals;
        if (native.Tangents != null) arrays[(int)Mesh.ArrayType.Tangent] = native.Tangents;
        if (native.Uvs != null) arrays[(int)Mesh.ArrayType.TexUV] = native.Uvs;
        if (native.Colors != null) arrays[(int)Mesh.ArrayType.Color] = native.Colors;
        arrays[(int)Mesh.ArrayType.Index] = native.Tris;

        Skin? godotSkin = null;
        if (withSkin && part.Skin is { } plainSkin)
        {
            arrays[(int)Mesh.ArrayType.Bones] = plainSkin.BoneIndices;
            arrays[(int)Mesh.ArrayType.Weights] = plainSkin.BoneWeights;
            godotSkin = NifSkinBoneMapper.BuildSkin(plainSkin, humanSkeleton);
        }
        return (arrays, native.Vertices, native.Uvs, native.Colors, godotSkin);
    }

    internal static Texture2D? GetOrCreateSharedTexture(string relTexPath, string resolvedNifPath,
        string outDirAbs, TextureRole role, string dataRoot)
    {
        var pathKey = NifSkinTextureCache.NormalizeTexturePath(relTexPath);
        var key = role == TextureRole.Unknown ? pathKey : $"{pathKey}.{role.ToString().ToLowerInvariant()}";
        var ddsPath = TextureService.ResolveDdsPath(resolvedNifPath, relTexPath, dataRoot);
        var sources = LinearMips.StampSources(ddsPath, role);
        var stamp = CacheDependencies.SourceStamp(sources);
        if (NifSkinTextureCache.TryGet(key, out var cached) && NifSkinTextureCache.TryGetStamp(key, out var cachedStamp) && cachedStamp == stamp) return cached;

        if (AssetCachePaths.TextureAbsPath(outDirAbs, key, ".stex") == null || NifSkinTexturePacks.Locate(outDirAbs, key) is not { } pack)
        {
            GD.PrintErr($"texture path escapes the output folder: '{key}'");
            NifSkinTextureCache.Set(key, null);
            return null;
        }
        if (CacheDependencies.StampMatches(NifSkinTexturePacks.ReadStamp(pack), sources) && NifSkinTexturePacks.Load(pack) is { } existing)
        {
            if (TextureSizeCap.Fits(existing.GetWidth(), existing.GetHeight()))
            {
                NifSkinTextureCache.SetStamp(key, stamp);
                return NifSkinTextureCache.Set(key, existing);
            }
            existing.Dispose();
        }

        using var blocks = TextureBuild.LoadBlocks(ddsPath, key, LinearMips.IsSrgb(role));
        Image? imgToSave = blocks;
        Image? pngLoaded = null;
        Image? pngCompressed = null;
        try
        {
            if (imgToSave == null && ddsPath != null
                && TextureService.GetTexturePngPath(resolvedNifPath, relTexPath, "", role) is { } pngPath && File.Exists(pngPath))
            {
                pngLoaded = Image.LoadFromFile(pngPath);
                if (pngLoaded != null)
                {
                    pngCompressed = TextureBuild.CompressToImage(pngLoaded, role);
                    imgToSave = pngCompressed ?? pngLoaded;
                }
            }
            if (imgToSave == null) return null;

            var result = NifSkinTextureCache.SaveImage(imgToSave, key, outDirAbs, stamp, out var saved);
            if (saved) NifSkinTextureCache.SetStamp(key, stamp);
            else NifSkinTextureCache.RemoveTexture(key);
            return result;
        }
        finally
        {
            pngCompressed?.Dispose();
            pngLoaded?.Dispose();
        }
    }

    internal static bool ShouldCastSkinnedShadow(Fo4MaterialDef def) => NifSkinMaterialBuilder.ShouldCastSkinnedShadow(def);
    internal static bool IsPreTintedFace(string? albedoPath) => NifFaceGenSupport.IsPreTintedFace(albedoPath);
    internal static float[]? PieceSkinTint(Fo4MaterialDef def, float[]? skinTint, float[]? hairTint = null, float[]? facialHairTint = null) =>
        NifFaceGenSupport.PieceSkinTint(def, skinTint, hairTint, facialHairTint);
    internal static bool IsPaletteHeadHair(Fo4MaterialDef def) => NifFaceGenSupport.IsPaletteHeadHair(def);
    internal static bool IsHeadHairName(string? name) => NifFaceGenSupport.IsHeadHairName(name);
    internal static void ApplyHairRemap(JArray shapes, float? hairRemap) => NifFaceGenSupport.ApplyHairRemap(shapes, hairRemap);
    internal static float[]? ApplySkinTintAlpha(float[]? tint, float? materialAlpha) => NifFaceGenSupport.ApplySkinTintAlpha(tint, materialAlpha);
    internal static IReadOnlyList<FaceTintLayer>? PieceFaceTintLayers(Fo4MaterialDef def, ActorFaceGenData? faceGen) => NifFaceGenSupport.PieceFaceTintLayers(def, faceGen);
    public static IReadOnlyList<Radicle.Interop.TriMorphWeight> ExtractTriMorphWeights(Radicle.Interop.NpcFaceGen faceGen) => NifFaceGenSupport.ExtractTriMorphWeights(faceGen);
    public static float[]? TryApplyTriMorphs(ReadOnlySpan<byte> triBytes, IReadOnlyList<Radicle.Interop.TriMorphWeight> weights, int expectedPositionFloats) => NifFaceGenSupport.TryApplyTriMorphs(triBytes, weights, expectedPositionFloats);
    public static float[]? TryApplyTriMorphs(ReadOnlySpan<byte> triBytes, IReadOnlyList<Radicle.Interop.TriMorphWeight> weights, float[] baseNifPositions) => NifFaceGenSupport.TryApplyTriMorphs(triBytes, weights, baseNifPositions);
    public static float[]? ApplyTriDeltas(float[] baseNifPositions, float[] baseTriPositions, float[] morphedTriPositions) => NifFaceGenSupport.ApplyTriDeltas(baseNifPositions, baseTriPositions, morphedTriPositions);
    internal static Fo4MaterialDef? LitMaterial(JObject shape, string nifPath, Func<Fo4MaterialDef> resolve) => NifSkinMaterialBuilder.LitMaterial(shape, nifPath, resolve);
    public static FaceGenInfo ReadFaceGen(string faceGenNif) { var r = NifFaceGenSupport.ReadFaceGen(faceGenNif); return new FaceGenInfo(r.Female, r.Race, r.SkinTint); }
    internal static bool IsHumanSkeleton(IEnumerable<string> boneNames) => NifSkinBoneMapper.IsHumanSkeleton(boneNames);
    internal static bool TakesBlendedEffectDraw(Fo4MaterialDef def) => NifSkinMaterialBuilder.TakesBlendedEffectDraw(def);
    internal static Texture2D SaveTexture(Texture2D tex, string key, string outDirAbs) => NifSkinTextureCache.SaveTexture(tex, key, outDirAbs, null, out _);
    internal static string NormalizeTexturePath(string relTexPath) => NifSkinTextureCache.NormalizeTexturePath(relTexPath);
    public static string CleanBoneName(string name) => NifSkinBoneMapper.CleanBoneName(name, true);
    public static string CleanBoneName(string name, bool humanSkeleton) => NifSkinBoneMapper.CleanBoneName(name, humanSkeleton);
}
