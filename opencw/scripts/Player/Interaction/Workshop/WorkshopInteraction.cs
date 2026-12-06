using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using Radicle.Interop;

namespace OpenCommonwealth;

public static class WorkshopInteraction
{
    public static bool Open(Node3D bench, CharacterBody3D? player = null, Func<Node3D?>? aim = null)
    {
        if (!bench.HasMeta("fo4_base_form_key") || !GameLoader.HasLoadOrder) return false;
        var ui = GameUI.Current;
        var sources = UiRecordSources.Current();
        var baseKey = bench.GetMeta("fo4_base_form_key").AsString();
        if (ui is null || sources is null || !GameLoader.TryParseKey(baseKey, out var key)) return false;
        var id = RecordKey.Format(key);
        try
        {
            if (!WorkshopSession.IsWorkshopBench(sources.Records, id)) return false;
        }
        catch (RadicleException)
        {
            return false;
        }
        try
        {
            var area = WorkshopBenches.AreaOf(bench);
            var stash = WorkshopBenches.StashOf(bench.GetTree(), area);
            var pool = new ComponentPool(sources.Records, PlayerItems.Current, stash);
            var catalog = sources.Workshop(pool, false, new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current));
            if (catalog.Roots.Count == 0)
            {
                ui.Hud.Toasts.Post("Nothing to build here.", ToastKind.Info);
                return true;
            }
            MenuView? menu = null;
            var scene = player is null ? null : new WorkshopScene(sources.Records, sources.WorkbenchKeywords(), player, bench, () => ui.Menus.Stack.Top == menu, area, aim, actor => WorkshopSettlers.CardOf(actor, bench, sources.Records));
            var session = scene is null
                ? new WorkshopSession(catalog, pool, _ => PlacementStatus.Unsupported, _ => false)
                : new WorkshopSession(catalog, pool, scene.Check, scene.Place, scene.Aimed, scene.Scrap, scene.Undo, scene.AimedSettler);
            var (settlers, refreshSettlers) = WorkshopSettlers.ProviderFor(bench, sources.Records);
            var controller = new WorkshopBuildController(catalog, session, settlers);
            controller.IntentRaised += intent =>
            {
                session.Follow(intent);
                if (intent is GhostCleared or CancelRequested) scene?.ClearGhost();
                if (intent is SettlerCommandRequested command)
                {
                    refreshSettlers();
                    OpenSettlerOrders(ui, settlers, command.SettlerId);
                }
            };
            session.Placed += _ =>
            {
                controller.Refresh();
                refreshSettlers();
            };
            session.Scrapped += _ =>
            {
                controller.Refresh();
                refreshSettlers();
            };
            menu = SwfWorkshopMenu.Create(controller, session, catalog, sources.Records);
            if (scene is not null) menu.AddChild(scene);
            if (ui.OpenMenu(menu)) return true;
            menu.QueueFree();
            ui.Hud.Toasts.Post("The build menu could not open.", ToastKind.Warning);
            return true;
        }
        catch (RadicleException ex)
        {
            GD.PushWarning($"[Workshop] {id}: records unavailable: {ex.Message}");
            ui.Hud.Toasts.Post("Workshop records could not be read.", ToastKind.Warning);
            return true;
        }
    }

    private static void OpenSettlerOrders(GameUI ui, ISettlementProvider settlers, string settlerId)
    {
        var orders = ListDetailMenu.Create(new SettlerCommandController(settlers, settlerId), "settler_command_menu");
        if (ui.OpenMenu(orders)) return;
        orders.QueueFree();
        ui.Hud.Toasts.Post("The settler orders could not open.", ToastKind.Warning);
    }
}
