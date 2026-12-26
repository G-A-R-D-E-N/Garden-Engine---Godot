namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using Godot;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

internal static class NifSkinMaterialBuilder
{
    internal static bool ShouldCastSkinnedShadow(Fo4MaterialDef def) =>
        !def.IsEffect
        && def.AlphaMode != Fo4AlphaMode.Blend
        && ShadowCasting.Shadowless(def) == ShadowlessReason.None
        && !OverlayDraw.EyeShape(def.ShapeName, "EyesWet")
        && !OverlayDraw.EyeShape(def.ShapeName, "EyesAO")
        && !OverlayDraw.EyeShape(def.ShapeName, "EyeLashes");

    internal static Fo4MaterialDef? LitMaterial(JObject shape, string nifPath, Func<Fo4MaterialDef> resolve)
    {
        if (shape["lighting"] is not JObject) return null;
        try { return resolve(); }
        catch (Exception ex)
        {
            DebugLog.Exception("HideShape:" + nifPath, ex);
            return null;
        }
    }

    internal static bool TakesBlendedEffectDraw(Fo4MaterialDef def)
    {
        if (!def.IsEffect || Fo4Glass.Is(def) || OverlayDraw.EyeShape(def.ShapeName, "EyesWet")) return false;
        def.ZWrite = false;
        return true;
    }

    internal static Material? BuildMaterial(
        Fo4MaterialDef def,
        CubemapBake.ShapeBakes? bakes,
        string pieceId,
        string resolvedNifPath,
        string outDirRes,
        string outDirAbs,
        string dataRoot,
        float[]? skinTint,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        string? shapeKey,
        Fo4SpecularOptions specularOptions,
        Func<string, TextureRole, Texture2D?> sharedTextureLoader)
    {
        var factory = new GodotMaterialFactory((path, role) => role == TextureRole.PaletteBaked
            ? NifSkinTextureCache.GetOrCreatePaletteTexture(def, resolvedNifPath, outDirAbs, dataRoot)
            : sharedTextureLoader(path, role));

        if (!TakesBlendedEffectDraw(def))
            return BuildOpenPbrMaterial(def, factory, bakes, pieceId, resolvedNifPath, outDirRes, outDirAbs, dataRoot, skinTint, faceLayers, shapeKey, specularOptions, sharedTextureLoader);
        return factory.Build(def);
    }

    private static Material? BuildOpenPbrMaterial(
        Fo4MaterialDef def,
        GodotMaterialFactory factory,
        CubemapBake.ShapeBakes? bakes,
        string pieceId,
        string resolvedNifPath,
        string outDirRes,
        string outDirAbs,
        string dataRoot,
        float[]? skinTint,
        IReadOnlyList<FaceTintLayer>? faceLayers,
        string? shapeKey,
        Fo4SpecularOptions specularOptions,
        Func<string, TextureRole, Texture2D?> sharedTextureLoader)
    {
        var glass = Fo4OpenPbrSlots.TransmittingGlass(def, () => factory.ResolveLitAlbedo(def).Texture, outDirRes, outDirAbs)?.ForNif(TextureService.SourceName(resolvedNifPath));
        if (glass == null && def.IsEffect && !OverlayDraw.EyeShape(def.ShapeName, "EyesWet")) return factory.Build(def);
        var cubeBake = glass != null ? null : bakes?.DiffuseFor(pieceId);
        var tinted = skinTint == null && faceLayers == null ? null
            : NifSkinTextureCache.GetOrCreateSkinTintTexture(def, cubeBake, skinTint, faceLayers, resolvedNifPath, outDirAbs, dataRoot);
        var cubeDiffuse = tinted == null && cubeBake != null ? NifSkinTextureCache.GetOrCreateBakedTexture(cubeBake, outDirAbs) : null;
        var (albedo, paletteDerived) = tinted != null ? (tinted, false) : factory.ResolveLitAlbedo(def, cubeDiffuse);
        var (normal, wrinkleNormal, glow, glowTint, glowTinted) = ResolveNormalAndGlow(def, outDirRes, outDirAbs, sharedTextureLoader);
        var (slots, hazeRetro, ssDds, fromCube, cubeScale) = ResolvePbrSlots(def, bakes, resolvedNifPath, outDirRes, outDirAbs, dataRoot, specularOptions);

        var surface = Fo4OpenPbrSurface.Map(def, new Fo4OpenPbrBoundTextures(albedo, paletteDerived, normal, glow,
            slots?.Rmos, slots?.SpecularColorIor, cubeScale, ssDds != null, fromCube, glowTinted ? glowTint : null, glass, slots?.Packing ?? default, cubeBake != null || glass != null,
            hazeRetro, WrinkleNormal: wrinkleNormal), specularOptions,
            out _, out _);
        if (!SkinScatterBake.Apply(surface, def, skinTint, cubeBake != null, resolvedNifPath, outDirRes, outDirAbs, dataRoot, faceLayers, shapeKey))
            SkinSubsurfaceDefaults.TryBind(surface, def, out _);
        var material = OpenPbrMaterialFactory.Build(surface);
        if (material != null) Fo4OpenPbrSurface.Tag(material, def, surface, glass);
        if (material != null && NifFaceGenSupport.IsPaletteHeadHair(def)) material.SetShaderParameter("hair_card_sheen", true);
        return material;
    }

