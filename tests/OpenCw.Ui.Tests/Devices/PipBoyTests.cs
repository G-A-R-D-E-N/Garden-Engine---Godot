using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class PipBoyRadioStateTests
{
    static RadioModel Make() => new(new[]
    {
        new RadioStation("s2", "Beta Radio", "Swing", Enabled: false),
        new RadioStation("s3", "Gamma Waves", "Talk", Frequency: 104.7),
        new RadioStation("s1", "alpha FM", "Classical", Frequency: 98),
    });

    [Fact]
    public void Rows_list_enabled_stations_by_name_then_disabled_ones()
    {
        var radio = Make();

        Assert.Equal(new[] { "s1", "s3", "s2" }, radio.View.Visible.Select(s => s.Id));
    }

    [Fact]
    public void A_playing_tape_gets_the_first_row_and_leaves_when_cleared()
    {
        var radio = Make();

        radio.SetTape(new RadioTape("t1", "Tape Title"));

        Assert.Equal(4, radio.View.Visible.Count);
        Assert.True(radio.IsTapeRow(radio.View.Visible[0]));
        Assert.Equal("Tape Title", radio.View.Visible[0].Name);
        Assert.Equal("s1", radio.CurrentKey);

        radio.SetTape(null);

        Assert.Equal(new[] { "s1", "s3", "s2" }, radio.View.Visible.Select(s => s.Id));
    }

    [Fact]
    public void A_disabled_station_is_refused_with_an_error_and_nothing_else_starts()
    {
        var radio = Make();

        Assert.Null(radio.Play("s2"));

        Assert.Equal(RadioModel.Unavailable, radio.Error);
        Assert.Null(radio.PlayingId);

        radio.Play("s1");
        Assert.Null(radio.Play("s2"));
        Assert.Equal("s1", radio.PlayingId);
        Assert.Equal(RadioModel.Unavailable, radio.Error);
    }

    [Fact]
    public void The_error_clears_on_the_next_successful_tune_or_stop()
    {
        var radio = Make();
        radio.Play("s2");

        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s3"), radio.Play("s3"));
        Assert.Null(radio.Error);

        radio.Play("s2");
        Assert.Equal(RadioModel.Unavailable, radio.Error);
        radio.Stop();
        Assert.Null(radio.Error);
    }

    [Fact]
    public void Accepting_a_disabled_row_in_the_view_refuses_and_shows_the_error()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        var events = new List<RadioEvent>();
        view.Command += events.Add;

        Assert.True(view.Select(2));
        Assert.False(view.Handle(MenuInputAction.Accept));

        Assert.Empty(events);
        Assert.Equal(RadioModel.Unavailable, radio.Error);
        Assert.Equal("Beta Radio (unavailable)", view.RowText(2));
        Assert.Equal("Radio off", view.Summary);
    }

    [Fact]
    public void Next_and_prev_skip_disabled_stations_and_wrap()
    {
        var radio = Make();

        Assert.Equal("s1", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Next()?.StationId);
        Assert.Equal("s1", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Prev()?.StationId);

        radio.Stop();
        Assert.Equal("s3", radio.Prev()?.StationId);
    }

    [Fact]
    public void Next_does_nothing_when_no_station_is_enabled()
    {
        var radio = new RadioModel(new[] { new RadioStation("s1", "Alpha FM", Enabled: false) });

        Assert.Null(radio.Next());
        Assert.Null(radio.Prev());
        Assert.Null(radio.PlayingId);
    }

    [Fact]
    public void Duplicate_station_names_appear_once_preferring_enabled_station()
    {
        var radio = new RadioModel(new[]
        {
            new RadioStation("tx_disabled", "Announcer", Enabled: false),
            new RadioStation("tx_a", "Announcer", Frequency: 91.0),
            new RadioStation("tx_b", "announcer", Frequency: 92.0),
            new RadioStation("tx_c", "Diamond City Radio", Frequency: 98.0),
        });

        Assert.Equal(new[] { "tx_a", "tx_c" }, radio.View.Visible.Select(s => s.Id));

        var initialHits = radio.Search(new[] { "announcer" });
        Assert.Equal(new[] { "tx_a" }, initialHits.Select(h => h.Key));
        Assert.True(radio.Select(initialHits[0].Key));

        radio.Play("tx_b");
        Assert.Equal(new[] { "tx_b", "tx_c" }, radio.View.Visible.Select(s => s.Id));
        var playingHits = radio.Search(new[] { "announcer" });
        Assert.Equal(new[] { "tx_b" }, playingHits.Select(h => h.Key));
        Assert.True(radio.Select(playingHits[0].Key));

        radio.Stop();
        Assert.Equal(new[] { "tx_a", "tx_c" }, radio.View.Visible.Select(s => s.Id));
    }

    [Fact]
    public void Trimmed_duplicate_names_promote_playing_station_and_resolve_stale_search_hits()
    {
        var radio = new RadioModel(new[]
        {
            new RadioStation("tx_a", "Radio", Frequency: 91.0),
            new RadioStation("tx_b", " Radio ", Frequency: 92.0),
            new RadioStation("tx_c", "Diamond City Radio", Frequency: 98.0),
            new RadioStation("tx_d", "Classical", Frequency: 95.0),
        });

        var staleHit = Assert.Single(radio.Search(new[] { "radio" }), h => h.Key is "tx_a" or "tx_b");
        radio.Play("tx_a");
        Assert.Equal(new[] { "tx_d", "tx_c", "tx_a" }, radio.View.Visible.Select(s => s.Id));

        radio.Play("tx_b");
        Assert.Equal(new[] { "tx_d", "tx_c", "tx_b" }, radio.View.Visible.Select(s => s.Id));

        radio.SetTape(new RadioTape("t1", "Radio"));
        radio.SetSearch("radio");
        Assert.True(radio.Select(staleHit.Key));
        Assert.Equal("tx_b", radio.View.Current?.Id);
        Assert.False(radio.Select("tx_missing"));
        Assert.Equal(new[] { "tape:t1", "tx_c", "tx_b" }, radio.View.Visible.Select(s => s.Id));
    }

    [Fact]
    public void Accepting_the_tape_row_requests_to_stop_the_tape_and_the_row_reads_stop_tape()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        var events = new List<RadioEvent>();
        view.Command += events.Add;
        radio.SetTape(new RadioTape("t1", "Tape Title"));

        Assert.True(view.Select(0));
        Assert.Contains(new MenuHint(MenuInputAction.Accept, "Stop tape"), view.Hints);
        Assert.Equal("Tape Title (playing)", view.RowText(0));
        Assert.True(view.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { new RadioEvent(RadioEventKind.StopTape, null, "t1") }, events);
        Assert.Equal("t1", radio.Tape?.Id);
        Assert.Null(radio.PlayingId);
    }

    [Fact]
    public void Stopping_a_tape_with_none_playing_is_not_an_event()
    {
        var radio = Make();

        Assert.Null(radio.StopTape());
        Assert.False(new RadioListView(radio).StopTape());
    }

    [Fact]
    public void Now_playing_lines_cover_off_station_and_tape()
    {
        var radio = Make();
        Assert.Equal(new[] { "RADIO OFF" }, radio.NowPlayingLines);

        radio.Play("s1");
        Assert.Equal(new[] { "NOW PLAYING", "alpha FM", "FREQ 98.0" }, radio.NowPlayingLines);

        radio.SetProgress(new RadioProgress(2, 5, 75));
        radio.SetNowPlaying("Some Song");
        Assert.Equal(new[] { "NOW PLAYING", "alpha FM", "FREQ 98.0", "TRACK 2 / 5", "Some Song", "01:15" }, radio.NowPlayingLines);

        radio.SetTape(new RadioTape("t1", "Tape Title", 2, 4));
        radio.SetProgress(new RadioProgress(0, 0, 5));
        Assert.Equal(new[] { "HOLOTAPE", "Tape Title", "PART 2 / 4", "00:05" }, radio.NowPlayingLines);

        radio.SetTape(null);
        Assert.Equal("NOW PLAYING", radio.NowPlayingLines[0]);
    }

    [Fact]
    public void Progress_resets_when_the_station_changes_or_stops()
    {
        var radio = Make();
        radio.Play("s1");
        radio.SetProgress(new RadioProgress(1, 3, 10));

        radio.Next();
        Assert.Null(radio.Progress);

        radio.SetProgress(new RadioProgress(1, 3, 10));
        radio.Stop();
        Assert.Null(radio.Progress);
    }

    [Fact]
    public void Frequency_is_shown_with_one_decimal_and_skipped_when_unknown()
    {
        var radio = Make();

        radio.Play("s3");
        Assert.Equal("FREQ 104.7", radio.NowPlayingLines[2]);

        var bare = new RadioModel(new[] { new RadioStation("x", "Alpha FM") });
        bare.Play("x");
        Assert.Equal(new[] { "NOW PLAYING", "Alpha FM" }, bare.NowPlayingLines);
    }

    [Fact]
    public void Moving_the_cursor_clears_the_unavailable_error_but_staying_put_keeps_it()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        var disabled = radio.View.Visible.ToList().FindIndex(s => s.Id == "s2");
        view.Select(disabled);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(RadioModel.Unavailable, radio.Error);

        view.Select(disabled);
        view.Refresh();
        Assert.Equal(RadioModel.Unavailable, radio.Error);

        view.Select(0);
        Assert.Null(radio.Error);
    }

    [Fact]
    public void Moving_with_the_keyboard_clears_the_error_too()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        view.Select(radio.View.Visible.ToList().FindIndex(s => s.Id == "s2"));
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(RadioModel.Unavailable, radio.Error);

        view.Handle(MenuInputAction.Up);

        Assert.Null(radio.Error);
    }
}

