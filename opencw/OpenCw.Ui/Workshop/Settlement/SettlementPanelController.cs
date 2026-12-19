namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

public sealed class SettlementPanelController : ListDetailController<PanelRow>
{
    public const string NoSettlementsText = SettlementPanelView.NoSettlementsText;
    public const string NoSettlersText = SettlementPanelView.NoSettlersText;
    public const string NoRoutesText = SettlementPanelView.NoRoutesText;
    public const string DoneText = SettlementPanelView.DoneText;
    public const string NoValue = SettlementPanelView.NoValue;

    public const string MoveKey = SettlementPanelView.MoveKey;
    public const string CaravanKey = SettlementPanelView.CaravanKey;
    public const string JobKey = SettlementPanelView.JobKey;
    public const string UnassignKey = SettlementPanelView.UnassignKey;
    public const string RemoveKey = SettlementPanelView.RemoveKey;

    private static readonly Dictionary<MenuInputAction, Func<SettlementPanelController, bool>> InputHandlers = new()
    {
        [MenuInputAction.Accept] = controller => { controller.OnAccept(); return true; },
        [MenuInputAction.Back] = controller => { controller.OnBack(); return true; },
        [MenuInputAction.Left] = controller => controller.ShiftTab(-1),
        [MenuInputAction.TabPrev] = controller => controller.ShiftTab(-1),
        [MenuInputAction.Right] = controller => controller.ShiftTab(1),
        [MenuInputAction.TabNext] = controller => controller.ShiftTab(1),
    };

    private static readonly Dictionary<string, Action<SettlementPanelController>> ActionHandlers =
        new(StringComparer.Ordinal)
        {
            [MoveKey] = controller => controller.OpenPicker(false),
            [CaravanKey] = controller => controller.OpenPicker(true),
            [JobKey] = controller => controller.OpenJobPicker(),
            [UnassignKey] = controller => controller.Confirm(SettlementConfirmKind.Unassign),
            [RemoveKey] = controller => controller.Confirm(SettlementConfirmKind.RemoveRoute),
        };

    private static readonly Dictionary<PanelLevel, Action<SettlementPanelController>> AcceptHandlers = new()
    {
        [PanelLevel.Settlements] = controller => controller.AcceptSettlement(),
        [PanelLevel.Pane] = controller => controller.AcceptPane(),
    };

    private static readonly Dictionary<PanelLevel, Action<SettlementPanelController>> BackHandlers = new()
    {
        [PanelLevel.Actions] = controller => controller.BackToPane(),
        [PanelLevel.Pane] = controller => controller.BackFromPane(),
    };

    private readonly ISettlementProvider _provider;
    private readonly PanelLevel _floor;
    private PanelLevel _level;
    private SettlementTab _tab;
    private string _settlementId = string.Empty;
    private string _subjectId = string.Empty;
    private bool _subjectIsRoute;
    private SettlementConfirmKind _confirming;

