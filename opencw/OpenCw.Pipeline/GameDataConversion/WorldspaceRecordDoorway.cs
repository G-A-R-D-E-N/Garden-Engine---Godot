using System.Globalization;
using OpenCommonwealth.Services.Lighting.Weather;
using Radicle.Interop;
using LandLayer = OpenCommonwealth.Services.Terrain.LandLayer;
using LandLayers = OpenCommonwealth.Services.Terrain.LandLayers;
using RadicleLandscape = Radicle.Interop.Landscape;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record WorldspaceRecordRow
{
    public required FormKey FormKey { get; init; }
    public string? EditorId { get; init; }
    public string? Name { get; init; }
    public bool Deleted { get; init; }
    public string? PluginName { get; init; }
    public FormKey? Parent { get; init; }
    public ushort? ParentFlags { get; init; }
    public FormKey? Water { get; init; }
    public float? DefaultLandHeight { get; init; }
    public float? DefaultWaterHeight { get; init; }
    public byte Flags { get; init; }
    public (float X, float Y) BoundsMin { get; init; }
    public (float X, float Y) BoundsMax { get; init; }
    public double[]? ParentOffset { get; init; }
    public double[]? LodObjectDistancesFo4 { get; init; }
    public double[]? LodTreeDistancesFo4 { get; init; }
    public double LodFadeWidthFo4 { get; init; }
    public double LodFadeFraction { get; init; } = Hlod.ObjectTreeLodPolicy.DefaultFadeFraction;
}

public sealed record WorldspaceCellRow(
    FormKey FormKey,
    string? EditorId,
    string? PluginName,
    (int X, int Y)? Grid,
    ushort Flags,
    float? WaterHeight,
    FormKey? Water);

public sealed record WorldspacePlacedRow
{
    public required FormKey FormKey { get; init; }
    public string Signature { get; init; } = "";
    public bool Deleted { get; init; }
    public uint RecordFlags { get; init; }
    public FormKey? Base { get; init; }
    public (float X, float Y, float Z)? Position { get; init; }
    public (float X, float Y, float Z)? Rotation { get; init; }
    public float? Scale { get; init; }
    public FormKey? EnableParent { get; init; }
    public uint EnableParentFlags { get; init; }
    public FormKey[] LinkedKeywords { get; init; } = [];
}

public sealed record WorldspaceClimateRow
{
    public required FormKey WorldspaceFormKey { get; init; }
    public string WorldspaceEditorId { get; init; } = "";
    public required FormKey ClimateFormKey { get; init; }
    public string ClimateEditorId { get; init; } = "";
    public ClimateTiming? Timing { get; init; }
    public IReadOnlyList<(FormKey? Weather, int Chance, FormKey? Global)> Weathers { get; init; } = [];
}

public sealed record WorldspaceWeatherRow
{
    public required FormKey FormKey { get; init; }
    public string EditorId { get; init; } = "";
    public required Radicle.Interop.Weather Data { get; init; }
    public Func<float?> ReadVolatility { get; init; } = static () => null;
    public string Precipitation { get; init; } = "";
    public string[] ThunderSoundLinks { get; init; } = [];
    public string[] ImageSpaceLinks { get; init; } = [];
    public float[] ImageSpaceGrades { get; init; } = new float[ClimateDataPrep.TimeSlots * ClimateDataPrep.ImageSpaceGradeFields];
    public string[] ImageSpaceLuts { get; init; } = new string[ClimateDataPrep.TimeSlots];
    public string[] RadiationSpellLinks { get; init; } = [];
}

public sealed record WorldspaceWaterVisualRow
{
    public required FormKey FormKey { get; init; }
    public string? EditorId { get; init; }
    public required Radicle.Interop.Water Data { get; init; }
}

public sealed record LandscapeTextureRow(string? EditorId, string? Diffuse, string? Normal, string? Material);

