using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class QuickLootCommitTests
{
    private sealed class Rules(params ContainerStack[] stacks) : IContainerRules
    {
        public ContainerMode Mode => ContainerMode.Loot;
        public string Title => "Crate";
        public string PlayerListHeader => "";
        public double CarryLimit => 0;
        public int Revision { get; private set; }
        public List<ContainerStack> Container { get; } = [.. stacks];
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

    private static readonly ContainerStack Ammo = new("ammo", "10mm Round", 24), Stim = new("stim", "Stimpak", 2);

    [Fact]
    public void TakeShown_takes_the_highlighted_item_even_when_the_committed_inventory_is_ordered_differently()
    {
        var preview = new QuickLoot(new Rules(Ammo, Stim), "crate");
        preview.Fill(new QuickContainerModel());
        var committedRules = new Rules(Stim, Ammo);

        var take = new QuickLoot(committedRules, "crate").TakeShown(preview.ShownId(1), 1);

        Assert.Equal(TransferStatus.Done, take.Result.Status);
        Assert.Equal(Stim, take.Stack);
        Assert.Equal(Stim, Assert.Single(committedRules.Player));
        Assert.Equal(Ammo, Assert.Single(committedRules.Container));
    }

    [Theory]
    [InlineData("stim")]
    [InlineData(null)]
    public void TakeShown_refuses_visibly_and_moves_nothing_when_the_highlighted_item_is_gone(string? wanted)
    {
        var rules = new Rules(Ammo);
        var take = new QuickLoot(rules, "crate").TakeShown(wanted, 0);

        Assert.Equal(TransferStatus.Refused, take.Result.Status);
        Assert.Equal(ContainerController.UnavailableText, take.Result.Reason);
        Assert.Null(take.Stack);
        Assert.Empty(rules.Player);
    }

    [Theory]
    [InlineData("Stimpak", 1, "Stimpak added")]
    [InlineData("10mm Round", 24, "10mm Round (24) added")]
    public void The_pickup_toast_follows_the_fallout_4_item_added_format(string name, int count, string expected) =>
        Assert.Equal(expected, PickupToast.Text(name, count));

    [Fact]
    public void World_pickup_reports_the_item_added_text_and_carries_the_name_on_the_taken_event()
    {
        var items = new PlayerItems();
        var pickup = new ItemPickup(items, _ => true, _ => { }) { NameOf = id => id == "junk" ? "Junk" : null };
        ItemTaken? taken = null;
        pickup.Taken += t => taken = t;

        var result = pickup.ActivateTarget(new ActivationTarget("Ref:1", "junk", "MiscItem", new HashSet<string>(), 3));

        Assert.Equal("Junk (3) added", result.Detail);
        Assert.Equal("Junk", taken!.Name);
        Assert.Equal(3, items.CountOf("junk"));
        Assert.Equal("took 2", new ItemPickup(items, _ => true, _ => { }).ActivateTarget(new ActivationTarget("Ref:2", "junk", "MiscItem", new HashSet<string>(), 2)).Detail);
    }
}
