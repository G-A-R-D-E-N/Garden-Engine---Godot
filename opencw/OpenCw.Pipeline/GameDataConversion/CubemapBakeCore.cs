using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Materials.OpenPbr;

namespace OpenCommonwealth.Services.Materials;

public static class CubemapBakeCore
{
    private sealed class Member
    {
        public required JObject Shape { get; init; }
        public required Fo4MaterialDef Def { get; init; }
        public required SpecularTintCompositor.Part Part { get; init; }
        public IReadOnlyList<PalettePiece>? Pieces { get; init; }
        public string? DiffuseDds { get; init; }
        public string? DiffuseKey { get; init; }
        public bool HasCube { get; init; }
    }

    private readonly struct BuildContext
    {
        public string ResolvedNifPath { get; }
        public IReadOnlyDictionary<JObject, List<PalettePiece>>? Pieces { get; }
        public IReadOnlyDictionary<JObject, Hkx.PlainNifPart>? Parts { get; }
        public Action<Fo4MaterialDef>? AdjustDef { get; }
        public IReadOnlyList<Fo4MaterialDef?>? ResolvedDefs { get; }
        public CubemapBakeHooks Hooks { get; }

        public BuildContext(in CubemapBakeRequest req, CubemapBakeHooks hooks)
        {
            ResolvedNifPath = req.ResolvedNifPath;
            Pieces = req.Pieces;
            Parts = req.Parts;
            AdjustDef = req.AdjustDef;
            Hooks = hooks;
            ResolvedDefs = req.AdjustDef == null && req.ResolvedDefs != null && req.ResolvedDefs.Count == req.Shapes.Count
                ? req.ResolvedDefs : null;
        }
    }

    private readonly record struct GroupSpec(string SsDds, string SsRel, List<Member> Members, bool BakeDiffuses);

    private readonly record struct GroupFinish(
        List<Member> Members,
        List<string> Diffuses,
        (int W, int H) Size,
        string SsRel,
        string ResolvedNifPath,
        double Peak,
        bool BakeDiffuses);

    public static CubemapBakePlan? Build(in CubemapBakeRequest request, CubemapBakeHooks hooks, CubemapBakeRunCache cache)
    {
        var groups = new Dictionary<string, (string Rel, List<Member> Members)>(StringComparer.OrdinalIgnoreCase);
        var ctx = new BuildContext(request, hooks);
        for (int i = 0; i < request.Shapes.Count; i++)
        {
            if (!TryBuildMember(request.Shapes[i], i, ctx, out var ssDds, out var member)) continue;
            if (!groups.TryGetValue(ssDds, out var g)) groups[ssDds] = g = (member.Def.SmoothSpecPath!, new List<Member>());
            g.Members.Add(member);
        }
        CubemapBakePlan? plan = null;
        foreach (var (ssDds, (ssRel, members)) in groups)
        {
            if (!HasAnyCubeMember(members)) continue;
            BakeGroup(new GroupSpec(ssDds, ssRel, members, request.BakeDiffuses), ctx, cache, ref plan);
        }
        return plan;
    }

    public static bool TryComputeUniformTint(IReadOnlyList<double[]> tints, out float[]? normalizedTint, out float peak)
        => CubemapBakeMath.TryComputeUniformTint(tints, out normalizedTint, out peak);

    public static string? LayerKey(Fo4MaterialDef def, string? diffuseDds, bool split, int shapeIndex) =>
        diffuseDds == null ? null : split ? $"pieces|{shapeIndex}|{diffuseDds}" : IsPalette(def) ? "palette|" + PaletteDecoderCore.OutputRelNoExt(def) : diffuseDds;

    public static void FillLayer(float[] s, int pixelCount, double[] weight, double[] destination)
        => CubemapBakeMath.FillLayer(s, pixelCount, weight, destination);

    public static void ExtractSmoothnessChannel(byte[] ssRgba, int pixelCount, float[] destination)
        => CubemapBakeMath.ExtractSmoothnessChannel(ssRgba, pixelCount, destination);

