using System.Collections.Generic;
using OpenCommonwealth.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

[Collection(nameof(SurvivalGateTests))]
public sealed class SaveRouteTests
{
    [Fact]
    public void ABedSaveIsDroppedWhenAnotherSessionTookTheSaveRoute()
    {
        var saved = new List<string>();
        object first = new(), second = new();
        SaveRoute.Current.Register(first, slot => { saved.Add("first:" + slot); return true; }, _ => true, () => { });
        var kept = SaveRoute.Current.DeferredBedSave("bed");
        Assert.True(kept());

        SaveRoute.Current.Register(second, slot => { saved.Add("second:" + slot); return true; }, _ => true, () => { });
        Assert.False(kept());
        SaveRoute.Current.Unregister(second);

        Assert.Equal(new[] { "first:bed" }, saved);
    }
}
