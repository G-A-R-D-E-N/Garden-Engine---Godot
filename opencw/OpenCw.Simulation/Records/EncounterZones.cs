using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using OpenCommonwealth.Services.Terrain;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public static class EncounterZones
{
    private static readonly ConditionalWeakTable<RadicleEnvironment, Cache> Caches = new();

    public static FormKey? Of(RadicleEnvironment env, Record record)
    {
        ArgumentNullException.ThrowIfNull(env);
        var signature = env.Info(record).Signature;
        if (signature == "CELL") return OfCell(env, record);
        if (signature == "WRLD") return OfWorldspace(env, record);
        return signature is "REFR" or "ACHR" ? OfReference(env, record, signature) : null;
    }

    private static FormKey? OfReference(RadicleEnvironment env, Record record, string signature)
    {
        var placed = env.PlacedReference(record);
        if (placed.EncounterZone is { LocalId: not 0 } own) return own;
        var container = env.Container(record);
        if (container.Worldspace is not { } world)
            return OfCellKey(env, container.Cell) ?? OfLocation(env, Link(env, record, signature + "\\PersistLocation"));
        var cache = Caches.GetOrCreateValue(env);
        var spot = placed.Position is { } at ? cache.GridCell(env, world, at.X, at.Y) : null;
        var persistent = env.WorldspaceTopCell(world) is { } top && env.Info(top).FormKey == container.Cell;
        if (OfCellKey(env, persistent ? spot : container.Cell) is { } held) return held;
        var worldRecord = env.Winner(world);
        var worldLocation = Link(env, worldRecord, "WRLD\\Location");
        var spotLocation = spot is { } cell
            ? env.Winner(cell) is { } winner ? env.Cell(winner).Location : null
            : placed.Position is { } point ? cache.LocationAt(env, world, point.X, point.Y) : null;
        return OfLocation(env, spotLocation ?? worldLocation)
            ?? Link(env, worldRecord, "WRLD\\EncounterZone")
            ?? OfLocation(env, worldLocation);
    }

    private static FormKey? OfWorldspace(RadicleEnvironment env, Record world) =>
        Link(env, world, "WRLD\\EncounterZone") ?? OfLocation(env, Link(env, world, "WRLD\\Location"));

    private static FormKey? OfCellKey(RadicleEnvironment env, FormKey? cell) =>
        cell is { } key && env.Winner(key) is { } record ? OfCell(env, record) : null;

    private static FormKey? OfCell(RadicleEnvironment env, Record cell)
    {
        var info = env.Cell(cell);
        if (info.EncounterZone is { LocalId: not 0 } own) return own;
        if (OfLocation(env, info.Location) is { } located) return located;
        return env.Container(cell).Worldspace is { } world && env.Winner(world) is { } owner ? OfWorldspace(env, owner) : null;
    }

    private static FormKey? OfLocation(RadicleEnvironment env, FormKey? location)
    {
        var zones = Caches.GetOrCreateValue(env).ZonesByLocation(env);
        var seen = new HashSet<FormKey>();
        while (location is { } at && seen.Add(at))
        {
            if (zones.TryGetValue(at, out var zone)) return zone;
            location = Link(env, env.Winner(at), "LCTN\\ParentLocation");
        }
        return null;
    }

    private static FormKey? Link(RadicleEnvironment env, Record? record, string path, int index = 0) =>
        record is { } found && env.GetField(found, path, index) is { } text
        && RecordKey.TryParse(text, out var plugin, out var local) && local != 0
            ? new FormKey(plugin, local)
            : null;

    private sealed class Cache
    {
        private readonly ConcurrentDictionary<FormKey, Dictionary<(int X, int Y), FormKey>> _grids = new();
        private Dictionary<FormKey, FormKey>? _zones;
        private Dictionary<(FormKey World, (int X, int Y) Square), FormKey>? _listed;

        public Dictionary<FormKey, FormKey> ZonesByLocation(RadicleEnvironment env) =>
            LazyInitializer.EnsureInitialized(ref _zones, () => Register(env));

        private static Dictionary<FormKey, FormKey> Register(RadicleEnvironment env)
        {
            var latest = new Dictionary<FormKey, (int Plugin, List<Record> Firsts)>();
            foreach (var record in env.WinnersOf("ECZN"))
            {
                if (Link(env, record, "ECZN\\Location") is not { } location) continue;
                var first = env.Versions(env.Info(record).FormKey)[0];
                var plugin = env.Info(first).PluginIndex;
                if (!latest.TryGetValue(location, out var held) || plugin > held.Plugin) latest[location] = (plugin, new List<Record> { first });
                else if (plugin == held.Plugin) held.Firsts.Add(first);
            }
            var zones = new Dictionary<FormKey, FormKey>();
            var shared = new Dictionary<int, Dictionary<Record, FormKey>>();
            foreach (var (location, (plugin, firsts)) in latest)
            {
                if (firsts.Count == 1)
                {
                    zones[location] = env.Info(firsts[0]).FormKey;
                    continue;
                }
                if (!shared.TryGetValue(plugin, out var wanted)) shared[plugin] = wanted = new();
                foreach (var first in firsts) wanted[first] = location;
            }
            foreach (var (plugin, wanted) in shared)
                foreach (var record in env.PluginRecords(plugin))
                    if (wanted.TryGetValue(record, out var location)) zones[location] = env.Info(record).FormKey;
            return zones;
        }

        public FormKey? GridCell(RadicleEnvironment env, FormKey world, double x, double y)
        {
            var grid = _grids.GetOrAdd(world, key =>
            {
                var cells = new Dictionary<(int X, int Y), FormKey>();
                foreach (var record in env.WorldspaceCells(key))
                    if (env.Cell(record).Grid is { } at) cells[(at.X, at.Y)] = env.Info(record).FormKey;
                return cells;
            });
            return grid.TryGetValue(Square(x, y), out var cell) ? cell : null;
        }

        public FormKey? LocationAt(RadicleEnvironment env, FormKey world, double x, double y)
        {
            var listed = LazyInitializer.EnsureInitialized(ref _listed, () => ListSquares(env));
            return listed.TryGetValue((world, Square(x, y)), out var location) ? location : null;
        }

        private static (int X, int Y) Square(double x, double y) =>
            ((int)Math.Floor(x / TerrainLodConstants.CellSizeFo4), (int)Math.Floor(y / TerrainLodConstants.CellSizeFo4));

        private static Dictionary<(FormKey World, (int X, int Y) Square), FormKey> ListSquares(RadicleEnvironment env)
        {
            var squares = new Dictionary<(FormKey World, (int X, int Y) Square), FormKey>();
            foreach (var record in env.LiveWinnersOf("LCTN"))
            {
                var payload = env.ReadPayload(record);
                var held = WorldCells(env, record, payload, "Master", "LCEC")
                    .Concat(WorldCells(env, record, payload, "Added", "ACEC")).ToHashSet();
                held.ExceptWith(WorldCells(env, record, payload, "Removed", "RCEC"));
                foreach (var square in held) squares[square] = env.Info(record).FormKey;
            }
            return squares;
        }

        private static IEnumerable<(FormKey World, (int X, int Y) Square)> WorldCells(
            RadicleEnvironment env, Record location, RecordPayload payload, string list, string signature)
        {
            var (entry, element) = (0, 0);
            foreach (var subrecord in payload.Subrecords.Where(found => found.Signature == signature))
            {
                var world = Link(env, location, $"LCTN\\{list}WorldspaceCellWorld", entry++);
                for (var left = (subrecord.Bytes.Length - sizeof(uint)) / (2 * sizeof(short)); left > 0; left--, element++)
                {
                    if (world is { } key && Coordinate(env, location, $"LCTN\\{list}WorldspaceCellGridX", element) is { } x
                        && Coordinate(env, location, $"LCTN\\{list}WorldspaceCellGridY", element) is { } y)
                        yield return (key, (x, y));
                }
            }
        }

        private static int? Coordinate(RadicleEnvironment env, Record location, string path, int element) =>
            int.TryParse(env.GetField(location, path, element), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }
}
