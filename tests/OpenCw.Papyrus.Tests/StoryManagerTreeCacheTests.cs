using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class StoryManagerTreeCacheTests
{
    private static StoryManagerTree SampleTree()
    {
        var condition = new QuestStoredCondition(
            FlagsByte: 0x05,
            ComparisonRaw: 0x3F800000u,
            Function: 42,
            Unknown2: 1,
            Param1: 123,
            Param2: -7,
            RunOn: 2,
            Reference: 0x00014u,
            Unknown3: 9,
            Parameter1Bytes: new byte[] { 1, 2, 3, 4 },
            Parameter2Bytes: null);

        var eventNode = StoryTreeNode.Event(0x53435054u, new[] { 1 }, new StoryNodeCondition(new[] { condition }, true), unresolved: 2);
        var branchNode = StoryTreeNode.Branch(new[] { 2 }, null, maxConcurrent: 3, numToRun: 1, hoursUntilReset: 24.5, unresolved: 0);
        var questNode = StoryTreeNode.Quest(
            new[] { new StoryQuestEntry(new FormKey("Fallout4.esm", 0x01ED86u), 12.0), new StoryQuestEntry(new FormKey("DLCRobot.esm", 0x000800u), null) },
            new StoryNodeCondition(Array.Empty<QuestStoredCondition>(), false),
            maxConcurrent: 1,
            numToRun: 1,
            hoursUntilReset: null);
        branchNode = branchNode with
        {
            Header = branchNode.Header with { Key = new FormKey("Fallout4.esm", 0x000123u), Flags = StoryManagerNodeFlags.Random },
        };

        return new StoryManagerTree(new[] { eventNode, branchNode, questNode }, new[] { 0 });
    }

    [Fact]
    public void DiskCacheRoundTripsTreeAndSkipsLiveBuildOnWarmBoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "story-tree-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var expected = SampleTree();
            var fp = StoryManagerTreeCache.Fingerprint(new[] { "Fallout4.esm", "DLCRobot.esm" }, "a15900bc");
            int liveCalls = 0;

            var first = StoryManagerTreeCache.Resolve(dir, fp, () => { liveCalls++; return expected; });
            var second = StoryManagerTreeCache.Resolve(dir, fp, () => { liveCalls++; return expected; });

            Assert.Equal(1, liveCalls);
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(expected.Roots, second!.Roots);
            Assert.Equal(expected.Nodes.Count, second.Nodes.Count);
            Assert.Equal(expected.Nodes[0].Header, second.Nodes[0].Header);
            Assert.Equal(expected.Nodes[0].Children, second.Nodes[0].Children);
            Assert.Equal(expected.Nodes[0].Conditions!.Supported, second.Nodes[0].Conditions!.Supported);
            Assert.Single(second.Nodes[0].Conditions!.Conditions);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, second.Nodes[0].Conditions!.Conditions[0].Parameter1Bytes);
            Assert.Null(second.Nodes[0].Conditions!.Conditions[0].Parameter2Bytes);
            Assert.Equal(expected.Nodes[1].Header, second.Nodes[1].Header);
            Assert.Equal(expected.Nodes[1].Limits, second.Nodes[1].Limits);
            Assert.Equal(expected.Nodes[2].Quests, second.Nodes[2].Quests);
            Assert.False(second.Nodes[2].Conditions!.Supported);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DiskCacheInvalidatesOnLoadOrderOrPinMismatchAndCorruptFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "story-tree-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var tree = SampleTree();
            var fp1 = StoryManagerTreeCache.Fingerprint(new[] { "Fallout4.esm" }, "a15900bc");
            var fpLoadOrderChanged = StoryManagerTreeCache.Fingerprint(new[] { "Fallout4.esm", "Mod.esp" }, "a15900bc");
            var fpPinChanged = StoryManagerTreeCache.Fingerprint(new[] { "Fallout4.esm", "Mod.esp" }, "deadbeef");
            int liveCalls = 0;

            Assert.NotNull(StoryManagerTreeCache.Resolve(dir, fp1, () => { liveCalls++; return tree; }));
            Assert.NotNull(StoryManagerTreeCache.Resolve(dir, fpLoadOrderChanged, () => { liveCalls++; return tree; }));
            Assert.NotNull(StoryManagerTreeCache.Resolve(dir, fpPinChanged, () => { liveCalls++; return tree; }));
            Assert.Equal(3, liveCalls);

            File.WriteAllBytes(Path.Combine(dir, StoryManagerTreeCache.FileName), new byte[] { 1, 2, 3 });
            Assert.NotNull(StoryManagerTreeCache.Resolve(dir, fpPinChanged, () => { liveCalls++; return tree; }));
            Assert.Equal(4, liveCalls);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DiskCacheInvalidatesWhenPluginFileSizeOrTimestampChanges()
    {
        var dir = Path.Combine(Path.GetTempPath(), "story-tree-stat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var pluginPath = Path.Combine(dir, "Mod.esp");
            File.WriteAllBytes(pluginPath, new byte[16]);
            var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(pluginPath, t1);
            var fp1 = StoryManagerTreeCache.Fingerprint(new[] { StoryManagerTreeCache.StatPlugin("Mod.esp", pluginPath) }, "a15900bc");

            File.WriteAllBytes(pluginPath, new byte[32]);
            File.SetLastWriteTimeUtc(pluginPath, t1);
            var fpSizeChanged = StoryManagerTreeCache.Fingerprint(new[] { StoryManagerTreeCache.StatPlugin("Mod.esp", pluginPath) }, "a15900bc");

            File.SetLastWriteTimeUtc(pluginPath, t1.AddSeconds(5));
            var fpTimeChanged = StoryManagerTreeCache.Fingerprint(new[] { StoryManagerTreeCache.StatPlugin("Mod.esp", pluginPath) }, "a15900bc");

            Assert.NotEqual(fp1, fpSizeChanged);
            Assert.NotEqual(fpSizeChanged, fpTimeChanged);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CorruptOversizedCountsDecodeAsNullWithoutAllocating()
    {
        var bytes = StoryManagerTreeCache.Encode(new StoryManagerTree(Array.Empty<StoryTreeNode>(), Array.Empty<int>()), "fp");
        Assert.NotNull(StoryManagerTreeCache.Decode(bytes, "fp"));
        BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, bytes.Length - sizeof(int));
        Assert.Null(StoryManagerTreeCache.Decode(bytes, "fp"));
    }

    [Fact]
    public void PendingStoryEventBufferPreservesOrderAndClearsLatentTokens()
    {
        var buffer = new PendingStoryEventBuffer();
        Assert.True(buffer.TryEnqueue(true, "000100:Fallout4.esm", new[] { PapyrusValue.FromInt(7) }, token: 42));
        Assert.True(buffer.TryEnqueue(false, "OnLocationChange", Array.Empty<PapyrusValue>()));
        Assert.Equal(2, buffer.Count);

        var drained = buffer.TakeAll();
        Assert.Equal(0, buffer.Count);
        Assert.Equal(2, drained.Count);
        Assert.True(drained[0].IsScript);
        Assert.Equal("000100:Fallout4.esm", drained[0].NameOrKeyword);
        Assert.Equal(42, drained[0].Token);
        Assert.False(drained[1].IsScript);
        Assert.Equal("OnLocationChange", drained[1].NameOrKeyword);

        Assert.True(buffer.TryEnqueue(true, "000200:Fallout4.esm", Array.Empty<PapyrusValue>(), token: 99));
        Assert.True(buffer.TryEnqueue(false, "OnKillActor", Array.Empty<PapyrusValue>(), token: 0));
        var tokens = buffer.ClearLatentTokens();
        Assert.Equal(0, buffer.Count);
        Assert.Equal(new long[] { 99 }, tokens);
    }
}
