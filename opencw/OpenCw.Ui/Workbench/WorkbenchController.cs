using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Dialogs;

namespace OpenCommonwealth.Services.Ui.Workbench;

public sealed class WorkbenchController : ListDetailController<BenchRow>
{
    public const string EmptyText = "Nothing to work on.";
    public const string ChangedText = WorkbenchRenameFlow.ChangedText;
    public const string DoneText = "Done.";
    public const string DefaultVerb = "Apply";
    public const string ScrapVerb = "Scrap";
    public const string FailedText = WorkbenchRenameFlow.FailedText;
    public const string RenamedText = WorkbenchRenameFlow.RenamedText;
    public const string RenameTitle = WorkbenchRenameFlow.RenameTitle;
    public const string RenamePrompt = WorkbenchRenameFlow.RenamePrompt;

    private static readonly Dictionary<MenuInputAction, Action<WorkbenchController>> InputCommands = new()
    {
        [MenuInputAction.Accept] = controller => controller.OnAccept(),
        [MenuInputAction.Back] = controller => controller.OnBack(),
    };

    private static readonly Dictionary<WorkbenchView, Action<WorkbenchController>> AcceptCommands = new()
    {
        [WorkbenchView.Targets] = controller => controller.AcceptTarget(),
        [WorkbenchView.Slots] = controller => controller.AcceptSlot(),
        [WorkbenchView.Options] = controller => controller.AcceptOption(),
        [WorkbenchView.Confirm] = controller => controller.OnConfirm(),
    };

    private static readonly Dictionary<WorkbenchView, Action<WorkbenchController>> BackCommands = new()
    {
        [WorkbenchView.Targets] = controller => controller.Finish(false),
        [WorkbenchView.Slots] = controller => controller.GoTo(WorkbenchView.Targets, controller._targetId),
        [WorkbenchView.Options] = controller => controller.GoTo(WorkbenchView.Slots, controller._slotId),
        [WorkbenchView.Confirm] = controller => controller.GoTo(
            controller._scrap is null ? WorkbenchView.Options : WorkbenchView.Targets,
            controller._scrap is null ? controller._optionId : controller._targetId),
    };

    private readonly IWorkbenchRecipes _recipes;
    private readonly IWorkbenchScrap? _scrapper;
    private readonly IWorkbenchConditionStamp? _conditionState;
    private readonly IWorkbenchCardRetry? _cardRetry;
    private ScrapPreview? _scrap;
    private readonly WorkbenchRenameFlow _renameFlow;
    private WorkbenchView _view;
    private string _targetId = string.Empty;
    private string _slotId = string.Empty;
    private string _optionId = string.Empty;
    private string _stamp;
    private string _conditionStamp = string.Empty;
    private string _cardRetryKey = string.Empty;
    private int _cardRetryAttempts;
    private double _cardRetryCooldown;
    private bool _crafting;
    private const int MaxCardRetries = 3;
    private const double CardRetryCooldownSeconds = 0.25;

    public WorkbenchController(IWorkbenchRecipes recipes, IWorkbenchRename? rename = null)
        : base(new PlainListModel<BenchRow>(row => row.Key, row => row.Text))
    {
        ArgumentNullException.ThrowIfNull(recipes);
        _recipes = recipes;
        _scrapper = recipes as IWorkbenchScrap;
        _conditionState = recipes as IWorkbenchConditionStamp;
        _cardRetry = recipes as IWorkbenchCardRetry;
        _renameFlow = new WorkbenchRenameFlow(recipes, rename, () => IsFinished, Say, Sound, Reconcile, s => _stamp = s);
        _stamp = recipes.Stamp;
        Rebuild(null);
    }

    public event Action<string>? CraftCompleted;
    public event Action<string>? CraftRejected;
    public event Action<RenameRequest>? RenameRequested;