public class PipBoyRadioTests
{
    static RadioModel Make() => new(new[]
    {
        new RadioStation("s1", "Alpha FM", "Classical"),
        new RadioStation("s2", "Beta Radio", "Swing"),
        new RadioStation("s3", "Gamma Waves", "Talk"),
    });

    [Fact]
    public void Next_and_prev_step_through_stations_starting_from_either_end_and_wrapping()
    {
        var radio = Make();

        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s1"), radio.Next());
        Assert.Equal("s2", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Next()?.StationId);
        Assert.Equal("s1", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Prev()?.StationId);
        Assert.Equal("s3", radio.PlayingId);

        radio.Stop();
        Assert.Equal("s3", radio.Prev()?.StationId);
    }

    [Fact]
    public void Playing_the_same_or_an_unknown_station_is_not_an_event()
    {
        var radio = Make();
        radio.Play("s2");

        Assert.Null(radio.Play("s2"));
        Assert.Null(radio.Play("nope"));
        Assert.Equal("Beta Radio", radio.Playing?.Name);
    }

    [Fact]
    public void Stop_reports_the_station_it_stopped_and_is_silent_when_nothing_plays()
    {
        var radio = Make();

        Assert.Null(radio.Stop());
        radio.Play("s1");

        Assert.Equal(new RadioEvent(RadioEventKind.Stop, "s1"), radio.Stop());
        Assert.Null(radio.Playing);
        Assert.Equal("s1", radio.Next()?.StationId);
    }