    public static bool AddLayerChain(byte[] rgba, byte[] outBytes, (int Width, int Height) size, Func<int, int, int, double> delta)
        => CubemapBakeMath.AddLayerChain(rgba, outBytes, size, delta);

    public static bool AddAtlasLayer(in CubemapAtlasLayerInput request)
        => CubemapBakeMath.AddAtlasLayer(request);

    public static Func<int, int, int, double> Bilinear(double[] layer, (int Width, int Height) src, (int Width, int Height) dst)
        => CubemapBakeMath.Bilinear(layer, src, dst);

    public static double[]? AddLayer(in CubemapLayerInput input)
        => CubemapBakeMath.AddLayer(input);

    public static string DiffuseHash(byte[] bytes, string stampTag)
        => CubemapBakeMath.DiffuseHash(bytes, stampTag);

    private static bool IsPalette(Fo4MaterialDef def) => def.GrayscaleToPalette && !string.IsNullOrWhiteSpace(def.PalettePath);

    private static bool HasAnyCubeMember(List<Member> members)
    {
        for (int i = 0; i < members.Count; i++) if (members[i].HasCube) return true;
        return false;
    }

    private static bool TryBuildMember(JToken token, int index, in BuildContext ctx, out string ssDds, out Member member)
    {
        ssDds = "";
        member = default!;
        if (token is not JObject shape) return false;
        if (((string?)shape["name"])?.Contains("EditorMarker", StringComparison.OrdinalIgnoreCase) == true) return false;
        if ((bool?)shape["effectShader"] ?? false) return false;
        if (!TryExtractShapeGeometry(shape, ctx.Parts, out var uvs, out var tris)) return false;
        var def = ResolveShapeDef(shape, index, ctx);
        if (string.IsNullOrWhiteSpace(def.SmoothSpecPath)) return false;
        var resolvedSs = ctx.Hooks.ResolveDds(ctx.ResolvedNifPath, def.SmoothSpecPath!);
        if (resolvedSs == null || !TryResolveShapeTint(def, ctx, out var tint, out var diffuseWeight, out bool hasCube)) return false;
        var diffuseDds = string.IsNullOrWhiteSpace(def.AlbedoPath) ? null : ctx.Hooks.ResolveDds(ctx.ResolvedNifPath, def.AlbedoPath!);
        var split = ctx.Pieces?.GetValueOrDefault(shape) is { } p && p.Exists(x => x.Id.Length > 0) ? p : null;
        ssDds = resolvedSs;
        member = new Member
        {
            Shape = shape,
            Def = def,
            Pieces = split,
            DiffuseDds = diffuseDds,
            HasCube = hasCube,
            DiffuseKey = LayerKey(def, diffuseDds, split != null, index),
            Part = new SpecularTintCompositor.Part
            {
                Uvs = uvs!, Tris = tris!, UvScale = def.UvScale, UvOffset = def.UvOffset,
                Clamp = def.ClampUV, Tint = tint, DiffuseWeight = diffuseWeight,
            },
        };
        return true;
    }

    private static Fo4MaterialDef ResolveShapeDef(JObject shape, int index, in BuildContext ctx)
    {
        var cachedDef = ctx.ResolvedDefs != null && index < ctx.ResolvedDefs.Count ? ctx.ResolvedDefs[index] : null;
        var def = (cachedDef != null && string.Equals(cachedDef.ShapeName, (string?)shape["name"], StringComparison.Ordinal) ? cachedDef : null)
                  ?? MaterialResolver.Resolve(shape, ctx.ResolvedNifPath);
        ctx.AdjustDef?.Invoke(def);
        return def;
    }

    private static bool TryExtractShapeGeometry(JObject shape, IReadOnlyDictionary<JObject, Hkx.PlainNifPart>? parts, out float[]? uvs, out int[]? tris)
    {
        if (parts != null && parts.TryGetValue(shape, out var plain)) { uvs = plain.Uv0; tris = plain.Indices; }
        else { uvs = shape["uvs"]?.Select(Juv).ToArray(); tris = shape["tris"]?.Select(t => t.Type == JTokenType.Integer ? (int)t : -1).ToArray(); }
        return uvs != null && tris != null && uvs.Length > 0 && tris.Length >= 3;
    }

