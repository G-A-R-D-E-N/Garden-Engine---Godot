using System.Text;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Vats;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class VatsActivationRangeTests
{
    [Fact]
    public void The_local_foot_unit_constant_matches_the_shared_WorldScale()
    {
        Assert.Equal(WorldScale.Fo4UnitsPerMeter, VatsActivationRange.Fo4UnitsPerMeter);
    }

    [Fact]
    public void Ranged_weapons_use_weapon_max_range_in_meters_not_the_activate_default()
    {
        const float activate = 2.5f;
        var meters = VatsActivationRange.Meters(4096, activate);
        Assert.True(meters > activate);
        Assert.InRange(meters, 4096 / WorldScale.Fo4UnitsPerMeter - 0.01f, 4096 / WorldScale.Fo4UnitsPerMeter + 0.01f);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Without_a_ranged_range_VATS_keeps_the_interaction_meter_default(double maxRange)
    {
        Assert.Equal(2.5f, VatsActivationRange.Meters(maxRange, 2.5f));
    }

    [Fact]
    public void Absurd_weapon_ranges_are_capped_in_meters()
    {
        const float activate = 2.5f;
        var meters = VatsActivationRange.Meters(double.PositiveInfinity, activate);
        Assert.Equal(activate, meters);
        Assert.Equal(VatsActivationRange.MaxWeaponMeters, VatsActivationRange.Meters(1_000_000, activate));
    }
}

public sealed class VatsArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(
        Encoding.UTF8.GetBytes("$Select\tSelect\n$ACCEPT\tAccept\n$RETURN\tReturn\n$BODY PART\tBody Part\n$Cycle Targets\tCycle Targets\n$Execute Critical\tExecute Critical\n$ABORT\tAbort\n"));

    private static VatsPart Part(string id, double health, double x, double y, int chance = 70) =>
        new(id, id, chance, health, false, 5, new VatsPoint(x, y));

    private static VatsTarget Target(string id, params VatsPart[] parts) =>
        new(id, id, 10, 1, true, new List<VatsResistance>(), parts);

    private static (VatsMenuModel Model, FakeVatsTargets Fake) Open(params VatsTarget[] targets)
    {
        var fake = new FakeVatsTargets { InitialTargetId = targets[0].Id };
        fake.Targets.AddRange(targets);
        var model = new VatsMenuModel(fake);
        model.Begin();
        model.Arm();
        return (model, fake);
    }

    private static VatsTarget Two(string id = "A") =>
        Target(id, Part("head", 1, 960, 300), Part("torso", 1, 960, 600));

    [Fact]
    public void Targeting_hints_follow_the_VATSMenu_button_rows_in_order_with_the_real_keys()
    {
        var (model, _) = Open(Two("A"), Target("B", Part("torso", 1, 900, 500)));

        var hints = VatsArt.Hints(model, Words, false);

        Assert.Equal(["Select", "Accept", "Return", "Body Part", "Cycle Targets"], hints.Select(h => h.Text));
        Assert.Equal(["Q", "E", "Tab", "W,S", "A,D"], hints.Select(h => h.Key));
        Assert.All(hints, h => Assert.Equal(SwfHintBars.NoGlyph, h.Glyph));
    }

    [Fact]
    public void Body_part_hides_for_a_single_part_target_but_cycle_targets_stays_with_one_target()
    {
        var (model, _) = Open(Target("A", Part("torso", 1, 960, 500)));

        Assert.Equal(["Select", "Accept", "Return", "Cycle Targets"], VatsArt.Hints(model, Words, false).Select(h => h.Text));
    }

    [Fact]
    public void Controller_hints_carry_the_Xenon_glyph_codes_from_the_button_hint_name_table()
    {
        var (model, _) = Open(Two());

        var hints = VatsArt.Hints(model, Words, true);

        Assert.Equal(['N', 'A', 'B', 'F', 'K'], hints.Select(h => h.Glyph));
        Assert.Equal(["R2", "A", "B", "LS", "RS"], hints.Select(h => h.Key));
    }

    [Fact]
    public void Playback_swaps_the_row_set_to_execute_critical_then_abort()
    {
        var (model, _) = Open(Two());
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Accept);
        Assert.Equal(VatsPhase.Playback, model.Phase);

        var hints = VatsArt.Hints(model, Words, false);

        Assert.Equal(["Execute Critical", "Abort"], hints.Select(h => h.Text));
        Assert.Equal(["Space", "Tab"], hints.Select(h => h.Key));
        Assert.Equal([model.CriticalEnabled, model.AbortEnabled], hints.Select(h => h.Enabled));
        Assert.Equal(['C', 'B'], VatsArt.Hints(model, Words, true).Select(h => h.Glyph));
    }

    [Fact]
    public void An_untranslated_key_is_shown_cleaned()
    {
        var (model, _) = Open(Two());

        Assert.Equal("Select", VatsArt.Hints(model, SwfTranslations.Empty, false)[0].Text);
    }

    [Fact]
    public void The_bindings_hide_the_clips_this_slice_does_not_fill_and_show_the_hint_bar_with_its_brackets()
    {
        var (model, _) = Open(Two());

        var b = VatsArt.Build(model, Words, false);

        Assert.Equal(
            [VatsArt.FourLeaf, VatsArt.Resistances, VatsArt.ResistanceBrackets],
            VatsArt.Hidden.Where(b.Hide.Contains));
        Assert.Contains(VatsArt.HintBar, b.Show);
        Assert.Contains(VatsArt.HintBar + "/" + SwfHintBars.LeftBracket, b.Show);
        Assert.Contains(VatsArt.HintBar + "/" + SwfHintBars.RightBracket, b.Show);
        Assert.Equal(VatsArt.HintBar, Assert.Single(b.HintBars).Path);
    }

    [Fact]
    public void The_signature_changes_with_the_phase_so_the_bar_is_re_applied()
    {
        var (model, _) = Open(Two());
        var before = VatsArt.Build(model, Words, false).Signature();

        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Accept);

        Assert.NotEqual(before, VatsArt.Build(model, Words, false).Signature());
    }

    [Fact]
    public void Spread_leaves_a_lone_or_distant_points_alone()
    {
        VatsPoint?[] points = [new VatsPoint(100, 100), new VatsPoint(400, 100)];
        VatsPoint?[] lone = [new VatsPoint(5, 5)];

        Assert.Equal(points, VatsArt.Spread(points));
        Assert.Equal(lone, VatsArt.Spread(lone));
    }

    [Fact]
    public void Spread_pushes_the_later_part_away_and_never_moves_the_first()
    {
        var placed = VatsArt.Spread([new VatsPoint(100, 100), new VatsPoint(110, 100)]);

        Assert.Equal(new VatsPoint(100, 100), placed[0]);
        Assert.Equal(new VatsPoint(160, 100), placed[1]);
    }

    [Fact]
    public void Spread_skips_hidden_parts_and_pushes_a_close_part_by_the_missing_distance()
    {
        var placed = VatsArt.Spread([new VatsPoint(100, 100), null, new VatsPoint(100, 130)]);

        Assert.Null(placed[1]);
        Assert.Equal(100, placed[2]!.Value.X, 6);
        Assert.Equal(180, placed[2]!.Value.Y, 6);
    }

    [Fact]
    public void Spread_caps_a_part_pushed_by_two_neighbours_at_fifty_stage_pixels()
    {
        var placed = VatsArt.Spread([new VatsPoint(100, 100), new VatsPoint(100, 100), new VatsPoint(100, 130)]);

        Assert.Equal(new VatsPoint(100, 100), placed[0]);
        Assert.Equal(100, placed[1]!.Value.X, 6);
        Assert.Equal(50, placed[1]!.Value.Y, 6);
        Assert.Equal(100, placed[2]!.Value.X, 6);
        Assert.Equal(180, placed[2]!.Value.Y, 6);
    }

    [Fact]
    public void Spread_ignores_coincident_points_because_the_push_direction_is_undefined()
    {
        var placed = VatsArt.Spread([new VatsPoint(100, 100), new VatsPoint(100, 100)]);

        Assert.Equal(new VatsPoint(100, 100), placed[1]);
    }

    [Fact]
    public void Parts_map_view_pixels_to_the_1280_by_720_stage_with_a_bare_chance_and_no_name_until_selected()
    {
        var (model, _) = Open(Two());

        var parts = VatsArt.Parts(model);

        Assert.Equal(["head", "torso"], parts.Select(p => p.Id));
        Assert.Equal(640, parts[0].X, 6);
        Assert.Equal(200, parts[0].Y, 6);
        Assert.Equal("70", parts[0].Chance);
        Assert.True(parts[0].NameShown);
        Assert.Equal("HEAD", parts[0].Name);
        Assert.False(parts[1].NameShown);
        Assert.False(parts[1].HealthShown);
    }

    [Fact]
    public void The_health_bar_shows_when_damaged_selected_or_queued()
    {
        var (model, _) = Open(Target("A", Part("head", 1, 960, 300), Part("torso", 0.5, 960, 600), Part("legs", 1, 960, 900)));

        Assert.Equal([true, true, false], VatsArt.Parts(model).Select(p => p.HealthShown));

        model.QueuePart("legs");

        Assert.Equal([false, true, true], VatsArt.Parts(model).Select(p => p.HealthShown));
    }

    [Fact]
    public void Brackets_follow_the_queue_count_and_stop_at_four_frames()
    {
        var (model, _) = Open(Two());
        Assert.Equal(0, VatsArt.Parts(model)[0].Brackets);

        for (var i = 0; i < 6; i++)
            model.Handle(VatsCommand.Queue);

        Assert.Equal(VatsMenuModel.MaxBrackets, VatsArt.Parts(model)[0].Brackets);
    }

    [Fact]
    public void Parts_without_an_on_screen_position_are_left_out_and_playback_shows_none()
    {
        var (model, _) = Open(Target("A", Part("head", 1, 960, 300), Part("arm", 1, 0, 500), new VatsPart("tail", "tail", 50, 1, false, 5)));

        Assert.Equal(["head"], VatsArt.Parts(model).Select(p => p.Id));

        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Accept);

        Assert.Empty(VatsArt.Parts(model));
    }

    [Fact]
    public void The_part_template_is_the_exported_PartInfo_symbol_with_its_text_fields()
    {
        var template = Assert.Single(VatsArt.Templates(), t => t.Name == VatsArt.PartTemplate);

        Assert.Equal(VatsArt.PartTemplate, template.Name);
        Assert.Equal("PartInfo", template.Symbol);
        Assert.True(template.WithText);
    }

    [Fact]
    public void Each_visible_part_becomes_a_PartInfo_clone_at_its_stage_position()
    {
        var (model, _) = Open(Two());

        var sprites = VatsArt.Build(model, Words, false).Sprites;

        Assert.Equal(["head", "torso"], VatsArt.Parts(model).Select(p => p.Id));
        Assert.Equal(2, sprites.Count);
        Assert.All(sprites, s => Assert.Equal(VatsArt.PartTemplate, s.Template));
        Assert.All(sprites, s => Assert.Equal("MenuInstance", s.Parent));
        Assert.Equal(640, sprites[0].X, 6);
        Assert.Equal(200, sprites[0].Y, 6);
        Assert.Equal(640, sprites[1].X, 6);
        Assert.Equal(400, sprites[1].Y, 6);
    }

    [Fact]
    public void A_clone_binds_the_chance_and_the_upper_cased_name_and_shows_the_name_only_when_selected()
    {
        var (model, _) = Open(Two());

        var sprites = VatsArt.Build(model, Words, false).Sprites;

        Assert.Equal("70", sprites[0].Overrides![VatsArt.ChanceField].Text);
        Assert.Equal("HEAD", sprites[0].Overrides![VatsArt.NameField].Text);
        Assert.Equal(1, sprites[0].Overrides![VatsArt.NameField].Alpha);
        Assert.Equal(0, sprites[1].Overrides![VatsArt.NameField].Alpha);
    }

    [Fact]
    public void The_health_bar_clone_shows_with_the_part_view_and_its_fill_is_health_times_the_authored_width()
    {
        var (model, _) = Open(Target("A", Part("head", 1, 960, 300), Part("torso", 0.5, 960, 600), Part("legs", 1, 960, 900)));

        var sprites = VatsArt.Build(model, Words, false).Sprites;

        Assert.Equal([1.0, 1.0, 0.0], sprites.Select(s => s.Overrides![VatsArt.HealthBar].Alpha!.Value));
        Assert.Equal(30.65, VatsArt.HealthFillWidth, 6);
        Assert.Equal(0.5 * VatsArt.HealthFillWidth, sprites[1].Overrides![VatsArt.HealthFill].Width!.Value, 6);
        Assert.Equal(VatsArt.HealthFillWidth, sprites[0].Overrides![VatsArt.HealthFill].Width!.Value, 6);
    }

    [Fact]
    public void The_info_bracket_and_target_brackets_show_on_the_selected_part_only_and_apply_critical_follows_critical_ready()
    {
        var (model, fake) = Open(Two());
        var b = VatsArt.Build(model, Words, false);
        var sprites = b.Sprites.Where(s => s.Template == VatsArt.PartTemplate).ToList();

        Assert.Equal(1, sprites[0].Overrides![VatsArt.InfoBracket].Alpha);
        Assert.Equal(0, sprites[0].Overrides![VatsArt.TargetBrackets].Alpha);
        Assert.Equal(0, sprites[1].Overrides![VatsArt.InfoBracket].Alpha);
        Assert.Equal(0, sprites[1].Overrides![VatsArt.TargetBrackets].Alpha);
        Assert.Contains(VatsArt.ApplyCritical, b.Hide);
        Assert.DoesNotContain(VatsArt.ApplyCritical, b.Show);

        fake.CriticalReady = true;
        model.Refresh();
        var cb = VatsArt.Build(model, Words, false);
        Assert.Contains(VatsArt.ApplyCritical, cb.Show);
        Assert.DoesNotContain(VatsArt.ApplyCritical, cb.Hide);
    }

    [Fact]
    public void The_four_bracket_templates_are_the_four_holder_frames_in_order()
    {
        var brackets = VatsArt.Templates().Where(t => t.Name.StartsWith(VatsArt.BracketTemplate, StringComparison.Ordinal)).ToList();

        Assert.Equal(["vats_brackets_1", "vats_brackets_2", "vats_brackets_3", "vats_brackets_4"], brackets.Select(t => t.Name));
        Assert.Equal([0, 1, 2, 3], brackets.Select(t => t.Frame));
    }

    [Fact]
    public void A_queued_part_gets_the_bracket_frame_for_its_count_at_the_authored_offset_and_an_unqueued_part_gets_none()
    {
        var (model, _) = Open(Two());
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Queue);

        var sprites = VatsArt.Build(model, Words, false).Sprites;
        var bracket = Assert.Single(sprites, s => s.Template.StartsWith(VatsArt.BracketTemplate, StringComparison.Ordinal));

        Assert.Equal("vats_brackets_2", bracket.Template);
        Assert.Equal("MenuInstance", bracket.Parent);
        Assert.Equal(639.6, bracket.X, 6);
        Assert.Equal(200 - 15.95, bracket.Y, 6);
    }

    [Theory]
    [InlineData(true, true, -15.95)]
    [InlineData(false, true, -8.2)]
    [InlineData(false, false, 0.8)]
    public void The_bracket_y_follows_the_info_bracket_centre_for_the_name_health_and_chance_only_states(bool name, bool health, double expected)
    {
        Assert.Equal(expected, VatsArt.BracketOffsetY(name, health), 6);
    }

    [Fact]
    public void An_unselected_queued_part_places_its_bracket_from_the_health_bar_top()
    {
        var (model, _) = Open(Two());
        model.QueuePart("head");
        model.SelectPart("torso");

        var bracket = Assert.Single(VatsArt.Build(model, Words, false).Sprites, s => s.Template == "vats_brackets_1");

        Assert.Equal(200 - 8.2, bracket.Y, 6);
    }

    [Fact]
    public void The_bracket_frame_stops_at_four_however_many_shots_are_queued()
    {
        var (model, _) = Open(Two());
        for (var i = 0; i < 6; i++)
            model.Handle(VatsCommand.Queue);

        Assert.Contains(VatsArt.Build(model, Words, false).Sprites, s => s.Template == "vats_brackets_4");
        Assert.DoesNotContain(VatsArt.Build(model, Words, false).Sprites, s => s.Template == "vats_brackets_5");
    }

    [Fact]
    public void A_dead_part_keeps_a_visible_fill_of_at_least_one_percent()
    {
        var (model, _) = Open(Target("A", Part("head", 0, 960, 300)));

        var fill = VatsArt.Build(model, Words, false).Sprites[0].Overrides![VatsArt.HealthFill].Width!.Value;

        Assert.Equal(VatsArt.MinHealthFill * VatsArt.HealthFillWidth, fill, 6);
    }

    [Fact]
    public void A_crippled_or_empty_part_is_marked_down_and_the_raw_queue_count_is_kept_for_the_drawn_fallback()
    {
        var (model, _) = Open(Target("A", Part("head", 1, 960, 300), Part("torso", 0, 960, 600), new VatsPart("arm", "arm", 50, 1, true, 5, new VatsPoint(960, 900))));
        for (var i = 0; i < 6; i++)
            model.Handle(VatsCommand.Queue);

        var parts = VatsArt.Parts(model);

        Assert.Equal([false, true, true], parts.Select(p => p.Down));
        Assert.Equal(model.QueuedOn("A", "head"), parts[0].Queued);
        Assert.True(parts[0].Queued >= VatsMenuModel.MaxBrackets);
        Assert.Equal(VatsMenuModel.MaxBrackets, parts[0].Brackets);
    }

    [Fact]
    public void Playback_binds_no_part_clones()
    {
        var (model, _) = Open(Two());
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Accept);

        Assert.Empty(VatsArt.Build(model, Words, false).Sprites);
    }

    [Fact]
    public void The_signature_changes_when_the_selected_part_changes_so_the_clones_are_re_applied()
    {
        var (model, _) = Open(Two());
        var before = VatsArt.Build(model, Words, false).Signature();

        model.QueuePart("torso");

        Assert.NotEqual(before, VatsArt.Build(model, Words, false).Signature());
    }
}

