namespace OpenCommonwealth.Simulation.Services
{
using System;
using OpenCommonwealth.Core;

public sealed class EngineServicesContainer(
    IWorldQueryService worldQuery,
    IWorldMutationService worldMutation,
    IActorStateService actorState,
    IActorPresentationService actorPresentation,
    IFactionService factions,
    IInputLayerService inputLayers,
    IInventoryService inventory,
    IQuestSceneService questScenes,
    IAudioVisualService audioVisual,
    IUiMenuService uiMenus) : IEngineServices
{
    public IWorldQueryService WorldQuery { get; } = worldQuery ?? throw new ArgumentNullException(nameof(worldQuery));

    public IWorldMutationService WorldMutation { get; } = worldMutation ?? throw new ArgumentNullException(nameof(worldMutation));

    public IActorStateService ActorState { get; } = actorState ?? throw new ArgumentNullException(nameof(actorState));

    public IActorPresentationService ActorPresentation { get; } = actorPresentation ?? throw new ArgumentNullException(nameof(actorPresentation));

    public IFactionService Factions { get; } = factions ?? throw new ArgumentNullException(nameof(factions));

    public IInputLayerService InputLayers { get; } = inputLayers ?? throw new ArgumentNullException(nameof(inputLayers));

    public IInventoryService Inventory { get; } = inventory ?? throw new ArgumentNullException(nameof(inventory));

    public IQuestSceneService QuestScenes { get; } = questScenes ?? throw new ArgumentNullException(nameof(questScenes));

    public IAudioVisualService AudioVisual { get; } = audioVisual ?? throw new ArgumentNullException(nameof(audioVisual));

    public IUiMenuService UiMenus { get; } = uiMenus ?? throw new ArgumentNullException(nameof(uiMenus));

    public IScriptHostStateService ScriptHostState { get; init; } = MissingScriptHostState.Instance;

    public ILeveledSpawnService? LeveledSpawns { get; init; }

    public IVolumetricLightingService VolumetricLighting { get; init; } = MissingVolumetricLightingService.Instance;

    public bool TryGetService(EngineServiceSlot slot, out object? service)
    {
        service = slot switch
        {
            EngineServiceSlot.WorldQuery => WorldQuery,
            EngineServiceSlot.WorldMutation => WorldMutation,
            EngineServiceSlot.ActorState => ActorState,
            EngineServiceSlot.ActorPresentation => ActorPresentation,
            EngineServiceSlot.Faction => Factions,
            EngineServiceSlot.InputLayer => InputLayers,
            EngineServiceSlot.Inventory => Inventory,
            EngineServiceSlot.QuestScene => QuestScenes,
            EngineServiceSlot.AudioVisual => AudioVisual,
            EngineServiceSlot.UiMenu => UiMenus,
            EngineServiceSlot.LeveledSpawn => LeveledSpawns,
            EngineServiceSlot.ScriptHostState => ScriptHostState,
            EngineServiceSlot.VolumetricLighting => VolumetricLighting,
            _ => null,
        };
        return service is not null;
    }
}

public interface IWorldValueOwner
{
    bool IsDoorLocked(string key);
    int GetLockLevel(string key);
    bool SetDoorLocked(string key, bool locked, bool isLockOperation);
    double GetGlobalValue(string key);
    bool SetGlobalValue(string key, double value);
    bool? IsReferenceEnabled(string key) => null;
    bool? IsReferenceLoaded(string key) => null;
    bool? IsPluginInstalled(string name) => null;
    bool? SetReferenceEnabled(string key, bool enabled) => null;
    bool? DeleteReference(string key) => null;
    bool? SetOpenState(string key, bool open) => null;
    bool? ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) => null;
    bool? IsActivationBlocked(string key) => null;
    bool? SetActivationBlocked(string key, bool blocked, bool hideActivateText) => null;
    bool? SetActivateTextOverride(string key, string? messageKey) => null;
    bool? RequestFastTravel(string destinationRefKey) => null;
    bool? AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) => null;
    bool? SetMapMarkerFastTravel(string markerRefKey, bool enabled) => null;
    bool? CanFastTravelToMarker(string markerRefKey) => null;
    bool TryGetLinkedReference(string refKey, string? keywordKey, out string? targetRefKey)
    {
        targetRefKey = null;
        return false;
    }
    int? GetOpenState(string key) => null;
    bool? SetLockLevel(string key, int lockLevel) => null;
}
}

namespace OpenCommonwealth.Services.Ui.Menus
{
public sealed record ActionResult(bool Ok, string Reason = "");
}

namespace OpenCommonwealth.Services.Ui.Dialogs
{
public enum DialogueOutcome
{
    Finished,
    Left,
    Aborted,
    Trade,
    Command,
}
}