    private static bool TryResolveShapeTint(Fo4MaterialDef def, in BuildContext ctx, out double[] tint, out double[]? diffuseWeight, out bool hasCube)
    {
        diffuseWeight = null;
        hasCube = false;
        if (!def.EnvMapEnabled || string.IsNullOrWhiteSpace(def.CubePath)) { tint = [1.0, 1.0, 1.0]; return true; }
        if (ctx.Hooks.CubeParityRatio?.Invoke(def.CubePath!, ctx.ResolvedNifPath) is not { } r) { tint = []; return false; }
        double k = def.EnvMapScale;
        tint = [r.X * k, r.Y * k, r.Z * k];
        hasCube = true;
        if (def.BgsmEnvGain is { } bgsmGain && ctx.Hooks.CubeStoredMean?.Invoke(def.CubePath!, ctx.ResolvedNifPath) is { } m)
            diffuseWeight = [m.X * bgsmGain, m.Y * bgsmGain, m.Z * bgsmGain];
        return true;
    }

    private static void BakeGroup(in GroupSpec spec, in BuildContext ctx, CubemapBakeRunCache cache, ref CubemapBakePlan? plan)
    {
        if (!spec.BakeDiffuses && TryGetUniformTint(spec.Members, out var uniformTint, out float uniformPeak))
        {
            RecordUniformGroup(spec.Members, uniformTint!, uniformPeak, ref plan);
            return;
        }
        var key = ComputeGroupKey(spec, ctx.ResolvedNifPath);
        if (!cache.Groups.TryGetValue(key, out var result))
        {
            result = ComputeGroup(spec, ctx);
            if (result == null) return;
            if (result.Counters is { Failed: 0, GuessedSize: 0 }) cache.TryAdd(key, result);
        }
        RecordBakedGroup(spec.Members, result, ref plan);
        LogBakedGroup(spec, result, ctx.Hooks.LogInfo);
    }

    private static void LogBakedGroup(in GroupSpec spec, CubemapGroupResult result, Action<string, string>? logInfo)
    {
        if (logInfo == null) return;
        int pieceCount = 0;
        for (int i = 0; i < spec.Members.Count; i++) pieceCount += spec.Members[i].Pieces?.Count ?? 0;
        var guard = result.Guard;
        var guardText = guard.Any
            ? $"; UV guard: {guard.NonFiniteTriangles} non-finite triangle(s) skipped, {guard.WholeTileParts} " +
              $"part(s) covered by a whole-tile triangle, {guard.SpreadTriangles} triangle(s) spread evenly"
            : "";
        var summary = $"baked {spec.SsRel} for {spec.Members.Count} shape(s), {result.Counters.Baked} diffuse(s) " +
                      $"({result.Counters.PaletteBaked} from palette, {pieceCount} palette piece(s))";
        var tints = string.Join(" ", spec.Members.Select(m =>
            $"({m.Part.Tint[0]:0.####},{m.Part.Tint[1]:0.####},{m.Part.Tint[2]:0.####})"));
        logInfo(summary, $"peak {result.Peak:0.####}, tints {tints}{guardText}");
    }

    private static bool TryGetUniformTint(List<Member> members, out float[]? normalizedTint, out float peak)
    {
        var tints = new double[members.Count][];
        for (int i = 0; i < members.Count; i++) tints[i] = members[i].Part.Tint;
        return TryComputeUniformTint(tints, out normalizedTint, out peak);
    }

    private static void RecordUniformGroup(List<Member> members, float[] uniformTint, float uniformPeak, ref CubemapBakePlan? plan)
    {
        var fastDone = plan ??= new CubemapBakePlan();
        foreach (var m in members)
            fastDone.ByShape[m.Shape] = new CubemapShapeBakes(null, uniformPeak, null, m.HasCube, OwnPeak: (float)SpecularTintCompositor.OwnPeak(m.Part.Tint), UniformTint: uniformTint);
    }

