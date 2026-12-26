using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;

namespace OpenCw.Ui.Tests
{

public class ContainerControllerTests
{
    sealed class FakeRules : IContainerRules
    {
        public ContainerMode Mode { get; set; } = ContainerMode.Loot;

        public string Title { get; set; } = "Crate";

        public string PlayerListHeader { get; set; } = "Pack of Pebble";

        public double CarryLimit { get; set; } = 50;

        public int Revision { get; set; }

        public bool Throw { get; set; }

        public List<ContainerStack> Container { get; } = new()
        {
            new ContainerStack("a", "Alpha", 1),
            new ContainerStack("b", "Bulk", 12),
            new ContainerStack("w", "Whole", 30, 0, 0, true),
        };

        public List<ContainerStack> Player { get; } = new() { new ContainerStack("p", "Pebble", 2, 1.5, 4) };

        public Dictionary<string, string> Refusals { get; } = new();

        public HashSet<string> Watched { get; } = new();

        public List<(ContainerSide From, string Id, int Count)> Moves { get; } = new();

        public IReadOnlyList<ContainerStack> ContainerStacks => Container;

        public IReadOnlyList<ContainerStack> PlayerStacks => Player;

        public string Refusal(ContainerSide from, string itemId, int count) =>
            from == ContainerSide.Container && Refusals.TryGetValue(itemId, out var text) ? text : string.Empty;

        public int Chance(ContainerSide from, string itemId) => from == ContainerSide.Container ? 35 : 80;

        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count)
        {
            if (Throw) throw new InvalidOperationException("boom");
            Moves.Add((from, itemId, count));
            if (Watched.Contains(itemId)) return new ContainerTransferResult(TransferStatus.Caught);
            var source = from == ContainerSide.Container ? Container : Player;
            var target = from == ContainerSide.Container ? Player : Container;
            var index = source.FindIndex(stack => stack.Id == itemId);
            var stack = source[index];
            if (stack.Count == count) source.RemoveAt(index);
            else source[index] = stack with { Count = stack.Count - count };
            var existing = target.FindIndex(candidate => candidate.Id == itemId);
            if (existing < 0) target.Add(stack with { Count = count });
            else target[existing] = target[existing] with { Count = target[existing].Count + count };
            Revision++;
            return new ContainerTransferResult(TransferStatus.Done);
        }
    }

    static (ContainerController Ctrl, FakeRules Rules) Make(ContainerMode mode = ContainerMode.Loot)
    {
        var rules = new FakeRules { Mode = mode };
        return (new ContainerController(rules), rules);
    }

    static string[] Rows(ContainerController ctrl) => WorkshopTestHelpers.RowTexts(ctrl.List);

    static ContainerSide SideOf(ContainerController ctrl) => ctrl.Rows.Selected!.Side;

    static bool Picking(ContainerController ctrl) => ctrl.Hints.Any(hint => hint.Label == "$CANCEL");

    static int QuantityOf(ContainerController ctrl) =>
        ctrl.DetailLines.Select(line => System.Text.RegularExpressions.Regex.Match(line.Text, @"^Quantity (\d+) of \d+$")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).SingleOrDefault();

    [Fact]
    public void The_container_side_lists_stacks_with_counts_and_a_header_with_weight_and_limit()
    {
        var (ctrl, _) = Make();

        Assert.Equal(new[] { "Alpha", "Bulk x 12", "Whole x 30" }, Rows(ctrl));
        Assert.Equal("Crate", ctrl.Title);
        Assert.Equal("Loot | Weight 3 / 50", ctrl.Header);
        Assert.Equal("$TAKE", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);
        Assert.Equal("$TAKE ALL", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Favourite).Label);
        Assert.Equal("$EXIT", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Back).Label);
    }

    [Fact]
    public void Switching_sides_shows_the_pack_with_a_store_label_and_keeps_take_all()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal(ContainerSide.Player, SideOf(ctrl));
        Assert.Equal(new[] { "Pebble x 2" }, Rows(ctrl));
        Assert.Equal("$STORE", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);
        Assert.Equal("$TAKE ALL", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Favourite).Label);

        ctrl.Handle(MenuInputAction.Left);

        Assert.Equal(ContainerSide.Container, SideOf(ctrl));
    }

    [Theory]
    [InlineData("Mine-HDR")]
    [InlineData("")]
    public void The_pack_side_shows_the_rules_heading_in_the_detail_and_the_summary(string heading)
    {
        var ctrl = new ContainerController(new FakeRules { PlayerListHeader = heading });
        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal(ContainerSide.Player, SideOf(ctrl));
        Assert.Equal((heading, heading), (ctrl.DetailLines[0].Text, ctrl.Rows.Summary));
    }

    [Fact]
    public void A_single_item_moves_straight_across()
    {
        var (ctrl, rules) = Make();

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal((ContainerSide.Container, "a", 1), Assert.Single(rules.Moves));
        Assert.Equal(new[] { "Bulk x 12", "Whole x 30" }, Rows(ctrl));
        Assert.Contains(rules.Player, stack => stack.Id == "a");
    }

    [Fact]
    public void A_big_stack_opens_the_quantity_picker_and_confirm_moves_that_many()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.True(Picking(ctrl));
        Assert.Equal(12, QuantityOf(ctrl));
        Assert.Empty(rules.Moves);

        ctrl.Handle(MenuInputAction.Left);
        ctrl.Handle(MenuInputAction.Left);
        ctrl.Handle(MenuInputAction.TabPrev);
        Assert.Equal(9, QuantityOf(ctrl));
        Assert.Contains(ctrl.DetailLines, line => line.Text == "Quantity 9 of 12");

        ctrl.Handle(MenuInputAction.Accept);

        Assert.False(Picking(ctrl));
        Assert.Equal((ContainerSide.Container, "b", 9), Assert.Single(rules.Moves));
        Assert.Equal(new[] { "Alpha", "Bulk x 3", "Whole x 30" }, Rows(ctrl));
    }

    [Fact]
    public void The_picker_card_follows_the_picked_stack_even_if_the_list_cursor_moves()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Rows.Select(0);

        var texts = ctrl.DetailLines.Select(line => line.Text).ToArray();
        Assert.Contains("Bulk", texts);
        Assert.Contains("Quantity 12 of 12", texts);
        Assert.DoesNotContain("Alpha", texts);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal((ContainerSide.Container, "b", 12), Assert.Single(rules.Moves));
    }

    [Fact]
    public void The_picker_stops_at_one_and_at_what_the_stack_holds()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);

        foreach (var _ in new int[6]) ctrl.Handle(MenuInputAction.TabPrev);
        foreach (var _ in new int[12]) ctrl.Handle(MenuInputAction.Left);
        Assert.Equal(1, QuantityOf(ctrl));

        foreach (var _ in new int[20]) ctrl.Handle(MenuInputAction.TabNext);
        Assert.Equal(12, QuantityOf(ctrl));
    }

    [Fact]
    public void Back_in_the_picker_cancels_without_moving_anything()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Back);

        Assert.False(Picking(ctrl));
        Assert.False(ctrl.IsFinished);
        Assert.Empty(rules.Moves);
    }

    [Fact]
    public void A_move_whole_stack_item_skips_the_picker_and_moves_everything()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.False(Picking(ctrl));
        Assert.Equal((ContainerSide.Container, "w", 30), Assert.Single(rules.Moves));
    }

    [Fact]
    public void Take_all_moves_everything_and_reports_the_first_refusal()
    {
        var (ctrl, rules) = Make();
        rules.Refusals["b"] = "Too heavy.";

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(new[] { "a", "w" }, rules.Moves.Select(move => move.Id).ToArray());
        Assert.Equal(new[] { "Bulk x 12" }, Rows(ctrl));
        Assert.Equal("Too heavy.", ctrl.Message);
    }

    [Fact]
    public void Take_all_raises_TookAll_once_only_when_something_moved_and_nothing_was_refused()
    {
        var (ctrl, rules) = Make();
        var raised = 0;
        ctrl.TookAll += () => raised++;
        rules.Refusals["b"] = "Too heavy.";

        ctrl.Handle(MenuInputAction.Favourite);
        Assert.Equal(0, raised);

        rules.Refusals.Clear();
        ctrl.Handle(MenuInputAction.Favourite);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Take_all_hands_focus_to_the_pack_when_the_container_empties()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(ContainerSide.Player, SideOf(ctrl));
        Assert.Contains("Pebble x 2", Rows(ctrl));
    }

    [Fact]
    public void Take_all_takes_from_the_container_while_the_pack_side_is_focused()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Right);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(new[] { "a", "b", "w" }, rules.Moves.Select(move => move.Id).ToArray());
    }

    [Fact]
    public void The_trigger_actions_switch_sides_like_the_real_LT_and_RT()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.PageUp);
        Assert.Equal(ContainerSide.Player, SideOf(ctrl));

        ctrl.Handle(MenuInputAction.PageDown);
        Assert.Equal(ContainerSide.Container, SideOf(ctrl));
    }

    [Fact]
    public void Being_caught_ends_the_menu_with_the_caught_outcome()
    {
        var (ctrl, rules) = Make(ContainerMode.Pickpocket);
        rules.Watched.Add("a");
        var results = new List<bool>();
        ctrl.Finished += results.Add;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.True(ctrl.IsFinished);
        Assert.Equal(ContainerOutcome.Caught, ctrl.Outcome);
        Assert.Equal(new[] { false }, results);
        Assert.False(ctrl.Handle(MenuInputAction.Down));
    }

    [Fact]
    public void Being_caught_during_take_all_stops_the_rest()
    {
        var (ctrl, rules) = Make(ContainerMode.Steal);
        rules.Watched.Add("b");

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(ContainerOutcome.Caught, ctrl.Outcome);
        Assert.Contains(rules.Container, stack => stack.Id == "w");
        Assert.Equal(new[] { "a", "b" }, rules.Moves.Select(move => move.Id).ToArray());
    }

    [Fact]
    public void Back_closes_the_menu_with_the_closed_outcome()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
        Assert.Equal(ContainerOutcome.Closed, ctrl.Outcome);
    }

    [Fact]
    public void A_steal_container_shows_the_owned_header_the_theft_warning_and_the_steal_words()
    {
        var (ctrl, _) = Make(ContainerMode.Steal);

        Assert.Equal("Steal (Owned) | Weight 3 / 50", ctrl.Header);
        Assert.Contains(ctrl.DetailLines, line => line.Text == ContainerController.TheftText && line.Tone == LineTone.Bad);
        Assert.Equal("$STEAL", ctrl.Verb);
        Assert.Equal("$TAKE ALL", ctrl.TakeAllLabel);
        Assert.Equal("$TAKE ALL", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Favourite).Label);
    }

    [Fact]
    public void A_loot_container_shows_no_theft_warning()
    {
        var (ctrl, _) = Make();

        Assert.DoesNotContain(ctrl.DetailLines, line => line.Text == ContainerController.TheftText);
    }

    [Fact]
    public void Pickpocket_shows_the_chance_for_the_selected_item_on_each_side()
    {
        var (ctrl, _) = Make(ContainerMode.Pickpocket);

        Assert.Contains(ctrl.DetailLines, line => line.Text == "35% to steal" && line.Tone == LineTone.Bad);

        ctrl.Handle(MenuInputAction.Right);

        Assert.Contains(ctrl.DetailLines, line => line.Text == "80% to place");
    }

    [Fact]
    public void Other_modes_show_no_chance_line()
    {
        var (ctrl, _) = Make();

        Assert.DoesNotContain(ctrl.DetailLines, line => line.Text.Contains("% to "));
    }

    [Fact]
    public void Carrying_more_than_the_limit_shows_over_encumbered()
    {
        var (ctrl, rules) = Make();
        rules.CarryLimit = 2;

        Assert.True(ctrl.IsOverEncumbered);
        Assert.Contains(ctrl.DetailLines, line => line.Text == ContainerController.OverText && line.Tone == LineTone.Bad);
    }

    [Fact]
    public void A_limit_of_zero_is_a_real_limit()
    {
        var (ctrl, rules) = Make();
        rules.CarryLimit = 0;

        Assert.True(ctrl.IsOverEncumbered);
        Assert.Equal("Loot | Weight 3 / 0", ctrl.Header);
    }

    [Fact]
    public void An_unknown_limit_never_over_encumbers()
    {
        var (ctrl, rules) = Make();
        rules.CarryLimit = double.PositiveInfinity;

        Assert.False(ctrl.IsOverEncumbered);
        Assert.Equal("Loot | Weight 3", ctrl.Header);
    }

    [Fact]
    public void A_rules_exception_becomes_a_refusal_and_leaves_the_rows_alone()
    {
        var (ctrl, rules) = Make();
        rules.Throw = true;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(ContainerController.UnavailableText, ctrl.Message);
        Assert.Equal(new[] { "Alpha", "Bulk x 12", "Whole x 30" }, Rows(ctrl));
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void A_revision_change_refreshes_the_rows_on_the_next_tick()
    {
        var (ctrl, rules) = Make();
        rules.Container.RemoveAt(0);
        rules.Revision++;

        ctrl.Tick(0.1);

        Assert.Equal(new[] { "Bulk x 12", "Whole x 30" }, Rows(ctrl));
    }

    [Fact]
    public void Ordering_a_stack_that_has_vanished_says_the_inventory_changed()
    {
        var (ctrl, rules) = Make();
        rules.Container.RemoveAt(0);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(ContainerController.ChangedText, ctrl.Message);
        Assert.Empty(rules.Moves);
        Assert.Equal(new[] { "Bulk x 12", "Whole x 30" }, Rows(ctrl));
    }

    [Fact]
    public void The_mode_words_cover_the_reload_and_power_armour_modes()
    {
        var (reload, _) = Make(ContainerMode.Reload);

        Assert.Equal("$UNLOAD", reload.Verb);
        Assert.Equal("$UNLOAD ALL", reload.TakeAllLabel);
        Assert.Equal("Power armor", ContainerController.ModeWord(ContainerMode.PowerArmor));
    }

    [Theory]
    [InlineData(ContainerMode.Loot, "Loot")]
    [InlineData(ContainerMode.Steal, "Steal")]
    [InlineData(ContainerMode.Pickpocket, "Pickpocket")]
    [InlineData(ContainerMode.Teammate, "Teammate")]
    [InlineData(ContainerMode.PowerArmor, "Power armor")]
    [InlineData(ContainerMode.Reload, "Reload")]
    [InlineData(ContainerMode.Workbench, "Workbench")]
    public void ModeWord_names_every_container_mode(ContainerMode mode, string expected)
    {
        Assert.Equal(expected, ContainerController.ModeWord(mode));
    }
}

public class InventoryActionsTests
{
    sealed class Host : IInventoryHost
    {
        public bool WeaponOk = true;
        public bool ApplyOk = true;
        public Dictionary<string, IReadOnlyList<ConsumableEffect>> Effects = new();
        public List<string> Equipped = new();
        public int Unequips;
        public List<DroppedItem> Drops = new();
        public int SpawnLimit = int.MaxValue;
        public List<string> Applied = new();