public interface ITerrainRecordDoorway
{
    IReadOnlyList<string> LoadOrder { get; }
    LandscapeTextureRow? ReadLandscapeTexture(string ltexFormKey);
    RadicleRecord? CellLandscape(FormKey cellKey);
    List<LandLayer>? ReadLandLayers(RadicleRecord land);
    RadicleLandscape ReadLandscape(RadicleRecord land);
    IReadOnlyList<(string Plugin, RadicleRecord Land)> LandVersions(RadicleRecord land);
    (string Name, long Size, long LastWriteUtcTicks) PluginStampOf(RadicleRecord record);
}

public interface IWorldspaceRecordDoorway : ITerrainRecordDoorway
{
    string PluginsHash { get; }
    FormKey? ResolveWorldspace(string idOrEditorId);
    List<(FormKey FormKey, string? EditorId)> ListWorldspaces();
    WorldspaceRecordRow? ReadWorldspace(FormKey key);
    FormKey? TopCellKey(FormKey worldspaceKey);
    List<WorldspaceCellRow> ListWorldspaceCells(FormKey worldspaceKey);
    WorldspaceCellRow? ReadCell(FormKey cellKey);
    float[]? ReadLandscapeHeights(FormKey cellKey);
    IReadOnlyList<WorldspacePlacedRow> ReadCellChildren(FormKey cellKey);
    WorldspacePlacedRow? ReadPlacedReference(FormKey formKey);
    (FormKey WaterType, string Model)? ReadWaterActivator(FormKey baseKey);
    string? ReadPrimaryModelPath(FormKey baseKey);
    FormKey? FindEditorId(string editorId, string signature);
    WorldspaceClimateRow? ReadEffectiveClimate(FormKey worldspaceKey);
    WorldspaceWeatherRow? ReadWeather(FormKey weatherKey);
    double? ReadConstantGlobal(FormKey globalKey);
    WorldspaceWaterVisualRow? ReadWater(FormKey waterKey);
    bool WaterExists(FormKey waterKey);
    IReadOnlyList<string> CollectWorldspaceModelPaths(FormKey worldspaceKey, IEnumerable<FormKey> cellKeys);
}

public sealed class RadicleWorldspaceRecordDoorway : IWorldspaceRecordDoorway
{
    private static readonly string[] ObjectLodFields =
    [
        "WRLD\\ObjectLOD0", "WRLD\\ObjectLOD1", "WRLD\\ObjectLOD2", "WRLD\\ObjectLOD3",
        "WRLD\\ObjectLod0", "WRLD\\ObjectLod1", "WRLD\\ObjectLod2", "WRLD\\ObjectLod3",
        "WRLD\\LodObjectDistance0", "WRLD\\LodObjectDistance1", "WRLD\\LodObjectDistance2", "WRLD\\LodObjectDistance3",
    ];

    private static readonly string[] TreeLodFields =
    [
        "WRLD\\TreeLOD0", "WRLD\\TreeLOD1", "WRLD\\TreeLOD2", "WRLD\\TreeLOD3",
        "WRLD\\TreeLod0", "WRLD\\TreeLod1", "WRLD\\TreeLod2", "WRLD\\TreeLod3",
        "WRLD\\LodTreeDistance0", "WRLD\\LodTreeDistance1", "WRLD\\LodTreeDistance2", "WRLD\\LodTreeDistance3",
    ];

    private readonly RadicleEnvironment _env;

    private RadicleWorldspaceRecordDoorway(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
    }

    public static IWorldspaceRecordDoorway Create(RadicleEnvironment env) => new RadicleWorldspaceRecordDoorway(env);

    public IReadOnlyList<string> LoadOrder => _env.Plugins.Select(p => p.Filename).ToArray();

    public LandscapeTextureRow? ReadLandscapeTexture(string ltexFormKey)
    {
        if (!LoadOrderResolver.TryParseFormKey(ltexFormKey, out var fk) || _env.Winner(fk) is not { } ltex
            || _env.Info(ltex).Signature != "LTEX"
            || _env.LandscapeTextureSet(ltex) is not { } setKey || _env.Winner(setKey) is not { } setRecord
            || _env.Info(setRecord).Signature != "TXST")
            return null;
        var txst = _env.TextureSet(setRecord);
        return new(_env.Info(ltex).EditorId, txst.Textures[0], txst.Textures[1], txst.Material);
    }