    [Fact]
    public void Muting_survives_station_changes_and_controls_audibility()
    {
        var radio = Make();
        radio.Play("s1");

        Assert.Equal(new RadioEvent(RadioEventKind.Mute, "s1"), radio.ToggleMute());
        Assert.True(radio.Muted);

        radio.Next();
        Assert.True(radio.Muted);
        Assert.Equal("s2", radio.PlayingId);

        Assert.Equal(new RadioEvent(RadioEventKind.Unmute, "s2"), radio.ToggleMute());
        Assert.False(radio.Muted);
        Assert.Null(radio.SetMuted(false));
    }

    [Fact]
    public void Now_playing_text_belongs_to_the_current_station_and_clears_on_change_or_stop()
    {
        var radio = Make();

        radio.SetNowPlaying("ignored");
        Assert.Null(radio.NowPlayingText);

        radio.Play("s1");
        radio.SetNowPlaying("Some Song");
        Assert.Equal("Some Song", radio.NowPlayingText);

        radio.Next();
        Assert.Null(radio.NowPlayingText);

        radio.SetNowPlaying("Another");
        radio.Stop();
        Assert.Null(radio.NowPlayingText);
    }

    [Fact]
    public void Activating_the_cursor_station_plays_it_and_activating_the_playing_one_stops_it()
    {
        var radio = Make();

        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s1"), radio.PlayCurrent());
        Assert.Equal(new RadioEvent(RadioEventKind.Stop, "s1"), radio.PlayCurrent());

        radio.PlayCurrent();
        radio.View.Move(CursorMove.Down);
        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s2"), radio.PlayCurrent());
        Assert.Equal("s2", radio.PlayingId);
    }

    [Fact]
    public void The_station_cursor_wraps_and_is_independent_of_what_is_playing()
    {
        var radio = Make();
        radio.Play("s2");

        radio.View.Move(CursorMove.Up);

        Assert.Equal("s3", radio.CurrentKey);
        Assert.Equal("s2", radio.PlayingId);
    }

    [Fact]
    public void Removing_the_playing_station_stops_playback_and_replacing_one_updates_its_name()
    {
        var radio = Make();
        radio.Play("s2");

        radio.Upsert(new RadioStation("s2", "Beta Radio 2", "Swing"));
        Assert.Equal("Beta Radio 2", radio.Playing?.Name);

        Assert.True(radio.Remove("s2"));
        Assert.Null(radio.PlayingId);
        Assert.Equal(new[] { "s1", "s3" }, radio.View.Visible.Select(s => s.Id));
        Assert.False(radio.Remove("s2"));
    }

    [Fact]
    public void Search_and_select_support_global_search_jumps_even_through_a_text_filter()
    {
        var radio = Make();

        var hit = Assert.Single(radio.Search(ListSearch.Tokenize("swing")));
        Assert.Equal(new PipBoySearchHit(PipBoyTab.Radio, "s2", "Beta Radio", "Swing"), hit);

        radio.SetSearch("alpha");
        Assert.True(radio.Select("s3"));
        Assert.Equal("s3", radio.CurrentKey);
        Assert.Equal(3, radio.View.Visible.Count);
        Assert.False(radio.Select("nope"));
    }

