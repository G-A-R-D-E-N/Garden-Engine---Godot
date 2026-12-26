using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

[Collection("PlayerProgression")]
public class BrowseProgressionTests : IDisposable
{
    public BrowseProgressionTests()
    {
        PlayerExperience.Current.Clear();
        PlayerPerks.Current.Clear();
    }

    public void Dispose()
    {
        PlayerExperience.Current.Clear();
        PlayerPerks.Current.Clear();
    }

    private static IReadOnlyList<SpecialEntry> Sheet(params double[] values) =>
        PlayerSpecialRows.Ids.Select((id, i) => new SpecialEntry(id, id, values[i])).ToArray();

    private sealed class Source(IReadOnlyList<SpecialEntry> special, IReadOnlyList<OwnedPerk>? perks = null, Func<string, PerkSlot?>? slot = null) : IBrowseProgressionSource
    {
        public IReadOnlyList<SpecialEntry> Special() => special;
        public IReadOnlyList<OwnedPerk> Perks() => perks ?? Array.Empty<OwnedPerk>();
        public PerkSlot? Slot(string perkId) => slot?.Invoke(perkId);
    }

    [Fact]
    public void Source_supplies_owned_perk_details()
    {
        var source = new Source(Sheet(5, 5, 5, 5, 5, 5, 5),
            new[] { new OwnedPerk("perk", "Perk", 1, new[] { "First rank" }) });
        using var progression = new BrowseProgression(source);
        var perk = Assert.Single(progression.Snapshot.Chart.Entries.Where(e => e.Kind == PerkChartKind.Perk));
        Assert.Equal("Perk", perk.Name);
    }

    [Fact]
    public void Owned_perks_carry_the_grid_slot_the_source_reads_so_the_art_can_place_the_chart()
    {
        var perks = new[] { new OwnedPerk("perk", "Perk", 2, new[] { "One", "Two" }), new OwnedPerk("loose", "Loose", 1, new[] { "Only" }) };
        var slotted = new Source(Sheet(5, 5, 5, 5, 5, 5, 5), perks, id => id == "perk" ? new PerkSlot(3, 4) : null);
        using var progression = new BrowseProgression(slotted);
        var entries = progression.Snapshot.Chart.Entries;
        var placed = entries.Single(e => e.Id == "perk");
        var loose = entries.Single(e => e.Id == "loose");

        Assert.Equal(3, placed.Column);
        Assert.Equal((3, 4), placed.Ranks[0].RequiredAttribute);
        Assert.Null(placed.Ranks[1].RequiredAttribute);
        Assert.Equal(new LevelUpCell(4, 3), LevelUpArt.CellOf(placed));
        Assert.Null(loose.Column);
        Assert.False(LevelUpArt.CanPlace(entries));
        Assert.True(LevelUpArt.CanPlace(entries.Where(e => e.Id != "loose").ToList()));
    }

    [Fact]
    public void A_source_with_no_slot_reader_leaves_owned_perks_unplaced()
    {
        using var progression = new BrowseProgression(new Source(Sheet(5, 5, 5, 5, 5, 5, 5), new[] { new OwnedPerk("perk", "Perk", 1, new[] { "One" }) }));

        Assert.Null(progression.Snapshot.Chart.Entries.Single(e => e.Id == "perk").Column);
    }

    [Fact]
    public void Unspent_perk_points_are_level_minus_one_minus_attribute_spend()
    {
        Assert.Equal(0, ProgressionCurve.UnspentPerkPoints(1, new[] { 0, 0, 0, 0, 0, 0, 0 }));
        Assert.Equal(4, ProgressionCurve.UnspentPerkPoints(6, new[] { 1, 0, 0, 0, 0, 0, 0 }));
        PlayerExperience.Current.AddPerkPoints(3);
        var saved = PlayerExperience.Current.Sections();
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Apply(saved);
        Assert.Equal(3, PlayerExperience.Current.AddedPerkPoints);
        Assert.Equal(7, ProgressionCurve.UnspentPerkPoints(6, new[] { 1, 0, 0, 0, 0, 0, 0 }, 0, PlayerExperience.Current.AddedPerkPoints));
        PlayerExperience.Current.Clear();
    }

