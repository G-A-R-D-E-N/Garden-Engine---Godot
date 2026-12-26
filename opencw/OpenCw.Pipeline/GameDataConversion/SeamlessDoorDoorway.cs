using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Worldspace.Seamless;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public interface ISeamlessDoorDoorway
{
    List<SeamlessCensusCell> ReadDoorLinks(Action<string>? warn = null);
}

public static class SeamlessDoorDoorway
{
    public static string SanitizeNodeName(string value)
    {
        foreach (var c in "./:\"%@\\")
            value = value.Replace(c, '_');
        return value;
    }

    public static string WorldspaceDirName(string? editorId, string formKey) =>
        SanitizeNodeName(string.IsNullOrWhiteSpace(editorId) ? formKey : editorId);
}

public sealed class RadicleSeamlessDoorDoorway : ISeamlessDoorDoorway
{
    private const string DoorSignature = "DOOR";
    private const string ReferenceSignature = "REFR";
    private const string CellFlagsPath = "CELL\\Flags";
    private const string HiddenInteriorFlag = "Hidden from Interior Cell List";
    private const string ShowSkyFlag = "Show Sky";

    private static readonly ConcurrentDictionary<string, byte> MissingFlags = new(StringComparer.Ordinal);

    private readonly RadicleEnvironment _env;

    private RadicleSeamlessDoorDoorway(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
    }

    public static ISeamlessDoorDoorway Create(RadicleEnvironment env) => new RadicleSeamlessDoorDoorway(env);

    public List<SeamlessCensusCell> ReadDoorLinks(Action<string>? warn = null)
    {
        var worlds = new Dictionary<FormKey, string>();
        var cells = new List<SeamlessCensusCell>();
        foreach (var cellRecord in _env.InteriorCells())
        {
            var info = _env.Info(cellRecord);
            if (info.Deleted) continue;
            var links = new List<SeamlessCensusLink>();
            foreach (var child in _env.CellChildren(info.FormKey))
                if (Link(child.Record, worlds) is { } link) links.Add(link);
            if (links.Count > 0)
                cells.Add(new SeamlessCensusCell(info.FormKey.ToString(), info.EditorId ?? "", links,
                    CellHasFlag(cellRecord, HiddenInteriorFlag, warn), !CellHasFlag(cellRecord, ShowSkyFlag, warn)));
        }
        return cells;
    }

    private bool CellHasFlag(Record cell, string flag, Action<string>? warn)
    {
        if (RecordFieldSchemaEx.ValueOf("CELL", CellFlagsPath, flag) is not { } mask)
        {
            if (MissingFlags.TryAdd(flag, 0))
                warn?.Invoke($"[SeamlessDoorRecords] CELL schema is missing flag '{flag}' at '{CellFlagsPath}'; exclusion disabled.");
            return false;
        }
        return long.TryParse(_env.GetField(cell, CellFlagsPath), out var bits) && (bits & mask) != 0;
    }

    private SeamlessCensusLink? Link(Record record, Dictionary<FormKey, string> worlds)
    {
        if (Door(record, requireDoorBase: true) is not { Teleport: { } tel } inside) return null;
        if (!LoadOrderResolver.TryParseFormKey(tel.Door, out var destKey) || _env.Winner(destKey) is not { } dest) return null;
        if (_env.Container(dest).Worldspace is not { } world) return null;
        if (Door(dest, requireDoorBase: false) is not { } outside) return null;
        if (!worlds.TryGetValue(world, out var folder))
        {
            var editorId = _env.Winner(world) is { } found ? _env.Info(found).EditorId : null;
            worlds[world] = folder = SeamlessDoorDoorway.WorldspaceDirName(editorId, world.ToString());
        }
        return new SeamlessCensusLink(inside, outside, world.ToString(), folder);
    }

    private SeamlessCensusDoor? Door(Record record, bool requireDoorBase)
    {
        var info = _env.Info(record);
        if (info.Signature != ReferenceSignature || info.Deleted) return null;
        var placed = _env.PlacedReference(record);
        string? baseEditorId = null;
        string? baseSignature = null;
        if (placed.Base is { } baseKey && _env.Winner(baseKey) is { } baseRecord)
        {
            var baseInfo = _env.Info(baseRecord);
            baseEditorId = baseInfo.EditorId;
            baseSignature = baseInfo.Signature;
        }
        if (requireDoorBase && (baseSignature != DoorSignature || placed.Teleport?.Door is null)) return null;
        var teleport = placed.Teleport is { Door: { } door } t
            ? new SeamlessCensusTeleport(door.ToString(), Vec(t.Position), Vec(t.Rotation))
            : null;
        return new SeamlessCensusDoor(info.FormKey.ToString(), LoadOrderKey(info.FormKey), Vec(placed.Position), Vec(placed.Rotation),
            baseEditorId, teleport);
    }

    private long LoadOrderKey(FormKey key) =>
        ((long)(_env.FindPlugin(key.Plugin) ?? 0xFF) << 24) | key.LocalId;

    private static double[] Vec(Vector3? v) => v is { } x ? [x.X, x.Y, x.Z] : [0.0, 0.0, 0.0];

    private static double[] Vec(Vector3 v) => [v.X, v.Y, v.Z];
}