    static FakeRecordReader Feed()
    {
        var records = new FakeRecordReader();
        records.Add("0001:Q.esm", "QUST").Aliases.AddRange(new[]
        {
            new AliasDisplay("0010:Q.esm", "0020:Q.esm"),
            new AliasDisplay("0011:Q.esm", "0021:Q.esm"),
            new AliasDisplay(null, "0022:Q.esm"),
            new AliasDisplay("0012:Q.esm", "0023:Q.esm"),
        });
        records.Add("0002:Q.esm", "QUST").Aliases.AddRange(new[]
        {
            new AliasDisplay("0010:Q.esm", "0024:Q.esm"),
            new AliasDisplay("0013:Q.esm", "0021:Q.esm"),
        });
        records.Add("0010:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "98";
        records.Add("0011:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "91.5";
        records.Add("0012:Q.esm", "REFR");
        records.Add("0013:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "86.1";
        records.Add("0020:Q.esm", "MESG", name: "Diamond City Radio");
        records.Add("0021:Q.esm", "MESG", name: "Distress Signal");
        records.Add("0022:Q.esm", "MESG", name: "No Reference");
        records.Add("0023:Q.esm", "MESG", name: "Dad");
        records.Add("0024:Q.esm", "MESG", name: "Second Name");
        return records;
    }

    [Fact]
    public void Stations_are_the_aliases_that_force_a_transmitter_with_a_frequency_and_a_named_message()
    {
        var stations = RadioStations.Build(Feed(), new[] { "0001:Q.esm" });

        Assert.Equal(new[] { "Diamond City Radio", "Distress Signal" }, stations.Select(s => s.Name));
        Assert.Equal(new[] { 98.0, 91.5 }, stations.Select(s => s.Frequency!.Value));
        Assert.Equal(new[] { "0010:Q.esm", "0011:Q.esm" }, stations.Select(s => s.Id));
    }

    [Fact]
    public void The_first_quest_naming_a_transmitter_wins_and_equal_names_stay_separate_rows()
    {
        var stations = RadioStations.Build(Feed(), new[] { "0001:Q.esm", "0002:Q.esm" });

        Assert.Equal(new[] { "0010:Q.esm", "0011:Q.esm", "0013:Q.esm" }, stations.Select(s => s.Id));
        Assert.Equal("Diamond City Radio", stations[0].Name);
        Assert.Equal(2, stations.Count(s => s.Name == "Distress Signal"));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("not a number")]
    [InlineData("")]
    [InlineData(null)]
    public void A_transmitter_without_a_readable_frequency_is_not_listed(string? frequency)
    {
        var records = Feed();
        records.Records["0010:Q.esm"].Scalars.Remove(RadioStations.FrequencyPath);
        if (frequency is not null) records.Records["0010:Q.esm"].Scalars[RadioStations.FrequencyPath] = frequency;

        Assert.DoesNotContain(RadioStations.Build(records, new[] { "0001:Q.esm" }), s => s.Id == "0010:Q.esm");
    }

    [Fact]
    public void A_quest_that_is_not_in_the_data_or_a_message_without_text_gives_no_station()
    {
        var records = Feed();
        records.Add("0003:Q.esm", "QUST").Aliases.Add(new AliasDisplay("0014:Q.esm", "0025:Q.esm"));
        records.Add("0014:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "90";
        records.Add("0025:Q.esm", "MESG");

        Assert.Empty(RadioStations.Build(records, new[] { "9999:Q.esm" }));
        Assert.Empty(RadioStations.Build(records, new[] { "0003:Q.esm" }));
    }

    [Fact]
    public void A_built_station_shows_its_name_and_frequency_in_the_now_playing_lines()
    {
        var radio = new RadioModel(RadioStations.Build(Feed(), new[] { "0001:Q.esm" }));

        radio.Play("0010:Q.esm");

        Assert.Equal(new[] { "NOW PLAYING", "Diamond City Radio", "FREQ 98.0" }, radio.NowPlayingLines);
    }
}

public class PipBoyStatusTests
{
    sealed class FakeStatus : IPlayerStatusSource
    {
        public string? PlayerName { get; set; } = "Sample Survivor";

        public double? Health { get; set; } = 40;

        public double? MaxHealth { get; set; } = 100;

        public double? PendingHealthGain { get; set; }

        public double? Radiation { get; set; }

        public IReadOnlyList<DamageTotal>? DamageTotals { get; set; }

        public IReadOnlyList<DamageTotal>? ResistTotals { get; set; }

        public AidSupply? Stimpak { get; set; }

        public AidSupply? RadAway { get; set; }

        public List<EffectSource> EffectList { get; } = new();

        public List<SpecialEntry> SpecialList { get; } = new();

        public List<OwnedPerk> PerkList { get; } = new();

        public Dictionary<LimbKind, LimbCondition> Limbs { get; } = new();

        public bool ReadOnly { get; set; }

        public IReadOnlyList<EffectSource> Effects => EffectList;

        public IReadOnlyList<SpecialEntry> Special => SpecialList;

        public IReadOnlyList<OwnedPerk> Perks => PerkList;

        public LimbCondition? Limb(LimbKind limb) => Limbs.GetValueOrDefault(limb);
    }

    static FakeStatus WithSpecial()
    {
        var source = new FakeStatus();
        source.SpecialList.Add(new SpecialEntry("s", "Strength", 6, 1, "Strength text"));
        source.SpecialList.Add(new SpecialEntry("p", "Perception", 5.5, -2, "Perception text"));
        source.SpecialList.Add(new SpecialEntry("e", "Endurance", 4));
        return source;
    }

    static FakeStatus WithPerks()
    {
        var source = new FakeStatus();
        source.PerkList.Add(new OwnedPerk("z", "Zeta", 1, new[] { "z1" }));
        source.PerkList.Add(new OwnedPerk("a", "Alpha", 2, new[] { "a1", "a2", "a3" }));
        source.PerkList.Add(new OwnedPerk("b", "beta", 1, new[] { "b1", "b2" }));
        return source;
    }

    [Fact]
    public void Sub_tab_clamps_without_wrap_and_resets_selection_rank_and_effect_panel()
    {
        var source = WithPerks();
        source.EffectList.Add(new EffectSource(1, "Chem", new[] { new EffectLine("Speed", 1) }));
        var model = new PlayerStatusModel(source);
        Assert.True(model.ToggleEffects());

        model.SetSubTab(-5);
        Assert.Equal(StatusSubTab.Status, model.SubTab);
        Assert.True(model.EffectsShown);

        model.SetSubTab(9);
        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.False(model.EffectsShown);
        Assert.Equal("Alpha (2)", model.View.Current!.Label);

        Assert.True(model.NextRank());
        model.View.SelectVisible(1);
        model.SetSubTab(StatusSubTab.Special);
        model.SetSubTab(StatusSubTab.Perks);
        Assert.Equal(0, model.View.CursorIndex);
        Assert.Equal(2, model.ViewedRank);
    }

    [Fact]
    public void Condition_hides_missing_limbs_and_marks_crippled_ones()
    {
        var source = new FakeStatus { Health = -3, MaxHealth = 100 };
        source.Limbs[LimbKind.Head] = new LimbCondition(0.75);
        source.Limbs[LimbKind.LeftLeg] = new LimbCondition(0, true);
        source.Limbs[LimbKind.RightLeg] = new LimbCondition(0);
        var model = new PlayerStatusModel(source);

        var rows = model.Condition;

        Assert.Equal(new[] { "Head", "Left leg", "Right leg", "Torso" }, rows.Select(row => row.Label));
        Assert.Equal("75%", rows[0].Text);
        Assert.Equal("CRIPPLED", rows[1].Text);
        Assert.True(rows[1].Crippled);
        Assert.Equal("0%", rows[2].Text);
        Assert.False(rows[2].Crippled);
        Assert.Equal("0/100", rows[3].Text);
    }

    [Fact]
    public void Torso_shows_a_lighter_pending_segment_only_while_a_gain_is_pending_and_never_past_the_maximum()
    {
        var source = new FakeStatus { Health = 40, MaxHealth = 100 };
        var model = new PlayerStatusModel(source);
        var torso = model.Condition.Single();
        Assert.Equal("40/100", torso.Text);
        Assert.Equal(0.4, torso.Fraction, 6);
        Assert.Equal(0.4, torso.PendingFraction, 6);

        source.PendingHealthGain = 30;
        Assert.Equal(0.7, model.Condition.Single().PendingFraction, 6);

        source.PendingHealthGain = 500;
        Assert.Equal(1.0, model.Condition.Single().PendingFraction, 6);

        source.Health = null;
        Assert.Empty(model.Condition);
    }

    [Fact]
    public void Radiation_row_appears_only_above_zero()
    {
        var source = new FakeStatus { Radiation = 0 };
        var model = new PlayerStatusModel(source);
        Assert.Null(model.RadiationFraction);
        Assert.DoesNotContain(model.View.Visible, row => row.Key == "radiation");

        source.Radiation = 0.25;
        model.Refresh();
        Assert.Equal(0.25, model.RadiationFraction!.Value);
        Assert.Contains(model.View.Visible, row => row is { Key: "radiation", Value: "25%" });
    }

    [Fact]
    public void Damage_and_resist_lines_omit_zero_kinds_and_fall_back_to_physical_zero()
    {
        var source = new FakeStatus
        {
            DamageTotals = new[] { new DamageTotal("ballistic", 12.5), new DamageTotal("energy", 0), new DamageTotal("fire", 3) },
            ResistTotals = new[] { new DamageTotal("ballistic", 0), new DamageTotal("energy", 0) },
        };
        var model = new PlayerStatusModel(source);

        Assert.Equal("BALLISTIC 12.5  FIRE 3", model.DamageLine);
        Assert.Equal("PHYSICAL 0", model.ResistLine);

        source.DamageTotals = null;
        source.ResistTotals = null;
        Assert.Null(model.DamageLine);
        Assert.Null(model.ResistLine);
    }

    [Fact]
    public void Aid_actions_need_a_positive_count_and_a_player_who_can_act()
    {
        var source = new FakeStatus { Stimpak = new AidSupply("Stimpak", 2), RadAway = new AidSupply("RadAway", 0) };
        var model = new PlayerStatusModel(source);
        var requested = new List<AidKind>();
        model.AidRequested += requested.Add;

        Assert.Equal(new[] { "USE STIMPAK (2)", "USE RADAWAY (0)" }, model.Aid.Select(action => action.Label));
        Assert.Equal(new[] { true, false }, model.Aid.Select(action => action.Enabled));

        Assert.True(model.RequestAid(AidKind.Stimpak));
        Assert.False(model.RequestAid(AidKind.RadAway));
        Assert.Equal(new[] { AidKind.Stimpak }, requested);

        source.ReadOnly = true;
        Assert.False(model.RequestAid(AidKind.Stimpak));
        Assert.All(model.Aid, action => Assert.False(action.Enabled));
        Assert.Single(requested);
    }

    [Fact]
    public void Perk_chart_is_offered_and_requested_only_when_something_can_open_it()
    {
        var view = new StatusListView(new PlayerStatusModel(new FakeStatus()));

        Assert.DoesNotContain(view.Hints, hint => hint.Action == MenuInputAction.SwitchView);
        Assert.False(view.Handle(MenuInputAction.SwitchView));

        var requests = 0;
        view.PerkChartRequested += () => requests++;

        Assert.Contains(new MenuHint(MenuInputAction.SwitchView, StatusListView.PerkChartHint), view.Hints);
        Assert.True(view.Handle(MenuInputAction.SwitchView));
        Assert.Equal(1, requests);
        var real = PipboyHints.Real(PipBoyTab.Stats, view.Hints, SwfTranslations.Parse(Array.Empty<byte>()));
        Assert.Contains(new MenuHint(MenuInputAction.SwitchView, "PERK CHART"), real);
    }

    [Fact]
    public void Aid_row_accept_requests_aid_through_the_list_view()
    {
        var source = new FakeStatus { Stimpak = new AidSupply("Stimpak", 1) };
        var model = new PlayerStatusModel(source);
        var view = new StatusListView(model);
        var requested = new List<AidKind>();
        model.AidRequested += requested.Add;

        var index = model.View.Visible.ToList().FindIndex(row => row.Key == "aid:stimpak");
        Assert.True(view.Activate(index));

        Assert.Equal(new[] { AidKind.Stimpak }, requested);
        Assert.Equal("Use", view.Hints.First(hint => hint.Action == MenuInputAction.Accept).Label);
    }

    [Fact]
    public void Effects_merge_by_name_group_ascending_and_format_values()
    {
        var source = new FakeStatus();
        source.EffectList.Add(new EffectSource(2, "Late", new[] { new EffectLine("Glowing", 0, CustomDescription: true) }));
        source.EffectList.Add(new EffectSource(1, "Chem", new[]
        {
            new EffectLine("Strength", 1),
            new EffectLine("Strength", 2.256, Duration: 30),
            new EffectLine("Speed", 10, true),
            new EffectLine("Slow", -4.5),
        }));
        var model = new PlayerStatusModel(source);

        var groups = model.EffectView;

        Assert.Equal(new[] { 1, 2 }, groups.Select(group => group.Group));
        Assert.Equal("CHEM", groups[0].Entries[0].Source);
        Assert.Equal(new[] { "STRENGTH +3.26", "SPEED +10%", "SLOW -4.5" }, groups[0].Entries[0].Lines);
        Assert.Equal(new[] { "GLOWING" }, groups[1].Entries[0].Lines);
        Assert.Equal(new[] { "CHEM:", "STRENGTH +3.26", "SPEED +10%", "SLOW -4.5", "LATE:", "GLOWING" }, model.EffectLines);
        Assert.Equal(new[] { "CHEM:", "STRENGTH +3.26", "SPEED +10%", "SLOW -4.5", "LATE:", "GLOWING" }, model.ActiveEffectLines);
        source.EffectList.Add(new EffectSource(3, "Buff", new[] { new EffectLine("Endurance", 2, Duration: 90) }));
        Assert.Contains("ENDURANCE +2  1:30", model.ActiveEffectLines);
        Assert.Equal("45s", PlayerStatusModel.FormatEffectDuration(45));
        Assert.Equal("1:30", PlayerStatusModel.FormatEffectDuration(90));
        Assert.Equal("1h 05m", PlayerStatusModel.FormatEffectDuration(3900));
        Assert.Equal(string.Empty, PlayerStatusModel.FormatEffectDuration(0));
    }

    [Fact]
    public void Effect_toggle_needs_effects_and_the_panel_closes_when_they_vanish()
    {
        var source = new FakeStatus();
        var model = new PlayerStatusModel(source);
        Assert.False(model.HasEffects);
        Assert.False(model.ToggleEffects());

        source.EffectList.Add(new EffectSource(1, "Chem", new[] { new EffectLine("Speed", 1) }));
        model.Refresh();
        Assert.True(model.ToggleEffects());
        Assert.True(model.EffectsShown);
        Assert.True(model.Back());
        Assert.False(model.EffectsShown);
        Assert.False(model.Back());

        Assert.True(model.ToggleEffects());
        source.EffectList.Clear();
        model.Refresh();
        Assert.False(model.EffectsShown);
        Assert.False(model.Back());
    }

    [Fact]
    public void Effect_scroll_is_clamped_at_both_ends_and_only_moves_while_the_panel_is_shown()
    {
        var source = new FakeStatus();
        source.EffectList.Add(new EffectSource(1, "Chem", Enumerable.Range(0, 19).Select(i => new EffectLine("Line" + i, 1)).ToArray()));
        var model = new PlayerStatusModel(source) { EffectViewRows = 5 };
        Assert.False(model.ScrollEffects(1));

        model.ToggleEffects();
        Assert.Equal(20, model.EffectLines.Count);
        Assert.True(model.ScrollEffects(100));
        Assert.Equal(15, model.EffectScroll);
        Assert.False(model.ScrollEffects(1));
        Assert.True(model.ScrollEffects(-100));
        Assert.Equal(0, model.EffectScroll);
        Assert.False(model.ScrollEffects(-1));
    }

    [Fact]
    public void Special_rows_keep_source_order_and_mark_modifiers()
    {
        var model = new PlayerStatusModel(WithSpecial());
        model.SetSubTab(StatusSubTab.Special);

        Assert.Equal(new[] { "Strength", "Perception", "Endurance" }, model.View.Visible.Select(row => row.Label));
        Assert.Equal(new[] { "+6", "-5.5", "4" }, model.View.Visible.Select(row => row.Value));
        Assert.Equal("Strength text", model.SelectedDescription);

        model.View.Move(OpenCommonwealth.Services.Ui.Lists.CursorMove.Down);
        Assert.Equal("Perception text", model.SelectedDescription);
        model.View.Move(OpenCommonwealth.Services.Ui.Lists.CursorMove.Down);
        model.View.Move(OpenCommonwealth.Services.Ui.Lists.CursorMove.Down);
        Assert.Equal("Endurance", model.View.Current!.Label);
    }

    [Fact]
    public void Perks_sort_ordinally_and_show_rank_only_above_one()
    {
        var model = new PlayerStatusModel(WithPerks());
        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal(new[] { "Alpha (2)", "Zeta", "beta" }, model.View.Visible.Select(row => row.Label));
        Assert.Equal(string.Empty, model.EmptyMessage);
    }

    [Fact]
    public void Perk_rank_preview_is_bounded_marks_unowned_ranks_and_resets_with_the_selection()
    {
        var model = new PlayerStatusModel(WithPerks());
        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal(2, model.ViewedRank);
        Assert.Equal("RANK 2 / 3", model.RankLine);
        Assert.Equal("a2", model.SelectedDescription);
        Assert.True(model.CanPrevRank);
        Assert.True(model.CanNextRank);

        Assert.True(model.NextRank());
        Assert.Equal("RANK 3 / 3 (not owned)", model.RankLine);
        Assert.Equal("a3", model.SelectedDescription);
        Assert.False(model.CanNextRank);
        Assert.False(model.NextRank());

        Assert.True(model.PrevRank());
        Assert.True(model.PrevRank());
        Assert.Equal(1, model.ViewedRank);
        Assert.False(model.CanPrevRank);
        Assert.False(model.PrevRank());
        Assert.Equal("RANK 1 / 3", model.RankLine);

        model.View.SelectVisible(1);
        Assert.Equal(string.Empty, model.RankLine);
        Assert.False(model.CanPrevRank);
        Assert.False(model.CanNextRank);
        model.View.SelectVisible(0);
        Assert.Equal(2, model.ViewedRank);
    }

    [Fact]
    public void Perk_list_without_perks_shows_the_empty_message_and_no_rank_actions()
    {
        var model = new PlayerStatusModel(new FakeStatus());
        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal("NO PERKS", model.EmptyMessage);
        Assert.Null(model.SelectedPerk);
        Assert.False(model.CanNextRank);
        Assert.False(model.PrevRank());
    }

    [Fact]
    public void Refresh_keeps_the_selected_row_by_key_and_resets_the_viewed_rank()
    {
        var source = WithPerks();
        var model = new PlayerStatusModel(source);
        model.SetSubTab(StatusSubTab.Perks);
        model.View.SelectVisible(2);
        Assert.Equal("beta", model.SelectedPerk!.Name);
        model.NextRank();

        source.PerkList.Add(new OwnedPerk("c", "Aardvark", 1, new[] { "c1" }));
        model.Refresh();

        Assert.Equal("beta", model.SelectedPerk!.Name);
        Assert.Equal(1, model.ViewedRank);
    }

    [Fact]
    public void Select_by_key_switches_sub_tab_and_a_missing_key_changes_nothing()
    {
        var source = WithPerks();
        source.SpecialList.Add(new SpecialEntry("s", "Strength", 6));
        var model = new PlayerStatusModel(source);

        Assert.True(model.Select("perk:b"));
        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.Equal("perk:b", model.CurrentKey);

        Assert.False(model.Select("special:missing"));
        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.Equal("perk:b", model.CurrentKey);

        Assert.True(model.Select("special:s"));
        Assert.Equal(StatusSubTab.Special, model.SubTab);
    }

    [Fact]
    public void Search_finds_special_attributes_and_perks_by_text_and_pip_boy_jumps_to_them()
    {
        var source = WithPerks();
        source.SpecialList.Add(new SpecialEntry("s", "Strength", 6, 0, "Lifts heavy loads"));
        var model = new PlayerStatusModel(source);
        var pipBoy = new PipBoyModel { InstantTransitions = true };
        pipBoy.Register(model);
        pipBoy.Open(PipBoyTab.Inventory);

        pipBoy.Search("heavy");
        Assert.Equal(new[] { "special:s" }, pipBoy.SearchHits.Select(hit => hit.Key));

        Assert.True(pipBoy.JumpToHit(0));
        Assert.Equal(PipBoyTab.Stats, pipBoy.Tab);
        Assert.Equal(StatusSubTab.Special, model.SubTab);

        pipBoy.Search("a3");
        Assert.Equal(new[] { "perk:a" }, pipBoy.SearchHits.Select(hit => hit.Key));
    }

    [Fact]
    public void List_view_tabs_follow_the_sub_tab_and_hints_offer_rank_and_effect_actions()
    {
        var source = WithPerks();
        source.EffectList.Add(new EffectSource(1, "Chem", new[] { new EffectLine("Speed", 1) }));
        var model = new PlayerStatusModel(source);
        var view = new StatusListView(model);

        Assert.Equal(new[] { "STATUS", "SPECIAL", "PERKS" }, view.Tabs);
        Assert.Contains(view.Hints, hint => hint is { Action: MenuInputAction.Favourite, Label: "Show effects" });

        view.SelectTab(2);
        Assert.Equal(2, view.TabIndex);
        Assert.Contains(view.Hints, hint => hint is { Action: MenuInputAction.Favourite, Label: "Next rank" });
        Assert.Contains(view.Hints, hint => hint is { Action: MenuInputAction.Compare, Label: "Previous rank" });

        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.Equal(3, model.ViewedRank);
        Assert.DoesNotContain(view.Hints, hint => hint.Action == MenuInputAction.Favourite);
        Assert.True(view.PrevRank());
        Assert.Equal(2, model.ViewedRank);
    }

    [Fact]
    public void Disposing_the_list_view_stops_it_following_the_model()
    {
        var model = new PlayerStatusModel(new FakeStatus());
        var view = new StatusListView(model);
        var raised = 0;
        view.Changed += () => raised++;

        model.Refresh();
        Assert.Equal(1, raised);

        view.Dispose();
        model.Refresh();

        Assert.Equal(1, raised);
    }
}

public class PipBoyStatusWiringTests
{
    [Fact]
    public void The_sample_status_feeds_every_footer_tab()
    {
        var status = new SamplePlayerStatus();

        Assert.Equal(new[] { "HP  62/100", "LEVEL 7", "AP  70/90" }, PipBoyFooter.Segments(PipBoyTab.Stats, status));
        Assert.Equal(new[] { "64/100", "215" }, PipBoyFooter.Segments(PipBoyTab.Inventory, status));
        Assert.Equal(new[] { "3.14.2026", "3:09 PM" }, PipBoyFooter.Segments(PipBoyTab.Data, status));
        Assert.Equal(new[] { "3.14.2026", "3:09 PM", "Town B" }, PipBoyFooter.Segments(PipBoyTab.Map, status));
        Assert.Empty(PipBoyFooter.Segments(PipBoyTab.Radio, status));
    }

    [Fact]
    public void The_status_tab_model_built_from_the_sample_is_the_stats_source_with_rows()
    {
        var model = GallerySamples.NewStatus(new SamplePlayerStatus());

        Assert.Equal(PipBoyTab.Stats, model.Tab);
        Assert.Equal("Character A", model.Heading);
        Assert.Equal("limb:head", model.CurrentKey);
        Assert.Equal(new[] { "STATUS", "SPECIAL", "PERKS" }, model.SubTabLabels);

        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal(string.Empty, model.EmptyMessage);
        Assert.Equal("perk:perk_a", model.CurrentKey);
    }
}

public class PipBoyTabPlanTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Samples_plan_has_every_tab_whatever_data_exists(bool hasInventory, bool hasQuestLog)
    {
        var tabs = PipBoyTabPlan.Tabs(true, hasInventory, hasQuestLog);

        Assert.Equal(new[] { PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map, PipBoyTab.Radio }, tabs);
        Assert.Equal(PipBoyTab.Stats, PipBoyTabPlan.Start(tabs));
    }

    [Fact]
    public void Without_samples_and_without_data_there_are_no_tabs_and_no_start()
    {
        var tabs = PipBoyTabPlan.Tabs(false, false, false);

        Assert.Empty(tabs);
        Assert.Null(PipBoyTabPlan.Start(tabs));
    }

    [Fact]
    public void Header_lists_only_built_tabs_in_tab_order()
    {
        Assert.Equal(new[] { PipBoyTab.Inventory, PipBoyTab.Data }, PipBoyTabPlan.Header(new[] { PipBoyTab.Data, PipBoyTab.Inventory }));
        Assert.Equal(new[] { PipBoyTab.Inventory }, PipBoyTabPlan.Header(new[] { PipBoyTab.Inventory, PipBoyTab.Inventory }));
        Assert.Empty(PipBoyTabPlan.Header(System.Array.Empty<PipBoyTab>()));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public void Header_of_a_plan_is_the_plan_with_nothing_greyed_in(bool samples, bool hasInventory, bool hasQuestLog)
    {
        var plan = PipBoyTabPlan.Tabs(samples, hasInventory, hasQuestLog);

        Assert.Equal(plan.OrderBy(tab => tab), PipBoyTabPlan.Header(plan));
    }
}
}
