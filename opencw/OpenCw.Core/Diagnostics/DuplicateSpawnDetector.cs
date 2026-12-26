using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Diagnostics;

public sealed record DuplicateSpawnReport(
    DuplicateSpawnKind Kind,
    string Key,
    string NewInstanceId,
    IReadOnlyList<string> ExistingInstanceIds,
    string DisplayName,
    int ActiveCountForKey);

public sealed class DuplicateSpawnDetector
{
    private sealed record SpawnEntry(
        string InstanceId,
        string? RefFormKey,
        string? BaseActorFormKey,
        string DisplayName,
        bool IsUniqueActor);

    private readonly object _gate = new();
    private readonly Dictionary<string, SpawnEntry> _byInstance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _byRefKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _byUniqueBaseKey = new(StringComparer.OrdinalIgnoreCase);

    public int ActiveCount
    {
        get
        {
            lock (_gate)
                return _byInstance.Count;
        }
    }

    public IReadOnlyList<DuplicateSpawnReport> RegisterSpawn(
        string instanceId,
        string? refFormKey,
        string? baseActorFormKey,
        string displayName,
        bool isUniqueActor = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        string? normalizedRef = NormalizeKey(refFormKey);
        string? normalizedBase = NormalizeKey(baseActorFormKey);
        string safeName = string.IsNullOrWhiteSpace(displayName) ? instanceId : displayName;

        lock (_gate)
        {
            if (_byInstance.ContainsKey(instanceId))
                UnregisterLocked(instanceId);

            List<DuplicateSpawnReport>? reports = null;

            if (normalizedRef is not null)
            {
                if (!_byRefKey.TryGetValue(normalizedRef, out var refList))
                {
                    refList = [];
                    _byRefKey[normalizedRef] = refList;
                }

                if (refList.Count > 0)
                {
                    reports ??= [];
                    reports.Add(new DuplicateSpawnReport(
                        DuplicateSpawnKind.RefFormKey,
                        normalizedRef,
                        instanceId,
                        refList.ToArray(),
                        safeName,
                        refList.Count + 1));
                }

                refList.Add(instanceId);
            }

            if (isUniqueActor && normalizedBase is not null)
            {
                if (!_byUniqueBaseKey.TryGetValue(normalizedBase, out var baseList))
                {
                    baseList = [];
                    _byUniqueBaseKey[normalizedBase] = baseList;
                }

                if (baseList.Count > 0)
                {
                    reports ??= [];
                    reports.Add(new DuplicateSpawnReport(
                        DuplicateSpawnKind.BaseActorFormKey,
                        normalizedBase,
                        instanceId,
                        baseList.ToArray(),
                        safeName,
                        baseList.Count + 1));
                }

                baseList.Add(instanceId);
            }

            _byInstance[instanceId] = new SpawnEntry(instanceId, normalizedRef, normalizedBase, safeName, isUniqueActor);
            return reports is null ? Array.Empty<DuplicateSpawnReport>() : reports;
        }
    }

    public bool UnregisterSpawn(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return false;
        lock (_gate)
            return UnregisterLocked(instanceId);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byInstance.Clear();
            _byRefKey.Clear();
            _byUniqueBaseKey.Clear();
        }
    }

    private bool UnregisterLocked(string instanceId)
    {
        if (!_byInstance.Remove(instanceId, out var entry))
            return false;

        if (entry.RefFormKey is not null)
            RemoveFromIndex(_byRefKey, entry.RefFormKey, instanceId);

        if (entry.IsUniqueActor && entry.BaseActorFormKey is not null)
            RemoveFromIndex(_byUniqueBaseKey, entry.BaseActorFormKey, instanceId);

        return true;
    }

    private static void RemoveFromIndex(Dictionary<string, List<string>> index, string key, string instanceId)
    {
        if (!index.TryGetValue(key, out var list))
            return;

        list.Remove(instanceId);
        if (list.Count == 0)
            index.Remove(key);
    }

    private static string? NormalizeKey(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
}
