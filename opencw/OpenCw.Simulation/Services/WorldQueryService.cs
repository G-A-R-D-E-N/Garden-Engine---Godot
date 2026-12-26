using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class WorldQueryService : IWorldQueryService
{
    public sealed record ReferenceState(
        string CellKey,
        string BaseKey,
        EngineTransform Transform,
        bool IsEnabled = true,
        bool IsLoaded = true,
        bool IsPersistent = false)
    {
        public bool IsLocked { get; init; }
        public int LockLevel { get; init; }
        public bool IsOpen { get; init; }
        public string? ActivateTextOverride { get; init; }
        public (string? Activator, bool DefaultProcessingOnly)? LastActivation { get; init; }
    }

    private readonly Func<string, EngineVector3?>? _livePosition;
    private readonly IWorldValueOwner? _liveValues;

    public WorldQueryService(Func<string, EngineVector3?>? livePosition = null, IWorldValueOwner? liveValues = null)
    {
        _livePosition = livePosition;
        _liveValues = liveValues;
    }

    private readonly Dictionary<string, ReferenceState> _references = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _cells = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _globals = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Source, string Target)> _visible = new();
    private readonly Dictionary<string, bool> _activationBlocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _noFavorAllowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool Visible, bool CanTravel)> _mapMarkers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Source, string Keyword), string> _linkedReferences = new();
    private string? _currentCell;
    private long _lastPlacedId;

    public bool RegisterCell(string cellKey, string? worldspaceKey = null) =>
        Valid(cellKey) && (worldspaceKey is null || Valid(worldspaceKey)) && _cells.TryAdd(cellKey, worldspaceKey);

    public bool SetCurrentCell(string? cellKey)
    {
        if (cellKey is not null && !CellExists(cellKey)) return false;
        _currentCell = cellKey;
        return true;
    }

    public bool RegisterReference(string refKey, ReferenceState state) =>
        Valid(refKey) && Valid(state.BaseKey) && CellExists(state.CellKey) &&
        IsFinite(state.Transform) && state.LockLevel >= 0 && _references.TryAdd(refKey, state);

    public bool SetPluginInstalled(string pluginName, bool installed)
    {
        if (!Valid(pluginName)) return false;
        if (installed) _plugins.Add(pluginName);
        else _plugins.Remove(pluginName);
        return true;
    }

    public bool SetDirectLineOfSight(string sourceRefKey, string targetRefKey, bool visible)
    {
        if (GetReferenceState(sourceRefKey) is null || GetReferenceState(targetRefKey) is null) return false;
        var pair = SightPair(sourceRefKey, targetRefKey);
        if (visible) _visible.Add(pair);
        else _visible.Remove(pair);
        return true;
    }

    public ReferenceState? GetReferenceState(string refKey) =>
        Valid(refKey) ? _references.GetValueOrDefault(refKey) : null;

    public bool CellExists(string cellKey) => Valid(cellKey) && _cells.ContainsKey(cellKey);

    public string? GetCurrentCellKey() => _currentCell;

    public string? GetCurrentWorldspaceKey() => _currentCell is null ? null : _cells[_currentCell];

    public bool TryGetReferencePosition(string refKey, out EngineVector3 position)
    {
        if (_livePosition is not null)
        {
            var live = _livePosition(refKey);
            position = live ?? EngineVector3.Zero;
            return live.HasValue;
        }
        var found = TryGetReferenceTransform(refKey, out var transform);
        position = transform.Origin;
        return found;
    }

    public bool TryGetReferenceTransform(string refKey, out EngineTransform transform)
    {
        var state = GetReferenceState(refKey);
        transform = state?.Transform ?? EngineTransform.Identity;
        return state is not null;
    }

    public bool IsReferenceEnabled(string refKey) => _liveValues?.IsReferenceEnabled(refKey) ?? GetReferenceState(refKey)?.IsEnabled == true;

    public bool IsReferenceLoaded(string refKey) => _liveValues?.IsReferenceLoaded(refKey) ?? GetReferenceState(refKey)?.IsLoaded == true;

    public bool IsDoorLocked(string doorRefKey) => _liveValues?.IsDoorLocked(doorRefKey) ?? (GetReferenceState(doorRefKey)?.IsLocked == true);

    public int GetLockLevel(string doorRefKey) => _liveValues?.GetLockLevel(doorRefKey) ?? GetReferenceState(doorRefKey)?.LockLevel ?? 0;

    public bool HasDirectLineOfSight(string sourceRefKey, string targetRefKey) =>
        GetReferenceState(sourceRefKey) is { IsEnabled: true, IsLoaded: true } &&
        GetReferenceState(targetRefKey) is { IsEnabled: true, IsLoaded: true } &&
        _visible.Contains(SightPair(sourceRefKey, targetRefKey));

    public double GetDistance(string fromRefKey, string toRefKey) =>
        TryGetReferencePosition(fromRefKey, out var from) && TryGetReferencePosition(toRefKey, out var to)
            ? from.DistanceTo(to)
            : double.PositiveInfinity;

    public bool IsPluginInstalled(string pluginName) => _liveValues?.IsPluginInstalled(pluginName) ?? _plugins.Contains(pluginName);

    public double GetGlobalValue(string globalKey) => !Valid(globalKey) ? 0 : _liveValues?.GetGlobalValue(globalKey) ?? _globals.GetValueOrDefault(globalKey);

    public bool IsActivationBlocked(string refKey) =>
        _liveValues?.IsActivationBlocked(refKey) ?? (Valid(refKey) && _activationBlocked.ContainsKey(refKey));

    public bool CanFastTravelToMarker(string markerRefKey) =>
        SurvivalGate.FastTravelRefusal(markerRefKey) is null && (_liveValues?.CanFastTravelToMarker(markerRefKey) ?? (Valid(markerRefKey) && _mapMarkers.TryGetValue(markerRefKey, out var marker) && marker.CanTravel));

    public string? GetLinkedReference(string refKey, string? keywordKey = null)
    {
        if (_liveValues is not null && _liveValues.TryGetLinkedReference(refKey, keywordKey, out var liveTarget))
            return liveTarget;
        if (!Valid(refKey)) return null;
        return _linkedReferences.GetValueOrDefault(LinkKey(refKey, keywordKey));
    }

    public int GetOpenState(string refKey) =>
        _liveValues?.GetOpenState(refKey) ?? (GetReferenceState(refKey) is { } state ? (state.IsOpen ? 1 : 3) : 0);

    public bool RegisterMapMarker(string markerRefKey, bool visible = false, bool canTravel = false)
    {
        if (!Valid(markerRefKey)) return false;
        _mapMarkers[markerRefKey] = (visible, canTravel);
        return true;
    }

    public bool SetLinkedReference(string refKey, string targetRefKey, string? keywordKey = null)
    {
        if (!Valid(refKey) || !Valid(targetRefKey)) return false;
        _linkedReferences[LinkKey(refKey, keywordKey)] = targetRefKey;
        return true;
    }

    public IReadOnlyList<string> FindReferencesInCell(string cellKey, string? baseFilterKey = null) =>
        !CellExists(cellKey) ? Array.Empty<string>() : _references
            .Where(pair => SameKey(pair.Value.CellKey, cellKey) &&
                (baseFilterKey is null || SameKey(pair.Value.BaseKey, baseFilterKey)))
            .Select(pair => pair.Key).ToArray();

    public void Clear()
    {
        _references.Clear();
        _cells.Clear();
        _plugins.Clear();
        _globals.Clear();
        _visible.Clear();
        _activationBlocked.Clear();
        _noFavorAllowed.Clear();
        _mapMarkers.Clear();
        _linkedReferences.Clear();
        _currentCell = null;
    }

    internal void UpdateReference(string refKey, ReferenceState state) => _references[refKey] = state;

    internal string AddPlacedReference(ReferenceState state)
    {
        string key;
        do
        {
            key = FormattableString.Invariant($"placed:{checked(++_lastPlacedId)}");
        } while (!_references.TryAdd(key, state));
        return key;
    }

    internal bool RemoveReference(string refKey)
    {
        if (!Valid(refKey) || !_references.Remove(refKey)) return false;
        var key = refKey.ToUpperInvariant();
        _visible.RemoveWhere(pair => pair.Source == key || pair.Target == key);
        _activationBlocked.Remove(refKey);
        _noFavorAllowed.Remove(FavorKey(refKey));
        _mapMarkers.Remove(refKey);
        var staleLinks = new List<(string Source, string Keyword)>();
        foreach (var pair in _linkedReferences)
        {
            if (SameKey(pair.Key.Source, refKey) || SameKey(pair.Value, refKey))
                staleLinks.Add(pair.Key);
        }
        foreach (var stale in staleLinks)
            _linkedReferences.Remove(stale);
        return true;
    }

    internal bool SetGlobalValue(string globalKey, double value)
    {
        if (!Valid(globalKey) || !double.IsFinite(value)) return false;
        if (_liveValues is not null) return _liveValues.SetGlobalValue(globalKey, value);
        _globals[globalKey] = value;
        return true;
    }

    internal bool HasLiveValues => _liveValues is not null;

    internal bool? SetLiveEnabled(string key, bool enabled) => _liveValues?.SetReferenceEnabled(key, enabled);

    internal bool? DeleteLiveReference(string key) => _liveValues?.DeleteReference(key);

    internal bool? SetLiveOpenState(string key, bool open) => _liveValues?.SetOpenState(key, open);

    internal bool? ActivateLiveReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) =>
        _liveValues?.ActivateReference(targetRefKey, activatorRefKey, defaultProcessingOnly);

    internal bool? SetDoorLocked(string key, bool locked, bool isLockOperation) =>
        _liveValues?.SetDoorLocked(key, locked, isLockOperation);

    internal bool? SetDoorLockLevel(string key, int lockLevel) =>
        _liveValues?.SetLockLevel(key, lockLevel);

    internal bool? SetLiveActivateTextOverride(string refKey, string? messageKey) =>
        _liveValues?.SetActivateTextOverride(refKey, messageKey);

    internal bool SetLiveActivationBlocked(string refKey, bool blocked, bool hideActivateText)
    {
        if (_liveValues?.SetActivationBlocked(refKey, blocked, hideActivateText) is { } live) return live;
        if (!Valid(refKey)) return false;
        if (blocked) _activationBlocked[refKey] = hideActivateText;
        else _activationBlocked.Remove(refKey);
        return true;
    }

    public bool IsNoFavorAllowed(string refKey) => Valid(refKey) && _noFavorAllowed.Contains(FavorKey(refKey));

    internal bool SetNoFavorAllowed(string refKey, bool noFavorAllowed)
    {
        if (!Valid(refKey)) return false;
        var key = FavorKey(refKey);
        if (noFavorAllowed) _noFavorAllowed.Add(key);
        else _noFavorAllowed.Remove(key);
        return true;
    }

    public bool RequestLiveFastTravel(string destinationRefKey)
    {
        if (SurvivalGate.FastTravelRefusal(destinationRefKey) is not null) return false;
        if (_liveValues?.RequestFastTravel(destinationRefKey) is { } live) return live;
        return Valid(destinationRefKey) && GetReferenceState(destinationRefKey) is not null;
    }

    internal bool AddLiveMapMarkerToMap(string markerRefKey, bool allowFastTravel)
    {
        if (_liveValues?.AddMapMarkerToMap(markerRefKey, allowFastTravel) is { } live) return live;
        if (!Valid(markerRefKey) || !_mapMarkers.TryGetValue(markerRefKey, out _)) return false;
        _mapMarkers[markerRefKey] = (true, allowFastTravel);
        return true;
    }

    internal bool SetLiveMapMarkerFastTravel(string markerRefKey, bool enabled)
    {
        if (_liveValues?.SetMapMarkerFastTravel(markerRefKey, enabled) is { } live) return live;
        if (!Valid(markerRefKey) || !_mapMarkers.TryGetValue(markerRefKey, out var marker)) return false;
        _mapMarkers[markerRefKey] = (marker.Visible, enabled);
        return true;
    }

    internal static bool IsFinite(EngineTransform value) =>
        IsFinite(value.Origin) && IsFinite(value.BasisX) && IsFinite(value.BasisY) && IsFinite(value.BasisZ);

    internal static bool Valid(string? key) => !string.IsNullOrWhiteSpace(key);

    private static bool IsFinite(EngineVector3 value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);

    private static bool SameKey(string left, string right) => StringComparer.OrdinalIgnoreCase.Equals(left, right);

    private static (string, string) SightPair(string source, string target) =>
        (source.ToUpperInvariant(), target.ToUpperInvariant());

    private static (string, string) LinkKey(string refKey, string? keywordKey) =>
        (refKey.ToUpperInvariant(), string.IsNullOrWhiteSpace(keywordKey) ? string.Empty : keywordKey.ToUpperInvariant());

    internal static string FavorKey(string refKey) =>
        !refKey.Contains('#') && EngineFormKey.TryParse(refKey, out var parsed)
            ? parsed.ToString()
            : refKey.Trim();
}
