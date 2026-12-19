using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Terminals;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class MusicPlaylistTests
{
    private sealed class SelectionHost(Func<int, int> pick) : IAudioSelectionHost
    {
        public int PickIndex(int count) => pick(count);
    }

    [Fact]
    public void NoFilesGivesNoTrack() => Assert.Null(MusicPlaylist.Next([], "a.xwm", new SelectionHost(_ => 0)));

    [Fact]
    public void ASingleFileIsPlayedAgain() => Assert.Equal("a.xwm", MusicPlaylist.Next(["a.xwm"], "a.xwm", new SelectionHost(_ => 0)));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheFollowUpIsNeverTheTrackThatJustEnded(int roll)
    {
        string[] files = ["a.xwm", "b.xwm", "c.xwm"];
        var next = MusicPlaylist.Next(files, "B.XWM", new SelectionHost(count => Math.Min(roll, count - 1)));
        Assert.NotNull(next);
        Assert.NotEqual("b.xwm", next);
    }

    [Fact]
    public void TheFirstTrackMayBeAnyFile()
    {
        string[] files = ["a.xwm", "b.xwm"];
        Assert.Equal("a.xwm", MusicPlaylist.Next(files, null, new SelectionHost(_ => 0)));
        Assert.Equal("b.xwm", MusicPlaylist.Next(files, null, new SelectionHost(count => count - 1)));
    }

    [Fact]
    public void TheRollIsOnlyAskedForTheRemainingCount()
    {
        int asked = 0;
        MusicPlaylist.Next(["a.xwm", "b.xwm", "c.xwm"], "a.xwm", new SelectionHost(count => { asked = count; return 0; }));
        Assert.Equal(2, asked);
    }

    private sealed class VariationHost(Func<int, int> pick, Func<string, bool>? allows = null) : ISoundVariationHost
    {
        public int PickIndex(int count) => pick(count);
        public double NextVariationUnit() => 0.5;
        public double FrequencyFactor(int shift) => 1.0;
        public bool Allows(string gate) => allows is null || allows(gate);
    }

    [Fact]
    public void HotAudioQueriesDoNotAllocateOnHeap()
    {
        string[] files = ["a.xwm", "b.xwm", "c.xwm"];
        var host = new SelectionHost(_ => 1);
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("Master", null, 0.8));
        mix.Define(new SoundCategoryFacts("SFX", "Master", 0.5));
        mix.SetVolume("SFX", 0.5);
        mix.SetFrequency("Master", 1.25);

        var cyclic = new SoundCategoryMix();
        cyclic.Define(new SoundCategoryFacts("A", "B", 0.5));
        cyclic.Define(new SoundCategoryFacts("B", "A", 0.5));
        Assert.Equal(["A", "B"], cyclic.Chain("A"));
        Assert.Equal(0.25, cyclic.Volume("A"), 6);

        var radio = new RadioBroadcaster();
        radio.Register(new RadioStationFacts("BStation", "Q2", 98.02));
        radio.Register(new RadioStationFacts("AStation", "Q1", 97.98));

        var childA = new SoundShotFacts("childA", ["a.wav"], Gate: "deny");
        var childB = new SoundShotFacts("childB", ["b.wav"], Gate: "allow");
        var parent = new SoundShotFacts("parent", [], Children: [childA, childB]);
        var pool = new SoundVariationPool();
        int gateChecks = 0;
        var varHost = new VariationHost(_ => 0, g => { gateChecks++; return g == "allow"; });
        var shot = pool.Plan(parent, varHost, mix);
        Assert.NotNull(shot);
        Assert.Equal("b.wav", shot!.Value.File);
        Assert.Equal(3, gateChecks);

        _ = MusicPlaylist.Next(files, "a.xwm", host);
        _ = mix.Volume("SFX");
        _ = mix.Frequency("SFX");
        _ = radio.StationOf("AStation");

        bool mismatched = false;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++)
        {
            string? next = MusicPlaylist.Next(files, "a.xwm", host);
            double volume = mix.Volume("SFX");
            double frequency = mix.Frequency("SFX");
            bool stationFound = radio.StationOf("AStation") is not null;
            mismatched |= !string.Equals(next, "c.xwm", StringComparison.Ordinal);
            mismatched |= Math.Abs(volume - 0.2) > 1e-6;
            mismatched |= Math.Abs(frequency - 1.25) > 1e-6;
            mismatched |= !stationFound;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.False(mismatched);
        Assert.Equal(0L, allocated);

        Assert.True(radio.TuneFrequency(98.0));
        Assert.Equal("AStation", radio.Tuned);
    }

    private const string Stale = "STALE WORLD: 1 of 3 compiled scenes were built against another plugin set";

    [Fact]
    public void NoLimitedLineAndNoNoticeShowsNothing() => Assert.Null(PlayBannerText.Compose(null, null));

    [Fact]
    public void ANoticeAloneIsShownUnchanged() => Assert.Equal(Stale, PlayBannerText.Compose(null, Stale));

    [Fact]
    public void ThePapyrusLimitedLineAloneIsShown() =>
        Assert.Equal(PlayBannerText.PapyrusLimited(), PlayBannerText.Compose(PlayBannerText.PapyrusLimited(), null));

    [Fact]
    public void ADataVerdictNoticeDoesNotOverwriteThePapyrusLimitedLine()
    {
        var text = PlayBannerText.Compose(PlayBannerText.PapyrusLimited(), Stale);
        Assert.StartsWith(PlayBannerText.PapyrusLimited(), text);
        Assert.EndsWith(Stale, text);
    }
}

public class MusicTracksTests
{
    [Fact]
    public void UnplayableTracksAreSkippedAndEachTrackIsTriedAtMostOnce()
    {
        var tried = new List<int>();
        int result = MusicTracks.PlayFirstAvailable(3, 2, i => { tried.Add(i); return i == 1; });
        Assert.Equal(1, result);
        Assert.Equal(new[] { 2, 0, 1 }, tried);
        tried.Clear();
        Assert.Equal(-1, MusicTracks.PlayFirstAvailable(3, 1, i => { tried.Add(i); return false; }));
        Assert.Equal(new[] { 1, 2, 0 }, tried);
        Assert.Equal(-1, MusicTracks.PlayFirstAvailable(0, 0, _ => throw new Exception()));
        tried.Clear();
        Assert.Equal(0, MusicTracks.PlayFirstAvailable(3, -1, i => { tried.Add(i); return i == 0; }));
        Assert.Equal(new[] { 2, 0 }, tried);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(4, 2)]
    public void AdvancePicksADifferentIndexWhenMoreThanOneTrackExists(int count, int current)
    {
        for (int i = 0; i < 32; i++)
        {
            int next = MusicTracks.Advance(count, current);
            Assert.InRange(next, 0, Math.Max(0, count - 1));
            if (count > 1) Assert.NotEqual(current, next);
            else Assert.Equal(0, next);
        }
    }
}
}
