using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class WorldMutationService(
    WorldQueryService world,
    Func<string, string, string?>? liveSpawn = null,
    Func<string, bool>? isActorDoingFavor = null) : IWorldMutationService
{
    private const int MaxPlacementCount = 32;
    private readonly HashSet<(string Target, string Source)> _mergedNamingRules = new();
    private readonly HashSet<string> _persistentSpawns = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPersistentSpawn(string refKey) => !string.IsNullOrWhiteSpace(refKey) && _persistentSpawns.Contains(refKey);

    public bool SetReferenceEnabled(string refKey, bool enabled, bool fadeIn) =>
        world.SetLiveEnabled(refKey, enabled) ?? Update(refKey, state => state with { IsEnabled = enabled });

    public bool MoveReferenceTo(string refKey, string targetRefKey, EngineVector3 offset, bool matchRotation)
    {
        if (world.GetReferenceState(refKey) is not { } source ||
            world.GetReferenceState(targetRefKey) is not { } target) return false;

        var origin = target.Transform.Origin;
        var transform = (matchRotation ? target.Transform : source.Transform) with
        {
            Origin = new EngineVector3(origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z),
        };
        return MoveReferenceToPosition(refKey, target.CellKey, transform);
    }

    public bool MoveReferenceToPosition(string refKey, string cellKey, EngineTransform transform) =>
        world.CellExists(cellKey) && WorldQueryService.IsFinite(transform) &&
        Update(refKey, state => state with { CellKey = cellKey, Transform = transform });

    public string? PlaceAtReference(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled)
    {
        if (liveSpawn is not null) return PlaceLive(anchorRefKey, formKey, count, forcePersist, initiallyDisabled, liveSpawn);
        if (!WorldQueryService.Valid(formKey) || count is <= 0 or > MaxPlacementCount ||
            world.GetReferenceState(anchorRefKey) is not { } anchor) return null;

        var placed = new WorldQueryService.ReferenceState(
            anchor.CellKey, formKey, anchor.Transform, !initiallyDisabled, anchor.IsLoaded, forcePersist);
        string? lastKey = null;
        for (var i = 0; i < count; i++) lastKey = world.AddPlacedReference(placed);
        return lastKey;
    }

    private string? PlaceLive(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled, Func<string, string, string?> spawn)
    {
        if ((initiallyDisabled && !world.HasLiveValues) || !WorldQueryService.Valid(formKey) || !WorldQueryService.Valid(anchorRefKey) ||
            count is <= 0 or > MaxPlacementCount) return null;
        string? last = null;
        for (var i = 0; i < count; i++)
        {
            if (spawn(anchorRefKey, formKey) is not { } placed) continue;
            if (initiallyDisabled && !SetReferenceEnabled(placed, false, false))
            {
                DeleteReference(placed);
                continue;
            }
            if (forcePersist) _persistentSpawns.Add(placed);
            last = placed;
        }
        return last;
    }

    public bool DeleteReference(string refKey)
    {
        var deleted = world.DeleteLiveReference(refKey) ?? world.RemoveReference(refKey);
        if (deleted) _persistentSpawns.Remove(refKey);
        return deleted;
    }

    public bool SetDoorLocked(string doorRefKey, bool locked, bool isLockOperation) =>
        world.SetDoorLocked(doorRefKey, locked, isLockOperation) ?? Update(doorRefKey, state => state with { IsLocked = locked });

    public bool SetLockLevel(string doorRefKey, int lockLevel) =>
        lockLevel >= 0 && (world.SetDoorLockLevel(doorRefKey, lockLevel)
            ?? (!world.HasLiveValues && Update(doorRefKey, state => state with { LockLevel = lockLevel })));

    public bool MergeNamingRules(string targetKey, string sourceKey) =>
        WorldQueryService.Valid(targetKey) && WorldQueryService.Valid(sourceKey)
        && _mergedNamingRules.Add((targetKey.ToUpperInvariant(), sourceKey.ToUpperInvariant()));

    public bool HasMergedNamingRules(string targetKey, string sourceKey) =>
        WorldQueryService.Valid(targetKey) && WorldQueryService.Valid(sourceKey)
        && _mergedNamingRules.Contains((targetKey.ToUpperInvariant(), sourceKey.ToUpperInvariant()));

    public bool SetOpenState(string refKey, bool open, bool immediate) =>
        world.SetLiveOpenState(refKey, open) ?? Update(refKey, state => state with { IsOpen = open });

    public bool SetActivateTextOverride(string refKey, string? text) =>
        world.SetLiveActivateTextOverride(refKey, text)
        ?? Update(refKey, state => state with { ActivateTextOverride = string.IsNullOrEmpty(text) ? null : text });

    public bool SetGlobalValue(string globalKey, double value) => world.SetGlobalValue(globalKey, value);

    public void PreloadTargetArea(string refKey)
    {
        if (world.GetReferenceState(refKey) is not { } target) return;
        foreach (var key in world.FindReferencesInCell(target.CellKey))
            Update(key, state => state.IsLoaded ? state : state with { IsLoaded = true });
    }

    public bool ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly)
    {
        if (IsFavorBlocked(targetRefKey, activatorRefKey)) return false;
        if (world.ActivateLiveReference(targetRefKey, activatorRefKey, defaultProcessingOnly) is { } live) return live;
        if (world.GetReferenceState(targetRefKey) is not { IsEnabled: true, IsLoaded: true } target ||
            (activatorRefKey is not null && world.GetReferenceState(activatorRefKey) is null)) return false;
        world.UpdateReference(targetRefKey, target with { LastActivation = (activatorRefKey, defaultProcessingOnly) });
        return true;
    }

    private bool IsFavorBlocked(string targetRefKey, string? activatorRefKey) =>
        !string.IsNullOrWhiteSpace(activatorRefKey)
        && world.IsNoFavorAllowed(targetRefKey)
        && isActorDoingFavor?.Invoke(activatorRefKey) == true;

    public bool SetActivationBlocked(string refKey, bool blocked, bool hideActivateText) =>
        world.SetLiveActivationBlocked(refKey, blocked, hideActivateText);

    public bool SetNoFavorAllowed(string refKey, bool noFavorAllowed) =>
        world.SetNoFavorAllowed(refKey, noFavorAllowed);

    public bool RequestFastTravel(string destinationRefKey) =>
        world.RequestLiveFastTravel(destinationRefKey);

    public bool AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) =>
        world.AddLiveMapMarkerToMap(markerRefKey, allowFastTravel);

    public bool SetMapMarkerFastTravel(string markerRefKey, bool enabled) =>
        world.SetLiveMapMarkerFastTravel(markerRefKey, enabled);

    private bool Update(string refKey, Func<WorldQueryService.ReferenceState, WorldQueryService.ReferenceState> change)
    {
        if (world.GetReferenceState(refKey) is not { } state) return false;
        world.UpdateReference(refKey, change(state));
        return true;
    }
}
