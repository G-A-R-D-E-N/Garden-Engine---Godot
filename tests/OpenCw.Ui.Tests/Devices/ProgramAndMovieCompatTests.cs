using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy.Games;
using OpenCw.Ui.Tests.Menus;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection(nameof(IntroBinkHandoffCollection))]
public class ProgramAndMovieCompatTests : IDisposable
{
    public ProgramAndMovieCompatTests() => NewGameIntroBinkHandoff.Clear();

    public void Dispose() => NewGameIntroBinkHandoff.Clear();

    [Fact]
    public void StrictEventDispatcherFailsWithArgumentError1063OnArityMismatch()
    {
        var dispatcher = new ProgramEventDispatcher();
        dispatcher.Register(new ProgramEventListener("Enter", "GrognakTitleStart", ExpectedArity: 0, _ => { }, AllowZeroArgCompat: false));

        var result = dispatcher.Dispatch("Enter", new object());

        Assert.True(result.ViewFailed);
        Assert.Equal(ProgramEventDispatcher.ArgumentError1063, result.ErrorCode);
        Assert.True(dispatcher.IsViewFailed);
        var second = dispatcher.Dispatch("Enter");
        Assert.True(second.ViewFailed);
        Assert.Equal(0, second.InvokedCount);
    }

    [Fact]
    public void ScopedZeroArgCompatAllowsZeroArgListenerOnSingleEventButRejectsOtherMismatches()
    {
        var started = false;
        var dispatcher = new ProgramEventDispatcher();
        dispatcher.Register(new ProgramEventListener("Enter", "GrognakTitleStart", ExpectedArity: 0, _ => started = true, AllowZeroArgCompat: true));

        var ok = dispatcher.Dispatch("Enter", new object());
        Assert.False(ok.ViewFailed);
        Assert.Equal(1, ok.InvokedCount);
        Assert.True(started);

        dispatcher.Register(new ProgramEventListener("Step", "NeedsTwoArgs", ExpectedArity: 2, _ => { }, AllowZeroArgCompat: true));
        var bad = dispatcher.Dispatch("Step", new object());
        Assert.True(bad.ViewFailed);
        Assert.Equal(ProgramEventDispatcher.ArgumentError1063, bad.ErrorCode);
    }

    [Fact]
    public void DisposingEntityCancelsQueuedTweenCompletionBeforeItCanDereferenceClearedState()
    {
        var scheduler = new ProgramTweenScheduler();
        List<int>? crabStates = [1, 2, 3];
        var warningFired = false;

        scheduler.Schedule("stage", 0.5, () =>
        {
            scheduler.DisposeOwner("crab_01");
            crabStates = null;
        });
        scheduler.Schedule("crab_01", 0.5, () =>
        {
            warningFired = true;
            _ = crabStates!.Count;
        });

        var ran = scheduler.Tick(0.5);

        Assert.Equal(1, ran);
        Assert.False(warningFired);
        Assert.True(scheduler.IsDisposed("crab_01"));
        Assert.Equal(0, scheduler.ActiveCount);
    }

    [Fact]
    public void SoundEvaluatorEnforcesCtdaConditionsAndEnvelopeFastVerification()
    {
        var unmet = ProgramSoundEvaluator.Evaluate(new ProgramSoundDescriptor("DefragReadA", HasConditions: true, ConditionsMet: false));
        Assert.Equal(ProgramSoundStatus.ConditionUnmet, unmet.Status);
        Assert.Equal(0.0, unmet.EnvelopeGain);

        var unverifiedEnvelope = ProgramSoundEvaluator.Evaluate(new ProgramSoundDescriptor("DefragSpin", LoopFlags: ProgramSoundEvaluator.LoopFlagEnvelopeFast, EnvelopeVerified: false));
        Assert.Equal(ProgramSoundStatus.UnsupportedEnvelope, unverifiedEnvelope.Status);
        Assert.Contains("EnvelopeFast", unverifiedEnvelope.Diagnostic);

        var verified = ProgramSoundEvaluator.Evaluate(
            new ProgramSoundDescriptor("DefragSpin", LoopFlags: ProgramSoundEvaluator.LoopFlagEnvelopeFast, EnvelopeVerified: true, EnvelopeAttackSeconds: 0.2, EnvelopeReleaseSeconds: 0.2),
            elapsedSeconds: 0.1,
            durationSeconds: 1.0);
        Assert.Equal(ProgramSoundStatus.Playable, verified.Status);
        Assert.Equal(0.5, verified.EnvelopeGain, 6);
    }

