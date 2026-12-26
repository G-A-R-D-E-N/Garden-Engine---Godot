using System;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class QuestAliasActiveSlotCacheTests
{
    [Fact]
    public void ActiveSlotsForRebuildIncludesQuestsLoadedWhileResolvingAnExternalAlias()
    {
        const string first = "000800:Test.esm", second = "000801:Test.esm", target = "000900:Test.esm";
        var resolver = new QuestAliasResolver(quest => quest == first
            ? [new AliasFillDef(first, 1, true, target), new AliasFillDef(first, 2, false, "", second, 3)]
            : [new AliasFillDef(second, 3, true, target)], fill => fill.Target);
        Assert.Equal(target, resolver.Resolve(first, 1));

        Assert.Contains((second, 3), resolver.ActiveSlotsFor(target));
    }

    [Fact]
    public void ActiveSlotsForOmitsAnAliasClearedWhileHoldingItsReference()
    {
        const string quest = "000800:Test.esm", target = "000900:Test.esm";
        var resolver = new QuestAliasResolver(_ => [new AliasFillDef(quest, 1, true, target)], fill => fill.Target);
        Assert.Equal(target, resolver.Resolve(quest, 1));
        resolver.OnReferenceHeld = _ => resolver.Clear(quest, 1);

        Assert.Empty(resolver.ActiveSlotsFor(target));
    }

    [Fact]
    public void ActiveSlotsForReturnsWhenHoldingAReferenceInvalidatesTheIndex()
    {
        const string quest = "000800:Test.esm", target = "000900:Test.esm";
        var resolver = new QuestAliasResolver(_ => [new AliasFillDef(quest, 1, true, target)], fill => fill.Target);
        Assert.Equal(target, resolver.Resolve(quest, 1));
        int held = 0;
        resolver.OnReferenceHeld = _ =>
        {
            if (++held > 10) throw new InvalidOperationException("Index rebuild did not finish");
            resolver.InvalidateActiveSlots();
        };

        Assert.Contains((quest, 1), resolver.ActiveSlotsFor(target));
    }

    [Fact]
    public void ActiveSlotsForDoesNotCacheARebuildThatLoadsAnotherQuest()
    {
        const string first = "000800:Test.esm", second = "000801:Test.esm", target = "000900:Test.esm";
        int calls = 0;
        QuestAliasResolver resolver = null!;
        resolver = new QuestAliasResolver(quest => [new AliasFillDef(quest, 1, true, target)], fill =>
        {
            if (++calls == 3) resolver.Resolve(second, 1);
            return fill.Target;
        });
        resolver.Resolve(first, 1);
        resolver.OnReferenceHeld = _ => resolver.InvalidateActiveSlots();

        Assert.Contains((first, 1), resolver.ActiveSlotsFor(target));
        resolver.OnReferenceHeld = null;
        int previousCalls = calls;
        Assert.Contains((second, 1), resolver.ActiveSlotsFor(target));
        Assert.True(calls > previousCalls);
    }

    [Fact]
    public void ActiveSlotsForRebuildsWithHoldAfterNonHoldingLookupWithinTtl()
    {
        const string quest = "000800:Test.esm", target = "000900:Test.esm";
        long now = 1000;
        var resolver = new QuestAliasResolver(_ => [new AliasFillDef(quest, 1, true, target)], fill => fill.Target)
        {
            TickCountMs = () => now,
        };
        Assert.Equal(target, resolver.Inspect(quest, 1));
        int held = 0;
        resolver.OnReferenceHeld = _ => held++;

        Assert.Contains((quest, 1), resolver.ActiveSlotsFor(target, hold: false));
        Assert.Equal(0, held);

        Assert.Contains((quest, 1), resolver.ActiveSlotsFor(target, hold: true));
        Assert.Equal(1, held);

        Assert.Contains((quest, 1), resolver.ActiveSlotsFor(target, hold: true));
        Assert.Equal(1, held);
    }

    [Fact]
    public void ActiveSlotsForFallbackRebuildAfterInvalidationDoesNotMarkCacheHeld()
    {
        const string quest = "000800:Test.esm", target = "000900:Test.esm";
        long now = 1000;
        var resolver = new QuestAliasResolver(_ => [new AliasFillDef(quest, 1, true, target)], fill => fill.Target)
        {
            TickCountMs = () => now,
        };
        Assert.Equal(target, resolver.Inspect(quest, 1));
        int held = 0;
        resolver.OnReferenceHeld = _ =>
        {
            if (++held == 1)
                resolver.InvalidateActiveSlots();
        };

        Assert.Contains((quest, 1), resolver.ActiveSlotsFor(target, hold: true));
        Assert.Equal(1, held);

        Assert.Contains((quest, 1), resolver.ActiveSlotsFor(target, hold: true));
        Assert.Equal(2, held);

        Assert.Contains((quest, 1), resolver.ActiveSlotsFor(target, hold: true));
        Assert.Equal(2, held);
    }
}
