using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class PipboyInvArtTests
{
    private const string Info = "Menu_mc/BottomBar_mc/Info_mc/";
    private const string Carousel = "Menu_mc/Header_mc/TabHeader_mc/AlphaHolder/";

    private static InventoryListView ViewOf(params InventoryItem[] items) => new(new InventoryModel(items));

    private static InventoryItem Item(string id, string category, double weight = 1, double value = 10, int count = 1, bool equipped = false) =>
        new(id, "Item " + id, category, weight, value, count, equipped);

    private static InventoryListView Numbered(int count)
    {
        var items = Enumerable.Range(0, count).Select(i => Item($"i{i:00}", "Cat A")).ToArray();
        return ViewOf(items);
    }

    [Fact]
    public void ShellBindsTheFooterSegmentsInOrderAndHidesTheSlotsTheInventoryDoesNotUse()
    {
        var source = new SamplePlayerStatus();
        var segments = PipBoyFooter.Segments(PipBoyTab.Inventory, source);
        var b = PipboyInvArt.Shell(ViewOf(Item("a", "Cat A")), source);
        Assert.Equal(2, segments.Count);
        Assert.Equal(segments[0], b.Text[Info + "HP_tf"]);
        Assert.Equal(segments[1], b.Text[Info + "LVL_tf"]);
        Assert.DoesNotContain(Info + "HP_tf", b.Hide);
        Assert.DoesNotContain(Info + "LVL_tf", b.Hide);
        Assert.Contains(Info + "AP_tf", b.Hide);
        Assert.False(b.Text.ContainsKey(Info + "AP_tf"));
        Assert.Contains(Info + "XPMeter_mc", b.Hide);
        Assert.Empty(b.FillX);
        Assert.Contains("Menu_mc/Header_mc/LeftTriggerButton_mc", b.Hide);
        Assert.Contains("Menu_mc/Header_mc/RightTriggerButton_mc", b.Hide);
    }

    [Fact]
    public void ShellShowsDashesWithoutAStatusSource()
    {
        var b = PipboyInvArt.Shell(ViewOf(Item("a", "Cat A")), null);
        Assert.Equal(PipBoyFooter.Unknown, b.Text[Info + "HP_tf"]);
        Assert.Contains(Info + "LVL_tf", b.Hide);
        Assert.Contains(Info + "AP_tf", b.Hide);
    }

    [Fact]
    public void ShellFillsTheTabCarouselAroundTheCurrentTabAndWrapsAtTheEnds()
    {
        var view = ViewOf(Item("a", "Cat A"), Item("b", "Cat B"), Item("c", "Cat C"));
        Assert.Equal(new[] { "All", "Cat A", "Cat B", "Cat C", "Favourites" }, view.Tabs);
        var b = PipboyInvArt.Shell(view, null);
        Assert.Equal("ALL", b.Text[Carousel + "Selected/textField_tf"]);
        Assert.Equal("CAT A", b.Text[Carousel + "RightOne/textField_tf"]);
        Assert.Equal("CAT B", b.Text[Carousel + "RightTwo/textField_tf"]);
        Assert.Equal("FAVOURITES", b.Text[Carousel + "LeftOne/textField_tf"]);
        Assert.Equal("CAT C", b.Text[Carousel + "LeftTwo/textField_tf"]);
        view.SelectTab(2);
        b = PipboyInvArt.Shell(view, null);
        Assert.Equal("CAT B", b.Text[Carousel + "Selected/textField_tf"]);
        Assert.Equal("CAT C", b.Text[Carousel + "RightOne/textField_tf"]);
        Assert.Equal("CAT A", b.Text[Carousel + "LeftOne/textField_tf"]);
    }

    [Fact]
    public void ShellHidesCarouselSlotsThatWouldRepeatATab()
    {
        var view = ViewOf();
        Assert.Equal(2, view.Tabs.Count);
        var b = PipboyInvArt.Shell(view, null);
        Assert.Equal("ALL", b.Text[Carousel + "Selected/textField_tf"]);
        Assert.Equal("FAVOURITES", b.Text[Carousel + "RightOne/textField_tf"]);
        foreach (var slot in new[] { "LeftOne", "RightTwo", "LeftTwo" })
        {
            Assert.Contains(Carousel + slot, b.Hide);
            Assert.False(b.Text.ContainsKey(Carousel + slot + "/textField_tf"));
        }
    }

    [Fact]
    public void PageListsTheVisibleItemsMarksTheCursorAndAppendsTheSortDetail()
    {
        var view = ViewOf(Item("a", "Cat A", weight: 2.5, count: 3), Item("b", "Cat A", equipped: true), Item("c", "Cat B"));
        view.Select(1);
        var b = PipboyInvArt.Page(view);
        var rows = b.Lists["List_mc"];
        Assert.Equal(new[] { "Item a (3)  2.5 wt", "Item b (equipped)  1 wt", "Item c  1 wt" }, rows.Select(r => r.Text));
        Assert.Equal(new[] { false, true, false }, rows.Select(r => r.Selected));
        view.Inventory.SetSort(InventorySort.Value);
        Assert.Equal("Item a (3)  10", PipboyInvArt.Page(view).Lists["List_mc"][0].Text);
    }

    [Fact]
    public void PageFollowsTheCategoryTabAndTheFavouritesFilter()
    {
        var view = ViewOf(Item("a", "Cat A"), Item("b", "Cat B"), Item("c", "Cat B"));
        view.SelectTab(2);
        Assert.Equal(new[] { "Item b", "Item c" }, PipboyInvArt.Page(view).Lists["List_mc"].Select(r => r.Text.Split("  ")[0]));
        view.SelectTab(view.Tabs.Count - 1);
        Assert.Empty(PipboyInvArt.Page(view).Lists["List_mc"]);
        view.SelectTab(0);
        view.Select(2);
        Assert.Equal(new InventoryEvent(InventoryEventKind.AssignFavourite, "c", 1, 1), view.Inventory.ToggleFavouriteCurrent());
        view.SelectTab(view.Tabs.Count - 1);
        Assert.Equal(new[] { "Item c" }, PipboyInvArt.Page(view).Lists["List_mc"].Select(r => r.Text.Split("  ")[0]));
    }

    [Fact]
    public void PageHidesTheTemplateListsAndBorderAndTheScrollChevronsThatHaveNothingToShow()
    {
        var b = PipboyInvArt.Page(Numbered(3));
        Assert.Contains("ComponentList_mc", b.Hide);
        Assert.Contains("ComponentOwnersList_mc", b.Hide);
        Assert.Contains("List_mc/border", b.Hide);
        Assert.Contains("List_mc/ScrollUp", b.Hide);
        Assert.Contains("List_mc/ScrollDown", b.Hide);
        Assert.DoesNotContain("List_mc", b.Hide);
    }

    [Fact]
    public void PageWindowsLongListsToNineRowsAroundTheCursorAndShowsTheMatchingChevrons()
    {
        var view = Numbered(20);
        var b = PipboyInvArt.Page(view);
        Assert.Equal(SwfBindings.ListRows, b.Lists["List_mc"].Count);
        Assert.Equal("Item i00", b.Lists["List_mc"][0].Text.Split("  ")[0]);
        Assert.Contains("List_mc/ScrollUp", b.Hide);
        Assert.DoesNotContain("List_mc/ScrollDown", b.Hide);
        view.Select(12);
        b = PipboyInvArt.Page(view);
        var rows = b.Lists["List_mc"];
        Assert.Equal(SwfBindings.ListRows, rows.Count);
        Assert.Equal("Item i12", rows.Single(r => r.Selected).Text.Split("  ")[0]);
        Assert.Equal("Item i04", rows[0].Text.Split("  ")[0]);
        Assert.DoesNotContain("List_mc/ScrollUp", b.Hide);
        Assert.DoesNotContain("List_mc/ScrollDown", b.Hide);
        view.Select(19);
        b = PipboyInvArt.Page(view);
        Assert.DoesNotContain("List_mc/ScrollUp", b.Hide);
        Assert.Contains("List_mc/ScrollDown", b.Hide);
    }

    [Fact]
    public void PageOfAnEmptyInventoryHasNoRowsAndNoChevrons()
    {
        var b = PipboyInvArt.Page(ViewOf());
        Assert.Empty(b.Lists["List_mc"]);
        Assert.Contains("List_mc/ScrollUp", b.Hide);
        Assert.Contains("List_mc/ScrollDown", b.Hide);
    }
}

