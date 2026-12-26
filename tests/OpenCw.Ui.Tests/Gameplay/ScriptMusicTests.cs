using OpenCommonwealth.Core;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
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
    public void AFinishedStingerDoesNotRemoveScriptMusicAddedUnderTheSameKey()
    {
        var music = new ScriptMusic();
        var stinger = Type("reward", 10) with { Stinger = true };
        music.Add(stinger);
        Assert.True(music.Admit(false, key => key == "reward", out var replaced));
        music.Remove(replaced!);
        var scripted = Type("reward", 10);
        music.Add(scripted);
        music.Remove(stinger);
        Assert.Same(scripted, music.Top);
        music.Remove(scripted);
        Assert.Null(music.Top);
    }

    [Fact]
    public void AHeldStingerIsNotSaveContent()
    {
        var music = new ScriptMusic();
        music.Add(Type("reward", 10) with { Stinger = true });
        Assert.Empty(music.SavedKeys());
        music.Add(Type("run", 40));
        Assert.Equal(new[] { "run" }, music.SavedKeys());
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

    [Fact]
    public void AStingerNeverStandsInForAScriptRequestOfTheSameMusic()
    {
        var music = new ScriptMusic();
        music.Add(Type("cue", 40) with { PlaysOnce = true, Stinger = true });
        Assert.True(music.Admit(true, key => key == "cue", out var replaced));
        Assert.Null(replaced);
        Assert.True(music.Admit(false, key => key == "cue", out replaced));
        Assert.Same(music.TopStinger, replaced);
        Assert.NotNull(music.TopStinger);
        music.Remove(replaced!);
        Assert.Null(music.TopStinger);
        music.Add(Type("cue", 40));
        Assert.False(music.Admit(true, key => key == "cue", out replaced));
        Assert.True(music.Admit(true, key => key == "other", out replaced));
        Assert.False(music.Top?.Stinger);
    }

    [Fact]
    public void AStingerDoesNotCutAnUnfinishedPlayOnceRequest()
    {
        var music = new ScriptMusic();
        music.Add(new ScriptMusicType("announcement", 40, true, ["a.wav"]));
        Assert.False(music.Admit(true, key => key == "discovery", out _));
        Assert.Equal("announcement", music.Top?.Key);
        music.Remove("announcement");
        Assert.True(music.Admit(true, key => key == "discovery", out _));
    }

    [Theory]
    [InlineData(40, 30)]
    [InlineData(30, 40)]
    public void AStingerAndScriptMusicNeverPruneEachOther(int stinger, int script)
    {
        var music = new ScriptMusic();
        Assert.True(music.Add(Type("discovery", stinger) with { PlaysOnce = true, Stinger = true }));
        music.Add(Type("cue", script) with { PlaysOnce = true });
        Assert.Equal("discovery", music.TopStinger?.Key);
        Assert.Equal("cue", music.Top?.Key);
    }

    [Fact]
    public void AStingerWeakerThanTheOnePlayingIsNotKept()
    {
        var music = new ScriptMusic();
        var first = Type("level", 30) with { PlaysOnce = true, Stinger = true };
        music.Add(first);
        Assert.False(music.Add(Type("discovery", 40) with { PlaysOnce = true, Stinger = true }));
        Assert.Same(first, music.TopStinger);
    }

    [Fact]
    public void OnlyAScriptRequestTakesTheBackgroundMusicAway()
    {
        var music = new ScriptMusic();
        Assert.True(music.OnlyStingers);
        music.Add(Type("discovery", 40) with { PlaysOnce = true, Stinger = true });
        Assert.True(music.OnlyStingers);
        music.Add(Type("run", 40));
        Assert.False(music.OnlyStingers);
        music.Remove("run");
        Assert.True(music.OnlyStingers);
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

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void OnlyACueWithNoLoadableTrackReportsItself(bool loads, int reports)
    {
        var reported = 0;
        Action? finish = null;
        var lifecycle = new MusicLifecycle<object>(3, _ => loads ? new object() : null,
            (_, handler) => finish = handler, (_, _) => finish = null, _ => { }) { PlaysOnce = true, Unplayable = () => reported++ };
        lifecycle.Start(0);
        finish?.Invoke();
        Assert.Equal(reports, reported);
    }

    [Fact]
    public void AFightStillRunningAfterAResetStartsItsCombatMusicAgain()
    {
        var rules = new CombatMusicRules(2f, 4f, 3f);
        Assert.Equal(CombatMusicEvents.CombatStarted, rules.Step(1f, threatened: true));
        Assert.Equal(CombatMusicEvents.None, rules.Step(1f, threatened: true));

        rules.Reset();

        Assert.False(rules.Fighting);
        Assert.Equal((1f, 0f), (rules.ExploreGain, rules.CombatGain));
        Assert.Equal(CombatMusicEvents.CombatStarted, rules.Step(1f, threatened: true));
    }

    [Fact]
    public void ScriptEffectShaderReplacesItselfAndStops()
    {
        var calls = new List<string>();
        var sink = new LiveAudioVisualSink(null!, () => null, null!, null!, null!, null!,
            applyShader: (target, plan) => { calls.Add($"apply {target} {plan.DurationSeconds}"); return true; },
            removeShader: (target, shader) => calls.Add($"remove {target}"),
            planShader: (shader, duration) => new EffectShaderPlan(shader, EffectShaderParameters.Identity, double.PositiveInfinity, 0, 0, false));
        var av = new AudioVisualService(sink);
        var shader = new EngineFormKey("Fallout4.esm", 0x400);
        var target = new EngineRefHandle("000014:Fallout4.esm");
        CoreServiceNativeAdapters.PlayEffectShader(av, shader, target);
        CoreServiceNativeAdapters.PlayEffectShader(av, shader, target, float.NaN);
        CoreServiceNativeAdapters.StopEffectShader(av, shader, target);
        Assert.Equal(["remove 000014:Fallout4.esm", $"apply 000014:Fallout4.esm {double.PositiveInfinity}", "remove 000014:Fallout4.esm"], calls);
    }

    [Fact]
    public void ARefusedShaderDispatchIsNotAcknowledged()
    {
        var sink = new LiveAudioVisualSink(null!, () => null, null!, null!, null!, null!,
            applyShader: (_, _) => false);
        var plan = new EffectShaderPlan("000400:Fallout4.esm", EffectShaderParameters.Identity, double.PositiveInfinity, 0, 0, false);

        Assert.False(sink.ApplyEffectShader("000014:Fallout4.esm", plan));
    }

    [Fact]
    public void ASavedEffectShaderComesBackOnceItsTargetHas3D()
    {
        var calls = new List<string>();
        var sink = new LiveAudioVisualSink(null!, () => null, null!, null!, null!, null!,
            applyShader: (target, plan) => { calls.Add($"apply {target} {plan.DurationSeconds}"); return true; },
            removeShader: (target, shader) => calls.Add($"remove {target}"),
            planShader: (shader, duration) => new EffectShaderPlan(shader, EffectShaderParameters.Identity, duration, 0, 0, true));
        var av = new AudioVisualService(sink);
        av.ApplyEffectShader("target", av.PlanEffectShader("shader", 10)!);
        av.AdvanceVisualEffects(4);
        var saved = av.SaveEffectShaders(_ => true);
        Assert.Equal([new SavedShaderEffect("target", "shader", 6)], saved);

        var loaded = false;
        calls.Clear();
        av.LoadEffectShaders(saved, _ => loaded);
        av.AdvanceVisualEffects(1);
        Assert.Equal(["remove target"], calls);
        loaded = true;
        av.AdvanceVisualEffects(1);
        Assert.Equal(["remove target", "apply target 6"], calls);
    }

    [Fact]
    public void ARefusedSavedEffectShaderStaysQueuedUntilItApplies()
    {
        var accepts = false;
        var av = new AudioVisualService(ShaderSink((_, _) => accepts));
        var row = new SavedShaderEffect("target", "shader", 6);

        av.LoadEffectShaders([row], _ => true);
        av.AdvanceVisualEffects(1);
        Assert.Equal([row], av.SaveEffectShaders(_ => true));
        accepts = true;
        av.AdvanceVisualEffects(1);

        Assert.Equal([row with { Seconds = 5 }], av.SaveEffectShaders(_ => true));
    }

    [Fact]
    public void ARolledBackLoadBringsBackAShaderWhoseTargetHadNo3D()
    {
        var av = new AudioVisualService(ShaderSink((_, _) => true));
        av.ApplyEffectShader("target", av.PlanEffectShader("shader", 6)!);
        Assert.Empty(av.SaveEffectShaders(_ => false));

        var restore = av.CaptureShadersForRollback(_ => true);
        av.LoadEffectShaders([], _ => true);
        restore();

        Assert.Equal([new SavedShaderEffect("target", "shader", 6)], av.SaveEffectShaders(_ => true));
    }

    private static LiveAudioVisualSink ShaderSink(Func<string, EffectShaderPlan, bool> apply) =>
        new(null!, () => null, null!, null!, null!, null!,
            applyShader: (target, plan) => apply(target, plan),
            removeShader: (target, shader) => { },
            planShader: (shader, duration) => new EffectShaderPlan(shader, EffectShaderParameters.Identity, duration, 0, 0, true));

    [Fact]
    public void ARepeatedSavedEffectShaderRowResumesOnce()
    {
        var applied = 0;
        var sink = new LiveAudioVisualSink(null!, () => null, null!, null!, null!, null!,
            applyShader: (target, plan) => { applied++; return true; },
            removeShader: (target, shader) => { },
            planShader: (shader, duration) => new EffectShaderPlan(shader, EffectShaderParameters.Identity, duration, 0, 0, true));
        var av = new AudioVisualService(sink);
        var row = new SavedShaderEffect("target", "shader", 6);

        av.LoadEffectShaders([row, row], _ => true);
        av.AdvanceVisualEffects(1);

        Assert.Equal(1, applied);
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
