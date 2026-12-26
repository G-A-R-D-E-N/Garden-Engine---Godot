using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed class SettlerCommandController : ListDetailController<CommandRow>, IDisposable
{
    public const string CommandKey = SettlerCommandView.CommandKey;
    public const string MoveKey = SettlerCommandView.MoveKey;
    public const string CaravanKey = SettlerCommandView.CaravanKey;
    public const string UnassignKey = SettlerCommandView.UnassignKey;
    public const string UnassignBedKey = SettlerCommandView.UnassignBedKey;
    public const string NoSettlersText = SettlerCommandView.NoSettlersText;
    public const string NoTargetsText = SettlerCommandView.NoTargetsText;
    public const string NotAvailableText = SettlerCommandView.NotAvailableText;
    public const string ChangedText = SettlerAssignmentsProvider.ChangedText;
    public const string FailedText = "That didn't work.";

    private readonly ISettlementProvider _provider;
    private readonly CommandLevel _floor;
    private CommandLevel _level;
    private string _settlerId = string.Empty;
    private IReadOnlyList<JobTarget> _targets = Array.Empty<JobTarget>();
    private bool _busy;

    private static readonly Dictionary<CommandLevel, Action<SettlerCommandController, CommandRow>> AcceptHandlers = new()
    {
        [CommandLevel.Settlers] = (controller, row) => controller.SelectSettler(row),
        [CommandLevel.Commands] = (controller, row) => controller.RunCommand(row),
    };

    private static readonly Dictionary<CommandLevel, Action<SettlerCommandController>> BackHandlers = new()
    {
        [CommandLevel.Targets] = controller => controller.GoTo(CommandLevel.Commands, CommandKey),
        [CommandLevel.Commands] = controller => controller.BackFromCommands(),
    };

    private static readonly Dictionary<MenuInputAction, Action<SettlerCommandController>> InputHandlers = new()
    {
        [MenuInputAction.Accept] = controller => controller.OnAccept(),
        [MenuInputAction.Back] = controller => controller.OnBack(),
    };

    private static readonly Dictionary<string, Action<SettlerCommandController>> CommandHandlers = new(StringComparer.Ordinal)
    {
        [UnassignKey] = controller => controller.Clear(false),
        [UnassignBedKey] = controller => controller.Clear(true),
        [CommandKey] = controller => controller.ChooseTarget(),
        [CaravanKey] = controller => controller.OpenPicker(true),
    };

    public SettlerCommandController(ISettlementProvider provider, string? settlerId = null)
        : base(new PlainListModel<CommandRow>(row => row.Key, row => row.Text))
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
        _floor = CommandLevel.Settlers;
        if (settlerId is not null
            && provider.Settlers.FirstOrDefault(settler => string.Equals(settler.Id, settlerId, StringComparison.OrdinalIgnoreCase)) is { } matched)
        {
            _settlerId = matched.Id;
            _floor = CommandLevel.Commands;
        }
        _level = _floor;
        Rebuild(null);
        Rows.Accepted += _ => OnAccept();
        provider.Changed += OnProviderChanged;
        Finished += _ => provider.Changed -= OnProviderChanged;
    }

    public event Action<string, SettlerChange>? SettlerChanged;

    public event Action<DestinationPickerController>? PickerRequested;

    public void Dispose() => _provider.Changed -= OnProviderChanged;

    public CommandLevel Level => _level;

    public string SettlerId => _settlerId;

    public override string Title => "Settler orders";

    public override string Header => SettlerCommandView.Header(_level, SettlerCommandView.SettlerName(_provider, _settlerId));

    public override IReadOnlyList<MenuHint> Hints => SettlerCommandView.Hints(_level, _floor);

    public override IReadOnlyList<MenuTextLine> DetailLines =>
        SettlerCommandView.BuildDetailLines(_level, Rows.RowCount, Rows.Selected, _provider, _settlerId, _targets);

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        if (_busy) return true;
        if (!InputHandlers.TryGetValue(action, out var handler)) return Rows.Handle(action);
        handler(this);
        return true;
    }

    private void Rebuild(string? selectKey)
    {
        Rows.ShowRows(SettlerCommandView.BuildRows(_level, _provider, _settlerId, _targets), selectKey);
        Rows.Summary = Header;
    }

    private void Blocked(string text)
    {
        Say(text);
        Sound("menu.blocked");
    }

    private void GoTo(CommandLevel level, string? selectKey)
    {
        var forward = level > _level;
        _level = level;
        Sound(forward ? "menu.forward" : "menu.back");
        Rebuild(selectKey);
    }

    private void OnBack()
    {
        if (BackHandlers.TryGetValue(_level, out var handler)) handler(this);
        else Finish(false);
    }

    private void BackFromCommands()
    {
        if (_floor == CommandLevel.Settlers) GoTo(CommandLevel.Settlers, _settlerId);
        else Finish(false);
    }

    private void OnAccept()
    {
        if (IsFinished || _busy || Rows.Selected is not { } row) return;
        if (AcceptHandlers.TryGetValue(_level, out var handler)) handler(this, row);
        else Assign(row);
    }

    private void SelectSettler(CommandRow row)
    {
        _settlerId = row.Key;
        GoTo(CommandLevel.Commands, null);
    }

    private void RunCommand(CommandRow row)
    {
        if (row.Disabled)
        {
            Blocked(row.Reason.Length > 0 ? row.Reason : NotAvailableText);
            return;
        }
        if (CommandHandlers.TryGetValue(row.Key, out var handler)) handler(this);
        else OpenPicker(false);
    }

    private void ChooseTarget()
    {
        try
        {
            _targets = _provider.ListJobTargets(_settlerId);
        }
        catch (Exception)
        {
            Blocked(FailedText);
            return;
        }
        GoTo(CommandLevel.Targets, null);
    }

    private void Assign(CommandRow row)
    {
        if (row.Disabled)
        {
            Blocked(row.Reason.Length > 0 ? row.Reason : NotAvailableText);
            return;
        }
        var settlerId = _settlerId;
        var name = SettlerCommandView.SettlerName(_provider, settlerId);
        var result = Guarded(() => _provider.AssignJob(settlerId, row.Key));
        if (IsFinished) return;
        if (!result.Ok)
        {
            Blocked(result.Reason.Length > 0 ? result.Reason : DestinationPickerController.FailedText);
            return;
        }
        Say(name + " is on the job." + (result.Reason.Length > 0 ? " " + result.Reason : ""));
        Sound("settler.assign");
        SettlerChanged?.Invoke(settlerId, SettlerChange.Job);
        Finish(true);
    }

    private void Clear(bool bed)
    {
        var settlerId = _settlerId;
        var name = SettlerCommandView.SettlerName(_provider, settlerId);
        var result = Guarded(() => bed ? _provider.UnassignBed(settlerId) : _provider.Unassign(settlerId));
        if (IsFinished) return;
        if (!result.Ok)
        {
            Blocked(result.Reason.Length > 0 ? result.Reason : FailedText);
            return;
        }
        Say(name + (bed ? " no longer has a bed." : " is no longer on the job."));
        Sound("menu.confirm");
        SettlerChanged?.Invoke(settlerId, SettlerChange.Unassigned);
        Finish(true);
    }

    private ActionResult Guarded(Func<ActionResult> call)
    {
        _busy = true;
        try
        {
            return call();
        }
        catch (Exception)
        {
            return new ActionResult(false, FailedText);
        }
        finally
        {
            _busy = false;
        }
    }

    private void OpenPicker(bool caravan)
    {
        var settlerId = _settlerId;
        if (SettlerCommandView.FindSettler(_provider, settlerId) is not { } settler) return;
        var entries = caravan && _provider is SettlerAssignmentsProvider caravanProvider
            ? caravanProvider.CaravanDestinations(settlerId)
                .Where(settlement => !string.Equals(settlement.Id, settler.HomeId, StringComparison.OrdinalIgnoreCase))
                .Select(settlement => new DestinationEntry(settlement.Id, settlement.Name)).ToList()
            : _provider.Settlements
            .Where(settlement => !string.Equals(settlement.Id, settler.HomeId, StringComparison.OrdinalIgnoreCase))
            .Select(settlement => new DestinationEntry(settlement.Id, settlement.Name))
            .ToList();
        var picker = DestinationPickerController.TryCreate(
            caravan ? "Assign route" : "Move settler",
            caravan ? "Set a route to {name}?" : "Send " + settler.Name + " to {name}?",
            entries,
            null,
            () => !IsFinished && _level == CommandLevel.Commands && string.Equals(_settlerId, settlerId, StringComparison.OrdinalIgnoreCase),
            id =>
            {
                ActionResult result;
                try
                {
                    result = caravan ? _provider.AssignCaravan(settlerId, id) : _provider.MoveHome(settlerId, id);
                }
                catch (Exception)
                {
                    return new ActionResult(false, FailedText);
                }
                if (!result.Ok) return result;
                if (result.Reason.Length > 0) Say(result.Reason);
                SettlerChanged?.Invoke(settlerId, caravan ? SettlerChange.Route : SettlerChange.Home);
                return result;
            });
        if (picker is null || PickerRequested is null)
        {
            Blocked(NotAvailableText);
            return;
        }
        PickerRequested(picker);
    }

    private void OnProviderChanged()
    {
        if (IsFinished) return;
        if (_level != CommandLevel.Settlers && SettlerCommandView.FindSettler(_provider, _settlerId) is null)
        {
            Finish(false);
            return;
        }
        if (_level == CommandLevel.Targets) _targets = _provider.ListJobTargets(_settlerId);
        Rebuild(Rows.Selected?.Key);
    }
}