public class PipBoyInventoryTests
{
    static InventoryItem[] Items() => new[]
    {
        new InventoryItem("rifle", "Hunting Rifle", "Weapons", 6, 100, Recent: 5, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 20) }),
        new InventoryItem("pistol", "Plain Pistol", "Weapons", 3, 45, Equipped: true, Recent: 2, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 12), new ItemStat("spread", 4, false) }),
        new InventoryItem("tonic", "Tonic", "Aid", 0.5, 40, Count: 5, Recent: 3, Usable: true),
        new InventoryItem("coat", "Leather Coat", "Apparel", 8, 30, Recent: 4, EquipSlot: "body", Equippable: true),
        new InventoryItem("hat", "Cap", "Apparel", 1, 10, Recent: 9, EquipSlot: "head", Equippable: true),
        new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: 10, Recent: 1),
    };

    static InventoryModel Make(int slots = 8, IFavouriteStore? store = null) => new(Items(), slots, store);

    static string[] Ids(InventoryModel model) => model.View.Visible.Select(i => i.Id).ToArray();

    [Fact]
    public void Default_order_is_name_ascending_ignoring_case()
    {
        Assert.Equal(new[] { "hat", "rifle", "coat", "pistol", "junk", "tonic" }, Ids(Make()));
    }

    [Fact]
    public void Each_sort_key_orders_by_its_own_field_with_a_sensible_default_direction()
    {
        var model = Make();

        model.SetSort(InventorySort.Weight);
        Assert.Equal(new[] { "tonic", "hat", "junk", "pistol", "rifle", "coat" }, Ids(model));

        model.SetSort(InventorySort.Value);
        Assert.Equal(new[] { "rifle", "pistol", "tonic", "coat", "hat", "junk" }, Ids(model));

        model.SetSort(InventorySort.ValuePerWeight);
        Assert.Equal(new[] { "tonic", "rifle", "pistol", "hat", "coat", "junk" }, Ids(model));

        model.SetSort(InventorySort.Recent);
        Assert.Equal(new[] { "hat", "rifle", "coat", "tonic", "pistol", "junk" }, Ids(model));

        model.SetSort(InventorySort.Recent, false);
        Assert.Equal(new[] { "junk", "pistol", "tonic", "coat", "rifle", "hat" }, Ids(model));
    }

    [Fact]
    public void Value_per_weight_handles_weightless_items_without_dividing_by_zero()
    {
        Assert.Equal(double.PositiveInfinity, new InventoryItem("a", "A", "Misc", 0, 5).ValuePerWeight);
        Assert.Equal(0.0, new InventoryItem("b", "B", "Misc", 0, 0).ValuePerWeight);
        Assert.Equal(4.0, new InventoryItem("c", "C", "Misc", 2, 8).ValuePerWeight);
    }

    [Fact]
    public void Category_filter_text_filter_and_category_cycling_narrow_the_list()
    {
        var model = Make();

        model.SetCategory("Weapons");
        Assert.Equal(new[] { "rifle", "pistol" }, Ids(model));

        model.SetCategory(null);
        model.SetSearch("apparel");
        Assert.Equal(new[] { "hat", "coat" }, Ids(model));

        model.SetSearch("rifle");
        Assert.Equal(new[] { "rifle" }, Ids(model));

        model.SetSearch(null);
        Assert.Equal(new[] { "Weapons", "Aid", "Apparel", "Misc" }, model.Categories);
    }

    [Fact]
    public void Burden_sums_weight_times_count_and_reports_over_encumbrance()
    {
        var model = Make();
        model.Capacity = 30;

        Assert.Equal(30.5, model.Burden.Carried);
        Assert.True(model.Burden.IsOverEncumbered);
        Assert.Equal(-0.5, model.Burden.Remaining);

        model.Capacity = 100;
        Assert.False(model.Burden.IsOverEncumbered);
        Assert.Equal(69.5, model.Burden.Remaining);

        model.SetCount("junk", 4);
        Assert.Equal(24.5, model.Burden.Carried);
    }

    [Fact]
    public void Compare_shows_candidate_against_the_equipped_item_of_the_same_slot()
    {
        var model = Make();
        model.Select("rifle");

        var view = model.CompareWithEquipped();

        Assert.NotNull(view);
        Assert.Equal(new[] { "damage", "spread", "Weight", "Value" }, view!.Rows.Select(r => r.Name));
        var damage = view.Rows[0];
        Assert.Equal(12.0, damage.Left);
        Assert.Equal(20.0, damage.Right);
        Assert.True(damage.RightIsBetter);
        var spread = view.Rows[1];
        Assert.Equal(4.0, spread.Left);
        Assert.Equal(0.0, spread.Right);
        Assert.True(spread.RightIsBetter);
        Assert.True(view.Rows[2].RightIsWorse);
        Assert.True(view.Rows[3].RightIsBetter);
    }

    [Fact]
    public void Compare_is_absent_for_equipped_items_non_equippables_and_slots_with_nothing_worn()
    {
        var model = Make();

        model.Select("pistol");
        Assert.Null(model.CompareWithEquipped());
        model.Select("tonic");
        Assert.Null(model.CompareWithEquipped());
        model.Select("coat");
        Assert.Null(model.CompareWithEquipped());
        model.SetEquipped("hat", true);
        Assert.Null(model.CompareWithEquipped());
    }

    [Fact]
    public void Equipping_replaces_the_item_worn_in_the_same_slot_only()
    {
        var model = Make();
        model.SetEquipped("hat", true);

        model.SetEquipped("rifle", true);

        Assert.True(model.Items.Single(i => i.Id == "rifle").Equipped);
        Assert.False(model.Items.Single(i => i.Id == "pistol").Equipped);
        Assert.True(model.Items.Single(i => i.Id == "hat").Equipped);
    }

    [Fact]
    public void Commands_are_plain_events_and_do_not_change_the_inventory()
    {
        var model = Make();

        model.Select("rifle");
        Assert.Equal(new InventoryEvent(InventoryEventKind.Equip, "rifle"), model.Equip());
        Assert.False(model.Items.Single(i => i.Id == "rifle").Equipped);

        model.Select("pistol");
        Assert.Equal(new InventoryEvent(InventoryEventKind.Unequip, "pistol"), model.Unequip());
        Assert.Null(model.Equip());

        model.Select("tonic");
        Assert.Equal(new InventoryEvent(InventoryEventKind.Use, "tonic"), model.Use());
        Assert.Null(model.Equip());

        model.Select("junk");
        Assert.Null(model.Use());
        Assert.Equal(5, model.Items.Single(i => i.Id == "tonic").Count);
    }

    [Fact]
    public void Drop_clamps_the_count_and_refuses_equipped_items_and_non_positive_counts()
    {
        var model = Make();
        model.Select("junk");

        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 3), model.Drop(3));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 10), model.Drop(99));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 1), model.Drop());
        Assert.Null(model.Drop(0));
        Assert.Null(model.Drop(-2));

        model.Select("pistol");
        Assert.Null(model.Drop());
    }

    [Fact]
    public void Removing_the_last_of_an_item_drops_it_from_the_list_and_frees_its_favourite_slot()
    {
        var model = Make();
        model.Select("tonic");
        model.AssignFavourite(2);

        model.SetCount("tonic", 0);

        Assert.DoesNotContain("tonic", Ids(model));
        Assert.Null(model.ItemInSlot(2));
        Assert.Equal(0, model.SlotOf("tonic"));
        Assert.Equal("junk", model.View.Current!.Id);
        Assert.Equal("junk", model.CurrentKey);
    }

    [Fact]
    public void Assigning_a_favourite_moves_it_between_slots_and_replaces_the_occupant()
    {
        var model = Make();
        model.Select("tonic");

        Assert.Equal(new InventoryEvent(InventoryEventKind.AssignFavourite, "tonic", 1, 3), model.AssignFavourite(3));
        Assert.Equal(3, model.SlotOf("tonic"));

        model.AssignFavourite(1);
        Assert.Equal(1, model.SlotOf("tonic"));
        Assert.Null(model.ItemInSlot(3));

        model.Select("rifle");
        model.AssignFavourite(1);
        Assert.Equal("rifle", model.ItemInSlot(1)?.Id);
        Assert.Equal(0, model.SlotOf("tonic"));

        Assert.Equal(new InventoryEvent(InventoryEventKind.UnassignFavourite, "rifle", 1, 1), model.UnassignFavourite(1));
        Assert.Null(model.UnassignFavourite(1));
    }

    [Fact]
    public void Favourite_slots_reject_out_of_range_numbers()
    {
        var model = Make(slots: 4);

        Assert.Null(model.AssignFavourite(0));
        Assert.Null(model.AssignFavourite(5));
        Assert.Null(model.AssignFavourite(-1));
        Assert.Null(model.ItemInSlot(0));
        Assert.Null(model.ItemInSlot(5));
        Assert.Equal(4, model.SlotCount);
    }

    [Fact]
    public void Toggling_a_favourite_takes_the_first_free_slot_then_releases_it_and_stops_when_full()
    {
        var model = Make(slots: 1);

        model.Select("rifle");
        Assert.Equal(1, model.ToggleFavouriteCurrent()?.Slot);
        model.Select("tonic");
        Assert.Null(model.ToggleFavouriteCurrent());
        Assert.Equal(0, model.SlotOf("tonic"));

        model.Select("rifle");
        Assert.Equal(InventoryEventKind.UnassignFavourite, model.ToggleFavouriteCurrent()?.Kind);
        Assert.Equal(0, model.SlotOf("rifle"));
    }

    [Fact]
    public void Favourites_only_shows_just_the_slotted_items_and_follows_later_changes()
    {
        var model = Make();
        model.Select("tonic");
        model.AssignFavourite(1);
        model.Select("rifle");
        model.AssignFavourite(2);

        model.SetFavouritesOnly(true);
        Assert.Equal(new[] { "rifle", "tonic" }, Ids(model));

        model.UnassignFavourite(2);
        Assert.Equal(new[] { "tonic" }, Ids(model));

        model.SetFavouritesOnly(false);
        Assert.Equal(6, Ids(model).Length);
    }

    [Fact]
    public void Quick_equip_equips_unequips_or_uses_according_to_what_is_in_the_slot()
    {
        var model = Make();
        model.Select("rifle");
        model.AssignFavourite(1);
        model.Select("pistol");
        model.AssignFavourite(2);
        model.Select("tonic");
        model.AssignFavourite(3);
        model.Select("junk");
        model.AssignFavourite(4);

        Assert.Equal(new InventoryEvent(InventoryEventKind.Equip, "rifle"), model.QuickEquip(1));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Unequip, "pistol"), model.QuickEquip(2));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Use, "tonic"), model.QuickEquip(3));
        Assert.Null(model.QuickEquip(4));
        Assert.Null(model.QuickEquip(5));
    }

    [Fact]
    public void Favourite_slots_persist_through_the_store_and_garbage_entries_are_ignored()
    {
        var store = new InMemoryFavouriteStore();
        var first = Make(store: store);
        first.Select("tonic");
        first.AssignFavourite(2);

        Assert.Equal(2, Make(store: store).SlotOf("tonic"));

        var dirty = new InMemoryFavouriteStore(new[] { "x", "0:a", "99:b", "abc:c", ":d", "2:tonic", "3:" });
        var loaded = Make(store: dirty);
        Assert.Equal(2, loaded.SlotOf("tonic"));
        Assert.Equal(0, loaded.SlotOf("a"));
        Assert.Equal(0, loaded.SlotOf("b"));
        Assert.Equal(0, loaded.SlotOf("c"));
        Assert.Equal(0, loaded.SlotOf("d"));
    }

    [Fact]
    public void Selecting_a_filtered_out_item_clears_the_filters_so_search_jumps_work()
    {
        var model = Make();
        model.SetCategory("Aid");
        model.SetSearch("tonic");

        Assert.True(model.Select("rifle"));

        Assert.Null(model.Category);
        Assert.Equal("rifle", model.CurrentKey);
        Assert.False(model.Select("nope"));
    }

    [Fact]
    public void Global_search_hits_cover_every_item_not_just_the_visible_ones()
    {
        var model = Make();
        model.SetCategory("Aid");

        var hits = model.Search(ListSearch.Tokenize("scrap"));

        var hit = Assert.Single(hits);
        Assert.Equal(new PipBoySearchHit(PipBoyTab.Inventory, "junk", "Scrap Metal", "Misc x10"), hit);
    }

    [Fact]
    public void Upsert_adds_new_items_and_replaces_existing_ones_by_id()
    {
        var model = Make();

        model.Upsert(new InventoryItem("cap", "Round Token", "Misc", 0, 1, Count: 50));
        model.Upsert(new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: 12));

        Assert.Contains("cap", Ids(model));
        Assert.Equal(12, model.Items.Single(i => i.Id == "junk").Count);
        Assert.Equal(7, model.Items.Count);
    }

    [Fact]
    public void Negative_slot_count_is_treated_as_no_slots()
    {
        var model = Make(slots: -3);

        Assert.Equal(0, model.SlotCount);
        model.Select("rifle");
        Assert.Null(model.ToggleFavouriteCurrent());
    }
}

