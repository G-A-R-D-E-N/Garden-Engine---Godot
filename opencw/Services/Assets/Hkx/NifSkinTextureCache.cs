namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr;

internal static class NifSkinTextureCache
{
    private static readonly BoundedResourceCache<string, Texture2D?> _textureCache =
        new(CellResourceCacheLimits.MaxNifSkinTextures, StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedResourceCache<string, string?> _sharedTextureStamp =
        new(CellResourceCacheLimits.MaxNifSkinTextureStamps, StringComparer.OrdinalIgnoreCase);
    private static readonly object TextureGate = new();
    private static int _textureSession = -1;

    private static void EnsureTextureSession()
    {
        var session = GameLoader.SessionId;
        if (session == _textureSession) return;
        _textureCache.Clear();
        _sharedTextureStamp.Clear();
        _textureSession = session;
    }

    internal static void Clear()
    {
        lock (TextureGate)
        {
            _textureCache.Clear();
            _sharedTextureStamp.Clear();
        }
    }

    internal static bool TryGet(string key, out Texture2D? value)
    {
        lock (TextureGate)
        {
            EnsureTextureSession();
            return _textureCache.TryGet(key, out value);
        }
    }

    internal static Texture2D? Set(string key, Texture2D? value)
    {
        lock (TextureGate)
        {
            EnsureTextureSession();
            return _textureCache.Set(key, value);
        }
    }

    internal static void RemoveTexture(string key)
    {
        lock (TextureGate)
        {
            EnsureTextureSession();
            _textureCache.Remove(key);
        }
    }

    internal static bool TryGetStamp(string key, out string? value)
    {
        lock (TextureGate)
        {
            EnsureTextureSession();
            return _sharedTextureStamp.TryGet(key, out value);
        }
    }

    internal static void SetStamp(string key, string? value)
    {
        lock (TextureGate)
        {
            EnsureTextureSession();
            _sharedTextureStamp.Set(key, value);
        }
    }

    internal static void RemoveStamp(string key)
    {
        lock (TextureGate)
        {
            EnsureTextureSession();
            _sharedTextureStamp.Remove(key);
        }
    }

    internal static string NormalizeTexturePath(string relTexPath)
    {
        var rel = relTexPath.Replace('/', '\\').TrimStart('\\');
        if (rel.StartsWith("textures\\", StringComparison.OrdinalIgnoreCase))
            rel = rel.Substring("textures\\".Length);
        return Path.ChangeExtension(rel, null).Replace('\\', '/').ToLowerInvariant();
    }

    private static string?[] ResolveSkinTintSources(
        string? dds,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        string resolvedNifPath,
        string dataRoot,
        out Dictionary<string, string?>? maskPaths)
    {
        maskPaths = null;
        var list = new List<string?>();
        if (dds != null) list.Add(dds);
        if (faceLayers is { Count: > 0 })
        {
            maskPaths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < faceLayers.Count; i++)
            {
                var maskRel = faceLayers[i].MaskTexture;
                if (faceLayers[i].Opacity <= 0f || string.IsNullOrWhiteSpace(maskRel)) continue;
                if (maskPaths.ContainsKey(maskRel)) continue;
                var resolved = TextureService.ResolveDdsPath(resolvedNifPath, maskRel, dataRoot);
                maskPaths[maskRel] = resolved;
                if (resolved != null) list.Add(resolved);
            }
        }
        return list.ToArray();
    }

    private static string? BuildSkinTintStamp(string?[] sourcePaths, CubemapBake.BakedImage? cubeBake)
    {
        var fileStamp = sourcePaths.Length > 0 ? CacheDependencies.SourceStamp(sourcePaths) : null;
        if (cubeBake == null) return fileStamp;
        var hash = Convert.ToHexString(SHA256.HashData(cubeBake.Pixels));
        var cubePart = $"cube:{cubeBake.Width}x{cubeBake.Height}:{(cubeBake.HasAlpha ? 1 : 0)}:{hash}";
        return fileStamp == null ? cubePart : $"{cubePart}\n{fileStamp}";
    }

