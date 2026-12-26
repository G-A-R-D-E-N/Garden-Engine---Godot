using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;
using PlacedRefFlags = OpenCommonwealth.Services.PlacedRefFlags;
using PlacedStartsDead = OpenCommonwealth.Services.PlacedStartsDead;

namespace OpenCw.Ui.Tests;

public sealed class PlayerInteractionReactionTests : IDisposable
{
    const string Book = "000200:a.esm";
    const string Owner = "react-owner";
    const string Item = "react-item";

    readonly List<CrimeEvent> _reactions = [];

    public PlayerInteractionReactionTests() =>
        CrimeReactions.Witnessed = crime => { if (crime.Ref.StartsWith("react-", StringComparison.Ordinal)) _reactions.Add(crime); };

    public void Dispose()
    {
        CrimeReactions.Witnessed = null;
        InventoryActions.BookReader = null;
    }

    [Fact]
    public void Only_a_placed_actor_with_the_starts_dead_flag_starts_dead()
    {
        var bit = PlacedRefFlags.Applicable("ACHR", "NPC_").Single(flag => flag.Name == PlacedRefFlags.StartsDead).Bit;

        Assert.True(PlacedStartsDead.Of("ACHR", 1u << bit));
        Assert.False(PlacedStartsDead.Of("ACHR", 0u));
        Assert.False(PlacedStartsDead.Of("ACHR", null));
        Assert.False(PlacedStartsDead.Of("REFR", 1u << bit));
    }

    [Fact]
    public void A_carried_book_can_be_read_from_the_inventory_and_is_kept()
    {
        var reader = new FakeRecordReader();
        reader.Add(Book, "BOOK", name: "Magazine");
        var items = new PlayerItems();
        items.Add(Book, 1);
        var weapons = new WeaponController(items);
        var binding = new InventoryEquipBinding(
            new InventoryEquipDependencies(items, new PlayerEquipment(), weapons, new WeaponInventoryHost(weapons, items, _ => null)),
            new InventoryEquipRecords(new RecordItems(reader), reader));
        var inventory = binding.NewModel();
        inventory.SetCategory("Misc");
        inventory.View.SelectVisible(0);
        var opened = new List<string>();
        InventoryActions.BookReader = id => { opened.Add(id); return true; };

        var command = new InventoryListView(inventory).CurrentActions().Single(action => action.Label == "Read").Execute(inventory)!;

        Assert.True(binding.Handle(command)!.Done);
        Assert.Equal(Book, Assert.Single(opened));
        Assert.Equal(1, items.CountOf(Book));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Harvesting_an_owned_plant_reacts_only_when_witnessed(bool watched, int expected)
    {
        var harvest = new FloraHarvestHandler(new HarvestedPlants(), new PlayerItems(), _ => new FloraProduce(Item, null, null),
            (_, _) => [new InventoryStack(Item, 1)], _ => false, Ledger(watched));

        harvest.ActivateTarget(new ActivationTarget("react-plant", Item, "Flora", new HashSet<string>(), 1, Owner));

        Assert.Equal(expected, _reactions.Count);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Picking_up_an_owned_item_reacts_only_when_witnessed(bool watched, int expected)
    {
        var pickup = new ItemPickup(new PlayerItems(), _ => false, _ => { }, crimes: Ledger(watched));

        pickup.ActivateTarget(new ActivationTarget("react-ref", Item, "MiscItem", new HashSet<string>(), 1, Owner));

        Assert.Equal(expected, _reactions.Count);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Taking_from_an_owned_container_reacts_only_when_witnessed(bool watched, int expected)
    {
        var records = new StubContainerRecords((_, _) => new("Crate", true, false, [new(Item, 1)], Owner));
        var inventory = PlacedContainerInventory.Open("react-crate", "base", records, new ContainerLedger(), new PlayerItems(), out _, crimes: Ledger(watched))!;

        var taken = inventory.Transfer(ContainerSide.Container, Item, 1);
        Assert.Equal(TransferStatus.Done, taken.Status);
        Assert.True(taken.Stolen);
        Assert.Equal(expected, _reactions.Count);
    }

    [Fact]
    public void A_caught_pickpocket_reacts_once_against_the_victim_and_a_clean_one_does_not()
    {
        var ledger = Ledger(false);
        var target = new PickpocketTarget(0, 0, true, false, false, false, false);
        RecordContainerRules Pick(int roll)
        {
            var context = new PickpocketContext(new PickpocketSettings(), 5, 5, new StubItemRecords(id => new(id, "MISC", id, 10, 1)), target, true, () => roll, Crimes: ledger);
            var inventory = ActorInventory.OpenPickpocket("react-victim", "base", new StubActorRecords((_, _) => new("Vic", false, [new(Item, 3)], true)), new ContainerLedger(), new TradeParty(new PlayerItems(), "00000f:fo4.esm", _ => 1), context, out _)!;
            return new RecordContainerRules(inventory, new StubItemRecords(_ => null), crimes: ledger);
        }

        Assert.Equal(TransferStatus.Done, Pick(0).Transfer(ContainerSide.Container, Item, 1).Status);
        Assert.Empty(_reactions);

        Assert.Equal(TransferStatus.Caught, Pick(99).Transfer(ContainerSide.Container, Item, 1).Status);
        var crime = Assert.Single(_reactions);
        Assert.Equal(CrimeKind.Pickpocket, crime.Kind);
        Assert.Equal("react-victim", crime.Ref);
    }

    [Theory]
    [InlineData(false, ActivationStatus.Handled, 1)]
    [InlineData(true, ActivationStatus.Blocked, 0)]
    public void A_book_that_cannot_be_taken_offers_no_take_and_stays_in_the_world(bool fixedInPlace, ActivationStatus expected, int taken)
    {
        var flags = fixedInPlace ? (byte)BookRecordReader.CannotBeTakenMask!.Value : (byte)0;
        var inner = new Taker();
        var request = new BookRequest("react-ref", Book, new BookContent("x", flags, 0, 0), () => default!);

        var result = new BookActivation(inner, new OneBook(request.Content), new NoHost())
            .ActivateTarget(new ActivationTarget("react-ref", Book, BookActivation.BaseType, new HashSet<string>()));

        Assert.Equal(!fixedInPlace, request.CanTake);
        Assert.Equal(expected, result.Status);
        Assert.Equal(taken, inner.Calls);
    }

    sealed class OneBook(BookContent content) : IBookSource
    {
        public BookContent? Read(string baseKey) => content;
    }

    sealed class NoHost : IBookHost
    {
        public bool Show(BookRequest request) => false;
    }

    sealed class Taker : IActivationHandler
    {
        public int Calls { get; private set; }

        public bool HandlesTarget(ActivationTarget target) => true;

        public ActivationResult ActivateTarget(ActivationTarget target)
        {
            Calls++;
            return new ActivationResult(ActivationStatus.Handled);
        }
    }

    static CrimeLedger Ledger(bool watched) => new()
    {
        Witnesses = watched ? new StubWitnessSource(new WitnessCandidate("guard", true, false, 1, 10, true, "faction")) : new StubWitnessSource(),
    };
}
