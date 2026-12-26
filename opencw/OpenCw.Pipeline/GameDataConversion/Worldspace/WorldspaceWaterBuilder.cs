using System.Diagnostics;
using System.Text.Json.Serialization;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.WaterBuild;
using Radicle.Interop;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record WaterEffectTemplateInfo(string Kind, string Model, float LengthFo4 = 0f, float WidthFo4 = 0f);

public sealed record WorldspaceWaterOptions
{
    public bool IncludePlaced { get; init; } = true;
    public int SkirtCells { get; init; } = WaterConstants.DefaultSkirtCells;
    public bool Force { get; init; }
    public bool AllowMissingPlacedModels { get; init; }
    public Func<string, WaterModel?>? LoadModel { get; init; }
    public Func<string, IReadOnlyList<WaterEffectSurface>?>? LoadEffect { get; init; }
    public string? SourceHash { get; init; }
    public Func<(List<string> Paths, string Hash)>? MeshKey { get; init; }
    public string? OutputDir { get; init; }
    public uint InitiallyDisabledFlagBit { get; init; } = 0x00000800u;
    public byte EnableParentOppositeBit { get; init; } = 0x01;
    public byte EnableParentPopInBit { get; init; } = 0x02;
}

public sealed record WorldspaceWaterBuildRequest
{
    public required IWorldspaceRecordDoorway Doorway { get; init; }
    public required FormKey WorldspaceKey { get; init; }
    public required WorldHeightfield Land { get; init; }
    public required string WorldspaceDirAbs { get; init; }
    public WorldspaceWaterOptions Options { get; init; } = new();
    public Action<string>? Log { get; init; }
}

public sealed record WorldspaceWaterResult
{
    public required WaterIndex Index { get; init; }
    public required WaterWriteOutcome Outcome { get; init; }
    public required List<WaterCell> Cells { get; init; }
    public required List<WaterPlaced> Placed { get; init; }
    public required List<WaterStep> Steps { get; init; }
    public required byte[] TypeGrid { get; init; }
    public required string OutputDir { get; init; }
}

public sealed class WaterFftCpuRequest
{
    [JsonPropertyName("op")]
    public string Op { get; init; } = WorldBakerExports.OpFftNormalToHeight;

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("input_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InputBase64 { get; init; }

    [JsonPropertyName("re")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double[]? Re { get; init; }

    [JsonPropertyName("im")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double[]? Im { get; init; }
}

public sealed class WorldspaceWaterBuilder
{
    public const bool IsWaterWaveGpuOnly = true;
    private static readonly FormKey None = new("", 0);

    private readonly IWorldspaceRecordDoorway _doorway;
    private readonly FormKey _worldspace;
    private readonly WorldHeightfield _land;
    private readonly string _outDir;
    private readonly WorldspaceWaterOptions _options;
    private readonly Action<string> _log;
    private readonly Dictionary<(int X, int Y), WorldspaceCellRow> _winning = new();
    private FormKey _topCell = None;

    private sealed record WorldHeader(float DefaultHeight, float DefaultLand, FormKey DefaultType, bool Child);

    public WorldspaceWaterBuilder(WorldspaceWaterBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Doorway);
        ArgumentNullException.ThrowIfNull(request.Land);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.WorldspaceDirAbs);
        _doorway = request.Doorway;
        _worldspace = request.WorldspaceKey;
        _land = request.Land;
        _options = request.Options;
        _outDir = request.Options.OutputDir ?? Path.Combine(request.WorldspaceDirAbs, WaterConstants.DirName);
        _log = request.Log ?? (_ => { });
    }

    public static WaterFftCpuResponse RunCpuFft(IGardenBakerWorldClient client, WaterFftCpuRequest request)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        if (string.Equals(request.Op, WorldBakerExports.OpFftWaterWaveGpuOnly, StringComparison.OrdinalIgnoreCase))
        {
            return new WaterFftCpuResponse
            {
                Ok = false,
                Op = request.Op,
                Error = "water_wave FFT requires a GPU RenderingDevice backend; garden_baker_water_fft_cpu_v1 supports normal_to_height and hex_fft2 only.",
            };
        }
        return client.RunWaterFftCpu(JsonSerializer.Serialize(request));
    }