    public RadicleRecord? CellLandscape(FormKey cellKey) => _env.CellLandscape(cellKey);

    public List<LandLayer>? ReadLandLayers(RadicleRecord land)
    {
        if (_env.LandscapeHeights(land) == null) return null;
        var layers = new List<LandLayer>();
        foreach (var layer in _env.LandscapeLayers(land))
            layers.Add(new LandLayer(layer.Texture?.ToString(), layer.Quadrant, layer.IsBase, LandLayers.ToGrid(layer.Alpha)));
        return layers;
    }

    public RadicleLandscape ReadLandscape(RadicleRecord land) => _env.Landscape(land);

    public IReadOnlyList<(string Plugin, RadicleRecord Land)> LandVersions(RadicleRecord land) =>
        _env.Versions(_env.Info(land).FormKey)
            .Select(v => (_env.Plugins[_env.Info(v).PluginIndex].Filename, v)).ToList();

    public (string Name, long Size, long LastWriteUtcTicks) PluginStampOf(RadicleRecord record)
    {
        var plugin = _env.Plugins[_env.Info(record).PluginIndex];
        return PluginStamp.Stat(plugin.Filename, plugin.Path);
    }

    public string PluginsHash =>
        PluginStamp.PluginsHash(_env.Plugins.Select(p => PluginStamp.Stat(p.Filename, p.Path)));

    public FormKey? ResolveWorldspace(string idOrEditorId)
    {
        if (string.IsNullOrWhiteSpace(idOrEditorId)) return null;
        string id = idOrEditorId.Trim();
        if (LoadOrderResolver.TryParseFormKey(id, out var parsed)) return parsed;
        return _env.FindEditorId(id, "WRLD") is { } rec ? _env.Info(rec).FormKey : null;
    }

    public List<(FormKey FormKey, string? EditorId)> ListWorldspaces()
    {
        var list = new List<(FormKey, string?)>();
        foreach (var rec in _env.WinnersOf("WRLD"))
        {
            var info = _env.Info(rec);
            if (!info.Deleted) list.Add((info.FormKey, info.EditorId));
        }
        return list;
    }

    public WorldspaceRecordRow? ReadWorldspace(FormKey key)
    {
        if (Winner(key, "WRLD") is not { } rec) return null;
        var info = _env.Info(rec);
        var ws = _env.Worldspace(rec);
        float fadeMult = (float)(FieldNumber(rec, "WRLD\\LODFadeOutMult") ?? 0);
        return new WorldspaceRecordRow
        {
            FormKey = info.FormKey,
            EditorId = info.EditorId,
            Name = SafeField(rec, "WRLD\\Name"),
            Deleted = info.Deleted,
            PluginName = _env.Plugins[info.PluginIndex].Filename,
            Parent = ws.Parent,
            ParentFlags = ws.ParentFlags,
            Water = ws.Water,
            DefaultLandHeight = ws.DefaultLandHeight,
            DefaultWaterHeight = ws.DefaultWaterHeight,
            Flags = ws.Flags ?? 0,
            BoundsMin = ws.BoundsMin is { } min ? (min.X, min.Y) : default,
            BoundsMax = ws.BoundsMax is { } max ? (max.X, max.Y) : default,
            ParentOffset = ReadParentOffset(rec),
            LodObjectDistancesFo4 = FieldDistances(rec, ObjectLodFields),
            LodTreeDistancesFo4 = FieldDistances(rec, TreeLodFields),
            LodFadeWidthFo4 = FieldNumber(rec, "WRLD\\LODFadeOutWidth") ?? 0,
            LodFadeFraction = fadeMult > 0f && fadeMult < 1f ? fadeMult : Hlod.ObjectTreeLodPolicy.DefaultFadeFraction,
        };
    }

    public FormKey? TopCellKey(FormKey worldspaceKey) =>
        _env.WorldspaceTopCell(worldspaceKey) is { } top ? _env.Info(top).FormKey : null;

