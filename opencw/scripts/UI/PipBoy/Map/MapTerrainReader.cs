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
        var env = GameLoader.Records.Environment;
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

    public static MapFeatureShapes? ReadFeatures(string worldspaceKey, MapBounds bounds)
    {
        var session = PlayRecordAccess.RecordSessionId;
        List<Radicle.Interop.FormKey> cells;
        using (new RecordReadScope())
        {
            if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(worldspaceKey, out var key))
                return null;
            var env = GameLoader.Records.Environment;
            var top = WorldspaceService.EffectiveTopCellKey(env, key);
            cells = WorldspaceService.ExteriorGrid(env, key, top).Values.ToList();
            if (top is { } persistent)
                cells.Add(persistent);
        }
        var parts = new Dictionary<Radicle.Interop.FormKey, TerrainFeaturePart[]>();
        var roads = new List<Vector2>();
        var objects = new List<Vector2>();
        EnableLinks? enabled = null;
        foreach (var cell in cells)
        {
            using var scope = new RecordReadScope();
            if (!PlayRecordAccess.HasRecords || PlayRecordAccess.RecordSessionId != session)
                return null;
            var env = GameLoader.Records.Environment;
            var reader = new RadicleRecordReader(GameLoader.Records);
            enabled ??= new EnableLinks(env);
            foreach (var child in env.CellChildren(cell))
            {
                var childId = RecordKey.Format(env.Info(child.Record).FormKey);
                if (reader.Signature(childId) != "REFR" || env.Info(child.Record).Deleted)
                    continue;
                Radicle.Interop.PlacedReference placed;
                try
                {
                    placed = env.PlacedReference(child.Record);
                }
                catch (Radicle.Interop.RadicleException e) when (e.Status == Radicle.Interop.Native.Status.ParseError)
                {
                    continue;
                }
                if (placed.Base is not { } model || placed.Position is not { } at || placed.Rotation is not { } turn || placed.Primitive is not null
                    || at.X < bounds.MinX || at.X > bounds.MaxX || -at.Y < bounds.MinY || -at.Y > bounds.MaxY)
                    continue;
                if (!parts.TryGetValue(model, out var found))
                    parts[model] = found = FeatureParts(env, reader, model);
                if (found.Length == 0 || !enabled.InitiallyEnabled(child.Record))
                    continue;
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
                    var into = part.Kind == MapFeatureKind.Road ? roads : objects;
                    foreach (var corner in new[] { 0, 1, 2, 0, 2, 3 })
                        into.Add(new Vector2((float)corners[corner].X, (float)corners[corner].Y));
                }
            }
        }
        return new MapFeatureShapes(bounds, roads.Concat(objects).ToArray(), Enumerable.Repeat(Vector2.Zero, roads.Count).Concat(Enumerable.Repeat(Vector2.Right, objects.Count)).ToArray());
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
            && MapFeatures.Kind(model, DistantCoverageRecords.HasLodPaths(env, record)) is { } kind
            ? new TerrainFeaturePart(kind, box, placed)
            : null;
    }
}
