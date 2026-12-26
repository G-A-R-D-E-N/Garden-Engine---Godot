using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

namespace OpenCommonwealth;

public readonly record struct OpenPbrBaseDdsRequest(
    string Key,
    string VirtualPath,
    string StexResPath,
    string DdsPath,
    TextureRole Role);

public readonly record struct OpenPbrHexPair(
    string Key,
    string NormalPath,
    string? AlbedoPath,
    string ResolvedNifPath);

public readonly record struct OpenPbrShapeWorkData(
    Fo4MaterialDef Def,
    bool HasCube,
    byte[]? SpecTintPixels,
    int SpecTintWidth,
    int SpecTintHeight,
    float SpecTintScale,
    string SlotKey,
    string ResolvedNifPath);

public sealed class OpenPbrWindowRequestCollector
{
    public List<(string NormalRelPath, string NormalDdsPath)> Heights { get; } = [];
    public List<OpenPbrSlotRequestData> Slots { get; } = [];
    public List<(string SmoothSpecRelPath, string SmoothSpecDdsPath)> Haze { get; } = [];
    public List<OpenPbrHexPair> HexPairs { get; } = [];
    public HashSet<string> SeenHex { get; } = new(StringComparer.Ordinal);
    public List<OpenPbrBaseDdsRequest> BaseDds { get; } = [];
    public HashSet<string> SeenBaseDds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<(string Nif, string Rel), string?> ResolvedDds { get; } = new();

    public string? ResolveDdsCached(string resolvedNifPath, string relTexPath, Func<string, string, string?>? resolver = null)
    {
        var key = (resolvedNifPath, relTexPath);
        if (ResolvedDds.TryGetValue(key, out var cached)) return cached;
        var found = resolver != null
            ? resolver(resolvedNifPath, relTexPath)
            : Ba2AssetResolver.ResolveDdsPath(resolvedNifPath, relTexPath, "");
        ResolvedDds[key] = found;
        return found;
    }
}

public readonly record struct OpenPbrSlotRequestData(
    string SlotKey,
    string SmoothSpecRelPath,
    string SmoothSpecDdsPath,
    float Smoothness,
    byte[]? SpecTintRgb8,
    int SpecTintWidth,
    int SpecTintHeight,
    float SpecTintPeak);

public sealed class OpenPbrPrepackHooks
{
    public Func<string, string, string?> ResolveDds { get; init; } =
        static (nif, rel) => Ba2AssetResolver.ResolveDdsPath(nif, rel, "");
    public Func<string, string, TextureRole, string> SharedTextureKey { get; init; } =
        static (rel, dds, role) => $"{role}:{rel.Replace('\\', '/').ToLowerInvariant()}|{dds.ToLowerInvariant()}";
    public Func<string, bool> HasCachedTexture { get; init; } = static _ => false;
    public Func<string, string, bool> HasTextureOutputPath { get; init; } = static (_, _) => true;
    public Func<string, string> TextureVirtualPath { get; init; } =
        static key => $"textures/{key}";
    public Func<string, bool> HasExistingTextureEntry { get; init; } = static _ => false;
    public Func<string, bool> HasHexLattice { get; init; } = static _ => false;
    public Func<string, string?, bool> HasHazeRetroRule { get; init; } = static (_, _) => false;
    public bool CollectHeight { get; init; }
    public bool CollectHex { get; init; }
}

public static class OpenPbrPrepackerCore
{
    public static bool IsEditorMarkerName(string? name) =>
        name != null && name.Contains("EditorMarker", StringComparison.OrdinalIgnoreCase);

    public static bool IsEditorMarker(JObject shape) => IsEditorMarkerName((string?)shape["name"]);

    public static bool HasShapeGeometry(JObject shape, IReadOnlyDictionary<JObject, Services.Hkx.PlainNifPart>? parts) =>
        parts != null && parts.TryGetValue(shape, out var part)
            ? part.Positions.Length > 0 && part.Indices.Length > 0
            : shape["verts"] is JArray { Count: > 0 } && shape["tris"] is JArray { Count: > 0 };

    public static List<(JObject Shape, Fo4MaterialDef Def)> CollectCandidateShapes(
        JArray shapes,
        string resolvedNifPath,
        IReadOnlyDictionary<JObject, Services.Hkx.PlainNifPart>? parts = null,
        IReadOnlyList<Fo4MaterialDef?>? resolvedDefs = null)
    {
        var candidates = new List<(JObject Shape, Fo4MaterialDef Def)>(shapes.Count);
        for (int i = 0; i < shapes.Count; i++)
        {
            if (shapes[i] is not JObject shape || IsEditorMarker(shape) || !HasShapeGeometry(shape, parts)) continue;
            Fo4MaterialDef def;
            try { def = resolvedDefs?[i] ?? MaterialResolver.Resolve(shape, resolvedNifPath); }
            catch (Exception ex) { DebugLog.Exception("OpenPbrPrepack:resolve", ex); continue; }
            if (def.IsEffect || string.IsNullOrWhiteSpace(def.AlbedoPath)) continue;
            candidates.Add((shape, def));
        }
        return candidates;
    }

