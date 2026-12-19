namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;

public sealed class SceneTickTests
{
    private const string Quest = "027411:Test.esm";
    private const string Scene = "03467E:Test.esm";

    private sealed class LongLineWorld : ISceneWorld
    {
        public Dictionary<string, double> Seconds { get; } = new();

        public string? ResolveActor(string quest, int alias) => alias >= 0 ? $"A{alias}:Test.esm" : null;

        public SpeechResult Speak(string context, string topic, string? actor) =>
            new(SpeechStatus.Spoken, Seconds.GetValueOrDefault(topic, 1.0), "");

        public void StopSpeech(string context, string actor) { }

        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "");

        public void EndPackage(string package, string? actor, object? invocation) { }

        public bool SetStage(string quest, int stage) => true;

        public bool? StageDone(string quest, int stage) => false;

        public IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? Live { get; set; }

        public IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions) => Live;
    }

    private static SceneCompletionCondition Row(string function, byte flags, uint comparison, string? quest, string? action, bool percent = false, int param = 0, bool live = false) =>
        new(new Radicle.Interop.DialogueCondition(flags, comparison, Radicle.Interop.ConditionFunctions.Id(function)!.Value, 0, 0, param, 0, 0, 0, null, null), quest, action, percent, Live: live);

    private static SceneActionDef Line(string topic, int alias) =>
        new($"Dialogue#{topic}", SceneActionKind.Dialogue, alias, 0, 0, false, topic, 0);

    private static SceneRuntime Runtime(LongLineWorld world, params SceneActionDef[] actions)
    {
        var def = new SceneDef(Scene, Quest, new[] { new ScenePhaseDef(0, "", null, null) }, actions, null, 10, null, null);
        return new SceneRuntime(key => key == Scene ? def : null, world);
    }

    [Fact]
    public void ABlockedPhaseTicksWithoutAllocating()
    {
        var world = new LongLineWorld();
        world.Seconds["T0"] = 1000;
        world.Seconds["T1"] = 900;
        var runtime = Runtime(world, Line("T0", 1), Line("T1", 2));
        runtime.Start(Scene);
        for (var i = 0; i < 200; i++) runtime.Tick(0.01);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 5000; i++) runtime.Tick(0.01);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(runtime.IsPlaying(Scene));
        Assert.True(allocated < 16 * 1024, $"5000 blocked ticks allocated {allocated} bytes");
    }

    [Fact]
    public void APhaseHeldByItsCompletionConditionsTicksWithoutAllocating()
    {
        var world = new LongLineWorld { Live = new[] { new OpenCommonwealth.Services.Conditions.CtdaInput(true, 0, false, 0, 0, 0) } };
        world.Seconds["T0"] = 1000;
        var rows = new[]
        {
            Row("GetStageDone", 0, 0x3F800000, Quest, null, param: 5),
            Row("GetDead", 0, 0x3F800000, null, null, live: true),
            Row("IsSceneActionComplete", 0, 0x3F800000, null, "Dialogue#T0"),
            Row("GetSceneActionPercent", 0x60, 0x42480000, null, "Dialogue#T0", percent: true),
        };
        var def = new SceneDef(Scene, Quest, new[] { new ScenePhaseDef(0, "", null, null, null, rows) }, new[] { Line("T0", 1) }, null, 10, null, null);
        var runtime = new SceneRuntime(key => key == Scene ? def : null, world);
        runtime.Start(Scene);
        for (var i = 0; i < 200; i++) runtime.Tick(0.01);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 5000; i++) runtime.Tick(0.01);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(runtime.IsPlaying(Scene));
        Assert.Equal("completion conditions", Assert.Single(runtime.Trace, entry => entry.Kind == "phase-blocked").Detail);
        Assert.True(allocated < 16 * 1024, $"5000 condition-held ticks allocated {allocated} bytes");
    }

    [Theory]
    [InlineData("03467E:Fallout4.esm", "3467e:FALLOUT4.ESM", true)]
    [InlineData("0003467E:Fallout4.esm", "03467E:fallout4.esm", true)]
    [InlineData("03467E:Fallout4.esm", "03467F:Fallout4.esm", false)]
    [InlineData("03467E:Fallout4.esm", "03467E:DLCCoast.esm", false)]
    [InlineData("not a key", "not a key", true)]
    [InlineData("not a key", "NOT A KEY", false)]
    public void FormKeysCompareByIdAndPluginIgnoringCase(string a, string b, bool same)
    {
        var comparer = FormKeyComparer.Instance;
        Assert.Equal(same, comparer.Equals(a, b));
        Assert.Equal(same, comparer.Equals(new string(b.AsSpan()), new string(a.AsSpan())));
        if (same) Assert.Equal(comparer.GetHashCode(a), comparer.GetHashCode(b));
        if (FormKeyComparer.TryParseKey(a, out var form))
            Assert.Equal(form.GetHashCode(), comparer.GetHashCode(a));
    }

    [Fact]
    public void FormKeyLookupsDoNotAllocate()
    {
        var comparer = FormKeyComparer.Instance;
        var a = "03467E:Fallout4.esm";
        var b = new string("3467e:FALLOUT4.ESM".AsSpan());
        var total = 0;
        for (var i = 0; i < 10; i++) total += comparer.GetHashCode(a) ^ (comparer.Equals(a, b) ? 1 : 0);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) total += comparer.GetHashCode(a) ^ (comparer.Equals(a, b) ? 1 : 0);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.NotEqual(0, total);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void PhaseBlockIsReportedOnlyWhenTheBlockingLinesChange()
    {
        var world = new LongLineWorld();
        world.Seconds["T0"] = 1;
        world.Seconds["T1"] = 3;
        var runtime = Runtime(world, Line("T0", 1), Line("T1", 2));
        runtime.Start(Scene);
        for (var i = 0; i < 200; i++) runtime.Tick(0.01);

        var blocks = runtime.Trace.Where(entry => entry.Kind == "phase-blocked").Select(entry => entry.Detail).ToArray();
        Assert.Equal(2, blocks.Length);
        Assert.Contains("Dialogue#T0", blocks[0]);
        Assert.Contains("Dialogue#T1", blocks[0]);
        Assert.DoesNotContain("Dialogue#T0", blocks[1]);
        Assert.Contains("Dialogue#T1", blocks[1]);
        Assert.True(runtime.IsPlaying(Scene));

        for (var i = 0; i < 150; i++) runtime.Tick(0.01);
        Assert.False(runtime.IsPlaying(Scene));
        Assert.Equal(2, runtime.Trace.Count(entry => entry.Kind == "phase-blocked"));
    }
}
}
