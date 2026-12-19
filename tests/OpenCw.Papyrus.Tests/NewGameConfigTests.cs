namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;
using Radicle.Interop;
using Xunit;

public class NewGameConfigTests
{
    [Fact]
    public void TheShippedSettingsLoadStartingQuestAndSpawnMarker()
    {
        var start = NewGameConfig.Current;
        Assert.False(string.IsNullOrWhiteSpace(start.StartingQuest));
        Assert.False(string.IsNullOrWhiteSpace(start.SpawnMarker));
        Assert.False(string.IsNullOrWhiteSpace(start.Worldspace));
        Assert.False(string.IsNullOrWhiteSpace(start.Scene));
        Assert.NotEqual(0f, start.X);
        Assert.NotEqual(0f, start.Y);
        Assert.NotEqual(0f, start.Z);
        Assert.NotEqual(0f, start.Heading);
    }

    [Theory]
    [InlineData("sCharGenQuest=00012345", "012345:Fallout4.esm")]
    [InlineData(" SCHARGENQUEST = 12345 ", "012345:Fallout4.esm")]
    [InlineData("sCharGenQuest=02012345", null)]
    [InlineData("sCharGenQuest=", null)]
    [InlineData("sStartingCell=", null)]
    public void TheGamesCharGenQuestSettingReplacesTheDefault(string line, string? expected)
    {
        var plugins = new[] { "Fallout4.esm", "DLCRobot.esm" };
        var shipped = NewGameConfig.Current;
        Assert.Equal(expected ?? shipped.StartingQuest, shipped.WithGameSettings(new[] { "[General]", line }, plugins).StartingQuest);
    }

    [Fact]
    public void ThePluginListResolvesAnIndexedCharGenQuest()
    {
        var shipped = NewGameConfig.Current;
        var plugins = new[] { "Fallout4.esm", "DLCRobot.esm", "MyMod.esp" };

        Assert.Equal("012345:DLCRobot.esm", shipped.WithGameSettings(new[] { "sCharGenQuest=01012345" }, plugins).StartingQuest);
        Assert.Equal("000001:MyMod.esp", shipped.WithGameSettings(new[] { "sCharGenQuest=02000001" }, plugins).StartingQuest);
        Assert.Equal("", shipped.WithGameSettings(new[] { "sCharGenQuest=01012345" }, plugins).SpawnMarker);
        Assert.Equal(shipped.StartingQuest, shipped.WithGameSettings(new[] { "sCharGenQuest=03012345" }, plugins).StartingQuest);
        Assert.Equal(shipped.StartingQuest, shipped.WithGameSettings(new[] { "sCharGenQuest=00012345" }).StartingQuest);
    }

    [Fact]
    public void OpeningQuestsComeFromStartGameEnabledWinnersAndTheConfiguredQuest()
    {
        var quests = OpeningQuests();
        var opening = QuestStartupDatabase.OpeningQuests(quests, "000100:Probe.esm");
        Assert.Contains("000300:Probe.esm", opening);
        Assert.Contains("000100:Probe.esm", opening);
        Assert.DoesNotContain("000200:Probe.esm", opening);
        Assert.Equal("000100:Probe.esm", NewGameOpeningQuests.ResolveQuest(quests, "000100:Probe.esm"));
        Assert.Equal("000300:Probe.esm", NewGameOpeningQuests.ResolveQuest(quests, null));
    }

    [Fact]
    public void AQuestAbsentFromTheWinnersIsNotInventedAsAnOpeningQuest()
    {
        var quests = new[] { Quest(0x900, false) };
        Assert.Empty(NewGameOpeningQuests.Of(quests, "000100:Probe.esm"));
        Assert.Null(NewGameOpeningQuests.ResolveQuest(quests, "000100:Probe.esm"));
    }

    [Fact]
    public void MultiQuestLoadOrderResolvesConfiguredStartingQuest()
    {
        var configured = NewGameConfig.Current.StartingQuest;
        Assert.True(OpenCommonwealth.Services.Ui.Records.RecordKey.TryParse(configured, out var plugin, out var local));
        var quests = new[] { Quest(0x100, true), Quest(0x200, true), new QuestDefinition(new FormKey(plugin, local), true, new QuestStoredStructure("", true, true, true, [], [], [], [], [])) };
        Assert.Equal(configured, NewGameOpeningQuests.ResolveQuest(quests, configured));
    }

    [RealDataFact]
    public void TheShippedSettingsMatchTheGameData()
    {
        var data = RegistryCorpusRealTests.DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        var record = environment.FindEditorId("MQ101", "QUST") ?? throw new InvalidOperationException("MQ101 is not in Fallout4.esm");
        var questKey = environment.Info(record).FormKey.ToString();
        var start = RadicleQuestStartup.DiscoveredStartMarker(environment, questKey);
        Assert.Equal(questKey, Assert.Single(RadicleQuestStartup.Build(environment), input => input.Quest == questKey).Quest);
        Assert.False(string.IsNullOrWhiteSpace(start));
    }

    private static QuestDefinition Quest(uint localId, bool startGameEnabled) =>
        new(new FormKey("Probe.esm", localId), startGameEnabled, new QuestStoredStructure("", true, true, true, [], [], [], [], []));

    private static IReadOnlyList<QuestDefinition> OpeningQuests() =>
        new[] { Quest(0x100, false), Quest(0x200, false), Quest(0x300, true) };
}
}
