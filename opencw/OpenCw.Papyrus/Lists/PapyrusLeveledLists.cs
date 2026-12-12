namespace OpenCommonwealth.Services.Papyrus.Lists
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Radicle.Interop;

public enum LeveledListKind
{
    Item,
    Actor,
}

[Flags]
public enum LeveledListFlags : byte
{
    None = 0,
    CalculateFromAllLevels = 0x01,
    CalculateForEach = 0x02,
    UseAll = 0x04,
}

[Flags]
public enum EncounterZoneFlags : byte
{
    None = 0,
    NeverResets = 0x01,
    MatchPcBelowMinimum = 0x02,
    DisableCombatBoundary = 0x04,
    Workshop = 0x08,
}

public sealed record LeveledListInfo(LeveledListKind Kind, LeveledListFlags Flags, int ChanceNone, IReadOnlyList<int> EntryLevels);

public sealed record EncounterZoneInfo(string Key, int MinLevel, int MaxLevel, EncounterZoneFlags Flags);

public readonly record struct LeveledAddedEntry(string Form, int Level, int Count);

public readonly record struct LeveledResolvedEntry(string Form, int Count, bool ScriptAdded);

public sealed record LeveledResolution(string ListKey, uint Level, LeveledPickReason Reason, uint DepthUsed, IReadOnlyList<LeveledResolvedEntry> Entries);

// Requires: every answer comes from Radicle (LeveledPickCount for plugin entries; schema fields for LVLF, LVLD, LVLO levels, ECZN DATA and GMST); Garden never reads LVLI, LVLN or ECZN bytes.
public interface ILeveledListSource
{
    LeveledListInfo? List(string listKey);

    LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags);

    EncounterZoneInfo? Zone(string zoneKey);

    int? HoursToRespawnCell { get; }

    int? HoursToRespawnCellCleared { get; }
}

public sealed class LeveledListRuntime(ILeveledListSource source, EncounterZoneRuntime zones)
{
    public const string SectionName = "papyrus.leveledlists.json";
    public const int SectionVersion = 1;
    public const int MaxLists = 4096;
    public const int MaxAddedPerList = 255;
    public const int MaxDepth = 32;

    private readonly Dictionary<string, List<LeveledAddedEntry>> _added = new(StringComparer.OrdinalIgnoreCase);

    public EncounterZoneRuntime Zones => zones;

    public int ListsWithAdditions => _added.Count;

    public IReadOnlyList<LeveledAddedEntry> AddedEntries(string? listKey) =>
        RuntimeFormKey.Normalize(listKey) is { } key && _added.TryGetValue(key, out var added) ? added.ToArray() : Array.Empty<LeveledAddedEntry>();

    public bool AddForm(string? listKey, LeveledListKind kind, string? form, int level, int count = 1)
    {
        if (RuntimeFormKey.Normalize(listKey) is not { } key || RuntimeFormKey.Normalize(form) is not { } member) return false;
        if (source.List(key) is not { } info || info.Kind != kind) return false;
        var entry = new LeveledAddedEntry(member, Math.Clamp(level, 1, ushort.MaxValue), kind == LeveledListKind.Actor ? 1 : Math.Clamp(count, 1, short.MaxValue));
        if (!_added.TryGetValue(key, out var added))
        {
            if (_added.Count >= MaxLists) return false;
            _added[key] = added = new List<LeveledAddedEntry>();
        }
        if (added.Count >= MaxAddedPerList) return false;
        added.Add(entry);
        return true;
    }

    public int Revert(string? listKey) =>
        RuntimeFormKey.Normalize(listKey) is { } key && _added.Remove(key, out var added) ? added.Count : 0;