    private static void RecordBakedGroup(List<Member> members, CubemapGroupResult result, ref CubemapBakePlan? plan)
    {
        var done = plan ??= new CubemapBakePlan();
        float peak = (float)result.Peak;
        foreach (var m in members)
        {
            float own = (float)SpecularTintCompositor.OwnPeak(m.Part.Tint);
            done.ByShape[m.Shape] = m.DiffuseKey is not { } key
                ? new CubemapShapeBakes(result.Spec, peak, null, m.HasCube, OwnPeak: own)
                : new CubemapShapeBakes(result.Spec, peak, result.DiffuseBakes.GetValueOrDefault(key), m.HasCube, result.PieceBakes.GetValueOrDefault(key), own);
        }
    }

    private static CubemapGroupResult? ComputeGroup(in GroupSpec spec, in BuildContext ctx)
    {
        if (ctx.Hooks.DecodeDds?.Invoke(spec.SsDds) is not { } ssImg)
        {
            DebugLog.Info("CubemapBake", $"could not decode {spec.SsDds}", "group left untinted");
            return null;
        }
        int w = ssImg.Width, h = ssImg.Height;
        var parts = CollectDiffuseKeysAndParts(spec.Members, spec.BakeDiffuses, out var diffuses);
        double peak = SpecularTintCompositor.GroupPeak(spec.Members.Select(m => m.Part.Tint));
        var fin = new GroupFinish(spec.Members, diffuses, (w, h), spec.SsRel, ctx.ResolvedNifPath, peak, spec.BakeDiffuses);
        var nativeInput = new CubemapSpecTintInput(ssImg.Data, w, h, parts, diffuses.Count, peak);
        if (ctx.Hooks.TryNativeSpecTint?.Invoke(nativeInput) is { } baked) return BuildGroupResult(fin, ctx.Hooks, baked);
        return ComposeManagedGroup(fin, ctx.Hooks, ssImg.Data, parts);
    }

    private static CubemapGroupResult ComposeManagedGroup(in GroupFinish fin, CubemapBakeHooks hooks, byte[] ssData, List<SpecularTintCompositor.Part> parts)
    {
        int pixelCount = fin.Size.W * fin.Size.H;
        var s = ArrayPool<float>.Shared.Rent(pixelCount);
        double[]? rgb = null;
        double[][]? layers = null;
        try
        {
            ExtractSmoothnessChannel(ssData, pixelCount, s);
            rgb = SpecularTintCompositor.ComposePooled(s, fin.Size.W, fin.Size.H, parts, fin.Diffuses.Count, out layers, out var guard);
            var specBytes = SpecularTintCompositor.EncodeSpecular(rgb.AsSpan(0, pixelCount * 3), fin.Peak);
            return BuildGroupResult(fin, hooks, new CubemapSpecTintResult(specBytes, s, layers, guard));
        }
        finally { ReturnLayerPools(layers, rgb, s); }
    }

    private static void ReturnLayerPools(double[][]? layers, double[]? rgb, float[] s)
    {
        if (layers != null)
            for (int i = 0; i < layers.Length; i++) if (layers[i] != null) ArrayPool<double>.Shared.Return(layers[i]);
        if (rgb != null) ArrayPool<double>.Shared.Return(rgb);
        ArrayPool<float>.Shared.Return(s);
    }

    private static CubemapGroupResult BuildGroupResult(in GroupFinish fin, CubemapBakeHooks hooks, in CubemapSpecTintResult res)
    {
        var spec = new CubemapBakedImage(fin.SsRel, "spectint", Sha256Hex.Of(res.Spec, 8), fin.Size.W, fin.Size.H, false, res.Spec);
        var counters = new CubemapBakeCounters();
        var diffuseBakes = new Dictionary<string, CubemapBakedImage>(StringComparer.OrdinalIgnoreCase);
        var pieceBakes = new Dictionary<string, Dictionary<string, CubemapBakedImage>>(StringComparer.OrdinalIgnoreCase);
        if (fin.BakeDiffuses) BakeDiffuseLayers(fin, (hooks, res.Smoothness, res.DiffuseLayers, counters), (diffuseBakes, pieceBakes));
        return new CubemapGroupResult(spec, fin.Peak, diffuseBakes, pieceBakes, counters, res.Guard);
    }

