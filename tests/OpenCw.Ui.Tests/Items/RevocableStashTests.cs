using System.Linq;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class RevocableStashTests
{
    private static PlayerItems Holding(int count)
    {
        var items = new PlayerItems();
        items.Add("steel", count);
        return items;
    }

    [Fact]
    public void AStoreThatIsNoLongerSharedCannotBeSpentFromAnOpenPool()
    {
        var kept = Holding(5);
        var cut = Holding(5);
        PlayerItems[] shared = [cut, kept];
        var pool = new ComponentPool(new FakeRecordReader(), new PlayerItems(), new RevocableStash(shared, () => shared));
        shared = [kept];

        Assert.False(pool.Consume([new WorkshopMaterial("steel", "Steel", 8)]));
        Assert.True(pool.Consume([new WorkshopMaterial("steel", "Steel", 5)]));
        Assert.Equal(5, cut.Entries.Sum(entry => entry.Count));
        Assert.Equal(0, kept.Entries.Sum(entry => entry.Count));
    }
}
