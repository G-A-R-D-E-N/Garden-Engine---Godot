using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.WaterBuild;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

internal sealed class WorldspaceWaterPlacedCollector
{
    private const float RimBand = 0.15f;
    private const double ClutterAboveFo4 = 0.25 * WorldScale.Fo4UnitsPerMeter;
    private const double ClutterBelowFo4 = 1.5 * WorldScale.Fo4UnitsPerMeter;

    private readonly IWorldspaceRecordDoorway _doorway;
    private readonly FormKey _worldspace;
    private readonly FormKey _topCell;
    private readonly Dictionary<(int X, int Y), WorldspaceCellRow> _winning;
    private readonly WorldspaceWaterOptions _options;
    private readonly Action<string> _log;
    private readonly Dictionary<FormKey, bool> _clutterBases = new();
    private readonly List<(string FormKey, double X, double Y, double Z)> _clutter = [];
    private readonly Dictionary<FormKey, WaterEffectTemplateInfo?> _effectTemplates = new();
    private readonly Dictionary<string, IReadOnlyList<WaterEffectSurface>?> _effectSurfaces = new(StringComparer.Ordinal);
    private readonly Dictionary<FormKey, (FormKey Type, string Model)?> _activators = new();
    private readonly Dictionary<string, WaterModel?> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<JObject> _effects = [];
    private FormKey? _workshopKeyword;
    private bool _workshopKeywordResolved;

    private sealed record CollectContext(Func<FormKey, EnableLink<FormKey>?> Lookup, Func<FormKey, int> TypeIndex, WaterCensus Census);

    public WorldspaceWaterPlacedCollector(
        IWorldspaceRecordDoorway doorway,
        (FormKey Worldspace, FormKey TopCell) keys,
        Dictionary<(int X, int Y), WorldspaceCellRow> winning,
        (WorldspaceWaterOptions Options, Action<string> Log) settings)
    {
        _doorway = doorway;
        _worldspace = keys.Worldspace;
        _topCell = keys.TopCell;
        _winning = winning;
        _options = settings.Options;
        _log = settings.Log;
    }

