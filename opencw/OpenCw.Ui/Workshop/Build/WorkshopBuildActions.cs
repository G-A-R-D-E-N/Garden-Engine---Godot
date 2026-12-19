namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

internal sealed record WorkshopBuildActionCallbacks(
    IWorkshopWorld World,
    ISettlementProvider? Settlers,
    Func<bool> IsFinished,
    Action<WorkshopIntent> Intent,
    Action<string> Say,
    Action<string> Sound,
    Action NotifyChanged,
    Func<WorkshopBuildPanelKind, WorkshopTarget, bool> OpenPanel,
    Action<DestinationPickerController> RequestPicker,
    Action ClearGhost,
    Action GoUp,
    Func<bool> TrackSelected);

internal sealed class WorkshopBuildActions
{
    private readonly WorkshopBuildActionCallbacks _host;
    private readonly Dictionary<WorkshopBuildPanelKind, Action<string>> _panelHandlers;
    private readonly Dictionary<WorkshopAim, Func<MenuInputAction, bool>> _aimHandlers;
    private readonly Dictionary<MenuInputAction, Func<MenuInputAction, bool>> _handleGhost;
    private readonly Dictionary<MenuInputAction, Func<MenuInputAction, bool>> _handleHolding;
    private readonly Dictionary<MenuInputAction, Func<MenuInputAction, bool>> _handleWire;
    private readonly Dictionary<MenuInputAction, Func<WorkshopTarget, bool>> _handleTarget;
    private readonly Dictionary<MenuInputAction, Func<WorkshopSettlerCard, bool>> _handleSettler;

    internal WorkshopBuildActions(WorkshopBuildActionCallbacks host)
    {
        _host = host;
        _panelHandlers = new()
        {
            [WorkshopBuildPanelKind.Store] = id => { _host.Intent(new StoreRequested(id)); _host.Sound("build.store"); },
            [WorkshopBuildPanelKind.Scrap] = ConfirmScrap,
            [WorkshopBuildPanelKind.Repair] = id => _host.Intent(new RepairRequested(id)),
        };
        _aimHandlers = new()
        {
            [WorkshopAim.Ghost] = HandleGhost,
            [WorkshopAim.Holding] = HandleHolding,
            [WorkshopAim.WireHeld] = HandleWire,
            [WorkshopAim.TargetObject] = HandleTarget,
            [WorkshopAim.TargetSettler] = HandleSettler,
        };
        _handleGhost = new()
        {
            [MenuInputAction.Accept] = HandleGhostAccept,
            [MenuInputAction.Back] = HandleGhostBack,
            [MenuInputAction.TabPrev] = _ => _host.TrackSelected(),
        };
        _handleHolding = new()
        {
            [MenuInputAction.Accept] = HandleHoldingAccept,
            [MenuInputAction.Back] = HandleHoldingBack,
            [MenuInputAction.Compare] = HandleHoldingCompare,
            [MenuInputAction.PageUp] = _ => true,
            [MenuInputAction.PageDown] = _ => true,
        };
        _handleWire = new()
        {
            [MenuInputAction.Accept] = HandleWireAccept,
            [MenuInputAction.Back] = HandleWireBack,
        };
        _handleTarget = new()
        {
            [MenuInputAction.Accept] = HandleTargetAccept,
            [MenuInputAction.Favourite] = HandleTargetFavourite,
            [MenuInputAction.Compare] = HandleTargetCompare,
            [MenuInputAction.Search] = HandleTargetSearch,
            [MenuInputAction.TabNext] = HandleTargetTabNext,
        };
        _handleSettler = new()
        {
            [MenuInputAction.Accept] = HandleSettlerAccept,
            [MenuInputAction.Compare] = HandleSettlerCompare,
            [MenuInputAction.Favourite] = HandleSettlerFavourite,
        };
    }

    internal bool HandleAim(WorkshopAim aim, MenuInputAction action) =>
        _aimHandlers.TryGetValue(aim, out var handler) && handler(action);