    public bool CanRenameSelected => _renameFlow.CanRename(_view, Rows.Selected);
    public bool CanScrapSelected => _view == WorkbenchView.Targets && Rows.Selected is { } row && _scrapper?.CanScrap(row.Key) == true;
    public bool CanTagMissingSelected => _view == WorkbenchView.Options && Rows.Selected is { } option
        && _recipes.Requirements(_targetId, _slotId, option.Key).Any(n => _recipes.AvailableCount(n.Id) < n.Needed);
    public bool ToggleTagMissingIngredient(string componentId, string name = "")
    {
        if (string.IsNullOrWhiteSpace(componentId)) return false;
        var tagged = PipBoy.ComponentSearchTags.Current.Toggle(componentId, name);
        Raise();
        return tagged;
    }
    public bool ToggleTagMissingIngredients()
    {
        var optionId = _view == WorkbenchView.Options ? Rows.Selected?.Key : _view == WorkbenchView.Confirm && _scrap is null ? _optionId : null;
        if (string.IsNullOrEmpty(optionId)) return false;
        var missing = _recipes.Requirements(_targetId, _slotId, optionId)
            .Where(n => _recipes.AvailableCount(n.Id) < n.Needed && !string.IsNullOrWhiteSpace(n.Id))
            .ToList();
        if (missing.Count == 0) return false;
        var shouldTag = missing.Any(n => !PipBoy.ComponentSearchTags.Current.IsTagged(n.Id));
        foreach (var need in missing)
            PipBoy.ComponentSearchTags.Current.SetTagged(need.Id, shouldTag, need.Name);
        Sound("menu.forward");
        Raise();
        return true;
    }
    public WorkbenchView View => _view;
    public string Verb => string.IsNullOrWhiteSpace(_recipes.ApplyVerb) ? DefaultVerb : _recipes.ApplyVerb;
    public override string Title => _recipes.Title;
    public override string Header => WorkbenchProjection.BuildHeader(ProjectionState());
    public override IReadOnlyList<MenuHint> Hints => WorkbenchProjection.BuildHints(ProjectionState());
    public override IReadOnlyList<MenuTextLine> DetailLines => WorkbenchProjection.BuildDetailLines(ProjectionState(), EmptyText);

    public BenchArtState ArtState() => WorkbenchProjection.BuildArtState(ProjectionState());

