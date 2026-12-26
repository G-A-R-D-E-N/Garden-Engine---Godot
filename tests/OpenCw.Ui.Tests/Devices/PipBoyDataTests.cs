using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class PipBoyDataPagesTests
{
    static Quest Open(string id, string? target, bool completed = false) =>
        new(id, "Quest " + id, "Group", "Text", new[] { new QuestObjective(id + "1", "Step") }, completed) { MapTarget = target };

    static QuestLogModel Log(IEnumerable<Quest> quests, IEnumerable<Workshop>? workshops = null, IEnumerable<StatEntry>? stats = null) =>
        new(quests, null, workshops is null ? null : new WorkshopLog(workshops), stats is null ? null : new StatisticsLog(stats));

    static Workshop[] Shops() => new[]
    {
        new Workshop("w1", "beta", Rating: 1, MapTarget: "m_beta"),
        new Workshop("w2", "Alpha", Rating: -1, Raiders: true),
        new Workshop("w3", "Charlie", Raiders: true),
        new Workshop("w4", "Delta"),
    };

    [Fact]
    public void Workshops_sort_by_name_ordinally_with_the_attention_suffix_beating_the_raider_one()
    {
        var log = Log(new[] { Open("a", null) }, Shops());
        var view = new WorkshopListView(log);

        Assert.Equal(new[] { "Alpha [NEEDS ATTENTION]", "Charlie [RAIDERS]", "Delta", "beta" },
                     Enumerable.Range(0, view.RowCount).Select(view.RowText));
    }

    [Fact]
    public void Workshop_metrics_run_in_the_fixed_order_with_unknown_values_and_rating_words()
    {
        var shop = new Workshop("w", "Site", new[]
        {
            new WorkshopMetric("Water", 4.25, 1),
            new WorkshopMetric("people", 6, -1),
            new WorkshopMetric("Power", null),
            new WorkshopMetric("Beds", 2.256),
        });

        Assert.Equal(new[]
        {
            "People  6  ALERT", "Food  --", "Water  4.25  RISING", "Power  --", "Defense  --", "Beds  2.26", "Happiness  --",
        }, WorkshopLog.MetricLines(shop));
        Assert.Equal(WorkshopLog.MetricNames.Select(name => name + "  --"), WorkshopLog.MetricLines(new Workshop("x", "Empty")));
    }

    [Fact]
    public void An_empty_workshop_page_says_so()
    {
        var log = Log(new[] { Open("a", null) }, new Workshop[0]);
        var view = new WorkshopListView(log);

        Assert.Equal("NO WORKSHOPS", log.Workshops!.EmptyMessage);
        Assert.Equal("NO WORKSHOPS", view.Summary);
        Assert.Equal(0, view.RowCount);
    }

    [Fact]
    public void Statistics_group_by_category_in_first_appearance_order_and_keep_each_entry()
    {
        var stats = new StatisticsLog(new[]
        {
            new StatEntry("k1", "One", "1", "Zed"),
            new StatEntry("k2", "Two", "2", "Alpha"),
            new StatEntry("k3", "Three", "3", "Zed"),
            new StatEntry("k4", "Four", "4"),
        });

        Assert.Equal(new[] { "Zed", "Alpha", "General" }, stats.Categories.Select(c => c.Name));
        Assert.Equal(new[] { "One", "Three" }, stats.Categories[0].Entries.Select(e => e.Label));
        Assert.Equal(string.Empty, stats.EmptyMessage);
        Assert.Equal("NO STATISTICS", new StatisticsLog().EmptyMessage);
    }

    [Fact]
    public void The_statistics_list_shows_categories_and_counts_and_replacing_data_rebuilds_it()
    {
        var log = Log(new[] { Open("a", null) }, null,
                      new[] { new StatEntry("k1", "One", "1", "Zed"), new StatEntry("k2", "Two", "2", "Zed") });
        var view = new StatisticsListView(log);

        Assert.Equal("Zed", view.RowText(0));
        Assert.Equal("2", view.RowDetail(0));
        Assert.Equal("1 categories", view.Summary);

        log.Statistics!.Replace(new[] { new StatEntry("k9", "Nine", "9", "Beta") });

        Assert.Equal("Beta", view.RowText(0));
        Assert.Equal("Beta", view.Selected!.Name);
    }

    [Fact]
    public void The_sub_tab_list_grows_only_with_the_pages_the_log_offers()
    {
        var plain = new QuestListView(Log(new[] { Open("a", null) }));
        var stats = new QuestListView(Log(new[] { Open("a", null) }, null, new[] { new StatEntry("k", "One", "1") }));
        var both = new QuestListView(Log(new[] { Open("a", null) }, Shops(), new[] { new StatEntry("k", "One", "1") }));

        Assert.Equal(new[] { "Active", "Completed", "All", "Notes" }, plain.Tabs);
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Statistics" }, stats.Tabs);
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Workshops", "Statistics" }, both.Tabs);
    }

    [Fact]
    public void Selecting_the_workshop_and_statistics_tabs_switches_the_page_and_back()
    {
        var log = Log(new[] { Open("a", null) }, Shops(), new[] { new StatEntry("k", "One", "1") });
        var view = new QuestListView(log);

        view.SelectTab(4);
        Assert.Equal(DataPage.Workshops, log.Page);
        Assert.Equal(4, view.TabIndex);

        view.SelectTab(5);
        Assert.Equal(DataPage.Statistics, log.Page);
        Assert.Equal(5, view.TabIndex);

        view.SelectTab(0);
        Assert.Equal(DataPage.Quests, log.Page);
        Assert.Equal(0, view.TabIndex);
    }

    [Fact]
    public void Statistics_without_workshops_sit_at_the_fifth_tab()
    {
        var log = Log(new[] { Open("a", null) }, null, new[] { new StatEntry("k", "One", "1") });
        var view = new QuestListView(log);

        view.SelectTab(4);

        Assert.Equal(DataPage.Statistics, log.Page);
        Assert.Equal(4, view.TabIndex);
    }

    [Fact]
    public void Keys_and_search_reach_workshops_and_statistics()
    {
        var log = Log(new[] { Open("a", null) }, Shops(), new[] { new StatEntry("k", "One", "1", "Zed") });

        var hit = Assert.Single(log.Search(ListSearch.Tokenize("charlie")));
        Assert.Equal("workshop:w3", hit.Key);

        Assert.True(log.Select("workshop:w3"));
        Assert.Equal(DataPage.Workshops, log.Page);
        Assert.Equal("workshop:w3", log.CurrentKey);

        Assert.True(log.Select("stats:Zed"));
        Assert.Equal(DataPage.Statistics, log.Page);
        Assert.Equal("stats:Zed", log.CurrentKey);

        Assert.False(log.Select("workshop:nope"));
        Assert.False(log.Select("stats:nope"));
        Assert.Equal(DataPage.Statistics, log.Page);
    }

    [Fact]
    public void Show_on_map_tracks_the_quest_first_then_raises_the_request_each_time()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var commands = new List<QuestEvent>();
        var requests = new List<ShowOnMapResult>();
        view.Command += commands.Add;
        view.MapRequested += requests.Add;

        Assert.True(view.ShowOnMap());

        Assert.Equal("a", log.TrackedId);
        Assert.Equal(new[] { new QuestEvent(QuestEventKind.Track, "a") }, commands);
        Assert.Equal(new[] { "m_a" }, requests.Select(r => r.TargetId));

        Assert.True(view.ShowOnMap());

        Assert.Equal("a", log.TrackedId);
        Assert.Single(commands);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public void Show_on_map_is_refused_without_a_target_or_for_a_completed_quest()
    {
        var none = new QuestListView(Log(new[] { Open("a", null) }));
        var done = Log(new[] { Open("a", "m_a", completed: true) });
        done.SetStatusFilter(QuestStatusFilter.All);
        var finished = new QuestListView(done);

        Assert.False(none.ShowOnMap());
        Assert.False(none.Handle(MenuInputAction.Compare));
        Assert.DoesNotContain(none.Hints, h => h.Action == MenuInputAction.Compare);
        Assert.False(finished.ShowOnMap());
        Assert.Null(done.TrackedId);
    }

    [Fact]
    public void The_compare_key_runs_show_on_map_and_its_hint_appears_only_with_a_target()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var requests = new List<ShowOnMapResult>();
        view.MapRequested += requests.Add;

        Assert.Contains(new MenuHint(MenuInputAction.Compare, "Show on map"), view.Hints);
        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.Single(requests);
    }

    [Fact]
    public void Quest_list_view_omits_default_quests_group_detail_but_keeps_other_groups()
    {
        var log = new QuestLogModel(new[]
        {
            new Quest("q1", "Hunter/Hunted", RecordQuestLog.Group, "Desc", Array.Empty<QuestObjective>()),
            new Quest("q2", "Help Settlers", RecordQuestLog.MiscellaneousGroup, "Desc", Array.Empty<QuestObjective>()),
        });
        var view = new QuestListView(log);

        Assert.Equal("Hunter/Hunted", view.RowText(0));
        Assert.Equal(string.Empty, view.RowDetail(0));
        Assert.Equal("Help Settlers", view.RowText(1));
        Assert.Equal(RecordQuestLog.MiscellaneousGroup, view.RowDetail(1));
    }

    [Fact]
    public void A_workshop_shows_on_map_without_tracking_anything()
    {
        var log = Log(new[] { Open("a", "m_a") }, Shops());
        var view = new WorkshopListView(log);
        var requests = new List<ShowOnMapResult>();
        view.MapRequested += requests.Add;
        log.SetPage(DataPage.Workshops);

        Assert.True(view.Select(3));
        Assert.Contains(new MenuHint(MenuInputAction.Compare, "Show on map"), view.Hints);
        Assert.True(view.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { "m_beta" }, requests.Select(r => r.TargetId));
        Assert.Null(requests[0].Tracked);
        Assert.Null(log.TrackedId);

        Assert.True(view.Select(0));
        Assert.False(view.ShowOnMap());
        Assert.DoesNotContain(view.Hints, h => h.Action == MenuInputAction.Compare);
    }

    [Fact]
    public void A_failed_map_jump_neither_tracks_the_quest_nor_raises_the_request()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var commands = new List<QuestEvent>();
        var requests = new List<ShowOnMapResult>();
        view.Command += commands.Add;
        view.MapRequested += requests.Add;
        var asked = new List<string>();
        view.MapJump = target =>
        {
            asked.Add(target);
            return false;
        };

        Assert.False(view.ShowOnMap());

        Assert.Equal(new[] { "m_a" }, asked);
        Assert.Null(log.TrackedId);
        Assert.Empty(commands);
        Assert.Empty(requests);
    }

    [Fact]
    public void A_successful_map_jump_tracks_the_quest_and_raises_the_request()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var commands = new List<QuestEvent>();
        var requests = new List<ShowOnMapResult>();
        view.Command += commands.Add;
        view.MapRequested += requests.Add;
        view.MapJump = _ => true;

        Assert.True(view.ShowOnMap());

        Assert.Equal("a", log.TrackedId);
        Assert.Single(commands);
        Assert.Single(requests);
    }

    [Fact]
    public void A_failed_workshop_jump_raises_nothing()
    {
        var log = Log(new[] { Open("a", null) }, Shops());
        var view = new WorkshopListView(log);
        var requests = new List<ShowOnMapResult>();
        view.MapRequested += requests.Add;
        view.MapJump = _ => false;
        log.SetPage(DataPage.Workshops);
        view.Select(3);

        Assert.False(view.ShowOnMap());
        Assert.Empty(requests);
    }

    [Fact]
    public void A_workshop_without_a_target_offers_no_show_on_map_hint_at_all()
    {
        var log = Log(new[] { Open("a", null) }, Shops());
        var view = new WorkshopListView(log);
        log.SetPage(DataPage.Workshops);

        view.Select(3);
        Assert.Contains(view.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "Show on map");

        view.Select(0);
        Assert.DoesNotContain(view.Hints, h => h.Action == MenuInputAction.Accept);
        Assert.DoesNotContain(view.Hints, h => h.Label == "Show on map");
    }
}