    private static List<SpecularTintCompositor.Part> CollectDiffuseKeysAndParts(List<Member> members, bool bakeDiffuses, out List<string> diffuses)
    {
        diffuses = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (bakeDiffuses)
            foreach (var m in members)
                if (m.Part.DiffuseWeight != null && m.DiffuseKey != null && m.Pieces == null && seen.Add(m.DiffuseKey)) diffuses.Add(m.DiffuseKey);
        var parts = new List<SpecularTintCompositor.Part>(members.Count);
        foreach (var m in members)
        {
            int dg = bakeDiffuses && m.Part.DiffuseWeight != null && m.DiffuseKey != null
                ? diffuses.FindIndex(d => string.Equals(d, m.DiffuseKey, StringComparison.OrdinalIgnoreCase)) : -1;
            parts.Add(dg < 0 ? m.Part : m.Part with { DiffuseGroup = dg });
        }
        return parts;
    }

    private static void BakeDiffuseLayers(
        in GroupFinish fin,
        (CubemapBakeHooks Hooks, float[] Smoothness, double[][] Layers, CubemapBakeCounters Counters) state,
        (Dictionary<string, CubemapBakedImage> DiffuseBakes, Dictionary<string, Dictionary<string, CubemapBakedImage>> PieceBakes) output)
    {
        for (int d = 0; d < fin.Diffuses.Count; d++)
        {
            var first = FindMemberByDiffuseKey(fin.Members, fin.Diffuses[d]);
            var input = new CubemapDiffuseBakeInput(first.Def, first.DiffuseDds!, fin.ResolvedNifPath, state.Layers[d], fin.Size, state.Counters);
            if (BakeLayerImage(state.Hooks, input) is { } img) output.DiffuseBakes[fin.Diffuses[d]] = img;
        }
        foreach (var m in fin.Members) BakeMemberPieceLayers(fin, m, state, output.PieceBakes);
    }

    private static void BakeMemberPieceLayers(
        in GroupFinish fin,
        Member m,
        (CubemapBakeHooks Hooks, float[] Smoothness, double[][] Layers, CubemapBakeCounters Counters) state,
        Dictionary<string, Dictionary<string, CubemapBakedImage>> pieceBakes)
    {
        if (m.Pieces == null || m.DiffuseKey == null || m.Part.DiffuseWeight is not { } weight) return;
        int pixelCount = fin.Size.W * fin.Size.H;
        var nativeLayer = state.Smoothness.Length == pixelCount ? state.Hooks.TryNativeFullLayer?.Invoke(state.Smoothness, weight) : null;
        var pieceLayer = nativeLayer ?? ArrayPool<double>.Shared.Rent(pixelCount * 3);
        try
        {
            if (nativeLayer == null) FillLayer(state.Smoothness, pixelCount, weight, pieceLayer);
            var byPiece = pieceBakes[m.DiffuseKey] = new Dictionary<string, CubemapBakedImage>(StringComparer.Ordinal);
            foreach (var piece in m.Pieces)
            {
                var input = new CubemapDiffuseBakeInput(piece.Def, m.DiffuseDds!, fin.ResolvedNifPath, pieceLayer, fin.Size, state.Counters);
                if (BakeLayerImage(state.Hooks, input) is { } img) byPiece[piece.Id] = img;
            }
        }
        finally { if (nativeLayer == null) ArrayPool<double>.Shared.Return(pieceLayer); }
    }

