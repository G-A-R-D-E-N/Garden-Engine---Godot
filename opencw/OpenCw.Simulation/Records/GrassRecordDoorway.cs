using System;
using System.Collections.Generic;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed record GrassRecordRow(string Id, string? ModelPath, Grass Data);

public sealed record LtexGrassRow(string LtexId, IReadOnlyList<GrassRecordRow> Grasses);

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
    IRecordReader Reader { get; }

    IReadOnlyList<LtexGrassRow> ReadLandscapeGrasses();

    WorldWaterHeader? ReadWorldWater(FormKey key);

    CellWaterHeader? ReadCellWater(FormKey key);
}

public sealed class RadicleGrassRecordDoorway : IGrassRecordDoorway
{
    private readonly RadicleEnvironment _env;
    private readonly RadicleRecordReader _reader;

    private RadicleGrassRecordDoorway(IRecordSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _env = source.Environment;
        _reader = new RadicleRecordReader(source);
    }

    public static IGrassRecordDoorway Create(IRecordSource source) => new RadicleGrassRecordDoorway(source);

    public IRecordReader Reader => _reader;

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
}