    public List<WaterPlaced> CollectPlaced(Func<FormKey, int> typeIndex, WaterCensus census)
    {
        var persistent = new Dictionary<FormKey, EnableLink<FormKey>>();
        var found = new List<(WorldspacePlacedRow Ref, FormKey WaterType, string Model)>();
        var effectRefs = new List<(WorldspacePlacedRow Ref, WaterEffectTemplateInfo Template)>();
        CollectCandidates(persistent, found, effectRefs);
        var elsewhere = new HashSet<FormKey>();
        var unresolved = new HashSet<FormKey>();
        EnableLink<FormKey>? Lookup(FormKey key)
        {
            if (persistent.TryGetValue(key, out var link)) return link;
            elsewhere.Add(key);
            if (_doorway.ReadPlacedReference(key) is { Deleted: false } p && !string.IsNullOrEmpty(p.Signature))
                return EnableLinkOf(p);
            unresolved.Add(key);
            return null;
        }
        foreach (var (reference, template) in effectRefs.OrderBy(e => e.Ref.FormKey.ToString(), StringComparer.Ordinal))
        {
            if (BuildEffectRecord(reference, template, EnableState.InitiallyEnabled(reference.FormKey, EnableLinkOf(reference), Lookup)) is { } rec)
                _effects.Add(rec);
        }
        var result = BuildPlacedItems(found, new CollectContext(Lookup, typeIndex, census));
        if (elsewhere.Count > 0)
            _log($"  Water: {elsewhere.Count} enable parent(s) {(string.IsNullOrEmpty(_topCell.Plugin) ? "were looked up in the load order (an interior has no persistent cell)" : "are not in this worldspace's persistent cell and were looked up in the load order")}{(unresolved.Count > 0 ? $"; {unresolved.Count} do not resolve and are ignored (the child keeps its own Initially Disabled flag)" : "")}.");
        ClipAndCloseSeams(result, census);
        return result;
    }

    private void ClipAndCloseSeams(List<WaterPlaced> result, WaterCensus census)
    {
        var areas = result.Select(FootprintArea).ToArray();
        var overlaps = new List<(int First, int Second, double Area)>();
        census.PlacedClippedPairs = ConvexClip.RemoveCoplanarOverlaps(result, overlaps: overlaps);
        census.PlacedSeamVertices = ConvexClip.CloseSeams(result, overlaps);
        if (overlaps.Count == 0) return;
        int slivers = overlaps.Count(o => o.Area < 0.01 * Math.Min(areas[o.First], areas[o.Second]));
        var largest = overlaps.MaxBy(o => o.Area);
        _log($"  Water: {overlaps.Count} coplanar placed water overlaps removed ({slivers} slivers under 1% of the smaller surface); largest {result[largest.First].FormKey} / {result[largest.Second].FormKey}, {largest.Area / 4096.0 / 4096.0 * 100:0.##}% of a cell.");
    }

    private static double FootprintArea(WaterPlaced p)
    {
        double area = 0;
        var t = p.Triangles;
        for (int i = 0; i + 8 < t.Length; i += 9)
            area += Math.Abs((t[i + 3] - t[i]) * (t[i + 7] - t[i + 1]) - (t[i + 4] - t[i + 1]) * (t[i + 6] - t[i])) / 2;
        return area;
    }

    public void PreloadEffectSurfaces()
    {
        foreach (var model in _effects.Select(e => (string)e["model"]!).Distinct(StringComparer.Ordinal))
            EffectSurfaces(model);
    }

    public List<WaterMaterial> ReadMaterials(List<FormKey> keys, IReadOnlyList<int> order) =>
        order.Select(i => ReadMaterial(keys[i])).ToList();

    public void WriteEffects(string outDir, WaterLookup water)
    {
        var hidden = new JArray(_clutter.OrderBy(c => c.FormKey, StringComparer.Ordinal).Where(c => IsSubmergedClutter(water, c)).Select(c => c.FormKey));
        var templates = BuildEffectTemplates();
        var doc = new JObject
        {
            ["version"] = WaterConstants.EffectsVersion,
            ["kind"] = "source_water_effects",
            ["worldspaceFormKey"] = _worldspace.ToString(),
            ["units"] = "metres, Godot axes; origin_m is the world position, basis the columns with the placement scale; templates in model space",
            ["templates"] = templates,
            ["effects"] = new JArray(_effects),
            ["hidden"] = hidden,
        };
        Directory.CreateDirectory(outDir);
        string path = Path.Combine(outDir, WaterConstants.EffectsFile);
        ProcessTemp.WriteThenMove(path, tmp => File.WriteAllText(tmp, doc.ToString(Formatting.None) + "\n"));
        var counts = _effects.GroupBy(e => (string)e["kind"]!).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
        _log($"Water: {_effects.Count} placed water effects ({string.Join(", ", counts)}), {templates.Count} templates, {hidden.Count} of {_clutter.Count} trash and debris references in the water hidden -> {path}.");
    }

    public static void WriteSteps(string outDir, List<WaterStep> steps)
    {
        string path = Path.Combine(outDir, WaterConstants.StepsFile);
        string text = WaterDataPrep.FormatStepsCsv(steps);
        if (File.Exists(path) && File.ReadAllText(path) == text) return;
        ProcessTemp.WriteThenMove(path, tmp => File.WriteAllText(tmp, text));
    }

    private void CollectCandidates(
        Dictionary<FormKey, EnableLink<FormKey>> persistent,
        List<(WorldspacePlacedRow Ref, FormKey WaterType, string Model)> found,
        List<(WorldspacePlacedRow Ref, WaterEffectTemplateInfo Template)> effectRefs)
    {
        if (!string.IsNullOrEmpty(_topCell.Plugin))
        {
            foreach (var child in _doorway.ReadCellChildren(_topCell))
            {
                persistent[child.FormKey] = EnableLinkOf(child);
                ConsiderPlaced(child, found, effectRefs);
            }
        }
        foreach (var (_, row) in _winning.OrderBy(kv => kv.Key.Y).ThenBy(kv => kv.Key.X))
        {
            foreach (var child in _doorway.ReadCellChildren(row.FormKey))
                ConsiderPlaced(child, found, effectRefs);
        }
    }

    private void ConsiderPlaced(
        WorldspacePlacedRow placed,
        List<(WorldspacePlacedRow Ref, FormKey WaterType, string Model)> found,
        List<(WorldspacePlacedRow Ref, WaterEffectTemplateInfo Template)> effectRefs)
    {
        if (placed.Deleted || placed.Signature != "REFR" || placed.Base is not { } baseKey) return;
        if (WaterActivatorOf(baseKey) is { } acti) { found.Add((placed, acti.Type, acti.Model)); return; }
        if (EffectTemplateOf(baseKey) is { } effect) { effectRefs.Add((placed, effect)); return; }
        if (placed.Position is { } pos && ClutterOf(baseKey)) _clutter.Add((placed.FormKey.ToString(), pos.X, pos.Y, pos.Z));
    }

    private List<WaterPlaced> BuildPlacedItems(List<(WorldspacePlacedRow Ref, FormKey WaterType, string Model)> found, CollectContext ctx)
    {
        var result = new List<WaterPlaced>();
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var keyword = ResolveWorkshopKeyword();
        foreach (var (reference, waterType, modelPath) in found.OrderBy(f => f.Ref.FormKey.ToString(), StringComparer.Ordinal))
        {
            var model = LoadModel(modelPath);
            if (model == null) { ctx.Census.PlacedMissingModels++; missing.Add(modelPath); continue; }
            var triangles = Transform(reference, model, out bool tilted);
            if (triangles.Length == 0) continue;
            var flags = ComputePlacedFlags(reference, (keyword, ctx.Lookup, tilted));
            var placed = new WaterPlaced { FormKey = reference.FormKey.ToString(), Type = ctx.TypeIndex(waterType), Flags = flags, Triangles = triangles };
            placed.FadeDistance = (float)WaterRules.FadeDistance(placed.Bounds().Radius);
            result.Add(placed);
        }
        if (missing.Count > 0)
            _log($"  Water: {ctx.Census.PlacedMissingModels} placed water reference(s) skipped, their models are not converted: {string.Join(", ", missing)}.");
        return result;
    }

    private WaterPlacedFlags ComputePlacedFlags(WorldspacePlacedRow po, (FormKey? Keyword, Func<FormKey, EnableLink<FormKey>?> Lookup, bool Tilted) extra)
    {
        var flags = WaterPlacedFlags.None;
        if (po.EnableParent is { } || (extra.Keyword is { } kw && po.LinkedKeywords.Any(k => k.Equals(kw))))
            flags |= WaterPlacedFlags.Changeable;
        if (!EnableState.InitiallyEnabled(po.FormKey, EnableLinkOf(po), extra.Lookup))
            flags |= WaterPlacedFlags.InitiallyHidden;
        if (extra.Tilted) flags |= WaterPlacedFlags.Tilted;
        return flags;
    }

    private WaterMaterial ReadMaterial(FormKey key)
    {
        bool absent = string.IsNullOrEmpty(key.Plugin);
        if (absent || _doorway.ReadWater(key) is not { } row)
        {
            if (!absent) _log($"  Water: water type {key} does not resolve; it draws with neutral settings.");
            return WaterDataPrep.NeutralWaterMaterial(absent ? "" : key.ToString(), null);
        }
        var water = row.Data;
        if (water.Visual is not { } visual)
            return WaterDataPrep.NeutralWaterMaterial(key.ToString(), row.EditorId);
        static int[] C(ByteColor c) => [c.Red, c.Green, c.Blue];
        static OpenCommonwealth.Services.Water.WaterNoiseLayer L(Radicle.Interop.WaterNoiseLayer n) => new() { WindDirection = n.WindDirection, WindSpeed = n.WindSpeed, Amplitude = n.AmplitudeScale, UvScale = n.UvScale, Falloff = n.NoiseFalloff };
        return new WaterMaterial
        {
            FormKey = key.ToString(),
            EditorId = row.EditorId,
            ShallowColor = C(visual.FogShallowColor),
            DeepColor = C(visual.FogDeepColor),
            ReflectionColor = C(visual.ReflectionColor),
            UnderwaterColor = C(visual.FogUnderwaterColor),
            FogDepthAmount = visual.FogDepthAmount,
            ColorShallowRange = visual.FogColorShallowRange,
            ColorDeepRange = visual.FogColorDeepRange,
            ShallowAlpha = visual.FogShallowAlpha,
            DeepAlpha = visual.FogDeepAlpha,
            AlphaShallowRange = visual.FogAlphaShallowRange,
            AlphaDeepRange = visual.FogAlphaDeepRange,
            UnderwaterAmount = visual.FogUnderwaterAmount,
            UnderwaterNear = visual.FogUnderwaterNear,
            UnderwaterFar = visual.FogUnderwaterFar,
            NormalMagnitude = visual.NormalMagnitude,
            Reflectivity = visual.ReflectivityAmount,
            Fresnel = visual.FresnelAmount,
            SunSpecularPower = visual.SunSpecularPower,
            SunSpecularMagnitude = visual.SunSpecularMagnitude,
            SunSparklePower = visual.SunSparklePower,
            SunSparkleMagnitude = visual.SunSparkleMagnitude,
            SiltAmount = visual.SiltAmount ?? 0,
            LinearVelocity = water.LinearVelocity is { } v ? [v.X, v.Y, v.Z] : new float[3],
            Noise = [L(water.Noise[0]), L(water.Noise[1]), L(water.Noise[2])],
        };
    }

    public static JObject? BuildEffectRecord(WorldspacePlacedRow po, WaterEffectTemplateInfo template, bool enabled)
    {
        if (po.Position is not { } pos || po.Rotation is not { } rot) return null;
        float scale = po.Scale is { } sc && sc > 0f ? sc : 1f;
        var m = Fo4Rotation.GodotMatrix(rot.X, rot.Y, rot.Z);
        double s = WorldScale.Fo4ToGodot;
        var rec = new JObject
        {
            ["kind"] = template.Kind,
            ["form_key"] = po.FormKey.ToString(),
            ["model"] = template.Model,
            ["enabled"] = enabled,
            ["origin_m"] = Numbers(pos.X * s, pos.Z * s, -pos.Y * s),
            ["basis"] = Numbers(m[0] * scale, m[3] * scale, m[6] * scale, m[1] * scale, m[4] * scale, m[7] * scale, m[2] * scale, m[5] * scale, m[8] * scale),
        };
        if (template.Kind == "fall") { rec["length_m"] = Round(template.LengthFo4 * s); rec["width_m"] = Round(template.WidthFo4 * s); }
        return rec;
    }

    private JObject BuildEffectTemplates()
    {
        var templates = new JObject();
        foreach (var group in _effects.GroupBy(e => ((string)e["model"]!, (string)e["kind"]!)).OrderBy(g => g.Key.Item1, StringComparer.Ordinal))
        {
            if (EffectSurfaces(group.Key.Item1) is { } surfaces && BuildEffectGeometry(group.Key.Item2, surfaces) is { } geo)
                templates[group.Key.Item1] = geo;
        }
        return templates;
    }

    public static JObject? BuildEffectGeometry(string kind, IReadOnlyList<WaterEffectSurface> surfaces)
    {
        if (kind == "plunge")
        {
            var flat = surfaces.Where(WaterEffectGeometry.IsFlat).OrderByDescending(WaterEffectGeometry.Area).FirstOrDefault();
            if (flat == null) return null;
            var (min, max) = WaterEffectGeometry.Extent(flat.Positions);
            return new JObject { ["center_m"] = Numbers((min.X + max.X) / 2, min.Y, (min.Z + max.Z) / 2) };
        }
        if (kind != "cascade") return null;
        var sheets = surfaces.Where(s => !s.Additive).ToList();
        if (sheets.Count == 0) return null;
        float rim = (float)sheets.Max(s => WaterEffectGeometry.Extent(s.Positions).Max.Y);
        var alpha = new JArray();
        var uv = new JArray();
        return new JObject { ["triangles_m"] = BuildTriangles(sheets, alpha, rim - RimBand, uv), ["alpha"] = alpha, ["uv"] = uv };
    }

    private static JArray BuildTriangles(List<WaterEffectSurface> sheets, JArray alpha, float below, JArray uv)
    {
        var result = new JArray();
        foreach (var surface in sheets) AppendSheetTriangles(surface, below, result, (alpha, uv));
        return result;
    }

    private static void AppendSheetTriangles(WaterEffectSurface surface, float below, JArray result, (JArray Alpha, JArray Uv) attrs)
    {
        for (int i = 0; i + 2 < surface.Indices.Length; i += 3)
        {
            if (Enumerable.Range(0, 3).All(k => surface.Positions[surface.Indices[i + k] * 3 + 1] >= below)) continue;
            for (int k = 0; k < 3; k++)
            {
                int v = surface.Indices[i + k];
                result.Add(Round(surface.Positions[v * 3]));
                result.Add(Round(surface.Positions[v * 3 + 1]));
                result.Add(Round(surface.Positions[v * 3 + 2]));
                attrs.Alpha.Add(Round(surface.Alpha[v]));
                attrs.Uv.Add(Round(surface.Uv[v * 2]));
                attrs.Uv.Add(Round(surface.Uv[v * 2 + 1]));
            }
        }
    }

    private static bool IsSubmergedClutter(WaterLookup water, (string FormKey, double X, double Y, double Z) item)
    {
        double surface = water.Height(item.X, item.Y);
        return !double.IsNaN(surface) && item.Z <= surface + ClutterAboveFo4 && item.Z >= surface - ClutterBelowFo4;
    }

    private EnableLink<FormKey> EnableLinkOf(WorldspacePlacedRow po)
    {
        bool hasParent = po.EnableParent is { };
        return new EnableLink<FormKey>(
            (po.RecordFlags & _options.InitiallyDisabledFlagBit) != 0,
            hasParent,
            hasParent ? po.EnableParent!.Value : default,
            hasParent && (po.EnableParentFlags & _options.EnableParentOppositeBit) != 0,
            hasParent && (po.EnableParentFlags & _options.EnableParentPopInBit) != 0);
    }

    private (FormKey Type, string Model)? WaterActivatorOf(FormKey baseKey) =>
        _activators.TryGetValue(baseKey, out var cached) ? cached : _activators[baseKey] = _doorway.ReadWaterActivator(baseKey);

    private WaterEffectTemplateInfo? EffectTemplateOf(FormKey baseKey)
    {
        if (_effectTemplates.TryGetValue(baseKey, out var cached)) return cached;
        var spec = WaterDataPrep.ParseEffectTemplate(_doorway.ReadPrimaryModelPath(baseKey));
        return _effectTemplates[baseKey] = spec is { } s ? new WaterEffectTemplateInfo(s.Kind, s.Model, s.LengthFo4, s.WidthFo4) : null;
    }

    private bool ClutterOf(FormKey baseKey) =>
        _clutterBases.TryGetValue(baseKey, out var cached) ? cached : _clutterBases[baseKey] = WaterDataPrep.IsClutterModel(_doorway.ReadPrimaryModelPath(baseKey));

    private WaterModel? LoadModel(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _options.LoadModel == null) return null;
        if (_models.TryGetValue(path, out var cached)) return cached;
        try
        {
            var m = _options.LoadModel(path);
            if (m != null && m.Indices.Any(i => (uint)i >= (uint)(m.Positions.Length / 3)))
                throw new InvalidDataException("triangle index outside the vertex list");
            return _models[path] = m is { Indices.Length: >= 3 } ? m : null;
        }
        catch (Exception ex) { _log($"  Water: could not read model {path}: {ex.Message}"); return _models[path] = null; }
    }