    private static bool SkinTintStampMatches(
        string? recorded,
        string? expectedStamp,
        string?[] sourcePaths,
        CubemapBake.BakedImage? cubeBake)
    {
        if (recorded == null || expectedStamp == null) return false;
        if (cubeBake == null)
            return CacheDependencies.StampMatches(recorded, sourcePaths);
        return string.Equals(recorded, expectedStamp, StringComparison.Ordinal);
    }

    private static string? ResolveMaskPath(
        Dictionary<string, string?>? maskPaths,
        string maskPath,
        string resolvedNifPath,
        string dataRoot) =>
        maskPaths != null && maskPaths.TryGetValue(maskPath, out var cachedMask)
            ? cachedMask
            : TextureService.ResolveDdsPath(resolvedNifPath, maskPath, dataRoot);

    private static Image? BakeSkinTintImage(
        CubemapBake.BakedImage? cubeBake,
        string? dds,
        float[]? tint,
        bool hair,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        Func<string, string?> resolveMaskDds)
    {
        if (cubeBake == null && dds != null && DdsImage.FitsSizeCap(dds))
        {
            var nativeBaked = SkinTintBake.TryBakeFromDdsPaths(dds, tint, hair, faceLayers, resolveMaskDds);
            if (nativeBaked != null) return nativeBaked;
        }
        using var image = LoadSkinTintSourceImage(cubeBake, dds);
        return image == null ? null : BakeSkinTintCpu(image, tint, hair, faceLayers, resolveMaskDds);
    }

    private static Image? TryBakePaletteNative(Fo4MaterialDef def, string? diffuseDds, string? paletteDds)
    {
        if (EffectPalette.Applies(def) || def.PaletteAtlas != null || def.PaletteUvRows != null
            || diffuseDds == null || paletteDds == null
            || !DdsImage.FitsSizeCap(diffuseDds) || !DdsImage.FitsSizeCap(paletteDds)
            || !GardenCharBakerBridge.SupportsSkinTintBatchToGpak())
            return null;
        return GardenCharBakerBridge.TryBakeRgba8(new CharBakeBatchRequest
        {
            Mode = CharBakeMode.Palette,
            SourcePath = diffuseDds,
            PalettePath = paletteDds,
            PaletteRow = def.PaletteRow,
            ReturnRgba8 = true,
        });
    }
    private static string? BuildSkinTintKey(
        Fo4MaterialDef def,
        CubemapBake.BakedImage? cubeBake,
        float[]? tint,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        bool hair)
    {
        var source = cubeBake != null ? $"{NormalizeTexturePath(cubeBake.SourceRelPath)}.{cubeBake.Kind}.{cubeBake.Key}"
            : string.IsNullOrWhiteSpace(def.AlbedoPath) ? null : NormalizeTexturePath(def.AlbedoPath!);
        if (source == null) return null;
        if (faceLayers is { Count: > 0 })
            return $"{source}.face5.{(tint != null ? SkinTintBake.Key(tint) : "base")}.{SkinTintBake.LayersKey(faceLayers)}";
        return $"{source}.{(hair ? "hairtint3" : "skintint5")}.{SkinTintBake.Key(tint!)}";
    }

    private static Image? LoadSkinTintSourceImage(CubemapBake.BakedImage? cubeBake, string? dds)
    {
        if (cubeBake != null)
        {
            return Image.CreateFromData(cubeBake.Width, cubeBake.Height, cubeBake.HasMips,
                cubeBake.HasAlpha ? Image.Format.Rgba8 : Image.Format.Rgb8, cubeBake.Pixels);
        }
        return dds == null ? null : DdsImage.LoadDecompressed(dds);
    }

