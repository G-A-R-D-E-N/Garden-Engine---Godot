using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class BuiltObjectLedgerChangeTests
{
    [Fact]
    public void EveryLedgerEditIsPublishedWithItsToken()
    {
        var ledger = new BuiltObjectLedger();
        var seen = new List<(BuiltChange, string)>();
        ledger.Changed += (change, token) => seen.Add((change, token));

        var built = ledger.Add("cell", "recipe", "base", 1, 2, 3, 0);
        ledger.Grab(built.Token);
        ledger.Grab("Built:999999");
        ledger.TryMove(built.Token, 4, 5, 6, 0);
        ledger.TryMove("Built:999999", 0, 0, 0, 0);
        ledger.Remove(built.Token);
        ledger.Remove(built.Token);
        ledger.Clear();
        ledger.Apply(new Dictionary<string, byte[]>());

        Assert.Equal(new[]
        {
            (BuiltChange.Placed, built.Token), (BuiltChange.Grabbed, built.Token), (BuiltChange.Moved, built.Token), (BuiltChange.Destroyed, built.Token),
            (BuiltChange.Reset, ""), (BuiltChange.Reset, ""),
        }, seen);
    }
}
