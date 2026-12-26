using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class IntelligenceXpTests
{
    [Fact]
    public void Intelligence_scales_xp_from_the_two_record_settings()
    {
        var reader = new FakeRecordReader();
        Assert.Equal(100, IntelligenceXp.Apply(reader, 5, 100));

        reader.Add("000001:a.esm", "GMST", IntelligenceXp.BaseSetting).Scalars[GmstSettings.FloatPath] = "2";
        Assert.Equal(100, IntelligenceXp.Apply(reader, 5, 100));

        reader.Add("000002:a.esm", "GMST", IntelligenceXp.PerPointSetting).Scalars[GmstSettings.FloatPath] = "0.5";
        Assert.Equal(450, IntelligenceXp.Apply(reader, 5, 100));
        Assert.Equal(13.5, IntelligenceXp.Apply(reader, 5, 3));

        reader.Records["000001:a.esm"].Scalars[GmstSettings.FloatPath] = "0";
        reader.Records["000002:a.esm"].Scalars[GmstSettings.FloatPath] = "0";
        Assert.Equal(0, IntelligenceXp.Apply(reader, 5, 100));
        Assert.ThrowsAny<System.Exception>(() => IntelligenceXp.Apply(null!, 5, 100));
    }
}