        public bool EquipWeapon(string id, ItemState state) { if (WeaponOk) Equipped.Add(id); return WeaponOk; }
        public void UnequipWeapon() => Unequips++;
        public bool SpawnDrop(DroppedItem drop)
        {
            if (Drops.Count >= SpawnLimit) return false;
            Drops.Add(drop);
            return true;
        }
        public IReadOnlyList<ConsumableEffect>? EffectsOf(string id) => Effects.GetValueOrDefault(id);
        public bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> effects) { if (ApplyOk) Applied.Add(id); return ApplyOk; }
    }

    static readonly ItemState Modded = new(new[] { "mod_a" });

    const string Rifle = "000001:Test.esm", Pistol = "000002:Test.esm", Helmet = "000003:Test.esm", Hat = "000004:Test.esm",
        Chest = "000005:Test.esm", Stimpak = "000006:Test.esm", Junk = "000007:Test.esm", Steel = "000008:Test.esm", Mystery = "000009:Test.esm";

    static (InventoryActions Actions, PlayerItems Items, PlayerEquipment Equipment, Host Host, FakeRecordReader Reader) Make()
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Rifle");
        reader.Add(Pistol, "WEAP", name: "Pistol");
        reader.Add(Helmet, "ARMO", name: "Helmet").Scalars["ARMO\\FirstPersonFlags"] = "1";
        reader.Add(Hat, "ARMO", name: "Hat").Scalars["ARMO\\FirstPersonFlags"] = "3";
        reader.Add(Chest, "ARMO", name: "Chest").Scalars["ARMO\\FirstPersonFlags"] = "4";
        reader.Add(Stimpak, "ALCH", name: "Stimpak");
        reader.Add(Junk, "MISC", name: "Junk");
        reader.Add(Steel, "CMPO", name: "Steel");
        reader.Add(Mystery, "ARMO", name: "Mystery");
        var items = new PlayerItems();
        var equipment = new PlayerEquipment();
        var host = new Host();
        return (new InventoryActions(items, new RecordItems(reader), reader, equipment, host), items, equipment, host, reader);
    }

    [Fact]
    public void EquipWeaponGoesThroughHostAndRecordsEquipment()
    {
        var (actions, items, equipment, host, _) = Make();
        items.Add(Rifle, Modded, 1);
        Assert.True(actions.Equip(Rifle).Done);
        Assert.Equal(new[] { Rifle }, host.Equipped);
        Assert.Equal(new EquippedWeapon(Rifle, Modded), equipment.Weapon);
    }

    [Fact]
    public void EquipWeaponRefusedByHostLeavesEquipmentAlone()
    {
        var (actions, items, equipment, host, _) = Make();
        items.Add(Rifle, 1);
        host.WeaponOk = false;
        Assert.False(actions.Equip(Rifle).Done);
        Assert.Null(equipment.Weapon);
    }

    [Fact]
    public void EquipNotCarriedOrNotEquippableIsRefused()
    {
        var (actions, items, equipment, _, _) = Make();
        Assert.False(actions.Equip(Rifle).Done);
        items.Add(Stimpak, 1);
        Assert.False(actions.Equip(Stimpak).Done);
        Assert.Null(equipment.Weapon);
    }

    [Fact]
    public void SecondWeaponReplacesTheFirst()
    {
        var (actions, items, equipment, _, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Pistol, 1);
        actions.Equip(Rifle);
        actions.Equip(Pistol);
        Assert.Equal(Pistol, equipment.Weapon!.Id);
    }

    [Fact]
    public void ExplicitStatePicksThatInstance()
    {
        var (actions, items, equipment, _, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Rifle, Modded, 1);
        Assert.True(actions.Equip(Rifle, Modded).Done);
        Assert.Equal(Modded, equipment.Weapon!.State);
    }

    [Fact]
    public void ArmorWithOverlappingMaskDisplacesWornPiece()
    {
        var (actions, items, equipment, _, _) = Make();
        foreach (var id in new[] { Helmet, Hat, Chest }) items.Add(id, 1);
        actions.Equip(Helmet);
        actions.Equip(Chest);
        Assert.Equal(new[] { Helmet, Chest }, equipment.Armor.Select(a => a.Id).Order().ToArray());
        actions.Equip(Hat);
        Assert.Equal(new[] { Hat, Chest }, equipment.Armor.Select(a => a.Id).Order().ToArray());
    }

    [Fact]
    public void ArmorWithoutReadableMaskIsRefused()
    {
        var (actions, items, equipment, _, _) = Make();
        items.Add(Mystery, 1);
        Assert.False(actions.Equip(Mystery).Done);
        Assert.Empty(equipment.Armor);
    }

    [Fact]
    public void UnequipWeaponCallsHostAndArmorRemovesEntry()
    {
        var (actions, items, equipment, host, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Helmet, 1);
        actions.Equip(Rifle);
        actions.Equip(Helmet);
        Assert.True(actions.Unequip(Rifle).Done);
        Assert.Equal(1, host.Unequips);
        Assert.Null(equipment.Weapon);
        Assert.True(actions.Unequip(Helmet).Done);
        Assert.Empty(equipment.Armor);
        Assert.False(actions.Unequip(Helmet).Done);
    }

    [Fact]
    public void UseConsumesOneCopyAndAppliesEffects()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Stimpak, 2);
        host.Effects[Stimpak] = new[] { new ConsumableEffect("heal", 50, 0) };
        Assert.True(actions.Use(Stimpak).Done);
        Assert.Equal(1, items.CountOf(Stimpak));
        Assert.Equal(new[] { Stimpak }, host.Applied);
    }

    [Fact]
    public void UseWithUnreadableEffectsDoesNotConsume()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Stimpak, 1);
        Assert.False(actions.Use(Stimpak).Done);
        Assert.Equal(1, items.CountOf(Stimpak));
        Assert.Empty(host.Applied);
    }

    [Fact]
    public void UseWithEmptyEffectListConsumes()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Stimpak, 1);
        host.Effects[Stimpak] = Array.Empty<ConsumableEffect>();
        Assert.True(actions.Use(Stimpak).Done);
        Assert.Equal(0, items.CountOf(Stimpak));
    }

    [Fact]
    public void UseRejectedByHostKeepsTheItem()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Stimpak, 1);
        host.Effects[Stimpak] = new[] { new ConsumableEffect("heal", 50, 0) };
        host.ApplyOk = false;
        Assert.False(actions.Use(Stimpak).Done);
        Assert.Equal(1, items.CountOf(Stimpak));
    }

    [Fact]
    public void UseOnNonAlchIsRefused()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Junk, 1);
        host.Effects[Junk] = new[] { new ConsumableEffect("x", 1, 0) };
        Assert.False(actions.Use(Junk).Done);
        Assert.Equal(1, items.CountOf(Junk));
    }

    [Fact]
    public void DropSpawnsPickupableRefAndRemovesFromStore()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Junk, 5);
        Assert.True(actions.Drop(Junk, 3).Done);
        Assert.Equal(2, items.CountOf(Junk));
        var drop = Assert.Single(host.Drops);
        Assert.Equal(new DroppedItem(Junk, "MiscItem", ItemState.Plain, 3), drop);
        var pickedUp = new PlayerItems();
        var target = new ActivationTarget("ref", drop.Id, drop.BaseType, new HashSet<string>(), drop.Count);
        var pickup = new ItemPickup(pickedUp, _ => true, _ => { });
        Assert.True(pickup.HandlesTarget(target));
        pickup.ActivateTarget(target);
        Assert.Equal(3, pickedUp.CountOf(Junk));
    }

    [Fact]
    public void DropBaseTypesAreAllPickupable()
    {
        foreach (var signature in ItemRecordTypes.Core)
            Assert.Contains(PlayerInventoryItems.BaseTypeOf(signature), ItemPickup.ItemBaseTypes);
        Assert.Null(PlayerInventoryItems.BaseTypeOf("CMPO"));
        Assert.Null(PlayerInventoryItems.BaseTypeOf("LIGH"));
    }

    [Fact]
    public void DropOfUnpickableSignatureIsRefusedAndKeepsItem()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Steel, 4);
        Assert.False(actions.Drop(Steel, 1).Done);
        Assert.Equal(4, items.CountOf(Steel));
        Assert.Empty(host.Drops);
    }

    [Fact]
    public void DropMoreThanHeldIsRefusedWithoutPartialRemoval()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Junk, 2);
        Assert.False(actions.Drop(Junk, 3).Done);
        Assert.Equal(2, items.CountOf(Junk));
        Assert.Empty(host.Drops);
        Assert.False(actions.Drop(Junk, 0).Done);
    }

    [Fact]
    public void DropNeverTakesTheEquippedCopy()
    {
        var (actions, items, equipment, host, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Rifle, Modded, 1);
        actions.Equip(Rifle, Modded);
        Assert.True(actions.Drop(Rifle, 1).Done);
        Assert.Equal(1, items.CountOf(Rifle, Modded));
        Assert.Equal(ItemState.Plain, Assert.Single(host.Drops).State);
        Assert.NotNull(equipment.Weapon);
        Assert.Equal(Modded, equipment.Weapon!.State);
    }

    [Fact]
    public void DropOfTheOnlyEquippedCopyUnequipsItFirst()
    {
        var (actions, items, equipment, host, _) = Make();
        items.Add(Rifle, 1);
        actions.Equip(Rifle);
        Assert.Equal("not enough to drop", actions.Drop(Rifle, 2).Message);
        Assert.NotNull(equipment.Weapon);
        var result = actions.Drop(Rifle, 1);
        Assert.True(result.Done);
        Assert.Equal(0, items.CountOf(Rifle));
        Assert.Single(host.Drops);
        Assert.Null(equipment.Weapon);
    }

    [Fact]
    public void DropRefusedByTheHostKeepsTheItemCarried()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Junk, 3);
        host.SpawnLimit = 0;
        var result = actions.Drop(Junk, 2);
        Assert.False(result.Done);
        Assert.Equal("cannot be placed here", result.Message);
        Assert.Equal(3, items.CountOf(Junk));
    }

    [Fact]
    public void DropStopsAtTheFirstCopyTheHostCannotPlace()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Rifle, Modded, 1);
        host.SpawnLimit = 1;
        var result = actions.Drop(Rifle, 2);
        Assert.True(result.Done);
        Assert.Equal("dropped 1", result.Message);
        Assert.Equal(0, items.CountOf(Rifle, ItemState.Plain));
        Assert.Equal(1, items.CountOf(Rifle, Modded));
    }

    [Fact]
    public void DroppedModdedCopyKeepsItsStateWhenPickedUpAgain()
    {
        var (actions, items, _, host, _) = Make();
        var damaged = Modded.WithCondition(0.5);
        items.Add(Rifle, damaged, 1);
        Assert.True(actions.Drop(Rifle, 1).Done);
        var drop = Assert.Single(host.Drops);
        var states = new DroppedItemStates();
        var token = states.Remember(drop.State);
        var pickedUp = new PlayerItems();
        var pickup = new ItemPickup(pickedUp, _ => true, _ => { }, dropped: states);
        pickup.ActivateTarget(new ActivationTarget(token, drop.Id, drop.BaseType, new HashSet<string>(), drop.Count));
        Assert.Equal(1, pickedUp.CountOf(Rifle, damaged));
        pickup.ActivateTarget(new ActivationTarget(token, drop.Id, drop.BaseType, new HashSet<string>(), drop.Count));
        Assert.Equal(1, pickedUp.CountOf(Rifle, ItemState.Plain));
    }

    [Fact]
    public void PickingUpADroppedRefDoesNotMarkItTakenInTheLedger()
    {
        var states = new DroppedItemStates();
        var token = states.Remember(ItemState.Plain);
        var ledger = new ContainerLedger();
        var pickup = new ItemPickup(new PlayerItems(), _ => true, _ => { }, ledger, states);
        pickup.ActivateTarget(new ActivationTarget(token, Junk, "MiscItem", new HashSet<string>(), 1));
        pickup.ActivateTarget(new ActivationTarget("Ref:placed", Junk, "MiscItem", new HashSet<string>(), 1));
        Assert.False(ledger.IsTaken(token));
        Assert.True(ledger.IsTaken("Ref:placed"));
    }

    [Fact]
    public void PlainDropsLeaveNoStateBehindAndTokensAreUnique()
    {
        var states = new DroppedItemStates();
        var first = states.Remember(ItemState.Plain);
        var second = states.Remember(Modded);
        Assert.NotEqual(first, second);
        Assert.StartsWith(DroppedItemStates.TokenPrefix, first, StringComparison.Ordinal);
        Assert.Null(states.Take(first));
        Assert.Equal(Modded, states.Take(second));
        Assert.Null(states.Take(second));
    }

    [Fact]
    public void DropKeepsInstanceStateOfModdedCopies()
    {
        var (actions, items, _, host, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Rifle, Modded, 1);
        Assert.True(actions.Drop(Rifle, 2).Done);
        Assert.Equal(new[] { ItemState.Plain, Modded }, host.Drops.Select(d => d.State).ToArray());
        Assert.Equal(0, items.CountOf(Rifle));
    }

    [Fact]
    public void ApplyRoutesEveryInventoryEventKind()
    {
        var (actions, items, equipment, host, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Stimpak, 1);
        items.Add(Junk, 2);
        host.Effects[Stimpak] = Array.Empty<ConsumableEffect>();
        Assert.True(actions.Apply(new InventoryEvent(InventoryEventKind.Equip, Rifle)).Done);
        Assert.True(actions.Apply(new InventoryEvent(InventoryEventKind.Use, Stimpak)).Done);
        Assert.True(actions.Apply(new InventoryEvent(InventoryEventKind.Drop, Junk, 2)).Done);
        Assert.True(actions.Apply(new InventoryEvent(InventoryEventKind.Unequip, Rifle)).Done);
        Assert.False(actions.Apply(new InventoryEvent(InventoryEventKind.AssignFavourite, Rifle, 1, 1)).Done);
        Assert.Null(equipment.Weapon);
    }

    [Fact]
    public void ReconcileDropsEquipmentThatLeftTheInventory()
    {
        var (actions, items, equipment, _, _) = Make();
        items.Add(Rifle, 1);
        items.Add(Helmet, 1);
        actions.Equip(Rifle);
        actions.Equip(Helmet);
        items.Remove(Rifle, 1);
        items.Remove(Helmet, 1);
        equipment.Reconcile(items);
        Assert.Null(equipment.Weapon);
        Assert.Empty(equipment.Armor);
    }

    [Fact]
    public void PipBoyListShowsEquipUseFlagsAndFiltersByCategory()
    {
        var (actions, items, equipment, host, reader) = Make();
        foreach (var id in new[] { Rifle, Helmet, Stimpak, Junk }) items.Add(id, 1);
        host.Effects[Stimpak] = Array.Empty<ConsumableEffect>();
        actions.Equip(Rifle);
        var built = PlayerInventoryItems.Build(items.Stacks, new RecordItems(reader), equipment, reader, id => host.EffectsOf(id) is not null);
        var rifle = built.Single(i => i.Id == Rifle);
        Assert.True(rifle.Equipped);
        Assert.True(rifle.Equippable);
        Assert.Equal("Weapon", rifle.EquipSlot);
        Assert.False(built.Single(i => i.Id == Helmet).Equipped);
        Assert.True(built.Single(i => i.Id == Helmet).Equippable);
        Assert.True(built.Single(i => i.Id == Stimpak).Usable);
        Assert.False(built.Single(i => i.Id == Junk).Equippable);

        var model = new InventoryModel(built);
        Assert.Equal(new[] { "Aid", "Apparel", "Misc", "Weapons" }, model.Categories.Order().ToArray());
        model.SetCategory("Weapons");
        Assert.Equal(new[] { Rifle }, model.View.Visible.Select(i => i.Id).ToArray());
        model.SetCategory("Aid");
        Assert.Equal(new[] { Stimpak }, model.View.Visible.Select(i => i.Id).ToArray());
        model.SetCategory(null);
        Assert.Equal(4, model.View.Visible.Count);
    }

    [Fact]
    public void UsableStaysFalseWhenEffectsAreUnreadable()
    {
        var (_, items, equipment, host, reader) = Make();
        items.Add(Stimpak, 1);
        var built = PlayerInventoryItems.Build(items.Stacks, new RecordItems(reader), equipment, reader, id => host.EffectsOf(id) is not null);
        Assert.False(built.Single().Usable);
    }

    [Fact]
    public void SyncAfterActionKeepsCategoryFilterAndDropsStaleFavourites()
    {
        var (actions, items, equipment, _, reader) = Make();
        items.Add(Junk, 1);
        items.Add(Rifle, 1);
        var records = new RecordItems(reader);
        var model = new InventoryModel(PlayerInventoryItems.Build(items.Stacks, records, equipment, reader));
        model.SetCategory("Misc");
        model.Select(Junk);
        model.AssignFavourite(1);
        Assert.Equal(1, model.SlotOf(Junk));
        Assert.True(actions.Apply(model.Drop()!).Done);
        model.Sync(PlayerInventoryItems.Build(items.Stacks, records, equipment, reader));
        Assert.Equal(0, model.SlotOf(Junk));
        Assert.Equal("Misc", model.Category);
        Assert.Empty(model.View.Visible);
        model.SetCategory(null);
        Assert.Equal(new[] { Rifle }, model.View.Visible.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void BuildWithoutEquipmentOffersNoEquipOrUse()
    {
        var (_, items, _, _, reader) = Make();
        foreach (var id in new[] { Rifle, Helmet, Stimpak }) items.Add(id, 1);
        var built = PlayerInventoryItems.Build(items.Stacks, new RecordItems(reader));
        Assert.All(built, item => Assert.False(item.Equippable || item.Equipped || item.Usable));
    }

    [Fact]
    public void EquipIsCaseInsensitiveOnIds()
    {
        var (actions, items, equipment, _, _) = Make();
        items.Add(Rifle, 1);
        Assert.True(actions.Equip(Rifle.ToLowerInvariant()).Done);
        Assert.True(actions.Unequip(Rifle.ToUpperInvariant()).Done);
        Assert.Null(equipment.Weapon);
    }
}

public class PlayerFavouritesTests
{
    static readonly ItemState Modded = new(new[] { "mod_a" }, 0.4, 2, "Named");

    const string Rifle = "000001:Test.esm", Pistol = "000002:Test.esm", Stimpak = "000006:Test.esm";

    sealed class CaptureHost : IInventoryHost
    {
        public List<InventoryEvent> Events { get; } = new();

        public bool EquipWeapon(string id, ItemState state) => true;

        public void UnequipWeapon()
        {
        }

        public bool SpawnDrop(DroppedItem drop) => false;

        public IReadOnlyList<ConsumableEffect>? EffectsOf(string id) => null;

        public bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> effects) => false;
    }

    static (InventoryActions Actions, PlayerItems Items, PlayerEquipment Equipment, FakeRecordReader Reader) MakeActions()
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Rifle");
        reader.Add(Pistol, "WEAP", name: "Pistol");
        reader.Add(Stimpak, "ALCH", name: "Stimpak");
        var items = new PlayerItems();
        var equipment = new PlayerEquipment();
        var actions = new InventoryActions(items, new RecordItems(reader), reader, equipment, new CaptureHost());
        return (actions, items, equipment, reader);
    }

    [Fact]
    public void SectionsRoundTripPreservesModdedState()
    {
        var first = new PlayerFavourites();
        Assert.True(first.Assign(3, Rifle, Modded));
        Assert.True(first.Assign(7, Stimpak));
        var sections = first.Sections();
        var second = new PlayerFavourites();
        second.Apply(sections);
        Assert.Equal(Modded, second.At(3)?.State);
        Assert.Equal(Rifle, second.IdAt(3));
        Assert.Equal(ItemState.Plain, second.At(7)?.State);
        Assert.Equal(Stimpak, second.IdAt(7));
    }

    [Fact]
    public void AdapterSavePreservesExistingModdedState()
    {
        var favourites = new PlayerFavourites();
        favourites.Assign(2, Rifle, Modded);
        favourites.Assign(5, Pistol);
        var adapter = new PlayerFavouritesStoreAdapter(favourites);
        adapter.Save(new[] { "2:" + Rifle, "5:" + Pistol });
        Assert.Equal(Modded, favourites.At(2)?.State);
        Assert.Equal(ItemState.Plain, favourites.At(5)?.State);
    }

    [Fact]
    public void AdapterSaveMovingSlotPreservesModdedState()
    {
        var favourites = new PlayerFavourites();
        favourites.Assign(1, Rifle, Modded);
        var adapter = new PlayerFavouritesStoreAdapter(favourites);
        adapter.Save(new[] { "6:" + Rifle });
        Assert.Null(favourites.At(1));
        Assert.Equal(Modded, favourites.At(6)?.State);
        Assert.Equal(Rifle, favourites.IdAt(6));
    }

    [Fact]
    public void AdapterSaveUsesCarriedStateForNewAssignments()
    {
        var favourites = new PlayerFavourites();
        var adapter = new PlayerFavouritesStoreAdapter(favourites, id => id == Rifle ? Modded : ItemState.Plain);
        adapter.Save(new[] { "4:" + Rifle, "9:" + Pistol });
        Assert.Equal(Modded, favourites.At(4)?.State);
        Assert.Equal(ItemState.Plain, favourites.At(9)?.State);
    }

    [Fact]
    public void AdapterSaveDropsSlotsAbsentFromKeysAndKeepsCrossAssignments()
    {
        var favourites = new PlayerFavourites();
        favourites.Assign(1, Rifle, Modded);
        favourites.Assign(2, Pistol);
        favourites.Assign(6, Stimpak);
        var adapter = new PlayerFavouritesStoreAdapter(favourites);
        adapter.Save(adapter.Load().ToArray());
        Assert.Equal(Modded, favourites.At(1)?.State);
        Assert.Equal(Pistol, favourites.IdAt(2));
        Assert.Equal(Stimpak, favourites.IdAt(6));
        adapter.Save(new[] { "1:" + Rifle });
        Assert.Equal(Modded, favourites.At(1)?.State);
        Assert.Null(favourites.At(2));
        Assert.Null(favourites.At(6));
    }

    [Fact]
    public void OpenInventorySlotsStaySyncedWithLiveFavouritesAcrossSave()
    {
        var favourites = new PlayerFavourites();
        var adapter = new PlayerFavouritesStoreAdapter(favourites);
        var items = new[] { new InventoryItem(Rifle, "Rifle", "Weapons", 1, 10) { Equippable = true }, new InventoryItem(Pistol, "Pistol", "Weapons", 1, 10) { Equippable = true } };
        var model = new InventoryModel(items, store: adapter, favourites: favourites);
        favourites.Assign(4, Rifle, Modded);
        Assert.Equal(4, model.SlotOf(Rifle));
        Assert.Equal(Modded, favourites.At(4)?.State);
        Assert.True(model.Select(Rifle));
        Assert.NotNull(model.AssignFavourite(4));
        Assert.Equal(Modded, favourites.At(4)?.State);
        Assert.NotNull(model.AssignFavourite(9));
        Assert.Equal(Modded, favourites.At(9)?.State);
        Assert.Null(favourites.At(4));
        favourites.Assign(2, Pistol);
        Assert.Equal(2, model.SlotOf(Pistol));
        model.Sync(items);
        Assert.Equal(Rifle, favourites.IdAt(9));
        Assert.Equal(Pistol, favourites.IdAt(2));
        Assert.Equal(Modded, favourites.At(9)?.State);
    }

    [Fact]
    public void QuickUseEquipsModdedFavouriteWithItsState()
    {
        var (_, items, equipment, reader) = MakeActions();
        items.Add(Rifle, Modded, 1);
        var favourites = new PlayerFavourites();
        favourites.Assign(1, Rifle, Modded);
        var records = new RecordItems(reader);
        var weapons = new WeaponController(items);
        var host = new WeaponInventoryHost(weapons, items, _ => new WeaponInfo(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null)));
        var binding = new InventoryEquipBinding(
            new InventoryEquipDependencies(items, equipment, weapons, host),
            new InventoryEquipRecords(records, reader));
        var service = new FavouriteActionService(favourites, items, records, reader, () => equipment, () => binding, _ => null);
        var result = service.QuickUse(1);
        Assert.True(result.Done);
        Assert.Equal(new EquippedWeapon(Rifle, Modded), equipment.Weapon);
    }

    [Fact]
    public void QuickUseOnEmptySlotIsRefused()
    {
        var favourites = new PlayerFavourites();
        var reader = new FakeRecordReader();
        var service = new FavouriteActionService(favourites, new PlayerItems(), new RecordItems(reader), reader, () => null, () => null, _ => null);
        var result = service.QuickUse(3);
        Assert.False(result.Done);
        Assert.Equal("empty favourite slot", result.Message);
    }

    [Fact]
    public void ModdedItemAssignedFromInventoryAndCrossUsesItemIdAndState()
    {
        var (_, items, equipment, reader) = MakeActions();
        items.Add(Rifle, Modded, 1);
        var favourites = new PlayerFavourites();
        var records = new RecordItems(reader);
        var weapons = new WeaponController(items);
        var host = new WeaponInventoryHost(weapons, items, _ => new WeaponInfo(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null)));
        var binding = new InventoryEquipBinding(
            new InventoryEquipDependencies(items, equipment, weapons, host),
            new InventoryEquipRecords(records, reader));
        var model = binding.NewModel(new PlayerFavouritesStoreAdapter(favourites), favourites);
        var moddedRow = model.Items.Single(item => item.Id == Rifle && Modded.Equals(item.State));
        Assert.NotEqual(Rifle, moddedRow.RowKey);

        Assert.True(model.Select(moddedRow.RowKey));
        Assert.NotNull(model.AssignFavourite(2));
        Assert.Equal(Rifle, favourites.At(2)?.ItemId);
        Assert.Equal(Modded, favourites.At(2)?.State);
        Assert.Equal(2, model.SlotOf(moddedRow.RowKey));

        var service = new FavouriteActionService(favourites, items, records, reader, () => equipment, () => binding, _ => null);
        var entry = service.Entries()[1];
        Assert.NotNull(entry);
        Assert.Equal("Rifle", entry!.Name);
        Assert.True(entry.Available);

        var quick = service.QuickUse(2);
        Assert.True(quick.Done);
        Assert.Equal(new EquippedWeapon(Rifle, Modded), equipment.Weapon);

        Assert.True(service.AssignRowKey(5, moddedRow.RowKey));
        Assert.Equal(Rifle, favourites.At(5)?.ItemId);
        Assert.Equal(Modded, favourites.At(5)?.State);
    }

    [Fact]
    public void DepletedFavouriteAutoClearsAndThrowableEquipsSeparatelyFromPrimaryWeapon()
    {
        var (_, items, equipment, reader) = MakeActions();
        const string Grenade = "000077:Test.esm";
        reader.Add(Grenade, "WEAP", "FragGrenade", "Frag Grenade");
        items.Add(Rifle, 1);
        items.Add(Grenade, 2);
        var favourites = new PlayerFavourites();
        favourites.Assign(1, Rifle);
        favourites.Assign(2, Grenade);
        var records = new RecordItems(reader);
        var weapons = new WeaponController(items);
        WeaponInfo? InfoOf(string id) => id == Grenade
            ? new WeaponInfo(new WeaponCore(10, null, 0, 150, 0, 1000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 0, 0.5), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null))
            : new WeaponInfo(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));
        var host = new WeaponInventoryHost(weapons, items, InfoOf);
        var binding = new InventoryEquipBinding(new InventoryEquipDependencies(items, equipment, weapons, host), new InventoryEquipRecords(records, reader));
        var service = new FavouriteActionService(favourites, items, records, reader, () => equipment, () => binding, InfoOf);

        Assert.True(service.QuickUse(1).Done);
        Assert.True(service.QuickUse(2).Done);
        Assert.Equal(Rifle, equipment.Weapon?.Id);
        Assert.Equal(Grenade, equipment.Throwable?.Id);

        Assert.True(service.QuickUse(2).Done);
        Assert.Equal(Rifle, equipment.Weapon?.Id);
        Assert.Null(equipment.Throwable);

        items.Remove(Rifle, 1);
        items.Add(Rifle, Modded, 1);
        Assert.NotNull(service.Entries()[0]);
        Assert.Equal(Modded, favourites.At(1)?.State);

        items.Remove(Grenade, 2);
        Assert.Null(service.Entries()[1]);
        Assert.Null(favourites.At(2));
    }
}

public class InventoryEquipBindingTests
{
    [Fact]
    public void ReopeningBindingRestoresFavouriteSlots()
    {
        var fixture = new Fixture();
        var store = new InMemoryFavouriteStore();
        var first = fixture.Binding.NewModel(store);
        Assert.True(first.Select(Rifle));
        Assert.NotNull(first.AssignFavourite(3));
        var reopened = fixture.Binding.NewModel(store);
        Assert.Equal(3, reopened.SlotOf(Rifle));
    }

    [Fact]
    public void PlainAndModdedEntriesWithSameIdStayDistinctInModelSelectionFavouritesAndEquip()
    {
        var f = new Fixture();
        var modded = new ItemState(["000099:Test.esm"]);
        f.Items.Add(Pistol, modded, 1);
        var model = f.Binding.NewModel();

        var plainRow = model.Items.Single(item => item.Id == Pistol && item.State!.IsPlain);
        var moddedRow = model.Items.Single(item => item.Id == Pistol && modded.Equals(item.State));
        Assert.NotEqual(plainRow.RowKey, moddedRow.RowKey);

        Assert.True(model.Select(moddedRow.RowKey));
        Assert.Equal(moddedRow.RowKey, model.CurrentKey);

        var fav = model.AssignFavourite(2);
        Assert.NotNull(fav);
        Assert.Equal(modded, fav!.State);
        Assert.Equal(moddedRow.RowKey, model.ItemInSlot(2)?.RowKey);

        model.SetFavouritesOnly(true);
        Assert.Single(model.View.Visible);
        Assert.Equal(moddedRow.RowKey, model.View.Visible[0].RowKey);
        model.SetFavouritesOnly(false);

        var quick = model.QuickEquip(2);
        Assert.NotNull(quick);
        Assert.Equal(modded, quick!.State);

        var equipped = f.Binding.Handle(quick);
        Assert.True(equipped!.Done);
        Assert.Equal(modded, f.Weapons.Item);
        Assert.False(model.Items.Single(item => item.RowKey == plainRow.RowKey).Equipped);
        Assert.True(model.Items.Single(item => item.RowKey == moddedRow.RowKey).Equipped);

        var hits = model.Search(["pistol"]);
        Assert.Contains(hits, hit => hit.Key == plainRow.RowKey);
        Assert.Contains(hits, hit => hit.Key == moddedRow.RowKey);
    }

    const string Rifle = "000001:Test.esm", Pistol = "000002:Test.esm", Helmet = "000003:Test.esm", Hat = "000004:Test.esm",
        Chest = "000005:Test.esm", Stimpak = "000006:Test.esm", Junk = "000007:Test.esm", Gone = "000008:Test.esm";

