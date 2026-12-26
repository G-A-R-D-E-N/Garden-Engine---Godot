namespace OpenCommonwealth.Services.Ui.Trade
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;

public interface IBarterLedger
{
    string VendorName { get; }

    int Revision { get; }

    int PlayerCaps { get; }

    int VendorCaps { get; }

    IReadOnlyList<InventoryStack> PlayerStacks { get; }

    IReadOnlyList<InventoryStack> VendorStacks { get; }

    IReadOnlyList<ItemEntry> PlayerEntries => ToEntries(PlayerStacks);

    IReadOnlyList<ItemEntry> VendorEntries => ToEntries(VendorStacks);

    private static ItemEntry[] ToEntries(IReadOnlyList<InventoryStack> stacks)
    {
        var result = new ItemEntry[stacks.Count];
        for (var i = 0; i < stacks.Count; i++)
            result[i] = new ItemEntry(stacks[i].Id, ItemState.Plain, stacks[i].Count);
        return result;
    }

    bool CanInvest { get; }

    int InvestAmount { get; }

    double CarryLimit => double.PositiveInfinity;

    double PriceFactor(BarterSide side);

    string Refusal(BarterSide side, string itemId);

    ActionResult Commit(IReadOnlyList<BarterLine> basket, int playerNet);

    ActionResult Invest();
}
}
