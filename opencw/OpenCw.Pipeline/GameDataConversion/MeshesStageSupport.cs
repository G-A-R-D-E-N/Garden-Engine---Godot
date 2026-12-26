using System.Globalization;
using System.IO;
using OpenCommonwealth.Services.Coverage;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;
using OpenCommonwealth.Services.Materials.OpenPbr.Packing;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class BakedTexturePaths
{
    public string? AlbedoVpath { get; init; }
    public string? NormalVpath { get; init; }
    public string? GlowVpath { get; init; }
    public string? RoughVpath { get; init; }
    public string? SpecVpath { get; init; }
    public bool IsUniformRoughness { get; init; }
    public double UniformRoughness { get; init; } = 0.5;
    public bool IsUniformWeight { get; init; }
    public double UniformWeight { get; init; } = 0.5;
    public int SpecularPacking { get; init; }
}

public readonly record struct NifCollisionFields(
    int PickRule,
    int[] CollidesWithNothing,
    int NonCollidable,
    int PickOnlyBit);

public readonly record struct MeshesStampDecisionInput(
    bool IsListRun,
    bool IsPartial,
    int ExitCode,
    bool CleanupFailed);

public readonly record struct MeshesInvalidateInput(
    bool IsListRun,
    bool IsPartial,
    bool WroteAny,
    bool StampMatches,
    bool OptionsMatch);

public enum SwapOutcome
{
    Bake,
    MarkUnused,
    Skip,
}

public static class MeshesStageSupport
{
    public const string MeshesPackFileName = "Fallout4 - Meshes.gpak";
    public const string TexturesPackFileName = "Fallout4 - Textures.gpak";
    public const string MountPrefix = "user://garden/cache/";
    public const string MeshOptionsFile = ".convert_mesh_options";
    private const string ClusterTreesOption = ";cluster_trees=1";

    public static bool BatchLost(int sent, int returned, int succeeded, bool batchOk) =>
        returned < sent || (!batchOk && succeeded == sent);

    public static string MeshVirtualPath(string relPath) => MeshVirtualPath(relPath, null);

