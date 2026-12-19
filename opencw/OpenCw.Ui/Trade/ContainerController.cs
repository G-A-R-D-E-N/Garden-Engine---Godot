using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed class ContainerController : ListDetailController<ContainerRow>
{
    public const int WholeStackLimit = 5;
    public const int StepDivisor = ContainerQuantityPicker.StepDivisor;
    public const string EmptyText = ContainerText.Empty;
    public const string TheftText = ContainerText.Theft;
    public const string OverText = ContainerText.OverEncumbered;
    public const string ChangedText = ContainerText.Changed;
    public const string UnavailableText = ContainerText.Unavailable;
    public const string FailedText = ContainerText.Failed;

    private static readonly Dictionary<MenuInputAction, Func<ContainerController, bool>> ContainerActions = new()
    {
        [MenuInputAction.Left] = static model => model.SwitchSide(ContainerSide.Container),
        [MenuInputAction.Right] = static model => model.SwitchSide(ContainerSide.Player),
        [MenuInputAction.PageUp] = static model => model.SwitchSide(ContainerSide.Player),
        [MenuInputAction.PageDown] = static model => model.SwitchSide(ContainerSide.Container),
        [MenuInputAction.Accept] = static model => { model.Transfer(); return true; },
        [MenuInputAction.Favourite] = static model => { model.TakeAll(); return true; },
        [MenuInputAction.Back] = static model => { model.Outcome = ContainerOutcome.Closed; model.Finish(false); return true; },
    };

    private readonly IContainerRules _rules;
    private readonly ContainerQuantityPicker _picker = new();
    private ContainerSide _side = ContainerSide.Container;
    private int _revision;
    private bool _busy;

    public ContainerController(IContainerRules rules)
        : base(new PlainListModel<ContainerRow>(row => row.Id, TextOf))
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = rules;
        _revision = rules.Revision;
        Refresh(true);
        Rows.Accepted += _ => OnRowAccepted();
    }

    public event Action? TookAll;

    public ContainerOutcome Outcome { get; private set; }

    public ContainerSide Side => _side;

    public string PlayerListHeader => _rules.PlayerListHeader;

    public double CarryLimit => _rules.CarryLimit;

    public (int Quantity, int Max)? Pick =>
        _picker.Active && Find(_picker.Side, _picker.Id) is { } picked ? (_picker.Clamp(picked), picked.Count) : null;

    public int PickValue => _picker.Active && Find(_picker.Side, _picker.Id) is { } picked ? picked.Value : 0;

    public (int Percent, bool Steal)? PickpocketInfo
    {
        get
        {
            var (side, id) = ShownTarget();
            if (_rules.Mode != ContainerMode.Pickpocket || side is not { } shown || id is null || Find(shown, id) is not { } stack)
                return null;
            var chance = Chance(shown, id, _picker.Active ? _picker.Clamp(stack) : 1);
            return chance < 0 ? null : (chance, shown == ContainerSide.Container);
        }
    }

    public IReadOnlyList<ContainerRow> RowsOf(ContainerSide side) =>
        StacksOf(side)
            .Where(stack => !string.IsNullOrWhiteSpace(stack.Id) && stack.Count > 0)
            .Select(stack => new ContainerRow(side, stack.Id, stack.Name, stack.Count))
            .ToList();

    public double PlayerWeight => _rules.PlayerStacks.Sum(stack => double.IsFinite(stack.Weight) && stack.Weight > 0 ? stack.Weight * Math.Max(0, stack.Count) : 0);

    public bool IsOverEncumbered => _rules.CarryLimit >= 0 && PlayerWeight > _rules.CarryLimit;

    public override string Title => _rules.Title;

    public override string Header => ContainerText.Header(_rules.Mode, PlayerWeight, _rules.CarryLimit);

    public string Verb => ContainerText.Verb(_rules.Mode, _side == ContainerSide.Container);

    public string TakeAllLabel => ContainerText.TakeAllLabel(_rules.Mode);

    public override IReadOnlyList<MenuHint> Hints =>
        ContainerViewProjection.BuildHints(_picker.Active, Rows.RowCount, RowsOf(ContainerSide.Container).Count, Verb, TakeAllLabel);

    public override IReadOnlyList<MenuTextLine> DetailLines
    {
        get
        {
            var (side, id) = ShownTarget();
            var stack = side is { } s && id is not null ? Find(s, id) : null;
            return ContainerViewProjection.BuildDetail(_rules.Mode, _side, _rules.PlayerListHeader, side, stack, PickpocketInfo, _picker.Active, _picker.Clamp(stack), IsOverEncumbered);
        }
    }

    public IReadOnlyList<CardEntry> CardEntries
    {
        get
        {
            var (side, id) = ShownTarget();
            var stack = side is { } s && id is not null ? Find(s, id) : null;
            return ContainerViewProjection.BuildCardEntries(stack);
        }
    }

    public static string ModeWord(ContainerMode mode) => ContainerText.Mode(mode);

    public static string TextOf(ContainerRow row) =>
        row.Count > 1 ? row.Name + " x " + CountText.Short(row.Count) : row.Name;

    public static int StepOf(int max) => ContainerQuantityPicker.StepOf(max);

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        if (_busy) return true;
        if (_picker.Active) return HandlePicker(action);
        return ContainerActions.TryGetValue(action, out var run) ? run(this) : Rows.Handle(action);
    }

    public override void Tick(double deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (IsFinished || _busy || _rules.Revision == _revision) return;
        _revision = _rules.Revision;
        if (_picker.Active && Find(_picker.Side, _picker.Id) is null)
        {
            _picker.Close();
            Say(ChangedText);
        }
        Refresh(false);
        FocusOtherIfEmpty();
    }

    private (ContainerSide? Side, string? Id) ShownTarget() =>
        _picker.Active ? (_picker.Side, _picker.Id) : (Rows.Selected?.Side, Rows.Selected?.Id);

    private IReadOnlyList<ContainerStack> StacksOf(ContainerSide side) =>
        side == ContainerSide.Container ? _rules.ContainerStacks : _rules.PlayerStacks;

    private ContainerStack? Find(ContainerSide side, string id) =>
        StacksOf(side).FirstOrDefault(stack => stack.Id == id && stack.Count > 0);

    private void Refresh(bool reset)
    {
        var rows = RowsOf(_side);
        if (reset) Rows.ReplaceRows(rows);
        else Rows.SetRows(rows);
        Rows.Summary = _side == ContainerSide.Container ? _rules.Title : _rules.PlayerListHeader;
    }

    private void FocusOtherIfEmpty()
    {
        if (Rows.RowCount > 0) return;
        var other = _side == ContainerSide.Container ? ContainerSide.Player : ContainerSide.Container;
        if (!StacksOf(other).Any(stack => stack.Count > 0 && !string.IsNullOrWhiteSpace(stack.Id))) return;
        _side = other;
        Refresh(true);
    }

    private bool SwitchSide(ContainerSide side)
    {
        if (_side == side) return true;
        _side = side;
        Refresh(true);
        return true;
    }

    private void OnRowAccepted()
    {
        if (!IsFinished && !_picker.Active && !_busy) Transfer();
    }

    private void Blocked(string text) { Say(text); Sound("menu.blocked"); }

    private void Stale() { Refresh(false); FocusOtherIfEmpty(); Blocked(ChangedText); }

    private void Transfer()
    {
        if (Rows.Selected is not { } row) { Sound("menu.blocked"); return; }
        if (Find(row.Side, row.Id) is not { } stack) { Stale(); return; }
        if (stack.MoveWholeStack) AfterMove(Move(row.Side, stack.Id, stack.Count));
        else if (stack.Count <= WholeStackLimit) AfterMove(Move(row.Side, stack.Id, 1));
        else { _picker.Begin(row.Side, stack.Id, stack.Count); Sound("menu.forward"); Raise(); }
    }

    private void AfterMove(bool moved)
    {
        if (!moved || IsFinished) return;
        _revision = _rules.Revision;
        Refresh(false);
        FocusOtherIfEmpty();
        Sound("menu.confirm");
    }

    private bool Move(ContainerSide side, string id, int count)
    {
        var refusal = Refusal(side, id, count);
        if (refusal.Length > 0) { Blocked(refusal); return false; }
        var result = Call(side, id, count);
        if (result.Status == TransferStatus.Done) return true;
        if (result.Status == TransferStatus.Caught) Caught();
        else Blocked(result.Reason.Length > 0 ? result.Reason : FailedText);
        return false;
    }

    private void Caught() { Outcome = ContainerOutcome.Caught; Finish(false); }

    private string Refusal(ContainerSide side, string id, int count)
    {
        try { return _rules.Refusal(side, id, count) ?? string.Empty; }
        catch (Exception) { return UnavailableText; }
    }

    private ContainerTransferResult Call(ContainerSide side, string id, int count)
    {
        _busy = true;
        try { return _rules.Transfer(side, id, count) ?? new ContainerTransferResult(TransferStatus.Refused, UnavailableText); }
        catch (Exception) { return new ContainerTransferResult(TransferStatus.Refused, UnavailableText); }
        finally { _busy = false; }
    }

    private void TakeAll()
    {
        if (RowsOf(ContainerSide.Container).Count == 0) { Sound("menu.blocked"); return; }
        var first = string.Empty;
        var moved = false;
        foreach (var stack in _rules.ContainerStacks.Where(s => s.Count > 0 && !string.IsNullOrWhiteSpace(s.Id)).ToList())
        {
            var refusal = Refusal(ContainerSide.Container, stack.Id, stack.Count);
            if (IsFinished) return;
            if (refusal.Length > 0) { if (first.Length == 0) first = refusal; continue; }
            var result = Call(ContainerSide.Container, stack.Id, stack.Count);
            if (result.Status == TransferStatus.Caught) { Caught(); return; }
            if (IsFinished) return;
            if (result.Status == TransferStatus.Refused) { if (first.Length == 0) first = result.Reason.Length > 0 ? result.Reason : FailedText; continue; }
            moved = true;
        }
        _revision = _rules.Revision;
        Refresh(false);
        FocusOtherIfEmpty();
        if (first.Length > 0) Blocked(first);
        else if (moved) { Sound("menu.confirm"); TookAll?.Invoke(); }
    }

    private bool HandlePicker(MenuInputAction action)
    {
        if (Find(_picker.Side, _picker.Id) is not { } stack)
        {
            _picker.Close();
            Stale();
            return true;
        }
        var current = _picker.Clamp(stack);
        if (_picker.TryAdjust(action, stack.Count))
            Raise();
        else if (action == MenuInputAction.Accept)
        {
            _picker.Close();
            AfterMove(Move(_picker.Side, stack.Id, current));
            Raise();
        }
        else if (action == MenuInputAction.Back)
        {
            _picker.Close();
            Sound("menu.back");
            Raise();
        }
        return true;
    }

    private int Chance(ContainerSide side, string id, int count)
    {
        try { return Math.Clamp(_rules.Chance(side, id, count), 0, 100); }
        catch (Exception) { return -1; }
    }
}