    static readonly WeaponInfo Gun = new(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    sealed class Fixture
    {
        public readonly PlayerItems Items = new();
        public readonly PlayerEquipment Equipment = new();
        public readonly WeaponController Weapons;
        public readonly InventoryEquipBinding Binding;
        public readonly InventoryModel Model;

        public Fixture(bool lookupWorks = true, System.Func<DroppedItem, bool>? spawn = null)
        {
            var reader = new FakeRecordReader();
            reader.Add(Rifle, "WEAP", name: "Rifle");
            reader.Add(Pistol, "WEAP", name: "Pistol");
            reader.Add(Gone, "WEAP", name: "Gone");
            reader.Add(Helmet, "ARMO", name: "Helmet").Scalars[PlayerInventoryItems.ArmorMaskPath] = "1";
            reader.Add(Hat, "ARMO", name: "Hat").Scalars[PlayerInventoryItems.ArmorMaskPath] = "3";
            reader.Add(Chest, "ARMO", name: "Chest").Scalars[PlayerInventoryItems.ArmorMaskPath] = "4";
            reader.Add(Stimpak, "ALCH", name: "Stimpak");
            reader.Add(Junk, "MISC", name: "Junk");
            Items.Add(Rifle, 1);
            Items.Add(Pistol, 1);
            Items.Add(Gone, 1);
            Items.Add(Helmet, 1);
            Items.Add(Hat, 1);
            Items.Add(Chest, 1);
            Items.Add(Stimpak, 2);
            Items.Add(Junk, 3);
            Weapons = new WeaponController(Items);
            var host = new WeaponInventoryHost(Weapons, Items, id => lookupWorks && id != Gone ? Gun : null, new WeaponHostOptions(Spawn: spawn));
            Binding = new InventoryEquipBinding(new InventoryEquipDependencies(Items, Equipment, Weapons, host), new InventoryEquipRecords(new RecordItems(reader), reader));
            Model = Binding.NewModel();
        }

        public InventoryItem Row(string id) => Model.Items.Single(item => item.Id == id);
    }

    static InventoryEvent Equip(string id) => new(InventoryEventKind.Equip, id);

    static InventoryEvent Unequip(string id) => new(InventoryEventKind.Unequip, id);

    [Fact]
    public void WeaponsAndArmorAreEquippableAndOthersAreNot()
    {
        var f = new Fixture();
        Assert.True(f.Row(Rifle).Equippable);
        Assert.True(f.Row(Helmet).Equippable);
        Assert.False(f.Row(Stimpak).Equippable);
        Assert.False(f.Row(Junk).Equippable);
        Assert.DoesNotContain(f.Model.Items, item => item.Equipped);
    }

    [Fact]
    public void EquippingAWeaponPutsItInTheControllerAndMarksTheRow()
    {
        var f = new Fixture();
        var result = f.Binding.Handle(Equip(Rifle));
        Assert.True(result!.Done);
        Assert.Equal(Rifle, f.Weapons.WeaponKey);
        Assert.True(f.Row(Rifle).Equipped);
        Assert.False(f.Row(Pistol).Equipped);
    }

    [Fact]
    public void EquippingAnotherWeaponSwapsTheHeldWeapon()
    {
        var f = new Fixture();
        f.Binding.Handle(Equip(Rifle));
        f.Binding.Handle(Equip(Pistol));
        Assert.Equal(Pistol, f.Weapons.WeaponKey);
        Assert.False(f.Row(Rifle).Equipped);
        Assert.True(f.Row(Pistol).Equipped);
    }

    [Fact]
    public void UnequippingClearsTheControllerAndTheRow()
    {
        var f = new Fixture();
        f.Binding.Handle(Equip(Rifle));
        var result = f.Binding.Handle(Unequip(Rifle));
        Assert.True(result!.Done);
        Assert.Null(f.Weapons.WeaponKey);
        Assert.False(f.Row(Rifle).Equipped);
    }

    [Fact]
    public void AWeaponHeldBeforeThePipBoyOpenedShowsEquippedAndCanBeUnequipped()
    {
        var f = new Fixture();
        f.Weapons.Equip(Pistol, Gun);
        var model = f.Binding.NewModel();
        Assert.True(model.Items.Single(item => item.Id == Pistol).Equipped);
        Assert.True(f.Binding.Handle(Unequip(Pistol))!.Done);
        Assert.Null(f.Weapons.WeaponKey);
        Assert.False(model.Items.Single(item => item.Id == Pistol).Equipped);
    }

    [Fact]
    public void ReEquippingTheHeldWeaponKeepsItsClipAndAnotherWeaponAutoLoadsTheReturnedRounds()
    {
        var f = new Fixture();
        f.Weapons.Equip(Rifle, Gun, 12);
        f.Binding.Handle(Equip(Rifle));
        Assert.Equal(12, f.Weapons.Clip);
        Assert.Equal(0, f.Items.CountOf("AMMO1"));
        f.Binding.Handle(Equip(Pistol));
        Assert.Equal(12, f.Weapons.Clip);
        Assert.Equal(0, f.Items.CountOf("AMMO1"));
    }

    [Fact]
    public void ReEquippingTheSameIdWithAnotherStateReloadsTheReturnedRounds()
    {
        var f = new Fixture();
        var modded = new ItemState(new[] { "mod_a" });
        f.Items.Add(Rifle, modded, 1);
        f.Weapons.Equip(Rifle, Gun, 12);
        var host = new WeaponInventoryHost(f.Weapons, f.Items, _ => Gun);
        Assert.True(host.EquipWeapon(Rifle, modded));
        Assert.Equal(modded, f.Weapons.Item);
        Assert.Equal(12, f.Weapons.Clip);
        Assert.Equal(0, f.Items.CountOf("AMMO1"));
    }

    [Fact]
    public void LoadedRoundsGoBackToTheReserveWhenTheWeaponIsSwappedOrUnequipped()
    {
        var f = new Fixture();
        f.Items.Add("AMMO1", 5);
        f.Weapons.Equip(Rifle, Gun, 12);
        f.Binding.Handle(Equip(Pistol));
        Assert.Equal(17, f.Weapons.Clip);
        Assert.Equal(0, f.Items.CountOf("AMMO1"));
        f.Weapons.Equip(Pistol, Gun, 4);
        f.Binding.Handle(Unequip(Pistol));
        Assert.Equal(17, f.Items.CountOf("AMMO1"));
    }

    [Fact]
    public void ARefusedSwapKeepsTheLoadedRoundsInTheWeapon()
    {
        var f = new Fixture();
        f.Weapons.Equip(Rifle, Gun, 12);
        f.Binding.Handle(Equip(Gone));
        Assert.Equal(12, f.Weapons.Clip);
        Assert.Equal(0, f.Items.CountOf("AMMO1"));
    }

    [Fact]
    public void ADrawnWeaponStaysDrawnAcrossAnEquipSwap()
    {
        var f = new Fixture();
        f.Binding.Handle(Equip(Rifle));
        f.Weapons.Draw();
        f.Binding.Handle(Equip(Pistol));
        Assert.True(f.Weapons.IsDrawn);
    }

    [Fact]
    public void AWeaponWithNoReadableRecordIsRefusedAndStaysUnequipped()
    {
        var f = new Fixture();
        var result = f.Binding.Handle(Equip(Gone));
        Assert.False(result!.Done);
        Assert.Null(f.Weapons.WeaponKey);
        Assert.False(f.Row(Gone).Equipped);
    }

    [Fact]
    public void ArmorEquipDisplacesOverlappingArmorAndUnequipRemovesIt()
    {
        var f = new Fixture();
        Assert.True(f.Binding.Handle(Equip(Helmet))!.Done);
        Assert.True(f.Row(Helmet).Equipped);
        Assert.True(f.Binding.Handle(Equip(Hat))!.Done);
        Assert.False(f.Row(Helmet).Equipped);
        Assert.True(f.Row(Hat).Equipped);
        Assert.True(f.Binding.Handle(Equip(Chest))!.Done);
        Assert.True(f.Row(Hat).Equipped);
        Assert.True(f.Binding.Handle(Unequip(Hat))!.Done);
        Assert.False(f.Row(Hat).Equipped);
        Assert.True(f.Row(Chest).Equipped);
        Assert.Null(f.Weapons.WeaponKey);
    }

    [Fact]
    public void ItemsPickedUpInTheWorldShowInTheNextPipBoyAndArmorFromThemCanBeWorn()
    {
        var f = new Fixture();
        var pickup = new ItemPickup(f.Items, _ => true, _ => { });
        pickup.ActivateTarget(new ActivationTarget("000A05:Test.esm", Junk, "MiscItem", new HashSet<string>(), 4));
        pickup.ActivateTarget(new ActivationTarget("000A06:Test.esm", Chest, "Armor", new HashSet<string>(), 1));

        var model = f.Binding.NewModel();
        Assert.Equal((7, 2), (model.Items.Single(item => item.Id == Junk).Count, model.Items.Single(item => item.Id == Chest).Count));
        Assert.True(f.Binding.Handle(Equip(Chest))!.Done);
        Assert.True(model.Items.Single(item => item.Id == Chest).Equipped);
        Assert.Equal(2, f.Items.CountOf(Chest));
    }

    [Fact]
    public void FavouriteEventsAreNotRoutedAndAnUnreadableUseChangesNothing()
    {
        var f = new Fixture();
        Assert.Equal("effects unreadable", f.Binding.Handle(new InventoryEvent(InventoryEventKind.Use, Stimpak))!.Message);
        Assert.Null(f.Binding.Handle(new InventoryEvent(InventoryEventKind.AssignFavourite, Rifle, 1, 1)));
        Assert.Equal(3, f.Items.CountOf(Junk));
        Assert.Equal(2, f.Items.CountOf(Stimpak));
        Assert.Equal(3, f.Row(Junk).Count);
    }

    [Fact]
    public void DropIsRoutedAndWithoutAPlacingHostChangesNothing()
    {
        var f = new Fixture();
        var result = f.Binding.Handle(new InventoryEvent(InventoryEventKind.Drop, Junk, 3))!;
        Assert.False(result.Done);
        Assert.Equal("cannot be placed here", result.Message);
        Assert.Equal(3, f.Items.CountOf(Junk));
        Assert.Equal(3, f.Row(Junk).Count);
    }

    [Fact]
    public void DropThroughAPlacingHostRemovesTheStackAndUpdatesTheModel()
    {
        var placed = new List<DroppedItem>();
        var f = new Fixture(spawn: drop => { placed.Add(drop); return true; });
        Assert.True(f.Binding.Handle(new InventoryEvent(InventoryEventKind.Drop, Junk, 3))!.Done);
        Assert.Equal(new DroppedItem(Junk, "MiscItem", ItemState.Plain, 3), Assert.Single(placed));
        Assert.Equal(0, f.Items.CountOf(Junk));
        Assert.DoesNotContain(f.Model.Items, item => item.Id == Junk);
    }

    [Fact]
    public void AWeaponNoLongerCarriedIsNotShownEquipped()
    {
        var f = new Fixture();
        f.Binding.Handle(Equip(Rifle));
        f.Items.Remove(Rifle, 1);
        var model = f.Binding.NewModel();
        Assert.DoesNotContain(model.Items, item => item.Id == Rifle);
        Assert.Null(f.Equipment.Weapon);
        Assert.Null(f.Weapons.WeaponKey);
    }

    [Fact]
    public void TheTabsEquipActionRoundTripsThroughTheModel()
    {
        var f = new Fixture();
        Assert.True(f.Model.Select(Rifle));
        var command = f.Model.Equip();
        Assert.Equal(Equip(Rifle), command);
        f.Binding.Handle(command!);
        Assert.Null(f.Model.Equip());
        Assert.Equal(Unequip(Rifle), f.Model.Unequip());
    }
}

public sealed class ItemRecordTypesTests
{
    [Fact]
    public void FormTypeMatchesTheOldLiterals()
    {
        Assert.Equal("1346454871", ItemRecordTypes.FormType("WEAP"));
        Assert.Equal("1330467393", ItemRecordTypes.FormType("ARMO"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("WEA")]
    [InlineData("WEAPS")]
    public void FormTypeRejectsNonFourCharacterSignatures(string signature) =>
        Assert.Throws<ArgumentException>(() => ItemRecordTypes.FormType(signature));

    [Fact]
    public void EveryCoreSignatureHasAPickupBaseType()
    {
        foreach (var signature in ItemRecordTypes.Core)
            Assert.Contains(ItemRecordTypes.PickupBaseType(signature), ItemPickup.ItemBaseTypes);
        foreach (var signature in ItemRecordTypes.Extra)
            Assert.Null(ItemRecordTypes.PickupBaseType(signature));
    }

    [Fact]
    public void CategoryMapsFourTypesAndEverythingElseIsMisc()
    {
        Assert.Equal("Weapons", ItemRecordTypes.Category("WEAP"));
        Assert.Equal("Apparel", ItemRecordTypes.Category("ARMO"));
        Assert.Equal("Aid", ItemRecordTypes.Category("ALCH"));
        Assert.Equal("Ammo", ItemRecordTypes.Category("AMMO"));
        foreach (var signature in new[] { "NOTE", "MISC", "BOOK", "KEYM", "INGR", "LIGH", "CMPO", "COBJ", string.Empty })
            Assert.Equal("Misc", ItemRecordTypes.Category(signature));
        Assert.Equal("Misc", ItemRecordTypes.Category(null));
    }

    [Fact]
    public void ItemPickupHandlesTheTableBaseTypesAndTheHolotapeClassName()
    {
        Assert.Equal(
            new[] { "Ammunition", "Armor", "Book", "Holotape", "Ingestible", "Ingredient", "Key", "MiscItem", "Note", "Weapon" },
            ItemPickup.ItemBaseTypes.OrderBy(t => t, StringComparer.Ordinal));
        Assert.Same(ItemRecordTypes.PickupBaseTypes, ItemPickup.ItemBaseTypes);
        foreach (var signature in ItemRecordTypes.Core)
            Assert.Contains(ItemRecordTypes.PickupBaseType(signature)!, ItemRecordTypes.PickupBaseTypes);
    }

    [Fact]
    public void ConsumersAgreeWithTheTable()
    {
        foreach (var signature in ItemRecordTypes.Core.Concat(ItemRecordTypes.Extra))
        {
            Assert.Equal(ItemRecordTypes.Category(signature), PlayerInventoryItems.CategoryOf(signature));
            Assert.Equal(ItemRecordTypes.PickupBaseType(signature), PlayerInventoryItems.BaseTypeOf(signature));
        }
        Assert.Equal(
            ItemRecordTypes.Core.Concat(ItemRecordTypes.Extra).OrderBy(s => s, StringComparer.Ordinal),
            RecordItems.ItemSignatures.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void PickupSoundPathsFollowTheItemTableAndTheHolotapeAliasesNote()
    {
        foreach (var signature in ItemRecordTypes.Core)
            Assert.Equal(signature == "WEAP" ? "WEAP\\SoundPickUp" : signature + "\\PickUpSound", ItemRecordTypes.PickupSoundPath(signature));
        foreach (var signature in ItemRecordTypes.Extra.Append("COBJ"))
            Assert.Null(ItemRecordTypes.PickupSoundPath(signature));
        Assert.Null(ItemRecordTypes.PickupSoundPath(null));
        Assert.Equal(
            InteractionSoundMap.FieldPath(InteractionSound.Pickup, "Note"),
            InteractionSoundMap.FieldPath(InteractionSound.Pickup, ItemRecordTypes.HolotapeBaseType));
    }

    [Fact]
    public void PutDownSoundPathsFollowThePickupTableExceptMisc()
    {
        foreach (var signature in ItemRecordTypes.Core.Where(signature => signature != "MISC"))
            Assert.Equal(signature == "WEAP" ? "WEAP\\SoundPutDown" : signature + "\\PutDownSound", ItemRecordTypes.PutDownSoundPath(signature));
        Assert.Null(ItemRecordTypes.PutDownSoundPath("MISC"));
        foreach (var signature in ItemRecordTypes.Extra.Append("COBJ"))
            Assert.Null(ItemRecordTypes.PutDownSoundPath(signature));
        Assert.Null(ItemRecordTypes.PutDownSoundPath(null));
    }
}

public class RecordItemsTests
{
    [Fact]
    public void KeyRoundTripsAndRejectsBadText()
    {
        Assert.Equal("00000F:Fallout4.esm", RecordKey.Format("Fallout4.esm", 0xF));
        Assert.True(RecordKey.TryParse("00000F:Fallout4.esm", out var plugin, out var local));
        Assert.Equal(("Fallout4.esm", 0xFu), (plugin, local));
        Assert.True(RecordKey.TryParse("A:My:Mod.esp", out plugin, out _));
        Assert.Equal("My:Mod.esp", plugin);
        Assert.False(RecordKey.TryParse("Strength", out _, out _));
        Assert.False(RecordKey.TryParse("ZZ:Mod.esp", out _, out _));
        Assert.False(RecordKey.TryParse("0F:", out _, out _));
        Assert.False(RecordKey.TryParse(null, out _, out _));
    }

    [Fact]
    public void ReadsNameValueAndWeight()
    {
        var reader = new FakeRecordReader();
        var item = reader.Add("000001:a.esm", "ALCH", "Stimpak", "Stimpak");
        item.Scalars["ALCH\\Value"] = "48";
        item.Scalars["ALCH\\Weight"] = "0.5";

        var found = new RecordItems(reader).Find("000001:a.esm");

        Assert.Equal(new ItemRecord("000001:a.esm", "ALCH", "Stimpak", 48, 0.5), found);
    }

    [Fact]
    public void MissingScalarsStayUnknownAndNameFallsBackToEditorId()
    {
        var reader = new FakeRecordReader();
        reader.Add("000002:a.esm", "MISC", "Junk_Item");

        var found = new RecordItems(reader).Find("000002:a.esm");

        Assert.NotNull(found);
        Assert.Equal("Junk_Item", found!.Name);
        Assert.Null(found.Value);
        Assert.Null(found.Weight);
    }

    [Fact]
    public void IgnoresNonItemAndUnknownRecordsAndGarbageNumbers()
    {
        var reader = new FakeRecordReader();
        reader.Add("000003:a.esm", "NPC_", "Someone");
        reader.Add("000004:a.esm", "WEAP", "Gun").Scalars["WEAP\\Value"] = "lots";
        var items = new RecordItems(reader);

        Assert.Null(items.Find("000003:a.esm"));
        Assert.Null(items.Find("000009:a.esm"));
        Assert.Null(items.Find("000004:a.esm")!.Value);
    }

    [Fact]
    public void CachesEachLookup()
    {
        var reader = new FakeRecordReader();
        reader.Add("000005:a.esm", "AMMO", "Round");
        var items = new RecordItems(reader);

        items.Find("000005:a.esm");
        items.Find("000005:a.esm");
        items.Find("000008:a.esm");
        items.Find("000008:a.esm");

        Assert.Equal(2, reader.SignatureCalls);
    }

    [Fact]
    public void MiscValueAndWeightComeFromTheScalarRows()
    {
        var reader = new FakeRecordReader();
        var item = reader.Add("000001:a.esm", "MISC", "Cup", "Cup");
        item.Scalars["MISC\\Value"] = "12";
        item.Scalars["MISC\\Weight"] = "1.5";

        var found = new RecordItems(reader).Find("000001:a.esm");

        Assert.Equal((12, 1.5), (found!.Value, found.Weight));
    }

    [Fact]
    public void MiscBadWeightStaysUnknown()
    {
        var reader = new FakeRecordReader();
        var item = reader.Add("000001:a.esm", "MISC", "Typed");
        item.Scalars["MISC\\Value"] = "7";
        item.Scalars["MISC\\Weight"] = "NaN";

        var found = new RecordItems(reader).Find("000001:a.esm");

        Assert.Equal((7, null), (found!.Value, found.Weight));
    }

    [Fact]
    public void NoteValueAndWeightComeFromTheScalarRows()
    {
        var reader = new FakeRecordReader();
        var item = reader.Add("000001:a.esm", "NOTE", "Tape");
        item.Scalars["NOTE\\Value"] = "25";
        item.Scalars["NOTE\\Weight"] = "0.25";

        var found = new RecordItems(reader).Find("000001:a.esm");

        Assert.Equal((25, 0.25), (found!.Value, found.Weight));
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("2147483648", int.MaxValue)]
    [InlineData("4294967295", int.MaxValue)]
    [InlineData("18446744073709551615", int.MaxValue)]
    [InlineData("abc", null)]
    public void NoteValueAboveIntMaxValueIsClampedNotUnknown(string text, int? expected)
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "NOTE", "Tape").Scalars["NOTE\\Value"] = text;

        Assert.Equal(expected, new RecordItems(reader).Find("000001:a.esm")!.Value);
    }
}

public class ContainerControllerEdgeTests
{
    sealed class StubRules : IContainerRules
    {
        public ContainerMode Mode { get; set; } = ContainerMode.Loot;

        public string Title => "Crate";

        public string PlayerListHeader => "Pack";

        public double CarryLimit { get; set; } = double.PositiveInfinity;

        public int Revision { get; set; }

        public List<ContainerStack> Container { get; } = new();

        public List<ContainerStack> Player { get; } = new();

        public Dictionary<string, string?> Refusals { get; } = new();

        public bool RefusalThrows { get; set; }

        public Func<int> ChanceOf { get; set; } = () => 0;

        public Func<string, ContainerTransferResult?> TransferOf { get; set; } = _ => new ContainerTransferResult(TransferStatus.Done);

        public List<(ContainerSide From, string Id, int Count)> Moves { get; } = new();

        public IReadOnlyList<ContainerStack> ContainerStacks => Container;

        public IReadOnlyList<ContainerStack> PlayerStacks => Player;

        public string Refusal(ContainerSide from, string itemId, int count)
        {
            if (RefusalThrows) throw new InvalidOperationException("nope");
            return Refusals.GetValueOrDefault(itemId)!;
        }

        public int Chance(ContainerSide from, string itemId) => ChanceOf();

        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count)
        {
            Moves.Add((from, itemId, count));
            return TransferOf(itemId)!;
        }
    }

    static (ContainerController Ctrl, StubRules Rules) Make(ContainerMode mode = ContainerMode.Loot, params ContainerStack[] container)
    {
        var rules = new StubRules { Mode = mode };
        rules.Container.AddRange(container);
        return (new ContainerController(rules), rules);
    }

    static (string, LineTone)[] Lines(ContainerController ctrl) => ctrl.DetailLines.Select(line => (line.Text, line.Tone)).ToArray();

    [Theory]
    [InlineData(ContainerMode.Loot, ContainerSide.Container, "$TAKE")]
    [InlineData(ContainerMode.Loot, ContainerSide.Player, "$STORE")]
    [InlineData(ContainerMode.Teammate, ContainerSide.Container, "$TAKE")]
    [InlineData(ContainerMode.Steal, ContainerSide.Container, "$STEAL")]
    [InlineData(ContainerMode.Steal, ContainerSide.Player, "$STORE")]
    [InlineData(ContainerMode.Pickpocket, ContainerSide.Container, "$STEAL")]
    [InlineData(ContainerMode.Pickpocket, ContainerSide.Player, "$PLACE")]
    [InlineData(ContainerMode.Reload, ContainerSide.Container, "$UNLOAD")]
    [InlineData(ContainerMode.Reload, ContainerSide.Player, "$LOAD")]
    public void The_verb_follows_the_mode_and_the_side(ContainerMode mode, ContainerSide side, string expected)
    {
        var (ctrl, _) = Make(mode);
        if (side == ContainerSide.Player) ctrl.Handle(MenuInputAction.Right);

        Assert.Equal(expected, ctrl.Verb);
    }

    [Theory]
    [InlineData(ContainerMode.Loot, "$TAKE ALL")]
    [InlineData(ContainerMode.Workbench, "$TAKE ALL")]
    [InlineData(ContainerMode.Reload, "$UNLOAD ALL")]
    [InlineData(ContainerMode.Steal, "$TAKE ALL")]
    [InlineData(ContainerMode.Pickpocket, "$TAKE ALL")]
    public void The_take_all_label_follows_the_mode(ContainerMode mode, string expected)
    {
        Assert.Equal(expected, Make(mode).Ctrl.TakeAllLabel);
    }

    [Fact]
    public void A_stack_card_shows_count_weight_value_and_value_per_weight()
    {
        var (ctrl, _) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 2, 1.5, 4));

