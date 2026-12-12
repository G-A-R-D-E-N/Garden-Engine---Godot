using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal static class PapyrusActorServiceWiring
{
    internal static IActorStateService CreateActorValueService(
        ActorValueOverlay overlay,
        ActiveMagicEffects activeMagicEffects,
        ActorValueBaseReader readBase,
        Func<string, LiveActorLife?> readLife,
        ActorRuntimeOverlay runtimeOverlay,
        PlayerTeammates teammates,
        Func<string, bool> isPlayerReference,
        Func<string, bool> reevaluatePackage) =>
        new LiveActorValueService(
            new ActorStateService { Difficulty = GameDifficulty.Current, DifficultySource = () => GameDifficulty.Current },
            overlay,
            activeMagicEffects,
            readBase,
            readLife,
            PapyrusActorHostPorts.CreateFacts(),
            PapyrusActorHostPorts.CreateCombat(),
            PapyrusActorHostPorts.CreateRuntime(runtimeOverlay, teammates, isPlayerReference, reevaluatePackage));

    internal static LiveActorLife? LifeOf(string refKey) => PapyrusActorHostPorts.LifeOf(refKey);
}