public class PipBoyInventoryViewTests
{
    static InventoryItem[] Items() => new[]
    {
        new InventoryItem("rifle", "Hunting Rifle", "Weapons", 6, 100, Recent: 5, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 20) }),
        new InventoryItem("pistol", "Plain Pistol", "Weapons", 3, 45, Equipped: true, Recent: 2, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 12), new ItemStat("spread", 4, false) }),
        new InventoryItem("tonic", "Tonic", "Aid", 0.5, 40, Count: 5, Recent: 3, Usable: true),
        new InventoryItem("coat", "Leather Coat", "Apparel", 8, 30, Recent: 4, EquipSlot: "body", Equippable: true),
        new InventoryItem("hat", "Cap", "Apparel", 1, 10, Recent: 9, EquipSlot: "head", Equippable: true),
        new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: 10, Recent: 1),
    };

    static (InventoryListView View, List<InventoryEvent> Events) Make(double capacity = 0)
    {
        var view = new InventoryListView(new InventoryModel(Items(), 8, null, capacity));
        var events = new List<InventoryEvent>();
        view.Command += events.Add;
        return (view, events);
    }

    static string[] Labels(IReadOnlyList<InventoryAction> actions) => actions.Select(a => a.Label).ToArray();

    [Fact]
    public void Sub_tabs_are_all_each_category_then_favourites_and_left_right_cycle_them()
    {
        var (view, _) = Make();

        Assert.Equal(new[] { "All", "Weapons", "Aid", "Apparel", "Misc", "Favourites" }, view.Tabs);
        Assert.Equal(0, view.TabIndex);

        view.SelectTab(1);
        Assert.Equal(1, view.TabIndex);
        Assert.Equal(2, view.RowCount);

        view.SelectTab(5);
        Assert.Equal(5, view.TabIndex);
        Assert.Equal(0, view.RowCount);

        Assert.True(view.Handle(MenuInputAction.Right));
        Assert.Equal(0, view.TabIndex);
        Assert.Equal(6, view.RowCount);
        view.Handle(MenuInputAction.Left);
        Assert.Equal(5, view.TabIndex);
    }

    [Fact]
    public void Sorting_by_the_same_key_twice_flips_direction_and_cycling_walks_the_keys()
    {
        var (view, _) = Make();
        Assert.Equal(0, view.SortIndex);
        Assert.False(view.SortDescending);

        view.SortBy(1);
        Assert.Equal(1, view.SortIndex);
        Assert.Equal("Tonic (5)", view.RowText(0));

        view.SortBy(1);
        Assert.True(view.SortDescending);
        Assert.Equal("Leather Coat", view.RowText(0));

        var (fresh, _) = Make();
        fresh.CycleSort();
        Assert.Equal(0, fresh.SortIndex);
        Assert.True(fresh.SortDescending);
        fresh.CycleSort();
        Assert.Equal(1, fresh.SortIndex);
        Assert.False(fresh.SortDescending);
    }

    [Fact]
    public void Rows_show_counts_and_equipped_state_and_the_detail_column_follows_the_sort()
    {
        var (view, _) = Make();

        Assert.Equal("Cap", view.RowText(0));
        Assert.Equal("Plain Pistol (equipped)", view.RowText(3));
        Assert.Equal("Scrap Metal (10)", view.RowText(4));
        Assert.Equal("6 wt", view.RowDetail(1));
        Assert.Equal("0.5 wt", view.RowDetail(5));
        Assert.Equal(string.Empty, view.RowText(99));

        view.SortBy(2);
        Assert.Equal("2", view.RowDetail(0));
        view.SortBy(2);
        Assert.Equal("100", view.RowDetail(0));
    }

    [Fact]
    public void Accept_offers_the_actions_that_fit_the_item()
    {
        var (view, _) = Make();
        IReadOnlyList<InventoryAction>? offered = null;
        view.ActionsRequested += actions => offered = actions;

        view.Select(1);
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal(new[] { "Equip", "Drop one", "Add favourite" }, Labels(offered!));

        view.Select(5);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { "Use", "Drop one", "Drop all (5)", "Add favourite" }, Labels(offered!));

        view.Select(3);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { "Unequip", "Add favourite" }, Labels(offered!));

        view.Select(4);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { "Drop one", "Drop...", "Drop all (10)", "Add favourite" }, Labels(offered!));
    }

    [Fact]
    public void Running_an_action_raises_the_command_for_the_host()
    {
        var (view, events) = Make();
        IReadOnlyList<InventoryAction>? offered = null;
        view.ActionsRequested += actions => offered = actions;

        view.Select(1);
        view.Handle(MenuInputAction.Accept);
        Assert.True(view.Run(offered![0]));

        view.Select(4);
        view.Handle(MenuInputAction.Accept);
        Assert.True(view.Run(offered![2]));

        Assert.Equal(new[]
        {
            new InventoryEvent(InventoryEventKind.Equip, "rifle"),
            new InventoryEvent(InventoryEventKind.Drop, "junk", 10),
        }, events);
    }

    [Fact]
    public void Favourite_assigns_a_slot_and_the_star_toggle_releases_it()
    {
        var (view, events) = Make();
        view.Select(1);

        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.True(view.RowIsFavourite(1));
        Assert.Contains(new MenuHint(MenuInputAction.Favourite, "Remove favourite"), view.Hints);

        Assert.True(view.ToggleFavouriteAt(1));
        Assert.False(view.RowIsFavourite(1));
        Assert.Equal(new[] { InventoryEventKind.AssignFavourite, InventoryEventKind.UnassignFavourite }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Compare_shows_the_selection_against_the_equipped_item_and_can_be_toggled_off()
    {
        var (view, _) = Make();

        view.Select(1);
        Assert.True(view.IsComparing);
        Assert.Equal("Plain Pistol (equipped)  vs  Hunting Rifle", view.CompareHeading);
        Assert.Equal(4, view.CompareRows.Count);

        view.Select(5);
        Assert.False(view.IsComparing);

        view.Select(1);
        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.False(view.IsComparing);
        Assert.Contains(new MenuHint(MenuInputAction.Compare, "Show compare"), view.Hints);
        view.Handle(MenuInputAction.Compare);
        Assert.True(view.IsComparing);
    }

    [Fact]
    public void Summary_reports_carried_weight_and_over_encumbrance()
    {
        Assert.Equal("6 shown, carrying 30.5 of 30 (overburdened)", Make(30).View.Summary);
        Assert.Equal("6 shown, carrying 30.5", Make().View.Summary);
        Assert.Equal("6 shown, carrying 30.5 of 100", Make(100).View.Summary);
    }

    [Fact]
    public void Scrolling_follows_the_cursor_and_paging_moves_by_a_page_minus_one()
    {
        var (view, _) = Make();
        var changes = 0;
        view.Changed += () => changes++;

        view.SetViewRows(3);
        view.Select(5);
        Assert.Equal(3, view.ScrollTop);
        view.Select(0);
        Assert.Equal(0, view.ScrollTop);

        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(2, view.SelectedIndex);
        Assert.False(view.Select(99));
        Assert.Equal(4, changes);
    }

    [Fact]
    public void Quick_equip_and_slot_assignment_go_through_the_command_event()
    {
        var (view, events) = Make();
        view.Select(1);

        Assert.True(view.AssignSlot(2));
        Assert.True(view.QuickEquip(2));
        Assert.False(view.QuickEquip(3));

        Assert.Equal(new[] { InventoryEventKind.AssignFavourite, InventoryEventKind.Equip }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Search_selection_through_the_model_is_visible_to_the_view_after_a_refresh()
    {
        var (view, _) = Make();
        view.SelectTab(3);

        Assert.True(view.Inventory.Select("junk"));
        view.Refresh();

        Assert.Equal(0, view.TabIndex);
        Assert.Equal("Scrap Metal (10)", view.RowText(view.SelectedIndex));
    }

    [Fact]
    public void The_drop_action_opens_the_selector_from_the_action_list_without_an_event()
    {
        var (view, events) = Make();
        view.Select(4);
        var drop = view.CurrentActions().Single(action => action.Label == "Drop...");

        Assert.False(view.Run(drop));

        Assert.NotNull(view.Quantity);
        Assert.Equal("junk", view.Quantity!.ItemId);
        Assert.Empty(events);
    }

    [Fact]
    public void Stacks_of_five_or_fewer_get_no_drop_dots_action()
    {
        var (view, _) = Make();
        view.Select(5);

        Assert.DoesNotContain(view.CurrentActions(), action => action.Label == "Drop...");
    }

    [Fact]
    public void An_open_selector_freezes_selection_activation_favourites_tabs_and_sort()
    {
        var (view, events) = Make();
        view.Select(4);
        view.BeginDrop();
        var tab = view.TabIndex;
        var sort = view.SortIndex;
        var shown = view.RowText(view.SelectedIndex);

        Assert.False(view.Select(0));
        Assert.False(view.Activate(0));
        Assert.False(view.ToggleFavouriteAt(0));
        view.SelectTab(2);
        view.CycleTab(1);
        view.SortBy(2);
        view.CycleSort();

        Assert.Equal(shown, view.RowText(view.SelectedIndex));
        Assert.Equal(tab, view.TabIndex);
        Assert.Equal(sort, view.SortIndex);
        Assert.Empty(events);
        Assert.Equal("junk", view.Quantity!.ItemId);
        Assert.Equal(0, view.Inventory.SlotOf("junk"));
    }

    [Fact]
    public void Selection_works_again_once_the_selector_closes()
    {
        var (view, _) = Make();
        view.Select(4);
        view.BeginDrop();
        view.CancelDrop();

        Assert.True(view.Select(0));
    }
}
}