    public LeveledResolution Resolve(string listKey, int playerLevel, ulong seed, string? zoneKey = null, double gameHours = 0)
    {
        var level = (uint)Math.Clamp(zones.LevelFor(zoneKey, playerLevel, gameHours), 1, ushort.MaxValue);
        return Resolve(RuntimeFormKey.Normalize(listKey) ?? listKey, level, seed, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    private LeveledResolution Resolve(string key, uint level, ulong seed, uint depth, HashSet<string> path)
    {
        if (depth >= MaxDepth) return new LeveledResolution(key, level, LeveledPickReason.DepthExceeded, depth, Array.Empty<LeveledResolvedEntry>());
        var info = source.List(key);
        if (info is null || !_added.TryGetValue(key, out var added) || added.Count == 0)
        {
            var plain = source.Pick(key, level, seed, LeveledFlagsOverride.None);
            return new LeveledResolution(key, level, plain.Reason, depth + plain.DepthUsed, Counted(plain));
        }
        path.Add(key);
        try
        {
            var calcAll = info.Flags.HasFlag(LeveledListFlags.CalculateFromAllLevels);
            var useAll = info.Flags.HasFlag(LeveledListFlags.UseAll);
            var tier = info.EntryLevels.Concat(added.Select(entry => entry.Level)).Where(entry => entry > 0 && entry <= level).DefaultIfEmpty(0).Max();
            bool Eligible(int entryLevel) => entryLevel > 0 && entryLevel <= level && (calcAll || useAll || entryLevel == tier);
            var baseCount = info.EntryLevels.Count(Eligible);
            var addedEligible = added.Where(entry => Eligible(entry.Level)).ToArray();
            if (baseCount + addedEligible.Length == 0)
                return new LeveledResolution(key, level, LeveledPickReason.NoEntryAtLevel, depth, Array.Empty<LeveledResolvedEntry>());
            var basePick = baseCount > 0 ? source.Pick(key, level, seed, LeveledFlagsOverride.None) : null;
            var chanceNone = (ulong)Math.Clamp(info.ChanceNone, 0, 100);
            if (basePick?.Reason == LeveledPickReason.ChanceNone || (basePick is null && Roll(seed, 1) % 100 < chanceNone))
                return new LeveledResolution(key, level, LeveledPickReason.ChanceNone, depth + (basePick?.DepthUsed ?? 0), Array.Empty<LeveledResolvedEntry>());
            if (useAll)
            {
                var all = new List<LeveledResolvedEntry>();
                var deepest = basePick?.DepthUsed ?? 0;
                if (basePick is not null) all.AddRange(Counted(basePick));
                for (var i = 0; i < addedEligible.Length; i++)
                {
                    var (entries, used) = Expand(addedEligible[i], level, Roll(seed, 2 + (ulong)i), depth, path);
                    all.AddRange(entries);
                    deepest = Math.Max(deepest, used);
                }
                return new LeveledResolution(key, level, all.Count > 0 ? LeveledPickReason.Picked : LeveledPickReason.NothingLive, depth + deepest, all);
            }
            var slot = (int)(Roll(seed, 0) % (ulong)(baseCount + addedEligible.Length));
            if (slot < baseCount && basePick is not null)
                return new LeveledResolution(key, level, basePick.Reason, depth + basePick.DepthUsed, Counted(basePick));
            var (picked, depthUsed) = Expand(addedEligible[slot - baseCount], level, Roll(seed, 2), depth, path);
            return new LeveledResolution(key, level, picked.Count > 0 ? LeveledPickReason.Picked : LeveledPickReason.NothingLive, depth + depthUsed, picked);
        }
        finally
        {
            path.Remove(key);
        }
    }

    private (IReadOnlyList<LeveledResolvedEntry> Entries, uint Depth) Expand(LeveledAddedEntry entry, uint level, ulong seed, uint depth, HashSet<string> path)
    {
        if (source.List(entry.Form) is null) return (new[] { new LeveledResolvedEntry(entry.Form, entry.Count, true) }, 1);
        if (path.Contains(entry.Form)) return (Array.Empty<LeveledResolvedEntry>(), 1);
        var nested = Resolve(entry.Form, level, seed, depth + 1, path);
        return (nested.Entries.Select(item => item with { Count = item.Count * entry.Count, ScriptAdded = true }).ToArray(), nested.DepthUsed - depth);
    }

    private static IReadOnlyList<LeveledResolvedEntry> Counted(LeveledPickCountOutcome pick) =>
        pick.Entries.Select((form, i) => new LeveledResolvedEntry(form.ToString(), (i < pick.EntryCounts.Count ? pick.EntryCounts[i] : 1) * (int)Math.Max(1u, pick.Multiplier), false)).ToArray();

    private static ulong Roll(ulong seed, ulong stream)
    {
        var z = seed + 0x9E3779B97F4A7C15UL * (stream + 1);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public void Clear() => _added.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_added.Count == 0) return new Dictionary<string, byte[]>();
        var lists = new JsonArray(_added.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => (JsonNode)new JsonObject
        {
            ["list"] = pair.Key,
            ["entries"] = new JsonArray(pair.Value.Select(entry => (JsonNode)new JsonObject { ["form"] = entry.Form, ["level"] = entry.Level, ["count"] = entry.Count }).ToArray()),
        }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = RuntimeFormKey.Bytes(new JsonObject { ["version"] = SectionVersion, ["lists"] = lists }) };
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<LeveledAddedEntry>> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, IReadOnlyList<LeveledAddedEntry>>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        var root = RuntimeFormKey.Root(Encoding.UTF8.GetString(payload), "leveled list additions", SectionVersion);
        foreach (var node in RuntimeFormKey.Items(root, "lists"))
        {
            var list = RuntimeFormKey.Key(node, "list");
            if (held.ContainsKey(list)) throw new FormatException($"the leveled list {list} appears twice");
            var entries = RuntimeFormKey.Items(node, "entries").Select(entry => new LeveledAddedEntry(RuntimeFormKey.Key(entry, "form"),
                Range(RuntimeFormKey.Int(entry, "level"), 1, ushort.MaxValue, "level"), Range(RuntimeFormKey.Int(entry, "count"), 1, short.MaxValue, "count"))).ToArray();
            if (entries.Length > MaxAddedPerList) throw new FormatException($"the leveled list {list} holds {entries.Length} added entries, more than {MaxAddedPerList}");
            held[list] = entries;
        }
        if (held.Count > MaxLists) throw new FormatException($"the save holds {held.Count} changed leveled lists, more than {MaxLists}");
        return held;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections);
        _added.Clear();
        foreach (var (list, entries) in held)
            if (entries.Count > 0) _added[list] = entries.ToList();
    }