        Assert.Equal(
            new[]
            {
                ("Loot", LineTone.Heading),
                ("Axe", LineTone.Heading),
                ("Count 2, weight 1.5, value 4", LineTone.Normal),
                ("Value per weight 2.67", LineTone.Normal),
            },
            Lines(ctrl));
    }

    [Fact]
    public void A_weightless_stack_uses_its_value_as_the_value_per_weight()
    {
        var (ctrl, _) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 2, 0, 7));

        Assert.Equal(("Count 2, weight 0, value 7", LineTone.Normal), Lines(ctrl)[2]);
        Assert.Equal(("Value per weight 7", LineTone.Normal), Lines(ctrl)[3]);
    }

    [Fact]
    public void The_picker_card_shows_the_quantity_and_the_total_weight_and_value()
    {
        var (ctrl, _) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 8, 1.25, 3));
        ctrl.Handle(MenuInputAction.Accept);
        foreach (var _ in new int[5]) ctrl.Handle(MenuInputAction.Left);

        Assert.Equal(
            new[]
            {
                ("Loot", LineTone.Heading),
                ("Axe", LineTone.Heading),
                ("Count 8, weight 1.25, value 3", LineTone.Normal),
                ("Value per weight 2.4", LineTone.Normal),
                ("Quantity 3 of 8", LineTone.Heading),
                ("Total weight 3.75, value 9", LineTone.Normal),
            },
            Lines(ctrl));
    }

    static bool IsPicking(ContainerController ctrl) => ctrl.Hints.Any(h => h.Action == MenuInputAction.Back && h.Label == "$CANCEL") && ctrl.Hints.Count == 2;

    [Fact]
    public void A_stack_of_exactly_the_limit_moves_one_and_one_more_opens_the_picker()
    {
        var (five, fiveRules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", ContainerController.WholeStackLimit));
        var (six, sixRules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", ContainerController.WholeStackLimit + 1));

        five.Handle(MenuInputAction.Accept);
        six.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { (ContainerSide.Container, "x", 1) }, fiveRules.Moves);
        Assert.False(IsPicking(five));
        Assert.Empty(sixRules.Moves);
        Assert.True(IsPicking(six));
    }

    [Fact]
    public void The_picker_starts_at_the_stack_size_steps_by_one_and_by_a_twentieth_and_ignores_the_trigger_keys()
    {
        var steps = new[]
        {
            MenuInputAction.Down, MenuInputAction.Left, MenuInputAction.TabPrev, MenuInputAction.Up, MenuInputAction.Right,
            MenuInputAction.TabNext, MenuInputAction.TabNext, MenuInputAction.PageUp, MenuInputAction.PageDown,
        };
        var seen = new List<int>();
        for (var n = 1; n <= steps.Length; n++)
        {
            var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 40));
            ctrl.Handle(MenuInputAction.Accept);
            foreach (var action in steps.Take(n)) ctrl.Handle(action);
            ctrl.Handle(MenuInputAction.Accept);
            seen.Add(rules.Moves.Single().Item3);
        }

        Assert.Equal(new[] { 39, 38, 36, 37, 38, 40, 40, 40, 40 }, seen);
    }

    [Fact]
    public void The_picker_hints_are_accept_and_cancel_only()
    {
        var (ctrl, _) = Make(ContainerMode.Pickpocket, new ContainerStack("x", "Axe", 9));
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "$ACCEPT"), new MenuHint(MenuInputAction.Back, "$CANCEL") }, ctrl.Hints);
    }

    [Fact]
    public void Accepting_the_picker_moves_the_chosen_quantity()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 20));
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.TabPrev);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { (ContainerSide.Container, "x", 19) }, rules.Moves);
        Assert.False(IsPicking(ctrl));
    }

    [Fact]
    public void A_picked_stack_that_vanishes_is_reported_on_the_next_press()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 9));
        ctrl.Handle(MenuInputAction.Accept);
        rules.Container.Clear();

        Assert.True(ctrl.Handle(MenuInputAction.Up));

        Assert.False(IsPicking(ctrl));
        Assert.Equal(ContainerController.ChangedText, ctrl.Message);
        Assert.Empty(rules.Moves);
    }

    [Fact]
    public void A_picked_stack_that_vanishes_is_reported_on_the_next_tick()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 9));
        ctrl.Handle(MenuInputAction.Accept);
        rules.Container.Clear();
        rules.Revision++;

        ctrl.Tick(0.1);

        Assert.False(IsPicking(ctrl));
        Assert.Equal(ContainerController.ChangedText, ctrl.Message);
    }

    [Fact]
    public void An_emptied_container_hands_focus_to_the_pack_on_the_next_tick()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("a", "Alpha", 1));
        rules.Player.Add(new ContainerStack("p", "Pebble", 2));
        rules.Container.Clear();
        rules.Revision++;

        ctrl.Tick(0.1);

        Assert.Equal(new[] { "Pebble x 2" }, WorkshopTestHelpers.RowTexts(ctrl.List));
    }

    [Fact]
    public void Rows_show_a_short_count_from_ten_thousand_and_hide_blank_ids_and_empty_stacks()
    {
        var (ctrl, _) = Make(
            ContainerMode.Loot,
            new ContainerStack("a", "Alpha", 1),
            new ContainerStack("b", "Bulk", 9999),
            new ContainerStack("c", "Crate", 10000),
            new ContainerStack("d", "Dust", 12345),
            new ContainerStack(" ", "Blank", 3),
            new ContainerStack("e", "Empty", 0),
            new ContainerStack("f", "Negative", -2));

        Assert.Equal(new[] { "Alpha", "Bulk x 9999", "Crate x 10k", "Dust x 12.3k" }, WorkshopTestHelpers.RowTexts(ctrl.List));
    }

    [Fact]
    public void Nothing_on_either_side_says_empty_and_offers_only_close()
    {
        var (ctrl, rules) = Make();

        Assert.Equal(new[] { ("Loot", LineTone.Heading), (ContainerController.EmptyText, LineTone.Muted) }, Lines(ctrl));
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Back, "$EXIT") }, ctrl.Hints);
        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.Empty(rules.Moves);
    }

    [Fact]
    public void Carrying_exactly_the_limit_is_not_over_encumbered_and_one_more_unit_is()
    {
        var (ctrl, rules) = Make();
        rules.CarryLimit = 3;
        rules.Player.Add(new ContainerStack("p", "Pebble", 2, 1.5));
        Assert.False(ctrl.IsOverEncumbered);
        Assert.DoesNotContain(Lines(ctrl), line => line.Item1 == ContainerController.OverText);

        rules.Player[0] = rules.Player[0] with { Count = 3 };
        rules.Revision++;

        Assert.True(ctrl.IsOverEncumbered);
        Assert.Equal((ContainerController.OverText, LineTone.Bad), Lines(ctrl).Last());
    }

    [Fact]
    public void A_negative_count_adds_no_weight()
    {
        var (ctrl, rules) = Make();
        rules.Player.Add(new ContainerStack("p", "Pebble", -4, 2));
        rules.Player.Add(new ContainerStack("q", "Quartz", 1, 0.5));

        Assert.Equal(0.5, ctrl.PlayerWeight);
    }

    [Theory]
    [InlineData(ContainerMode.Steal, "Steal (Owned) | Weight 0 / 2.5")]
    [InlineData(ContainerMode.Pickpocket, "Pickpocket | Weight 0 / 2.5")]
    [InlineData(ContainerMode.Teammate, "Teammate | Weight 0 / 2.5")]
    public void The_header_marks_stolen_goods_and_formats_a_fractional_limit(ContainerMode mode, string expected)
    {
        var (ctrl, rules) = Make(mode);
        rules.CarryLimit = 2.5;

        Assert.Equal(expected, ctrl.Header);
    }

    [Theory]
    [InlineData(150, "100% to steal")]
    [InlineData(-5, "0% to steal")]
    [InlineData(0, "0% to steal")]
    [InlineData(37, "37% to steal")]
    public void A_pickpocket_chance_is_clamped_to_zero_through_one_hundred(int chance, string expected)
    {
        var (ctrl, rules) = Make(ContainerMode.Pickpocket, new ContainerStack("x", "Axe", 1));
        rules.ChanceOf = () => chance;

        Assert.Equal((expected, LineTone.Bad), Lines(ctrl)[4]);
    }

    [Fact]
    public void A_pickpocket_chance_on_the_pack_side_reads_as_placing()
    {
        var (ctrl, rules) = Make(ContainerMode.Pickpocket);
        rules.Player.Add(new ContainerStack("p", "Pebble", 1));
        rules.ChanceOf = () => 60;
        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal(("60% to place", LineTone.Bad), Lines(ctrl).Single(line => line.Item1.EndsWith("to place", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_chance_that_throws_hides_the_line_and_records_the_error()
    {
        var (ctrl, rules) = Make(ContainerMode.Pickpocket, new ContainerStack("x", "Axe", 1));
        rules.ChanceOf = () => throw new InvalidOperationException("no odds");

        Assert.Equal(4, ctrl.DetailLines.Count);
    }

    [Fact]
    public void The_chance_line_is_only_for_pickpocketing()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 1));
        rules.ChanceOf = () => 50;

        Assert.DoesNotContain(Lines(ctrl), line => line.Item1.Contains('%'));
    }

    [Fact]
    public void A_null_transfer_result_is_unavailable_and_leaves_the_stack_listed()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 1));
        rules.TransferOf = _ => null;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(ContainerController.UnavailableText, ctrl.Message);
        Assert.Equal(new[] { "Axe" }, WorkshopTestHelpers.RowTexts(ctrl.List));
    }

    [Fact]
    public void A_refused_transfer_with_no_reason_says_it_failed_and_one_with_a_reason_says_why()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 1));
        rules.TransferOf = _ => new ContainerTransferResult(TransferStatus.Refused);

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(ContainerController.FailedText, ctrl.Message);

        rules.TransferOf = _ => new ContainerTransferResult(TransferStatus.Refused, "Jammed.");
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal("Jammed.", ctrl.Message);
    }

    [Fact]
    public void A_null_refusal_means_no_refusal_and_a_throwing_one_blocks_the_move()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("x", "Axe", 1));
        rules.Refusals["x"] = null;

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { (ContainerSide.Container, "x", 1) }, rules.Moves);

        rules.RefusalThrows = true;
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Single(rules.Moves);
        Assert.Equal(ContainerController.UnavailableText, ctrl.Message);
    }

    [Fact]
    public void Take_all_skips_refused_stacks_moves_the_rest_and_reports_the_first_reason()
    {
        var (ctrl, rules) = Make(
            ContainerMode.Loot,
            new ContainerStack("a", "Alpha", 2),
            new ContainerStack("b", "Bulk", 3),
            new ContainerStack("c", "Crate", 1));
        rules.Refusals["a"] = "Locked.";
        rules.TransferOf = id => id == "b" ? new ContainerTransferResult(TransferStatus.Refused, "Jammed.") : new ContainerTransferResult(TransferStatus.Done);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(new[] { (ContainerSide.Container, "b", 3), (ContainerSide.Container, "c", 1) }, rules.Moves);
        Assert.Equal("Locked.", ctrl.Message);
    }

    [Fact]
    public void Take_all_with_a_refused_transfer_and_no_reason_says_it_failed()
    {
        var (ctrl, rules) = Make(ContainerMode.Loot, new ContainerStack("a", "Alpha", 2));
        rules.TransferOf = _ => new ContainerTransferResult(TransferStatus.Refused);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(ContainerController.FailedText, ctrl.Message);
    }

    [Fact]
    public void Input_after_closing_is_not_handled()
    {
        var (ctrl, _) = Make(ContainerMode.Loot, new ContainerStack("a", "Alpha", 1));
        Assert.Equal(ContainerOutcome.Open, ctrl.Outcome);
        ctrl.Handle(MenuInputAction.Back);

        Assert.False(ctrl.Handle(MenuInputAction.Accept));
        Assert.Equal(ContainerOutcome.Closed, ctrl.Outcome);
    }

    [Fact]
    public void The_controller_needs_its_rules()
    {
        Assert.Throws<ArgumentNullException>(() => new ContainerController(null!));
    }
}

public class ContainerOwnershipModeTests
{
    const string Ref = "000ABC:Fallout4.esm";
    const string Base = "000123:Fallout4.esm";

    sealed class OwnedRecords(FormKey? owner, bool? noCrime, int? rank, Func<FormKey, int, bool>? allows, bool locked = false) : IContainerRecords
    {
        public ContainerSetup? Read(string refKey, string baseKey) =>
            new("Footlocker", ContainerOwnership.IsTheft(owner, noCrime, rank, allows), locked, new[] { new InventoryStack("A", 2) });
    }

    static readonly FormKey Faction = new("Fallout4.esm", 0x44);

    static ContainerMode ModeOf(OwnedRecords records) =>
        PlacedContainerInventory.Open(Ref, Base, records, new ContainerLedger(), new PlayerItems(), out _)!.Mode;

    [Fact]
    public void A_faction_container_opens_as_loot_when_the_player_rank_passes_and_as_steal_when_it_does_not()
    {
        Func<FormKey, int, bool> allowsUpToRankTwo = (_, rank) => rank <= 2;

        Assert.Equal(ContainerMode.Loot, ModeOf(new OwnedRecords(Faction, false, 2, allowsUpToRankTwo)));
        Assert.Equal(ContainerMode.Steal, ModeOf(new OwnedRecords(Faction, false, 3, allowsUpToRankTwo)));
    }

    [Fact]
    public void An_owned_container_is_steal_without_a_rule_loot_when_unowned_or_no_crime()
    {
        Assert.Equal(ContainerMode.Steal, ModeOf(new OwnedRecords(Faction, false, null, null)));
        Assert.Equal(ContainerMode.Loot, ModeOf(new OwnedRecords(null, null, null, null)));
        Assert.Equal(ContainerMode.Loot, ModeOf(new OwnedRecords(Faction, true, 9, (_, _) => false)));
    }

    [Fact]
    public void A_locked_faction_container_still_refuses_until_the_ledger_marks_it_unlocked_whoever_owns_it()
    {
        var records = new OwnedRecords(Faction, false, 0, (_, _) => true, locked: true);
        var ledger = new ContainerLedger();

        Assert.Null(PlacedContainerInventory.Open(Ref, Base, records, ledger, new PlayerItems(), out var refusal));
        Assert.Equal(PlacedContainerInventory.LockedText, refusal);

        ledger.MarkUnlocked(Ref);

        Assert.Equal(ContainerMode.Loot, PlacedContainerInventory.Open(Ref, Base, records, ledger, new PlayerItems(), out _)!.Mode);
    }
}

public class ActorLootModelTests
{
    const string Gun = "000100:a.esm";
    const string Caps = "00000f:fo4.esm";

    sealed class Actors(bool alive) : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => new("Vic", alive, [new(Gun, 2), new(Caps, 7)]);
    }

    sealed class Items : IItemRecords
    {
        public ItemRecord? Find(string id) => new(id, "WEAP", "Item " + id, 30, 1.5);
    }

    [Fact]
    public void A_corpse_opens_in_the_container_model_with_its_name_loot_mode_and_named_stacks_and_a_take_moves_to_the_player()
    {
        var player = new PlayerItems();
        var inventory = ActorInventory.Open("npc1", "base", new Actors(false), new ContainerLedger(), new TradeParty(player, Caps, BarterPricing.Factor), out var refusal)!;
        var rules = new RecordContainerRules(inventory, new Items());

        Assert.Equal(string.Empty, refusal);
        Assert.Equal("Vic", rules.Title);
        Assert.Equal(ContainerMode.Loot, rules.Mode);
        Assert.Equal("Item " + Gun, rules.ContainerStacks[0].Name);
        Assert.Equal(string.Empty, rules.Refusal(ContainerSide.Container, Gun, 2));

        Assert.Equal(TransferStatus.Done, rules.Transfer(ContainerSide.Container, Gun, 2).Status);
        Assert.Equal(2, player.CountOf(Gun));
        Assert.Single(rules.ContainerStacks);
        Assert.Equal(ActorInventory.NotEnoughText, rules.Refusal(ContainerSide.Container, Gun, 1));
    }

    [Fact]
    public void A_living_actor_is_refused_in_loot_mode_with_the_alive_text()
    {
        var living = ActorInventory.Open("npc1", "base", new Actors(true), new ContainerLedger(), new TradeParty(new PlayerItems(), Caps, BarterPricing.Factor), out _)!;

        Assert.Equal(ActorInventory.AliveText, new RecordContainerRules(living, new Items()).Refusal(ContainerSide.Container, Gun, 1));
    }
}

public class PlayerInventoryItemsTests
{
    sealed class Items : OpenCommonwealth.Services.Ui.Records.IItemRecords
    {
        public OpenCommonwealth.Services.Ui.Records.ItemRecord? Find(string id) =>
            id == "gone" ? null : new(id, id == "w" ? "WEAP" : "MISC", "Name " + id, 10, 2.5);
    }

    [Fact]
    public void Taken_stacks_become_pipboy_items_with_record_name_category_weight_and_value()
    {
        var items = OpenCommonwealth.Services.Ui.PipBoy.PlayerInventoryItems.Build(
            new[] { new InventoryStack("w", 2), new InventoryStack("m", 1), new InventoryStack("gone", 3), new InventoryStack("z", 0) }, new Items());

        Assert.Equal(new[] { "w", "m", "gone" }, items.Select(item => item.Id));
        Assert.Equal(("Name w", "Weapons", 2.5, 10.0, 2), (items[0].Name, items[0].Category, items[0].Weight, items[0].Value, items[0].Count));
        Assert.Equal("Misc", items[1].Category);
        Assert.Equal(("gone", 0.0, 0.0), (items[2].Name, items[2].Weight, items[2].Value));
    }
}

public class SharedInventoryRevisionTests
{
    [Fact]
    public void OwnTransferAfterExternalChangeDoesNotReuseAnEarlierRevision()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var inventory = PlacedContainerInventory.Open(Crate, "000123:Fallout4.esm", new Crates(), ledger, player, out _)!;
        player.Add(Tea, 1);
        var afterExternalChange = inventory.Revision;

        Assert.Equal(TransferStatus.Done, inventory.Transfer(ContainerSide.Container, "A", 1).Status);
        Assert.NotEqual(afterExternalChange, inventory.Revision);
    }

    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";
    const string Tea = "000101:a.esm";
    const string Crate = "000ABC:Fallout4.esm";

    sealed class Items : IItemRecords
    {
        public ItemRecord? Find(string id) => new(id, "MISC", "Item " + id, 10, 0.5);
    }

    sealed class Crates : IContainerRecords
    {
        public ContainerSetup? Read(string refKey, string baseKey) => new("Footlocker", false, false, [new("A", 9), new("B", 3)]);
    }

    sealed class Vendor : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => new("Vic", true, [new(Gun, 1), new(Caps, 50)]);
    }

    static ActorInventory OpenVendor(ContainerLedger ledger, PlayerItems player) =>
        ActorInventory.Open("npc1", "base", new Vendor(), ledger, new TradeParty(player, Caps, side => side == BarterSide.Player ? 0.5 : 1.5), out _)!;

    [Fact]
    public void Every_mutation_of_a_player_items_list_advances_its_revision_and_a_refused_one_does_not()
    {
        var items = new PlayerItems();
        Assert.Equal(0, items.Revision);

        items.Add(Tea, 2);
        var added = items.Revision;
        Assert.True(added > 0);

        Assert.False(items.Remove(Tea, 5));
        Assert.Equal(added, items.Revision);

        Assert.True(items.Remove(Tea, 1));
        var removed = items.Revision;
        Assert.True(removed > added);

        var other = new PlayerItems();
        Assert.True(items.MoveTo(other, Tea, 1));
        Assert.True(items.Revision > removed);
        Assert.True(other.Revision > 0);

        var before = items.Revision;
        items.Replace([new(Gun, 1)]);
        Assert.True(items.Revision > before);
    }

    [Fact]
    public void A_vendor_inventory_revision_moves_when_the_player_or_the_vendor_row_changes_through_another_holder()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var inventory = OpenVendor(ledger, player);
        var open = inventory.Revision;

        player.Add(Tea, 1);
        var afterPlayer = inventory.Revision;
        Assert.NotEqual(open, afterPlayer);

        ledger.Find("npc1")!.Add(Tea, 3);
        Assert.NotEqual(afterPlayer, inventory.Revision);
    }

    [Fact]
    public void A_container_inventory_revision_moves_when_the_player_or_the_container_row_changes_through_another_holder()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var inventory = PlacedContainerInventory.Open(Crate, "000123:Fallout4.esm", new Crates(), ledger, player, out _)!;
        var open = inventory.Revision;

        player.Add(Tea, 1);
        var afterPlayer = inventory.Revision;
        Assert.NotEqual(open, afterPlayer);

        ledger.Find(Crate)!.Add("C", 1);
        Assert.NotEqual(afterPlayer, inventory.Revision);
    }

    [Fact]
    public void An_own_transfer_costs_exactly_one_revision_and_a_refused_one_costs_none()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var inventory = PlacedContainerInventory.Open(Crate, "000123:Fallout4.esm", new Crates(), ledger, player, out _)!;
        var open = inventory.Revision;

        Assert.Equal(TransferStatus.Done, inventory.Transfer(ContainerSide.Container, "A", 2).Status);
        Assert.Equal(open + 1, inventory.Revision);
        Assert.Equal(TransferStatus.Refused, inventory.Transfer(ContainerSide.Container, "A", 99).Status);
        Assert.Equal(open + 1, inventory.Revision);
    }

    [Fact]
    public void An_open_loot_menu_refreshes_when_a_script_side_holder_empties_the_staged_container_stack()
    {
        var ledger = new ContainerLedger();
        var inventory = PlacedContainerInventory.Open(Crate, "000123:Fallout4.esm", new Crates(), ledger, new PlayerItems(), out _)!;
        var controller = new ContainerController(new RecordContainerRules(inventory, new Items()));
        controller.Handle(MenuInputAction.Accept);

        Assert.True(ledger.Find(Crate)!.Remove("A", 9));
        controller.Tick(0.1);

        Assert.Equal(ContainerController.ChangedText, controller.Message);
    }

    [Fact]
    public void An_open_barter_menu_prunes_a_staged_line_when_a_script_side_holder_removes_the_stock_behind_it()
    {
        var player = new PlayerItems();
        player.Add(Tea, 2);
        var inventory = OpenVendor(new ContainerLedger(), player);
        var controller = new BarterController(new RecordBarterRules(inventory, new Items()));
        controller.Handle(MenuInputAction.Accept);
        controller.Handle(MenuInputAction.Accept);
        Assert.Equal(2, controller.Basket.Single().Count);

        Assert.True(player.Remove(Tea, 1));
        controller.Tick(0.1);

        Assert.Equal(BarterController.ChangedText, controller.Message);
        Assert.Equal(1, controller.Basket.Single().Count);
    }
}

