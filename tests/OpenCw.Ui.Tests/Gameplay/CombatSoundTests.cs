using OpenCommonwealth.Services.Combat;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class CombatSoundRulesTests
{
    static readonly Dictionary<int, int> NoParents = new();

    static int? Pick(IReadOnlyList<(int? Material, int? Impact)> pairs, int? material, Dictionary<int, int>? parents = null) =>
        CombatSoundRules.PickImpact(pairs, material, m => (parents ?? NoParents).TryGetValue(m, out var p) ? p : null);

    [Fact]
    public void Player_prefers_2d_attack_then_3d() =>
        Assert.Equal(new[] { CombatSoundRules.Attack2D, CombatSoundRules.Attack }, CombatSoundRules.FireCues(player: true));

    [Fact]
    public void Npc_uses_3d_attack_only() =>
        Assert.Equal(new[] { CombatSoundRules.Attack }, CombatSoundRules.FireCues(player: false));

    [Fact]
    public void Dry_fire_uses_attack_fail() =>
        Assert.Equal(new[] { CombatSoundRules.AttackFail }, CombatSoundRules.DryFireCues);

    [Fact]
    public void Exact_material_match_wins() =>
        Assert.Equal(20, Pick([(1, 10), (2, 20), (3, 30)], 2));

    [Fact]
    public void Unmatched_material_walks_parent_chain() =>
        Assert.Equal(10, Pick([(1, 10), (2, 20)], 5, new() { [5] = 4, [4] = 1 }));

    [Fact]
    public void Parent_cycle_stops_without_match() =>
        Assert.Null(Pick([(1, 10)], 5, new() { [5] = 6, [6] = 5 }));

    [Fact]
    public void Parent_walk_is_capped_at_max_depth()
    {
        var parents = Enumerable.Range(100, 20).ToDictionary(i => i, i => i + 1);
        Assert.Null(Pick([(100 + CombatSoundRules.MaxMaterialDepth, 1)], 100, parents));
        Assert.Equal(1, Pick([(100 + CombatSoundRules.MaxMaterialDepth - 1, 1)], 100, parents));
    }

    [Fact]
    public void Unknown_material_falls_back_to_first_impact() =>
        Assert.Equal(20, Pick([(1, null), (2, 20), (3, 30)], null));

    [Fact]
    public void Known_material_without_match_has_no_impact() =>
        Assert.Null(Pick([(1, 10)], 9));

    [Fact]
    public void Pairs_without_impact_are_skipped() =>
        Assert.Equal(10, Pick([(2, null), (1, 10)], 2, new() { [2] = 1 }));

    [Fact]
    public void Empty_impact_set_has_no_impact() =>
        Assert.Null(Pick([], null));
}

public class CombatSoundExtrasTests
{
    [Fact]
    public void Draw_uses_equip_and_swap_prefers_fast_equip_then_equip()
    {
        Assert.Equal(new[] { CombatSoundRules.Equip }, CombatSoundRules.EquipCues(swapped: false));
        Assert.Equal(new[] { CombatSoundRules.FastEquip, CombatSoundRules.Equip }, CombatSoundRules.EquipCues(swapped: true));
        Assert.Equal(new[] { CombatSoundRules.UnEquip }, CombatSoundRules.HolsterCues);
    }

    [Fact]
    public void Explosion_prefers_sound1_then_sound2() =>
        Assert.Equal(new[] { CombatSoundRules.ExplosionSound1, CombatSoundRules.ExplosionSound2 }, CombatSoundRules.ExplosionCues);

    [Theory]
    [InlineData("w", true, true, CombatSoundRules.LoopAfterShots, "w")]
    [InlineData("w", true, true, CombatSoundRules.LoopAfterShots - 1, null)]
    [InlineData("w", false, true, 9, null)]
    [InlineData("w", true, false, 9, null)]
    [InlineData(null, true, true, 9, null)]
    public void Loop_weapon_needs_automatic_firing_and_enough_shots(string? key, bool automatic, bool firing, int shots, string? expected) =>
        Assert.Equal(expected, CombatSoundRules.LoopWeapon(key, automatic, firing, shots));

    [Fact]
    public void Latch_starts_once_and_stops_when_firing_ends()
    {
        var latch = new FireLoopLatch();
        Assert.Equal(LoopEdge.None, latch.Step(null));
        Assert.Equal(LoopEdge.Start, latch.Step("w"));
        Assert.Equal(LoopEdge.None, latch.Step("W"));
        Assert.Equal(LoopEdge.Stop, latch.Step(null));
        Assert.Equal(LoopEdge.None, latch.Step(null));
        Assert.Equal(LoopEdge.Start, latch.Step("w"));
    }

    [Fact]
    public void Latch_stops_then_restarts_on_weapon_swap()
    {
        var latch = new FireLoopLatch();
        latch.Step("a");
        Assert.Equal(LoopEdge.Stop, latch.Step("b"));
        Assert.Equal(LoopEdge.Start, latch.Step("b"));
    }

    [Fact]
    public void Reset_lets_the_same_weapon_start_again()
    {
        var latch = new FireLoopLatch();
        latch.Step("a");
        latch.Reset();
        Assert.Equal(LoopEdge.Start, latch.Step("a"));
    }
}

public class DryFireLatchTests
{
    [Fact]
    public void Clicks_once_per_press_while_empty()
    {
        var latch = new DryFireLatch();
        Assert.True(latch.Click(triggerHeld: true, empty: true));
        Assert.False(latch.Click(triggerHeld: true, empty: true));
        Assert.False(latch.Click(triggerHeld: false, empty: false));
        Assert.True(latch.Click(triggerHeld: true, empty: true));
    }

    [Fact]
    public void Does_not_click_when_weapon_fires()
    {
        var latch = new DryFireLatch();
        Assert.False(latch.Click(triggerHeld: true, empty: false));
        Assert.True(latch.Click(triggerHeld: true, empty: true));
    }

    [Fact]
    public void Does_not_click_without_trigger() =>
        Assert.False(new DryFireLatch().Click(triggerHeld: false, empty: true));
}

}