    public List<WorldspaceCellRow> ListWorldspaceCells(FormKey worldspaceKey) =>
        _env.WorldspaceCells(worldspaceKey).Select(ToCellRow).ToList();

    public WorldspaceCellRow? ReadCell(FormKey cellKey) =>
        Winner(cellKey, "CELL") is { } rec ? ToCellRow(rec) : null;

    public float[]? ReadLandscapeHeights(FormKey cellKey) =>
        _env.CellLandscape(cellKey) is { } landRec && _env.LandscapeHeights(landRec) is { } elev ? elev.Heights : null;

    public IReadOnlyList<WorldspacePlacedRow> ReadCellChildren(FormKey cellKey)
    {
        if (string.IsNullOrEmpty(cellKey.Plugin)) return [];
        var list = new List<WorldspacePlacedRow>();
        foreach (var record in PlacedChildren(cellKey))
            list.Add(ToPlacedRow(record));
        return list;
    }

    public WorldspacePlacedRow? ReadPlacedReference(FormKey formKey) =>
        !string.IsNullOrEmpty(formKey.Plugin) && _env.Winner(formKey) is { } rec && IsPlaced(rec) ? ToPlacedRow(rec) : null;

    public (FormKey WaterType, string Model)? ReadWaterActivator(FormKey baseKey)
    {
        if (Winner(baseKey, "ACTI") is not { } acti) return null;
        string? text = _env.GetField(acti, "ACTI\\WaterType");
        if (string.IsNullOrEmpty(text) || !LoadOrderResolver.TryParseFormKey(text, out var wt)) return null;
        return (wt, ModelPathResolver.PrimaryModelPath(_env, acti) ?? "");
    }

    public string? ReadPrimaryModelPath(FormKey baseKey) =>
        !string.IsNullOrEmpty(baseKey.Plugin) && _env.Winner(baseKey) is { } rec
            ? ModelPathResolver.PrimaryModelPath(_env, rec)
            : null;

    public FormKey? FindEditorId(string editorId, string signature) =>
        _env.FindEditorId(editorId, signature) is { } rec ? _env.Info(rec).FormKey : null;

    public WorldspaceClimateRow? ReadEffectiveClimate(FormKey worldspaceKey)
    {
        if (Winner(worldspaceKey, "WRLD") is not { } world) return null;
        if (_env.EffectiveClimate(world) is not { } climateRec) return null;
        var worldInfo = _env.Info(world);
        var climateInfo = _env.Info(climateRec);
        var decoded = _env.Climate(climateRec);
        return new WorldspaceClimateRow
        {
            WorldspaceFormKey = worldInfo.FormKey,
            WorldspaceEditorId = worldInfo.EditorId ?? "",
            ClimateFormKey = climateInfo.FormKey,
            ClimateEditorId = climateInfo.EditorId ?? "",
            Timing = decoded.Timing,
            Weathers = decoded.Weathers.Select(e => (e.Weather, e.Chance, e.Global)).ToArray(),
        };
    }

    public WorldspaceWeatherRow? ReadWeather(FormKey weatherKey)
    {
        if (Winner(weatherKey, "WTHR") is not { } rec) return null;
        var info = _env.Info(rec);
        var links = _env.FormLinks(rec).ToArray();
        var imageSpaces = ReadImageSpaces(rec, links);
        return new WorldspaceWeatherRow
        {
            FormKey = info.FormKey,
            EditorId = info.EditorId ?? "",
            Data = _env.Weather(rec),
            ReadVolatility = () => _env.WeatherVolatilityMult(rec),
            Precipitation = ClimateDataPrep.PrecipitationId(links),
            ThunderSoundLinks = LinkKeys(rec, links, RadstormWeatherHazard.ThunderSoundSignature),
            ImageSpaceLinks = LinkKeys(rec, links, RadstormWeatherHazard.ImageSpaceSignature),
            ImageSpaceGrades = imageSpaces.Grades,
            ImageSpaceLuts = imageSpaces.Luts,
            RadiationSpellLinks = LinkKeys(rec, links, RadstormWeatherHazard.RadiationSpellSignature),
        };
    }