public class ItemInstanceTests
{
    const string Rifle = "000A01:Fallout4.esm";
    const string Vest = "000A02:Fallout4.esm";
    const string Ammo = "000A03:Fallout4.esm";
    const string Scope = "000B01:Fallout4.esm";
    const string Barrel = "000B02:Fallout4.esm";
    const string Pad = "000B03:Fallout4.esm";
    const string Steel = "000C01:Fallout4.esm";
    const string Bench = "000D01:Fallout4.esm";
    const string WeaponType = "1346454871";
    const string ArmorType = "1330467393";

    static ItemState Mods(params string[] mods) => new(mods);

    static string T(string id, params string[] mods) => $"item:{id}#{string.Join(',', mods)}#1#0";

    [Fact]
    public void StateEqualityIgnoresModOrderAndCase()
    {
        Assert.True(Mods(Scope, Barrel).Equals(Mods(Barrel.ToLowerInvariant(), Scope.ToLowerInvariant())));
        Assert.Equal(Mods(Scope, Barrel).GetHashCode(), Mods(Barrel, Scope).GetHashCode());
        Assert.False(Mods(Scope).Equals(Mods(Scope).WithCondition(0.5)));
        Assert.False(Mods(Scope).Equals(Mods(Scope).WithRank(1)));
        Assert.True(ItemState.Plain.IsPlain);
        Assert.False(Mods(Scope).IsPlain);
        Assert.Equal([Scope, Barrel], Mods(Barrel, Scope).Mods);
        Assert.Throws<ArgumentException>(() => Mods(Scope, Scope));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemState.Plain.WithCondition(1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemState.Plain.WithRank(-1));
        Assert.Equal(Mods(Scope), Mods(Scope, Barrel).Without(Barrel.ToLowerInvariant()));
    }

    [Fact]
    public void PlainIdsStayOneCountAndInstancesStackOnlyWhenEqual()
    {
        var items = new PlayerItems();
        items.Add(Ammo, 10);
        items.Add(Ammo, 5);
        items.Add(Rifle, 1);
        items.Add(Rifle, Mods(Scope), 1);
        items.Add(Rifle, Mods(Scope), 1);
        items.Add(Rifle, Mods(Scope).WithCondition(0.5), 1);

        Assert.Equal(15, items.CountOf(Ammo));
        Assert.Equal([new ItemEntry(Ammo, ItemState.Plain, 15), new ItemEntry(Rifle, ItemState.Plain, 1),
            new ItemEntry(Rifle, Mods(Scope), 2), new ItemEntry(Rifle, Mods(Scope).WithCondition(0.5), 1)], items.Entries);
        Assert.Equal(4, items.CountOf(Rifle));
        Assert.Equal(2, items.CountOf(Rifle, Mods(Scope)));
        Assert.Equal([new InventoryStack(Ammo, 15), new InventoryStack(Rifle, 4)], items.Stacks);
    }

    [Fact]
    public void RemoveByIdTakesPlainFirstAndIsAllOrNothing()
    {
        var items = new PlayerItems();
        items.Add(Rifle, Mods(Scope), 2);
        items.Add(Rifle, 1);

        Assert.False(items.Remove(Rifle, 4));
        Assert.Equal(3, items.CountOf(Rifle));
        Assert.True(items.Remove(Rifle, 2));
        Assert.Equal(0, items.CountOf(Rifle, ItemState.Plain));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Scope)));
        Assert.False(items.Remove(Rifle, 0));
        Assert.False(items.Remove(Rifle, ItemState.Plain, 1));
        Assert.True(items.Remove(Rifle, Mods(Scope), 1));
        Assert.Empty(items.Entries);
    }

    [Fact]
    public void TransformMovesOneCopyAndLeavesTheRestAlone()
    {
        var items = new PlayerItems();
        items.Add(Rifle, 3);
        Assert.True(items.Transform(Rifle, ItemState.Plain, Mods(Barrel)));
        Assert.Equal(2, items.CountOf(Rifle, ItemState.Plain));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Barrel)));
        Assert.False(items.Transform(Rifle, Mods(Scope), Mods(Barrel)));
        Assert.Equal(3, items.CountOf(Rifle));
    }

    [Fact]
    public void SaveRoundTripKeepsInstancesAndPlainRowsKeepTheirOldShape()
    {
        var player = new PlayerItems();
        player.Add(Ammo, 7);
        player.Add(Rifle, Mods(Scope, Barrel).WithCondition(0.25).WithRank(2), 1);
        var ledger = new ContainerLedger();
        ledger.Freeze("000F01:Fallout4.esm", [new ItemEntry(Vest, Mods(Pad), 1), new ItemEntry(Ammo, ItemState.Plain, 3)]);

        var sections = ContainerStateSave.Sections(ledger, player);
        var json = Encoding.UTF8.GetString(sections[ContainerStateSave.SectionName]);
        Assert.Contains("{\n      \"id\": \"000A03:Fallout4.esm\",\n      \"count\": 7\n    }", json);
        Assert.Contains("\"mods\": [\n        \"000B01:Fallout4.esm\",\n        \"000B02:Fallout4.esm\"\n      ]", json);
        Assert.Contains("\"condition\": 0.25", json);
        Assert.Contains("\"rank\": 2", json);

        var loadedPlayer = new PlayerItems();
        var loadedLedger = new ContainerLedger();
        ContainerStateSave.Apply(sections, loadedLedger, loadedPlayer);
        Assert.Equal(player.Entries, loadedPlayer.Entries);
        Assert.Equal(ledger.Find("000F01:Fallout4.esm")!.Entries, loadedLedger.Find("000F01:Fallout4.esm")!.Entries);
    }

    [Fact]
    public void OldPlainSaveLoadsAndBadInstanceRowsChangeNothing()
    {
        var player = new PlayerItems();
        player.Add("KEEP", 2);
        var ledger = new ContainerLedger();
        static Dictionary<string, byte[]> Section(string row) => new()
        {
            [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[" + row + "],\"containers\":[]}"),
        };

        ContainerStateSave.Apply(Section("{\"id\":\"A\",\"count\":4}"), ledger, player);
        Assert.Equal([new ItemEntry("A", ItemState.Plain, 4)], player.Entries);

        foreach (var bad in new[]
        {
            "{\"id\":\"A\",\"count\":1,\"mods\":[\"\"]}",
            "{\"id\":\"A\",\"count\":1,\"mods\":[\"M\",\"m\"]}",
            "{\"id\":\"A\",\"count\":1,\"condition\":1.5}",
            "{\"id\":\"A\",\"count\":1,\"condition\":-0.1}",
            "{\"id\":\"A\",\"count\":1,\"rank\":-1}",
        })
        {
            Assert.Throws<FormatException>(() => ContainerStateSave.Apply(Section(bad), ledger, player));
            Assert.Equal([new ItemEntry("A", ItemState.Plain, 4)], player.Entries);
        }
    }

    static (FakeRecordReader Reader, PlayerItems Items, RecordBenchRecipes Bench) MakeBench(PlayerItems? items = null)
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Combat Rifle");
        reader.Add(Vest, "ARMO", name: "Leather Vest");
        reader.Add(Ammo, "AMMO", name: "5.56");
        reader.Add(Steel, "MISC", name: "Steel");
        reader.Add(Scope, "OMOD", name: "Scope").Scalars["OMOD\\FormType"] = WeaponType;
        reader.Add(Barrel, "OMOD", name: "Long Barrel").Scalars["OMOD\\FormType"] = WeaponType;
        reader.Add(Pad, "OMOD", name: "Padded").Scalars["OMOD\\FormType"] = ArmorType;
        reader.AddRecipe("000E01:Fallout4.esm", Scope, Bench, [], (Steel, 2));
        reader.AddRecipe("000E02:Fallout4.esm", Barrel, Bench, [], (Steel, 1));
        reader.AddRecipe("000E03:Fallout4.esm", Pad, Bench, [], (Steel, 1));
        items ??= new PlayerItems();
        return (reader, items, new RecordBenchRecipes(reader, items, [Bench], "Weapon Workbench"));
    }

    [Fact]
    public void ModRecipesAreOfferedPerItemAndOnlyForMatchingFormTypes()
    {
        var (_, items, bench) = MakeBench();
        items.Add(Steel, 5);
        items.Add(Rifle, 1);
        items.Add(Vest, 1);
        items.Add(Rifle, Mods(Barrel), 2);

        Assert.Equal(["bench", T(Rifle), T(Vest), T(Rifle, Barrel)], bench.Targets.Select(t => t.Id));
        Assert.Equal(["Weapon Workbench", "Combat Rifle", "Leather Vest", "Combat Rifle (+1) x2"], bench.Targets.Select(t => t.Name));
        Assert.Empty(bench.SlotsOf("bench"));
        Assert.Equal(["Scope", "Long Barrel"], bench.OptionsOf(T(Rifle), "Other").Select(o => o.Name).OrderByDescending(n => n));
        Assert.Equal(["Padded"], bench.OptionsOf(T(Vest), "Other").Select(o => o.Name));
        Assert.Equal(["Scope"], bench.OptionsOf(T(Rifle, Barrel), "Other").Select(o => o.Name));
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(T(Vest), "Other", "000E01:Fallout4.esm"));
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(T(Rifle), "Other", "000E01:Fallout4.esm"));
    }

    [Fact]
    public void CraftingAModAttachesItToOneCopyAndSpendsTheComponents()
    {
        var (_, items, bench) = MakeBench();
        items.Add(Steel, 5);
        items.Add(Rifle, 2);

        Assert.True(bench.Craft(T(Rifle), "Other", "000E01:Fallout4.esm").Ok);
        Assert.Equal(3, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Rifle, ItemState.Plain));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Scope)));
        Assert.Equal(0, items.CountOf(Scope));

        var modded = bench.Targets.Single(t => t.Name == "Combat Rifle (+1)").Id;
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(modded, "Other", "000E01:Fallout4.esm"));
        Assert.Equal(RecordBenchRecipes.NotApplicableText, bench.Craft(modded, "Other", "000E01:Fallout4.esm").Reason);
        Assert.True(bench.Craft(modded, "Other", "000E02:Fallout4.esm").Ok);
        Assert.Equal(2, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Scope, Barrel)));
    }

    [Fact]
    public void WrongTypeMissingItemAndShortComponentsRefuseAndChangeNothing()
    {
        var (_, items, bench) = MakeBench();
        items.Add(Steel, 1);
        items.Add(Vest, 1);
        items.Add(Rifle, 1);

        Assert.Equal(RecordBenchRecipes.NotApplicableText, bench.Craft(T(Vest), "Other", "000E01:Fallout4.esm").Reason);
        Assert.Equal(RecordBenchRecipes.NotApplicableText, bench.Craft(T(Rifle), "Other", "000E03:Fallout4.esm").Reason);
        Assert.Equal(RecordBenchRecipes.ModText, bench.Craft(T(Steel), "Other", "000E01:Fallout4.esm").Reason);
        Assert.Equal(RecordBenchRecipes.ModText, bench.Craft("bench", "Other", "000E01:Fallout4.esm").Reason);
        Assert.Equal(RecordBenchRecipes.ModText, bench.Craft("item:nope", "Other", "000E01:Fallout4.esm").Reason);
        Assert.Equal(RecordBenchRecipes.LackingText, bench.Craft(T(Rifle), "Other", "000E01:Fallout4.esm").Reason);
        Assert.Equal(1, items.CountOf(Steel));
        Assert.Equal([new ItemEntry(Steel, ItemState.Plain, 1), new ItemEntry(Vest, ItemState.Plain, 1), new ItemEntry(Rifle, ItemState.Plain, 1)], items.Entries);
    }

    [Fact]
    public void AWorldPickupIsTheSameStoreTheBenchReads()
    {
        var items = new PlayerItems();
        var (_, _, bench) = MakeBench(items);
        var pickup = new ItemPickup(items, _ => true, _ => { });
        pickup.ActivateTarget(new ActivationTarget("000F10:Fallout4.esm", Steel, "MiscItem", new HashSet<string>(), Count: 4));
        pickup.ActivateTarget(new ActivationTarget("000F11:Fallout4.esm", Rifle, "Weapon", new HashSet<string>()));

        Assert.Equal(4, bench.AvailableCount(Steel));
        Assert.Equal(T(Rifle), bench.Targets[1].Id);
        Assert.True(bench.Craft(T(Rifle), "Other", "000E01:Fallout4.esm").Ok);
        Assert.Equal(2, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Scope)));
    }

    [Fact]
    public void MaterialsBeforeTheWeaponDoNotShiftTheTarget()
    {
        var (_, items, bench) = MakeBench();
        items.Add(Steel, 2);
        items.Add(Rifle, 1);
        items.Add(Rifle, Mods(Barrel), 1);

        Assert.True(bench.Craft(T(Rifle), "Other", "000E01:Fallout4.esm").Ok);
        Assert.Equal(0, items.CountOf(Steel));
        Assert.Equal(0, items.CountOf(Rifle, ItemState.Plain));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Barrel)));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Scope)));
    }

    [Fact]
    public void DetachingAModRemovesItFromOneCopyAndCostsNothing()
    {
        var (_, items, bench) = MakeBench();
        items.Add(Steel, 1);
        items.Add(Rifle, Mods(Scope, Barrel), 2);
        var target = T(Rifle, Scope, Barrel);

        Assert.Equal(RecordBenchRecipes.DetachSlot, bench.SlotsOf(target).Last().Id);
        Assert.Equal(["detach:" + Scope, "detach:" + Barrel], bench.OptionsOf(target, RecordBenchRecipes.DetachSlot).Select(o => o.Id));
        Assert.Equal(["Scope", "Long Barrel"], bench.OptionsOf(target, RecordBenchRecipes.DetachSlot).Select(o => o.Name));
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(target, RecordBenchRecipes.DetachSlot, "detach:" + Scope));
        Assert.Empty(bench.Requirements(target, RecordBenchRecipes.DetachSlot, "detach:" + Scope));
        var stamp = bench.Stamp;

        Assert.True(bench.Craft(target, RecordBenchRecipes.DetachSlot, "detach:" + Scope).Ok);
        Assert.NotEqual(stamp, bench.Stamp);
        Assert.Equal(1, items.CountOf(Rifle, Mods(Scope, Barrel)));
        Assert.Equal(1, items.CountOf(Rifle, Mods(Barrel)));
        Assert.Equal(1, items.CountOf(Steel));
        Assert.Equal(0, items.CountOf(Scope));
    }

    [Fact]
    public void DetachRefusesAModThatIsNotAttachedOrAnItemThatIsGone()
    {
        var (_, items, bench) = MakeBench();
        items.Add(Rifle, Mods(Barrel), 1);

        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(T(Rifle, Barrel), RecordBenchRecipes.DetachSlot, "detach:" + Scope));
        Assert.Equal(RecordBenchRecipes.NotApplicableText, bench.Craft(T(Rifle, Barrel), RecordBenchRecipes.DetachSlot, "detach:" + Scope).Reason);
        Assert.Equal(RecordBenchRecipes.ModText, bench.Craft(T(Rifle), RecordBenchRecipes.DetachSlot, "detach:" + Barrel).Reason);
        Assert.Equal(RecordBenchRecipes.ModText, bench.Craft("bench", RecordBenchRecipes.DetachSlot, "detach:" + Barrel).Reason);
        Assert.Equal([new ItemEntry(Rifle, Mods(Barrel), 1)], items.Entries);
    }

    [Fact]
    public void AnItemWithModsIsATargetEvenWhenTheBenchHasNoModRecipes()
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Combat Rifle");
        var items = new PlayerItems();
        items.Add(Rifle, Mods(Barrel), 1);
        items.Add(Rifle, 1);
        var bench = new RecordBenchRecipes(reader, items, [Bench], "Bench");

        Assert.Equal(["bench", T(Rifle, Barrel)], bench.Targets.Select(t => t.Id));
        Assert.True(bench.Craft(T(Rifle, Barrel), RecordBenchRecipes.DetachSlot, "detach:" + Barrel).Ok);
        Assert.Equal([new ItemEntry(Rifle, ItemState.Plain, 2)], items.Entries);
    }

    [Fact]
    public void TransfersKeepTheInstanceState()
    {
        var from = new PlayerItems();
        var to = new PlayerItems();
        from.Add(Rifle, 1);
        from.Add(Rifle, Mods(Scope), 2);
        Assert.True(from.MoveTo(to, Rifle, 2));
        Assert.Equal([new ItemEntry(Rifle, ItemState.Plain, 1), new ItemEntry(Rifle, Mods(Scope), 1)], to.Entries);
        Assert.Equal([new ItemEntry(Rifle, Mods(Scope), 1)], from.Entries);
        Assert.False(from.MoveTo(to, Rifle, 2));
        Assert.Equal(3, to.CountOf(Rifle) + from.CountOf(Rifle));
    }

    [Fact]
    public void AThrownWeaponSpendsItsOwnInstance()
    {
        var items = new PlayerItems();
        items.Add(Rifle, 1);
        items.Add(Rifle, Mods(Scope), 1);
        var controller = new WeaponController(items);
        controller.Equip(Rifle, new WeaponInfo(new WeaponCore(10, null, 0, 10, 100, 0, 1), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null)), item: Mods(Scope));
        controller.Draw();
        Assert.Equal(FireResult.Fired, controller.Fire());
        Assert.Equal([new ItemEntry(Rifle, ItemState.Plain, 1)], items.Entries);
    }

    [Fact]
    public void ANonListModsValueIsRejected()
    {
        var bad = new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[{\"id\":\"A\",\"count\":1,\"mods\":\"x\"}],\"containers\":[]}") };
        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(bad, new ContainerLedger(), new PlayerItems()));
    }

    [Fact]
    public void TheEquippedWeaponCarriesItsInstanceState()
    {
        var items = new PlayerItems();
        var controller = new WeaponController(items);
        var info = new WeaponInfo(new WeaponCore(1, null, 0, 10, 100, 0, 1), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));
        Assert.True(controller.Equip(Rifle, info));
        Assert.Equal(ItemState.Plain, controller.Item);
        Assert.True(controller.Equip(Rifle, info, item: Mods(Scope)));
        Assert.Equal([Scope], controller.Item.Mods);
        controller.Unequip();
        Assert.Equal(ItemState.Plain, controller.Item);
    }
}

public sealed class LedgerInventoryAccessTests
{
    const string Player = "000014:Fallout4.esm";
    const string Chest = "000A01:Fallout4.esm";
    const string Crate = "000A02:Fallout4.esm";
    const string Ammo = "000B01:Fallout4.esm";
    const string Caps = "00000F:Fallout4.esm";