    private static Member FindMemberByDiffuseKey(List<Member> members, string diffuseKey)
    {
        for (int i = 0; i < members.Count; i++)
            if (string.Equals(members[i].DiffuseKey, diffuseKey, StringComparison.OrdinalIgnoreCase)) return members[i];
        throw new InvalidOperationException($"Missing member for diffuse key '{diffuseKey}'.");
    }

    private static CubemapBakedImage? BakeLayerImage(CubemapBakeHooks hooks, in CubemapDiffuseBakeInput input)
    {
        bool palette = IsPalette(input.Def);
        var img = palette ? hooks.BakePaletteDiffuse?.Invoke(input) : hooks.BakeDiffuse?.Invoke(input);
        if (img == null) { input.Counters.Failed++; return null; }
        input.Counters.Baked++;
        if (palette) input.Counters.PaletteBaked++;
        return img;
    }

    private static string ComputeGroupKey(in GroupSpec spec, string resolvedNifPath)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendStr(h, spec.SsDds); AppendFileStamp(h, spec.SsDds); AppendStr(h, spec.SsRel); AppendStr(h, resolvedNifPath); AppendStr(h, spec.BakeDiffuses ? "d" : "-");
        foreach (var m in spec.Members) AppendMemberKey(h, m, resolvedNifPath);
        return Convert.ToHexString(h.GetHashAndReset());
    }

    private static void AppendMemberKey(IncrementalHash h, Member m, string resolvedNifPath)
    {
        var p = m.Part;
        AppendBytes(h, p.Uvs); AppendBytes(h, p.Tris); AppendBytes(h, p.UvScale); AppendBytes(h, p.UvOffset); AppendBytes(h, p.Tint); AppendBytes(h, p.DiffuseWeight);
        AppendStr(h, p.Clamp ? "c" : "w"); AppendStr(h, m.HasCube ? "e" : "-"); AppendStr(h, m.DiffuseKey); AppendStr(h, m.DiffuseDds); AppendFileStamp(h, m.DiffuseDds);
        AppendDefKey(h, m.Def, resolvedNifPath);
        if (m.Pieces == null) return;
        foreach (var piece in m.Pieces) { AppendStr(h, piece.Id); AppendDefKey(h, piece.Def, resolvedNifPath); }
    }

    private static void AppendDefKey(IncrementalHash h, Fo4MaterialDef def, string resolvedNifPath)
    {
        AppendStr(h, def.AlbedoPath); AppendStr(h, def.ClampUV ? "c" : "w"); AppendStr(h, IsPalette(def) ? PaletteDecoderCore.OutputRelNoExt(def) : null);
        if (!IsPalette(def)) return;
        var (palDiff, palSrc) = PaletteDecoderCore.ResolveSources(def, resolvedNifPath, "");
        AppendStr(h, palDiff); AppendFileStamp(h, palDiff); AppendStr(h, palSrc); AppendFileStamp(h, palSrc);
    }

    private static void AppendStr(IncrementalHash h, string? s) { h.AppendData(Encoding.UTF8.GetBytes(s ?? "\0")); h.AppendData([0xFF]); }
    private static void AppendBytes<T>(IncrementalHash h, T[]? a) where T : unmanaged { h.AppendData(BitConverter.GetBytes(a?.Length ?? -1)); if (a != null) h.AppendData(MemoryMarshal.AsBytes(a.AsSpan())); }

    private static void AppendFileStamp(IncrementalHash h, string? path)
    {
        if (string.IsNullOrEmpty(path)) { h.AppendData(BitConverter.GetBytes(-1L)); return; }
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { h.AppendData(BitConverter.GetBytes(-1L)); return; }
            h.AppendData(BitConverter.GetBytes(info.Length)); h.AppendData(BitConverter.GetBytes(info.LastWriteTimeUtc.Ticks));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DebugLog.Info("CubemapBake", $"could not stat {path}: {ex.Message}", "using sentinel file stamp");
            h.AppendData(BitConverter.GetBytes(-1L));
        }
    }

    private static float Juv(JToken? t) => t == null || t.Type == JTokenType.Null ? float.NaN : (float)t;
}