    private (float[] Grades, string[] Luts) ReadImageSpaces(Record rec, RecordFormLink[] links)
    {
        var grades = new float[ClimateDataPrep.TimeSlots * ClimateDataPrep.ImageSpaceGradeFields];
        var luts = new string[ClimateDataPrep.TimeSlots];
        ClimateDataPrep.FillNeutralImageSpaceGrades(grades);
        try
        {
            FormKey?[] keys = new FormKey?[ClimateDataPrep.TimeSlots];
            int count = 0;
            foreach (var link in links)
            {
                if (link is not (var signature, _, var offset, var raw, _) || signature != ClimateDataPrep.ImageSpaceLinkSignature) continue;
                int slot = (int)offset / 4;
                if ((uint)slot >= (uint)keys.Length) continue;
                count = Math.Max(count, slot + 1);
                if (raw != 0) keys[slot] = _env.ResolveFormId(rec, raw);
            }
            keys = ExpandImageSpaceKeys(keys, count);
            for (int slot = 0; slot < keys.Length; slot++)
                ReadImageSpaceSlot(keys[slot], grades, luts, slot);
        }
        catch (RadicleException)
        {
            return (grades, luts);
        }
        return (grades, luts);
    }

    private static FormKey?[] ExpandImageSpaceKeys(FormKey?[] keys, int count)
    {
        if (count != 4) return keys;
        int[] fallback = [0, 1, 2, 3, 0, 0, 2, 2];
        var expanded = new FormKey?[ClimateDataPrep.TimeSlots];
        for (int slot = 0; slot < expanded.Length; slot++) expanded[slot] = keys[fallback[slot]];
        return expanded;
    }

    private void ReadImageSpaceSlot(FormKey? key, float[] grades, string[] luts, int slot)
    {
        if (key is not { } formKey || _env.Winner(formKey) is not { } rec) return;
        int at = slot * ClimateDataPrep.ImageSpaceGradeFields;
        for (int i = 0; i < ClimateDataPrep.ImageSpaceGradeFields; i++)
        {
            float value = ParseFloat(SafeField(rec, ClimateDataPrep.ImageSpaceGradePaths[i])) ?? float.NaN;
            grades[at + i] = !float.IsFinite(value) && i < 7 ? ClimateDataPrep.NeutralImageSpaceGrade[i] : value;
        }
        string? lut = SafeField(rec, ClimateDataPrep.ImageSpaceGradePaths[ClimateDataPrep.ImageSpaceGradeFields]);
        luts[slot] = string.IsNullOrWhiteSpace(lut) ? "" : lut.Trim();
    }

    public double? ReadConstantGlobal(FormKey globalKey)
    {
        try { return Winner(globalKey, "GLOB") is { } rec ? _env.GlobalValue(rec, constantOnly: true).Value : null; }
        catch (RadicleException) { return null; }
    }

    public WorldspaceWaterVisualRow? ReadWater(FormKey waterKey)
    {
        if (Winner(waterKey, "WATR") is not { } rec) return null;
        var info = _env.Info(rec);
        if (info.Deleted) return null;
        return new WorldspaceWaterVisualRow { FormKey = info.FormKey, EditorId = info.EditorId, Data = _env.Water(rec) };
    }

    public bool WaterExists(FormKey waterKey) => Winner(waterKey, "WATR") is { } rec && !_env.Info(rec).Deleted;

    public IReadOnlyList<string> CollectWorldspaceModelPaths(FormKey worldspaceKey, IEnumerable<FormKey> cellKeys)
    {
        var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenBases = new HashSet<FormKey>();
        void ScanCell(FormKey cellKey)
        {
            if (string.IsNullOrEmpty(cellKey.Plugin)) return;
            foreach (var record in PlacedChildren(cellKey))
                AddBaseModel(record, seenBases, paths);
        }
        if (TopCellKey(worldspaceKey) is { } top) ScanCell(top);
        foreach (var cellKey in cellKeys) ScanCell(cellKey);
        return paths.ToArray();
    }