    public SettlementPanelController(ISettlementProvider provider, bool embedded = false, string? settlementId = null)
        : base(new PlainListModel<PanelRow>(row => row.Key, row => row.Text))
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
        Embedded = embedded;
        _floor = PanelLevel.Settlements;
        if (settlementId is not null && provider.Settlements.Any(settlement => SettlementPanelView.SameId(settlement.Id, settlementId)))
        {
            _settlementId = settlementId;
            _floor = PanelLevel.Pane;
        }
        _level = _floor;
        Rebuild(null);
        provider.Changed += OnProviderChanged;
        Finished += _ => provider.Changed -= OnProviderChanged;
    }

    public event Action<string, SettlerChange>? SettlerChanged;
    public event Action<DestinationPickerController>? PickerRequested;
    public event Action? ExitRequested;

    public bool Embedded { get; }
    public PanelLevel Level => _level;
    public SettlementTab Tab => _tab;
    public bool IsConfirming => _confirming != SettlementConfirmKind.None;
    public override string Title => "Settlements";
    public override string Header => SettlementPanelView.BuildHeader(Snapshot());
    public override IReadOnlyList<MenuHint> Hints => SettlementPanelView.BuildHints(Snapshot());
    public override IReadOnlyList<MenuTextLine> DetailLines => SettlementPanelView.BuildDetailLines(Snapshot());

    public static string JobWord(SettlerJob job) => SettlementPanelView.JobWord(job);

    public static string MetricText(SettlementMetric metric) => SettlementPanelView.MetricText(metric);

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        if (IsConfirming) return HandleConfirm(action);
        return InputHandlers.TryGetValue(action, out var handler) ? handler(this) : Rows.Handle(action);
    }

    public void Refresh() => Rebuild(Rows.Selected?.Key);

    private SettlementPanelSnapshot Snapshot() => new(
        _provider, _level, _floor, _tab, _settlementId, _subjectId, _subjectIsRoute, _confirming, Rows.RowCount, Rows.Selected);

    private bool ShiftTab(int step)
    {
        if (_level != PanelLevel.Pane) return false;
        var count = Enum.GetValues<SettlementTab>().Length;
        _tab = (SettlementTab)(((int)_tab + step + count) % count);
        Sound("menu.tab");
        Rebuild(null);
        return true;
    }

    private void OnAccept()
    {
        if (AcceptHandlers.TryGetValue(_level, out var handler)) handler(this);
        else RunAction();
    }

    private void AcceptSettlement()
    {
        if (Rows.Selected is not { } settlement) return;
        _settlementId = settlement.Key;
        _level = PanelLevel.Pane;
        _tab = SettlementTab.Overview;
        Sound("menu.forward");
        Rebuild(null);
    }

    private void AcceptPane()
    {
        if (_tab == SettlementTab.Overview || Rows.Selected is not { } subject) return;
        _subjectId = subject.Key;
        _subjectIsRoute = _tab == SettlementTab.Routes;
        _level = PanelLevel.Actions;
        Sound("menu.forward");
        Rebuild(null);
    }

    private void OnBack()
    {
        if (BackHandlers.TryGetValue(_level, out var handler)) handler(this);
        else Exit();
    }

    private void BackToPane()
    {
        var subject = _subjectId;
        _level = PanelLevel.Pane;
        Sound("menu.back");
        Rebuild(subject);
    }

    private void BackFromPane()
    {
        if (_floor != PanelLevel.Settlements) { Exit(); return; }
        var settlement = _settlementId;
        _level = PanelLevel.Settlements;
        Sound("menu.back");
        Rebuild(settlement);
    }

    private void Exit()
    {
        if (Embedded) ExitRequested?.Invoke();
        else Finish(false);
    }

    private bool HandleConfirm(MenuInputAction action)
    {
        if (action == MenuInputAction.Back)
        {
            _confirming = SettlementConfirmKind.None;
            Raise();
        }
        else if (action == MenuInputAction.Accept)
        {
            var kind = _confirming;
            _confirming = SettlementConfirmKind.None;
            if (kind == SettlementConfirmKind.Unassign) Report(_provider.Unassign(_subjectId), _subjectId, SettlerChange.Unassigned);
            else Report(_provider.RemoveRoute(_subjectId), _subjectId, SettlerChange.Route);
        }
        return true;
    }

    private void RunAction()
    {
        if (Rows.Selected is not { } row) return;
        if (row.Disabled)
        {
            Say(row.Reason.Length > 0 ? row.Reason : DestinationPickerController.NotAvailableText);
            Sound("menu.blocked");
            return;
        }
        if (ActionHandlers.TryGetValue(row.Key, out var handler)) handler(this);
    }

    private void Confirm(SettlementConfirmKind confirming)
    {
        _confirming = confirming;
        Raise();
    }

    private void OpenPicker(bool caravan)
    {
        var settlerId = _subjectId;
        if (SettlementPanelView.FindSettler(_provider, settlerId) is null) return;
        Request(SettlementPanelPickers.TryCreateSettlementPicker(_provider, settlerId, caravan, () => Alive(settlerId), Reported));
    }

    private void OpenJobPicker()
    {
        var settlerId = _subjectId;
        var subjectName = SettlementPanelView.SubjectName(_provider, settlerId, _subjectIsRoute);
        Request(SettlementPanelPickers.TryCreateJobPicker(_provider, settlerId, subjectName, () => Alive(settlerId), Reported));
    }

    private void Request(DestinationPickerController? picker)
    {
        if (picker is null)
        {
            Say(DestinationPickerController.NotAvailableText);
            Sound("menu.blocked");
            return;
        }
        PickerRequested?.Invoke(picker);
    }

    private bool Alive(string settlerId) => !IsFinished && _level == PanelLevel.Actions && _subjectId == settlerId;

    private ActionResult Reported(ActionResult result, string settlerId, SettlerChange change)
    {
        if (result.Ok) Report(result, settlerId, change);
        return result;
    }

    private void Report(ActionResult result, string subjectId, SettlerChange change)
    {
        if (!result.Ok)
        {
            Say(result.Reason.Length > 0 ? result.Reason : DestinationPickerController.FailedText);
            Sound("menu.blocked");
            return;
        }
        Say(result.Reason.Length > 0 ? DoneText + " " + result.Reason : DoneText);
        SettlerChanged?.Invoke(subjectId, change);
        if (!IsFinished) Reconcile();
    }

    private void OnProviderChanged()
    {
        if (!IsFinished) Reconcile();
    }

    private void Reconcile()
    {
        if (_level != PanelLevel.Settlements && _provider.Settlements.All(settlement => !SettlementPanelView.SameId(settlement.Id, _settlementId)))
        {
            if (_floor == PanelLevel.Pane)
            {
                Finish(false);
                return;
            }
            _confirming = SettlementConfirmKind.None;
            _level = PanelLevel.Settlements;
        }
        if (_level == PanelLevel.Actions && !SubjectExists())
        {
            _confirming = SettlementConfirmKind.None;
            _level = PanelLevel.Pane;
        }
        Rebuild(Rows.Selected?.Key);
    }

    private bool SubjectExists() =>
        _subjectIsRoute
            ? SettlementPanelView.FindRoute(_provider, _subjectId) is { } route
                && (string.Equals(route.EndA, _settlementId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(route.EndB, _settlementId, StringComparison.OrdinalIgnoreCase))
            : SettlementPanelView.FindSettler(_provider, _subjectId) is { } settler
                && string.Equals(settler.HomeId, _settlementId, StringComparison.OrdinalIgnoreCase);

    private void Rebuild(string? selectKey)
    {
        var state = Snapshot();
        Rows.ShowRows(SettlementPanelView.BuildRows(state), selectKey);
        Rows.Summary = SettlementPanelView.BuildHeader(state);
    }
}
}
