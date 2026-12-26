using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Effects;

namespace OpenCommonwealth;

internal static class StreamedCellHostBridge
{
    [ModuleInitializer]
    internal static void Install()
    {
        StreamedCellHooks.AdoptCell = static cell => Lighting.EnvironmentController.Active?.AdoptCell(cell);
        StreamedCellHooks.ResolveLeveled = static root => NpcPuppetSpawner.ResolveLeveled(root);
        StreamedCellHooks.AttachNav = static (root, path) => NavService.AttachCellAsync(root, path);
        StreamedCellHooks.SpawnActors = static root => NpcPuppetSpawner.SpawnCell(root, true);
        StreamedCellHooks.DespawnActors = static root => NpcPuppetSpawner.DespawnAll(root);
        StreamedCellHooks.ResetActorBake = static () => NpcPuppetSpawner.ResetBakeState();
        CharGenMirrorMist.SequenceActive = static () => PlayerController.IsMirrorSequenceActive;
        CharGenMirrorMist.LoadingOverlayVisible = static () => PrewarSanctuary.IsLoadingOverlayVisible;
        CharGenMirrorMist.ClearRequested = static () =>
            GameUI.Current?.Menus is { } menus
            && (menus.IsOpen(UI.Bootstrap.CharGenMenuCoordinator.CharGenMenuId)
                || menus.IsOpen(UI.Bootstrap.CharGenMenuCoordinator.LooksMenuId));
    }
}
