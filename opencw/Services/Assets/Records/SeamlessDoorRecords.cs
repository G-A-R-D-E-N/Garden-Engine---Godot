using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Worldspace.Seamless;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleKey = Radicle.Interop.FormKey;
using RadicleRecord = Radicle.Interop.Record;
using RadicleVector = Radicle.Interop.Vector3;

namespace OpenCommonwealth.Services;

public static class SeamlessDoorRecords
{
    private const string DoorSignature = "DOOR";
    private const string ReferenceSignature = "REFR";
    private const string CellFlagsPath = "CELL\\Flags";
    private const string HiddenInteriorFlag = "Hidden from Interior Cell List";
    private const string ShowSkyFlag = "Show Sky";

    private static readonly ConcurrentDictionary<string, byte> MissingFlags = new(StringComparer.Ordinal);

    // Flag masks come from the CELL schema by name; warn once if the schema lacks an expected flag.
    private static bool CellHasFlag(RadicleEnvironment env, RadicleRecord cell, string flag)
    {
        if (Radicle.Interop.RecordFieldSchemaEx.ValueOf("CELL", CellFlagsPath, flag) is not { } mask)
        {
            if (MissingFlags.TryAdd(flag, 0))
                GardenLog.Warn($"[SeamlessDoorRecords] CELL schema is missing flag '{flag}' at '{CellFlagsPath}'; exclusion disabled.");
            return false;
        }
        return long.TryParse(env.GetField(cell, CellFlagsPath), out var bits) && (bits & mask) != 0;
    }

    public static List<SeamlessCensusCell>? ReadDoorLinks()
    {
        if (GameLoader.Environment is not { } env) return null;
        var worlds = new Dictionary<RadicleKey, string>();
        var cells = new List<SeamlessCensusCell>();
        foreach (var cellRecord in env.InteriorCells())
        {
            var info = env.Info(cellRecord);
            if (info.Deleted) continue;
            var links = new List<SeamlessCensusLink>();
            foreach (var child in env.CellChildren(info.FormKey))
                if (Link(env, child.Record, worlds) is { } link) links.Add(link);
            if (links.Count > 0)
                cells.Add(new SeamlessCensusCell(info.FormKey.ToString(), info.EditorId ?? "", links,
                    CellHasFlag(env, cellRecord, HiddenInteriorFlag), !CellHasFlag(env, cellRecord, ShowSkyFlag)));
        }
        return cells;
    }

    private static SeamlessCensusLink? Link(RadicleEnvironment env, RadicleRecord record, Dictionary<RadicleKey, string> worlds)
    {
        if (Door(env, record, requireDoorBase: true) is not { Teleport: { } tel } inside) return null;
        if (!GameLoader.TryParseKey(tel.Door, out var destKey) || env.Winner(destKey) is not { } dest) return null;
        if (env.Container(dest).Worldspace is not { } world) return null;
        if (Door(env, dest, requireDoorBase: false) is not { } outside) return null;
        if (!worlds.TryGetValue(world, out var folder))
        {
            var editorId = env.Winner(world) is { } found ? env.Info(found).EditorId : null;
            worlds[world] = folder = WorldspaceCellCompiler.WorldspaceDirName(editorId, world.ToString());
        }
        return new SeamlessCensusLink(inside, outside, world.ToString(), folder);
    }

    private static SeamlessCensusDoor? Door(RadicleEnvironment env, RadicleRecord record, bool requireDoorBase)
    {
        var info = env.Info(record);
        if (info.Signature != ReferenceSignature || info.Deleted) return null;
        var placed = env.PlacedReference(record);
        string? baseEditorId = null;
        string? baseSignature = null;
        if (placed.Base is { } baseKey && env.Winner(baseKey) is { } baseRecord)
        {
            var baseInfo = env.Info(baseRecord);
            baseEditorId = baseInfo.EditorId;
            baseSignature = baseInfo.Signature;
        }
        if (requireDoorBase && (baseSignature != DoorSignature || placed.Teleport?.Door is null)) return null;
        var teleport = placed.Teleport is { Door: { } door } t
            ? new SeamlessCensusTeleport(door.ToString(), Vec(t.Position), Vec(t.Rotation))
            : null;
        return new SeamlessCensusDoor(info.FormKey.ToString(), LoadOrderKey(env, info.FormKey), Vec(placed.Position), Vec(placed.Rotation),
            baseEditorId, teleport);
    }

    private static long LoadOrderKey(RadicleEnvironment env, RadicleKey key) =>
        ((long)(env.FindPlugin(key.Plugin) ?? 0xFF) << 24) | key.LocalId;

    private static double[] Vec(RadicleVector? v) => v is { } x ? [x.X, x.Y, x.Z] : [0.0, 0.0, 0.0];

    private static double[] Vec(RadicleVector v) => [v.X, v.Y, v.Z];
}
