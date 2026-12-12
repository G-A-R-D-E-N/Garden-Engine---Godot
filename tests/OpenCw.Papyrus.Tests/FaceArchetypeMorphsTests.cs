using OpenCommonwealth.Services.Papyrus.Natives;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class FaceArchetypeMorphsTests
{
    [Theory]
    [InlineData("AnimFaceArchetypeHappy", "MouthSmileLeft", 0.55f)]
    [InlineData("AnimFaceArchetypeSad", "BrowDownRight", 0.35f)]
    [InlineData("AnimFaceArchetypeAngry", "BrowDownRight", 0.6f)]
    [InlineData("AnimFaceArchetypeNervous", "BrowUpLeft", 0.45f)]
    [InlineData("animfacearchetypesurprised", "EYEWIDE", 0.35f)]
    [InlineData("AnimFaceArchetypeHappy", "MouthFrown", 0f)]
    [InlineData("Neutral", "MouthSmileLeft", 0f)]
    public void ExpressionShapesTakeTheArchetypeWeightOrReset(string label, string shape, float expected) =>
        Assert.Equal(expected, FaceArchetypeMorphs.ShapeWeight(shape, FaceArchetypeMorphs.Weights(label)));

    [Fact]
    public void ShapesThatAreNotExpressionsAreLeftAlone() =>
        Assert.Null(FaceArchetypeMorphs.ShapeWeight("JawOpen", FaceArchetypeMorphs.Weights("AnimFaceArchetypeHappy")));
}
