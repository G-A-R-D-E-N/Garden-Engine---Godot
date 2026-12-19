using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using Xunit;

public sealed class ScriptMusicTests
{
    private static ScriptMusicType Type(string key, int priority) => new(key, priority, false, ["track.wav"]);

    [Fact]
    public void LowestPriorityNumberPlaysAndTheNewestWinsATie()
    {
        var music = new ScriptMusic();
        Assert.Null(music.Top);
        music.Add(Type("announcement", 40));
        music.Add(Type("run", 40));
        Assert.Equal("run", music.Top?.Key);
        music.Add(Type("nuke", 25));
        music.Add(Type("late", 30));
        Assert.Equal("nuke", music.Top?.Key);
        music.Remove("NUKE");
        Assert.Equal("late", music.Top?.Key);
        music.Clear();
        Assert.Null(music.Top);
    }

    [Fact]
    public void AddingAnActiveTypeAgainDoesNotRestartIt()
    {
        var music = new ScriptMusic();
        var first = Type("run", 40);
        music.Add(first);
        music.Add(Type("run", 40));
        Assert.Same(first, music.Top);
        music.Remove("run");
        Assert.Null(music.Top);
    }

    [Fact]
    public void ACutOffPlayOnceCueNeverComesBack()
    {
        var music = new ScriptMusic();
        music.Add(new ScriptMusicType("announcement", 40, true, ["a.wav"]));
        music.Add(Type("run", 40));
        music.Add(new ScriptMusicType("nukeA", 30, true, ["b.wav"]));
        music.Remove("run");
        music.Add(new ScriptMusicType("nukeB", 25, true, ["c.wav"]));
        Assert.Equal("nukeB", music.Top?.Key);
        music.Remove("nukeB");
        Assert.Null(music.Top);
    }

    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(false, 2, 0)]
    public void AFinishedTrackEndsOnlyAPlayOnceType(bool once, int plays, int endings)
    {
        var played = 0;
        var ended = 0;
        Action? finish = null;
        var lifecycle = new MusicLifecycle<object>(1, _ => { played++; return new object(); },
            (_, handler) => finish = handler, (_, _) => finish = null, _ => { }, () => ended++) { PlaysOnce = once };
        lifecycle.Start(0);
        finish!();
        Assert.Equal(plays, played);
        Assert.Equal(endings, ended);
    }

    [Fact]
    public void ScriptMusicCallsReachTheMusicPlayer()
    {
        var calls = new List<(string, bool)>();
        var sink = new LiveAudioVisualSink(null!, () => null, null!, null!, null!, null!,
            (key, active) => { calls.Add((key, active)); return true; });
        Assert.True(sink.SetMusicTypeActive("000400:Fallout4.esm", true));
        Assert.True(sink.SetMusicTypeActive("000400:Fallout4.esm", false));
        Assert.Equal([("000400:Fallout4.esm", true), ("000400:Fallout4.esm", false)], calls);
    }
}