    public WorldspaceWaterResult Build()
    {
        var sw = Stopwatch.StartNew();
        var world = ReadWorld();
        CollectCells();
        var collector = new WorldspaceWaterPlacedCollector(_doorway, (_worldspace, _topCell), _winning, (_options, _log));
        var census = new WaterCensus { Cells = _winning.Count };
        var typeKeys = new List<FormKey> { world.DefaultType };
        var provisional = new Dictionary<FormKey, int> { [world.DefaultType] = 0 };
        int TypeIndex(FormKey key) => provisional.TryGetValue(key, out int idx) ? idx : provisional[key] = AddKey(typeKeys, key);

        var (wet, heights) = EvaluateCells(world, TypeIndex);
        var placed = _options.IncludePlaced ? collector.CollectPlaced(TypeIndex, census) : [];
        if (WaterDataPrep.MissingPlacedModelsError(census.PlacedMissingModels, placed.Count + census.PlacedMissingModels, _options.AllowMissingPlacedModels) is { } missingError)
            throw new InvalidOperationException(missingError);
        var (order, remap, dropped) = WaterRules.TypeOrder(typeKeys.Select(k => k.ToString()).ToList(), wet.Select(c => c.Type).Concat(placed.Select(p => p.Type)));
        if (dropped > 0) _log($"  Water: {order.Count + dropped} water types used; capped at {WaterConstants.MaxTypes}.");
        var materials = collector.ReadMaterials(typeKeys, order);
        for (int i = 0; i < wet.Count; i++) wet[i] = wet[i] with { Type = remap[wet[i].Type] };
        foreach (var p in placed) p.Type = remap[p.Type];
        var domain = ComputeDomain();
        var wetByCell = wet.ToDictionary(c => (c.X, c.Y));
        if (!world.Child && !WaterMesh.SkirtApplies(wetByCell, domain, world.DefaultHeight))
            census.SeaFilledCells = FillSea(wet, wetByCell, heights, (domain, world.DefaultHeight));
        var grid = WaterMesh.TypeGrid(domain, wetByCell, 0);
        bool skirt = _options.SkirtCells > 0 && WaterMesh.SkirtApplies(wetByCell, domain, world.DefaultHeight);
        var steps = WaterRules.Steps(heights, wetByCell.Keys.ToHashSet(), (x, y) => _land.TryGetCell(x, y, out var h) ? h : null, world.DefaultLand);
        var extra = new WaterCensusExtra(steps.Count, steps.Sum(s => s.ExposedSamples), WaterMesh.Chunks(wet, placed, domain).Count, skirt ? 4L * (domain.WidthCells + domain.HeightCells) : 0);
        WaterDataPrep.FillCensus(census, wet, placed, in extra);
        collector.PreloadEffectSurfaces();
        var index = BuildIndex(_worldspace.ToString(), world, (domain, skirt), materials, census);
        var outcome = WaterStore.Write(_outDir, index, wet, grid, placed, _options.Force, deferMarker: true);
        // The algorithm marker goes on last, so a failed steps or effects write is retried by the next run.
        string marker = Path.Combine(_outDir, WaterStore.AlgorithmMarker(index.AlgorithmVersion));
        WorldspaceWaterPlacedCollector.WriteSteps(_outDir, steps);
        collector.WriteEffects(_outDir, new WaterLookup(new WaterStoreData { Index = index, Cells = wet, Placed = placed }));
        File.WriteAllText(marker, Path.GetFileName(marker));
        _log($"Water: {census.Cells} cells, {census.WetCells} wet, {census.PlacedRefs} placed ({census.PlacedMissingModels} missing); {(outcome == WaterWriteOutcome.Unchanged ? $"unchanged, kept {_outDir}" : $"wrote {index.CellsFile}, {index.PlacedFile} and {WaterConstants.IndexFile} to {_outDir}")} ({sw.Elapsed.TotalSeconds:F1} s).");
        return new WorldspaceWaterResult { Index = index, Outcome = outcome, Cells = wet, Placed = placed, Steps = steps, TypeGrid = grid, OutputDir = _outDir };
    }