    sealed class ActorRecords(ActorSetup setup) : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => setup;
    }

    static (ContainerLedger Ledger, PlayerItems Items, LedgerInventoryAccess Access) Setup()
    {
        var ledger = new ContainerLedger();
        var items = new PlayerItems();
        return (ledger, items, new LedgerInventoryAccess(ledger, items, key => key == Player));
    }

    [Fact]
    public void AddThenCountReadsTheContainerRowAndAScriptedAddSurvivesASaveAndLoad()
    {
        var (ledger, items, access) = Setup();
        ledger.Freeze(Chest, [new InventoryStack(Caps, 2)]);

        Assert.True(access.TryAddItem(Chest, Ammo, 3));
        Assert.True(access.TryAddItem(Chest, Ammo, 1));

        Assert.Equal(4, access.Count(Chest, Ammo));
        Assert.Equal(6, access.Count(Chest, null));
        var reloaded = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, items), reloaded, new PlayerItems());
        Assert.Equal(4, reloaded.Find(Chest)!.CountOf(Ammo));
        Assert.Equal(2, reloaded.Find(Chest)!.CountOf(Caps));
    }

    [Fact]
    public void ThePlayerReferenceRoutesToPlayerItemsAndLeavesTheLedgerUntouched()
    {
        var (ledger, items, access) = Setup();

        Assert.True(access.TryAddItem(Player, Ammo, 5));
        Assert.Equal(5, items.CountOf(Ammo));
        Assert.Equal(5, access.Count(Player, Ammo));
        Assert.Equal(3, access.MoveItems(Player, null, Ammo, 3));

        Assert.Equal(2, items.CountOf(Ammo));
        Assert.Null(ledger.Find(Player));
        Assert.True(ledger.IsEmpty);
    }

    [Fact]
    public void ARemoveTakesThePartialCountAndAnOverCountTakesOnlyWhatIsHeldPlainCopiesFirst()
    {
        var (ledger, _, access) = Setup();
        var worn = new ItemState(["mod_a"], 0.5);
        var held = ledger.Freeze(Chest, [new InventoryStack(Ammo, 2)]);
        held.Add(Ammo, worn, 1);

        Assert.Equal(2, access.MoveItems(Chest, null, Ammo, 2));
        Assert.Equal(1, held.CountOf(Ammo, worn));
        Assert.Equal(1, access.MoveItems(Chest, null, Ammo, 10));
        Assert.Equal(0, access.Count(Chest, Ammo));
        Assert.Equal(0, access.MoveItems(Chest, null, Ammo, 1));
    }

    [Fact]
    public void AMoveCarriesInstanceStateToTheOtherContainerOrThePlayerAndRemoveAllEmptiesTheSource()
    {
        var (ledger, items, access) = Setup();
        var worn = new ItemState(["mod_a"], 0.5);
        var chest = ledger.Freeze(Chest, [new InventoryStack(Caps, 9)]);
        chest.Add(Ammo, worn, 2);
        var crate = ledger.Freeze(Crate, new List<InventoryStack>());

        Assert.Equal(2, access.MoveItems(Chest, Crate, Ammo, 5));
        Assert.Equal(2, crate.CountOf(Ammo, worn));
        Assert.Equal(9, access.Count(Chest, null));

        Assert.Equal(9, access.MoveItems(Chest, Player, null, 0));
        Assert.Equal(9, items.CountOf(Caps));
        Assert.Empty(chest.Entries);
    }

    [Fact]
    public void TransfersAndAddsRefuseFullDestinationStacksWithoutChangingEitherInventory()
    {
        var (ledger, _, access) = Setup();
        var worn = new ItemState(["mod_a"], 0.5);
        var source = ledger.Freeze(Chest, [new InventoryStack(Ammo, 1), new InventoryStack(Caps, 1)]);
        source.Add(Ammo, worn, 1);
        var target = ledger.Freeze(Crate, [new InventoryStack(Ammo, int.MaxValue - 1)]);
        target.Add(Ammo, worn, int.MaxValue);

        Assert.False(access.TryAddItem(Crate, Ammo, 2));
        Assert.Equal(0, access.MoveItems(Chest, Crate, Ammo, 2));
        Assert.Equal(0, access.MoveItems(Chest, Crate, null, int.MaxValue));
        Assert.Equal(1, source.CountOf(Ammo, ItemState.Plain));
        Assert.Equal(1, source.CountOf(Ammo, worn));
        Assert.Equal(1, source.CountOf(Caps));
        Assert.Equal(int.MaxValue - 1, target.CountOf(Ammo, ItemState.Plain));
        Assert.Equal(int.MaxValue, target.CountOf(Ammo, worn));
        Assert.Equal(0, target.CountOf(Caps));
    }

    [Fact]
    public void RemoveAllWithMoreThanIntMaxValueAcrossDistinctItemsMovesEverythingAndSaturatesTheCount()
    {
        var (ledger, _, access) = Setup();
        var source = ledger.Freeze(Chest, [new InventoryStack(Ammo, int.MaxValue), new InventoryStack(Caps, int.MaxValue)]);
        var target = ledger.Freeze(Crate, Array.Empty<InventoryStack>());

        Assert.Equal(int.MaxValue, access.MoveItems(Chest, Crate, null, int.MaxValue));
        Assert.Empty(source.Entries);
        Assert.Equal(int.MaxValue, target.CountOf(Ammo));
        Assert.Equal(int.MaxValue, target.CountOf(Caps));
    }

    [Fact]
    public void AReferenceWithNoLedgerRowIsNeverGivenAnEmptyRowThatWouldHideItsRecordContents()
    {
        var (ledger, items, access) = Setup();
        ledger.Freeze(Chest, [new InventoryStack(Ammo, 5)]);

        Assert.False(access.TryAddItem(Crate, Ammo, 1));
        Assert.Equal(0, access.Count(Crate, Ammo));
        Assert.Equal(0, access.MoveItems(Crate, null, Ammo, 1));
        Assert.Equal(0, access.MoveItems(Chest, Crate, Ammo, 1));
        Assert.Equal(0, access.MoveItems(Chest, Chest, Ammo, 1));

        Assert.Null(ledger.Find(Crate));
        Assert.Equal(5, access.Count(Chest, Ammo));
        Assert.Empty(items.Entries);
        Assert.False(access.TryAddItem(Chest, Ammo, 0));
    }

    [Fact]
    public void ARemoveAllToTheSameReferenceIsRefusedAndKeepsEveryItem()
    {
        var (ledger, _, access) = Setup();
        ledger.Freeze(Chest, [new InventoryStack(Ammo, 5), new InventoryStack(Caps, 2)]);

        Assert.Equal(0, access.MoveItems(Chest, Chest, null, 0));
        Assert.Equal(7, access.Count(Chest, null));
        Assert.Equal(new[] { Caps, Ammo }, ledger.Find(Chest)!.Entries.Select(entry => entry.Id).Order().ToArray());
    }

    [Fact]
    public void AScriptAddToANeverOpenedContainerLandsOnTopOfItsRecordContentsAndTheSeededRowKeepsTheRecordStacks()
    {
        var ledger = new ContainerLedger();
        var seeded = 0;
        var access = new LedgerInventoryAccess(ledger, new PlayerItems(), key => key == Player, _ => null, key =>
        {
            seeded++;
            return key == Crate ? new InventoryStack[] { new(Caps, 2) } : null;
        }, _ => false);

        Assert.True(access.TryAddItem(Crate, Ammo, 3));
        Assert.Equal(2, access.Count(Crate, Caps));
        Assert.Equal(3, access.Count(Crate, Ammo));
        Assert.Equal(1, seeded);
        Assert.Equal(2, ledger.Find(Crate)!.CountOf(Caps));

        Assert.False(access.TryAddItem(Chest, Ammo, 1));
        Assert.Null(ledger.Find(Chest));
    }

    [Fact]
    public void AFailedSeedCanBeRetriedAndNeverCreatesAnIncompleteRow()
    {
        var ledger = new ContainerLedger();
        var seeded = 0;
        var access = new LedgerInventoryAccess(ledger, new PlayerItems(), key => key == Player, _ => null,
            key => ++seeded == 1 ? null : key == Crate ? new InventoryStack[] { new(Caps, 2) } : null, _ => false);

        Assert.False(access.TryAddItem(Crate, Ammo, 3));
        Assert.Null(ledger.Find(Crate));
        Assert.True(access.TryAddItem(Crate, Ammo, 3));
        Assert.Equal(2, access.Count(Crate, Caps));
        Assert.Equal(3, access.Count(Crate, Ammo));
    }

    [Fact]
    public void CompleteActorSeedAddsDeathStacksOnlyOnceIncludingWhenASeededRowWasEmptied()
    {
        var ledger = new ContainerLedger();
        var living = new ActorSetup("Raider", false, [new InventoryStack(Caps, 2)]);
        var liveRow = ActorInventory.Seed(ledger, Crate, living)!;
        liveRow.Clear();

        var dead = living with { DeathStacks = [new InventoryStack(Ammo, 1)] };
        var reopened = ActorInventory.Seed(ledger, Crate, dead)!;

        Assert.Equal(1, reopened.CountOf(Ammo));
        Assert.True(ledger.HasDeathLoot(Crate));
        Assert.Same(reopened, ActorInventory.Seed(ledger, Crate, dead));
        Assert.Equal(1, reopened.CountOf(Ammo));
    }

    [Fact]
    public void ScriptFirstDeadActorGetsDeathStacksAndLivingRowGetsThemAfterDeathOnlyOnce()
    {
        var ledger = new ContainerLedger();
        var setup = new ActorSetup("Raider", false, [new InventoryStack(Caps, 2)], DeathStacks: [new InventoryStack(Ammo, 1)]);
        var access = new LedgerInventoryAccess(ledger, new PlayerItems(), key => key == Player, _ => setup, _ => null, _ => true);

        Assert.True(access.TryAddItem(Crate, Caps, 1));
        Assert.Equal(1, access.Count(Crate, Ammo));
        Assert.True(ledger.HasDeathLoot(Crate));

        var other = new ContainerLedger();
        var living = new ActorSetup("Raider", false, [new InventoryStack(Caps, 2)]);
        var isDead = false;
        var livingAccess = new LedgerInventoryAccess(other, new PlayerItems(), key => key == Player, _ => living, _ => null, _ => isDead);
        Assert.True(livingAccess.TryAddItem(Crate, Ammo, 3));
        living = living with { DeathStacks = [new InventoryStack(Caps, 1)] };

        Assert.Equal(3, livingAccess.Count(Crate, Ammo));
        Assert.False(other.HasDeathLoot(Crate));
        isDead = true;
        Assert.Equal(6, livingAccess.Count(Crate, null));
        Assert.Equal(6, livingAccess.Count(Crate, null));
        Assert.Equal(3, other.Find(Crate)!.CountOf(Caps));
        Assert.True(other.HasDeathLoot(Crate));
    }

    [Fact]
    public void ACompleteActorReadSuppliesTheBaseStacksAndAnythingElseFallsBackToTheContainerRecord()
    {
        var container = new InventoryStack[] { new(Ammo, 7) };
        var complete = new ActorSetup("Raider", false, [new InventoryStack(Caps, 2)]);
        var partial = complete with { Complete = false, Stacks = [] };

        Assert.Same(complete.Stacks, ActorInventory.BaseStacks(complete, () => container));
        Assert.Same(container, ActorInventory.BaseStacks(partial, () => container));
        Assert.Same(container, ActorInventory.BaseStacks(null, () => container));
        Assert.Null(ActorInventory.BaseStacks(null, () => null));

        var ledger = new ContainerLedger();
        var access = new LedgerInventoryAccess(ledger, new PlayerItems(), key => key == Player, _ => null, _ => container, _ => false);
        Assert.True(access.TryAddItem(Crate, Caps, 1));
        Assert.Equal(7, access.Count(Crate, Ammo));
    }

    [Fact]
    public void TheRuntimeLedgerInventoryAccessWiringAppliesActorBaseStacksDeathStacksAndScriptAdds()
    {
        var ledger = new ContainerLedger();
        var setup = new ActorSetup("Raider", false, [new InventoryStack(Caps, 2)], DeathStacks: [new InventoryStack(Ammo, 1)]);
        var access = new LedgerInventoryAccess(ledger, new PlayerItems(), key => key == Player, _ => setup, _ => null, _ => true);
        Assert.True(access.TryAddItem(Crate, Caps, 1));
        Assert.Equal(1, access.Count(Crate, Ammo));
        Assert.Equal(4, access.Count(Crate, null));
    }

    [Fact]
    public void DeathStacksAreOnlyAppliedToAnExistingRowOfADeadActorWhoseReadIsComplete()
    {
        var setup = new ActorSetup("Raider", false, [new InventoryStack(Caps, 1)], DeathStacks: [new InventoryStack(Ammo, 2)]);
        var ledger = new ContainerLedger();
        var held = ledger.Freeze(Crate, setup.Stacks);
        var reads = 0;

        ActorInventory.ApplyDeathStacksIfDead(ledger, Crate, held, () => false, () => { reads++; return setup; });
        Assert.Equal(0, reads);
        Assert.Equal(0, held.CountOf(Ammo));

        ActorInventory.ApplyDeathStacksIfDead(ledger, Crate, held, () => true, () => setup with { Complete = false });
        ActorInventory.ApplyDeathStacksIfDead(ledger, Crate, held, () => true, () => null);
        Assert.Equal(0, held.CountOf(Ammo));
        Assert.False(ledger.HasDeathLoot(Crate));

        ActorInventory.ApplyDeathStacksIfDead(ledger, Crate, held, () => true, () => setup);
        Assert.Equal(2, held.CountOf(Ammo));
        Assert.True(ledger.HasDeathLoot(Crate));
    }

    [Fact]
    public void ADeathLootedRowIsNeverReadOrAskedWhetherTheActorIsDeadAgain()
    {
        var setup = new ActorSetup("Raider", false, [], DeathStacks: [new InventoryStack(Ammo, 2)]);
        var ledger = new ContainerLedger();
        var held = ledger.Freeze(Crate, new InventoryStack[0]);
        ledger.MarkDeathLoot(Crate);

        ActorInventory.ApplyDeathStacksIfDead(ledger, Crate, held, () => throw new Xunit.Sdk.XunitException("asked"), () => throw new Xunit.Sdk.XunitException("read"));

        Assert.Equal(0, held.CountOf(Ammo));
    }

    [Fact]
    public void RemoveAllThenOpeningADeadActorDoesNotReaddItsDeathStacks()
    {
        var ledger = new ContainerLedger();
        var dead = new ActorSetup("Raider", false, [new InventoryStack(Caps, 1)], DeathStacks: [new InventoryStack(Ammo, 1)]);
        var held = ActorInventory.Seed(ledger, Crate, dead)!;
        held.Clear();

        var opened = ActorInventory.Open(Crate, "base", new ActorRecords(dead), ledger, new TradeParty(new PlayerItems(), Caps, _ => 1), out var refusal);

        Assert.NotNull(opened);
        Assert.Empty(refusal);
        Assert.Empty(opened!.ContainerStacks);
        Assert.True(ledger.HasDeathLoot(Crate));
    }

    [Fact]
    public void IncompleteActorSeedDoesNotCreateARowOrDiscardAnExistingRow()
    {
        var ledger = new ContainerLedger();
        Assert.Null(ActorInventory.Seed(ledger, Crate, new ActorSetup("Raider", false, [], false)));
        Assert.Null(ledger.Find(Crate));

        var existing = ledger.Freeze(Crate, [new InventoryStack(Caps, 4)]);
        Assert.Same(existing, ActorInventory.Seed(ledger, Crate, new ActorSetup("Raider", false, [], false)));
        Assert.Equal(4, existing.CountOf(Caps));
    }
}

public sealed class ContainerReloadTests
{
    const string Ref = "000A01:Fallout4.esm";
    const string Item = "000B01:Fallout4.esm";

    sealed class Records : IContainerRecords
    {
        public ContainerSetup? Read(string refKey, string baseKey) => new("Chest", false, false, [new InventoryStack(Item, 2)]);
    }

    [Fact]
    public void AnOpenContainerFollowsALoadThatReplacesTheLedger()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        player.Add("P", 3);
        var open = PlacedContainerInventory.Open(Ref, "base", new Records(), ledger, player, out _)!;
        var sections = ContainerStateSave.Sections(ledger, player);

        ContainerStateSave.Apply(sections, ledger, player);
        open.Transfer(ContainerSide.Player, "P", 3);

        Assert.Equal(3, ledger.Find(Ref)!.CountOf("P"));
        Assert.Equal(0, player.CountOf("P"));
    }

    [Fact]
    public void AContainerAbsentFromTheSaveIsEmptiedAndDropped()
    {
        var ledger = new ContainerLedger();
        var held = ledger.Freeze(Ref, [new InventoryStack(Item, 2)]);
        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), ledger, new PlayerItems());
        Assert.Null(ledger.Find(Ref));
        Assert.Empty(held.Entries);
    }

    [Fact]
    public void ADuplicatedContainerRowKeepsTheFirst()
    {
        var json = "{\"version\":1,\"player\":[],\"containers\":[{\"ref\":\"" + Ref + "\",\"stacks\":[{\"id\":\"a\",\"count\":1}]},{\"ref\":\"" + Ref + "\",\"stacks\":[{\"id\":\"b\",\"count\":1}]}]}";
        var ledger = new ContainerLedger();
        ContainerStateSave.Apply(new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = System.Text.Encoding.UTF8.GetBytes(json) }, ledger, new PlayerItems());
        Assert.Equal(1, ledger.Find(Ref)!.CountOf("a"));
        Assert.Equal(0, ledger.Find(Ref)!.CountOf("b"));
    }
}

public class ActorInventoryTests
{
    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";
    const string Tea = "000101:a.esm";

    sealed class Records : IActorRecords
    {
        public int Reads { get; private set; }

        public bool Alive { get; set; }

        public HashSet<string> Partial { get; } = [];

        public ActorSetup? Read(string refKey, string baseKey)
        {
            Reads++;
            if (Partial.Contains(refKey)) return new ActorSetup("Vic", Alive, [new(Caps, 50)], false);
            return refKey == "bad" ? null : new ActorSetup("Vic", Alive, [new(Gun, 1), new(Caps, 50)]);
        }
    }

    sealed class Chests(string? key) : IVendorChests
    {
        public string? ChestKey(string npcRefKey, string npcBaseKey) => key;
    }

    static ActorInventory Open(Records records, ContainerLedger ledger, PlayerItems player)
    {
        var inventory = ActorInventory.Open("npc1", "base", records, ledger, new TradeParty(player, Caps, side => side == BarterSide.Player ? 0.5 : 1.5), out var refusal);
        Assert.Equal(string.Empty, refusal);
        return inventory!;
    }

    static PlayerItems Player(params InventoryStack[] stacks)
    {
        var player = new PlayerItems();
        player.Replace(stacks);
        return player;
    }

    [Fact]
    public void OpenFreezesBaseStacksOnceAndHidesCaps()
    {
        var records = new Records();
        var ledger = new ContainerLedger();
        var inventory = Open(records, ledger, Player());

        Assert.Equal(new[] { new InventoryStack(Gun, 1) }, ((IBarterLedger)inventory).VendorStacks);
        Assert.Equal(50, inventory.VendorCaps);
        Assert.Equal(0.5, inventory.PriceFactor(BarterSide.Player));
        Assert.Equal(1.5, inventory.PriceFactor(BarterSide.Vendor));
        Assert.Equal(new[] { "npc1" }, ledger.References);
    }

    [Fact]
    public void ReopeningKeepsRuntimeChangesInsteadOfRereadingBaseStacks()
    {
        var ledger = new ContainerLedger();
        var first = Open(new Records(), ledger, Player());
        first.Add(Tea, 3);
        Assert.True(first.Remove(Gun, 1));

        var second = Open(new Records(), ledger, Player());

        Assert.Equal(new[] { new InventoryStack(Caps, 50), new InventoryStack(Tea, 3) }, second.ContainerStacks);
        Assert.Equal(2, first.Revision);
        Assert.False(first.Remove(Gun, 1));
    }

    [Fact]
    public void UnreadableActorRefusesToOpen()
    {
        var inventory = ActorInventory.Open("bad", "base", new Records(), new ContainerLedger(), new TradeParty(Player(), Caps, _ => 1), out var refusal);

        Assert.Null(inventory);
        Assert.Equal(ActorInventory.MissingText, refusal);
    }

    [Fact]
    public void APartialReadRefusesAndIsNotCachedSoTheNextOpenReadsAgain()
    {
        var records = new Records();
        records.Partial.Add("npc1");
        var ledger = new ContainerLedger();

        var first = ActorInventory.Open("npc1", "base", records, ledger, new TradeParty(Player(), Caps, _ => 1), out var refusal);

        Assert.Null(first);
        Assert.Equal(ActorInventory.PartialText, refusal);
        Assert.Null(ledger.Find("npc1"));

        records.Partial.Clear();
        var second = Open(records, ledger, Player());

        Assert.Equal(new[] { new InventoryStack(Gun, 1) }, ((IBarterLedger)second).VendorStacks);
        Assert.Equal(2, records.Reads);
    }

    [Fact]
    public void APartialReadOfOneActorDoesNotHideAnother()
    {
        var records = new Records();
        records.Partial.Add("npc1");
        var ledger = new ContainerLedger();

        Assert.Null(ActorInventory.Open("npc1", "base", records, ledger, new TradeParty(Player(), Caps, _ => 1), out _));
        var other = ActorInventory.Open("npc2", "base", records, ledger, new TradeParty(Player(), Caps, _ => 1), out var refusal);

        Assert.NotNull(other);
        Assert.Equal(string.Empty, refusal);
        Assert.Equal(new[] { "npc2" }, ledger.References);
    }

    [Fact]
    public void AFrozenActorKeepsItsStacksWhenALaterReadIsPartial()
    {
        var records = new Records();
        var ledger = new ContainerLedger();
        Open(records, ledger, Player());
        records.Partial.Add("npc1");

        var again = Open(records, ledger, Player());

        Assert.Equal(new[] { new InventoryStack(Gun, 1) }, ((IBarterLedger)again).VendorStacks);
    }

    [Fact]
    public void BuyMovesItemAndCapsBothWays()
    {
        var player = Player(new InventoryStack(Caps, 100));
        var inventory = Open(new Records(), new ContainerLedger(), player);

        var result = inventory.Commit([new BarterLine(BarterSide.Vendor, Gun, 1)], -30);

        Assert.True(result.Ok);
        Assert.Equal(new[] { new InventoryStack(Caps, 70), new InventoryStack(Gun, 1) }, player.Stacks);
        Assert.Equal(new[] { new InventoryStack(Caps, 80) }, inventory.ContainerStacks);
        Assert.Equal(1, inventory.Revision);
    }

    [Fact]
    public void SellMovesItemToVendorAndPaysPlayer()
    {
        var player = Player(new InventoryStack(Tea, 4));
        var inventory = Open(new Records(), new ContainerLedger(), player);

        var result = inventory.Commit([new BarterLine(BarterSide.Player, Tea, 3)], 12);

        Assert.True(result.Ok);
        Assert.Equal(new[] { new InventoryStack(Tea, 1), new InventoryStack(Caps, 12) }, player.Stacks);
        Assert.Equal(new[] { new InventoryStack(Gun, 1), new InventoryStack(Caps, 38), new InventoryStack(Tea, 3) }, inventory.ContainerStacks);
    }

    [Fact]
    public void FailedCommitChangesNothing()
    {
        var player = Player(new InventoryStack(Tea, 1), new InventoryStack(Caps, 5));
        var inventory = Open(new Records(), new ContainerLedger(), player);
        var playerBefore = player.Stacks.ToArray();
        var vendorBefore = inventory.ContainerStacks.ToArray();

        Assert.Equal(ActorInventory.NotEnoughText, inventory.Commit([new BarterLine(BarterSide.Player, Tea, 2)], 0).Reason);
        Assert.Equal(ActorInventory.NotEnoughText, inventory.Commit([new BarterLine(BarterSide.Vendor, Gun, 1), new BarterLine(BarterSide.Vendor, Gun, 1)], 0).Reason);
        Assert.Equal(ActorInventory.ShortCapsText, inventory.Commit([new BarterLine(BarterSide.Vendor, Gun, 1)], -6).Reason);
        Assert.Equal(ActorInventory.CapsLineText, inventory.Commit([new BarterLine(BarterSide.Vendor, Caps, 1)], 0).Reason);

        Assert.Equal(playerBefore, player.Stacks);
        Assert.Equal(vendorBefore, inventory.ContainerStacks);
        Assert.Equal(0, inventory.Revision);
    }

    [Fact]
    public void CapsLineIsRefusedInAnyCaseAndMinValueNetIsShort()
    {
        var inventory = Open(new Records(), new ContainerLedger(), Player(new InventoryStack(Caps, 5)));

        Assert.Equal(ActorInventory.CapsLineText, inventory.Commit([new BarterLine(BarterSide.Vendor, "00000F:FO4.ESM", 1)], 0).Reason);
        Assert.Equal(ActorInventory.ShortCapsText, inventory.Commit([], int.MinValue).Reason);
    }

    [Fact]
    public void MixedBasketSwapsBothItemsAndNetsCaps()
    {
        var player = Player(new InventoryStack(Tea, 2), new InventoryStack(Caps, 10));
        var inventory = Open(new Records(), new ContainerLedger(), player);

        var result = inventory.Commit([new BarterLine(BarterSide.Vendor, Gun, 1), new BarterLine(BarterSide.Player, Tea, 2)], -4);

        Assert.True(result.Ok);
        Assert.Equal(new[] { new InventoryStack(Caps, 6), new InventoryStack(Gun, 1) }, player.Stacks);
        Assert.Equal(new[] { new InventoryStack(Caps, 54), new InventoryStack(Tea, 2) }, inventory.ContainerStacks);
    }

    [Fact]
    public void InvestIsRefused()
    {
        var inventory = Open(new Records(), new ContainerLedger(), Player());

        Assert.False(inventory.CanInvest);
        Assert.Equal(0, inventory.InvestAmount);
        Assert.Equal(new ActionResultShape(false, ActorInventory.NoInvestText), Shape(inventory.Invest()));
    }

    record ActionResultShape(bool Ok, string Reason);

    static ActionResultShape Shape(OpenCommonwealth.Services.Ui.Menus.ActionResult result) => new(result.Ok, result.Reason);

    [Fact]
    public void LivingActorCannotBeLootedButADeadOneCan()
    {
        var player = Player();
        var alive = new Records { Alive = true };
        var living = (IContainerInventory)Open(alive, new ContainerLedger(), player);
        Assert.Equal(ActorInventory.AliveText, living.Refusal(ContainerSide.Container, Gun, 1));
        Assert.Equal(TransferStatus.Refused, living.Transfer(ContainerSide.Container, Gun, 1).Status);

        var corpse = (IContainerInventory)Open(new Records(), new ContainerLedger(), player);
        Assert.Equal(string.Empty, corpse.Refusal(ContainerSide.Container, Gun, 1));
        Assert.Equal(TransferStatus.Done, corpse.Transfer(ContainerSide.Container, Gun, 1).Status);
        Assert.Equal(TransferStatus.Refused, corpse.Transfer(ContainerSide.Container, Gun, 1).Status);
        Assert.Equal(new[] { new InventoryStack(Gun, 1) }, player.Stacks);
        Assert.Equal(new[] { new InventoryStack(Caps, 50) }, corpse.ContainerStacks);
    }

