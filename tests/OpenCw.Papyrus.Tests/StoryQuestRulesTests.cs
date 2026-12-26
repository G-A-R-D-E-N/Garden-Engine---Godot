using System;
using System.IO;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;
using Xunit;
using QuestRuntime = OpenCommonwealth.Services.Papyrus.Quest.QuestRuntime;

namespace OpenCw.Papyrus.Tests;

public sealed class StoryQuestRulesTests
{
    private const string Plugin = "StoryRules.esp";

    private static byte[] QuestFile(bool runOnce, bool conditionIsForTheStory)
    {
        using var file = PluginFile.Create(Plugin);
        file.SetNextFormId(0x800);
        var quest = file.CreateRawRecord("QUST", 131);
        var data = new byte[12];
        if (runOnce) data[1] = 0x01;
        file.SetSubrecordBytes(quest, "DNAM", data);
        var stageFiveDone = new byte[32];
        BitConverter.GetBytes(1f).CopyTo(stageFiveDone, 4);
        BitConverter.GetBytes(ConditionFunctions.Id("GetStageDone")!.Value).CopyTo(stageFiveDone, 8);
        BitConverter.GetBytes(quest.LocalId).CopyTo(stageFiveDone, 12);
        BitConverter.GetBytes(5).CopyTo(stageFiveDone, 16);
        if (conditionIsForTheStory) file.SetSubrecordBytes(quest, "NEXT", Array.Empty<byte>(), 0);
        file.SetSubrecordBytes(quest, "CTDA", stageFiveDone, 0);
        if (!conditionIsForTheStory) file.SetSubrecordBytes(quest, "NEXT", Array.Empty<byte>(), 0);
        return file.ToBytes();
    }

    private static void WithQuest(byte[] plugin, Action<IRecordEnvironment, FormKey> check)
    {
        var directory = Path.Combine(Path.GetTempPath(), "opencw-story-rules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, Plugin);
            File.WriteAllBytes(path, plugin);
            using var env = Radicle.Interop.RadicleEnvironment.Load(new[] { path });
            var record = env.Winner(new FormKey(Plugin, 0x800));
            Assert.NotNull(record);
            check(RecordEnvironmentAdapter.Of(env), env.Info(record!.Value).FormKey);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static QuestConditionContext Player(out QuestStateMachine progress)
    {
        progress = new QuestStateMachine(TestHosts.Gate((QuestRuntime.FragmentTimingKey, "PROVEN")));
        var store = new LiveStateStore { Quests = new SessionQuestState(progress) };
        return new QuestConditionContext(store, _ => null, Actor: LiveStateStore.PlayerKey);
    }

    [Fact]
    public void StoryConditionsDecideWhetherTheQuestMayStart()
    {
        WithQuest(QuestFile(false, true), (env, quest) =>
        {
            var context = Player(out var progress);
            Assert.False(StoryQuestRules.ConditionsPass(env, quest, context));
            Assert.True(progress.Apply(quest.ToString(), QuestNative.SetStage, 5));
            Assert.True(StoryQuestRules.ConditionsPass(env, quest, context));
        });
    }

    [Fact]
    public void DialogueConditionsDoNotBlockAStoryStart()
    {
        WithQuest(QuestFile(false, false), (env, quest) =>
            Assert.True(StoryQuestRules.ConditionsPass(env, quest, Player(out _))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RunOnceComesFromTheQuestFlags(bool runOnce)
    {
        WithQuest(QuestFile(runOnce, true), (env, quest) => Assert.Equal(runOnce, StoryQuestRules.IsRunOnce(env, quest)));
    }

    [Fact]
    public void AnUnreadableQuestCountsAsRunOnce()
    {
        WithQuest(QuestFile(false, true), (env, _) =>
            Assert.True(StoryQuestRules.IsRunOnce(env, new FormKey(Plugin, 0x900))));
    }

    [Fact]
    public void ANodeWithoutARecordIsNotEvaluated()
    {
        WithQuest(QuestFile(false, true), (env, _) =>
            Assert.Equal(RuleVerdict.Unevaluable, StoryQuestRules.NodeVerdict(env, new FormKey(Plugin, 0x900),
                Array.Empty<QuestStoredCondition>(), Player(out var _))));
    }

    [Fact]
    public void StoryConditionSubjectAndTargetAreThePlayer()
    {
        var subjects = StoreLiveState.PackageSubjects(LiveStateStore.PlayerKey, _ => null, target: LiveStateStore.PlayerKey);

        Assert.Equal(LiveStateStore.PlayerKey, subjects(new LiveSubject((uint)ConditionRunOn.Subject, null, 0, 0)));
        Assert.Equal(LiveStateStore.PlayerKey, subjects(new LiveSubject((uint)ConditionRunOn.Target, null, 0, 0)));
    }
}
