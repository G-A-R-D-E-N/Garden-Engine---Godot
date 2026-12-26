using OpenCommonwealth.Services.Papyrus.Records;
namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

[Trait("Category", "RealData")]
public sealed class Mq101FreezeSceneRealTests
{
    private sealed class World : ISceneWorld
    {
        public readonly List<int> Stages = new();
        public readonly List<string> Quests = new();
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "no actor");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) { Quests.Add(quest); Stages.Add(stage); return true; }
    }

    [RealDataFact]
    public void TheCryoPodScenesSetTheFreezeStagesEvenWithNoActorsSpawned()
    {
        using var environment = RadicleEnvironment.Load(new[] { System.IO.Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        var world = new World();
        var runtime = new SceneRuntime(key => RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(environment), key), world);
        void Play() { for (var tick = 0; tick < 600; tick++) runtime.Tick(0.1); }

        var firstQuest = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(environment), "177731:Fallout4.esm")!.Quest;
        var secondQuest = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(environment), "0CF921:Fallout4.esm")!.Quest;

        runtime.Start("177731:Fallout4.esm");
        Play();
        Assert.Equal(new[] { 750 }, world.Stages);
        Assert.Equal(new[] { firstQuest }, world.Quests);

        runtime.Start("0CF921:Fallout4.esm");
        Play();
        Assert.Equal(new[] { 750, 752, 753, 760 }, world.Stages);
        Assert.Equal(new[] { firstQuest, secondQuest, secondQuest, secondQuest }, world.Quests);
    }
}
}