public class VatsBodyPartsTests
{
    sealed class FakeSource : IBodyPartSource
    {
        public Dictionary<string, IReadOnlyList<VatsBodyPartData>> Rows { get; } = new();

        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey) => Rows.GetValueOrDefault(actorBaseKey);
    }

    static VatsBodyPartData Row(string? name, string? target, byte hit = 50, float mult = 1f, byte flags = 0, byte type = 0, byte health = 100) =>
        new(name, "Node_" + name, target, type, mult, flags, health, hit);

    [Fact]
    public void ListsPartsWithTargetNameChanceAndMultiplier()
    {
        var source = new FakeSource();
        source.Rows["A"] = [Row("Head", "Head1", hit: 60, mult: 2.5f, type: 1, health: 40), Row("Torso", "Torso", hit: 95)];

        var parts = VatsBodyParts.Targetable(source, "A");

        Assert.Equal(2, parts.Count);
        Assert.Equal("Head", parts[0].Name);
        Assert.Equal("Head1", parts[0].Target);
        Assert.Equal(60, parts[0].BaseHitChance);
        Assert.Equal(2.5f, parts[0].DamageMult);
        Assert.Equal(1, parts[0].PartType);
        Assert.Equal(40, parts[0].HealthPercent);
        Assert.Equal(95, parts[1].BaseHitChance);
    }

    [Fact]
    public void ReadsSeverableExplodableAndCrippleBits()
    {
        var source = new FakeSource();
        source.Rows["A"] =
        [
            Row("Arm", "Arm", flags: (byte)(VatsPartFlags.Severable | VatsPartFlags.OnCripple), type: 6),
            Row("Leg", "Leg", flags: (byte)VatsPartFlags.Explodable, type: 10),
            Row("Torso", "Torso", flags: 0, type: 0),
        ];

        var parts = VatsBodyParts.Targetable(source, "A");

        Assert.True(parts[0].Severable);
        Assert.True(parts[0].OnCripple);
        Assert.False(parts[0].Explodable);
        Assert.True(parts[1].Explodable);
        Assert.False(parts[1].Severable);
        Assert.False(parts[1].OnCripple);
        Assert.Equal(VatsPartFlags.None, parts[2].Flags);
    }

    [Fact]
    public void FlagBitsMatchTheDocumentedPositions()
    {
        Assert.Equal(1, (byte)VatsPartFlags.Severable);
        Assert.Equal(8, (byte)VatsPartFlags.Explodable);
        Assert.Equal(32, (byte)VatsPartFlags.OnCripple);
        Assert.Equal(128, (byte)VatsPartFlags.ShowCrippleGeometry);
    }

    [Fact]
    public void TargetablePartsCarryTheirGeometrySegmentIndex()
    {
        var source = new FakeSource();
        source.Rows["A"] =
        [
            Row("Head", "Head1", type: 1) with { GeometrySegmentIndex = 3 },
            Row("Torso", "Torso", type: 0),
        ];

        var parts = VatsBodyParts.Targetable(source, "A");

        Assert.Equal((byte)3, parts[0].GeometrySegmentIndex);
        Assert.Null(parts[1].GeometrySegmentIndex);
    }

    [Fact]
    public void PartsWithoutATargetStringAreNotTargetable()
    {
        var source = new FakeSource();
        source.Rows["A"] = [Row("Root", null, type: 18), Row("Camera", "  ", type: 21), Row("Head", "Head1", type: 1)];

        var parts = VatsBodyParts.Targetable(source, "A");

        Assert.Single(parts);
        Assert.Equal("Head1", parts[0].Target);
    }

    [Fact]
    public void MissingNameFallsBackToTheTarget()
    {
        var source = new FakeSource();
        source.Rows["A"] = [Row(null, "LeftArm1", type: 6)];

        Assert.Equal("LeftArm1", VatsBodyParts.Targetable(source, "A")[0].Name);
    }

    [Fact]
    public void UnknownActorOrEmptyDataYieldsNoParts()
    {
        var source = new FakeSource();
        source.Rows["Empty"] = [];

        Assert.Empty(VatsBodyParts.Targetable(source, "Missing"));
        Assert.Empty(VatsBodyParts.Targetable(source, "Empty"));
    }

    [Fact]
    public void KeepsRecordOrder()
    {
        var source = new FakeSource();
        source.Rows["A"] = [Row("B", "B", type: 3), Row("A", "A", type: 1), Row("C", "C", type: 2)];

        Assert.Equal(new[] { "B", "A", "C" }, VatsBodyParts.Targetable(source, "A").Select(p => p.Name));
    }

    [Fact]
    public void LaterPartOfTheSameTypeReplacesTheEarlierOne()
    {
        var source = new FakeSource();
        source.Rows["A"] = [Row("First", "Head1", hit: 10, type: 1), Row("Torso", "Torso", type: 0), Row("Second", "Head1", hit: 90, type: 1)];

        var parts = VatsBodyParts.Targetable(source, "A");

        Assert.Equal(new[] { "Torso", "Second" }, parts.Select(p => p.Name));
        Assert.Equal(90, parts[1].BaseHitChance);
    }

    [Fact]
    public void LaterEmptyTargetPartOfATypeHidesTheEarlierOne()
    {
        var source = new FakeSource();
        source.Rows["A"] = [Row("Head", "Head1", type: 1), Row("Torso", "Torso", type: 0), Row("Head2", "  ", type: 1)];

        var parts = VatsBodyParts.Targetable(source, "A");

        Assert.Equal(new[] { "Torso" }, parts.Select(p => p.Name));
        Assert.DoesNotContain(parts, p => p.PartType == 1);
    }

    [Theory]
    [InlineData(25, true)]
    [InlineData(26, false)]
    [InlineData(255, false)]
    public void PartTypesOutsideTheTwentySixSlotsAreDropped(int type, bool kept)
    {
        var source = new FakeSource();
        source.Rows["A"] = [Row("P", "P", type: (byte)type)];

        Assert.Equal(kept ? 1 : 0, VatsBodyParts.Targetable(source, "A").Count);
    }
}

public class VatsChanceTests
{
    static readonly VatsChanceSettings Esm = VatsTestSettings.Exe with
    {
        NonActorBodyTerm = 50f, WeaponPerceptionOffset = 0.05f, BodyPartMultiplier = 0.075f, PerceptionMultiplier = 0.004f,
        WeaponDistanceMultiplier = 1.25f, DistanceTermMin = 0.05f, DistanceOffset = 0.05f, DistanceMultiplier = 3f, WeaponBaseMultiplier = 0.03f,
    };

    static readonly VatsChanceSettings Exe = VatsTestSettings.Exe;

    static VatsChanceInput In(float distance, float range, float? cone, float accuracy, float perception, int arms, float visibility, byte? toHit, int type = 8) =>
        new(distance, type, range, cone, accuracy, perception, arms, visibility, toHit);

    static void Near(double expected, float? actual)
    {
        Assert.NotNull(actual);
        Assert.InRange((double)actual.Value, expected - 1e-6, expected + 1e-6);
    }

    [Fact]
    public void GmstRecordsOverrideTheExeDefaults()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:Fallout4.esm", "fVATSChanceNonActorBodyTerm", "50");
        Gmst(reader, "000002:Fallout4.esm", "fVATSChanceWeaponPerceptionOffset", "0.05");
        Gmst(reader, "000003:Fallout4.esm", "fVATSChanceBodyPartMultiplier", "0.075");
        Gmst(reader, "000004:Fallout4.esm", "fVATSChancePerceptionMultiplier", "0.004");
        Gmst(reader, "000005:Fallout4.esm", "fVATSChanceWeaponDistanceMultiplier", "1.25");
        Gmst(reader, "000006:Fallout4.esm", "fVATSChanceDistanceTermMin", "0.05");
        Gmst(reader, "000007:Fallout4.esm", "fVATSChanceDistanceOffset", "0.05");
        Gmst(reader, "000008:Fallout4.esm", "fVATSChanceDistanceMultiplier", "3");
        Gmst(reader, "000009:Fallout4.esm", "fVATSChanceWeaponBaseMultiplier", "0.03");