    private static int Range(int value, int min, int max, string what) =>
        value >= min && value <= max ? value : throw new FormatException($"a leveled list entry {what} {value} is outside {min}..{max}");
}

// Invariant: a zone level is locked on first use and kept until the zone resets; a tracked cell respawns only once its respawn hours have passed since it was left.
public sealed class EncounterZoneRuntime(ILeveledListSource source)
{
    public const string SectionName = "papyrus.encounterzones.json";
    public const int SectionVersion = 1;
    public const int MaxZones = 8192;
    public const int MaxCells = 16384;

    public sealed record ZoneLock(int Level, double LockedAt);

    public sealed record CellVisit(double DetachedAt, bool Cleared, string? Zone);

    private readonly Dictionary<string, ZoneLock> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingResets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CellVisit> _cells = new(StringComparer.OrdinalIgnoreCase);

    public int LockedZones => _locks.Count;

    public int TrackedCells => _cells.Count;

    public ZoneLock? LockOf(string? zoneKey) => RuntimeFormKey.Normalize(zoneKey) is { } key && _locks.TryGetValue(key, out var held) ? held : null;

    public bool IsResetPending(string? zoneKey) => RuntimeFormKey.Normalize(zoneKey) is { } key && _pendingResets.Contains(key);

    public CellVisit? VisitOf(string? cellKey) => RuntimeFormKey.Normalize(cellKey) is { } key && _cells.TryGetValue(key, out var visit) ? visit : null;

    public static int Clamp(EncounterZoneInfo zone, int playerLevel)
    {
        var level = Math.Max(1, playerLevel);
        if (zone.MinLevel > 0 && level < zone.MinLevel && !zone.Flags.HasFlag(EncounterZoneFlags.MatchPcBelowMinimum)) level = zone.MinLevel;
        if (zone.MaxLevel > 0 && level > zone.MaxLevel) level = zone.MaxLevel;
        return level;
    }

    public int LevelFor(string? zoneKey, int playerLevel, double gameHours = 0)
    {
        if (RuntimeFormKey.Normalize(zoneKey) is not { } key || source.Zone(key) is not { } zone) return Math.Max(1, playerLevel);
        if (_pendingResets.Remove(key)) _locks.Remove(key);
        if (_locks.TryGetValue(key, out var held)) return held.Level;
        var level = Clamp(zone, playerLevel);
        if (_locks.Count < MaxZones) _locks[key] = new ZoneLock(level, double.IsFinite(gameHours) ? Math.Max(0, gameHours) : 0);
        return level;
    }

    public bool Reset(string? zoneKey)
    {
        if (RuntimeFormKey.Normalize(zoneKey) is not { } key || source.Zone(key) is null) return false;
        if (_pendingResets.Count >= MaxZones && !_pendingResets.Contains(key)) return false;
        _pendingResets.Add(key);
        return true;
    }

