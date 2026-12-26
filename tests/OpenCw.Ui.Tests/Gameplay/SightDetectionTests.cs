using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class SightDetectionTests
{
    private static readonly (string Name, double Value)[] Recorded =
    [
        ("fSneakMaxDistance", 4096), ("fSneakExteriorDistanceMult", 1.25), ("fSneakFlyingDistanceMult", 3),
        ("fSneakLargeActorDistanceMult", 1), ("fSneakPerceptionSkillMin", 10), ("fSneakPerceptionSkillMax", 90),
        ("fSneakAlertMod", 0), ("fSneakAmbushTargetMod", 0.5), ("fSneakAgilitySkillMax", 50), ("fSneakSkillMult", 0.5),
        ("fSneakLightExteriorMult", 0.5), ("fSneakLightMult", 0.33), ("fDetectionSneakLightMod", 15),
        ("fSneakVisualMinValue", 25),
    ];

    private static readonly (string Name, double Value)[] TestOnly =
    [
        ("fSneakTargetObservedDistanceMult", 1.5), ("fDetectionCombatNonTargetDistanceMult", 0.5),
        ("fDetectionLOSDistanceAngle", 30), ("fDetectionLOSDistanceMultExterior", 0.5),
        ("fDetectionLOSDistanceMultInterior", 0.25), ("fDetectionViewCone", 100),
        ("fDetectionVisualDistanceAngleUpMin", 30), ("fDetectionVisualDistanceAngleUpMax", 60),
        ("fDetectionVisualDistanceUpMult", 0.5), ("fDetectionVisualDistanceAngleDownMin", 20),
        ("fDetectionVisualDistanceAngleDownMax", 40), ("fDetectionVisualDistanceDownMult", 0.25),
        ("fDetectionNightEyeBonus", 2), ("fSneakDistanceAttenuationExponent", 2), ("fSneakVisualBaseValue", 0),
        ("fSneakCombatMod", 0.25), ("fSneakAgilitySkillMin", 5), ("fSneakLightMoveMult", 0.1),
        ("fSneakLightRunMult", 0.2), ("fSneakStealthBoyMult", 0), ("fSneakVisualMinAngle", 45),
        ("fSneakVisualMinDistanceMin", 100), ("fSneakVisualMinDistanceMax", 500),
    ];

    private static FakeRecordReader Reader(string? without = null)
    {
        var reader = new FakeRecordReader();
        int next = 1;
        foreach (var (name, value) in Recorded)
        {
            if (name == without) continue;
            reader.Add($"{next++:X6}:Fallout4.esm", "GMST", name).Scalars[GmstSettings.FloatPath] =
                value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (without != SightRuleRecords.LightLevelMaxSetting)
            reader.Add($"{next:X6}:Fallout4.esm", "GMST", SightRuleRecords.LightLevelMaxSetting).Scalars[GmstSettings.IntegerPath] = "150";
        foreach (var (name, value) in TestOnly)
            if (name != without) reader.EngineDefaults[name] = value;
        return reader;
    }

    private static SightRules Rules()
    {
        var rules = SightRuleRecords.Read(Reader(), out var missing);
        Assert.Empty(missing);
        return Assert.IsType<SightRules>(rules);
    }

    [Theory]
    [InlineData("fSneakMaxDistance")]
    [InlineData("iLightLevelMax")]
    [InlineData("fDetectionViewCone")]
    public void A_missing_setting_leaves_the_rules_unread_and_names_it(string setting)
    {
        Assert.Null(SightRuleRecords.Read(Reader(setting), out var missing));
        Assert.Equal(new List<string> { setting }, missing);
    }

    [Fact]
    public void Range_scales_for_exterior_flying_and_observed_targets()
    {
        var rules = Rules();

        Assert.Equal(4096f, SightFormula.Range(rules, new SightQuery()));
        Assert.Equal(4096f, SightFormula.Range(rules, new SightQuery { TargetIsPlayer = true }));
        Assert.Equal(5120f, SightFormula.Range(rules, new SightQuery { Exterior = true }));
        Assert.Equal(15360f, SightFormula.Range(rules, new SightQuery { Exterior = true, Flying = true }));
        Assert.Equal(6144f, SightFormula.Range(rules, new SightQuery { CombatTarget = true, Observed = true }));
        Assert.Equal(4096f, SightFormula.Range(rules, new SightQuery { SizeMult = 0.5f }));
        Assert.Equal(8192f, SightFormula.Range(rules, new SightQuery { SizeMult = 2f }));
        Assert.Equal(2048f, SightFormula.Range(rules, new SightQuery { InCombat = true }));
        Assert.Equal(4096f, SightFormula.Range(rules, new SightQuery { InCombat = true, TargetIsPlayer = true }));
    }

    [Fact]
    public void Sneak_perk_scales_shrink_light_and_movement()
    {
        var rules = Rules();
        var still = new SightQuery { Distance = 1000f, Light = 0.5f };
        var moving = still with { Moving = true };

        Assert.Equal(SightFormula.LightLevel(rules, still) * 0.5f, SightFormula.LightLevel(rules, still with { LightScale = 0.5f }), 3);
        Assert.NotEqual(SightFormula.Level(rules, still, true), SightFormula.Level(rules, moving, true));
        Assert.Equal(SightFormula.Level(rules, still, true), SightFormula.Level(rules, moving with { MovementScale = 0f }, true), 3);
    }

    [Fact]
    public void Nothing_is_evaluated_at_the_range_itself()
    {
        var rules = Rules();
        int rays = 0;
        bool Ray()
        {
            rays++;
            return true;
        }

        Assert.Equal(default(SightReading), SightFormula.Evaluate(rules, new SightQuery { Distance = 4096f }, Ray));
        Assert.Equal(0, rays);
        Assert.True(SightFormula.Evaluate(rules, new SightQuery { Distance = 4095f }, Ray).Sees);
        Assert.Equal(1, rays);
    }

    [Theory]
    [InlineData(49.9f, true)]
    [InlineData(50f, false)]
    [InlineData(180f, false)]
    public void The_view_cone_is_half_the_setting_each_side_and_strict(float angle, bool sees)
        => Assert.Equal(sees, SightFormula.Evaluate(Rules(), new SightQuery { Distance = 1000f, Angle = angle }, () => true).Sees);

    [Fact]
    public void Line_of_sight_range_shrinks_past_the_distance_angle_except_for_the_combat_target()
    {
        var rules = Rules();
        var query = new SightQuery { Distance = 4000f, Angle = 40f };

        Assert.False(SightFormula.Evaluate(rules, query, () => true).Sees);
        Assert.True(SightFormula.Evaluate(rules, query with { Angle = 30f }, () => true).Sees);
        Assert.True(SightFormula.Evaluate(rules, query with { CombatTarget = true }, () => true).Sees);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(50f, 0.25f)]
    [InlineData(100f, 0f)]
    [InlineData(150f, 0f)]
    public void Falloff_raises_the_remaining_share_of_range_to_the_exponent(float distance, float expected)
        => Assert.Equal(expected, SightFormula.Falloff(100f, distance, 2f), 4);

    [Theory]
    [InlineData(0f, 15f, 15f)]
    [InlineData(100f, 48f, 65f)]
    [InlineData(150f, 64.5f, 90f)]
    public void Light_term_uses_one_cell_multiplier_and_always_adds_the_offset(float level, float interior, float exterior)
    {
        var rules = Rules();

        Assert.Equal(interior, SightFormula.LightTerm(rules, level, false), 3);
        Assert.Equal(exterior, SightFormula.LightTerm(rules, level, true), 3);
    }

    [Fact]
    public void Sneaking_only_counts_in_the_dark()
    {
        var rules = Rules();
        var lit = new SightQuery { Distance = 1000f, Light = 1f, Agility = 5f };
        var dark = lit with { Light = 0f };

        Assert.Equal(SightFormula.Level(rules, lit, true), SightFormula.Level(rules, lit with { Sneaking = true }, true), 3);
        Assert.Equal(13.75f, SightFormula.Level(rules, dark, true) - SightFormula.Level(rules, dark with { Sneaking = true }, true), 3);
    }

    [Theory]
    [InlineData(true, false, 0.1f)]
    [InlineData(false, true, 0.2f)]
    [InlineData(true, true, 0.3f)]
    public void Moving_and_running_raise_the_lit_part_of_the_sight_level(bool moving, bool running, float bonus)
    {
        var rules = Rules();
        var still = new SightQuery { Distance = 1000f, Light = 1f };
        float lit = SightFormula.Falloff(4096f, 1000f, 2f) * SightFormula.LightTerm(rules, 150f, false);
        float gain = SightFormula.Level(rules, still with { Moving = moving, Running = running }, true)
            - SightFormula.Level(rules, still, true);

        Assert.Equal(bonus * lit, gain, 3);
    }

    [Fact]
    public void Close_range_floor_fades_between_its_two_distances()
    {
        var rules = Rules();
        var near = new SightQuery { Distance = 50f, Sneaking = true, Agility = 10f };
        float Unfloored(SightQuery query) => SightFormula.Level(rules, query with { Angle = 45f }, true);

        Assert.True(Unfloored(near) < 25f);
        Assert.Equal(25f, SightFormula.Level(rules, near, true), 3);

        var middle = near with { Distance = 300f };
        float below = Unfloored(middle);
        Assert.Equal(below + (25f - below) * 0.5f, SightFormula.Level(rules, middle, true), 3);

        var far = near with { Distance = 600f };
        Assert.Equal(Unfloored(far), SightFormula.Level(rules, far, true), 3);

        var hidden = near with { Invisibility = 100f };
        Assert.Equal(Unfloored(hidden), SightFormula.Level(rules, hidden, true), 3);
    }

    [Fact]
    public void An_unseen_observer_stays_at_the_base_value()
    {
        var rules = Rules();
        var query = new SightQuery { Distance = 50f, Light = 1f };

        Assert.Equal(0f, SightFormula.Level(rules, query, false));
    }

    [Fact]
    public void Vertical_angle_shortens_sight_of_a_player_only_while_not_alert()
    {
        var rules = Rules();
        var above = new SightQuery { Elevation = 70f, TargetIsPlayer = true };

        Assert.Equal(2048f, SightFormula.VisualRange(rules, above), 2);
        Assert.Equal(4096f, SightFormula.VisualRange(rules, above with { Alert = true }), 2);
        Assert.Equal(4096f, SightFormula.VisualRange(rules, above with { TargetIsPlayer = false }), 2);
        Assert.Equal(2560f, SightFormula.VisualRange(rules, above with { Elevation = -30f }), 2);
    }

    [Theory]
    [InlineData(true, 0f, false)]
    [InlineData(true, 0.01f, true)]
    [InlineData(false, 30f, false)]
    public void Detection_needs_sight_and_a_level_above_zero(bool sees, float level, bool detected)
    {
        var reading = new SightReading(sees, level);

        Assert.Equal(detected, reading.Detected);
        Assert.Equal(detected, SightFormula.Strength(Rules(), reading) > 0f);
    }

    [Fact]
    public void Angles_are_measured_from_the_heading_and_never_look_up_past_a_tall_target()
    {
        Assert.Equal(180f, SightFormula.YawDegrees(0f, -1f, 0f, 1f), 3);
        Assert.Equal(90f, SightFormula.YawDegrees(0f, -1f, 1f, 0f), 3);
        Assert.Equal(0f, SightFormula.ElevationDegrees(-1f, 2f, 10f));
        Assert.True(SightFormula.ElevationDegrees(-5f, 1f, 5f) < 0f);
    }

    [Fact]
    public void A_value_with_no_source_stays_unknown_instead_of_becoming_zero()
    {
        Assert.Null(SightValues.Resolve(null, 0f, () => null, () => null));
        Assert.Null(SightValues.Resolve(null, 2f, () => null, () => null));
    }

    [Fact]
    public void The_record_value_is_used_as_returned_and_the_spawned_record_only_when_it_is_missing()
    {
        int spawnedReads = 0;

        Assert.Equal(6f, SightValues.Resolve(null, 0f, () => 6f, () => { spawnedReads++; return 9f; }));
        Assert.Equal(0, spawnedReads);
        Assert.Equal(9f, SightValues.Resolve(null, 0f, () => null, () => 9f));
    }

    [Fact]
    public void A_held_value_replaces_the_record_and_an_effect_bonus_adds_to_it()
    {
        Assert.Equal(3f, SightValues.Resolve(3f, 2f, () => 6f, () => null));
        Assert.Equal(8f, SightValues.Resolve(null, 2f, () => 6f, () => null));
    }
}
