using System;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed class PapyrusWorldQueryBridge
{
    private readonly PapyrusWorldGlobals _globals = new();
    private readonly PapyrusWorldTravel _travel;
    private readonly PapyrusReferenceHost _references;
    private readonly ActivationBlocks _blocks;

    public PapyrusWorldQueryBridge(Func<GameSession?> getSession, PapyrusReferenceHost references, ActivationBlocks blocks)
    {
        _references = references;
        _blocks = blocks;
        _travel = new PapyrusWorldTravel(getSession, references);
    }

    internal double GetGlobalValue(string key) => _globals.GetGlobalValue(key);

    internal bool SetGlobalValue(string key, double value) => _globals.SetGlobalValue(key, value);

    internal bool? IsReferenceEnabled(string key) => ActorEnableState.IsEnabled(key);

    internal bool? IsReferenceLoaded(string key) => _references.IsReference3DLoaded(key);

    internal bool? IsPluginInstalled(string name) => _globals.IsPluginInstalled(name);

    internal bool? ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) =>
        _travel.ActivateReference(targetRefKey, activatorRefKey, defaultProcessingOnly);

    internal bool? IsActivationBlocked(string key) => _blocks.IsBlocked(key);

    internal bool? SetActivationBlocked(string key, bool blocked, bool hideActivateText)
    {
        _blocks.Set(key, blocked, hideActivateText);
        return true;
    }

    internal bool? SetActivateTextOverride(string key, string? messageKey)
    {
        _blocks.SetTextOverride(key, messageKey);
        return true;
    }

    internal bool? RequestFastTravel(string destinationRefKey) =>
        _references.QueueScriptedFastTravel(destinationRefKey);

    internal bool? AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) =>
        _travel.AddMapMarkerToMap(markerRefKey, allowFastTravel);

    internal bool? SetMapMarkerFastTravel(string markerRefKey, bool enabled) =>
        _travel.SetMapMarkerFastTravel(markerRefKey, enabled);

    internal bool? CanFastTravelToMarker(string markerRefKey) => _travel.CanFastTravelToMarker(markerRefKey);

    internal bool TryGetLinkedReference(string refKey, string? keywordKey, out string? targetRefKey)
    {
        if (!ReferenceOverrides.Current.TryGetLink(refKey, keywordKey, out targetRefKey)) targetRefKey = RadicleLinkedRefs.Read(refKey, keywordKey);
        return true;
    }
}