    public static string StateWord(WorkbenchOptionState state) => WorkbenchProjection.StateWord(state);

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        if (_crafting) return true;
        if (InputCommands.TryGetValue(action, out var command))
        {
            command(this);
            return true;
        }
        if (action == MenuInputAction.Favourite && CanRenameSelected)
        {
            _renameFlow.RequestRename(Rows.Selected, RenameRequested);
            return true;
        }
        if (action == MenuInputAction.Compare && CanScrapSelected)
        {
            RequestScrap(Rows.Selected!.Key);
            return true;
        }
        if (action == MenuInputAction.Compare && CanTagMissingSelected)
        {
            return ToggleTagMissingIngredients();
        }
        return _view != WorkbenchView.Confirm && Rows.Handle(action);
    }

    public override void Tick(double deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (IsFinished || _crafting) return;
        var stamp = _recipes.Stamp;
        var conditionStamp = CurrentConditionStamp();
        if (stamp == _stamp && conditionStamp == _conditionStamp)
        {
            RetryFailedCard(deltaSeconds);
            return;
        }
        _stamp = stamp;
        _conditionStamp = conditionStamp;
        _cardRetryAttempts = 0;
        _cardRetryCooldown = 0;
        Reconcile();
    }

    private void RetryFailedCard(double deltaSeconds)
    {
        if (_cardRetry?.CardReadFailed != true)
        {
            _cardRetryAttempts = 0;
            _cardRetryCooldown = 0;
            return;
        }
        var key = $"{_view}|{Rows.Selected?.Key}|{_targetId}|{_slotId}|{_optionId}";
        if (key != _cardRetryKey)
        {
            _cardRetryKey = key;
            _cardRetryAttempts = 0;
            _cardRetryCooldown = 0;
        }
        if (_cardRetryAttempts >= MaxCardRetries)
        {
            _cardRetryCooldown += Math.Max(0, deltaSeconds);
            if (_cardRetryCooldown < CardRetryCooldownSeconds)
                return;
            _cardRetryCooldown = 0;
        }
        else
        {
            _cardRetryAttempts++;
        }
        Raise();
    }

    private string CurrentConditionStamp() => _conditionState?.ConditionStamp ?? string.Empty;

    private WorkbenchProjectionState ProjectionState() => new(
        _recipes, _view, _scrap is null ? Verb : ScrapVerb)
    {
        TargetId = _targetId,
        SlotId = _slotId,
        OptionId = _optionId,
        RowCount = Rows.RowCount,
        SelectedKey = Rows.Selected?.Key,
        SelectedIndex = Rows.SelectedIndex,
        ScrollTop = Rows.ScrollTop,
        CanRenameSelected = CanRenameSelected,
        CanScrapSelected = CanScrapSelected,
        CanTagMissingSelected = CanTagMissingSelected,
        Scrap = _scrap,
    };

    private void Rebuild(string? selectKey)
    {
        _conditionStamp = CurrentConditionStamp();
        var state = ProjectionState();
        Rows.ShowRows(WorkbenchProjection.BuildRows(state), selectKey);
        Rows.Summary = WorkbenchProjection.BuildHeader(state);
    }

    private void OnAccept()
    {
        if (AcceptCommands.TryGetValue(_view, out var command)) command(this);
    }

    private void AcceptTarget()
    {
        if (Rows.Selected is not { } target) return;
        _targetId = target.Key;
        GoTo(WorkbenchView.Slots, null);
    }

    private void AcceptSlot()
    {
        if (Rows.Selected is not { } slot) return;
        _slotId = slot.Key;
        GoTo(WorkbenchView.Options, null);
    }

    private void AcceptOption()
    {
        if (Rows.Selected is not { } option) return;
        var state = _recipes.StateOf(_targetId, _slotId, option.Key);
        if (state != WorkbenchOptionState.Available)
        {
            Say(StateWord(state) + ".");
            Sound(state is WorkbenchOptionState.LackingMaterials or WorkbenchOptionState.PerkRequired ? "bench.build_fail" : "menu.blocked");
            return;
        }
        _optionId = option.Key;
        GoTo(WorkbenchView.Confirm, null);
    }

    private void OnBack()
    {
        if (BackCommands.TryGetValue(_view, out var command)) command(this);
    }

    private void GoTo(WorkbenchView view, string? selectKey)
    {
        var forward = view > _view;
        _view = view;
        Sound(forward ? "menu.forward" : "menu.back");
        if (view != WorkbenchView.Confirm) _scrap = null;
        if (view == WorkbenchView.Confirm)
        {
            Rows.SetRows(Array.Empty<BenchRow>());
            Rows.Summary = Header;
            Raise();
            return;
        }
        Rebuild(selectKey);
    }

    private void RequestScrap(string targetId)
    {
        var preview = _scrapper!.PreviewScrap(targetId);
        if (preview.Refusal.Length > 0)
        {
            Say(preview.Refusal);
            Sound("menu.blocked");
            return;
        }
        _targetId = targetId;
        _scrap = preview;
        GoTo(WorkbenchView.Confirm, null);
    }

    private void OnConfirm()
    {
        if (_scrap is null)
        {
            Craft();
            return;
        }
        var now = _scrapper!.PreviewScrap(_targetId);
        if (now.Refusal.Length == 0 && !now.Yield.SequenceEqual(_scrap.Yield))
        {
            _scrap = now;
            GoTo(WorkbenchView.Confirm, null);
            Say(ChangedText);
            Sound("menu.blocked");
            return;
        }
        var result = _scrapper!.ScrapItem(_targetId);
        _stamp = _recipes.Stamp;
        GoTo(WorkbenchView.Targets, _targetId);
        Say(result.Ok ? DoneText : result.Reason.Length > 0 ? result.Reason : FailedText);
        Sound(result.Ok ? "menu.confirm" : "menu.blocked");
    }

    private void Craft()
    {
        if (_recipes.StateOf(_targetId, _slotId, _optionId) != WorkbenchOptionState.Available)
        {
            Say(ChangedText);
            Sound("menu.blocked");
            GoTo(WorkbenchView.Options, _optionId);
            return;
        }
        var optionId = _optionId;
        _crafting = true;
        ActionResult result;
        try
        {
            result = _recipes.Craft(_targetId, _slotId, optionId);
        }
        finally
        {
            _crafting = false;
        }
        if (IsFinished) return;
        _stamp = _recipes.Stamp;
        if (result.Ok)
        {
            ReturnAfterCraft(optionId);
            Say(DoneText);
            Sound("menu.confirm");
            CraftCompleted?.Invoke(optionId);
            return;
        }
        var reason = result.Reason.Length > 0 ? result.Reason : FailedText;
        ReturnAfterCraft(optionId);
        Say(reason);
        Sound("menu.blocked");
        CraftRejected?.Invoke(reason);
    }

    private void ReturnAfterCraft(string optionId)
    {
        if (_recipes.Targets.All(t => t.Id != _targetId)) GoTo(WorkbenchView.Targets, _targetId);
        else if (_recipes.SlotsOf(_targetId).All(s => s.Id != _slotId)) GoTo(WorkbenchView.Slots, _slotId);
        else GoTo(WorkbenchView.Options, optionId);
    }

    private void Reconcile()
    {
        var selectKey = Rows.Selected?.Key;
        if (_scrap is not null)
        {
            var fresh = _scrapper!.PreviewScrap(_targetId);
            if (fresh.Refusal.Length == 0)
            {
                _scrap = fresh;
                Raise();
                return;
            }
            _scrap = null;
            _view = WorkbenchView.Targets;
            Say(ChangedText);
        }
        if (_view >= WorkbenchView.Slots && _recipes.Targets.All(t => t.Id != _targetId)) _view = WorkbenchView.Targets;
        if (_view >= WorkbenchView.Options && _recipes.SlotsOf(_targetId).All(s => s.Id != _slotId))
            _view = WorkbenchView.Slots;
        if (_view >= WorkbenchView.Confirm
            && (_recipes.OptionsOf(_targetId, _slotId).All(o => o.Id != _optionId)
                || _recipes.StateOf(_targetId, _slotId, _optionId) != WorkbenchOptionState.Available))
        {
            _view = WorkbenchView.Options;
            selectKey = _optionId;
            Say(ChangedText);
        }
        if (_view == WorkbenchView.Confirm)
        {
            Raise();
            return;
        }
        Rebuild(selectKey);
    }
}