    internal bool HandlePanel(MenuInputAction action, ref WorkshopBuildPanelKind panel, string panelTargetId)
    {
        if (action == MenuInputAction.Accept)
        {
            var kind = panel;
            panel = WorkshopBuildPanelKind.None;
            if (_panelHandlers.TryGetValue(kind, out var handler)) handler(panelTargetId);
            _host.NotifyChanged();
        }
        else if (action == MenuInputAction.Back)
        {
            panel = WorkshopBuildPanelKind.None;
            _host.NotifyChanged();
        }
        return true;
    }

    private bool Blocked(string text)
    {
        _host.Say(text);
        _host.Sound("menu.blocked");
        return true;
    }

    private bool HandleGhost(MenuInputAction action) =>
        _handleGhost.TryGetValue(action, out var handler) && handler(action);

    private bool HandleHolding(MenuInputAction action) =>
        _handleHolding.TryGetValue(action, out var handler) && handler(action);

    private bool HandleWire(MenuInputAction action) =>
        _handleWire.TryGetValue(action, out var handler) && handler(action);

    private bool HandleTarget(MenuInputAction action) =>
        _host.World.Target is { } target && _handleTarget.TryGetValue(action, out var handler) && handler(target);

    private bool HandleSettler(MenuInputAction action) =>
        _host.World.Settler is { } settler && _handleSettler.TryGetValue(action, out var handler) && handler(settler);

    private bool HandleGhostAccept(MenuInputAction action)
    {
        PlaceOrFail();
        return true;
    }

    private bool HandleGhostBack(MenuInputAction action)
    {
        _host.ClearGhost();
        _host.GoUp();
        return true;
    }

    private bool HandleHoldingAccept(MenuInputAction action)
    {
        PlaceOrFail();
        return true;
    }

    private bool HandleHoldingBack(MenuInputAction action)
    {
        _host.Intent(new CancelRequested());
        return true;
    }

    private bool HandleHoldingCompare(MenuInputAction action)
    {
        var held = _host.World.Target;
        if (held is { Scrappable: true, ScrapBlocked: false }) return _host.OpenPanel(WorkshopBuildPanelKind.Scrap, held);
        return Blocked("This can't be scrapped right now.");
    }

    private bool HandleWireAccept(MenuInputAction action)
    {
        if (_host.World.Target is not { } target || !target.PowerConnectable)
            return Blocked("This can't take a wire.");
        _host.Intent(new WireTargetRequested(target.Id));
        return WireOutcome();
    }

    private bool WireOutcome()
    {
        if (_host.World.LastWire is { Connected: true })
        {
            _host.Sound("build.place");
            return true;
        }
        var status = _host.World.LastWire?.Status ?? PlacementStatus.Blocked;
        return Blocked(WorkshopBuildText.Or(WorkshopBuildText.PlacementText(status), "This can't take a wire."));
    }

    private bool HandleWireBack(MenuInputAction action)
    {
        _host.Intent(new CancelRequested());
        return true;
    }

    private bool HandleTargetAccept(WorkshopTarget target)
    {
        if (!target.Selectable) return Blocked("This can't be moved.");
        _host.Intent(new MoveRequested(target.Id));
        _host.Sound("build.pickup");
        return true;
    }

    private bool HandleTargetFavourite(WorkshopTarget target) =>
        target.Storable ? _host.OpenPanel(WorkshopBuildPanelKind.Store, target) : Blocked("This can't be stored.");

    private bool HandleTargetCompare(WorkshopTarget target)
    {
        if (!target.Scrappable) return Blocked("This can't be scrapped.");
        return target.ScrapBlocked ? Blocked("This can't be scrapped right now.") : _host.OpenPanel(WorkshopBuildPanelKind.Scrap, target);
    }