    [Fact]
    public void Level_follows_experience_and_grants_spendable_perk_points()
    {
        using var progression = new BrowseProgression();
        PlayerExperience.Current.Add(50_000);

        Assert.Equal(35, PlayerExperience.Current.Level);
        Assert.Equal(35, progression.Snapshot.Level);
        Assert.Equal(34, progression.Snapshot.PerkPoints);
        Assert.True(progression.Snapshot.Chart.Entries.Any(e => e.Kind == PerkChartKind.Attribute && e.Available));
        Assert.True(progression.Snapshot.IsValid);
        Assert.Equal(7, progression.Snapshot.Chart.Entries.Count(e => e.Kind == PerkChartKind.Attribute));
        Assert.True(progression.Snapshot.Chart.Revision > 0);
    }

    [Fact]
    public void Attributes_come_from_the_stored_sheet_else_default_to_five()
    {
        using var stored = new BrowseProgression(new Source(Sheet(1, 2, 3, 4, 5, 6, 10)));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 10 }, stored.Snapshot.Chart.Attributes);
        using var partial = new BrowseProgression(new Source(Sheet(1, 2, 3, 4, 5, 6, 7).Take(3).ToArray()));
        Assert.All(partial.Snapshot.Chart.Attributes, a => Assert.Equal(5, a));
    }

    [Fact]
    public void Dispose_stops_listening_to_experience()
    {
        var progression = new BrowseProgression();
        int raised = 0;
        progression.Changed += () => raised++;
        progression.Dispose();
        PlayerExperience.Current.Add(1);
        PlayerPerks.Current.Add("01000800");
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Owned_perks_refresh_the_browse_chart()
    {
        PlayerPerks.Current.Clear();
        using var progression = new BrowseProgression();
        Assert.Empty(progression.Snapshot.Chart.Entries.Where(e => e.Kind == PerkChartKind.Perk));
        PlayerPerks.Current.Add("01000800");
        Assert.Single(progression.Snapshot.Chart.Entries.Where(e => e.Kind == PerkChartKind.Perk));
    }

    [Fact]
    public void TryChoose_spends_attribute_points_when_the_player_has_levels()
    {
        using var progression = new BrowseProgression();
        Assert.Equal(ChooseResult.NoPoints, progression.TryChoose("attr0", 6));
        PlayerExperience.Current.Add(50_000);
        Assert.Equal(34, progression.Snapshot.PerkPoints);
        Assert.Equal(ChooseResult.Ok, progression.TryChoose("attr0", 6));
        Assert.Equal(6, progression.Snapshot.Chart.Attributes[0]);
        Assert.Equal(33, progression.Snapshot.PerkPoints);
    }

    [Fact]
    public void Spent_points_survive_a_save_round_trip_and_are_not_regranted()
    {
        PlayerExperience.Current.Add(50_000);
        using (var first = new BrowseProgression())
        {
            var points = first.Snapshot.PerkPoints;
            Assert.Equal(ChooseResult.Ok, first.TryChoose("attr0", 6));
            Assert.Equal(points - 1, first.Snapshot.PerkPoints);
        }
        var saved = PlayerExperience.Current.Sections();
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Apply(saved);
        using var reloaded = new BrowseProgression();
        Assert.Equal(6, reloaded.Snapshot.Chart.Attributes[0]);
        Assert.Equal(PlayerExperience.Current.Level - 2, reloaded.Snapshot.PerkPoints);
    }

    [Fact]
    public void Applying_a_save_with_the_same_total_but_new_spends_refreshes_a_live_chart()
    {
        PlayerExperience.Current.Add(50_000);
        using var progression = new BrowseProgression(new Source(Sheet(5, 5, 5, 5, 5, 5, 5)));
        Assert.Equal(5, progression.Snapshot.Chart.Attributes[0]);
        var save = System.Text.Encoding.UTF8.GetBytes("{\"total\":50000,\"spent\":[2,0,0,0,0,0,1]}");
        PlayerExperience.Current.Apply(new Dictionary<string, byte[]> { [PlayerExperience.SectionName] = save });
        Assert.Equal(7, progression.Snapshot.Chart.Attributes[0]);
        Assert.Equal(6, progression.Snapshot.Chart.Attributes[6]);
        Assert.Equal(31, progression.Snapshot.PerkPoints);
    }

    [Fact]
    public void Pipboy_sheet_and_level_up_chart_agree_after_a_reload_without_double_counting()
    {
        PlayerExperience.Current.Add(50_000);
        var stored = Sheet(5, 5, 5, 5, 5, 5, 5);
        using (var first = new BrowseProgression(new Source(stored)))
        {
            Assert.Equal(ChooseResult.Ok, first.TryChoose("attr0", 6));
            Assert.Equal(ChooseResult.Ok, first.TryChoose("attr6", 6));
        }
        var saved = PlayerExperience.Current.Sections();
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Apply(saved);
        using var reloaded = new BrowseProgression(new Source(stored));
        var shown = PlayerSpecialRows.WithSpent(stored, PlayerExperience.Current.Spent);
        Assert.Equal(new[] { 6, 5, 5, 5, 5, 5, 6 }, shown.Select(r => (int)r.Value));
        Assert.Equal(shown.Select(r => (int)r.Value), reloaded.Snapshot.Chart.Attributes);
        Assert.Equal(5, (int)stored[0].Value);
    }

    [Fact]
    public void WithSpent_preserves_values_over_ten_and_leaves_an_incomplete_sheet_alone()
    {
        var spent = new[] { 9, 0, 0, 0, 0, 0, 0 };
        Assert.Equal(14, PlayerSpecialRows.WithSpent(Sheet(5, 5, 5, 5, 5, 5, 5), spent)[0].Value);
        Assert.Equal(11, PlayerSpecialRows.WithSpent(Sheet(11, 5, 5, 5, 5, 5, 5), new int[7])[0].Value);
        var partial = Sheet(5, 5, 5, 5, 5, 5, 5).Take(3).ToArray();
        Assert.Same(partial, PlayerSpecialRows.WithSpent(partial, spent));
    }

    [Fact]
    public void Effective_adds_spent_to_the_named_special_and_passes_other_ids_through()
    {
        var spent = new[] { 1, 0, 0, 2, 0, 3, 0 };
        Assert.Equal(8, PlayerSpecialRows.Effective("Agility", 5, spent));
        Assert.Equal(7, PlayerSpecialRows.Effective("Charisma", 5, spent));
        Assert.Equal(5, PlayerSpecialRows.Effective("Perception", 5, spent));
        Assert.Equal(12, PlayerSpecialRows.Effective("Agility", 9, spent));
        Assert.Equal(10, PlayerSpecialRows.Effective("Agility", 9, spent, max: 10));
        Assert.Equal(11, PlayerSpecialRows.Effective("Perception", 11, new int[7]));
        Assert.Equal(12, PlayerSpecialRows.Effective("Perception", 12, spent, double.MaxValue));
        Assert.Equal(42, PlayerSpecialRows.Effective("Health", 42, spent));
        Assert.Equal(5, PlayerSpecialRows.Effective("Agility", 5, new[] { 3 }));
    }

    [Fact]
    public void BrowseProgression_preserves_bobblehead_special_over_ten_while_capping_perk_point_allocation()
    {
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Add(10000);
        var boosted = Sheet(11, 5, 5, 5, 5, 5, 10);
        using var progression = new BrowseProgression(new Source(boosted));
        Assert.Equal(11, progression.Snapshot.Chart.Attributes[0]);
        Assert.Equal(10, progression.Snapshot.Chart.Attributes[6]);
        Assert.Equal(ChooseResult.AlreadyMax, progression.TryChoose("attr0", 12));
        Assert.Equal(ChooseResult.AlreadyMax, progression.TryChoose("attr6", 11));
        PlayerExperience.Current.Clear();
    }

    [Fact]
    public void A_live_special_that_is_unavailable_is_unknown_even_when_a_record_baseline_exists()
    {
        var actors = new ActorStateService();
        actors.SetState("player", new ActorStateService.State());

        var live = PlayerSpecialRows.Live(actors, "player", "Strength", liveOnly: true);

        Assert.Null(live);
        Assert.Null(PlayerSpecialRows.Stored(7, live, liveOnly: true));
        Assert.Null(PlayerSpecialRows.Live(null, "player", "Strength", liveOnly: true));
        Assert.Null(PlayerSpecialRows.Live(actors, "player", null, liveOnly: true));
        Assert.Equal((float?)7f, PlayerSpecialRows.Stored(7, live, liveOnly: false));
    }

    [Fact]
    public void The_record_backed_base_reader_of_the_live_service_does_not_make_a_special_live()
    {
        double? RecordBaseline(string reference, string value, out string source)
        {
            source = "record";
            return 7;
        }
        var service = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), RecordBaseline);

        Assert.True(service.TryGetActorValue("player", "Strength", out _));
        Assert.Equal((float?)7f, PlayerSpecialRows.Live(service, "player", "Strength", liveOnly: false));
        Assert.Null(PlayerSpecialRows.Live(service, "player", "Strength", liveOnly: true));
        Assert.True(service.SetActorValue("player", "Strength", 0));
        Assert.Equal((float?)0f, PlayerSpecialRows.Live(service, "player", "Strength", liveOnly: true));
    }

    [Fact]
    public void A_live_special_zero_stays_a_known_zero_without_spent_points_or_buffs()
    {
        var actors = new ActorStateService();
        actors.SetState("player", new ActorStateService.State());
        actors.SetActorValue("player", "Strength", 0);

        var live = PlayerSpecialRows.Live(actors, "player", "Strength", liveOnly: true);

        Assert.Equal((float?)0f, live);
        Assert.Null(PlayerSpecialRows.Live(actors, "player", "Strength", liveOnly: false));
        Assert.Equal((float?)0f, PlayerSpecialRows.Stored(7, live, liveOnly: true));
        Assert.Equal(0, PlayerSpecialRows.Effective("Strength", PlayerSpecialRows.Stored(7, live, liveOnly: true)!.Value, new int[7], min: 0));
    }

    [Fact]
    public void Effective_keeps_a_known_zero_only_when_the_lower_bound_is_zero()
    {
        var spent = new[] { 0, 0, 0, 0, 0, 0, 0 };
        Assert.Equal(1, PlayerSpecialRows.Effective("Agility", 0, spent));
        Assert.Equal(0, PlayerSpecialRows.Effective("Agility", 0, spent, min: 0));
        Assert.Equal(3, PlayerSpecialRows.Effective("Agility", 0, new[] { 0, 0, 0, 0, 0, 3, 0 }, min: 0));
    }

    [Fact]
    public void Spent_is_clamped_on_load_and_a_missing_section_clears_it()
    {
        var bad = System.Text.Encoding.UTF8.GetBytes("{\"total\":10,\"spent\":[999,-4,1]}");
        PlayerExperience.Current.Apply(new Dictionary<string, byte[]> { [PlayerExperience.SectionName] = bad });
        Assert.Equal(new[] { 255, 0, 1, 0, 0, 0, 0 }, PlayerExperience.Current.Spent);
        PlayerExperience.Current.Apply(new Dictionary<string, byte[]>());
        Assert.All(PlayerExperience.Current.Spent, v => Assert.Equal(0, v));
    }
}
}

