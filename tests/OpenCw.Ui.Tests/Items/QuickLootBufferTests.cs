using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests.Items;

public sealed class QuickLootBufferTests
{
    private sealed class BufferRules(string title, IEnumerable<ContainerStack> stacks) : IContainerRules
    {
        public ContainerMode Mode => ContainerMode.Loot;

        public string Title { get; } = title;

        public string PlayerListHeader => "";

        public double CarryLimit => 0;

        public int Revision { get; private set; }

        public List<ContainerStack> Container { get; } = stacks.ToList();

        public List<ContainerStack> Player { get; } = [];

        public IReadOnlyList<ContainerStack> ContainerStacks => Container;

        public IReadOnlyList<ContainerStack> PlayerStacks => Player;

        public string Refusal(ContainerSide from, string itemId, int count) => "";

        public int Chance(ContainerSide from, string itemId) => 0;

        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count)
        {
            var stack = Container.Single(s => s.Id == itemId);
            Container.Remove(stack);
            Player.Add(stack with { Count = count });
            Revision++;
            return new ContainerTransferResult(TransferStatus.Done);
        }
    }

    [Fact]
    public void Open_parses_trims_skips_blank_entries_and_moves_clamped_selection()
    {
        var rules = new BufferRules(
            "Toolbox",
            [
                new ContainerStack("wrench", "Wrench", 1),
                new ContainerStack("   ", "BlankId", 1),
                new ContainerStack("stimpak", "Stimpak", 1),
                new ContainerStack("empty", "ZeroCount", 0),
                new ContainerStack("caps", "Caps", 1),
            ]);
        var quick = new QuickLoot(rules, "toolbox");
        var model = new QuickContainerModel();

        Assert.True(quick.Fill(model));
        Assert.Equal("Toolbox", model.Name);
        Assert.Equal(3, model.Items.Count);
        Assert.Equal(["Wrench", "Stimpak", "Caps"], model.Items);
        Assert.Equal(0, model.Selected);

        model.Move(-1);
        Assert.Equal(0, model.Selected);
        model.Move(2);
        Assert.Equal(2, model.Selected);
        model.Move(5);
        Assert.Equal(2, model.Selected);

        var result = quick.Take(model.Selected, out string taken);
        Assert.Equal(TransferStatus.Done, result.Status);
        Assert.Equal("caps", taken);
        Assert.True(quick.Fill(model));
        Assert.Equal(2, model.Items.Count);
        Assert.Equal(["Wrench", "Stimpak"], model.Items);
        Assert.Equal(1, model.Selected);
    }

    [Fact]
    public void TakeAll_clear_empty_open_and_resolve_label_match_expected_behavior()
    {
        var emptyRules = new BufferRules("Empty", []);
        var emptyQuick = new QuickLoot(emptyRules, "empty");
        var model = new QuickContainerModel();
        Assert.True(emptyQuick.Fill(model));
        Assert.Empty(model.Items);
        Assert.Equal(TransferStatus.Refused, emptyQuick.Take(0, out _).Status);

        var crateRules = new BufferRules(
            "Crate",
            [
                new ContainerStack("ammo", "Ammo", 1),
                new ContainerStack("medx", "Med-X", 1),
            ]);
        var crateQuick = new QuickLoot(crateRules, "crate");
        Assert.True(crateQuick.Fill(model));
        var taken = new List<string>();
        while (!crateQuick.IsEmpty)
        {
            var res = crateQuick.Take(0, out string id);
            Assert.Equal(TransferStatus.Done, res.Status);
            taken.Add(id);
        }

        Assert.Equal(["ammo", "medx"], taken);
        Assert.True(crateQuick.Fill(model));
        Assert.Empty(model.Items);

        model.Set("Desk", ["Note"], 0);
        Assert.Single(model.Items);
        model.Set("Desk", [], 0);
        Assert.Empty(model.Items);
        Assert.Equal(0, model.Selected);

        Assert.Equal("Safe", QuickLoot.RowText(new ContainerStack("safe", "Safe", 1)));
        Assert.Equal("10mm Round x 12", QuickLoot.RowText(new ContainerStack("ammo", "10mm Round", 12)));
    }
}
