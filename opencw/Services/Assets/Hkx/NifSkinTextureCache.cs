namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.IO;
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

    internal static Texture2D? GetOrCreateSkinTintTexture(
        Fo4MaterialDef def,
        CubemapBake.BakedImage? cubeBake,
        float[]? tint,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        string resolvedNifPath,
        string outDirRes,
        string outDirAbs,
        string dataRoot)
    {
        var source = cubeBake != null ? $"{NormalizeTexturePath(cubeBake.SourceRelPath)}.{cubeBake.Kind}.{cubeBake.Key}"
            : string.IsNullOrWhiteSpace(def.AlbedoPath) ? null : NormalizeTexturePath(def.AlbedoPath!);
        if (source == null) return null;
        bool hair = def.ShaderType == MaterialResolver.ShaderTypeHairTint;
        bool hasFaceLayers = faceLayers is { Count: > 0 };
        var key = hasFaceLayers
            ? $"{source}.face5.{(tint != null ? SkinTintBake.Key(tint) : "base")}.{SkinTintBake.LayersKey(faceLayers!)}"
            : $"{source}.{(hair ? "hairtint3" : "skintint5")}.{SkinTintBake.Key(tint!)}";
        if (TryGet(key, out var cached)) return cached;

        var dds = cubeBake == null ? TextureService.ResolveDdsPath(resolvedNifPath, def.AlbedoPath!, dataRoot) : null;
        using var image = cubeBake != null
            ? Image.CreateFromData(cubeBake.Width, cubeBake.Height, cubeBake.HasMips,
                cubeBake.HasAlpha ? Image.Format.Rgba8 : Image.Format.Rgb8, cubeBake.Pixels)
            : dds == null ? null : DdsImage.LoadDecompressed(dds);
        if (image == null) return Set(key, null);
        List<Image>? tempMasks = null;
        Image baked;
        try
        {
            baked = hasFaceLayers
                ? SkinTintBake.ApplyFaceLayers(image, tint, faceLayers, maskPath =>
                {
                    var maskDds = TextureService.ResolveDdsPath(resolvedNifPath, maskPath, dataRoot);
                    if (maskDds == null) return null;
                    var loadedMask = DdsImage.LoadDecompressed(maskDds);
                    if (loadedMask != null) (tempMasks ??= new List<Image>()).Add(loadedMask);
                    return loadedMask;
                })
                : hair ? SkinTintBake.ApplyHairTint(image, tint!) : SkinTintBake.Apply(image, tint!, multiply: false);
        }
        finally
        {
            if (tempMasks != null)
            {
                for (int i = 0; i < tempMasks.Count; i++)
                    tempMasks[i].Dispose();
            }
        }
        using (baked)
            return SaveTexture(TextureBuild.Compress(baked, TextureRole.Albedo), key, outDirRes, outDirAbs, out _, out _);
    }

    internal static Texture2D? GetOrCreateBakedTexture(CubemapBake.BakedImage bake, string outDirRes, string outDirAbs)
    {
        var key = $"{NormalizeTexturePath(bake.SourceRelPath)}.{bake.Kind}.{bake.Key}";
        if (TryGet(key, out var cached)) return cached;
        var stexAbsPath = AssetCachePaths.TextureAbsPath(outDirAbs, key, ".stex");
        var texAbsPath = AssetCachePaths.TextureAbsPath(outDirAbs, key, ".res");
        if (stexAbsPath == null || texAbsPath == null) { GD.PrintErr($"texture path escapes the output folder: '{key}'"); return Set(key, null); }
        if (File.Exists(stexAbsPath) && new FileInfo(stexAbsPath).Length > 0
            && GD.Load<Texture2D>($"{outDirRes}/textures/{key}.stex") is { } existingStex)
            return Set(key, existingStex);
        if (File.Exists(texAbsPath) && new FileInfo(texAbsPath).Length > 0
            && GD.Load<Texture2D>($"{outDirRes}/textures/{key}.res") is { } existing)
            return Set(key, existing);

        using var image = Image.CreateFromData(bake.Width, bake.Height, bake.HasMips,
            bake.HasAlpha ? Image.Format.Rgba8 : Image.Format.Rgb8, bake.Pixels);
        return SaveTexture(TextureBuild.Compress(image, TextureRole.Albedo), key, outDirRes, outDirAbs, out _, out _);
    }

    internal static Texture2D? GetOrCreatePaletteTexture(
        Fo4MaterialDef def,
        string resolvedNifPath,
        string outDirRes,
        string outDirAbs,
        string dataRoot)
    {
        var key = PaletteDecoder.OutputRelNoExt(def);
        var (diffuseDds, paletteDds) = PaletteDecoder.ResolveSources(def, resolvedNifPath, dataRoot);
        var stamp = CacheDependencies.SourceStamp(diffuseDds, paletteDds);
        if (TryGet(key, out var cached) && TryGetStamp(key, out var cachedStamp) && cachedStamp == stamp) return cached;
        if (AssetCachePaths.TextureAbsPath(outDirAbs, key, ".res") is null) { GD.PrintErr($"texture path escapes the output folder: '{key}'"); return Set(key, null); }

        using var image = PaletteDecoder.Decode(def, resolvedNifPath, dataRoot);
        var saved = true;
        var tex = image == null ? null : SaveTexture(TextureBuild.Compress(image, TextureRole.Albedo), key, outDirRes, outDirAbs, out saved, out _);
        if (!saved) { RemoveTexture(key); RemoveStamp(key); return tex; }
        Set(key, tex);
        SetStamp(key, stamp);
        return tex;
    }

    internal static Texture2D SaveTexture(Texture2D tex, string key, string outDirRes, string outDirAbs, out bool saved, out string? savedAbsPath)
    {
        saved = false;
        savedAbsPath = null;
        if (StreamedTextureLoader.TrySaveStex(tex, key, outDirRes, outDirAbs, out _, out var stexAbsPath, out var streamed) && streamed != null)
        {
            saved = true;
            savedAbsPath = stexAbsPath;
            tex.Dispose();
            return Set(key, streamed);
        }

        var texResPath = $"{outDirRes}/textures/{key}.res";
        var texAbsPath = AssetCachePaths.TextureAbsPath(outDirAbs, key, ".res");
        if (texAbsPath == null) { GD.PrintErr($"texture path escapes the output folder: '{key}'"); return tex; }
        Directory.CreateDirectory(Path.GetDirectoryName(texAbsPath)!);

        var tempResPath = TempOutput.HiddenResTemp($"{outDirRes}/textures/{key}", ".tmp.res");
        var tempAbsPath = TempOutput.HiddenAbsTemp(Path.ChangeExtension(texAbsPath, null)!, ".tmp.res");
        var err = ProcessRunner.WhileNoProcessStarts(() => ResourceSaver.Save(tex, tempResPath, ResourceSaver.SaverFlags.Compress));
        string? failure = err == Error.Ok ? null : err.ToString();
        if (failure == null)
        {
            try { ProcessTemp.MoveWithRetry(tempAbsPath, texAbsPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failure = e.Message; }
        }
        if (failure != null)
        {
            try { File.Delete(tempAbsPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DebugLog.Warn("NifSkinTextureCache", $"Failed to delete temp file {tempAbsPath}: {ex.Message}");
            }
            GD.PrintErr($"NifSkinConverter: FAILED to save texture '{key}' over {texResPath}: {failure}. " +
                        "This import uses the new texture from memory; the next one tries the save again.");
            return tex;
        }
        saved = true;
        savedAbsPath = texAbsPath;
        tex.TakeOverPath(texResPath);
        return Set(key, tex);
    }
}