    private static (Texture2D? Normal, Texture2D? WrinkleNormal, Texture2D? Glow, Fo4GlowTint? GlowTint, bool GlowTinted) ResolveNormalAndGlow(
        Fo4MaterialDef def,
        string outDirRes,
        string outDirAbs,
        Func<string, TextureRole, Texture2D?> sharedTextureLoader)
    {
        var normal = string.IsNullOrWhiteSpace(def.NormalPath) ? null
            : sharedTextureLoader(def.NormalPath!, TextureRole.Normal);
        var wrinkleNormal = string.IsNullOrWhiteSpace(def.WrinklesPath) ? null
            : sharedTextureLoader(def.WrinklesPath!, TextureRole.Normal);
        var glowTex = string.IsNullOrWhiteSpace(def.GlowPath) ? null
            : sharedTextureLoader(def.GlowPath!, TextureRole.Glow);
        var glowTint = Fo4OpenPbrMath.GlowTint(def);
        bool glowTinted = false;
        var glow = glowTex == null ? null
            : Fo4OpenPbrSlots.EmissionMaskFor(def.GlowPath!, glowTex, glowTint, outDirRes, outDirAbs, out glowTinted);
        return (normal, wrinkleNormal, glow, glowTint, glowTinted);
    }

    private static (Fo4OpenPbrSlotTextures? Slots, Texture2D? HazeRetro, string? SsDds, bool FromCube, float CubeScale) ResolvePbrSlots(
        Fo4MaterialDef def,
        CubemapBake.ShapeBakes? bakes,
        string resolvedNifPath,
        string outDirRes,
        string outDirAbs,
        string dataRoot,
        Fo4SpecularOptions specularOptions)
    {
        var ssDds = string.IsNullOrWhiteSpace(def.SmoothSpecPath) ? null
            : TextureService.ResolveDdsPath(resolvedNifPath, def.SmoothSpecPath!, dataRoot);
        var cube = bakes is { HasCube: true } ? bakes : null;
        var slots = ssDds == null ? null : OpenPbrSlotsFor(def, ssDds, cube, outDirRes, outDirAbs);
        var hazeRetro = ssDds != null && SpecularHazeRetroRuleTable.HasRule(def.MaterialPath, def.AlbedoPath)
            ? Fo4OpenPbrSlots.HazeRetroFor(def.SmoothSpecPath!, ssDds, outDirRes, outDirAbs) : null;
        bool fromCube = slots is { Tinted: true };
        float cubeScale = fromCube ? Fo4OpenPbrMath.CubeScale(cube!.SpecularScale, specularOptions.CubeScale, out _, cube.OwnPeak) : 1f;
        return (slots, hazeRetro, ssDds, fromCube, cubeScale);
    }

    private static Fo4OpenPbrSlotTextures? OpenPbrSlotsFor(Fo4MaterialDef def, string ssDds, CubemapBake.ShapeBakes? cube,
        string outDirRes, string outDirAbs)
    {
        var tint = cube?.Specular;
        string tintSig = tint == null
            ? ""
            : $"{tint.Key}|{tint.Width}x{tint.Height}|{BitConverter.SingleToInt32Bits(cube!.SpecularScale):x8}";
        string sourceKey = Fo4OpenPbrSlots.BuildSourceSlotKey(
            def.SmoothSpecPath!,
            CacheDependencies.Fingerprint(ssDds),
            def.Smoothness,
            tintSig,
            outDirRes);
        if (Fo4OpenPbrSlots.TryGetCachedSourceSlotPaths(sourceKey, out var cachedPaths))
        {
            if (cachedPaths == null) return null;
            var cachedSlots = Fo4OpenPbrSlots.Load(cachedPaths);
            if (cachedSlots != null) return cachedSlots;
        }

        Fo4OpenPbrSlotPaths? Pack(bool repack)
        {
            using var smoothSpec = DdsImage.LoadDecompressed(ssDds);
            if (smoothSpec != null)
                return Fo4OpenPbrSlots.GetOrCreate(def.SmoothSpecPath!, smoothSpec, def.Smoothness, tint?.Pixels,
                    tint?.Width ?? 0, tint?.Height ?? 0, tint == null ? 1f : cube!.SpecularScale, outDirRes, outDirAbs, repack,
                    cacheFailure: true);
            GD.PrintErr($"NifSkinConverter: could not decode {ssDds}; '{def.SmoothSpecPath}' left untextured");
            return null;
        }

        var paths = Pack(repack: false);
        var slots = Fo4OpenPbrSlots.Load(paths);
        if (slots != null || paths == null)
        {
            Fo4OpenPbrSlots.RecordSourceSlotPaths(sourceKey, paths);
            return slots;
        }
        paths = Pack(repack: true);
        slots = Fo4OpenPbrSlots.Load(paths);
        if (slots == null) Fo4OpenPbrSlots.CountLoadFailure();
        else Fo4OpenPbrSlots.RecordSourceSlotPaths(sourceKey, paths);
        return slots;
    }
}
