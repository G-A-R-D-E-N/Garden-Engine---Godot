using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace OpenCommonwealth.UI.PipBoy;

internal static class MapTerrainReader
{
    private const float Dry = -1e9f;

    private readonly record struct TerrainFeaturePart(MapFeatureKind Kind, Radicle.Interop.Bounds Box, Radicle.Interop.StaticPlacement? Placed);

    public static MapTerrainRead? Read(string worldspaceKey, MapBounds bounds)
    {
        using var scope = new RecordReadScope();
        if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(worldspaceKey, out var key))
            return null;
        var info = WorldspaceService.GetWorldspaceInfo(key);
        var reader = new RadicleRecordReader(scope.Records);
        var (landDefault, waterDefault) = MapTerrainFacts.DefaultHeights(reader, worldspaceKey, info.DefaultLandHeight, info.DefaultWaterHeight);
        var field = WorldspaceService.ReadLandHeights(key, landDefault);
        if (field.CellCount == 0)
            return null;
        var grid = MapTerrain.Rasterise(bounds, TerrainLodConstants.SampleSpacingFo4, field.Sample);
        var image = Image.CreateFromData(grid.Width, grid.Height, false, Image.Format.Rf, MemoryMarshal.AsBytes(grid.Heights.AsSpan()).ToArray());
        image.Convert(Image.Format.Rh);
        var (west, north) = ((int)Math.Floor(grid.Rect.MinX / WorldMapFeed.CellSize), (int)Math.Floor(grid.Rect.MinY / WorldMapFeed.CellSize));
        var (wide, tall) = ((int)Math.Ceiling(grid.Rect.MaxX / WorldMapFeed.CellSize) - west, (int)Math.Ceiling(grid.Rect.MaxY / WorldMapFeed.CellSize) - north);
        var levels = new float[wide * tall];
        Array.Fill(levels, waterDefault);
        var env = scope.Records.Environment;
        var top = WorldspaceService.EffectiveTopCellKey(env, key);
        foreach (var record in env.WorldspaceCells(key))
        {
            var cell = env.Cell(record);
            var cellKey = env.Info(record).FormKey;
            var at = MapTerrainFacts.CellGrid(reader, RecordKey.Format(cellKey)) ?? (cell.Grid is { } typed ? (typed.X, typed.Y) : null);
            if (at is not { } gridAt || cellKey.Equals(top))
                continue;
            var (column, row) = (gridAt.X - west, -gridAt.Y - 1 - north);
            if (column >= 0 && column < wide && row >= 0 && row < tall)
                levels[row * wide + column] = MapTerrainFacts.CellWaterLevel(reader, RecordKey.Format(cellKey), cell.Flags, cell.WaterHeight, waterDefault, Dry);
        }
        var water = Image.CreateFromData(wide, tall, false, Image.Format.Rf, MemoryMarshal.AsBytes(levels.AsSpan()).ToArray());
        var cells = new Vector4((float)(grid.Rect.MinX / WorldMapFeed.CellSize - west) / wide, (float)(grid.Rect.MinY / WorldMapFeed.CellSize - north) / tall,
            (float)(grid.Rect.Width / WorldMapFeed.CellSize) / wide, (float)(grid.Rect.Height / WorldMapFeed.CellSize) / tall);
        var world = MapTerrainFacts.WorldspaceEditorId(reader, worldspaceKey) ?? info.EditorId;
        var ground = world is { Length: > 0 } editorId && TextureService.FindDataFile($"lodsettings\\{editorId}.lod") is { } file
            && LodTextureGrid.ParseLodSettings(file.Read()) is { } lod
            ? new MapGroundLayout(editorId, lod.OriginCellX, lod.OriginCellY, lod.MinSide, lod.MaxSide, TerrainLodConstants.LodTextureSize)
            : null;
        return new MapTerrainRead(image, grid.Rect, water, cells, ground, grid);
    }

    private sealed class FeatureScan(MapBounds bounds)
    {
        public MapBounds Bounds { get; } = bounds;
        public Dictionary<Radicle.Interop.FormKey, TerrainFeaturePart[]> Parts { get; } = new();
        public List<Vector2> Roads { get; } = new();
        public List<Vector2> Objects { get; } = new();
    }

    public static MapFeatureShapes? ReadFeatures(string worldspaceKey, MapBounds bounds)
    {
        var session = PlayRecordAccess.RecordSessionId;
        var cells = FeatureCells(worldspaceKey);
        if (cells is null)
            return null;
        var scan = new FeatureScan(bounds);
        EnableLinks? enabled = null;
        foreach (var cell in cells)
        {
            using var scope = new RecordReadScope();
            if (!PlayRecordAccess.HasRecords || PlayRecordAccess.RecordSessionId != session)
                return null;
            var env = scope.Records.Environment;
            var reader = new RadicleRecordReader(scope.Records);
            enabled ??= new EnableLinks(env);
            AppendCellFeatures(scope.Records, reader, enabled, cell, scan);
        }
        return new MapFeatureShapes(bounds, scan.Roads.Concat(scan.Objects).ToArray(),
            Enumerable.Repeat(Vector2.Zero, scan.Roads.Count).Concat(Enumerable.Repeat(Vector2.Right, scan.Objects.Count)).ToArray());
    }

    private static List<Radicle.Interop.FormKey>? FeatureCells(string worldspaceKey)
    {
        using var scope = new RecordReadScope();
        if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(worldspaceKey, out var key))
            return null;
        var env = scope.Records.Environment;
        var top = WorldspaceService.EffectiveTopCellKey(env, key);
        var cells = WorldspaceService.ExteriorGrid(env, key, top).Values.ToList();
        if (top is { } persistent)
            cells.Add(persistent);
        return cells;
    }

    private static void AppendCellFeatures(
        RecordSource records,
        IRecordReader reader,
        EnableLinks enabled,
        Radicle.Interop.FormKey cell,
        FeatureScan scan)
    {
        var env = records.Environment;
        var bounds = scan.Bounds;
        foreach (var child in env.CellChildren(cell))
        {
            var childId = RecordKey.Format(env.Info(child.Record).FormKey);
            if (reader.Signature(childId) != "REFR" || env.Info(child.Record).Deleted)
                continue;
            if (!TryReadPlaced(records, child.Record, out var placed))
                continue;
            if (placed.Base is not { } model || placed.Position is not { } at || placed.Rotation is not { } turn || placed.Primitive is not null)
                continue;
            if (at.X < bounds.MinX || at.X > bounds.MaxX || -at.Y < bounds.MinY || -at.Y > bounds.MaxY)
                continue;
            if (!scan.Parts.TryGetValue(model, out var found))
                scan.Parts[model] = found = FeatureParts(env, reader, model);
            if (found.Length == 0 || !enabled.InitiallyEnabled(child.Record))
                continue;
            AppendFeatureParts(found, placed, scan);
        }
    }

    private static bool TryReadPlaced(RecordSource records, Radicle.Interop.Record record, out Radicle.Interop.PlacedReference placed)
    {
        try
        {
            placed = records.Environment.PlacedReference(record);
            return true;
        }
        catch (Radicle.Interop.RadicleException e) when (e.Status == Radicle.Interop.Native.Status.ParseError)
        {
            placed = default!;
            return false;
        }
    }

    private static void AppendFeatureParts(
        TerrainFeaturePart[] found,
        Radicle.Interop.PlacedReference placed,
        FeatureScan scan)
    {
        var at = placed.Position!.Value;
        var turn = placed.Rotation!.Value;
        var bounds = scan.Bounds;
        var basis = CellTscnWriter.PlacementBasis(turn.X, turn.Y, turn.Z, placed.Scale ?? 1f);
        foreach (var part in found)
        {
            var (own, x, y) = (basis, (double)at.X, (double)at.Y);
            if (part.Placed is { } member)
            {
                var offset = basis * new Vector3(member.Position.X, member.Position.Z, -member.Position.Y);
                (own, x, y) = (basis * CellTscnWriter.PlacementBasis(member.Rotation.X, member.Rotation.Y, member.Rotation.Z, member.Scale), x + offset.X, y - offset.Z);
            }
            var box = part.Box;
            var corners = MapFeatures.Corners(x - bounds.MinX, y + bounds.MinY, (own.X.X, -own.X.Z), (-own.Z.X, own.Z.Z),
                Math.Min(box.MinX, box.MaxX), Math.Min(box.MinY, box.MaxY), Math.Max(box.MinX, box.MaxX), Math.Max(box.MinY, box.MaxY));
            var into = part.Kind == MapFeatureKind.Road ? scan.Roads : scan.Objects;
            foreach (var corner in new[] { 0, 1, 2, 0, 2, 3 })
                into.Add(new Vector2((float)corners[corner].X, (float)corners[corner].Y));
        }
    }

    private static TerrainFeaturePart[] FeatureParts(Radicle.Interop.RadicleEnvironment env, IRecordReader reader, Radicle.Interop.FormKey key)
    {
        if (env.Winner(key) is not { } record)
            return [];
        if (reader.Signature(RecordKey.Format(key)) != "SCOL")
            return PartOf(env, reader, record, null) is { } whole ? [whole] : [];
        var parts = new List<TerrainFeaturePart>();
        foreach (var part in env.StaticCollection(record))
            if (part.Static is { } piece && env.Winner(piece) is { } made)
                foreach (var placement in part.Placements)
                    if (PartOf(env, reader, made, placement) is { } member)
                        parts.Add(member);
        return parts.ToArray();
    }

    private static TerrainFeaturePart? PartOf(Radicle.Interop.RadicleEnvironment env, IRecordReader reader, Radicle.Interop.Record record, Radicle.Interop.StaticPlacement? placed)
    {
        var id = RecordKey.Format(env.Info(record).FormKey);
        var model = MapTerrainFacts.ModelPath(reader, id) ?? ModelPathResolver.PrimaryModelPath(env, record);
        return env.Info(record).Bounds is { } box && box != default
            && MapFeatures.Kind(model, DistantCoverageRecords.HasLodPaths(RadicleHlodRecordDoorway.Create(env), record)) is { } kind
            ? new TerrainFeaturePart(kind, box, placed)
            : null;
    }
}