public class PipBoyDataTabsTests
{
    static QuestLogModel Log(bool workshops, bool statistics) =>
        new(Enumerable.Empty<Quest>(), null, workshops ? new WorkshopLog() : null,
            statistics ? new StatisticsLog(new[] { new StatEntry("k1", "One", "1", "Zed") }) : null);

    [Fact]
    public void Tab_names_append_workshops_then_statistics_only_when_those_logs_exist()
    {
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes" }, DataTabs.Of(Log(false, false)));
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Workshops" }, DataTabs.Of(Log(true, false)));
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Statistics" }, DataTabs.Of(Log(false, true)));
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Workshops", "Statistics" }, DataTabs.Of(Log(true, true)));
    }

    [Fact]
    public void Quest_pages_index_by_status_filter_and_the_other_pages_follow_the_notes_tab()
    {
        var log = Log(true, true);

        Assert.Equal(0, DataTabs.IndexOf(log));
        log.SetStatusFilter(QuestStatusFilter.Completed);
        Assert.Equal(1, DataTabs.IndexOf(log));
        log.SetStatusFilter(QuestStatusFilter.All);
        Assert.Equal(2, DataTabs.IndexOf(log));

        log.SetPage(DataPage.Notes);
        Assert.Equal(3, DataTabs.IndexOf(log));
        log.SetPage(DataPage.Workshops);
        Assert.Equal(4, DataTabs.IndexOf(log));
        log.SetPage(DataPage.Statistics);
        Assert.Equal(5, DataTabs.IndexOf(log));
    }

