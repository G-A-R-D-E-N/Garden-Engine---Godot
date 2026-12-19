namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

internal sealed record WorkshopHintContext(
    IWorkshopWorld World,
    IWorkshopCatalog Catalog,
    WorkshopNode? Selected,
    HashSet<string> Tracked,
    string BackLabel,
    string Blocked);

internal static class WorkshopBuildHints
{
    private static readonly Dictionary<WorkshopAim, Func<List<MenuHint>, WorkshopHintContext, bool>> AimBuilders = new()
    {
        [WorkshopAim.Ghost] = AddGhostHints,
        [WorkshopAim.Holding] = AddHoldingHints,
        [WorkshopAim.WireHeld] = AddWireHints,
        [WorkshopAim.TargetObject] = AddObjectHints,
        [WorkshopAim.TargetSettler] = AddSettlerHints,
    };

    internal static List<MenuHint> Build(
        WorkshopBuildPanelKind panel,
        IWorkshopWorld world,
        IWorkshopCatalog catalog,
        WorkshopNode? selected,
        HashSet<string> tracked,
        string backLabel)
    {
        var hints = new List<MenuHint>();
        if (panel != WorkshopBuildPanelKind.None)
        {
            if (panel != WorkshopBuildPanelKind.RepairInfo) hints.Add(new MenuHint(MenuInputAction.Accept, "Confirm"));
            hints.Add(new MenuHint(MenuInputAction.Back, panel == WorkshopBuildPanelKind.RepairInfo ? "Close" : "Cancel"));
            return hints;
        }
        var blocked = world.Placement == PlacementStatus.Valid ? string.Empty : " (blocked)";
        var context = new WorkshopHintContext(world, catalog, selected, tracked, backLabel, blocked);
        if (!AimBuilders.TryGetValue(world.Aim, out var handler) || !handler(hints, context))
        {
            if (selected is not null)
                hints.Add(new MenuHint(MenuInputAction.Accept, selected.IsCategory ? "Open" : "Select"));
            hints.Add(new MenuHint(MenuInputAction.Back, backLabel));
        }
        hints.Add(new MenuHint(MenuInputAction.Sort, "Exit"));
        return hints;
    }

    private static bool AddGhostHints(List<MenuHint> hints, WorkshopHintContext context)
    {
        hints.Add(new MenuHint(MenuInputAction.Accept, "Place" + context.Blocked));
        hints.Add(new MenuHint(MenuInputAction.Back, "Cancel"));
        if (context.Selected?.Item is { } item)
        {
            var tracked = context.Tracked.Contains(item.Id);
            if (tracked || WorkshopBuildText.IsShort(context.Catalog, item))
                hints.Add(new MenuHint(MenuInputAction.TabPrev, tracked ? "Stop tracking" : "Track materials"));
        }
        return true;
    }

    private static bool AddHoldingHints(List<MenuHint> hints, WorkshopHintContext context)
    {
        hints.Add(new MenuHint(MenuInputAction.Accept, "Put down" + context.Blocked));
        hints.Add(new MenuHint(MenuInputAction.Back, "Cancel"));
        if (context.World.Target is { Scrappable: true }) hints.Add(new MenuHint(MenuInputAction.Compare, "Scrap"));
        return true;
    }

    private static bool AddWireHints(List<MenuHint> hints, WorkshopHintContext context)
    {
        hints.Add(new MenuHint(MenuInputAction.Accept, "Place wire end" + context.Blocked));
        hints.Add(new MenuHint(MenuInputAction.Back, "Cancel"));
        return true;
    }

    private static bool AddObjectHints(List<MenuHint> hints, WorkshopHintContext context)
    {
        if (context.World.Target is not { } target) return false;
        if (target.Selectable) hints.Add(new MenuHint(MenuInputAction.Accept, "Move"));
        hints.Add(new MenuHint(MenuInputAction.Back, context.BackLabel));
        if (target.Scrappable) hints.Add(new MenuHint(MenuInputAction.Compare, "Scrap"));
        if (target.Storable) hints.Add(new MenuHint(MenuInputAction.Favourite, "Store"));
        if (target.Repairable) hints.Add(new MenuHint(MenuInputAction.Search, "Repair"));
        if (target.PowerConnectable) hints.Add(new MenuHint(MenuInputAction.TabNext, "Attach wire"));
        return true;
    }

    private static bool AddSettlerHints(List<MenuHint> hints, WorkshopHintContext context)
    {
        if (context.World.Settler is null) return false;
        hints.Add(new MenuHint(MenuInputAction.Accept, "Command"));
        hints.Add(new MenuHint(MenuInputAction.Back, context.BackLabel));
        hints.Add(new MenuHint(MenuInputAction.Compare, "Move"));
        hints.Add(new MenuHint(MenuInputAction.Favourite, "Caravan"));
        return true;
    }
}
}