    public WorldspaceWaterResult? BuildInterior(FormKey cellKey)
    {
        var sw = Stopwatch.StartNew();
        if (_doorway.ReadCell(cellKey) is not { } cell)
            throw new InvalidOperationException($"interior cell {cellKey} does not resolve");
        _winning[(0, 0)] = cell;
        var collector = new WorldspaceWaterPlacedCollector(_doorway, (None, None), _winning, (_options, _log));
        var census = new WaterCensus { Cells = 1 };
        var typeKeys = new List<FormKey> { None };
        var provisional = new Dictionary<FormKey, int> { [None] = 0 };
        int TypeIndex(FormKey key) => provisional.TryGetValue(key, out int idx) ? idx : provisional[key] = AddKey(typeKeys, key);
        var placed = collector.CollectPlaced(TypeIndex, census);
        if (WaterDataPrep.MissingPlacedModelsError(census.PlacedMissingModels, placed.Count + census.PlacedMissingModels, _options.AllowMissingPlacedModels) is { } missingError)
            throw new InvalidOperationException(missingError);
        if (placed.Count == 0)
        {
            if (census.PlacedMissingModels > 0 && File.Exists(Path.Combine(_outDir, WaterConstants.IndexFile)))
                throw new InvalidOperationException($"no water model loaded for {cellKey}; keeping the older store");
            if (Directory.Exists(_outDir)) Directory.Delete(_outDir, true);
            return null;
        }
        // An outdated store holding more surfaces means a model stopped loading, so it is kept.
        if (census.PlacedMissingModels > 0 && !File.Exists(Path.Combine(_outDir, WaterStore.AlgorithmMarker()))
            && placed.Count < WaterStore.ReadIndex(_outDir)?.PlacedCount)
            throw new InvalidOperationException($"{census.PlacedMissingModels} water model(s) did not load for {cellKey}; keeping the older store");
        var (order, remap, dropped) = WaterRules.TypeOrder(typeKeys.Select(k => k.ToString()).ToList(), placed.Select(p => p.Type));
        if (dropped > 0) _log($"  Water: {order.Count + dropped} water types used; capped at {WaterConstants.MaxTypes}.");
        var materials = collector.ReadMaterials(typeKeys, order);
        foreach (var p in placed) p.Type = remap[p.Type];
        var (domain, lowest) = PlacedDomain(placed);
        var noCells = new List<WaterCell>();
        var grid = WaterMesh.TypeGrid(domain, new Dictionary<(int X, int Y), WaterCell>(), 0);
        var steps = new List<WaterStep>();
        var extra = new WaterCensusExtra(0, 0, WaterMesh.Chunks(noCells, placed, domain).Count, 0);
        WaterDataPrep.FillCensus(census, noCells, placed, in extra);
        var index = BuildIndex(cellKey.ToString(), new WorldHeader(lowest, lowest, None, false), (domain, false), materials, census);
        var outcome = WaterStore.Write(_outDir, index, noCells, grid, placed, _options.Force);
        _log($"  Water: {placed.Count} placed ({census.PlacedHidden} initially hidden, {census.PlacedTilted} tilted), {materials.Count - 1} type(s), {census.PlacedTriangles} triangles; {(outcome == WaterWriteOutcome.Unchanged ? "unchanged" : "wrote")} {_outDir} ({sw.Elapsed.TotalSeconds:F1} s).");
        return new WorldspaceWaterResult { Index = index, Outcome = outcome, Cells = noCells, Placed = placed, Steps = steps, TypeGrid = grid, OutputDir = _outDir };
    }