    private bool HandleTargetSearch(WorkshopTarget target)
    {
        if (!target.Repairable) return Blocked("This doesn't need repairs.");
        if (target.RepairBlocked) return Blocked("This can't be repaired right now.");
        return _host.OpenPanel(target.RepairAffordable ? WorkshopBuildPanelKind.Repair : WorkshopBuildPanelKind.RepairInfo, target);
    }

    private bool HandleTargetTabNext(WorkshopTarget target)
    {
        if (!target.PowerConnectable) return Blocked("This can't take a wire.");
        _host.Intent(new WireRequested(target.Id));
        return _host.World.LastWire is { Connected: false } ? WireOutcome() : true;
    }

    private bool HandleSettlerAccept(WorkshopSettlerCard settler)
    {
        if (!settler.CanCommand)
            return Blocked(WorkshopBuildText.Or(settler.CommandReason, settler.Name + " won't take orders from you."));
        _host.Intent(new SettlerCommandRequested(settler.Id));
        return true;
    }

    private bool HandleSettlerCompare(WorkshopSettlerCard settler) =>
        settler.CanMove
            ? OpenPicker(settler, false)
            : Blocked(WorkshopBuildText.Or(settler.MoveReason, settler.Name + " can't be moved from this settlement."));

    private bool HandleSettlerFavourite(WorkshopSettlerCard settler) =>
        settler.CanCaravan
            ? OpenPicker(settler, true)
            : Blocked(WorkshopBuildText.Or(settler.CaravanReason, settler.Name + " can't be sent on a caravan route."));

    private void ConfirmScrap(string id)
    {
        var before = _host.World.ScrappedCount;
        _host.Intent(new ScrapRequested(id));
        if (before >= 0 && _host.World.ScrappedCount == before)
        {
            _host.Say(WorkshopBuildText.ScrapFailedText);
            _host.Sound("build.fail");
        }
        else _host.Sound("build.scrap");
    }

    private void PlaceOrFail()
    {
        if (_host.World.Placement == PlacementStatus.Valid)
        {
            var before = _host.World.PlacedCount;
            _host.Intent(new PlaceRequested());
            if (before >= 0 && _host.World.PlacedCount == before)
            {
                _host.Say(WorkshopBuildText.PlaceFailedText);
                _host.Sound("build.fail");
                return;
            }
            _host.Sound("build.place");
            return;
        }
        _host.Say(WorkshopBuildText.PlacementText(_host.World.Placement));
        _host.Sound("build.fail");
    }

    private bool OpenPicker(WorkshopSettlerCard settler, bool caravan)
    {
        var provider = _host.Settlers;
        if (provider is null) return Blocked("Not available yet.");
        var settlerId = settler.Id;
        var entries = caravan && provider is SettlerAssignmentsProvider caravanProvider
            ? caravanProvider.CaravanDestinations(settlerId)
                .Where(settlement => !string.Equals(settlement.Id, settler.HomeId, StringComparison.OrdinalIgnoreCase))
                .Select(settlement => new DestinationEntry(settlement.Id, settlement.Name)).ToList()
            : provider.Settlements
            .Where(settlement => !string.Equals(settlement.Id, settler.HomeId, StringComparison.OrdinalIgnoreCase))
            .Select(settlement => new DestinationEntry(settlement.Id, settlement.Name))
            .ToList();
        var picker = DestinationPickerController.TryCreate(
            caravan ? "Assign route" : "Move settler",
            caravan ? "Set a route to {name}?" : "Send {name} to live there?",
            entries,
            null,
            () => !_host.IsFinished() && string.Equals(_host.World.Settler?.Id, settlerId, StringComparison.OrdinalIgnoreCase),
            id =>
            {
                var result = caravan ? provider.AssignCaravan(settlerId, id) : provider.MoveHome(settlerId, id);
                if (result.Ok && result.Reason.Length > 0) _host.Say(result.Reason);
                return result;
            });
        if (picker is null) return Blocked("Not available yet.");
        _host.RequestPicker(picker);
        return true;
    }
}
}