    [Fact]
    public void The_statistics_tab_moves_up_one_slot_when_there_is_no_workshops_tab()
    {
        var log = Log(false, true);

        log.SetPage(DataPage.Statistics);

        Assert.Equal(4, DataTabs.IndexOf(log));
    }

    [Fact]
    public void Applying_a_status_tab_sets_the_filter_and_returns_to_the_quests_page()
    {
        var log = Log(true, true);
        log.SetPage(DataPage.Notes);

        DataTabs.Apply(log, 1);

        Assert.Equal(DataPage.Quests, log.Page);
        Assert.Equal(QuestStatusFilter.Completed, log.StatusFilter);

        DataTabs.Apply(log, 2);

        Assert.Equal(QuestStatusFilter.All, log.StatusFilter);
        Assert.Equal(DataPage.Quests, log.Page);
    }

    [Fact]
    public void Applying_the_notes_workshops_and_statistics_tabs_switches_page_by_name()
    {
        var log = Log(false, true);

        DataTabs.Apply(log, 3);
        Assert.Equal(DataPage.Notes, log.Page);

        DataTabs.Apply(log, 4);
        Assert.Equal(DataPage.Statistics, log.Page);

        var both = Log(true, true);
        DataTabs.Apply(both, 4);
        Assert.Equal(DataPage.Workshops, both.Page);
        DataTabs.Apply(both, 5);
        Assert.Equal(DataPage.Statistics, both.Page);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(99)]
    public void Applying_an_out_of_range_tab_changes_nothing(int index)
    {
        var log = Log(false, false);
        log.SetStatusFilter(QuestStatusFilter.Completed);
        log.SetPage(DataPage.Notes);

        DataTabs.Apply(log, index);

        Assert.Equal(DataPage.Notes, log.Page);
        Assert.Equal(QuestStatusFilter.Completed, log.StatusFilter);
    }
}

public class PipBoyQuestLogTests
{
    static Quest[] Quests() => new[]
    {
        new Quest("q1", "Find the Wanderer", "Main", "Search the old mill",
                  new[]
                  {
                      new QuestObjective("o1", "Reach the mill", Completed: true),
                      new QuestObjective("o2", "Talk to the guard"),
                      new QuestObjective("o3", "Bring some tea", Optional: true),
                  }, Recent: 1),
        new Quest("q2", "Clear the Cellar", "Side", "Rats everywhere",
                  new[] { new QuestObjective("a", "Kill the rats") }, Recent: 3),
        new Quest("q3", "Deliver the Parcel", "Side", "A simple errand",
                  new[] { new QuestObjective("d", "Visit the trader", Completed: true) }, Completed: true, Recent: 2),
        new Quest("q4", "Beacon", "Main", "Follow the light", new QuestObjective[0], Recent: 4),
    };