    [Fact]
    public void ActorStockSurvivesSaveAndLoad()
    {
        var ledger = new ContainerLedger();
        var player = Player(new InventoryStack(Caps, 100));
        Open(new Records(), ledger, player).Commit([new BarterLine(BarterSide.Vendor, Gun, 1)], -30);
        var sections = ContainerStateSave.Sections(ledger, player);

        var loadedLedger = new ContainerLedger();
        var loadedPlayer = new PlayerItems();
        ContainerStateSave.Apply(sections, loadedLedger, loadedPlayer);
        var reopened = Open(new Records(), loadedLedger, loadedPlayer);

        Assert.Equal(new[] { new InventoryStack(Caps, 80) }, reopened.ContainerStacks);
        Assert.Equal(new[] { new InventoryStack(Caps, 70), new InventoryStack(Gun, 1) }, loadedPlayer.Stacks);
    }

    [Fact]
    public void TradeOutcomeOpensBarterOnlyWhenAChestIsKnown()
    {
        Assert.Equal(new NpcTradeDecision(TradeRoute.Barter, "chest:a.esm"),
            NpcTradeRoute.Decide(DialogueOutcome.Trade, new Chests("chest:a.esm"), "npc1", "base"));
        Assert.Equal(new NpcTradeDecision(TradeRoute.NoVendorChest),
            NpcTradeRoute.Decide(DialogueOutcome.Trade, new Chests(null), "npc1", "base"));
        Assert.Equal(new NpcTradeDecision(TradeRoute.NoVendorChest),
            NpcTradeRoute.Decide(DialogueOutcome.Trade, new NoVendorChests(), "npc1", "base"));
        Assert.Equal(new NpcTradeDecision(TradeRoute.NotTrade),
            NpcTradeRoute.Decide(DialogueOutcome.Left, new Chests("chest:a.esm"), "npc1", "base"));
    }

    [Fact]
    public void A_companions_stock_moves_both_ways_and_survives_save_and_load()
    {
        var ledger = new ContainerLedger();
        var player = Player(new InventoryStack(Tea, 2));
        var companion = (IContainerInventory)Open(new Records(), ledger, player);

        Assert.Equal(TransferStatus.Done, companion.Transfer(ContainerSide.Player, Tea, 2).Status);
        Assert.Equal(TransferStatus.Done, companion.Transfer(ContainerSide.Container, Gun, 1).Status);
        var loadedLedger = new ContainerLedger();
        var loadedPlayer = new PlayerItems();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, player), loadedLedger, loadedPlayer);
        var reopened = Open(new Records(), loadedLedger, loadedPlayer);

        Assert.Equal(new[] { new InventoryStack(Gun, 1) }, loadedPlayer.Stacks);
        Assert.Equal(new[] { new InventoryStack(Caps, 50), new InventoryStack(Tea, 2) }, reopened.ContainerStacks.OrderBy(s => s.Id, System.StringComparer.Ordinal));
    }
}

public class ActorDeathLootTests
{
    const string Caps = "00000f:Fallout4.esm";
    const string Gun = "000040:Fallout4.esm";
    const string Armor = "000021:Fallout4.esm";
    const string Chem = "000031:Fallout4.esm";

    sealed class Actors(ActorSetup? setup) : IActorRecords
    {
        public int Reads { get; private set; }

        public ActorSetup? Read(string refKey, string baseKey)
        {
            Reads++;
            return setup;
        }
    }

    static InventoryStack Stack(string id, int count) => new(id, count);

    static ActorSetup Corpse(bool complete = true) => new("Vic", false, [Stack(Gun, 1)], complete, [Stack(Armor, 1), Stack(Chem, 2)]);

    static ActorInventory? Open(ActorSetup? setup, ContainerLedger ledger) =>
        ActorInventory.Open("npc1", "base", new Actors(setup), ledger, new TradeParty(new PlayerItems(), Caps, _ => 1), out _);

    static IEnumerable<InventoryStack> Row(ContainerLedger ledger) => ledger.Find("npc1")!.Stacks.OrderBy(stack => stack.Id, System.StringComparer.Ordinal);

    [Fact]
    public void A_first_corpse_open_holds_the_carried_stacks_with_the_worn_and_death_stacks_and_marks_it()
    {
        var ledger = new ContainerLedger();

        Assert.NotNull(Open(Corpse(), ledger));

        Assert.Equal(new[] { Stack(Gun, 1), Stack(Armor, 1), Stack(Chem, 2) }.OrderBy(stack => stack.Id, System.StringComparer.Ordinal), Row(ledger));
        Assert.True(ledger.HasDeathLoot("npc1"));
    }

    [Fact]
    public void A_reopen_does_not_add_the_death_stacks_again_after_the_player_took_some()
    {
        var ledger = new ContainerLedger();
        Open(Corpse(), ledger)!.Transfer(ContainerSide.Container, Armor, 1);

        Open(Corpse(), ledger);

        Assert.Equal(0, ledger.Find("npc1")!.CountOf(Armor));
        Assert.Equal(2, ledger.Find("npc1")!.CountOf(Chem));
    }

    [Fact]
    public void A_living_read_freezes_only_the_carried_stacks_and_the_later_corpse_open_adds_the_rest_once()
    {
        var ledger = new ContainerLedger();
        ledger.Freeze("npc1", new[] { Stack(Gun, 1) });
        ledger.Find("npc1")!.Remove(Gun, 1);

        Open(new ActorSetup("Vic", false, [Stack(Gun, 1)]), ledger);
        Assert.False(ledger.HasDeathLoot("npc1"));
        Assert.Equal(0, ledger.Find("npc1")!.CountOf(Armor));

        Open(Corpse(), ledger);
        Open(Corpse(), ledger);

        Assert.Equal(new[] { Stack(Armor, 1), Stack(Chem, 2) }.OrderBy(stack => stack.Id, System.StringComparer.Ordinal), Row(ledger));
        Assert.True(ledger.HasDeathLoot("npc1"));
    }

    [Fact]
    public void An_incomplete_corpse_read_adds_and_marks_nothing()
    {
        var ledger = new ContainerLedger();
        ledger.Freeze("npc1", new[] { Stack(Gun, 1) });

        Open(Corpse(complete: false), ledger);

        Assert.False(ledger.HasDeathLoot("npc1"));
        Assert.Equal(new[] { Stack(Gun, 1) }, ledger.Find("npc1")!.Stacks);
    }

    [Fact]
    public void The_prompt_counts_death_stacks_not_yet_added_and_stops_once_the_row_is_taken_clean()
    {
        var ledger = new ContainerLedger();
        var empty = new ActorSetup("Vic", false, [], true, [Stack(Armor, 1)]);

        Assert.True(ActorLoot.HasItems(new Actors(empty), ledger, "npc1", "base"));

        ledger.Freeze("npc1", new List<InventoryStack>());
        Assert.True(ActorLoot.HasItems(new Actors(empty), ledger, "npc1", "base"));

        ledger.MarkDeathLoot("npc1");
        var reads = new Actors(empty);
        Assert.False(ActorLoot.HasItems(reads, ledger, "npc1", "base"));
        Assert.Equal(0, reads.Reads);
        Assert.False(ActorLoot.HasItems(new Actors(new ActorSetup("Vic", false, [], true, [])), new ContainerLedger(), "npc1", "base"));
    }

    [Fact]
    public void The_death_loot_mark_survives_save_and_load_and_a_save_without_it_clears_it()
    {
        var ledger = new ContainerLedger();
        Open(Corpse(), ledger);

        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, new PlayerItems()), loaded, new PlayerItems());

        Assert.True(loaded.HasDeathLoot("NPC1"));
        Open(Corpse(), loaded);
        Assert.Equal(1, loaded.Find("npc1")!.CountOf(Armor));

        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), loaded, new PlayerItems());
        Assert.False(loaded.HasDeathLoot("npc1"));
    }

    [Fact]
    public void A_death_loot_mark_alone_makes_the_ledger_non_empty()
    {
        var ledger = new ContainerLedger();
        ledger.MarkDeathLoot("npc1");

        Assert.False(ledger.IsEmpty);
        Assert.Contains("deathLoot", System.Text.Encoding.UTF8.GetString(ContainerStateSave.Sections(ledger, new PlayerItems())[ContainerStateSave.SectionName]));
    }
}

public sealed class PlayerBaseSeedTests
{
    private const string Player = "000100:T.esm", Template = "000101:T.esm", Caps = "000200:T.esm", Note = "000201:T.esm";
    private const string Outfit = "000300:T.esm", Suit = "000301:T.esm", Perk = "000400:T.esm", NextPerk = "000401:T.esm";

    private readonly PlayerItems _items = new();
    private readonly PlayerPerks _perks = new();
    private readonly PlayerBaseSeed _seed;

    public PlayerBaseSeedTests() => _seed = new PlayerBaseSeed(_items, _perks);

    private static FakeRecordReader World()
    {
        var reader = new FakeRecordReader();
        var player = reader.Add(Player, "NPC_", "Player");
        player.Lists["NPC_\\ItemObject"] = [Caps, Note];
        player.Lists["NPC_\\ItemCount"] = ["5", "1"];
        player.Links["DOFT"] = [Outfit];
        player.HasPerks = true;
        player.Perks.Add(new HeldPerk(FakeRecordReader.Key(Perk), 1));
        reader.InventoryTemplates[Player] = (NpcTemplateReason.Own, Player, null);
        reader.Add(Caps, "MISC");
        reader.Add(Note, "BOOK");
        reader.Add(Outfit, "OTFT").Links["INAM"] = [Suit];
        reader.Add(Suit, "ARMO").Scalars[PlayerInventoryItems.ArmorMaskPath] = "8";
        reader.Add(Perk, "PERK");
        return reader;
    }

    private PlayerBaseSeedResult Seed(FakeRecordReader? reader = null, bool loadingSave = false) =>
        _seed.Seed(reader ?? World(), loadingSave, level: 1);

    [Fact]
    public void ANewGameGivesTheBaseItemsWearsTheOutfitAndHoldsThePerk()
    {
        var equipment = new PlayerEquipment();

        Assert.Equal(PlayerBaseSeedResult.Seeded, Seed());
        _seed.Wear(equipment);

        Assert.Equal(5, _items.CountOf(Caps));
        Assert.Equal(1, _items.CountOf(Note));
        Assert.Equal(1, _items.CountOf(Suit));
        Assert.True(equipment.IsEquipped(Suit));
        Assert.True(_perks.Has(Perk));
    }

    [Fact]
    public void ItemsComeFromTheInventoryTemplate()
    {
        var reader = World();
        var template = reader.Add(Template, "NPC_");
        template.Lists["NPC_\\ItemObject"] = [Note];
        template.Lists["NPC_\\ItemCount"] = ["3"];
        reader.InventoryTemplates[Player] = (NpcTemplateReason.TemplateNpc, Template, null);

        Seed(reader);

        Assert.Equal(3, _items.CountOf(Note));
        Assert.Equal(0, _items.CountOf(Caps));
    }

    [Fact]
    public void ALoadedSaveAndALaterHostStartAddNothing()
    {
        Assert.Equal(PlayerBaseSeedResult.Skipped, Seed(loadingSave: true));
        Assert.Equal(PlayerBaseSeedResult.Skipped, Seed());

        Assert.Empty(_items.Entries);
        Assert.True(_perks.IsEmpty);
    }

    [Fact]
    public void SavedCountsAreUnchangedAfterALoad()
    {
        Seed();
        var saved = ContainerStateSave.Sections(new ContainerLedger(), _items);

        ContainerStateSave.Apply(saved, new ContainerLedger(), _items);

        Assert.Equal(PlayerBaseSeedResult.Skipped, Seed());
        Assert.Equal(5, _items.CountOf(Caps));
        Assert.Equal(1, _items.CountOf(Suit));
    }

    [Fact]
    public void ASecondNewGameGivesTheSameCounts()
    {
        Seed();

        _items.Clear();
        _perks.Clear();
        _seed.NewGame();
        Seed();

        Assert.Equal(5, _items.CountOf(Caps));
        Assert.Equal(1, _items.CountOf(Note));
        Assert.Equal(1, _items.CountOf(Suit));
    }

