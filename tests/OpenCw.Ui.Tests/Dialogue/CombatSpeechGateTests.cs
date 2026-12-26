using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services.Dialogue;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class CombatSpeechGateTests
{
    private static readonly Dictionary<string, double?> Settings = new()
    {
        ["fCombatDialogueAttackMinElapsedTime"] = 4,
        ["fCombatDialogueAttackMaxElapsedTime"] = 8,
        ["fCombatDialogueStandardMinElapsedTime"] = 2,
        ["fCombatDialogueStandardMaxElapsedTime"] = 2,
        ["fCombatDialogueAttackDistanceMult"] = 0.5,
        ["fCombatDialogueTauntMinRetryTime"] = 3,
        ["fCombatDialogueTauntMaxRetryTime"] = 5,
    };

    private static CombatSpeechGate Gate() => new(name => Settings.GetValueOrDefault(name));

    [Fact]
    public void A_cooldown_is_rolled_between_its_settings_and_held_per_owner_and_subtype()
    {
        var gate = Gate();
        Assert.True(gate.TryTake("a", SpeechSubtypes.Attack, now: 10, roll: 0.5));
        Assert.False(gate.TryTake("a", SpeechSubtypes.Attack, now: 15.9, roll: 0));
        Assert.True(gate.TryTake("b", SpeechSubtypes.Attack, now: 11, roll: 0));
        Assert.True(gate.TryTake("a", SpeechSubtypes.Hit, now: 11, roll: 0));
        Assert.True(gate.TryTake("a", SpeechSubtypes.Attack, now: 16, roll: 0));
    }

    [Fact]
    public void The_taunt_retry_delay_is_rolled_between_its_real_min_and_max_settings()
    {
        Assert.Equal(4.0, Gate().Seconds(CombatSpeechGate.TauntRetryMin, CombatSpeechGate.TauntRetryMax, roll: 0.5));
        var onlyMin = new Dictionary<string, double?> { [CombatSpeechGate.TauntRetryMin] = 3 };
        Assert.Null(new CombatSpeechGate(name => onlyMin.GetValueOrDefault(name))
            .Seconds(CombatSpeechGate.TauntRetryMin, CombatSpeechGate.TauntRetryMax, roll: 0.5));
    }

    [Fact]
    public void A_line_without_readable_cooldown_settings_or_rule_is_refused()
    {
        var gate = new CombatSpeechGate(_ => null);
        Assert.False(gate.TryTake("a", SpeechSubtypes.Attack, 0, 0));
        Assert.False(Gate().TryTake("a", "IDLE", 0, 0));
    }

    [Fact]
    public void A_death_line_has_no_cooldown_and_needs_no_cooldown_setting()
    {
        var gate = new CombatSpeechGate(_ => null);
        Assert.True(gate.TryTake("a", SpeechSubtypes.Death, now: 0, roll: 0));
        Assert.True(gate.TryTake("a", SpeechSubtypes.Death, now: 0, roll: 0));
    }

    [Fact]
    public void Only_the_request_that_took_a_cooldown_can_cancel_it()
    {
        var gate = Gate();
        Assert.True(gate.TryTake("a", SpeechSubtypes.Attack, now: 10, roll: 0, out var held));
        gate.Cancel("a", SpeechSubtypes.Attack, held + 1);
        Assert.False(gate.Ready("a", SpeechSubtypes.Attack, now: 11));
        gate.Cancel("a", SpeechSubtypes.Attack, held);
        Assert.True(gate.Ready("a", SpeechSubtypes.Attack, now: 11));
    }

    [Fact]
    public void A_request_from_before_a_reload_cannot_cancel_a_cooldown_of_the_new_gate()
    {
        Assert.True(Gate().TryTake("a", SpeechSubtypes.Attack, now: 10, roll: 0, out var stale));
        var reloaded = Gate();
        Assert.True(reloaded.TryTake("a", SpeechSubtypes.Attack, now: 10, roll: 0, out _));
        reloaded.Cancel("a", SpeechSubtypes.Attack, stale);
        Assert.False(reloaded.Ready("a", SpeechSubtypes.Attack, now: 11));
    }

    [Fact]
    public void An_older_request_cannot_cancel_a_newer_cooldown_taken_at_the_same_time()
    {
        var zeroMinimum = new Dictionary<string, double?>
        {
            ["fCombatDialogueAttackMinElapsedTime"] = 0,
            ["fCombatDialogueAttackMaxElapsedTime"] = 8,
        };
        var gate = new CombatSpeechGate(name => zeroMinimum.GetValueOrDefault(name));
        Assert.True(gate.TryTake("a", SpeechSubtypes.Attack, now: 10, roll: 0, out var older));
        Assert.True(gate.TryTake("a", SpeechSubtypes.Attack, now: 10, roll: 0.5, out var newer));
        gate.Cancel("a", SpeechSubtypes.Attack, older);
        Assert.False(gate.Ready("a", SpeechSubtypes.Attack, now: 11));
        gate.Cancel("a", SpeechSubtypes.Attack, newer);
        Assert.True(gate.Ready("a", SpeechSubtypes.Attack, now: 11));
    }

    [Fact]
    public void A_newer_request_supersedes_a_pending_one_only_by_playing()
    {
        var turns = new SpeechTurns();
        turns.Ask("a", 1);
        turns.Ask("a", 2);
        turns.Drop("a", 2);
        Assert.True(turns.Current("a", 1));
        Assert.True(turns.Talking("a", now: 0));
        turns.Ask("a", 3);
        turns.Play("a", 3, until: 5);
        Assert.False(turns.Current("a", 1));
        Assert.True(turns.Talking("a", now: 4));
        Assert.False(turns.Talking("a", now: 5));
    }

    [Fact]
    public void A_new_target_in_the_same_combat_state_is_announced_apart_from_state_changes()
    {
        var brain = new NpcCombatBrain(CombatTunables.Default);
        var states = new List<(string? Target, int State)>();
        var targets = new List<(string? Target, int State)>();
        brain.CombatStateChanged += (target, state) => states.Add((target, state));
        brain.TargetChanged += (target, state) => targets.Add((target, state));
        brain.Engage("a");
        brain.Engage("a");
        brain.Engage("b");
        Assert.Equal(("a", 1), Assert.Single(states));
        Assert.Equal(("b", 1), Assert.Single(targets));
    }

    [Fact]
    public void Hearing_range_is_the_output_model_range_times_the_subtype_multiplier()
    {
        var gate = Gate();
        Assert.True(gate.Audible(SpeechSubtypes.Attack, distance: 500, maxAttenuation: 1000));
        Assert.False(gate.Audible(SpeechSubtypes.Attack, distance: 501, maxAttenuation: 1000));
        Assert.True(gate.Audible(SpeechSubtypes.Attack, distance: 5000, maxAttenuation: null));
    }

    [Fact]
    public void Only_an_interrupting_line_starts_over_a_talking_speaker()
    {
        Assert.True(CombatSpeechGate.MayStart(SpeechSubtypes.Hit, talking: true));
        Assert.False(CombatSpeechGate.MayStart(SpeechSubtypes.Attack, talking: true));
        Assert.True(CombatSpeechGate.MayStart(SpeechSubtypes.Attack, talking: false));
    }

    [Theory]
    [InlineData(SpeechSubtypes.Flee, "fCombatDialogueFlee", "fCombatDialogueFleeDistanceMult", false)]
    [InlineData(SpeechSubtypes.Bleedout, "fCombatDialogueBleedOut", "fCombatDialogueBleedoutDistanceMult", true)]
    [InlineData(SpeechSubtypes.Taunt, "fCombatDialogueTaunt", "fCombatDialogueTauntDistanceMult", false)]
    [InlineData(SpeechSubtypes.Grenade, "fCombatDialogueStandard", "fCombatDialogueStandardDistanceMult", false)]
    [InlineData(SpeechSubtypes.AllyKilled, "fCombatDialogueAllyKilled", "fCombatDialogueAllyKilledDistanceMult", false)]
    [InlineData(SpeechSubtypes.Pickpocket, "fCombatDialogueStandard", "fCombatDialogueStandardDistanceMult", true)]
    [InlineData(SpeechSubtypes.Theft, "fCombatDialogueStandard", "fCombatDialogueStandardDistanceMult", true)]
    [InlineData(SpeechSubtypes.Trespass, "fCombatDialogueStandard", "fCombatDialogueStandardDistanceMult", true)]
    public void A_gated_subtype_reads_its_own_settings(string code, string elapsed, string distanceMult, bool interrupts) =>
        Assert.Equal(new CombatSpeechRule(elapsed, distanceMult, interrupts), CombatSpeechGate.RuleOf(code));

    [Theory]
    [InlineData(0, 1, false, true, false, "NOTC")]
    [InlineData(0, 1, true, true, false, "NOTL")]
    [InlineData(0, 1, false, false, false, "NOTA")]
    [InlineData(1, 2, false, true, true, "COLO")]
    [InlineData(1, 2, false, true, false, null)]
    [InlineData(2, 1, false, true, true, "LOTC")]
    [InlineData(2, 1, false, true, false, "ALTC")]
    [InlineData(2, 0, false, false, true, "LOTN")]
    [InlineData(2, 0, false, false, false, "ALTN")]
    [InlineData(1, 1, false, true, true, null)]
    public void A_group_change_picks_its_detection_line(int before, int after, bool lost, bool noticed, bool detected, string? line) =>
        Assert.Equal(line, DetectionLines.For(before, after, lost, noticed, detected, attacked: false));

    [Fact]
    public void A_group_fights_while_any_member_does_and_searches_only_when_none_does()
    {
        Assert.Equal(1, DetectionLines.GroupState([2, 1, 0]));
        Assert.Equal(2, DetectionLines.GroupState([0, 2]));
        Assert.Equal(0, DetectionLines.GroupState([0, 0]));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("acb")]
    [InlineData("bac")]
    [InlineData("cba")]
    public void Mutual_enemies_never_share_a_speech_group_through_a_third_actor(string joining)
    {
        var members = new List<(char Name, string Key)>();
        foreach (var name in joining)
            members.Add((name, SpeechGroups.KeyFor((Name: name, Key: ""), members, m => m.Key,
                (one, other) => one.Name != 'b' && other.Name != 'b', name.ToString())));
        var keys = members.ToDictionary(m => m.Name, m => m.Key);
        Assert.NotEqual(keys['a'], keys['c']);
        Assert.Contains(keys['b'], new[] { keys['a'], keys['c'] });
    }

    [Fact]
    public void A_returning_founder_does_not_reuse_a_key_an_enemy_now_holds()
    {
        var others = new List<(char Name, string Key)> { ('b', "a"), ('c', "a") };
        Assert.Equal("a+", SpeechGroups.KeyFor((Name: 'a', Key: ""), others, m => m.Key, (_, other) => other.Name == 'c', "a"));
    }

    [Theory]
    [InlineData(new[] { 2 }, 1, true, 2)]
    [InlineData(new int[0], 1, true, 1)]
    [InlineData(new[] { 2 }, 1, false, 1)]
    public void A_member_that_just_joined_does_not_count_toward_the_groups_earlier_state(int[] others, int own, bool joined, int before) =>
        Assert.Equal(before, DetectionLines.Before(others, own, joined));

    [Theory]
    [InlineData(null, false)]
    [InlineData("form", true)]
    [InlineData("subtype", true)]
    [InlineData("other", false)]
    public void An_unaimed_request_keeps_a_situational_topic_only_when_it_names_it(string? named, bool wanted)
    {
        var topic = new FormKey("Fallout4.esm", 0x10);
        var request = named switch
        {
            "form" => new PackageTopic(0, 0, topic, null),
            "subtype" => new PackageTopic(1, 0, null, SpeechSubtypes.Trespass),
            "other" => new PackageTopic(1, 0, null, SpeechSubtypes.Theft),
            _ => null,
        };
        Assert.Equal(wanted, SpeechAim.Wants(topic, SpeechSubtypes.Trespass, request));
    }

    [Fact]
    public void A_speech_bark_takes_the_aimed_subtype_only_while_aimed()
    {
        using (SpeechAim.At(SpeechSubtypes.Attack))
            Assert.Equal("ATCK", BarkKindRules.CodeFor(BarkKind.Speech));
        Assert.Equal(string.Empty, BarkKindRules.CodeFor(BarkKind.Speech));
        Assert.True(BarkKindRules.IsShout(BarkKind.Speech));
    }
}
