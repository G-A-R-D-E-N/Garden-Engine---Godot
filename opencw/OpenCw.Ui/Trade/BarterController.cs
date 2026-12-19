using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed class BarterController : ListDetailController<BarterRow>
{
    public const string TradedText = "Traded.";
    public const string ChangedText = "Inventory changed.";
    public const string CheckAgainText = "Check the basket again.";
    public const string NothingStagedText = "Nothing staged.";
    public const string NothingLeftText = "Nothing left to stage.";
    public const string NotAvailableText = BarterViewProjection.NotAvailableText;
    public const string FailedText = "That didn't work.";
    public const string NoPrice = BarterViewProjection.NoPrice;
    public const string BuyWord = BarterViewProjection.BuyWord;
    public const string SellWord = BarterViewProjection.SellWord;
    public const string AcceptWord = BarterViewProjection.AcceptWord;
    public const string CancelWord = BarterViewProjection.CancelWord;
    public const string ResetWord = BarterViewProjection.ResetWord;
    public const string InvestWord = BarterViewProjection.InvestWord;
    public const string ExitWord = BarterViewProjection.ExitWord;
    public const string VendorCapsTooLowWord = "$VendorCapsTooLow";
    public const string ConfirmTradeWord = "$ConfirmTrade";
    public const string CancelTradeInProgressWord = "$CancelTradeInProgress";
    public const string InvestConfirmSetting = "sInvestConfirm";

    private readonly IBarterRules _rules;
    private readonly BarterBasket _basket = new();
    private BarterSide _side = BarterSide.Player;
    private BarterConfirming _confirming;
    private BarterQuote? _quote;
    private int _revision;
    private bool _needsAck;
    private bool _committing;

    public BarterController(IBarterRules rules)
        : base(new PlainListModel<BarterRow>(row => row.Id, BarterViewProjection.TextOf))
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = rules;
        _revision = rules.Revision;
        Rebuild(null);
        Rows.Accepted += _ => OnRowAccepted();
    }

    public event Action<string>? BoxRequested;

    public BarterSide Side => _side;

    public bool IsConfirming => _confirming != BarterConfirming.None;

    public BarterQuote? Quote => _quote;

    public IReadOnlyList<BarterLine> Basket => _basket.Lines();

    public override string Title => _rules.VendorName;

    public override string Header =>
        "Your caps " + _rules.PlayerCaps.ToString(CultureInfo.InvariantCulture)
        + " | Vendor caps " + _rules.VendorCaps.ToString(CultureInfo.InvariantCulture);

    public override IReadOnlyList<MenuHint> Hints => BarterViewProjection.BuildHints(IsConfirming, _side);

    public override IReadOnlyList<MenuTextLine> DetailLines =>
        BarterViewProjection.BuildDetailLines(_rules, _confirming, ListHeader, Rows.Selected, _basket, _quote);

    public IReadOnlyList<CardEntry> CardEntries => BarterViewProjection.BuildCardEntries(IsConfirming, Rows.Selected);

    public static string PriceText(int price) => BarterViewProjection.PriceText(price);

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        if (_committing) return true;
        if (IsConfirming) return HandleConfirm(action);
        var fresh = _needsAck;
        _needsAck = false;
        switch (action)
        {
            case MenuInputAction.Left:
            case MenuInputAction.PageUp:
                return SwitchSide(BarterSide.Player);
            case MenuInputAction.Right:
            case MenuInputAction.PageDown:
                return SwitchSide(BarterSide.Vendor);
            case MenuInputAction.Accept:
                Stage();
                return true;
            case MenuInputAction.TabPrev:
                Unstage();
                return true;
            case MenuInputAction.Favourite:
                Commit(fresh);
                return true;
            case MenuInputAction.Compare:
                Reset();
                return true;
            case MenuInputAction.TabNext:
                AskInvest();
                return true;
            case MenuInputAction.Back:
                if (_basket.IsEmpty) Finish(false);
                else Ask(BarterConfirming.Discard);
                return true;
            default:
                return Rows.Handle(action);
        }
    }

    public override void Tick(double deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (IsFinished || _committing || _rules.Revision == _revision) return;
        _revision = _rules.Revision;
        var pruned = _basket.Prune(_rules);
        Rebuild(Rows.Selected?.Id);
        if (!pruned) return;
        _needsAck = true;
        Say(ChangedText);
    }

    public void BoxNotShown()
    {
        if (_confirming is not (BarterConfirming.Trade or BarterConfirming.Invest)) return;
        _confirming = BarterConfirming.None;
        Raise();
    }

    private string ListHeader => _side == BarterSide.Player ? _rules.PlayerListHeader : _rules.VendorListHeader;

    private void Rebuild(string? selectKey)
    {
        Rows.ShowRows(BarterViewProjection.BuildRows(_rules, _side, _basket), selectKey);
        Rows.Summary = ListHeader;
        _quote = _basket.IsEmpty ? null : _rules.Quote(_basket.Lines());
    }

    private bool SwitchSide(BarterSide side)
    {
        if (_side == side) return true;
        _side = side;
        Rebuild(null);
        return true;
    }

    private void OnRowAccepted()
    {
        if (!IsFinished && !IsConfirming && !_committing) Stage();
    }

    private void Blocked(string text)
    {
        Say(text);
        Sound("menu.blocked");
    }

    private void Stage()
    {
        if (Rows.Selected is not { } row) return;
        var refusal = _rules.Refusal(row.Side, row.Id);
        if (refusal.Length > 0) { Blocked(refusal); return; }
        if (row.Available <= 0) { Blocked(NothingLeftText); return; }
        _basket.AddOne(row.Side, row.Id, row.Staged);
        Sound("menu.forward");
        Rebuild(row.Id);
    }

    private void Unstage()
    {
        if (Rows.Selected is not { } row) return;
        if (row.Staged <= 0) { Blocked(NothingStagedText); return; }
        _basket.RemoveOne(row.Side, row.Id, row.Staged);
        Sound("menu.back");
        Rebuild(row.Id);
    }

    private void Reset()
    {
        if (_basket.IsEmpty) { Blocked(NothingStagedText); return; }
        _basket.Clear();
        Sound("menu.back");
        Rebuild(Rows.Selected?.Id);
    }

    private void Commit(bool fresh)
    {
        if (_basket.IsEmpty) { Blocked(NothingStagedText); return; }
        if (fresh) { Blocked(CheckAgainText); return; }
        if (Resync()) return;
        if (Requote()) Ask(BarterConfirming.Trade);
    }

    private bool Resync()
    {
        if (_rules.Revision == _revision) return false;
        _revision = _rules.Revision;
        _basket.Prune(_rules);
        Rebuild(Rows.Selected?.Id);
        _needsAck = true;
        Blocked(ChangedText);
        return true;
    }

    private bool Requote()
    {
        var quote = _rules.Quote(_basket.Lines());
        _quote = quote;
        if (quote.CanCommit) return true;
        Blocked(quote.Refusal.Length > 0 ? quote.Refusal : NotAvailableText);
        if (quote.PlayerNet > 0 && _rules.VendorCaps < quote.PlayerNet)
            BoxRequested?.Invoke(VendorCapsTooLowWord);
        return false;
    }

    private void Trade()
    {
        if (_basket.IsEmpty) { Blocked(NothingStagedText); return; }
        if (Resync() || !Requote()) return;
        _committing = true;
        ActionResult result;
        try { result = _rules.Commit(_basket.Lines()); }
        finally { _committing = false; }
        if (IsFinished) return;
        if (!result.Ok) { Blocked(result.Reason.Length > 0 ? result.Reason : FailedText); return; }
        _basket.Clear();
        _revision = _rules.Revision;
        Rebuild(Rows.Selected?.Id);
        Say(TradedText);
        Sound("trade.commit");
    }

    private void AskInvest()
    {
        if (!_rules.CanInvest || !_basket.IsEmpty) { Blocked(NotAvailableText); return; }
        Ask(BarterConfirming.Invest);
    }

    private void Ask(BarterConfirming kind)
    {
        _confirming = kind;
        BoxRequested?.Invoke(kind switch
        {
            BarterConfirming.Discard => CancelTradeInProgressWord,
            BarterConfirming.Trade => ConfirmTradeWord,
            _ => InvestConfirmSetting,
        });
        Raise();
    }

    private bool HandleConfirm(MenuInputAction action)
    {
        if (action == MenuInputAction.Back)
        {
            _needsAck = false;
            _confirming = BarterConfirming.None;
            Raise();
        }
        else if (action == MenuInputAction.Accept)
        {
            var fresh = _needsAck;
            _needsAck = false;
            var kind = _confirming;
            _confirming = BarterConfirming.None;
            if (kind == BarterConfirming.Discard)
            {
                _basket.Clear();
                Finish(false);
                return true;
            }
            if (kind == BarterConfirming.Trade)
            {
                Raise();
                if (!fresh) Trade();
                return true;
            }
            _committing = true;
            ActionResult result;
            try { result = _rules.Invest(); }
            finally { _committing = false; }
            if (IsFinished) return true;
            _revision = _rules.Revision;
            Rebuild(Rows.Selected?.Id);
            if (result.Ok) Say(result.Reason.Length > 0 ? result.Reason : "Invested.");
            else Blocked(result.Reason.Length > 0 ? result.Reason : FailedText);
        }
        return true;
    }
}
