using System.Runtime.CompilerServices;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Character;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth;

internal static class PlayerScriptValueWiring
{
    [ModuleInitializer]
    internal static void Install() =>
        ActorValueServiceNativeAdapters.Player = new ActorHealthValues(
            new PlayerLiveValues(
                OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey,
                () => PlayerHealth.Current,
                PlayerLimbs.Current,
                ActorValueEditorIds.Of,
                value => RadicleActorValueBase.Read(OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, value, out _)),
            HealthOf,
            ChangeHealth,
            ActorValueEditorIds.Of);

    private static (double Current, double Maximum)? HealthOf(string refKey) =>
        PapyrusActorHostPorts.StateOf(refKey) is { Health: { } now, MaxHealth: { } full } ? (now, full) : null;

    private static void ChangeHealth(string refKey, double delta)
    {
        if (PapyrusActorHostPorts.StateOf(refKey) is not { } state) return;
        if (delta < 0) state.Damage((float)-delta, null);
        else state.Heal((float)delta);
    }
}