    private IEnumerable<Record> PlacedChildren(FormKey cellKey) =>
        _env.CellChildren(cellKey).Select(child => child.Record).Where(IsPlaced);

    private bool IsPlaced(Record record) => RecordVocabulary.IsPlaced(_env.Info(record).Signature);

    private void AddBaseModel(Record placed, HashSet<FormKey> seenBases, SortedSet<string> paths)
    {
        var po = _env.PlacedReference(placed);
        if (po.Base is not { } baseKey || !seenBases.Add(baseKey)) return;
        string? model = ReadPrimaryModelPath(baseKey);
        if (!string.IsNullOrWhiteSpace(model) && ModelPathResolver.IsNif(model))
            paths.Add(model);
    }

    private WorldspaceCellRow ToCellRow(Record rec)
    {
        var info = _env.Info(rec);
        var cell = _env.Cell(rec);
        return new WorldspaceCellRow(
            info.FormKey,
            info.EditorId,
            _env.Plugins[info.PluginIndex].Filename,
            cell.Grid is { } pt ? (pt.X, pt.Y) : null,
            (ushort)(cell.Flags ?? 0),
            cell.WaterHeight,
            cell.Water);
    }

    private WorldspacePlacedRow ToPlacedRow(Record rec)
    {
        var info = _env.Info(rec);
        var po = _env.PlacedReference(rec);
        return new WorldspacePlacedRow
        {
            FormKey = info.FormKey,
            Signature = po.Signature,
            Deleted = info.Deleted,
            RecordFlags = info.RecordFlags,
            Base = po.Base,
            Position = po.Position is { } p ? (p.X, p.Y, p.Z) : null,
            Rotation = po.Rotation is { } r ? (r.X, r.Y, r.Z) : null,
            Scale = po.Scale,
            EnableParent = po.EnableParent,
            EnableParentFlags = po.EnableParentFlags ?? 0,
            LinkedKeywords = po.LinkedReferences.Where(l => l.Keyword is { }).Select(l => l.Keyword!.Value).ToArray(),
        };
    }

    private string[] LinkKeys(Record record, RecordFormLink[] links, string signature)
    {
        try
        {
            var keys = new List<string>();
            foreach (var link in links)
            {
                if (link is not (var sig, _, _, var raw, _) || sig != signature || raw == 0) continue;
                string? resolved = _env.ResolveFormId(record, raw)?.ToString();
                if (!string.IsNullOrEmpty(resolved)) keys.Add(resolved);
            }
            return keys.ToArray();
        }
        catch (RadicleException) { return []; }
    }

    private double[]? ReadParentOffset(Record rec)
    {
        float? x = ParseFloat(SafeField(rec, "WRLD\\MapCellOffsetX"));
        float? y = ParseFloat(SafeField(rec, "WRLD\\MapCellOffsetY"));
        float? z = ParseFloat(SafeField(rec, "WRLD\\MapCellOffsetZ"));
        if (x is not { } ox || y is not { } oy || z is not { } oz) return null;
        double[] offset = [ox, oy, oz];
        return offset.All(v => v == 0.0) ? null : offset;
    }

    private double[]? FieldDistances(Record rec, IReadOnlyList<string> fields)
    {
        var values = fields.Select(f => FieldNumber(rec, f)).Where(v => v is > 0).Select(v => v!.Value).OrderBy(v => v).Distinct().ToArray();
        return values.Length > 0 ? values : null;
    }

    private double? FieldNumber(Record rec, string field) =>
        SafeField(rec, field) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null;

    private static float? ParseFloat(string? text) =>
        text != null && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : null;

    private string? SafeField(Record rec, string field)
    {
        try { return _env.GetField(rec, field); }
        catch (RadicleException) { return null; }
    }

    private Record? Winner(FormKey key, string signature) =>
        !string.IsNullOrEmpty(key.Plugin) && _env.Winner(key) is { } rec && _env.Info(rec).Signature == signature ? rec : null;
}
