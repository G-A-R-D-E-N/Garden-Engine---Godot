using System.Text;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class PipBoyModelTests
{
    sealed class FakeSource : IPipBoyTabSource
    {
        readonly List<string> _keys;

        public FakeSource(PipBoyTab tab, params string[] keys)
        {
            Tab = tab;
            _keys = keys.ToList();
            CurrentKey = keys[0];
        }

        public PipBoyTab Tab { get; }

        public void Remove(string key) => _keys.Remove(key);

        public string? CurrentKey { get; set; }

        public bool Select(string key)
        {
            if (!_keys.Contains(key)) return false;
            CurrentKey = key;
            return true;
        }

        public IReadOnlyList<PipBoySearchHit> Search(IReadOnlyList<string> tokens) =>
            _keys.Where(k => ListSearch.Matches(k, tokens)).Select(k => new PipBoySearchHit(Tab, k, k, string.Empty)).ToArray();
    }

    static List<PipBoyEvent> Capture(PipBoyModel model)
    {
        var events = new List<PipBoyEvent>();
        model.Raised += events.Add;
        return events;
    }

    static PipBoyModel Searchable()
    {
        var model = new PipBoyModel();
        model.Register(new FakeSource(PipBoyTab.Inventory, "tonic", "rifle ammo"));
        model.Register(new FakeSource(PipBoyTab.Data, "find the rifle", "radio quest"));
        model.Register(new FakeSource(PipBoyTab.Map, "rifle shop"));
        model.Open();
        return model;
    }

    [Fact]
    public void Instant_transitions_pass_through_opening_then_open_and_closing_then_closed()
    {
        var model = new PipBoyModel();
        var events = Capture(model);

        Assert.True(model.Open());
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.True(model.Close());
        Assert.Equal(PipBoyPhase.Closed, model.Phase);

        Assert.Equal(new PipBoyEvent[]
        {
            new PipBoyPhaseChanged(PipBoyPhase.Opening),
            new PipBoyPhaseChanged(PipBoyPhase.Open),
            new PipBoyPhaseChanged(PipBoyPhase.Closing),
            new PipBoyPhaseChanged(PipBoyPhase.Closed),
        }, events);
    }

    [Fact]
    public void A_model_with_no_listener_still_opens_and_closes()
    {
        var model = new PipBoyModel();

        Assert.True(model.Open());
        Assert.True(model.CycleTab(1));
        Assert.True(model.Close());
        Assert.Equal(PipBoyPhase.Closed, model.Phase);
    }

    [Fact]
    public void Timed_transitions_block_tab_changes_until_completed_and_can_be_reversed()
    {
        var model = new PipBoyModel { InstantTransitions = false };

        model.Open();
        Assert.Equal(PipBoyPhase.Opening, model.Phase);
        Assert.False(model.SelectTab(PipBoyTab.Map));
        Assert.False(model.CycleTab(1));
        Assert.False(model.Open());

        Assert.True(model.CompleteTransition());
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.True(model.SelectTab(PipBoyTab.Map));

        model.Close();
        Assert.Equal(PipBoyPhase.Closing, model.Phase);
        Assert.True(model.Open());
        Assert.Equal(PipBoyPhase.Opening, model.Phase);
        model.CompleteTransition();
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.False(model.CompleteTransition());
    }

    [Fact]
    public void Closing_an_open_menu_while_closed_or_closing_is_a_no_op_and_toggle_flips()
    {
        var model = new PipBoyModel();

        Assert.False(model.Close());
        Assert.True(model.Toggle());
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.True(model.Toggle());
        Assert.Equal(PipBoyPhase.Closed, model.Phase);
    }

    [Fact]
    public void Cycling_visits_every_tab_in_order_and_wraps_both_ways()
    {
        var model = new PipBoyModel();
        model.Open();
        var seen = new List<PipBoyTab> { model.Tab };

        for (var i = 0; i < 5; i++)
        {
            model.CycleTab(1);
            seen.Add(model.Tab);
        }

        Assert.Equal(new[]
        {
            PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map, PipBoyTab.Radio, PipBoyTab.Stats,
        }, seen);
        model.CycleTab(-1);
        Assert.Equal(PipBoyTab.Radio, model.Tab);
    }

    [Fact]
    public void Opening_straight_to_a_tab_is_silent_but_later_tab_changes_raise_an_event()
    {
        var model = new PipBoyModel();
        var events = Capture(model);

        model.Open(PipBoyTab.Map);
        Assert.Equal(PipBoyTab.Map, model.Tab);
        Assert.DoesNotContain(events, e => e is PipBoyTabChanged);

        model.SelectTab(PipBoyTab.Radio);
        Assert.Contains(new PipBoyTabChanged(PipBoyTab.Map, PipBoyTab.Radio), events);
        Assert.False(model.SelectTab(PipBoyTab.Radio));
    }

    [Fact]
    public void Cursor_of_each_tab_is_restored_when_the_tab_is_entered_again()
    {
        var model = new PipBoyModel();
        var inventory = new FakeSource(PipBoyTab.Inventory, "a", "b", "c");
        model.Register(inventory);
        model.Open(PipBoyTab.Inventory);
        inventory.Select("c");

        model.SelectTab(PipBoyTab.Map);
        inventory.CurrentKey = "a";
        model.SelectTab(PipBoyTab.Inventory);

        Assert.Equal("c", inventory.CurrentKey);
        Assert.Equal("c", model.RememberedKey(PipBoyTab.Inventory));
    }

    [Fact]
    public void Saved_state_restores_the_tab_and_every_cursor_into_a_fresh_model()
    {
        var first = new PipBoyModel();
        var firstInventory = new FakeSource(PipBoyTab.Inventory, "a", "b", "c");
        var firstData = new FakeSource(PipBoyTab.Data, "x", "y");
        first.Register(firstInventory);
        first.Register(firstData);
        first.Open(PipBoyTab.Data);
        firstInventory.Select("b");
        firstData.Select("y");
        var saved = first.ExportState();

        var second = new PipBoyModel();
        second.ImportState(saved);
        var inventory = new FakeSource(PipBoyTab.Inventory, "a", "b", "c");
        var data = new FakeSource(PipBoyTab.Data, "x", "y");
        second.Register(inventory);
        second.Register(data);

        Assert.Equal(PipBoyTab.Data, second.Tab);
        Assert.Equal("b", inventory.CurrentKey);
        Assert.Equal("y", data.CurrentKey);
    }

    [Fact]
    public void Importing_garbage_state_falls_back_instead_of_corrupting_the_model()
    {
        var model = new PipBoyModel();
        var source = new FakeSource(PipBoyTab.Inventory, "a", "b");
        model.Register(source);

        model.ImportState(new PipBoySavedState((PipBoyTab)99, new Dictionary<PipBoyTab, string>
        {
            [(PipBoyTab)42] = "zzz",
            [PipBoyTab.Inventory] = "missing",
            [PipBoyTab.Map] = string.Empty,
        }));

        Assert.Equal(PipBoyTab.Stats, model.Tab);
        Assert.Equal("a", source.CurrentKey);
        Assert.Null(model.RememberedKey(PipBoyTab.Map));
    }

    [Fact]
    public void Global_search_groups_hits_by_tab_in_tab_order_and_skips_tabs_without_hits()
    {
        var model = Searchable();

        model.Search("RIFLE");

        Assert.Equal(new[] { PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map }, model.SearchGroups.Select(g => g.Tab));
        Assert.Equal(new[] { "rifle ammo", "find the rifle", "rifle shop" }, model.SearchHits.Select(h => h.Key));
    }

    [Fact]
    public void Jumping_to_a_hit_switches_tab_selects_the_item_and_stepping_wraps_through_hits()
    {
        var model = Searchable();
        model.Search("rifle");

        Assert.True(model.JumpToHit(2));
        Assert.Equal(PipBoyTab.Map, model.Tab);
        Assert.Equal("rifle shop", model.RememberedKey(PipBoyTab.Map));
        Assert.Equal(2, model.HitCursor);

        Assert.True(model.StepHit(1));
        Assert.Equal(PipBoyTab.Inventory, model.Tab);
        Assert.Equal("rifle ammo", model.RememberedKey(PipBoyTab.Inventory));

        Assert.True(model.StepHit(-1));
        Assert.Equal(PipBoyTab.Map, model.Tab);
    }

    [Fact]
    public void Stepping_skips_hits_whose_item_has_since_been_removed_and_fails_only_when_all_are_gone()
    {
        var model = new PipBoyModel();
        var inventory = new FakeSource(PipBoyTab.Inventory, "rifle ammo");
        var data = new FakeSource(PipBoyTab.Data, "find the rifle");
        var map = new FakeSource(PipBoyTab.Map, "rifle shop");
        model.Register(inventory);
        model.Register(data);
        model.Register(map);
        model.Open();
        model.Search("rifle");
        Assert.True(model.JumpToHit(0));

        data.Remove("find the rifle");

        Assert.True(model.StepHit(1));
        Assert.Equal(PipBoyTab.Map, model.Tab);
        Assert.Equal(2, model.HitCursor);
        Assert.True(model.StepHit(-1));
        Assert.Equal(PipBoyTab.Inventory, model.Tab);
        Assert.Equal(0, model.HitCursor);

        inventory.Remove("rifle ammo");
        map.Remove("rifle shop");
        Assert.False(model.StepHit(1));
    }

    [Fact]
    public void Jump_fails_without_changing_tab_when_the_menu_is_closed_or_the_key_is_gone()
    {
        var model = Searchable();
        model.Search("rifle");
        var stale = new PipBoySearchHit(PipBoyTab.Data, "deleted quest", "deleted quest", string.Empty);

        Assert.False(model.JumpTo(stale));
        Assert.Equal(PipBoyTab.Stats, model.Tab);

        model.Close();
        Assert.False(model.JumpToHit(0));
        Assert.Equal(PipBoyTab.Stats, model.Tab);
        Assert.False(model.JumpToHit(99));
    }

    [Fact]
    public void Search_caps_hits_per_tab_and_a_blank_query_clears_everything()
    {
        var model = new PipBoyModel { MaxHitsPerTab = 2 };
        model.Register(new FakeSource(PipBoyTab.Inventory, "gun 1", "gun 2", "gun 3"));
        model.Open();

        model.Search("gun");
        Assert.Equal(2, model.SearchHits.Count);

        model.Search("   ");
        Assert.Empty(model.SearchHits);
        Assert.Empty(model.SearchGroups);
        Assert.Equal(string.Empty, model.SearchQuery);
        Assert.False(model.StepHit(1));
    }
}