    static QuestLogModel Make() => new(Quests());

    static string[] Ids(QuestLogModel model) => model.Quests.Visible.Select(q => q.Id).ToArray();

    [Fact]
    public void Starts_with_active_quests_only_newest_first()
    {
        Assert.Equal(new[] { "q4", "q2", "q1" }, Ids(Make()));
    }

    [Fact]
    public void Status_filter_switches_between_active_completed_and_all()
    {
        var model = Make();

        model.SetStatusFilter(QuestStatusFilter.Completed);
        Assert.Equal(new[] { "q3" }, Ids(model));

        model.SetStatusFilter(QuestStatusFilter.All);
        Assert.Equal(new[] { "q4", "q2", "q1", "q3" }, Ids(model));
    }

    [Fact]
    public void Sort_by_name_and_group_and_group_filter_combine_with_the_status_filter()
    {
        var model = Make();
        model.SetStatusFilter(QuestStatusFilter.All);

        model.SetSort(QuestSort.Name);
        Assert.Equal(new[] { "q4", "q2", "q1", "q3" }, Ids(model));

        model.SetSort(QuestSort.Group);
        Assert.Equal(new[] { "q1", "q4", "q2", "q3" }, Ids(model));

        model.SetSort(QuestSort.Recent);
        model.Quests.SetCategory("Side");
        Assert.Equal(new[] { "q2", "q3" }, Ids(model));

        model.SetStatusFilter(QuestStatusFilter.Active);
        Assert.Equal(new[] { "q2" }, Ids(model));
    }

    [Fact]
    public void Tracking_toggles_each_quest_and_refuses_completed_quests_and_the_notes_page()
    {
        var model = Make();
        model.Select("quest:q2");

        Assert.Equal(new QuestEvent(QuestEventKind.Track, "q2"), model.TrackCurrent());
        Assert.Equal("q2", model.TrackedQuest?.Id);

        model.Select("quest:q1");
        Assert.Equal(new QuestEvent(QuestEventKind.Track, "q1"), model.TrackCurrent());
        Assert.Equal("q1", model.TrackedId);

        Assert.Equal(new QuestEvent(QuestEventKind.Untrack, "q1"), model.TrackCurrent());
        Assert.Equal(new[] { "q2" }, model.TrackedIds);

        model.Select("quest:q3");
        Assert.Null(model.TrackCurrent());

        model.SetPage(DataPage.Notes);
        Assert.Null(model.TrackCurrent());
    }

    [Fact]
    public void Notes_can_be_added_with_distinct_ids()
    {
        var model = Make();

        var first = model.AddNote("Safe code", "1234");
        var second = model.AddNote("Shopping", "tea");

        Assert.Equal("note-1", first.Id);
        Assert.Equal("note-2", second.Id);
        Assert.Equal(new[] { "note-1", "note-2" }, model.Notes.Visible.Select(n => n.Id));

        Assert.Equal("note-3", model.AddNote("Again", "z").Id);
    }

    [Fact]
    public void Search_text_filters_quests_and_notes_together()
    {
        var model = Make();
        model.AddNote("Safe code", "1234");

        model.SetSearch("rats");
        Assert.Equal(new[] { "q2" }, Ids(model));
        Assert.Empty(model.Notes.Visible);

        model.SetSearch("code");
        Assert.Empty(model.Quests.Visible);
        Assert.Single(model.Notes.Visible);
    }

    [Fact]
    public void Global_search_finds_quests_by_objective_text_and_marks_completed_ones_and_notes()
    {
        var model = Make();
        model.AddNote("Mill key", "under the mill stone");

        var mill = model.Search(ListSearch.Tokenize("mill"));
        Assert.Equal(new[] { "quest:q1", "note:note-1" }, mill.Select(h => h.Key));
        Assert.Equal("Main", mill[0].Detail);
        Assert.Equal("Note", mill[1].Detail);

        var trader = Assert.Single(model.Search(ListSearch.Tokenize("trader")));
        Assert.Equal(new PipBoySearchHit(PipBoyTab.Data, "quest:q3", "Deliver the Parcel", "Side (completed)"), trader);
    }

    [Fact]
    public void Selecting_a_hidden_quest_widens_the_filters_and_selecting_a_note_switches_page()
    {
        var model = Make();
        model.SetSearch("rats");

        Assert.True(model.Select("quest:q3"));
        Assert.Equal(DataPage.Quests, model.Page);
        Assert.Equal("quest:q3", model.CurrentKey);
        Assert.Equal(QuestStatusFilter.All, model.StatusFilter);

        model.AddNote("Mill key", "x");
        Assert.True(model.Select("note:note-1"));
        Assert.Equal(DataPage.Notes, model.Page);
        Assert.Equal("note:note-1", model.CurrentKey);

        Assert.False(model.Select("bogus"));
        Assert.False(model.Select("quest:none"));
        Assert.False(model.Select("note:none"));
    }
}

