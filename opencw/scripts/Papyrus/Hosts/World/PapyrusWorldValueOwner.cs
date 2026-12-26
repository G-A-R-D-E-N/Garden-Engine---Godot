using System;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal sealed class PapyrusWorldValueOwner(
    PapyrusWorldDoors doors,
    PapyrusWorldQueryBridge queries) : IWorldValueOwner
{
    public bool IsDoorLocked(string key) => doors.IsDoorLocked(key);

    public int GetLockLevel(string key) => doors.GetLockLevel(key);

    public bool? SetLockLevel(string key, int lockLevel) => doors.SetLockLevel(key, lockLevel);

    public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => doors.SetDoorLocked(key, locked);

    public double GetGlobalValue(string key) => queries.GetGlobalValue(key);

    public bool SetGlobalValue(string key, double value) => queries.SetGlobalValue(key, value);

    public bool? IsReferenceEnabled(string key) => queries.IsReferenceEnabled(key);

    public bool? IsReferenceLoaded(string key) => queries.IsReferenceLoaded(key);

    public bool? IsPluginInstalled(string name) => queries.IsPluginInstalled(name);

    public bool? SetReferenceEnabled(string key, bool enabled) => doors.SetReferenceEnabled(key, enabled);

    public bool? DeleteReference(string key) => doors.SetReferenceEnabled(key, false);

    public bool? SetOpenState(string key, bool open) => doors.SetOpenState(key, open);

    public bool? ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) =>
        queries.ActivateReference(targetRefKey, activatorRefKey, defaultProcessingOnly);

    public bool? IsActivationBlocked(string key) => queries.IsActivationBlocked(key);

    public bool? SetActivationBlocked(string key, bool blocked, bool hideActivateText) =>
        queries.SetActivationBlocked(key, blocked, hideActivateText);

    public bool? SetActivateTextOverride(string key, string? messageKey) =>
        queries.SetActivateTextOverride(key, messageKey);

    public bool? RequestFastTravel(string destinationRefKey) => queries.RequestFastTravel(destinationRefKey);

    public bool? AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) =>
        queries.AddMapMarkerToMap(markerRefKey, allowFastTravel);

    public bool? SetMapMarkerFastTravel(string markerRefKey, bool enabled) =>
        queries.SetMapMarkerFastTravel(markerRefKey, enabled);

    public bool? CanFastTravelToMarker(string markerRefKey) => queries.CanFastTravelToMarker(markerRefKey);

    public bool TryGetLinkedReference(string refKey, string? keywordKey, out string? targetRefKey) =>
        queries.TryGetLinkedReference(refKey, keywordKey, out targetRefKey);

    public int? GetOpenState(string key) => doors.GetOpenState(key);

    internal static bool IsLiveDynamicReference(string key, Func<string, bool> isHazard, Func<string, bool> isActor) =>
        isHazard(key) || isActor(key);
}