    private static Image BakeSkinTintCpu(
        Image image,
        float[]? tint,
        bool hair,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        Func<string, string?> resolveMaskDds)
    {
        if (faceLayers is not { Count: > 0 })
            return hair ? SkinTintBake.ApplyHairTint(image, tint!) : SkinTintBake.Apply(image, tint!, multiply: false);
        List<Image>? tempMasks = null;
        try
        {
            return SkinTintBake.ApplyFaceLayers(image, tint, faceLayers, maskPath =>
            {
                var maskDds = resolveMaskDds(maskPath);
                if (maskDds == null) return null;
                var loadedMask = DdsImage.LoadDecompressed(maskDds);
                if (loadedMask != null) (tempMasks ??= new List<Image>()).Add(loadedMask);
                return loadedMask;
            });
        }
        finally
        {
            if (tempMasks != null)
            {
                for (int i = 0; i < tempMasks.Count; i++)
                    tempMasks[i].Dispose();
            }
        }
    }

    internal static Texture2D? GetOrCreateSkinTintTexture(
        Fo4MaterialDef def,
        CubemapBake.BakedImage? cubeBake,
        float[]? tint,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        string resolvedNifPath,
        string outDirAbs,
        string dataRoot)
    {
        bool hair = def.ShaderType == MaterialResolver.ShaderTypeHairTint;
        var key = BuildSkinTintKey(def, cubeBake, tint, faceLayers, hair);
        if (key == null) return null;
        var dds = cubeBake == null ? TextureService.ResolveDdsPath(resolvedNifPath, def.AlbedoPath!, dataRoot) : null;
        if (cubeBake == null && dds == null) return Set(key, null);
        var sourcePaths = ResolveSkinTintSources(dds, faceLayers, resolvedNifPath, dataRoot, out var maskPaths);
        var stamp = BuildSkinTintStamp(sourcePaths, cubeBake);
        if (TryGet(key, out var cached) && TryGetStamp(key, out var cachedStamp) && cachedStamp == stamp) return cached;
        if (AssetCachePaths.TextureAbsPath(outDirAbs, key, ".stex") == null || NifSkinTexturePacks.Locate(outDirAbs, key) is not { } pack)
        {
            GD.PrintErr($"texture path escapes the output folder: '{key}'");
            return Set(key, null);
        }
        if (SkinTintStampMatches(NifSkinTexturePacks.ReadStamp(pack), stamp, sourcePaths, cubeBake)
            && NifSkinTexturePacks.Load(pack) is { } existing)
        {
            SetStamp(key, stamp);
            return Set(key, existing);
        }

        using var baked = BakeSkinTintImage(cubeBake, dds, tint, hair, faceLayers,
            maskPath => ResolveMaskPath(maskPaths, maskPath, resolvedNifPath, dataRoot));
        if (baked == null) return Set(key, null);
        using var packed = TextureBuild.CompressToImage(baked, TextureRole.Albedo);
        var tex = SaveImage(packed ?? baked, key, outDirAbs, stamp, out var saved);
        if (!saved) { RemoveTexture(key); RemoveStamp(key); return tex; }
        SetStamp(key, stamp);
        return tex;
    }

    internal static Texture2D? GetOrCreateBakedTexture(CubemapBake.BakedImage bake, string outDirAbs)
    {
        var key = $"{NormalizeTexturePath(bake.SourceRelPath)}.{bake.Kind}.{bake.Key}";
        if (TryGet(key, out var cached)) return cached;
        if (AssetCachePaths.TextureAbsPath(outDirAbs, key, ".stex") == null || NifSkinTexturePacks.Locate(outDirAbs, key) is not { } pack)
        {
            GD.PrintErr($"texture path escapes the output folder: '{key}'");
            return Set(key, null);
        }
        if (NifSkinTexturePacks.Load(pack) is { } existing)
            return Set(key, existing);

        using var image = Image.CreateFromData(bake.Width, bake.Height, bake.HasMips,
            bake.HasAlpha ? Image.Format.Rgba8 : Image.Format.Rgb8, bake.Pixels);
        using var packed = TextureBuild.CompressToImage(image, TextureRole.Albedo);
        return SaveImage(packed ?? image, key, outDirAbs, null, out _);
    }