public class PipBoyOtherViewTests
{
    static Quest[] Quests() => new[]
    {
        new Quest("q1", "Find the Wanderer", "Main", "Search the old mill",
                  new[] { new QuestObjective("o1", "Reach the mill"), new QuestObjective("o2", "Talk to the guard") }, Recent: 1),
        new Quest("q2", "Clear the Cellar", "Side", "Rats everywhere",
                  new[] { new QuestObjective("a", "Kill the rats") }, Recent: 3),
        new Quest("q3", "Deliver the Parcel", "Side", "A simple errand",
                  new[] { new QuestObjective("d", "Visit the trader", Completed: true) }, Completed: true, Recent: 2),
        new Quest("q4", "Beacon", "Main", "Follow the light", new QuestObjective[0], Recent: 4),
    };

    static RadioModel Radio() => new(new[]
    {
        new RadioStation("s1", "Alpha FM", "Classical"),
        new RadioStation("s2", "Beta Radio", "Swing"),
    });

    [Fact]
    public void Data_tabs_switch_between_quest_status_filters_and_the_notes_page_and_announce_the_change()
    {
        var log = new QuestLogModel(Quests());
        var quests = new QuestListView(log);
        var notes = new NoteListView(log);
        var pageChanges = 0;
        quests.PageChanged += () => pageChanges++;
        notes.PageChanged += () => pageChanges++;

        Assert.Equal(new[] { "Active", "Completed", "All", "Notes" }, quests.Tabs);
        Assert.Equal(3, quests.RowCount);

        quests.SelectTab(1);
        Assert.Equal(1, quests.RowCount);

        quests.SelectTab(3);
        Assert.Equal(DataPage.Notes, log.Page);
        Assert.Equal(3, notes.TabIndex);

        notes.SelectTab(0);
        Assert.Equal(DataPage.Quests, log.Page);
        Assert.Equal(QuestStatusFilter.Active, log.StatusFilter);
        Assert.Equal(3, pageChanges);
    }