    public static string MeshVirtualPath(string relPath, string? swapKey)
    {
        string normalized = SkinDepsCoverage.OutputName(relPath, swapKey);
        if (!normalized.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase))
            normalized = "meshes/" + normalized;
        return normalized.ToLowerInvariant() + ".scn";
    }

    public static SortedSet<string> ModelsWithoutScene(IEnumerable<string> models, Func<string, bool> sceneExists)
    {
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string model in models)
        {
            string norm = model.Replace('\\', '/').TrimStart('/');
            if (!norm.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase)) norm = "meshes/" + norm;
            if (!sceneExists(MeshVirtualPath(norm))) missing.Add(norm);
        }
        return missing;
    }

    public static void WriteUnusedSwapMarker(string scenePath)
    {
        string marker = Path.ChangeExtension(scenePath, ".none");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllBytes(marker, []);
    }

    public static void RemoveUnusedSwapMarker(string scenePath)
    {
        string marker = Path.ChangeExtension(scenePath, ".none");
        if (File.Exists(marker)) File.Delete(marker);
    }

    public static bool AnyFailedToLoad(string nifPath, IEnumerable<string> unresolved) =>
        unresolved.Any(material => Ba2AssetResolver.IndexFailures.Count > 0 || Ba2AssetResolver.HasMaterial(nifPath, material));

    public static SwapOutcome SettleSwap(string scenePath, bool matched, bool unresolved, bool retainedScene)
    {
        if (matched || (retainedScene && !unresolved)) return SwapOutcome.Bake;
        if (unresolved) return SwapOutcome.Skip;
        WriteUnusedSwapMarker(scenePath);
        return SwapOutcome.MarkUnused;
    }

    public static HashSet<string> PackedMeshScenes(string outDir) =>
        GpakCacheDiscovery.PackFamily(outDir, MeshesPackFileName)
            .SelectMany(GpakArchiveInspector.ListEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static string? ContainedScenePath(string outDir, string virtualPath)
    {
        string scene = Path.Combine(outDir, virtualPath);
        return PathContainment.IsInside(Path.Combine(outDir, "meshes"), scene) ? scene : null;
    }

    public static string FormatMeshOptions(bool unwrap, bool meshLods, bool clusterTrees = false) =>
        $"unwrap={(unwrap ? "1" : "0")};mesh_lods={(meshLods ? "1" : "0")}{(clusterTrees ? ClusterTreesOption : "")}";

    public static string? ReadMeshStamp(string outDir)
    {
        if (string.IsNullOrWhiteSpace(outDir))
            return null;
        string path = Path.Combine(outDir, ConvertCacheProbe.MeshStampFile);
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static bool MeshOptionsMatch(string? recorded, bool wantUnwrap, bool wantMeshLods, bool wantClusterTrees = false) =>
        string.IsNullOrWhiteSpace(recorded)
            ? !wantUnwrap && !wantMeshLods && !wantClusterTrees
            : string.Equals(recorded.Trim(), FormatMeshOptions(wantUnwrap, wantMeshLods, wantClusterTrees), StringComparison.OrdinalIgnoreCase);

    public static bool ShouldInvalidateCacheMetadata(in MeshesInvalidateInput input) =>
        input.WroteAny && (input.IsPartial || (input.IsListRun && (!input.StampMatches || !input.OptionsMatch)));

    public static string? ReadMeshOptions(string outDir)
    {
        if (string.IsNullOrWhiteSpace(outDir))
            return null;
        string path = Path.Combine(outDir, MeshOptionsFile);
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static bool TryDeleteFile(string path, Action<string>? warn = null)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"could not remove '{path}': {ex.Message}");
            return false;
        }
    }

    public static bool InvalidateCacheMetadata(string outDir, string expectedOpts, Action<string>? warn = null)
    {
        bool ok = TryDeleteFile(Path.Combine(outDir, ConvertCacheProbe.MeshStampFile), warn);
        if (!string.Equals(ReadMeshOptions(outDir)?.Trim(), expectedOpts, StringComparison.OrdinalIgnoreCase))
            ok &= TryDeleteFile(Path.Combine(outDir, MeshOptionsFile), warn);
        return ok;
    }

    public static string NextChunkPath(string stagingDir, string baseFileName, ref int index)
    {
        int current = index++;
        return current == 0 ? Path.Combine(stagingDir, baseFileName) : Path.Combine(stagingDir, $"{Path.GetFileNameWithoutExtension(baseFileName)}_r{current:D4}.gpak");
    }

    public static void RecordChunks(List<string> target, string fallbackPath, string[] reported)
    {
        if (reported.Length > 0) target.AddRange(reported);
        else if (File.Exists(fallbackPath)) target.Add(fallbackPath);
    }

    public static bool MeshOptionsSatisfied(string? recorded, bool wantUnwrap, bool wantMeshLods, bool wantClusterTrees = false)
    {
        if (!wantUnwrap && !wantMeshLods && !wantClusterTrees)
            return true;
        if (string.IsNullOrWhiteSpace(recorded))
            return false;
        var tokens = recorded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (wantUnwrap && !tokens.Contains("unwrap=1", StringComparer.OrdinalIgnoreCase))
            return false;
        if (wantMeshLods && !tokens.Contains("mesh_lods=1", StringComparer.OrdinalIgnoreCase))
            return false;
        if (wantClusterTrees && !tokens.Contains(ClusterTreesOption[1..], StringComparer.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public static string ResolveVirtualPath(string flag, string virtualPath, string outputDirAbs)
    {
        if (!virtualPath.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
            return outputDirAbs;
        if (flag == "--out")
        {
            string leaf = virtualPath.TrimEnd('/');
            leaf = leaf[(leaf.LastIndexOf('/') + 1)..];
            return leaf is "cells" or "worldspaces" ? Path.Combine(outputDirAbs, leaf) : outputDirAbs;
        }
        string relative = virtualPath["user://".Length..].TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirAbs));
        if (string.Equals(Path.GetFileName(root), "cache", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(root) is { } gardenDir
            && string.Equals(Path.GetFileName(gardenDir), "garden", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(gardenDir) is { } userRoot)
            root = userRoot;
        return Path.Combine(root, relative);
    }

    public static string TextureVirtualPath(string relTexPath)
    {
        string normalized = relTexPath.Replace('\\', '/').Trim().TrimStart('/');
        int dot = normalized.LastIndexOf('.');
        int slash = normalized.LastIndexOf('/');
        if (dot > slash)
            normalized = normalized[..dot];
        if (!normalized.StartsWith("textures/", StringComparison.OrdinalIgnoreCase))
            normalized = "textures/" + normalized;
        return normalized.ToLowerInvariant() + ".stex";
    }

    public static string NormalizeListEntry(string rawLine)
    {
        string trimmed = rawLine.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            return "";
        return trimmed.Replace('/', '\\').TrimStart('\\');
    }

    public static bool ShouldWriteCompletionStamp(in MeshesStampDecisionInput input) =>
        !input.IsListRun && !input.IsPartial && input.ExitCode == 0 && !input.CleanupFailed;

    public static int StartChunkIndex(string outDir, string baseFileName)
    {
        var existing = GpakCacheDiscovery.PackFamily(outDir, baseFileName);
        if (existing.Count == 0)
            return 0;
        string next = GpakCacheDiscovery.NextPackName(baseFileName, existing);
        string stem = Path.GetFileNameWithoutExtension(baseFileName) + "_r";
        string nextStem = Path.GetFileNameWithoutExtension(next);
        if (nextStem.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(nextStem[stem.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            return parsed;
        return existing.Count;
    }

    public static bool PruneSupersededPacks(
        string outDir,
        string baseFileName,
        IReadOnlyCollection<string> keepPaths,
        Action<string>? warn = null)
    {
        if (keepPaths.Count == 0)
            return true;
        var existing = GpakCacheDiscovery.PackFamily(outDir, baseFileName);
        if (existing.Count == 0)
            return true;
        return GpakCacheDiscovery.DeleteAllBut(existing, keepPaths, warn);
    }

    public static NifCollisionFields ResolveCollisionFields(string relPath, ModelRecords records, HavokLayerSet layers) =>
        new(
            (int)records.PickRuleOf(relPath),
            layers.CollidesWithNothing.Select(l => (int)l).ToArray(),
            (int)layers.NonCollidable,
            (int)PhysicsLayers.Bit(PhysicsLayers.PickOnly));

    public static bool IsHiddenShape(PlainNifMaterial? material, Fo4MaterialDef? def) =>
        material == null
        || Fo4HiddenShapeRules.Classify(
            material.Kind == RadicleNifMesh.KindEffect,
            material.Kind == RadicleNifMesh.KindLighting,
            material.ShaderFlags1,
            def) != 0;

    public static bool IsGlassTexture(string? albedoPath) =>
        Path.GetFileName((albedoPath ?? "").Replace('\\', '/')).Contains("glass", StringComparison.OrdinalIgnoreCase);

    public static string? HexKey(Fo4MaterialDef def) =>
        def.Decal || def.AlphaMode != Fo4AlphaMode.Opaque || string.IsNullOrWhiteSpace(def.NormalPath)
            ? null
            : def.NormalPath + "|" + (def.AlbedoPath ?? "");

    private static readonly string[] HexBarredPaths =
    [
        "decal", "/actors/", "/armor/", "/clothes/", "/weapons/", "/character assets/",
        "/effects/", "/interface/", "/doors/", "/door/", "/elevator", "/gate", "/setdressing/",
    ];

    public static bool AllowHexTiling(Fo4MaterialDef def, GardenBakerHexLatticeResult? hex)
    {
        if (hex is not { Ok: true, Flat: false }) return false;
        if (def.IsEffect || def.Decal || def.ShaderType != 0 || def.GrayscaleToPalette || def.PaletteAtlas != null || def.AlphaMode != Fo4AlphaMode.Opaque)
            return false;
        if (string.IsNullOrWhiteSpace(def.NormalPath)) return false;
        if (IsHexBarred(def.MaterialPath) || IsHexBarred(def.AlbedoPath)) return false;
        bool hasLattice = hex.A > 0 && hex.D > 0 && hex.A * hex.D >= 2;
        bool hasGrid = hex.GridKind == 1 && (hex.GridU >= 2 || hex.GridV >= 2);
        return hasLattice || hasGrid;
    }

    private static bool IsHexBarred(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string normalized = path.Replace('\\', '/').ToLowerInvariant();
        foreach (var barred in HexBarredPaths)
            if (normalized.Contains(barred, StringComparison.Ordinal)) return true;
        return false;
    }

    public static Dictionary<string, object?> BuildMaterialSpec(
        Fo4MaterialDef def,
        BakedTexturePaths baked,
        GardenBakerHexLatticeResult? hex)
    {
        var opacity = ToOpacityMode(def.AlphaMode);
        bool hasHex = AllowHexTiling(def, hex);
        bool hasEmission = def.EmitEnabled || !string.IsNullOrWhiteSpace(baked.GlowVpath);
        string shaderPath = OpenPbrShaderVariant.Path(
            opacity,
            def.TwoSided,
            depthOffset: def.DepthBias ? 1f : 0f,
            macroRoughnessAngle: 0f,
            displacement: OpenPbrDisplacement.None,
            renderingDevice: true,
            emissionControl: hasEmission,
            layered: false,
            transmission: false,
            eye: false,
            hexTiling: hasHex);

        var shaderParams = BuildMaterialParams(def, baked, hasEmission);
        var textures = BuildTextureMap(baked, shaderParams);
        if (hasHex && hex is { } lattice)
            ApplyHexLattice(lattice, shaderParams);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "ShaderMaterial",
            ["shader_path"] = shaderPath,
            ["params"] = shaderParams,
            ["textures"] = textures,
        };
    }

    public static void ApplyHexLattice(GardenBakerHexLatticeResult lattice, Dictionary<string, object?> shaderParams)
    {
        shaderParams["hex_lattice"] = new float[] { lattice.A, lattice.B, lattice.D };
        shaderParams["hex_height_exact"] = lattice.HeightExact;
        shaderParams["hex_grid"] = new float[] { lattice.GridU, lattice.GridV, 0f, 0f };
        shaderParams["hex_grid_stagger"] = new float[] { 0f, 0f };
    }

    private static OpenPbrOpacityMode ToOpacityMode(Fo4AlphaMode mode) => mode switch
    {
        Fo4AlphaMode.Test => OpenPbrOpacityMode.AlphaClip,
        Fo4AlphaMode.Blend => OpenPbrOpacityMode.AlphaBlend,
        _ => OpenPbrOpacityMode.Opaque,
    };

    private static Dictionary<string, object?> BuildMaterialParams(
        Fo4MaterialDef def,
        BakedTexturePaths baked,
        bool hasEmission)
    {
        float specWeight = baked.IsUniformWeight ? (float)baked.UniformWeight : def.SpecularEnabled ? def.SpecularStrength : 0f;
        float emLum = def.EmitEnabled ? Math.Max(0f, def.EmissiveMultiple) : 1f;
        float[] emColor = def.EmissiveColor.Length >= 3 ? def.EmissiveColor : new float[] { 1f, 1f, 1f };
        var p = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["geometry_opacity"] = def.Alpha,
            ["use_vertex_color"] = def.UseVertexColor,
            ["use_vertex_alpha"] = def.UseVertexAlpha,
            ["uv_scale"] = def.UvScale.Length >= 2 ? def.UvScale : new float[] { 1f, 1f },
            ["uv_offset"] = def.UvOffset.Length >= 2 ? def.UvOffset : new float[] { 0f, 0f },
            ["normal_scale"] = 1f,
            ["normal_texture_green_down"] = true,
            ["vertex_occlusion_custom1"] = true,
            ["specular_packing"] = baked.SpecularPacking,
            ["specular_roughness"] = ResolveScalarRoughness(def, baked),
            ["specular_weight"] = specWeight,
        };
        if (!string.IsNullOrWhiteSpace(baked.RoughVpath))
        {
            p[OpenPbrTextureScale.UseRangesParameter] = true;
            p["base_color_texture_tint"] = new float[] { 1f, 1f, 1f };
            p["geometry_opacity_texture_range"] = new float[] { 0f, def.Alpha };
            p["specular_roughness_texture_range"] = new float[] { 1f - Math.Clamp(def.Smoothness, 0f, 1f), 1f };
            p["base_metalness_texture_range"] = new float[] { 0f, 1f };
            p["specular_weight_texture_range"] = new float[] { 0f, specWeight };
            p["specular_color_texture_tint"] = new float[] { 1f, 1f, 1f };
            p["specular_ior_texture_range"] = new float[] { 1f, 3f };
            if (hasEmission)
            {
                p["emission_color_texture_tint"] = emColor;
                p["emission_luminance_texture_range"] = new float[] { 0f, emLum };
            }
        }
        if (def.AlphaMode == Fo4AlphaMode.Test)
            p["alpha_scissor_threshold"] = def.AlphaThreshold;
        if (hasEmission)
        {
            p["emission_luminance"] = emLum;
            p["emission_color"] = emColor;
        }
        return p;
    }

    private static float ResolveScalarRoughness(Fo4MaterialDef def, BakedTexturePaths baked)
    {
        if (!string.IsNullOrWhiteSpace(baked.RoughVpath))
            return 1f;
        float gloss = baked.IsUniformRoughness ? Math.Clamp(1f - (float)baked.UniformRoughness, 0f, 1f) : 1f;
        return Fo4OpenPbrMath.Roughness(def.Smoothness, gloss);
    }

    private static Dictionary<string, string> BuildTextureMap(
        BakedTexturePaths baked,
        Dictionary<string, object?> shaderParams)
    {
        var textures = new Dictionary<string, string>(StringComparer.Ordinal);
        BindSlot(OpenPbrSlot.BaseColorOpacity, baked.AlbedoVpath, textures, shaderParams);
        BindSlot(OpenPbrSlot.Normal, baked.NormalVpath, textures, shaderParams);
        BindSlot(OpenPbrSlot.EmissionMask, baked.GlowVpath, textures, shaderParams);
        BindSlot(OpenPbrSlot.RoughnessMetalnessOcclusionSpecularWeight, baked.RoughVpath, textures, shaderParams);
        BindSlot(OpenPbrSlot.SpecularColorIor, baked.SpecVpath, textures, shaderParams);
        return textures;
    }

    private static void BindSlot(
        OpenPbrSlot slot,
        string? vpath,
        Dictionary<string, string> textures,
        Dictionary<string, object?> shaderParams)
    {
        var layout = OpenPbrTextureLayout.Get(slot);
        bool present = !string.IsNullOrWhiteSpace(vpath);
        shaderParams[layout.EnableParameter] = present;
        if (present)
            textures[layout.TextureParameter] = MountPrefix + vpath;
    }
}
