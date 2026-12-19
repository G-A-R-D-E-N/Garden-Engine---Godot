using System.Collections.Generic;
using OpenCommonwealth.Services.Audio;
using Xunit;

public sealed class SoundShotSourceTests
{
    private sealed class FixedPickHost(int pick) : ISoundVariationHost
    {
        public int PickIndex(int count) => pick;
        public double NextVariationUnit() => 0.5;
        public double FrequencyFactor(int shift) => 1.0;
    }

    [Fact]
    public void PlannedShotNamesTheChildItPlayed()
    {
        var root = new SoundShotFacts("ROOT", [], Children: [new SoundShotFacts("A", ["a.wav"]), new SoundShotFacts("B", ["b.wav"])]);
        var shot = new SoundVariationPool().Plan(root, new FixedPickHost(1));
        Assert.Equal("B", shot?.SourceKey);
    }

    [Fact]
    public void FilesThatFailedToLoadAreNotPickedAgain()
    {
        var root = new SoundShotFacts("ROOT", [], Children: [new SoundShotFacts("A", ["gone.wav"]), new SoundShotFacts("B", ["gone.wav", "b.wav"])]);
        var left = root.Without(new HashSet<string> { "gone.wav" });
        Assert.Equal("b.wav", new SoundVariationPool().Plan(left!, new FixedPickHost(0))?.File);
        Assert.Null(root.Without(new HashSet<string> { "gone.wav", "b.wav" }));
    }
}