    public bool CellDetached(string? cellKey, double gameHours, string? zoneKey = null, bool cleared = false)
    {
        if (RuntimeFormKey.Normalize(cellKey) is not { } key || !double.IsFinite(gameHours) || gameHours < 0) return false;
        if (!_cells.ContainsKey(key) && _cells.Count >= MaxCells) return false;
        _cells[key] = new CellVisit(gameHours, cleared, RuntimeFormKey.Normalize(zoneKey));
        return true;
    }

    public int? RespawnHours(bool cleared) => cleared ? source.HoursToRespawnCellCleared ?? source.HoursToRespawnCell : source.HoursToRespawnCell;

    public bool CellAttached(string? cellKey, double gameHours)
    {
        if (!double.IsFinite(gameHours) || gameHours < 0 || RuntimeFormKey.Normalize(cellKey) is not { } key || !_cells.TryGetValue(key, out var visit)) return false;
        if (visit.Zone is { } zoneKey && source.Zone(zoneKey) is { } zone && zone.Flags.HasFlag(EncounterZoneFlags.NeverResets)) return false;
        if (RespawnHours(visit.Cleared) is not { } hours || hours <= 0 || gameHours - visit.DetachedAt < hours) return false;
        _cells.Remove(key);
        if (visit.Zone is { } resetZone) _locks.Remove(resetZone);
        return true;
    }

    public void Clear()
    {
        _locks.Clear();
        _pendingResets.Clear();
        _cells.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_locks.Count == 0 && _pendingResets.Count == 0 && _cells.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject
        {
            ["version"] = SectionVersion,
            ["zones"] = new JsonArray(_locks.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => (JsonNode)new JsonObject { ["zone"] = pair.Key, ["level"] = pair.Value.Level, ["lockedAt"] = pair.Value.LockedAt }).ToArray()),
            ["pendingResets"] = new JsonArray(_pendingResets.OrderBy(zone => zone, StringComparer.OrdinalIgnoreCase).Select(zone => (JsonNode)JsonValue.Create(zone)).ToArray()),
            ["cells"] = new JsonArray(_cells.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair =>
            {
                var node = new JsonObject { ["cell"] = pair.Key, ["detachedAt"] = pair.Value.DetachedAt, ["cleared"] = pair.Value.Cleared };
                if (pair.Value.Zone is { } zone) node["zone"] = zone;
                return (JsonNode)node;
            }).ToArray()),
        };
        return new Dictionary<string, byte[]> { [SectionName] = RuntimeFormKey.Bytes(root) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var locks = new Dictionary<string, ZoneLock>(StringComparer.OrdinalIgnoreCase);
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cells = new Dictionary<string, CellVisit>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            var root = RuntimeFormKey.Root(Encoding.UTF8.GetString(payload), "encounter zone states", SectionVersion);
            foreach (var node in RuntimeFormKey.Items(root, "zones"))
            {
                var level = RuntimeFormKey.Int(node, "level");
                if (level < 1 || level > ushort.MaxValue) throw new FormatException($"an encounter zone level {level} is outside 1..{ushort.MaxValue}");
                if (!locks.TryAdd(RuntimeFormKey.Key(node, "zone"), new ZoneLock(level, RuntimeFormKey.Hours(node, "lockedAt")))) throw new FormatException("an encounter zone appears twice");
            }
            if (root["pendingResets"] is JsonArray resets)
                foreach (var item in resets)
                    if (item is not JsonValue value || !value.TryGetValue<string>(out var text) || RuntimeFormKey.Normalize(text) is not { } zone || !pending.Add(zone))
                        throw new FormatException("a pending encounter zone reset is not a unique form key");
            foreach (var node in RuntimeFormKey.Items(root, "cells"))
            {
                var cleared = node["cleared"] is JsonValue flag && flag.TryGetValue<bool>(out var isCleared) ? isCleared : throw new FormatException("a cell visit needs a bool 'cleared'");
                var zone = node["zone"] is null ? null : RuntimeFormKey.Key(node, "zone");
                if (!cells.TryAdd(RuntimeFormKey.Key(node, "cell"), new CellVisit(RuntimeFormKey.Hours(node, "detachedAt"), cleared, zone))) throw new FormatException("a cell appears twice");
            }
            if (locks.Count > MaxZones || pending.Count > MaxZones || cells.Count > MaxCells) throw new FormatException("the encounter zone states exceed the table limits");
        }
        _locks.Clear();
        _pendingResets.Clear();
        _cells.Clear();
        foreach (var (zone, held) in locks) _locks[zone] = held;
        foreach (var zone in pending) _pendingResets.Add(zone);
        foreach (var (cell, visit) in cells) _cells[cell] = visit;
    }
}
}