        Assert.Equal(Esm, VatsChanceSettings.Read(reader, VatsTestSettings.Number));
    }

    [Fact]
    public void MissingOrUnreadableGmstKeepsTheDefault()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:Fallout4.esm", "fVATSChanceBodyPartMultiplier", "not a number");
        Gmst(reader, "000002:Fallout4.esm", "fVATSChanceOffset", "NaN");

        Assert.Equal(Exe, VatsChanceSettings.Read(reader, VatsTestSettings.Number));
    }

    [Fact]
    public void AnUnreadSettingTurnsTheChanceOffAndIsNamed()
    {
        var missing = "";

        var settings = VatsChanceSettings.Read(new FakeRecordReader(), name => name == "fVATSChanceOffset" ? null : VatsTestSettings.Number(name), names => missing = names);

        Assert.Null(settings);
        Assert.Equal("fVATSChanceOffset", missing);
    }

    [Fact]
    public void AnUnreadMaxChanceIsNamedNotSubstituted()
    {
        var missing = "";

        var settings = VatsChanceSettings.Read(new FakeRecordReader(), name => name == "fVATSMaxChance" ? null : VatsTestSettings.Number(name), names => missing = names);

        Assert.Null(settings);
        Assert.Equal("fVATSMaxChance", missing);
    }

    [Fact]
    public void BaselineMatchesTheTranscribedFormula()
    {
        Near(0.7409250140190125, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 0.8f, 60)));
        Near(0.3056444823741913, VatsChance.Fraction(Exe, In(300, 800, null, 20, 5, 0, 0.8f, 50)));
    }

    [Fact]
    public void PartToHitScalesTheChanceAndNonActorsUseTheSetting()
    {
        Near(0.3704625070095062, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 0.8f, 30)));
        Near(0.6174376010894775, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 0.8f, null)));
    }

    [Fact]
    public void EachCrippledArmHalvesTheArmFactorDownToTheBase()
    {
        Near(0.44455504417419434, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 1, 0.8f, 60)));
        Near(0.14818501472473145, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 2, 0.8f, 60)));
        Near(0.14818501472473145, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 5, 0.8f, 60)));
    }

    [Fact]
    public void DistanceBeyondRangeFloorsAtTheDistanceTermMinimum()
    {
        Near(0.08009999990463257, VatsChance.Fraction(Esm, In(2000, 1000, null, 0.5f, 6, 0, 0.8f, 60)));
    }

    [Fact]
    public void VisibilityIsScaledByTheMaximumAndClamped()
    {
        Near(0.3704625070095062, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 0.4f, 60)));
        Near(0.7409250140190125, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 2f, 60)));
        Near(0, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 0f, 60)));
    }

    [Fact]
    public void AimModelConeAddsADistanceBonusThatFadesWithDistance()
    {
        Near(0.3270750343799591, VatsChance.Fraction(Esm, In(250, 1000, null, 0.5f, 6, 0, 0.8f, 20)));
        Near(0.48727503418922424, VatsChance.Fraction(Esm, In(250, 1000, 10, 0.5f, 6, 0, 0.8f, 20)));
        Near(0.40329447388648987, VatsChance.Fraction(Exe, In(300, 800, 15, 20, 5, 0, 0.8f, 50)));
    }

    [Fact]
    public void NaNOrZeroConeMaximumDegreesDegradesSafely()
    {
        var plain = VatsChance.Fraction(Esm, In(250, 1000, null, 0.5f, 6, 0, 0.8f, 20));

        Assert.Equal(plain, VatsChance.Fraction(Esm with { ConeDistanceMaxDegrees = float.NaN }, In(250, 1000, 10, 0.5f, 6, 0, 0.8f, 20)));
        Assert.Equal(plain, VatsChance.Fraction(Esm with { ConeDistanceMaxDegrees = 0f }, In(250, 1000, 0, 0.5f, 6, 0, 0.8f, 20)));
        var saturated = VatsChance.Fraction(Esm with { ConeDistanceMaxDegrees = 0f }, In(250, 1000, 10, 0.5f, 6, 0, 0.8f, 20));
        Assert.NotNull(saturated);
        Assert.InRange(saturated.Value, 0f, 1f);
        Assert.True(saturated > plain);
    }

    [Fact]
    public void NaNSettingsGiveZeroNotNaN()
    {
        Assert.Equal(0f, VatsChance.Fraction(Esm with { BodyPartMultiplier = float.NaN }, In(250, 1000, null, 0.5f, 6, 0, 0.8f, 20)));
    }

    [Fact]
    public void ResultIsZeroBelowTheFloorAndOneAboveTheCeiling()
    {
        Near(0, VatsChance.Fraction(Esm, In(1250, 1000, null, 0, 1, 0, 0.8f, 1)));
        Near(0, VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 0.8f, 0)));
        Near(1, VatsChance.Fraction(Esm, In(0, 1000, null, 10, 10, 0, 0.8f, 100)));
    }

    [Fact]
    public void InfiniteDistanceReadsAsZero()
    {
        Assert.Equal(
            VatsChance.Fraction(Esm, In(0, 1000, null, 0.5f, 6, 0, 0.8f, 60)),
            VatsChance.Fraction(Esm, In(float.PositiveInfinity, 1000, null, 0.5f, 6, 0, 0.8f, 60)));
    }

    [Fact]
    public void ZeroRangeOrZeroMaximumVisibilityTakeTheNeutralBranch()
    {
        var noRange = VatsChance.Fraction(Esm, In(500, 0, null, 0.5f, 6, 0, 0.8f, 60));
        var inRangeAtZeroDistance = VatsChance.Fraction(Esm, In(0, 1000, null, 0.5f, 6, 0, 0.8f, 60));
        Assert.Equal(inRangeAtZeroDistance, noRange);

        var noMax = VatsChance.Fraction(Esm with { PartVisibilityMax = 0f }, In(500, 1000, null, 0.5f, 6, 0, 0f, 60));
        var full = VatsChance.Fraction(Esm, In(500, 1000, null, 0.5f, 6, 0, 0.8f, 60));
        Assert.Equal(full, noMax);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(6)]
    public void MeleeWeaponTypesHaveNoRangedChance(int type)
    {
        Assert.Null(VatsChance.Fraction(Esm, In(100, 1000, null, 0.5f, 6, 0, 0.8f, 60, type)));
    }

    [Fact]
    public void FirstRangedWeaponTypeIsComputed()
    {
        Assert.NotNull(VatsChance.Fraction(Esm, In(100, 1000, null, 0.5f, 6, 0, 0.8f, 60, VatsChance.FirstRangedWeaponType)));
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(0.7409250140190125f, 74)]
    [InlineData(0.745f, 75)]
    [InlineData(1f, 100)]
    public void PercentRoundsTheFraction(float fraction, int percent)
    {
        Assert.Equal(percent, VatsChance.Percent(fraction));
    }

    static void Gmst(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[VatsChanceSettings.FloatPath] = value;
}

public class VatsGap9Tests
{
    static VatsPart Part(string id, int cost, double x, double y) =>
        new(id, id, 70, 100, false, cost, new VatsPoint(x, y));

    static VatsTarget Target(string id, params VatsPart[] parts) =>
        new(id, id, 10, 100, true, new List<VatsResistance>(), parts);

    static FakeVatsTargets Fake()
    {
        var fake = new FakeVatsTargets { InitialTargetId = "A" };
        fake.Targets.Add(Target("A", Part("head", 20, 960, 300), Part("torso", 15, 960, 500)));
        fake.Targets.Add(Target("B", Part("torso", 15, 900, 500)));
        return fake;
    }

    static VatsMenuModel Open(FakeVatsTargets fake, bool arm = true)
    {
        var model = new VatsMenuModel(fake);
        model.Begin();
        if (arm)
            model.Arm();
        return model;
    }

    [Theory]
    [InlineData(50, 2, 50)]
    [InlineData(45, 1, 20)]
    public void The_queue_counts_the_reload_a_near_empty_magazine_needs(int actionPoints, int queued, int cost)
    {
        var fake = Fake();
        fake.ActionPoints = actionPoints;
        fake.Magazine = new VatsMagazine(Clip: 1, Capacity: 6, Reserve: 10, ReloadActionPoints: 10);
        var model = Open(fake);

        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Queue);

