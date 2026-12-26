using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests.Diagnostics;

public sealed class EngineHardcodedActorValuesTests
{
    [Theory]
    [InlineData("Aggression", "0002BC:Fallout4.esm")]
    [InlineData("confidence", "0002BD:Fallout4.esm")]
    [InlineData("ASSISTANCE", "0002C1:Fallout4.esm")]
    public void EditorIdAndFormKeyMapBothWays(string editorId, string key)
    {
        Assert.Equal(key, EngineHardcodedActorValues.KeyOf(editorId));
        Assert.Equal(char.ToUpperInvariant(editorId[0]) + editorId[1..].ToLowerInvariant(), EngineHardcodedActorValues.NameOf(key));
    }

    [Theory]
    [InlineData("2bc:fallout4.esm", "Aggression")]
    [InlineData("0002BD:FALLOUT4.ESM", "Confidence")]
    public void FormKeyMatchIgnoresCaseAndLeadingZeros(string key, string name) =>
        Assert.Equal(name, EngineHardcodedActorValues.NameOf(key));

    [Theory]
    [InlineData("Strength")]
    [InlineData("Health")]
    [InlineData("")]
    public void RecordBackedValuesHaveNoKey(string editorId) => Assert.Null(EngineHardcodedActorValues.KeyOf(editorId));

    [Theory]
    [InlineData("0002C2:Fallout4.esm")]
    [InlineData("0002BC:Mod.esm")]
    [InlineData("Aggression")]
    [InlineData(":Fallout4.esm")]
    [InlineData("0002BC:")]
    public void OtherFormKeysHaveNoName(string key) => Assert.Null(EngineHardcodedActorValues.NameOf(key));
}
