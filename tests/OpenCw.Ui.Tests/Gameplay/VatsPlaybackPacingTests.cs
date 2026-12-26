using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Vats;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class VatsPlaybackPacingTests
{
    private const double Step = 0.5;

    private sealed class Targets : IVatsTargets
    {
        public string? InitialTargetId => "t1";

        public VatsSnapshot Snapshot() => new(
            [new VatsTarget("t1", "T1", 1, 100, true, [], [new VatsPart("p0", "P0", 50, 100, false, 20)])],
            100, 100, 0.5, false, true);
    }

    private sealed class Sink : IVatsShotSink
    {
        public bool CriticalArmed => false;
        public bool CanTarget(string targetId) => true;
        public bool TryConsumeRound() => true;
        public void SpendActionPoints(int cost) { }
        public void ApplyDamage(string targetId, string partId) { }
    }

    private sealed class Actor : IVatsPlaybackActor
    {
        public bool NeedsReload { get; set; }
        public double BusySeconds { get; set; }
        public bool Finishes { get; set; } = true;
        public int Reloads { get; private set; }
        public double ReloadLeft { get; set; }
        public bool Reloading => ReloadLeft > 0;
        public bool CanTarget(string targetId) => true;
        public double AttackSeconds { get; set; }

        public bool StartReload()
        {
            if (Reloading || BusySeconds > 0) return false;
            Reloads++;
            ReloadLeft = 2;
            return true;
        }

        public void AdvanceWeapon(double seconds)
        {
            BusySeconds -= seconds;
            if (!Reloading || !Finishes) return;
            ReloadLeft -= seconds;
            if (!Reloading) NeedsReload = false;
        }
    }

    private sealed class Camera : IVatsPlaybackCamera
    {
        public List<int> Begun { get; } = [];
        public int FiredShots { get; private set; }
        public bool MayFire { get; set; }
        public bool Retired { get; set; }
        public void Begin(int index) => Begun.Add(index);
        public double Seconds { get; private set; }
        public double WorldMultiplier { get; set; } = 1;
        public double PlayerMultiplier { get; set; } = 1;
        public void Advance(double seconds) => Seconds += seconds;
        public void Fired(bool skipped) => FiredShots++;
    }

    private static (VatsMenuModel Model, VatsPlaybackRun Run) Accepted(int shots, double roll = 0, double interval = 0)
    {
        var model = new VatsMenuModel(new Targets());
        var run = new VatsPlaybackRun(model, new Sink(), () => roll, interval);
        model.Begin();
        model.Arm();
        for (var i = 0; i < shots; i++) model.QueuePart("p0");
        model.Handle(VatsCommand.Accept);
        return (model, run);
    }

    [Theory]
    [InlineData(1.0, 0.0)]
    [InlineData(0.0, 1.0)]
    public void TheNextShotWaitsForTheAttackTimeButNotLessThanTheSettingsMinimum(double attack, double minimum)
    {
        var (model, run) = Accepted(2);
        var pacer = new VatsPlaybackPacer(model, new Actor { AttackSeconds = attack }, run.Tick, minimumAttackSeconds: minimum);

        pacer.Tick(Step);
        pacer.Tick(Step);
        Assert.Single(model.Shots);
        pacer.Tick(Step);

        Assert.Equal(2, model.Shots.Count);
    }

    [Fact]
    public void CancellingLetsTheShotAlreadyFiredFinishAndDropsTheRest()
    {
        var (model, run) = Accepted(2);
        var pacer = new VatsPlaybackPacer(model, new Actor { AttackSeconds = 1 }, run.Tick);
        pacer.Tick(Step);

        model.Handle(VatsCommand.Return);
        pacer.Tick(Step);
        Assert.Equal(VatsPhase.Playback, model.Phase);
        pacer.Tick(Step);

        Assert.Single(model.Shots);
        Assert.Equal(VatsOutcome.Aborted, model.Outcome);
    }

    [Fact]
    public void HitRollsAreDrawnWhenTheQueueIsAcceptedNotWhenTheShotPlays()
    {
        var model = new VatsMenuModel(new Targets());
        var draws = 0;
        var run = new VatsPlaybackRun(model, new Sink(), VatsPlaybackPacer.RollAtQueue(model, () => draws++ == 0 ? 0.99 : 0.0));
        model.Begin();
        model.Arm();
        model.QueuePart("p0");
        model.QueuePart("p0");

        model.Handle(VatsCommand.Accept);
        Assert.Equal(2, draws);
        run.Tick(Step);
        run.Tick(Step);

        Assert.Equal(2, draws);
        Assert.Equal([VatsShotResult.Miss, VatsShotResult.Hit], model.Shots.Select(shot => shot.Result));
    }

    [Fact]
    public void AnEmptyClipReloadsBeforeTheShotFires()
    {
        var (model, run) = Accepted(2);
        var actor = new Actor { NeedsReload = true };
        var pacer = new VatsPlaybackPacer(model, actor, run.Tick);

        for (var i = 0; i < 4; i++) pacer.Tick(Step);

        Assert.Equal(1, actor.Reloads);
        Assert.Empty(model.Shots);
        pacer.Tick(Step);
        Assert.Single(model.Shots);
    }

    [Fact]
    public void ABusyWeaponIsReloadedOnceItIsReadyInsteadOfSkippingTheReload()
    {
        var (model, run) = Accepted(1);
        var actor = new Actor { NeedsReload = true, BusySeconds = 1 };
        var pacer = new VatsPlaybackPacer(model, actor, run.Tick);

        pacer.Tick(Step);
        Assert.Equal(0, actor.Reloads);
        for (var i = 0; i < 8; i++) pacer.Tick(Step);

        Assert.Equal(1, actor.Reloads);
        Assert.Single(model.Shots);
    }

    [Fact]
    public void AReloadAlreadyRunningIsWaitedForAndNotStartedAgain()
    {
        var (model, run) = Accepted(1);
        var actor = new Actor { ReloadLeft = 1 };
        var pacer = new VatsPlaybackPacer(model, actor, run.Tick);

        pacer.Tick(Step);
        Assert.Empty(model.Shots);
        pacer.Tick(Step);
        pacer.Tick(Step);

        Assert.Equal(0, actor.Reloads);
        Assert.Single(model.Shots);
    }

    [Fact]
    public void AReloadThatNeverEndsIsGivenUpAfterTheSafetyTime()
    {
        var (model, run) = Accepted(1);
        var actor = new Actor { NeedsReload = true, Finishes = false };
        var pacer = new VatsPlaybackPacer(model, actor, run.Tick, reloadTimeout: 1.0);

        pacer.Tick(Step);
        pacer.Tick(Step);
        Assert.Empty(model.Shots);
        pacer.Tick(Step);

        Assert.Single(model.Shots);
    }

    [Fact]
    public void TheCameraDelaysTheShotAndKeepsPlaybackOpenUntilItRetires()
    {
        var (model, run) = Accepted(1, interval: VatsPlaybackPacer.Interval);
        var camera = new Camera();
        var pacer = new VatsPlaybackPacer(model, new Actor(), run.Tick, camera: camera);

        pacer.Tick(Step);
        pacer.Tick(Step);
        Assert.Empty(model.Shots);
        camera.MayFire = true;
        pacer.Tick(Step);
        pacer.Tick(Step);
        Assert.Equal(VatsPhase.Playback, model.Phase);
        camera.Retired = true;
        pacer.Tick(Step);

        Assert.Equal([0], camera.Begun);
        Assert.Equal(1, camera.FiredShots);
        Assert.Equal(VatsOutcome.Executed, model.Outcome);
    }

    [Fact]
    public void ACameraShotSlowsTheWorldWhileItsTimersKeepRealTime()
    {
        var (model, run) = Accepted(1);
        var camera = new Camera { WorldMultiplier = Step, PlayerMultiplier = Step };
        var actor = new Actor();
        var scale = 1.0;
        var pacer = new VatsPlaybackPacer(model, actor, run.Tick, camera: camera, time: new VatsTimeScale(() => scale, value => scale = value));

        pacer.Tick(Step);
        Assert.Equal(Step, scale);
        pacer.Tick(Step);
        Assert.Equal(Step + Step / Step, camera.Seconds);
        Assert.Equal(camera.Seconds * Step, -actor.BusySeconds);
        camera.WorldMultiplier = 1;
        pacer.Tick(Step);

        Assert.Equal(1.0, scale);
    }

    [Fact]
    public void CancellingLetsTheCameraOfTheFiredShotFinish()
    {
        var (model, run) = Accepted(2, interval: VatsPlaybackPacer.Interval);
        var camera = new Camera { MayFire = true };
        var pacer = new VatsPlaybackPacer(model, new Actor(), run.Tick, camera: camera);
        pacer.Tick(Step);

        model.Handle(VatsCommand.Return);
        pacer.Tick(Step);
        Assert.Equal(VatsPhase.Playback, model.Phase);
        camera.Retired = true;
        pacer.Tick(Step);

        Assert.Single(model.Shots);
        Assert.Equal(VatsOutcome.Aborted, model.Outcome);
    }

    [Fact]
    public void CancellingDuringAReloadFiresNothing()
    {
        var (model, run) = Accepted(1);
        var pacer = new VatsPlaybackPacer(model, new Actor { NeedsReload = true }, run.Tick);
        pacer.Tick(Step);

        model.Handle(VatsCommand.Return);
        pacer.Tick(Step);

        Assert.Empty(model.Shots);
        Assert.Equal(VatsOutcome.Aborted, model.Outcome);
    }
}
}