    [Fact]
    public void AnUnreadablePlayerRecordGivesNothingAndCanBeRetried()
    {
        var reader = World();
        reader.Records[Player].HasPerks = false;

        Assert.Equal(PlayerBaseSeedResult.Unreadable, Seed(reader));
        Assert.Empty(_items.Entries);

        reader.Records[Player].HasPerks = true;

        Assert.Equal(PlayerBaseSeedResult.Seeded, Seed(reader));
        Assert.Equal(5, _items.CountOf(Caps));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APlayerAlreadyHoldingItemsOrPerksIsSkipped(bool holdsItems)
    {
        if (holdsItems) _items.Add(Note, ItemState.Plain, 1);
        else _perks.Add(Perk, 1, []);

        Assert.Equal(PlayerBaseSeedResult.Skipped, Seed());
        Assert.Equal(0, _items.CountOf(Caps));
    }

    [Fact]
    public void AnUnreadableDefaultModListGivesNothing()
    {
        var reader = World();
        reader.Failing.Add(Suit + "|ARMO\\ObjectTemplateDefault");

        Assert.Equal(PlayerBaseSeedResult.Unreadable, Seed(reader));
        Assert.Empty(_items.Entries);
    }

    [Fact]
    public void ABasePerkKeepsItsRecordedRank()
    {
        var reader = World();
        reader.Records[Perk].Scalars["PERK\\NextPerk"] = NextPerk;
        reader.Add(NextPerk, "PERK");
        reader.Records[Player].Perks[0] = new HeldPerk(FakeRecordReader.Key(Perk), 2);

        Seed(reader);

        Assert.Equal(2, _perks.RankOf(Perk));
        Assert.True(_perks.Has(NextPerk));
        Assert.Equal([NextPerk], _perks.RankRecords(Perk));
    }

    [Fact]
    public void AnUnreadableRankChainGivesNothing()
    {
        var reader = World();
        reader.Records[Player].Perks[0] = new HeldPerk(FakeRecordReader.Key(Perk), 2);
        reader.Failing.Add(Perk + "|PERK\\NextPerk");

        Assert.Equal(PlayerBaseSeedResult.Unreadable, Seed(reader));

        Assert.Empty(_items.Entries);
        Assert.True(_perks.IsEmpty);
    }

    [Fact]
    public void AnEmptyLoadedSaveAddsNothingUntilTheNextNewGame()
    {
        _perks.Apply(new Dictionary<string, byte[]>());

        Assert.Equal(PlayerBaseSeedResult.Skipped, Seed());
        Assert.Empty(_items.Entries);

        _seed.NewGame();

        Assert.Equal(PlayerBaseSeedResult.Seeded, Seed());
    }

    [Fact]
    public void AnEmptiedPlayerIsNotSeededAgain()
    {
        Seed();
        _items.Clear();
        _perks.Clear();

        Assert.Equal(PlayerBaseSeedResult.Skipped, Seed());
        Assert.Empty(_items.Entries);
    }

    [Fact]
    public void ArmorAlreadyWornIsKept()
    {
        var equipment = new PlayerEquipment();
        Seed();
        equipment.Wear(Note, _items.NewState(Note), 8);

        _seed.Wear(equipment);

        Assert.True(equipment.IsEquipped(Note));
        Assert.False(equipment.IsEquipped(Suit));
    }

    [Fact]
    public void ADroppedOutfitIsNotWorn()
    {
        var equipment = new PlayerEquipment();
        Seed();

        _seed.DropPending();
        _seed.Wear(equipment);

        Assert.False(equipment.IsEquipped(Suit));
    }

    [Fact]
    public void AStackThatDoesNotFitIsReported()
    {
        var reader = World();
        reader.Records[Player].Lists["NPC_\\ItemObject"] = [Suit];
        reader.Records[Player].Lists["NPC_\\ItemCount"] = [int.MaxValue.ToString()];

        Seed(reader);

        Assert.Equal([Suit], _seed.Refused);
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;

public sealed class ContainerArtTests
{
    private const string M = ContainerArt.M;

    private sealed class Rules : IContainerRules
    {
        public ContainerMode Mode => ContainerMode.Loot;

        public string Title => "Crate";

        public string PlayerListHeader => "Your stuff";

        public double CarryLimit => 50;

        public int Revision => 0;

        public IReadOnlyList<ContainerStack> ContainerStacks { get; } =
            [new("a", "Alpha", 1), new("b", "Bulk", 12, 0.5, 3)];

        public IReadOnlyList<ContainerStack> PlayerStacks { get; } = [new("p", "Pebble", 2, 1.5, 4)];

        public string Refusal(ContainerSide from, string itemId, int count) => string.Empty;

        public int Chance(ContainerSide from, string itemId) => 0;

        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count) => new(TransferStatus.Done);
    }

    private static ContainerController New() => new(new Rules());

    [Fact]
    public void Both_lists_bind_their_rows_and_only_the_active_side_is_highlighted()
    {
        var c = New();
        var b = ContainerArt.Build(c);

        Assert.Equal([new SwfListRow("Alpha", true), new SwfListRow("Bulk (12)", false)], b.Lists[ContainerArt.ContainerAnchor]);
        Assert.Equal([new SwfListRow("Pebble (2)", false)], b.Lists[ContainerArt.PlayerAnchor]);

        c.Handle(MenuInputAction.Right);
        b = ContainerArt.Build(c);
        Assert.Equal([new SwfListRow("Pebble (2)", true)], b.Lists[ContainerArt.PlayerAnchor]);
        Assert.DoesNotContain(true, b.Lists[ContainerArt.ContainerAnchor].Select(r => r.Selected));
    }

    [Fact]
    public void Headers_weight_and_hidden_clips_follow_the_container_state()
    {
        var b = ContainerArt.Build(New());

        Assert.Equal("Your stuff", b.Text[M + "PlayerInventory_mc/PlayerListHeader/textField"]);
        Assert.Equal("CRATE", b.Text[M + "ContainerInventory_mc/ContainerListHeader/textField"]);
        Assert.Equal("3/50", b.Text[M + "PlayerInventory_mc/PlayerWeight_tf"]);
        Assert.Contains(M + "QuantityMenu_mc", b.Hide);
        Assert.Contains(M + "PickpocketInfo_mc/Caption_tf", b.Hide);
        Assert.Contains(M + "PickpocketInfo_mc/Percent_tf", b.Hide);
        Assert.DoesNotContain(M + "PickpocketInfo_mc", b.Hide);
        Assert.Contains(M + "PlayerInventory_mc/PlayerCaps_tf", b.Hide);
        Assert.Equal(new HashSet<string> { ContainerArt.ContainerAnchor, ContainerArt.PlayerAnchor }, b.Headers);
    }

    [Fact]
    public void Picking_a_quantity_shows_the_widget_with_the_count_and_a_thumb_offset()
    {
        var c = New();
        c.Handle(MenuInputAction.Down);
        c.Handle(MenuInputAction.Accept);
        c.Handle(MenuInputAction.Left);
        c.Handle(MenuInputAction.Left);
        var b = ContainerArt.Build(c, null, true, SwfTranslations.Parse(Encoding.UTF8.GetBytes("$QUANTITY\tQUANTITY\n$CAPS\tCAPS\n")));
        const string Q = M + "QuantityMenu_mc";

        Assert.DoesNotContain(Q, b.Hide);
        Assert.Equal("10", b.Text[Q + "/Value_tf"]);
        Assert.Equal("QUANTITY", b.Text[Q + "/Label_tf"]);
        Assert.Equal("CAPS", b.Text[Q + "/CapsLabel_tf"]);
        Assert.Equal("30", b.Text[Q + "/TotalValue_tf"]);
        var thumb = b.Place[Q + "/QuantityScrollbar_mc/Thumb_mc"];
        Assert.Equal(ContainerArt.ThumbDelta(10, 12), thumb.Tx, 6);
        Assert.Empty(b.Sprites);
        Assert.Contains(c.DetailLines, l => l.Text.StartsWith("Quantity 10", StringComparison.Ordinal));
    }

    [Fact]
    public void The_card_draws_only_from_the_card_template_and_nothing_without_it()
    {
        var c = New();

        Assert.Empty(ContainerArt.Build(c, null, false).Sprites);
        Assert.NotEmpty(ContainerArt.Build(c).Sprites);
    }

    [Fact]
    public void The_thumb_follows_the_scrollbar_rule_from_zero_to_the_full_count()
    {
        var scale = ContainerArt.ScrollbarScale;
        Assert.Equal((ContainerArt.TrackX - ContainerArt.ThumbDesignX) * scale, ContainerArt.ThumbDelta(0, 8), 6);
        Assert.Equal((ContainerArt.TrackX + ContainerArt.TrackWidth - ContainerArt.ThumbWidth - ContainerArt.ThumbDesignX) * scale, ContainerArt.ThumbDelta(8, 8), 6);
        Assert.Equal((ContainerArt.ThumbDelta(0, 8) + ContainerArt.ThumbDelta(8, 8)) / 2, ContainerArt.ThumbDelta(4, 8), 6);
        Assert.Equal(ContainerArt.ThumbDelta(8, 8), ContainerArt.ThumbDelta(99, 8), 6);
    }

    [Fact]
    public void The_card_entries_carry_value_and_weight_of_the_shown_stack_and_hide_while_picking()
    {
        var c = New();
        c.Handle(MenuInputAction.Down);

        Assert.Equal([new CardEntry(ItemCardArt.ValueKey, "3"), new CardEntry(ItemCardArt.WeightKey, "0.5")], c.CardEntries);
        Assert.Equal(2, ContainerArt.Build(c).Sprites.Count);
        c.Handle(MenuInputAction.Accept);
        Assert.Empty(ContainerArt.Build(c).Sprites);
    }

    [Fact]
    public void Only_the_active_header_keeps_its_arrows_and_both_lists_get_a_bracket()
    {
        var b = ContainerArt.Build(New());

        Assert.DoesNotContain(ContainerArt.ContainerAnchor + "/RightArrow", b.Hide);
        Assert.Contains(ContainerArt.PlayerAnchor + "/LeftArrow", b.Hide);
        Assert.Contains(ContainerArt.PlayerAnchor + "/RightArrow", b.Hide);
        Assert.Equal(new[] { ContainerArt.ContainerAnchor, ContainerArt.PlayerAnchor }, b.Brackets.Select(x => x.Header).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void A_window_over_nine_rows_scrolls_with_the_selection_and_reports_its_first_row()
    {
        var rows = Enumerable.Range(0, 20).Select(i => new SwfListRow("r" + i, i == 15)).ToList();
        var window = SwfBindings.Window(rows);

        Assert.Equal(7, window.First);
        Assert.Equal("r7", window.Rows[0].Text);
        Assert.True(window.MoreAbove);
        Assert.True(window.MoreBelow);
    }

    [Fact]
    public void Hovering_a_row_inside_the_window_keeps_the_scroll_position()
    {
        var scroll = new SwfScroll();
        List<SwfListRow> Rows(int selected) => Enumerable.Range(0, 20).Select(i => new SwfListRow("r" + i, i == selected)).ToList();

        Assert.Equal(7, SwfScroll.Window(scroll, "a", Rows(15)).First);
        Assert.Equal(7, SwfScroll.Window(scroll, "a", Rows(8)).First);
        Assert.Equal(7, scroll.First("a"));
        Assert.Equal(3, SwfScroll.Window(scroll, "a", Rows(3)).First);
        Assert.Equal(0, SwfBindings.Window(Rows(8)).First);
    }

    [Fact]
    public void The_stateless_window_is_unchanged_for_a_short_list_and_no_selection()
    {
        var rows = Enumerable.Range(0, 4).Select(i => new SwfListRow("r" + i, false)).ToList();

        Assert.Equal(0, SwfBindings.Window(rows, 9, 5).First);
    }

    private static void Collect(SwfNode node, HashSet<string> into)
    {
        into.Add(node.Path);
        foreach (var child in node.Children)
            Collect(child, into);
    }

    [InterfaceArchiveFact(true)]
    public void Every_bound_path_exists_in_the_real_container_movie()
    {
        var movieBytes = Fo4Data.Read(ContainerArt.Movie);
        Assert.NotNull(movieBytes);
        using var stage = SwfStage.Read(movieBytes);
        var paths = new HashSet<string>();
        Collect(stage.Root, paths);
        var c = New();
        c.Handle(MenuInputAction.Down);
        c.Handle(MenuInputAction.Accept);
        foreach (var b in new[] { ContainerArt.Build(New()), ContainerArt.Build(c) })
        {
            var bound = b.Hide.Concat(b.Show).Concat(b.Text.Keys).Concat(b.Place.Keys).Concat(b.Lists.Keys)
                .Concat(b.Headers.SelectMany(h => new[] { h, h + "/textField", h + "/RightArrow" }));
            foreach (var bind in bound)
                Assert.Contains(bind, paths);
        }
    }

    private static SwfNode? Find(SwfNode node, string path) =>
        node.Path == path ? node : node.Children.Select(c => Find(c, path)).FirstOrDefault(n => n is not null);

    private static IEnumerable<SwfNode> Leaves(SwfNode node) =>
        node.Children.Count == 0 ? [node] : node.Children.SelectMany(Leaves);

    private static SwfStage? Open(SwfReadOptions options) =>
        Fo4Data.Read(ContainerArt.Movie) is { } movieBytes ? SwfStage.Read(movieBytes, options) : null;

    [InterfaceArchiveFact(true)]
    public void The_settled_read_makes_the_bracket_art_visible_and_the_plain_read_does_not()
    {
        const string Panel = M + "PlayerInventory_mc/PlayerBracketBackground_mc";
        using (var settled = Open(ContainerArt.Read))
        {
            Assert.NotNull(settled);
            Assert.All(Leaves(Find(settled.Root, Panel)!), n => Assert.False(n.Effects.HasTint && n.Effects.Tint.A <= 0));
            var thumb = Find(settled.Root, M + "QuantityMenu_mc/QuantityScrollbar_mc/Thumb_mc")!;
            Assert.All(Leaves(thumb), n => Assert.False(n.Effects.HasTint && n.Effects.Tint.A <= 0));
        }
        using var plain = Open(SwfReadOptions.None);
        Assert.Contains(Leaves(Find(plain!.Root, Panel)!), n => n.Effects.HasTint && n.Effects.Tint.A <= 0);
    }

    [InterfaceArchiveFact(true)]
    public void The_bracket_edges_and_scrollbar_numbers_match_the_real_movie()
    {
        using var stage = Open(ContainerArt.Read);
        Assert.NotNull(stage);
        double Right(string panel) => Find(stage.Root, panel)!.Local.Tx + Leaves(Find(stage.Root, panel)!).First().Bounds!.Value.W;
        Assert.Equal(ContainerArt.PlayerRight, Right(M + "PlayerInventory_mc/PlayerBracketBackground_mc"), 1);
        Assert.Equal(ContainerArt.ContainerRight, Right(M + "ContainerInventory_mc/ContainerBracketBackground_mc"), 1);
        Assert.Equal(ContainerArt.HintTop, Find(stage.Root, M + "ButtonHintBar_mc")!.Local.Ty, 1);
        var card = Find(stage.Root, M + "ItemCard_mc")!.Local;
        Assert.Equal((1.0, 1.0), (card.A, card.D));
        Assert.Equal((ItemCardArt.OriginX, ItemCardArt.OriginY), (card.Tx, card.Ty));
        foreach (var panel in new[] { M + "PlayerInventory_mc/PlayerBracketBackground_mc", M + "ContainerInventory_mc/ContainerBracketBackground_mc" })
        {
            var node = Find(stage.Root, panel)!;
            Assert.Equal(ContainerArt.Bottom, node.Local.Ty + Leaves(node).First().Bounds!.Value.H, 0.05);
        }
        var bar = M + "QuantityMenu_mc/QuantityScrollbar_mc";
        Assert.Equal(ContainerArt.ScrollbarScale, Find(stage.Root, bar)!.Local.A, 2);
        Assert.Equal(ContainerArt.TrackX, Find(stage.Root, bar + "/Track_mc")!.Local.Tx, 2);
        Assert.Equal(ContainerArt.ThumbDesignX, Find(stage.Root, bar + "/Thumb_mc")!.Local.Tx, 2);
    }
}

}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;




public class PlacedContainerTests
{
    const string Ref = "000ABC:Fallout4.esm";
    const string Base = "000123:Fallout4.esm";

    sealed class FakeRecords : IContainerRecords
    {
        public ContainerSetup? Setup { get; set; } = new("Footlocker", false, false,
            new[] { new InventoryStack("A", 2), new InventoryStack("B", 12) });

        public int Reads { get; private set; }

        public ContainerSetup? Read(string refKey, string baseKey)
        {
            Reads++;
            return Setup;
        }
    }

    sealed class FakeItems : IItemRecords
    {
        public ItemRecord? Find(string id) => new(id, "MISC", "Item " + id, 1, 0.5);
    }

    static PlacedContainerInventory Open(FakeRecords records, ContainerLedger ledger, PlayerItems player) =>
        PlacedContainerInventory.Open(Ref, Base, records, ledger, player, out _)!;

    [Fact]
    public void Item_runs_come_from_the_typed_container_rows_in_stored_order_and_keep_the_stored_count()
    {
        var rows = new[]
        {
            new ItemAmount(new FormKey("Fallout4.esm", 0x800), 5),
            new ItemAmount(new FormKey("Mod.esp", 0x01000000), -1),
        };
        var runs = RadicleContainerRecords.Runs(rows);
        Assert.Equal(new[] { new InventoryStack("000800:Fallout4.esm", 5), new InventoryStack("1000000:Mod.esp", -1) }, runs);
        Assert.Empty(RadicleContainerRecords.Runs(Array.Empty<ItemAmount>()));
    }

    [Fact]
    public void Item_runs_stop_at_the_run_cap()
    {
        var rows = Enumerable.Range(1, RadicleContainerRecords.MaxItemRuns + 10).Select(i => new ItemAmount(new FormKey("Fallout4.esm", (uint)i), 1));
        Assert.Equal(RadicleContainerRecords.MaxItemRuns, RadicleContainerRecords.Runs(rows).Count);
    }

    [Fact]
    public void A_reference_without_an_owner_takes_the_cell_owner_and_rank_and_its_own_owner_wins()
    {
        var own = new FormKey("Fallout4.esm", 0x44);
        var cell = new CellOwner(new FormKey("Fallout4.esm", 0x55), 3);

        Assert.Equal((cell.Owner, cell.Rank), ContainerOwnership.Effective(null, 9, () => cell));
        Assert.Equal((own, 1), ContainerOwnership.Effective(own, 1, () => throw new InvalidOperationException("the cell must not be read")));
        Assert.Equal((null, 9), ContainerOwnership.Effective(null, 9, () => null));
    }

    [Fact]
    public void A_cell_owner_makes_an_unowned_container_theft_unless_the_player_passes_its_rank()
    {
        var cell = new CellOwner(new FormKey("Fallout4.esm", 0x55), 3);
        Func<FormKey, int, bool> allows = (_, rank) => rank <= 2;

        var (owner, rank) = ContainerOwnership.Effective(null, null, () => cell);
        Assert.True(ContainerOwnership.IsTheft(owner, null, rank, allows));
        var (none, noRank) = ContainerOwnership.Effective(null, null, () => null);
        Assert.False(ContainerOwnership.IsTheft(none, null, noRank, allows));
        var (low, lowRank) = ContainerOwnership.Effective(null, null, () => cell with { Rank = 1 });
        Assert.False(ContainerOwnership.IsTheft(low, null, lowRank, allows));
    }

    static Radicle.Interop.CellInfo CellWith(FormKey? owner, int? rank) =>
        new(null, null, null, null, null, null, null, null, null, null, Owner: owner, OwnerRank: rank);

    [Theory]
    [InlineData(3, 3)]
    [InlineData(null, null)]
    public void A_cell_owner_is_taken_from_the_cell_owner_and_rank(int? rank, int? expected)
    {
        var parsed = CellOwnership.From(CellWith(new FormKey("Fallout4.esm", 0x55), rank));

        Assert.Equal(new FormKey("Fallout4.esm", 0x55), parsed!.Value.Owner);
        Assert.Equal(expected, parsed.Value.Rank);
    }

    [Fact]
    public void A_missing_or_zero_local_cell_owner_is_no_owner()
    {
        Assert.Null(CellOwnership.From(CellWith(null, 3)));
        Assert.Null(CellOwnership.From(CellWith(new FormKey("Fallout4.esm", 0), 3)));
    }

    [Fact]
    public void An_owned_container_is_theft_unless_no_crime_or_the_player_passes_the_owner_rule()
    {
        var owner = new FormKey("Fallout4.esm", 0x44);
        var seen = new List<(FormKey, int)>();
        Func<FormKey, int, bool> allows = (who, rank) => { seen.Add((who, rank)); return rank <= 2; };

        Assert.False(ContainerOwnership.IsTheft(null, null, null, allows));
        Assert.True(ContainerOwnership.IsTheft(owner, null, null, null));
        Assert.True(ContainerOwnership.IsTheft(owner, false, 5, allows));
        Assert.False(ContainerOwnership.IsTheft(owner, false, 2, allows));
        Assert.False(ContainerOwnership.IsTheft(owner, false, null, allows));
        Assert.False(ContainerOwnership.IsTheft(owner, true, 5, allows));
        Assert.Equal(new[] { (owner, 5), (owner, 2), (owner, 0) }, seen);
    }

    [Fact]
    public void Expand_merges_stacks_drops_empty_ones_and_rolls_each_leveled_list_with_the_reference_seed()
    {
        var seeds = new List<ulong>();
        var items = new[] { new InventoryStack("A", 1), new InventoryStack("L", 2), new InventoryStack("A", 3), new InventoryStack("Z", 0), new InventoryStack("N", -4) };

        var stacks = ContainerContents.Expand(items, Ref, id => id == "L", (list, count, seed) =>
        {
            seeds.Add(seed);
            return new[] { new InventoryStack("C", count), new InventoryStack("A", 1) };
        });

        Assert.Equal(new[] { new InventoryStack("A", 5), new InventoryStack("C", 2) }, stacks);
        Assert.Equal(new[] { ContainerContents.SeedOf(Ref) }, seeds);
        Assert.Equal(ContainerContents.SeedOf(Ref), ContainerContents.SeedOf(Ref.ToLowerInvariant()));
        Assert.NotEqual(ContainerContents.SeedOf(Ref), ContainerContents.SeedOf("000ABD:Fallout4.esm"));
    }

    [Fact]
    public void Stacks_multiply_each_row_count_by_the_pick_multiplier_clamp_and_drop_empty_rows()
    {
        var entries = new[] { ("A", 20), ("B", 0), ("C", int.MaxValue) };

        Assert.Equal(new[] { new InventoryStack("A", 20), new InventoryStack("C", int.MaxValue) }, ContainerContents.Stacks(entries, 1));
        Assert.Equal(new[] { new InventoryStack("A", 60), new InventoryStack("C", int.MaxValue) }, ContainerContents.Stacks(entries, 3));
        Assert.Empty(ContainerContents.Stacks(Array.Empty<(string, int)>(), 5));
    }

    [Fact]
    public void Taking_moves_stock_to_the_player_and_bumps_the_revision()
    {
        var player = new PlayerItems();
        var inventory = Open(new FakeRecords(), new ContainerLedger(), player);

        var result = inventory.Transfer(ContainerSide.Container, "B", 5);

        Assert.Equal(TransferStatus.Done, result.Status);
        Assert.Equal(7, inventory.ContainerStacks.Single(stack => stack.Id == "B").Count);
        Assert.Equal(5, player.CountOf("B"));
        Assert.Equal(1, inventory.Revision);
        Assert.NotEqual(string.Empty, inventory.Refusal(ContainerSide.Container, "B", 8));
        Assert.Equal(TransferStatus.Refused, inventory.Transfer(ContainerSide.Container, "B", 8).Status);
        Assert.Equal(1, inventory.Revision);
    }

    [Fact]
    public void Storing_moves_player_stock_into_the_container_and_a_stack_that_empties_disappears()
    {
        var player = new PlayerItems();
        player.Add("P", 3);
        var inventory = Open(new FakeRecords(), new ContainerLedger(), player);

        Assert.Equal(TransferStatus.Done, inventory.Transfer(ContainerSide.Player, "P", 3).Status);
        Assert.Empty(inventory.PlayerStacks);
        Assert.Equal(3, inventory.ContainerStacks.Single(stack => stack.Id == "P").Count);
        Assert.Equal(TransferStatus.Done, inventory.Transfer(ContainerSide.Container, "A", 2).Status);
        Assert.DoesNotContain(inventory.ContainerStacks, stack => stack.Id == "A");
    }

    [Fact]
    public void A_reopened_container_keeps_what_the_player_changed_and_does_not_reroll_its_contents()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var records = new FakeRecords();
        Open(records, ledger, player).Transfer(ContainerSide.Container, "A", 2);
        records.Setup = records.Setup! with { Stacks = new[] { new InventoryStack("REROLLED", 9) } };

        var again = Open(records, ledger, player);

        Assert.DoesNotContain(again.ContainerStacks, stack => stack.Id is "A" or "REROLLED");
        Assert.Equal(12, again.ContainerStacks.Single(stack => stack.Id == "B").Count);
    }

    [Fact]
    public void An_owned_container_opens_in_steal_mode_and_a_locked_or_unreadable_one_does_not_open()
    {
        var records = new FakeRecords { Setup = new ContainerSetup("Safe", true, false, new[] { new InventoryStack("A", 1) }) };
        Assert.Equal(ContainerMode.Steal, Open(records, new ContainerLedger(), new PlayerItems()).Mode);
        Assert.Equal(ContainerMode.Loot, Open(new FakeRecords(), new ContainerLedger(), new PlayerItems()).Mode);

        records.Setup = records.Setup with { Locked = true };
        Assert.Null(PlacedContainerInventory.Open(Ref, Base, records, new ContainerLedger(), new PlayerItems(), out var locked));
        Assert.Equal(PlacedContainerInventory.LockedText, locked);

        records.Setup = null;
        Assert.Null(PlacedContainerInventory.Open(Ref, Base, records, new ContainerLedger(), new PlayerItems(), out var missing));
        Assert.Equal(PlacedContainerInventory.MissingText, missing);
    }

    [Fact]
    public void Container_and_player_state_round_trips_through_the_save_section()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        Open(new FakeRecords(), ledger, player).Transfer(ContainerSide.Container, "B", 4);

        var sections = ContainerStateSave.Sections(ledger, player);
        var loadedLedger = new ContainerLedger();
        var loadedPlayer = new PlayerItems();
        loadedPlayer.Add("STALE", 1);
        ContainerStateSave.Apply(sections, loadedLedger, loadedPlayer);

        Assert.Equal(new[] { new InventoryStack("B", 4) }, loadedPlayer.Stacks);
        Assert.Equal(new[] { new InventoryStack("A", 2), new InventoryStack("B", 8) }, loadedLedger.Find(Ref)!.Stacks);
        var reopened = Open(new FakeRecords { Setup = new ContainerSetup("Footlocker", false, false, Array.Empty<InventoryStack>()) }, loadedLedger, loadedPlayer);
        Assert.Equal(8, reopened.ContainerStacks.Single(stack => stack.Id == "B").Count);
    }

    [Fact]
    public void A_save_without_the_section_empties_the_state_and_a_malformed_one_changes_nothing()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        player.Add("P", 2);
        ledger.Freeze(Ref, new[] { new InventoryStack("A", 1) });

        Assert.Empty(ContainerStateSave.Sections(new ContainerLedger(), new PlayerItems()));
        var bad = new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[{\"id\":\"X\",\"count\":0}],\"containers\":[]}") };
        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(bad, ledger, player));
        Assert.Equal(2, player.CountOf("P"));
        Assert.NotNull(ledger.Find(Ref));
        var wrongVersion = new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"version\":9,\"player\":[],\"containers\":[]}") };
        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(wrongVersion, ledger, player));
        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = new byte[] { 1, 2 } }, ledger, player));

        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), ledger, player);
        Assert.Empty(player.Stacks);
        Assert.Null(ledger.Find(Ref));
    }

    [Fact]
    public void The_container_controller_takes_through_the_record_rules_and_the_ledger_remembers()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var inventory = Open(new FakeRecords(), ledger, player);
        var controller = new ContainerController(new RecordContainerRules(inventory, new FakeItems()));

        Assert.Equal("Item A x 2", WorkshopTestHelpers.RowTexts(controller.List)[0]);
        controller.Handle(MenuInputAction.Accept);

        Assert.Equal(1, player.CountOf("A"));
        Assert.Equal(1, ledger.Find(Ref)!.CountOf("A"));
        controller.Handle(MenuInputAction.Back);
        Assert.Equal(ContainerOutcome.Closed, controller.Outcome);
    }
}


}

namespace OpenCw.Ui.Tests.Trade
{
using global::OpenCommonwealth.Services.Ui.Trade;
using global::Xunit;

public sealed class PlayerItemsCapacityTests
{
    const string Ammo = "000B01:Fallout4.esm";
    const string Caps = "00000F:Fallout4.esm";

    static ItemState Worn() => new(["mod_a"], 0.5);

    [Fact]
    public void CapacityCountsEveryStateOfAnItemSoAFullStackCannotGainAModifiedCopy()
    {
        var items = new PlayerItems();
        items.Add(Ammo, ItemState.Plain, int.MaxValue);

        Assert.False(items.CanAdd(Ammo, Worn(), 1));
        Assert.Equal(int.MaxValue, items.CountOf(Ammo));
        Assert.Equal(int.MaxValue, items.Stacks.Single(stack => stack.Id == Ammo).Count);
        Assert.Equal(0, items.CountOf(Ammo, Worn()));
    }

    [Fact]
    public void MovingEveryStateOfAnItemRefusesWhenTheirCombinedCountExceedsTheTargetRoom()
    {
        var source = new PlayerItems();
        var target = new PlayerItems();
        source.Add(Ammo, ItemState.Plain, int.MaxValue - 2);
        source.Add(Ammo, Worn(), 1);
        target.Add(Ammo, ItemState.Plain, int.MaxValue - 1);

        Assert.False(source.MoveTo(target, Ammo, 2));
        Assert.Equal(int.MaxValue - 2, source.CountOf(Ammo, ItemState.Plain));
        Assert.Equal(1, source.CountOf(Ammo, Worn()));
        Assert.Equal(int.MaxValue - 1, target.CountOf(Ammo));
    }

    [Fact]
    public void ReadsSaturateWhenAnOverCapacityStateIsAlreadyHeld()
    {
        var items = new PlayerItems();
        items.Add(Ammo, ItemState.Plain, int.MaxValue);
        items.Add(Ammo, Worn(), int.MaxValue);
        items.Add(Caps, 3);

        Assert.Equal(int.MaxValue, items.CountOf(Ammo));
        Assert.Equal(int.MaxValue, items.Stacks.Single(stack => stack.Id == Ammo).Count);
        Assert.Equal(3, items.CountOf(Caps));
        Assert.All(items.Stacks, stack => Assert.InRange(stack.Count, 0, int.MaxValue));
    }

    [Fact]
    public void AddSaturatesASingleStateInsteadOfWrappingNegative()
    {
        var items = new PlayerItems();
        items.Add(Ammo, ItemState.Plain, int.MaxValue);

        items.Add(Ammo, ItemState.Plain, 1);

        Assert.Equal(int.MaxValue, items.CountOf(Ammo, ItemState.Plain));
        Assert.Equal(int.MaxValue, items.CountOf(Ammo));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;


public class WeightSummaryTests
{
    [Fact]
    public void Remaining_is_capacity_minus_carried_and_goes_negative_when_over()
    {
        Assert.Equal(75.0, new WeightSummary(25, 100).Remaining);
        Assert.Equal(0.0, new WeightSummary(100, 100).Remaining);
        Assert.Equal(-20.0, new WeightSummary(120, 100).Remaining);
    }

    [Fact]
    public void Carrying_exactly_the_capacity_is_not_over_encumbered()
    {
        Assert.False(new WeightSummary(100, 100).IsOverEncumbered);
        Assert.True(new WeightSummary(100.5, 100).IsOverEncumbered);
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-5)]
    public void An_unknown_or_negative_capacity_is_never_over_encumbered(double capacity)
    {
        var summary = new WeightSummary(50, capacity);

        Assert.False(summary.IsOverEncumbered);
        Assert.Equal(capacity - 50, summary.Remaining);
    }

    [Fact]
    public void Any_weight_over_a_zero_capacity_is_over_encumbered()
    {
        Assert.True(new WeightSummary(0.5, 0).IsOverEncumbered);
        Assert.False(new WeightSummary(0, 0).IsOverEncumbered);
    }

    [Fact]
    public void An_empty_model_with_no_capacity_carries_nothing()
    {
        var model = new InventoryModel(Array.Empty<InventoryItem>());

        Assert.Equal(new WeightSummary(0, double.PositiveInfinity), model.Burden);
        Assert.False(model.Burden.IsOverEncumbered);
    }

    [Fact]
    public void Compare_lists_item_stats_first_then_weight_and_value_with_lower_weight_counting_as_better()
    {
        var left = new InventoryItem("a", "A", "Misc", 10, 5);
        var right = new InventoryItem("b", "B", "Misc", 4, 9);

        var view = InventoryModel.Compare(left, right);

        Assert.Equal(new[] { "Weight", "Value" }, view.Rows.Select(r => r.Name));
        Assert.Equal(new StatComparison("Weight", 10, 4, false), view.Rows[0]);
        Assert.True(view.Rows[0].RightIsBetter);
        Assert.Equal(-6.0, view.Rows[0].Delta);
        Assert.Equal(new StatComparison("Value", 5, 9, true), view.Rows[1]);
    }

    [Fact]
    public void A_stat_named_on_both_sides_is_listed_once_with_the_left_direction_and_a_missing_side_reads_zero()
    {
        var left = new InventoryItem("a", "A", "Misc", 1, 1) { Stats = new[] { new ItemStat("Dmg", 3, true) } };
        var right = new InventoryItem("b", "B", "Misc", 1, 1) { Stats = new[] { new ItemStat("Dmg", 7, false), new ItemStat("Spread", 2, false) } };

        var view = InventoryModel.Compare(left, right);

        Assert.Equal(new[] { "Dmg", "Spread", "Weight", "Value" }, view.Rows.Select(r => r.Name));
        Assert.Equal(new StatComparison("Dmg", 3, 7, true), view.Rows[0]);
        Assert.Equal(new StatComparison("Spread", 0, 2, false), view.Rows[1]);
        Assert.True(view.Rows[1].RightIsWorse);
    }
}
}
