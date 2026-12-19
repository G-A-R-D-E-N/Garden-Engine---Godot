using OpenCommonwealth.Services.Dialogue;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class FaceEmotionNameTests
{
    [Theory]
    [InlineData("Anger", FaceEmotion.Angry)]
    [InlineData("Angry", FaceEmotion.Angry)]
    [InlineData("AnimFaceArchetypeQuestion", FaceEmotion.Surprise)]
    [InlineData("Question", FaceEmotion.Surprise)]
    [InlineData("Neutral", FaceEmotion.Neutral)]
    public void SchemaAndArchetypeNamesParseToCanonicalEmotion(string name, FaceEmotion expected) =>
        Assert.Equal(expected, FaceEmotionBlend.Parse(name));
}