    internal static Texture2D? GetOrCreatePaletteTexture(
        Fo4MaterialDef def,
        string resolvedNifPath,
        string outDirAbs,
        string dataRoot)
    {
        var key = PaletteDecoder.OutputRelNoExt(def);
        var (diffuseDds, paletteDds) = PaletteDecoder.ResolveSources(def, resolvedNifPath, dataRoot);
        var stamp = CacheDependencies.SourceStamp(diffuseDds, paletteDds);
        if (TryGet(key, out var cached) && TryGetStamp(key, out var cachedStamp) && cachedStamp == stamp) return cached;
        if (AssetCachePaths.TextureAbsPath(outDirAbs, key, ".res") is null || NifSkinTexturePacks.Locate(outDirAbs, key) is not { } pack)
        {
            GD.PrintErr($"texture path escapes the output folder: '{key}'");
            return Set(key, null);
        }
        if (CacheDependencies.StampMatches(NifSkinTexturePacks.ReadStamp(pack), diffuseDds, paletteDds)
            && NifSkinTexturePacks.Load(pack) is { } existing)
        {
            SetStamp(key, stamp);
            return Set(key, existing);
        }

        using var image = TryBakePaletteNative(def, diffuseDds, paletteDds) ?? PaletteDecoder.Decode(def, resolvedNifPath, dataRoot);
        var saved = true;
        Texture2D? tex = null;
        if (image != null)
        {
            using var packed = TextureBuild.CompressToImage(image, TextureRole.Albedo);
            tex = SaveImage(packed ?? image, key, outDirAbs, stamp, out saved);
        }
        if (!saved) { RemoveTexture(key); RemoveStamp(key); return tex; }
        Set(key, tex);
        SetStamp(key, stamp);
        return tex;
    }

    internal static Texture2D SaveImage(Image image, string key, string outDirAbs, string? sourceStamp, out bool saved)
    {
        saved = false;
        if (AssetCachePaths.TextureAbsPath(outDirAbs, key, ".stex") == null || NifSkinTexturePacks.Locate(outDirAbs, key) is not { } pack)
        {
            GD.PrintErr($"texture path escapes the output folder: '{key}'");
            return ImageTexture.CreateFromImage(image);
        }
        string? failure = NifSkinTexturePacks.SaveImage(pack, image, key, sourceStamp, out var loaded);
        if (failure != null || loaded == null)
        {
            GD.PrintErr($"NifSkinConverter: FAILED to save texture '{key}' into {pack.PackAbs}: {failure ?? "nothing loaded"}. " +
                        "This import uses the new texture from memory; the next one tries the save again.");
            return ImageTexture.CreateFromImage(image);
        }
        saved = true;
        return Set(key, loaded) ?? loaded;
    }

    internal static Texture2D SaveTexture(Texture2D tex, string key, string outDirAbs, string? sourceStamp, out bool saved)
    {
        saved = false;
        if (AssetCachePaths.TextureAbsPath(outDirAbs, key, ".stex") == null || NifSkinTexturePacks.Locate(outDirAbs, key) is not { } pack)
        {
            GD.PrintErr($"texture path escapes the output folder: '{key}'");
            return tex;
        }
        string? failure = NifSkinTexturePacks.Save(pack, tex, key, sourceStamp, out var loaded);
        if (failure != null || loaded == null)
        {
            GD.PrintErr($"NifSkinConverter: FAILED to save texture '{key}' into {pack.PackAbs}: {failure ?? "nothing loaded"}. " +
                        "This import uses the new texture from memory; the next one tries the save again.");
            return tex;
        }
        saved = true;
        tex.Dispose();
        return Set(key, loaded);
    }
}