        Assert.Equal(queued, model.Queue.Count);
        Assert.Equal(cost, model.QueuedCost);
    }

    static VatsMenuModel Playback(FakeVatsTargets fake)
    {
        VatsMenuModel model = Open(fake);
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Accept);
        return model;
    }

    [Fact]
    public void Arming_is_off_until_Arm_and_stays_on_when_armed_twice()
    {
        var model = Open(Fake(), arm: false);
        Assert.False(model.IsArmed);

        model.Arm();
        model.Arm();

        Assert.True(model.IsArmed);
    }

    [Fact]
    public void Critical_is_only_enabled_in_playback_with_the_meter_ready()
    {
        var fake = Fake();
        fake.CriticalReady = true;
        var model = Open(fake);
        Assert.False(model.CriticalEnabled);

        model.Handle(VatsCommand.Queue);
        Assert.False(model.CriticalEnabled);

        model.Handle(VatsCommand.Accept);
        Assert.True(model.CriticalEnabled);

        fake.CriticalReady = false;
        model.Refresh();
        Assert.False(model.CriticalEnabled);
    }

    [Fact]
    public void Critical_is_disabled_after_it_was_requested_and_the_cue_and_event_fire_once()
    {
        var fake = Fake();
        fake.CriticalReady = true;
        var model = Playback(fake);
        var cues = new List<string>();
        int requests = 0;
        model.AudioCue += cues.Add;
        model.CriticalRequested += () => requests++;

        model.Handle(VatsCommand.Critical);
        model.Handle(VatsCommand.Critical);

        Assert.False(model.CriticalEnabled);
        Assert.Equal(1, requests);
        Assert.Equal(new[] { "critical_fire" }, cues);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Critical_command_requests_nothing_when_not_in_playback_or_meter_not_ready(bool inPlayback, bool ready)
    {
        var fake = Fake();
        fake.CriticalReady = ready;
        var model = inPlayback ? Playback(fake) : Open(fake);
        var cues = new List<string>();
        int requests = 0;
        model.AudioCue += cues.Add;
        model.CriticalRequested += () => requests++;

        Assert.True(model.Handle(VatsCommand.Critical));

        Assert.Equal(0, requests);
        Assert.Empty(cues);
        Assert.False(model.CriticalEnabled);
    }

    [Fact]
    public void Abort_is_enabled_until_requested_and_the_cue_and_event_fire_once()
    {
        var model = Playback(Fake());
        var cues = new List<string>();
        int aborts = 0;
        model.AudioCue += cues.Add;
        model.PlaybackAbortRequested += () => aborts++;
        Assert.True(model.AbortEnabled);

        model.Handle(VatsCommand.Return);
        model.Handle(VatsCommand.Return);

        Assert.False(model.AbortEnabled);
        Assert.Equal(1, aborts);
        Assert.Equal(new[] { "abort" }, cues);
        Assert.Equal(VatsPhase.Playback, model.Phase);
    }

    [Fact]
    public void Abort_is_reported_enabled_while_targeting()
    {
        Assert.True(Open(Fake()).AbortEnabled);
    }

    [Fact]
    public void Playback_hints_are_critical_then_abort_and_follow_the_enabled_flags()
    {
        var fake = Fake();
        var model = Playback(fake);
        Assert.Equal(new[] { ("CRITICAL", false), ("ABORT", true) }, model.HintLabels);

        fake.CriticalReady = true;
        model.Refresh();
        Assert.Equal(new[] { ("CRITICAL", true), ("ABORT", true) }, model.HintLabels);

        model.Handle(VatsCommand.Critical);
        Assert.Equal(new[] { ("CRITICAL", false), ("ABORT", true) }, model.HintLabels);

        model.Handle(VatsCommand.Return);
        Assert.Equal(new[] { ("CRITICAL", false), ("ABORT", false) }, model.HintLabels);
    }

    [Fact]
    public void Targeting_hints_list_body_part_and_cycle_only_when_they_apply()
    {
        var fake = Fake();
        var model = Open(fake);
        Assert.Equal(
            new[] { ("SELECT", true), ("ACCEPT", false), ("RETURN", true), ("BODY PART", true), ("CYCLE TARGETS", true) },
            model.HintLabels);

        model.Handle(VatsCommand.CycleNext);
        Assert.Equal(
            new[] { ("SELECT", true), ("ACCEPT", false), ("RETURN", true), ("CYCLE TARGETS", true) },
            model.HintLabels);

        fake.Kill("A");
        model.Refresh();
        Assert.Equal(new[] { ("SELECT", true), ("ACCEPT", false), ("RETURN", true) }, model.HintLabels);
    }

    [Fact]
    public void Critical_notice_starts_empty_is_replaced_by_each_call_and_raises_Changed_once_per_call()
    {
        var model = Open(Fake());
        int changed = 0;
        model.Changed += () => changed++;
        Assert.Null(model.CriticalNotice);

        model.ShowCriticalNotice("CRITICAL HIT");
        Assert.Equal("CRITICAL HIT", model.CriticalNotice);
        Assert.Equal(1, changed);

        model.ShowCriticalNotice("GUARANTEED");
        Assert.Equal("GUARANTEED", model.CriticalNotice);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Playback_commands_keep_the_queue_and_accept_is_ignored()
    {
        var model = Playback(Fake());
        var accepted = new List<IReadOnlyList<VatsQueued>>();
        model.Accepted += accepted.Add;

        model.Handle(VatsCommand.Accept);

        Assert.Empty(accepted);
        var queued = Assert.Single(model.Queue);
        Assert.Equal(("A", "head", 20), (queued.TargetId, queued.PartId, queued.Cost));
        Assert.Equal(model.Snapshot.Targets[0].Parts.Single(part => part.Id == "head").HitChance, queued.Chance);
    }
}

public class VatsPartChancesTests
{
    static readonly VatsChanceSettings Esm = VatsTestSettings.Exe with
    {
        NonActorBodyTerm = 50f, WeaponPerceptionOffset = 0.05f, BodyPartMultiplier = 0.075f, PerceptionMultiplier = 0.004f,
        WeaponDistanceMultiplier = 1.25f, DistanceTermMin = 0.05f, DistanceOffset = 0.05f, DistanceMultiplier = 3f, WeaponBaseMultiplier = 0.03f,
    };

    static readonly VatsBodyPart Head = new("Head", "Head1", "Head", 1, 30, 2f, 20, VatsPartFlags.None);
    static readonly VatsBodyPart Torso = new("Torso", "Torso", "Chest", 0, 60, 1f, 75, VatsPartFlags.None);
    static readonly VatsBodyPart Root = new("Root", "Root", "Root", 18, 0, 1f, 0, VatsPartFlags.None);

    static VatsAim Aim(int type = 8) => new(500f, type, 1000f, null, 0.5f, 6f, 0);

    static VatsPartState State(float visibility = 0.8f, int ap = 20) => new(visibility, ap, 90, false, new VatsPoint(10, 20));

    [Fact]
    public void RowsCarryTheComputedPercentAndTheHostState()
    {
        var rows = VatsPartChances.Build(Esm, [Torso, Head], Aim(), _ => State());

        Assert.NotNull(rows);
        Assert.Equal(new[] { "0", "1" }, rows.Select(r => r.Id));
        Assert.Equal(new[] { "Torso", "Head" }, rows.Select(r => r.Name));
        Assert.Equal(new[] { 74, 37 }, rows.Select(r => r.HitChance));
        Assert.All(rows, r => Assert.Equal(20, r.ApCost));
        Assert.All(rows, r => Assert.Equal(90, r.Health));
        Assert.All(rows, r => Assert.Equal(new VatsPoint(10, 20), r.Screen));
    }

    [Fact]
    public void ZeroToHitPartsShowZeroPercent()
    {
        var rows = VatsPartChances.Build(Esm, [Root], Aim(), _ => State());

        Assert.Equal(0, Assert.Single(rows!).HitChance);
    }

    [Fact]
    public void PartsTheHostGivesNoStateAreNotOffered()
    {
        var rows = VatsPartChances.Build(Esm, [Torso, Head], Aim(), p => p.PartType == 1 ? State() : null);

        Assert.Equal("Head", Assert.Single(rows!).Name);
    }

    [Fact]
    public void PerPartVisibilityScalesEachRow()
    {
        var rows = VatsPartChances.Build(Esm, [Torso, Torso with { PartType = 6 }], Aim(), p => State(p.PartType == 6 ? 0.4f : 0.8f));

        Assert.Equal(new[] { 74, 37 }, rows!.Select(r => r.HitChance));
    }

    [Fact]
    public void CrippledArmsLowerEveryRow()
    {
        var rows = VatsPartChances.Build(Esm, [Torso], Aim() with { CrippledArmCount = 1 }, _ => State());

        Assert.Equal(44, Assert.Single(rows!).HitChance);
    }

    [Fact]
    public void MeleeWeaponHasNoRows()
    {
        Assert.Null(VatsPartChances.Build(Esm, [Torso], Aim(type: 6), _ => State()));
    }

    [Fact]
    public void NoPartsGivesAnEmptyList()
    {
        Assert.Empty(VatsPartChances.Build(Esm, new List<VatsBodyPart>(), Aim(), _ => State())!);
    }

    [Fact]
    public void ToHitAboveTheByteRangeIsClampedNotWrapped()
    {
        var rows = VatsPartChances.Build(Esm, [Torso with { BaseHitChance = 300 }], Aim(), _ => State());
        var max = VatsPartChances.Build(Esm, [Torso with { BaseHitChance = 255 }], Aim(), _ => State());

        Assert.Equal(max!.Single().HitChance, rows!.Single().HitChance);
    }
}

public class VatsDamageCalculatorTests
{
    static readonly VatsBodyPart Head = new("Head", "Head1", "Head", 1, 30, 2f, 20, VatsPartFlags.None);
    static readonly VatsBodyPart Torso = new("Torso", "Torso", "Chest", 0, 60, 1f, 75, VatsPartFlags.None);

    static VatsBodyPart Part(float damageMult) => new("Part", "Part", "Part", 0, 50, damageMult, 50, VatsPartFlags.None);

    [Theory]
    [InlineData(100.0, true, 200.0)]
    [InlineData(50.0, false, 50.0)]
    [InlineData(0.0, true, 0.0)]
    public void PartMultiplierScalesTheBaseDamage(double baseDamage, bool head, double dealt)
    {
        var result = VatsDamageCalculator.Compute(baseDamage, head ? Head : Torso);

        Assert.Equal(new VatsDamageBreakdown(baseDamage, dealt, 0.0, dealt), result);
    }

    [Fact]
    public void MissingPartUsesOnlyTheExplicitPartMultiplier()
    {
        var result = VatsDamageCalculator.Compute(100.0, null, new VatsShotModifiers(PartMultiplier: 1.5));

        Assert.Equal(new VatsDamageBreakdown(100.0, 150.0, 0.0, 150.0), result);
    }

    [Fact]
    public void ExplicitPartMultiplierStacksOnThePartMultiplier()
    {
        var result = VatsDamageCalculator.Compute(100.0, Head, new VatsShotModifiers(PartMultiplier: 1.5));

        Assert.Equal(300.0, result.PartDamage);
        Assert.Equal(300.0, result.FinalDamage);
    }

    [Fact]
    public void DefaultModifiersLeaveTheShotUnchanged()
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers());

        Assert.Equal(new VatsDamageBreakdown(100.0, 100.0, 0.0, 100.0), result);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void InvalidPartDamageMultiplierFallsBackToOne(float damageMult)
    {
        var result = VatsDamageCalculator.Compute(100.0, Part(damageMult));

        Assert.Equal(100.0, result.PartDamage);
    }

    [Theory]
    [InlineData(2f, 2.0)]
    [InlineData(1f, 1.0)]
    [InlineData(0f, 1.0)]
    [InlineData(-3f, 1.0)]
    [InlineData(float.NaN, 1.0)]
    [InlineData(float.PositiveInfinity, 1.0)]
    public void EffectivePartMultiplierKeepsOnlyFinitePositiveValues(float input, double expected)
    {
        Assert.Equal(expected, VatsDamageCalculator.EffectivePartMultiplier(input));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-2.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidExplicitPartMultiplierFallsBackToOne(double partMultiplier)
    {
        var result = VatsDamageCalculator.Compute(100.0, null, new VatsShotModifiers(PartMultiplier: partMultiplier));

        Assert.Equal(100.0, result.PartDamage);
    }

    [Fact]
    public void CriticalDoublesByDefaultAndAddsTheFlatBonus()
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsCritical: true, BonusCriticalDamage: 25.0));

        Assert.Equal(new VatsDamageBreakdown(100.0, 100.0, 125.0, 225.0), result);
    }

    [Fact]
    public void CriticalMultiplierScalesTheCriticalBonus()
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsCritical: true, CriticalMultiplier: 1.5));

        Assert.Equal(new VatsDamageBreakdown(100.0, 100.0, 50.0, 150.0), result);
    }

    [Fact]
    public void UnitCriticalMultiplierAllowsFlatOnlyCriticalBonus()
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso,
            new VatsShotModifiers(IsCritical: true, CriticalMultiplier: 1.0, BonusCriticalDamage: 25.0));

        Assert.Equal(new VatsDamageBreakdown(100.0, 100.0, 25.0, 125.0), result);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(-2.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void CriticalMultiplierBelowOneFallsBackToTwo(double criticalMultiplier)
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsCritical: true, CriticalMultiplier: criticalMultiplier));

        Assert.Equal(100.0, result.CriticalBonusDamage);
        Assert.Equal(200.0, result.FinalDamage);
    }

    [Theory]
    [InlineData(0.0, 1.0)]
    [InlineData(-10.0, 1.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(100.0, 0.0)]
    public void ZeroOrZeroedShotDealsNoBonusCriticalDamage(double baseDamage, double bonusMultiplier)
    {
        var result = VatsDamageCalculator.Compute(baseDamage, Torso,
            new VatsShotModifiers(IsCritical: true, BonusCriticalDamage: 25.0, BonusMultiplier: bonusMultiplier));

        Assert.Equal(0.0, result.PartDamage);
        Assert.Equal(0.0, result.CriticalBonusDamage);
        Assert.Equal(0.0, result.FinalDamage);
    }

    [Theory]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidBonusCriticalDamageIsIgnored(double bonus)
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsCritical: true, BonusCriticalDamage: bonus));

        Assert.Equal(100.0, result.CriticalBonusDamage);
        Assert.Equal(200.0, result.FinalDamage);
    }

    [Fact]
    public void NoCriticalLeavesNoCriticalBonus()
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsCritical: false, BonusCriticalDamage: 50.0));

        Assert.Equal(0.0, result.CriticalBonusDamage);
        Assert.Equal(100.0, result.FinalDamage);
    }

    [Fact]
    public void SneakMultiplierAppliesOnlyForSneakAttacks()
    {
        var sneak = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsSneakAttack: true, SneakMultiplier: 2.5));
        var open = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsSneakAttack: false, SneakMultiplier: 2.5));

        Assert.Equal(250.0, sneak.PartDamage);
        Assert.Equal(100.0, open.PartDamage);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidSneakMultiplierIsIgnored(double sneakMultiplier)
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(IsSneakAttack: true, SneakMultiplier: sneakMultiplier));

        Assert.Equal(100.0, result.PartDamage);
    }

    [Fact]
    public void BonusMultiplierScalesTheShot()
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(BonusMultiplier: 1.5));

        Assert.Equal(150.0, result.PartDamage);
        Assert.Equal(150.0, result.FinalDamage);
    }

    [Fact]
    public void ZeroBonusMultiplierZeroesTheShot()
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(BonusMultiplier: 0.0));

        Assert.Equal(new VatsDamageBreakdown(100.0, 0.0, 0.0, 0.0), result);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidBonusMultiplierIsIgnored(double bonusMultiplier)
    {
        var result = VatsDamageCalculator.Compute(100.0, Torso, new VatsShotModifiers(BonusMultiplier: bonusMultiplier));

        Assert.Equal(100.0, result.PartDamage);
    }

    [Theory]
    [InlineData(-10.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidBaseDamageBecomesZero(double baseDamage)
    {
        var result = VatsDamageCalculator.Compute(baseDamage, Head, new VatsShotModifiers(IsCritical: true));

        Assert.Equal(new VatsDamageBreakdown(0.0, 0.0, 0.0, 0.0), result);
    }

    [Fact]
    public void PartSneakBonusAndCriticalCompose()
    {
        var modifiers = new VatsShotModifiers(
            PartMultiplier: 1.5, IsCritical: true, CriticalMultiplier: 2.0, BonusCriticalDamage: 10.0,
            IsSneakAttack: true, SneakMultiplier: 2.0, BonusMultiplier: 1.0);

        var result = VatsDamageCalculator.Compute(100.0, Head, modifiers);

        // Critical bonus (critMult - 1) * base is additive with sneak (not multiplying sneak).
        Assert.Equal(new VatsDamageBreakdown(100.0, 600.0, 310.0, 910.0), result);
    }

    [Fact]
    public void OverflowingDamageStaysFiniteAndNonNegative()
    {
        var result = VatsDamageCalculator.Compute(
            double.MaxValue, Head, new VatsShotModifiers(IsCritical: true, BonusCriticalDamage: double.MaxValue));

        Assert.True(double.IsFinite(result.BaseDamage));
        Assert.True(double.IsFinite(result.PartDamage));
        Assert.True(double.IsFinite(result.CriticalBonusDamage));
        Assert.True(double.IsFinite(result.FinalDamage));
        Assert.True(result.PartDamage >= 0.0);
        Assert.True(result.CriticalBonusDamage >= 0.0);
        Assert.True(result.FinalDamage >= result.PartDamage);
    }
}

public class VatsCritMeterTests
{
    [Fact]
    public void PartialChargeAccumulatesWithoutBanking()
    {
        var meter = new VatsCritMeter();

        Assert.Equal(0, meter.RecordHit(40.0));
        Assert.Equal(40.0, meter.ChargeIntoNext);
        Assert.Equal(0.4, meter.Fraction, 12);
        Assert.False(meter.HasCrit);
    }

    [Fact]
    public void AFullThresholdBanksOneCritical()
    {
        var meter = new VatsCritMeter();

        Assert.Equal(1, meter.RecordHit(100.0));
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction, 12);
        Assert.True(meter.HasCrit);
    }

    [Fact]
    public void OvershootIsCarriedUntilTheBankIsFull()
    {
        var meter = new VatsCritMeter(maxBanked: 3);

        Assert.Equal(2, meter.RecordHit(250.0));
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(50.0, meter.ChargeIntoNext);
    }

    [Fact]
    public void BankIsCappedAndOvershootIsDroppedOnceFull()
    {
        var meter = new VatsCritMeter(maxBanked: 2);

        Assert.Equal(2, meter.RecordHit(350.0));
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);

        Assert.Equal(0, meter.RecordHit(500.0));
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidHitsAddNothing(double amount)
    {
        var meter = new VatsCritMeter();

        Assert.Equal(0, meter.RecordHit(amount));
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(0, meter.BankedCrits);
    }

    [Fact]
    public void SpendingACriticalDecrementsTheBank()
    {
        var meter = new VatsCritMeter();

        Assert.False(meter.TrySpendCrit());

        meter.RecordHit(100.0);

        Assert.True(meter.TrySpendCrit());
        Assert.Equal(0, meter.BankedCrits);
        Assert.False(meter.TrySpendCrit());
    }

    [Fact]
    public void FractionTracksChargeUntilTheBankIsFull()
    {
        var meter = new VatsCritMeter(maxBanked: 2);

        meter.RecordHit(50.0);
        Assert.Equal(0.5, meter.Fraction, 12);

        meter.RecordHit(50.0);
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(0.0, meter.Fraction, 12);

        meter.RecordHit(50.0);
        Assert.Equal(0.5, meter.Fraction, 12);

        meter.RecordHit(50.0);
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(1.0, meter.Fraction, 12);
    }

    [Fact]
    public void CaptureAndRestoreRoundTrip()
    {
        var meter = new VatsCritMeter(maxBanked: 2);
        meter.RecordHit(150.0);

        var state = meter.Capture();
        var restored = new VatsCritMeter(maxBanked: 2, initialState: state);

        Assert.Equal(state, restored.Capture());
        Assert.Equal(1, restored.BankedCrits);
        Assert.Equal(50.0, restored.ChargeIntoNext);
    }

    [Fact]
    public void RestoreClampsOutOfRangeState()
    {
        var meter = new VatsCritMeter(maxBanked: 2);

        meter.Restore(new VatsCritMeterState(99, double.NaN));
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);

        meter.Restore(new VatsCritMeterState(-3, -10.0));
        Assert.Equal(0, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);

        meter.Restore(new VatsCritMeterState(0, 500.0));
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction);
    }

    [Fact]
    public void ConstructorSanitisesThresholdAndBankSize()
    {
        Assert.Equal(VatsCritMeter.DefaultThreshold, new VatsCritMeter(threshold: 0.0).Threshold);
        Assert.Equal(VatsCritMeter.DefaultThreshold, new VatsCritMeter(threshold: double.NaN).Threshold);
        Assert.Equal(VatsCritMeter.AbsoluteMaxBanked, new VatsCritMeter(maxBanked: 99).MaxBanked);
        Assert.Equal(1, new VatsCritMeter(maxBanked: 0).MaxBanked);
        Assert.Equal(1, new VatsCritMeter(maxBanked: -4).MaxBanked);
        Assert.Equal(3, new VatsCritMeter(maxBanked: 3).MaxBanked);
    }

    [Fact]
    public void CustomThresholdControlsBanking()
    {
        var meter = new VatsCritMeter(threshold: 40.0, maxBanked: 2);

        Assert.Equal(1, meter.RecordHit(45.0));
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(5.0, meter.ChargeIntoNext);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ConfigureRejectsInvalidThresholdWithoutChangingState(double threshold)
    {
        var meter = new VatsCritMeter(threshold: 80.0, maxBanked: 2);
        meter.RecordHit(90.0);

        Assert.False(meter.Configure(threshold, 3));
        Assert.Equal(80.0, meter.Threshold);
        Assert.Equal(2, meter.MaxBanked);
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(10.0, meter.ChargeIntoNext);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-4, 1)]
    [InlineData(99, VatsCritMeter.AbsoluteMaxBanked)]
    [InlineData(3, 3)]
    public void ConfigureClampsMaxBankedToAbsoluteRange(int maxBanked, int expected)
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);

        Assert.True(meter.Configure(50.0, maxBanked));
        Assert.Equal(50.0, meter.Threshold);
        Assert.Equal(expected, meter.MaxBanked);
    }

    [Fact]
    public void ConfigureClampsBankedCritsWhenBankShrinks()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 3);
        Assert.Equal(3, meter.RecordHit(350.0));
        Assert.Equal(3, meter.BankedCrits);

        Assert.True(meter.Configure(100.0, 1));

        Assert.Equal(1, meter.MaxBanked);
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction, 12);
    }

    [Fact]
    public void ConfigureClearsChargeWhenShrunkenBankStaysFull()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 3);
        meter.RecordHit(250.0);
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(50.0, meter.ChargeIntoNext);

        Assert.True(meter.Configure(100.0, 2));

        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction, 12);
    }

    [Fact]
    public void ConfigureBanksChargeWhenThresholdDropsBelowIt()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);
        meter.RecordHit(80.0);
        Assert.Equal(0, meter.BankedCrits);
        Assert.Equal(80.0, meter.ChargeIntoNext);

        Assert.True(meter.Configure(50.0, 2));

        Assert.Equal(50.0, meter.Threshold);
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(30.0, meter.ChargeIntoNext);
    }

    [Fact]
    public void ConfigureBanksMultipleCritsWhenThresholdDropsFarEnough()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 3);
        meter.RecordHit(80.0);

        Assert.True(meter.Configure(30.0, 3));

        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(20.0, meter.ChargeIntoNext);
    }

    [Fact]
    public void ConfigureCapsBankedCritsWhenThresholdDropsAndDropsOvershoot()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);
        meter.RecordHit(90.0);

        Assert.True(meter.Configure(30.0, 2));

        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction, 12);
    }

    [Fact]
    public void ConfigureKeepsChargeWhenThresholdStaysAboveIt()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);
        meter.RecordHit(40.0);

        Assert.True(meter.Configure(80.0, 2));

        Assert.Equal(0, meter.BankedCrits);
        Assert.Equal(40.0, meter.ChargeIntoNext);
        Assert.Equal(0.5, meter.Fraction, 12);
    }
}

