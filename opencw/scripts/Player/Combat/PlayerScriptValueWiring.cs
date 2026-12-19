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
        ActorValueServiceNativeAdapters.Player = new PlayerLiveValues(
            OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey,
            () => PlayerHealth.Current,
            PlayerLimbs.Current,
            ActorValueEditorIds.Of,
            value => RadicleActorValueBase.Read(OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, value, out _));
}
