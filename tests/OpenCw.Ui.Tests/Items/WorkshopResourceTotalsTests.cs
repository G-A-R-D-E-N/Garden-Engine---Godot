using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests.Items;

public sealed class WorkshopResourceTotalsTests
{
    private const string Food = "000001:a.esm";
    private const string Water = "000002:a.esm";

    private static ResourceObject Item(bool produces, double damage, params (string Value, double Amount)[] amounts)
    {
        var values = new Dictionary<string, double>();
        foreach (var (value, amount) in amounts) values[value] = amount;
        return new ResourceObject(values, _ => damage, produces);
    }

    [Fact]
    public void InstalledCountsEveryObjectAndLostCountsWhatDoesNotWork()
    {
        var totals = ResourceTotals.Of([
            Item(true, 0, (Food, 1)),
            Item(false, 0, (Food, 1), (Water, 10)),
            Item(true, 3, (Water, 10)),
        ]);

        Assert.Equal(2, totals.Installed[Food]);
        Assert.Equal(1, totals.Lost[Food]);
        Assert.Equal(20, totals.Installed[Water]);
        Assert.Equal(13, totals.Lost[Water]);
    }

    [Theory]
    [InlineData(0, false, 0, true)]
    [InlineData(1, false, 0, false)]
    [InlineData(1, false, 1, true)]
    [InlineData(1, true, 0, true)]
    [InlineData(2, false, 0, true)]
    [InlineData(2, false, 1, false)]
    [InlineData(2, true, 0, false)]
    public void ListedFiltersByDamage(int option, bool broken, double damage, bool listed) =>
        Assert.Equal(listed, ResourceTotals.Listed(option, broken, [Food], _ => damage));

    [Fact]
    public void DamageNeverTakesMoreThanTheObjectGivesAndZeroRowsAreSkipped()
    {
        var totals = ResourceTotals.Of([Item(true, 99, (Food, 2), (Water, 0))]);

        Assert.Equal(2, totals.Lost[Food]);
        Assert.False(totals.Installed.ContainsKey(Water));
    }
}