public class VatsHostTests
{
    static readonly VatsChanceSettings Esm = VatsTestSettings.Exe with
    {
        NonActorBodyTerm = 50f, WeaponPerceptionOffset = 0.05f, BodyPartMultiplier = 0.075f, PerceptionMultiplier = 0.004f,
        WeaponDistanceMultiplier = 1.25f, DistanceTermMin = 0.05f, DistanceOffset = 0.05f, DistanceMultiplier = 3f, WeaponBaseMultiplier = 0.03f,
    };

    sealed class FakeBodyParts : IBodyPartSource
    {
        public int Calls { get; private set; }

        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey)
        {
            Calls++;
            return actorBaseKey == "Human"
                ? [new("Torso", "COM", "Torso", 0, 1f, 14, 75, 60), new("Head", "Head", "Head1", 1, 2f, 27, 20, 30)]
                : null;
        }
    }

    sealed class FakeScene : IVatsScene
    {
        private string? _initialTargetId;
        private bool _hasInitialTargetOverride;

        public VatsShooter? Shooter0 { get; set; } = new(6f, 0, 80, 100, 0.5, true, 8, 1000f, null, 0.5f);

        public List<VatsCandidate> Cands { get; } = new();

        public Dictionary<(string, byte), VatsPartState> States { get; } = new();

        public bool Valid { get; set; } = true;

        public string? InitialTargetId { get => _hasInitialTargetOverride ? _initialTargetId : Cands.FirstOrDefault()?.Id; set { _initialTargetId = value; _hasInitialTargetOverride = true; } }

        public VatsShooter? Shooter() => Shooter0;

        public IReadOnlyList<VatsCandidate> Candidates() => Cands;

        public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part) =>
            States.TryGetValue((candidate.Id, part.PartType), out var state) ? state : null;

        public VatsPoint? View { get; set; }

        public VatsPoint? ViewSize => View;

        public bool StillValid() => Valid;
    }

    static VatsCandidate Raider(string id = "r1", bool alive = true, string baseKey = "Human", float distance = 500f) =>
        new(id, "Raider", 8, 80, alive, baseKey, distance, []);

    static VatsPartState State(float visibility = 0.8f) => new(visibility, 20, 90, false, new VatsPoint(1, 2));

    static FakeScene SceneWith(params VatsCandidate[] candidates)
    {
        var scene = new FakeScene();
        scene.Cands.AddRange(candidates);
        foreach (var c in candidates)
        {
            scene.States[(c.Id, 0)] = State();
            scene.States[(c.Id, 1)] = State();
        }
        return scene;
    }

    [Fact]
    public void ListsTargetsWithComputedPartChancesAndShooterVitals()
    {
        var host = new VatsHost(SceneWith(Raider()), new FakeBodyParts(), Esm);

        var snapshot = host.Snapshot();

        Assert.Equal(80, snapshot.ActionPoints);
        Assert.Equal(100, snapshot.MaxActionPoints);
        Assert.True(snapshot.CriticalReady);
        Assert.True(snapshot.StillValid);
        var target = Assert.Single(snapshot.Targets);
        Assert.Equal("r1", target.Id);
        Assert.Equal(new[] { 74, 37 }, target.Parts.Select(p => p.HitChance));
        Assert.Equal("r1", host.InitialTargetId);
    }

    [Fact]
    public void PreferredTargetOutsideTheEligibleSnapshotLeavesNoFocus()
    {
        var scene = SceneWith(Raider("near"), Raider("far"));
        scene.InitialTargetId = "far";
        scene.States.Remove(("far", 0));
        scene.States.Remove(("far", 1));
        var model = new VatsMenuModel(new VatsHost(scene, new FakeBodyParts(), Esm));

        Assert.Null(model.Focus);
    }

    [Fact]
    public void MissingPreferredTargetLeavesNoFocus()
    {
        var scene = SceneWith(Raider("near"));
        scene.InitialTargetId = null;
        var model = new VatsMenuModel(new VatsHost(scene, new FakeBodyParts(), Esm));

        Assert.Null(model.Focus);
    }

    [Fact]
    public void AnAimedTargetWithNoOfferedPartLeavesNoFocus()
    {
        var scene = SceneWith(Raider("covered"), Raider("visible"));
        scene.InitialTargetId = "covered";
        scene.States.Remove(("covered", 0));
        scene.States.Remove(("covered", 1));
        var model = new VatsMenuModel(new VatsHost(scene, new FakeBodyParts(), Esm));

        Assert.Null(model.Focus);
    }

    [Fact]
    public void NoEligibleTargetsLeavesNoInitialFocus()
    {
        var scene = SceneWith();
        scene.InitialTargetId = "near";
        var model = new VatsMenuModel(new VatsHost(scene, new FakeBodyParts(), Esm));

        Assert.Null(model.Focus);
        Assert.Empty(model.Snapshot.Targets);
    }

    [Fact]
    public void NoShooterGivesAnInvalidEmptySnapshot()
    {
        var scene = SceneWith(Raider());
        scene.Shooter0 = null;

        var snapshot = new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot();

        Assert.Empty(snapshot.Targets);
        Assert.False(snapshot.StillValid);
    }

    [Fact]
    public void UnknownWeaponAccuracyListsNoParts()
    {
        var scene = SceneWith(Raider());
        scene.Shooter0 = scene.Shooter0! with { WeaponAccuracy = null };

        Assert.Empty(new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot().Targets);
    }

    [Fact]
    public void ConservativeDefaultsStillListPartsWithLowerChances()
    {
        var scene = SceneWith(Raider());
        scene.Shooter0 = new(VatsAssumptions.ConservativePerception, 0, 80, 100, 0, false, 8, 1000f, null, VatsAssumptions.ConservativeWeaponAccuracy);

        var target = Assert.Single(new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot().Targets);

        Assert.Equal(new[] { 45, 22 }, target.Parts.Select(p => p.HitChance));
        Assert.All(target.Parts, p => Assert.Equal(20, p.ApCost));
    }

    [Fact]
    public void ApCostRoundsTheWeaponCostUpAndRefusesAnUnusableOne()
    {
        Assert.Equal(20, VatsAssumptions.ApCost(20.0));
        Assert.Equal(21, VatsAssumptions.ApCost(20.2));
        Assert.Null(VatsAssumptions.ApCost(0));
        Assert.Null(VatsAssumptions.ApCost(-5));
        Assert.Null(VatsAssumptions.ApCost(double.NaN));
        Assert.Null(VatsAssumptions.ApCost(double.PositiveInfinity));
    }

    [Fact]
    public void SnapshotCarriesTheSceneViewSizeAndKeepsTheDefaultWithoutOne()
    {
        var scene = SceneWith(Raider());
        Assert.Equal(1920, new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot().ViewWidth);

        scene.View = new VatsPoint(1280, 720);
        var snapshot = new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot();

        Assert.Equal(1280, snapshot.ViewWidth);
        Assert.Equal(720, snapshot.ViewHeight);
    }

    [Fact]
    public void MeleeWeaponListsNoParts()
    {
        var scene = SceneWith(Raider());
        scene.Shooter0 = scene.Shooter0! with { WeaponType = 3 };

        Assert.Empty(new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot().Targets);
    }

    [Fact]
    public void DeadAndPartlessTargetsAreNotListed()
    {
        var scene = SceneWith(Raider("dead", alive: false), Raider("robot", baseKey: "Unknown"), Raider("live"));

        var snapshot = new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot();

        Assert.Equal("live", Assert.Single(snapshot.Targets).Id);
    }

    [Fact]
    public void PartsOutOfSightAreOmittedAndDistanceLowersTheChance()
    {
        var scene = SceneWith(Raider("near"), Raider("far", distance: 2000f));
        scene.States.Remove(("near", 1));

        var targets = new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot().Targets;

        Assert.Equal(new[] { 74 }, targets.Single(t => t.Id == "near").Parts.Select(p => p.HitChance));
        Assert.Equal(new[] { 8, 4 }, targets.Single(t => t.Id == "far").Parts.Select(p => p.HitChance));
    }

    [Fact]
    public void CrippledArmsOfTheShooterLowerEveryChance()
    {
        var scene = SceneWith(Raider());
        scene.Shooter0 = scene.Shooter0! with { CrippledArms = 1 };

        var target = Assert.Single(new VatsHost(scene, new FakeBodyParts(), Esm).Snapshot().Targets);

        Assert.Equal(44, target.Parts[0].HitChance);
    }

    [Fact]
    public void BodyPartsAreReadOncePerBaseKey()
    {
        var source = new FakeBodyParts();
        var host = new VatsHost(SceneWith(Raider("a"), Raider("b")), source, Esm);

        host.Snapshot();
        host.Snapshot();

        Assert.Equal(1, source.Calls);
    }

    sealed class FakeSink : IVatsShotSink
    {
        public List<string> Log { get; } = new();

        public HashSet<string> Dead { get; } = new();

        public bool CriticalArmed { get; set; }

        public int CriticalHits { get; private set; }

        public bool KillOnHit { get; set; }

        public int Spent { get; private set; }

        public int Rounds { get; set; } = 100;

        public double ActionSeconds { get; set; }

        public int Consumed { get; private set; }

        public bool CanTarget(string targetId) => !Dead.Contains(targetId);

        public bool TryConsumeRound()
        {
            if (Rounds <= 0)
                return false;
            Rounds--;
            Consumed++;
            return true;
        }

        public void SpendActionPoints(int cost)
        {
            Spent += cost;
            Log.Add($"ap{cost}");
        }

        public void ApplyDamage(string targetId, string partId)
        {
            Log.Add($"dmg:{targetId}:{partId}");
            if (CriticalArmed) CriticalHits++;
            CriticalArmed = false;
            if (KillOnHit)
                Dead.Add(targetId);
        }
    }

    [Fact]
    public void RequestedCriticalHitsNextEligibleShotAndFollowingShotsRollNormally()
    {
        var model = QueuedModel(2);
        var sink = new FakeSink();
        var run = new VatsPlaybackRun(model, sink, () => 0.99, 1.0);
        model.CriticalRequested += () => sink.CriticalArmed = true;
        model.Handle(VatsCommand.Accept);
        model.Handle(VatsCommand.Critical);

        run.Tick(0);
        run.Tick(1);

        Assert.Equal(new[] { VatsShotResult.Hit, VatsShotResult.Miss }, model.Shots.Select(s => s.Result));
        Assert.Equal(1, sink.CriticalHits);
        Assert.Equal(2, sink.Consumed);
        Assert.Equal(40, sink.Spent);
    }

    [Fact]
    public void SkippedShotKeepsCriticalArmedForNextEligibleShot()
    {
        var sink = new FakeSink { CriticalArmed = true };
        var shots = VatsExecution.Run([new("missing", "0", 20), new("r1", "0", 20)], ExecSnapshot(), sink, () => 0.99);

        Assert.Equal(new[] { VatsShotResult.Skipped, VatsShotResult.Hit }, shots.Select(s => s.Result));
        Assert.Equal(1, sink.CriticalHits);
        Assert.Equal(1, sink.Consumed);
        Assert.Equal(20, sink.Spent);
    }

    static Func<double> Rolls(params double[] values)
    {
        var next = 0;
        return () => values[next++];
    }

    static VatsSnapshot ExecSnapshot() => new VatsHost(SceneWith(Raider()), new FakeBodyParts(), Esm).Snapshot();

    [Fact]
    public void ExecutionRollsEachShotAgainstItsPartChanceAndSpendsApOnMissesToo()
    {
        var sink = new FakeSink();
        var queue = new VatsQueued[] { new("r1", "0", 20), new("r1", "1", 20), new("r1", "0", 20) };

        var shots = VatsExecution.Run(queue, ExecSnapshot(), sink, Rolls(0.7399, 0.3701, 0.9));

        Assert.Equal(new[] { VatsShotResult.Hit, VatsShotResult.Miss, VatsShotResult.Miss }, shots.Select(s => s.Result));
        Assert.Equal(new[] { 74, 37, 74 }, shots.Select(s => s.Chance));
        Assert.Equal(60, sink.Spent);
        Assert.Equal(new[] { "ap20", "dmg:r1:0", "ap20", "ap20" }, sink.Log);
    }

    [Fact]
    public void ExecutionNeverHitsAtZeroPercentAndAlwaysHitsAtOneHundred()
    {
        var snapshot = new VatsSnapshot(
            [new VatsTarget("t", "T", 1, 50, true, [], [new VatsPart("a", "A", 0, 50, false, 5), new VatsPart("b", "B", 100, 50, false, 5)])],
            50, 50, 0, false, true, MaxChance: 100);
        var sink = new FakeSink();

        var shots = VatsExecution.Run([new("t", "a", 5), new("t", "b", 5)], snapshot, sink, Rolls(0.0, 0.999999));

        Assert.Equal(new[] { VatsShotResult.Miss, VatsShotResult.Hit }, shots.Select(s => s.Result));
    }

    [Fact]
    public void ExecutionSkipsShotsAtADeadTargetOrAMissingPartWithoutAPOrARoll()
    {
        var sink = new FakeSink { KillOnHit = true };
        var rolls = 0;
        double Roll() { rolls++; return 0; }
        var queue = new VatsQueued[] { new("r1", "0", 20), new("r1", "1", 20), new("r1", "9", 20) };

        var shots = VatsExecution.Run(queue, ExecSnapshot(), sink, Roll);

        Assert.Equal(new[] { VatsShotResult.Hit, VatsShotResult.Skipped, VatsShotResult.Skipped }, shots.Select(s => s.Result));
        Assert.Equal(20, sink.Spent);
        Assert.Equal(1, rolls);
    }

    [Fact]
    public void ExecutionConsumesOneRoundPerShotHitOrMiss()
    {
        var sink = new FakeSink { Rounds = 5 };
        var queue = new VatsQueued[] { new("r1", "0", 20), new("r1", "1", 20), new("r1", "0", 20) };

        VatsExecution.Run(queue, ExecSnapshot(), sink, Rolls(0.0, 0.99, 0.0));

        Assert.Equal(3, sink.Consumed);
        Assert.Equal(2, sink.Rounds);
    }

    [Fact]
    public void ExecutionSkipsShotsOnceTheClipIsEmptyWithoutAPRollOrDamage()
    {
        var sink = new FakeSink { Rounds = 1 };
        var rolls = 0;
        double Roll() { rolls++; return 0; }
        var queue = new VatsQueued[] { new("r1", "0", 20), new("r1", "0", 20), new("r1", "1", 20) };

        var shots = VatsExecution.Run(queue, ExecSnapshot(), sink, Roll);

        Assert.Equal(new[] { VatsShotResult.Hit, VatsShotResult.Skipped, VatsShotResult.Skipped }, shots.Select(s => s.Result));
        Assert.Equal(20, sink.Spent);
        Assert.Equal(1, rolls);
        Assert.Equal(new[] { "ap20", "dmg:r1:0" }, sink.Log);
    }

    sealed class ThrowingSink : IVatsShotSink
    {
        public bool CriticalArmed => false;

        public bool CanTarget(string targetId) => true;

        public bool TryConsumeRound() => true;

        public void SpendActionPoints(int cost) { }

        public void ApplyDamage(string targetId, string partId) => throw new InvalidOperationException("damage failed");
    }

    static VatsMenuModel QueuedModel(int shots)
    {
        var model = new VatsMenuModel(new VatsHost(SceneWith(Raider()), new FakeBodyParts(), Esm));
        model.Begin();
        model.Arm();
        for (var i = 0; i < shots; i++)
            model.Handle(VatsCommand.Queue);
        return model;
    }

    [Fact]
    public void PlaybackStaysOpenUntilTheAttackHasBeenPerformed()
    {
        var model = QueuedModel(1);
        var run = new VatsPlaybackRun(model, new FakeSink { ActionSeconds = 2 }, () => 0.99);
        model.Handle(VatsCommand.Accept);

        run.Tick(0);
        run.Tick(1);
        Assert.Equal(VatsPhase.Playback, model.Phase);
        run.Tick(1);

        Assert.Equal(VatsOutcome.Executed, model.Outcome);
    }

    static void RunOut(VatsPlaybackRun run, VatsMenuModel model, double step = 1.0)
    {
        for (var i = 0; i < 50 && model.Phase != VatsPhase.Closed; i++)
            run.Tick(step);
    }

    [Fact]
    public void PlaybackResolvesTheQueueFinishesExecutedAndSeededRollsRepeat()
    {
        (List<string> Log, int Spent, int Reported) Play(int seed)
        {
            var model = QueuedModel(3);
            var rng = new Random(seed);
            var sink = new FakeSink();
            var run = new VatsPlaybackRun(model, sink, rng.NextDouble, 0.5);
            model.Handle(VatsCommand.Accept);
            Assert.Equal(VatsPhase.Playback, model.Phase);
            RunOut(run, model);
            Assert.Equal(VatsOutcome.Executed, model.Outcome);
            return (sink.Log, sink.Spent, model.Shots.Count);
        }

        var first = Play(1234);
        var again = Play(1234);

        Assert.Equal(60, first.Spent);
        Assert.Equal(3, first.Reported);
        Assert.Equal(3, first.Log.Count(l => l == "ap20"));
        Assert.Equal(first.Log, again.Log);
    }

    [Fact]
    public void PlaybackResolvesOneShotPerIntervalAndClosesAfterTheLastInterval()
    {
        var model = QueuedModel(3);
        var run = new VatsPlaybackRun(model, new FakeSink(), () => 0.0, 1.0);
        model.Handle(VatsCommand.Accept);

        run.Tick(0.0);
        Assert.Single(model.Shots);
        run.Tick(0.5);
        Assert.Single(model.Shots);
        run.Tick(0.5);
        Assert.Equal(2, model.Shots.Count);
        run.Tick(1.0);
        Assert.Equal(3, model.Shots.Count);
        Assert.Equal(VatsPhase.Playback, model.Phase);
        run.Tick(1.0);
        Assert.Equal(VatsOutcome.Executed, model.Outcome);
    }

    [Fact]
    public void AbortDuringPlaybackStopsLaterShotsAndClosesAborted()
    {
        var model = QueuedModel(3);
        var sink = new FakeSink();
        var run = new VatsPlaybackRun(model, sink, () => 0.0, 1.0);
        model.Handle(VatsCommand.Accept);
        run.Tick(0.0);

        model.Handle(VatsCommand.Return);
        RunOut(run, model);

        Assert.Equal(VatsOutcome.Aborted, model.Outcome);
        Assert.Equal(1, sink.Consumed);
        Assert.Equal(20, sink.Spent);
    }

    [Fact]
    public void PlaybackStillFinishesWhenAShotThrows()
    {
        var model = QueuedModel(1);
        var run = new VatsPlaybackRun(model, new ThrowingSink(), () => 0, 1.0);
        model.Handle(VatsCommand.Accept);

        Assert.Throws<InvalidOperationException>(() => run.Tick(0.1));

        Assert.Equal(VatsPhase.Closed, model.Phase);
        Assert.Equal(VatsOutcome.Executed, model.Outcome);
    }

    [Fact]
    public void SkippedShotsAddNoWaitAndAreReported()
    {
        var model = QueuedModel(2);
        var sink = new FakeSink { Rounds = 0 };
        var run = new VatsPlaybackRun(model, sink, () => 0.0, 5.0);
        model.Handle(VatsCommand.Accept);

        run.Tick(0.0);
        run.Tick(0.0);
        run.Tick(0.0);

        Assert.Equal(2, model.Shots.Count);
        Assert.All(model.Shots, s => Assert.Equal(VatsShotResult.Skipped, s.Result));
        Assert.Equal(VatsOutcome.Executed, model.Outcome);
    }
}