    public static List<Fo4MaterialDef> CollectCandidateDefs(
        JArray shapes,
        string resolvedNifPath,
        IReadOnlyDictionary<JObject, Services.Hkx.PlainNifPart>? parts = null,
        IReadOnlyList<Fo4MaterialDef?>? resolvedDefs = null)
    {
        var candidates = CollectCandidateShapes(shapes, resolvedNifPath, parts, resolvedDefs);
        var defs = new List<Fo4MaterialDef>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
            defs.Add(candidates[i].Def);
        return defs;
    }

    public static void CollectRequestsForShape(
        in OpenPbrShapeWorkData item,
        OpenPbrWindowRequestCollector collector,
        (string OutDirRes, string OutDirAbs) outDirs,
        OpenPbrPrepackHooks hooks)
    {
        CollectBaseDdsForShape(item, collector, outDirs, hooks);
        var def = item.Def;
        if (hooks.CollectHeight && !string.IsNullOrWhiteSpace(def.NormalPath))
        {
            var normalDds = collector.ResolveDdsCached(item.ResolvedNifPath, def.NormalPath!, hooks.ResolveDds);
            if (normalDds != null) collector.Heights.Add((def.NormalPath!, normalDds));
        }
        if (hooks.CollectHex && !def.Decal && def.AlphaMode == Fo4AlphaMode.Opaque && !string.IsNullOrWhiteSpace(def.NormalPath))
        {
            var hexKey = def.NormalPath + "|" + def.AlbedoPath;
            if (!hooks.HasHexLattice(hexKey) && collector.SeenHex.Add(hexKey))
                collector.HexPairs.Add(new OpenPbrHexPair(hexKey, def.NormalPath!, def.AlbedoPath, item.ResolvedNifPath));
        }
        CollectSmoothSpecRequest(item, collector, hooks);
    }

    public static void CollectBaseDdsForShape(
        in OpenPbrShapeWorkData item,
        OpenPbrWindowRequestCollector collector,
        (string OutDirRes, string OutDirAbs) outDirs,
        OpenPbrPrepackHooks hooks)
    {
        var def = item.Def;
        bool bakedPalette = def.GrayscaleToPalette && !string.IsNullOrWhiteSpace(def.PalettePath) || EffectPaletteCore.Applies(def);
        if (!bakedPalette && !string.IsNullOrWhiteSpace(def.AlbedoPath))
            TryAddBaseDds((def.AlbedoPath!, item.ResolvedNifPath, TextureRole.Albedo), collector, outDirs, hooks);
        if (!string.IsNullOrWhiteSpace(def.NormalPath))
            TryAddBaseDds((def.NormalPath!, item.ResolvedNifPath, TextureRole.Normal), collector, outDirs, hooks);
        if (!string.IsNullOrWhiteSpace(def.GlowPath))
            TryAddBaseDds((def.GlowPath!, item.ResolvedNifPath, TextureRole.Glow), collector, outDirs, hooks);
    }

    private static void TryAddBaseDds(
        (string RelTexPath, string ResolvedNifPath, TextureRole Role) tex,
        OpenPbrWindowRequestCollector collector,
        (string OutDirRes, string OutDirAbs) outDirs,
        OpenPbrPrepackHooks hooks)
    {
        var ddsPath = collector.ResolveDdsCached(tex.ResolvedNifPath, tex.RelTexPath, hooks.ResolveDds);
        if (ddsPath == null) return;
        var key = hooks.SharedTextureKey(tex.RelTexPath, ddsPath, tex.Role);
        if (hooks.HasCachedTexture(key) || !collector.SeenBaseDds.Add(key)) return;
        if (!hooks.HasTextureOutputPath(outDirs.OutDirAbs, key)) return;
        var virtualPath = hooks.TextureVirtualPath(key);
        if (hooks.HasExistingTextureEntry(virtualPath)) return;
        var stexResPath = $"{outDirs.OutDirRes.TrimEnd('/')}/{virtualPath}";
        collector.BaseDds.Add(new OpenPbrBaseDdsRequest(key, virtualPath, stexResPath, ddsPath, tex.Role));
    }

    private static void CollectSmoothSpecRequest(
        in OpenPbrShapeWorkData item,
        OpenPbrWindowRequestCollector collector,
        OpenPbrPrepackHooks hooks)
    {
        var def = item.Def;
        if (string.IsNullOrWhiteSpace(def.SmoothSpecPath)) return;
        var ssDds = collector.ResolveDdsCached(item.ResolvedNifPath, def.SmoothSpecPath!, hooks.ResolveDds);
        if (ssDds == null) return;
        if (hooks.HasHazeRetroRule(def.MaterialPath ?? "", def.AlbedoPath))
            collector.Haze.Add((def.SmoothSpecPath!, ssDds));
        collector.Slots.Add(new OpenPbrSlotRequestData(
            item.SlotKey,
            def.SmoothSpecPath!,
            ssDds,
            1f,
            item.SpecTintPixels,
            item.SpecTintWidth,
            item.SpecTintHeight,
            item.SpecTintScale));
    }
}