    public static (WaterDomain Domain, float Lowest) PlacedDomain(IReadOnlyList<WaterPlaced> placed)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        float lowest = float.MaxValue;
        foreach (var t in placed.Select(p => p.Triangles))
        {
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                minX = Math.Min(minX, t[i]); maxX = Math.Max(maxX, t[i]);
                minY = Math.Min(minY, t[i + 1]); maxY = Math.Max(maxY, t[i + 1]);
                lowest = Math.Min(lowest, t[i + 2]);
            }
        }
        if (lowest == float.MaxValue) return (new WaterDomain(0, 0, 0, 0), 0f);
        int x0 = (int)Math.Floor(minX / WaterConstants.CellSizeFo4), x1 = (int)Math.Floor(maxX / WaterConstants.CellSizeFo4);
        int y0 = (int)Math.Floor(minY / WaterConstants.CellSizeFo4), y1 = (int)Math.Floor(maxY / WaterConstants.CellSizeFo4);
        return (new WaterDomain(x0, y0, x1 - x0 + 1, y1 - y0 + 1), lowest);
    }

    public static JObject? EffectRecord(WorldspacePlacedRow po, WaterEffectTemplateInfo template, bool enabled) =>
        WorldspaceWaterPlacedCollector.BuildEffectRecord(po, template, enabled);

    public static JObject? EffectGeometry(string kind, IReadOnlyList<WaterEffectSurface> surfaces) =>
        WorldspaceWaterPlacedCollector.BuildEffectGeometry(kind, surfaces);

    private WaterIndex BuildIndex(string scopeKey, WorldHeader world, (WaterDomain Domain, bool Skirt) area, List<WaterMaterial> materials, WaterCensus census)
    {
        var meshKey = _options.MeshKey?.Invoke();
        return new WaterIndex
        {
            Worldspace = scopeKey,
            SourceHash = _options.SourceHash ?? "",
            MeshPaths = meshKey?.Paths,
            MeshHash = meshKey?.Hash,
            OriginCellX = area.Domain.OriginCellX,
            OriginCellY = area.Domain.OriginCellY,
            WidthCells = area.Domain.WidthCells,
            HeightCells = area.Domain.HeightCells,
            DefaultHeight = world.DefaultHeight,
            DefaultLandHeight = world.DefaultLand,
            DefaultType = 0,
            SkirtCells = area.Skirt ? _options.SkirtCells : 0,
            SkirtHeight = world.DefaultHeight,
            Materials = materials,
            Census = census,
        };
    }

    private (List<WaterCell> Wet, Dictionary<(int X, int Y), float> Heights) EvaluateCells(WorldHeader world, Func<FormKey, int> typeIndex)
    {
        var wet = new List<WaterCell>();
        var heights = new Dictionary<(int X, int Y), float>();
        foreach (var ((x, y), row) in _winning.OrderBy(kv => kv.Key.Y).ThenBy(kv => kv.Key.X))
        {
            var cellWater = WorldspaceWater.LiveCellWater(row.Water, key => !string.IsNullOrEmpty(key.Plugin) && _doorway.WaterExists(key));
            _land.TryGetCell(x, y, out var land);
            var source = new WaterCellSource(x, y, CellWaterFlags.HasWater(row.Flags), CellWaterFlags.NoLodWater(row.Flags), row.WaterHeight, typeIndex(cellWater ?? world.DefaultType), cellWater is not null, land);
            heights[(x, y)] = WaterRules.EffectiveHeight(row.WaterHeight, world.DefaultHeight);
            if (WaterRules.Evaluate(source, world.DefaultHeight, world.DefaultLand) is { } w) wet.Add(w);
        }
        return (wet, heights);
    }

    private WorldHeader ReadWorld()
    {
        var ws = _doorway.ReadWorldspace(_worldspace) ?? throw new InvalidOperationException($"worldspace {_worldspace} does not resolve");
        var waterNode = ResolveWorld(_worldspace, CellWaterFlags.ParentUseWaterDataBit);
        var landNode = ResolveWorld(_worldspace, CellWaterFlags.ParentUseLandDataBit);
        return new WorldHeader(WorldspaceWater.DefaultHeight(landNode?.DefaultWaterHeight), _land.DefaultHeight, waterNode?.Water ?? None, ws.Parent is not null);
    }

    private WorldspaceRecordRow? ResolveWorld(FormKey start, ushort inheritBit) =>
        WorldspaceWater.Resolve<FormKey, WorldspaceRecordRow>(
            start,
            k => string.IsNullOrEmpty(k.Plugin) ? null : _doorway.ReadWorldspace(k),
            r => (r.Deleted, r.Parent, r.ParentFlags),
            inheritBit);

    private void CollectCells()
    {
        var top = _doorway.TopCellKey(_worldspace);
        _topCell = top ?? None;
        foreach (var row in _doorway.ListWorldspaceCells(_worldspace))
        {
            if (row.Grid is not { } pt || row.FormKey.Equals(top)) continue;
            _winning[(pt.X, pt.Y)] = row;
        }
    }

    private WaterDomain ComputeDomain()
    {
        if (_winning.Count == 0) return new WaterDomain(0, 0, 0, 0);
        int minX = _winning.Keys.Min(k => k.X), maxX = _winning.Keys.Max(k => k.X);
        int minY = _winning.Keys.Min(k => k.Y), maxY = _winning.Keys.Max(k => k.Y);
        return new WaterDomain(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private int FillSea(List<WaterCell> wet, Dictionary<(int X, int Y), WaterCell> wetByCell, Dictionary<(int X, int Y), float> heights, (WaterDomain Domain, float DefaultHeight) args)
    {
        var fill = WaterRules.SeaFill(args.Domain, _winning.Keys.ToHashSet(), wetByCell, args.DefaultHeight);
        foreach (var (x, y) in fill)
        {
            var cell = new WaterCell(x, y, args.DefaultHeight, 0, WaterCellFlags.NoLand | WaterCellFlags.Submerged);
            wet.Add(cell);
            wetByCell[(x, y)] = cell;
            heights[(x, y)] = args.DefaultHeight;
        }
        if (fill.Count > 0) wet.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        return fill.Count;
    }

    private static int AddKey(List<FormKey> keys, FormKey key) { keys.Add(key); return keys.Count - 1; }
}