public class VatsMenuTests
{
    static VatsPart Part(string id, int cost, double x, double y, int chance = 70) =>
        new(id, id, chance, 100, false, cost, new VatsPoint(x, y));

    static VatsTarget Target(string id, bool alive, params VatsPart[] parts) =>
        new(id, id, 10, 100, alive, new List<VatsResistance>(), parts);

    sealed class VatsLifecycleMenu : IMenu
    {
        private readonly VatsMenuModel _model;
        private readonly MenuStack _stack;
        private readonly VatsMenuLifecycle _lifecycle;
        private readonly List<string> _log;

        public VatsLifecycleMenu(VatsMenuModel model, MenuStack stack, List<VatsOutcome> finished, List<string> log)
        {
            _model = model;
            _stack = stack;
            _log = log;
            Id = "vats_menu";
            IsModal = true;
            CloseOnBack = false;
            _lifecycle = new VatsMenuLifecycle(model, RemoveFromStack, finished.Add);
        }

        public string Id { get; }
        public bool IsModal { get; }
        public bool CloseOnBack { get; }

        public bool HandleAction(MenuInputAction action) => true;

        public void OnOpened()
        {
            _lifecycle.Attach();
            _model.Begin();
            _log.Add("opened");
        }

        public void OnCovered() { }

        public void OnUncovered() { }

        public void OnClosed()
        {
            try { _lifecycle.StackRemoved(); }
            finally { _log.Add("closed"); }
        }

        void RemoveFromStack() => _stack.Remove(this);
    }

    static FakeVatsTargets Fake()
    {
        var fake = new FakeVatsTargets { InitialTargetId = "A" };
        fake.Targets.Add(Target("A", true,
            Part("head", 20, 960, 300),
            Part("torso", 15, 960, 500),
            Part("legs", 10, 960, 700),
            Part("arm", 10, 1200, 520)));
        fake.Targets.Add(Target("B", true, Part("torso", 15, 900, 500)));
        return fake;
    }

    sealed class Harness
    {
        public Harness(FakeVatsTargets fake, bool arm = true)
        {
            Fake = fake;
            Model = new VatsMenuModel(fake);
            Model.AudioCue += Cues.Add;
            Model.SlowTimeRequested += Slow.Add;
            Model.FocusChanged += Focused.Add;
            Model.Accepted += queue => Accepted.Add(queue);
            Model.Closed += Closed.Add;
            Model.CriticalRequested += () => Criticals++;
            Model.PlaybackAbortRequested += () => Aborts++;
            Model.Begin();
            if (arm)
                Model.Arm();
        }

        public FakeVatsTargets Fake { get; }
        public VatsMenuModel Model { get; }
        public List<string> Cues { get; } = new();
        public List<bool> Slow { get; } = new();
        public List<string> Focused { get; } = new();
        public List<IReadOnlyList<VatsQueued>> Accepted { get; } = new();
        public List<VatsOutcome> Closed { get; } = new();
        public int Criticals { get; private set; }
        public int Aborts { get; private set; }
    }

    [Fact]
    public void Begin_focuses_the_aimed_target_and_asks_for_slow_time_once()
    {
        var h = new Harness(Fake());
        h.Model.Begin();

        Assert.Equal("A", h.Model.Focus?.Id);
        Assert.Equal("head", h.Model.SelectedPart?.Id);
        Assert.Equal(new[] { true }, h.Slow);
        Assert.Equal(new[] { "A" }, h.Focused);
    }

    [Fact]
    public void Initial_target_from_the_source_wins_and_a_source_without_one_leaves_no_focus()
    {
        var fake = Fake();
        fake.InitialTargetId = "B";
        Assert.Equal("B", new Harness(fake).Model.Focus?.Id);

        fake.InitialTargetId = null;
        Assert.Null(new Harness(fake).Model.Focus);
    }

