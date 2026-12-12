using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed class PapyrusWorldTravel
{
    private readonly Func<GameSession?> _getSession;
    private readonly PapyrusReferenceHost _references;

    public PapyrusWorldTravel(Func<GameSession?> getSession, PapyrusReferenceHost references)
    {
        _getSession = getSession;
        _references = references;
    }

    internal bool? ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly)
    {
        var activator = string.IsNullOrWhiteSpace(activatorRefKey)
            ? PapyrusValue.None
            : PapyrusValue.FromObject(new EngineObjectReference(activatorRefKey));
        if (!defaultProcessingOnly)
            _references.Activations?.Enqueue(targetRefKey, activator);
        return _references.ActivateDefault(targetRefKey, activator, defaultProcessingOnly);
    }

    internal bool? RequestFastTravel(string destinationRefKey)
    {
        if (SurvivalGate.FastTravelRefusal() is { } refusal)
        {
            Godot.GD.PushWarning($"[Papyrus] fast travel refused: {refusal}");
            return false;
        }
        return _references.QueueFastTravel(destinationRefKey);
    }

    internal bool? AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) =>
        _getSession()?.FastTravel is { } travel ? travel.AddToMap(markerRefKey, allowFastTravel) : null;

    internal bool? SetMapMarkerFastTravel(string markerRefKey, bool enabled) =>
        _getSession()?.FastTravel is { } travel ? travel.SetMarkerTravel(markerRefKey, enabled) : null;

    internal bool? CanFastTravelToMarker(string markerRefKey) =>
        SurvivalGate.Active ? false
        : _getSession()?.FastTravel is { } travel ? travel.Marker(markerRefKey) is { CanTravel: true } : null;
}
