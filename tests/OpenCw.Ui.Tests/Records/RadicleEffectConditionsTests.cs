using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Records;

public sealed class RadicleEffectConditionsTests
{
    [Theory]
    [InlineData("ALCH")]
    [InlineData("ENCH")]
    [InlineData("INGR")]
    [InlineData("SPEL")]
    [InlineData("alch")]
    public void SupportsMagicEffects_accepts_magic_effect_record_signatures(string signature)
    {
        Assert.True(RadicleEffectConditions.SupportsMagicEffects(signature));
    }

    [Theory]
    [InlineData("ARMO")]
    [InlineData("WEAP")]
    [InlineData("MISC")]
    [InlineData("AMMO")]
    [InlineData("BOOK")]
    [InlineData("")]
    [InlineData(null)]
    public void SupportsMagicEffects_rejects_non_magic_effect_record_signatures(string? signature)
    {
        Assert.False(RadicleEffectConditions.SupportsMagicEffects(signature));
    }
}