    [Fact]
    public void No_living_target_cancels_without_ever_slowing_time()
    {
        var fake = Fake();
        fake.Kill("A");
        fake.Kill("B");

        var h = new Harness(fake);

        Assert.Equal(VatsPhase.Closed, h.Model.Phase);
        Assert.Equal(new[] { VatsOutcome.Cancelled }, h.Closed);
        Assert.Empty(h.Slow);
    }

    [Fact]
    public void Commands_do_nothing_until_armed()
    {
        var h = new Harness(Fake(), arm: false);

        Assert.True(h.Model.Handle(VatsCommand.Queue));
        Assert.False(h.Model.SelectPart("torso"));
        Assert.Empty(h.Model.Queue);

        h.Model.Arm();
        h.Model.Handle(VatsCommand.Queue);

        Assert.Single(h.Model.Queue);
    }

    [Fact]
    public void Queueing_spends_action_points_and_refuses_what_does_not_fit()
    {
        var h = new Harness(Fake());

        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Queue);
        Assert.Equal(40, h.Model.QueuedCost);
        Assert.Equal(10, h.Model.ActionPointPreview);
        Assert.Equal(2, h.Model.QueuedOn("A", "head"));

        h.Model.Handle(VatsCommand.Queue);

        Assert.Equal(2, h.Model.Queue.Count);
        Assert.Equal("denied", h.Cues[^1]);
    }

    [Fact]
    public void Queue_length_is_capped_by_the_source()
    {
        var fake = Fake();
        fake.MaxQueue = 2;
        var h = new Harness(fake);
        h.Model.SelectPart("legs");

        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Queue);

        Assert.Equal(2, h.Model.Queue.Count);
    }

    [Fact]
    public void Return_removes_the_last_queued_shot_then_cancels_and_restores_time()
    {
        var h = new Harness(Fake());
        h.Model.Handle(VatsCommand.Queue);
        h.Model.SelectPart("torso");
        h.Model.Handle(VatsCommand.Queue);

        h.Model.Handle(VatsCommand.Return);
        Assert.Equal(new[] { "head" }, h.Model.Queue.Select(q => q.PartId));
        Assert.Equal(VatsPhase.Targeting, h.Model.Phase);

        h.Model.Handle(VatsCommand.Return);
        Assert.Empty(h.Model.Queue);
        Assert.Equal(VatsPhase.Targeting, h.Model.Phase);

        h.Model.Handle(VatsCommand.Return);

        Assert.Equal(new[] { VatsOutcome.Cancelled }, h.Closed);
        Assert.Equal(new[] { true, false }, h.Slow);
    }

    [Fact]
    public void Accept_with_nothing_queued_does_nothing_and_otherwise_hands_the_queue_over_in_order()
    {
        var h = new Harness(Fake());

        h.Model.Handle(VatsCommand.Accept);
        Assert.Equal(VatsPhase.Targeting, h.Model.Phase);
        Assert.Empty(h.Accepted);

        h.Model.Handle(VatsCommand.Queue);
        h.Model.SelectPart("torso");
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Accept);

        Assert.Equal(VatsPhase.Playback, h.Model.Phase);
        Assert.Equal(new[] { "head", "torso" }, h.Accepted.Single().Select(q => q.PartId));
        Assert.Equal(new[] { 20, 15 }, h.Accepted.Single().Select(q => q.Cost));
    }

    [Fact]
    public void Targeting_commands_are_ignored_during_playback()
    {
        var h = new Harness(Fake());
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Accept);

        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.CycleNext);
        h.Model.Handle(VatsCommand.PartDown);

        Assert.Single(h.Model.Queue);
        Assert.Equal("A", h.Model.Focus?.Id);
        Assert.Equal("head", h.Model.SelectedPart?.Id);
        Assert.Equal(50, h.Model.ActionPointPreview);
    }

    [Fact]
    public void Playback_return_requests_one_abort_and_critical_fires_once_only_when_ready()
    {
        var fake = Fake();
        var h = new Harness(fake);
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Accept);

        h.Model.Handle(VatsCommand.Critical);
        Assert.Equal(0, h.Criticals);

        fake.CriticalReady = true;
        h.Model.Handle(VatsCommand.Critical);
        h.Model.Handle(VatsCommand.Critical);
        Assert.Equal(1, h.Criticals);

        h.Model.Handle(VatsCommand.Return);
        h.Model.Handle(VatsCommand.Return);
        Assert.Equal(1, h.Aborts);
        Assert.Equal(VatsPhase.Playback, h.Model.Phase);
    }

    [Fact]
    public void Finish_closes_as_executed_once_and_restores_time()
    {
        var h = new Harness(Fake());
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Accept);

        h.Model.Finish();
        h.Model.Finish();
        h.Model.Abort();

        Assert.Equal(new[] { VatsOutcome.Executed }, h.Closed);
        Assert.Equal(new[] { true, false }, h.Slow);
    }

    [Fact]
    public void Cancel_after_accept_closes_as_cancelled_once_and_ignores_later_finish()
    {
        var h = new Harness(Fake());
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Accept);

        h.Model.Cancel();
        h.Model.Finish();
        h.Model.Cancel();

        Assert.Equal(new[] { VatsOutcome.Cancelled }, h.Closed);
        Assert.Equal(VatsOutcome.Cancelled, h.Model.Outcome);
        Assert.Equal(new[] { true, false }, h.Slow);
    }

    [Fact]
    public void Abort_closes_as_aborted_once()
    {
        var h = new Harness(Fake());

        h.Model.Abort();
        h.Model.Abort();

        Assert.Equal(new[] { VatsOutcome.Aborted }, h.Closed);
        Assert.False(h.Model.Handle(VatsCommand.Queue));
    }

    [Fact]
    public void Cycling_visits_living_targets_wraps_and_resets_the_selected_part()
    {
        var fake = Fake();
        fake.Targets.Insert(1, Target("C", false, Part("torso", 15, 0, 0)));
        var h = new Harness(fake);
        h.Model.SelectPart("legs");

        h.Model.Handle(VatsCommand.CycleNext);
        Assert.Equal("B", h.Model.Focus?.Id);
        Assert.Equal("torso", h.Model.SelectedPart?.Id);

        h.Model.Handle(VatsCommand.CycleNext);
        Assert.Equal("A", h.Model.Focus?.Id);
        Assert.Equal("head", h.Model.SelectedPart?.Id);

        h.Model.Handle(VatsCommand.CyclePrevious);
        Assert.Equal("B", h.Model.Focus?.Id);
        Assert.Equal(new[] { "A", "B", "A", "B" }, h.Focused);
    }

    [Fact]
    public void Cycling_with_a_single_living_target_does_nothing()
    {
        var fake = Fake();
        fake.Kill("B");
        var h = new Harness(fake);

        h.Model.Handle(VatsCommand.CycleNext);

        Assert.Equal("A", h.Model.Focus?.Id);
        Assert.Equal(new[] { "A" }, h.Focused);
    }

    [Fact]
    public void Killing_the_focused_target_moves_focus_and_drops_its_queued_shots()
    {
        var fake = Fake();
        var h = new Harness(fake);
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.CycleNext);
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.CyclePrevious);
        Assert.Equal(2, h.Model.Queue.Count);

        fake.Kill("A");
        h.Model.Refresh();

        Assert.Equal("B", h.Model.Focus?.Id);
        Assert.Equal("torso", h.Model.SelectedPart?.Id);
        Assert.Equal(new[] { "B" }, h.Model.Queue.Select(q => q.TargetId));
        Assert.Contains("unqueue", h.Cues);
    }

    [Fact]
    public void Killing_every_target_cancels()
    {
        var fake = Fake();
        var h = new Harness(fake);

        fake.Kill("A");
        fake.Kill("B");
        h.Model.Refresh();

        Assert.Equal(new[] { VatsOutcome.Cancelled }, h.Closed);
        Assert.Equal(new[] { true, false }, h.Slow);
    }

    [Fact]
    public void Losing_action_points_trims_the_queue_from_the_end()
    {
        var fake = Fake();
        var h = new Harness(fake);
        h.Model.Handle(VatsCommand.Queue);
        h.Model.Handle(VatsCommand.Queue);
        Assert.Equal(40, h.Model.QueuedCost);

        fake.ActionPoints = 25;
        h.Model.Refresh();

        Assert.Single(h.Model.Queue);
        Assert.Equal(20, h.Model.QueuedCost);
        Assert.Equal(5, h.Model.ActionPointPreview);
    }

    [Fact]
    public void Invalid_snapshot_interrupts_and_every_frame_rereads_the_source()
    {
        var fake = Fake();
        var h = new Harness(fake);
        int reads = fake.Reads;

        h.Model.Refresh();
        Assert.Equal(reads + 1, fake.Reads);

        fake.Valid = false;
        h.Model.Refresh();
        h.Model.Refresh();

        Assert.Equal(new[] { VatsOutcome.Interrupted }, h.Closed);
        Assert.Equal(new[] { true, false }, h.Slow);
    }

    [Fact]
    public void Part_selection_follows_the_direction_inside_the_cone()
    {
        var h = new Harness(Fake());

        h.Model.Handle(VatsCommand.PartDown);
        Assert.Equal("torso", h.Model.SelectedPart?.Id);

        h.Model.Handle(VatsCommand.PartDown);
        Assert.Equal("legs", h.Model.SelectedPart?.Id);

        h.Model.Handle(VatsCommand.PartUp);
        h.Model.Handle(VatsCommand.PartUp);
        Assert.Equal("head", h.Model.SelectedPart?.Id);

        h.Model.Handle(VatsCommand.PartUp);
        Assert.Equal("head", h.Model.SelectedPart?.Id);
    }

    [Fact]
    public void Part_outside_the_cone_is_not_reachable_vertically()
    {
        var h = new Harness(Fake());
        h.Model.SelectPart("arm");

        h.Model.Handle(VatsCommand.PartUp);
        h.Model.Handle(VatsCommand.PartDown);

        Assert.Equal("arm", h.Model.SelectedPart?.Id);
    }

    [Fact]
    public void Queue_part_selects_then_queues_and_rejects_unknown_parts()
    {
        var h = new Harness(Fake());

        Assert.True(h.Model.QueuePart("legs"));
        Assert.False(h.Model.QueuePart("tail"));

        Assert.Equal("legs", h.Model.SelectedPart?.Id);
        Assert.Equal(1, h.Model.QueuedOn("A", "legs"));
        Assert.Equal(0, h.Model.QueuedOn("A", "head"));
    }

    [Fact]
    public void Hint_labels_gray_accept_until_something_is_queued()
    {
        var h = new Harness(Fake());

        Assert.False(h.Model.HintLabels.Single(x => x.Label == "ACCEPT").Enabled);
        Assert.Contains(h.Model.HintLabels, x => x.Label == "CYCLE TARGETS");

        h.Model.Handle(VatsCommand.Queue);

        Assert.True(h.Model.HintLabels.Single(x => x.Label == "ACCEPT").Enabled);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(64, 64)]
    [InlineData(100, 95)]
    [InlineData(250, 95)]
    public void Displayed_chance_is_clamped_to_zero_through_max_chance(int raw, int shown)
    {
        Assert.Equal(shown, VatsMenuModel.DisplayChance(raw));
    }

    [Fact]
    public void Refused_launch_does_not_enter_or_exit_the_vats_camera()
    {
        var log = new List<string>();

        Assert.False(VatsCameraFlow.Open<string>((_, _) => false, _ => log.Add("enter"), () => log.Add("exit")));

        Assert.Empty(log);
    }

    [Fact]
    public void Launch_completion_before_return_does_not_enter_the_vats_camera()
    {
        var log = new List<string>();

        Assert.True(VatsCameraFlow.Open<string>((finish, _) => { finish(VatsOutcome.Cancelled); return true; }, _ => log.Add("enter"), () => log.Add("exit")));

        Assert.Empty(log);
    }

    [Fact]
    public void Opened_menu_enters_camera_and_leaves_once_after_its_outcome()
    {
        var log = new List<string>();
        Action<VatsOutcome>? finish = null;

        Assert.True(VatsCameraFlow.Open<string>((callback, focused) => { finish = callback; focused("selected"); return true; }, target => log.Add($"enter:{target}"), () => log.Add("exit")));
        finish!(VatsOutcome.Executed);
        finish(VatsOutcome.Cancelled);

        Assert.Equal(new[] { "enter:selected", "exit" }, log);
    }

    [Fact]
    public void Focus_changes_after_the_camera_is_entered_retarget_it_until_the_outcome()
    {
        var log = new List<string>();
        Action<VatsOutcome>? finish = null;
        Action<string>? focus = null;

        Assert.True(VatsCameraFlow.Open<string>((callback, focused) => { finish = callback; focus = focused; focused("first"); return true; }, target => log.Add($"enter:{target}"), () => log.Add("exit")));
        focus!("second");
        finish!(VatsOutcome.Executed);
        focus("third");

        Assert.Equal(new[] { "enter:first", "enter:second", "exit" }, log);
    }

    [Fact]
    public void Aimed_launch_starts_on_the_aimed_target_and_every_focus_change_retargets_the_camera()
    {
        var fake = Fake();
        var model = new VatsMenuModel(fake);
        model.Begin();
        model.Arm();
        var log = new List<string>();

        Assert.True(VatsCameraFlow.Open<string>(
            (finish, focused) =>
            {
                focused(model.Focus!.Id);
                model.FocusChanged += focused;
                model.Closed += finish;
                return true;
            },
            target => log.Add($"enter:{target}"),
            () => log.Add("exit")));

        Assert.Equal("A", model.Focus?.Id);
        model.Handle(VatsCommand.CycleNext);
        model.Cancel();

        Assert.Equal(new[] { "enter:A", "enter:B", "exit" }, log);
    }

    [Fact]
    public void Successful_launch_without_an_eligible_focus_does_not_enter_the_camera()
    {
        var log = new List<string>();

        Assert.True(VatsCameraFlow.Open<string>((_, _) => true, _ => log.Add("enter"), () => log.Add("exit")));

        Assert.Empty(log);
    }

    [Fact]
    public void Model_close_removes_the_menu_before_reporting_its_outcome()
    {
        var model = new Harness(Fake()).Model;
        var log = new List<string>();
        VatsMenuLifecycle? lifecycle = null;
        lifecycle = new VatsMenuLifecycle(model, () => { log.Add("remove"); lifecycle!.StackRemoved(); }, _ => log.Add("finished"));
        lifecycle.Attach();

        model.Cancel();

        Assert.Equal(new[] { "remove", "finished" }, log);
    }

    [Fact]
    public void Model_initiated_abort_removes_the_menu_from_the_stack()
    {
        var model = new Harness(Fake()).Model;
        var log = new List<string>();
        var lifecycle = new VatsMenuLifecycle(model, () => log.Add("remove"), _ => log.Add("finished"));
        lifecycle.Attach();

        model.Abort();

        Assert.Equal(new[] { "remove", "finished" }, log);
    }

    [Fact]
    public void External_stack_removal_aborts_and_reports_once()
    {
        var model = new Harness(Fake()).Model;
        var finished = new List<VatsOutcome>();
        var removeCalls = 0;
        var lifecycle = new VatsMenuLifecycle(model, () => removeCalls++, finished.Add);
        lifecycle.Attach();

        lifecycle.StackRemoved();
        lifecycle.StackRemoved();

        Assert.Equal(new[] { VatsOutcome.Aborted }, finished);
        Assert.Equal(VatsPhase.Closed, model.Phase);
        Assert.Equal(0, removeCalls);
    }

    [Fact]
    public void Model_close_through_menu_stack_removes_once_without_reentry()
    {
        var stack = new MenuStack();
        var log = new List<string>();
        var model = new VatsMenuModel(Fake());
        var finished = new List<VatsOutcome>();
        var menu = new VatsLifecycleMenu(model, stack, finished, log);
        stack.Push(menu);
        model.Cancel();

        Assert.Equal(0, stack.Count);
        Assert.Equal(VatsOutcome.Cancelled, finished.Single());
        Assert.Equal(new[] { "opened", "closed" }, log);
    }

    [Fact]
    public void Menu_stack_pop_aborts_the_model_without_remove_reentry()
    {
        var stack = new MenuStack();
        var log = new List<string>();
        var model = new VatsMenuModel(Fake());
        var finished = new List<VatsOutcome>();
        var menu = new VatsLifecycleMenu(model, stack, finished, log);
        stack.Push(menu);

        Assert.True(stack.Pop());

        Assert.Equal(0, stack.Count);
        Assert.Equal(VatsOutcome.Aborted, finished.Single());
        Assert.Equal(new[] { "opened", "closed" }, log);
    }

    [Fact]
    public void Failed_stack_removal_still_reports_the_outcome_and_does_not_repeat_it()
    {
        var model = new Harness(Fake()).Model;
        var finished = new List<VatsOutcome>();
        var lifecycle = new VatsMenuLifecycle(model, () => throw new InvalidOperationException("remove failed"), finished.Add);
        lifecycle.Attach();

        Assert.Throws<InvalidOperationException>(() => model.Cancel());
        model.Cancel();

        Assert.Equal(new[] { VatsOutcome.Cancelled }, finished);
    }
}