public class PipBoyLiveStoresTests
{
    static readonly string[] Special = ["Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck"];

    static Func<string, double?> AllStored(string? missing = null, double value = 5) => id => id == missing ? null : value;

    [Fact]
    public void Unset_limbs_are_full_and_only_a_limb_at_zero_is_crippled()
    {
        var limbs = new PlayerLimbs();
        var model = new PlayerStatusModel(new LivePlayerStatus(limbs: limbs));
        Assert.All(model.Condition, row => Assert.Equal(("100%", false), (row.Text, row.Crippled)));
        Assert.NotEmpty(model.Condition);

        limbs.Set(LimbKind.LeftLeg, 0, true);
        limbs.Set(LimbKind.Head, 0.5, true);
        limbs.Set(LimbKind.RightArm, double.NaN);

        var rows = model.Condition.ToDictionary(row => row.Key);
        Assert.Equal(("50%", false), (rows["limb:head"].Text, rows["limb:head"].Crippled));
        Assert.Equal(("CRIPPLED", true), (rows["limb:leftleg"].Text, rows["limb:leftleg"].Crippled));
        Assert.Equal("100%", rows["limb:rightarm"].Text);

        limbs.Set(LimbKind.Head, 7);
        Assert.Equal(1.0, limbs.Get(LimbKind.Head)!.Fraction);
        limbs.Clear();
        Assert.All(model.Condition, row => Assert.Equal("100%", row.Text));
    }

    [Theory]
    [InlineData(null, 5.0, true)]
    [InlineData("Luck", 5.0, false)]
    [InlineData(null, 0.0, false)]
    [InlineData(null, double.NaN, false)]
    public void The_special_sheet_shows_only_when_all_seven_are_stored_and_positive(string? missing, double value, bool shown)
    {
        var rows = PlayerSpecialRows.Build(AllStored(missing, value));

        Assert.Equal(shown ? Special : Array.Empty<string>(), rows.Select(row => row.Id));
    }

