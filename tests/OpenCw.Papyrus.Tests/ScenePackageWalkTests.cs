using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class ScenePackageWalkTests
{
    private const string Scene = "S:Test.esm";
    private const int AfterWalk = 700;

    private sealed class World : ISceneWorld
    {
        public PackageMotion Motion { get; set; } = PackageMotion.NotStarted;
        public bool Applies { get; set; } = true;
        public int Asked { get; private set; }
        public List<int> Stages { get; } = new();

        public string? ResolveActor(string quest, int alias) => "A:Test.esm";
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(Applies, "", new object());
        public void EndPackage(string package, string? actor, object? invocation) { }
        public PackageMotion MotionOf(object? invocation) { Asked++; return Motion; }
        public bool SetStage(string quest, int stage) { Stages.Add(stage); return true; }
    }

    private static SceneActionDef Walk(int start, int end, bool ignored = false) =>
        new("Walk", SceneActionKind.Package, 1, start, end, ignored, "Pkg", 0);

    private static SceneRuntime Start(World world, params SceneActionDef[] actions)
    {
        var def = new SceneDef(Scene, "Q:Test.esm", [new(0, "p0", null, null), new(1, "p1", null, null), new(2, "p2", AfterWalk, null)], actions, null, null);
        var runtime = new SceneRuntime(key => key == Scene ? def : null, world);
        runtime.Start(Scene);
        runtime.Tick(0);
        return runtime;
    }

    private static void Run(SceneRuntime runtime, double seconds)
    {
        for (var elapsed = 0.0; elapsed < seconds; elapsed += 0.5) runtime.Tick(0.5);
    }

    [Fact]
    public void TheSceneWaitsForTheActorToArrive()
    {
        var world = new World();
        var runtime = Start(world, Walk(1, 1));
        Assert.Empty(world.Stages);

        world.Motion = PackageMotion.Moving;
        Run(runtime, 20);
        Assert.Empty(world.Stages);

        world.Motion = PackageMotion.Settled;
        runtime.Tick(0.5);
        Assert.Equal([AfterWalk], world.Stages);
    }

    [Fact]
    public void AWalkOverSeveralPhasesOnlyHoldsItsLastOne()
    {
        var world = new World { Motion = PackageMotion.Moving };
        var runtime = Start(world, Walk(0, 2), new SceneActionDef("Say", SceneActionKind.Dialogue, 1, 0, 0, false, "T", 0));
        Run(runtime, 2);

        Assert.Equal([AfterWalk], world.Stages);
        Assert.True(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void AWalkNobodyPicksUpIsDroppedAfterAShortWait()
    {
        var world = new World();
        var runtime = Start(world, Walk(1, 1));
        Run(runtime, 1);
        Assert.Empty(world.Stages);

        Run(runtime, 2);
        Assert.Equal([AfterWalk], world.Stages);
    }

    [Fact]
    public void TimeSpentPausedDoesNotCountAgainstAWalk()
    {
        var world = new World();
        var runtime = Start(world, Walk(1, 1));

        runtime.Pause(Scene, true);
        Run(runtime, 10);
        runtime.Pause(Scene, false);
        runtime.Tick(0.5);
        Assert.Empty(world.Stages);

        Run(runtime, 2);
        Assert.Equal([AfterWalk], world.Stages);
    }

    [Fact]
    public void AWalkReplacedByAnotherPackageStopsHoldingAtOnce()
    {
        var world = new World { Motion = PackageMotion.Moving };
        var runtime = Start(world, Walk(1, 1));

        world.Motion = PackageMotion.NotStarted;
        runtime.Tick(0.5);
        Assert.Equal([AfterWalk], world.Stages);
    }

    [Fact]
    public void AStuckWalkerIsGivenUpOnButAWaitForThePlayerIsNot()
    {
        var world = new World { Motion = PackageMotion.HeldForPlayer };
        var runtime = Start(world, Walk(1, 1));
        Run(runtime, 600);
        Assert.Empty(world.Stages);

        world.Motion = PackageMotion.Moving;
        Run(runtime, 80);
        Assert.Empty(world.Stages);

        Run(runtime, 20);
        Assert.Equal([AfterWalk], world.Stages);
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u << 19, true)]
    public void AOnePhaseWalkReadFromTheRecordHoldsTheSceneUnlessFlagged(uint flags, bool movesOnAtOnce)
    {
        var record = new SceneAction((ushort)SceneActionType.Package, null, 1, 7, flags, 1, 1, Array.Empty<ScenePayload>())
        { Target = new PackageActionTarget(false, new[] { new FormKey("Test.esm", 0x100) }) };
        var world = new World { Motion = PackageMotion.Moving };
        var runtime = Start(world, RadicleSceneSource.ReadAction(record, new List<string>())!);
        Assert.Equal(movesOnAtOnce, world.Stages.Count > 0);

        world.Motion = PackageMotion.Settled;
        runtime.Tick(0.5);
        Assert.Equal([AfterWalk], world.Stages);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AnIgnoredOrRefusedWalkNeverHolds(bool applies, bool ignored)
    {
        var world = new World { Applies = applies, Motion = PackageMotion.Moving };
        Start(world, Walk(1, 1, ignored));

        Assert.Equal([AfterWalk], world.Stages);
        Assert.Equal(0, world.Asked);
    }
}