    private IReadOnlyList<WaterEffectSurface>? EffectSurfaces(string model)
    {
        if (_options.LoadEffect == null) return null;
        if (_effectSurfaces.TryGetValue(model, out var cached)) return cached;
        try { return _effectSurfaces[model] = _options.LoadEffect(model) is { Count: > 0 } s ? s : null; }
        catch (Exception ex) { _log($"  Water: could not read effect model {model}: {ex.Message}"); return _effectSurfaces[model] = null; }
    }

    private FormKey? ResolveWorkshopKeyword()
    {
        if (_workshopKeywordResolved) return _workshopKeyword;
        _workshopKeywordResolved = true;
        _workshopKeyword = _doorway.FindEditorId("WorkshopItemKeyword", "KYWD");
        if (_workshopKeyword is null)
            _log("  Water: WorkshopItemKeyword (KYWD) does not resolve; placed water refs are marked changeable only by enable parents.");
        return _workshopKeyword;
    }

    private static float[] Transform(WorldspacePlacedRow po, WaterModel model, out bool tilted)
    {
        tilted = false;
        if (po.Position is not { } pos || po.Rotation is not { } rot) return [];
        float scale = po.Scale is { } sc && sc > 0f ? sc : 1f;
        tilted = Math.Abs(rot.X) > 1e-3 || Math.Abs(rot.Y) > 1e-3;
        var m = Fo4Rotation.Fo4Matrix(rot.X, rot.Y, rot.Z);
        int count = model.Indices.Length / 3 * 3;
        var output = new float[count * 3];
        for (int i = 0; i < count; i++)
        {
            int v = model.Indices[i] * 3;
            double x = model.Positions[v] * scale, y = model.Positions[v + 1] * scale, z = model.Positions[v + 2] * scale;
            output[i * 3] = (float)(m[0] * x + m[1] * y + m[2] * z + pos.X);
            output[i * 3 + 1] = (float)(m[3] * x + m[4] * y + m[5] * z + pos.Y);
            output[i * 3 + 2] = (float)(m[6] * x + m[7] * y + m[8] * z + pos.Z);
        }
        return output;
    }

    private static double Round(double value) => Math.Round(value, 4);
    private static JArray Numbers(params double[] values) => new(values.Select(v => (object)Round(v)));
}
