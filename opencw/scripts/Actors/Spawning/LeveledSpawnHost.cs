using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Lists;

namespace OpenCommonwealth;

internal static class LeveledSpawnHost
{
    private const string CellKeyMeta = "fo4_cell_form_key";

    private static ILeveledSpawnService? _current;
    private static object? _source;
    private static int _sessionId = -1;

    internal static ILeveledSpawnService? Current => _sessionId == GameLoader.SessionId ? _current : null;

    internal static double Hours() => EnvironmentController.Active?.Clock.AbsoluteHours ?? double.NaN;

    internal static ILeveledSpawnService? ServiceFor(Node cellRoot)
    {
        if (PapyrusRuntime.Of(cellRoot)?.Session?.LeveledLists is not { } runtime)
        {
            if (_sessionId != GameLoader.SessionId)
            {
                _current = null;
                _source = null;
                _sessionId = -1;
            }
            return null;
        }
        if (_sessionId == GameLoader.SessionId && ReferenceEquals(_source, runtime) && _current is not null)
            return _current;
        _current = new EncounterZoneSpawnAdapter(runtime, PlayRecordAccess.CreateEncounterZoneLookup());
        _source = runtime;
        _sessionId = GameLoader.SessionId;
        return _current;
    }

    internal static bool AttachCell(Node cellRoot)
    {
        var service = ServiceFor(cellRoot);
        var cellKey = CellKeyOf(cellRoot);
        if (service is null || cellKey is null) return false;
        try
        {
            return service.CellAttached(cellKey, PlayerLevelSource.Current, Hours());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"LeveledSpawnHost.AttachCell {cellKey}: {ex.Message}");
            return false;
        }
    }

    internal static bool DetachCell(Node cellRoot, bool cleared)
    {
        var service = ServiceFor(cellRoot);
        var cellKey = CellKeyOf(cellRoot);
        if (service is null || cellKey is null) return false;
        try
        {
            return service.CellDetached(cellKey, Hours(), cleared);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"LeveledSpawnHost.DetachCell {cellKey}: {ex.Message}");
            return false;
        }
    }

    internal static ushort LevelForCell(Node cellRoot, ushort fallback) =>
        LevelForKey(ServiceFor(cellRoot), CellKeyOf(cellRoot), fallback);

    internal static string? ResolveActor(string listKey, int level, ulong seed, string? placedRefKey = null)
    {
        if (Current is not { } service) return null;
        try
        {
            return service.ResolveActor(listKey, level, seed, placedRefKey, Hours()) ?? "";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"LeveledSpawnHost.ResolveActor {listKey}: {ex.Message}");
            return null;
        }
    }

    private static ushort LevelForKey(ILeveledSpawnService? service, string? key, ushort fallback)
    {
        if (service is null || key is null) return fallback;
        try
        {
            var level = service.LevelForPlaced(key, PlayerLevelSource.Current, Hours());
            return (ushort)Math.Clamp(level, 1, ushort.MaxValue);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"LeveledSpawnHost.LevelForKey {key}: {ex.Message}");
            return fallback;
        }
    }

    private static string? CellKeyOf(Node cellRoot)
    {
        if (!GodotObject.IsInstanceValid(cellRoot) || !cellRoot.HasMeta(CellKeyMeta)) return null;
        using var meta = cellRoot.GetMeta(CellKeyMeta);
        var key = meta.AsString();
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }
}