    [Fact]
    public void TutorialMovieRegistryPreservesIdentityVisibilityAndStrictUnknownCallRefusal()
    {
        var registry = new TutorialMovieRegistry();

        Assert.False(registry.RegisterMovie(null, "PipFallTutorialAssets").Accepted);
        Assert.True(registry.RegisterMovie("mc_pipfall_tut", "PipFallTutorialAssets").Accepted);
        Assert.False(registry.Find("mc_pipfall_tut")!.Visible);

        Assert.False(registry.RegisterMovie("mc_pipfall_tut", "PipFallTutorialAssets").Accepted);
        Assert.False(registry.SetScreenInfo("mc_other", 1280, 720).Accepted);
        Assert.False(registry.DispatchExternalCall("UnknownExternalMethod", "mc_pipfall_tut").Accepted);

        Assert.True(registry.SetScreenInfo("mc_pipfall_tut", 1280, 720, 1.5f).Accepted);
        var entry = registry.Find("mc_pipfall_tut")!;
        Assert.True(entry.Visible);
        Assert.Equal(1280, entry.ScreenInfo!.Width);
        Assert.Equal(1.5f, entry.ScreenInfo.Density);

        Assert.True(registry.DestroyMovie("mc_pipfall_tut"));
        Assert.False(registry.SetScreenInfo("mc_pipfall_tut", 1280, 720).Accepted);
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void HolotapeGameWiresProgramEventsTweensSoundsAndMovies()
    {
        var game = HolotapeGames.Create(0, new Random(1));
        var pressCount = 0;
        var tweenFired = false;
        game.Events.Register(new ProgramEventListener("Press", "OnPressHook", ExpectedArity: 1, _ => pressCount++));
        game.Tweens.Schedule("game", 0.1, () => tweenFired = true);
        Assert.True(game.Movies.RegisterMovie("movie", game.Title).Accepted);

        game.Press(MenuInputAction.Left);
        game.Tick(0.15);

        Assert.Equal(1, pressCount);
        Assert.True(tweenFired);
        Assert.Equal(ProgramSoundStatus.Playable, game.EvaluateSound(new ProgramSoundDescriptor("Blip")).Status);
    }

    [Fact]
    public void BinkConversionValidatorNeverAcceptsTimeoutOrNonZeroExitEvenWhenOutputFileExists()
    {
        const string sha = "17e58d9520d986d35865f35605420da32e7b53b5e5caa3d1d87e92b1852ed01f";

        var timedOut = BinkConversionValidator.Evaluate(sha, "cache/intro.ogv", outputExists: true, cancelled: false, timedOut: true, exitCode: null);
        Assert.Equal(BinkConversionState.TimedOut, timedOut.State);
        Assert.False(timedOut.IsUsable);

        var failed = BinkConversionValidator.Evaluate(sha, "cache/intro.ogv", outputExists: true, cancelled: false, timedOut: false, exitCode: 1);
        Assert.Equal(BinkConversionState.Failed, failed.State);
        Assert.False(failed.IsUsable);

        var cancelled = BinkConversionValidator.Evaluate(sha, "cache/intro.ogv", outputExists: true, cancelled: true, timedOut: false, exitCode: 0);
        Assert.Equal(BinkConversionState.Cancelled, cancelled.State);
        Assert.False(cancelled.IsUsable);

        var ok = BinkConversionValidator.Evaluate(sha, "cache/intro.ogv", outputExists: true, cancelled: false, timedOut: false, exitCode: 0);
        Assert.Equal(BinkConversionState.Succeeded, ok.State);
        Assert.True(ok.IsUsable);
    }

    [Fact]
    public void BinkTriggerControllerEnforcesSingleOwnershipSkipPauseRestoreAndIntroDedupe()
    {
        var controller = new BinkTriggerController();
        var unskippable = new BinkTriggerRequest(BinkTriggerKind.Quest, "MQ101_Intro.bk2", Interruptible: false, MuteAudio: true, MuteMusic: true, Letterbox: true);

        var start = controller.TryBegin(unskippable, pausedBefore: false, menuOpenBefore: false);
        Assert.True(start.Started);
        Assert.NotEmpty(start.MutedBuses);
        Assert.False(controller.TrySkip(IntroSkipInput.Escape, out _));

        var concurrent = controller.TryBegin(unskippable with { FileName = "Other.bk2" }, pausedBefore: false, menuOpenBefore: false);
        Assert.False(concurrent.Started);

        Assert.True(controller.Complete(out var pausedAfter));
        Assert.False(pausedAfter);
        Assert.False(controller.IsPlaying);

        var skippable = unskippable with { Interruptible = true };
        Assert.True(controller.TryBegin(skippable, pausedBefore: true, menuOpenBefore: false).Started);
        Assert.True(controller.TrySkip(IntroSkipInput.Escape, out var pausedAfterSkip));
        Assert.True(pausedAfterSkip);
        Assert.False(controller.IsPlaying);
        Assert.False(controller.Complete(out _));

        NewGameIntroBinkHandoff.RecordPlayed(BinkMediaLocator.IntroRelativePath);
        var deduped = controller.TryBegin(
            new BinkTriggerRequest(BinkTriggerKind.Intro, "Intro.bk2", Interruptible: true, MuteAudio: true, MuteMusic: true, Letterbox: true, IsNewGameBink: true),
            pausedBefore: false,
            menuOpenBefore: false);
        Assert.False(deduped.Started);
        Assert.True(deduped.Deduplicated);
    }
}