namespace OpenCw.Ui.Tests
{

public class PipBoyFooterTests
{
    sealed class FakeStatus : IPipBoyStatusSource
    {
        public double? Health { get; set; }

        public double? MaxHealth { get; set; }

        public int? Level { get; set; }

        public double? LevelProgress { get; set; }

        public double? ActionPoints { get; set; }

        public double? MaxActionPoints { get; set; }

        public double? CarryWeight { get; set; }

        public double? CarryCapacity { get; set; }

        public long? Caps { get; set; }

        public DateTime? WorldTime { get; set; }

        public string? Location { get; set; }
    }

    [Fact]
    public void Stats_bar_floors_values_and_shows_only_the_level_number()
    {
        var source = new FakeStatus
        {
            Health = 87.9, MaxHealth = 120.4, Level = 7, LevelProgress = 0.425, ActionPoints = 59.9, MaxActionPoints = 60,
        };

        Assert.Equal(new[] { "HP  87/120", "LEVEL 7", "AP  59/60" }, PipBoyFooter.Segments(PipBoyTab.Stats, source));
        Assert.Equal("HP  87/120    LEVEL 7    AP  59/60", PipBoyFooter.Text(PipBoyTab.Stats, source));
    }

    [Fact]
    public void Stats_bar_never_shows_negative_health_and_prints_dashes_for_unknown_values()
    {
        var source = new FakeStatus { Health = -4, MaxHealth = null, Level = null };

        Assert.Equal(new[] { "HP  0/--", "LEVEL --", "AP  --/--" }, PipBoyFooter.Segments(PipBoyTab.Stats, source));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    public void Action_points_show_dashes_when_the_maximum_is_missing_or_zero(double? max)
    {
        var source = new FakeStatus { ActionPoints = 30, MaxActionPoints = max };

        Assert.Equal("AP  --/--", PipBoyFooter.Segments(PipBoyTab.Stats, source)[2]);
    }

    [Fact]
    public void Inventory_bar_shows_weight_with_capacity_and_caps()
    {
        var source = new FakeStatus { CarryWeight = 140.7, CarryCapacity = 200, Caps = 1234 };

        Assert.Equal(new[] { "140/200", "1234" }, PipBoyFooter.Segments(PipBoyTab.Inventory, source));
    }

    [Fact]
    public void Inventory_bar_drops_the_capacity_when_unknown_and_caps_out_at_one_million()
    {
        var source = new FakeStatus { CarryWeight = 12, CarryCapacity = null, Caps = 1_000_000 };

        Assert.Equal(new[] { "12", "1000000+" }, PipBoyFooter.Segments(PipBoyTab.Inventory, source));

        source.Caps = 999_999;
        Assert.Equal("999999", PipBoyFooter.Segments(PipBoyTab.Inventory, source)[1]);

        source.Caps = null;
        source.CarryWeight = null;
        Assert.Equal(new[] { "--", "--" }, PipBoyFooter.Segments(PipBoyTab.Inventory, source));
    }

    [Theory]
    [InlineData(0, 5, "12:05 AM")]
    [InlineData(9, 30, "9:30 AM")]
    [InlineData(12, 0, "12:00 PM")]
    [InlineData(23, 59, "11:59 PM")]
    public void Data_bar_uses_a_twelve_hour_clock(int hour, int minute, string expected)
    {
        var source = new FakeStatus { WorldTime = new DateTime(2287, 10, 23, hour, minute, 0) };

        Assert.Equal(new[] { "10.23.2287", expected }, PipBoyFooter.Segments(PipBoyTab.Data, source));
    }

    [Fact]
    public void Map_bar_adds_the_location_only_when_one_is_known()
    {
        var source = new FakeStatus { WorldTime = new DateTime(2287, 1, 2, 15, 4, 0), Location = "Sample Town" };

        Assert.Equal(new[] { "1.2.2287", "3:04 PM", "Sample Town" }, PipBoyFooter.Segments(PipBoyTab.Map, source));

        source.Location = " ";
        Assert.Equal(2, PipBoyFooter.Segments(PipBoyTab.Map, source).Count);
    }

    [Fact]
    public void Time_is_dashes_when_the_world_clock_is_unknown()
    {
        var source = new FakeStatus();

        Assert.Equal(new[] { "--.--.----", "--:-- --" }, PipBoyFooter.Segments(PipBoyTab.Data, source));
    }

    [Fact]
    public void Radio_bar_is_empty_and_a_missing_source_prints_dashes()
    {
        Assert.Empty(PipBoyFooter.Segments(PipBoyTab.Radio, new FakeStatus()));
        Assert.Empty(PipBoyFooter.Segments(PipBoyTab.Radio, null));
        Assert.Equal(new[] { "--" }, PipBoyFooter.Segments(PipBoyTab.Stats, null));
        Assert.Equal(string.Empty, PipBoyFooter.Text(PipBoyTab.Radio, null));
    }

    [Theory]
    [InlineData(0.57)]
    [InlineData(1.0)]
    [InlineData(null)]
    public void Level_text_carries_no_experience_percentage(double? progress)
    {
        var source = new FakeStatus { Level = 3, LevelProgress = progress };

        Assert.Equal("LEVEL 3", PipBoyFooter.Segments(PipBoyTab.Stats, source)[1]);
    }

    [Fact]
    public void Date_is_unpadded_month_and_day()
    {
        var source = new FakeStatus { WorldTime = new DateTime(2287, 3, 5, 8, 0, 0) };

        Assert.Equal("3.5.2287", PipBoyFooter.Segments(PipBoyTab.Data, source)[0]);
    }
}
}