    [Fact]
    public void Accepting_or_starring_a_quest_tracks_it_and_the_hint_follows()
    {
        var log = new QuestLogModel(Quests());
        var view = new QuestListView(log);
        var events = new List<QuestEvent>();
        view.Command += events.Add;
        view.Select(1);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.True(view.RowIsFavourite(1));
        Assert.Contains(new MenuHint(MenuInputAction.Accept, "Stop tracking"), view.Hints);
        Assert.Equal("3 quests, tracking Clear the Cellar", view.Summary);

        Assert.True(view.ToggleFavouriteAt(1));
        Assert.False(view.RowIsFavourite(1));
        Assert.Equal(new[] { QuestEventKind.Track, QuestEventKind.Untrack }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Completed_quests_are_viewable_but_cannot_be_tracked()
    {
        var log = new QuestLogModel(Quests());
        var view = new QuestListView(log);
        var events = new List<QuestEvent>();
        view.Command += events.Add;
        view.SelectTab(1);
        view.Select(0);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Empty(events);
        Assert.Contains(new MenuHint(MenuInputAction.Accept, "View"), view.Hints);
        Assert.DoesNotContain(view.Hints, hint => hint.Action == MenuInputAction.Favourite);
    }

    [Fact]
    public void Quest_sort_keys_map_to_the_model_sort()
    {
        var log = new QuestLogModel(Quests());
        var view = new QuestListView(log);

        view.SortBy(1);

        Assert.Equal(QuestSort.Name, log.Sort);
        Assert.Equal(1, view.SortIndex);
        Assert.Equal("Beacon", view.RowText(0));
    }

    [Fact]
    public void Radio_accept_plays_then_stops_the_cursor_station_and_the_summary_tracks_it()
    {
        var radio = Radio();
        var view = new RadioListView(radio);
        var events = new List<RadioEvent>();
        view.Command += events.Add;
        Assert.Equal("Radio off", view.Summary);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal("Alpha FM (playing)", view.RowText(0));
        Assert.Equal("Playing Alpha FM", view.Summary);

        radio.SetNowPlaying("Some Song");
        Assert.True(view.ToggleMute());
        Assert.Equal("Playing Alpha FM - Some Song (muted)", view.Summary);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal("Radio off", view.Summary);
        Assert.Equal(new[] { RadioEventKind.Play, RadioEventKind.Mute, RadioEventKind.Stop }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Radio_next_and_prev_buttons_change_station_and_report_it()
    {
        var radio = Radio();
        var view = new RadioListView(radio);

        Assert.True(view.Next());
        Assert.Equal("s1", radio.PlayingId);
        Assert.True(view.Next());
        Assert.Equal("s2", radio.PlayingId);
        Assert.True(view.Prev());
        Assert.Equal("s1", radio.PlayingId);
    }

    [Fact]
    public void Search_results_view_lists_hits_with_tab_names_and_accept_chooses_the_selected_hit()
    {
        var view = PipBoySearchView.Create();
        var chosen = new List<int>();
        view.Chosen += chosen.Add;
        var rifle = new PipBoySearchHit(PipBoyTab.Inventory, "a", "Rifle", "Weapons x1");
        view.SetHits(new[] { rifle, new PipBoySearchHit(PipBoyTab.Map, "b", "Rifle shop", "shop") });

        Assert.Equal("Items: Rifle", view.RowText(0));
        Assert.Equal("Map: Rifle shop", view.RowText(1));
        Assert.Equal("2 matches", view.Summary);

        view.Select(1);
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal(new[] { 1 }, chosen);

        view.SetHits(new[] { rifle });
        Assert.Equal(0, view.SelectedIndex);

        view.SetHits(Array.Empty<PipBoySearchHit>());
        Assert.Equal("No matches", view.Summary);
        Assert.False(view.Handle(MenuInputAction.Accept));
        Assert.Equal("Stats", PipBoyTabNames.Label(PipBoyTab.Stats));
    }
}

public sealed class PipboyHintsTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(
        Encoding.UTF8.GetBytes("$SORT\tsort-text\n$FAV\tfav-text\n$Show on Map\tmap-text\n$TuneToStation\ttune-text\n$RadioOff\toff-text\n$SHOW EFFECTS\tshow-text\n"));

    private static IReadOnlyList<MenuHint> Real(PipBoyTab tab, params MenuHint[] hints) => PipboyHints.Real(tab, hints, Words);

    [Fact]
    public void Inventory_keeps_sort_and_favourite_with_the_translated_labels_and_drops_the_ge_only_ones()
    {
        var real = Real(PipBoyTab.Inventory,
            new MenuHint(MenuInputAction.Accept, "Actions"),
            new MenuHint(MenuInputAction.Back, "Back"),
            new MenuHint(MenuInputAction.Sort, "Sort: Name ascending"),
            new MenuHint(MenuInputAction.Compare, "Hide compare"),
            new MenuHint(MenuInputAction.Favourite, "Remove favourite"),
            new MenuHint(MenuInputAction.Search, "Search all"),
            new MenuHint(MenuInputAction.TabPrev, "Previous: STAT"),
            new MenuHint(MenuInputAction.TabNext, "Next: DATA"));

        Assert.Equal(new[] { (MenuInputAction.Sort, "sort-text"), (MenuInputAction.Favourite, "fav-text") }, real.Select(h => (h.Action, h.Label)));
    }

    [Fact]
    public void Inventory_quantity_prompt_maps_to_the_accept_and_cancel_keys()
    {
        var real = Real(PipBoyTab.Inventory, new MenuHint(MenuInputAction.Accept, "Accept"), new MenuHint(MenuInputAction.Back, "Cancel"));

        Assert.Equal(new[] { (MenuInputAction.Accept, SwfBindings.Clean(PipboyHints.AcceptKey)), (MenuInputAction.Back, SwfBindings.Clean(PipboyHints.CancelKey)) }, real.Select(h => (h.Action, h.Label)));
    }

    [Fact]
    public void Quests_and_workshops_show_on_map_uses_the_real_label_on_the_data_tab_only()
    {
        Assert.Equal("map-text", Assert.Single(Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Compare, "Show on map"))).Label);
        Assert.Equal("map-text", Assert.Single(Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Accept, "Show on map"))).Label);
        Assert.Empty(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Compare, "Show on map")));
    }

    [Fact]
    public void Workshop_accept_and_compare_show_on_map_collapse_to_one_hint()
    {
        var real = Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Accept, "Show on map"), new MenuHint(MenuInputAction.Compare, "Show on map"));

        var only = Assert.Single(real);
        Assert.Equal((MenuInputAction.Accept, "map-text"), (only.Action, only.Label));
    }

    [Fact]
    public void Tracking_toggle_maps_to_the_toggle_active_key_and_falls_back_to_the_cleaned_key()
    {
        var real = Assert.Single(Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Accept, "Stop tracking")));

        Assert.Equal(SwfBindings.Clean(PipboyHints.ToggleActiveKey), real.Label);
    }

    [Fact]
    public void Radio_uses_tune_and_radio_off()
    {
        Assert.Equal("tune-text", Assert.Single(Real(PipBoyTab.Radio, new MenuHint(MenuInputAction.Accept, "Play"))).Label);
        Assert.Equal("off-text", Assert.Single(Real(PipBoyTab.Radio, new MenuHint(MenuInputAction.Accept, "Stop"))).Label);
    }

    [Fact]
    public void Stats_effects_toggle_maps_to_show_and_hide_effects_and_rank_and_use_hints_drop()
    {
        Assert.Equal("show-text", Assert.Single(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Favourite, "Show effects"))).Label);
        Assert.Equal(SwfBindings.Clean(PipboyHints.HideEffectsKey), Assert.Single(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Favourite, "Hide effects"))).Label);
        Assert.Empty(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Accept, "Use")));
        Assert.Equal(SwfBindings.Clean(PipboyHints.NextRankKey), Assert.Single(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Favourite, "Next rank"))).Label);
        Assert.Equal(SwfBindings.Clean(PipboyHints.PrevRankKey), Assert.Single(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Compare, "Previous rank"))).Label);
    }

    [Fact]
    public void The_map_tab_has_no_real_hint_mapping_yet()
    {
        Assert.Empty(Real(PipBoyTab.Map, new MenuHint(MenuInputAction.Accept, "Choose"), new MenuHint(MenuInputAction.Back, "Cancel"), new MenuHint(MenuInputAction.Compare, "Find player")));
    }
}

