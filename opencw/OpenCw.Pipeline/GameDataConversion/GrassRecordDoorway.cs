using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record GrassRecordRow(string Id, string? ModelPath, Grass Data);

public sealed record LtexGrassRow(string LtexId, IReadOnlyList<GrassRecordRow> Grasses);

public readonly record struct LandscapeLayerRow(string? Texture, int Quadrant, bool IsBase, float[]? Alpha);

public sealed record WorldWaterHeader
{
    public bool Deleted { get; init; }
    public FormKey? Parent { get; init; }
    public ushort? ParentFlags { get; init; }
    public FormKey? Water { get; init; }
    public float? DefaultWaterHeight { get; init; }
    public byte? Flags { get; init; }
    public FormKey? LodWater { get; init; }
    public float? LodWaterHeight { get; init; }
}

public readonly record struct CellWaterHeader(ushort Flags, float? WaterHeight);

public interface IGrassRecordDoorway
{
    IReadOnlyList<LtexGrassRow> ReadLandscapeGrasses();

    WorldWaterHeader? ReadWorldWater(FormKey key);

    CellWaterHeader? ReadCellWater(FormKey key);

    List<(string FormKey, string? EditorId)> ListWorldspaces(Action<string>? onProgress = null);

    Dictionary<(int X, int Y), FormKey> ReadExteriorGrid(FormKey world);

    IReadOnlyList<LandscapeLayerRow>? ReadLandscapeLayers(FormKey cell);
}

public sealed class RadicleGrassRecordDoorway : IGrassRecordDoorway
{
    private readonly RadicleEnvironment _env;

    private RadicleGrassRecordDoorway(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
    }

    public static IGrassRecordDoorway Create(RadicleEnvironment env) => new RadicleGrassRecordDoorway(env);

    public IReadOnlyList<LtexGrassRow> ReadLandscapeGrasses()
    {
        var rows = new List<LtexGrassRow>();
        foreach (var record in _env.WinnersOf("LTEX"))
        {
            var grasses = ReadGrassesFor(record);
            if (grasses.Count > 0) rows.Add(new LtexGrassRow(_env.Info(record).FormKey.ToString(), grasses));
        }
        return rows;
    }

    private List<GrassRecordRow> ReadGrassesFor(Record ltex)
    {
        var grasses = new List<GrassRecordRow>();
        foreach (var key in _env.LandscapeGrasses(ltex))
        {
            if (key is not { } grasKey || _env.Winner(grasKey) is not { } gras) continue;
            if (_env.Info(gras).Signature != "GRAS" || _env.Grass(gras) is not { } data) continue;
            grasses.Add(new GrassRecordRow(grasKey.ToString(), _env.PrimaryModelPath(gras), data));
        }
        return grasses;
    }

    public WorldWaterHeader? ReadWorldWater(FormKey key)
    {
        if (string.IsNullOrEmpty(key.Plugin)) return null;
        if (_env.Winner(key) is not { } record) return null;
        var info = _env.Info(record);
        if (info.Signature != "WRLD") return null;
        var world = _env.Worldspace(record);
        return new WorldWaterHeader
        {
            Deleted = info.Deleted,
            Parent = world.Parent,
            ParentFlags = world.ParentFlags,
            Water = world.Water,
            DefaultWaterHeight = world.DefaultWaterHeight,
            Flags = world.Flags,
            LodWater = world.LodWater,
            LodWaterHeight = world.LodWaterHeight,
        };
    }

    public CellWaterHeader? ReadCellWater(FormKey key)
    {
        if (_env.Winner(key) is not { } record) return null;
        var info = _env.Cell(record);
        return new CellWaterHeader((ushort)(info.Flags ?? 0), info.WaterHeight);
    }

    public List<(string FormKey, string? EditorId)> ListWorldspaces(Action<string>? onProgress = null)
    {
        var worlds = _env.WinnersOf("WRLD")
            .Select(_env.Info)
            .Select(w => (Info: w, First: _env.Versions(w.FormKey)[0]))
            .ToList();
        var positions = new Dictionary<int, Dictionary<Record, int>>();
        (int, int) Position(Record first)
        {
            var plugin = _env.Info(first).PluginIndex;
            if (!positions.TryGetValue(plugin, out var order))
                positions[plugin] = order = _env.PluginRecords(plugin).Select((r, i) => (r, i)).ToDictionary(x => x.r, x => x.i);
            return (plugin, order[first]);
        }
        onProgress?.Invoke($"Found {worlds.Count} worldspaces.");
        return worlds.OrderBy(w => Position(w.First)).Select(w => (w.Info.FormKey.ToString(), w.Info.EditorId)).ToList();
    }

    public Dictionary<(int X, int Y), FormKey> ReadExteriorGrid(FormKey world)
    {
        FormKey? topCell = _env.WorldspaceTopCell(world) is { } top ? _env.Info(top).FormKey : null;
        var index = new Dictionary<(int X, int Y), FormKey>();
        foreach (var rec in _env.WorldspaceCells(world))
        {
            if (_env.Cell(rec).Grid is not { } pt) continue;
            var key = _env.Info(rec).FormKey;
            if (!key.Equals(topCell)) index[(pt.X, pt.Y)] = key;
        }
        return index;
    }

    public IReadOnlyList<LandscapeLayerRow>? ReadLandscapeLayers(FormKey cell)
    {
        if (_env.CellLandscape(cell) is not { } landRec || _env.LandscapeHeights(landRec)?.Heights == null)
            return null;
        return _env.LandscapeLayers(landRec)
            .Select(layer => new LandscapeLayerRow(layer.Texture?.ToString(), layer.Quadrant, layer.IsBase, layer.Alpha))
            .ToList();
    }
}