    [Fact]
    public void Special_rows_are_named_from_records_and_the_status_model_adds_the_special_tab_on_request()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "AVIF", "Strength", "Strength Name");
        var rows = PlayerSpecialRows.Build(AllStored());

        var named = new RecordPlayerStatusSource(new LivePlayerStatus(special: rows), reader).Special;
        Assert.Equal("Strength Name", named[0].Name);
        Assert.Equal("Perception", named[1].Name);

        var model = new PlayerStatusModel(new LivePlayerStatus(special: named), null, true, false, true);
        Assert.Equal(new[] { "STATUS", "SPECIAL" }, model.SubTabLabels);
        model.SetSubTab(StatusSubTab.Special);
        Assert.Equal("special:Strength", model.View.Visible.First().Key);
        Assert.Equal(new[] { "STATUS" }, new PlayerStatusModel(new LivePlayerStatus(), null, true).SubTabLabels);
        Assert.Equal(new[] { "STATUS", "SPECIAL", "PERKS" }, new PlayerStatusModel(new LivePlayerStatus(), null, true, true, true).SubTabLabels);
    }

    [Fact]
    public void The_live_footer_reports_stored_values_and_leaves_unsourced_ones_unknown()
    {
        var vitals = new PlayerVitals(100, 40, 50, 10);
        var status = new LivePipBoyStatus(vitals, () => 3, () => 10.0, () => 50.0);

        Assert.Equal(new[] { "HP  40/100", "LEVEL 3", "AP  10/50" }, PipBoyFooter.Segments(PipBoyTab.Stats, status));
        Assert.Equal(new[] { "--", "--" }, PipBoyFooter.Segments(PipBoyTab.Inventory, status));
        Assert.Equal(new[] { "--.--.----", "--:-- --" }, PipBoyFooter.Segments(PipBoyTab.Data, status));
        Assert.Equal(new[] { "HP  --/--", "LEVEL --", "AP  --/--" }, PipBoyFooter.Segments(PipBoyTab.Stats, new LivePipBoyStatus(null, () => null, () => null, () => null)));
    }

    [Fact]
    public void Stat_counters_rise_only_for_known_keys_and_positive_amounts()
    {
        var stats = new PlayerStats();

        Assert.False(stats.Add("nonsense"));
        Assert.False(stats.Add(PlayerStats.Kills, 0));
        Assert.False(stats.Add(PlayerStats.Kills, -2));
        Assert.True(stats.IsEmpty);
        Assert.True(stats.Add(PlayerStats.Kills));
        Assert.True(stats.Add(PlayerStats.Kills, 2));
        Assert.Equal(3L, stats.Count(PlayerStats.Kills));
        Assert.Equal(0L, stats.Count(PlayerStats.LocksPicked));
    }

    [Fact]
    public void Stat_counters_round_trip_through_the_save_section_and_a_missing_section_clears_them()
    {
        var saved = new PlayerStats();
        saved.Add(PlayerStats.Kills, 4);
        saved.Add(PlayerStats.LocksPicked);
        var loaded = new PlayerStats();
        loaded.Apply(saved.Sections());

        Assert.Equal((4L, 1L), (loaded.Count(PlayerStats.Kills), loaded.Count(PlayerStats.LocksPicked)));
        Assert.Empty(new PlayerStats().Sections());
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"kills\":-1}")]
    [InlineData("{\"kills\":\"many\"}")]
    [InlineData("{\"kills\":null}")]
    [InlineData("not json")]
    public void A_malformed_stats_section_throws_and_keeps_the_current_counters(string payload)
    {
        var stats = new PlayerStats();
        stats.Add(PlayerStats.Kills, 2);

        Assert.Throws<FormatException>(() => stats.Apply(new Dictionary<string, byte[]> { [PlayerStats.SectionName] = Encoding.UTF8.GetBytes(payload) }));
        Assert.Equal(2L, stats.Count(PlayerStats.Kills));

        stats.Apply(new Dictionary<string, byte[]> { [PlayerStats.SectionName] = "{\"future\":9,\"kills\":1}"u8.ToArray() });
        Assert.Equal(1L, stats.Count(PlayerStats.Kills));
        Assert.Single(stats.Sections());
        Assert.DoesNotContain("future", Encoding.UTF8.GetString(stats.Sections()[PlayerStats.SectionName]));
    }

    [Fact]
    public void Settlements_are_listed_once_per_workshop_and_round_trip_through_the_save_section()
    {
        var known = new PlayerSettlements();

        Assert.False(known.Note("", "Workshop"));
        Assert.False(known.Note("000A:a.esm", " "));
        Assert.True(known.Note("000B:a.esm", "Workshop"));
        Assert.True(known.Note("000A:a.esm", "Workshop"));
        Assert.True(known.Note("000A:a.esm", "Sanctuary Workshop"));
        Assert.Equal(new[] { "000A:a.esm", "000B:a.esm" }, known.All.Select(row => row.Id));

        var loaded = new PlayerSettlements();
        loaded.Apply(known.Sections());
        Assert.Equal(known.All, loaded.All);
        Assert.Throws<FormatException>(() => loaded.Apply(new Dictionary<string, byte[]> { [PlayerSettlements.SectionName] = "[{\"id\":\"x\"}]"u8.ToArray() }));
        Assert.Equal(2, loaded.All.Count);
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Fact]
    public void Data_pages_exist_only_for_a_store_with_rows()
    {
        Assert.Null(PlayerDataLogs.Statistics(new PlayerStats()));
        Assert.Null(PlayerDataLogs.Workshops(new PlayerSettlements()));

        var stats = new PlayerStats();
        stats.Add(PlayerStats.Kills, 12);
        var settlements = new PlayerSettlements();
        settlements.Note("000A:a.esm", "Sanctuary Workshop");
        var log = new QuestLogModel(Array.Empty<Quest>(), null, PlayerDataLogs.Workshops(settlements), PlayerDataLogs.Statistics(stats));

        Assert.Equal(new[] { "Sanctuary Workshop" }, log.Workshops!.Items.Select(shop => shop.Name));
        var entry = log.Statistics!.Categories.Single().Entries.Single();
        Assert.Equal(("Actors killed", "12"), (entry.Label, entry.Value));
    }

    static WorldMapData World(params MapMarker[] markers) => new(new MapBounds(-40000, -40000, 40000, 40000), markers);

    [Fact]
    public void The_xp_curve_totals_and_levels_meet_at_each_threshold()
    {
        var curve = XpCurve.Default;

        Assert.Equal(new long[] { 0, 200, 475, 825 }, new[] { 1, 2, 3, 4 }.Select(curve.TotalFor));
        Assert.Equal(new long[] { 0, 0 }, new[] { 0, -5 }.Select(curve.TotalFor));
        Assert.Equal(new[] { 1, 2, 2, 3, 1 }, new long[] { 199, 200, 474, 475, 0 }.Select(curve.LevelAt));
        Assert.Equal(0.0, curve.Progress(200, 2));
        Assert.Equal(137.0 / 275, curve.Progress(337, 2), 9);
        Assert.Equal(0.0, curve.Progress(long.MaxValue, XpCurve.MaxLevel));
    }

    [Fact]
    public void The_xp_curve_reads_both_settings_or_keeps_the_default_pair()
    {
        static XpCurve Read(string? baseValue, string? bumpValue)
        {
            var reader = new FakeRecordReader();
            if (baseValue is not null) reader.Add("000001:a.esm", "GMST", XpCurve.BaseSetting).Scalars[RecordCrimeFacts.IntegerPath] = baseValue;
            if (bumpValue is not null) reader.Add("000002:a.esm", "GMST", XpCurve.BumpSetting).Scalars[RecordCrimeFacts.IntegerPath] = bumpValue;
            return XpCurve.Read(reader);
        }

        Assert.Equal(new XpCurve(100, 10), Read("100", "10"));
        Assert.Equal(new XpCurve(100, 0), Read("100", "0"));
        Assert.Equal(XpCurve.Default, Read("100", null));
        Assert.Equal(XpCurve.Default, Read(null, "10"));
        Assert.Equal(XpCurve.Default, Read("0", "10"));
        Assert.Equal(XpCurve.Default, Read("100", "-1"));
        Assert.Equal(XpCurve.Default, Read("100", "x"));
    }

    [Fact]
    public void Kill_xp_is_the_race_value_plus_the_actor_offset_scaled_by_difficulty()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "RACE", "Race").Scalars[KillExperience.RaceValuePath] = "10";
        reader.Add("000002:a.esm", "NPC_", "Actor").Scalars[KillExperience.ActorOffsetPath] = "5";
        reader.Add("000003:a.esm", "GMST", "fDiffMultXPH").Scalars["GMST\\FloatValue"] = "2";
        reader.Add("000004:a.esm", "GMST", KillExperience.ThresholdSetting).Scalars["GMST\\FloatValue"] = "0.4";

        Assert.Equal(30, KillExperience.Reward(reader, "000001:a.esm", "000002:a.esm", OpenCommonwealth.Core.GameDifficultyLevel.Hard));
        Assert.Equal(15, KillExperience.Reward(reader, "000001:a.esm", "000002:a.esm", OpenCommonwealth.Core.GameDifficultyLevel.Normal));
        Assert.Null(KillExperience.Reward(reader, "000009:a.esm", "000002:a.esm", OpenCommonwealth.Core.GameDifficultyLevel.Normal));
        Assert.True(KillExperience.Earned(reader, 40, 100));
        Assert.False(KillExperience.Earned(reader, 39, 100));
        Assert.False(KillExperience.Earned(reader, 0, 100));
    }

    [Fact]
    public void An_actor_keeps_the_players_damage_until_revived_and_pays_kill_xp_once_per_death()
    {
        var state = new ActorState(1, null);
        state.SetHealth(100);
        state.Damage(30, "p", null, true);
        state.Damage(20, "n");
        state.Damage(200, "p", null, true);

        Assert.Equal(80, state.PlayerDamage);
        Assert.True(state.ClaimKillXp());
        Assert.False(state.ClaimKillXp());
        state.RestoreAlive();
        Assert.Equal(0, state.PlayerDamage);

        var saved = new OpenCommonwealth.Services.NpcActorState("r", "b", 1, 2, 3, 0, 0, 0, 1, true, true) { PlayerDamage = 12.5f };
        var text = OpenCommonwealth.Services.NpcActorStateFile.Serialize([saved]);
        Assert.Equal(saved, Assert.Single(OpenCommonwealth.Services.NpcActorStateFile.Deserialize(text)));
    }

    [Fact]
    public void Only_gained_experience_announces_a_level_up()
    {
        var xp = new PlayerExperience();
        var levels = new List<int>();
        xp.LeveledUp += levels.Add;

        xp.Add(100);
        xp.Add(500);
        var loaded = new PlayerExperience();
        loaded.LeveledUp += levels.Add;
        loaded.Apply(xp.Sections());

        Assert.Equal(3, loaded.Level);
        Assert.Equal(new[] { 3 }, levels);
    }

    [Fact]
    public void Experience_awards_raise_the_level_and_ignore_non_positive_amounts()
    {
        var xp = new PlayerExperience();
        var changes = 0;
        xp.Changed += () => changes++;

        Assert.True(xp.IsEmpty);
        Assert.Equal(1, xp.Level);
        Assert.False(xp.Add(0));
        Assert.False(xp.Add(-10));
        Assert.Equal(0, changes);
        Assert.True(xp.Add(199));
        Assert.Equal(1, xp.Level);
        Assert.True(xp.Add(1));
        Assert.Equal((200L, 2), (xp.Total, xp.Level));
        Assert.Equal(0.0, xp.Progress);
        Assert.Equal(2, changes);
        xp.Add(long.MaxValue);
        Assert.Equal(long.MaxValue, xp.Total);
        xp.Clear();
        Assert.Equal((0L, 1), (xp.Total, xp.Level));
    }

    [Fact]
    public void A_new_curve_rederives_the_level_from_the_stored_total()
    {
        var xp = new PlayerExperience();
        xp.Add(475);
        Assert.Equal(3, xp.Level);
        var changes = 0;
        xp.Changed += () => changes++;

        xp.Curve = new XpCurve(1000, 0);
        Assert.Equal(1, xp.Level);
        xp.Curve = new XpCurve(1000, 0);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Experience_saves_round_trips_and_rejects_malformed_sections()
    {
        var xp = new PlayerExperience();
        Assert.Empty(xp.Sections());
        xp.Add(500);
        var saved = xp.Sections();

        var loaded = new PlayerExperience();
        loaded.Apply(saved);
        Assert.Equal((500L, 3), (loaded.Total, loaded.Level));
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);

        loaded.Apply(saved);
        foreach (var bad in new[] { "[]", "{}", "{\"total\":-1}", "{\"total\":\"x\"}", "not json" })
        {
            var sections = new Dictionary<string, byte[]> { [PlayerExperience.SectionName] = Encoding.UTF8.GetBytes(bad) };
            Assert.Throws<FormatException>(() => loaded.Apply(sections));
            Assert.Equal(500L, loaded.Total);
        }
    }

    [Fact]
    public void A_teammate_shares_xp_only_while_it_is_a_teammate()
    {
        var teammates = new PlayerTeammates();

        teammates.SetGivesXp("00A", true);
        Assert.False(teammates.GivesXp("00A"));
        teammates.Set("00A", true);
        teammates.SetGivesXp("00A", true);
        Assert.True(teammates.GivesXp("00A"));
        teammates.SetGivesXp("00A", false);
        Assert.False(teammates.GivesXp("00A"));
        teammates.SetGivesXp("00A", true);
        teammates.Set("00A", false);
        teammates.Set("00A", true);
        Assert.False(teammates.GivesXp("00A"));
        teammates.SetGivesXp("00A", true);
        teammates.Clear();
        Assert.False(teammates.GivesXp("00A"));
    }

    [Fact]
    public void The_live_footer_reports_every_sourced_field()
    {
        var when = new DateTime(2287, 10, 23, 15, 5, 0);
        var place = "Sanctuary";
        var status = new LivePipBoyStatus(new PlayerVitals(100, 40, 50, 10), () => 3, () => 10.0, () => 50.0,
                                          new PipBoyStatusProviders(() => 0.5, () => 12.0, () => 42L, () => when, () => place));

        Assert.Equal("LEVEL 3", PipBoyFooter.Segments(PipBoyTab.Stats, status)[1]);
        Assert.Equal(new[] { "12", "42" }, PipBoyFooter.Segments(PipBoyTab.Inventory, status));
        Assert.Equal(new[] { "10.23.2287", "3:05 PM" }, PipBoyFooter.Segments(PipBoyTab.Data, status));
        Assert.Equal(new[] { "10.23.2287", "3:05 PM", "Sanctuary" }, PipBoyFooter.Segments(PipBoyTab.Map, status));
        place = " ";
        Assert.Equal(2, PipBoyFooter.Segments(PipBoyTab.Map, status).Count);
    }

    [Fact]
    public void CarryWeightRetriesWhenRecordsBecomeAvailable()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "MISC", "Wrench").Scalars["MISC\\Weight"] = "1.5";
        var items = new RecordItems(reader);
        var available = false;
        var stacks = new List<InventoryStack> { new("000001:a.esm", 2) };
        var reading = new CarryWeightReading(() => Entries(stacks), () => available ? items : null);
        Assert.Null(reading.Weight);
        available = true;
        Assert.Equal(3.0, reading.Weight);
    }

    [Fact]
    public void InventoryLedgerMutationsUpdateThePlayerCarryWeight()
    {
        const string player = "000014:Base.esm";
        const string chest = "000100:Base.esm";
        const string item = "000001:a.esm";
        var reader = new FakeRecordReader();
        reader.Add(item, "MISC", "Wrench").Scalars["MISC\\Weight"] = "1.5";
        var items = new PlayerItems();
        var ledger = new ContainerLedger();
        ledger.Freeze(chest, Array.Empty<InventoryStack>());
        var access = new LedgerInventoryAccess(ledger, items, key => key == player);
        var reading = new CarryWeightReading(() => items.Entries, () => new RecordItems(reader));

        Assert.Equal(0, reading.Weight);
        Assert.True(access.TryAddItem(player, item, 4));
        Assert.Equal(4, access.Count(player, item));
        Assert.Equal(6, reading.Weight);
        Assert.Equal(2, access.MoveItems(player, chest, item, 2));
        Assert.Equal(3, reading.Weight);
        Assert.Equal(2, access.MoveItems(player, null, null, int.MaxValue));
        Assert.Equal(0, access.Count(player, null));
        Assert.Equal(0, reading.Weight);
        Assert.Equal(2, access.MoveItems(chest, player, null, int.MaxValue));
        Assert.Equal(3, reading.Weight);
    }

    [Fact]
    public void Carry_weight_sums_stacks_and_rereads_records_only_when_the_stacks_change()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "MISC", "Wrench").Scalars["MISC\\Weight"] = "1.5";
        reader.Add("000002:a.esm", "MISC", "Spring").Scalars["MISC\\Weight"] = "0.25";
        reader.Add("000003:a.esm", "MISC", "Mystery");
        var items = new RecordItems(reader);
        var stacks = new List<InventoryStack>();
        var reading = new CarryWeightReading(() => Entries(stacks), () => items);

        Assert.Equal(0.0, reading.Weight);
        stacks.Add(new InventoryStack("000001:a.esm", 2));
        stacks.Add(new InventoryStack("000002:a.esm", 4));
        Assert.Equal(4.0, reading.Weight);
        var calls = reader.SignatureCalls;
        Assert.Equal(4.0, reading.Weight);
        Assert.Equal(calls, reader.SignatureCalls);
        stacks[1] = new InventoryStack("000002:a.esm", 8);
        Assert.Equal(5.0, reading.Weight);
        stacks.Add(new InventoryStack("000003:a.esm", 1));
        Assert.Null(reading.Weight);
        Assert.Null(new CarryWeightReading(() => Entries(stacks), () => null).Weight);
    }

    static IReadOnlyList<ItemEntry> Entries(IEnumerable<InventoryStack> stacks) =>
        stacks.Select(stack => new ItemEntry(stack.Id, ItemState.Plain, stack.Count)).ToArray();

    [Fact]
    public void The_data_tab_without_notes_drops_the_page_and_refuses_it()
    {
        var log = new QuestLogModel(Enumerable.Empty<Quest>(), null, new WorkshopLog(), new StatisticsLog(new[] { new StatEntry("k1", "One", "1", "Zed") }), false);

        Assert.False(log.NotesOffered);
        Assert.Equal(new[] { "Active", "Completed", "All", "Workshops", "Statistics" }, DataTabs.Of(log));
        log.SetPage(DataPage.Notes);
        Assert.Equal(DataPage.Quests, log.Page);
        log.SetPage(DataPage.Workshops);
        Assert.Equal(3, DataTabs.IndexOf(log));
        DataTabs.Apply(log, 4);
        Assert.Equal(DataPage.Statistics, log.Page);
        DataTabs.Apply(log, 1);
        Assert.Equal((DataPage.Quests, QuestStatusFilter.Completed), (log.Page, log.StatusFilter));
        Assert.Throws<InvalidOperationException>(() => log.AddNote("t", "x"));
    }
}

}