public class PipBoyQuantityTests
{
    static InventoryModel Model(int count, bool equipped = false) =>
        new(new[] { new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: count, Equipped: equipped) });

    static (InventoryListView View, List<InventoryEvent> Events) View(int count)
    {
        var model = Model(count);
        model.SetCategory("Misc");
        var view = new InventoryListView(model);
        var events = new List<InventoryEvent>();
        view.Command += events.Add;
        return (view, events);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void A_stack_of_five_or_fewer_drops_one_unit_at_once_without_a_selector(int count)
    {
        var model = Model(count);

        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 1), model.BeginDrop());
        Assert.Null(model.Quantity);
    }

    [Fact]
    public void A_stack_above_five_opens_the_selector_at_the_maximum()
    {
        var model = Model(6);

        Assert.Null(model.BeginDrop());

        Assert.NotNull(model.Quantity);
        Assert.Equal(6, model.Quantity!.Max);
        Assert.Equal(6, model.Quantity.Value);
        Assert.Equal(model.Revision, model.Quantity.Revision);
    }

    [Theory]
    [InlineData(6, 1, 1)]
    [InlineData(19, 1, 4)]
    [InlineData(20, 1, 5)]
    [InlineData(40, 2, 10)]
    [InlineData(100, 5, 25)]
    public void Step_sizes_are_one_then_a_twentieth_then_a_quarter_of_the_stack_never_below_one(int stack, int medium, int coarse)
    {
        var selector = new QuantitySelector("junk", stack, 0);

        Assert.Equal(1, selector.StepSize(QuantityStep.Fine));
        Assert.Equal(medium, selector.StepSize(QuantityStep.Medium));
        Assert.Equal(coarse, selector.StepSize(QuantityStep.Coarse));
    }

    [Fact]
    public void Stepping_clamps_between_one_and_the_stack_and_reports_whether_it_moved()
    {
        var selector = new QuantitySelector("junk", 40, 0);

        Assert.False(selector.Step(1, QuantityStep.Fine));
        Assert.True(selector.Step(-1, QuantityStep.Coarse));
        Assert.Equal(30, selector.Value);
        Assert.True(selector.Step(-1, QuantityStep.Medium));
        Assert.Equal(28, selector.Value);
        Assert.True(selector.Step(1, QuantityStep.Coarse));
        Assert.Equal(38, selector.Value);
        Assert.True(selector.Step(1, QuantityStep.Coarse));
        Assert.Equal(40, selector.Value);
        for (var i = 0; i < 10; i++) selector.Step(-1, QuantityStep.Coarse);
        Assert.Equal(1, selector.Value);
        Assert.False(selector.Step(-1, QuantityStep.Fine));
    }

    [Fact]
    public void Confirming_requests_the_chosen_count_and_closes_the_selector()
    {
        var model = Model(40);
        model.BeginDrop();
        model.StepQuantity(-1, QuantityStep.Coarse);

        var drop = model.ConfirmDrop();

        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 30), drop);
        Assert.Null(model.Quantity);
        Assert.Null(model.Message);
    }

    [Fact]
    public void Cancelling_leaves_the_inventory_and_revision_untouched()
    {
        var model = Model(40);
        var revision = model.Revision;
        model.BeginDrop();

        Assert.True(model.CancelDrop());

        Assert.Null(model.Quantity);
        Assert.Equal(revision, model.Revision);
        Assert.Equal(40, model.Items.Single().Count);
        Assert.False(model.CancelDrop());
    }

    [Fact]
    public void A_changed_inventory_blocks_the_drop_and_reports_it()
    {
        var model = Model(40);
        model.BeginDrop();
        model.SetCount("junk", 39);

        Assert.Null(model.ConfirmDrop());

        Assert.Equal(InventoryModel.ChangedMessage, model.Message);
        Assert.Null(model.Quantity);
        Assert.Equal(39, model.Items.Single().Count);
    }

    [Fact]
    public void The_selector_closes_when_its_item_disappears()
    {
        var model = Model(40);
        model.BeginDrop();

        model.SetCount("junk", 0);

        Assert.Null(model.Quantity);
        Assert.Null(model.ConfirmDrop());
    }

    [Fact]
    public void Every_inventory_mutation_advances_the_revision()
    {
        var model = Model(10);
        var start = model.Revision;

        model.SetCount("junk", 9);
        model.SetEquipped("junk", false);

        Assert.Equal(start + 2, model.Revision);
    }

    [Fact]
    public void Equipped_items_begin_a_drop_with_the_quantity_selector()
    {
        var model = Model(40, equipped: true);

        Assert.Null(model.BeginDrop());
        Assert.Equal(40, model.Quantity!.Max);
    }

    [Fact]
    public void The_view_routes_step_keys_to_the_selector_and_confirms_with_accept()
    {
        var (view, events) = View(40);
        Assert.True(view.BeginDrop());

        view.Handle(MenuInputAction.Left);
        Assert.Equal(39, view.Quantity!.Value);
        view.Handle(MenuInputAction.Down);
        Assert.Equal(37, view.Quantity.Value);
        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(27, view.Quantity.Value);
        view.Handle(MenuInputAction.PageUp);
        Assert.Equal(37, view.Quantity.Value);
        view.Handle(MenuInputAction.TabNext);
        Assert.Equal(39, view.Quantity.Value);
        view.Handle(MenuInputAction.Right);
        Assert.Equal(40, view.Quantity.Value);
        view.Handle(MenuInputAction.TabPrev);
        Assert.Equal(38, view.Quantity.Value);
        view.Handle(MenuInputAction.Up);
        Assert.Equal(40, view.Quantity.Value);
        view.Handle(MenuInputAction.Left);

        Assert.True(view.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { new InventoryEvent(InventoryEventKind.Drop, "junk", 39) }, events);
        Assert.Null(view.Quantity);
    }

    [Fact]
    public void While_open_the_view_swallows_other_actions_and_offers_only_accept_and_cancel()
    {
        var (view, events) = View(40);
        view.BeginDrop();

        Assert.True(view.Handle(MenuInputAction.Sort));
        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Accept"), new MenuHint(MenuInputAction.Back, "Cancel") }, view.Hints);
        Assert.Empty(events);

        Assert.True(view.Handle(MenuInputAction.Back));
        Assert.Null(view.Quantity);
        Assert.Contains(new MenuHint(MenuInputAction.Back, "Back"), view.Hints);
    }

    [Fact]
    public void The_view_reports_a_stale_confirm_through_its_message()
    {
        var model = Model(40);
        model.SetCategory("Misc");
        var view = new InventoryListView(model);
        var events = new List<InventoryEvent>();
        view.Command += events.Add;
        view.BeginDrop();
        model.SetCount("junk", 38);

        Assert.False(view.ConfirmDrop());

        Assert.Empty(events);
        Assert.Equal(InventoryModel.ChangedMessage, view.Message);
    }

    [Fact]
    public void A_small_stack_drops_one_through_the_view()
    {
        var (view, events) = View(3);

        Assert.True(view.BeginDrop());

        Assert.Equal(new[] { new InventoryEvent(InventoryEventKind.Drop, "junk", 1) }, events);
        Assert.Null(view.Quantity);
    }
}
}
