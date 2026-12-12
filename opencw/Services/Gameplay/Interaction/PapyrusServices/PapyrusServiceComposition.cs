using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Cloth;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth.Services.Interaction;

public static class PapyrusServiceComposition
{
    public static EngineServicesContainer Compose(
        Func<string, EngineVector3?> position, IWorldValueOwner values, Func<string, string, string?>? placeLive,
        IActorStateService actorState, IInventoryService inventory, IAudioVisualService audioVisual, IUiMenuService uiMenu,
        Func<string, string, bool> playIdle, Func<string, string, bool> playAnimation, ILiveFactionOwner factionOwner,
        PlayerControlLock controls, FastTravelState fastTravel,
        Func<GameSession?> session, Func<SceneRuntime?> scenes, Func<QuestAliasResolver?> aliases,
        IScriptHostStateService? scriptHostState = null, Func<string, string?, bool>? lookAt = null,
        Func<string, bool, bool>? headTracking = null,
        RadicleClothHairReader? clothReader = null,
        Func<string, string, (Radicle.Interop.Record? Npc, ushort Level, ulong Seed)>? resolveClothActor = null,
        IVolumetricLightingService? volumetricLighting = null)
    {
        var world = new WorldQueryService(position, values);
        if (scriptHostState is LiveScriptHostState live)
        {
            live.WorldHostSource = () => session()?.WorldHost;
            live.StoryEventWaitAdapterSource = () => session()?.StoryEventWaiter;
            live.ScriptHostSource = () => session()?.Host;
        }
        return new EngineServicesContainer(world, new WorldMutationService(world, placeLive), actorState,
            new ActorPresentationService(new LiveActorPresentation(playIdle, playAnimation, lookAt, headTracking), clothReader, resolveClothActor), new FactionService(live: factionOwner),
            new LiveInputLayerService(controls, fastTravel), inventory, new LiveQuestSceneService(session, scenes, aliases), audioVisual, uiMenu)
        {
            ScriptHostState = scriptHostState ?? MissingScriptHostState.Instance,
            VolumetricLighting = volumetricLighting ?? MissingVolumetricLightingService.Instance,
        };
    }
}
