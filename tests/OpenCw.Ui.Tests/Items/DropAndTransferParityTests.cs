using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class DropAndTransferParityTests
{
    private sealed class StubContainerRules : IContainerRules
    {
        public string Title => "Footlocker";
        public string PlayerListHeader => "INVENTORY";
        public ContainerMode Mode { get; set; } = ContainerMode.Loot;
        public double CarryLimit { get; set; } = 100;
        public int Revision { get; set; }
        public int PlayerStacksReads { get; private set; }
        public List<ContainerStack> Container { get; } = new();
        public List<ContainerStack> Player { get; } = new();
        public List<(string Id, int Count)> Transfers { get; } = new();
        public Action<string, int>? OnTransfer { get; set; }

        public IReadOnlyList<ContainerStack> ContainerStacks => Container;

        public IReadOnlyList<ContainerStack> PlayerStacks
        {
            get
            {
                PlayerStacksReads++;
                return Player;
            }
        }

        public string Refusal(ContainerSide side, string itemId, int count)
        {
            var list = side == ContainerSide.Container ? Container : Player;
            var stack = list.FirstOrDefault(s => s.Id == itemId);
            return stack is null || stack.Count < count ? "Not enough" : string.Empty;
        }

        public int Chance(ContainerSide side, string itemId) => 100;

        public int Chance(ContainerSide side, string itemId, int count) => 100;

        public ContainerTransferResult Transfer(ContainerSide side, string itemId, int count)
        {
            var source = side == ContainerSide.Container ? Container : Player;
            var target = side == ContainerSide.Container ? Player : Container;
            var idx = source.FindIndex(s => s.Id == itemId);
            if (idx < 0 || source[idx].Count < count)
                return new ContainerTransferResult(TransferStatus.Refused, "Not enough");
            var stack = source[idx];
            if (stack.Count == count) source.RemoveAt(idx);
            else source[idx] = stack with { Count = stack.Count - count };
            target.Add(stack with { Count = count });
            Transfers.Add((itemId, count));
            Revision++;
            OnTransfer?.Invoke(itemId, count);
            return new ContainerTransferResult(TransferStatus.Done);
        }
    }

    [Fact]
    public void DropClampBacksOffFromWallHitByWallBackoffMeters()
    {
        var (x, y, z) = DropPlacement.ClampToObstruction(1.0, 1.5, 2.0, 1.45, 1.5, 2.0);

        Assert.Equal(1.30, x, 6);
        Assert.Equal(1.5, y, 6);
        Assert.Equal(2.0, z, 6);
    }

    [Fact]
    public void DropClampNeverGoesBehindOriginWhenWallIsCloserThanBackoff()
    {
        var (x, y, z) = DropPlacement.ClampToObstruction(2.0, 1.0, -3.0, 2.05, 1.0, -3.0);

        Assert.Equal(2.0, x, 6);
        Assert.Equal(1.0, y, 6);
        Assert.Equal(-3.0, z, 6);
    }

    [Fact]
    public void DropClampPreservesDiagonalDirectionAndHandlesDegenerateRay()
    {
        var (x, y, z) = DropPlacement.ClampToObstruction(0, 0, 0, 0.3, 0, 0.4);
        Assert.Equal(0.21, x, 6);
        Assert.Equal(0.0, y, 6);
        Assert.Equal(0.28, z, 6);

        var same = DropPlacement.ClampToObstruction(5, 2, 1, 5, 2, 1);
        Assert.Equal((5.0, 2.0, 1.0), same);
    }

    [Fact]
    public void ContainerSortCyclesThroughNameWeightValueAndValuePerWeight()
    {
        var rules = new StubContainerRules();
        rules.Container.Add(new ContainerStack("c", "Lead Pipe", 1, Weight: 10.0, Value: 20));
        rules.Container.Add(new ContainerStack("a", "Gold Watch", 1, Weight: 0.5, Value: 50));
        rules.Container.Add(new ContainerStack("b", "Heavy Armor", 1, Weight: 20.0, Value: 100));
        var ctrl = new ContainerController(rules);

        Assert.Equal(ContainerSortOrder.Name, ctrl.SortOrder);
        Assert.Equal(new[] { "Gold Watch", "Heavy Armor", "Lead Pipe" }, ctrl.RowsOf(ContainerSide.Container).Select(r => r.Name));

        Assert.True(ctrl.Handle(MenuInputAction.Sort));
        Assert.Equal(ContainerSortOrder.Weight, ctrl.SortOrder);
        Assert.Equal(new[] { "Heavy Armor", "Lead Pipe", "Gold Watch" }, ctrl.RowsOf(ContainerSide.Container).Select(r => r.Name));

        Assert.True(ctrl.Handle(MenuInputAction.Sort));
        Assert.Equal(ContainerSortOrder.Value, ctrl.SortOrder);
        Assert.Equal(new[] { "Heavy Armor", "Gold Watch", "Lead Pipe" }, ctrl.RowsOf(ContainerSide.Container).Select(r => r.Name));

        Assert.True(ctrl.Handle(MenuInputAction.Sort));
        Assert.Equal(ContainerSortOrder.ValuePerWeight, ctrl.SortOrder);
        Assert.Equal(new[] { "Gold Watch", "Heavy Armor", "Lead Pipe" }, ctrl.RowsOf(ContainerSide.Container).Select(r => r.Name));

        Assert.True(ctrl.Handle(MenuInputAction.Sort));
        Assert.Equal(ContainerSortOrder.Name, ctrl.SortOrder);
        Assert.Equal(new[] { "Gold Watch", "Heavy Armor", "Lead Pipe" }, ctrl.RowsOf(ContainerSide.Container).Select(r => r.Name));
    }

    [Fact]
    public void StealModeMarksContainerRowsOnlyAndArtShowsConciseWeightAndValue()
    {
        var rules = new StubContainerRules { Mode = ContainerMode.Steal };
        rules.Container.Add(new ContainerStack("s", "Stimpak", 2, Weight: 0.1, Value: 48));
        rules.Player.Add(new ContainerStack("p", "Purified Water", 1, Weight: 0.5, Value: 20));
        var ctrl = new ContainerController(rules);

        var containerRow = Assert.Single(ctrl.RowsOf(ContainerSide.Container));
        var playerRow = Assert.Single(ctrl.RowsOf(ContainerSide.Player));

        Assert.True(containerRow.Stolen);
        Assert.False(playerRow.Stolen);
        Assert.Equal("$ Stimpak x 2", ContainerController.TextOf(containerRow));
        Assert.Equal("Purified Water", ContainerController.TextOf(playerRow));
        Assert.Equal("W 0.1  V 48", ContainerController.ColumnText(containerRow));
        Assert.Equal("$ Stimpak (2)", ContainerArt.EntryText(containerRow));
        Assert.Equal("Purified Water", ContainerArt.EntryText(playerRow));
        Assert.Equal("Plain", ContainerArt.EntryText(new ContainerRow(ContainerSide.Player, "x", "Plain", 1)));
    }

    [Fact]
    public void TakeAllReFindsLiveStacksAcrossMidLoopMutations()
    {
        var rules = new StubContainerRules();
        rules.Container.Add(new ContainerStack("a", "Ammo", 3));
        rules.Container.Add(new ContainerStack("b", "Bottle", 5));
        rules.Container.Add(new ContainerStack("c", "Cap", 4));
        rules.Container.Add(new ContainerStack("d", "Duct Tape", 2));
        rules.OnTransfer = (id, _) =>
        {
            if (id != "a") return;
            var bIdx = rules.Container.FindIndex(s => s.Id == "b");
            if (bIdx >= 0) rules.Container[bIdx] = rules.Container[bIdx] with { Count = 2 };
            rules.Container.RemoveAll(s => s.Id == "c");
        };
        var ctrl = new ContainerController(rules);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Empty(rules.Container);
        Assert.Equal(new[] { ("a", 3), ("b", 2), ("d", 2) }, rules.Transfers);
    }

    [Fact]
    public void PlayerWeightReusesValuePerRevisionAndRecomputesOnBump()
    {
        var rules = new StubContainerRules();
        rules.Player.Add(new ContainerStack("p", "Pipe Pistol", 1, Weight: 3.5, Value: 50));
        var ctrl = new ContainerController(rules);
        var readsBefore = rules.PlayerStacksReads;

        var first = ctrl.PlayerWeight;
        var second = ctrl.PlayerWeight;
        var third = ctrl.PlayerWeight;

        Assert.Equal(3.5, first, 6);
        Assert.Equal(3.5, second, 6);
        Assert.Equal(3.5, third, 6);
        Assert.Equal(readsBefore + 1, rules.PlayerStacksReads);

        rules.Player.Add(new ContainerStack("q", "Stimpak", 2, Weight: 0.5, Value: 48));
        rules.Revision++;

        Assert.Equal(4.5, ctrl.PlayerWeight, 6);
        Assert.Equal(readsBefore + 2, rules.PlayerStacksReads);
    }

    [Fact]
    public void RefreshKeyDetectsEveryRelevantUiStateChange()
    {
        var rules = new StubContainerRules();
        rules.Container.Add(new ContainerStack("a", "Alpha", 10, Weight: 1, Value: 5));
        rules.Container.Add(new ContainerStack("b", "Beta", 1, Weight: 2, Value: 10));
        rules.Player.Add(new ContainerStack("p", "Pack", 1, Weight: 1, Value: 5));
        var ctrl = new ContainerController(rules);

        var k0 = ctrl.RefreshKey(0, 0, 1280, 720, false);
        Assert.Equal(k0, ctrl.RefreshKey(0, 0, 1280, 720, false));
        Assert.NotEqual(k0, ctrl.RefreshKey(1, 0, 1280, 720, false));
        Assert.NotEqual(k0, ctrl.RefreshKey(0, 1, 1280, 720, false));
        Assert.NotEqual(k0, ctrl.RefreshKey(0, 0, 1920, 720, false));
        Assert.NotEqual(k0, ctrl.RefreshKey(0, 0, 1280, 1080, false));
        Assert.NotEqual(k0, ctrl.RefreshKey(0, 0, 1280, 720, true));

        ctrl.Handle(MenuInputAction.Sort);
        var kSort = ctrl.RefreshKey(0, 0, 1280, 720, false);
        Assert.NotEqual(k0, kSort);

        ctrl.Handle(MenuInputAction.Up);
        var kSel = ctrl.RefreshKey(0, 0, 1280, 720, false);
        Assert.NotEqual(kSort, kSel);

        ctrl.Handle(MenuInputAction.Right);
        var kSide = ctrl.RefreshKey(0, 0, 1280, 720, false);
        Assert.NotEqual(kSel, kSide);

        rules.Revision++;
        Assert.NotEqual(kSide, ctrl.RefreshKey(0, 0, 1280, 720, false));
    }
}