public class VatsHudFeedTests
{
    static FakeVatsTargets Fake()
    {
        var fake = new FakeVatsTargets { Critical = 0.5, CriticalReady = true, InitialTargetId = "A" };
        fake.Targets.Add(new VatsTarget("A", "A", 10, 100, true, new List<VatsResistance>(),
            new[] { new VatsPart("torso", "torso", 70, 100, false, 15, new VatsPoint(960, 500)) }));
        return fake;
    }

    [Fact]
    public void Open_model_feeds_the_preview_and_the_crit_meter()
    {
        var model = new VatsMenuModel(Fake());
        var instruments = new HudInstruments();
        model.Begin();
        VatsHudFeed.Attach(model, instruments);
        Assert.NotNull(instruments.ActionPointPreview);
        Assert.True(instruments.CriticalVisible);
    }

    [Fact]
    public void Closing_clears_the_preview_and_crit_meter_even_though_Changed_fires_after_Closed()
    {
        var model = new VatsMenuModel(Fake());
        var instruments = new HudInstruments();
        model.Begin();
        VatsHudFeed.Attach(model, instruments);
        model.Cancel();
        Assert.Equal(VatsPhase.Closed, model.Phase);
        Assert.Null(instruments.ActionPointPreview);
        Assert.False(instruments.CriticalVisible);
    }

    [Fact]
    public void Attaching_to_an_already_closed_model_leaves_the_hud_clear()
    {
        var model = new VatsMenuModel(Fake());
        var instruments = new HudInstruments();
        model.Begin();
        model.Cancel();
        VatsHudFeed.Attach(model, instruments);
        Assert.Null(instruments.ActionPointPreview);
        Assert.False(instruments.CriticalVisible);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Vats;
using Xunit;





public class VatsBodyPartIdTests
{
    private static VatsBodyPart Part(byte type, float damageMult = 1f) =>
        new("Head", "Head", "Chest", type, 50, damageMult, 100, VatsPartFlags.None);

    [Fact]
    public void APartIsFoundByThePartTypeIdTheVatsQueueCarries()
    {
        IReadOnlyList<VatsBodyPart> parts = [Part(0, 1.5f), Part(3, 2.5f)];
        var found = VatsBodyParts.PartById(parts, "3");
        Assert.NotNull(found);
        Assert.Equal((byte)3, found!.PartType);
        Assert.Equal(2.5f, found.DamageMult);
    }

    [Fact]
    public void AnUnknownOrEmptyLookupGivesNoPart()
    {
        IReadOnlyList<VatsBodyPart> parts = [Part(0), Part(3)];
        Assert.Null(VatsBodyParts.PartById(parts, "7"));
        Assert.Null(VatsBodyParts.PartById(parts, ""));
        Assert.Null(VatsBodyParts.PartById([], "0"));
    }
}


}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Vats;
using Xunit;

sealed class FakeVatsTargets : IVatsTargets
{
    public List<VatsTarget> Targets { get; } = new();
    public int ActionPoints { get; set; } = 50;
    public double Critical { get; set; }
    public bool CriticalReady { get; set; }
    public VatsMagazine? Magazine { get; set; }
    public bool Valid { get; set; } = true;
    public string? InitialTargetId { get; set; }
    public int MaxQueue { get; set; } = 16;
    public int Reads { get; private set; }

    public VatsSnapshot Snapshot()
    {
        Reads++;
        return new VatsSnapshot(Targets.ToArray(), ActionPoints, 100, Critical, CriticalReady, Valid, Magazine: Magazine);
    }

    public void Kill(string id)
    {
        int index = Targets.FindIndex(t => t.Id == id);
        Targets[index] = Targets[index] with { Alive = false };
    }
}



public class VatsTargetPickerTests
{
    static VatsTarget Target(string id) =>
        new(id, id, 10, 100, true, new List<VatsResistance>(), new[] { new VatsPart("torso", "torso", 70, 100, false, 15, new VatsPoint(900, 500)) });

    static VatsMenuModel Model(params string[] ids)
    {
        var fake = new FakeVatsTargets { InitialTargetId = ids[0] };
        foreach (var id in ids) fake.Targets.Add(Target(id));
        var model = new VatsMenuModel(fake);
        model.Begin();
        return model;
    }

    [Fact]
    public void Unaimed_launch_picks_no_target()
    {
        var picks = new[] { new VatsPick("side", true), new VatsPick("centre", true) };

        Assert.Null(VatsTargetPicker.Pick(null, picks));
    }

    [Fact]
    public void Aimed_living_candidate_wins_even_when_it_is_not_listed_first()
    {
        var picks = new[] { new VatsPick("other", true), new VatsPick("aimed", true) };

        Assert.Equal("aimed", VatsTargetPicker.Pick("aimed", picks));
    }

    [Fact]
    public void Aimed_dead_or_unoffered_target_picks_nothing()
    {
        var picks = new[] { new VatsPick("side", true), new VatsPick("dead", false) };

        Assert.Null(VatsTargetPicker.Pick("dead", picks));
        Assert.Null(VatsTargetPicker.Pick("terminal", picks));
    }

    [Fact]
    public void Empty_candidate_list_picks_nothing()
    {
        Assert.Null(VatsTargetPicker.Pick("x", new List<VatsPick>()));
    }

    [Fact]
    public void Resolve_maps_the_model_focus_and_fails_when_the_node_is_gone()
    {
        var model = Model("A", "B");

        Assert.Equal("node-A", VatsTargetPicker.Resolve(model, id => "node-" + id));
        Assert.Null(VatsTargetPicker.Resolve<string>(model, _ => null));
    }

    [Fact]
    public void Follow_forwards_each_focus_change_and_skips_unresolvable_ids()
    {
        var model = Model("A", "B");
        var log = new List<string>();
        VatsTargetPicker.Follow(model, id => id == "B" ? null : "node-" + id, log.Add);

        model.Arm();
        model.Handle(VatsCommand.CycleNext);
        model.Handle(VatsCommand.CycleNext);

        Assert.Equal(new[] { "node-A" }, log);
    }
}

public class VatsSneakSettingsTests
{
    static void Gmst(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[VatsChanceSettings.FloatPath] = value;

    static FakeRecordReader Feed()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:Fallout4.esm", VatsSneakSettings.AttackMultiplierSetting, "3");
        Gmst(reader, "000002:Fallout4.esm", VatsSneakSettings.AttackBonusMultiplierSetting, "0.5");
        Gmst(reader, "000003:Fallout4.esm", VatsSneakSettings.DamageBonusSneakingMultiplierSetting, "1.2");
        Gmst(reader, "000004:Fallout4.esm", VatsSneakSettings.GunMultiplierSetting, "2.5");
        Gmst(reader, "000005:Fallout4.esm", VatsSneakSettings.MeleeApMultiplierSetting, "0.5");
        return reader;
    }

    [Fact]
    public void TheFiveSneakAndMeleeApGmstSettingsAreRead()
    {
        var settings = VatsSneakSettings.Read(Feed());

        Assert.Equal(3.0, settings.AttackMultiplier, 4);
        Assert.Equal(0.5, settings.AttackBonusMultiplier, 4);
        Assert.Equal(1.2, settings.DamageBonusSneakingMultiplier, 4);
        Assert.Equal(2.5, settings.GunMultiplier, 4);
        Assert.Equal(0.5, settings.MeleeApMultiplier, 4);
    }

    [Fact]
    public void MissingRecordsKeepTheConservativeDefaults()
    {
        var settings = VatsSneakSettings.Read(new FakeRecordReader());

        Assert.Equal(VatsRuleFallbacks.SneakScale, settings.AttackMultiplier, 4);
        Assert.Equal(VatsRuleFallbacks.SneakScale, settings.GunMultiplier, 4);
        Assert.Equal(0.0, settings.AttackBonusMultiplier, 4);
        Assert.Equal(1.0, settings.DamageBonusSneakingMultiplier, 4);
        Assert.Equal(1.0, settings.MeleeApMultiplier, 4);
    }

    [Fact]
    public void TheSneakMultiplierFollowsTheGunFlag()
    {
        var settings = VatsSneakSettings.Read(Feed());

        Assert.Equal(2.5, settings.SneakMultiplier(gun: true), 4);
        Assert.Equal(3.0, settings.SneakMultiplier(gun: false), 4);
    }

    [Fact]
    public void TheMeleeApCostAppliesTheVatsMeleeMultiplier()
    {
        var settings = VatsSneakSettings.Read(Feed());

        Assert.Equal(10.0, settings.MeleeApCost(20.0));
        Assert.Null(settings.MeleeApCost(0.0));
        Assert.Null(settings.MeleeApCost(-1.0));
        Assert.Null(VatsSneakSettings.Read(new FakeRecordReader()).MeleeApCost(20.0));
    }

    [Fact]
    public void TheSneakBonusMultiplierIsReadAndGuarded()
    {
        Assert.Equal(0.5, VatsSneakSettings.Read(Feed()).SneakBonusMultiplier, 4);

        var negative = new FakeRecordReader();
        Gmst(negative, "000001:Fallout4.esm", VatsSneakSettings.AttackBonusMultiplierSetting, "-1");
        Assert.Equal(0.0, VatsSneakSettings.Read(negative).SneakBonusMultiplier, 4);
        Assert.Equal(0.0, VatsSneakSettings.Read(new FakeRecordReader()).SneakBonusMultiplier, 4);
    }

    [Fact]
    public void NonPositiveSettingsFallBackInsteadOfScalingByZeroOrNegative()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:Fallout4.esm", VatsSneakSettings.AttackMultiplierSetting, "0");
        Gmst(reader, "000002:Fallout4.esm", VatsSneakSettings.GunMultiplierSetting, "-2");
        Gmst(reader, "000003:Fallout4.esm", VatsSneakSettings.MeleeApMultiplierSetting, "0");
        var settings = VatsSneakSettings.Read(reader);

        Assert.Equal(VatsRuleFallbacks.SneakScale, settings.SneakMultiplier(gun: true), 4);
        Assert.Equal(VatsRuleFallbacks.SneakScale, settings.SneakMultiplier(gun: false), 4);
        Assert.Null(settings.MeleeApCost(20.0));
    }

    [Fact]
    public void ASneakGunShotUsesTheGunMultiplier()
    {
        var settings = VatsSneakSettings.Read(Feed());

        Assert.Equal(25.0, settings.Damage(10.0, null, gun: true).PartDamage, 4);
        Assert.Equal(30.0, settings.Damage(10.0, null, gun: false).PartDamage, 4);
    }
}
}
