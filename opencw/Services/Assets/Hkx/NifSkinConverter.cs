namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

public static class NifSkinConverter
{
    public const string DismemberCapMeta = "dismember_cap";

    public static Fo4SpecularOptions SpecularOptions { get; set; } = Fo4SpecularOptions.Default;

    public sealed record FaceGenInfo(bool Female, string? Race, float[]? SkinTint);

    private static byte[] ReadNifBytes(string nifPath, string resolved) =>
        TextureService.FindNifData(nifPath)?.Read() ?? LooseAssetBytes.ReadFile(resolved);

    public static List<MeshInstance3D> ConvertNif(string nifPath, string outDirRes, string outDirAbs, bool withSkin, string dataRoot = "",
        float[]? skinTint = null, bool audit = false, float[]? hairTint = null, ActorFaceGenData? faceGen = null, string? meshEntry = null)
    {
        var meshInstances = new List<MeshInstance3D>();
        GameLoader.EnsureAssetRoots(dataRoot);

        var resolved = TextureService.ResolveNif(nifPath) ?? nifPath;
        if (TextureService.FindNifData(nifPath) is null && !File.Exists(resolved))
        {
            GD.PrintErr($"NifSkinConverter: NIF file not found: {resolved}");
            return meshInstances;
        }

        byte[]? nifBytes = null;
        PlainNifMesh plain;
        try { plain = RadicleNifMesh.ReadMesh(nifBytes ??= ReadNifBytes(nifPath, resolved), audit); }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException
            or OverflowException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"NifSkinConverter: Radicle could not read {resolved}: {e.Message}");
            return meshInstances;
        }
        if (RadicleNifMesh.AuditLine(resolved, plain.Audit, out _, out _) is { } auditLine)
        {
            GD.PrintErr($"NifSkinConverter: {auditLine}");
            DebugLog.Warn("NifAudit", auditLine);
        }
        if (plain.Parts.Length == 0)
        {
            GD.PrintErr($"NifSkinConverter: No shapes found in NIF: {resolved}");
            return meshInstances;
        }

        var shapes = new JArray();
        foreach (var part in plain.Parts)
            shapes.Add(MaterialResolver.ShapeFromPlain(part, part.Material >= 0 ? plain.Materials[part.Material] : null));
        RadicleHairTint.ApplyToShapes(nifBytes!, shapes);
        NifFaceGenSupport.ApplyHairRemap(shapes, faceGen?.HairRemap);

        var skeletonBones = plain.Parts.Where(part => part.Skin is not null).SelectMany(part => part.Skin!.BoneNames).ToArray();
        bool humanSkeleton = NifSkinBoneMapper.IsHumanSkeleton(skeletonBones);

        var pieces = new Dictionary<JObject, List<PalettePiece>>(ReferenceEqualityComparer.Instance);
        var surfaces = new List<(JObject Shape, ArrayMesh Mesh, int Surface, PalettePiece Piece, string ShapeName)>();
        var triBytes = faceGen?.MorphWeights is { Count: > 0 } ? NifFaceGenSupport.ResolveTriBytes(meshEntry ?? nifPath, faceGen) : null;
        var textureSet = faceGen?.TextureSetFor(meshEntry ?? nifPath);

        var segmentTables = withSkin ? NifSkinSegments.Read(nifBytes!, plain.Parts, resolved) : new Dictionary<int, BodySegmentTable>();
        for (int p = 0; p < plain.Parts.Length; p++)
        {
            var meshInstance = BuildPartMesh(plain.Parts[p], (JObject)shapes[p], resolved, dataRoot, withSkin, humanSkeleton, faceGen, triBytes, pieces, surfaces,
                segmentTables.GetValueOrDefault(plain.Parts[p].Block), textureSet);
            if (meshInstance != null) meshInstances.Add(meshInstance);
        }

        var cubeBakes = CubemapBake.TryBuild(shapes, resolved, pieces, "NifSkinConverter.CubemapBake:" + nifPath,
            adjustDef: textureSet == null ? null : textureSet.ApplyTo);
        try
        {
            foreach (var (shape, mesh, surface, piece, shapeName) in surfaces)
            {
                CubemapBake.ShapeBakes? bakes = null;
                cubeBakes?.ByShape.TryGetValue(shape, out bakes);
                var tint = NifFaceGenSupport.PieceSkinTint(piece.Def, skinTint, hairTint);
                var faceLayers = NifFaceGenSupport.PieceFaceTintLayers(piece.Def, faceGen);
                var material = NifSkinMaterialBuilder.BuildMaterial(
                    piece.Def, bakes, piece.Id, resolved, outDirRes, outDirAbs, dataRoot, tint, faceLayers,
                    SkinScatterBake.ShapeKey(resolved, shapeName), SpecularOptions,
                    (path, role) => GetOrCreateSharedTexture(path, resolved, outDirRes, outDirAbs, role, dataRoot));
                if (material != null) mesh.SurfaceSetMaterial(surface, material);
                if (material is ShaderMaterial shader) GiEmission.WriteForSurface(shader, mesh, surface, out _);
            }
        }
        finally
        {
            SkinScatterBake.EndNif(resolved);
        }
        foreach (var meshInstance in meshInstances)
            meshInstance.CastShadow = ShadowSides.For(meshInstance.Mesh);

        return meshInstances;
    }

    private static MeshInstance3D? BuildPartMesh(
        PlainNifPart part,
        JObject shape,
        string resolved,
        string dataRoot,
        bool withSkin,
        bool humanSkeleton,
        ActorFaceGenData? faceGen,
        byte[]? triBytes,
        Dictionary<JObject, List<PalettePiece>> pieces,
        List<(JObject Shape, ArrayMesh Mesh, int Surface, PalettePiece Piece, string ShapeName)> surfaces,
        BodySegmentTable? segments = null,
        HeadPartTextures? textureSet = null)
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

        var trisFlat = MeshWinding.NifToGodot(part.Indices);
        var (arrays, verts, uvs, vcolors, godotSkin) = BuildSurfaceArrays(part, positions, trisFlat, withSkin, humanSkeleton);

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
        foreach (var piece in shapePieces)
        {
            int surface = PaletteBake.AddSurface(arrMesh, arrays, trisFlat.Length, piece);
            if (surface < 0) continue;
            if (piece.Id.Length > 0) arrMesh.SurfaceSetName(surface, $"{shapeName}#{piece.Id}");
            if (NifSkinMaterialBuilder.ShouldCastSkinnedShadow(piece.Def)) castsShadow = true;
            surfaces.Add((shape, arrMesh, surface, piece, shapeName));
        }
        if (!castsShadow) arrMesh.SetMeta(ShadowCasting.MeshMetaKey, false);

        var meshInstance = new MeshInstance3D { Name = shapeName, Mesh = arrMesh };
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
            if (shapePieces is [{ Def.PaletteAtlas: null } whole] && whole.Tris.Length == part.Indices.Length)
                NifSkinSegments.Attach(meshInstance, segments);
            else
                GD.PushWarning($"NifSkinConverter: {resolved} shape '{part.Name}' was split or remapped; body segments not attached.");
        }
        return meshInstance;
    }

    private static (Godot.Collections.Array Arrays, Vector3[] Verts, Vector2[]? Uvs, Color[]? VColors, Skin? GodotSkin) BuildSurfaceArrays(
        PlainNifPart part, float[] positions, int[] trisFlat, bool withSkin, bool humanSkeleton)
    {
        int vertCount = positions.Length / 3;
        var verts = new Vector3[vertCount];
        for (int i = 0; i < vertCount; i++)
            verts[i] = new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]);

        Vector3[]? normals = null;
        if (part.Normals != null)
        {
            normals = new Vector3[vertCount];
            for (int i = 0; i < vertCount; i++)
                normals[i] = new Vector3(part.Normals[i * 3], part.Normals[i * 3 + 1], part.Normals[i * 3 + 2]);
        }

        Vector2[]? uvs = null;
        if (part.Uv0 != null)
        {
            uvs = new Vector2[vertCount];
            for (int i = 0; i < vertCount; i++)
                uvs[i] = new Vector2(part.Uv0[i * 2], part.Uv0[i * 2 + 1]);
        }

        Color[]? vcolors = null;
        if (part.Colors != null)
        {
            vcolors = new Color[vertCount];
            for (int i = 0; i < vertCount; i++)
                vcolors[i] = new Color(part.Colors[i * 4], part.Colors[i * 4 + 1], part.Colors[i * 4 + 2], part.Colors[i * 4 + 3]);
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        if (normals != null) arrays[(int)Mesh.ArrayType.Normal] = normals;
        if (BuildGodotTangents(normals, part.Tangents) is { } godotTangents)
            arrays[(int)Mesh.ArrayType.Tangent] = godotTangents;
        if (uvs != null) arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        if (vcolors != null) arrays[(int)Mesh.ArrayType.Color] = vcolors;
        arrays[(int)Mesh.ArrayType.Index] = trisFlat;

        Skin? godotSkin = null;
        if (withSkin && part.Skin is { } plainSkin)
        {
            arrays[(int)Mesh.ArrayType.Bones] = plainSkin.BoneIndices;
            arrays[(int)Mesh.ArrayType.Weights] = plainSkin.BoneWeights;
            godotSkin = NifSkinBoneMapper.BuildSkin(plainSkin, humanSkeleton);
        }
        return (arrays, verts, uvs, vcolors, godotSkin);
    }

    internal static float[]? BuildGodotTangents(Vector3[]? normals, float[]? rawTangents)
    {
        if (rawTangents == null) return null;
        if (normals == null || rawTangents.Length != normals.Length * 4) return rawTangents;
        var tangents = new float[rawTangents.Length];
        for (int i = 0; i < normals.Length; i++)
        {
            float tx = rawTangents[i * 4], ty = rawTangents[i * 4 + 1], tz = rawTangents[i * 4 + 2], w = rawTangents[i * 4 + 3];
            var n = normals[i];
            var t = new Vector3(tx, ty, tz);
            var b = new Vector3(w * (n.Y * tz - n.Z * ty), w * (n.Z * tx - n.X * tz), w * (n.X * ty - n.Y * tx));
            var (tg, sign) = Fo4TangentFrame.FromNif(n, t, b);
            tangents[i * 4] = (float)tg.X;
            tangents[i * 4 + 1] = (float)tg.Y;
            tangents[i * 4 + 2] = (float)tg.Z;
            tangents[i * 4 + 3] = sign;
        }
        return tangents;
    }

    internal static Texture2D? GetOrCreateSharedTexture(string relTexPath, string resolvedNifPath,
        string outDirRes, string outDirAbs, TextureRole role, string dataRoot)
    {
        var pathKey = NifSkinTextureCache.NormalizeTexturePath(relTexPath);
        var key = role == TextureRole.Unknown ? pathKey : $"{pathKey}.{role.ToString().ToLowerInvariant()}";
        var ddsPath = TextureService.ResolveDdsPath(resolvedNifPath, relTexPath, dataRoot);
        var stamp = CacheDependencies.SourceStamp(LinearMips.StampSources(ddsPath, role));
        if (NifSkinTextureCache.TryGet(key, out var cached) && NifSkinTextureCache.TryGetStamp(key, out var cachedStamp) && cachedStamp == stamp) return cached;

        var stexResPath = $"{outDirRes}/textures/{key}.stex";
        var stexAbsPath = AssetCachePaths.TextureAbsPath(outDirAbs, key, ".stex");
        var texResPath = $"{outDirRes}/textures/{key}.res";
        var texAbsPath = AssetCachePaths.TextureAbsPath(outDirAbs, key, ".res");
        if (stexAbsPath == null || texAbsPath == null) { GD.PrintErr($"texture path escapes the output folder: '{key}'"); NifSkinTextureCache.Set(key, null); return null; }
        if (File.Exists(stexAbsPath) && new FileInfo(stexAbsPath).Length > 0 && CacheDependencies.SourceMatches(stexAbsPath, LinearMips.StampSources(ddsPath, role)))
        {
            var existingStex = GD.Load<Texture2D>(stexResPath);
            if (existingStex != null && TextureSizeCap.Fits(existingStex.GetWidth(), existingStex.GetHeight()))
            {
                NifSkinTextureCache.SetStamp(key, stamp);
                return NifSkinTextureCache.Set(key, existingStex);
            }
            existingStex?.Dispose();
        }
        if (File.Exists(texAbsPath) && new FileInfo(texAbsPath).Length > 0 && CacheDependencies.SourceMatches(texAbsPath, LinearMips.StampSources(ddsPath, role)))
        {
            var existing = GD.Load<Texture2D>(texResPath);
            if (existing != null && TextureSizeCap.Fits(existing.GetWidth(), existing.GetHeight()))
            {
                NifSkinTextureCache.SetStamp(key, stamp);
                return NifSkinTextureCache.Set(key, existing);
            }
            existing?.Dispose();
        }

        var tex = TextureBuild.FromDds(ddsPath, key, role);
        if (tex == null && ddsPath != null
            && TextureService.GetTexturePngPath(resolvedNifPath, relTexPath, "", role) is { } pngPath && File.Exists(pngPath))
        {
            using var image = Image.LoadFromFile(pngPath);
            if (image != null) tex = TextureBuild.Compress(image, role);
        }
        if (tex == null) return null;

        CacheDependencies.DeleteSource(stexAbsPath);
        CacheDependencies.DeleteSource(texAbsPath);
        var result = NifSkinTextureCache.SaveTexture(tex, key, outDirRes, outDirAbs, out var saved, out var savedAbsPath);
        if (saved && savedAbsPath != null)
        {
            CacheDependencies.WriteSource(savedAbsPath, LinearMips.StampSources(ddsPath, role));
            NifSkinTextureCache.SetStamp(key, stamp);
        }
        else NifSkinTextureCache.RemoveTexture(key);
        return result;
    }

    internal static bool ShouldCastSkinnedShadow(Fo4MaterialDef def) => NifSkinMaterialBuilder.ShouldCastSkinnedShadow(def);
    internal static bool IsPreTintedFace(string? albedoPath) => NifFaceGenSupport.IsPreTintedFace(albedoPath);
    internal static float[]? PieceSkinTint(Fo4MaterialDef def, float[]? skinTint, float[]? hairTint = null) => NifFaceGenSupport.PieceSkinTint(def, skinTint, hairTint);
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
    internal static Texture2D SaveTexture(Texture2D tex, string key, string outDirRes, string outDirAbs) => NifSkinTextureCache.SaveTexture(tex, key, outDirRes, outDirAbs, out _, out _);
    internal static string NormalizeTexturePath(string relTexPath) => NifSkinTextureCache.NormalizeTexturePath(relTexPath);
    public static string CleanBoneName(string name) => NifSkinBoneMapper.CleanBoneName(name, true);
    public static string CleanBoneName(string name, bool humanSkeleton) => NifSkinBoneMapper.CleanBoneName(name, humanSkeleton);
}
