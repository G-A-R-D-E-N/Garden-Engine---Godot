using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using OpenCommonwealth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests
{

public class CharacterCrossLayoutTests
{
    static FavouritesCrossModel Open(CrossMode mode, params int[] filled)
    {
        var slots = Enumerable.Range(1, FavouritesCrossModel.SlotCount)
            .Select(s => filled.Contains(s) ? new FavoriteEntry("Item " + s) : null).ToArray();
        return FavouritesCrossModel.TryOpen(mode, slots, false, false)!;
    }

    [Theory]
    [InlineData(3, -1, 0)]
    [InlineData(1, -3, 0)]
    [InlineData(4, 1, 0)]
    [InlineData(6, 3, 0)]
    [InlineData(9, 0, -1)]
    [InlineData(7, 0, -3)]
    [InlineData(10, 0, 1)]
    [InlineData(12, 0, 3)]
    public void Slots_sit_on_the_four_arms_with_ring_one_next_to_the_centre(int slot, int x, int y)
    {
        var at = CrossLayout.Offset(slot, 10);

        Assert.Equal(x * 10.0, at.X);
        Assert.Equal(y * 10.0, at.Y);
    }

    [Fact]
    public void An_out_of_range_slot_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CrossLayout.Offset(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => CrossLayout.Offset(13, 10));
    }

    [Fact]
    public void A_point_hits_the_nearest_visible_slot_within_the_radius_and_nothing_outside_it()
    {
        var model = Open(CrossMode.Assign);

        Assert.Equal(4, CrossLayout.Hit(model, 11, 2, 10, 6));
        Assert.Equal(9, CrossLayout.Hit(model, 0, -9, 10, 6));
        Assert.Null(CrossLayout.Hit(model, 40, 40, 10, 6));
        Assert.Null(CrossLayout.Hit(model, 0, 0, 10, 6));
        Assert.Null(CrossLayout.Hit(model, double.NaN, 0, 10, 6));
        Assert.Null(CrossLayout.Hit(model, 10, 0, 10, 0));
    }

    [Fact]
    public void A_quick_menu_skips_hidden_slots_when_hit_testing()
    {
        var model = Open(CrossMode.Quick, 3);

        Assert.True(model.IsVisible(3));
        Assert.False(model.IsVisible(1));
        Assert.Null(CrossLayout.Hit(model, -30, 0, 10, 6));
        Assert.Equal(3, CrossLayout.Hit(model, -10, 0, 10, 6));
    }
}

public class CharacterDataTests
{
    static readonly OwnedPerkRequirementChecker Checker = new();

    static readonly GenericCharacterData Data = new();

    [Theory]
    [InlineData("own:p1", 1, true)]
    [InlineData("own:p1", 2, true)]
    [InlineData("own:p1", 0, false)]
    [InlineData("own:p1", -1, false)]
    public void Own_requirement_is_met_only_for_a_positive_rank(string requirement, int rank, bool expected)
    {
        var ranks = new Dictionary<string, int> { ["p1"] = rank };

        Assert.Equal(expected, Checker.IsMet(requirement, ranks));
    }

    [Fact]
    public void Own_requirement_is_not_met_when_the_perk_is_missing_or_a_different_perk_is_owned()
    {
        Assert.False(Checker.IsMet("own:p1", new Dictionary<string, int>()));
        Assert.False(Checker.IsMet("own:p1", new Dictionary<string, int> { ["p2"] = 3 }));
        Assert.False(Checker.IsMet("own:", new Dictionary<string, int> { ["p1"] = 1 }));
    }

    [Theory]
    [InlineData("p1")]
    [InlineData("OWN:p1")]
    [InlineData("Own:p1")]
    [InlineData("xown:p1")]
    [InlineData("own p1")]
    [InlineData("")]
    public void Requirement_without_the_exact_own_prefix_is_never_met(string requirement)
    {
        var ranks = new Dictionary<string, int> { ["p1"] = 1, [requirement] = 1 };

        Assert.False(Checker.IsMet(requirement, ranks));
    }

    [Fact]
    public void Own_requirement_matches_the_perk_id_case_sensitively()
    {
        Assert.False(Checker.IsMet("own:P1", new Dictionary<string, int> { ["p1"] = 1 }));
    }

    [Fact]
    public void Generic_data_exposes_seven_stats_with_exact_ids_labels_and_limits()
    {
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6", "s7" }, Data.Stats.Select(s => s.Id));
        Assert.Equal(new[] { "Stat 1", "Stat 2", "Stat 3", "Stat 4", "Stat 5", "Stat 6", "Stat 7" }, Data.Stats.Select(s => s.Label));
        Assert.All(Data.Stats, s =>
        {
            Assert.Equal(1, s.Min);
            Assert.Equal(10, s.Max);
            Assert.Equal(1, s.PointCost);
            Assert.Equal(string.Empty, s.Description);
        });
        Assert.Equal(5, Data.StatPoints);
        Assert.True(Data.RequireAllStatPointsSpent);
    }

    [Fact]
    public void Generic_data_presets_have_exact_names_and_values()
    {
        Assert.Equal(new[] { "Even", "Focused" }, Data.StatPresets.Select(p => p.Name));

        var even = Data.StatPresets[0].Values;
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5" }, even.Keys.OrderBy(k => k));
        Assert.All(even.Values, v => Assert.Equal(2, v));

        var focused = Data.StatPresets[1].Values;
        Assert.Equal(new[] { "s1" }, focused.Keys);
        Assert.Equal(6, focused["s1"]);
    }

    [Fact]
    public void Generic_data_perks_have_exact_ids_categories_ranks_and_requirements()
    {
        Assert.Equal(new[] { "p1", "p2", "p3" }, Data.Perks.Select(p => p.Id));
        Assert.Equal(new[] { "Perk 1", "Perk 2", "Perk 3" }, Data.Perks.Select(p => p.Name));
        Assert.Equal(new[] { "Group A", "Group A", "Group B" }, Data.Perks.Select(p => p.Category));

        Assert.Equal(new[] { "Rank one of perk 1.", "Rank two of perk 1." }, Data.Perks[0].Ranks.Select(r => r.Text));
        Assert.Equal(new[] { "Perk 2 text." }, Data.Perks[1].Ranks.Select(r => r.Text));
        Assert.Equal(new[] { "Perk 3 text." }, Data.Perks[2].Ranks.Select(r => r.Text));

        Assert.Null(Data.Perks[0].Ranks[0].Requires);
        Assert.Equal(new[] { "own:p1" }, Data.Perks[1].Ranks[0].Requires);
        Assert.Null(Data.Perks[2].Ranks[0].Requires);
    }

    [Fact]
    public void Generic_data_uses_the_owned_perk_checker_so_p2_needs_p1()
    {
        var requirement = Data.Perks[1].Ranks[0].Requires![0];

        Assert.IsType<OwnedPerkRequirementChecker>(Data.PerkRequirements);
        Assert.False(Data.PerkRequirements.IsMet(requirement, new Dictionary<string, int>()));
        Assert.True(Data.PerkRequirements.IsMet(requirement, new Dictionary<string, int> { ["p1"] = 1 }));
    }

    [Fact]
    public void Generic_data_derived_stats_compute_exact_values()
    {
        Assert.Equal(new[] { "d1", "d2" }, Data.DerivedStats.Select(d => d.Id));
        Assert.Equal(new[] { "Total of 1 and 2", "Double of 3" }, Data.DerivedStats.Select(d => d.Label));
        Assert.All(Data.DerivedStats, d => Assert.True(d.HigherIsBetter));

        var values = new Dictionary<string, double> { ["s1"] = 3, ["s2"] = 4.5, ["s3"] = 4 };

        Assert.Equal(7.5, Data.DerivedStats[0].Formula(values));
        Assert.Equal(8.0, Data.DerivedStats[1].Formula(values));
    }
}

public class CharacterFavouritesCrossTests
{
    static FavoriteEntry?[] Slots(params int[] filled)
    {
        var slots = new FavoriteEntry?[FavouritesCrossModel.SlotCount];
        foreach (var s in filled) slots[s - 1] = new FavoriteEntry($"Item{s}");
        return slots;
    }

    static (FavouritesCrossModel Model, List<string> Sounds) Open(CrossMode mode, params int[] filled)
    {
        var model = FavouritesCrossModel.TryOpen(mode, Slots(filled), false, false)!;
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;
        return (model, sounds);
    }

    static int? Press(FavouritesCrossModel model, MenuInputAction action)
    {
        model.Handle(action);
        return model.Highlighted;
    }

    [Fact]
    public void Open_is_refused_for_bad_input_another_modal_or_a_pause_and_an_empty_quick_cross_plays_the_error()
    {
        var errors = new List<string>();

        Assert.Null(FavouritesCrossModel.TryOpen(CrossMode.Assign, null, false, false));
        Assert.Null(FavouritesCrossModel.TryOpen(CrossMode.Assign, Slots().Take(11).ToArray(), false, false));
        Assert.Null(FavouritesCrossModel.TryOpen(CrossMode.Assign, Slots(1), true, false));
        Assert.Null(FavouritesCrossModel.TryOpen(CrossMode.Assign, Slots(1), false, true));
        Assert.Null(FavouritesCrossModel.TryOpen(CrossMode.Quick, Slots(), false, false, errors.Add));
        Assert.Equal(new[] { "ui.error" }, errors);
        Assert.Equal(CrossMode.Assign, FavouritesCrossModel.TryOpen(CrossMode.Assign, Slots(), false, false)?.Mode);
        Assert.Equal(CrossMode.Quick, FavouritesCrossModel.TryOpen(CrossMode.Quick, Slots(3), false, false)?.Mode);
    }

    [Fact]
    public void Slot_geometry_round_trips_and_the_key_labels_follow_the_number_row()
    {
        for (var slot = 1; slot <= FavouritesCrossModel.SlotCount; slot++)
            Assert.Equal(slot, FavouritesCrossModel.SlotAt(FavouritesCrossModel.ArmOf(slot), FavouritesCrossModel.RingOf(slot)));
        Assert.Equal(new[] { "1", "0", "-", "=" }, new[] { 1, 10, 11, 12 }.Select(FavouritesCrossModel.LabelOf));
        Assert.Equal(3, FavouritesCrossModel.RingOf(1));
        Assert.Equal(1, FavouritesCrossModel.RingOf(4));
        Assert.Equal(1, FavouritesCrossModel.RingOf(9));
        Assert.Equal(1, FavouritesCrossModel.RingOf(10));
    }

    [Theory]
    [InlineData(MenuInputAction.Up, 9)]
    [InlineData(MenuInputAction.Down, 10)]
    [InlineData(MenuInputAction.Left, 3)]
    [InlineData(MenuInputAction.Right, 4)]
    public void The_first_direction_press_lands_on_the_ring_one_slot_of_that_arm(MenuInputAction action, int slot)
    {
        var (model, sounds) = Open(CrossMode.Assign);

        Assert.Null(model.Highlighted);
        Assert.Equal(slot, Press(model, action));
        Assert.Equal(new[] { "ui.focus.1" }, sounds);
    }

    [Theory]
    [InlineData(4, MenuInputAction.Right, 5)]
    [InlineData(5, MenuInputAction.Right, 6)]
    [InlineData(6, MenuInputAction.Right, 6)]
    [InlineData(5, MenuInputAction.Left, 4)]
    [InlineData(4, MenuInputAction.Left, 3)]
    [InlineData(6, MenuInputAction.Up, 9)]
    [InlineData(6, MenuInputAction.Down, 10)]
    [InlineData(3, MenuInputAction.Left, 2)]
    [InlineData(2, MenuInputAction.Left, 1)]
    [InlineData(1, MenuInputAction.Left, 1)]
    [InlineData(1, MenuInputAction.Right, 2)]
    [InlineData(3, MenuInputAction.Right, 4)]
    [InlineData(1, MenuInputAction.Up, 9)]
    [InlineData(9, MenuInputAction.Up, 8)]
    [InlineData(8, MenuInputAction.Up, 7)]
    [InlineData(7, MenuInputAction.Up, 7)]
    [InlineData(7, MenuInputAction.Down, 8)]
    [InlineData(9, MenuInputAction.Down, 10)]
    [InlineData(8, MenuInputAction.Left, 3)]
    [InlineData(8, MenuInputAction.Right, 4)]
    [InlineData(10, MenuInputAction.Down, 11)]
    [InlineData(11, MenuInputAction.Down, 12)]
    [InlineData(12, MenuInputAction.Down, 12)]
    [InlineData(10, MenuInputAction.Up, 9)]
    [InlineData(12, MenuInputAction.Up, 11)]
    [InlineData(12, MenuInputAction.Left, 3)]
    [InlineData(11, MenuInputAction.Right, 4)]
    public void Direction_presses_walk_the_cross_without_wrapping(int from, MenuInputAction action, int expected)
    {
        var (model, _) = Open(CrossMode.Assign);
        model.Select(from);

        Assert.Equal(expected, Press(model, action));
    }

    [Fact]
    public void Moving_out_along_an_arm_plays_the_ring_cue_for_each_ring()
    {
        var (model, sounds) = Open(CrossMode.Assign);

        model.Select(4);
        model.Move(MenuInputAction.Right);
        model.Move(MenuInputAction.Right);
        model.Move(MenuInputAction.Right);

        Assert.Equal(new[] { "ui.focus.1", "ui.focus.2", "ui.focus.3" }, sounds);
    }

    [Fact]
    public void Stick_deflection_picks_the_arm_by_direction_and_the_ring_by_distance()
    {
        var (model, sounds) = Open(CrossMode.Assign);

        Assert.False(model.Stick(0.1, 0.1));
        Assert.False(model.Stick(double.NaN, 1));
        Assert.Null(model.Highlighted);

        Assert.True(model.Stick(0.5, 0));
        Assert.Equal(4, model.Highlighted);
        Assert.True(model.Stick(0.7, 0));
        Assert.Equal(5, model.Highlighted);
        Assert.True(model.Stick(1, 0));
        Assert.Equal(6, model.Highlighted);
        Assert.True(model.Stick(-1, 0));
        Assert.Equal(1, model.Highlighted);
        Assert.True(model.Stick(0, 1));
        Assert.Equal(7, model.Highlighted);
        Assert.True(model.Stick(0, -1));
        Assert.Equal(12, model.Highlighted);
        Assert.Equal(new[] { "ui.focus.1", "ui.focus.2", "ui.focus.3", "ui.focus.3", "ui.focus.3", "ui.focus.3" }, sounds);
    }

    [Fact]
    public void Stick_falls_back_to_an_inner_ring_when_the_outer_slots_are_hidden_in_quick_mode()
    {
        var (model, _) = Open(CrossMode.Quick, 4);

        Assert.True(model.Stick(1, 0));
        Assert.Equal(4, model.Highlighted);
    }

    [Fact]
    public void Quick_mode_hides_outer_empty_slots_until_a_slot_further_out_is_filled()
    {
        var (middle, _) = Open(CrossMode.Quick, 5);
        Assert.True(middle.IsVisible(4));
        Assert.True(middle.IsVisible(5));
        Assert.False(middle.IsVisible(6));
        Assert.False(middle.Select(6));
        Assert.True(middle.Select(5));
        middle.Move(MenuInputAction.Right);
        Assert.Equal(5, middle.Highlighted);

        var (outer, _) = Open(CrossMode.Quick, 6);
        Assert.True(outer.IsVisible(5));
        Assert.True(outer.IsVisible(6));

        var (assign, _) = Open(CrossMode.Assign);
        Assert.All(Enumerable.Range(1, 12), s => Assert.True(assign.IsVisible(s)));
        Assert.False(assign.IsVisible(0));
        Assert.False(assign.IsVisible(13));
        Assert.False(assign.Select(13));
    }

    [Fact]
    public void The_wheel_cycles_filled_slots_in_order_wraps_both_ways_and_never_activates()
    {
        var (model, _) = Open(CrossMode.Assign, 2, 5, 9);
        var used = 0;
        var assigned = 0;
        model.Used += (_, _) => used++;
        model.Assigned += _ => assigned++;

        Assert.False(model.Wheel(0));
        Assert.True(model.Wheel(1));
        Assert.Equal(2, model.Highlighted);
        model.Wheel(1);
        Assert.Equal(5, model.Highlighted);
        model.Wheel(1);
        Assert.Equal(9, model.Highlighted);
        model.Wheel(1);
        Assert.Equal(2, model.Highlighted);
        model.Wheel(-1);
        Assert.Equal(9, model.Highlighted);
        model.Wheel(-1);
        Assert.Equal(5, model.Highlighted);
        Assert.Equal(0, used);
        Assert.Equal(0, assigned);
        Assert.False(model.IsClosed);

        var (empty, _) = Open(CrossMode.Assign);
        Assert.False(empty.Wheel(1));
        var (backwards, _) = Open(CrossMode.Assign, 2, 5);
        backwards.Wheel(-1);
        Assert.Equal(5, backwards.Highlighted);
    }

    [Fact]
    public void Activating_in_quick_mode_uses_the_item_plays_accept_and_closes_once()
    {
        var (model, sounds) = Open(CrossMode.Quick, 4);
        var used = new List<(int Slot, string Name)>();
        var closes = 0;
        model.Used += (slot, entry) => used.Add((slot, entry.Name));
        model.Closed += () => closes++;
        model.Select(4);

        Assert.True(model.Handle(MenuInputAction.Accept));
        model.Handle(MenuInputAction.Accept);
        model.Cancel();

        Assert.Equal(new[] { (4, "Item4") }, used);
        Assert.Equal(1, closes);
        Assert.True(model.IsClosed);
        Assert.Contains("ui.accept", sounds);
        Assert.False(model.Handle(MenuInputAction.Up));
        Assert.False(model.Select(4));
    }

    [Fact]
    public void Activating_an_empty_unavailable_or_unhighlighted_slot_in_quick_mode_does_not_use_or_close()
    {
        var slots = Slots(4);
        slots[3] = new FavoriteEntry("Broken", Available: false);
        var model = FavouritesCrossModel.TryOpen(CrossMode.Quick, slots, false, false)!;
        var sounds = new List<string>();
        var used = 0;
        model.SoundRequested += sounds.Add;
        model.Used += (_, _) => used++;

        model.Activate();
        Assert.Empty(sounds);

        model.Select(4);
        sounds.Clear();
        model.Activate();
        Assert.Equal(new[] { "ui.error" }, sounds);
        model.Select(3);
        sounds.Clear();
        model.Activate();

        Assert.Equal(new[] { "ui.error" }, sounds);
        Assert.Equal(0, used);
        Assert.False(model.IsClosed);
    }

    [Fact]
    public void Back_closes_the_cross_and_other_buttons_are_not_handled()
    {
        var (model, _) = Open(CrossMode.Assign);

        Assert.False(model.Handle(MenuInputAction.Sort));
        Assert.True(model.Handle(MenuInputAction.Back));
        Assert.True(model.IsClosed);
    }

    [Fact]
    public void Activating_in_assign_mode_reports_the_slot_once_and_closes_after_the_hold_ignoring_further_activations()
    {
        var (model, sounds) = Open(CrossMode.Assign);
        var assigned = new List<int>();
        var closes = 0;
        model.Assigned += assigned.Add;
        model.Closed += () => closes++;
        model.Select(5);
        sounds.Clear();

        model.Activate();
        Assert.Equal(new[] { 5 }, assigned);
        Assert.Equal(new[] { "ui.accept" }, sounds);
        Assert.False(model.IsClosed);
        model.Tick(0.3);
        Assert.False(model.IsClosed);
        model.Activate();
        Assert.Equal(new[] { "ui.accept" }, sounds);
        model.Tick(0.2);
        Assert.True(model.IsClosed);
        Assert.Equal(new[] { 5 }, assigned);
        Assert.Equal(1, closes);
        model.Tick(1);
        Assert.Equal(1, closes);
    }

    [Fact]
    public void A_failed_assignment_closes_with_the_inventory_changed_message()
    {
        var (model, _) = Open(CrossMode.Assign);
        var closes = 0;
        model.Closed += () => closes++;
        model.Select(2);
        model.Activate();

        model.FailAssign();
        model.Cancel();

        Assert.Equal("inventory changed, select the item again", model.Message);
        Assert.True(model.IsClosed);
        Assert.Equal(1, closes);
    }

    [Fact]
    public void Replacing_the_slots_rejects_a_wrong_length_and_moves_a_vanished_highlight_to_the_nearest_item()
    {
        var (model, _) = Open(CrossMode.Quick, 3, 4, 9);
        model.Select(4);

        Assert.False(model.SetSlots(null));
        Assert.False(model.SetSlots(Slots(3).Take(5).ToArray()));
        Assert.Equal(4, model.Highlighted);
        Assert.True(model.SetSlots(Slots(3, 9)));
        Assert.Equal(3, model.Highlighted);
        Assert.Equal("Item3", model.NameLine);

        var unavailable = Slots(3, 9);
        unavailable[2] = new FavoriteEntry("Item3", Available: false);
        model.SetSlots(unavailable);
        Assert.Equal(9, model.Highlighted);
    }

    [Fact]
    public void Replacing_the_slots_with_nothing_filled_closes_a_quick_cross_but_keeps_an_assign_cross_open()
    {
        var (quick, _) = Open(CrossMode.Quick, 3);
        var closes = 0;
        quick.Closed += () => closes++;
        quick.Select(3);

        Assert.True(quick.SetSlots(Slots()));
        Assert.True(quick.IsClosed);
        Assert.Equal(1, closes);
        Assert.False(quick.SetSlots(Slots(3)));

        var (assign, _) = Open(CrossMode.Assign, 3);
        assign.Select(3);
        Assert.True(assign.SetSlots(Slots()));
        Assert.False(assign.IsClosed);
        Assert.Equal(3, assign.Highlighted);
    }

    [Fact]
    public void The_name_and_ammo_lines_describe_the_highlighted_entry()
    {
        var slots = Slots();
        slots[3] = new FavoriteEntry("10mm Pistol", 3, "10mm", 42, Equipped: true);
        slots[4] = new FavoriteEntry("Stimpak", 5);
        var model = FavouritesCrossModel.TryOpen(CrossMode.Assign, slots, false, false)!;

        Assert.Equal(string.Empty, model.NameLine);
        Assert.Equal(string.Empty, model.AmmoLine);
        model.Select(4);
        Assert.Equal("10mm Pistol (3)  Equipped", model.NameLine);
        Assert.Equal("10mm (42)", model.AmmoLine);
        Assert.Equal("10mm Pistol", model.HighlightedEntry!.Name);
        model.Select(5);
        Assert.Equal("Stimpak (5)", model.NameLine);
        Assert.Equal(string.Empty, model.AmmoLine);
        model.Select(1);
        Assert.Null(model.HighlightedEntry);
        Assert.Equal(string.Empty, model.NameLine);
    }

    [Fact]
    public void Selecting_the_same_slot_again_does_not_repeat_the_cue_or_the_change_event()
    {
        var (model, sounds) = Open(CrossMode.Assign);
        var changes = 0;
        model.Changed += () => changes++;

        model.Select(5);
        model.Select(5);

        Assert.Equal(new[] { "ui.focus.2" }, sounds);
        Assert.Equal(1, changes);
    }
}

public class CharacterLevelUpSessionTests
{
    static readonly string[] Names = { "Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck" };

    sealed class FakeService : IProgressionService
    {
        public ProgressionSnapshot Snapshot { get; set; } = null!;

        public List<(string Id, int Rank)> Calls { get; } = new();

        public Func<string, int, ChooseResult>? Refuse { get; set; }

        public event Action? Changed;

        public void Publish(ProgressionSnapshot snapshot)
        {
            Snapshot = snapshot;
            Changed?.Invoke();
        }

        public ChooseResult TryChoose(string entryId, int rank)
        {
            Calls.Add((entryId, rank));
            if (Refuse is { } refuse) return refuse(entryId, rank);
            var chart = Snapshot.Chart;
            var attributes = chart.Attributes.ToArray();
            var entries = chart.Entries.Select(e =>
            {
                if (e.Id == entryId)
                {
                    if (e.Kind == PerkChartKind.Attribute) attributes[e.Column!.Value] = rank;
                    return e with { CurrentRank = rank, Available = e.Kind == PerkChartKind.Attribute ? rank < 10 : rank < e.MaxRank };
                }
                return entryId == "iron" && e.Id == "alpha" ? e with { Available = true } : e;
            }).ToList();
            Publish(Snapshot with { Chart = new PerkChartSnapshot(chart.Revision + 1, chart.Level, chart.PerkPoints - 1, attributes, entries) });
            return ChooseResult.Ok;
        }
    }

    static PerkChartEntry Attr(int column) =>
        new($"a{column}", Names[column], PerkChartKind.Attribute, column, 5, 10,
            Enumerable.Range(1, 10).Select(i => new PerkRankInfo($"{Names[column]} {i}")).ToArray(), true);

    static PerkChartEntry Perk(string id, string name, int column, int max, bool available) =>
        new(id, name, PerkChartKind.Perk, column, 0, max,
            Enumerable.Range(1, max).Select(i => new PerkRankInfo($"{name} rank {i}")).ToArray(), available);

    static ProgressionSnapshot Snap(int revision = 1, int level = 7, int points = 2, double xp = 100, double needed = 200, int? cap = null)
    {
        var entries = Enumerable.Range(0, 7).Select(Attr).ToList();
        entries.Add(Perk("iron", "Iron Fist", 0, 2, true));
        entries.Add(Perk("alpha", "Alpha", 0, 1, false));
        var chart = new PerkChartSnapshot(revision, level, points, new[] { 5, 5, 5, 5, 5, 5, 5 }, entries);
        return new ProgressionSnapshot(chart, xp, needed, cap);
    }

    static (LevelUpSession Session, FakeService Service, List<string> Sounds) Open(ProgressionSnapshot? snapshot = null)
    {
        var service = new FakeService { Snapshot = snapshot ?? Snap() };
        var session = LevelUpSession.TryOpen(service, false, false)!;
        var sounds = new List<string>();
        session.SoundRequested += sounds.Add;
        return (session, service, sounds);
    }

    static void Choose(LevelUpSession session, string id)
    {
        session.Chart.Select(id);
        session.Handle(MenuInputAction.Accept);
        session.Handle(MenuInputAction.Accept);
    }

    [Fact]
    public void Open_is_rejected_for_another_modal_pause_a_missing_service_or_an_invalid_snapshot()
    {
        var service = new FakeService { Snapshot = Snap() };

        Assert.Null(LevelUpSession.TryOpen(null, false, false));
        Assert.Null(LevelUpSession.TryOpen(service, true, false));
        Assert.Null(LevelUpSession.TryOpen(service, false, true));
        Assert.Null(LevelUpSession.TryOpen(new FakeService { Snapshot = Snap(points: 256) }, false, false));
        Assert.Null(LevelUpSession.TryOpen(new FakeService { Snapshot = Snap(level: -1) }, false, false));
        var shortAttributes = Snap() with { Chart = Snap().Chart with { Attributes = new[] { 1, 2, 3 } } };
        Assert.Null(LevelUpSession.TryOpen(new FakeService { Snapshot = shortAttributes }, false, false));
        Assert.Equal(PerkChartMode.Spend, LevelUpSession.TryOpen(service, false, false)?.Chart.Mode);
    }

    [Fact]
    public void Opening_with_points_uses_spend_mode_and_the_fanfare_and_with_none_uses_browse_mode()
    {
        var (spend, _, _) = Open();
        var (browse, _, _) = Open(Snap(points: 0));

        Assert.Equal(PerkChartMode.Spend, spend.Chart.Mode);
        Assert.Equal(new[] { "menu.open", "levelup.fanfare" }, spend.OpenSounds);
        Assert.Equal("Perk points: 2", spend.PointsLine);
        Assert.Equal("Level 7", spend.LevelLine);
        Assert.Equal(PerkChartMode.Browse, browse.Chart.Mode);
        Assert.Equal(new[] { "menu.open" }, browse.OpenSounds);
        Assert.DoesNotContain(browse.Hints, h => h.Label == "Choose");
        Assert.Contains(spend.Hints, h => h.Label == "Choose");
        Assert.Equal(new[] { "Strength 5", "Perception 5", "Endurance 5", "Charisma 5", "Intelligence 5", "Agility 5", "Luck 5" }, spend.SpecialStrip);
    }

    [Fact]
    public void Xp_text_and_bar_use_whole_numbers_clamp_and_handle_max_level_and_the_level_cap()
    {
        var (zero, _, _) = Open(Snap(xp: 0));
        Assert.Equal("0 / 200 XP (0%)", zero.XpText);
        Assert.Equal(0.0, zero.XpFraction);

        var (half, _, _) = Open(Snap(xp: 100.9));
        Assert.Equal("100 / 200 XP (50%)", half.XpText);
        Assert.Equal(100.9 / 200, half.XpFraction, 6);

        var (over, _, _) = Open(Snap(xp: 500));
        Assert.Equal(1.0, over.XpFraction);

        var (flat, _, _) = Open(Snap(needed: 0));
        Assert.Equal("Max level", flat.XpText);
        Assert.Equal(1.0, flat.XpFraction);
        Assert.True(flat.ShowXpBar);

        var (capped, _, _) = Open(Snap(level: 7, cap: 7));
        Assert.Equal("Max level", capped.XpText);
        Assert.False(capped.ShowXpBar);
    }

    [Fact]
    public void Choosing_a_perk_calls_the_service_once_spends_one_point_and_lists_it_with_new_unlocks()
    {
        var (session, service, sounds) = Open();

        Choose(session, "iron");

        Assert.Equal(new[] { ("iron", 1) }, service.Calls);
        Assert.Equal("Perk points: 1", session.PointsLine);
        Assert.Equal(new[] { "Iron Fist rank 1" }, session.Summary);
        Assert.True(session.Chart.IsNew("alpha"));
        Assert.False(session.Chart.IsNew("iron"));
        Assert.Contains("perk.first", sounds);
        Assert.False(session.Chart.IsAwaitingModel);
        Assert.Equal(PerkChartMode.Spend, session.Chart.Mode);
        Assert.False(session.AllSpent);
    }

    [Fact]
    public void Choosing_an_attribute_lists_the_before_and_after_value_and_requests_the_special_cue()
    {
        var (session, service, sounds) = Open();

        Choose(session, "a0");

        Assert.Equal(new[] { ("a0", 6) }, service.Calls);
        Assert.Equal(new[] { "Strength 5 -> 6" }, session.Summary);
        Assert.Contains("special.up", sounds);
        Assert.Equal("Strength 6", session.SpecialStrip[0]);
    }

    [Fact]
    public void The_last_point_keeps_the_menu_open_in_browse_mode_with_the_all_spent_line()
    {
        var (session, _, _) = Open(Snap(points: 1));

        Choose(session, "iron");

        Assert.False(session.IsClosed);
        Assert.True(session.AllSpent);
        Assert.Equal("All perk points spent.", session.StatusLine);
        Assert.Equal(PerkChartMode.Browse, session.Chart.Mode);
        Assert.Equal("Perk points: 0", session.PointsLine);
    }

    [Theory]
    [InlineData(ChooseResult.NoPoints, "No perk points left")]
    [InlineData(ChooseResult.Locked, "Requirements not met")]
    [InlineData(ChooseResult.AlreadyMax, "Already at maximum")]
    [InlineData(ChooseResult.Unknown, "That choice is no longer available")]
    public void A_refused_choice_shows_its_reason_for_two_seconds_and_leaves_points_and_chart_usable(ChooseResult result, string line)
    {
        var (session, service, _) = Open();
        service.Refuse = (_, _) => result;

        Choose(session, "iron");

        Assert.Equal(line, session.Message);
        Assert.Equal(line, session.StatusLine);
        Assert.Equal("Perk points: 2", session.PointsLine);
        Assert.Empty(session.Summary);
        Assert.False(session.Chart.IsAwaitingModel);
        session.Tick(1.9);
        Assert.Equal(line, session.Message);
        session.Tick(0.2);
        Assert.Equal(string.Empty, session.Message);

        session.Handle(MenuInputAction.Accept);
        Assert.True(session.Chart.IsConfirming);
    }

    [Fact]
    public void An_outside_change_refreshes_the_header_and_keeps_a_still_valid_confirmation_and_selection()
    {
        var (session, service, _) = Open();
        session.Chart.Select("iron");
        session.Handle(MenuInputAction.Accept);

        service.Publish(Snap(revision: 2, points: 3));

        Assert.True(session.Chart.IsConfirming);
        Assert.Equal("iron", session.Chart.SelectedId);
        Assert.Equal("Perk points: 3", session.PointsLine);
    }

    [Fact]
    public void An_outside_change_that_removes_availability_cancels_the_confirmation_with_a_message()
    {
        var (session, service, _) = Open();
        session.Chart.Select("iron");
        session.Handle(MenuInputAction.Accept);
        var locked = Snap(revision: 2);
        var entries = locked.Chart.Entries.Select(e => e.Id == "iron" ? e with { Available = false } : e).ToList();

        service.Publish(locked with { Chart = locked.Chart with { Entries = entries } });

        Assert.False(session.Chart.IsConfirming);
        Assert.Equal("That choice is no longer available", session.Chart.ErrorLine);
        Assert.Equal("iron", session.Chart.SelectedId);
    }

    [Fact]
    public void Gaining_a_level_or_points_while_open_updates_live_and_adds_a_header_line()
    {
        var (session, service, _) = Open();

        service.Publish(Snap(revision: 2, level: 8, points: 3));

        Assert.False(session.IsClosed);
        Assert.Equal("Level 8", session.LevelLine);
        Assert.Equal("Perk points: 3", session.PointsLine);
        Assert.Equal(new[] { "Level 8 reached" }, session.BannerLines);
        service.Publish(Snap(revision: 3, level: 8, points: 4));
        Assert.Single(session.BannerLines);
    }

    [Fact]
    public void Close_reports_remaining_points_and_choices_once_and_later_closes_and_changes_are_silent()
    {
        var (session, service, sounds) = Open();
        Choose(session, "iron");
        var closed = new List<(int Points, int Choices)>();
        session.Closed += (points, choices) => closed.Add((points, choices.Count));

        session.Chart.Handle(MenuInputAction.Back);
        session.Close();
        session.Discard();
        service.Publish(Snap(revision: 9, points: 9));

        Assert.Equal(new[] { (1, 1) }, closed);
        Assert.True(session.IsClosed);
        Assert.Contains("menu.close", sounds);
        Assert.Empty(session.Summary);
        Assert.False(session.Handle(MenuInputAction.Up));
        Assert.Equal("Perk points: 1", session.PointsLine);
    }

    [Fact]
    public void Back_while_confirming_only_cancels_the_confirmation_and_discard_closes_silently()
    {
        var (session, _, _) = Open();
        var closes = 0;
        session.Closed += (_, _) => closes++;
        session.Chart.Select("iron");
        session.Handle(MenuInputAction.Accept);

        session.Handle(MenuInputAction.Back);
        Assert.False(session.IsClosed);
        Assert.False(session.Chart.IsConfirming);

        session.Discard();
        Assert.True(session.IsClosed);
        Assert.Equal(0, closes);
    }

    [Fact]
    public void The_watcher_opens_after_the_delay_retries_while_busy_and_respects_the_setting()
    {
        var safe = true;
        var watcher = new LevelUpWatcher(() => safe);
        var opens = 0;
        watcher.OpenRequested += () => opens++;

        watcher.LevelGained(2);
        watcher.Tick(1.4);
        Assert.Equal(0, opens);
        watcher.Tick(0.2);
        Assert.Equal(1, opens);
        Assert.False(watcher.IsPending);

        safe = false;
        watcher.LevelGained(2);
        watcher.Tick(1.6);
        Assert.Equal(1, opens);
        Assert.True(watcher.IsPending);
        safe = true;
        watcher.Tick(0.9);
        Assert.Equal(1, opens);
        watcher.Tick(0.2);
        Assert.Equal(2, opens);

        watcher.AutoOpen = false;
        watcher.LevelGained(2);
        watcher.Tick(5);
        Assert.Equal(2, opens);
        Assert.Equal("Level 8 reached. Perk points: 3", LevelUpWatcher.GainedNotice(8, 3));
    }

    [Fact]
    public void The_reminder_fires_every_five_minutes_only_while_points_exist_and_the_menu_is_closed()
    {
        var watcher = new LevelUpWatcher(() => true) { AutoOpen = false, PerkPoints = 2 };
        var reminders = new List<int>();
        watcher.ReminderDue += reminders.Add;

        watcher.Tick(299);
        Assert.Empty(reminders);
        watcher.Tick(2);
        Assert.Equal(new[] { 2 }, reminders);
        watcher.Tick(300);
        Assert.Equal(2, reminders.Count);

        watcher.MenuOpen = true;
        watcher.Tick(600);
        Assert.Equal(2, reminders.Count);
        watcher.MenuOpen = false;
        watcher.PerkPoints = 0;
        watcher.Tick(600);
        Assert.Equal(2, reminders.Count);
        Assert.Equal("Perk points available. Open the level-up menu.", LevelUpWatcher.ReminderText);
    }

    [Fact]
    public void The_special_strip_survives_a_snapshot_with_fewer_than_seven_attributes()
    {
        var (session, service, _) = Open();
        service.Snapshot = Snap() with { Chart = Snap().Chart with { Attributes = new[] { 1, 2, 3 } } };

        var strip = session.SpecialStrip;

        Assert.Equal(7, strip.Count);
        Assert.Equal("Strength 1", strip[0]);
        Assert.Equal("Luck --", strip[6]);
    }

    [Fact]
    public void An_accepted_choice_for_an_entry_missing_from_the_old_snapshot_is_not_a_failure()
    {
        var (session, service, _) = Open();
        service.Snapshot = Snap() with { Chart = Snap().Chart with { Entries = new List<PerkChartEntry>() } };
        service.Refuse = (_, _) =>
        {
            service.Publish(Snap(revision: 2, points: 1));
            return ChooseResult.Ok;
        };

        Choose(session, "iron");

        Assert.Equal(string.Empty, session.Message);
        Assert.Empty(session.Summary);
        Assert.False(session.Chart.IsAwaitingModel);
        Assert.Equal("Perk points: 1", session.PointsLine);
    }

    [Fact]
    public void The_level_and_points_lines_follow_the_snapshot_the_chart_shows()
    {
        var (session, service, _) = Open();
        service.Snapshot = Snap(revision: 1, level: 9, points: 9);

        Assert.Equal("Level 7", session.LevelLine);
        Assert.Equal("Perk points: 2", session.PointsLine);
    }
}

public class CharacterLevelUpTests
{
    sealed class TestChecker : IPerkRequirementChecker
    {
        public bool Flag;

        public bool IsMet(string requirement, IReadOnlyDictionary<string, int> perkRanks) =>
            requirement == "flag"
                ? Flag
                : requirement.StartsWith("own:", StringComparison.Ordinal)
                  && perkRanks.TryGetValue(requirement.Substring(4), out var rank)
                  && rank > 0;
    }

    static readonly PerkDef[] Perks =
    {
        new("p1", "Alpha", "A", new[] { new PerkRank("alpha one"), new PerkRank("alpha two") }),
        new("p2", "Bravo", "A", new[] { new PerkRank("bravo one", new[] { "own:p1" }) }),
        new("p3", "Charlie", "B", new[] { new PerkRank("charlie one", new[] { "flag" }) }),
        new("p4", "Delta", "B", new[] { new PerkRank("delta one") }),
    };

    static readonly IReadOnlyDictionary<string, int> NoneOwned = new Dictionary<string, int>();

    static LevelUpModel Make(int picks = 3, IReadOnlyDictionary<string, int>? owned = null, TestChecker? checker = null,
                             bool requireAll = false, PerkDef[]? perks = null) =>
        new(perks ?? Perks, owned ?? NoneOwned, picks, checker ?? new TestChecker(), requireAll);

    static string[] Visible(LevelUpModel model) => model.Perks.Visible.Select(e => e.Def.Id).ToArray();

    [Fact]
    public void Only_perks_whose_requirements_are_met_are_listed_by_default()
    {
        var model = Make();

        Assert.Equal(new[] { "p1", "p4" }, Visible(model));
    }

    [Fact]
    public void Showing_unavailable_perks_lists_locked_ones_with_their_unmet_requirements()
    {
        var model = Make();
        model.ShowUnavailable = true;

        Assert.Equal(new[] { "p1", "p2", "p3", "p4" }, Visible(model));
        Assert.Equal(PerkStatus.Locked, model.Entry("p2")!.Status);
        Assert.Equal(new[] { "own:p1" }, model.Entry("p2")!.UnmetRequirements.ToArray());
        Assert.Equal(new[] { "flag" }, model.Entry("p3")!.UnmetRequirements.ToArray());
        Assert.Equal(PerkStatus.Available, model.Entry("p1")!.Status);
    }

    [Fact]
    public void A_pending_pick_can_satisfy_the_requirement_of_a_later_pick()
    {
        var model = Make(picks: 2);
        Assert.Equal(PickResult.RequirementsNotMet, model.Pick("p2"));

        Assert.Equal(PickResult.Picked, model.Pick("p1"));
        Assert.Equal(PerkStatus.Available, model.Entry("p2")!.Status);
        Assert.Equal(new[] { "p2", "p4" }, Visible(model));

        Assert.Equal(PickResult.Picked, model.Pick("p2"));
        Assert.Equal(0, model.RemainingPicks);
        Assert.Equal(PickResult.NoPicksLeft, model.Pick("p4"));
    }

    [Fact]
    public void A_perk_cannot_be_picked_twice_in_one_level_up_even_with_ranks_left()
    {
        var model = Make();

        Assert.Equal(PickResult.Picked, model.Pick("p1"));
        Assert.Equal(PickResult.AlreadyPicked, model.Pick("p1"));

        var pick = Assert.Single(model.Picks);
        Assert.Equal(new PerkPick("p1", 1), pick);
        Assert.Equal(2, model.RemainingPicks);
        Assert.Equal(PerkStatus.Picked, model.Entry("p1")!.Status);
    }

    [Fact]
    public void Owned_ranks_decide_the_next_rank_and_a_maxed_perk_cannot_be_picked()
    {
        var model = Make(owned: new Dictionary<string, int> { ["p1"] = 1 });
        var next = model.Entry("p1")!;
        Assert.Equal(1, next.CurrentRank);
        Assert.Equal(2, next.NextRank);

        Assert.Equal(PickResult.Picked, model.Pick("p1"));
        Assert.Equal(new PerkPick("p1", 2), Assert.Single(model.Picks));

        var maxed = Make(owned: new Dictionary<string, int> { ["p1"] = 2 });
        Assert.Equal(PerkStatus.Maxed, maxed.Entry("p1")!.Status);
        Assert.Equal(0, maxed.Entry("p1")!.NextRank);
        Assert.Equal(PickResult.Maxed, maxed.Pick("p1"));
        Assert.DoesNotContain("p1", Visible(maxed));
    }

    [Fact]
    public void Compare_gives_the_current_and_next_rank_text_from_data()
    {
        var owned = Make(owned: new Dictionary<string, int> { ["p1"] = 1 });
        var mid = owned.Compare("p1")!;
        Assert.Equal("Alpha", mid.PerkName);
        Assert.Equal(1, mid.CurrentRank);
        Assert.Equal(2, mid.NextRank);
        Assert.Equal("alpha one", mid.CurrentText);
        Assert.Equal("alpha two", mid.NextText);

        var fresh = Make().Compare("p1")!;
        Assert.Null(fresh.CurrentText);
        Assert.Equal("alpha one", fresh.NextText);

        var maxed = Make(owned: new Dictionary<string, int> { ["p1"] = 2 }).Compare("p1")!;
        Assert.Equal("alpha two", maxed.CurrentText);
        Assert.Null(maxed.NextText);

        Assert.Null(Make().Compare("nope"));
    }

    [Fact]
    public void Requirement_state_is_re_read_on_refresh_and_gates_the_pick()
    {
        var checker = new TestChecker();
        var model = Make(checker: checker);
        Assert.Equal(PickResult.RequirementsNotMet, model.Pick("p3"));

        checker.Flag = true;
        Assert.Equal(PickResult.RequirementsNotMet, model.Pick("p3"));
        model.Refresh();
        Assert.Equal(PickResult.Picked, model.Pick("p3"));
    }

    [Fact]
    public void Pick_results_are_reported_in_a_fixed_priority_order()
    {
        var model = Make(picks: 0);

        Assert.Equal(PickResult.UnknownPerk, model.Pick("zz"));
        Assert.Equal(PickResult.NoPicksLeft, model.Pick("p1"));
        Assert.Equal(PickResult.NoPicksLeft, model.Pick("p3"));
    }

    [Fact]
    public void Unpicking_a_perk_also_drops_picks_that_depended_on_it()
    {
        var model = Make();
        model.Pick("p1");
        model.Pick("p2");
        Assert.Equal(1, model.RemainingPicks);

        Assert.True(model.Unpick("p1"));
        Assert.Empty(model.Picks);
        Assert.Equal(3, model.RemainingPicks);
        Assert.Equal(PerkStatus.Locked, model.Entry("p2")!.Status);
        Assert.False(model.Unpick("p1"));
    }

    [Fact]
    public void Unpicking_an_independent_perk_keeps_the_others()
    {
        var model = Make();
        model.Pick("p1");
        model.Pick("p4");

        Assert.True(model.Unpick("p4"));
        Assert.Equal(new PerkPick("p1", 1), Assert.Single(model.Picks));
        Assert.Equal(PerkStatus.Available, model.Entry("p4")!.Status);
    }

    [Fact]
    public void Confirm_waits_for_all_picks_when_required_then_locks_the_model()
    {
        var model = Make(picks: 2, requireAll: true);
        model.Pick("p1");
        Assert.Equal(LevelUpConfirm.PicksRemaining, model.Confirm());
        Assert.False(model.IsConfirmed);

        model.Pick("p4");
        Assert.Equal(LevelUpConfirm.Confirmed, model.Confirm());
        Assert.Equal(new[] { new PerkPick("p1", 1), new PerkPick("p4", 1) }, model.ConfirmedPicks);

        Assert.Equal(PickResult.Finished, model.Pick("p3"));
        Assert.False(model.Unpick("p1"));
        Assert.False(model.Cancel());
        Assert.Equal(LevelUpConfirm.AlreadyFinished, model.Confirm());
    }

    [Fact]
    public void Confirm_with_no_picks_is_allowed_when_picks_are_optional()
    {
        var model = Make();

        Assert.Equal(LevelUpConfirm.Confirmed, model.Confirm());
        Assert.Empty(model.ConfirmedPicks);
    }

    [Fact]
    public void Cancel_discards_the_picks_and_locks_the_model()
    {
        var model = Make();
        model.Pick("p1");

        Assert.True(model.Cancel());
        Assert.True(model.IsCancelled);
        Assert.Empty(model.Picks);
        Assert.Empty(model.ConfirmedPicks);
        Assert.Equal(PickResult.Finished, model.Pick("p4"));
        Assert.Equal(LevelUpConfirm.AlreadyFinished, model.Confirm());
        Assert.False(model.IsConfirmed);
    }

    [Fact]
    public void Search_and_category_filters_apply_on_top_of_the_availability_filter()
    {
        var model = Make();
        model.ShowUnavailable = true;

        model.Perks.SetSearch("del");
        Assert.Equal(new[] { "p4" }, Visible(model));

        model.Perks.SetSearch(null);
        model.Perks.SetCategory("A");
        Assert.Equal(new[] { "p1", "p2" }, Visible(model));
        Assert.Equal(new[] { "A", "B" }, model.Categories.ToArray());

        model.ShowUnavailable = false;
        Assert.Equal(new[] { "p1" }, Visible(model));
    }

    [Fact]
    public void Changed_fires_for_each_accepted_pick_and_not_for_refused_ones()
    {
        var model = Make();
        var count = 0;
        model.Changed += () => count++;

        model.Pick("p2");
        Assert.Equal(0, count);
        model.Pick("p1");
        model.Pick("p1");
        Assert.Equal(1, count);
    }

    [Fact]
    public void Construction_rejects_duplicate_ids_and_perks_without_ranks()
    {
        var dup = new[] { Perks[0], Perks[0] };
        Assert.Throws<ArgumentException>(() => Make(perks: dup));
        var rankless = new[] { new PerkDef("x", "X", "A", Array.Empty<PerkRank>()) };
        Assert.Throws<ArgumentException>(() => Make(perks: rankless));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(picks: -1));
    }

    [Fact]
    public void Generic_data_works_with_its_own_requirement_checker()
    {
        var data = new GenericCharacterData();
        var model = new LevelUpModel(data.Perks, NoneOwned, 2, data.PerkRequirements);

        Assert.Equal(PickResult.RequirementsNotMet, model.Pick("p2"));
        Assert.Equal(PickResult.Picked, model.Pick("p1"));
        Assert.Equal(PickResult.Picked, model.Pick("p2"));
    }
}

public class CharacterMenuControllerTests
{
    sealed class Probe : CharacterMenuController
    {
        public readonly List<string> Log = new();
        public readonly List<(int Row, double Fraction, bool Coalesce)> Fractions = new();
        public int Rows;
        public bool StepResult = true;
        public bool ActivateResult = true;
        public bool? HoldResult;
        public bool? ExtraResult;
        public string[] TabNames = Array.Empty<string>();
        public int CurrentTab;

        public Probe(int rows)
        {
            Rows = rows;
            Changed += () => Log.Add("changed");
            Finished += confirmed => Log.Add($"finished {confirmed}");
        }

        public override string Title => "Title";

        public override string Header => "Header";

        public override IReadOnlyList<MenuHint> Hints => Array.Empty<MenuHint>();

        public override int RowCount => Rows;

        public override IReadOnlyList<string> Tabs => TabNames;

        public override int TabIndex => CurrentTab;

        public override ValueRowKind Kind(int row) => ValueRowKind.Stepper;

        public override string Label(int row) => $"Row {row}";

        public override string ValueText(int row) => string.Empty;

        public override double Fraction(int row) => 0;

        public override bool Enabled(int row) => true;

        public override bool CanStep(int row, int direction) => true;

        public override bool SelectTab(int index)
        {
            Log.Add($"tab {index}");
            CurrentTab = index;
            return true;
        }

        public void SetMessage(string text) => Message = text;

        public void FinishNow(bool confirmed) => Finish(confirmed);

        public int ChangedCount => Log.Count(entry => entry == "changed");

        protected override bool UndoCore()
        {
            Log.Add("undo");
            return false;
        }

        protected override bool RedoCore()
        {
            Log.Add("redo");
            return false;
        }

        protected override bool StepCore(int row, int direction)
        {
            Log.Add($"step {row} {direction}");
            return StepResult;
        }

        protected override bool SetFractionCore(int row, double fraction, bool coalesce)
        {
            Log.Add($"fraction {row}");
            Fractions.Add((row, fraction, coalesce));
            return true;
        }

        protected override bool ActivateCore(int row)
        {
            Log.Add($"activate {row}");
            return ActivateResult;
        }

        protected override bool HoldCore(int row, bool down)
        {
            if (HoldResult is null) return base.HoldCore(row, down);
            Log.Add($"hold {row} {down}");
            return HoldResult.Value;
        }

        protected override bool HandleExtra(MenuInputAction action)
        {
            Log.Add($"extra {action}");
            return ExtraResult ?? base.HandleExtra(action);
        }

        protected override void OnCancel() => Log.Add("cancel");
    }

    [Fact]
    public void Select_moves_the_selection_and_raises_only_on_a_real_change()
    {
        var p = new Probe(3);

        Assert.True(p.Select(2));
        Assert.Equal(2, p.SelectedIndex);
        Assert.Equal(new[] { "changed" }, p.Log);

        Assert.True(p.Select(2));
        Assert.Equal(new[] { "changed" }, p.Log);

        Assert.False(p.Select(3));
        Assert.False(p.Select(-1));
        Assert.Equal(2, p.SelectedIndex);
        Assert.Equal(new[] { "changed" }, p.Log);
    }

    [Fact]
    public void Select_is_refused_once_finished()
    {
        var p = new Probe(3);
        p.FinishNow(true);
        p.Log.Clear();

        Assert.False(p.Select(1));
        Assert.Equal(0, p.SelectedIndex);
        Assert.Empty(p.Log);
    }

    [Fact]
    public void SelectedIndex_is_minus_one_with_no_rows_and_clamps_when_rows_shrink()
    {
        var p = new Probe(0);
        Assert.Equal(-1, p.SelectedIndex);

        p.Rows = 5;
        Assert.Equal(0, p.SelectedIndex);
        p.Select(4);
        Assert.Equal(4, p.SelectedIndex);

        p.Rows = 3;
        Assert.Equal(2, p.SelectedIndex);

        p.Rows = 0;
        Assert.Equal(-1, p.SelectedIndex);
    }

    [Fact]
    public void Step_clears_the_message_runs_the_core_raises_and_returns_the_core_result()
    {
        var p = new Probe(3);
        p.SetMessage("old");

        Assert.True(p.Step(1, -1));
        Assert.Equal(string.Empty, p.Message);
        Assert.Equal(new[] { "step 1 -1", "changed" }, p.Log);

        p.Log.Clear();
        p.StepResult = false;
        Assert.False(p.Step(2, 1));
        Assert.Equal(new[] { "step 2 1", "changed" }, p.Log);
    }

    [Fact]
    public void Activate_clears_the_message_runs_the_core_raises_and_returns_the_core_result()
    {
        var p = new Probe(3);
        p.SetMessage("old");
        p.ActivateResult = false;

        Assert.False(p.Activate(0));
        Assert.Equal(string.Empty, p.Message);
        Assert.Equal(new[] { "activate 0", "changed" }, p.Log);

        p.Log.Clear();
        p.ActivateResult = true;
        Assert.True(p.Activate(2));
        Assert.Equal(new[] { "activate 2", "changed" }, p.Log);
    }

    [Fact]
    public void Hold_defaults_to_false_and_passes_the_state_to_an_overriding_core()
    {
        var p = new Probe(3);
        p.SetMessage("old");

        Assert.False(p.Hold(1, true));
        Assert.Equal(string.Empty, p.Message);
        Assert.Equal(new[] { "changed" }, p.Log);

        p.Log.Clear();
        p.HoldResult = true;
        Assert.True(p.Hold(2, false));
        Assert.Equal(new[] { "hold 2 False", "changed" }, p.Log);
    }

    [Theory]
    [InlineData(-0.5, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(0.25, 0.25)]
    [InlineData(1.0, 1.0)]
    [InlineData(1.5, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(double.NegativeInfinity, 0.0)]
    public void SetFraction_clamps_to_zero_through_one(double given, double expected)
    {
        var p = new Probe(3);

        Assert.True(p.SetFraction(1, given, true));

        Assert.Equal(new[] { (1, expected, true) }, p.Fractions);
        Assert.Equal(new[] { "fraction 1", "changed" }, p.Log);
    }

    [Fact]
    public void SetFraction_passes_coalesce_through_and_clears_the_message()
    {
        var p = new Probe(3);
        p.SetMessage("old");

        p.SetFraction(0, 0.5, false);

        Assert.Equal(new[] { (0, 0.5, false) }, p.Fractions);
        Assert.Equal(string.Empty, p.Message);
    }

    [Fact]
    public void Row_commands_ignore_out_of_range_rows_without_touching_message_or_events()
    {
        var p = new Probe(3);
        p.HoldResult = true;
        p.SetMessage("keep");

        foreach (var row in new[] { -1, 3, 99 })
        {
            Assert.False(p.Step(row, 1));
            Assert.False(p.SetFraction(row, 0.5, false));
            Assert.False(p.Activate(row));
            Assert.False(p.Hold(row, true));
        }

        Assert.Empty(p.Log);
        Assert.Empty(p.Fractions);
        Assert.Equal("keep", p.Message);
    }

    [Fact]
    public void Row_commands_ignore_valid_rows_once_finished()
    {
        var p = new Probe(3);
        p.HoldResult = true;
        p.SetMessage("keep");
        p.FinishNow(false);
        p.Log.Clear();

        Assert.False(p.Step(1, 1));
        Assert.False(p.SetFraction(1, 0.5, false));
        Assert.False(p.Activate(1));
        Assert.False(p.Hold(1, true));

        Assert.Empty(p.Log);
        Assert.Equal("keep", p.Message);
    }

    [Fact]
    public void Down_wraps_from_the_last_row_to_the_first_and_Up_wraps_back()
    {
        var p = new Probe(3);
        p.Select(2);
        p.Log.Clear();

        Assert.True(p.Handle(MenuInputAction.Down));
        Assert.Equal(0, p.SelectedIndex);

        Assert.True(p.Handle(MenuInputAction.Up));
        Assert.Equal(2, p.SelectedIndex);

        Assert.True(p.Handle(MenuInputAction.Up));
        Assert.Equal(1, p.SelectedIndex);
        Assert.Equal(3, p.ChangedCount);
    }

    [Fact]
    public void Up_and_Down_with_no_rows_are_handled_without_raising()
    {
        var p = new Probe(0);

        Assert.True(p.Handle(MenuInputAction.Up));
        Assert.True(p.Handle(MenuInputAction.Down));

        Assert.Equal(-1, p.SelectedIndex);
        Assert.Empty(p.Log);
    }

    [Fact]
    public void Up_and_Down_start_from_the_clamped_selection_after_the_rows_shrink()
    {
        var p = new Probe(5);
        p.Select(4);
        p.Rows = 3;

        p.Handle(MenuInputAction.Up);
        Assert.Equal(1, p.SelectedIndex);

        p.Select(2);
        p.Handle(MenuInputAction.Down);
        Assert.Equal(0, p.SelectedIndex);
    }

    [Fact]
    public void Left_and_Right_step_the_selected_row_by_minus_one_and_plus_one()
    {
        var p = new Probe(3);
        p.Select(1);
        p.Log.Clear();

        Assert.True(p.Handle(MenuInputAction.Left));
        Assert.True(p.Handle(MenuInputAction.Right));

        Assert.Equal(new[] { "step 1 -1", "changed", "step 1 1", "changed" }, p.Log);
    }

    [Fact]
    public void Left_Right_and_Accept_with_no_rows_are_handled_but_do_nothing()
    {
        var p = new Probe(0);

        Assert.True(p.Handle(MenuInputAction.Left));
        Assert.True(p.Handle(MenuInputAction.Right));
        Assert.True(p.Handle(MenuInputAction.Accept));

        Assert.Empty(p.Log);
    }

    [Fact]
    public void Accept_activates_the_selected_row()
    {
        var p = new Probe(3);
        p.Select(2);
        p.Log.Clear();

        Assert.True(p.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { "activate 2", "changed" }, p.Log);
        Assert.False(p.IsFinished);
    }

    [Fact]
    public void A_controller_starts_with_the_default_footer_no_side_lines_no_message_and_no_tabs()
    {
        var p = new Probe(3);

        Assert.Equal("PgUp or LT: undo    PgDn or RT: redo", p.Footer);
        Assert.Empty(p.SideLines);
        Assert.Empty(p.Tabs);
        Assert.Equal(string.Empty, p.Message);
        Assert.Equal(0, p.SelectedIndex);
        Assert.False(p.IsFinished);
    }

    [Fact]
    public void Back_cancels_runs_OnCancel_then_finishes_unconfirmed_then_raises()
    {
        var p = new Probe(3);

        Assert.True(p.Handle(MenuInputAction.Back));

        Assert.Equal(new[] { "cancel", "finished False", "changed" }, p.Log);
        Assert.True(p.IsFinished);
    }

    [Fact]
    public void PageUp_runs_undo_and_PageDown_runs_redo_each_clearing_the_message_and_raising()
    {
        var p = new Probe(3);
        p.SetMessage("old");

        Assert.True(p.Handle(MenuInputAction.PageUp));
        Assert.Equal(string.Empty, p.Message);
        Assert.Equal(new[] { "undo", "changed" }, p.Log);

        p.Log.Clear();
        p.SetMessage("old");
        Assert.True(p.Handle(MenuInputAction.PageDown));
        Assert.Equal(string.Empty, p.Message);
        Assert.Equal(new[] { "redo", "changed" }, p.Log);
    }

    [Fact]
    public void Finish_is_one_shot_and_keeps_the_first_outcome()
    {
        var p = new Probe(3);

        p.FinishNow(true);
        p.FinishNow(false);
        p.Cancel();

        Assert.True(p.IsFinished);
        Assert.Equal(new[] { "finished True", "changed" }, p.Log);
    }

    [Fact]
    public void Cancel_after_a_confirmed_finish_does_not_run_OnCancel()
    {
        var p = new Probe(3);
        p.FinishNow(true);
        p.Log.Clear();

        p.Cancel();

        Assert.Empty(p.Log);
    }

    [Fact]
    public void Finishing_unconfirmed_first_ignores_a_later_confirm()
    {
        var p = new Probe(3);

        p.Cancel();
        p.FinishNow(true);

        Assert.Equal(new[] { "cancel", "finished False", "changed" }, p.Log);
    }

    [Fact]
    public void Handle_returns_false_for_every_action_once_finished()
    {
        var p = new Probe(3);
        p.ExtraResult = true;
        p.FinishNow(false);
        p.Log.Clear();

        foreach (var action in Enum.GetValues<MenuInputAction>())
            Assert.False(p.Handle(action));

        Assert.Empty(p.Log);
    }

    [Fact]
    public void TabNext_and_TabPrev_wrap_around_the_tab_count()
    {
        var p = new Probe(3) { TabNames = new[] { "A", "B", "C" } };

        Assert.True(p.Handle(MenuInputAction.TabPrev));
        Assert.Equal(2, p.TabIndex);

        Assert.True(p.Handle(MenuInputAction.TabNext));
        Assert.Equal(0, p.TabIndex);

        Assert.True(p.Handle(MenuInputAction.TabNext));
        Assert.Equal(1, p.TabIndex);

        Assert.Equal(new[] { "tab 2", "changed", "tab 0", "changed", "tab 1", "changed" }, p.Log);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Tab_actions_are_unhandled_with_fewer_than_two_tabs_but_still_clear_the_message(int tabCount)
    {
        var p = new Probe(3) { TabNames = Enumerable.Repeat("T", tabCount).ToArray() };
        p.SetMessage("old");

        Assert.False(p.Handle(MenuInputAction.TabNext));
        Assert.False(p.Handle(MenuInputAction.TabPrev));

        Assert.Equal(string.Empty, p.Message);
        Assert.Empty(p.Log);
    }

    [Theory]
    [InlineData(MenuInputAction.Search)]
    [InlineData(MenuInputAction.Sort)]
    [InlineData(MenuInputAction.Compare)]
    [InlineData(MenuInputAction.Favourite)]
    public void Unmapped_actions_go_to_HandleExtra_which_is_false_by_default(MenuInputAction action)
    {
        var p = new Probe(3);

        Assert.False(p.Handle(action));
        Assert.Equal(new[] { $"extra {action}" }, p.Log);

        p.Log.Clear();
        p.ExtraResult = true;
        Assert.True(p.Handle(action));
        Assert.Equal(new[] { $"extra {action}" }, p.Log);
    }
}

public class CharacterNameTests
{
    static StatDef[] Stats() => new[]
    {
        new StatDef("a", "Alpha", 1, 5, 1, "Alpha does things."),
        new StatDef("b", "Beta", 1, 5),
    };

    [Fact]
    public void Seed_starts_from_the_current_values_or_leaves_the_minimums()
    {
        var model = new StatAllocationModel(Stats(), 2, true, null);
        Assert.False(model.Seed(id => id == "a" ? 5 : null));
        Assert.False(model.Seed(_ => 3));
        Assert.Equal(1, model.Value("a"));

        Assert.True(model.Seed(id => id == "a" ? 3 : 1));
        Assert.Equal(3, model.Value("a"));
        Assert.Equal(0, model.Remaining);
        Assert.False(model.CanUndo);
    }

    static StatAllocationController Make(string name, out StatAllocationModel model, out CharacterNameModel names, string introduction = "Intro text")
    {
        model = new StatAllocationModel(Stats(), 2, true, null);
        names = new CharacterNameModel(name);
        return new StatAllocationController(model, null, "Title", introduction, names);
    }

    static void Rename(CharacterNameModel names, string text)
    {
        names.BeginEdit();
        names.Editor!.Insert(text);
        names.EndEdit();
    }

    [Fact]
    public void The_special_rules_trim_strip_angle_brackets_and_control_characters_and_keep_unicode()
    {
        var rules = CharacterNameRules.Special;

        Assert.Equal("Nate b", rules.Check("  Nate <b>  ").Name);
        Assert.Equal("AB", rules.Check("A\u0001B").Name);
        Assert.Equal("Zoë 名前", rules.Check("Zoë 名前").Name);
        Assert.True(rules.Check("Nate").IsValid);
        Assert.Null(rules.Check("Nate").Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<>")]
    public void An_empty_name_is_refused_with_the_enter_a_name_message(string? raw)
    {
        var check = CharacterNameRules.Special.Check(raw);

        Assert.Equal(NameProblem.Empty, check.Problem);
        Assert.False(check.IsValid);
        Assert.Equal("Enter a name", check.Message);
    }

    [Fact]
    public void The_special_limit_is_twenty_six_characters_after_cleaning()
    {
        Assert.True(CharacterNameRules.Special.Check(new string('a', 26)).IsValid);
        Assert.True(CharacterNameRules.Special.Check(new string('a', 26) + "<>").IsValid);

        var tooLong = CharacterNameRules.Special.Check(new string('a', 27));

        Assert.Equal(NameProblem.TooLong, tooLong.Problem);
        Assert.Equal("Name is too long (at most 26)", tooLong.Message);
    }

    [Fact]
    public void The_new_game_rules_allow_sixty_four_characters_keep_angle_brackets_and_reject_control_characters()
    {
        var rules = CharacterNameRules.NewGame;

        Assert.True(rules.Check(new string('a', 64)).IsValid);
        Assert.Equal("Name is too long (at most 64)", rules.Check(new string('a', 65)).Message);
        Assert.Equal("<b>", rules.Check("<b>").Name);
        Assert.Equal(NameProblem.InvalidCharacter, rules.Check("A\u0001B").Problem);
        Assert.Equal("Name has characters that are not allowed", rules.Check("A\u0001B").Message);
        Assert.Equal(64, rules.MaxLength);
    }

    [Fact]
    public void A_rule_set_needs_a_positive_limit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CharacterNameRules(0, true));
    }

    [Fact]
    public void Editing_replaces_the_selected_name_and_ending_the_edit_stores_the_cleaned_text()
    {
        var names = new CharacterNameModel("  Old  ");
        var changes = 0;
        names.Changed += () => changes++;

        Assert.Equal("Old", names.Name);
        Assert.True(names.BeginEdit());
        Assert.False(names.BeginEdit());
        Assert.True(names.IsEditing);
        Assert.Equal("Old", names.EditText);
        names.Editor!.Insert("<Bob>");
        Assert.Equal("<Bob>", names.EditText);
        Assert.Equal("Bob", names.CurrentCheck.Name);
        Assert.True(names.EndEdit());

        Assert.False(names.IsEditing);
        Assert.Equal("Bob", names.Name);
        Assert.False(names.EndEdit());
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Cancelling_an_edit_keeps_the_old_name_and_a_blank_edit_shows_the_empty_check_while_typing()
    {
        var names = new CharacterNameModel("Nate");

        names.BeginEdit();
        names.Editor!.Insert("   ");
        Assert.Equal(NameProblem.Empty, names.CurrentCheck.Problem);
        Assert.True(names.CancelEdit());

        Assert.Equal("Nate", names.Name);
        Assert.Equal(NameProblem.None, names.CurrentCheck.Problem);
        Assert.False(names.CancelEdit());
    }

    [Fact]
    public void A_name_model_can_use_other_rules_and_defaults_to_the_special_ones()
    {
        var names = new CharacterNameModel(new string('a', 40), CharacterNameRules.NewGame);

        Assert.Equal(40, names.Name.Length);
        Assert.True(names.CurrentCheck.IsValid);
        Assert.Equal(26, new CharacterNameModel(new string('a', 40)).CurrentCheck.MaxLength);
        Assert.Equal(string.Empty, new CharacterNameModel(null).Name);
    }

    [Fact]
    public void The_selected_stat_shows_its_description_under_its_label_and_a_stat_without_one_shows_nothing()
    {
        var ctrl = Make("Nate", out _, out _);

        ctrl.Select(0);
        Assert.Contains(new MenuTextLine("Alpha", LineTone.Heading), ctrl.SideLines);
        Assert.Contains(new MenuTextLine("Alpha does things."), ctrl.SideLines);

        ctrl.Select(1);
        Assert.DoesNotContain(ctrl.SideLines, l => l.Text == "Alpha does things." || l.Text == "Beta");
    }

    [Fact]
    public void The_introduction_shows_on_command_rows_only_and_is_skipped_when_empty()
    {
        var ctrl = Make("Nate", out _, out _);
        var plain = Make("Nate", out _, out _, "");

        ctrl.Select(2);
        plain.Select(2);
        Assert.Contains(new MenuTextLine("Intro text"), ctrl.SideLines);
        Assert.DoesNotContain(plain.SideLines, l => l.Text == "Intro text");

        ctrl.Select(0);
        Assert.DoesNotContain(ctrl.SideLines, l => l.Text == "Intro text");
    }

    [Fact]
    public void The_name_block_shows_the_name_and_a_bad_toned_message_for_an_invalid_one()
    {
        var good = Make("Nate", out _, out _);
        Assert.Equal(new MenuTextLine("Name", LineTone.Heading), good.SideLines[0]);
        Assert.Equal(new MenuTextLine("Nate"), good.SideLines[1]);
        Assert.DoesNotContain(good.SideLines, l => l.Tone == LineTone.Bad);

        var empty = Make("", out _, out _);
        Assert.Equal(new MenuTextLine("(no name)", LineTone.Muted), empty.SideLines[1]);
        Assert.Equal(new MenuTextLine("Enter a name", LineTone.Bad), empty.SideLines[2]);
    }

    [Fact]
    public void While_editing_the_name_block_follows_the_typed_text_and_the_controller_is_notified()
    {
        var ctrl = Make("Nate", out _, out var names);
        var changes = 0;
        ctrl.Changed += () => changes++;

        names.BeginEdit();
        names.Editor!.Insert(new string('x', 5));

        Assert.Equal(2, changes);
        Assert.Equal("xxxxx", ctrl.SideLines[1].Text);
        Assert.Same(names, ctrl.NameModel);
    }

    [Fact]
    public void An_invalid_name_blocks_confirm_with_its_message_even_when_every_point_is_spent()
    {
        var ctrl = Make("", out var model, out var names);
        var results = new List<bool>();
        ctrl.Finished += results.Add;
        model.Increment("a");
        model.Increment("b");
        var confirm = ctrl.RowCount - 1;

        Assert.False(ctrl.Activate(confirm));
        Assert.Equal("Enter a name", ctrl.Message);
        Assert.False(ctrl.IsFinished);

        Rename(names, "Nate");
        Assert.True(ctrl.Activate(confirm));
        Assert.True(ctrl.IsFinished);
        Assert.Equal(new[] { true }, results.ToArray());
    }

    [Fact]
    public void Confirm_commits_an_open_name_edit_first_and_unspent_points_still_block()
    {
        var ctrl = Make("Nate", out var model, out var names);
        var results = new List<bool>();
        ctrl.Finished += results.Add;
        var confirm = ctrl.RowCount - 1;

        Assert.False(ctrl.Activate(confirm));
        Assert.StartsWith("Spend every point", ctrl.Message);

        model.Increment("a");
        model.Increment("b");
        names.BeginEdit();
        names.Editor!.Insert("Bob");
        Assert.True(ctrl.Activate(confirm));
        Assert.False(names.IsEditing);
        Assert.Equal("Bob", names.Name);
        Assert.Equal(new[] { true }, results.ToArray());
    }

    [Fact]
    public void Confirming_while_the_edit_is_blank_commits_it_and_is_refused_for_the_empty_name()
    {
        var ctrl = Make("Nate", out var model, out var names);
        model.Increment("a");
        model.Increment("b");
        names.BeginEdit();
        names.Editor!.Insert("   ");

        Assert.False(ctrl.Activate(ctrl.RowCount - 1));
        Assert.False(names.IsEditing);
        Assert.Equal("Enter a name", ctrl.Message);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void A_rename_row_sits_before_confirm_only_when_there_is_a_name_and_starts_the_edit()
    {
        var ctrl = Make("Nate", out _, out var names);
        var rename = ctrl.RowCount - 2;

        Assert.Equal("Rename", ctrl.Label(rename));
        Assert.Equal(ValueRowKind.Command, ctrl.Kind(rename));
        Assert.True(ctrl.Activate(rename));
        Assert.True(names.IsEditing);
        Assert.Equal("Done", ctrl.Hints[0].Label);
        Assert.Equal("Cancel edit", ctrl.Hints[1].Label);

        var model = new StatAllocationModel(Stats(), 2, true, null);
        var plain = new StatAllocationController(model);
        Assert.DoesNotContain(Enumerable.Range(0, plain.RowCount), r => plain.Label(r) == "Rename");
    }

    [Fact]
    public void While_editing_accept_commits_back_cancels_only_the_edit_and_other_keys_are_swallowed()
    {
        var ctrl = Make("Nate", out _, out var names);
        var results = new List<bool>();
        ctrl.Finished += results.Add;
        var rename = ctrl.RowCount - 2;
        ctrl.Select(rename);

        ctrl.Handle(MenuInputAction.Accept);
        Assert.True(names.IsEditing);
        names.Editor!.Insert("Bob");
        Assert.True(ctrl.Handle(MenuInputAction.Down));
        Assert.Equal(rename, ctrl.SelectedIndex);
        Assert.True(ctrl.Handle(MenuInputAction.Sort));
        Assert.True(names.IsEditing);

        Assert.True(ctrl.Handle(MenuInputAction.Back));
        Assert.False(names.IsEditing);
        Assert.Equal("Nate", names.Name);
        Assert.False(ctrl.IsFinished);

        ctrl.Handle(MenuInputAction.Accept);
        names.Editor!.Insert("Bob");
        ctrl.Handle(MenuInputAction.Accept);
        Assert.False(names.IsEditing);
        Assert.Equal("Bob", names.Name);
        Assert.False(ctrl.IsFinished);

        ctrl.Handle(MenuInputAction.Back);
        Assert.True(ctrl.IsFinished);
        Assert.Equal(new[] { false }, results.ToArray());
    }

    [Fact]
    public void An_over_long_default_name_blocks_confirm_and_a_rename_recovers_it()
    {
        var ctrl = Make(new string('a', 40), out var model, out var names);
        model.Increment("a");
        model.Increment("b");
        var confirm = ctrl.RowCount - 1;

        Assert.False(ctrl.Activate(confirm));
        Assert.Contains("too long", ctrl.Message);

        ctrl.Activate(ctrl.RowCount - 2);
        Assert.Equal(26, names.EditText.Length);
        names.Editor!.Insert("Nate");
        Assert.True(ctrl.Activate(confirm));
        Assert.Equal("Nate", names.Name);
    }

    [Fact]
    public void Without_a_name_model_the_controller_behaves_as_before()
    {
        var model = new StatAllocationModel(Stats(), 2, true, null);
        var ctrl = new StatAllocationController(model);

        Assert.Null(ctrl.NameModel);
        ctrl.Select(2);
        Assert.Empty(ctrl.SideLines);
        ctrl.Select(0);
        Assert.Equal(new MenuTextLine("Alpha", LineTone.Heading), ctrl.SideLines[0]);
    }
}

public class CharacterPerkChartTests
{
    static readonly string[] Names = { "Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck" };

    sealed class Rig
    {
        public PerkChartController Chart = null!;
        public List<(string Id, int Rank)> Choices = new();
        public List<string> Sounds = new();
        public List<string> Rejected = new();
        public int Closes;
    }

    static PerkChartEntry Attr(int column, int value = 5, bool available = true) =>
        new($"a{column}", Names[column], PerkChartKind.Attribute, column, value, 10,
            Enumerable.Range(1, 10).Select(i => new PerkRankInfo($"{Names[column]} {i}")).ToArray(), available);

    static PerkChartEntry Perk(string id, string name, int? column, int current, int max, bool available, int attribute = 0, int level = 0,
                               params UnmetRequirement[] unmet) =>
        new(id, name, PerkChartKind.Perk, column, current, max,
            Enumerable.Range(1, max).Select(i => new PerkRankInfo($"{name} rank {i}", level, column is { } c ? (c, attribute) : null, unmet)).ToArray(),
            available);

    static List<PerkChartEntry> Entries(bool withOther = true)
    {
        var list = Enumerable.Range(0, 7).Select(c => Attr(c)).ToList();
        list.Add(Perk("big", "Big League", 0, 1, 2, true, 5, 5));
        list.Add(Perk("zeta", "Zeta", 0, 2, 2, false, 2, 3));
        list.Add(Perk("iron", "Iron Fist", 0, 0, 3, true, 2, 1));
        list.Add(Perk("alpha", "alpha", 0, 0, 1, false, 2, 3));
        list.Add(Perk("locked", "Locked Perk", 1, 0, 1, false, 4, 14,
            new UnmetRequirement(UnmetKind.Level, 14, 11, ""),
            new UnmetRequirement(UnmetKind.Attribute, 6, 4, "Strength"),
            new UnmetRequirement(UnmetKind.Perk, 2, 0, "Locksmith")));
        if (withOther) list.Add(Perk("mod", "Mod Perk", null, 0, 1, true));
        return list;
    }

    static PerkChartSnapshot Snap(int revision, int points, IReadOnlyList<PerkChartEntry> entries) =>
        new(revision, 7, points, new[] { 5, 5, 5, 5, 5, 5, 5 }, entries);

    static Rig Make(PerkChartMode mode = PerkChartMode.Spend, int points = 2, int revision = 1, bool withOther = true)
    {
        var rig = new Rig { Chart = new PerkChartController(mode) };
        rig.Chart.ChoiceRequested += (id, rank) => rig.Choices.Add((id, rank));
        rig.Chart.SoundRequested += rig.Sounds.Add;
        rig.Chart.EntryRejected += rig.Rejected.Add;
        rig.Chart.CloseRequested += () => rig.Closes++;
        rig.Chart.SetSnapshot(Snap(revision, points, Entries(withOther)));
        return rig;
    }

    [Fact]
    public void An_empty_model_shows_the_message_selects_nothing_and_still_closes()
    {
        var rig = new Rig { Chart = new PerkChartController() };
        rig.Chart.CloseRequested += () => rig.Closes++;
        rig.Chart.SetSnapshot(Snap(1, 3, new List<PerkChartEntry>()));

        Assert.Equal("No perks are available yet.", rig.Chart.EmptyMessage);
        Assert.Null(rig.Chart.Selected);
        Assert.False(rig.Chart.CanChoose);
        rig.Chart.Accept();
        Assert.False(rig.Chart.IsConfirming);
        Assert.True(rig.Chart.Handle(MenuInputAction.Back));
        Assert.Equal(1, rig.Closes);
    }

    [Fact]
    public void Columns_follow_the_seven_attributes_sort_perks_by_requirement_and_add_other_only_when_needed()
    {
        var rig = Make();
        var columns = rig.Chart.Columns;

        Assert.Equal(8, columns.Count);
        Assert.Equal(new[] { "Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck", "Other" }, columns.Select(c => c.Title));
        Assert.Equal(5, columns[0].Value);
        Assert.Null(columns[7].Value);
        Assert.Equal(new[] { "a0", "iron", "alpha", "zeta", "big" }, columns[0].Rows.Select(e => e.Id));
        Assert.Equal(new[] { "a1", "locked" }, columns[1].Rows.Select(e => e.Id));
        Assert.Equal("a0", rig.Chart.SelectedId);

        Assert.Equal(7, Make(withOther: false).Chart.Columns.Count);
    }

    [Fact]
    public void Badge_words_and_rank_text_match_the_entry_state()
    {
        var entries = Entries();

        Assert.Equal("OWNED", PerkChartController.Badge(entries.First(e => e.Id == "zeta")));
        Assert.Equal("IN PROGRESS", PerkChartController.Badge(entries.First(e => e.Id == "big")));
        Assert.Equal("AVAILABLE", PerkChartController.Badge(entries.First(e => e.Id == "iron")));
        Assert.Equal("LOCKED", PerkChartController.Badge(entries.First(e => e.Id == "locked")));
        Assert.Equal("1 / 2", PerkChartController.RankText(entries.First(e => e.Id == "big")));
        Assert.Null(PerkChartController.RankText(entries.First(e => e.Id == "locked")));
    }

    [Fact]
    public void The_viewed_rank_defaults_to_the_next_rank_and_viewing_never_changes_the_selection_or_model()
    {
        var rig = Make();
        rig.Chart.Select("iron");

        Assert.Equal(1, rig.Chart.ViewedRank);
        Assert.Null(rig.Chart.ViewingLine);
        Assert.Equal("Iron Fist rank 1", rig.Chart.DetailDescription);
        Assert.Equal("IRON FIST", rig.Chart.DetailName);

        rig.Chart.ViewRank(1);
        Assert.Equal(2, rig.Chart.ViewedRank);
        Assert.Equal("Viewing rank 2 of 3 (not your next rank)", rig.Chart.ViewingLine);
        rig.Chart.ViewRank(1);
        rig.Chart.ViewRank(1);
        Assert.Equal(3, rig.Chart.ViewedRank);
        rig.Chart.ViewRank(-5);
        rig.Chart.ViewRank(-1);
        Assert.Equal(1, rig.Chart.ViewedRank);
        Assert.Equal("iron", rig.Chart.SelectedId);
        Assert.Equal(3, rig.Sounds.Count(s => s == "rank.view"));

        rig.Chart.Select("big");
        Assert.Equal(2, rig.Chart.ViewedRank);
        rig.Chart.Select("zeta");
        Assert.Equal(2, rig.Chart.ViewedRank);
        Assert.Equal("Viewing rank 2 of 2 (already taken)", rig.Chart.ViewingLine);
        Assert.Empty(rig.Chart.RequirementLines);
        rig.Chart.Handle(MenuInputAction.TabPrev);
        Assert.Equal(1, rig.Chart.ViewedRank);
        Assert.Equal("Viewing rank 1 of 2 (already taken)", rig.Chart.ViewingLine);
    }

    [Fact]
    public void Pips_show_owned_next_and_empty_ranks_and_hide_the_outline_in_browse_mode_or_without_points()
    {
        var spend = Make();
        spend.Chart.Select("big");
        Assert.Equal(new[] { PipState.Filled, PipState.Outlined }, spend.Chart.Pips);
        spend.Chart.Select("iron");
        Assert.Equal(new[] { PipState.Outlined, PipState.Empty, PipState.Empty }, spend.Chart.Pips);
        spend.Chart.Select("locked");
        Assert.Empty(spend.Chart.Pips);

        var browse = Make(PerkChartMode.Browse);
        browse.Chart.Select("big");
        Assert.Equal(new[] { PipState.Filled, PipState.Empty }, browse.Chart.Pips);

        var broke = Make(points: 0);
        broke.Chart.Select("big");
        Assert.Equal(new[] { PipState.Filled, PipState.Empty }, broke.Chart.Pips);
    }

    [Fact]
    public void Requirement_lines_list_each_unmet_condition_for_the_viewed_rank()
    {
        var rig = Make();
        rig.Chart.Select("locked");

        Assert.Equal(new[]
        {
            "Requires level 14 (you are 11)",
            "Requires Strength 6 (you have 4)",
            "Requires Locksmith rank 2",
        }, rig.Chart.RequirementLines);
    }

    [Fact]
    public void Navigation_clamps_at_the_edges_never_wraps_and_keeps_the_row_across_columns()
    {
        var rig = Make();
        var selections = new List<string>();
        rig.Chart.SelectionChanged += selections.Add;

        rig.Chart.Handle(MenuInputAction.Up);
        rig.Chart.Handle(MenuInputAction.Left);
        Assert.Equal("a0", rig.Chart.SelectedId);
        Assert.Empty(selections);

        for (var i = 0; i < 10; i++) rig.Chart.Handle(MenuInputAction.Down);
        Assert.Equal("big", rig.Chart.SelectedId);

        rig.Chart.Handle(MenuInputAction.Right);
        Assert.Equal("locked", rig.Chart.SelectedId);
        rig.Chart.Handle(MenuInputAction.Right);
        Assert.Equal("a2", rig.Chart.SelectedId);
        for (var i = 0; i < 8; i++) rig.Chart.Handle(MenuInputAction.Right);
        Assert.Equal("mod", rig.Chart.SelectedId);
        Assert.Contains("focus.move", rig.Sounds);
    }

    [Fact]
    public void Accept_in_spend_mode_follows_the_state_rules_and_the_error_line_expires_after_two_seconds()
    {
        var rig = Make();

        rig.Chart.Select("locked");
        rig.Chart.Accept();
        Assert.Equal("Requirements not met", rig.Chart.ErrorLine);
        Assert.Contains("cancel", rig.Sounds);
        rig.Chart.Tick(1.9);
        Assert.Equal("Requirements not met", rig.Chart.ErrorLine);
        rig.Chart.Tick(0.2);
        Assert.Equal(string.Empty, rig.Chart.ErrorLine);

        rig.Chart.Select("zeta");
        rig.Chart.Accept();
        Assert.Equal(string.Empty, rig.Chart.ErrorLine);
        Assert.False(rig.Chart.IsConfirming);

        rig.Chart.Select("iron");
        rig.Chart.ViewRank(1);
        rig.Chart.Accept();
        Assert.False(rig.Chart.IsConfirming);
        Assert.False(rig.Chart.CanChoose);

        rig.Chart.SetSnapshot(Snap(2, 0, Entries()));
        rig.Sounds.Clear();
        rig.Chart.Select("iron");
        rig.Chart.Accept();
        Assert.Equal("No perk points to spend", rig.Chart.ErrorLine);
        Assert.DoesNotContain("cancel", rig.Sounds);
        Assert.False(rig.Chart.IsConfirming);
    }

    [Fact]
    public void Confirming_emits_one_choice_ignores_further_accepts_until_a_newer_model_and_cancel_leaves_it()
    {
        var rig = Make();
        rig.Chart.Select("iron");

        rig.Chart.Accept();
        Assert.True(rig.Chart.IsConfirming);
        Assert.Equal(new[] { "Take Iron Fist rank 1? Points after: 1" }, rig.Chart.RequirementLines);
        rig.Chart.Handle(MenuInputAction.Right);
        Assert.Equal("iron", rig.Chart.SelectedId);
        rig.Chart.Handle(MenuInputAction.Back);
        Assert.False(rig.Chart.IsConfirming);
        Assert.Equal(0, rig.Closes);
        Assert.Empty(rig.Choices);

        rig.Chart.Accept();
        rig.Chart.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { ("iron", 1) }, rig.Choices);
        Assert.Contains("perk.first", rig.Sounds);
        Assert.True(rig.Chart.IsAwaitingModel);

        rig.Chart.Accept();
        rig.Chart.Accept();
        Assert.Single(rig.Choices);

        rig.Chart.SetSnapshot(Snap(1, 1, Entries()));
        Assert.True(rig.Chart.IsAwaitingModel);
        rig.Chart.SetSnapshot(Snap(2, 1, Entries()));
        Assert.False(rig.Chart.IsAwaitingModel);
        rig.Chart.Accept();
        Assert.True(rig.Chart.IsConfirming);
    }

    [Fact]
    public void A_later_rank_requests_perk_rank_and_an_unanswered_choice_times_out_after_three_seconds()
    {
        var rig = Make();
        rig.Chart.Select("big");
        rig.Chart.Accept();
        rig.Chart.Confirm();

        Assert.Equal(new[] { ("big", 2) }, rig.Choices);
        Assert.Contains("perk.rank", rig.Sounds);
        rig.Chart.Tick(2.9);
        Assert.True(rig.Chart.IsAwaitingModel);
        rig.Chart.Tick(0.2);
        Assert.False(rig.Chart.IsAwaitingModel);
        Assert.Equal("Could not apply that choice", rig.Chart.ErrorLine);
    }

    [Fact]
    public void Browse_mode_never_asks_for_a_choice_and_shows_points_only_when_there_are_some()
    {
        var rig = Make(PerkChartMode.Browse, points: 0);
        rig.Chart.Select("iron");

        rig.Chart.Accept();
        rig.Chart.Handle(MenuInputAction.Accept);
        Assert.False(rig.Chart.IsConfirming);
        Assert.Empty(rig.Choices);
        Assert.Null(rig.Chart.PointsLine);
        Assert.DoesNotContain(rig.Chart.Hints, h => h.Action == MenuInputAction.Accept);

        rig.Chart.SetSnapshot(Snap(2, 2, Entries()));
        Assert.Equal("Perk points: 2", rig.Chart.PointsLine);
        Assert.Equal("Level 7", rig.Chart.HeaderLine);
    }

    [Fact]
    public void An_older_revision_is_ignored_and_selection_is_kept_by_id_or_the_same_column()
    {
        var rig = Make(revision: 5);
        rig.Chart.Select("big");

        Assert.False(rig.Chart.SetSnapshot(Snap(4, 0, new List<PerkChartEntry>())));
        Assert.Equal("big", rig.Chart.SelectedId);
        Assert.Equal(5, rig.Chart.Revision);

        Assert.True(rig.Chart.SetSnapshot(Snap(6, 2, Entries().Where(e => e.Id != "iron").ToList())));
        Assert.Equal("big", rig.Chart.SelectedId);

        Assert.True(rig.Chart.SetSnapshot(Snap(7, 2, Entries().Where(e => e.Id != "iron" && e.Id != "big").ToList())));
        Assert.Contains(rig.Chart.Columns[0].Rows, e => e.Id == rig.Chart.SelectedId);
    }

    [Fact]
    public void Invalid_entries_are_dropped_and_reported_once_while_the_chart_still_opens()
    {
        var bad = new List<PerkChartEntry>(Entries())
        {
            Perk("over", "Over", 2, 3, 2, false),
            Perk("blank", " ", 2, 0, 1, false),
            Perk("zero", "Zero", 2, 0, 0, false),
            Perk("short", "Short", 2, 0, 2, false) with { Ranks = new[] { new PerkRankInfo("only") } },
        };
        var rig = Make();
        rig.Chart.SetSnapshot(Snap(2, 2, bad));

        Assert.Equal(new[] { "over", "blank", "zero", "short" }, rig.Rejected);
        Assert.DoesNotContain(rig.Chart.Columns.SelectMany(c => c.Rows), e => e.Id is "over" or "blank" or "zero" or "short");
        rig.Chart.SetSnapshot(Snap(3, 2, bad));
        Assert.Equal(4, rig.Rejected.Count);
        Assert.Equal("a0", rig.Chart.SelectedId);
    }

    [Fact]
    public void The_available_filter_keeps_attributes_moves_selection_and_reports_when_nothing_is_available()
    {
        var rig = Make();
        rig.Chart.Select("locked");

        rig.Chart.Handle(MenuInputAction.Compare);
        Assert.True(rig.Chart.AvailableOnly);
        Assert.Equal("a1", rig.Chart.SelectedId);
        Assert.Equal(new[] { "a0", "iron", "big" }, rig.Chart.Columns[0].Rows.Select(e => e.Id));
        Assert.Null(rig.Chart.EmptyMessage);

        rig.Chart.Handle(MenuInputAction.Favourite);
        Assert.False(rig.Chart.AvailableOnly);

        var none = Make();
        none.Chart.SetSnapshot(Snap(2, 2, Entries().Where(e => e.Kind == PerkChartKind.Attribute || e.Id == "locked").ToList()));
        none.Chart.ToggleAvailableOnly();
        Assert.Equal("Nothing is available to take", none.Chart.EmptyMessage);
        Assert.Equal(7, none.Chart.Columns.Count);
    }

    [Fact]
    public void A_confirmation_is_cancelled_when_a_new_model_makes_the_choice_unavailable_and_kept_otherwise()
    {
        var rig = Make();
        rig.Chart.Select("iron");
        rig.Chart.Accept();

        rig.Chart.SetSnapshot(Snap(2, 2, Entries()));
        Assert.True(rig.Chart.IsConfirming);
        Assert.Equal("iron", rig.Chart.SelectedId);

        rig.Chart.SetSnapshot(Snap(3, 2, Entries().Select(e => e.Id == "iron" ? e with { Available = false } : e).ToList()));
        Assert.False(rig.Chart.IsConfirming);
        Assert.Equal("That choice is no longer available", rig.Chart.ErrorLine);
    }

    [Fact]
    public void Closing_while_confirming_dismisses_silently_and_new_perk_marks_are_remembered()
    {
        var rig = Make();
        rig.Chart.Select("iron");
        rig.Chart.Accept();
        rig.Sounds.Clear();

        rig.Chart.Dismiss();
        Assert.False(rig.Chart.IsConfirming);
        Assert.Empty(rig.Sounds);

        rig.Chart.MarkNew(new[] { "big" });
        Assert.True(rig.Chart.IsNew("big"));
        Assert.False(rig.Chart.IsNew("iron"));
    }

    static List<PerkChartEntry> WithPriced(int cost)
    {
        var list = Enumerable.Range(0, 7).Select(c => Attr(c)).ToList();
        list.Add(Priced(cost));
        return list;
    }

    static PerkChartEntry Priced(int cost) =>
        new("pricey", "Pricey", PerkChartKind.Perk, 0, 0, 1, new[] { new PerkRankInfo("Costs more", Cost: cost) }, true);

    [Fact]
    public void A_rank_that_costs_more_than_the_points_in_hand_cannot_be_chosen_and_the_prompt_uses_its_cost()
    {
        var rig = new Rig { Chart = new PerkChartController() };
        rig.Chart.SetSnapshot(Snap(1, 2, WithPriced(3)));
        rig.Chart.Select("pricey");

        Assert.False(rig.Chart.CanChoose);
        rig.Chart.Accept();
        Assert.False(rig.Chart.IsConfirming);
        Assert.Equal("No perk points to spend", rig.Chart.ErrorLine);

        rig.Chart.SetSnapshot(Snap(2, 5, WithPriced(3)));
        Assert.True(rig.Chart.CanChoose);
        rig.Chart.Accept();
        Assert.Equal("Take Pricey rank 1? Points after: 2", rig.Chart.ConfirmPrompt);
    }

    [Fact]
    public void A_snapshot_that_shows_the_chosen_rank_unlocks_even_without_a_newer_revision()
    {
        var rig = Make();
        rig.Chart.Select("iron");
        rig.Chart.Accept();
        rig.Chart.Confirm();
        Assert.True(rig.Chart.IsAwaitingModel);

        var taken = Entries().Select(e => e.Id == "iron" ? e with { CurrentRank = 1 } : e).ToList();
        rig.Chart.SetSnapshot(Snap(1, 1, taken));

        Assert.False(rig.Chart.IsAwaitingModel);
    }
}

public class CharacterStatAllocationTests
{
    static readonly GenericCharacterData Data = new();

    static StatAllocationModel Make(bool requireAllSpent = true) =>
        new(Data.Stats, Data.StatPoints, requireAllSpent, Data.StatPresets);

    static StatAllocationModel Custom(StatDef[] stats, int pool, StatPreset[]? presets = null, bool require = true) =>
        new(stats, pool, require, presets);

    [Fact]
    public void Random_edit_sequences_keep_points_conserved_and_values_in_range()
    {
        var model = Make();
        var rng = new Random(7);
        var ids = Data.Stats.Select(s => s.Id).ToArray();

        for (var n = 0; n < 2000; n++)
        {
            var id = ids[rng.Next(ids.Length)];
            switch (rng.Next(8))
            {
                case 0: model.Decrement(id); break;
                case 1: model.SetValue(id, rng.Next(0, 13)); break;
                case 2: model.Undo(); break;
                case 3: model.Redo(); break;
                case 4: if (rng.Next(10) == 0) model.Reset(); break;
                case 5: model.ApplyPreset(rng.Next(2) == 0 ? "Even" : "Focused"); break;
                default: model.Increment(id); break;
            }

            Assert.Equal(model.Pool, model.Spent + model.Remaining);
            Assert.InRange(model.Remaining, 0, model.Pool);
            Assert.Equal(model.Spent, model.Values.Sum(p => p.Value - 1));
            foreach (var stat in Data.Stats) Assert.InRange(model.Value(stat.Id), stat.Min, stat.Max);
        }
    }

    [Fact]
    public void Increment_stops_when_the_pool_is_spent_and_resumes_after_a_decrement()
    {
        var model = Make();
        for (var i = 0; i < 5; i++) Assert.True(model.Increment("s1"));

        Assert.False(model.Increment("s1"));
        Assert.False(model.CanIncrement("s2"));
        Assert.False(model.Increment("s2"));
        Assert.Equal(6, model.Value("s1"));
        Assert.Equal(0, model.Remaining);

        Assert.True(model.Decrement("s1"));
        Assert.True(model.Increment("s2"));
        Assert.Equal(5, model.Value("s1"));
        Assert.Equal(2, model.Value("s2"));
    }

    [Fact]
    public void Values_stop_at_their_own_min_and_max()
    {
        var model = Custom(new[] { new StatDef("a", "A", 1, 2) }, 10);

        Assert.False(model.CanDecrement("a"));
        Assert.False(model.Decrement("a"));
        Assert.True(model.Increment("a"));
        Assert.False(model.CanIncrement("a"));
        Assert.False(model.Increment("a"));
        Assert.False(model.SetValue("a", 3));
        Assert.False(model.SetValue("a", 0));
        Assert.False(model.Increment("missing"));
        Assert.Equal(2, model.Value("a"));
    }

    [Fact]
    public void A_point_cost_above_one_is_charged_per_step_and_blocks_when_unaffordable()
    {
        var model = Custom(new[] { new StatDef("a", "A", 0, 5, 2), new StatDef("b", "B", 0, 5) }, 3);

        Assert.True(model.Increment("a"));
        Assert.Equal(2, model.Spent);
        Assert.Equal(1, model.Remaining);
        Assert.False(model.Increment("a"));
        Assert.True(model.Increment("b"));
        Assert.Equal(0, model.Remaining);

        Assert.True(model.Decrement("a"));
        Assert.Equal(2, model.Remaining);
        Assert.False(model.SetValue("a", 2));
        Assert.True(model.SetValue("a", 1));
    }

    [Fact]
    public void Undo_and_redo_walk_the_edit_history_and_a_new_edit_drops_the_redo_branch()
    {
        var model = Make();
        model.Increment("s1");
        model.Increment("s1");
        model.Increment("s2");

        Assert.True(model.Undo());
        Assert.Equal(1, model.Value("s2"));
        Assert.True(model.Undo());
        Assert.Equal(2, model.Value("s1"));
        Assert.True(model.Undo());
        Assert.Equal(1, model.Value("s1"));
        Assert.False(model.Undo());
        Assert.False(model.CanUndo);

        Assert.True(model.Redo());
        Assert.True(model.Redo());
        Assert.True(model.Redo());
        Assert.False(model.Redo());
        Assert.Equal(3, model.Value("s1"));
        Assert.Equal(2, model.Value("s2"));

        Assert.True(model.Undo());
        Assert.True(model.CanRedo);
        Assert.True(model.Increment("s3"));
        Assert.False(model.CanRedo);
        Assert.Equal(2, model.Value("s3"));
        Assert.Equal(1, model.Value("s2"));
    }

    [Fact]
    public void Rejected_edits_leave_no_undo_entry()
    {
        var model = Make();
        Assert.False(model.Decrement("s1"));
        Assert.False(model.SetValue("s1", 1));
        Assert.False(model.SetValue("s1", 99));
        Assert.False(model.CanUndo);
    }

    [Fact]
    public void Reset_returns_every_stat_to_its_minimum_and_can_be_undone()
    {
        var model = Make();
        Assert.False(model.Reset());
        Assert.False(model.CanUndo);

        model.Increment("s1");
        model.Increment("s2");
        Assert.True(model.Reset());
        Assert.Equal(1, model.Value("s1"));
        Assert.Equal(model.Pool, model.Remaining);

        Assert.True(model.Undo());
        Assert.Equal(2, model.Value("s1"));
        Assert.Equal(2, model.Value("s2"));
        Assert.Equal(3, model.Remaining);
    }

    [Fact]
    public void Presets_apply_as_one_undoable_step_and_default_unlisted_stats_to_min()
    {
        var model = Make();
        model.Increment("s7");

        Assert.True(model.ApplyPreset("Even"));
        Assert.Equal(new[] { 2, 2, 2, 2, 2, 1, 1 }, Data.Stats.Select(s => model.Value(s.Id)).ToArray());
        Assert.Equal(0, model.Remaining);
        Assert.False(model.ApplyPreset("Even"));
        Assert.False(model.ApplyPreset("No such preset"));

        Assert.True(model.Undo());
        Assert.Equal(2, model.Value("s7"));
        Assert.Equal(1, model.Value("s1"));
    }

    [Fact]
    public void Invalid_presets_are_refused_without_touching_the_state()
    {
        var presets = new[]
        {
            new StatPreset("unknown", new System.Collections.Generic.Dictionary<string, int> { ["zz"] = 2 }),
            new StatPreset("range", new System.Collections.Generic.Dictionary<string, int> { ["a"] = 99 }),
            new StatPreset("budget", new System.Collections.Generic.Dictionary<string, int> { ["a"] = 4, ["b"] = 4 }),
        };
        var model = Custom(new[] { new StatDef("a", "A", 0, 5), new StatDef("b", "B", 0, 5) }, 5, presets);
        model.Increment("a");

        Assert.False(model.ApplyPreset("unknown"));
        Assert.False(model.ApplyPreset("range"));
        Assert.False(model.ApplyPreset("budget"));
        Assert.Equal(1, model.Value("a"));
        Assert.Equal(0, model.Value("b"));
        Assert.Equal(4, model.Remaining);
    }

    [Fact]
    public void Confirm_is_refused_while_points_are_unspent_and_locks_the_model_once_accepted()
    {
        var model = Make();
        Assert.Equal(AllocationConfirm.UnspentPoints, model.TryConfirm());
        Assert.False(model.IsConfirmed);
        var validation = model.Validate();
        Assert.False(validation.IsValid);
        Assert.Equal(5, validation.Remaining);
        Assert.Equal(new[] { "5 points unspent." }, validation.Errors);

        model.ApplyPreset("Even");
        Assert.True(model.Validate().IsValid);
        Assert.Equal(AllocationConfirm.Confirmed, model.TryConfirm());
        Assert.True(model.IsConfirmed);

        Assert.False(model.Increment("s1"));
        Assert.False(model.Decrement("s1"));
        Assert.False(model.Undo());
        Assert.False(model.Reset());
        Assert.False(model.Cancel());
        Assert.Equal(AllocationConfirm.AlreadyFinished, model.TryConfirm());
        Assert.Equal(2, model.Value("s1"));
    }

    [Fact]
    public void Confirm_allows_unspent_points_when_the_gate_is_not_required()
    {
        var model = Make(requireAllSpent: false);
        Assert.True(model.Validate().IsValid);
        Assert.Equal(AllocationConfirm.Confirmed, model.TryConfirm());
        Assert.Equal(5, model.Remaining);
    }

    [Fact]
    public void Cancel_locks_the_model_and_cannot_be_followed_by_confirm()
    {
        var model = Make();
        model.Increment("s1");

        Assert.True(model.Cancel());
        Assert.True(model.IsCancelled);
        Assert.False(model.Increment("s1"));
        Assert.False(model.Cancel());
        Assert.Equal(AllocationConfirm.AlreadyFinished, model.TryConfirm());
        Assert.False(model.IsConfirmed);
    }

    [Fact]
    public void Changed_fires_once_per_accepted_edit_and_not_for_rejected_ones()
    {
        var model = Make();
        var count = 0;
        model.Changed += () => count++;

        model.Decrement("s1");
        Assert.Equal(0, count);
        model.Increment("s1");
        model.Undo();
        model.Redo();
        Assert.Equal(3, count);
    }

    [Fact]
    public void Construction_rejects_inconsistent_stat_data()
    {
        Assert.Throws<ArgumentException>(() => Custom(Array.Empty<StatDef>(), 1));
        Assert.Throws<ArgumentException>(() => Custom(new[] { new StatDef("a", "A", 1, 2), new StatDef("a", "B", 1, 2) }, 1));
        Assert.Throws<ArgumentException>(() => Custom(new[] { new StatDef("a", "A", 3, 2) }, 1));
        Assert.Throws<ArgumentException>(() => Custom(new[] { new StatDef("a", "A", 1, 2, 0) }, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Custom(new[] { new StatDef("a", "A", 1, 2) }, -1));
    }

    [Fact]
    public void Every_generic_preset_is_valid_and_confirmable()
    {
        foreach (var preset in Data.StatPresets)
        {
            var model = Make();
            Assert.True(model.ApplyPreset(preset.Name));
            Assert.Equal(AllocationConfirm.Confirmed, model.TryConfirm());
        }
    }

    [Fact]
    public void The_undo_history_is_capped_and_keeps_the_newest_edits()
    {
        var model = Custom(new[] { new StatDef("a", "A", 0, 200) }, 200);
        for (var i = 1; i <= 100; i++) Assert.True(model.SetValue("a", i));

        Assert.True(model.Undo());
        Assert.Equal(99, model.Value("a"));

        var undone = 1;
        while (model.Undo()) undone++;

        Assert.Equal(StatAllocationModel.MaxUndo, undone);
        Assert.Equal(100 - StatAllocationModel.MaxUndo, model.Value("a"));
        Assert.False(model.CanUndo);
    }
}

public class CharacterStatMenuTests
{
    static readonly GenericCharacterData Data = new();

    const int Undo = 7;
    const int Redo = 8;
    const int Reset = 9;
    const int Preset = 10;
    const int Confirm = 11;

    static (StatAllocationController Ctrl, StatAllocationModel Model) Make(bool withSheet = true, bool require = true)
    {
        var model = new StatAllocationModel(Data.Stats, Data.StatPoints, require, Data.StatPresets);
        var sheet = withSheet
            ? new CharacterSheetModel(Data.DerivedStats, Data.Stats.ToDictionary(s => s.Id, s => (double)s.Min))
            : null;
        return (new StatAllocationController(model, sheet), model);
    }

    [Fact]
    public void Rows_are_the_stats_followed_by_the_command_rows()
    {
        var (ctrl, _) = Make();

        Assert.Equal(12, ctrl.RowCount);
        Assert.Equal(ValueRowKind.Stepper, ctrl.Kind(0));
        Assert.Equal(ValueRowKind.Command, ctrl.Kind(Undo));
        Assert.Equal("Stat 1", ctrl.Label(0));
        Assert.Equal("1", ctrl.ValueText(0));
        Assert.Equal(0.0, ctrl.Fraction(0), 6);
        Assert.Equal(-1.0, ctrl.Fraction(Undo), 6);
        Assert.Equal("Preset: Even", ctrl.Label(Preset));
        Assert.Equal("Confirm", ctrl.Label(Confirm));
        Assert.Equal("Points left: 5 of 5", ctrl.Header);
        Assert.Equal(0, ctrl.SelectedIndex);
    }

    [Fact]
    public void Left_and_right_change_the_selected_stat_and_up_and_down_move_with_wrap()
    {
        var (ctrl, model) = Make();

        Assert.True(ctrl.Handle(MenuInputAction.Right));
        Assert.Equal(2, model.Value("s1"));
        Assert.True(ctrl.Handle(MenuInputAction.Down));
        Assert.True(ctrl.Handle(MenuInputAction.Right));
        Assert.Equal(2, model.Value("s2"));
        Assert.True(ctrl.Handle(MenuInputAction.Left));
        Assert.Equal(1, model.Value("s2"));
        Assert.Equal("Points left: 4 of 5", ctrl.Header);

        Assert.True(ctrl.Handle(MenuInputAction.Up));
        Assert.True(ctrl.Handle(MenuInputAction.Up));
        Assert.Equal(ctrl.RowCount - 1, ctrl.SelectedIndex);
    }

    [Fact]
    public void An_exhausted_pool_leaves_no_message_and_the_row_cannot_step_up()
    {
        var (ctrl, model) = Make();
        for (var i = 0; i < 5; i++) ctrl.Step(0, 1);

        Assert.False(ctrl.CanStep(0, 1));
        Assert.True(ctrl.CanStep(0, -1));
        Assert.False(ctrl.Step(0, 1));
        Assert.Equal(string.Empty, ctrl.Message);
        Assert.Equal(6, model.Value("s1"));
    }

    [Fact]
    public void Confirm_is_refused_with_a_message_while_points_are_unspent()
    {
        var (ctrl, model) = Make();
        var finished = new List<bool>();
        ctrl.Finished += finished.Add;

        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.Equal("Spend every point before confirming (5 left).", ctrl.Message);
        Assert.False(ctrl.IsFinished);
        Assert.Empty(finished);
        Assert.False(model.IsConfirmed);

        ctrl.Activate(Preset);
        ctrl.Activate(Confirm);
        Assert.Equal(new[] { true }, finished.ToArray());
        Assert.False(ctrl.Handle(MenuInputAction.Right));
    }

    [Fact]
    public void Back_cancels_the_allocation_and_finishes_once()
    {
        var (ctrl, model) = Make();
        var finished = new List<bool>();
        ctrl.Finished += finished.Add;
        ctrl.Handle(MenuInputAction.Right);

        Assert.True(ctrl.Handle(MenuInputAction.Back));
        Assert.True(model.IsCancelled);
        Assert.False(ctrl.Handle(MenuInputAction.Back));
        Assert.Equal(new[] { false }, finished.ToArray());
    }

    [Fact]
    public void The_side_panel_shows_current_to_after_for_each_derived_value()
    {
        var (ctrl, _) = Make();
        Assert.All(ctrl.SideLines.Skip(1), line => Assert.Equal(LineTone.Muted, line.Tone));

        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal("Effect of changes", ctrl.SideLines[0].Text);
        Assert.Contains(ctrl.SideLines, l => l.Tone == LineTone.Good && l.Text.StartsWith("Total of 1 and 2: 2  >  3"));
        Assert.Contains(ctrl.SideLines, l => l.Tone == LineTone.Muted && l.Text == "Double of 3: 2");
    }

    [Fact]
    public void Without_a_sheet_there_is_no_side_panel()
    {
        var (ctrl, _) = Make(withSheet: false);

        Assert.Empty(ctrl.SideLines);
    }

    [Fact]
    public void Tab_actions_cycle_through_presets_and_the_hints_name_the_next_ones()
    {
        var (ctrl, model) = Make();
        Assert.Equal("Preset: Even", ctrl.Hints.Single(h => h.Action == MenuInputAction.TabNext).Label);
        Assert.Equal("Preset: Focused", ctrl.Hints.Single(h => h.Action == MenuInputAction.TabPrev).Label);

        Assert.True(ctrl.Handle(MenuInputAction.TabNext));
        Assert.Equal(2, model.Value("s5"));
        Assert.Equal("Preset: Focused", ctrl.Hints.Single(h => h.Action == MenuInputAction.TabNext).Label);

        Assert.True(ctrl.Handle(MenuInputAction.TabNext));
        Assert.Equal(6, model.Value("s1"));
        Assert.Equal(1, model.Value("s5"));

        Assert.True(ctrl.Handle(MenuInputAction.TabPrev));
        Assert.Equal(2, model.Value("s5"));
    }

    [Fact]
    public void Page_keys_undo_and_redo_and_sort_resets()
    {
        var (ctrl, model) = Make();
        ctrl.Handle(MenuInputAction.Right);
        ctrl.Handle(MenuInputAction.Right);

        Assert.True(ctrl.Handle(MenuInputAction.PageUp));
        Assert.Equal(2, model.Value("s1"));
        Assert.True(ctrl.Handle(MenuInputAction.PageDown));
        Assert.Equal(3, model.Value("s1"));

        Assert.True(ctrl.Handle(MenuInputAction.Sort));
        Assert.Equal(1, model.Value("s1"));
        Assert.True(model.CanUndo);
    }

    [Fact]
    public void Command_rows_can_be_clicked_like_the_mouse_would()
    {
        var (ctrl, model) = Make();
        Assert.False(ctrl.Enabled(Undo));
        Assert.False(ctrl.Enabled(Reset));

        Assert.True(ctrl.Select(2));
        Assert.True(ctrl.Step(2, 1));
        Assert.Equal(2, model.Value("s3"));
        Assert.True(ctrl.Enabled(Undo));
        Assert.True(ctrl.Enabled(Reset));

        Assert.True(ctrl.Activate(Undo));
        Assert.Equal(1, model.Value("s3"));
        Assert.True(ctrl.Activate(Redo));
        Assert.Equal(2, model.Value("s3"));
        Assert.True(ctrl.Activate(Reset));
        Assert.Equal(1, model.Value("s3"));
        Assert.False(ctrl.Select(99));
        Assert.False(ctrl.Step(99, 1));
    }

    [Fact]
    public void The_hint_for_accept_follows_the_selected_row()
    {
        var (ctrl, _) = Make();
        Assert.Equal("Confirm", ctrl.Hints.Single(h => h.Action == MenuInputAction.Accept).Label);

        ctrl.Select(Undo);
        Assert.Equal("Undo", ctrl.Hints.Single(h => h.Action == MenuInputAction.Accept).Label);
        Assert.Equal("Cancel", ctrl.Hints.Single(h => h.Action == MenuInputAction.Back).Label);
    }

    [Fact]
    public void Changed_fires_after_every_action_the_view_can_see()
    {
        var (ctrl, _) = Make();
        var count = 0;
        ctrl.Changed += () => count++;

        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal(2, count);
    }

    [Fact]
    public void Unknown_actions_are_not_consumed_so_the_stack_can_route_them()
    {
        var (ctrl, _) = Make();

        Assert.False(ctrl.Handle(MenuInputAction.Search));
        Assert.False(ctrl.Handle(MenuInputAction.Compare));
        Assert.False(ctrl.Handle(MenuInputAction.Favourite));
    }
}

public class CompanionActivationTests
{
    const string Ann = "00AA:A.esm";
    const string Bob = "00BB:A.esm";

    static ActivationTarget Npc(string key, bool inActors = true) =>
        new(key, "0A01:A.esm", "NPC_", new HashSet<string>(StringComparer.Ordinal) { inActors ? "actors" : "furniture" });

    private sealed class ActivationHost : ICompanionActivationHost
    {
        public bool CanOpen { get; init; } = true;
        public NpcRoute Route { get; init; } = NpcRoute.Talk;
        public string? AskKey { get; init; }
        public List<ActivationTarget> Opened { get; } = new();
        public bool CanAsk(ActivationTarget target) => target.RefKey == AskKey;
        public NpcRoute RouteOf(ActivationTarget target) => Route;
        public void Open(ActivationTarget target) => Opened.Add(target);
    }

    static (ActivationDispatcher Dispatcher, List<ActivationTarget> Opened) Setup(CompanionRoster roster, NpcRoute route = NpcRoute.Talk, bool withMenu = true)
    {
        var host = new ActivationHost { Route = route, CanOpen = withMenu };
        var handler = new CompanionActivation(roster, host);
        var opened = host.Opened;
        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(handler);
        return (dispatcher, opened);
    }

    [Theory]
    [InlineData("Dynamic:7F000001", true)]
    [InlineData("0A0199:A.esm", false)]
    public void Recruiting_keeps_the_spawn_row_of_a_dynamic_actor_only(string refKey, bool kept)
    {
        PlacedRows.Actors.Add(new SpawnedActorRow(refKey, "0C01:A.esm", "0A01:A.esm", "0A01:A.esm", 1, 0, 0, 0, 0, 0, 0, 1));
        try
        {
            new CompanionRoster().Recruit(refKey, "0A01:A.esm");
            Assert.Equal(kept, PlacedRows.Actors.Find(refKey) is not null);
        }
        finally { PlacedRows.Actors.Remove(refKey); }
    }

    [Fact]
    public void Dismissing_or_replacing_a_companion_releases_it_and_a_load_does_not()
    {
        var roster = new CompanionRoster();
        var released = new List<string>();
        roster.Released += released.Add;
        roster.Recruit("0A0199:A.esm", "0A01:A.esm");
        roster.Recruit("0A0299:A.esm", "0A01:A.esm");
        roster.Dismiss("0A0299:A.esm");
        roster.Recruit("0A0199:A.esm", "0A01:A.esm");
        roster.Restore(null);
        Assert.Equal(new[] { "0A0199:A.esm", "0A0299:A.esm" }, released);
    }

    [Fact]
    public void A_companion_talk_opens_the_menu_and_is_handled()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");
        var (dispatcher, opened) = Setup(roster);

        var result = dispatcher.Dispatch(Npc(Ann));

        Assert.Equal(ActivationStatus.Handled, result.Status);
        Assert.Equal("companion menu", result.Detail);
        Assert.Single(opened);
    }

    [Fact]
    public void Without_a_menu_sink_a_companion_talk_is_not_swallowed()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");
        var (dispatcher, opened) = Setup(roster, withMenu: false);

        Assert.Equal(ActivationStatus.Unhandled, dispatcher.Dispatch(Npc(Ann)).Status);
        Assert.Empty(opened);
    }

    [Fact]
    public void A_non_companion_is_untouched()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");
        var (dispatcher, opened) = Setup(roster);

        Assert.Equal(ActivationStatus.Unhandled, dispatcher.Dispatch(Npc(Bob)).Status);
        Assert.Empty(opened);
    }

    [Fact]
    public void A_companion_whose_route_is_not_talk_is_not_handled()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");
        var (dispatcher, opened) = Setup(roster, NpcRoute.Refused);

        Assert.Equal(ActivationStatus.Unhandled, dispatcher.Dispatch(Npc(Ann)).Status);
        Assert.Empty(opened);
    }

    [Fact]
    public void A_dismissed_companion_is_not_handled()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");
        roster.Dismiss(Ann);
        var (dispatcher, opened) = Setup(roster);

        Assert.Equal(ActivationStatus.Unhandled, dispatcher.Dispatch(Npc(Ann)).Status);
        Assert.Empty(opened);
    }

    [Fact]
    public void A_companion_outside_the_actors_group_is_not_handled()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");
        var (dispatcher, opened) = Setup(roster);

        Assert.Equal(ActivationStatus.Unhandled, dispatcher.Dispatch(Npc(Ann, inActors: false)).Status);
        Assert.Empty(opened);
    }

    [Fact]
    public void A_non_companion_is_handled_only_when_the_ask_rule_allows_it()
    {
        var roster = new CompanionRoster();
        var handler = new CompanionActivation(roster, new ActivationHost { AskKey = Bob });

        Assert.True(handler.HandlesTarget(Npc(Bob)));
        Assert.False(handler.HandlesTarget(Npc(Ann)));
        Assert.False(handler.HandlesTarget(Npc(Bob, inActors: false)));
    }

    [Fact]
    public void A_recruitable_non_companion_with_a_pickpocket_route_is_not_handled()
    {
        var handler = new CompanionActivation(new CompanionRoster(), new ActivationHost { Route = NpcRoute.Pickpocket, AskKey = Bob });

        Assert.False(handler.HandlesTarget(Npc(Bob)));
    }
}

public class TeammateAssistRulesTests
{
    [Fact]
    public void Picks_the_nearest_actor_in_range_that_is_fighting_the_player_or_the_teammate()
    {
        (string, string?, float)[] others =
        [
            ("idle", null, 1f), ("elsewhere", "bystander", 2f), ("far", "player", 90f),
            ("attacksPlayer", "player", 30f), ("attacksMe", "me", 10f), ("attacksPlayerNear", "player", 20f), ("me", "player", 0f),
        ];

        Assert.Equal("attacksMe", TeammateAssistRules.Foe("me", "player", 50f, others));
        Assert.Equal("attacksPlayerNear", TeammateAssistRules.Foe("me", "player", 50f, others.Where(other => other.Item1 != "attacksMe")));
        Assert.Null(TeammateAssistRules.Foe("me", "player", 5f, others));
    }
}

public class CompanionCommandMenuTests
{
    private static CompanionMenuEntry[] Entries(bool companion, FollowerState state, bool canRecruit = false, CompanionMenuLocks locks = CompanionMenuLocks.None) =>
        CompanionCommandMenu.Entries(companion, state, canRecruit, locks).ToArray();

    [Fact]
    public void A_following_companion_is_offered_wait_and_not_follow()
    {
        Assert.Equal(
            new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.Command, CompanionMenuEntry.Trade, CompanionMenuEntry.Wait, CompanionMenuEntry.Distance, CompanionMenuEntry.Stance, CompanionMenuEntry.Dismiss },
            Entries(true, FollowerState.Follow));
    }

    [Fact]
    public void A_waiting_companion_is_offered_follow_and_not_wait()
    {
        Assert.Equal(
            new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.Command, CompanionMenuEntry.Trade, CompanionMenuEntry.Follow, CompanionMenuEntry.Distance, CompanionMenuEntry.Stance, CompanionMenuEntry.Dismiss },
            Entries(true, FollowerState.Wait));
    }

    [Fact]
    public void A_recruitable_non_companion_is_offered_come_with_me()
    {
        Assert.Equal(new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.ComeWithMe }, Entries(false, FollowerState.Follow, canRecruit: true));
    }

    [Fact]
    public void A_non_companion_that_cannot_be_recruited_is_offered_talk_only()
    {
        Assert.Equal(new[] { CompanionMenuEntry.Talk }, Entries(false, FollowerState.Follow));
    }

    [Fact]
    public void All_hides_every_entry_for_a_companion_and_for_a_recruitable_actor()
    {
        Assert.Empty(Entries(true, FollowerState.Follow, locks: CompanionMenuLocks.All));
        Assert.Empty(Entries(false, FollowerState.Follow, canRecruit: true, locks: CompanionMenuLocks.All));
    }

    [Theory]
    [InlineData(CompanionMenuLocks.Dialogue, CompanionMenuEntry.Talk)]
    [InlineData(CompanionMenuLocks.Trade, CompanionMenuEntry.Trade)]
    [InlineData(CompanionMenuLocks.Dismiss, CompanionMenuEntry.Dismiss)]
    public void Each_keyword_lock_hides_only_its_own_entry(CompanionMenuLocks locks, CompanionMenuEntry hidden)
    {
        var entries = Entries(true, FollowerState.Follow, locks: locks);

        Assert.DoesNotContain(hidden, entries);
        Assert.Equal(6, entries.Length);
    }

    [Fact]
    public void Command_lock_hides_the_follow_wait_distance_and_stance_entries()
    {
        Assert.Equal(
            new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.Trade, CompanionMenuEntry.Dismiss },
            Entries(true, FollowerState.Follow, locks: CompanionMenuLocks.Command));
    }

    [Fact]
    public void Come_with_me_is_not_hidden_by_the_companion_keyword_locks()
    {
        var locks = CompanionMenuLocks.Dialogue | CompanionMenuLocks.Trade | CompanionMenuLocks.Dismiss | CompanionMenuLocks.Command;

        Assert.Equal(new[] { CompanionMenuEntry.ComeWithMe }, Entries(false, FollowerState.Follow, canRecruit: true, locks: locks));
    }
}

public class CompanionCommandsTests
{
    const string Ann = "00AA:A.esm";
    const string Bob = "00BB:A.esm";
    const string Base = "0A01:A.esm";

    static CompanionRoster Recruited()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, Base);
        return roster;
    }

    [Fact]
    public void Come_with_me_recruits_a_possible_companion_and_refuses_others()
    {
        var roster = new CompanionRoster();

        Assert.False(CompanionCommands.Apply(CompanionMenuEntry.ComeWithMe, roster, Ann, Base, false));
        Assert.Null(roster.Current);
        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.ComeWithMe, roster, Ann, Base, true));
        Assert.Equal(new CompanionEntry(Ann, Base, CompanionState.Follow, CompanionDistance.Medium, CompanionStance.Defensive), roster.Current);
    }

    [Fact]
    public void Wait_then_follow_flip_the_state_and_keep_distance_and_stance()
    {
        var roster = Recruited();

        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.Wait, roster, Ann, Base, true));
        Assert.Equal(CompanionState.Wait, roster.Current!.State);
        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.Follow, roster, Ann, Base, true));
        Assert.Equal(CompanionState.Follow, roster.Current!.State);
        Assert.Equal(CompanionDistance.Medium, roster.Current.Distance);
        Assert.Equal(CompanionStance.Defensive, roster.Current.Stance);
    }

    [Fact]
    public void Distance_cycles_near_medium_far_and_stance_toggles()
    {
        var roster = Recruited();

        CompanionCommands.Apply(CompanionMenuEntry.Distance, roster, Ann, Base, true);
        Assert.Equal(CompanionDistance.Far, roster.Current!.Distance);
        CompanionCommands.Apply(CompanionMenuEntry.Distance, roster, Ann, Base, true);
        Assert.Equal(CompanionDistance.Near, roster.Current!.Distance);
        CompanionCommands.Apply(CompanionMenuEntry.Distance, roster, Ann, Base, true);
        Assert.Equal(CompanionDistance.Medium, roster.Current!.Distance);
        CompanionCommands.Apply(CompanionMenuEntry.Stance, roster, Ann, Base, true);
        Assert.Equal(CompanionStance.Aggressive, roster.Current!.Stance);
        CompanionCommands.Apply(CompanionMenuEntry.Stance, roster, Ann, Base, true);
        Assert.Equal(CompanionStance.Defensive, roster.Current!.Stance);
    }

    [Fact]
    public void Dismiss_empties_the_roster_and_a_second_dismiss_is_refused()
    {
        var roster = Recruited();

        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.Dismiss, roster, Ann, Base, true));
        Assert.Null(roster.Current);
        Assert.False(CompanionCommands.Apply(CompanionMenuEntry.Dismiss, roster, Ann, Base, true));
    }

    [Fact]
    public void Commands_for_an_actor_that_is_not_the_companion_change_nothing()
    {
        var roster = Recruited();
        var before = roster.Current;

        foreach (var entry in new[] { CompanionMenuEntry.Wait, CompanionMenuEntry.Follow, CompanionMenuEntry.Distance, CompanionMenuEntry.Stance, CompanionMenuEntry.Dismiss })
            Assert.False(CompanionCommands.Apply(entry, roster, Bob, Base, true));
        Assert.Equal(before, roster.Current);
    }

    [Fact]
    public void Talk_and_trade_are_not_roster_commands()
    {
        var roster = Recruited();
        var before = roster.Current;

        Assert.False(CompanionCommands.Apply(CompanionMenuEntry.Talk, roster, Ann, Base, true));
        Assert.False(CompanionCommands.Apply(CompanionMenuEntry.Trade, roster, Ann, Base, true));
        Assert.Equal(before, roster.Current);
    }

    [Fact]
    public void Unknown_command_is_refused_without_changing_the_roster()
    {
        var roster = Recruited();
        var before = roster.Current;
        var changes = 0;
        roster.Changed += () => changes++;

        Assert.False(CompanionCommands.Apply((CompanionMenuEntry)999, roster, Ann, Base, true));
        Assert.Equal(before, roster.Current);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Recruiting_another_actor_replaces_the_companion()
    {
        var roster = Recruited();

        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.ComeWithMe, roster, Bob, Base, true));
        Assert.False(roster.IsCompanion(Ann));
        Assert.True(roster.IsCompanion(Bob));
    }

    [Fact]
    public void Labels_show_the_current_distance_and_stance()
    {
        var held = new CompanionEntry(Ann, Base, CompanionState.Wait, CompanionDistance.Far, CompanionStance.Aggressive);

        Assert.Equal("Distance: Far", CompanionCommands.Label(CompanionMenuEntry.Distance, held));
        Assert.Equal("Stance: Aggressive", CompanionCommands.Label(CompanionMenuEntry.Stance, held));
        Assert.Equal("Come with me", CompanionCommands.Label(CompanionMenuEntry.ComeWithMe, null));
        Assert.Equal("Distance", CompanionCommands.Label(CompanionMenuEntry.Distance, null));
    }

    [Fact]
    public void Come_with_me_without_a_possible_companion_flag_never_reaches_the_roster_with_an_empty_key()
    {
        var roster = new CompanionRoster();

        Assert.False(CompanionCommands.Apply(CompanionMenuEntry.ComeWithMe, roster, Ann, "", false));
        Assert.Null(roster.Current);
    }

    static CompanionMenuEntry[] Offered(CompanionRoster roster, string refKey, bool canRecruit, CompanionMenuLocks locks = CompanionMenuLocks.None) =>
        CompanionCommands.Menu(roster, refKey, canRecruit, locks).Select(row => (CompanionMenuEntry)row.Id).ToArray();

    static void Pick(CompanionRoster roster, string refKey, CompanionMenuEntry entry)
    {
        Assert.Contains(entry, Offered(roster, refKey, true));
        Assert.True(CompanionCommands.Apply(entry, roster, refKey, Base, true));
    }

    static FollowStep Plan(CompanionEntry entry, float now, FollowMemory memory) =>
        FollowPlanner.Step(new Vector3(FollowDistances.Medium * 2f, 0f, 0f), Vector3.Zero, CompanionFollowRules.StateOf(entry.State), CompanionFollowRules.StartUnits(entry.Distance), now, memory, FollowTunables.Default);

    [Fact]
    public void Recruit_follow_wait_follow_dismiss_walks_the_menu_the_planner_and_the_carry_rule_in_step()
    {
        var roster = new CompanionRoster();
        Assert.Equal(new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.ComeWithMe }, Offered(roster, Ann, true));
        Assert.Equal(new[] { CompanionMenuEntry.Talk }, Offered(roster, Ann, false));

        Pick(roster, Ann, CompanionMenuEntry.ComeWithMe);
        Assert.Equal(
            new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.Command, CompanionMenuEntry.Wait, CompanionMenuEntry.Distance, CompanionMenuEntry.Stance, CompanionMenuEntry.Dismiss },
            Offered(roster, Ann, false, CompanionMenuLocks.Trade));
        Assert.Equal(CompanionMenuEntry.Command, Offered(roster, Ann, false)[1]);
        Assert.Equal(CompanionMenuEntry.Trade, Offered(roster, Ann, false)[2]);
        Assert.Equal(new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.ComeWithMe }, Offered(roster, Bob, true));
        var walking = Plan(roster.Current!, 0f, FollowMemory.None);
        Assert.Equal(FollowAction.GoTo, walking.Action);
        Assert.True(CompanionFollowRules.Carries(roster.Current, Ann, true));

        Pick(roster, Ann, CompanionMenuEntry.Wait);
        Assert.DoesNotContain(CompanionMenuEntry.Wait, Offered(roster, Ann, false));
        Assert.Contains(CompanionMenuEntry.Follow, Offered(roster, Ann, false));
        Assert.Equal(FollowAction.Stop, Plan(roster.Current!, 1f, walking.Memory).Action);
        Assert.False(CompanionFollowRules.Carries(roster.Current, Ann, true));

        Pick(roster, Ann, CompanionMenuEntry.Follow);
        Assert.Contains(CompanionMenuEntry.Wait, Offered(roster, Ann, false));
        Assert.Equal(FollowAction.GoTo, Plan(roster.Current!, 2f, FollowMemory.None).Action);
        Assert.True(CompanionFollowRules.Carries(roster.Current, Ann, true));

        Pick(roster, Ann, CompanionMenuEntry.Dismiss);
        Assert.Equal(new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.ComeWithMe }, Offered(roster, Ann, true));
        Assert.False(CompanionFollowRules.Carries(roster.Current, Ann, true));
    }

    [Fact]
    public void The_menu_row_ids_round_trip_to_the_entries_and_labels_follow_the_roster()
    {
        var roster = Recruited();
        CompanionCommands.Apply(CompanionMenuEntry.Distance, roster, Ann, Base, true);

        var rows = CompanionCommands.Menu(roster, Ann, false, CompanionMenuLocks.None);

        Assert.Equal(new[] { "Talk", "Command", "Trade", "Wait here", "Distance: Far", "Stance: Defensive", "Dismiss" }, rows.Select(row => row.Label));
        Assert.Equal(rows.Select(row => CompanionCommands.Label((CompanionMenuEntry)row.Id, roster.Current)), rows.Select(row => row.Label));
        Assert.Null(CompanionCommands.Notice(CompanionMenuEntry.Wait));
        Assert.Equal("Companion recruited.", CompanionCommands.Notice(CompanionMenuEntry.ComeWithMe));
        Assert.Equal("Companion dismissed.", CompanionCommands.Notice(CompanionMenuEntry.Dismiss));
    }
}

public sealed class CompanionFollowerCombatYieldTests
{
    [Theory]
    [InlineData(false, false, false, false, CompanionFollowTick.Inactive)]
    [InlineData(false, true, true, true, CompanionFollowTick.Inactive)]
    [InlineData(true, true, false, true, CompanionFollowTick.YieldCombat)]
    [InlineData(true, true, true, true, CompanionFollowTick.YieldCombat)]
    [InlineData(true, false, true, true, CompanionFollowTick.YieldBlocked)]
    [InlineData(true, false, false, true, CompanionFollowTick.PlanFollow)]
    [InlineData(true, false, false, false, CompanionFollowTick.WaitRetry)]
    public void PhaseCoversEveryOutcome(bool active, bool combatControls, bool movementBlocked, bool planDue,
        CompanionFollowTick expected) =>
        Assert.Equal(expected, CompanionFollowProcess.Phase(active, combatControls, movementBlocked, planDue));

    [Fact]
    public void YieldKeepsCombatOwnedPath()
    {
        var ownership = new PathOwnership();
        ownership.Claim(PathOwner.Follow);
        ownership.Claim(PathOwner.Combat);

        Assert.False(ownership.YieldFollow(moving: true));
        Assert.Equal(PathOwner.Combat, ownership.Owner);
    }

    [Fact]
    public void YieldStopsFollowOwnedPathOnce()
    {
        var ownership = new PathOwnership();
        ownership.Claim(PathOwner.Follow);

        Assert.True(ownership.YieldFollow(moving: true));
        ownership.Release();
        Assert.False(ownership.YieldFollow(moving: true));
    }

    [Theory]
    [InlineData(PathOwner.None, true)]
    [InlineData(PathOwner.Follow, false)]
    public void YieldLeavesUnownedOrIdlePaths(PathOwner owner, bool moving)
    {
        var ownership = new PathOwnership();
        ownership.Claim(owner);

        Assert.False(ownership.YieldFollow(moving));
    }
}

public class CompanionFollowRulesTests
{
    const string Ann = "00AA:A.esm";
    const string Bob = "00BB:A.esm";

    static CompanionEntry Entry(CompanionState state = CompanionState.Follow, string refKey = Ann) =>
        new(refKey, "0A01:A.esm", state, CompanionDistance.Medium, CompanionStance.Defensive);

    [Fact]
    public void Each_distance_maps_to_its_follow_band()
    {
        Assert.Equal(FollowDistances.Near, CompanionFollowRules.StartUnits(CompanionDistance.Near));
        Assert.Equal(FollowDistances.Medium, CompanionFollowRules.StartUnits(CompanionDistance.Medium));
        Assert.Equal(FollowDistances.Far, CompanionFollowRules.StartUnits(CompanionDistance.Far));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompanionFollowRules.StartUnits((CompanionDistance)99));
    }

    [Fact]
    public void Each_roster_state_maps_to_its_planner_state()
    {
        Assert.Equal(FollowerState.Follow, CompanionFollowRules.StateOf(CompanionState.Follow));
        Assert.Equal(FollowerState.Wait, CompanionFollowRules.StateOf(CompanionState.Wait));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompanionFollowRules.StateOf((CompanionState)99));
    }

    [Fact]
    public void The_placement_distance_is_inside_the_stop_band_so_a_placed_follower_does_not_walk()
    {
        var tunables = FollowTunables.Default;
        float place = CompanionFollowRules.PlaceUnits(CompanionDistance.Near, tunables);
        var step = FollowPlanner.Step(new Vector3(place, 0, 0), Vector3.Zero, FollowerState.Follow, FollowDistances.Near, 0f, FollowMemory.None, tunables);

        Assert.True(place < FollowDistances.Near * tunables.StopRatio);
        Assert.Equal(FollowAction.Idle, step.Action);
    }

    [Fact]
    public void Only_a_living_follow_companion_is_carried()
    {
        Assert.True(CompanionFollowRules.Carries(Entry(), Ann, true));
        Assert.False(CompanionFollowRules.Carries(Entry(CompanionState.Wait), Ann, true));
        Assert.False(CompanionFollowRules.Carries(Entry(), Ann, false));
        Assert.False(CompanionFollowRules.Carries(Entry(), Bob, true));
        Assert.False(CompanionFollowRules.Carries(null, Ann, true));
        Assert.False(CompanionFollowRules.Carries(Entry(), "", true));
    }

    [Fact]
    public void A_marker_is_skipped_only_while_a_live_puppet_with_its_reference_is_present()
    {
        Assert.True(CompanionFollowRules.SkipsMarker(Ann, true));
        Assert.False(CompanionFollowRules.SkipsMarker(Ann, false));
        Assert.False(CompanionFollowRules.SkipsMarker(Bob, false));
        Assert.True(CompanionFollowRules.SkipsMarker(Bob, true));
        Assert.False(CompanionFollowRules.SkipsMarker("", true));
    }

    [Fact]
    public void Only_a_follow_companion_with_no_puppet_and_an_enabled_reference_needs_a_respawn()
    {
        Assert.True(CompanionFollowRules.NeedsRespawn(Entry(), false, true));
        Assert.False(CompanionFollowRules.NeedsRespawn(Entry(), true, true));
        Assert.False(CompanionFollowRules.NeedsRespawn(Entry(), false, false));
        Assert.False(CompanionFollowRules.NeedsRespawn(Entry(CompanionState.Wait), false, true));
        Assert.False(CompanionFollowRules.NeedsRespawn(null, false, true));
    }

    [Fact]
    public void Candidates_are_right_left_then_behind_the_player_at_yaw_zero()
    {
        var player = new Vector3(10, 2, 20);

        var at = CompanionFollowRules.Candidates(player, 0f, 1.5f);

        Assert.Equal(3, at.Length);
        Assert.Equal(new Vector3(11.5f, 2, 20), at[0]);
        Assert.Equal(new Vector3(8.5f, 2, 20), at[1]);
        Assert.Equal(new Vector3(10, 2, 21.5f), at[2]);
    }

    [Fact]
    public void Candidates_turn_with_the_yaw()
    {
        var at = CompanionFollowRules.Candidates(Vector3.Zero, MathF.PI / 2f, 2f);

        Assert.True(Vector3.Distance(new Vector3(0, 0, -2), at[0]) < 1e-5f);
        Assert.True(Vector3.Distance(new Vector3(0, 0, 2), at[1]) < 1e-5f);
        Assert.True(Vector3.Distance(new Vector3(2, 0, 0), at[2]) < 1e-5f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void A_bad_distance_is_refused(float meters) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CompanionFollowRules.Candidates(Vector3.Zero, 0f, meters));

    [Fact]
    public void A_non_finite_yaw_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CompanionFollowRules.Candidates(Vector3.Zero, float.NaN, 1f));
}

public class CompanionRelationsTests
{
    [Fact]
    public void A_companion_and_the_player_are_allies_in_either_order()
    {
        Assert.True(CompanionRelations.AlliedWithPlayer(true, false, false, true));
        Assert.True(CompanionRelations.AlliedWithPlayer(false, true, true, false));
    }

    [Fact]
    public void Two_non_players_or_a_companion_and_an_npc_are_left_to_the_engine()
    {
        Assert.False(CompanionRelations.AlliedWithPlayer(true, false, false, false));
        Assert.False(CompanionRelations.AlliedWithPlayer(false, false, true, false));
        Assert.False(CompanionRelations.AlliedWithPlayer(false, true, false, false));
    }

    [Fact]
    public void The_player_is_not_an_ally_of_itself()
    {
        Assert.False(CompanionRelations.AlliedWithPlayer(false, true, false, true));
    }
}

public class CompanionRosterTests
{
    const string Ann = "00AA:A.esm";
    const string Bob = "00BB:A.esm";

    [Fact]
    public void Recruit_fills_the_one_slot_as_follow_at_medium_distance_and_defensive_stance()
    {
        var roster = new CompanionRoster();

        Assert.True(roster.Recruit(Ann, "0A01:A.esm"));

        Assert.True(roster.IsCompanion(Ann));
        Assert.True(roster.HasBeenCompanion(Ann));
        Assert.Equal(new CompanionEntry(Ann, "0A01:A.esm", CompanionState.Follow, CompanionDistance.Medium, CompanionStance.Defensive), roster.Current);
    }

    [Fact]
    public void Recruiting_another_actor_dismisses_the_previous_companion()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");

        Assert.True(roster.Recruit(Bob, "0B01:A.esm"));

        Assert.False(roster.IsCompanion(Ann));
        Assert.True(roster.IsCompanion(Bob));
        Assert.True(roster.HasBeenCompanion(Ann));
        Assert.Equal("0B01:A.esm", roster.Current!.BaseKey);
    }

    [Fact]
    public void Recruiting_the_current_companion_again_is_a_no_op_that_keeps_its_state()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");
        roster.Configure(Ann, CompanionState.Wait, CompanionDistance.Far, CompanionStance.Aggressive);

        Assert.False(roster.Recruit(Ann, "0A02:A.esm"));

        Assert.Equal(new CompanionEntry(Ann, "0A01:A.esm", CompanionState.Wait, CompanionDistance.Far, CompanionStance.Aggressive), roster.Current);
    }

    [Fact]
    public void Dismiss_clears_only_the_matching_companion()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");

        Assert.False(roster.Dismiss(Bob));
        Assert.True(roster.IsCompanion(Ann));

        Assert.True(roster.Dismiss(Ann));
        Assert.False(roster.IsCompanion(Ann));
        Assert.Null(roster.Current);
    }

    [Fact]
    public void A_disallowed_actor_is_refused_until_it_is_allowed_again()
    {
        var roster = new CompanionRoster();
        roster.SetDisallowed(Ann, true);

        Assert.False(roster.Recruit(Ann, "0A01:A.esm"));
        Assert.False(roster.IsCompanion(Ann));
        Assert.True(roster.IsDisallowed(Ann));

        roster.SetDisallowed(Ann, false);
        Assert.True(roster.Recruit(Ann, "0A01:A.esm"));
    }

    [Fact]
    public void Empty_keys_throw_and_an_empty_key_is_never_a_companion()
    {
        var roster = new CompanionRoster();

        Assert.ThrowsAny<ArgumentException>(() => roster.Recruit("", "0A01:A.esm"));
        Assert.ThrowsAny<ArgumentException>(() => roster.Recruit(Ann, ""));
        Assert.ThrowsAny<ArgumentException>(() => roster.SetDisallowed("", true));
        Assert.False(roster.IsCompanion(""));
    }

    [Fact]
    public void Configure_changes_only_the_current_companion()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, "0A01:A.esm");

        Assert.False(roster.Configure(Bob, CompanionState.Wait, CompanionDistance.Near, CompanionStance.Aggressive));
        Assert.True(roster.Configure(Ann, CompanionState.Wait, CompanionDistance.Near, CompanionStance.Aggressive));
        Assert.Equal(new CompanionEntry(Ann, "0A01:A.esm", CompanionState.Wait, CompanionDistance.Near, CompanionStance.Aggressive), roster.Current);
    }

    [Fact]
    public void Every_change_raises_Changed_and_Clear_drops_the_companion_and_both_sets()
    {
        var roster = new CompanionRoster();
        int raised = 0;
        roster.Changed += () => raised++;
        roster.Recruit(Ann, "0A01:A.esm");
        roster.Dismiss(Ann);
        roster.Dismiss(Ann);
        Assert.Equal(2, raised);

        roster.SetDisallowed(Bob, true);
        roster.Recruit(Ann, "0A01:A.esm");
        roster.Clear();

        Assert.Null(roster.Current);
        Assert.False(roster.HasBeenCompanion(Ann));
        Assert.False(roster.IsDisallowed(Bob));
    }
}

public class CompanionSaveTests
{
    const string Ann = "00AA:A.esm";
    const string AnnBase = "0A01:A.esm";
    const string Chest = "000A01:Fallout4.esm";
    const string Leather = "000C01:Fallout4.esm";
    const string Ammo = "000F02:Fallout4.esm";

    static ContainerLedger Recruited()
    {
        var ledger = new ContainerLedger();
        ledger.Companions.Recruit(Ann, AnnBase);
        ledger.Companions.Configure(Ann, CompanionState.Wait, CompanionDistance.Far, CompanionStance.Aggressive);
        return ledger;
    }

    static IReadOnlyDictionary<string, byte[]> Json(string text) =>
        new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(text) };

    [Fact]
    public void A_companion_survives_a_save_and_load_with_its_state()
    {
        var sections = ContainerStateSave.Sections(Recruited(), new PlayerItems());
        var loaded = new ContainerLedger();

        ContainerStateSave.Apply(sections, loaded, new PlayerItems());

        Assert.Equal(new CompanionEntry(Ann, AnnBase, CompanionState.Wait, CompanionDistance.Far, CompanionStance.Aggressive), loaded.Companions.Current);
        Assert.True(loaded.Companions.HasBeenCompanion(Ann));
    }

    [Fact]
    public void A_save_without_the_key_loads_as_no_companion_and_clears_the_one_held()
    {
        var ledger = new ContainerLedger();
        ledger.Freeze(Chest, [new InventoryStack(Leather, 2)]);
        var sections = ContainerStateSave.Sections(ledger, new PlayerItems());
        var target = Recruited();

        ContainerStateSave.Apply(sections, target, new PlayerItems());

        Assert.Null(target.Companions.Current);
        Assert.Equal([(Leather, 2)], target.Find(Chest)!.Stacks.Select(s => (s.Id, s.Count)));
    }

    [Fact]
    public void An_empty_roster_writes_no_key_and_a_roster_only_ledger_is_not_empty()
    {
        var ledger = new ContainerLedger();
        ledger.Freeze(Chest, [new InventoryStack(Leather, 2)]);
        var withoutRoster = Encoding.UTF8.GetString(ContainerStateSave.Sections(ledger, new PlayerItems())[ContainerStateSave.SectionName]);
        Assert.DoesNotContain("\"companions\"", withoutRoster);

        var rosterOnly = new ContainerLedger();
        rosterOnly.Companions.Recruit(Ann, AnnBase);
        Assert.False(rosterOnly.IsEmpty);
        var withRoster = Encoding.UTF8.GetString(ContainerStateSave.Sections(rosterOnly, new PlayerItems())[ContainerStateSave.SectionName]);
        Assert.Contains("\"companions\"", withRoster);

        Assert.True(new ContainerLedger().IsEmpty);
    }

    [Fact]
    public void An_empty_companion_list_loads_as_no_companion()
    {
        var target = Recruited();

        ContainerStateSave.Apply(Json("{\"version\":1,\"player\":[],\"containers\":[],\"companions\":[]}"), target, new PlayerItems());

        Assert.Null(target.Companions.Current);
    }

    [Theory]
    [InlineData("[{\"ref\":\"00AA:A.esm\",\"base\":\"0A01:A.esm\",\"state\":\"Stay\",\"distance\":\"Medium\",\"stance\":\"Defensive\"}]")]
    [InlineData("[{\"ref\":\"00AA:A.esm\",\"base\":\"0A01:A.esm\",\"state\":\"Follow\",\"distance\":\"Medium\"}]")]
    [InlineData("[{\"ref\":\"00AA:A.esm\",\"base\":\"0A01:A.esm\",\"state\":\"Follow\",\"distance\":\"Medium\",\"stance\":\"Defensive\"},{\"ref\":\"00BB:A.esm\",\"base\":\"0B01:A.esm\",\"state\":\"Follow\",\"distance\":\"Medium\",\"stance\":\"Defensive\"}]")]
    [InlineData("[{\"ref\":\"00AA:A.esm\",\"base\":\"0A01:A.esm\",\"state\":\"1\",\"distance\":\"Medium\",\"stance\":\"Defensive\"}]")]
    [InlineData("[{\"ref\":\"00AA:A.esm\",\"base\":\"0A01:A.esm\",\"state\":\"Follow\",\"distance\":\"Near,Medium\",\"stance\":\"Defensive\"}]")]
    [InlineData("{\"ref\":\"00AA:A.esm\"}")]
    [InlineData("[{\"ref\":\"\",\"base\":\"0A01:A.esm\",\"state\":\"Follow\",\"distance\":\"Medium\",\"stance\":\"Defensive\"}]")]
    public void A_malformed_companion_row_throws_and_leaves_the_ledger_and_player_untouched(string companions)
    {
        var target = Recruited();
        target.Freeze(Chest, [new InventoryStack(Leather, 2)]);
        var player = new PlayerItems();
        player.Add(Ammo, 5);
        var payload = "{\"version\":1,\"player\":[],\"containers\":[],\"companions\":" + companions + "}";

        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(Json(payload), target, player));

        Assert.Equal(new CompanionEntry(Ann, AnnBase, CompanionState.Wait, CompanionDistance.Far, CompanionStance.Aggressive), target.Companions.Current);
        Assert.Equal([(Leather, 2)], target.Find(Chest)!.Stacks.Select(s => (s.Id, s.Count)));
        Assert.Equal(5, player.CountOf(Ammo));
    }

    [Fact]
    public void A_loaded_follow_companion_is_respawned_and_carried_but_a_waiting_one_stays_put()
    {
        var follow = new ContainerLedger();
        follow.Companions.Recruit(Ann, AnnBase);
        var loadedFollow = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(follow, new PlayerItems()), loadedFollow, new PlayerItems());
        var loadedWait = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(Recruited(), new PlayerItems()), loadedWait, new PlayerItems());

        Assert.True(CompanionFollowRules.NeedsRespawn(loadedFollow.Companions.Current, false, true));
        Assert.True(CompanionFollowRules.Carries(loadedFollow.Companions.Current, Ann, true));
        Assert.False(CompanionFollowRules.NeedsRespawn(loadedWait.Companions.Current, false, true));
        Assert.False(CompanionFollowRules.Carries(loadedWait.Companions.Current, Ann, true));
    }
}

public class CompanionTeammateTests
{
    const string Ann = "00AA:A.esm";
    const string Bob = "00BB:A.esm";
    const uint Race = 1u << NpcInteraction.RaceAllowPickpocketBit | 1u << NpcInteraction.RaceAllowDialogueBit;

    static NpcSnapshot Living(bool teammate) => new(true, true, false, false, () => false, Race, false, false, teammate);

    [Fact]
    public void A_roster_member_reads_as_a_teammate_so_a_sneaking_player_talks_to_it_and_is_never_offered_pickpocket()
    {
        var roster = new CompanionRoster();
        var teammates = new PlayerTeammates();
        roster.Recruit(Ann, "0A01:A.esm");
        var companion = Living(roster.IsTeammate(Ann, teammates.IsTeammate(Ann)));

        Assert.True(companion.PlayerTeammate);
        Assert.Equal(NpcPromptKind.Talk, NpcInteraction.Prompt(companion, true));
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(companion, true));
        Assert.Equal(PickpocketOffer.NotOffered, PickpocketRules.Offer(NpcInteraction.Target(companion), true));
    }

    [Fact]
    public void An_actor_off_the_roster_and_unflagged_still_gets_the_pickpocket_prompt_while_sneaking()
    {
        var roster = new CompanionRoster();
        var teammates = new PlayerTeammates();
        var stranger = Living(roster.IsTeammate(Ann, teammates.IsTeammate(Ann)));

        Assert.False(stranger.PlayerTeammate);
        Assert.Equal(NpcPromptKind.Pickpocket, NpcInteraction.Prompt(stranger, true));
        Assert.Equal(PickpocketOffer.Open, PickpocketRules.Offer(NpcInteraction.Target(stranger), true));
    }

    [Fact]
    public void A_teammate_set_by_a_script_still_reads_as_a_teammate_without_the_roster()
    {
        var roster = new CompanionRoster();
        var teammates = new PlayerTeammates();
        teammates.Set(Bob, true);

        Assert.True(roster.IsTeammate(Bob, teammates.IsTeammate(Bob)));
        Assert.Equal(NpcPromptKind.Talk, NpcInteraction.Prompt(Living(roster.IsTeammate(Bob, teammates.IsTeammate(Bob))), true));
    }

    [Fact]
    public void A_dismissed_companion_reads_as_a_stranger_again()
    {
        var roster = new CompanionRoster();
        var teammates = new PlayerTeammates();
        roster.Recruit(Ann, "0A01:A.esm");
        roster.Dismiss(Ann);

        var actor = Living(roster.IsTeammate(Ann, teammates.IsTeammate(Ann)));

        Assert.False(actor.PlayerTeammate);
        Assert.Equal(NpcPromptKind.Pickpocket, NpcInteraction.Prompt(actor, true));
    }

    [Fact]
    public void Replacing_a_recruit_ends_its_recruit_status_but_keeps_a_script_grant()
    {
        var teammates = new PlayerTeammates();
        teammates.Recruit(Ann, null);
        teammates.Recruit(Bob, Ann);

        Assert.False(teammates.IsTeammate(Ann));
        Assert.True(teammates.IsTeammate(Bob));
        Assert.False(teammates.IsScriptGranted(Bob));

        teammates.Set(Bob, true);
        teammates.SetGivesXp(Bob, true);
        teammates.Recruit(Ann, Bob);

        Assert.True(teammates.IsTeammate(Bob));
        Assert.True(teammates.IsScriptGranted(Bob));
        Assert.True(teammates.GivesXp(Bob));
        Assert.Equal(2, teammates.Count);
    }

    [Fact]
    public void A_load_forgets_grants_but_keeps_kill_xp_and_a_failed_load_gets_them_back()
    {
        var teammates = new PlayerTeammates();
        teammates.Set(Ann, true);
        teammates.SetGivesXp(Ann, true);
        teammates.Recruit(Bob, null);
        var before = teammates.Capture();

        teammates.ForgetGrants();

        Assert.False(teammates.IsTeammate(Ann));
        Assert.False(teammates.IsTeammate(Bob));
        Assert.True(teammates.GivesXp(Ann));

        teammates.Restore(before);

        Assert.True(teammates.IsScriptGranted(Ann));
        Assert.True(teammates.IsTeammate(Bob));
        Assert.False(teammates.IsScriptGranted(Bob));
        Assert.True(teammates.GivesXp(Ann));
    }
}

public class FollowPlannerTests
{
    private static readonly Vector3 Origin = Vector3.Zero;

    private static readonly FollowMemory Walking = new(true, new Vector3(67.5f, 0, 0), Origin, 0f);

    private static FollowStep Step(Vector3 self, Vector3 player, FollowMemory memory = default, float now = 0f, FollowerState state = FollowerState.Follow) =>
        FollowPlanner.Step(self, player, state, FollowDistances.Near, now, memory, FollowTunables.Default);

    [Fact]
    public void Beyond_the_start_band_walks_to_the_stop_distance_on_the_line_to_the_player()
    {
        var step = Step(new Vector3(200, 0, 0), Origin);

        Assert.Equal(FollowAction.GoTo, step.Action);
        Assert.Equal(FollowGait.Walk, step.Gait);
        Assert.True(step.Memory.HasGoal);
        Assert.Equal(new Vector3(67.5f, 0, 0), step.Memory.Goal);
    }

    [Fact]
    public void Inside_the_start_band_an_idle_follower_stays_idle()
    {
        var step = Step(new Vector3(150, 0, 0), Origin);

        Assert.Equal(FollowAction.Idle, step.Action);
        Assert.Equal(FollowMemory.None, step.Memory);
    }

    [Fact]
    public void Just_past_the_start_band_an_idle_follower_starts_walking()
    {
        Assert.Equal(FollowAction.GoTo, Step(new Vector3(151, 0, 0), Origin).Action);
    }

    [Fact]
    public void A_walking_follower_keeps_walking_between_the_stop_and_start_bands()
    {
        var step = Step(new Vector3(120, 0, 0), Origin, Walking, now: 0.1f);

        Assert.Equal(FollowAction.GoTo, step.Action);
        Assert.Equal(Walking, step.Memory);
    }

    [Fact]
    public void A_walking_follower_stops_once_inside_the_stop_band()
    {
        var step = Step(new Vector3(75, 0, 0), Origin, Walking, now: 0.1f);

        Assert.Equal(FollowAction.Stop, step.Action);
        Assert.Equal(FollowMemory.None, step.Memory);
    }

    [Theory]
    [InlineData(600f, 0.4f)]
    [InlineData(400.5f, 5f)]
    public void The_goal_is_kept_within_half_a_second_of_its_issue_or_a_player_move_under_one_metre(float playerX, float now)
    {
        var memory = new FollowMemory(true, new Vector3(100, 0, 0), new Vector3(400, 0, 0), 0f);

        var step = Step(Origin, new Vector3(playerX, 0, 0), memory, now: now);

        Assert.Equal(memory, step.Memory);
    }

    [Fact]
    public void After_half_a_second_and_a_player_move_the_goal_is_repathed_to_the_stop_distance()
    {
        var memory = new FollowMemory(true, new Vector3(100, 0, 0), new Vector3(400, 0, 0), 0f);

        var step = Step(Origin, new Vector3(600, 0, 0), memory, now: 0.5f);

        Assert.Equal(FollowAction.GoTo, step.Action);
        Assert.Equal(new Vector3(532.5f, 0, 0), step.Memory.Goal);
        Assert.Equal(new Vector3(600, 0, 0), step.Memory.PlayerAtIssue);
        Assert.Equal(0.5f, step.Memory.IssuedAt);
    }

    [Theory]
    [InlineData(151f)]
    [InlineData(200f)]
    [InlineData(500f)]
    [InlineData(2000f)]
    public void The_goal_is_inside_the_stop_distance_and_never_on_the_player(float distance)
    {
        var goal = Step(new Vector3(distance, 0, 0), Origin).Memory.Goal;

        Assert.InRange(Vector3.Distance(goal, Origin), 67.4f, 67.6f);
    }

    [Fact]
    public void A_zero_distance_is_idle_when_not_walking_and_stops_a_walk()
    {
        Assert.Equal(FollowAction.Idle, Step(Origin, Origin).Action);
        Assert.Equal(FollowAction.Stop, Step(Origin, Origin, Walking, now: 0.1f).Action);
    }

    [Fact]
    public void A_non_finite_position_stops_and_clears_the_goal()
    {
        var step = Step(new Vector3(float.NaN, 0, 0), Origin, Walking, now: 0.1f);

        Assert.Equal(FollowAction.Stop, step.Action);
        Assert.Equal(FollowMemory.None, step.Memory);
    }

    [Fact]
    public void Running_starts_only_beyond_twice_the_start_band()
    {
        Assert.Equal(FollowGait.Walk, Step(new Vector3(300, 0, 0), Origin).Gait);
        Assert.Equal(FollowGait.Run, Step(new Vector3(301, 0, 0), Origin).Gait);
    }

    [Fact]
    public void A_start_band_that_is_not_positive_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FollowPlanner.Step(Origin, Origin, FollowerState.Follow, 0f, 0f, FollowMemory.None, FollowTunables.Default));
    }

    [Fact]
    public void A_waiting_follower_stops_and_drops_its_goal_even_far_from_the_player()
    {
        var step = Step(Origin, new Vector3(900, 0, 0), Walking, now: 0.1f, state: FollowerState.Wait);

        Assert.Equal(FollowAction.Stop, step.Action);
        Assert.Equal(FollowMemory.None, step.Memory);
    }

    [Fact]
    public void A_waiting_follower_holds_while_the_player_walks_away()
    {
        for (var i = 0; i < 10; i++)
        {
            var step = Step(Origin, new Vector3(300 + 100 * i, 0, 0), FollowMemory.None, now: i * 0.5f, state: FollowerState.Wait);

            Assert.Equal(FollowAction.Stop, step.Action);
        }
    }

    [Fact]
    public void Following_resumes_from_a_wait_with_a_fresh_goal()
    {
        var waiting = Step(Origin, new Vector3(400, 0, 0), Walking, now: 0.1f, state: FollowerState.Wait);

        var resumed = Step(Origin, new Vector3(400, 0, 0), waiting.Memory, now: 6f);

        Assert.Equal(FollowAction.GoTo, resumed.Action);
        Assert.Equal(FollowGait.Run, resumed.Gait);
        Assert.Equal(new Vector3(332.5f, 0, 0), resumed.Memory.Goal);
        Assert.Equal(6f, resumed.Memory.IssuedAt);
    }

    [Fact]
    public void Following_resumes_idle_when_the_player_is_still_inside_the_start_band()
    {
        var step = Step(Origin, new Vector3(100, 0, 0), FollowMemory.None, now: 6f, state: FollowerState.Follow);

        Assert.Equal(FollowAction.Idle, step.Action);
    }

    [Fact]
    public void The_goal_is_strictly_inside_the_stop_distance()
    {
        var goal = Step(new Vector3(200, 0, 0), Origin).Memory.Goal;

        Assert.True(Vector3.Distance(goal, Origin) < FollowDistances.Near * FollowTunables.Default.StopRatio);
    }

    [Fact]
    public void A_follower_that_reaches_its_goal_stops()
    {
        var issued = Step(new Vector3(200, 0, 0), Origin);

        var arrived = Step(issued.Memory.Goal, Origin, issued.Memory, now: 0.1f);

        Assert.Equal(FollowAction.Stop, arrived.Action);
    }

    [Theory]
    [InlineData(200f, 1000f, 0f, 67.5f, 0f)]
    [InlineData(0f, 0f, 200f, 0f, 67.5f)]
    [InlineData(162f, 0f, 216f, 40.5f, 54f)]
    public void The_goal_lies_on_the_horizontal_bearing_at_the_player_height(float x, float y, float z, float goalX, float goalZ)
    {
        var step = Step(new Vector3(x, y, z), Origin);

        Assert.Equal(new Vector3(goalX, 0, goalZ), step.Memory.Goal);
    }

    [Fact]
    public void A_goal_issued_after_the_current_clock_time_is_expired_and_repathed()
    {
        var memory = new FollowMemory(true, new Vector3(100, 0, 0), new Vector3(600, 0, 0), 10f);

        var step = Step(Origin, new Vector3(600, 0, 0), memory, now: 2f);

        Assert.Equal(FollowAction.GoTo, step.Action);
        Assert.Equal(new Vector3(532.5f, 0, 0), step.Memory.Goal);
        Assert.Equal(2f, step.Memory.IssuedAt);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1f)]
    [InlineData(-0.5f)]
    [InlineData(float.NaN)]
    public void A_stop_ratio_outside_zero_to_one_is_refused(float stopRatio)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FollowPlanner.Step(new Vector3(200, 0, 0), Origin, FollowerState.Follow, FollowDistances.Near, 0f, FollowMemory.None, FollowTunables.Default with { StopRatio = stopRatio }));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    [InlineData(float.NaN)]
    public void A_run_ratio_not_above_one_is_refused(float runRatio)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FollowPlanner.Step(new Vector3(200, 0, 0), Origin, FollowerState.Follow, FollowDistances.Near, 0f, FollowMemory.None, FollowTunables.Default with { RunRatio = runRatio }));
    }
}

[Collection("PlayerProgression")]
public class Garden121WiringTests : IDisposable
{
    public Garden121WiringTests()
    {
        PlayerExperience.Current.Clear();
        PlayerPerks.Current.Clear();
    }

    public void Dispose()
    {
        PlayerExperience.Current.Clear();
        PlayerPerks.Current.Clear();
    }

    [Fact]
    public void Gallery_samples_still_fill_in_when_nothing_live_is_available()
    {
        Assert.True(PipBoyTabPlan.UseSamples(samplesEnabled: true, hasLiveStatus: false));
        var tabs = PipBoyTabPlan.Tabs(PipBoyTabPlan.UseSamples(true, false), hasInventory: false, hasQuestLog: false, hasStats: false);

        Assert.Equal(5, tabs.Count);
        Assert.Equal(PipBoyTab.Stats, tabs[0]);
    }

    [Fact]
    public void Melee_vats_keeps_the_interaction_default_while_ranged_weapons_widen_range()
    {
        const float activate = 2.5f;
        Assert.Equal(activate, VatsActivationRange.ForWeapon(false, 4096, activate));
        Assert.True(VatsActivationRange.ForWeapon(true, 4096, activate) > activate);
    }

    [Fact]
    public void Closing_the_level_up_menu_mid_confirm_spends_nothing_and_releases_the_progression()
    {
        PlayerExperience.Current.Add(50_000);
        using var progression = new BrowseProgression();
        var points = progression.Snapshot.PerkPoints;
        var session = LevelUpSession.TryOpen(progression, false, false)!;
        var closes = 0;
        session.Closed += (_, _) => closes++;
        var discards = 0;
        session.Discarded += () => discards++;
        session.Chart.Select("attr0");
        session.Handle(MenuInputAction.Accept);
        Assert.True(session.Chart.IsConfirming);

        session.Discard();
        PlayerExperience.Current.Add(1);

        Assert.True(session.IsClosed);
        Assert.False(session.Chart.IsConfirming);
        Assert.Equal(0, closes);
        Assert.Equal(1, discards);
        Assert.Equal(points, progression.Snapshot.PerkPoints);
        Assert.Equal(5, progression.Snapshot.Chart.Attributes[0]);
        Assert.False(session.Handle(MenuInputAction.Accept));
    }

    [Fact]
    public void Applying_a_save_hydrates_progress_without_a_gain_signal()
    {
        var gained = false;
        void OnGained(long _) => gained = true;
        PlayerExperience.Current.Gained += OnGained;
        try
        {
            PlayerExperience.Current.Clear();
            using (var progression = new BrowseProgression())
            {
                PlayerExperience.Current.Add(50_000);
                gained = false;
                var level = progression.Snapshot.Level;
                var sections = PlayerExperience.Current.Sections();
                PlayerExperience.Current.Clear();
                using var reloaded = new BrowseProgression();
                PlayerExperience.Current.Apply(sections);
                Assert.False(gained);
                Assert.Equal(level, reloaded.Snapshot.Level);
            }
        }
        finally
        {
            PlayerExperience.Current.Gained -= OnGained;
        }
    }

    [Fact]
    public void A_loaded_save_at_a_higher_level_is_not_announced_as_a_gain()
    {
        Assert.False(LevelUpWatcher.ShouldAnnounce(3, false, 9));
        Assert.True(LevelUpWatcher.ShouldAnnounce(3, true, 9));
        Assert.False(LevelUpWatcher.ShouldAnnounce(9, true, 9));
    }

    [Fact]
    public void Progression_refresh_runs_after_xp_is_marked_gained()
    {
        var order = new List<string>();
        PlayerExperience.Current.Clear();
        void OnGained(long _) => order.Add("gained");
        PlayerExperience.Current.Gained += OnGained;
        using var progression = new BrowseProgression();
        progression.Changed += () => order.Add("changed");
        try
        {
            PlayerExperience.Current.Add(50_000);
            Assert.Equal(new[] { "gained", "changed" }, order);
        }
        finally
        {
            PlayerExperience.Current.Gained -= OnGained;
        }
    }

    [Fact]
    public void A_confirmed_choice_in_one_session_does_not_leak_into_a_fresh_one_or_a_disposed_service()
    {
        PlayerExperience.Current.Add(50_000);
        var first = new BrowseProgression();
        var session = LevelUpSession.TryOpen(first, false, false)!;
        session.Chart.Select("attr0");
        session.Handle(MenuInputAction.Accept);
        session.Handle(MenuInputAction.Accept);
        session.Discard();
        var spent = PlayerExperience.Current.Spent[0];
        var raised = 0;
        first.Changed += () => raised++;
        first.Dispose();

        PlayerExperience.Current.SpendAttribute(1);
        using var second = new BrowseProgression();

        Assert.Equal(1, spent);
        Assert.Equal(0, raised);
        Assert.Equal(6, second.Snapshot.Chart.Attributes[0]);
        Assert.Equal(6, second.Snapshot.Chart.Attributes[1]);
        Assert.Equal(PlayerExperience.Current.Level - 3, second.Snapshot.PerkPoints);
    }
}

public sealed class LevelUpArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(
        Encoding.UTF8.GetBytes("$LEVEL\tLEVEL\n$POINT AVAILABLE\tPOINT AVAILABLE\n$POINTS AVAILABLE\tPOINTS AVAILABLE\n$STRENGTH\tSTRENGTH\n$ACCEPT\tACCEPT\n$Choose\tCHOOSE\n$CLOSE\tCLOSE\n$PREV PERK\tPREV PERK\n$NEXT PERK\tNEXT PERK\n$ConfirmPerkSelect\tCONFIRM\n$PerksLowReqs\tLOW REQS\n"));

    private static PerkChartEntry Attribute(int column, int rank, bool available = false) =>
        new("attr" + column, "Attr" + column, PerkChartKind.Attribute, column, rank, 10, [new PerkRankInfo("a")], available);

    private static PerkChartEntry Perk(string id, int column, int row, int rank, int max, bool available = false) =>
        new(id, id, PerkChartKind.Perk, column, rank, max, Enumerable.Range(0, max).Select(i => new PerkRankInfo("rank" + (i + 1), 0, (column, row))).ToArray(), available);

    private static LevelUpState State(IReadOnlyList<PerkChartEntry> entries, string? selected = null, int points = 1, int viewed = 1, bool confirming = false, bool error = false, int level = 12) =>
        new(entries, selected, level, points, 0.5, true, confirming, viewed, error);

    [Fact]
    public void Attributes_sit_in_row_zero_and_perks_in_the_row_of_their_attribute_requirement()
    {
        Assert.Equal(new LevelUpCell(0, 3), LevelUpArt.CellOf(Attribute(3, 5)));
        Assert.Equal(new LevelUpCell(4, 2), LevelUpArt.CellOf(Perk("p", 2, 4, 0, 1)));
    }

    [Fact]
    public void An_entry_without_a_column_or_a_row_has_no_cell()
    {
        var noColumn = new PerkChartEntry("x", "x", PerkChartKind.Perk, null, 0, 1, [new PerkRankInfo("d", 0, (0, 3))], false);
        var noRow = new PerkChartEntry("y", "y", PerkChartKind.Perk, 1, 0, 1, [new PerkRankInfo("d")], false);
        var tooDeep = Perk("z", 1, LevelUpArt.Rows, 0, 1);

        Assert.Null(LevelUpArt.CellOf(noColumn));
        Assert.Null(LevelUpArt.CellOf(noRow));
        Assert.Null(LevelUpArt.CellOf(tooDeep));
        Assert.Null(LevelUpArt.CellOf(Attribute(LevelUpArt.Columns, 1)));
    }

    [Fact]
    public void The_chart_is_only_placed_when_every_entry_has_its_own_cell()
    {
        Assert.True(LevelUpArt.CanPlace([Attribute(0, 1), Perk("a", 0, 1, 0, 1)]));
        Assert.False(LevelUpArt.CanPlace([Perk("a", 0, 1, 0, 1), Perk("b", 0, 1, 0, 1)]));
        Assert.False(LevelUpArt.CanPlace([Attribute(0, 1), new PerkChartEntry("n", "n", PerkChartKind.Perk, null, 0, 1, [new PerkRankInfo("d")], false)]));
    }

    [Fact]
    public void Only_entries_with_their_own_cell_reach_the_art_so_a_perk_off_the_chart_never_hides_it()
    {
        var onChart = Perk("a", 0, 1, 1, 1);
        var duplicate = Perk("b", 0, 1, 1, 1);
        var offChart = new PerkChartEntry("n", "n", PerkChartKind.Perk, null, 1, 1, [new PerkRankInfo("d")], false);

        var placed = LevelUpArt.Placed([Attribute(0, 1), onChart, duplicate, offChart]);

        Assert.Equal(new[] { "attr0", "a" }, placed.Select(e => e.Id).ToArray());
        Assert.True(LevelUpArt.CanPlace(placed));
    }

    [Fact]
    public void The_template_list_has_the_three_stars_the_special_star_and_one_frame_per_cell()
    {
        var templates = LevelUpArt.Templates().ToList();

        Assert.Equal(4 + LevelUpArt.Rows * LevelUpArt.Columns, templates.Count);
        Assert.Equal(0, templates.Single(t => t.Name == LevelUpArt.StarEmpty).Frame);
        Assert.Equal(1, templates.Single(t => t.Name == LevelUpArt.StarFull).Frame);
        Assert.Equal(2, templates.Single(t => t.Name == LevelUpArt.StarAvailable).Frame);
        Assert.Equal("SPECIALStar", templates.Single(t => t.Name == LevelUpArt.SpecialStar).Symbol);
        var cell = templates.Single(t => t.Name == LevelUpArt.CellTemplate(2, 5));
        Assert.Equal(LevelUpArt.CellPath(2, 5), cell.Path);
        Assert.Equal(1, cell.Frame);
        Assert.NotNull(cell.Omit);
        Assert.Contains("border", cell.Omit);
    }

    [Fact]
    public void The_required_paths_sit_under_the_menu_root()
    {
        Assert.All(LevelUpArt.Required, path => Assert.StartsWith("Menu_mc/", path));
        Assert.Contains(LevelUpArt.HintBar, LevelUpArt.Required);
    }

    [Theory]
    [InlineData(0, 1, 5, true, 1, "levelup_star_full")]
    [InlineData(1, 1, 5, true, 1, "levelup_star_available")]
    [InlineData(1, 1, 5, true, 0, "levelup_star_empty")]
    [InlineData(1, 1, 5, false, 1, "levelup_star_empty")]
    [InlineData(2, 1, 5, true, 1, "levelup_star_empty")]
    public void A_star_is_full_below_the_rank_available_at_the_rank_when_it_can_be_taken_else_empty(int index, int rank, int max, bool available, int points, string expected) =>
        Assert.Equal(expected, LevelUpArt.StarTemplate(index, Perk("p", 0, 1, rank, max, available), points));

    [Fact]
    public void Viewing_another_rank_fills_the_stars_below_the_viewed_rank()
    {
        var perk = Perk("p", 0, 1, 1, 4, true);

        Assert.Equal(LevelUpArt.StarFull, LevelUpArt.ViewedStarTemplate(2, perk, 1, 3));
        Assert.Equal(LevelUpArt.StarEmpty, LevelUpArt.ViewedStarTemplate(3, perk, 1, 3));
        Assert.Equal(LevelUpArt.StarAvailable, LevelUpArt.ViewedStarTemplate(1, perk, 1, 2));
    }

    [Fact]
    public void Grid_stars_show_for_multi_rank_perks_and_for_a_single_rank_perk_only_once_taken()
    {
        Assert.True(LevelUpArt.CellStarsShown(Perk("a", 0, 1, 0, 3)));
        Assert.False(LevelUpArt.CellStarsShown(Perk("b", 0, 1, 0, 1)));
        Assert.True(LevelUpArt.CellStarsShown(Perk("c", 0, 1, 1, 1)));
    }

    [Fact]
    public void Header_stars_are_one_per_attribute_point_capped_at_ten_and_centred()
    {
        var b = LevelUpArt.Build(State([Attribute(0, 14), Attribute(1, 3)]), 0, Words, false);

        var strength = b.Sprites.Where(s => s.Parent == LevelUpArt.Header + "/STRStars_mc").ToList();
        var perception = b.Sprites.Where(s => s.Parent == LevelUpArt.Header + "/PERStars_mc").ToList();
        Assert.Equal(10, strength.Count);
        Assert.All(strength, s => Assert.Equal(LevelUpArt.SpecialStar, s.Template));
        Assert.Equal(LevelUpArt.HeaderStarsLeft(10), strength[0].X, 6);
        Assert.Equal(-(9 * 17.5 + 15) / 2, strength[0].X, 6);
        Assert.Equal(strength[0].X + 9 * 17.5, strength[9].X, 6);
        Assert.Equal(3, perception.Count);
    }

    [Fact]
    public void The_header_names_come_from_the_translation_table_for_both_text_and_shadow()
    {
        var b = LevelUpArt.Build(State([Attribute(0, 1)]), 0, Words, false);

        Assert.Equal("STRENGTH", b.Text[LevelUpArt.Header + "/STR_tf"]);
        Assert.Equal("STRENGTH", b.Text[LevelUpArt.Header + "/STRShadow_tf"]);
        Assert.Equal(14, b.Text.Keys.Count(k => k.StartsWith(LevelUpArt.Header + "/")));
    }

    [Fact]
    public void The_level_text_follows_the_level_key_shows_available_points_and_the_fill_follows_the_xp_fraction()
    {
        var spent = LevelUpArt.Build(State([Attribute(0, 1)], points: 0, level: 12), 0, Words, false);
        Assert.Equal("LEVEL 12", spent.Text[LevelUpArt.XpText]);
        Assert.Equal(0.5, spent.FillX[LevelUpArt.XpFill]);
        Assert.DoesNotContain(LevelUpArt.XpFill, spent.Hide);

        var single = LevelUpArt.Build(State([Attribute(0, 1)], points: 1, level: 12), 0, Words, false);
        Assert.Equal("LEVEL 12  1 POINT AVAILABLE", single.Text[LevelUpArt.XpText]);
        var ready = LevelUpArt.Build(State([Attribute(0, 1)], points: 2, level: 12), 0, Words, false);
        Assert.Equal("LEVEL 12  2 POINTS AVAILABLE", ready.Text[LevelUpArt.XpText]);
        var localized = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$LEVEL\tSTUFE\n$POINT AVAILABLE\tPUNKT VERFUEGBAR\n$POINTS AVAILABLE\tPUNKTE VERFUEGBAR\n"));
        Assert.Equal("STUFE 12  1 PUNKT VERFUEGBAR", LevelUpArt.LevelText(12, 1, localized));
        Assert.Equal("STUFE 12  2 PUNKTE VERFUEGBAR", LevelUpArt.LevelText(12, 2, localized));
    }

    [Fact]
    public void The_fill_is_hidden_at_the_level_cap_or_with_no_progress()
    {
        var capped = LevelUpArt.Build(State([Attribute(0, 1)]) with { ShowXp = false }, 0, Words, false);
        var empty = LevelUpArt.Build(State([Attribute(0, 1)]) with { XpFraction = 0 }, 0, Words, false);

        Assert.Contains(LevelUpArt.XpFill, capped.Hide);
        Assert.DoesNotContain(LevelUpArt.XpFill, capped.FillX.Keys);
        Assert.Contains(LevelUpArt.XpFill, empty.Hide);
    }

    [Fact]
    public void The_perk_info_names_the_selection_in_capitals_and_reads_the_viewed_rank()
    {
        var perk = Perk("Gunslinger", 1, 2, 0, 3, true);

        var b = LevelUpArt.Build(State([perk], "Gunslinger", viewed: 2), 0, Words, false);

        Assert.Equal("GUNSLINGER", b.Text[LevelUpArt.InfoName]);
        Assert.Equal("rank2", b.Text[LevelUpArt.InfoDescription]);
        Assert.Equal(3, b.Sprites.Count(s => s.Parent == LevelUpArt.InfoStars));
        Assert.All(b.Sprites.Where(s => s.Parent == LevelUpArt.InfoStars), s => Assert.Equal(LevelUpArt.InfoStarScale, s.Scale));
    }

    [Fact]
    public void The_info_stars_are_absent_for_a_single_rank_perk_and_for_no_selection()
    {
        var single = LevelUpArt.Build(State([Perk("a", 0, 1, 0, 1, true)], "a"), 0, Words, false);
        var none = LevelUpArt.Build(State([Perk("a", 0, 1, 0, 1, true)]), 0, Words, false);

        Assert.DoesNotContain(single.Sprites, s => s.Parent == LevelUpArt.InfoStars);
        Assert.Equal(string.Empty, none.Text[LevelUpArt.InfoName]);
        Assert.Equal(string.Empty, none.Text[LevelUpArt.InfoDescription]);
    }

    [Fact]
    public void The_confirm_line_is_the_confirm_key_while_confirming_and_the_low_requirements_key_during_the_error()
    {
        var perk = Perk("a", 0, 1, 0, 2, false);

        var confirming = LevelUpArt.Build(State([perk], "a", confirming: true), 0, Words, false);
        var failed = LevelUpArt.Build(State([perk], "a", error: true), 0, Words, false);
        var idle = LevelUpArt.Build(State([perk], "a"), 0, Words, false);

        Assert.Equal("CONFIRM", confirming.Text[LevelUpArt.InfoConfirm]);
        Assert.Contains(LevelUpArt.InfoReqs, confirming.Hide);
        Assert.Equal("LOW REQS", failed.Text[LevelUpArt.InfoConfirm]);
        Assert.Contains(LevelUpArt.InfoReqs, failed.Hide);
        Assert.Equal(string.Empty, idle.Text[LevelUpArt.InfoConfirm]);
        Assert.Contains(LevelUpArt.InfoConfirm, idle.Hide);
        Assert.Contains(LevelUpArt.InfoReqs, idle.Show);
    }

    [Fact]
    public void Info_stars_center_and_info_panel_flips_above_bottom_rows()
    {
        var perk = Perk("p", 0, 1, 0, 3, true);
        var b = LevelUpArt.Build(State([perk], "p", points: 1, viewed: 1), 0, Words, false);
        var stars = b.Sprites.Where(s => s.Parent == LevelUpArt.InfoStars).OrderBy(s => s.X).ToList();
        Assert.Equal(LevelUpArt.InfoStarsLeft(3), stars[0].X, 6);
        Assert.DoesNotContain(b.Sprites, s => s.Parent == LevelUpArt.StarPath(1, 0));

        var upper = LevelUpArt.InfoPlace(0, 800);
        var lower = LevelUpArt.InfoPlace(0, 200);
        Assert.Equal(LevelUpArt.InfoUpperY - LevelUpArt.InfoBaseY, upper.Ty, 6);
        Assert.Equal(LevelUpArt.InfoLowerY - LevelUpArt.InfoBaseHeight - LevelUpArt.InfoBaseY, lower.Ty, 6);
    }

    [Fact]
    public void Owned_and_available_cells_are_hollowed_and_replaced_by_their_second_frame()
    {
        var entries = new[] { Attribute(0, 5), Perk("owned", 1, 2, 1, 1), Perk("open", 2, 3, 0, 2, true), Perk("locked", 3, 4, 0, 1) };

        var b = LevelUpArt.Build(State(entries, points: 1), 0, Words, false);

        Assert.Contains(LevelUpArt.CellPath(0, 0), b.Hollow);
        Assert.Contains(LevelUpArt.CellPath(2, 1), b.Hollow);
        Assert.Contains(LevelUpArt.CellPath(3, 2), b.Hollow);
        Assert.DoesNotContain(LevelUpArt.CellPath(4, 3), b.Hollow);
        var clone = b.Sprites.Single(s => s.Parent == LevelUpArt.CellPath(2, 1));
        Assert.Equal(LevelUpArt.CellTemplate(2, 1), clone.Template);
        Assert.Equal((0.0, 0.0), (clone.X, clone.Y));
        Assert.Equal(LevelUpArt.LockedCellAlpha, b.Alpha[LevelUpArt.CellPath(4, 3)], 6);
        Assert.DoesNotContain(LevelUpArt.CellPath(0, 0), b.Alpha.Keys);
        Assert.DoesNotContain(LevelUpArt.CellPath(2, 1), b.Alpha.Keys);
        Assert.DoesNotContain(LevelUpArt.CellPath(3, 2), b.Alpha.Keys);

        var unlocked = LevelUpArt.Build(State([Attribute(3, 5), Perk("met", 3, 4, 0, 1, false)], points: 0), 0, Words, false);
        Assert.DoesNotContain(LevelUpArt.CellPath(4, 3), unlocked.Alpha.Keys);
    }

    [Fact]
    public void An_available_perk_with_no_points_left_stays_on_its_first_frame()
    {
        var b = LevelUpArt.Build(State([Perk("open", 2, 3, 0, 2, true)], points: 0), 0, Words, false);

        Assert.DoesNotContain(LevelUpArt.CellPath(3, 2), b.Hollow);
    }

    [Fact]
    public void Grid_cell_stars_are_cloned_under_the_star_holder_forty_apart_and_never_empty()
    {
        var b = LevelUpArt.Build(State([Perk("p", 1, 2, 1, 3, true)], points: 1), 0, Words, false);

        var stars = b.Sprites.Where(s => s.Parent == LevelUpArt.StarPath(2, 1)).OrderBy(s => s.X).ToList();
        Assert.Equal(new[] { LevelUpArt.StarFull, LevelUpArt.StarAvailable }, stars.Select(s => s.Template).ToArray());
        Assert.Equal(new[] { 0.0, 40.0 }, stars.Select(s => s.X).ToArray());
    }

    [Fact]
    public void The_grid_opens_at_the_native_scale_relative_to_the_design_scale()
    {
        var b = LevelUpArt.Build(State([Attribute(0, 1)]), -120, Words, false);

        var place = b.Place[LevelUpArt.Grid];
        Assert.Equal(0.625 / 0.6623382568359375, place.Scale, 9);
        Assert.Equal(0, place.Tx);
        Assert.Equal(-120, place.Ty);
    }

    [Fact]
    public void The_selection_rect_is_shown_only_over_a_placed_selection()
    {
        var entries = new[] { Attribute(0, 1) };

        Assert.Contains(LevelUpArt.Selection, LevelUpArt.Build(State(entries, "attr0"), 0, Words, false).Show);
        Assert.Contains(LevelUpArt.Selection, LevelUpArt.Build(State(entries), 0, Words, false).Hide);
    }

    [Fact]
    public void The_selection_rect_moves_by_the_grid_local_gap_at_the_design_scale()
    {
        var place = LevelUpArt.SelectionPlace(300, 500, 100, 200);

        Assert.Equal(1, place.Scale);
        Assert.Equal(200 * LevelUpArt.DesignScale, place.Tx, 9);
        Assert.Equal(300 * LevelUpArt.DesignScale, place.Ty, 9);
    }

    [Fact]
    public void The_pan_limit_is_the_chart_height_at_the_open_scale_less_the_screen()
    {
        Assert.Equal(-(1321.5 + 1726) * 0.625 + 720, LevelUpArt.MinY, 6);
        Assert.Equal(0, LevelUpArt.MaxY);
    }

    [Fact]
    public void Selecting_the_first_row_pans_to_the_top_and_the_last_row_to_the_bottom()
    {
        Assert.Equal(LevelUpArt.MaxY, LevelUpArt.Pan(-500, 300, 0));
        Assert.Equal(LevelUpArt.MinY, LevelUpArt.Pan(-500, 300, LevelUpArt.Rows - 1));
    }

    [Fact]
    public void A_selection_inside_the_band_leaves_the_pan_alone()
    {
        Assert.Equal(-300, LevelUpArt.Pan(-300, 600, 5));
    }

    [Fact]
    public void A_selection_below_the_band_pans_up_and_above_it_pans_down_within_the_limits()
    {
        var below = LevelUpArt.Pan(0, 1000, 5);
        var above = LevelUpArt.Pan(-1000, 100, 5);

        Assert.True(below < 0);
        Assert.InRange(below, LevelUpArt.MinY, LevelUpArt.MaxY);
        Assert.True(above > -1000);
        Assert.InRange(above, LevelUpArt.MinY, LevelUpArt.MaxY);
        Assert.Equal(LevelUpArt.MaxY, LevelUpArt.Pan(-20, -400, 5));
    }

    [Fact]
    public void Arrow_keys_move_to_the_nearest_cell_in_that_direction_and_stop_at_the_edge()
    {
        var entries = new[] { Attribute(1, 1), Attribute(2, 1), Perk("below", 1, 1, 0, 1), Perk("far", 1, 4, 0, 1), Perk("deep", 2, 6, 0, 1) };

        Assert.Equal("attr2", LevelUpArt.Neighbour(entries, "attr1", MenuInputAction.Right));
        Assert.Equal("below", LevelUpArt.Neighbour(entries, "attr1", MenuInputAction.Down));
        Assert.Equal("attr1", LevelUpArt.Neighbour(entries, "below", MenuInputAction.Up));
        Assert.Equal("far", LevelUpArt.Neighbour(entries, "below", MenuInputAction.Down));
        Assert.Equal("below", LevelUpArt.Neighbour(entries, "far", MenuInputAction.Up));
        Assert.Equal("deep", LevelUpArt.Neighbour(entries, "attr2", MenuInputAction.Down));
        Assert.Null(LevelUpArt.Neighbour(entries, "far", MenuInputAction.Down));
        Assert.Null(LevelUpArt.Neighbour(entries, "attr1", MenuInputAction.Left));
        Assert.Null(LevelUpArt.Neighbour(entries, "below", MenuInputAction.Right));
        Assert.Null(LevelUpArt.Neighbour(entries, "attr1", MenuInputAction.Accept));
        Assert.Null(LevelUpArt.Neighbour(entries, null, MenuInputAction.Down));
    }

    [Fact]
    public void Arrow_keys_skip_empty_cells_along_a_row_to_the_next_perk()
    {
        var entries = new[] { Attribute(0, 1), Attribute(4, 1), Perk("left", 0, 3, 0, 1), Perk("right", 4, 3, 0, 1) };

        Assert.Equal("right", LevelUpArt.Neighbour(entries, "left", MenuInputAction.Right));
        Assert.Equal("left", LevelUpArt.Neighbour(entries, "right", MenuInputAction.Left));
    }

    [Fact]
    public void The_bar_offers_choose_with_the_points_close_and_the_rank_buttons_for_a_multi_rank_perk()
    {
        var perk = Perk("p", 0, 1, 0, 3, true);

        var hints = LevelUpArt.Hints(State([perk], "p", points: 2, viewed: 1), Words);

        Assert.Equal(new[] { (MenuInputAction.Accept, "CHOOSE (2)"), (MenuInputAction.Back, "CLOSE"), (MenuInputAction.TabNext, "NEXT PERK") }, hints.Select(h => (h.Action, h.Label)).ToArray());
    }

    [Fact]
    public void The_bar_shows_accept_while_confirming_and_drops_the_rank_buttons()
    {
        var hints = LevelUpArt.Hints(State([Perk("p", 0, 1, 0, 3, true)], "p", confirming: true), Words);

        Assert.Equal(new[] { (MenuInputAction.Accept, "ACCEPT"), (MenuInputAction.Back, "CLOSE") }, hints.Select(h => (h.Action, h.Label)).ToArray());
    }

    [Fact]
    public void The_bar_has_no_accept_without_points_or_availability_and_never_carries_the_available_only_toggle()
    {
        var locked = LevelUpArt.Hints(State([Perk("p", 0, 1, 0, 1)], "p", points: 1), Words);
        var broke = LevelUpArt.Hints(State([Perk("p", 0, 1, 0, 1, true)], "p", points: 0), Words);

        Assert.Equal(new[] { MenuInputAction.Back }, locked.Select(h => h.Action).ToArray());
        Assert.Equal(new[] { MenuInputAction.Back }, broke.Select(h => h.Action).ToArray());
        Assert.DoesNotContain(locked, h => h.Action is MenuInputAction.Compare or MenuInputAction.Favourite);
    }

    [Fact]
    public void The_previous_rank_button_appears_once_a_later_rank_is_viewed()
    {
        var hints = LevelUpArt.Hints(State([Perk("p", 0, 1, 0, 3, true)], "p", viewed: 3), Words);

        Assert.Contains(hints, h => h.Action == MenuInputAction.TabPrev && h.Label == "PREV PERK");
        Assert.DoesNotContain(hints, h => h.Action == MenuInputAction.TabNext);
    }

    [Fact]
    public void The_bar_is_bound_to_the_hint_bar_clip()
    {
        var b = LevelUpArt.Build(State([Attribute(0, 1)], "attr0"), 0, Words, false);

        Assert.Contains(b.HintBars, bar => bar.Path == LevelUpArt.HintBar && bar.Hints.Any(h => h.Text == "CLOSE"));
    }
}

public class MovementTypeSpeedsTests
{
    const string Id = "03580D:Fallout4.esm";

    static readonly string[] SchemaPaths =
    {
        @"MOVT\ForwardWalk", @"MOVT\ForwardRun", @"MOVT\ForwardSprint",
        @"MOVT\BackWalk", @"MOVT\BackRun", @"MOVT\BackSprint",
        @"MOVT\LeftWalk", @"MOVT\LeftRun", @"MOVT\LeftSprint",
        @"MOVT\RightWalk", @"MOVT\RightRun", @"MOVT\RightSprint",
    };

    static readonly string[] SchemaValues = { "80.1", "370", "500", "71.93", "260", "0", "80.09", "370", "0", "79.75", "370", "0" };

    static readonly MovementTypeSpeeds Fallback = new(
        new MovementRow(1f, 2f, 3f), new MovementRow(4f, 5f, 0f), new MovementRow(6f, 7f, 0f), new MovementRow(8f, 9f, 10f));

    static FakeRecordReader Reader(string editorId = "NPC_Default_MT")
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Id, "MOVT", editorId);
        for (var i = 0; i < SchemaPaths.Length; i++)
            record.Scalars[SchemaPaths[i]] = SchemaValues[i];
        return reader;
    }

    [Fact]
    public void The_twelve_paths_are_the_radicle_schema_paths_in_row_order()
    {
        Assert.Equal(SchemaPaths, MovementTypeSpeeds.All.ToArray());
    }

    [Fact]
    public void The_vanilla_slots_are_the_five_movement_type_records_with_the_vanilla_rows()
    {
        Assert.Equal(
            new[] { "NPC_Default_MT", "NPC_Sneaking", "NPC_Swimming_MT", "NPC_Sighted_MT", "PowerArmor_Player_Default_MT" },
            VanillaMovementSlots.All.Select(slot => slot.EditorId));
        Assert.Equal(new MovementTypeSpeeds(
            new MovementRow(80.1f, 370f, 500f), new MovementRow(71.93f, 260f, 0f), new MovementRow(80.09f, 370f, 0f), new MovementRow(79.75f, 370f, 0f)),
            VanillaMovementSlots.Default.Units);
        Assert.Equal(new MovementTypeSpeeds(
            new MovementRow(90f, 205f, 388.5f), new MovementRow(90f, 205f, 0f), new MovementRow(90f, 205f, 0f), new MovementRow(90f, 205f, 0f)),
            VanillaMovementSlots.Sneak.Units);
        Assert.Equal(new MovementTypeSpeeds(
            new MovementRow(80.1f, 370f, 500f), new MovementRow(71.93f, 205.25f, 0f), new MovementRow(80.09f, 370f, 0f), new MovementRow(79.75f, 370f, 0f)),
            VanillaMovementSlots.Swim.Units);
        Assert.Equal(new MovementTypeSpeeds(
            new MovementRow(100.76f, 200f, 350f), new MovementRow(100.76f, 200f, 0f), new MovementRow(100.76f, 200f, 0f), new MovementRow(100.76f, 200f, 0f)),
            VanillaMovementSlots.Sighted.Units);
        Assert.Equal(new MovementTypeSpeeds(
            new MovementRow(112.48f, 311.66f, 497.06f), new MovementRow(112.48f, 311.66f, 0f), new MovementRow(112.48f, 311.66f, 0f), new MovementRow(112.48f, 311.66f, 0f)),
            VanillaMovementSlots.PowerArmor.Units);
    }

    [Fact]
    public void Every_field_comes_from_the_record_and_a_zero_sprint_is_kept()
    {
        var log = new List<string>();
        var read = MovementTypeSpeeds.Read(Reader(), "NPC_Default_MT", Fallback, log.Add);
        Assert.Equal(new MovementRow(80.1f, 370f, 500f), read.Forward);
        Assert.Equal(new MovementRow(71.93f, 260f, 0f), read.Back);
        Assert.Equal(new MovementRow(80.09f, 370f, 0f), read.Left);
        Assert.Equal(new MovementRow(79.75f, 370f, 0f), read.Right);
        Assert.Empty(log);
    }

    [Fact]
    public void An_absent_or_unreadable_field_falls_back_alone_and_is_logged_once()
    {
        var reader = Reader();
        var record = reader.Records[Id];
        record.Scalars.Remove(@"MOVT\LeftRun");
        record.Scalars[@"MOVT\BackWalk"] = "not a number";
        record.Scalars[@"MOVT\RightSprint"] = "NaN";
        record.Scalars[@"MOVT\ForwardWalk"] = "-80.1";
        var log = new List<string>();
        var read = MovementTypeSpeeds.Read(reader, "NPC_Default_MT", Fallback, log.Add);
        Assert.Equal(new MovementRow(4f, 260f, 0f), read.Back);
        Assert.Equal(new MovementRow(80.09f, 7f, 0f), read.Left);
        Assert.Equal(new MovementRow(79.75f, 370f, 10f), read.Right);
        Assert.Equal(new MovementRow(1f, 370f, 500f), read.Forward);
        var line = Assert.Single(log);
        Assert.Contains("4 of 12", line);
    }

    [Fact]
    public void A_missing_record_returns_the_fallback_and_is_logged_once()
    {
        var log = new List<string>();
        var read = MovementTypeSpeeds.Read(Reader("Other_MT"), "NPC_Default_MT", Fallback, log.Add);
        Assert.Equal(Fallback, read);
        Assert.Single(log);
    }

    [Fact]
    public void A_record_of_another_signature_is_not_read()
    {
        var reader = new FakeRecordReader();
        reader.Add(Id, "GMST", "NPC_Default_MT");
        Assert.Equal(Fallback, MovementTypeSpeeds.Read(reader, "NPC_Default_MT", Fallback));
    }

    [Fact]
    public void A_record_with_no_speed_data_falls_back_for_all_twelve_values()
    {
        var reader = new FakeRecordReader();
        reader.Add(Id, "MOVT", "NPC_Default_MT");
        var log = new List<string>();
        Assert.Equal(Fallback, MovementTypeSpeeds.Read(reader, "NPC_Default_MT", Fallback, log.Add));
        Assert.Contains("12 of 12", Assert.Single(log));
    }

    [Fact]
    public void Read_all_reads_five_slots_and_leaves_each_slot_partial_fallback_alone()
    {
        var reader = Reader();
        foreach (var (formId, editorId) in new (string FormId, string EditorId)[]
        {
            ("03580F:Fallout4.esm", "NPC_Swimming_MT"),
            ("035810:Fallout4.esm", "NPC_Sighted_MT"),
            ("035811:Fallout4.esm", "PowerArmor_Player_Default_MT"),
        })
        {
            var record = reader.Add(formId, "MOVT", editorId);
            for (var i = 0; i < SchemaPaths.Length; i++)
                record.Scalars[SchemaPaths[i]] = SchemaValues[i];
        }
        var sneaking = reader.Add("03580E:Fallout4.esm", "MOVT", "NPC_Sneaking");
        for (var i = 0; i < SchemaPaths.Length; i++)
            sneaking.Scalars[SchemaPaths[i]] = SchemaValues[i];
        sneaking.Scalars.Remove(@"MOVT\ForwardWalk");
        var log = new List<string>();
        var units = VanillaMovementSlots.ReadAll(reader, log.Add);
        Assert.Equal(new MovementRow(80.1f, 370f, 500f), units.Default.Forward);
        Assert.Equal(90f, units.Sneak.Forward.Walk);
        Assert.Equal(370f, units.Sneak.Forward.Run);
        Assert.Contains("1 of 12", Assert.Single(log));
    }

    [Fact]
    public void Read_all_uses_builtin_rows_when_a_slot_record_is_missing()
    {
        var reader = Reader("NPC_Sneaking");
        var log = new List<string>();
        var units = VanillaMovementSlots.ReadAll(reader, log.Add);
        Assert.Equal(VanillaMovementSlots.Default.Units, units.Default);
        Assert.Equal(VanillaMovementSlots.Swim.Units, units.Swim);
        Assert.Equal(VanillaMovementSlots.Sighted.Units, units.Sighted);
        Assert.Equal(VanillaMovementSlots.PowerArmor.Units, units.PowerArmor);
        Assert.Equal(4, log.Count);
    }
}

public class MovementVanillaTests
{
    private const float UnitsPerMeter = (float)WorldScale.UnitsPerMeter;

    [Fact]
    public void The_mode_selects_swim_then_sneak_then_sighted_then_power_armor_then_default()
    {
        static MovementSpeeds Units(float value)
        {
            var directional = new DirectionalSpeeds(value, value, value);
            return new MovementSpeeds(directional, directional, directional, directional);
        }

        var set = new MovementSet(Units(1f), Units(2f), Units(3f), Units(4f), Units(5f));
        Assert.Equal(Units(3f), set.ForStance(true, true, true, true));
        Assert.Equal(Units(2f), set.ForStance(false, true, true, true));
        Assert.Equal(Units(4f), set.ForStance(false, false, true, true));
        Assert.Equal(Units(5f), set.ForStance(false, false, false, true));
        Assert.Equal(Units(1f), set.ForStance(false, false, false, false));
    }

    [Fact]
    public void Read_returns_scaled_speeds_from_a_fake_reader()
    {
        var reader = new FakeRecordReader();
        var ids = new[]
        {
            "03580D:Fallout4.esm", "03580E:Fallout4.esm", "03580F:Fallout4.esm", "035810:Fallout4.esm", "035811:Fallout4.esm",
        };
        for (var i = 0; i < VanillaMovementSlots.All.Count; i++)
        {
            var record = reader.Add(ids[i], "MOVT", VanillaMovementSlots.All[i].EditorId);
            foreach (var path in MovementTypeSpeeds.All)
                record.Scalars[path] = "120";
        }

        var set = VanillaMovement.Read(reader);
        Assert.Equal(120f / UnitsPerMeter, set.Default.Forward.Walk, 5);
    }

    [Fact]
    public void Read_on_vanilla_slot_values_matches_the_builtin_table()
    {
        var reader = new FakeRecordReader();
        var ids = new[]
        {
            "03580D:Fallout4.esm", "03580E:Fallout4.esm", "03580F:Fallout4.esm", "035810:Fallout4.esm", "035811:Fallout4.esm",
        };
        for (var i = 0; i < VanillaMovementSlots.All.Count; i++)
        {
            var slot = VanillaMovementSlots.All[i];
            var record = reader.Add(ids[i], "MOVT", slot.EditorId);
            var units = slot.Units;
            record.Scalars[MovementTypeSpeeds.ForwardWalk] = units.Forward.Walk.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.ForwardRun] = units.Forward.Run.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.ForwardSprint] = units.Forward.Sprint.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.BackWalk] = units.Back.Walk.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.BackRun] = units.Back.Run.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.BackSprint] = units.Back.Sprint.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.LeftWalk] = units.Left.Walk.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.LeftRun] = units.Left.Run.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.LeftSprint] = units.Left.Sprint.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.RightWalk] = units.Right.Walk.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.RightRun] = units.Right.Run.ToString(CultureInfo.InvariantCulture);
            record.Scalars[MovementTypeSpeeds.RightSprint] = units.Right.Sprint.ToString(CultureInfo.InvariantCulture);
        }

        var set = VanillaMovement.Read(reader);
        Assert.Equal(VanillaMovement.Table, set);
    }
}

public sealed class NpcAnimationFallbackTests
{
    [Fact]
    public void AttachedLocomotionIsNotAFallback()
    {
        var report = NpcAnimationFallback.Classify("idle.hkx", true, true, true, true, false);
        Assert.Equal(NpcAnimationState.Locomotion, report.State);
        Assert.Empty(report.Reasons);
    }

    [Theory]
    [InlineData("idle.hkx", true, false, false, true, NpcAnimationState.IdleOnly, "the clip set has no walk or run clip")]
    [InlineData("idle.hkx", true, true, false, true, NpcAnimationState.IdleOnly, "no walk or run clip is converted")]
    [InlineData("a/idle.hkx", false, true, true, false, NpcAnimationState.BindPose, "idle clip a/idle.hkx is not converted")]
    public void A_single_missing_piece_picks_the_fallback_and_names_why(string idle, bool idleConverted, bool hasWalk, bool walkConverted, bool idlePlayer, NpcAnimationState state, string reason)
    {
        var report = NpcAnimationFallback.Classify(idle, idleConverted, hasWalk, walkConverted, false, idlePlayer);
        Assert.Equal(state, report.State);
        Assert.Equal([reason], report.Reasons);
    }

    [Fact]
    public void NoIdleAtAllStandsInTheBindPoseWithBothReasons()
    {
        var report = NpcAnimationFallback.Classify(null, false, false, false, false, false);
        Assert.Equal(NpcAnimationState.BindPose, report.State);
        Assert.Equal(["no idle clip is named for this actor", "the clip set has no walk or run clip"], report.Reasons);
    }

    [Fact]
    public void TheLedgerCountsStatesAndReasonsAndResets()
    {
        NpcAnimationLedger.Reset();
        NpcAnimationLedger.Record(NpcAnimationFallback.Classify("i", true, true, true, true, false));
        NpcAnimationLedger.Record(NpcAnimationFallback.Classify("i", true, false, false, false, true));
        NpcAnimationLedger.Record(NpcAnimationFallback.Classify("i", true, false, false, false, true));
        NpcAnimationLedger.Record(NpcAnimationFallback.Classify(null, false, true, true, false, false));

        Assert.Equal(1, NpcAnimationLedger.Count(NpcAnimationState.Locomotion));
        Assert.Equal(3, NpcAnimationLedger.Fallbacks);
        Assert.Contains("idleOnly=2 bindPose=1", NpcAnimationLedger.Summary());
        Assert.Contains("2x the clip set has no walk or run clip", NpcAnimationLedger.Summary());
        NpcAnimationLedger.Reset();
        Assert.Equal(0, NpcAnimationLedger.Fallbacks);
    }
}

public class NpcClipRolesTests
{
    private const string Human = "meshes/actors/character/characterassets/skeleton.hkx";

    [Fact]
    public void HumanSkeletonsGetTheLocomotionGaitTableAndTheMoodTurnTable()
    {
        var sources = NpcClipRoles.BehaviorsFor(Human.ToUpperInvariant(), Human);

        Assert.Equal(2, sources.Count);
        Assert.Equal("meshes/actors/character/behaviors/locomotion_8wayblend.hkx", sources[0].Entry);
        Assert.True(sources[0].Mood);
        Assert.Equal("animations/1hm", sources[0].Directory);
        Assert.Equal(new[] { "walk", "run" }, sources[0].Roles);
        Assert.Equal(NpcClipRoles.HumanRoot + "/behaviors/mtbehavior.hkx", sources[1].Entry);
        Assert.True(sources[1].Mood);
        Assert.False(sources[1].Supplement);
        Assert.Equal(new[] { NpcClipRoles.TurnLeftRole, NpcClipRoles.TurnRightRole }, sources[1].Roles);
    }

    [Fact]
    public void ARobotSkeletonGetsOnlyTheSupplementBehaviorAndAnUnknownSkeletonGetsNothing()
    {
        var robot = Assert.Single(NpcClipRoles.BehaviorsFor(NpcClipRoles.RobotSkeletonEntry, Human));

        Assert.Equal(NpcClipRoles.RobotRoot + "/behaviors/handybehavior.hkx", robot.Entry);
        Assert.Equal(string.Empty, robot.Directory);
        Assert.True(robot.Supplement);
        Assert.False(robot.Mood);
        Assert.Equal(new[] { "walk", "run", NpcClipRoles.TurnLeftRole, NpcClipRoles.TurnRightRole }, robot.Roles);
        Assert.Empty(NpcClipRoles.BehaviorsFor("meshes/actors/other/characterassets/skeleton.hkx", Human));
    }

    [Theory]
    [InlineData(NpcClipRoles.DogSkeletonEntry, "dogmeatdefault.hkx")]
    [InlineData(NpcClipRoles.SuperMutantSkeletonEntry, "supermutantbehavior.hkx")]
    [InlineData(NpcClipRoles.GhoulSkeletonEntry, "rootbehavior.hkx")]
    [InlineData(NpcClipRoles.ProtectronSkeletonEntry, "protectronwrappingbehavior.hkx")]
    public void CommonCreatureSkeletonsGetASupplementBehaviorTable(string skeleton, string behaviorFile)
    {
        var source = Assert.Single(NpcClipRoles.BehaviorsFor(skeleton.ToUpperInvariant(), Human));
        Assert.True(source.Supplement);
        Assert.EndsWith(behaviorFile, source.Entry, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { "walk", "run", NpcClipRoles.TurnLeftRole, NpcClipRoles.TurnRightRole }, source.Roles);
    }

    [Fact]
    public void SupplementRolesTakeTheFirstClipPerRoleAndNameTheirArchiveEntry()
    {
        string[] animations = ["Animations\\Idle", "Animations\\TurnLeft", "Animations\\TurnLeft", "Animations\\TurnLeft180"];

        var (role, entry) = Assert.Single(NpcClipRoles.SupplementRoles(animations, NpcClipRoles.RobotRoot));

        Assert.Equal(NpcClipRoles.TurnLeftRole, role);
        Assert.Equal("meshes/actors/robot/animations/turnleft.hkx", entry);
    }

    [Fact]
    public void AnEntryIsTheRootPlusTheLowercasedExtensionlessName()
    {
        Assert.Equal("meshes/actors/robot/animations/turnleft.hkx", NpcClipRoles.Entry("Animations\\TurnLeft.HKX", NpcClipRoles.RobotRoot + "/"));
        Assert.Equal("meshes/actors/character/animations/1hm/walk.hkx", NpcClipRoles.Entry("/animations/1hm/Walk.hkx", NpcClipRoles.HumanRoot));
    }

    [Fact]
    public void AnEntryIsClaimedOncePerSkeletonAndAnotherSkeletonClaimsItAgain()
    {
        var ledger = new RetryLedger();

        Assert.True(ledger.HasUnclaimed(Human, ["a.hkx", "b.hkx"]));
        Assert.Equal(new[] { "a.hkx", "b.hkx" }, ledger.Claim(Human, ["a.hkx", "b.hkx"]));
        Assert.Empty(ledger.Claim(Human, ["A.HKX"]));
        Assert.False(ledger.HasUnclaimed(Human, ["A.hkx", "b.hkx"]));
        Assert.True(ledger.HasUnclaimed(NpcClipRoles.RobotSkeletonEntry, ["a.hkx"]));
        Assert.Equal(new[] { "a.hkx" }, ledger.Claim(NpcClipRoles.RobotSkeletonEntry, ["a.hkx"]));
    }
}

public sealed class NpcHeadPartsTests
{
    private const string PluginName = "HeadPartsTest.esp";

    [Fact]
    public void FemaleNpcWithoutFaceGenNifResolvesHdptHeadPartsExtraPartsAndRaceDefaults()
    {
        WithFixture((env, ids) =>
        {
            var npc = env.Winner(ids.FemaleFull)!.Value;
            var visual = env.NpcVisual(npc, 1, 0);

            var resolved = NpcHeadParts.ResolveEntries(env, npc, visual, 1, 0, _ => false);

            Assert.Equal(
                new[]
                {
                    "meshes/actors/character/characterassets/basefemalehead.nif",
                    "meshes/actors/character/characterassets/faceparts/femalemouthshadow.nif",
                    "meshes/actors/character/characterassets/faceparts/femaleeyes.nif",
                    "meshes/actors/character/characterassets/faceparts/femalelashes.nif",
                    "meshes/actors/character/characterassets/hair/female/customhair.nif",
                    "meshes/actors/character/characterassets/faceparts/femalemouth.nif",
                    "meshes/actors/character/characterassets/faceparts/femaleheadrear.nif",
                    "meshes/actors/character/characterassets/femalehands.nif",
                },
                resolved);
            Assert.DoesNotContain(resolved, p => p.Contains("male", StringComparison.OrdinalIgnoreCase) && !p.Contains("female", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(resolved, p => p.Contains("neckgore", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void FemaleNpcWithExistingFaceGenNifKeepsFaceGenWithoutDuplicatingHeadParts()
    {
        WithFixture((env, ids) =>
        {
            var npc = env.Winner(ids.FemaleFull)!.Value;
            var visual = env.NpcVisual(npc, 1, 0);

            var resolved = NpcHeadParts.ResolveEntries(
                env,
                npc,
                visual,
                1,
                0,
                entry => entry.Contains("facegeom/", StringComparison.OrdinalIgnoreCase));

            Assert.Equal(
                new[]
                {
                    "meshes/actors/character/facegendata/facegeom/headpartstest.esp/00000900.nif",
                    "meshes/actors/character/characterassets/femalehands.nif",
                },
                resolved);
        });
    }

    [Fact]
    public void TemplatedFemaleNpcWithoutFaceGenResolvesTraitsTemplateHeadParts()
    {
        WithFixture((env, ids) =>
        {
            var npc = env.Winner(ids.FemaleTemplated)!.Value;
            var visual = env.NpcVisual(npc, 1, 0);

            var resolved = NpcHeadParts.ResolveEntries(env, npc, visual, 1, 0, _ => false);

            Assert.Contains("meshes/actors/character/characterassets/basefemalehead.nif", resolved);
            Assert.Contains("meshes/actors/character/characterassets/hair/female/customhair.nif", resolved);
            Assert.DoesNotContain("meshes/actors/character/characterassets/hair/female/hairlong01.nif", resolved);
            Assert.Contains("meshes/actors/character/characterassets/faceparts/femaleeyes.nif", resolved);
            Assert.Contains("meshes/actors/character/characterassets/femalehands.nif", resolved);
        });
    }

    [Fact]
    public void FemaleNpcWithPartialPnamFillsMissingTypesFromFemaleRaceDefaults()
    {
        WithFixture((env, ids) =>
        {
            var npc = env.Winner(ids.FemalePartial)!.Value;
            var visual = env.NpcVisual(npc, 1, 0);

            var resolved = NpcHeadParts.ResolveEntries(env, npc, visual, 1, 0, _ => false);

            Assert.Contains("meshes/actors/character/characterassets/hair/female/customhair.nif", resolved);
            Assert.DoesNotContain("meshes/actors/character/characterassets/hair/female/hairlong01.nif", resolved);
            Assert.Contains("meshes/actors/character/characterassets/basefemalehead.nif", resolved);
            Assert.Contains("meshes/actors/character/characterassets/faceparts/femaleeyes.nif", resolved);
            Assert.Contains("meshes/actors/character/characterassets/faceparts/femalemouth.nif", resolved);
            Assert.Contains("meshes/actors/character/characterassets/faceparts/femaleheadrear.nif", resolved);
            Assert.DoesNotContain(resolved, p => p.Contains("basemalehead", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Theory]
    [InlineData(@"Actors\Character\CharacterAssets\BaseFemaleHead.nif", "meshes/actors/character/characterassets/basefemalehead.nif")]
    [InlineData(@"/meshes/actors/character/characterassets/femaleeyes.nif", "meshes/actors/character/characterassets/femaleeyes.nif")]
    [InlineData("", "")]
    public void NormalizeMeshEntryCanonicalizesRelativePaths(string raw, string expected) =>
        Assert.Equal(expected, NpcHeadParts.NormalizeMeshEntry(raw));

    [Theory]
    [InlineData("Actors\\Character\\Hair\\Ramp.dds", "textures/Actors/Character/Hair/Ramp.dds")]
    [InlineData("Textures\\Hair\\Ramp.DDS", "Textures/Hair/Ramp.DDS")]
    [InlineData("\\\\server\\share\\ramp.dds", "textures/server/share/ramp.dds")]
    [InlineData("data\\\\server\\ramp.dds", "textures/data//server/ramp.dds")]
    [InlineData("C:\\ramp.dds", "")]
    [InlineData("textures/../../ramp.dds", "")]
    [InlineData("materials/hair.bgsm", "")]
    [InlineData("", "")]
    public void AssetTexturePathAllowsOnlyRelativeDdsAssets(string raw, string expected) =>
        Assert.Equal(expected, NpcHeadParts.AssetTexturePath(raw));

    [Theory]
    [InlineData("meshes/actors/character/characterassets/basefemalehead.nif", true)]
    [InlineData("", false)]
    [InlineData("C:/evil.nif", false)]
    [InlineData("meshes/../secret.nif", false)]
    public void IsSafeEntryRejectsEmptyRootedAndTraversalPaths(string entry, bool expected) =>
        Assert.Equal(expected, NpcHeadParts.IsSafeEntry(entry));

    [Fact]
    public void ResolveDisplayNameReturnsNpcFullNameAndFollowsBaseDataTemplate()
    {
        WithFixture((env, ids) =>
        {
            Assert.Equal("Nora", NpcHeadParts.ResolveDisplayName(env, null, ids.FemaleFull));
            Assert.Equal("Nora", NpcHeadParts.ResolveDisplayName(env, null, ids.FemaleTemplated));
            Assert.Null(NpcHeadParts.ResolveDisplayName(env, null, ids.FemalePartial));
            Assert.Null(NpcHeadParts.ResolveDisplayName(env, null, new FormKey(PluginName, 0xFFFF)));
        });
    }

    [Fact]
    public void ResolveHairTintReadsHclfColorFormCnamAndFollowsTraitsTemplate()
    {
        WithFixture((env, ids) =>
        {
            var doorway = RadicleCharGenRecordDoorway.Create(env, null);
            var direct = NpcHeadParts.ResolveHairTint(doorway, ids.FemaleFull);
            Assert.NotNull(direct);
            Assert.Equal(4, direct!.Length);
            Assert.Equal(0x4Au / 255f, direct[0], 4);
            Assert.Equal(0x2Cu / 255f, direct[1], 4);
            Assert.Equal(0x18u / 255f, direct[2], 4);
            Assert.Equal(1f, direct[3], 4);

            var templated = NpcHeadParts.ResolveHairTint(doorway, ids.FemaleTemplated);
            Assert.NotNull(templated);
            Assert.Equal(direct, templated);

            Assert.Null(NpcHeadParts.ResolveHairTint(doorway, ids.FemalePartial));
        });
    }

    private static float[]? TestHairRamp(float row) => [row, 0.25f, 0.5f, 1f];

    [Fact]
    public void RemappedHairColourComesFromTheRampTheGameSupplies()
    {
        WithFixture((env, ids) =>
        {
            var npc = env.Winner(ids.MaleRemapped)!.Value;
            var row = env.NpcFaceGen(npc, 1, 0).HairColor!.RemappingIndex;

            Assert.Equal(TestHairRamp(row), NpcHeadParts.ResolveHairTint(RadicleCharGenRecordDoorway.Create(env, null, TestHairRamp), ids.MaleRemapped));
            Assert.Null(NpcHeadParts.ResolveHairTint(RadicleCharGenRecordDoorway.Create(env, null), ids.MaleRemapped));
        });
    }

    [Fact]
    public void HairTintFromColorFormReturnsNullForZeroRgbNonRemappedColor()
    {
        var zero = new ColorForm(new FormKey(PluginName, 0x999), "ZeroHair", 0x1u, 0u, new byte[] { 0, 0, 0, 0 }, 0f);
        Assert.Null(NpcHeadParts.HairTintFromColorForm(zero, TestHairRamp));

        var valid = new ColorForm(new FormKey(PluginName, 0x99A), "BrownHair", 0x1u, 0u, new byte[] { 74, 44, 24, 255 }, 0f);
        var tint = NpcHeadParts.HairTintFromColorForm(valid, TestHairRamp);
        Assert.NotNull(tint);
        Assert.Equal(74f / 255f, tint![0], 4);
    }

    [Fact]
    public void ResolveDisplayNameReturnsFullNameForActivatorsFurnitureContainersDoorsAndItems()
    {
        WithFixture((env, ids) =>
        {
            Assert.Equal("Shaun", NpcHeadParts.ResolveDisplayName(env, null, ids.BabyActivator));
            Assert.Equal("Crib", NpcHeadParts.ResolveDisplayName(env, null, ids.FurnitureRecord));
            Assert.Equal("Footlocker", NpcHeadParts.ResolveDisplayName(env, null, ids.ContainerRecord));
            Assert.Equal("Front Door", NpcHeadParts.ResolveDisplayName(env, null, ids.DoorRecord));
            Assert.Equal("Coffee Cup", NpcHeadParts.ResolveDisplayName(env, null, ids.MiscRecord));
        });
    }

    [Theory]
    [InlineData("MQ101BabyActivatorREF_0E27BF_Fallout4_esm", true)]
    [InlineData("Door01_000123_MyMod_esp", true)]
    [InlineData("LightPlugin_000123_CC_esl", true)]
    [InlineData("Shaun", false)]
    [InlineData("Codsworth", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsInternalNodeNameDetectsPluginSuffixedNames(string? name, bool expected) =>
        Assert.Equal(expected, NpcHeadParts.IsInternalNodeName(name));

    [Fact]
    public void FaceGenDecodeFailureFallsBackGracefullyForHairTintAndHeadEntries()
    {
        WithFixture((env, ids) =>
        {
            var nonNpc = env.Winner(ids.BabyActivator)!.Value;
            var visual = env.NpcVisual(env.Winner(ids.FemaleFull)!.Value, 1, 0);

            Assert.Null(NpcHeadParts.ResolveHairTint(RadicleCharGenRecordDoorway.Create(env, null), ids.BabyActivator));
            Assert.Empty(NpcHeadParts.ResolveFallbackHeadEntries(env, nonNpc, visual, 1, 0));

            var entries = NpcHeadParts.ResolveEntries(env, nonNpc, visual, 1, 0, _ => false);
            Assert.Equal(new[] { "meshes/actors/character/characterassets/femalehands.nif" }, entries);
        });
    }

    [Fact]
    public void TypedFaceGenCatalogPopulatesMorphRegionsExtrasAndDefaultHairColor()
    {
        using var file = PluginFile.Create("FaceGenCatalogTest.esp");
        file.SetNextFormId(0xA01);
        var hairClfm = file.CreateRawRecord("CLFM", 131);
        file.SetSubrecordBytes(hairClfm, "EDID", Z("HairChestnut"));
        file.SetSubrecordBytes(hairClfm, "CNAM", BitConverter.GetBytes(0.375f));
        file.SetSubrecordBytes(hairClfm, "FNAM", BitConverter.GetBytes(7u));

        file.SetNextFormId(0xA02);
        var lipClfm = file.CreateRawRecord("CLFM", 131);
        file.SetSubrecordBytes(lipClfm, "EDID", Z("LipRose"));
        file.SetSubrecordBytes(lipClfm, "CNAM", new byte[] { 200, 80, 95, 255 });
        file.SetSubrecordBytes(lipClfm, "FNAM", BitConverter.GetBytes(1u));

        file.SetNextFormId(0xA20);
        var race = file.CreateRawRecord("RACE", 131);
        var raceData = new byte[200];
        BitConverter.GetBytes(2u).CopyTo(raceData, 32);
        var hclf = new byte[8];
        BitConverter.GetBytes(lipClfm.LocalId).CopyTo(hclf, 0);
        BitConverter.GetBytes(hairClfm.LocalId).CopyTo(hclf, 4);
        var teti = new byte[4];
        BitConverter.GetBytes((ushort)7).CopyTo(teti, 0);
        BitConverter.GetBytes((ushort)1101).CopyTo(teti, 2);
        var ttec = new byte[14];
        BitConverter.GetBytes(lipClfm.LocalId).CopyTo(ttec, 0);
        BitConverter.GetBytes(0.85f).CopyTo(ttec, 4);
        BitConverter.GetBytes((ushort)3).CopyTo(ttec, 8);
        BitConverter.GetBytes(2u).CopyTo(ttec, 10);

        file.SetSubrecordBytes(race, "EDID", Z("HumanRace"));
        file.SetSubrecordBytes(race, "DATA", raceData);
        file.SetSubrecordBytes(race, "HCLF", hclf);
        file.SetSubrecordBytes(race, "NAM0", Array.Empty<byte>());
        file.SetSubrecordBytes(race, "FNAM", Array.Empty<byte>());
        file.SetSubrecordBytes(race, "TTGP", Z("Makeup"), 0);
        file.SetSubrecordBytes(race, "TETI", teti);
        file.SetSubrecordBytes(race, "TTGP", Z("Lipstick"), 1);
        file.SetSubrecordBytes(race, "TTET", Z(@"Actors\Character\TintMasks\Lipstick.dds"));
        file.SetSubrecordBytes(race, "TTEB", BitConverter.GetBytes(1u));
        file.SetSubrecordBytes(race, "TTEC", ttec);
        file.SetSubrecordBytes(race, "TTGE", BitConverter.GetBytes(2u));
        file.SetSubrecordBytes(race, "MPGN", Z("Nose"));
        file.SetSubrecordBytes(race, "MPPI", BitConverter.GetBytes(42u));
        file.SetSubrecordBytes(race, "MPPN", Z("Nose Bridge"));
        file.SetSubrecordBytes(race, "MPPM", Z("NoseBridgeHigh"));

        var directory = Directory.CreateTempSubdirectory("garden-facegen-catalog-");
        try
        {
            var path = Path.Combine(directory.FullName, "FaceGenCatalogTest.esp");
            file.Write(path);
            using var env = RadicleEnvironment.Load(new[] { path });
            var catalog = CharGenCatalog.FromTypedFaceGen(OpenCommonwealth.Services.Ui.Records.RadicleCharGenRecordDoorway.Create(env, null, TestHairRamp));

            var chestnut = Assert.Single(catalog.HairColors, c => c.Name == "HairChestnut");
            Assert.Equal((0.375f, 0.25f, 0.5f), (chestnut.R, chestnut.G, chestnut.B));
            Assert.Contains("Nose Bridge", catalog.TypesFor(FaceMorphRegion.Nose));
            Assert.Contains(catalog.ExtrasFor(CharGenExtraCategory.Makeup), e => e.Name == "Lipstick" && e.TintIndex == 1101);
            Assert.Contains(catalog.HairColors, c => c.Name == "HairChestnut");
            Assert.Contains(catalog.TintColors, c => c.Name == "LipRose");
            var lip = Assert.Single(catalog.TintColors, c => c.Name == "LipRose");
            Assert.Equal(200f / 255f, lip.R);
            Assert.Equal(80f / 255f, lip.G);
            Assert.Equal(95f / 255f, lip.B);
        }
        finally { directory.Delete(true); }
    }

    private sealed record FixtureIds(
        FormKey FemaleFull,
        FormKey FemaleTemplated,
        FormKey FemalePartial,
        FormKey MaleRemapped,
        FormKey BabyActivator,
        FormKey FurnitureRecord,
        FormKey ContainerRecord,
        FormKey DoorRecord,
        FormKey MiscRecord);

    private static void WithFixture(Action<RadicleEnvironment, FixtureIds> check)
    {
        using var file = PluginFile.Create(PluginName);

        var mouthShadow = AddHeadPart(file, 0x801, "MouthShadowFemale", 0, 0x04, @"Actors\Character\CharacterAssets\FaceParts\FemaleMouthShadow.nif");
        var femaleLashes = AddHeadPart(file, 0x802, "FemaleLashes", 0, 0x04, @"Actors\Character\CharacterAssets\FaceParts\FemaleLashes.nif");
        var femaleHairline = AddHeadPart(file, 0x803, "HairLong01Hairline", 0, 0x04, @"Actors\Character\CharacterAssets\Hair\Female\HairLong01_Hairline.nif");
        var femaleHead = AddHeadPart(file, 0x804, "FemaleHeadHuman", 1, 0x05, @"Actors\Character\CharacterAssets\BaseFemaleHead.nif", mouthShadow);
        var femaleEyes = AddHeadPart(file, 0x805, "FemaleEyes", 2, 0x05, @"Actors\Character\CharacterAssets\FaceParts\FemaleEyes.nif", femaleLashes);
        var femaleHair = AddHeadPart(file, 0x806, "HairFemale01", 3, 0x05, @"Actors\Character\CharacterAssets\Hair\Female\HairLong01.nif", femaleHairline);
        var femaleMouth = AddHeadPart(file, 0x807, "FemaleMouth", 8, 0x05, @"Actors\Character\CharacterAssets\FaceParts\FemaleMouth.nif");
        var femaleRear = AddHeadPart(file, 0x808, "FemaleHeadRear", 9, 0x35, @"Actors\Character\CharacterAssets\FaceParts\FemaleHeadRear.nif");
        var femaleNeckGore = AddHeadPart(file, 0x809, "FemaleNeckGore", 7, 0x05, @"Actors\Character\CharacterAssets\FemaleNeckGore.nif");
        var maleHead = AddHeadPart(file, 0x80A, "MaleHeadHuman", 1, 0x03, @"Actors\Character\CharacterAssets\BaseMaleHead.nif");
        var customFemaleHair = AddHeadPart(file, 0x80B, "CustomFemaleHair", 3, 0x05, @"Actors\Character\CharacterAssets\Hair\Female\CustomHair.nif");

        file.SetNextFormId(0x820);
        var handsAddon = file.CreateRawRecord("ARMA", 131);
        file.SetSubrecordBytes(handsAddon, "EDID", Z("NakedHands"));
        file.SetSubrecordBytes(handsAddon, "BOD2", BitConverter.GetBytes(0x30u));
        file.SetSubrecordBytes(handsAddon, "RNAM", BitConverter.GetBytes(0x840u));
        file.SetSubrecordBytes(handsAddon, "MOD2", Z(@"Actors\Character\CharacterAssets\MaleHands.nif"));
        file.SetSubrecordBytes(handsAddon, "MOD3", Z(@"Actors\Character\CharacterAssets\FemaleHands.nif"));

        file.SetNextFormId(0x821);
        var headAddon = file.CreateRawRecord("ARMA", 131);
        file.SetSubrecordBytes(headAddon, "EDID", Z("NakedHead"));
        file.SetSubrecordBytes(headAddon, "BOD2", BitConverter.GetBytes(0x4u));
        file.SetSubrecordBytes(headAddon, "RNAM", BitConverter.GetBytes(0x840u));
        file.SetSubrecordBytes(headAddon, "MOD2", Z(@"Actors\Character\CharacterAssets\MaleHead.nif"));
        file.SetSubrecordBytes(headAddon, "MOD3", Z(@"Actors\Character\CharacterAssets\FemaleHead.nif"));

        file.SetNextFormId(0x830);
        var skin = file.CreateRawRecord("ARMO", 131);
        file.SetSubrecordBytes(skin, "EDID", Z("SkinNaked"));
        file.SetSubrecordBytes(skin, "BOD2", BitConverter.GetBytes(0x8u));
        AddLinkPair(file, skin, handsAddon.LocalId, 0);
        AddLinkPair(file, skin, headAddon.LocalId, 1);

        file.SetNextFormId(0x840);
        var race = file.CreateRawRecord("RACE", 131);
        var raceData = new byte[200];
        BitConverter.GetBytes(0x2u).CopyTo(raceData, 32);
        file.SetSubrecordBytes(race, "EDID", Z("HumanRace"));
        file.SetSubrecordBytes(race, "DATA", raceData);
        file.SetSubrecordBytes(race, "WNAM", BitConverter.GetBytes(skin.LocalId));
        file.SetSubrecordBytes(race, "MNAM", Array.Empty<byte>());
        file.SetSubrecordBytes(race, "ANAM", Z(@"Actors\Character\CharacterAssets\Skeleton.nif"));
        file.SetSubrecordBytes(race, "FNAM", Array.Empty<byte>());
        file.SetSubrecordBytes(race, "ANAM", Z(@"Actors\Character\CharacterAssets\Skeleton.nif"), 1);

        var raceHeads = new[] { maleHead, femaleHead, femaleEyes, femaleMouth, femaleRear, femaleHair, femaleNeckGore };
        for (int i = 0; i < raceHeads.Length; i++)
            SetRepeatedLink(file, race, "HEAD", raceHeads[i].LocalId, i);

        file.SetNextFormId(0x850);
        var hairColor = file.CreateRawRecord("CLFM", 131);
        file.SetSubrecordBytes(hairColor, "EDID", Z("HairColorChestnut"));
        file.SetSubrecordBytes(hairColor, "CNAM", new byte[] { 0x4A, 0x2C, 0x18, 0x00 });

        file.SetNextFormId(0x851);
        var remappedHairColor = file.CreateRawRecord("CLFM", 131);
        file.SetSubrecordBytes(remappedHairColor, "EDID", Z("HairColor11WarmBlack"));
        file.SetSubrecordBytes(remappedHairColor, "CNAM", BitConverter.GetBytes(0.675f));
        file.SetSubrecordBytes(remappedHairColor, "FNAM", BitConverter.GetBytes(0x03u));

        var femaleFull = AddNpc(file, 0x900, "SpouseFemale", female: true, templateFlags: 0, templateId: 0, race.LocalId,
            fullName: "Nora", hairColorId: hairColor.LocalId, femaleHead, femaleEyes, customFemaleHair);
        var femaleTemplated = AddNpc(file, 0x901, "SpouseCorpseFemale", female: true, templateFlags: 0x81, templateId: femaleFull.LocalId, race.LocalId,
            fullName: null, hairColorId: 0);
        var femalePartial = AddNpc(file, 0x902, "PartialFemale", female: true, templateFlags: 0, templateId: 0, race.LocalId,
            fullName: null, hairColorId: 0, customFemaleHair);
        var maleRemapped = AddNpc(file, 0x903, "PlayerMalePrewar", female: false, templateFlags: 0, templateId: 0, race.LocalId,
            fullName: "Nate", hairColorId: remappedHairColor.LocalId, maleHead);

        var babyActivator = AddNamedRecord(file, "ACTI", 0x910, "MQ101BabyActivator", "Shaun");
        var furnitureRecord = AddNamedRecord(file, "FURN", 0x911, "PrewarCrib", "Crib");
        var containerRecord = AddNamedRecord(file, "CONT", 0x912, "PrewarFootlocker", "Footlocker");
        var doorRecord = AddNamedRecord(file, "DOOR", 0x913, "SanctuaryFrontDoor", "Front Door");
        var miscRecord = AddNamedRecord(file, "MISC", 0x914, "CoffeeCup01", "Coffee Cup");

        var directory = Directory.CreateTempSubdirectory("garden-npc-heads-");
        try
        {
            var path = Path.Combine(directory.FullName, PluginName);
            file.Write(path);
            using var env = RadicleEnvironment.Load(new[] { path });
            check(env, new FixtureIds(femaleFull, femaleTemplated, femalePartial, maleRemapped,
                babyActivator, furnitureRecord, containerRecord, doorRecord, miscRecord));
        }
        finally { directory.Delete(true); }
    }

    private static FormKey AddHeadPart(PluginFile file, uint id, string editorId, uint type, byte flags, string model, params FormKey[] extraParts)
    {
        file.SetNextFormId(id);
        var hdpt = file.CreateRawRecord("HDPT", 131);
        file.SetSubrecordBytes(hdpt, "EDID", Z(editorId));
        file.SetSubrecordBytes(hdpt, "MODL", Z(model));
        file.SetSubrecordBytes(hdpt, "DATA", new[] { flags });
        file.SetSubrecordBytes(hdpt, "PNAM", BitConverter.GetBytes(type));
        for (int i = 0; i < extraParts.Length; i++)
            SetRepeatedLink(file, hdpt, "HNAM", extraParts[i].LocalId, i);
        return hdpt;
    }

    private static FormKey AddNpc(PluginFile file, uint id, string editorId, bool female, ushort templateFlags, uint templateId, uint raceId,
        string? fullName, uint hairColorId, params FormKey[] headParts)
    {
        file.SetNextFormId(id);
        var npc = file.CreateRawRecord("NPC_", 131);
        var acbs = new byte[20];
        if (female) BitConverter.GetBytes(1u).CopyTo(acbs, 0);
        BitConverter.GetBytes(templateFlags).CopyTo(acbs, 14);
        file.SetSubrecordBytes(npc, "EDID", Z(editorId));
        file.SetSubrecordBytes(npc, "ACBS", acbs);
        if (!string.IsNullOrEmpty(fullName)) file.SetSubrecordBytes(npc, "FULL", Z(fullName));
        file.SetSubrecordBytes(npc, "RNAM", BitConverter.GetBytes(raceId));
        if (templateId != 0) file.SetSubrecordBytes(npc, "TPLT", BitConverter.GetBytes(templateId));
        if (hairColorId != 0) file.SetSubrecordBytes(npc, "HCLF", BitConverter.GetBytes(hairColorId));
        for (int i = 0; i < headParts.Length; i++)
            SetRepeatedLink(file, npc, "PNAM", headParts[i].LocalId, i);
        return npc;
    }

    private static void AddLinkPair(PluginFile file, FormKey armo, uint armaId, int occurrence)
    {
        file.SetSubrecordBytes(armo, "INDX", new byte[] { 0, 0 }, occurrence);
        SetRepeatedLink(file, armo, "MODL", armaId, occurrence);
    }

    private static void SetRepeatedLink(PluginFile file, FormKey record, string sig, uint targetId, int occurrence) =>
        file.SetSubrecordBytes(record, sig, BitConverter.GetBytes(targetId), occurrence);

    private static FormKey AddNamedRecord(PluginFile file, string sig, uint id, string editorId, string fullName)
    {
        file.SetNextFormId(id);
        var record = file.CreateRawRecord(sig, 131);
        file.SetSubrecordBytes(record, "EDID", Z(editorId));
        file.SetSubrecordBytes(record, "FULL", Z(fullName));
        return record;
    }

    private static byte[] Z(string text) => Encoding.UTF8.GetBytes(text + "\0");
}

public class NpcBodyWeightsTests
{
    [Fact]
    public void WeightsComeFromTheRecordOrItsTraitsTemplateAndAreAbsentWithoutMwgt()
    {
        var directory = Directory.CreateTempSubdirectory("npc-mwgt");
        try
        {
            var path = Path.Combine(directory.FullName, "Weights.esp");
            using var file = PluginFile.Create("Weights.esp");
            file.SetNextFormId(0x800);
            var heavy = file.CreateRawRecord("NPC_", 131);
            file.SetSubrecordBytes(heavy, "ACBS", new byte[20]);
            var mwgt = new byte[12];
            BitConverter.GetBytes(0.1f).CopyTo(mwgt, 0);
            BitConverter.GetBytes(0.2f).CopyTo(mwgt, 4);
            BitConverter.GetBytes(0.7f).CopyTo(mwgt, 8);
            file.SetSubrecordBytes(heavy, "MWGT", mwgt);
            file.SetNextFormId(0x801);
            var templated = file.CreateRawRecord("NPC_", 131);
            var acbs = new byte[20];
            BitConverter.GetBytes((ushort)1).CopyTo(acbs, 14);
            file.SetSubrecordBytes(templated, "ACBS", acbs);
            file.SetSubrecordBytes(templated, "TPLT", BitConverter.GetBytes(0x800u));
            file.SetNextFormId(0x802);
            var plain = file.CreateRawRecord("NPC_", 131);
            file.SetSubrecordBytes(plain, "ACBS", new byte[20]);
            file.Write(path);

            using var env = RadicleEnvironment.Load(new[] { path });
            BodyWeights? Of(FormKey key) => RadicleBodyWeights.Read(env, env.Winner(key)!.Value) is { } raw
                ? BodyTriangleMath.Normalize(raw.Thin, raw.Muscular, raw.Large)
                : null;

            foreach (var key in new[] { heavy, templated })
            {
                var weights = Assert.NotNull(Of(key));
                Assert.Equal(0.1f, weights.Thin, 3);
                Assert.Equal(0.2f, weights.Muscular, 3);
                Assert.Equal(0.7f, weights.Large, 3);
            }
            Assert.Null(Of(plain));
        }
        finally { directory.Delete(true); }
    }
}

public class NpcInteractionTests
{
    const uint AllowPickpocket = 1u << 23;
    const uint AllowDialogue = 1u << 21;

    static NpcSnapshot Live(bool combat = false, bool sleeping = false, uint? race = AllowPickpocket | AllowDialogue, bool caught = false, bool enabled = true) =>
        new(true, enabled, combat, sleeping, () => true, race, caught);

    static NpcSnapshot Dead(bool items = true, bool combat = false, bool enabled = true) =>
        new(false, enabled, combat, false, () => items, null, false);

    sealed class Actors(ActorSetup? setup) : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => setup;
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u << 23, true)]
    [InlineData(1u << 21, false)]
    [InlineData(uint.MaxValue, true)]
    public void Only_the_race_allow_pickpocket_bit_allows_it(uint flags, bool expected)
    {
        Assert.Equal(expected, NpcInteraction.RaceAllowsPickpocket(flags));
    }

    [Fact]
    public void An_unknown_race_never_allows_pickpocket()
    {
        Assert.False(NpcInteraction.RaceAllowsPickpocket(null));
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u << 21, true)]
    [InlineData(1u << 23, false)]
    [InlineData(1u << 20, false)]
    [InlineData(1u << 22, false)]
    [InlineData(uint.MaxValue, true)]
    public void Only_the_race_allow_pc_dialogue_bit_allows_talk(uint flags, bool expected)
    {
        Assert.Equal(expected, NpcInteraction.RaceAllowsDialogue(flags));
    }

    [Fact]
    public void An_unreadable_race_still_allows_talk()
    {
        Assert.True(NpcInteraction.RaceAllowsDialogue(null));
    }

    [Fact]
    public void A_race_without_allow_pc_dialogue_refuses_talk_for_a_standing_player()
    {
        var creature = Live(race: AllowPickpocket);
        Assert.False(NpcInteraction.CanEngage(creature));
        Assert.Equal(NpcPromptKind.None, NpcInteraction.Prompt(creature, false));
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(creature, false));
    }

    [Fact]
    public void The_dialogue_bit_does_not_change_the_sneaking_pickpocket_route()
    {
        Assert.Equal(NpcRoute.Pickpocket, NpcInteraction.Route(Live(race: AllowPickpocket), true));
        Assert.Equal(NpcRoute.Pickpocket, NpcInteraction.Route(Live(race: AllowPickpocket | AllowDialogue), true));
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(Live(race: AllowDialogue), true));
    }

    [Fact]
    public void A_living_enabled_actor_not_in_combat_can_be_engaged()
    {
        Assert.True(NpcInteraction.CanEngage(Live()));
        Assert.Equal(NpcActivationRefusal.None, NpcInteraction.Refusal(Live()));
    }

    [Fact]
    public void An_actor_in_combat_refuses_talk_and_shows_no_prompt()
    {
        var snapshot = Live(combat: true);
        Assert.False(NpcInteraction.CanEngage(snapshot));
        Assert.Equal(NpcActivationRefusal.InCombat, NpcInteraction.Refusal(snapshot));
        Assert.Equal(NpcPromptKind.None, NpcInteraction.Prompt(snapshot, false));
        Assert.Equal(NpcPromptKind.None, NpcInteraction.Prompt(snapshot, true));
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(snapshot, true));
    }

    [Fact]
    public void A_sleeping_actor_is_not_refused_because_sleeping_passes_the_gate()
    {
        Assert.True(NpcInteraction.CanEngage(Live(sleeping: true)));
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(Live(sleeping: true), false));
    }

    [Fact]
    public void A_dead_or_disabled_actor_cannot_be_engaged()
    {
        Assert.False(NpcInteraction.CanEngage(Dead()));
        Assert.False(NpcInteraction.CanEngage(Live(enabled: false)));
        Assert.Equal(NpcPromptKind.None, NpcInteraction.Prompt(Live(enabled: false), false));
        Assert.Equal(NpcPromptKind.None, NpcInteraction.Prompt(Dead(enabled: false), false));
    }

    [Fact]
    public void A_dead_actor_prompts_search_or_empty_and_routes_to_loot_even_in_combat()
    {
        Assert.Equal(NpcPromptKind.Search, NpcInteraction.Prompt(Dead(items: true), false));
        Assert.Equal(NpcPromptKind.SearchEmpty, NpcInteraction.Prompt(Dead(items: false), false));
        Assert.Equal(NpcPromptKind.Search, NpcInteraction.Prompt(Dead(items: true), true));
        Assert.Equal(NpcRoute.Loot, NpcInteraction.Route(Dead(combat: true), true));
    }

    [Fact]
    public void A_standing_player_talks_to_a_living_actor()
    {
        Assert.Equal(NpcPromptKind.Talk, NpcInteraction.Prompt(Live(race: null), false));
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(Live(race: null), false));
    }

    [Fact]
    public void A_sneaking_player_pickpockets_only_when_the_race_allows_and_never_falls_back_to_talk()
    {
        Assert.Equal(NpcPromptKind.Pickpocket, NpcInteraction.Prompt(Live(), true));
        Assert.Equal(NpcRoute.Pickpocket, NpcInteraction.Route(Live(), true));
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(Live(race: 0), true));
        Assert.Equal(NpcPromptKind.None, NpcInteraction.Prompt(Live(race: 0), true));
    }

    [Fact]
    public void A_sneaking_player_talks_when_the_race_flags_are_unreadable_and_is_never_offered_pickpocket()
    {
        Assert.Equal(NpcPromptKind.Talk, NpcInteraction.Prompt(Live(race: null), true));
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(Live(race: null), true));
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u << 29, true)]
    [InlineData(1u << 28, false)]
    [InlineData(1u << 30, false)]
    [InlineData(uint.MaxValue, true)]
    public void Only_the_acbs_is_ghost_bit_marks_a_ghost(uint flags, bool expected)
    {
        Assert.Equal(expected, NpcInteraction.IsGhost(flags));
    }

    [Fact]
    public void A_sneaking_player_talks_to_a_ghost_and_is_never_offered_pickpocket()
    {
        var ghost = Live() with { Ghost = true };
        Assert.Equal(NpcPromptKind.Talk, NpcInteraction.Prompt(ghost, true));
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(ghost, true));
        Assert.True(NpcInteraction.Target(ghost).IsGhost);
        Assert.Equal(PickpocketOffer.NotOffered, PickpocketRules.Offer(NpcInteraction.Target(ghost), true));
        Assert.Equal(NpcRoute.Pickpocket, NpcInteraction.Route(Live(), true));
        Assert.Equal(PickpocketOffer.Open, PickpocketRules.Offer(NpcInteraction.Target(Live()), true));
    }

    [Fact]
    public void A_sneaking_player_talks_to_a_teammate_and_is_never_offered_pickpocket()
    {
        var teammate = Live() with { PlayerTeammate = true };
        Assert.Equal(NpcPromptKind.Talk, NpcInteraction.Prompt(teammate, true));
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(teammate, true));
        Assert.True(NpcInteraction.Target(teammate).IsPlayerTeammate);
        Assert.Equal(PickpocketOffer.NotOffered, PickpocketRules.Offer(NpcInteraction.Target(teammate), true));
        Assert.False(NpcInteraction.Target(Live()).IsPlayerTeammate);
        Assert.Equal(NpcRoute.Pickpocket, NpcInteraction.Route(Live(), true));
    }

    [Fact]
    public void A_teammate_still_talks_when_the_player_stands_and_a_dead_one_is_still_searched()
    {
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(Live() with { PlayerTeammate = true }, false));
        Assert.Equal(NpcRoute.Loot, NpcInteraction.Route(Dead() with { PlayerTeammate = true }, true));
    }

    [Fact]
    public void A_teammate_in_combat_is_still_refused()
    {
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(Live(combat: true) with { PlayerTeammate = true }, true));
    }

    [Fact]
    public void A_ghost_in_combat_is_still_refused()
    {
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(Live(combat: true) with { Ghost = true }, true));
    }

    [Fact]
    public void Engaging_never_reads_a_corpse_inventory()
    {
        var corpse = new NpcSnapshot(false, true, false, false, () => throw new InvalidOperationException());
        Assert.False(NpcInteraction.CanEngage(corpse));
    }

    [Fact]
    public void The_pickpocket_target_carries_life_race_and_the_already_caught_mark()
    {
        var open = NpcInteraction.Target(Live());
        Assert.Equal(NpcStates.NormalKnock, open.KnockState);
        Assert.True(open.RaceAllows);
        Assert.False(open.AlreadyCaught);
        Assert.Equal(PickpocketOffer.Open, PickpocketRules.Offer(open, true));
        Assert.Equal(PickpocketOffer.AlreadyCaught, PickpocketRules.Offer(NpcInteraction.Target(Live(caught: true)), true));
        Assert.Equal(PickpocketRules.DeadLifeState, NpcInteraction.Target(Dead()).LifeState);
        Assert.False(PickpocketRules.AllowsPickpocket(NpcInteraction.Target(Dead())));
    }

    [Fact]
    public void An_already_caught_actor_still_routes_to_pickpocket_so_the_refusal_text_shows()
    {
        Assert.Equal(NpcRoute.Pickpocket, NpcInteraction.Route(Live(caught: true), true));
    }

    [Fact]
    public void A_frozen_ledger_entry_decides_whether_a_corpse_has_items()
    {
        var ledger = new ContainerLedger();
        var records = new Actors(new ActorSetup("Vic", false, [new("00aa:a.esm", 2)]));
        Assert.True(ActorLoot.HasItems(records, ledger, "ref", "base"));
        ledger.Freeze("ref", new List<InventoryStack>());
        Assert.False(ActorLoot.HasItems(records, ledger, "ref", "base"));
    }

    [Fact]
    public void The_base_record_decides_when_nothing_is_frozen_and_unreadable_or_partial_counts_as_items()
    {
        var empty = new ActorSetup("Vic", false, []);
        Assert.False(ActorLoot.HasItems(new Actors(empty), new ContainerLedger(), "ref", "base"));
        Assert.False(ActorLoot.HasItems(new Actors(new ActorSetup("Vic", false, [new("00aa:a.esm", 0)])), new ContainerLedger(), "ref", "base"));
        Assert.True(ActorLoot.HasItems(new Actors(null), new ContainerLedger(), "ref", "base"));
        Assert.True(ActorLoot.HasItems(new Actors(empty with { Complete = false }), new ContainerLedger(), "ref", "base"));
    }

    [Fact]
    public void A_downed_essential_actor_refuses_talk_until_the_speak_flag_is_set()
    {
        var down = Live() with { EssentialDown = true };
        Assert.Equal(NpcLifeState.EssentialDown, NpcInteraction.Life(down));
        Assert.Equal(NpcActivationRefusal.EssentialDown, NpcInteraction.Refusal(down));
        Assert.False(NpcInteraction.CanEngage(down));
        Assert.Equal(NpcPromptKind.None, NpcInteraction.Prompt(down, false));
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(down, false));

        var talking = down with { CanSpeakToEssentialDown = true };
        Assert.Equal(NpcActivationRefusal.None, NpcInteraction.Refusal(talking));
        Assert.True(NpcInteraction.CanEngage(talking));
        Assert.Equal(NpcRoute.Talk, NpcInteraction.Route(talking, false));
    }

    [Fact]
    public void A_downed_essential_actor_in_combat_is_refused_only_for_being_down()
    {
        var down = Live(combat: true) with { EssentialDown = true };
        Assert.Equal(NpcActivationRefusal.EssentialDown, NpcInteraction.Refusal(down));
        Assert.Equal(NpcActivationRefusal.None, NpcInteraction.Refusal(down with { CanSpeakToEssentialDown = true }));
    }

    [Theory]
    [InlineData(NpcStates.NormalKnock, false)]
    [InlineData(NpcStates.DownKnock, false)]
    [InlineData(3, true)]
    [InlineData(6, true)]
    public void A_knocked_out_actor_in_combat_is_not_refused_but_cannot_be_talked_to(int knock, bool knockedOut)
    {
        var fighting = Live(combat: true) with { KnockState = knock };
        Assert.Equal(knockedOut ? NpcActivationRefusal.None : NpcActivationRefusal.InCombat, NpcInteraction.Refusal(fighting));

        var calm = Live() with { KnockState = knock };
        Assert.Equal(!knockedOut, NpcInteraction.CanEngage(calm));
        Assert.Equal(knockedOut ? NpcRoute.Refused : NpcRoute.Talk, NpcInteraction.Route(calm, false));
        Assert.Equal(NpcPromptKind.Talk, NpcInteraction.Prompt(calm, false));
    }

    [Fact]
    public void A_knocked_out_actor_can_still_be_pickpocketed_and_an_already_caught_one_opens_again()
    {
        var caught = Live(caught: true) with { KnockState = 3 };
        Assert.Equal(NpcRoute.Pickpocket, NpcInteraction.Route(caught, true));
        Assert.Equal(PickpocketOffer.Open, PickpocketRules.Offer(NpcInteraction.Target(caught), true));
        Assert.Equal(PickpocketOffer.AlreadyCaught, PickpocketRules.Offer(NpcInteraction.Target(Live(caught: true)), true));
    }

    [Fact]
    public void A_living_mount_has_the_unmodelled_prompt_and_no_pickpocket_or_talk()
    {
        var mount = Live() with { IsMount = true };
        Assert.True(NpcInteraction.Target(mount).IsMount);
        Assert.Equal(NpcPromptKind.Unmodelled, NpcInteraction.Prompt(mount, false));
        Assert.Equal(NpcRoute.Refused, NpcInteraction.Route(mount, true));
        Assert.Equal(PickpocketOffer.NotOffered, PickpocketRules.Offer(NpcInteraction.Target(mount), true));
    }

    [Fact]
    public void A_dead_mount_is_still_searched_because_the_dead_branch_comes_first()
    {
        var dead = Dead() with { IsMount = true };
        Assert.Equal(NpcRoute.Loot, NpcInteraction.Route(dead, false));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    public void The_composite_text_needs_a_rider_and_no_mount_flag(bool mount, bool rider, bool expected)
    {
        Assert.Equal(expected, NpcInteraction.IsComposite(Live() with { IsMount = mount, HasRider = rider }));
    }
}

public class NpcInteractionRulesTests
{
    static NpcPromptState Prompt(
        bool dead = false, bool items = true, bool mount = false, bool sneaking = false, bool allows = true,
        bool talkable = true, NpcLifeState life = NpcLifeState.Alive, bool canSpeakDown = false, bool teammate = false) =>
        new(dead, items, mount, sneaking, allows, talkable, life, canSpeakDown, teammate);

    static NpcActivationState Gate(
        NpcLifeState life = NpcLifeState.Alive, bool dead = false, bool combat = false, int knock = 0,
        NpcSitSleep sit = NpcSitSleep.Normal, bool canSpeakDown = false) =>
        new(life, dead, combat, knock, sit, canSpeakDown);

    [Theory]
    [InlineData(1, false, false, true)]
    [InlineData(1, true, false, false)]
    [InlineData(1, true, true, true)]
    [InlineData(0, false, false, false)]
    [InlineData(2, false, false, false)]
    public void Sneaking_is_the_sneak_stance_unless_swimming_outside_power_armor(int stance, bool swimming, bool armor, bool expected)
    {
        Assert.Equal(expected, NpcStates.IsSneaking(stance, swimming, armor));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(7, false)]
    [InlineData(3, true)]
    [InlineData(8, true)]
    public void Knocked_out_is_a_knock_state_that_is_neither_normal_nor_down(int knock, bool expected)
    {
        Assert.Equal(expected, NpcStates.KnockedOut(knock));
    }

    [Fact]
    public void A_dead_NPC_prompts_search_and_empty_only_without_items_never_steal()
    {
        Assert.Equal(NpcPromptKind.Search, NpcPromptRules.Choose(Prompt(dead: true, items: true)));
        Assert.Equal(NpcPromptKind.SearchEmpty, NpcPromptRules.Choose(Prompt(dead: true, items: false)));
        Assert.Equal(NpcPromptKind.Search, NpcPromptRules.Choose(Prompt(dead: true, items: true, sneaking: true)));
    }

    [Fact]
    public void A_sneaking_player_gets_pickpocket_or_nothing_never_talk()
    {
        Assert.Equal(NpcPromptKind.Pickpocket, NpcPromptRules.Choose(Prompt(sneaking: true, allows: true)));
        Assert.Equal(NpcPromptKind.None, NpcPromptRules.Choose(Prompt(sneaking: true, allows: false)));
    }

    [Fact]
    public void A_standing_player_gets_talk_only_for_a_talkable_NPC()
    {
        Assert.Equal(NpcPromptKind.Talk, NpcPromptRules.Choose(Prompt()));
        Assert.Equal(NpcPromptKind.None, NpcPromptRules.Choose(Prompt(talkable: false)));
    }

    [Theory]
    [InlineData(NpcLifeState.EssentialDown, false, NpcPromptKind.None)]
    [InlineData(NpcLifeState.EssentialDown, true, NpcPromptKind.Talk)]
    [InlineData(NpcLifeState.Bleedout, false, NpcPromptKind.Talk)]
    [InlineData(NpcLifeState.Unconscious, false, NpcPromptKind.Talk)]
    public void Talk_is_withheld_only_in_essential_down_without_the_speak_flag(NpcLifeState life, bool canSpeak, NpcPromptKind expected)
    {
        Assert.Equal(expected, NpcPromptRules.Choose(Prompt(life: life, canSpeakDown: canSpeak)));
    }

    [Fact]
    public void A_living_mount_is_not_modelled_but_a_dead_one_is_searched()
    {
        Assert.Equal(NpcPromptKind.Unmodelled, NpcPromptRules.Choose(Prompt(mount: true)));
        Assert.Equal(NpcPromptKind.Search, NpcPromptRules.Choose(Prompt(mount: true, dead: true)));
        Assert.Equal(NpcPromptKind.SearchEmpty, NpcPromptRules.Choose(Prompt(mount: true, dead: true, items: false)));
    }

    [Fact]
    public void A_player_teammate_gets_talk_even_while_sneaking()
    {
        Assert.Equal(NpcPromptKind.Talk, NpcPromptRules.Choose(Prompt(sneaking: true, teammate: true)));
        Assert.Equal(NpcPromptKind.Talk, NpcPromptRules.Choose(Prompt(sneaking: true, teammate: true, allows: false)));
        Assert.Equal(NpcPromptKind.None, NpcPromptRules.Choose(Prompt(sneaking: true, teammate: true, talkable: false)));
    }

    [Fact]
    public void An_ordinary_NPC_proceeds()
    {
        Assert.Equal(NpcActivationRefusal.None, NpcActivationGate.Check(Gate()));
    }

    [Theory]
    [InlineData(NpcLifeState.Unconscious, false, NpcActivationRefusal.Unconscious)]
    [InlineData(NpcLifeState.Unconscious, true, NpcActivationRefusal.None)]
    [InlineData(NpcLifeState.Reanimate, false, NpcActivationRefusal.Reanimate)]
    [InlineData(NpcLifeState.Bleedout, false, NpcActivationRefusal.None)]
    public void Life_state_refusals(NpcLifeState life, bool dead, NpcActivationRefusal expected)
    {
        Assert.Equal(expected, NpcActivationGate.Check(Gate(life: life, dead: dead)));
    }

    [Theory]
    [InlineData(0, NpcActivationRefusal.InCombat)]
    [InlineData(7, NpcActivationRefusal.InCombat)]
    [InlineData(3, NpcActivationRefusal.None)]
    public void An_NPC_in_combat_refuses_unless_knocked_out(int knock, NpcActivationRefusal expected)
    {
        Assert.Equal(expected, NpcActivationGate.Check(Gate(combat: true, knock: knock)));
    }

    [Fact]
    public void Essential_down_in_combat_is_not_refused_for_combat()
    {
        Assert.Equal(NpcActivationRefusal.None, NpcActivationGate.Check(Gate(NpcLifeState.EssentialDown, combat: true, canSpeakDown: true)));
        Assert.Equal(NpcActivationRefusal.EssentialDown, NpcActivationGate.Check(Gate(NpcLifeState.EssentialDown, combat: true)));
    }

    [Theory]
    [InlineData(NpcSitSleep.Normal, NpcActivationRefusal.None)]
    [InlineData(NpcSitSleep.IsSitting, NpcActivationRefusal.None)]
    [InlineData(NpcSitSleep.IsSleeping, NpcActivationRefusal.None)]
    [InlineData(NpcSitSleep.WantToSit, NpcActivationRefusal.SitSleepTransition)]
    [InlineData(NpcSitSleep.WaitingForSitAnim, NpcActivationRefusal.SitSleepTransition)]
    [InlineData(NpcSitSleep.WantToStand, NpcActivationRefusal.SitSleepTransition)]
    [InlineData(NpcSitSleep.WantToSleep, NpcActivationRefusal.SitSleepTransition)]
    [InlineData(NpcSitSleep.WaitingForSleepAnim, NpcActivationRefusal.SitSleepTransition)]
    [InlineData(NpcSitSleep.WantToWake, NpcActivationRefusal.SitSleepTransition)]
    public void Only_transitional_sit_and_sleep_states_refuse(NpcSitSleep state, NpcActivationRefusal expected)
    {
        Assert.Equal(expected, NpcActivationGate.Check(Gate(sit: state)));
    }
}

public sealed class PerkGridSlotTests
{
    private const byte AtLeast = 3 << 5;
    private const byte Above = 2 << 5;
    private const byte Below = 4 << 5;
    private const byte Equal = 0;

    private static readonly string[] Specials = PlayerSpecialRows.Ids.Select((_, i) => "0002" + (0x2C + i).ToString("X2") + ":Fallout4.esm").ToArray();

    private static FormKey Key(string id) => FakeRecordReader.Key(id);

    private static RecordCondition Row(string function, string? param1, float value, byte flags = AtLeast, uint runOn = 0) =>
        new(new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, runOn, 0, 0, null, null),
            null, param1 is null ? null : Key(param1), null, null);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 4)]
    [InlineData(6, 10)]
    public void A_special_base_value_condition_gives_the_attribute_column_and_the_comparison_value_as_the_row(int column, int amount) =>
        Assert.Equal(new PerkSlot(column, amount), PerkGridSlot.From([Row("GetBaseValue", Specials[column], amount)], Specials));

    [Fact]
    public void The_permanent_value_function_counts_too() =>
        Assert.Equal(new PerkSlot(2, 5), PerkGridSlot.From([Row("GetPermanentValue", Specials[2], 5)], Specials));

    [Fact]
    public void A_greater_than_condition_uses_the_comparison_value_as_is() =>
        Assert.Equal(new PerkSlot(1, 3), PerkGridSlot.From([Row("GetBaseValue", Specials[1], 3, Above)], Specials));

    [Theory]
    [InlineData(Below)]
    [InlineData(Equal)]
    public void Any_other_operator_puts_the_perk_in_row_zero(byte flags) =>
        Assert.Equal(new PerkSlot(4, 0), PerkGridSlot.From([Row("GetBaseValue", Specials[4], 10, flags)], Specials));

    [Fact]
    public void The_first_base_value_row_wins_and_later_rows_are_not_scanned()
    {
        var rows = new[] { Row("GetBaseValue", Specials[0], 10, Below), Row("GetBaseValue", Specials[0], 5) };

        Assert.Equal(new PerkSlot(0, 0), PerkGridSlot.From(rows, Specials));
    }

    [Fact]
    public void A_first_base_value_row_on_a_non_special_ends_the_search()
    {
        var rows = new[] { Row("GetBaseValue", "000F01:Fallout4.esm", 3), Row("GetBaseValue", Specials[0], 5) };

        Assert.Null(PerkGridSlot.From(rows, Specials));
        Assert.Null(PerkGridSlot.From([Row("GetBaseValue", null, 3), Row("GetBaseValue", Specials[0], 5)], Specials));
    }

    [Fact]
    public void Value_level_and_perk_rows_are_skipped_before_the_first_base_value_row()
    {
        var rows = new[] { Row("GetLevel", null, 10), Row("HasPerk", "000F01:Fallout4.esm", 1), Row("GetValue", Specials[0], 2), Row("GetBaseValue", Specials[5], 7) };

        Assert.Equal(new PerkSlot(5, 7), PerkGridSlot.From(rows, Specials));
        Assert.Null(PerkGridSlot.From([Row("GetValue", Specials[0], 2)], Specials));
        Assert.Null(PerkGridSlot.From([], Specials));
    }

    [Fact]
    public void A_non_finite_comparison_gives_no_slot() =>
        Assert.Null(PerkGridSlot.From([Row("GetBaseValue", Specials[0], float.NaN)], Specials));

    [Fact]
    public void An_unresolved_special_record_matches_nothing() =>
        Assert.Null(PerkGridSlot.From([Row("GetBaseValue", Specials[0], 3)], new string?[] { null, null, null, null, null, null, null }));

    [Fact]
    public void A_null_parameter_never_matches_an_unresolved_special_record() =>
        Assert.Null(PerkGridSlot.From([Row("GetBaseValue", null, 3)], new string?[] { null, null, null, null, null, null, null }));

    [Fact]
    public void Read_resolves_the_special_records_and_takes_the_perks_root_conditions()
    {
        var reader = new FakeRecordReader();
        for (var i = 0; i < Specials.Length; i++)
            reader.Add(Specials[i], "AVIF", PlayerSpecialRows.Ids[i]);
        reader.Add("000F01:Fallout4.esm", "PERK", "IronFist").Rows = [Row("GetBaseValue", Specials[0], 2)];
        reader.Add("000F02:Fallout4.esm", "PERK", "Locksmith").Rows = [Row("GetPermanentValue", Specials[1], 4)];
        reader.Add("000F03:Fallout4.esm", "MISC", "NotAPerk").Rows = [Row("GetBaseValue", Specials[0], 2)];

        Assert.Equal(new PerkSlot(0, 2), PerkGridSlot.Read(reader, "000F01:Fallout4.esm"));
        Assert.Equal(new PerkSlot(1, 4), PerkGridSlot.Read(reader, "Locksmith"));
        Assert.Null(PerkGridSlot.Read(reader, "000F03:Fallout4.esm"));
        Assert.Null(PerkGridSlot.Read(reader, "000F99:Fallout4.esm"));
        Assert.Null(PerkGridSlot.Read(reader, "Missing"));
    }

    [Fact]
    public void A_perk_with_no_readable_conditions_has_no_slot()
    {
        var reader = new FakeRecordReader();
        reader.Add("000F01:Fallout4.esm", "PERK", "Bare");

        Assert.Null(PerkGridSlot.Read(reader, "000F01:Fallout4.esm"));
    }
}

public class PlayerFactionsTests
{
    static readonly FormKey Settlers = new("Fallout4.esm", 0x44);
    static readonly FormKey Gunners = new("Fallout4.esm", 0x55);
    static readonly string SettlersKey = RecordKey.Format(Settlers);
    static readonly string GunnersKey = RecordKey.Format(Gunners);

    static IReadOnlyDictionary<FormKey, int> Base(params (FormKey Faction, int Rank)[] rows) =>
        rows.ToDictionary(row => row.Faction, row => row.Rank);

    static IReadOnlyDictionary<string, byte[]> Section(string json) =>
        new Dictionary<string, byte[]> { [PlayerFactions.SectionName] = Encoding.UTF8.GetBytes(json) };

    [Fact]
    public void Without_an_overlay_the_base_memberships_pass_through()
    {
        var merged = new PlayerFactions().Merge(Base((Settlers, 2)));

        Assert.Equal(2, merged[Settlers]);
        Assert.Single(merged);
    }

    [Fact]
    public void Joining_adds_a_faction_and_a_new_rank_replaces_the_base_rank()
    {
        var factions = new PlayerFactions();

        Assert.True(factions.SetRank(GunnersKey, 1));
        Assert.True(factions.SetRank(SettlersKey, 5));
        var merged = factions.Merge(Base((Settlers, 2)));

        Assert.Equal(1, merged[Gunners]);
        Assert.Equal(5, merged[Settlers]);
    }

    [Fact]
    public void Leaving_hides_a_base_faction_and_joining_again_restores_it()
    {
        var factions = new PlayerFactions();

        Assert.True(factions.Leave(SettlersKey));
        Assert.Empty(factions.Merge(Base((Settlers, 2))));
        Assert.Equal(PlayerFactions.NotMember, factions.Rank(SettlersKey, Base((Settlers, 2))));

        factions.SetRank(SettlersKey, 0);
        Assert.Equal(0, factions.Rank(SettlersKey, Base((Settlers, 2))));
    }

    [Fact]
    public void Rank_is_minus_one_for_a_faction_neither_list_has_and_ignores_key_case()
    {
        var factions = new PlayerFactions();
        factions.SetRank(GunnersKey.ToLowerInvariant(), 3);

        Assert.Equal(3, factions.Rank(GunnersKey.ToUpperInvariant(), null));
        Assert.Equal(-1, factions.Rank(SettlersKey, null));
    }

    [Fact]
    public void A_negative_rank_is_refused_and_leaves_the_overlay_empty()
    {
        var factions = new PlayerFactions();

        Assert.False(factions.SetRank(SettlersKey, -1));
        Assert.False(factions.SetRank("", 1));
        Assert.True(factions.IsEmpty);
    }

    [Fact]
    public void A_null_base_with_an_overlay_still_lists_the_joined_factions()
    {
        var factions = new PlayerFactions();
        factions.SetRank(GunnersKey, 1);

        Assert.Equal(1, factions.Merge(null)[Gunners]);
    }

    [Fact]
    public void An_empty_overlay_writes_no_section()
    {
        Assert.Empty(new PlayerFactions().Sections());
    }

    [Fact]
    public void The_overlay_round_trips_through_its_section_including_a_left_faction()
    {
        var saved = new PlayerFactions();
        saved.SetRank(GunnersKey, 4);
        saved.Leave(SettlersKey);

        var loaded = new PlayerFactions();
        loaded.Apply(saved.Sections());

        Assert.Equal(saved.Overrides.OrderBy(pair => pair.Key), loaded.Overrides.OrderBy(pair => pair.Key));
        Assert.Equal(-1, loaded.Overrides[SettlersKey]);
        Assert.Equal(4, loaded.Overrides[GunnersKey]);
    }

    [Fact]
    public void Applying_a_save_without_the_section_clears_the_overlay()
    {
        var factions = new PlayerFactions();
        factions.SetRank(GunnersKey, 4);

        factions.Apply(new Dictionary<string, byte[]>());

        Assert.True(factions.IsEmpty);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":2,\"factions\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"factions\":[{\"faction\":\"\",\"rank\":1}]}")]
    [InlineData("{\"version\":1,\"factions\":[{\"faction\":\"000044:Fallout4.esm\",\"rank\":-2}]}")]
    [InlineData("{\"version\":1,\"factions\":[{\"faction\":\"000044:Fallout4.esm\"}]}")]
    public void A_malformed_or_unknown_version_section_throws_and_keeps_the_current_overlay(string json)
    {
        var factions = new PlayerFactions();
        factions.SetRank(GunnersKey, 4);

        Assert.Throws<FormatException>(() => factions.Apply(Section(json)));

        Assert.Equal(4, factions.Overrides[GunnersKey]);
    }
}

public sealed class PlayerPerksTests
{
    const string Perk = "000F01:a.esm";

    [Fact]
    public void AddingAPerkGivesRankOneAndRemovingItClearsIt()
    {
        var perks = new PlayerPerks();

        Assert.True(perks.Add(Perk));
        Assert.True(perks.Has(Perk));
        Assert.Equal(1, perks.RankOf(Perk));
        Assert.True(perks.Remove(Perk));
        Assert.False(perks.Has(Perk));
        Assert.False(perks.Remove(Perk));
    }

    [Fact]
    public void AGrantedPerkAloneStillCountsAsHeld()
    {
        var perks = new PlayerPerks();
        perks.Grant(PlayerPerks.WornGrant, [Perk]);

        Assert.False(perks.HoldsNone);
        perks.Grant(PlayerPerks.WornGrant, []);
        Assert.True(perks.HoldsNone);
    }

    [Fact]
    public void KeysCompareIgnoringCase()
    {
        var perks = new PlayerPerks();
        perks.Add("000f01:A.ESM");

        Assert.True(perks.Has(Perk));
        Assert.False(perks.Add(Perk));
    }

    [Fact]
    public void AHeldPerkKeepsItsRankWhenAddedAgain()
    {
        var perks = new PlayerPerks();
        perks.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = "[{\"perk\":\"000F01:a.esm\",\"rank\":3}]"u8.ToArray() });

        Assert.False(perks.Add(Perk));
        Assert.Equal(3, perks.RankOf(Perk));
    }

    [Fact]
    public void PerksRoundTripThroughASaveSection()
    {
        var saved = new PlayerPerks();
        saved.Add(Perk);
        saved.Add("000F02:a.esm");

        var loaded = new PlayerPerks();
        loaded.Apply(saved.Sections());

        Assert.True(loaded.Has(Perk));
        Assert.True(loaded.Has("000F02:a.esm"));
        Assert.Equal(2, loaded.Ranks.Count);
    }

    [Fact]
    public void LoadingASaveWithoutTheSectionClearsPerksGainedSince()
    {
        var perks = new PlayerPerks();
        perks.Add(Perk);

        perks.Apply(new Dictionary<string, byte[]>());

        Assert.True(perks.IsEmpty);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[{\"perk\":\"\",\"rank\":1}]")]
    [InlineData("[{\"perk\":\"000F01:a.esm\",\"rank\":0}]")]
    [InlineData("[{\"perk\":\"000F01:a.esm\"}]")]
    [InlineData("not json")]
    public void AMalformedSectionThrowsAndKeepsTheCurrentPerks(string payload)
    {
        var perks = new PlayerPerks();
        perks.Add(Perk);

        Assert.Throws<FormatException>(() => perks.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = Encoding.UTF8.GetBytes(payload) }));
        Assert.True(perks.Has(Perk));
    }

    [Fact]
    public void AnEmptyStoreWritesNoSection()
    {
        Assert.Empty(new PlayerPerks().Sections());
    }
}

public sealed class PlayerMovementDelegationTests
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly PropertyInfo MovementProperty =
        typeof(PlayerController).GetProperty("Movement", PrivateInstance)!;

    private static readonly FieldInfo SessionField =
        typeof(PlayerController).GetField("_movement", PrivateInstance)!;

    private static MovementReadSession<MovementSet> Session(PlayerController controller) =>
        (MovementReadSession<MovementSet>)SessionField.GetValue(controller)!;

    private static MovementSet Read(PlayerController controller) =>
        (MovementSet)MovementProperty.GetValue(controller)!;

    private static readonly PropertyInfo SetProperty =
        typeof(MovementReadSession<MovementSet>).GetProperty("Set", BindingFlags.Public | BindingFlags.Instance)!;

    private static void Seed(PlayerController controller, MovementSet set, int session)
    {
        var movement = Session(controller);
        SetProperty.GetSetMethod(true)!.Invoke(movement, new object[] { set });
        typeof(MovementReadSession<MovementSet>).GetField("_session", PrivateInstance)!.SetValue(movement, session);
    }

    [Fact]
    public void Without_a_load_order_the_shim_holds_the_built_in_table()
    {
        GameLoader.HasLoadOrder = false;
        GameLoader.SessionId = 9;
        var controller = new PlayerController();

        Assert.Same(VanillaMovement.Table, Read(controller));
        Assert.Equal(MovementReadGate.Unread, Session(controller).Session);
        Assert.Equal(0, Session(controller).RetryIn);
    }

    [Fact]
    public void A_held_lifetime_lock_defers_the_read_and_resets_the_session()
    {
        GameLoader.HasLoadOrder = true;
        GameLoader.SessionId = 9;
        var controller = new PlayerController();
        var lifetime = GameLoader.EnvLifetime;

        lifetime.EnterWriteLock();
        try
        {
            Assert.Same(VanillaMovement.Table, Read(controller));
        }
        finally
        {
            lifetime.ExitWriteLock();
        }

        Assert.Equal(MovementReadGate.Unread, Session(controller).Session);
        Assert.Equal(0, Session(controller).RetryIn);
    }

    [Fact]
    public void The_shim_forwards_the_live_session_id_and_the_lifetime_lock()
    {
        GameLoader.HasLoadOrder = true;
        GameLoader.SessionId = 21;
        var controller = new PlayerController();
        var stored = new MovementSet(
            VanillaMovement.Sneak,
            VanillaMovement.Swim,
            VanillaMovement.Sighted,
            VanillaMovement.PowerArmor,
            VanillaMovement.Default);

        Seed(controller, stored, 21);
        Assert.Same(stored, Read(controller));

        GameLoader.SessionId = 22;
        var lifetime = GameLoader.EnvLifetime;
        lifetime.EnterWriteLock();
        try
        {
            Assert.Same(VanillaMovement.Table, Read(controller));
        }
        finally
        {
            lifetime.ExitWriteLock();
        }

        Assert.Equal(MovementReadGate.Unread, Session(controller).Session);
        Assert.Equal(0, Session(controller).RetryIn);
    }
}

public class PlayerPerkStatusTests
{
    static IReadOnlyList<OwnedPerk> Owned(params (string Key, int Rank)[] ranks) =>
        PlayerPerkRows.FromRanks(ranks.ToDictionary(pair => pair.Key, pair => pair.Rank));

    static PlayerStatusModel Model(IReadOnlyList<OwnedPerk> perks) =>
        new(new LivePlayerStatus(perks), () => [], true, perks.Count > 0);

    [Fact]
    public void Owned_ranks_become_rows_in_key_order_and_unheld_ranks_are_dropped()
    {
        var perks = Owned(("000b:a.esm", 2), ("000a:a.esm", 1), ("000c:a.esm", 0));

        Assert.Equal(new[] { "000a:a.esm", "000b:a.esm" }, perks.Select(perk => perk.Id));
        Assert.Equal(new[] { 1, 2 }, perks.Select(perk => perk.Rank));
        Assert.All(perks, perk => Assert.Equal(perk.Id, perk.Name));
        Assert.Empty(PlayerPerkRows.FromRanks(new Dictionary<string, int>()));
    }

    [Fact]
    public void Record_names_and_rank_text_replace_the_provisional_key_name()
    {
        var reader = new FakeRecordReader();
        RecordPlayerStatusTests.PerkOf(reader.Add("000002:a.esm", "PERK", "Gunslinger01", "Gunslinger"), "More damage.", null);

        var described = new RecordPlayerStatusSource(new LivePlayerStatus(Owned(("000002:a.esm", 1), ("000009:a.esm", 1))), reader).Perks;

        Assert.Equal("Gunslinger", described.Single(perk => perk.Id == "000002:a.esm").Name);
        Assert.Equal(["More damage."], described.Single(perk => perk.Id == "000002:a.esm").RankDescriptions);
        Assert.Equal("000009:a.esm", described.Single(perk => perk.Id == "000009:a.esm").Name);
        Assert.Equal(new[] { "000002:a.esm" }, PlayerPerkRows.Named(described).Select(perk => perk.Id));
    }

    [Fact]
    public void A_perk_with_a_blank_name_is_dropped_with_the_unresolved_ones()
    {
        var perks = new[] { new OwnedPerk("000001:a.esm", "", 1, []), new OwnedPerk("000002:a.esm", "  ", 1, []), new OwnedPerk("000003:a.esm", "Aquaboy", 2, []) };

        Assert.Equal(new[] { "Aquaboy" }, PlayerPerkRows.Named(perks).Select(perk => perk.Name));
    }

    [Fact]
    public void A_status_and_perks_model_offers_two_sub_tabs_and_position_one_opens_perks()
    {
        var model = Model(Owned(("000a:a.esm", 1)));

        Assert.Equal(new[] { "STATUS", "PERKS" }, model.SubTabLabels);
        Assert.Equal(0, model.SubTabIndex);

        model.SetSubTab(1);

        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.Equal(1, model.SubTabIndex);
        Assert.Equal(new[] { "000a:a.esm" }, model.View.Visible.Select(row => row.Label));
        Assert.Equal(string.Empty, model.EmptyMessage);

        model.SetSubTab(0);

        Assert.Equal(StatusSubTab.Status, model.SubTab);
        Assert.Equal(0, model.SubTabIndex);
    }

    [Fact]
    public void Cycling_the_list_view_tab_walks_status_then_perks_and_wraps_without_reaching_special()
    {
        var view = new StatusListView(Model(Owned(("000a:a.esm", 1))));

        view.CycleTab(1);
        Assert.Equal(StatusSubTab.Perks, view.Status.SubTab);
        Assert.Equal(1, view.TabIndex);

        view.CycleTab(1);
        Assert.Equal(StatusSubTab.Status, view.Status.SubTab);
        Assert.Equal(0, view.TabIndex);
    }

    [Fact]
    public void A_model_without_special_refuses_the_special_sub_tab_and_a_special_search_hit()
    {
        var model = Model(Owned(("000a:a.esm", 1)));

        model.SetSubTab(StatusSubTab.Special);
        Assert.Equal(StatusSubTab.Status, model.SubTab);

        Assert.False(model.Select("special:Strength"));
        Assert.Equal(StatusSubTab.Status, model.SubTab);
    }

    [Fact]
    public void Selecting_a_perk_hit_opens_the_perks_sub_tab()
    {
        var model = Model(Owned(("000a:a.esm", 1), ("000b:a.esm", 1)));

        Assert.True(model.Select("perk:000b:a.esm"));

        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.Equal("perk:000b:a.esm", model.CurrentKey);
    }

    [Fact]
    public void Without_perks_the_status_only_model_keeps_a_single_sub_tab()
    {
        var model = Model([]);

        Assert.Equal(new[] { "STATUS" }, model.SubTabLabels);
        model.SetSubTab(1);
        Assert.Equal(StatusSubTab.Status, model.SubTab);
        Assert.Equal(0, model.SubTabIndex);
    }

    [Fact]
    public void The_full_model_keeps_its_three_sub_tabs_in_enum_order()
    {
        var model = new PlayerStatusModel(new LivePlayerStatus());

        Assert.Equal(new[] { "STATUS", "SPECIAL", "PERKS" }, model.SubTabLabels);
        model.SetSubTab(1);
        Assert.Equal(StatusSubTab.Special, model.SubTab);
        Assert.Equal(1, model.SubTabIndex);
        model.SetSubTab(2);
        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.Equal(2, model.SubTabIndex);
    }
}

public class PlayerStatusFactsTests
{
    sealed class Items : IItemRecords
    {
        public Dictionary<string, ItemRecord> Records { get; } = new();

        public ItemRecord? Find(string id) => Records.GetValueOrDefault(id);
    }

    static Items Known()
    {
        var items = new Items();
        items.Records["gun"] = new ItemRecord("gun", "WEAP", "Pipe Gun", 30, 5.5);
        items.Records["vest"] = new ItemRecord("vest", "ARMO", "Leather Vest", 20, 8);
        items.Records["can"] = new ItemRecord("can", "MISC", "Tin Can", 1, 0.25);
        return items;
    }

    static string? Value(IReadOnlyList<StatusRow> rows, string key) => rows.FirstOrDefault(row => row.Key == key)?.Value;

    [Fact]
    public void Action_points_equipment_and_carry_weight_come_from_the_live_stores()
    {
        var equipment = new PlayerEquipment();
        equipment.SetWeapon("gun", ItemState.Plain);
        equipment.Wear("vest", ItemState.Plain, 1);
        var stacks = new[] { new InventoryStack("gun", 1), new InventoryStack("vest", 1), new InventoryStack("can", 4) };

        var rows = PlayerStatusFacts.Build(stacks, Known(), equipment, 70.9, 100);

        Assert.Equal("70/100", Value(rows, PlayerStatusFacts.ActionPointsKey));
        Assert.Equal("Pipe Gun", Value(rows, PlayerStatusFacts.WeaponKey));
        Assert.Equal("Leather Vest", Value(rows, PlayerStatusFacts.ArmorKeyPrefix + "vest"));
        Assert.Equal("14.5", Value(rows, PlayerStatusFacts.WeightKey));
    }

    [Fact]
    public void Unknown_stats_are_omitted_never_invented()
    {
        var rows = PlayerStatusFacts.Build(new[] { new InventoryStack("mystery", 2) }, Known(), null, null, null);

        Assert.Empty(rows);
    }

    [Fact]
    public void Unarmed_and_unworn_show_no_equipment_rows_and_an_empty_pack_weighs_nothing()
    {
        var rows = PlayerStatusFacts.Build(System.Array.Empty<InventoryStack>(), Known(), new PlayerEquipment(), double.NaN, 100);

        Assert.Equal(new[] { PlayerStatusFacts.WeightKey }, rows.Select(row => row.Key));
        Assert.Equal("0", rows[0].Value);
    }

    [Fact]
    public void Action_points_clamp_to_the_maximum_and_a_zero_maximum_is_dropped()
    {
        Assert.Equal("100/100", Value(PlayerStatusFacts.Build([], Known(), null, 250, 100), PlayerStatusFacts.ActionPointsKey));
        Assert.Null(Value(PlayerStatusFacts.Build([], Known(), null, 0, 0), PlayerStatusFacts.ActionPointsKey));
    }

    [Fact]
    public void An_unnamed_item_falls_back_to_its_id_and_stacks_without_a_weight_drop_the_weight_row()
    {
        var items = Known();
        items.Records["odd"] = new ItemRecord("odd", "MISC", "", null, null);
        var equipment = new PlayerEquipment();
        equipment.SetWeapon("odd", ItemState.Plain);

        var rows = PlayerStatusFacts.Build(new[] { new InventoryStack("odd", 1) }, items, equipment, null, null);

        Assert.Equal("odd", Value(rows, PlayerStatusFacts.WeaponKey));
        Assert.Null(Value(rows, PlayerStatusFacts.WeightKey));
    }

    [Fact]
    public void The_live_model_lists_the_facts_and_follows_the_stores_on_refresh()
    {
        var equipment = new PlayerEquipment();
        var items = Known();
        var model = new PlayerStatusModel(new LivePlayerStatus(), () => PlayerStatusFacts.Build([], items, equipment, 40, 90), true);

        Assert.Equal(new[] { "STATUS" }, model.SubTabLabels);
        Assert.Equal(new[] { PlayerStatusFacts.ActionPointsKey, PlayerStatusFacts.WeightKey }, model.View.Visible.Select(row => row.Key));
        Assert.Empty(model.Condition);
        Assert.Null(model.RadiationFraction);
        Assert.Empty(model.Aid);

        equipment.SetWeapon("gun", ItemState.Plain);
        model.Refresh();

        Assert.Contains(model.View.Visible, row => row.Key == PlayerStatusFacts.WeaponKey && row.Value == "Pipe Gun");
        Assert.Equal(PipBoyTab.Stats, model.Tab);
    }

    [Fact]
    public void A_status_only_model_has_no_special_or_perks_to_open()
    {
        var model = new PlayerStatusModel(new LivePlayerStatus(), () => [], true);

        model.SetSubTab(2);

        Assert.Equal(StatusSubTab.Status, model.SubTab);
        Assert.Empty(model.Facts);
    }
}

public class PlayerStatusGap9Tests
{
    sealed class Live : IPlayerStatusSource
    {
        public string? PlayerName => "Nora";

        public double? Health { get; set; } = 40;

        public double? MaxHealth { get; set; } = 100;

        public double? PendingHealthGain { get; set; } = 25;

        public double? Radiation { get; set; } = 0.25;

        public IReadOnlyList<DamageTotal>? DamageTotals { get; set; } = [new DamageTotal("Physical", 10)];

        public IReadOnlyList<DamageTotal>? ResistTotals { get; set; } = [new DamageTotal("energy", 5.5), new DamageTotal("fire", 0)];

        public AidSupply? Stimpak { get; set; } = new("Stimpak", 3);

        public AidSupply? RadAway { get; set; } = new("RadAway", 0);

        public List<EffectSource> EffectList { get; } = [];

        public List<SpecialEntry> SpecialList { get; } = [];

        public List<OwnedPerk> PerkList { get; } = [];

        public IReadOnlyList<EffectSource> Effects => EffectList;

        public IReadOnlyList<SpecialEntry> Special => SpecialList;

        public IReadOnlyList<OwnedPerk> Perks => PerkList;

        public bool ReadOnly { get; set; }

        public LimbCondition? Limb(LimbKind limb) => limb switch
        {
            LimbKind.Head => new LimbCondition(0.5),
            LimbKind.RightArm => new LimbCondition(0, true),
            LimbKind.LeftLeg => new LimbCondition(0),
            _ => null,
        };
    }

    static FakeRecordReader Data()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "AVIF", "Strength", "Strength");
        reader.Add("000004:a.esm", "AVIF", "Perception", "Perception");
        RecordPlayerStatusTests.PerkOf(reader.Add("000002:a.esm", "PERK", "Gunslinger01", "Gunslinger"), "More damage.", null);
        return reader;
    }

    static PlayerStatusModel Model(Live live) => new(new RecordPlayerStatusSource(live, Data()));

    static string[] Flatten(IEnumerable<EffectGroupView> view) =>
        view.SelectMany(group => group.Entries.Select(entry => group.Group + "/" + entry.Source + ": " + string.Join(", ", entry.Lines))).ToArray();

    [Fact]
    public void Condition_rows_list_each_known_limb_in_order_then_the_torso_with_the_pending_heal()
    {
        var condition = Model(new Live()).Condition;

        Assert.Equal(
            new[]
            {
                new ConditionRow("limb:head", "Head", 0.5, 0.5, "50%", false),
                new ConditionRow("limb:rightarm", "Right arm", 0, 0, "CRIPPLED", true),
                new ConditionRow("limb:leftleg", "Left leg", 0, 0, "0%", false),
                new ConditionRow("limb:torso", "Torso", 0.4, 0.65, "40/100", false),
            },
            condition);
    }

    [Fact]
    public void Aid_actions_are_labelled_with_the_supply_and_enabled_only_with_stock_on_a_live_game()
    {
        var live = new Live();
        Assert.Equal(
            new[]
            {
                new AidAction(AidKind.Stimpak, "USE STIMPAK (3)", true),
                new AidAction(AidKind.RadAway, "USE RADAWAY (0)", false),
            },
            Model(live).Aid);

        live.ReadOnly = true;
        Assert.Equal(
            new[]
            {
                new AidAction(AidKind.Stimpak, "USE STIMPAK (3)", false),
                new AidAction(AidKind.RadAway, "USE RADAWAY (0)", false),
            },
            Model(live).Aid);

        live.Stimpak = null;
        Assert.Equal(new[] { new AidAction(AidKind.RadAway, "USE RADAWAY (0)", false) }, Model(live).Aid);
    }

    [Fact]
    public void The_effect_view_groups_by_group_number_merges_repeated_lines_and_drops_empty_entries()
    {
        var live = new Live();
        live.EffectList.Add(new EffectSource(2, "Mentats", [new EffectLine("Perception", 2), new EffectLine("Intelligence", 2)]));
        live.EffectList.Add(new EffectSource(1, "Psycho",
            [new EffectLine("Damage", 25, true), new EffectLine("Radiation", -1), new EffectLine("Damage", 5, true, 30)]));
        live.EffectList.Add(new EffectSource(1, "Empty", []));
        live.EffectList.Add(new EffectSource(3, "Silent", []));
        live.EffectList.Add(new EffectSource(1, "Rad-X", [new EffectLine("Rad Resist", 0, false, 0, true)]));

        var view = Model(live).EffectView;

        Assert.Equal(new[] { 1, 2 }, view.Select(group => group.Group).ToArray());
        Assert.Equal(
            new[]
            {
                "1/PSYCHO: DAMAGE +30%, RADIATION -1",
                "1/RAD-X: RAD RESIST",
                "2/MENTATS: PERCEPTION +2, INTELLIGENCE +2",
            },
            Flatten(view));
        Assert.Equal(
            new[] { "PSYCHO:", "DAMAGE +30%", "RADIATION -1", "RAD-X:", "RAD RESIST", "MENTATS:", "PERCEPTION +2", "INTELLIGENCE +2" },
            Model(live).EffectLines.ToArray());
    }

    [Fact]
    public void The_status_tab_rows_show_condition_radiation_damage_resistance_aid_and_the_effects_toggle()
    {
        var live = new Live();
        live.EffectList.Add(new EffectSource(1, "Mentats", [new EffectLine("Perception", 2)]));
        var model = Model(live);

        Assert.Equal(
            new[]
            {
                new StatusRow("limb:head", "Head", "50%"),
                new StatusRow("limb:rightarm", "Right arm", "CRIPPLED"),
                new StatusRow("limb:leftleg", "Left leg", "0%"),
                new StatusRow("limb:torso", "Torso", "40/100"),
                new StatusRow("radiation", "Radiation", "25%"),
                new StatusRow("damage", "Damage", "PHYSICAL 10"),
                new StatusRow("resist", "Resistance", "ENERGY 5.5"),
                new StatusRow("aid:stimpak", "USE STIMPAK (3)", ""),
                new StatusRow("aid:radaway", "USE RADAWAY (0)", ""),
                new StatusRow("effects", "Show effects", ""),
            },
            model.View.Visible.ToArray());

        Assert.True(model.ToggleEffects());
        Assert.Equal(new StatusRow("effects", "Hide effects", ""), model.View.Visible.Last());
    }

    [Fact]
    public void The_special_and_perk_rows_use_the_names_the_record_source_resolved()
    {
        var live = new Live();
        live.SpecialList.Add(new SpecialEntry("Strength", "STR", 6, 1));
        live.SpecialList.Add(new SpecialEntry("000004:a.esm", "x", 5.5, -2));
        live.SpecialList.Add(new SpecialEntry("Luck", "Luck", 4));
        live.PerkList.Add(new OwnedPerk("Zed", "Zed", 1, []));
        live.PerkList.Add(new OwnedPerk("Gunslinger01", "old", 2, ["fallback"]));
        var model = Model(live);

        model.SetSubTab(StatusSubTab.Special);
        Assert.Equal(
            new[]
            {
                new StatusRow("special:Strength", "Strength", "+6"),
                new StatusRow("special:000004:a.esm", "Perception", "-5.5"),
                new StatusRow("special:Luck", "Luck", "4"),
            },
            model.View.Visible.ToArray());

        model.SetSubTab(StatusSubTab.Perks);
        Assert.Equal(
            new[]
            {
                new StatusRow("perk:Gunslinger01", "Gunslinger (2)", ""),
                new StatusRow("perk:Zed", "Zed", ""),
            },
            model.View.Visible.ToArray());
    }
}

public class PlayerTeammatesTests
{
    [Fact]
    public void Set_marks_and_clears_one_reference_without_touching_others()
    {
        var teammates = new PlayerTeammates();
        teammates.Set("00AA:A.esm", true);
        teammates.Set("00BB:A.esm", true);
        teammates.Set("00AA:A.esm", false);

        Assert.False(teammates.IsTeammate("00AA:A.esm"));
        Assert.True(teammates.IsTeammate("00BB:A.esm"));
        Assert.Equal(1, teammates.Count);
    }

    [Fact]
    public void Setting_twice_counts_once_and_clearing_an_unknown_key_is_a_no_op()
    {
        var teammates = new PlayerTeammates();
        teammates.Set("00AA:A.esm", true);
        teammates.Set("00AA:A.esm", true);
        teammates.Set("00CC:A.esm", false);

        Assert.Equal(1, teammates.Count);
    }

    [Fact]
    public void An_empty_key_is_never_a_teammate_and_cannot_be_set()
    {
        var teammates = new PlayerTeammates();

        Assert.False(teammates.IsTeammate(""));
        Assert.Throws<ArgumentException>(() => teammates.Set("", true));
    }

    [Fact]
    public void Clear_drops_every_teammate()
    {
        var teammates = new PlayerTeammates();
        teammates.Set("00AA:A.esm", true);
        teammates.Clear();

        Assert.False(teammates.IsTeammate("00AA:A.esm"));
        Assert.Equal(0, teammates.Count);
    }
}

public class ProgressionSnapshotTests
{
    static ProgressionSnapshot Make(int level = 1, int points = 0, int attributes = 7) =>
        new(new PerkChartSnapshot(3, level, points, Enumerable.Repeat(5, attributes).ToArray(), Array.Empty<PerkChartEntry>()), 10, 100);

    [Fact]
    public void Max_perk_points_is_255()
    {
        Assert.Equal(255, ProgressionCurve.MaxPerkPoints);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 255, true)]
    [InlineData(-1, 0, false)]
    [InlineData(1, -1, false)]
    [InlineData(1, 256, false)]
    public void Level_and_perk_point_bounds_are_exact(int level, int points, bool valid)
    {
        Assert.Equal(valid, Make(level, points).IsValid);
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public void Exactly_seven_attributes_are_required(int count, bool valid)
    {
        Assert.Equal(valid, Make(attributes: count).IsValid);
    }

    [Fact]
    public void Level_perk_points_and_revision_read_through_to_the_chart()
    {
        var snapshot = Make(level: 12, points: 4);

        Assert.Equal(3, snapshot.Revision);
        Assert.Equal(12, snapshot.Level);
        Assert.Equal(4, snapshot.PerkPoints);
    }
}

public sealed class SpecialMenuFaithfulTests
{
    private static (StatAllocationModel Model, StatAllocationController Controller) Menu()
    {
        var model = SpecialAllocationFactory.CreateModel();
        return (model, SpecialAllocationFactory.CreateController(model, "Nate"));
    }

    [Fact]
    public void The_name_row_shows_the_Name_Clip_Vault_Boy_with_its_chargen_sound()
    {
        var (model, controller) = Menu();
        controller.Select(controller.NameRow);

        var clip = SpecialMenuArt.ClipFor(model, controller);

        Assert.NotNull(clip);
        Assert.Equal(new SpecialMenuArt.Clip("Interface/Components/VaultBoys/SPECIAL/Name_Clip.swf", "UIPerkMenuChargenName"), clip.Value);
    }

    [Theory]
    [InlineData(0, "Strength")]
    [InlineData(1, "Perception")]
    [InlineData(2, "Endurance")]
    [InlineData(3, "Charisma")]
    [InlineData(4, "Intelligence")]
    [InlineData(5, "Agility")]
    [InlineData(6, "Luck")]
    public void Each_stat_row_shows_its_own_Vault_Boy_and_training_sound(int row, string stat)
    {
        var (model, controller) = Menu();
        controller.Select(row);

        var clip = SpecialMenuArt.ClipFor(model, controller);

        Assert.NotNull(clip);
        Assert.Equal(new SpecialMenuArt.Clip($"Interface/Components/VaultBoys/SPECIAL/{stat}.swf", $"UIPerkMenuChargen{stat}Training"), clip.Value);
    }

    [Fact]
    public void A_stat_with_an_unknown_id_gets_no_Vault_Boy()
    {
        var model = new StatAllocationModel([new StatDef("Mystery", "Mystery", 1, 10)], 3);
        var controller = new StatAllocationController(model);

        Assert.Null(SpecialMenuArt.ClipFor(model, controller));
    }

    [Fact]
    public void The_button_bar_carries_reset_then_accept_as_the_real_menu_pushes_them()
    {
        var hints = SpecialMenuArt.Hints(SwfTranslations.Empty);

        Assert.Equal(new[] { MenuInputAction.Compare, MenuInputAction.Favourite }, hints.Select(h => h.Action));
        Assert.Equal(new[] { "RESET", "ACCEPT" }, hints.Select(h => h.Label.ToUpperInvariant()));
    }

    [Fact]
    public void Caption_and_name_prompt_resolve_translations_and_accept_hint_guards_remaining_points()
    {
        var words = SwfTranslations.Parse(System.Text.Encoding.UTF8.GetBytes(
            "$REGISTRATION FORM\tFORMULAIRE\n$Enter name.\tEntrez le nom.\n$RESET\tREINIT\n$ACCEPT\tVALIDER\n"));
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");
        controller.Select(controller.NameRow);
        controller.Activate(controller.NameRow);
        var built = SpecialMenuArt.Build(model, controller, words: words);
        Assert.Equal("FORMULAIRE", built.Text[SpecialMenuArt.Caption]);
        Assert.Equal("Entrez le nom.", built.Text[SpecialMenuArt.Description]);

        var fallback = SpecialMenuArt.Build(model, controller);
        Assert.Equal("REGISTRATION FORM", fallback.Text[SpecialMenuArt.Caption]);
        Assert.Equal(SpecialMenuArt.NamePromptFallback, fallback.Text[SpecialMenuArt.Description]);

        Assert.False(SpecialMenuArt.CanAccept(model, controller));
        var disabledKb = SpecialMenuArt.BarHints(model, controller, false, words);
        Assert.True(disabledKb[0].Enabled);
        Assert.False(disabledKb[1].Enabled);
        Assert.Single(SpecialMenuArt.Hints(model, controller, words));

        controller.Handle(MenuInputAction.Accept);
        for (var i = 0; i < 21; i++)
            model.Increment(model.Stats.Visible[i % 7].Id);
        Assert.True(SpecialMenuArt.CanAccept(model, controller));
        var enabledPad = SpecialMenuArt.BarHints(model, controller, true, words);
        Assert.True(enabledPad[0].Enabled);
        Assert.True(enabledPad[1].Enabled);
        Assert.Equal(2, SpecialMenuArt.Hints(model, controller, words).Count);

        controller.NameModel!.BeginEdit();
        controller.NameModel.Editor!.ReplaceAll("   ", 3);
        Assert.False(SpecialMenuArt.CanAccept(model, controller));
    }

    [Theory]
    [InlineData(true, false, new[] { "UIMenuFocus" })]
    [InlineData(false, true, new[] { "UIMenuPrevNext" })]
    [InlineData(true, true, new[] { "UIMenuFocus", "UIMenuPrevNext" })]
    [InlineData(false, false, new string[0])]
    public void Selection_and_value_changes_play_the_focus_and_prev_next_sounds(bool row, bool value, string[] expected) =>
        Assert.Equal(expected, SpecialMenuArt.ChangeSounds(row, value));

    [Fact]
    public void Accept_ends_a_name_edit_with_the_ok_sound_and_a_confirm_with_the_ok_sound()
    {
        Assert.Equal(new[] { "UIMenuOK" }, SpecialMenuArt.ActionSounds(MenuInputAction.Accept, true, false));
        Assert.Empty(SpecialMenuArt.ActionSounds(MenuInputAction.Accept, false, true));
        Assert.Equal(new[] { "UIMenuOK" }, SpecialMenuArt.ActionSounds(MenuInputAction.Favourite, false, true));
        Assert.Empty(SpecialMenuArt.ActionSounds(MenuInputAction.Favourite, false, false));
    }

    [Fact]
    public void A_reset_that_changes_points_plays_the_popup_then_the_ok_sound()
    {
        Assert.Equal(new[] { "UIMenuPopupGeneric", "UIMenuOK" }, SpecialMenuArt.ActionSounds(MenuInputAction.Compare, false, true));
        Assert.Empty(SpecialMenuArt.ActionSounds(MenuInputAction.Compare, false, false));
    }

    [Fact]
    public void Enter_does_nothing_on_a_stat_row_but_works_on_the_name_row()
    {
        var (_, controller) = Menu();
        controller.Select(0);
        Assert.True(SpecialMenuArt.AcceptDoesNothing(controller));
        controller.Select(controller.NameRow);
        Assert.False(SpecialMenuArt.AcceptDoesNothing(controller));
    }

    [Fact]
    public void Confirm_with_points_left_does_nothing_and_stays_open()
    {
        var (_, controller) = Menu();
        var raised = 0;
        controller.Changed += () => raised++;

        Assert.False(controller.Confirm());

        Assert.False(controller.IsFinished);
        Assert.Equal(string.Empty, controller.Message);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Confirm_with_every_point_spent_finishes_the_menu_as_confirmed()
    {
        var (model, controller) = Menu();
        Assert.True(model.ApplyPreset("Balanced"));
        bool? result = null;
        controller.Finished += confirmed => result = confirmed;

        Assert.True(controller.Confirm());

        Assert.True(result);
        Assert.False(controller.Confirm());
    }
}

public class LevelUpEdgeTests
{
    static readonly string[] Names = { "Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck" };

    sealed class NeverChecker : IPerkRequirementChecker
    {
        public bool IsMet(string requirement, IReadOnlyDictionary<string, int> perkRanks) => requirement != "never";
    }

    sealed class Service : IProgressionService
    {
        public ProgressionSnapshot Snapshot { get; set; } = null!;

        public ChooseResult Result { get; set; } = ChooseResult.Ok;

        public event Action? Changed
        {
            add { }
            remove { }
        }

        public ChooseResult TryChoose(string entryId, int rank) => Result;
    }

    static readonly PerkDef[] Perks =
    {
        new("p1", "Alpha", "A", new[] { new PerkRank("alpha one"), new PerkRank("alpha two") }),
        new("p2", "Bravo", "A", new[] { new PerkRank("bravo one"), new PerkRank("bravo two", new[] { "never" }) }),
    };

    static LevelUpModel Make(int picks, IReadOnlyDictionary<string, int>? owned = null, bool requireAll = false) =>
        new(Perks, owned ?? new Dictionary<string, int>(), picks, new NeverChecker(), requireAll);

    static ProgressionSnapshot Snap(int level = 3, int points = 1, bool attributeHeads = true, int? cap = null)
    {
        var entries = new List<PerkChartEntry>();
        if (attributeHeads)
        {
            entries.AddRange(Enumerable.Range(0, 7).Select(c => new PerkChartEntry($"a{c}", Names[c], PerkChartKind.Attribute, c, 5, 10,
                Enumerable.Range(1, 10).Select(i => new PerkRankInfo($"{Names[c]} {i}")).ToArray(), true)));
        }
        entries.Add(new PerkChartEntry("iron", "Iron Fist", PerkChartKind.Perk, 0, 0, 1, new[] { new PerkRankInfo("Iron Fist rank 1") }, true));
        return new ProgressionSnapshot(new PerkChartSnapshot(1, level, points, new[] { 5, 5, 5, 5, 5, 5, 5 }, entries), 10, 100, cap);
    }

    [Fact]
    public void A_negative_pick_budget_is_rejected_and_a_zero_budget_blocks_every_pick()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => Make(-1));
        Assert.Equal("picksAvailable", error.ParamName);

        var none = Make(0);
        Assert.Equal(0, none.RemainingPicks);
        Assert.Equal(PickResult.NoPicksLeft, none.Pick("p1"));
        Assert.Empty(none.Picks);
    }

    [Fact]
    public void Owned_ranks_past_the_last_rank_count_as_maxed_and_later_changes_to_the_input_are_ignored()
    {
        var owned = new Dictionary<string, int> { ["p1"] = 9 };
        var model = Make(1, owned);

        Assert.Equal(2, model.Entry("p1")!.CurrentRank);
        Assert.Equal(PerkStatus.Maxed, model.Entry("p1")!.Status);

        owned["p1"] = 0;
        model.Refresh();
        Assert.Equal(2, model.Entry("p1")!.CurrentRank);
    }

    [Fact]
    public void The_requirements_of_the_next_rank_decide_availability_not_those_of_rank_one()
    {
        var fresh = Make(2);
        Assert.Equal(PerkStatus.Available, fresh.Entry("p2")!.Status);
        Assert.Empty(fresh.Entry("p2")!.UnmetRequirements);

        var second = Make(2, new Dictionary<string, int> { ["p2"] = 1 });
        var entry = second.Entry("p2")!;
        Assert.Equal(PerkStatus.Locked, entry.Status);
        Assert.Equal(2, entry.NextRank);
        Assert.Equal(new[] { "never" }, entry.UnmetRequirements);
        Assert.Equal(PickResult.RequirementsNotMet, second.Pick("p2"));
    }

    [Fact]
    public void A_picked_perk_compares_its_owned_rank_against_the_picked_rank()
    {
        var model = Make(1, new Dictionary<string, int> { ["p1"] = 1 });
        model.Pick("p1");

        var compare = model.Compare("p1")!;

        Assert.Equal(new RankComparison("Alpha", 1, 2, "alpha one", "alpha two"), compare);
        Assert.Equal(PerkStatus.Picked, model.Entry("p1")!.Status);
    }

    [Fact]
    public void Changed_fires_once_per_accepted_change_and_never_for_refused_calls()
    {
        var model = Make(2);
        var changes = 0;
        model.Changed += () => changes++;

        model.Pick("p1");
        Assert.Equal(1, changes);
        model.Refresh();
        Assert.Equal(2, changes);
        Assert.True(model.Unpick("p1"));
        Assert.Equal(3, changes);
        Assert.False(model.Unpick("p1"));
        Assert.False(model.Unpick("missing"));
        Assert.Equal(PickResult.UnknownPerk, model.Pick("missing"));
        Assert.Equal(3, changes);

        model.Pick("p1");
        Assert.Equal(LevelUpConfirm.Confirmed, model.Confirm());
        Assert.Equal(5, changes);
        Assert.Equal(new[] { new PerkPick("p1", 1) }, model.ConfirmedPicks);
        Assert.Equal(new[] { new PerkPick("p1", 1) }, model.Picks);

        Assert.False(model.Cancel());
        Assert.False(model.Unpick("p1"));
        Assert.Equal(LevelUpConfirm.AlreadyFinished, model.Confirm());
        Assert.Equal(PickResult.Finished, model.Pick("p2"));
        Assert.Equal(5, changes);
    }

    [Fact]
    public void Cancel_gives_the_picks_back_raises_changed_once_and_blocks_a_later_confirm()
    {
        var model = Make(2);
        var changes = 0;
        model.Pick("p1");
        model.Changed += () => changes++;

        Assert.True(model.Cancel());

        Assert.Equal(1, changes);
        Assert.True(model.IsCancelled);
        Assert.False(model.IsConfirmed);
        Assert.True(model.IsFinished);
        Assert.Empty(model.Picks);
        Assert.Empty(model.ConfirmedPicks);
        Assert.Equal(2, model.RemainingPicks);
        Assert.Equal(PerkStatus.Available, model.Entry("p1")!.Status);
        Assert.Equal(LevelUpConfirm.AlreadyFinished, model.Confirm());
    }

    [Fact]
    public void The_unavailable_toggle_reads_back_what_was_set()
    {
        var model = Make(1);

        Assert.False(model.ShowUnavailable);
        model.ShowUnavailable = true;
        Assert.True(model.ShowUnavailable);
        model.ShowUnavailable = false;
        Assert.False(model.ShowUnavailable);
    }

    [Fact]
    public void A_choice_line_names_an_attribute_change_and_a_perk_rank_with_invariant_digits()
    {
        Assert.Equal("Luck 6 -> 7", new LevelUpChoice("a6", "Luck", 7, 6, PerkChartKind.Attribute).Line);
        Assert.Equal("Iron Fist rank 2", new LevelUpChoice("iron", "Iron Fist", 2, 1, PerkChartKind.Perk).Line);
    }

    [Fact]
    public void The_special_strip_numbers_attributes_that_have_no_head_entry()
    {
        var session = LevelUpSession.TryOpen(new Service { Snapshot = Snap(attributeHeads: false) }, false, false)!;

        Assert.Equal(new[] { "#1 5", "#2 5", "#3 5", "#4 5", "#5 5", "#6 5", "#7 5" }, session.SpecialStrip);
    }

    [Fact]
    public void A_level_above_the_cap_counts_as_at_cap_and_a_level_below_it_does_not()
    {
        var over = LevelUpSession.TryOpen(new Service { Snapshot = Snap(level: 9, cap: 7) }, false, false)!;
        var under = LevelUpSession.TryOpen(new Service { Snapshot = Snap(level: 6, cap: 7) }, false, false)!;
        var open = LevelUpSession.TryOpen(new Service { Snapshot = Snap(level: 99, cap: null) }, false, false)!;

        Assert.True(over.AtCap);
        Assert.False(over.ShowXpBar);
        Assert.Equal("Max level", over.XpText);
        Assert.False(under.AtCap);
        Assert.Equal("10 / 100 XP (10%)", under.XpText);
        Assert.False(open.AtCap);
        Assert.True(open.ShowXpBar);
    }

    [Fact]
    public void A_session_that_has_spent_nothing_is_not_all_spent_even_with_no_points()
    {
        var session = LevelUpSession.TryOpen(new Service { Snapshot = Snap(points: 0) }, false, false)!;

        Assert.False(session.AllSpent);
        Assert.Equal(string.Empty, session.StatusLine);
        Assert.Empty(session.Choices);
        Assert.Empty(session.BannerLines);
    }

    [Fact]
    public void A_refusal_message_ignores_non_positive_ticks_and_clears_at_exactly_two_seconds()
    {
        var service = new Service { Snapshot = Snap(points: 1), Result = ChooseResult.NoPoints };
        var session = LevelUpSession.TryOpen(service, false, false)!;
        var changes = 0;
        session.Changed += () => changes++;
        session.Chart.Select("iron");
        session.Handle(MenuInputAction.Accept);
        session.Handle(MenuInputAction.Accept);

        Assert.Equal("No perk points left", session.Message);
        Assert.Equal("No perk points left", session.StatusLine);
        Assert.False(session.Chart.IsAwaitingModel);
        Assert.Equal(1, changes);

        session.Tick(0);
        session.Tick(-3);
        session.Tick(double.NaN);
        session.Tick(1.5);
        Assert.Equal("No perk points left", session.Message);
        Assert.Equal(1, changes);
        session.Tick(0.5);
        Assert.Equal(string.Empty, session.Message);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void A_discarded_session_ignores_input_and_ticks()
    {
        var session = LevelUpSession.TryOpen(new Service { Snapshot = Snap(points: 1) }, false, false)!;
        session.Discard();

        Assert.True(session.IsClosed);
        Assert.False(session.Handle(MenuInputAction.Down));
        session.Tick(5);
        Assert.Equal(string.Empty, session.Message);
    }

    [Fact]
    public void The_watcher_forgets_a_cancelled_or_pre_empted_open_and_skips_one_while_the_menu_is_open()
    {
        var watcher = new LevelUpWatcher(() => true);
        var opens = 0;
        watcher.OpenRequested += () => opens++;

        watcher.LevelGained(2);
        Assert.True(watcher.IsPending);
        watcher.CancelPending();
        Assert.False(watcher.IsPending);
        watcher.Tick(5);

        watcher.LevelGained(2);
        watcher.MenuOpen = true;
        watcher.Tick(5);
        Assert.False(watcher.IsPending);

        watcher.LevelGained(4);
        Assert.False(watcher.IsPending);
        Assert.Equal(4, watcher.PerkPoints);
        watcher.MenuOpen = false;
        watcher.Tick(5);
        Assert.Equal(0, opens);
    }

    [Fact]
    public void The_watcher_open_delay_is_exact_ignores_bad_ticks_and_a_busy_retry_waits_one_second()
    {
        var safe = true;
        var watcher = new LevelUpWatcher(() => safe);
        var opens = 0;
        watcher.OpenRequested += () => opens++;

        watcher.LevelGained(1);
        watcher.Tick(0);
        watcher.Tick(-2);
        watcher.Tick(double.NaN);
        watcher.Tick(1.0);
        Assert.Equal(0, opens);
        watcher.Tick(0.5);
        Assert.Equal(1, opens);

        safe = false;
        watcher.LevelGained(1);
        watcher.Tick(1.5);
        safe = true;
        watcher.Tick(0.5);
        Assert.Equal(1, opens);
        watcher.Tick(0.5);
        Assert.Equal(2, opens);
    }

    [Fact]
    public void The_reminder_clock_restarts_after_the_menu_closes_and_reports_the_latest_points()
    {
        var watcher = new LevelUpWatcher(() => true) { AutoOpen = false };
        var reminders = new List<int>();
        watcher.ReminderDue += reminders.Add;
        watcher.LevelGained(5);

        watcher.Tick(200);
        watcher.MenuOpen = true;
        watcher.Tick(1);
        watcher.MenuOpen = false;
        watcher.Tick(299);
        Assert.Empty(reminders);
        watcher.Tick(1);
        Assert.Equal(new[] { 5 }, reminders);
    }
}

public class PerkChartEdgeTests
{
    static readonly string[] Names = { "Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck" };

    static PerkChartEntry Attr(int column, int value = 5) =>
        new($"a{column}", Names[column], PerkChartKind.Attribute, column, value, 10,
            Enumerable.Range(1, 10).Select(i => new PerkRankInfo($"{Names[column]} {i}")).ToArray(), true);

    static PerkChartEntry Perk(string id, string name, int? column, int current, int max, bool available, params UnmetRequirement[] unmet) =>
        new(id, name, PerkChartKind.Perk, column, current, max,
            Enumerable.Range(1, max).Select(i => new PerkRankInfo($"{name} rank {i}", 0, null, unmet)).ToArray(), available);

    static PerkChartSnapshot Snap(int points, params PerkChartEntry[] perks) =>
        new(1, 4, points, new[] { 5, 5, 5, 5, 5, 5, 5 }, Enumerable.Range(0, 7).Select(c => Attr(c)).Concat(perks).ToList());

    static (PerkChartController Chart, List<string> Sounds, List<int> Changes) Make(PerkChartMode mode, PerkChartSnapshot snapshot)
    {
        var chart = new PerkChartController(mode);
        var sounds = new List<string>();
        var changes = new List<int>();
        chart.SoundRequested += sounds.Add;
        chart.Changed += () => changes.Add(changes.Count);
        chart.SetSnapshot(snapshot);
        sounds.Clear();
        changes.Clear();
        return (chart, sounds, changes);
    }

    [Fact]
    public void A_controller_without_a_snapshot_reports_neutral_defaults()
    {
        var chart = new PerkChartController();

        Assert.Equal(-1, chart.Revision);
        Assert.Equal(0, chart.Level);
        Assert.Equal(0, chart.PerkPoints);
        Assert.Equal("Level 0", chart.HeaderLine);
        Assert.Equal("Perk points: 0", chart.PointsLine);
        Assert.Equal(PerkChartController.NoPerksMessage, chart.EmptyMessage);
        Assert.Empty(chart.Columns);
        Assert.Null(chart.SelectedId);
        Assert.Equal(string.Empty, chart.DetailName);
        Assert.Equal(string.Empty, chart.DetailDescription);
        Assert.Equal(string.Empty, chart.ConfirmPrompt);
        Assert.Null(chart.ViewingLine);
        Assert.Empty(chart.RequirementLines);
        Assert.Empty(chart.Pips);
        Assert.False(chart.CanChoose);
        Assert.Equal(1, chart.ViewedRank);
        Assert.Equal(new[] { "Close", "Previous rank", "Next rank", "Show only available" }, chart.Hints.Select(h => h.Label));
        Assert.Null(new PerkChartController(PerkChartMode.Browse).PointsLine);
    }

    [Fact]
    public void Changing_the_mode_raises_changed_once_and_browse_drops_a_pending_confirmation()
    {
        var (chart, sounds, changes) = Make(PerkChartMode.Spend, Snap(1, Perk("iron", "Iron Fist", 0, 0, 1, true)));
        chart.Select("iron");
        chart.Accept();
        sounds.Clear();
        changes.Clear();

        chart.SetMode(PerkChartMode.Spend);
        Assert.Empty(changes);
        Assert.True(chart.IsConfirming);

        chart.SetMode(PerkChartMode.Browse);
        Assert.Single(changes);
        Assert.False(chart.IsConfirming);
        Assert.Empty(sounds);
        Assert.Equal(PerkChartMode.Browse, chart.Mode);
    }

    [Fact]
    public void While_confirming_the_hints_are_confirm_and_cancel_and_every_other_input_is_swallowed()
    {
        var (chart, sounds, _) = Make(PerkChartMode.Spend, Snap(1, Perk("iron", "Iron Fist", 0, 0, 3, true)));
        chart.Select("iron");
        chart.Accept();
        sounds.Clear();

        Assert.Equal(new[] { (MenuInputAction.Accept, "Confirm"), (MenuInputAction.Back, "Cancel") }, chart.Hints.Select(h => (h.Action, h.Label)));
        Assert.True(chart.Handle(MenuInputAction.Down));
        Assert.True(chart.Handle(MenuInputAction.Favourite));
        Assert.True(chart.Handle(MenuInputAction.TabNext));
        chart.ToggleAvailableOnly();
        chart.ViewRank(1);
        Assert.False(chart.Select("a0"));
        Assert.Equal("iron", chart.SelectedId);
        Assert.False(chart.AvailableOnly);
        Assert.Equal(1, chart.ViewedRank);
        Assert.Empty(sounds);

        Assert.True(chart.Handle(MenuInputAction.Back));
        Assert.False(chart.IsConfirming);
        Assert.Equal(new[] { "cancel" }, sounds);
    }

    [Fact]
    public void The_choose_hint_needs_spend_mode_and_a_rank_left_and_the_filter_hint_flips_its_label()
    {
        var snapshot = Snap(2, Perk("done", "Done Perk", 0, 1, 1, true));
        var (spend, _, _) = Make(PerkChartMode.Spend, snapshot);

        Assert.Equal(new[] { "Choose", "Close", "Previous rank", "Next rank", "Show only available" }, spend.Hints.Select(h => h.Label));
        spend.Select("done");
        Assert.Equal(new[] { "Close", "Previous rank", "Next rank", "Show only available" }, spend.Hints.Select(h => h.Label));
        spend.Handle(MenuInputAction.Compare);
        Assert.Equal("Show all", spend.Hints.Last().Label);
        Assert.Equal(MenuInputAction.Compare, spend.Hints.Last().Action);

        var (browse, _, _) = Make(PerkChartMode.Browse, snapshot);
        Assert.DoesNotContain(browse.Hints, h => h.Action == MenuInputAction.Accept);
    }

    [Theory]
    [InlineData(MenuInputAction.Search)]
    [InlineData(MenuInputAction.Sort)]
    [InlineData(MenuInputAction.PageUp)]
    [InlineData(MenuInputAction.PageDown)]
    public void Actions_the_chart_does_not_use_are_not_handled_and_change_nothing(MenuInputAction action)
    {
        var (chart, sounds, changes) = Make(PerkChartMode.Spend, Snap(1, Perk("iron", "Iron Fist", 0, 0, 1, true)));

        Assert.False(chart.Handle(action));
        Assert.Empty(sounds);
        Assert.Empty(changes);
        Assert.Equal("a0", chart.SelectedId);
    }

    [Fact]
    public void A_shown_error_lasts_two_seconds_restarts_on_a_new_one_and_ignores_non_positive_ticks()
    {
        var (chart, _, changes) = Make(PerkChartMode.Browse, Snap(0));

        chart.ShowError("Boom");
        Assert.Equal("Boom", chart.ErrorLine);
        chart.Tick(0);
        chart.Tick(-5);
        chart.Tick(double.NaN);
        Assert.Equal("Boom", chart.ErrorLine);
        chart.Tick(1.5);
        chart.ShowError("Again");
        chart.Tick(1.5);
        Assert.Equal("Again", chart.ErrorLine);
        Assert.Equal(2, changes.Count);
        chart.Tick(0.6);
        Assert.Equal(string.Empty, chart.ErrorLine);
        Assert.Equal(3, changes.Count);
    }

    [Fact]
    public void An_other_kind_requirement_is_described_by_its_name_alone()
    {
        var (chart, _, _) = Make(PerkChartMode.Spend, Snap(1,
            Perk("vault", "Vault Perk", 0, 0, 1, false, new UnmetRequirement(UnmetKind.Other, 0, 0, "Vault key"))));
        chart.Select("vault");

        Assert.Equal(new[] { "Requires Vault key" }, chart.RequirementLines);
    }

    [Fact]
    public void Calls_that_do_not_apply_to_the_current_state_are_silent_no_ops()
    {
        var (chart, sounds, changes) = Make(PerkChartMode.Spend, Snap(1, Perk("iron", "Iron Fist", 0, 0, 2, true)));
        var choices = 0;
        chart.ChoiceRequested += (_, _) => choices++;
        chart.Select("iron");
        sounds.Clear();
        changes.Clear();

        chart.Confirm();
        chart.CancelConfirm();
        chart.Dismiss();
        chart.Unlock();
        Assert.True(chart.Select("iron"));
        Assert.False(chart.Select("missing"));
        Assert.Equal(0, choices);
        Assert.Empty(sounds);
        Assert.Empty(changes);
    }

    [Fact]
    public void Viewing_a_rank_clamps_to_the_first_and_last_rank_and_only_a_real_change_makes_a_sound()
    {
        var (chart, sounds, _) = Make(PerkChartMode.Spend, Snap(1, Perk("iron", "Iron Fist", 0, 0, 3, true)));
        chart.Select("iron");
        sounds.Clear();

        chart.ViewRank(-1);
        Assert.Equal(1, chart.ViewedRank);
        Assert.Empty(sounds);
        chart.ViewRank(9);
        Assert.Equal(3, chart.ViewedRank);
        chart.ViewRank(1);
        Assert.Equal(3, chart.ViewedRank);
        Assert.Equal(new[] { "rank.view" }, sounds);
        chart.ViewRank(-9);
        Assert.Equal(1, chart.ViewedRank);
        Assert.Equal(new[] { "rank.view", "rank.view" }, sounds);
    }

    [Fact]
    public void Columns_without_an_attribute_head_get_a_numbered_title_and_stray_columns_land_in_other()
    {
        var entries = new List<PerkChartEntry>
        {
            Attr(0),
            Perk("p2", "Second", 2, 0, 1, true),
            Perk("zed", "Zed", null, 0, 1, true),
            Perk("neg", "alpha", -1, 0, 1, true),
            Perk("far", "Beta", 9, 0, 1, true),
        };
        var chart = new PerkChartController();
        chart.SetSnapshot(new PerkChartSnapshot(1, 1, 0, new[] { 4, 6 }, entries));

        Assert.Equal(new[] { 0, 2, 7 }, chart.Columns.Select(c => c.Index));
        Assert.Equal(new[] { "Strength", "Column 3", "Other" }, chart.Columns.Select(c => c.Title));
        Assert.Equal(new int?[] { 4, null, null }, chart.Columns.Select(c => c.Value));
        Assert.Equal(new[] { "neg", "far", "zed" }, chart.Columns[2].Rows.Select(e => e.Id));
    }
}

public sealed class Fo4MasterFactAttribute : FactAttribute
{
    public Fo4MasterFactAttribute()
    {
        if (Fo4Data.Master is null) Skip = $"needs {Fo4Data.Variable} set to a Fallout 4 Data folder holding Fallout4.esm";
    }
}

public sealed class CharGenAndSpecialRoundTripTests
{
    [Fact]
    public void SexSwapTakesTheDefaultNameFromTheCatalogAndKeepsATypedName()
    {
        var catalog = CharGenCatalog.Empty with { MaleName = "Adam", FemaleName = "Eve" };
        var creator = new CharacterCreatorController(catalog);
        Assert.Equal("Adam", creator.PlayerName);

        Assert.True(creator.SetSex(CharGenDefaults.Female));
        Assert.Equal("Eve", creator.PlayerName);
        Assert.True(creator.SetSex(CharGenDefaults.Male));
        Assert.Equal("Adam", creator.PlayerName);

        Assert.True(creator.SetPlayerName("Vault Dweller"));
        Assert.True(creator.SetSex(CharGenDefaults.Female));
        Assert.Equal("Vault Dweller", creator.PlayerName);
    }

    [Fo4MasterFact]
    public void TheRealGameDataSuppliesBothDefaultNames()
    {
        var master = Fo4Data.Master;
        var archives = Fo4Data.Assets();
        Assert.NotNull(master);
        Assert.NotNull(archives);
        using var env = RadicleEnvironment.Load(new[] { master });
        using (archives)
        {
            var catalog = CharGenCatalog.FromDoorway(OpenCommonwealth.Services.Ui.Records.RadicleCharGenRecordDoorway.Create(env, StringTables.Load(env, archives, "en")));
            Assert.Equal(("Nate", "Nora"), (catalog.MaleName, catalog.FemaleName));
        }
    }

    [Fact]
    public void SpecialStatHelpTextComesFromTheActorValueRecords()
    {
        var records = new FakeRecordReader();
        records.Add("0002C2:Fallout4.esm", "AVIF", "Strength").Scalars["DESC"] = "Text from the record.";
        var stats = SpecialAllocationFactory.CreateModel(records).Stats.Visible;
        Assert.Equal("Text from the record.", stats[0].Description);
        Assert.Equal(SpecialAllocationFactory.Stats[1].Description, stats[1].Description);
    }

    [Fact]
    public void SpecialFormKeyResolvesAvifDynamicallyInsteadOfHardcoded()
    {
        var records = new FakeRecordReader();
        records.Add("009999:Mod.esm", "AVIF", "Strength").Scalars["DESC"] = "Mod strength.";
        Assert.Equal("009999:Mod.esm", SpecialAllocationFactory.FormKeyFor(records, "Strength"));
        Assert.Equal("Mod strength.", SpecialAllocationFactory.CreateModel(records).Stats.Visible[0].Description);
        Assert.Equal("Luck", SpecialAllocationFactory.FormKeyFor(records, "Luck"));
        Assert.Equal("Strength", SpecialAllocationFactory.FormKeyFor(null, "Strength"));
        Assert.Equal("ModStrengthCustom", SpecialAllocationFactory.FormKeyFor(records, "ModStrengthCustom"));
    }

    [Fact]
    public void SpecialAllocationFactoryBuilds28PointVanillaFormAndValidatesConfirm()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");
        bool? confirmed = null;
        controller.Finished += ok => confirmed = ok;

        Assert.Equal(7, model.Values.Count);
        Assert.Equal(21, model.Remaining);
        Assert.Equal(7, model.Values.Values.Sum());

        Assert.True(controller.Handle(MenuInputAction.Accept));
        Assert.False(controller.IsFinished);
        Assert.Null(confirmed);
        Assert.NotEmpty(controller.Message);

        Assert.True(model.ApplyPreset("Soldier"));
        Assert.Equal(0, model.Remaining);
        Assert.Equal(SpecialAllocationFactory.TotalPoints, model.Values.Values.Sum());

        Assert.True(controller.Handle(MenuInputAction.Accept));
        Assert.Equal(true, confirmed);
        Assert.Equal(6, model.Value("Strength"));
        Assert.Equal(2, model.Value("Luck"));
    }

    [Fact]
    public void SpecialConfirmRowIsEnabledOnlyWithAllPointsAndAValidName()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Vault Dweller");
        var confirm = controller.RowCount - 1;
        Assert.False(controller.Enabled(confirm));
        Assert.True(model.ApplyPreset("Balanced"));
        Assert.True(controller.Enabled(confirm));
        Assert.True(controller.NameModel!.BeginEdit());
        controller.NameModel.Editor!.ReplaceAll("   ", 3);
        Assert.False(controller.Enabled(confirm));
        controller.NameModel.Editor.ReplaceAll("Vault Dweller", 13);
        Assert.True(controller.Enabled(confirm));
        Assert.True(model.Decrement("Luck"));
        Assert.False(controller.Enabled(confirm));
    }

    [Fact]
    public void ScientistPresetConfirmKeepsVanillaStatsUnderTheirActorValueRecordKeys()
    {
        var records = new FakeRecordReader();
        var keys = new[] { "0002C2:Fallout4.esm", "0002C3:Fallout4.esm", "0002C4:Fallout4.esm", "0002C5:Fallout4.esm", "0002C6:Fallout4.esm", "0002C7:Fallout4.esm", "0002C8:Fallout4.esm" };
        var names = new[] { "Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck" };
        for (var i = 0; i < names.Length; i++) records.Add(keys[i], "AVIF", names[i]);
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nate");

        Assert.True(model.ApplyPreset("Scientist"));
        Assert.True(controller.Handle(MenuInputAction.Accept));
        Assert.True(controller.IsFinished);

        var expected = new Dictionary<string, int>
        {
            ["Strength"] = 2, ["Perception"] = 5, ["Endurance"] = 3,
            ["Charisma"] = 4, ["Intelligence"] = 8, ["Agility"] = 3, ["Luck"] = 3,
        };
        Assert.Equal(expected.OrderBy(pair => pair.Key), model.Values.OrderBy(pair => pair.Key));
        Assert.Equal(SpecialAllocationFactory.TotalPoints, model.Values.Values.Sum());
        Assert.Equal(keys, expected.Keys.Select(name => SpecialAllocationFactory.FormKeyFor(records, name)));
    }

    [Fact]
    public void SpecialMenuArtBindsRealSwfPathsPointCounterAndStepArrows()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");
        var bindings = SpecialMenuArt.Build(model, controller);

        Assert.Equal("Interface/SPECIALMenu.swf", SpecialMenuArt.Movie);
        Assert.Equal("REGISTRATION FORM", bindings.Text[SpecialMenuArt.Caption]);
        Assert.Equal("21", bindings.Text[SpecialMenuArt.PointCounter]);
        Assert.Equal((SpecialMenuArt.RowX, SpecialMenuArt.RowStartY + SpecialMenuArt.NameRowHeight, SpecialMenuArt.RowWidth, SpecialMenuArt.RowHeight), SpecialMenuArt.LocalRowRect(1));
        Assert.Equal((SpecialMenuArt.DecArrowX, SpecialMenuArt.RowStartY + SpecialMenuArt.NameRowHeight, SpecialMenuArt.ArrowWidth, SpecialMenuArt.RowHeight), SpecialMenuArt.LocalDecrementRect(1));
        Assert.Equal((SpecialMenuArt.IncArrowX, SpecialMenuArt.RowStartY + SpecialMenuArt.NameRowHeight, SpecialMenuArt.ArrowWidth, SpecialMenuArt.RowHeight), SpecialMenuArt.LocalIncrementRect(1));
        Assert.Contains("Strength", SpecialAllocationFactory.Stats[0].Label);
        Assert.Contains("carry weight", bindings.Text[SpecialMenuArt.Description]);
        foreach (var hidden in SpecialMenuArt.HiddenClips)
            Assert.Contains(hidden, bindings.Hide);
        Assert.Contains(bindings.Sprites, s => s.Parent == SpecialMenuArt.List && s.Label?.Text == "STRENGTH");
        Assert.Contains(bindings.Sprites, s => s.Parent == SpecialMenuArt.List && s.Label?.Text == ">");
        Assert.DoesNotContain(bindings.Sprites, s => s.Parent == SpecialMenuArt.List && s.Label?.Text == "<");

        Assert.True(controller.Handle(MenuInputAction.Right));
        var updated = SpecialMenuArt.Build(model, controller);
        Assert.Equal("20", updated.Text[SpecialMenuArt.PointCounter]);
        Assert.Contains(updated.Sprites, s => s.Parent == SpecialMenuArt.List && s.Label?.Text == "<");
    }

    [Fact]
    public void SpecialMenuArtDrawsTheNameRowThenOnlyTheStatRows()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");
        var rows = SpecialMenuArt.DrawnRows(controller);

        Assert.Equal(SpecialAllocationFactory.Stats.Count + 1, rows.Count);
        Assert.Equal(controller.NameRow, rows[0]);
        Assert.All(rows.Skip(1), r => Assert.Equal(global::OpenCommonwealth.Services.Ui.Character.ValueRowKind.Stepper, controller.Kind(r)));
        var bindings = SpecialMenuArt.Build(model, controller);
        Assert.Contains(bindings.Sprites, s => s.Parent == SpecialMenuArt.List && s.Label?.Text == "NAME: NORA");
        foreach (var command in new[] { "UNDO", "REDO", "RESET", "CONFIRM", "RENAME" })
            Assert.DoesNotContain(bindings.Sprites, s => s.Label?.Text == command);
        Assert.DoesNotContain(bindings.Sprites, s => s.Label?.Text?.StartsWith("PRESET", StringComparison.Ordinal) == true);
        Assert.Equal(rows.Count, SpecialMenuArt.Window(controller).Rows.Count);
    }

    [Fact]
    public void SpecialMenuArtShowsTheFormsWelcomeTextOnTheNameRow()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");
        controller.Select(controller.NameRow);
        var words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$SpecialIntroText\tTell us about yourself!\n"));

        Assert.Equal("Tell us about yourself!", SpecialMenuArt.Build(model, controller, words: words).Text[SpecialMenuArt.Description]);
    }

    [Fact]
    public void TheRealRegistrationFormReadsItsUnnamedPointsLabel()
    {
        if (Fo4Data.Read(SpecialMenuArt.Movie) is not { } bytes)
            return;
        using var stage = SwfStage.Read(bytes, SwfMovieReadOptions.For(SpecialMenuArt.Movie));

        Assert.Contains(stage.Root.Children.SelectMany(c => c.Children), n => n.Name.Length == 0 && SwfStage.PlainText(n.Text) == "$POINTS AVAILABLE");
    }

    [Fact]
    public void SpecialMenuArtNavigationWrapsBetweenTheNameRowAndTheStatsAndSkipsHiddenCommands()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");
        var lastStat = SpecialAllocationFactory.Stats.Count - 1;

        Assert.Equal(0, controller.SelectedIndex);
        Assert.Equal(controller.NameRow, SpecialMenuArt.Neighbor(controller, -1));
        Assert.True(controller.Select(controller.NameRow));
        Assert.Equal(lastStat, SpecialMenuArt.Neighbor(controller, -1));
        Assert.Equal(0, SpecialMenuArt.Neighbor(controller, 1));
        Assert.True(controller.Select(lastStat));
        Assert.Equal(controller.NameRow, SpecialMenuArt.Neighbor(controller, 1));
        Assert.True(controller.Select(controller.RowCount - 1));
        Assert.Equal(controller.NameRow, SpecialMenuArt.Neighbor(controller, 1));
        Assert.Equal(lastStat, SpecialMenuArt.Neighbor(controller, -1));
    }

    [Fact]
    public void SpecialMenuArtStartsOnTheNameRow()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");

        SpecialMenuArt.SelectFirst(controller);

        Assert.Equal(controller.NameRow, controller.SelectedIndex);
        Assert.True(controller.Handle(MenuInputAction.Accept));
        Assert.True(controller.NameModel!.IsEditing);
    }

    [Fact]
    public void SpecialMenuBackCancelsNameEditingBeforeCancelingAllocation()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var controller = SpecialAllocationFactory.CreateController(model, "Nora");
        bool? finished = null;
        controller.Finished += confirmed => finished = confirmed;

        Assert.True(controller.Activate(controller.NameRow));
        Assert.True(controller.NameModel!.IsEditing);
        Assert.True(controller.Handle(MenuInputAction.Back));
        Assert.False(controller.NameModel.IsEditing);
        Assert.Null(finished);
        Assert.True(controller.Handle(MenuInputAction.Back));
        Assert.False(finished);
    }
}

public sealed class SpecialMenuLayoutTests
{
    private static string[] Arrows(SwfBindings b) =>
        b.Sprites.Where(s => s.Label?.Text is "<" or ">").Select(s => s.Label!.Text).ToArray();

    private static (StatAllocationModel Model, StatAllocationController Controller) Form()
    {
        var model = SpecialAllocationFactory.CreateModel();
        return (model, SpecialAllocationFactory.CreateController(model, "Tester"));
    }

    [Fact]
    public void OnlyTheSelectedStatRowShowsTheArrowsItCanUse()
    {
        var (model, controller) = Form();
        controller.Select(0);
        Assert.Equal(new[] { ">" }, Arrows(SpecialMenuArt.Build(model, controller)));

        Assert.True(controller.Step(0, 1));
        var both = SpecialMenuArt.Build(model, controller);
        Assert.Equal(new[] { "<", ">" }, Arrows(both));
        var row = SpecialMenuArt.DrawnRows(controller).IndexOf(0);
        Assert.All(both.Sprites.Where(s => s.Label?.Text is "<" or ">"),
            s => Assert.Equal(SpecialMenuArt.LocalRowRect(row).Y, s.Y));

        while (controller.Step(0, 1)) { }
        Assert.Equal(new[] { "<" }, Arrows(SpecialMenuArt.Build(model, controller)));
    }

    [Fact]
    public void TheRightArrowGoesWhenNoPointsAreLeftAndTheNameRowHasNone()
    {
        var (model, controller) = Form();
        for (var stat = 0; stat < model.Stats.Visible.Count && model.Remaining > 0; stat++)
            while (controller.Step(stat, 1)) { }
        Assert.Equal(0, model.Remaining);
        controller.Select(0);
        Assert.Equal(new[] { "<" }, Arrows(SpecialMenuArt.Build(model, controller)));

        controller.Select(controller.NameRow);
        Assert.Empty(Arrows(SpecialMenuArt.Build(model, controller)));
    }

    [Fact]
    public void ADarkPanelFillsTheFormsBackgroundClip()
    {
        var (model, controller) = Form();
        var built = SpecialMenuArt.Build(model, controller);
        var panel = Assert.Single(built.Sprites, s => s.Parent == SpecialMenuArt.Backdrop);
        Assert.Equal(new SwfSpriteBar(0, 0, SpecialMenuArt.BackdropWidth, SpecialMenuArt.BackdropHeight, 1, 0, 0x000000), panel.Bar);
        Assert.InRange(panel.Alpha, 0.5, 0.9);
        Assert.DoesNotContain(SpecialMenuArt.ButtonHintBar, built.Hide);
        Assert.Equal(48.0, SpecialMenuArt.RowY(0));
        Assert.Equal(78.0, SpecialMenuArt.RowY(1));
        Assert.Equal(106.0, SpecialMenuArt.RowY(2));
    }

    [Fact]
    public void TheRealStatHelpBoxWrapsAndEveryHelpLineFitsInsideThePanel()
    {
        if (Fo4Data.Read(SpecialMenuArt.Movie) is not { } bytes)
            return;
        using var stage = SwfStage.Read(bytes);
        var menu = stage.Root.Children.Single(n => n.Name == "Menu_mc");
        var box = menu.Children.Single(n => n.Name == "Description_tf");
        var text = box.Text!;
        var (x, y, width, height) = box.Bounds!.Value;
        Assert.True(text.Multiline);
        Assert.True(text.WordWrap);

        var lines = (int)(height / (text.FontHeight + text.Leading));
        var perLine = (int)(width / (text.FontHeight * 0.55));
        Assert.All(SpecialAllocationFactory.Stats, stat => Assert.True(stat.Description.Length <= lines * perLine, stat.Id));

        var panel = menu.Children.Single(n => n.Name == "Background_mc").Local;
        Assert.InRange(box.Local.Tx + x, panel.Tx, panel.Tx + SpecialMenuArt.BackdropWidth * panel.A);
        Assert.InRange(box.Local.Tx + x + width, panel.Tx, panel.Tx + SpecialMenuArt.BackdropWidth * panel.A);
        Assert.InRange(box.Local.Ty + y + height, panel.Ty, panel.Ty + SpecialMenuArt.BackdropHeight * panel.D);
    }
}

public sealed class PlayerBodySaveTests
{
    [Fact]
    public void TheChosenBodyRoundTripsThroughASaveSection()
    {
        Assert.Equal(PlayerBodyLooks.Female, PlayerBodySave.Read(PlayerBodySave.Sections(PlayerBodyLooks.Female)));
    }

    [Fact]
    public void AMaleBodyIsWrittenTooSoALoadOverwritesAFemaleBody()
    {
        Assert.Equal(PlayerBodyLooks.Male, PlayerBodySave.Read(PlayerBodySave.Sections(PlayerBodyLooks.Male)));
    }

    [Fact]
    public void AnUnknownBodyWritesNoSectionAndASaveWithoutOneReadsBackNothing()
    {
        Assert.Empty(PlayerBodySave.Sections(null));
        Assert.Empty(PlayerBodySave.Sections("robot"));
        Assert.Null(PlayerBodySave.Read(new Dictionary<string, byte[]>()));
    }

    [Fact]
    public void AnAppearanceSavedWithoutANameLoadsWithNoNameSoTheCreatorUsesTheGamesDefault()
    {
        var sections = new Dictionary<string, byte[]> { [PlayerBodySave.AppearanceSectionName] = "{\"version\":1,\"sex\":\"female\"}"u8.ToArray() };
        var restored = PlayerBodySave.ReadAppearance(sections)!;
        Assert.Equal(string.Empty, restored.PlayerName);

        var catalog = CharGenCatalog.Empty with { MaleName = "Adam", FemaleName = "Eve" };
        Assert.Equal("Eve", new CharacterCreatorController(catalog, restored).PlayerName);
    }

    [Fact]
    public void AMalformedOrUnknownVersionSectionIsRefused()
    {
        var unknownSex = new Dictionary<string, byte[]> { [PlayerBodySave.SectionName] = "{\"version\":1,\"sex\":\"robot\"}"u8.ToArray() };
        Assert.Throws<FormatException>(() => PlayerBodySave.Read(unknownSex));

        var unknownVersion = new Dictionary<string, byte[]> { [PlayerBodySave.SectionName] = "{\"version\":2,\"sex\":\"female\"}"u8.ToArray() };
        Assert.Throws<FormatException>(() => PlayerBodySave.Read(unknownVersion));

        var notAnObject = new Dictionary<string, byte[]> { [PlayerBodySave.SectionName] = "[]"u8.ToArray() };
        Assert.Throws<FormatException>(() => PlayerBodySave.Read(notAnObject));
    }
}

public sealed class CharGenHudSuppressionTests
{
    [Fact]
    public void SuppressesGameplayHudDuringCharGenWhileKeepingSubtitlesAndRestoresOnExit()
    {
        var hud = new global::OpenCommonwealth.Services.Ui.Hud.HudState();
        hud.SetHealth(100, 100);
        hud.SetActionPoints(100, 100);
        var suppression = new global::OpenCommonwealth.Services.Ui.Hud.CharGenHudSuppression();
        suppression.Attach(hud);

        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.ActionPoints));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Compass));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair));

        suppression.SetInCharGen(true);
        suppression.SetHudMode(1);
        suppression.SetMenuOpen(true);

        Assert.True(hud.Hidden);
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.ActionPoints));
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Compass));
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Subtitles));
        var hiddenArt = global::OpenCommonwealth.Services.Ui.Swf.HudArt.Build(hud);
        Assert.Contains("CenterGroup_mc", hiddenArt.Hide);
        Assert.Contains("BottomCenterGroup_mc", hiddenArt.Hide);
        Assert.Contains("LeftMeters_mc", hiddenArt.Hide);
        Assert.Contains("RightMeters_mc", hiddenArt.Hide);

        suppression.SetMenuOpen(false);
        Assert.False(hud.Hidden);
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair));

        suppression.SetInCharGen(false);
        Assert.False(hud.Hidden);
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair));

        suppression.SetHudMode(0);
        Assert.False(hud.Hidden);
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.ActionPoints));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Compass));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair));
    }

    [Fact]
    public void MessagesStayOnScreenOverTheCharacterCreatorUnlessTheGameHidesTheHud()
    {
        var hud = new global::OpenCommonwealth.Services.Ui.Hud.HudState();
        hud.Toasts = new global::OpenCommonwealth.Services.Ui.Hud.ToastQueue();
        hud.Toasts.Show("A tip");
        var suppression = new global::OpenCommonwealth.Services.Ui.Hud.CharGenHudSuppression();
        suppression.Attach(hud);
        suppression.SetInCharGen(true);
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Toasts));

        suppression.SetMenuOpen(true);
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Toasts));
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair));
        Assert.Contains(global::OpenCommonwealth.Services.Ui.Swf.HudArt.Notifications, global::OpenCommonwealth.Services.Ui.Swf.HudArt.Build(hud).Hide);

        suppression.SetHudMode(3);
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Toasts));

        suppression.SetHudMode(1);
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Toasts));
        suppression.Attach(null);
        Assert.False(hud.ToastsOverMenu);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void CharGenHudModesShowOnlyTheirOwnParts(int mode, bool walking)
    {
        var hud = new global::OpenCommonwealth.Services.Ui.Hud.HudState();
        hud.SetHealth(100, 100);
        hud.SetAmmo(5, 20);
        hud.SetObjective("Reach the marker");
        hud.SetInteraction("Open", "Door", "E");
        var suppression = new global::OpenCommonwealth.Services.Ui.Hud.CharGenHudSuppression();
        suppression.SetHudMode(mode);
        suppression.Attach(hud);

        Assert.False(hud.Hidden);
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Interaction));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Toasts));
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Subtitles));
        Assert.Equal(walking, hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Compass));
        Assert.Equal(walking, hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.ActionPoints));
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Ammo));
        Assert.False(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Objective));
        Assert.DoesNotContain("CenterGroup_mc", global::OpenCommonwealth.Services.Ui.Swf.HudArt.Build(hud).Hide);

        suppression.Attach(null);
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
    }

    [Fact]
    public void EndingHudModeHidesTheHudAndUnknownModesHideNothing()
    {
        var hud = new global::OpenCommonwealth.Services.Ui.Hud.HudState();
        var suppression = new global::OpenCommonwealth.Services.Ui.Hud.CharGenHudSuppression();
        suppression.Attach(hud);

        suppression.SetHudMode(3);
        Assert.True(hud.Hidden);

        suppression.SetHudMode(7);
        Assert.False(hud.Hidden);
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));

        suppression.SetHudMode(1);
        suppression.Reset();
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health));
    }

    [Fact]
    public void GameplayUpdatesCannotRevealHudDuringCharGenOrReleaseAnotherHideToken()
    {
        var hud = new global::OpenCommonwealth.Services.Ui.Hud.HudState();
        var suppression = new global::OpenCommonwealth.Services.Ui.Hud.CharGenHudSuppression();
        suppression.Attach(hud);
        var otherToken = hud.PushHidden();
        suppression.SetInCharGen(true);
        hud.SetHealth(50, 100);
        hud.SetActionPoints(75, 100);
        hud.SetHeading(90);
        foreach (var element in new[] { global::OpenCommonwealth.Services.Ui.Hud.HudElement.Health, global::OpenCommonwealth.Services.Ui.Hud.HudElement.ActionPoints, global::OpenCommonwealth.Services.Ui.Hud.HudElement.Compass, global::OpenCommonwealth.Services.Ui.Hud.HudElement.Crosshair })
            Assert.False(hud.IsShown(element));
        suppression.SetInCharGen(false);
        Assert.True(hud.Hidden);
        hud.PopHidden(otherToken);
        Assert.False(hud.Hidden);
    }

    [Fact]
    public void PendingCharGenSuppressionAppliesWhenHudAttachesAndHintsClearSubtitles()
    {
        var suppression = new global::OpenCommonwealth.Services.Ui.Hud.CharGenHudSuppression();
        suppression.SetInCharGen(true);
        var hud = new global::OpenCommonwealth.Services.Ui.Hud.HudState();
        suppression.Attach(hud);

        Assert.True(hud.Hidden);
        Assert.True(hud.IsShown(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Subtitles));

        suppression.Attach(null);
        Assert.False(hud.Hidden);

        var subtitles = global::OpenCommonwealth.Services.Ui.Layout.LayoutRows.Resolve(
            null,
            global::OpenCommonwealth.Services.Ui.Hud.HudLayouts.Default,
            global::OpenCommonwealth.Services.Ui.Hud.HudSlots.Key(global::OpenCommonwealth.Services.Ui.Hud.HudElement.Subtitles));
        Assert.NotNull(subtitles);
        Assert.True(global::OpenCommonwealth.Services.Ui.Swf.LooksMenuArt.HintTop >= subtitles!.Value.Row.Rect.Y + subtitles.Value.Row.Rect.Height);
    }
}

public sealed class ModernCharacterCreatorTests
{
    private static CharGenCatalog SampleCatalog() => new(
        MalePresets: new[]
        {
            new CharGenPreset("000A7D34:Fallout4.esm", "Preset 1", "PlayerMalePreset01"),
            new CharGenPreset("000A7D35:Fallout4.esm", "Preset 2", "PlayerMalePreset02"),
        },
        FemalePresets: new[]
        {
            new CharGenPreset("000A7D36:Fallout4.esm", "Preset 1", "PlayerFemalePreset01"),
            new CharGenPreset("000A7D37:Fallout4.esm", "Preset 2", "PlayerFemalePreset02"),
        },
        Hairstyles: new[]
        {
            new CharGenHeadPartOption("00014833:Fallout4.esm", "Casual", 3, Male: true, Female: false),
            new CharGenHeadPartOption("00014834:Fallout4.esm", "Elegant", 3, Male: false, Female: true),
        },
        Eyebrows: new[]
        {
            new CharGenHeadPartOption("00024501:Fallout4.esm", "Thick", 6, Male: true, Female: true),
        },
        FacialHair: new[]
        {
            new CharGenHeadPartOption("00051681:Fallout4.esm", "Full Beard", 4, Male: true, Female: false),
        },
        HairColors: new[]
        {
            new CharGenColorSwatch("000A0430:Fallout4.esm", "Jet Black", 0.09f, 0.09f, 0.10f),
            new CharGenColorSwatch("000A0431:Fallout4.esm", "Golden Blonde", 0.82f, 0.78f, 0.66f),
        },
        TintColors: new[]
        {
            new CharGenColorSwatch("000E6A01:Fallout4.esm", "Crimson", 0.72f, 0.14f, 0.18f),
        },
        Extras: new[]
        {
            new CharGenExtraOption("Makeup:10:Lipstick", "Lipstick", CharGenExtraCategory.Makeup, 10),
            new CharGenExtraOption("Scars:22:Cheek Scar", "Cheek Scar", CharGenExtraCategory.Scars, 22),
        },
        FaceRegionTypes: new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "Average", "Sharp", "Broad" },
            [FaceMorphRegion.Jaw] = new[] { "Default", "Square" },
        });

    [Fact]
    public void BodyTriangleBarycentricMathHandlesVerticesCentroidAndClampsOutsidePoints()
    {
        const float thinX = 0f, thinY = 173.20508f;
        const float muscX = 100f, muscY = 0f;
        const float largeX = 200f, largeY = 173.20508f;

        var atThin = BodyTriangleMath.FromPoint(thinX, thinY, thinX, thinY, muscX, muscY, largeX, largeY);
        Assert.Equal(1f, atThin.Thin, 4);
        Assert.Equal(0f, atThin.Muscular, 4);
        Assert.Equal(0f, atThin.Large, 4);
        Assert.Equal(1f, atThin.Thin + atThin.Muscular + atThin.Large, 5);

        var atMusc = BodyTriangleMath.FromPoint(muscX, muscY, thinX, thinY, muscX, muscY, largeX, largeY);
        Assert.Equal(0f, atMusc.Thin, 4);
        Assert.Equal(1f, atMusc.Muscular, 4);
        Assert.Equal(0f, atMusc.Large, 4);

        var atLarge = BodyTriangleMath.FromPoint(largeX, largeY, thinX, thinY, muscX, muscY, largeX, largeY);
        Assert.Equal(0f, atLarge.Thin, 4);
        Assert.Equal(0f, atLarge.Muscular, 4);
        Assert.Equal(1f, atLarge.Large, 4);

        var cx = (thinX + muscX + largeX) / 3f;
        var cy = (thinY + muscY + largeY) / 3f;
        var atCenter = BodyTriangleMath.FromPoint(cx, cy, thinX, thinY, muscX, muscY, largeX, largeY);
        Assert.Equal(1f / 3f, atCenter.Thin, 4);
        Assert.Equal(1f / 3f, atCenter.Muscular, 4);
        Assert.Equal(1f / 3f, atCenter.Large, 4);

        var farAbove = BodyTriangleMath.FromPoint(muscX, -200f, thinX, thinY, muscX, muscY, largeX, largeY);
        Assert.Equal(1f, farAbove.Muscular, 4);
        Assert.Equal(1f, farAbove.Thin + farAbove.Muscular + farAbove.Large, 5);

        var belowBottomEdge = BodyTriangleMath.FromPoint(100f, 350f, thinX, thinY, muscX, muscY, largeX, largeY);
        Assert.Equal(0.5f, belowBottomEdge.Thin, 4);
        Assert.Equal(0f, belowBottomEdge.Muscular, 4);
        Assert.Equal(0.5f, belowBottomEdge.Large, 4);
        Assert.Equal(1f, belowBottomEdge.Thin + belowBottomEdge.Muscular + belowBottomEdge.Large, 5);

        var (px, py) = BodyTriangleMath.ToPoint(new BodyWeights(0.25f, 0.50f, 0.25f), thinX, thinY, muscX, muscY, largeX, largeY);
        var roundTrip = BodyTriangleMath.FromPoint(px, py, thinX, thinY, muscX, muscY, largeX, largeY);
        Assert.Equal(0.25f, roundTrip.Thin, 4);
        Assert.Equal(0.50f, roundTrip.Muscular, 4);
        Assert.Equal(0.25f, roundTrip.Large, 4);
    }

    [Fact]
    public void SexSwapToFemaleClearsMaleFacialHairAndPreventsBeardLeak()
    {
        var catalog = SampleCatalog();
        var controller = new CharacterCreatorController(catalog, allowSexSwap: true);

        Assert.True(controller.SelectFacialHair("00051681:Fallout4.esm"));
        Assert.Equal("00051681:Fallout4.esm", controller.SelectedFacialHairFormKey);

        Assert.True(controller.SetSex(CharGenDefaults.Female));
        Assert.True(controller.IsFemale);
        Assert.Null(controller.SelectedFacialHairFormKey);
        Assert.Null(controller.State.FacialHairFormKey);
        Assert.Empty(catalog.FacialHairFor(CharGenDefaults.Female));
        Assert.False(controller.SelectFacialHair("00051681:Fallout4.esm"));
        Assert.Null(controller.SelectedFacialHairFormKey);
        Assert.Equal("000A7D36:Fallout4.esm", controller.SelectedPresetId);

        var postWar = new CharacterCreatorController(catalog, allowSexSwap: false);
        Assert.False(postWar.SetSex(CharGenDefaults.Female));
        Assert.Equal(CharGenDefaults.Male, postWar.SelectedSex);
    }

    [Fact]
    public void InputEnableLayerPushesUnconditionallyOnOpenAndPopsOnConfirmAndCancel()
    {
        var adapter = new RecordingInputLock();
        var logs = new List<string>();

        var confirmCtrl = new CharacterCreatorController(SampleCatalog(), inputLock: adapter, log: logs.Add);
        confirmCtrl.Open();
        Assert.True(confirmCtrl.IsInputLayerHeld);
        Assert.Contains(CharacterCreatorController.InputLayerId, adapter.ActiveLayers);
        Assert.Equal(1, adapter.PushCount);
        Assert.Contains("LooksMenu: Opened", logs);

        Assert.True(confirmCtrl.TryConfirm());
        Assert.False(confirmCtrl.IsInputLayerHeld);
        Assert.Empty(adapter.ActiveLayers);
        Assert.Equal(1, adapter.PopCount);
        Assert.Contains("LooksMenu: Confirmed", logs);
        Assert.Contains("InputLayerPopped: LooksMenu", logs);

        logs.Clear();
        var cancelCtrl = new CharacterCreatorController(SampleCatalog(), inputLock: adapter, log: logs.Add);
        cancelCtrl.Open();
        Assert.Single(adapter.ActiveLayers);
        cancelCtrl.Cancel();
        Assert.False(cancelCtrl.IsInputLayerHeld);
        Assert.Empty(adapter.ActiveLayers);
        Assert.Contains("InputLayerPopped: LooksMenu", logs);

        cancelCtrl.EnsureInputLayerPopped();
        Assert.Equal(1, logs.Count(line => line == "InputLayerPopped: LooksMenu"));
    }

    [Fact]
    public void FullAppearanceStatePersistsCleanlyAcrossSaveLoadRoundTrip()
    {
        var controller = new CharacterCreatorController(SampleCatalog(), allowSexSwap: true);
        controller.SetPlayerName("Sole Survivor");
        controller.SelectPreset("000A7D35:Fallout4.esm");
        controller.SelectHair("00014833:Fallout4.esm");
        controller.SelectEyebrows("00024501:Fallout4.esm");
        controller.SelectFacialHair("00051681:Fallout4.esm");
        controller.SelectHairColor("000A0431:Fallout4.esm");
        controller.SetBodyWeights(new BodyWeights(0.20f, 0.55f, 0.25f));
        controller.SetFaceMorph(FaceMorphRegion.Nose, 2, 0.40f, -0.25f, 0.15f);
        controller.SetExtra(CharGenExtraCategory.Scars, "Scars:22:Cheek Scar", "000E6A01:Fallout4.esm", 0.80f);

        var sections = PlayerBodySave.AppearanceSections(controller.State);
        Assert.True(sections.ContainsKey(PlayerBodySave.AppearanceSectionName));

        var restored = PlayerBodySave.ReadAppearance(sections);
        Assert.NotNull(restored);
        Assert.Equal(CharGenDefaults.Male, restored!.Sex);
        Assert.Equal("Sole Survivor", restored.PlayerName);
        Assert.Equal("000A7D35:Fallout4.esm", restored.PresetId);
        Assert.Equal("00014833:Fallout4.esm", restored.HairFormKey);
        Assert.Equal("00024501:Fallout4.esm", restored.EyebrowFormKey);
        Assert.Equal("00051681:Fallout4.esm", restored.FacialHairFormKey);
        Assert.Equal("000A0431:Fallout4.esm", restored.HairColorFormKey);
        Assert.Equal(0.20f, restored.BodyWeights.Thin, 4);
        Assert.Equal(0.55f, restored.BodyWeights.Muscular, 4);
        Assert.Equal(0.25f, restored.BodyWeights.Large, 4);
        Assert.Equal(2, restored.FaceMorphs[FaceMorphRegion.Nose].TypeIndex);
        Assert.Equal(0.40f, restored.FaceMorphs[FaceMorphRegion.Nose].Position, 4);
        Assert.Equal(-0.25f, restored.FaceMorphs[FaceMorphRegion.Nose].Scale, 4);
        Assert.Equal(0.15f, restored.FaceMorphs[FaceMorphRegion.Nose].Angle, 4);
        var scar = Assert.Single(restored.Extras);
        Assert.Equal("Scars:22:Cheek Scar", scar.Id);
        Assert.Equal(CharGenExtraCategory.Scars, scar.Category);
        Assert.Equal("000E6A01:Fallout4.esm", scar.ColorFormKey);
        Assert.Equal(0.80f, scar.Opacity, 4);
    }

    private sealed class RecordingInputLock : ICharGenInputLock
    {
        public HashSet<string> ActiveLayers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int PushCount { get; private set; }

        public int PopCount { get; private set; }

        public void Push(string layerId)
        {
            PushCount++;
            ActiveLayers.Add(layerId);
        }

        public void Pop(string layerId)
        {
            PopCount++;
            ActiveLayers.Remove(layerId);
        }
    }
}

public sealed class CharGenCameraTests
{
    [Fact]
    public void ComputeFramePlacesCameraInFrontOfPlayerFacingBackAtFace()
    {
        var frame = CharGenCamera.ComputeFrame(10f, 2f, -5f, 0f);

        Assert.Equal(10f, frame.PositionX, 4);
        Assert.Equal(2f + CharGenCamera.DefaultCameraHeight, frame.PositionY, 4);
        Assert.Equal(-5f - CharGenCamera.DefaultDistance, frame.PositionZ, 4);
        Assert.Equal(10f, frame.TargetX, 4);
        Assert.Equal(2f + CharGenCamera.DefaultTargetHeight, frame.TargetY, 4);
        Assert.Equal(-5f, frame.TargetZ, 4);
        Assert.Equal(0f, frame.OrbitYaw, 4);
    }

    [Fact]
    public void ComputeFrameRespectsPlayerYawRotation()
    {
        var frame = CharGenCamera.ComputeFrame(0f, 0f, 0f, MathF.PI * 0.5f);

        Assert.Equal(-CharGenCamera.DefaultDistance, frame.PositionX, 4);
        Assert.Equal(CharGenCamera.DefaultCameraHeight, frame.PositionY, 4);
        Assert.Equal(0f, frame.PositionZ, 4);
    }

    [Fact]
    public void ComputeFrameClampsOrbitYawToLimitsAndSanitizesNonFiniteInputs()
    {
        var clampedHigh = CharGenCamera.ComputeFrame(0f, 0f, 0f, 0f, 3.5f);
        var clampedLow = CharGenCamera.ComputeFrame(0f, 0f, 0f, 0f, -3.5f);
        var sanitized = CharGenCamera.ComputeFrame(0f, 0f, 0f, float.NaN, float.PositiveInfinity, -1f);

        Assert.Equal(CharGenCamera.MaxOrbitYawRadians, clampedHigh.OrbitYaw, 5);
        Assert.Equal(-CharGenCamera.MaxOrbitYawRadians, clampedLow.OrbitYaw, 5);
        Assert.Equal(0f, sanitized.OrbitYaw, 5);
        Assert.Equal(-CharGenCamera.DefaultDistance, sanitized.PositionZ, 4);
    }

    [Fact]
    public void ApplyClearancePullsCameraInFrontOfObstaclesWithoutClippingIntoFace()
    {
        Assert.Equal(0.85f, CharGenCamera.ApplyClearance(0.85f, 1.0f), 4);
        Assert.Equal(0.51f, CharGenCamera.ApplyClearance(0.85f, 0.6f), 4);
        Assert.Equal(CharGenCamera.MinClearanceDistance, CharGenCamera.ApplyClearance(0.85f, 0.1f), 4);
        Assert.Equal(0.85f, CharGenCamera.ApplyClearance(0.85f, float.NaN), 4);
    }

    [Fact]
    public void StateCoordinatesPapyrusAndMenuSourcesAndRestoresCleanly()
    {
        var state = new CharGenCameraState();
        Assert.False(state.IsActive);

        Assert.True(state.SetPapyrusActive(true));
        Assert.True(state.IsActive);
        Assert.False(state.SetMenuActive(true));
        Assert.True(state.IsActive);

        var orbited = state.Orbit(CharGenCamera.KeyOrbitStepRadians);
        Assert.Equal(CharGenCamera.KeyOrbitStepRadians, orbited, 5);

        Assert.False(state.SetMenuActive(false));
        Assert.True(state.IsActive);
        Assert.Equal(CharGenCamera.KeyOrbitStepRadians, state.OrbitYaw, 5);

        Assert.True(state.SetPapyrusActive(false));
        Assert.False(state.IsActive);
        Assert.Equal(0f, state.OrbitYaw, 5);
    }

    [Fact]
    public void StateIgnoresOrbitWhenInactiveAndClampsWhenActive()
    {
        var state = new CharGenCameraState();
        Assert.Equal(0f, state.Orbit(0.5f), 5);

        state.SetMenuActive(true);
        Assert.Equal(CharGenCamera.MaxOrbitYawRadians, state.Orbit(5.0f), 5);
        Assert.Equal(-CharGenCamera.MaxOrbitYawRadians, state.Orbit(-10.0f), 5);
        Assert.Equal(-CharGenCamera.MaxOrbitYawRadians, state.Orbit(float.NaN), 5);

        state.Reset();
        Assert.False(state.IsActive);
        Assert.Equal(0f, state.OrbitYaw, 5);
    }

    [Fact]
    public void StateInterpolatesZoomModesAndSexPanAndAllowsFullTurntableRotation()
    {
        var state = new CharGenCameraState();
        state.SetMenuActive(true);

        state.SetZoom(CharGenZoomMode.CloseUp);
        for (int i = 0; i < 60; i++) state.Tick(0.05f);
        var closeUp = CharGenCamera.ZoomSpec(CharGenZoomMode.CloseUp);
        Assert.Equal(closeUp.Distance, state.CurrentSpec.Distance, 2);
        Assert.Equal(closeUp.Fov, state.CurrentSpec.Fov, 2);

        state.SetZoom(CharGenZoomMode.Body);
        for (int i = 0; i < 60; i++) state.Tick(0.05f);
        var body = CharGenCamera.ZoomSpec(CharGenZoomMode.Body);
        Assert.Equal(body.Distance, state.CurrentSpec.Distance, 2);

        state.TriggerSexPan(1f);
        Assert.Equal(CharGenCamera.SexPanAmplitude, state.LateralPanOffset, 4);
        state.Tick(CharGenCamera.SexPanDurationSeconds * 0.5f);
        Assert.InRange(state.LateralPanOffset, 0.01f, CharGenCamera.SexPanAmplitude - 0.01f);
        state.Tick(CharGenCamera.SexPanDurationSeconds);
        Assert.Equal(0f, state.LateralPanOffset, 4);

        Assert.Equal(MathF.PI, state.RotateCharacter(5f), 4);
        Assert.Equal(-MathF.PI, state.RotateCharacter(-10f), 4);
    }
}

public sealed class LooksModeControllerTests
{
    private const string MaleHair = "00014833:Fallout4.esm";
    private const string FemaleHair = "00014834:Fallout4.esm";
    private const string Beard = "00051681:Fallout4.esm";

    private static CharGenCatalog Catalog() => new(
        MalePresets: new[] { new CharGenPreset("m1", "Male 1", "First."), new CharGenPreset("m2", "Male 2", "Second.") },
        FemalePresets: new[] { new CharGenPreset("f1", "Female 1", "First.") },
        Hairstyles: new[]
        {
            new CharGenHeadPartOption(MaleHair, "Casual", 3, Male: true, Female: false),
            new CharGenHeadPartOption(FemaleHair, "Elegant", 3, Male: false, Female: true),
        },
        Eyebrows: new[] { new CharGenHeadPartOption("brow", "Thick", 6, Male: true, Female: true) },
        FacialHair: new[] { new CharGenHeadPartOption(Beard, "Full Beard", 4, Male: true, Female: false) },
        HairColors: new[] { new CharGenColorSwatch("black", "Jet Black", 0.1f, 0.1f, 0.1f) },
        TintColors: new[] { new CharGenColorSwatch("red", "Crimson", 0.7f, 0.1f, 0.1f) },
        Extras: new[]
        {
            new CharGenExtraOption("lipstick", "Lipstick", CharGenExtraCategory.Makeup, 10),
            new CharGenExtraOption("blush", "Blush", CharGenExtraCategory.Makeup, 11),
        },
        FaceRegionTypes: new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "Average", "Sharp", "Broad" },
        })
    {
        RegionNames = new Dictionary<FaceMorphRegion, string> { [FaceMorphRegion.Nose] = "Nose", [FaceMorphRegion.Forehead] = "Forehead" },
    };

    private static (CharacterCreatorController Creator, LooksModeController Modes) Make(LooksEdit edit = LooksEdit.CharGen, bool allowSexSwap = true, string sex = "male")
    {
        var start = CharGenAppearanceState.Default(sex, "Nate", sex == "male" ? "m1" : "f1") with { HairFormKey = MaleHair, FacialHairFormKey = Beard };
        var creator = new CharacterCreatorController(Catalog(), start, allowSexSwap);
        return (creator, new LooksModeController(creator, edit));
    }

    private static void Press(LooksModeController modes, string name, bool keyboard = true, int times = 1)
    {
        for (var i = 0; i < times; i++)
            modes.UserEvent(name, keyboard);
    }

    private static string[] HintTexts(LooksModeController modes) => modes.Hints().Select(h => h.Text).ToArray();

    private static void GoToNose(LooksModeController modes)
    {
        Press(modes, "F");
        Press(modes, "Down", times: 4);
    }

    [Fact]
    public void Keyboard_start_keys_open_face_body_and_extras_and_escape_does_nothing()
    {
        var (creator, modes) = Make();

        Assert.False(modes.UserEvent("Cancel", true));
        Assert.Equal(LooksMode.Start, modes.Mode);
        Assert.False(creator.IsFinished);

        Press(modes, "F");
        Assert.Equal(LooksMode.Face, modes.Mode);
        Press(modes, "Cancel");
        Assert.Equal(LooksMode.Start, modes.Mode);

        Press(modes, "B");
        Assert.Equal(LooksMode.Body, modes.Mode);
        Press(modes, "Cancel");
        Press(modes, "Accept");
        Assert.Equal(LooksMode.FeatureCategory, modes.Mode);
        Press(modes, "Cancel");
        Assert.Equal(LooksMode.Start, modes.Mode);
    }

    [Fact]
    public void Controller_start_uses_the_all_mode_table_so_cancel_is_the_body_button()
    {
        var (_, modes) = Make();

        Press(modes, "Accept", keyboard: false);
        Assert.Equal(LooksMode.Face, modes.Mode);
        Press(modes, "Cancel", keyboard: false);
        Press(modes, "Cancel", keyboard: false);
        Assert.Equal(LooksMode.Body, modes.Mode);
        Press(modes, "Cancel", keyboard: false);
        Press(modes, "XButton", keyboard: false);
        Assert.Equal(LooksMode.FeatureCategory, modes.Mode);
    }

    [Fact]
    public void Sex_and_preset_steppers_work_only_on_start_and_sex_only_when_swapping_is_allowed()
    {
        var (creator, modes) = Make();

        Press(modes, "KeyRight");
        Assert.Equal("m2", creator.SelectedPresetId);
        Assert.Equal("$$FACE 02", modes.Hints()[0].Text);
        Press(modes, "KeyRight");
        Assert.Equal("m1", creator.SelectedPresetId);
        Press(modes, "KeyLeft");
        Assert.Equal("m2", creator.SelectedPresetId);

        Press(modes, "X");
        Assert.True(creator.IsFemale);

        var (fixedSex, fixedModes) = Make(allowSexSwap: false);
        Press(fixedModes, "X");
        Assert.False(fixedSex.IsFemale);
    }

    [Fact]
    public void Face_mode_steps_through_regions_beard_and_hair_and_labels_them()
    {
        var (_, modes) = Make();

        Press(modes, "F");
        Assert.Null(modes.FaceLabel);
        Press(modes, "Down");
        Assert.Equal("Forehead", modes.FaceLabel);
        Press(modes, "Down", times: 3);
        Assert.Equal("Nose", modes.FaceLabel);
        Press(modes, "Down", times: 7);
        Assert.Equal("$FACIAL HAIR", modes.FaceLabel);
        Press(modes, "Down");
        Assert.Equal(LooksMode.Hair, modes.Mode);
        Assert.Equal("$HAIR", modes.FaceLabel);
        Press(modes, "Down");
        Assert.Equal("Forehead", modes.FaceLabel);
        Assert.Equal(LooksMode.Face, modes.Mode);
    }

    [Fact]
    public void Women_have_no_beard_stop_and_body_mods_have_no_hair_stop()
    {
        var (_, female) = Make(sex: "female");
        Press(female, "F");
        Press(female, "Down", times: 11);
        Assert.Equal(LooksMode.Hair, female.Mode);

        var (_, bodyMod) = Make(LooksEdit.BodyMod);
        Press(bodyMod, "F");
        Press(bodyMod, "Up");
        Assert.Equal("$FACIAL HAIR", bodyMod.FaceLabel);
        Assert.Equal(LooksMode.Face, bodyMod.Mode);
    }

    [Fact]
    public void Sculpt_moves_the_three_axes_by_tenths_and_cancel_restores_the_opening_morph()
    {
        var (creator, modes) = Make();
        GoToNose(modes);

        Press(modes, "KeyDown");
        Assert.Equal(LooksMode.Sculpt, modes.Mode);
        Assert.Equal("Nose", modes.FaceLabel);
        Press(modes, "KeyUp");
        Press(modes, "KeyLeft");
        Press(modes, "Up");
        var morph = creator.GetFaceMorph(FaceMorphRegion.Nose);
        Assert.Equal(0.1f, morph.Scale, 3);
        Assert.Equal(0.1f, morph.Angle, 3);
        Assert.Equal(0.1f, morph.Position, 3);

        Press(modes, "Cancel");
        Assert.Equal(LooksMode.Face, modes.Mode);
        Assert.Equal(FaceMorphRegionState.Default(FaceMorphRegion.Nose), creator.GetFaceMorph(FaceMorphRegion.Nose));
    }

    [Fact]
    public void Sculpt_accept_keeps_the_change_and_the_wheel_only_slides_while_sculpting()
    {
        var (creator, modes) = Make();
        GoToNose(modes);

        Press(modes, "PageUp");
        Assert.Equal(0f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position);
        Press(modes, "KeyDown");
        Press(modes, "PageUp");
        Press(modes, "PageUp");
        Press(modes, "PageDown");
        Assert.Equal(0.1f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position, 3);
        Press(modes, "Accept");
        Assert.Equal(LooksMode.Face, modes.Mode);
        Assert.Equal(0.1f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position, 3);
    }

    [Fact]
    public void Held_sculpt_keys_wait_out_the_delay_then_repeat_on_the_interval_whatever_the_frame_time()
    {
        var (creator, modes) = Make();
        GoToNose(modes);
        Press(modes, "KeyDown");

        modes.BeginHold();
        modes.HoldRepeat("KeyUp", LooksModeController.RepeatDelay - 0.01);
        Assert.Equal(0f, creator.GetFaceMorph(FaceMorphRegion.Nose).Scale);
        modes.HoldRepeat("KeyUp", 0.02);
        Assert.Equal(0.1f, creator.GetFaceMorph(FaceMorphRegion.Nose).Scale, 3);
        modes.HoldRepeat("KeyUp", 2 * LooksModeController.RepeatInterval);
        Assert.Equal(0.3f, creator.GetFaceMorph(FaceMorphRegion.Nose).Scale, 3);
    }

    [Fact]
    public void Type_list_previews_the_selected_type_and_cancel_puts_the_opening_one_back()
    {
        var (creator, modes) = Make();
        GoToNose(modes);

        Press(modes, "T");
        Assert.Equal(LooksMode.Feature, modes.Mode);
        Assert.Equal("$TYPE", modes.PanelLabel);
        Assert.Equal(new[] { "Average", "Sharp", "Broad" }, modes.Rows.Select(r => r.Text));
        Press(modes, "Down", times: 2);
        Assert.Equal(2, creator.GetFaceMorph(FaceMorphRegion.Nose).TypeIndex);
        Press(modes, "Cancel");
        Assert.Equal(0, creator.GetFaceMorph(FaceMorphRegion.Nose).TypeIndex);
        Assert.Equal(LooksMode.Face, modes.Mode);
    }

    [Fact]
    public void Hair_style_list_leads_with_none_and_cancel_restores_the_hair()
    {
        var (creator, modes) = Make(LooksEdit.Haircut);

        Press(modes, "KeyDown");
        Assert.Equal(LooksMode.Feature, modes.Mode);
        Assert.Equal("$STYLE", modes.PanelLabel);
        Assert.Equal("$NONE", modes.Rows[0].Text);
        Assert.Equal("Casual", modes.Rows[1].Text);
        Assert.Equal(1, modes.SelectedRow);
        modes.SelectRow(0);
        Assert.Null(creator.SelectedHairFormKey);
        Press(modes, "Cancel");
        Assert.Equal(MaleHair, creator.SelectedHairFormKey);
        Assert.Equal(LooksMode.Hair, modes.Mode);
    }

    [Fact]
    public void Haircut_reaches_the_beard_list_with_the_type_key_for_men_only()
    {
        var (creator, modes) = Make(LooksEdit.Haircut);

        Assert.Contains("$FACIAL HAIR", HintTexts(modes));
        Press(modes, "T");
        Assert.Equal(LooksFeature.Beard, modes.Feature);
        Assert.Null(modes.FaceLabel);
        Press(modes, "Accept");
        Assert.Equal(LooksMode.Hair, modes.Mode);
        Assert.Equal(Beard, creator.SelectedFacialHairFormKey);

        var (_, woman) = Make(LooksEdit.Haircut, sex: "female");
        Assert.DoesNotContain("$FACIAL HAIR", HintTexts(woman));
    }

    [Fact]
    public void Done_is_vetoed_by_the_creator_and_only_the_creators_finished_event_closes()
    {
        var (creator, modes) = Make();
        var finished = new List<bool>();
        creator.Finished += finished.Add;
        Assert.True(creator.NameModel.BeginEdit());
        creator.NameModel.Editor!.ReplaceAll("   ", 3);

        Press(modes, "Done");

        Assert.Empty(finished);
        Assert.False(creator.IsFinished);
        Assert.Null(modes.FaceLabel);

        Assert.True(creator.SetPlayerName("Nate"));
        Press(modes, "Done");
        Assert.Equal(new[] { true }, finished);
        Assert.True(creator.IsFinished);
    }

    [Fact]
    public void Done_does_nothing_outside_the_start_screen_and_the_haircut_list()
    {
        var (creator, modes) = Make();

        Press(modes, "F");
        Press(modes, "Done");
        Assert.False(creator.IsFinished);

        var (haircut, hairModes) = Make(LooksEdit.Haircut);
        Press(hairModes, "Done");
        Assert.True(haircut.IsFinished);
    }

    [Fact]
    public void Start_hints_follow_the_edit_mode_and_sex_swapping()
    {
        Assert.Equal(new[] { "$$FACE 01", "$FACE", "$EXTRAS", "$SEX", "$BODY", "$DONE" }, HintTexts(Make().Modes));
        Assert.Equal(new[] { "$$FACE 01", "$FACE", "$EXTRAS", "$BODY", "$DONE" }, HintTexts(Make(allowSexSwap: false).Modes));
        Assert.Equal(new[] { "$FACE", "$EXTRAS", "$BODY", "$DONE" }, HintTexts(Make(LooksEdit.BodyMod).Modes));
        Assert.Equal(new[] { "$STYLE", "$FACIAL HAIR", "$COLOR", "$DONE" }, HintTexts(Make(LooksEdit.Haircut).Modes));
    }

    [Fact]
    public void Face_hints_disable_what_the_selection_cannot_do_and_color_has_no_data()
    {
        var (_, modes) = Make();
        Press(modes, "F");

        var none = modes.Hints();
        Assert.Equal(new[] { "$SCULPT", "$TYPE", "$COLOR", "$BACK" }, none.Select(h => h.Text));
        Assert.False(none[0].Enabled);
        Assert.False(none[1].Enabled);
        Assert.False(none[2].Enabled);
        Assert.True(none[3].Enabled);
        Press(modes, "KeyDown");
        Assert.Equal(LooksMode.Face, modes.Mode);

        Press(modes, "Down", times: 4);
        var nose = modes.Hints();
        Assert.True(nose[0].Enabled);
        Assert.True(nose[1].Enabled);
        Assert.False(nose[2].Enabled);
    }

    [Fact]
    public void Sculpt_hints_carry_the_axis_keys_and_secondary_keys_without_a_move_hint()
    {
        var (_, modes) = Make();
        GoToNose(modes);
        Press(modes, "KeyDown");

        var hints = modes.Hints();

        Assert.Equal(new[] { "$SLIDE", "$ROTATE", "$SCALE", "$ACCEPT", "$CANCEL" }, hints.Select(h => h.Text));
        Assert.Equal(("A", 'G', "D", 'L'), (hints[1].Key, hints[1].Glyph, hints[1].Key2, hints[1].Glyph2));
        Assert.Equal(("S", 'q', "W"), (hints[2].Key, hints[2].Glyph, hints[2].Key2));
    }

    [Fact]
    public void Extras_open_the_category_list_and_the_first_extra_is_only_a_temporary_preview()
    {
        var (creator, modes) = Make();

        Press(modes, "Accept");
        Assert.Equal("$EXTRAS", modes.PanelLabel);
        Assert.Equal(new[] { string.Empty }, modes.Rows.Select(r => r.Text));
        Assert.Equal(new[] { "$SELECT", "$REMOVE ALL", "$BACK" }, HintTexts(modes));
        Assert.False(modes.Hints()[1].Enabled);

        Press(modes, "Accept");
        Assert.Equal(LooksFeature.Extras, modes.Feature);
        Assert.Equal(string.Empty, modes.PanelLabel);
        Assert.Equal("lipstick", creator.GetExtra(CharGenExtraCategory.Makeup)?.Id);
        Assert.Equal(new[] { "$ACCEPT", "$APPLY", "$CANCEL" }, HintTexts(modes));

        Press(modes, "Down");
        Assert.Equal("blush", creator.GetExtra(CharGenExtraCategory.Makeup)?.Id);

        Press(modes, "Cancel");
        Assert.Null(creator.GetExtra(CharGenExtraCategory.Makeup));
        Assert.Equal(LooksMode.FeatureCategory, modes.Mode);
    }

    [Fact]
    public void Apply_keeps_an_extra_leaving_without_apply_drops_the_preview_and_remove_all_clears()
    {
        var (creator, modes) = Make();
        Press(modes, "Accept");
        Press(modes, "Accept");
        Press(modes, "Down");

        Press(modes, "Space");
        Assert.Equal("$REMOVE", modes.Hints()[1].Text);
        Press(modes, "Up");
        Assert.Equal("lipstick", creator.GetExtra(CharGenExtraCategory.Makeup)?.Id);
        Assert.Equal("$APPLY", modes.Hints()[1].Text);

        Press(modes, "Accept");
        Assert.Equal("blush", creator.GetExtra(CharGenExtraCategory.Makeup)?.Id);
        Assert.Equal(LooksMode.FeatureCategory, modes.Mode);
        Assert.True(modes.Hints()[1].Enabled);

        Press(modes, "R");
        Assert.Null(creator.GetExtra(CharGenExtraCategory.Makeup));
    }

    [Fact]
    public void Pressing_a_row_acts_like_accept_and_selecting_a_row_previews_it()
    {
        var (creator, modes) = Make();
        Press(modes, "Accept");
        modes.PressRow();
        modes.SelectRow(1);
        Assert.Equal("blush", creator.GetExtra(CharGenExtraCategory.Makeup)?.Id);

        modes.PressRow();

        Assert.Equal(LooksMode.FeatureCategory, modes.Mode);
        Assert.Null(creator.GetExtra(CharGenExtraCategory.Makeup));
    }

    [Fact]
    public void Weight_point_is_the_triangle_centroid_and_only_moves_the_body_in_body_mode()
    {
        var (creator, modes) = Make();
        var (x, y) = modes.WeightPoint;
        Assert.Equal(0.5053, x, 3);
        Assert.Equal(0.5813, y, 3);

        modes.WeightPointChange(1.05 / 200, 174.0 / 200);
        Assert.Equal(1f / 3f, creator.BodyWeights.Thin, 3);
        Assert.False(modes.TriangleVisible);

        Press(modes, "B");
        Assert.True(modes.TriangleVisible);
        modes.WeightPointChange(1.05 / 200, 174.0 / 200);
        Assert.Equal(1f, creator.BodyWeights.Thin, 3);
        modes.WeightPointChange(101.05 / 200, 0.8 / 200);
        Assert.Equal(1f, creator.BodyWeights.Muscular, 3);
        modes.WeightPointChange(201.05 / 200, 174.0 / 200);
        Assert.Equal(1f, creator.BodyWeights.Large, 3);

        Press(modes, "Cancel");
        Assert.Equal(1f / 3f, creator.BodyWeights.Thin, 3);
        Assert.Equal(LooksMode.Start, modes.Mode);

        Press(modes, "B");
        modes.WeightPointChange(1.05 / 200, 174.0 / 200);
        Press(modes, "Accept");
        Assert.Equal(LooksMode.Start, modes.Mode);
        Assert.Equal(1f, creator.BodyWeights.Thin, 3);
    }

    [Fact]
    public void Art_shows_the_triangle_tick_only_in_body_mode_and_moves_it_from_its_home()
    {
        var (_, modes) = Make();
        var start = LooksMenuArt.Build(modes, SwfTranslations.Empty, false);
        Assert.Contains(LooksMenuArt.WeightTriangle, start.Hide);
        Assert.Contains(LooksMenuArt.FeaturePanel, start.Hide);
        Assert.Empty(start.Place);

        Press(modes, "B");
        var body = LooksMenuArt.Build(modes, SwfTranslations.Empty, false);
        Assert.Contains(LooksMenuArt.WeightTriangle, body.Show);
        Assert.Equal(1.0, body.Alpha[LooksMenuArt.WeightTriangle]);
        var place = body.Place[LooksMenuArt.WeightTick];
        Assert.Equal(3.525, place.Tx, 3);
        Assert.Equal(7.133, place.Ty, 3);
    }

    [Fact]
    public void Triangle_mouse_points_are_clamped_to_the_two_hundred_unit_square()
    {
        Assert.Equal((0.5, 0.25), LooksMenuArt.TrianglePoint(100, 50));
        Assert.Equal((0.0, 1.0), LooksMenuArt.TrianglePoint(-5, 260));
    }

    [Fact]
    public void Labels_resolve_dollar_keys_through_translations_and_uppercase_everything_else()
    {
        var words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$FACE\tFace\n$EXTRAS\tExtras\n"));

        Assert.Equal("Extras", LooksMenuArt.Label(words, "$EXTRAS"));
        Assert.Equal("Face 01", LooksMenuArt.Label(words, "$$FACE 01"));
        Assert.Equal("NOSE", LooksMenuArt.Label(words, "Nose"));
        Assert.Equal("FACE 01", LooksMenuArt.Label(SwfTranslations.Empty, "$$FACE 01"));
        Assert.Equal("FACIAL HAIR", LooksMenuArt.Label(SwfTranslations.Empty, "$FACIAL HAIR"));
    }

    [Fact]
    public void Art_text_and_rows_come_from_the_mode_machine_with_no_invented_strings()
    {
        var (_, modes) = Make();
        Press(modes, "Accept");

        var bindings = LooksMenuArt.Build(modes, SwfTranslations.Empty, false);

        Assert.Equal("EXTRAS", bindings.Text[LooksMenuArt.PanelLabel]);
        Assert.Equal(string.Empty, bindings.Text[LooksMenuArt.FacePartLabel]);
        var row = Assert.Single(bindings.Sprites);
        Assert.Equal((LooksMenuArt.EntryTemplate, LooksMenuArt.List), (row.Template, row.Parent));
        Assert.Equal(string.Empty, row.Overrides![LooksMenuArt.EntryText].Text);
        Assert.DoesNotContain(LooksMenuArt.FeaturePanel, bindings.Hide);
    }

    [Fact]
    public void Rows_clone_the_real_list_entry_with_selected_ink_border_and_the_applied_icon()
    {
        var (_, modes) = Make(LooksEdit.Haircut);
        Press(modes, "KeyDown");

        var rows = LooksMenuArt.Build(modes, SwfTranslations.Empty, false).Sprites;

        Assert.Equal(("FeatureListEntry", "looks_entry"), (LooksMenuArt.EntrySymbol, Assert.Single(LooksMenuArt.Templates()).Name));
        Assert.Equal(new[] { "NONE", "CASUAL" }, rows.Select(r => r.Overrides![LooksMenuArt.EntryText].Text));
        Assert.Equal(new[] { 0.0, 1.0 }, rows.Select(r => r.Overrides![LooksMenuArt.EntryBorder].Alpha!.Value));
        Assert.Equal(new uint?[] { LooksMenuArt.Ink, LooksMenuArt.SelectedInk }, rows.Select(r => r.Overrides![LooksMenuArt.EntryText].Rgb));
        Assert.Equal(new[] { 0.0, 1.0 }, rows.Select(r => r.Overrides![LooksMenuArt.EntryEquip].Alpha!.Value));
        Assert.Equal(new uint?[] { LooksMenuArt.Ink, LooksMenuArt.SelectedInk }, rows.Select(r => r.Overrides![LooksMenuArt.EntryEquip].Rgb));
        Assert.Equal((1.0, 1.0, 1.0, 0.0), SwfCloneFit.Tint(LooksMenuArt.Ink, 0.0));
        Assert.Equal((0.0, 0.0, 0.0, 1.0), SwfCloneFit.Tint(LooksMenuArt.SelectedInk, 1.0));
        Assert.Equal((1.0, 1.0, 1.0, 0.5), SwfCloneFit.Tint(null, 0.5));

        modes.SelectRow(0);
        Assert.Equal(new[] { false, true }, modes.Rows.Select(r => r.Applied));
    }

    [Fact]
    public void Extras_rows_mark_the_applied_extra_and_repeat_events_only_raise_changed_on_a_change()
    {
        var (_, modes) = OpenExtras(Catalog());
        var raised = 0;
        modes.Changed += () => raised++;

        modes.RepeatEvent("Up");
        Assert.Equal(0, raised);

        Press(modes, "Space");
        Assert.Equal(new[] { true, false }, modes.Rows.Select(r => r.Applied));
        Assert.Equal(1, raised);

        modes.RepeatEvent("KeyDown");
        Assert.Equal(2, raised);
    }

    [Fact]
    public void Face_label_is_hidden_in_every_haircut_mode_but_the_hair_screen()
    {
        var (_, modes) = Make(LooksEdit.Haircut);
        Assert.Equal("$HAIR", modes.FaceLabel);

        Press(modes, "KeyDown");
        Assert.Null(modes.FaceLabel);
    }

    [Fact]
    public void Row_window_writes_the_scroll_position_back_with_eight_visible_rows()
    {
        var scroll = new SwfScroll();
        var rows = Enumerable.Range(0, 12).Select(i => new SwfListRow("R" + i, i == 10)).ToList();

        var window = LooksMenuArt.Window(scroll, rows);

        Assert.Equal(8, window.Rows.Count);
        Assert.Equal(3, window.First);
        Assert.Equal(3, scroll.First(LooksMenuArt.ScrollKey));
        Assert.True(window.MoreAbove);
        Assert.True(window.MoreBelow);
    }

    [Fact]
    public void Hint_bar_uses_glyphs_on_a_controller_and_keys_on_a_keyboard_with_disabled_state()
    {
        var (_, modes) = Make();

        var pad = LooksMenuArt.Bar(modes, SwfTranslations.Empty, true);
        var keys = LooksMenuArt.Bar(modes, SwfTranslations.Empty, false);

        Assert.Equal("FACE 01", pad[0].Text);
        Assert.Equal(('I', 'N', string.Empty), (pad[0].Glyph, pad[0].Glyph2, pad[0].Key));
        Assert.Equal(("A", "D", SwfHintBars.NoGlyph), (keys[0].Key, keys[0].Key2, keys[0].Glyph));

        Press(modes, "F");
        var face = LooksMenuArt.Bar(modes, SwfTranslations.Empty, false);
        Assert.False(face.Single(h => h.Text == "COLOR").Enabled);
        Assert.True(face.Single(h => h.Text == "BACK").Enabled);
    }

    [Fact]
    public void Bindings_signature_changes_with_the_secondary_key_and_the_enabled_state()
    {
        static string Sign(SwfBarHint hint)
        {
            var b = new SwfBindings();
            b.HintBars.Add(new SwfHintBar("bar", new[] { hint }));
            return b.Signature();
        }

        var baseline = Sign(new SwfBarHint("A", 'A', "TEXT"));

        Assert.NotEqual(baseline, Sign(new SwfBarHint("A", 'A', "TEXT", "D", 'N')));
        Assert.NotEqual(baseline, Sign(new SwfBarHint("A", 'A', "TEXT", Enabled: false)));
        Assert.NotEqual(baseline, Sign(new SwfBarHint("A", 'A', "TEXT", Enabled2: false)));
        Assert.Equal(baseline, Sign(new SwfBarHint("A", 'A', "TEXT")));
    }

    [Fact]
    public void Extras_modifier_hint_is_a_percent_without_tints_and_a_color_stepper_with_several()
    {
        var plain = Catalog() with { TintColors = Array.Empty<CharGenColorSwatch>() };
        var rich = Catalog() with { TintColors = new[] { new CharGenColorSwatch("a", "A", 1, 0, 0), new CharGenColorSwatch("b", "B", 0, 1, 0) } };

        var (_, percent) = OpenExtras(plain);
        Assert.Equal("100%", percent.Hints()[0].Text);
        Press(percent, "KeyLeft");
        Assert.Equal("99%", percent.Hints()[0].Text);

        var (creator, color) = OpenExtras(rich);
        Assert.Equal("$$COLOR 01", color.Hints()[0].Text);
        Assert.False(color.Hints()[0].Enabled);
        Assert.True(color.Hints()[0].Enabled2);
        Press(color, "KeyRight");
        Assert.Equal("$$COLOR 02", color.Hints()[0].Text);
        Assert.Equal("b", creator.GetExtra(CharGenExtraCategory.Makeup)?.ColorFormKey);
    }

    private static (CharacterCreatorController Creator, LooksModeController Modes) OpenExtras(CharGenCatalog catalog)
    {
        var creator = new CharacterCreatorController(catalog, CharGenAppearanceState.Default("male", "Nate", "m1"));
        var modes = new LooksModeController(creator);
        Press(modes, "Accept");
        Press(modes, "Accept");
        return (creator, modes);
    }
}

public class ActorIdleClipTests
{
    [Theory]
    [InlineData(@"Actors\Character\Animations\Sink\SinkFacegen_M1.hkx")]
    [InlineData(@"Meshes\Actors\Character\Animations\Sink\SinkFacegen_M1.hkx")]
    [InlineData(@"Data\Meshes\Actors\Character\Animations\Sink\SinkFacegen_M1.hkx")]
    [InlineData("  /actors/character/animations/sink/sinkfacegen_m1.hkx ")]
    public void AnAnimationFileBecomesTheArchiveEntry(string file)
    {
        Assert.Equal("meshes/actors/character/animations/sink/sinkfacegen_m1.hkx", ActorIdleClip.Entry(file));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData(@"Actors\Character\Behaviors\RaiderRootBehavior.xml")]
    [InlineData(@"C:\Games\Meshes\idle.hkx")]
    [InlineData(@"Actors\..\..\idle.hkx")]
    public void AFileThatIsNotASafeClipHasNoEntry(string? file)
    {
        Assert.Null(ActorIdleClip.Entry(file));
    }
}

public class PlayerFallbackClipsTests
{
    private static string Pick(HashSet<string> loaded) =>
        PlayerFallbackClips.FirstAvailable(loaded.Contains, "RunForward", "WalkForward");
    [Fact]
    public void TheRunClipWinsWhenItIsLoaded()
    {
        Assert.Equal("RunForward", Pick(new HashSet<string> { "Idle", "RunForward", "WalkForward" }));
    }
    [Fact]
    public void AMissingRunClipFallsBackToWalk()
    {
        Assert.Equal("WalkForward", Pick(new HashSet<string> { "Idle", "WalkForward" }));
    }
    [Fact]
    public void WithNeitherGaitTheIdleClipStandsIn()
    {
        Assert.Equal("Idle", Pick(new HashSet<string> { "Idle" }));
        Assert.Equal("Idle", PlayerFallbackClips.Required);
    }
    [Fact]
    public void AnUnloadedIdleVariantFallsBackToTheRequiredIdleClip()
    {
        Assert.Equal("Idle", PlayerFallbackClips.FirstAvailable(new HashSet<string> { "Idle" }.Contains, "SneakIdle"));
    }
    [Fact]
    public void AnUnchangedUnloadableClipIsSkippedButAnyChangedStampIsRetried()
    {
        var stamps = new UnloadableClipStamps();
        stamps.Record("res://walk.res", 100, 12);
        Assert.True(stamps.IsKnownBad("res://walk.res", 100, 12));
        Assert.False(stamps.IsKnownBad("res://walk.res", 101, 12));
        Assert.False(stamps.IsKnownBad("res://walk.res", 100, 4096));
        Assert.False(stamps.IsKnownBad("res://run.res", 100, 12));
    }

    [Fact]
    public void TheClipStampNeverOpensTheFileAndAnUnchangedBadClipIsLoadedOnce()
    {
        string file = Path.Combine(Path.GetTempPath(), "ClipStamp_" + Guid.NewGuid().ToString("N") + ".res");
        try
        {
            Assert.Equal((0UL, 0UL), UnloadableClipStamps.Stat(file));
            File.WriteAllText(file, "bad");
            var stamps = new UnloadableClipStamps();
            int loads = 0;
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                for (int retry = 0; retry < 5; retry++)
                {
                    var (modified, length) = UnloadableClipStamps.Stat(file);
                    if (stamps.IsKnownBad(file, modified, length)) continue;
                    loads++;
                    stamps.Record(file, modified, length);
                }
                Assert.Equal(3UL, UnloadableClipStamps.Stat(file).Length);
            }
            Assert.Equal(1, loads);
            File.WriteAllText(file, "replaced");
            var replaced = UnloadableClipStamps.Stat(file);
            Assert.False(stamps.IsKnownBad(file, replaced.Modified, replaced.Length));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void IdleAttachGateWaitsForTheFileRecordsUnloadableOnceAndRetriesAfterStampChange()
    {
        const string idle = "res://player/Idle.res";
        var stamps = new UnloadableClipStamps();

        Assert.Null(IdleClipAttachGate.Decide(false, stamps, idle, 0, 0, false));

        Assert.True(IdleClipAttachGate.Decide(true, stamps, idle, 9, 64, true));
        Assert.False(IdleClipAttachGate.Decide(true, stamps, idle, 9, 64, false));
        Assert.False(IdleClipAttachGate.Decide(true, stamps, idle, 9, 64, false));
        Assert.True(IdleClipAttachGate.Decide(true, stamps, idle, 9, 65, true));
        Assert.True(IdleClipAttachGate.Decide(true, stamps, idle, 10, 64, true));
    }

    [Theory]
    [InlineData(false, "meshes/actors/character/animations/mt/neutral/posea_idle1.hkx")]
    [InlineData(true, "meshes/actors/character/animations/mt/neutral/female/posea_idle1.hkx")]
    public void RelaxedIdleEntrySelectsMaleAndFemaleNeutralPoses(bool female, string expected)
    {
        Assert.Equal(expected, PlayerFallbackClips.RelaxedIdleEntry(female));
    }

    [Theory]
    [InlineData(false, false, true, PlayerFallbackClips.NeutralIdle)]
    [InlineData(false, true, true, PlayerFallbackClips.NeutralIdle)]
    [InlineData(true, true, true, PlayerFallbackClips.NeutralIdle)]
    [InlineData(true, false, true, PlayerFallbackClips.Required)]
    [InlineData(false, false, false, PlayerFallbackClips.Required)]
    [InlineData(false, true, false, PlayerFallbackClips.Required)]
    public void StandingIdleUsesRelaxedNeutralUnlessWeaponDrawnOutsideCharGen(
        bool weaponDrawn, bool charGenActive, bool hasNeutralIdle, string expected)
    {
        Assert.Equal(expected, PlayerFallbackClips.StandingIdleClip(weaponDrawn, charGenActive, hasNeutralIdle));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void CharGenKeepsPlayerAnimationProcessingWhilePaused(bool charGenActive, bool expected)
    {
        Assert.Equal(expected, PlayerFallbackClips.ShouldProcessWhilePaused(charGenActive));
    }
}

public class RecordPlayerStatusTests
{
    sealed class Live : IPlayerStatusSource
    {
        public string? PlayerName => "Nora";

        public double? Health => 40;

        public double? MaxHealth => 100;

        public double? PendingHealthGain => 5;

        public double? Radiation => 2;

        public IReadOnlyList<DamageTotal>? DamageTotals => null;

        public IReadOnlyList<DamageTotal>? ResistTotals => null;

        public AidSupply? Stimpak => new("Stimpak", 3);

        public AidSupply? RadAway => null;

        public IReadOnlyList<EffectSource> Effects => [];

        public List<SpecialEntry> SpecialList { get; } = [];

        public List<OwnedPerk> PerkList { get; } = [];

        public IReadOnlyList<SpecialEntry> Special => SpecialList;

        public IReadOnlyList<OwnedPerk> Perks => PerkList;

        public bool ReadOnly => true;

        public LimbCondition? Limb(LimbKind limb) => new(0.5, limb == LimbKind.Head);
    }

    internal static FakeRecord PerkOf(FakeRecord record, string description, string? next)
    {
        record.Scalars["PERK\\Description"] = description;
        if (next is not null) record.Scalars["PERK\\NextPerk"] = next;
        return record;
    }

    static FakeRecordReader Data()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "AVIF", "Strength", "Strength");
        PerkOf(reader.Add("000002:a.esm", "PERK", "Gunslinger01", "Gunslinger"), "More damage.", "000003:a.esm");
        PerkOf(reader.Add("000003:a.esm", "PERK", "Gunslinger02", "Gunslinger"), "Even more damage.", "000002:a.esm");
        return reader;
    }

    [Fact]
    public void ForwardsVitalsAndLiveState()
    {
        var status = new RecordPlayerStatusSource(new Live(), Data());

        Assert.Equal(("Nora", 40.0, 100.0, 5.0, 2.0, true), (status.PlayerName, status.Health, status.MaxHealth, status.PendingHealthGain, status.Radiation, status.ReadOnly));
        Assert.Equal(3, status.Stimpak!.Count);
        Assert.True(status.Limb(LimbKind.Head)!.Crippled);
    }

    [Fact]
    public void SpecialNamesComeFromRecordsByEditorIdOrKeyAndDescriptionsStayLive()
    {
        var live = new Live();
        live.SpecialList.Add(new SpecialEntry("Strength", "STR", 6, 1));
        live.SpecialList.Add(new SpecialEntry("000001:a.esm", "x", 3));
        live.SpecialList.Add(new SpecialEntry("Nothing", "Unknown stat", 2, 0, "kept"));

        var special = new RecordPlayerStatusSource(live, Data()).Special;

        Assert.Equal(new SpecialEntry("Strength", "Strength", 6, 1), special[0]);
        Assert.Equal(new SpecialEntry("000001:a.esm", "Strength", 3), special[1]);
        Assert.Equal(new SpecialEntry("Nothing", "Unknown stat", 2, 0, "kept"), special[2]);
    }

    [Fact]
    public void KeyOfTheWrongRecordTypeIsLeftAlone()
    {
        var live = new Live();
        live.SpecialList.Add(new SpecialEntry("000002:a.esm", "Perk-ish", 1));

        Assert.Equal("Perk-ish", new RecordPlayerStatusSource(live, Data()).Special[0].Name);
    }

    [Fact]
    public void PerkRanksFollowTheNextPerkChainWithoutLooping()
    {
        var live = new Live();
        live.PerkList.Add(new OwnedPerk("Gunslinger01", "old", 2, ["fallback"]));

        var perk = new RecordPlayerStatusSource(live, Data()).Perks.Single();

        Assert.Equal("Gunslinger", perk.Name);
        Assert.Equal(2, perk.Rank);
        Assert.Equal(["More damage.", "Even more damage."], perk.RankDescriptions);
    }

    [Fact]
    public void PerkWithoutDescriptionsKeepsTheLiveOnes()
    {
        var reader = new FakeRecordReader();
        PerkOf(reader.Add("000007:a.esm", "PERK", "Bare", "Bare perk"), "", null);
        var live = new Live();
        live.PerkList.Add(new OwnedPerk("Bare", "old", 1, ["fallback"]));

        var perk = new RecordPlayerStatusSource(live, reader).Perks.Single();

        Assert.Equal("Bare perk", perk.Name);
        Assert.Equal(["fallback"], perk.RankDescriptions);
    }

    [Fact]
    public void PerkWithUnknownIdIsUntouched()
    {
        var live = new Live();
        var original = new OwnedPerk("Gone", "Gone perk", 1, ["x"]);
        live.PerkList.Add(original);

        Assert.Equal(original, new RecordPlayerStatusSource(live, Data()).Perks.Single());
    }

    [Fact]
    public void DescribedListsAreCachedUntilTheLiveListChanges()
    {
        var reader = Data();
        var live = new Live();
        live.SpecialList.Add(new SpecialEntry("000001:a.esm", "x", 3));
        live.PerkList.Add(new OwnedPerk("Gunslinger01", "old", 1, ["f"]));
        var status = new RecordPlayerStatusSource(live, reader);

        var first = status.Special;
        _ = status.Perks;
        var calls = reader.SignatureCalls;
        Assert.Same(first, status.Special);
        _ = status.Perks;

        Assert.Equal(calls, reader.SignatureCalls);

        live.SpecialList.Add(new SpecialEntry("000001:a.esm", "x", 4));

        Assert.Equal(2, status.Special.Count);
        Assert.NotSame(first, status.Special);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using System.Numerics;
using Xunit;



public class CharacterSheetTests
{
    static readonly GenericCharacterData Data = new();

    static Dictionary<string, double> BaseInputs() => Data.Stats.ToDictionary(s => s.Id, s => (double)s.Min);

    static CharacterSheetModel Make(params DerivedStat[] extra) =>
        new(Data.DerivedStats.Concat(extra).ToArray(), BaseInputs());

    [Fact]
    public void Without_a_pending_change_every_row_shows_the_same_value_before_and_after()
    {
        var sheet = Make();

        Assert.Equal(2, sheet.Rows.Count);
        Assert.All(sheet.Rows, row => Assert.Equal(row.Current, row.After));
        Assert.Equal(2, sheet.Rows[0].Current);
        Assert.Equal(2, sheet.Rows[1].Current);
        Assert.All(sheet.Rows, row => Assert.Equal(SheetChange.None, row.Change));
    }

    [Fact]
    public void A_pending_input_change_shows_current_to_after_only_on_the_rows_it_affects()
    {
        var sheet = Make();

        sheet.SetPending(new Dictionary<string, double> { ["s1"] = 4 });

        var row = Assert.Single(sheet.Rows, r => r.Changed);
        Assert.Equal("d1", row.Id);
        Assert.Equal("Total of 1 and 2", row.Label);
        Assert.Equal(2, row.Current);
        Assert.Equal(5, row.After);
        Assert.Equal(3, row.Delta);
        Assert.Equal(SheetChange.Better, row.Change);
        Assert.Equal(SheetChange.None, sheet.Rows[1].Change);
    }

    [Fact]
    public void A_stat_where_lower_is_better_reports_a_rise_as_worse()
    {
        var sheet = Make(new DerivedStat("w", "Load", v => v["s1"] * 3, HigherIsBetter: false));

        sheet.SetPending(new Dictionary<string, double> { ["s1"] = 2 });

        var row = sheet.Rows.Single(r => r.Id == "w");
        Assert.Equal(3, row.Current);
        Assert.Equal(6, row.After);
        Assert.Equal(SheetChange.Worse, row.Change);

        sheet.SetPending(new Dictionary<string, double> { ["s1"] = 1 });
        Assert.Equal(SheetChange.None, sheet.Rows.Single(r => r.Id == "w").Change);
    }

    [Fact]
    public void Preview_can_be_fed_straight_from_a_stat_allocation()
    {
        var allocation = new StatAllocationModel(Data.Stats, Data.StatPoints, true, Data.StatPresets);
        var sheet = Make();

        allocation.ApplyPreset("Even");
        sheet.SetPending(allocation.Values);

        Assert.Equal(2, sheet.Rows.Count(r => r.Changed));
        Assert.Equal(2, sheet.Rows[0].Current);
        Assert.Equal(4, sheet.Rows[0].After);
        Assert.Equal(2, sheet.Rows[1].Current);
        Assert.Equal(4, sheet.Rows[1].After);

        allocation.Undo();
        sheet.SetPending(allocation.Values);
        Assert.DoesNotContain(sheet.Rows, r => r.Changed);
    }

    [Fact]
    public void Changed_fires_on_every_pending_change()
    {
        var sheet = Make();
        var count = 0;
        sheet.Changed += () => count++;

        sheet.SetPending(new Dictionary<string, double> { ["s1"] = 3 });
        sheet.SetPending(new Dictionary<string, double> { ["s1"] = 4 });
        Assert.Equal(2, count);
    }

    [Fact]
    public void Duplicate_derived_ids_are_rejected()
    {
        var twice = new[] { Data.DerivedStats[0], Data.DerivedStats[0] };

        Assert.Throws<ArgumentException>(() => new CharacterSheetModel(twice, BaseInputs()));
    }
}





}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using System.Numerics;
using System.Text;
using Xunit;


public class CompanionRecruitTests
{
    const string Ann = "00AA:A.esm";
    const string Bob = "00BB:A.esm";

    [Fact]
    public void An_actor_without_the_companion_script_cannot_be_asked()
    {
        var roster = new CompanionRoster();

        Assert.False(CompanionRecruit.CanAsk(false, roster, Ann));
        Assert.False(CompanionRecruit.Ask(false, roster, Ann, "0A01:A.esm"));
        Assert.Null(roster.Current);
    }

    [Fact]
    public void A_disallowed_or_current_companion_or_empty_key_cannot_be_asked()
    {
        var roster = new CompanionRoster();
        roster.SetDisallowed(Bob, true);
        roster.Recruit(Ann, "0A01:A.esm");

        Assert.False(CompanionRecruit.CanAsk(true, roster, Bob));
        Assert.False(CompanionRecruit.CanAsk(true, roster, Ann));
        Assert.False(CompanionRecruit.CanAsk(true, roster, ""));
    }

    [Fact]
    public void Asking_a_possible_companion_fills_the_roster_and_the_companion_menu_has_no_come_with_me()
    {
        var roster = new CompanionRoster();

        Assert.True(CompanionRecruit.Ask(true, roster, Ann, "0A01:A.esm"));

        Assert.True(roster.IsCompanion(Ann));
        Assert.DoesNotContain(CompanionMenuEntry.ComeWithMe, CompanionCommandMenu.Entries(true, FollowerState.Follow, false, CompanionMenuLocks.None));
        Assert.Contains(CompanionMenuEntry.ComeWithMe, CompanionCommandMenu.Entries(false, FollowerState.Follow, CompanionRecruit.CanAsk(true, roster, Bob), CompanionMenuLocks.None));
    }

    [Fact]
    public void The_menu_offers_come_with_me_only_while_the_actor_can_be_asked()
    {
        var roster = new CompanionRoster();
        roster.SetDisallowed(Bob, true);

        var entries = CompanionCommandMenu.Entries(false, FollowerState.Follow, CompanionRecruit.CanAsk(true, roster, Bob), CompanionMenuLocks.None);

        Assert.Equal(new[] { CompanionMenuEntry.Talk }, entries.ToArray());
    }
}




}

namespace OpenCw.Ui.Tests
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;


public class MovementReadGateTests
{
    [Theory]
    [InlineData(false, MovementReadGate.Unread, 7, false, MovementReadStep.Defer)]
    [InlineData(false, 6, 7, true, MovementReadStep.Defer)]
    [InlineData(false, 7, 7, false, MovementReadStep.Hold)]
    [InlineData(true, 7, 7, false, MovementReadStep.Hold)]
    [InlineData(true, 7, 7, true, MovementReadStep.Hold)]
    [InlineData(true, 6, 7, false, MovementReadStep.Read)]
    [InlineData(true, MovementReadGate.Unread, 0, false, MovementReadStep.Read)]
    [InlineData(true, MovementReadGate.Unread, 7, false, MovementReadStep.Read)]
    [InlineData(true, 6, 7, true, MovementReadStep.Defer)]
    [InlineData(true, MovementReadGate.Unread, 7, true, MovementReadStep.Defer)]
    public void A_new_session_with_a_load_order_reads_once_the_lifetime_lock_is_free(bool loadOrder, int readSession, int session, bool lockHeld, MovementReadStep step) =>
        Assert.Equal(step, MovementReadGate.Decide(loadOrder, readSession, session, lockHeld));

    [Fact]
    public void Resolve_holds_the_cached_set_without_touching_the_session()
    {
        var session = 4;
        var resolved = MovementReadGate.Resolve(ref session, 9, true, 4, false, 1, () => 2);
        Assert.Equal(9, resolved);
        Assert.Equal(4, session);
    }

    [Fact]
    public void Resolve_on_a_new_session_reads_once_and_stamps_the_session()
    {
        var session = 3;
        var calls = 0;
        var resolved = MovementReadGate.Resolve(ref session, 9, true, 8, false, 1, () => { calls++; return 6; });
        Assert.Equal(6, resolved);
        Assert.Equal(8, session);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Resolve_under_a_held_lock_resets_to_built_in_instead_of_keeping_stale_speeds()
    {
        var session = 5;
        var calls = 0;
        var resolved = MovementReadGate.Resolve(ref session, 99, true, 6, true, 1, () => { calls++; return 2; });
        Assert.Equal(1, resolved);
        Assert.Equal(MovementReadGate.Unread, session);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Resolve_after_a_deferred_session_reads_on_the_next_unlocked_call()
    {
        var session = 5;
        MovementReadGate.Resolve(ref session, 50, true, 6, true, 1, () => 2);
        var calls = 0;
        var resolved = MovementReadGate.Resolve(ref session, 1, true, 6, false, 1, () => { calls++; return 7; });
        Assert.Equal(7, resolved);
        Assert.Equal(6, session);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Resolve_that_throws_leaves_the_session_unstamped_so_the_next_call_retries()
    {
        var session = 3;
        Assert.Throws<InvalidOperationException>(() =>
        {
            MovementReadGate.Resolve(ref session, 9, true, 8, false, 1, () => throw new InvalidOperationException("reader closed"));
        });
        Assert.Equal(3, session);
        Assert.Equal(6, MovementReadGate.Resolve(ref session, 9, true, 8, false, 1, () => 6));
        Assert.Equal(8, session);
    }

    static readonly MovementUnits Builtin = new(
        VanillaMovementSlots.Default.Units,
        VanillaMovementSlots.Sneak.Units,
        VanillaMovementSlots.Swim.Units,
        VanillaMovementSlots.Sighted.Units,
        VanillaMovementSlots.PowerArmor.Units);

    static FakeRecordReader Records(float walk)
    {
        var reader = new FakeRecordReader();
        var ids = new[]
        {
            "03580D:Fallout4.esm", "03580E:Fallout4.esm", "03580F:Fallout4.esm", "035810:Fallout4.esm", "035811:Fallout4.esm",
        };
        for (var i = 0; i < VanillaMovementSlots.All.Count; i++)
        {
            var record = reader.Add(ids[i], "MOVT", VanillaMovementSlots.All[i].EditorId);
            foreach (var path in MovementTypeSpeeds.All)
                record.Scalars[path] = walk.ToString(CultureInfo.InvariantCulture);
        }
        return reader;
    }

    [Fact]
    public void A_read_result_is_stored_and_reused_across_ticks_of_the_same_session()
    {
        var reads = 0;
        var reader = Records(120f);
        var session = new MovementReadSession<MovementUnits>(
            Builtin, () => { reads++; return VanillaMovementSlots.ReadAll(reader); });
        var first = session.Current(true, 4, false);
        Assert.Equal(120f, first.Default.Forward.Walk);
        Assert.Equal(120f, session.Set.Default.Forward.Walk);
        Assert.Equal(4, session.Session);
        Assert.Equal(1, reads);
        Assert.Equal(first, session.Current(true, 4, false));
        Assert.Equal(first, session.Current(true, 4, true));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void A_reload_reads_the_new_session_and_replaces_the_stored_units()
    {
        var reads = 0;
        var reader = Records(120f);
        var session = new MovementReadSession<MovementUnits>(
            Builtin, () => { reads++; return VanillaMovementSlots.ReadAll(reader); });
        Assert.Equal(120f, session.Current(true, 4, false).Default.Forward.Walk);
        reader = Records(130f);
        Assert.Equal(130f, session.Current(true, 5, false).Default.Forward.Walk);
        Assert.Equal(130f, session.Set.PowerArmor.Right.Walk);
        Assert.Equal(5, session.Session);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void A_new_session_under_a_held_lock_keeps_the_builtin_until_the_lock_frees()
    {
        var reads = 0;
        var reader = Records(120f);
        var session = new MovementReadSession<MovementUnits>(
            Builtin, () => { reads++; return VanillaMovementSlots.ReadAll(reader); });
        Assert.Equal(Builtin, session.Current(true, 4, true));
        Assert.Equal(0, reads);
        Assert.Equal(MovementReadGate.Unread, session.Session);
        Assert.Equal(120f, session.Current(true, 4, false).Default.Forward.Walk);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void A_locked_new_session_does_not_keep_the_previous_sessions_speeds()
    {
        var reader = Records(120f);
        var session = new MovementReadSession<MovementUnits>(
            Builtin, () => VanillaMovementSlots.ReadAll(reader));
        Assert.Equal(120f, session.Current(true, 4, false).Default.Forward.Walk);
        Assert.Equal(Builtin, session.Current(true, 5, true));
        Assert.Equal(Builtin, session.Set);
    }

    [Fact]
    public void A_failed_read_keeps_the_builtin_logs_once_and_spaces_its_retries()
    {
        var reads = 0;
        var fail = false;
        var reader = Records(120f);
        var log = new List<string>();
        var session = new MovementReadSession<MovementUnits>(
            Builtin,
            () =>
            {
                reads++;
                if (fail) throw new InvalidOperationException("reader closed");
                return VanillaMovementSlots.ReadAll(reader);
            },
            log.Add);
        Assert.Equal(120f, session.Current(true, 4, false).Default.Forward.Walk);
        fail = true;
        Assert.Equal(Builtin, session.Current(true, 5, false));
        Assert.Equal(Builtin, session.Set);
        Assert.Equal(4, session.Session);
        Assert.Equal(1, session.RetryIn);
        Assert.Single(log);
        Assert.Contains("reader closed", log[0], StringComparison.Ordinal);
        Assert.Equal(Builtin, session.Current(true, 5, false));
        Assert.Equal(0, session.RetryIn);
        Assert.Equal(2, reads);
        Assert.Equal(Builtin, session.Current(true, 5, false));
        Assert.Equal(2, session.RetryIn);
        Assert.Single(log);
        fail = false;
        Assert.Equal(Builtin, session.Current(true, 5, false));
        Assert.Equal(Builtin, session.Current(true, 5, false));
        Assert.Equal(120f, session.Current(true, 5, false).Default.Forward.Walk);
        Assert.Equal(5, session.Session);
        Assert.Equal(0, session.RetryIn);
        Assert.Equal(4, reads);
    }

    [Fact]
    public void A_read_failure_from_any_exception_type_keeps_the_builtin_and_backoffs()
    {
        var reads = 0;
        var session = new MovementReadSession<MovementUnits>(
            Builtin,
            () =>
            {
                reads++;
                throw new ArgumentOutOfRangeException("n", "bad row");
            },
            null);
        Assert.Equal(Builtin, session.Current(true, 3, false));
        Assert.Equal(MovementReadGate.Unread, session.Session);
        Assert.Equal(1, session.RetryIn);
        Assert.Equal(1, reads);
        Assert.Equal(Builtin, session.Current(true, 3, false));
        Assert.Equal(0, session.RetryIn);
        Assert.Equal(1, reads);
        Assert.Equal(Builtin, session.Current(true, 3, false));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void A_new_session_retries_immediately_after_a_failed_read()
    {
        var fail = false;
        var reader = Records(120f);
        var log = new List<string>();
        var session = new MovementReadSession<MovementUnits>(
            Builtin,
            () =>
            {
                if (fail) throw new InvalidOperationException("reader closed");
                return VanillaMovementSlots.ReadAll(reader);
            },
            log.Add);
        Assert.Equal(120f, session.Current(true, 4, false).Default.Forward.Walk);
        fail = true;
        Assert.Equal(Builtin, session.Current(true, 5, false));
        Assert.Equal(1, session.RetryIn);
        fail = false;
        Assert.Equal(120f, session.Current(true, 6, false).Default.Forward.Walk);
        Assert.Equal(6, session.Session);
        Assert.Equal(0, session.RetryIn);
        Assert.Single(log);
    }
}
}
namespace OpenCw.Ui.Tests
{
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;
using Xunit;


public sealed class NpcTemplatesTests
{
    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static readonly FormKey Npc = Key(0x10);

    sealed class Fake : INpcRecords
    {
        public uint? Flags = 0;
        public readonly Dictionary<(FormKey Npc, NpcTemplateSlot Slot), FormKey> Templates = new();
        public readonly Dictionary<FormKey, (FormKey Race, FormKey[] Keywords)> Sources = new();

        public uint? TemplateFlags(FormKey npc) => Flags;

        public FormKey? TemplateSource(FormKey npc, NpcTemplateSlot slot) => Templates.TryGetValue((npc, slot), out var owner) ? owner : null;

        public readonly Dictionary<FormKey, FormKey> Races = new();

        public FormKey? Race(FormKey npc) => Sources.TryGetValue(npc, out var source) ? source.Race : Races.TryGetValue(npc, out var race) ? race : null;

        public readonly Dictionary<FormKey, IReadOnlyDictionary<FormKey, int>> FactionSets = new();

        public IReadOnlyDictionary<FormKey, int>? Factions(FormKey npc) => FactionSets.GetValueOrDefault(npc);

        public IReadOnlyList<FormKey>? Keywords(FormKey record) => Sources.TryGetValue(record, out var source) ? source.Keywords : null;
    }

    [Fact]
    public void FactsReadWhileARecordReadFailedAreReadAgain()
    {
        var race = Key(0x30);
        var records = new Fake();
        var cache = new System.Collections.Concurrent.ConcurrentDictionary<FormKey, NpcFacts>();
        var failures = 0L;

        var unread = NpcTemplates.Cached(cache, Npc, records, () => failures++, out var complete);
        Assert.False(complete);
        Assert.Null(unread.Race);
        records.Races[Npc] = race;

        Assert.Equal<FormKey?>(race, NpcTemplates.Cached(cache, Npc, records, () => failures, out complete).Race);
        Assert.True(complete);
        records.Races.Clear();
        Assert.Equal<FormKey?>(race, NpcTemplates.Cached(cache, Npc, records, () => failures, out _).Race);
    }

    [Fact]
    public void UnreadableTemplateFlagsLeaveEveryFactUnknown()
    {
        var facts = NpcTemplates.FactsOf(Npc, new Fake { Flags = null });
        Assert.Null(facts.Race);
        Assert.Null(facts.Factions);
        Assert.Null(facts.Keywords);
    }

    [Fact]
    public void ATemplateSuppliesTheBorrowedRaceAndKeywords()
    {
        var traitsParent = Key(0x20);
        var keywordsParent = Key(0x21);
        var templateRace = Key(0x30);
        var borrowed = Key(0x40);
        var inherited = Key(0x41);
        var records = new Fake { Flags = NpcTemplates.TraitsFlag | NpcTemplates.KeywordsFlag };
        records.Templates[(Npc, NpcTemplateSlot.Traits)] = traitsParent;
        records.Templates[(Npc, NpcTemplateSlot.Keywords)] = keywordsParent;
        records.Sources[traitsParent] = (templateRace, Array.Empty<FormKey>());
        records.Sources[keywordsParent] = (templateRace, new[] { borrowed });
        records.Sources[templateRace] = (templateRace, new[] { inherited });

        var facts = NpcTemplates.FactsOf(Npc, records);

        Assert.Equal<FormKey?>(templateRace, facts.Race);
        Assert.NotNull(facts.Keywords);
        Assert.Equal(2, facts.Keywords!.Count);
        Assert.Contains(borrowed, facts.Keywords);
        Assert.Contains(inherited, facts.Keywords);
    }

    [Fact]
    public void ATemplateSuppliesTheBorrowedFactions()
    {
        var parent = Key(0x22);
        var faction = Key(0x50);
        var records = new Fake { Flags = NpcTemplates.FactionsFlag };
        records.Templates[(Npc, NpcTemplateSlot.Factions)] = parent;
        records.FactionSets[parent] = new Dictionary<FormKey, int> { [faction] = 3 };
        records.FactionSets[Npc] = new Dictionary<FormKey, int> { [Key(0x51)] = 1 };

        var facts = NpcTemplates.FactsOf(Npc, records);

        Assert.NotNull(facts.Factions);
        Assert.Equal(3, Assert.Single(facts.Factions!).Value);
        Assert.True(facts.Factions!.ContainsKey(faction));
    }

    [Fact]
    public void AFactionsTemplateThatCannotBeFollowedLeavesFactionsUnknown()
    {
        var records = new Fake { Flags = NpcTemplates.FactionsFlag };
        records.FactionSets[Npc] = new Dictionary<FormKey, int> { [Key(0x51)] = 1 };

        Assert.Null(NpcTemplates.FactsOf(Npc, records).Factions);
    }

    [Fact]
    public void AnNpcWithoutTheFactionsFlagKeepsItsOwnFactions()
    {
        var records = new Fake { Flags = 0 };
        records.Templates[(Npc, NpcTemplateSlot.Factions)] = Key(0x22);
        records.FactionSets[Npc] = new Dictionary<FormKey, int> { [Key(0x51)] = 1 };
        records.FactionSets[Key(0x22)] = new Dictionary<FormKey, int> { [Key(0x50)] = 3 };

        Assert.True(NpcTemplates.FactsOf(Npc, records).Factions!.ContainsKey(Key(0x51)));
    }

    [Fact]
    public void AnNpcWithoutTheFactionsFlagReadsItsOwnCrimeFactionAndNoneIsKnown()
    {
        var records = new Fake { Flags = 0 };
        records.Templates[(Npc, NpcTemplateSlot.Factions)] = Key(0x22);
        var asked = new List<FormKey>();

        var own = NpcTemplates.CrimeFactionOf(Npc, records, key => { asked.Add(key); return Key(0x60); });
        var none = NpcTemplates.CrimeFactionOf(Npc, records, _ => null);

        Assert.Equal(new NpcCrimeFaction(true, Key(0x60)), own);
        Assert.Equal(new[] { Npc }, asked.ToArray());
        Assert.Equal(new NpcCrimeFaction(true, null), none);
    }

    [Fact]
    public void ATemplatedFactionsSlotSuppliesTheCrimeFactionOfItsOwner()
    {
        var records = new Fake { Flags = NpcTemplates.FactionsFlag };
        records.Templates[(Npc, NpcTemplateSlot.Factions)] = Key(0x22);

        var result = NpcTemplates.CrimeFactionOf(Npc, records, key => key == Key(0x22) ? Key(0x61) : Key(0x62));

        Assert.Equal(new NpcCrimeFaction(true, Key(0x61)), result);
    }

    [Fact]
    public void AnUnfollowableTemplateOrUnreadableFlagsLeaveTheCrimeFactionUnknownAndNeverAskTheRecord()
    {
        var asked = 0;
        FormKey? Own(FormKey key) { asked++; return Key(0x60); }

        Assert.Equal(new NpcCrimeFaction(false, null), NpcTemplates.CrimeFactionOf(Npc, new Fake { Flags = NpcTemplates.FactionsFlag }, Own));
        Assert.Equal(new NpcCrimeFaction(false, null), NpcTemplates.CrimeFactionOf(Npc, new Fake { Flags = null }, Own));
        Assert.Equal(0, asked);
    }

    [Fact]
    public void ARuntimeBaseIsAskedOnlyWhenTheDirectAnswerIsUnknownAndNeverTurnsUnknownIntoNone()
    {
        var asked = 0;
        NpcCrimeFaction Runtime(NpcCrimeFaction answer) { asked++; return answer; }

        var direct = new NpcCrimeFaction(true, Key(0x60));
        Assert.Equal(direct, NpcTemplates.FirstKnown(direct, () => Runtime(new NpcCrimeFaction(true, Key(0x61)))));
        Assert.Equal(0, asked);
        Assert.Equal(new NpcCrimeFaction(true, null), NpcTemplates.FirstKnown(direct with { Known = false }, () => Runtime(new NpcCrimeFaction(true, null))));
        Assert.Equal(1, asked);
        Assert.False(NpcTemplates.FirstKnown(default, () => Runtime(default)).Known);
    }

    [Fact]
    public void AStoredScriptCrimeFactionIsKnownNoneWhenNullAndUnknownWhenItDoesNotParse()
    {
        FormKey? Parse(string text) => text == "000060:Fallout4.esm" ? Key(0x60) : null;

        Assert.Equal(new NpcCrimeFaction(true, null), NpcTemplates.OverrideOf(null, Parse));
        Assert.Equal(new NpcCrimeFaction(true, Key(0x60)), NpcTemplates.OverrideOf("000060:Fallout4.esm", Parse));
        Assert.False(NpcTemplates.OverrideOf("garbage", Parse).Known);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AKeywordListTheTypedReadRefusedLeavesKeywordsUnknownAndHasKeywordUnevaluable(bool ownRefused, bool raceRefused)
    {
        var race = Key(0x30);
        var keyword = Key(0x40);
        var records = new Fake { Flags = 0 };
        if (!ownRefused) records.Sources[Npc] = (race, new[] { keyword });
        else records.Races[Npc] = race;
        if (!raceRefused) records.Sources[race] = (race, Array.Empty<FormKey>());

        var facts = NpcTemplates.FactsOf(Npc, records);
        Assert.Null(facts.Keywords);

        Assert.Null(SubjectState(facts).HasKeyword(new LiveSubject((uint)ConditionRunOn.Subject, null, 0, 0), keyword));
    }

    static IConditionLiveState SubjectState(NpcFacts facts)
    {
        var store = new LiveStateStore();
        store.PutActor("subject", new ActorFacts(Npc, facts.Race, facts.Factions, facts.Keywords, 1, false));
        return new StoreLiveState(store, who => who.RunOn == (uint)ConditionRunOn.Subject ? "subject" : null);
    }

    [Fact]
    public void AnNpcWithoutTheKeywordsFlagAnswersHasKeywordFromItsOwnAndItsRaceKeywords()
    {
        var race = Key(0x30);
        var own = Key(0x40);
        var inherited = Key(0x41);
        var records = new Fake { Flags = 0 };
        records.Templates[(Npc, NpcTemplateSlot.Keywords)] = Key(0x21);
        records.Sources[Npc] = (race, new[] { own });
        records.Sources[race] = (race, new[] { inherited });

        var facts = NpcTemplates.FactsOf(Npc, records);

        Assert.Equal(2, facts.Keywords!.Count);
        Assert.Contains(own, facts.Keywords);
        Assert.Contains(inherited, facts.Keywords);
        var state = SubjectState(facts);
        var self = new LiveSubject((uint)ConditionRunOn.Subject, null, 0, 0);
        Assert.True(state.HasKeyword(self, inherited));
        Assert.False(state.HasKeyword(self, Key(0x42)));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using Xunit;


public sealed class PlayerIdentityTests
{
    [Fact]
    public void TheReferenceIsTheFixedPlayerKeyAndTheBaseComesFromTheRecordsByEditorId()
    {
        var keys = new System.Collections.Generic.Dictionary<(string, string), string> { [("Player", "NPC_")] = "B:Fallout4.esm" };
        Assert.Equal(("000014:Fallout4.esm", "B:Fallout4.esm"), PlayerIdentity.Resolve((id, sig) => keys.GetValueOrDefault((id, sig))));
    }

    [Fact]
    public void TheReferenceIsNeverLookedUpByEditorId()
    {
        var asked = new System.Collections.Generic.List<string>();
        PlayerIdentity.Resolve((id, sig) => { asked.Add(sig); return "B:Fallout4.esm"; });
        Assert.Equal(["NPC_"], asked);
    }

    [Fact]
    public void AMissingBaseRecordGivesNoIdentity() =>
        Assert.Null(PlayerIdentity.Resolve((id, sig) => null));

    [Theory]
    [InlineData(false, -1, 0, false)]
    [InlineData(true, -1, 0, true)]
    [InlineData(true, 0, 0, false)]
    [InlineData(true, 0, 1, true)]
    [InlineData(false, 0, 1, false)]
    public void ResolvingWaitsForALoadOrderAndRunsOncePerSession(bool hasLoadOrder, int attempted, int session, bool expected) =>
        Assert.Equal(expected, PlayerIdentity.NeedsResolve(hasLoadOrder, attempted, session));

    [Fact]
    public void AnEmptyKeyGivesNoIdentity() => Assert.Null(PlayerIdentity.Resolve((_, _) => ""));

    [Theory]
    [InlineData(7, 7, "000014:Fallout4.esm", "B:Fallout4.esm", "000014:Fallout4.esm", "B:Fallout4.esm", false)]
    [InlineData(7, 8, "000014:Fallout4.esm", "B:Fallout4.esm", "000014:Fallout4.esm", "B:Fallout4.esm", true)]
    [InlineData(7, 7, "000014:Fallout4.esm", "B:Fallout4.esm", "000014:Fallout4.esm", "C:Fallout4.esm", true)]
    [InlineData(7, 7, "000015:Fallout4.esm", "B:Fallout4.esm", "000014:Fallout4.esm", "B:Fallout4.esm", true)]
    [InlineData(7, 7, null, null, "000014:Fallout4.esm", "B:Fallout4.esm", true)]
    public void TheIdentityMetasAreRewrittenOnlyWhenTheSessionOrAKeyChanges(
        int cachedSession, int session, string? currentRef, string? currentBase, string refKey, string baseKey, bool expected) =>
        Assert.Equal(expected, PlayerIdentity.MetasStale(cachedSession, session, currentRef, currentBase, refKey, baseKey));

    [Fact]
    public void AWorldReferencePickupKeepsItsReferenceAndBindsTheContainer() =>
        Assert.Equal(("000123:Fallout4.esm", true), DroppedItemStates.RoutePickup("000123:Fallout4.esm"));

    [Fact]
    public void ADroppedTokenPickupCarriesNoSourceReferenceAndBindsNothing() =>
        Assert.Equal(((string?)null, false), DroppedItemStates.RoutePickup(DroppedItemStates.TokenPrefix + "0000000A"));

    [Fact]
    public void AnEmptyReferencePickupCarriesNoSourceReferenceAndBindsNothing() =>
        Assert.Equal(((string?)null, false), DroppedItemStates.RoutePickup(""));
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Character;
using Xunit;


public class StatAllocationModelTests
{
    static StatAllocationModel Make(int pool = 2, bool requireAllSpent = true, StatPreset[]? presets = null) =>
        new(new[] { new StatDef("a", "A", 1, 5), new StatDef("b", "B", 3, 5, 2) }, pool, requireAllSpent, presets);

    [Fact]
    public void Every_stat_starts_at_its_own_minimum_with_the_whole_pool_unspent()
    {
        var model = Make(pool: 4);

        Assert.Equal(new Dictionary<string, int> { ["a"] = 1, ["b"] = 3 }, model.Values);
        Assert.Equal(0, model.Spent);
        Assert.Equal(4, model.Remaining);
        Assert.Equal(4, model.Pool);
        Assert.Equal(2, model.Stats.Visible.Count);
    }

    [Fact]
    public void Spent_counts_steps_above_the_minimum_times_the_point_cost()
    {
        var model = Make(pool: 6);

        model.SetValue("a", 3);
        model.SetValue("b", 4);

        Assert.Equal(new Dictionary<string, int> { ["a"] = 3, ["b"] = 4 }, model.Values);
        Assert.Equal(4, model.Spent);
        Assert.Equal(2, model.Remaining);
    }

    [Fact]
    public void An_unknown_stat_id_is_refused_by_every_edit_and_query_but_value_throws()
    {
        var model = Make();
        var changes = 0;
        model.Changed += () => changes++;

        Assert.False(model.CanIncrement("zz"));
        Assert.False(model.CanDecrement("zz"));
        Assert.False(model.Increment("zz"));
        Assert.False(model.Decrement("zz"));
        Assert.False(model.SetValue("zz", 2));

        Assert.Equal(0, changes);
        Assert.False(model.CanUndo);
        var error = Assert.Throws<ArgumentException>(() => model.Value("zz"));
        Assert.Equal("id", error.ParamName);
    }

    [Fact]
    public void A_stat_whose_point_cost_exceeds_what_is_left_cannot_be_raised()
    {
        var model = Make(pool: 1);

        Assert.True(model.CanIncrement("a"));
        Assert.False(model.CanIncrement("b"));
        Assert.False(model.Increment("b"));
        Assert.False(model.SetValue("b", 4));
        Assert.Equal(3, model.Value("b"));
    }

    [Fact]
    public void Validation_reports_the_remaining_points_as_an_error_only_when_every_point_must_be_spent()
    {
        var strict = Make(pool: 3).Validate();
        var relaxed = Make(pool: 3, requireAllSpent: false).Validate();

        Assert.False(strict.IsValid);
        Assert.Equal(3, strict.Remaining);
        Assert.Equal(new[] { "3 points unspent." }, strict.Errors);

        Assert.True(relaxed.IsValid);
        Assert.Equal(3, relaxed.Remaining);
        Assert.Empty(relaxed.Errors);
    }

    [Fact]
    public void An_empty_pool_is_valid_and_confirmable_straight_away()
    {
        var model = Make(pool: 0);

        var validation = model.Validate();

        Assert.True(validation.IsValid);
        Assert.Equal(0, validation.Remaining);
        Assert.Empty(validation.Errors);
        Assert.Equal(AllocationConfirm.Confirmed, model.TryConfirm());
    }

    [Fact]
    public void Applying_a_preset_that_matches_the_current_values_is_a_no_op_with_no_undo_entry()
    {
        var presets = new[]
        {
            new StatPreset("Start", new Dictionary<string, int> { ["a"] = 1 }),
            new StatPreset("Plus", new Dictionary<string, int> { ["a"] = 2 }),
        };
        var model = Make(presets: presets);
        var changes = 0;
        model.Changed += () => changes++;

        Assert.False(model.ApplyPreset("Start"));
        Assert.False(model.ApplyPreset("Nope"));
        Assert.False(model.CanUndo);
        Assert.Equal(0, changes);

        Assert.True(model.ApplyPreset("Plus"));
        Assert.Equal(2, model.Value("a"));
        Assert.Equal(3, model.Value("b"));
        Assert.Equal(1, changes);
        Assert.False(model.ApplyPreset("Plus"));
        Assert.Equal(new[] { "Start", "Plus" }, model.Presets.Select(p => p.Name));
    }

    [Fact]
    public void Without_presets_the_list_is_empty()
    {
        Assert.Empty(Make().Presets);
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;


public sealed class RadicleBaseScriptsTests
{
    private const string PluginName = "NpcScripts.esp";
    private const string RefKey = "00AA:NpcScripts.esp";

    private static FormKey Key(uint id) => new(PluginName, id);

    [Fact]
    public void ARecruitIsOfferedWhenOnlyTheBaseRecordCarriesTheCompanionScript()
    {
        WithNpcs(environment =>
        {
            var marker = ScriptAttachments.Parse("[]");
            bool Possible(uint id) => CompanionNpcScript.IsPossibleCompanion(marker, () => RadicleBaseScripts.Names(environment, Key(id)));

            Assert.True(CompanionRecruit.CanAsk(Possible(0x800), new CompanionRoster(), RefKey));
            Assert.False(CompanionRecruit.CanAsk(Possible(0x801), new CompanionRoster(), RefKey));
            Assert.False(Possible(0x802));
            Assert.False(Possible(0x8FE));
            Assert.Equal(new[] { "WorkshopNPCScript", "companionactorscript" }, RadicleBaseScripts.Names(environment, Key(0x800)));
        });
    }

    [Fact]
    public void AMarkerScriptDecidesWithoutReadingTheBaseRecord()
    {
        var marker = ScriptAttachments.Parse("[{\"name\":\"CompanionActorScript\",\"properties\":[]}]");

        Assert.True(CompanionNpcScript.IsPossibleCompanion(marker, () => throw new InvalidOperationException("the base record must not be read")));
    }

    private static byte[] Vmad(params string[] scripts)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((short)6);
        writer.Write((short)2);
        writer.Write((ushort)scripts.Length);
        foreach (var script in scripts)
        {
            var bytes = Encoding.UTF8.GetBytes(script);
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
            writer.Write((byte)0);
            writer.Write((ushort)0);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static void WithNpcs(Action<RadicleEnvironment> check)
    {
        using var file = PluginFile.Create(PluginName);
        file.SetNextFormId(0x800);
        var companion = file.CreateRawRecord("NPC_", 131);
        file.SetSubrecordBytes(companion, "VMAD", Vmad("WorkshopNPCScript", "companionactorscript"));
        file.SetNextFormId(0x801);
        var other = file.CreateRawRecord("NPC_", 131);
        file.SetSubrecordBytes(other, "VMAD", Vmad("WorkshopNPCScript"));
        file.SetNextFormId(0x802);
        file.CreateRawRecord("NPC_", 131);

        var directory = Directory.CreateTempSubdirectory("garden-npc-scripts-");
        try
        {
            var path = Path.Combine(directory.FullName, PluginName);
            file.Write(path);
            using var environment = RadicleEnvironment.Load(new[] { path });
            check(environment);
        }
        finally { directory.Delete(true); }
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using Xunit;


public sealed class SpawnIdentityTests
{
    private const string ListKey = "000900:Pick.esm";
    private const string Low = "000901:Pick.esm";
    private const string High = "000902:Pick.esm";

    private sealed record Entry(ushort MinLevel, string Npc);

    private static readonly Entry[] LeveledList = [new(1, Low), new(10, High)];

    private static string? Fixture(ushort level, ulong seed) =>
        LeveledList.Where(entry => entry.MinLevel <= level).OrderByDescending(entry => entry.MinLevel).Select(entry => entry.Npc).FirstOrDefault();

    private static ScriptAttachment Script(string name, string value) =>
        new(name, [new ScriptValue("Mode", ScriptValueKind.String, value, null)]);

    [Fact]
    public void AMarkerThatIsNotLeveledKeepsItsBaseAndNeverAsksForAPick()
    {
        int asked = 0;
        var choice = SpawnIdentity.Choose("Npc", Low, null, () => { asked++; return High; });
        Assert.Equal(new SpawnChoice(Low, "Npc", false), choice);
        Assert.Equal(0, asked);
        Assert.Equal(new SpawnChoice(ListKey, "Container", false), SpawnIdentity.Choose("Container", ListKey, null, null));
    }

    [Fact]
    public void ALeveledMarkerTakesTheNpcTheListPicksAtTheSpawnLevel()
    {
        var choice = SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, () => Fixture(1, 7));
        Assert.Equal(new SpawnChoice(Low, "Npc", true), choice);
        Assert.Equal(High, SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, () => Fixture(12, 7))!.Value.NpcKey);
    }

    [Fact]
    public void ALeveledMarkerWhoseListGivesNothingHasNoChoice()
    {
        Assert.Null(SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, () => null));
        Assert.Null(SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, () => ""));
        Assert.Null(SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, () => Fixture(0, 1)));
    }

    [Fact]
    public void ALeveledMarkerWithNoPickSeamKeepsTheListKeyAndTypeSoTheSpawnerStubsIt()
    {
        Assert.Equal(new SpawnChoice(ListKey, SpawnIdentity.LeveledType, false), SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, null));
    }

    [Fact]
    public void APinnedChoiceSurvivesALevelUpThatWouldHavePickedAnotherNpc()
    {
        var first = SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, () => Fixture(1, 7))!.Value;
        int asked = 0;
        var later = SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, first.NpcKey, () => { asked++; return Fixture(12, 7); })!.Value;
        Assert.Equal(first, later);
        Assert.Equal(0, asked);
        Assert.Equal(High, SpawnIdentity.Choose(SpawnIdentity.LeveledType, ListKey, null, () => Fixture(12, 7))!.Value.NpcKey);
    }

    [Fact]
    public void TheChosenKeyIsTheResolvedNpcWhenThereIsOneAndTheBaseOtherwise()
    {
        Assert.Equal(High, SpawnIdentity.KeyOf(ListKey, High));
        Assert.Equal(ListKey, SpawnIdentity.KeyOf(ListKey, ""));
        Assert.Equal(ListKey, SpawnIdentity.KeyOf(ListKey, null));
    }

    [Fact]
    public void TheChosenNpcScriptsAttachBesideTheReferencesOwnAndTheOwnCopyWinsByName()
    {
        string own = ScriptAttachments.ToMetadataJson([Script("PlacedOnly", "own"), Script("Shared", "own")]);
        var merged = ScriptAttachments.Parse(SpawnIdentity.MergeScripts(own, [Script("shared", "npc"), Script("NpcOnly", "npc")]));
        Assert.Equal(["NpcOnly", "PlacedOnly", "Shared"], merged.Select(script => script.Name).ToArray());
        Assert.Equal("own", merged.Single(script => script.Name == "Shared").Values.Single().Value);
    }

    [Fact]
    public void AScriptTheReferenceInheritedFromItsBaseGivesWayToTheChosenNpcs()
    {
        string own = ScriptAttachments.ToMetadataJson([Script("PlacedOnly", "own"), Script("Shared", "base"), Script("BaseOnly", "base")]);
        var merged = ScriptAttachments.Parse(SpawnIdentity.MergeScripts(own, [Script("Shared", "npc")], ["shared", "BaseOnly"]));
        Assert.Equal(["Shared", "PlacedOnly"], merged.Select(script => script.Name).ToArray());
        Assert.Equal("npc", merged.Single(script => script.Name == "Shared").Values.Single().Value);
        Assert.Null(SpawnIdentity.MergeScripts(own, Array.Empty<ScriptAttachment>(), ["PlacedOnly", "Shared", "BaseOnly"]));
    }

    [Fact]
    public void MergingTheChosenScriptsTwiceChangesNothingAndNoScriptsAtAllIsNull()
    {
        IReadOnlyList<ScriptAttachment> chosen = [Script("NpcOnly", "npc")];
        string once = SpawnIdentity.MergeScripts(null, chosen)!;
        Assert.Equal(once, SpawnIdentity.MergeScripts(once, chosen));
        Assert.Null(SpawnIdentity.MergeScripts(null, Array.Empty<ScriptAttachment>()));
        Assert.Null(SpawnIdentity.MergeScripts("", Array.Empty<ScriptAttachment>()));
    }
}
}
