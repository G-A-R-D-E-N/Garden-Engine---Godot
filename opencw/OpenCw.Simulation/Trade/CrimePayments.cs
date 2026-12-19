namespace OpenCommonwealth.Services.Ui.Trade;

public interface ICapsPurse
{
    int Caps { get; }

    bool Take(int amount);
}

public static class CrimePayments
{
    public static bool CanPay(CrimeLedger ledger, string faction, ICapsPurse purse)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(purse);
        return ledger.Bounty(faction) <= purse.Caps;
    }

    public static BountySettlement Pay(CrimeLedger ledger, string faction, ICapsPurse purse)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(purse);
        var due = ledger.Bounty(faction);
        if (due <= 0) return new(BountyOutcome.NoBounty, 0, 0);
        if (purse.Caps < due || !purse.Take(due)) return new(BountyOutcome.Insufficient, 0, due);
        return ledger.PayBounty(faction, due);
    }
}
