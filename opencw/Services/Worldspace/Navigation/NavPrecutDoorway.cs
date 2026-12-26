using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Navigation;

public static class NavPrecutDoorway
{
    private static readonly object BasesGate = new();
    private static readonly LoadSession.EnvStamp BasesStamp = new();
    private static HashSet<string> _bases = [];

    public static (float X, float Y) CellOrigin(RadicleEnvironment env, RadicleKey cell) =>
        env.Winner(cell) is { } record && env.Cell(record).Grid is { } grid
            ? (grid.X * Worldspace.WorldGrid.CellSizeFo4, grid.Y * Worldspace.WorldGrid.CellSizeFo4)
            : (0f, 0f);

    public static (float X, float Y, string Space, List<NavPrecutMesh> Meshes) Read(RecordSource records, RadicleKey cell, Action<string> warn)
    {
        var env = records.Environment;
        var reader = new RadicleRecordReader(records) { OnFailure = ex => warn($"[Nav] cell {cell}: navmesh precut records not read: {ex.Message}") };
        HashSet<string> bases;
        lock (BasesGate)
        {
            if (BasesStamp.Is(env)) bases = _bases;
            else
            {
                bases = NavPrecuts.WorkshopBases(reader);
                if (reader.FailureCount == 0)
                {
                    _bases = bases;
                    BasesStamp.Changed(env);
                }
            }
        }
        var (originX, originY) = CellOrigin(env, cell);
        var space = env.Winner(cell) is { } placedCell && env.Container(placedCell).Worldspace is { LocalId: not 0 } world ? world : cell;
        bool Cutting(RadicleKey reference) =>
            env.Winner(reference) is { } placed && !env.Info(placed).Deleted && NavPrecuts.Qualifies(reader, bases, RecordKey.Format(reference));
        var meshes = new List<NavPrecutMesh>();
        foreach (var child in env.CellChildren(cell))
        {
            try
            {
                var info = env.Info(child.Record);
                if (info.Signature == "NAVM" && env.Navmesh(child.Record) is { Precut.Count: > 0 } geometry
                    && NavPrecuts.Mesh(info.FormKey.ToString(), geometry, Cutting) is { } mesh) meshes.Add(mesh);
            }
            catch (RadicleException ex) { warn($"[Nav] cell {cell}: navmesh precuts not read: {ex.Message}"); }
        }
        return (originX, originY, RecordKey.Format(space), meshes);
    }

    public static NavmeshData? ReadEmbedded(RecordSource records, RadicleKey baseForm)
    {
        var env = records.Environment;
        return env.Winner(baseForm) is { } record && env.Info(record).Signature == "STAT" && env.StaticNavmesh(record) is { } geometry
            ? NavPrecuts.Embedded(RecordKey.Format(baseForm), geometry)
            : null;
    }
}
