using System.Numerics;
using System.Text;
using Vector3 = System.Numerics.Vector3;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using Radicle.Interop;
using Xunit;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;

namespace OpenCw.Ui.Tests
{

public class NpcAggressionRulesTests
{
    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(2, true, true)]
    [InlineData(2, false, false)]
    [InlineData(3, false, true)]
    public void Very_aggressive_attacks_neutrals_and_frenzied_attacks_anyone(int aggression, bool neutral, bool attacks) =>
        Assert.Equal(attacks, NpcAggressionRules.AttacksOnSight(aggression, neutral, veryAggressive: 2, frenzied: 3));
}

public class DeathScreenModelTests
{
    static DeathScreenModel Make(DeathInfo? info = null, List<string>? cues = null, List<DeathChoice>? chosen = null)
    {
        var model = new DeathScreenModel(info ?? new DeathInfo("Shot", true, "Quick save", true), _ => null);
        if (cues is not null) model.CueRequested += cues.Add;
        if (chosen is not null) model.Chosen += chosen.Add;
        return model;
    }

    static DeathScreenModel Opened(DeathInfo? info = null, List<string>? cues = null, List<DeathChoice>? chosen = null)
    {
        var model = Make(info, cues, chosen);
        model.Tick(3.2);
        return model;
    }

    [Fact]
    public void The_actions_are_listed_in_a_fixed_order_with_labels_and_enabled_flags_from_the_info()
    {
        var model = Make(new DeathInfo("", true, "", false));

        Assert.Equal(
            new[]
            {
                new DeathAction(DeathChoice.LoadLast, "Load last save", true, false),
                new DeathAction(DeathChoice.LoadOther, "Load game", false, false),
                new DeathAction(DeathChoice.ReturnToMainMenu, "Main menu", true, false),
                new DeathAction(DeathChoice.Quit, "Quit game", true, false),
            },
            model.Actions);
    }

    [Fact]
    public void The_last_save_label_is_only_shown_when_there_is_a_last_save()
    {
        Assert.Equal("Quick save", Make(new DeathInfo("", true, "Quick save")).LastSaveLabel);
        Assert.Equal("", Make(new DeathInfo("", false, "Quick save")).LastSaveLabel);
    }

    [Fact]
    public void Cancelling_a_confirmation_returns_to_the_list_with_the_asked_action_focused_and_no_choice()
    {
        var cues = new List<string>();
        var chosen = new List<DeathChoice>();
        var model = Opened(cues: cues, chosen: chosen);

        Assert.True(model.Activate(2));
        Assert.Equal(DeathPhase.Confirming, model.Phase);
        Assert.Equal(DeathChoice.ReturnToMainMenu, model.PendingConfirm);

        model.Cancel();

        Assert.Equal(DeathPhase.Interactive, model.Phase);
        Assert.Null(model.PendingConfirm);
        Assert.Equal(2, model.FocusedIndex);
        Assert.Empty(chosen);
        Assert.Equal(new[] { DeathScreenModel.WarnCue, DeathScreenModel.OpenCue }, cues);
    }

    [Fact]
    public void Accepting_a_confirmation_commits_the_asked_action()
    {
        var chosen = new List<DeathChoice>();
        var model = Opened(chosen: chosen);
        model.Activate(3);

        Assert.True(model.ResolveConfirm(true));

        Assert.Equal(new[] { DeathChoice.Quit }, chosen);
        Assert.Equal(DeathPhase.Leaving, model.Phase);
        Assert.Equal(3, model.FocusedIndex);
    }

    [Fact]
    public void Resolving_a_confirmation_that_was_never_asked_is_refused()
    {
        var chosen = new List<DeathChoice>();
        var model = Opened(chosen: chosen);

        Assert.False(model.ResolveConfirm(true));
        Assert.False(model.ResolveConfirm(false));

        Assert.Empty(chosen);
        Assert.Equal(DeathPhase.Interactive, model.Phase);
    }

    [Fact]
    public void Confirm_and_skip_do_nothing_while_a_confirmation_is_pending()
    {
        var model = Opened();
        model.Activate(3);

        Assert.False(model.Confirm());
        Assert.False(model.Skip());
        Assert.Equal(DeathPhase.Confirming, model.Phase);
        Assert.Equal(DeathChoice.Quit, model.PendingConfirm);
    }

    [Fact]
    public void Hover_focuses_an_enabled_action_only_once_the_list_is_open()
    {
        var model = Make();

        model.Hover(1);
        Assert.Equal(-1, model.FocusedIndex);

        model.Tick(3.2);
        Assert.Equal(0, model.FocusedIndex);

        model.Hover(1);
        Assert.Equal(1, model.FocusedIndex);
        Assert.True(model.Actions[1].Focused);
        Assert.False(model.Actions[0].Focused);
    }

    [Fact]
    public void Hover_ignores_disabled_and_out_of_range_actions()
    {
        var model = Opened(new DeathInfo("", true, "", false));

        model.Hover(1);
        model.Hover(-1);
        model.Hover(4);

        Assert.Equal(0, model.FocusedIndex);
    }

    [Fact]
    public void Hovering_an_action_cancels_the_auto_reload_countdown()
    {
        var model = Opened(new DeathInfo("", true, "Quick save", true, 30));
        Assert.True(model.CountdownActive);

        model.Hover(2);

        Assert.False(model.CountdownActive);
        Assert.Equal(0.0, model.AutoReloadRemaining);
    }

    [Fact]
    public void A_blank_failure_message_reads_failed_and_replaces_the_cause_line()
    {
        var model = Opened(new DeathInfo("Shot", true, "Quick save", true));
        Assert.Equal("Shot", model.CauseLine);

        model.Failed("   ");

        Assert.Equal("Failed", model.FailureMessage);
        Assert.Equal("Failed", model.CauseLine);
        Assert.Equal(DeathPhase.Interactive, model.Phase);
    }

    [Fact]
    public void A_failure_while_leaving_puts_the_buttons_back_and_restarts_the_fade_for_the_next_try()
    {
        var model = Opened();
        model.Activate(0);
        model.Tick(0.2);
        Assert.Equal(DeathPhase.Leaving, model.Phase);
        Assert.Equal(0.5, model.CurtainAlpha, 6);

        model.Failed("No save");

        Assert.Equal(DeathPhase.Interactive, model.Phase);
        Assert.Equal(0.0, model.CurtainAlpha, 6);
        Assert.Equal("No save", model.CauseLine);
    }

    [Fact]
    public void A_failure_reported_after_the_screen_was_hidden_is_ignored()
    {
        var cues = new List<string>();
        var model = Opened(cues: cues);
        model.Hide();
        cues.Clear();

        model.Failed("Late");

        Assert.Equal(DeathPhase.Hidden, model.Phase);
        Assert.Equal("", model.FailureMessage);
        Assert.Empty(cues);
    }

    [Fact]
    public void Cancel_after_the_screen_is_hidden_or_leaving_raises_no_cue()
    {
        var cues = new List<string>();
        var model = Opened(cues: cues);
        model.Activate(0);
        cues.Clear();

        model.Cancel();
        Assert.Empty(cues);

        model.Hide();
        model.Cancel();
        Assert.Empty(cues);
    }
}

public class EssentialDownSettingsTests
{
    private static EssentialDownSettings Read(string? seconds, string? regain)
    {
        var reader = new FakeRecordReader();
        if (seconds is not null) reader.Add("000001:fo4.esm", "GMST", EssentialDownSettings.RecoverSecondsSetting).Scalars[PickpocketSettings.FloatPath] = seconds;
        if (regain is not null) reader.Add("000002:fo4.esm", "GMST", EssentialDownSettings.RegainFractionSetting).Scalars[PickpocketSettings.FloatPath] = regain;
        return EssentialDownSettings.Read(reader);
    }

    [Fact]
    public void Missing_settings_read_as_the_documented_defaults()
    {
        var s = Read(null, null);
        Assert.Equal(EssentialDownSettings.Default.RecoverSeconds, s.RecoverSeconds);
        Assert.Equal(EssentialDownSettings.Default.RegainFraction, s.RegainFraction);
    }

    [Fact]
    public void Present_settings_are_used_and_a_value_above_one_is_a_percent()
    {
        var s = Read("12", "30");
        Assert.Equal(12f, s.RecoverSeconds);
        Assert.Equal(0.3f, s.RegainFraction, 5);
        Assert.Equal(0.75f, Read("12", "0.75").RegainFraction, 5);
    }

    [Fact]
    public void Negative_seconds_and_out_of_range_fractions_fall_back()
    {
        var s = Read("-4", "-0.5");
        Assert.Equal(EssentialDownSettings.Default.RecoverSeconds, s.RecoverSeconds);
        Assert.Equal(EssentialDownSettings.Default.RegainFraction, s.RegainFraction);
        Assert.Equal(EssentialDownSettings.Default.RegainFraction, Read("5", "250").RegainFraction);
    }
}

public sealed class NpcCombatBrainTests
{
    private static readonly CombatTunables Tunables = new(new CombatAttackTunables(2f, 5f, 1.5f), new CombatTimingTunables(3f, 10f, 2f), new CombatFleeTunables(0.15f, 20f, 20f), new CombatCoverTunables(4f));

    private static NpcCombatBrain Brain(out List<(CombatPhase, CombatPhase)> changes)
    {
        var brain = new NpcCombatBrain(Tunables);
        var seen = new List<(CombatPhase, CombatPhase)>();
        brain.PhaseChanged += (previous, next) => seen.Add((previous, next));
        changes = seen;
        return brain;
    }

    private static ActorState Victim(float health = 100f)
    {
        var state = new ActorState(1, null);
        state.SetHealth(health);
        return state;
    }

    private static ActorStateTarget Target(ActorState state, string killer = "npc") => new(state, amount => state.Damage(amount, killer));

    private static CombatSense Sense(string? target = "player", bool hostile = true, bool visible = true, bool aware = false, float distance = 10f, float? health = 1f) =>
        new(target, hostile, visible, aware, distance, health);

    [Theory]
    [InlineData(0.0, 5f)]
    [InlineData(0.74, 5f)]
    [InlineData(0.76, 12.5f)]
    [InlineData(0.999, 12.5f)]
    public void ACreatureSwingUsesItsRaceAttackChancesAndNeverABash(double roll, float damage)
    {
        var tunables = Tunables with
        {
            Attack = Tunables.Attack with { Swings = [new RaceAttack(9f, 5f, Bash: true), new RaceAttack(1f, 3f, Bash: false), new RaceAttack(2.5f, 1f, Bash: false)] },
        };
        var brain = new NpcCombatBrain(tunables) { SwingRoll = () => roll };
        var victim = Target(Victim());
        var dealt = 0f;

        for (var i = 0; i < 100 && dealt == 0f; i++) brain.Step(0.1f, Sense(distance: 1f), victim, d => { dealt = d; return true; });

        Assert.Equal(damage, dealt);
    }

    [Fact]
    public void NothingHappensWhileNobodyIsAwareOrTargeted()
    {
        var brain = Brain(out var changes);
        var victim = Victim();

        var step = brain.Step(1f, Sense(target: null, hostile: false, visible: false), Target(victim));

        Assert.Equal(CombatPhase.Idle, step.Phase);
        Assert.False(step.Hit);
        Assert.Empty(changes);
    }

    [Fact]
    public void AwarenessWithoutATargetGoesAlertAndFadesBackToIdle()
    {
        var brain = Brain(out var changes);

        Assert.Equal(CombatPhase.Alert, brain.Step(0.25f, Sense(target: null, hostile: false, visible: false, aware: true), null).Phase);
        Assert.False(brain.Engaged);
        Assert.Equal(CombatPhase.Alert, brain.Step(2f, Sense(target: null, hostile: false, visible: false), null).Phase);
        Assert.Equal(CombatPhase.Idle, brain.Step(1.5f, Sense(target: null, hostile: false, visible: false), null).Phase);
        Assert.Equal(new[] { (CombatPhase.Idle, CombatPhase.Alert), (CombatPhase.Alert, CombatPhase.Idle) }, changes);
    }

    [Fact]
    public void CombatStateIsRaisedOnlyWhenTheStateScriptsSeeChanges()
    {
        var brain = Brain(out _);
        var raised = new List<(string?, int)>();
        brain.CombatStateChanged += (target, state) => raised.Add((target, state));

        brain.Step(0.1f, Sense(target: null, hostile: false, visible: false, aware: true), null);
        brain.Step(0.1f, Sense(distance: 10f), null);
        Assert.Equal(CombatPhase.Attack, brain.Step(0.1f, Sense(distance: 1f), Target(Victim())).Phase);
        Assert.Equal(CombatPhase.Search, brain.Step(3f, Sense(visible: false), null).Phase);
        brain.Reset();

        Assert.Equal(new (string?, int)[] { ("player", 1), ("player", 2), (null, 0) }, raised);
    }

    [Fact]
    public void ASuspendedFightIsReportedAsEndedOnlyIfItDoesNotResume()
    {
        var brain = Brain(out _);
        var raised = new List<(string?, int)>();
        brain.CombatStateChanged += (target, state) => raised.Add((target, state));

        brain.Engage("player");
        brain.Reset(announce: false);
        brain.Resume("player");
        brain.Step(0.1f, Sense(visible: false, aware: false), null);
        Assert.Equal(CombatPhase.Pursue, brain.Phase);
        brain.Reset(announce: false);
        Assert.Equal(new (string?, int)[] { ("player", 1) }, raised);

        brain.Step(0.1f, Sense(target: null, hostile: false, visible: false, aware: false), null);

        Assert.Equal(new (string?, int)[] { ("player", 1), (null, 0) }, raised);
    }

    [Fact]
    public void ASuspendedSearchResumesAsASearch()
    {
        var brain = Brain(out _);
        var raised = new List<int>();
        brain.CombatStateChanged += (_, state) => raised.Add(state);
        brain.Engage("player");
        brain.Step(brain.Tunables.LoseSeconds, Sense(visible: false, aware: false), null);

        brain.Reset(announce: false);
        brain.Resume("player");
        brain.Step(0.1f, Sense(visible: false, aware: false), null);

        Assert.Equal(new[] { 1, 2 }, raised);
    }

    [Fact]
    public void ASeenEnemyOutOfRangeIsPursuedAndOneInRangeIsAttacked()
    {
        var brain = Brain(out var changes);
        var victim = Victim();

        Assert.Equal(CombatPhase.Pursue, brain.Step(0.1f, Sense(distance: 10f), Target(victim)).Phase);
        Assert.Equal("player", brain.Target);
        Assert.True(brain.Engaged);
        Assert.Equal(CombatPhase.Pursue, brain.Step(0.1f, Sense(distance: 2.01f), Target(victim)).Phase);
        Assert.Equal(CombatPhase.Attack, brain.Step(0.1f, Sense(distance: 2f), Target(victim)).Phase);
        Assert.Equal(CombatPhase.Pursue, brain.Step(0.1f, Sense(distance: 3f), Target(victim)).Phase);
        Assert.Equal(new[] { (CombatPhase.Idle, CombatPhase.Pursue), (CombatPhase.Pursue, CombatPhase.Attack), (CombatPhase.Attack, CombatPhase.Pursue) }, changes);
    }

    [Fact]
    public void AnAttackDamagesTheVictimOncePerCooldown()
    {
        var brain = Brain(out _);
        var victim = Victim();
        var target = Target(victim);

        Assert.True(brain.Step(0.5f, Sense(distance: 1f), target).Hit);
        Assert.Equal(95f, victim.Health);
        Assert.False(brain.Step(0.5f, Sense(distance: 1f), target).Hit);
        Assert.False(brain.Step(0.5f, Sense(distance: 1f), target).Hit);
        Assert.Equal(95f, victim.Health);
        Assert.True(brain.Step(0.5f, Sense(distance: 1f), target).Hit);
        Assert.Equal(90f, victim.Health);
    }

    [Fact]
    public void RepeatedHitsKillTheVictimAndCreditTheAttacker()
    {
        var brain = Brain(out _);
        var victim = Victim(10f);
        var target = Target(victim, "npc-ref");

        brain.Step(0.5f, Sense(distance: 1f), target);
        brain.Step(1.5f, Sense(distance: 1f), target);

        Assert.True(victim.IsDead);
        Assert.Equal("npc-ref", victim.Killer);
        Assert.False(brain.Step(1.5f, Sense(distance: 1f), target).Hit);
        Assert.Equal(0f, victim.Health);
    }

    [Fact]
    public void ADeadVictimOrNoVictimTakesNoHit()
    {
        var brain = Brain(out _);
        var victim = Victim();
        victim.Kill("someone");

        Assert.False(brain.Step(0.5f, Sense(distance: 1f), Target(victim)).Hit);
        Assert.Equal(CombatPhase.Attack, brain.Phase);
        Assert.False(brain.Step(2f, Sense(distance: 1f), null).Hit);
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(10f)]
    public void ANonHostileTargetIsNeverPursuedOrAttacked(float distance)
    {
        var brain = Brain(out var changes);
        var victim = Victim();

        for (var i = 0; i < 8; i++)
        {
            var step = brain.Step(0.5f, Sense(hostile: false, distance: distance), Target(victim));
            Assert.Equal(CombatPhase.Idle, step.Phase);
            Assert.False(step.Hit);
        }

        Assert.Equal(100f, victim.Health);
        Assert.Empty(changes);
    }

    [Fact]
    public void AFightEndsWhenTheTargetStopsBeingHostile()
    {
        var brain = Brain(out _);
        var victim = Victim();
        brain.Step(0.5f, Sense(distance: 1f), Target(victim));
        Assert.Equal(95f, victim.Health);

        var step = brain.Step(2f, Sense(hostile: false, distance: 1f), Target(victim));

        Assert.Equal(CombatPhase.Search, step.Phase);
        Assert.False(step.Hit);
        Assert.Equal(95f, victim.Health);
    }

    [Fact]
    public void LosingSightPursuesBrieflyThenSearchesThenGoesIdleAndForgetsTheTarget()
    {
        var brain = Brain(out var changes);
        var victim = Victim();
        brain.Step(0.1f, Sense(distance: 10f), Target(victim));
        Assert.Equal(CombatPhase.Pursue, brain.Phase);

        Assert.Equal(CombatPhase.Pursue, brain.Step(1f, Sense(visible: false), null).Phase);
        Assert.Equal(CombatPhase.Search, brain.Step(1f, Sense(visible: false), null).Phase);
        Assert.Equal(CombatPhase.Search, brain.Step(5f, Sense(visible: false), null).Phase);
        Assert.Equal("player", brain.Target);
        Assert.Equal(CombatPhase.Idle, brain.Step(5f, Sense(visible: false), null).Phase);
        Assert.Null(brain.Target);
        Assert.False(brain.Engaged);
        Assert.Equal(new[] { (CombatPhase.Idle, CombatPhase.Pursue), (CombatPhase.Pursue, CombatPhase.Search), (CombatPhase.Search, CombatPhase.Idle) }, changes);
    }

    [Fact]
    public void AttackingThenLosingSightFallsBackToPursueBeforeSearching()
    {
        var brain = Brain(out _);
        var victim = Victim();
        brain.Step(0.1f, Sense(distance: 1f), Target(victim));
        Assert.Equal(CombatPhase.Attack, brain.Phase);

        Assert.Equal(CombatPhase.Pursue, brain.Step(1f, Sense(visible: false, distance: 1f), Target(victim)).Phase);
        Assert.Equal(CombatPhase.Search, brain.Step(1f, Sense(visible: false, distance: 1f), Target(victim)).Phase);
    }

    [Fact]
    public void ATargetThatDisappearsFromAnyActivePhaseStartsASearch()
    {
        foreach (var distance in new[] { 10f, 1f })
        {
            var brain = Brain(out _);
            brain.Step(0.1f, Sense(distance: distance), Target(Victim()));

            Assert.Equal(CombatPhase.Search, brain.Step(0.1f, Sense(target: null, visible: false), null).Phase);
            Assert.Equal(CombatPhase.Idle, brain.Step(10f, Sense(target: null, visible: false), null).Phase);
        }
    }

    [Fact]
    public void ATargetSeenAgainDuringTheSearchIsPursuedAgain()
    {
        var brain = Brain(out _);
        brain.Step(0.1f, Sense(distance: 10f), Target(Victim()));
        brain.Step(0.1f, Sense(target: null, visible: false), null);
        Assert.Equal(CombatPhase.Search, brain.Phase);

        Assert.Equal(CombatPhase.Pursue, brain.Step(0.1f, Sense(distance: 8f), Target(Victim())).Phase);
    }

    [Fact]
    public void AWoundedActorFleesInsteadOfAttackingThenGoesIdleOnceFarAway()
    {
        var brain = Brain(out _);
        var victim = Victim();

        var step = brain.Step(0.5f, Sense(distance: 1f, health: 0.1f), Target(victim));

        Assert.Equal(CombatPhase.Flee, step.Phase);
        Assert.False(step.Hit);
        Assert.Equal(100f, victim.Health);
        Assert.Equal(CombatPhase.Flee, brain.Step(0.5f, Sense(distance: 19.9f, health: 0.1f), Target(victim)).Phase);
        Assert.Equal(CombatPhase.Idle, brain.Step(0.5f, Sense(distance: 20f, health: 0.1f), Target(victim)).Phase);
        Assert.Null(brain.Target);
    }

    [Fact]
    public void AFleeingActorKeepsFleeingWhileTheThreatIsOutOfSightButNearAndIgnoresItOnceFar()
    {
        var brain = Brain(out var changes);
        brain.Step(0.5f, Sense(distance: 5f, health: 0.1f), Target(Victim()));

        Assert.Equal(CombatPhase.Flee, brain.Step(0.5f, Sense(visible: false, distance: 8f, health: 0.1f), null).Phase);
        Assert.Equal(CombatPhase.Flee, brain.Step(5f, Sense(visible: false, distance: 15f, health: 0.1f), null).Phase);
        Assert.Equal(CombatPhase.Idle, brain.Step(0.5f, Sense(visible: false, distance: 21f, health: 0.1f), null).Phase);
        Assert.Equal(new[] { (CombatPhase.Idle, CombatPhase.Flee), (CombatPhase.Flee, CombatPhase.Idle) }, changes);
    }

    [Fact]
    public void AWoundedActorFarFromAnEnemyDoesNotEngageAtAll()
    {
        var brain = Brain(out var changes);

        Assert.Equal(CombatPhase.Idle, brain.Step(0.5f, Sense(distance: 30f, health: 0.05f), Target(Victim())).Phase);
        Assert.Empty(changes);
    }

    [Fact]
    public void UnprovenHealthNeverFlees()
    {
        var brain = Brain(out _);

        Assert.Equal(CombatPhase.Attack, brain.Step(0.5f, Sense(distance: 1f, health: null), Target(Victim())).Phase);
    }

    [Fact]
    public void ResetReturnsToIdleAndRaisesTheChangeOnce()
    {
        var brain = Brain(out var changes);
        brain.Step(0.1f, Sense(distance: 10f), Target(Victim()));
        changes.Clear();

        brain.Reset();
        brain.Reset();

        Assert.Equal(CombatPhase.Idle, brain.Phase);
        Assert.Null(brain.Target);
        Assert.Equal(new[] { (CombatPhase.Pursue, CombatPhase.Idle) }, changes);
    }

    [Fact]
    public void ANegativeOrNonFiniteStepNeverRewindsTheCooldownOrTimers()
    {
        var brain = Brain(out _);
        var victim = Victim();
        var target = Target(victim);
        Assert.True(brain.Step(0.5f, Sense(distance: 1f), target).Hit);

        Assert.False(brain.Step(-5f, Sense(distance: 1f), target).Hit);
        Assert.False(brain.Step(float.NaN, Sense(distance: 1f), target).Hit);
        Assert.Equal(95f, victim.Health);
    }

    [Fact]
    public void OnlySearchPursueAttackAndFleeCountAsEngagedSoAnAlertThatFadesNeverReleasesAWalker()
    {
        Assert.False(NpcCombatBrain.IsEngaged(CombatPhase.Idle));
        Assert.False(NpcCombatBrain.IsEngaged(CombatPhase.Alert));
        foreach (var phase in new[] { CombatPhase.Search, CombatPhase.Pursue, CombatPhase.Attack, CombatPhase.Flee }) Assert.True(NpcCombatBrain.IsEngaged(phase));

        var alert = Brain(out var alertChanges);
        alert.Step(0.25f, Sense(target: null, hostile: false, visible: false, aware: true), null);
        alert.Step(5f, Sense(target: null, hostile: false, visible: false), null);
        Assert.Equal((CombatPhase.Alert, CombatPhase.Idle), alertChanges[^1]);
        Assert.False(NpcCombatBrain.IsEngaged(alertChanges[^1].Item1));

        var pursue = Brain(out var pursueChanges);
        pursue.Step(0.1f, Sense(distance: 10f), null);
        pursue.Reset();
        Assert.Equal((CombatPhase.Pursue, CombatPhase.Idle), pursueChanges[^1]);
        Assert.True(NpcCombatBrain.IsEngaged(pursueChanges[^1].Item1));
    }

    [Fact]
    public void AnIncapacitatedActorKeepsItsPhaseAndTargetButNeverStrikes()
    {
        var brain = Brain(out var changes);
        var victim = Victim();
        Assert.Equal(CombatPhase.Attack, brain.Step(0.5f, Sense(distance: 1f), Target(victim)).Phase);
        Assert.Equal(95f, victim.Health);

        var step = brain.Step(0.5f, new CombatSense("player", true, true, false, 1f, 1f, Incapacitated: true), Target(victim));

        Assert.False(step.Hit);
        Assert.Equal(CombatPhase.Attack, step.Phase);
        Assert.Equal("player", brain.Target);
        Assert.Equal(new[] { (CombatPhase.Idle, CombatPhase.Attack) }, changes);
        Assert.Equal(95f, victim.Health);
    }

    [Fact]
    public void AnActorThatCannotFleeFightsInsteadOfFleeing()
    {
        var brain = Brain(out _);
        var victim = Victim();

        var step = brain.Step(0.5f, new CombatSense("player", true, true, false, 1f, 0.05f, CanFlee: false), Target(victim));

        Assert.Equal(CombatPhase.Attack, step.Phase);
        Assert.True(step.Hit);
    }

    [Fact]
    public void AfterTheFleeCapAVisibleThreatIsFoughtNotFledFromAgain()
    {
        var brain = Brain(out _);
        var victim = Victim();
        brain.Step(0.5f, Sense(distance: 5f, health: 0.1f), Target(victim));
        Assert.Equal(CombatPhase.Idle, brain.Step(25f, Sense(distance: 5f, health: 0.1f), Target(victim)).Phase);

        var step = brain.Step(0.5f, Sense(distance: 1f, health: 0.1f), Target(victim));

        Assert.Equal(CombatPhase.Attack, step.Phase);
        Assert.True(step.Hit);
        Assert.Equal(CombatPhase.Flee, brain.Step(25f, Sense(distance: 5f, health: 0.1f), Target(victim)).Phase);
    }

    [Fact]
    public void AFleeGivesUpAfterTheTimeCapEvenWhileTheThreatStaysNear()
    {
        var brain = Brain(out _);
        brain.Step(0.5f, Sense(distance: 5f, health: 0.1f), Target(Victim()));

        Assert.Equal(CombatPhase.Flee, brain.Step(10f, Sense(visible: false, distance: 8f, health: 0.1f), null).Phase);
        Assert.Equal(CombatPhase.Idle, brain.Step(10f, Sense(visible: false, distance: 8f, health: 0.1f), null).Phase);
        Assert.Null(brain.Target);
    }

    [Fact]
    public void AHeldTargetThatIsNeverSeenIsLostAfterTheLoseAndSearchTimeAndOnlyOnce()
    {
        var brain = Brain(out var changes);
        int lost = 0;
        brain.TargetLost += () => lost++;

        for (int i = 0; i < 11; i++) brain.Step(1f, Sense(visible: false), null);
        Assert.Equal(0, lost);
        brain.Step(1f, Sense(visible: false), null);
        Assert.Equal(1, lost);
        Assert.Equal(CombatPhase.Idle, brain.Phase);
        Assert.Empty(changes);

        for (int i = 0; i < 11; i++) brain.Step(1f, Sense(visible: false), null);
        Assert.Equal(1, lost);
    }

    [Fact]
    public void SeeingTheHeldTargetOrLosingItRestartsTheUnseenTimer()
    {
        var brain = Brain(out _);
        int lost = 0;
        brain.TargetLost += () => lost++;

        for (int i = 0; i < 10; i++) brain.Step(1f, Sense(visible: false), null);
        brain.Step(0.1f, Sense(visible: true, distance: 10f), Target(Victim()));
        brain.Reset();
        for (int i = 0; i < 10; i++) brain.Step(1f, Sense(visible: false), null);
        Assert.Equal(0, lost);
        brain.Step(1f, Sense(target: null, visible: false), null);
        for (int i = 0; i < 10; i++) brain.Step(1f, Sense(visible: false), null);
        Assert.Equal(0, lost);
    }

    [Fact]
    public void ATargetThatIsNotHostileOrAnAwarenessAlertDoesNotRaiseTargetLostEarly()
    {
        var brain = Brain(out _);
        int lost = 0;
        brain.TargetLost += () => lost++;

        for (int i = 0; i < 30; i++) brain.Step(1f, Sense(hostile: false, visible: false), null);
        Assert.Equal(0, lost);
        for (int i = 0; i < 11; i++) brain.Step(1f, Sense(visible: false, aware: true), null);
        Assert.Equal(0, lost);
    }

    [Fact]
    public void AnEngagedChaseEndsThroughSearchAndIdleWithoutTargetLost()
    {
        var brain = Brain(out var changes);
        int lost = 0;
        brain.TargetLost += () => lost++;
        brain.Step(0.5f, Sense(distance: 10f), null);

        for (int i = 0; i < 20; i++) brain.Step(1f, Sense(visible: false), null);

        Assert.Equal(CombatPhase.Idle, brain.Phase);
        Assert.Equal((CombatPhase.Search, CombatPhase.Idle), changes[^1]);
        Assert.Equal(0, lost);
    }

    [Fact]
    public void AWoundedNpcUsesAnAidOnlyBelowTheHealthThresholdAfterTheTimer()
    {
        Assert.True(NpcCombatAidRules.ShouldHealNow(0.59f, 60f, 3f, 3f));
        Assert.False(NpcCombatAidRules.ShouldHealNow(0.6f, 60f, 3f, 3f));
        Assert.False(NpcCombatAidRules.ShouldHealNow(0.2f, 60f, 2.9f, 3f));
        Assert.False(NpcCombatAidRules.ShouldHealNow(0.2f, float.NaN, 10f, 3f));
    }

    [Fact]
    public void GroupAlertJoinsOnlyAlliesAndFriendsAtTheirAssistanceLevelAndOutOfTargetBonds()
    {
        Assert.False(NpcGroupAlertRules.Joins(0, allyOfSource: true, friendOfSource: false, allyOrFriendOfTarget: false, inSight: true));
        Assert.True(NpcGroupAlertRules.Joins(1, allyOfSource: true, friendOfSource: false, allyOrFriendOfTarget: false, inSight: true));
        Assert.False(NpcGroupAlertRules.Joins(1, allyOfSource: false, friendOfSource: true, allyOrFriendOfTarget: false, inSight: true));
        Assert.True(NpcGroupAlertRules.Joins(2, allyOfSource: false, friendOfSource: true, allyOrFriendOfTarget: false, inSight: true));
        Assert.False(NpcGroupAlertRules.Joins(2, allyOfSource: true, friendOfSource: false, allyOrFriendOfTarget: true, inSight: true));
        Assert.False(NpcGroupAlertRules.Joins(2, allyOfSource: true, friendOfSource: false, allyOrFriendOfTarget: false, inSight: false));
    }
}

public sealed class NpcCombatProfileTests
{
    private static readonly CombatTunables Baseline = new(new CombatAttackTunables(2f, 5f, 1.5f), new CombatTimingTunables(3f, 10f, 2f), new CombatFleeTunables(0.15f, 20f, 20f), new CombatCoverTunables(4f));

    private static WeaponInfo Weapon(int animationType, double baseDamage = 0, double reach = 0, double maxRange = 0, int pellets = 1, double fireSeconds = 0, double attackSeconds = 0, double ammoDamage = 0, double speed = 0) =>
        new(new WeaponCore(animationType, null, 0, baseDamage, reach, maxRange, pellets), new WeaponTiming(new WeaponAnimationTiming(fireSeconds, 0, attackSeconds), new WeaponPerformance(ammoDamage, speed, 0)), new WeaponLinks(null, null, null));

    [Fact]
    public void AMeleeWeaponSetsReachDamageAndSpeedScaledCooldown()
    {
        var weapon = Weapon(1, baseDamage: 20, reach: 1.5, attackSeconds: 0.8, speed: 2);

        var tunables = NpcCombatProfile.From(Baseline, weapon, combatDistance: 200, unitsPerMeter: 100, confidence: null);

        Assert.Equal(3f, tunables.AttackRange);
        Assert.Equal(20f, tunables.AttackDamage);
        Assert.Equal(0.4, (double)tunables.AttackCooldown, 5);
        Assert.Equal(Baseline.SearchSeconds, tunables.SearchSeconds);
    }

    [Fact]
    public void ARangedWeaponUsesMaxRangeTotalAmmoDamageAcrossPelletsAndFireTime()
    {
        var weapon = Weapon(8, baseDamage: 10, maxRange: 5000, pellets: 3, fireSeconds: 0.5, ammoDamage: 5);

        var tunables = NpcCombatProfile.From(Baseline, weapon, combatDistance: 200, unitsPerMeter: 100, confidence: null);

        Assert.Equal(50f, tunables.AttackRange);
        Assert.Equal(15f, tunables.AttackDamage);
        Assert.Equal(0.5f, tunables.AttackCooldown);
    }

    [Fact]
    public void NoWeaponAnUnsupportedKindOrZeroedFieldsKeepTheBaseline()
    {
        Assert.Equal(Baseline, NpcCombatProfile.From(Baseline, null, 200, 100, null));
        Assert.Equal(Baseline, NpcCombatProfile.From(Baseline, Weapon(1), 200, 100, null));
        Assert.Equal(Baseline.AttackRange, NpcCombatProfile.From(Baseline, Weapon(8, baseDamage: 10, maxRange: 5000, fireSeconds: 0.5), 200, 0, null).AttackRange);
    }

    [Fact]
    public void AThrownWeaponKeepsTheBaselineRangeAndUsesItsDamageAndCooldown()
    {
        var thrown = NpcCombatProfile.From(Baseline, Weapon(10, baseDamage: 50, attackSeconds: 1), 200, 100, null);

        Assert.Equal(Baseline.AttackRange, thrown.AttackRange);
        Assert.Equal(50f, thrown.AttackDamage);
        Assert.Equal(1f, thrown.AttackCooldown);
    }

    [Fact]
    public void ATinyReachNeverShrinksTheAttackRangeBelowTheWalkerStopDistance()
    {
        var melee = NpcCombatProfile.From(Baseline, Weapon(1, baseDamage: 20, reach: 0.001, attackSeconds: 0.8), combatDistance: 200, unitsPerMeter: 100, confidence: null);
        var ranged = NpcCombatProfile.From(Baseline, Weapon(8, baseDamage: 10, maxRange: 1, fireSeconds: 0.5), combatDistance: 200, unitsPerMeter: 100, confidence: null);

        Assert.Equal(NpcCombatProfile.MinAttackRange, melee.AttackRange);
        Assert.Equal(NpcCombatProfile.MinAttackRange, ranged.AttackRange);
    }

    [Fact]
    public void AMissingCombatDistanceKeepsTheBaselineMeleeRange()
    {
        var tunables = NpcCombatProfile.From(Baseline, Weapon(1, baseDamage: 20, reach: 1.5, attackSeconds: 0.8), combatDistance: 0, unitsPerMeter: 100, confidence: null);

        Assert.Equal(Baseline.AttackRange, tunables.AttackRange);
        Assert.Equal(20f, tunables.AttackDamage);
    }

    [Fact]
    public void ARobotGunComesFromTheDefaultCombinationOfItsTemplateAndOnePickOneInclude()
    {
        static string Id(uint local) => $"{local:X6}:Test.esm";
        var reader = new FakeRecordReader();
        void Includes(FakeRecord record, string prefix, bool pickOne, params uint[] mods)
        {
            record.Lists[prefix + "Mod"] = mods.Select(mod => mod.ToString()).ToArray();
            record.Lists[prefix + "DontUseAll"] = mods.Select(_ => pickOne ? "1" : "0").ToArray();
            foreach (var mod in mods) record.RawForms[mod] = Id(mod);
        }
        void Gives(uint mod, uint weapon)
        {
            reader.Add(Id(weapon), "WEAP");
            reader.Add(Id(mod), "OMOD").OmodRows = [new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, 1, weapon, 1, 0f, new FormKey("Test.esm", weapon))];
        }
        var placed = reader.Add(Id(1), "NPC_");
        placed.Scalars[NpcRecordRows.TemplateFlagsPath] = "1";
        placed.Links["TPLT"] = [Id(2)];
        var owner = reader.Add(Id(2), "NPC_");
        owner.Lists["NPC_\\ObjectTemplateIncludeCount"] = ["1", "1"];
        owner.Lists["NPC_\\ObjectTemplateDefault"] = ["0", "1"];
        owner.Lists["NPC_\\ObjectTemplateParentCombinationIndex"] = ["-1", "-1"];
        Includes(owner, "NPC_\\ObjectTemplateInclude", pickOne: true, 10, 11);
        Gives(10, 100);
        Includes(reader.Add(Id(11), "OMOD"), "OMOD\\Include", pickOne: false, 12, 13, 14);
        reader.Add(Id(12), "OMOD");
        Gives(13, 101);
        Gives(14, 102);

        Assert.Equal([Id(101)], ObjectTemplateWeapons.Read(reader, Id(1), Id(9), seed: 0));
        Assert.Equal([Id(102)], ObjectTemplateWeapons.Read(reader, Id(1), Id(9), seed: 2));
    }

    [Fact]
    public void ConfidenceScalesTheFleeThresholdAndFoolhardyNeverFlees()
    {
        Assert.Equal(0f, NpcCombatProfile.From(Baseline, null, 0, 100, NpcCombatProfile.Foolhardy).FleeBelowHealth);
        Assert.Equal(0.3, (double)NpcCombatProfile.From(Baseline, null, 0, 100, NpcCombatProfile.Cowardly).FleeBelowHealth, 5);
        Assert.Equal(1f, NpcCombatProfile.From(Baseline with { Flee = Baseline.Flee with { BelowHealth = 0.6f } }, null, 0, 100, NpcCombatProfile.Cowardly).FleeBelowHealth);
        Assert.Equal(Baseline.FleeBelowHealth, NpcCombatProfile.From(Baseline, null, 0, 100, 2).FleeBelowHealth);
        Assert.Equal(Baseline.FleeBelowHealth, NpcCombatProfile.From(Baseline, null, 0, 100, null).FleeBelowHealth);
    }

    [Fact]
    public void AFoolhardyActorWithAWoundedHealthFractionStillAttacks()
    {
        var tunables = NpcCombatProfile.From(Baseline, null, 0, 100, NpcCombatProfile.Foolhardy);
        var brain = new NpcCombatBrain(tunables);
        var state = new ActorState(1, null);
        state.SetHealth(100f);

        var step = brain.Step(0.5f, new CombatSense("player", true, true, false, 1f, 0.05f), new ActorStateTarget(state));

        Assert.Equal(CombatPhase.Attack, step.Phase);
    }

    private static float[] General(float offensive = 1, float defensive = 1, float melee = 1, float ranged = 1)
    {
        var values = new float[12];
        values[0] = offensive;
        values[1] = defensive;
        values[3] = melee;
        values[5] = ranged;
        return values;
    }

    [Fact]
    public void AStyleReadsTheGeneralScoresAndTheRangeMultiplierFromTheirStoredSlots()
    {
        var style = NpcCombatStyle.From(General(2, 3, 4, 5), new float[] { 0, 0, 0, 0, 0.5f });

        Assert.Equal(new NpcCombatStyle(2, 3, 4, 5, 0.5f), style);
    }

    [Fact]
    public void MissingShortNegativeOrNonFiniteStyleValuesReadAsNeutral()
    {
        var neutral = new NpcCombatStyle(1, 1, 1, 1, 1);

        Assert.Equal(neutral, NpcCombatStyle.From(null, null));
        Assert.Equal(neutral, NpcCombatStyle.From(new float[] { 1, 1 }, new float[] { 1, 1, 1 }));
        Assert.Equal(neutral, NpcCombatStyle.From(General(float.NaN, -1, float.PositiveInfinity, float.NegativeInfinity), new float[] { 0, 0, 0, 0, float.NaN }));
    }

    [Fact]
    public void ANeutralStyleLeavesTheTunablesUnchanged()
    {
        var neutral = new NpcCombatStyle(1, 1, 1, 1, 1);
        var ranged = Weapon(8, baseDamage: 10, maxRange: 5000, fireSeconds: 0.5);

        Assert.Equal(NpcCombatProfile.From(Baseline, null, 0, 100, null), NpcCombatProfile.From(Baseline, null, 0, 100, null, neutral));
        Assert.Equal(NpcCombatProfile.From(Baseline, ranged, 200, 100, 2), NpcCombatProfile.From(Baseline, ranged, 200, 100, 2, neutral));
    }

    [Fact]
    public void OffensiveStylesAttackMoreOftenAndDefensiveStylesDoNotAlterFleeThreshold()
    {
        var offensive = NpcCombatProfile.From(Baseline, null, 0, 100, null, new NpcCombatStyle(2, 1, 1, 1, 1));
        var defensive = NpcCombatProfile.From(Baseline, null, 0, 100, null, new NpcCombatStyle(1, 2, 1, 1, 1));

        Assert.Equal(0.75f, offensive.AttackCooldown);
        Assert.Equal(Baseline.FleeBelowHealth, offensive.FleeBelowHealth);
        Assert.Equal(Baseline.FleeBelowHealth, defensive.FleeBelowHealth);
        Assert.Equal(Baseline.AttackCooldown, defensive.AttackCooldown);
        Assert.True(new NpcCombatStyle(1, 2, 1, 1, 1).CoverPreference > new NpcCombatStyle(2, 1, 1, 1, 1).CoverPreference);
    }

    [Fact]
    public void StyleMultipliersAreClampedAndNeverMakeAFoolhardyActorFlee()
    {
        var extreme = NpcCombatProfile.From(Baseline, null, 0, 100, null, new NpcCombatStyle(0, 100, 1, 1, 1));
        var foolhardy = NpcCombatProfile.From(Baseline, null, 0, 100, NpcCombatProfile.Foolhardy, new NpcCombatStyle(1, 4, 1, 1, 1));

        Assert.Equal(Baseline.AttackCooldown / 0.25f, extreme.AttackCooldown);
        Assert.Equal(Baseline.FleeBelowHealth, extreme.FleeBelowHealth);
        Assert.Equal(0f, foolhardy.FleeBelowHealth);
    }

    [Fact]
    public void TheRangeMultiplierScalesOnlyRangedWeaponsAndKeepsTheMinimumRange()
    {
        var ranged = Weapon(8, baseDamage: 10, maxRange: 5000, fireSeconds: 0.5);
        var melee = Weapon(1, baseDamage: 20, reach: 1.5, attackSeconds: 0.8);
        var half = new NpcCombatStyle(1, 1, 1, 1, 0.5f);

        Assert.Equal(25f, NpcCombatProfile.From(Baseline, ranged, 200, 100, null, half).AttackRange);
        Assert.Equal(NpcCombatProfile.From(Baseline, melee, 200, 100, null).AttackRange, NpcCombatProfile.From(Baseline, melee, 200, 100, null, half).AttackRange);
        Assert.Equal(NpcCombatProfile.MinAttackRange, NpcCombatProfile.From(Baseline, Weapon(8, baseDamage: 10, maxRange: 50, fireSeconds: 0.5), 200, 100, null, half).AttackRange);
    }

    [Fact]
    public void TheHigherScoreChoosesBetweenAMeleeAndARangedWeaponAndATieKeepsTheFirstFound()
    {
        var melee = Weapon(1, baseDamage: 20);
        var ranged = Weapon(8, baseDamage: 10);

        Assert.Same(ranged, NpcCombatProfile.PreferredWeapon(new[] { melee, ranged }, new NpcCombatStyle(1, 1, 1, 2, 1)));
        Assert.Same(melee, NpcCombatProfile.PreferredWeapon(new[] { ranged, melee }, new NpcCombatStyle(1, 1, 2, 1, 1)));
        Assert.Same(melee, NpcCombatProfile.PreferredWeapon(new[] { melee, ranged }, new NpcCombatStyle(1, 1, 1, 1, 1)));
        Assert.Same(ranged, NpcCombatProfile.PreferredWeapon(new[] { ranged, melee }, new NpcCombatStyle(1, 1, 1, 1, 1)));
    }

    [Fact]
    public void APrimaryWeaponBeatsAnEarlierThrownWeaponAndThrownIsTheFallback()
    {
        var melee = Weapon(1, baseDamage: 20);
        var ranged = Weapon(8, baseDamage: 10);
        var thrown = Weapon(10, baseDamage: 5);
        var mine = Weapon(11, baseDamage: 5);
        var other = Weapon(99, baseDamage: 5);

        Assert.Same(melee, NpcCombatProfile.PreferredWeapon(new[] { thrown, melee, ranged }, null));
        Assert.Same(ranged, NpcCombatProfile.PreferredWeapon(new[] { thrown, ranged, melee }, new NpcCombatStyle(1, 1, 1, 2, 1)));
        Assert.Same(mine, NpcCombatProfile.PreferredWeapon(new[] { mine, thrown }, null));
        Assert.Same(thrown, NpcCombatProfile.PreferredWeapon(new[] { thrown, mine }, null));
        Assert.Same(melee, NpcCombatProfile.PreferredWeapon(new[] { melee, thrown, Weapon(2) }, new NpcCombatStyle(1, 1, 1, 9, 1)));
        Assert.Same(thrown, NpcCombatProfile.PreferredWeapon(new[] { thrown }, new NpcCombatStyle(1, 1, 1, 1, 1)));
        Assert.Null(NpcCombatProfile.PreferredWeapon(new[] { other }, null));
        Assert.Null(NpcCombatProfile.PreferredWeapon(Array.Empty<WeaponInfo>(), null));
    }

    [Fact]
    public void RaceUnarmedStandsInOnlyWithoutAGunOrBlade()
    {
        var claws = Weapon(0, baseDamage: 2, reach: 1);
        var blade = Weapon(1, baseDamage: 9);
        var grenade = Weapon(10);

        Assert.Same(claws, NpcCombatProfile.OrUnarmed(null, claws));
        Assert.Equal(WeaponKind.Melee, NpcCombatProfile.OrUnarmed(grenade, claws)!.Kind);
        Assert.Same(blade, NpcCombatProfile.OrUnarmed(blade, claws));
        Assert.Same(grenade, NpcCombatProfile.OrUnarmed(grenade, null));
    }

    [Fact]
    public void ALeveledInventoryTemplateReadsTheRolledNpcsRows()
    {
        const string placed = "000001:Fallout4.esm", list = "000002:Fallout4.esm", rolled = "000003:Fallout4.esm";
        const string template = "000004:Fallout4.esm", gun = "000005:Fallout4.esm", nade = "000006:Fallout4.esm";
        var reader = new FakeRecordReader();
        reader.Add(placed, "NPC_", "LvlRaider");
        reader.Add(rolled, "NPC_");
        reader.Add(template, "NPC_");
        Rows(placed, nade);
        Rows(template, gun);
        reader.InventoryTemplates[placed] = (Radicle.Interop.Native.NpcTemplateReason.LeveledList, null, list);
        reader.InventoryTemplates[rolled] = (Radicle.Interop.Native.NpcTemplateReason.TemplateNpc, template, null);
        var before = RadicleNpcInventoryRecords.LeveledTemplatePick;
        try
        {
            RadicleNpcInventoryRecords.LeveledTemplatePick = (from, _) => from == list ? rolled : null;
            Assert.Equal(gun, Assert.Single(new RadicleNpcInventoryRecords(reader, 1).Read("ref", placed)!.Stacks).Id);
            RadicleNpcInventoryRecords.LeveledTemplatePick = null;
            Assert.Equal(nade, Assert.Single(new RadicleNpcInventoryRecords(reader, 1).Read("ref", placed)!.Stacks).Id);
        }
        finally { RadicleNpcInventoryRecords.LeveledTemplatePick = before; }

        void Rows(string npc, string item)
        {
            reader.Records[npc].Lists["NPC_\\ItemObject"] = [item];
            reader.Records[npc].Lists["NPC_\\ItemCount"] = ["1"];
            reader.Add(item, "WEAP");
        }
    }

    [Fact]
    public void WithoutAStyleEnumerationStopsAtTheFirstUsableWeapon()
    {
        var seen = 0;
        IEnumerable<WeaponInfo> Stream()
        {
            seen++;
            yield return Weapon(1, baseDamage: 20);
            seen++;
            yield return Weapon(8, baseDamage: 10);
        }

        NpcCombatProfile.PreferredWeapon(Stream(), null);

        Assert.Equal(1, seen);
    }
}

public sealed class PowerArmorHudTests
{
    private static PowerArmorPart[] Full() => Enum.GetValues<PowerArmorPartId>().Select(id => new PowerArmorPart(id, 1)).ToArray();

    private static PowerArmorState Suit(double core = 0.9, bool hasCore = true, double threshold = 0.2, string warning = "",
        int minutes = -1, PowerArmorPart[]? parts = null, bool frame = true, string name = "Sample frame") =>
        new(parts ?? Full(), core, minutes, threshold, hasCore, name, frame, warning);

    private static List<string> Sounds(PowerArmorHudModel model)
    {
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;
        return sounds;
    }

    [Fact]
    public void Null_hides_the_panel_and_frame_and_a_state_shows_them()
    {
        var model = new PowerArmorHudModel();
        Assert.False(model.Visible);

        model.Apply(Suit());
        Assert.True(model.Visible);
        Assert.True(model.FrameVisible);

        model.Apply(null);
        Assert.False(model.Visible);
        Assert.False(model.FrameVisible);
    }

    [Fact]
    public void The_panel_fades_in_over_300_ms_and_out_over_200_ms()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit());
        Assert.Equal(0, model.Alpha, 6);
        model.Tick(0.15);
        Assert.Equal(0.5, model.Alpha, 6);
        model.Tick(1);
        Assert.Equal(1, model.Alpha, 6);

        model.Apply(null);
        model.Tick(0.1);
        Assert.Equal(0.5, model.Alpha, 6);
        model.Tick(0.1);
        Assert.Equal(0, model.Alpha, 6);
    }

    [Fact]
    public void Low_and_broken_parts_are_flagged_and_a_broken_part_has_no_fill()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(parts: new[]
        {
            new PowerArmorPart(PowerArmorPartId.Head, 1),
            new PowerArmorPart(PowerArmorPartId.Torso, 0.5),
            new PowerArmorPart(PowerArmorPartId.LeftArm, 0.2),
            new PowerArmorPart(PowerArmorPartId.RightArm, 0, true),
            new PowerArmorPart(PowerArmorPartId.LeftLeg, 1),
            new PowerArmorPart(PowerArmorPartId.RightLeg, 1),
        }));

        Assert.Equal(new[] { false, false, true, true, false, false }, model.Parts.Select(p => p.Warn).ToArray());
        Assert.Equal(new[] { false, false, false, true, false, false }, model.Parts.Select(p => p.Broken).ToArray());
        Assert.Equal(0.2, model.Parts[2].Fill, 6);
        Assert.Equal(0, model.Parts[3].Fill, 6);
        Assert.All(model.Parts, p => Assert.True(p.Present));
    }

    [Fact]
    public void A_broken_part_with_leftover_condition_still_shows_no_fill()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(parts: new[] { new PowerArmorPart(PowerArmorPartId.Torso, 0.9, true) }));

        Assert.Equal(0, model.Parts[1].Fill, 6);
        Assert.True(model.Parts[1].Warn);
    }

    [Fact]
    public void Duplicate_part_ids_keep_the_first_and_unknown_ids_and_extras_are_ignored()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(parts: new[]
        {
            new PowerArmorPart(PowerArmorPartId.Head, 0.9),
            new PowerArmorPart(PowerArmorPartId.Head, 0.1),
            new PowerArmorPart(PowerArmorPartId.Torso, 0.8),
            new PowerArmorPart(PowerArmorPartId.LeftArm, 0.7),
            new PowerArmorPart(PowerArmorPartId.RightArm, 0.6),
            new PowerArmorPart(PowerArmorPartId.LeftLeg, 0.5),
            new PowerArmorPart(PowerArmorPartId.RightLeg, 0.4),
            new PowerArmorPart((PowerArmorPartId)9, 1),
        }));

        Assert.Equal(PowerArmorHudModel.PartCount, model.Parts.Count);
        Assert.Equal(0.9, model.Parts[0].Fill, 6);
        Assert.Equal(0.4, model.Parts[5].Fill, 6);
    }

    [Fact]
    public void Missing_parts_draw_dim_with_no_fill_and_a_null_list_is_safe()
    {
        var model = new PowerArmorHudModel();
        model.Apply(new PowerArmorState(null, 0.5));
        Assert.All(model.Parts, p => Assert.False(p.Present));

        model.Apply(Suit(parts: new[] { new PowerArmorPart(PowerArmorPartId.Head, 1) }));
        Assert.True(model.Parts[0].Present);
        Assert.False(model.Parts[1].Present);
        Assert.Equal(0, model.Parts[1].Fill, 6);
    }

    [Fact]
    public void Non_finite_values_become_zero_and_everything_clamps_to_zero_one()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: double.NaN, parts: new[]
        {
            new PowerArmorPart(PowerArmorPartId.Head, double.PositiveInfinity),
            new PowerArmorPart(PowerArmorPartId.Torso, 7),
            new PowerArmorPart(PowerArmorPartId.LeftArm, -3),
        }));

        Assert.Equal(0, model.Parts[0].Fill, 6);
        Assert.Equal(1, model.Parts[1].Fill, 6);
        Assert.Equal(0, model.Parts[2].Fill, 6);
        Assert.Equal(0, model.CoreFill, 6);

        model.Apply(Suit(core: 3));
        Assert.Equal(1, model.CoreFill, 6);
        Assert.Equal(100, model.CorePercent);
    }

    [Fact]
    public void Core_reading_shows_percent_and_minutes_only_when_known()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: 0.86, minutes: 42));
        Assert.Equal(86, model.CorePercent);
        Assert.Equal("42 min", model.CoreMinutesText);

        model.Apply(Suit(core: 0.5, minutes: -1));
        Assert.Equal("", model.CoreMinutesText);
        model.Apply(Suit(core: 0.5, minutes: 0));
        Assert.Equal("0 min", model.CoreMinutesText);
    }

    [Fact]
    public void The_warning_shows_at_the_threshold_and_not_just_above_it()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: 0.2));
        Assert.True(model.WarningActive);

        model.Apply(Suit(core: 0.21));
        Assert.False(model.WarningActive);
        model.Tick(0.25);
        Assert.False(model.WarningVisible);
    }

    [Fact]
    public void Without_a_core_the_bar_is_empty_the_number_is_zero_and_the_warning_shows()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: 0.8, hasCore: false, minutes: 30));

        Assert.True(model.NoCore);
        Assert.Equal(0, model.CoreFill, 6);
        Assert.Equal(0, model.CorePercent);
        Assert.Equal("", model.CoreMinutesText);
        Assert.True(model.WarningActive);
        Assert.True(model.WarningVisible);
    }

    [Fact]
    public void The_exit_token_uses_the_bound_name_or_the_plain_word_Exit()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: 0.1, warning: "Low. Press {action:exit} to leave."));
        Assert.Equal("Low. Press Exit to leave.", model.WarningText);

        model.SetBindingResolver(role => role == "exit" ? "E" : null);
        Assert.Equal("Low. Press E to leave.", model.WarningText);

        model.SetBindingResolver(_ => "");
        Assert.Equal("Low. Press Exit to leave.", model.WarningText);
    }

    [Fact]
    public void Empty_supplied_warning_text_falls_back_to_a_plain_label()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: 0.1));

        Assert.Equal(PowerArmorHudModel.DefaultWarning, model.WarningText);
    }

    [Fact]
    public void The_warning_sound_fires_once_on_the_rise_then_every_20_seconds_and_again_after_a_new_rise()
    {
        var model = new PowerArmorHudModel();
        var sounds = Sounds(model);

        model.Apply(Suit(core: 0.9));
        model.Tick(30);
        Assert.Empty(sounds);

        model.Apply(Suit(core: 0.1));
        Assert.Equal(new[] { PowerArmorHudModel.WarnCue }, sounds);
        model.Apply(Suit(core: 0.15));
        model.Tick(PowerArmorHudModel.WarnRepeatSeconds - 0.25);
        Assert.Single(sounds);
        model.Tick(0.25);
        Assert.Equal(2, sounds.Count);
        model.Tick(PowerArmorHudModel.WarnRepeatSeconds);
        Assert.Equal(3, sounds.Count);

        model.Apply(Suit(core: 0.9));
        model.Tick(25);
        Assert.Equal(3, sounds.Count);
        model.Apply(Suit(core: 0.1));
        Assert.Equal(4, sounds.Count);
    }

    [Fact]
    public void Identical_consecutive_states_restart_no_fade_and_no_sound()
    {
        var model = new PowerArmorHudModel();
        var sounds = Sounds(model);
        model.Apply(Suit(core: 0.1, parts: Full()));
        model.Tick(0.3);
        Assert.Equal(1, model.Alpha, 6);

        model.Apply(Suit(core: 0.1, parts: Full()));
        Assert.Equal(1, model.Alpha, 6);
        Assert.Single(sounds);

        model.Tick(0.35);
        model.Apply(Suit(core: 0.1, parts: Full()));
        model.Tick(0.35);
        Assert.Equal(2, sounds.Count);
    }

    [Fact]
    public void Leaving_and_entering_again_requests_the_sound_again()
    {
        var model = new PowerArmorHudModel();
        var sounds = Sounds(model);
        model.Apply(Suit(core: 0.1));
        model.Apply(null);
        Assert.False(model.WarningVisible);
        model.Apply(Suit(core: 0.1));

        Assert.Equal(2, sounds.Count);
    }

    [Fact]
    public void The_warning_pulses_between_full_and_forty_percent_at_one_hertz()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: 0.1));
        model.Tick(0.3);
        model.Tick(0.2);
        Assert.Equal(0.4, model.WarningAlpha, 6);

        model.Tick(0.5);
        Assert.Equal(1, model.WarningAlpha, 6);
    }

    [Fact]
    public void The_warning_pulse_follows_the_configured_blink_timer()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(core: 0.1) with { EmergencyLightBlinkTimerMs = 1500 });
        model.Tick(0.75);
        Assert.Equal(0.4, model.WarningAlpha, 6);

        model.Tick(0.75);
        Assert.Equal(1, model.WarningAlpha, 6);
    }

    [Fact]
    public void The_effects_list_shifts_while_the_panel_is_visible_and_returns_after_it_hides()
    {
        var model = new PowerArmorHudModel();
        Assert.Equal(0, model.EffectsOffsetX);

        model.Apply(Suit());
        Assert.Equal(50, model.EffectsOffsetX);
        Assert.Equal(15, model.EffectsOffsetY);

        model.Apply(null);
        Assert.Equal(0, model.EffectsOffsetX);
        Assert.Equal(0, model.EffectsOffsetY);
    }

    [Fact]
    public void Turning_the_frame_off_hides_only_the_frame()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(frame: false));

        Assert.True(model.Visible);
        Assert.False(model.FrameVisible);
        Assert.Equal("Sample frame", model.Name);
    }

    [Fact]
    public void The_name_is_kept_exactly_as_supplied()
    {
        var model = new PowerArmorHudModel();
        model.Apply(Suit(name: " [b]Sample[/b]  frame "));

        Assert.Equal(" [b]Sample[/b]  frame ", model.Name);
    }

    [Fact]
    public void Part_labels_are_the_short_garden_labels()
    {
        Assert.Equal(new[] { "H", "T", "LA", "RA", "LL", "RL" },
            Enum.GetValues<PowerArmorPartId>().Select(PowerArmorHudModel.PartLabel).ToArray());
    }

    [Fact]
    public void A_source_feeds_the_state_and_the_binding()
    {
        var source = new InMemoryPowerArmorSource();
        source.Bind("exit", "F");
        source.Set(Suit(core: 0.05, warning: "Press {action:exit}"));
        var model = new PowerArmorHudModel();

        model.Sync(source);
        Assert.Equal("Press F", model.WarningText);

        source.Set(null);
        model.Sync(source);
        Assert.False(model.Visible);
    }

    [Fact]
    public void The_hud_state_shifts_effects_and_honours_the_power_armor_group_and_hidden_flag()
    {
        var state = new HudState();
        state.PowerArmor.Apply(Suit());
        state.Tick(0.5);

        Assert.True(state.PowerArmorActive);
        Assert.True(state.IsPowerArmorDrawn);
        Assert.Equal(50, state.EffectsOffsetX);
        Assert.Equal(15, state.EffectsOffsetY);

        state.Instruments.SetGroupVisible(HudGroup.PowerArmor, false);
        Assert.False(state.IsPowerArmorDrawn);
        Assert.Equal(0, state.EffectsOffsetX);
        state.Instruments.SetGroupVisible(HudGroup.PowerArmor, true);

        state.Hidden = true;
        Assert.False(state.IsPowerArmorDrawn);
        state.Hidden = false;

        state.PowerArmor.Apply(null);
        Assert.Equal(0, state.EffectsOffsetY);
        state.Tick(0.5);
        Assert.False(state.IsPowerArmorDrawn);
    }
}

public class PowerArmorHudModelTests
{
    static PowerArmorState State(double charge = 0.5, bool hasCore = true, string warning = "") =>
        new(null, charge, HasCore: hasCore, WarningText: warning);

    [Fact]
    public void A_model_that_never_received_a_state_reads_as_empty()
    {
        var model = new PowerArmorHudModel();

        Assert.False(model.Visible);
        Assert.False(model.HasCore);
        Assert.False(model.NoCore);
        Assert.Equal(0.0, model.CoreFill);
        Assert.Equal(0, model.CorePercent);
        Assert.Equal("", model.CoreMinutesText);
        Assert.Equal("", model.Name);
        Assert.Equal("", model.WarningText);
        Assert.False(model.WarningVisible);
        Assert.False(model.FrameVisible);
        Assert.Equal(PowerArmorHudModel.PartCount, model.Parts.Count);
        Assert.All(model.Parts, part => Assert.False(part.Present));
    }

    [Fact]
    public void The_core_flags_follow_whether_the_suit_has_a_core()
    {
        var model = new PowerArmorHudModel();

        model.Apply(State(hasCore: true));
        Assert.True(model.HasCore);
        Assert.False(model.NoCore);

        model.Apply(State(hasCore: false));
        Assert.False(model.HasCore);
        Assert.True(model.NoCore);
    }

    [Theory]
    [InlineData(0.125, 13)]
    [InlineData(0.124, 12)]
    [InlineData(1.5, 100)]
    [InlineData(-0.2, 0)]
    public void The_core_percent_rounds_halves_away_from_zero_after_clamping(double charge, int expected)
    {
        var model = new PowerArmorHudModel();

        model.Apply(State(charge));

        Assert.Equal(expected, model.CorePercent);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(-1)]
    public void A_part_id_outside_the_six_has_no_label(int id)
    {
        Assert.Equal("", PowerArmorHudModel.PartLabel((PowerArmorPartId)id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void The_exit_token_reads_exit_when_the_binding_is_missing_or_blank(string? bound)
    {
        var model = new PowerArmorHudModel();
        model.SetBindingResolver(_ => bound);

        model.Apply(State(warning: "Press {action:exit}"));

        Assert.Equal("Press Exit", model.WarningText);
    }

    [Fact]
    public void Every_exit_token_in_the_warning_is_replaced_by_the_bound_name()
    {
        var model = new PowerArmorHudModel();
        model.SetBindingResolver(role => role == PowerArmorHudModel.ExitRole ? "E" : null);

        model.Apply(State(warning: "{action:exit} or {action:exit}"));

        Assert.Equal("E or E", model.WarningText);
    }

    [Fact]
    public void Without_a_resolver_the_exit_token_reads_exit()
    {
        var model = new PowerArmorHudModel();
        model.SetBindingResolver(null);

        model.Apply(State(warning: "{action:exit}!"));

        Assert.Equal("Exit!", model.WarningText);
    }

    [Fact]
    public void Syncing_a_source_again_takes_back_the_binding_a_manual_resolver_replaced()
    {
        var source = new InMemoryPowerArmorSource();
        source.Bind(PowerArmorHudModel.ExitRole, "Q");
        source.Set(State(warning: "{action:exit}"));
        var model = new PowerArmorHudModel();

        model.Sync(source);
        Assert.Equal("Q", model.WarningText);

        model.SetBindingResolver(_ => "Z");
        Assert.Equal("Z", model.WarningText);

        model.Sync(source);
        Assert.Equal("Q", model.WarningText);
    }

    [Fact]
    public void Sync_rejects_a_missing_source()
    {
        Assert.Throws<ArgumentNullException>(() => new PowerArmorHudModel().Sync(null!));
    }

    [Fact]
    public void Clearing_the_state_while_the_warning_shows_hides_it_at_once_and_it_returns_with_one_sound()
    {
        var sounds = new List<string>();
        var model = new PowerArmorHudModel();
        model.SoundRequested += sounds.Add;

        model.Apply(State(0.1));
        Assert.True(model.WarningActive);
        Assert.True(model.WarningVisible);
        Assert.Equal(new[] { PowerArmorHudModel.WarnCue }, sounds);

        model.Apply(null);
        Assert.False(model.Visible);
        Assert.False(model.WarningActive);
        Assert.False(model.WarningVisible);
        Assert.Equal(0.0, model.WarningAlpha);

        model.Apply(State(0.1));
        Assert.Equal(new[] { PowerArmorHudModel.WarnCue, PowerArmorHudModel.WarnCue }, sounds);
    }

    [Fact]
    public void A_charge_above_the_threshold_raises_no_warning_and_no_sound()
    {
        var sounds = new List<string>();
        var model = new PowerArmorHudModel();
        model.SoundRequested += sounds.Add;

        model.Apply(State(0.5));
        model.Tick(60);

        Assert.False(model.WarningActive);
        Assert.False(model.WarningVisible);
        Assert.Empty(sounds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_tick_that_is_not_a_positive_finite_step_changes_nothing(double dt)
    {
        var model = new PowerArmorHudModel();
        model.Apply(State(0.5));

        model.Tick(dt);

        Assert.Equal(0.0, model.Alpha);
    }
}

public class PowerArmorPartsTests
{
    private static PowerArmorSession Entered(out PowerArmorFrame frame)
    {
        var s = new PowerArmorSession(t => true, k => k == "core", new PlayerItems());
        frame = s.Frame("ref1");
        s.Enter(frame);
        return s;
    }

    [Fact]
    public void A_fresh_frame_shows_all_six_parts_at_full_condition_in_the_hud()
    {
        var s = Entered(out _);
        var hud = new PowerArmorHudModel();
        hud.Sync(s);
        Assert.All(hud.Parts, p => { Assert.True(p.Present); Assert.Equal(1, p.Fill); Assert.False(p.Broken); });
    }

    [Fact]
    public void Damage_lowers_the_part_and_zero_breaks_it()
    {
        var s = Entered(out var frame);
        s.DamagePart(PowerArmorPartId.LeftLeg, 0.9);
        Assert.Equal(0.1, frame.ConditionOf(PowerArmorPartId.LeftLeg)!.Value, 6);
        s.DamagePart(PowerArmorPartId.LeftLeg, 5);
        var hud = new PowerArmorHudModel();
        hud.Sync(s);
        Assert.True(hud.Parts[(int)PowerArmorPartId.LeftLeg].Broken);
        Assert.Equal(1, hud.Parts[(int)PowerArmorPartId.Head].Fill);
    }

    [Fact]
    public void Damage_is_ignored_outside_the_armor_for_missing_pieces_and_bad_amounts()
    {
        var s = new PowerArmorSession(t => true, _ => false, new PlayerItems());
        var frame = s.Frame("ref1");
        s.DamagePart(PowerArmorPartId.Torso, 0.5);
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.Torso));
        s.Enter(frame);
        frame.SetCondition(PowerArmorPartId.Head, null);
        s.DamagePart(PowerArmorPartId.Head, 0.5);
        s.DamagePart(PowerArmorPartId.Torso, -1);
        s.DamagePart(PowerArmorPartId.Torso, double.NaN);
        Assert.Null(frame.ConditionOf(PowerArmorPartId.Head));
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.Torso));
        Assert.Equal(5, frame.Parts.Count);
    }

    [Fact]
    public void Part_keywords_map_to_hud_parts()
    {
        Assert.Equal(PowerArmorPartId.Head, PowerArmorParts.PartOf(["ArmorTypePower", "dn_PowerArmor_Helmet"]));
        Assert.Equal(PowerArmorPartId.RightLeg, PowerArmorParts.PartOf(["dn_powerarmor_rightleg"]));
        Assert.Null(PowerArmorParts.PartOf(["ArmorTypePower"]));
        Assert.Equal(PowerArmorHudModel.PartCount, PowerArmorParts.Keywords.Values.Distinct().Count());
    }

    [Fact]
    public void Part_condition_survives_a_save_and_old_saves_load_at_full()
    {
        var s = Entered(out var frame);
        s.DamagePart(PowerArmorPartId.RightArm, 0.4);
        frame.SetCondition(PowerArmorPartId.Head, null);
        var sections = ContainerStateSave.Sections(new ContainerLedger { PowerArmor = s.Capture() }, new PlayerItems());
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(sections, loaded, new PlayerItems());
        var restored = new PowerArmorSession(t => true, _ => false, new PlayerItems());
        restored.Restore(loaded.PowerArmor);
        var back = restored.Frame("ref1");
        Assert.Equal(0.6, back.ConditionOf(PowerArmorPartId.RightArm)!.Value, 6);
        Assert.Null(back.ConditionOf(PowerArmorPartId.Head));
        Assert.Equal(1, back.ConditionOf(PowerArmorPartId.Torso));

        var legacy = new PowerArmorSave(null, [new PowerArmorFrameSave("ref2", "", null, 0)]);
        restored.Restore(legacy);
        Assert.Equal(6, restored.Frame("ref2").Parts.Count);
    }

    [Fact]
    public void An_enormous_core_duration_does_not_overflow_the_hud_minutes()
    {
        var items = new PlayerItems();
        items.Add("core", 1);
        var s = new PowerArmorSession(t => true, k => k == "core", items)
        {
            Model = new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 1e-9), 500, 1)
        };
        var frame = s.Frame("ref1");
        s.InsertCore(frame, "core", 1, items);
        s.Enter(frame);
        Assert.Equal(-1, s.Current!.CoreMinutesRemaining);
    }

    [Fact]
    public void Capacity_from_the_installed_core_turns_the_drain_on()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:fo4.esm", "GMST", "fPowerArmorPowerDrainPerSecondRunning").Scalars[PickpocketSettings.FloatPath] = "0.05";
        reader.Add("000010:fo4.esm", "DFOB", PowerArmorDrain.BatteryDamageRateDefaultObject).Scalars["DFOB\\Object"] = "000011:fo4.esm";
        reader.Add("000011:fo4.esm", "AVIF", "PABatteryDamageRate").Scalars[PowerArmorDrain.BatteryDamageRatePath] = "1";
        var unreadModel = PowerArmorDrain.Read(reader);
        Assert.Equal(0, unreadModel.Capacity);
        var items = new PlayerItems();
        items.Add("core", 1);
        var s = new PowerArmorSession(t => true, k => k == "core", items) { Model = unreadModel };
        var frame = s.Frame("ref1");
        s.InsertCore(frame, "core", 1, items);
        s.Enter(frame);
        s.Drain(PowerArmorDrainKind.Running, 100);
        Assert.Equal(1, frame.CoreCharge, 6);
        var model = PowerArmorDrain.Read(reader, 500);
        Assert.Equal(500, model.Capacity);
        s.Model = model;
        s.Drain(PowerArmorDrainKind.Running, 100);
        Assert.Equal(0.99, frame.CoreCharge, 6);
        Assert.Equal(495, s.CoreUnitsRemaining!.Value, 6);
    }

    [Fact]
    public void Entry_eases_the_camera_in_and_exit_swings_out_and_back()
    {
        var t = new PowerArmorCameraTransition(1, 0.5, 2);
        Assert.False(t.Active);
        Assert.Equal((0.0, 0.0), t.Offset);
        t.Begin(true);
        Assert.Equal((0.5, 2.0), t.Offset);
        t.Tick(0.5);
        Assert.Equal(0.25, t.Offset.Up, 6);
        t.Tick(0.6);
        Assert.False(t.Active);
        Assert.Equal((0.0, 0.0), t.Offset);

        t.Begin(false);
        Assert.Equal(0, t.Pullback, 6);
        t.Tick(0.5);
        Assert.Equal(1, t.Pullback, 6);
        t.Tick(0.4);
        Assert.True(t.Active);
        Assert.True(t.Pullback < 0.4);
        t.Tick(0.2);
        Assert.False(t.Active);
    }

    [Fact]
    public void Transition_ignores_bad_ticks_and_a_zero_length_never_starts()
    {
        var t = new PowerArmorCameraTransition(1);
        t.Begin(true);
        t.Tick(-1);
        t.Tick(double.NaN);
        Assert.Equal(0, t.Progress);
        Assert.False(new PowerArmorCameraTransition(0) is { } z && Begin(z));
    }

    private static bool Begin(PowerArmorCameraTransition t)
    {
        t.Begin(true);
        return t.Active;
    }
}

public class PowerArmorSessionTests
{
    private static ActivationTarget Frame(string key = "ref1") =>
        new(key, "base1", "Furniture", new HashSet<string> { "furniture" });

    private static PowerArmorSession Session(PlayerItems? items = null) =>
        new(t => t.BaseKey == "base1", k => k == "core", items ?? new PlayerItems());

    [Fact]
    public void Activating_a_frame_enters_and_publishes_hud_state()
    {
        var s = Session();
        var entered = 0;
        s.Entered += _ => entered++;
        Assert.True(s.HandlesTarget(Frame()));
        Assert.False(s.HandlesTarget(new ActivationTarget("r", "other", "Furniture", new HashSet<string>())));
        Assert.Equal(ActivationStatus.Handled, s.ActivateTarget(Frame()).Status);
        Assert.True(s.InArmor);
        Assert.Equal(1, entered);
        Assert.False(s.Current!.HasCore);
    }

    [Fact]
    public void Activating_the_occupied_frame_again_exits()
    {
        var s = Session();
        s.ActivateTarget(Frame());
        Assert.Equal(ActivationStatus.Handled, s.ActivateTarget(Frame()).Status);
        Assert.False(s.InArmor);
    }

    [Fact]
    public void Cannot_enter_twice_and_exit_clears_state()
    {
        var s = Session();
        s.ActivateTarget(Frame());
        Assert.Equal(ActivationStatus.Blocked, s.ActivateTarget(Frame("ref2")).Status);
        Assert.Equal(PowerArmorRefusal.None, s.Exit());
        Assert.Null(s.Current);
        Assert.Equal(PowerArmorRefusal.NotInArmor, s.Exit());
    }

    [Fact]
    public void Core_insert_checks_item_kind_inventory_and_slot()
    {
        var items = new PlayerItems();
        var s = Session(items: items);
        var frame = s.Frame("ref1");
        Assert.Equal(PowerArmorRefusal.NotACore, s.InsertCore(frame, "junk", 1, items));
        Assert.Equal(PowerArmorRefusal.NoneInInventory, s.InsertCore(frame, "core", 1, items));
        items.Add("core", 2);
        Assert.Equal(PowerArmorRefusal.None, s.InsertCore(frame, "core", 0.5, items));
        Assert.Equal(1, items.CountOf("core"));
        Assert.Equal(PowerArmorRefusal.CoreAlreadyInstalled, s.InsertCore(frame, "core", 1, items));
    }

    [Fact]
    public void A_spent_core_is_swapped_for_a_spare_at_the_spares_own_charge()
    {
        var items = new PlayerItems();
        var model = new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 0.1), 1, DamageRate: 1);
        var s = new PowerArmorSession(t => t.BaseKey == "base1", k => k == "core", items, drain: model);
        items.Add("core", new ItemState([], 0.5), 1);
        var frame = s.Frame("ref1");
        Assert.True(s.AutoLoadCore(frame));
        Assert.Equal(0.5, frame.CoreCharge);
        items.Add("core", new ItemState([], 0.25), 1);
        s.Enter(frame);
        s.Tick(4.95, running: true);
        Assert.Equal(0.25, frame.CoreCharge);
        Assert.Equal(0, items.CountOf("core"));
    }

    [Fact]
    public void Drain_only_runs_inside_the_armor_with_a_core_and_keeps_charge_on_exit()
    {
        var items = new PlayerItems();
        var model = new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 0.1), 1, DamageRate: 1);
        var s = new PowerArmorSession(t => t.BaseKey == "base1", k => k == "core", items, drain: model);
        items.Add("core", 1);
        var frame = s.Frame("ref1");
        s.InsertCore(frame, "core", 1, items);
        s.Tick(5, running: true);
        Assert.Equal(1, frame.CoreCharge);
        s.Enter(frame);
        s.Tick(5, running: true);
        Assert.Equal(0.5, frame.CoreCharge, 6);
        Assert.Equal(1, s.Current!.CoreMinutesRemaining);
        s.Exit();
        s.Tick(100, running: true);
        Assert.Equal(0.5, frame.CoreCharge, 6);
        s.Enter(frame);
        s.Tick(100, running: true);
        Assert.Equal(0, frame.CoreCharge);
    }

    private static (PowerArmorSession Session, PowerArmorFrame Frame) Charged(PowerArmorDrain? drain, bool enter = true)
    {
        var items = new PlayerItems();
        var s = new PowerArmorSession(t => t.BaseKey == "base1", k => k == "core", items, drain: drain);
        items.Add("core", 1);
        var frame = s.Frame("ref1");
        s.InsertCore(frame, "core", 1, items);
        if (enter) s.Enter(frame);
        return (s, frame);
    }

    [Fact]
    public void Event_drain_subtracts_rate_times_damage_rate_over_capacity()
    {
        var rates = new PowerArmorDrainRates(PerSecondRunning: 0.5, PerActionPoint: 0.1, PerJump: 4, PerMeleeAttack: 2, PerImpactLand: 10);
        var (s, frame) = Charged(new PowerArmorDrain(rates, Capacity: 100, DamageRate: 2));
        s.Drain(PowerArmorDrainKind.ImpactLand);
        Assert.Equal(0.8, frame.CoreCharge, 6);
        s.Drain(PowerArmorDrainKind.ActionPoint, 25);
        Assert.Equal(0.75, frame.CoreCharge, 6);
        s.Drain(PowerArmorDrainKind.Jump);
        s.Drain(PowerArmorDrainKind.MeleeAttack);
        Assert.Equal(0.63, frame.CoreCharge, 6);
        s.Tick(10, running: true);
        Assert.Equal(0.53, frame.CoreCharge, 6);
        s.Tick(10);
        Assert.Equal(0.53, frame.CoreCharge, 6);
    }

    [Fact]
    public void Event_drain_clamps_at_zero_and_ignores_bad_input()
    {
        var rates = new PowerArmorDrainRates(PerImpactLand: 60);
        var (s, frame) = Charged(new PowerArmorDrain(rates, 100, DamageRate: 1));
        s.Drain(PowerArmorDrainKind.ImpactLand, 0);
        s.Drain(PowerArmorDrainKind.ImpactLand, -1);
        s.Drain(PowerArmorDrainKind.ImpactLand, double.NaN);
        Assert.Equal(1, frame.CoreCharge);
        s.Drain(PowerArmorDrainKind.ImpactLand);
        s.Drain(PowerArmorDrainKind.ImpactLand);
        Assert.Equal(0, frame.CoreCharge);
    }

    [Fact]
    public void Event_drain_needs_a_capacity_a_core_and_the_armor_worn()
    {
        var rates = new PowerArmorDrainRates(PerImpactLand: 10);
        var (none, noneFrame) = Charged(null);
        none.Drain(PowerArmorDrainKind.ImpactLand);
        Assert.Equal(1, noneFrame.CoreCharge);
        var (zero, zeroFrame) = Charged(new PowerArmorDrain(rates, 0));
        zero.Drain(PowerArmorDrainKind.ImpactLand);
        Assert.Equal(1, zeroFrame.CoreCharge);
        var (outside, outFrame) = Charged(new PowerArmorDrain(rates, 100, DamageRate: 1), enter: false);
        outside.Drain(PowerArmorDrainKind.ImpactLand);
        Assert.Equal(1, outFrame.CoreCharge);
        var empty = new PowerArmorSession(t => true, _ => false, new PlayerItems(), drain: new PowerArmorDrain(rates, 100, DamageRate: 1));
        empty.Enter(empty.Frame("f"));
        empty.Drain(PowerArmorDrainKind.ImpactLand);
        Assert.Equal(0, empty.Occupied!.CoreCharge);
    }

    [Fact]
    public void Rates_read_from_gmst_records_and_default_missing_ones_to_zero()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:fo4.esm", "GMST", "fPowerArmorPowerDrainPerSecondRunning").Scalars[PickpocketSettings.FloatPath] = "0.05";
        reader.Add("000002:fo4.esm", "GMST", "fPowerArmorPowerDrainPerActionPoint").Scalars[PickpocketSettings.FloatPath] = "0.25";
        reader.Add("000003:fo4.esm", "GMST", "fPowerArmorPowerDrainPerJump").Scalars[PickpocketSettings.FloatPath] = "not a number";
        var rates = PowerArmorDrainRates.Read(reader);
        Assert.Equal(0.05, rates.PerSecondRunning, 6);
        Assert.Equal(0.25, rates.PerActionPoint, 6);
        Assert.Equal(new PowerArmorDrainRates(rates.PerSecondRunning, rates.PerActionPoint), rates);
    }

    [Fact]
    public void Zero_drain_never_drains()
    {
        var items = new PlayerItems();
        var s = Session(items: items);
        items.Add("core", 1);
        var frame = s.Frame("ref1");
        s.InsertCore(frame, "core", 1, items);
        s.Enter(frame);
        s.Tick(1000);
        Assert.Equal(1, frame.CoreCharge);
        Assert.Equal(-1, s.Current!.CoreMinutesRemaining);
    }

    [Fact]
    public void Entering_auto_loads_a_core_from_the_inventory()
    {
        var items = new PlayerItems();
        items.Add("junk", 3);
        items.Add("core", 1);
        var s = Session(items: items);
        s.ActivateTarget(Frame());
        Assert.True(s.Current!.HasCore);
        Assert.Equal(0, items.CountOf("core"));
        Assert.Equal(3, items.CountOf("junk"));
    }

    [Fact]
    public void Entering_without_a_core_item_leaves_the_frame_empty()
    {
        var s = Session();
        s.ActivateTarget(Frame());
        Assert.False(s.Current!.HasCore);
    }
}

public class PowerArmorSystemsTests
{
    private static readonly PowerArmorJetpackSettings Jet = new() { Enabled = true, ThrustInitial = 350, ThrustSustained = 85, TimeToSustained = 0.6, DrainInitial = 45, DrainSustained = 16, MinFuelRequired = 3, InitialOnlyOnTakeoff = true };

    private static ActivationTarget Frame(string key = "ref1", string baseKey = "base1") =>
        new(key, baseKey, "Furniture", new HashSet<string> { "furniture" });

    private static (PowerArmorSession Session, PowerArmorFrame Frame) Charged(double charge = 1)
    {
        var items = new PlayerItems();
        var s = new PowerArmorSession(t => true, k => k == "core", items);
        items.Add("core", 1);
        var frame = s.Frame("ref1");
        s.InsertCore(frame, "core", charge, items);
        s.Enter(frame);
        return (s, frame);
    }

    [Fact]
    public void Jetpack_takeoff_interpolates_from_initial_to_sustained_thrust_and_drain()
    {
        var jet = new PowerArmorJetpack(Jet);
        // t = 0.0 -> factor = 1.0 -> thrust = 350, drain = 45
        Assert.Equal(350, jet.Tick(0.1, true, true, true, 100, out var spent)!.Value, 6);
        Assert.Equal(4.5, spent, 6);
        // t = 0.3 -> factor = 0.5 -> thrust = 217.5, drain = 30.5 -> 30.5 * 0.3 = 9.15
        _ = jet.Tick(0.2, true, false, false, 100, out _);
        Assert.Equal(217.5, jet.Tick(0.3, true, false, false, 100, out spent)!.Value, 6);
        Assert.Equal(9.15, spent, 6);
        // Beyond TimeToSustained: sustained thrust (85) and sustained drain (16)
        Assert.Equal(85, jet.Tick(0.1, true, false, false, 100, out spent)!.Value, 6);
        Assert.Equal(1.6, spent, 6);
    }

    [Fact]
    public void Jetpack_started_in_the_air_skips_the_initial_burst_and_needs_a_press_on_the_ground()
    {
        var jet = new PowerArmorJetpack(Jet);
        Assert.Null(jet.Tick(0.1, true, false, true, 100, out _));
        Assert.Equal(85, jet.Tick(0.1, true, false, false, 100, out _));
        var every = new PowerArmorJetpack(Jet with { InitialOnlyOnTakeoff = false });
        Assert.Equal(350, every.Tick(0.1, true, false, false, 100, out _));
    }

    [Fact]
    public void Jetpack_burns_action_points_and_stops_when_they_run_out()
    {
        var jet = new PowerArmorJetpack(Jet with { DrainSustained = 5, TimeToSustained = 0 });
        Assert.Null(jet.Tick(1, true, true, true, 3, out var spent));
        Assert.Equal(0, spent);
        Assert.Equal(85, jet.Tick(1, true, true, true, 10, out spent));
        Assert.Equal(5, spent);
        // Partial final frame scales thrust proportionally (2.5 / 5.0 * 85 = 42.5) and stops thrusting
        Assert.Equal(42.5, jet.Tick(1, true, false, false, 2.5, out spent)!.Value, 6);
        Assert.Equal(2.5, spent);
        Assert.False(jet.Thrusting);
        Assert.Null(jet.Tick(1, true, false, false, 0, out spent));
        Assert.Equal(0, spent);
    }

    [Fact]
    public void Jetpack_ignores_bad_steps_and_stays_off_when_disabled()
    {
        var jet = new PowerArmorJetpack(Jet);
        Assert.Null(jet.Tick(0, true, true, true, 100, out var spent));
        Assert.Null(jet.Tick(double.NaN, true, true, true, 100, out spent));
        Assert.Equal(0, spent);
        var off = new PowerArmorJetpack(Jet with { Enabled = false });
        Assert.Null(off.Tick(0.1, true, true, true, 100, out _));
    }

    [Fact]
    public void Landing_reports_the_peak_fall_speed_once_and_ground_steps_report_nothing()
    {
        var landing = new PowerArmorLanding();
        Assert.Null(landing.Update(true, 0));
        Assert.Null(landing.Update(false, -3));
        Assert.Null(landing.Update(false, -9));
        Assert.Null(landing.Update(false, -5));
        Assert.Equal(9, landing.Update(true, 0));
        Assert.Null(landing.Update(true, 0));
        Assert.Null(landing.Update(false, 4));
        Assert.Null(landing.Update(true, 0));
    }

    [Fact]
    public void Stomp_damage_scales_with_speed_over_the_minimum_and_falls_off_with_distance()
    {
        var s = new PowerArmorStompSettings();
        Assert.Equal(0, PowerArmorStomp.Damage(s, 6.4, 0));
        Assert.Equal(17.5, PowerArmorStomp.Damage(s, 10, 0), 6);
        Assert.Equal(0, PowerArmorStomp.Damage(s, 4.43, 0));
        Assert.Equal(8.75, PowerArmorStomp.Damage(s, 10, 1.5), 6);
        Assert.Equal(0, PowerArmorStomp.Damage(s, 10, 3.1));
        Assert.Equal(0, PowerArmorStomp.Damage(s with { Enabled = false }, 10, 0));
        Assert.Equal(0, PowerArmorStomp.Damage(s, double.NaN, 0));
        Assert.Equal(0, PowerArmorStomp.Damage(s, 10, -1));
    }

    [Fact]
    public void Health_lost_in_the_armor_is_spread_evenly_over_the_standing_pieces()
    {
        var (s, frame) = Charged();
        var feed = new PowerArmorDamageFeed(s);
        feed.Tick(100, 100);
        feed.Tick(88, 100);
        Assert.All(frame.Parts, p => Assert.Equal(1 - 0.12 / 6, p.Condition, 6));
        frame.SetCondition(PowerArmorPartId.Head, 0);
        s.DamageSpread(0.5);
        Assert.Equal(0, frame.ConditionOf(PowerArmorPartId.Head));
        Assert.Equal(1 - 0.12 / 6 - 0.1, frame.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
        feed.Tick(98, 100);
        Assert.Equal(1 - 0.12 / 6 - 0.1, frame.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
    }

    [Fact]
    public void An_unchanged_health_tick_after_absolute_damage_does_not_damage_the_pieces_again()
    {
        var (s, frame) = Charged();
        frame.PieceFacts = frame.Parts.ToDictionary(p => p.Id, _ => new PowerArmorPieceFacts(200, 0));
        var feed = new PowerArmorDamageFeed(s);
        feed.Tick(100, 100);
        feed.Tick(90, 100);
        var after = frame.ConditionOf(PowerArmorPartId.Torso)!.Value;
        Assert.True(after < 1);
        feed.Tick(90, 100);
        Assert.Equal(after, frame.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
    }

    [Fact]
    public void Damage_feed_scales_by_the_multiplier_and_ignores_damage_outside_the_armor()
    {
        var items = new PlayerItems();
        var s = new PowerArmorSession(t => true, _ => false, items) { Settings = new PowerArmorSettings { PartDamageMultiplier = 2 } };
        var frame = s.Frame("ref1");
        var feed = new PowerArmorDamageFeed(s);
        feed.Tick(100, 100);
        feed.Tick(50, 100);
        Assert.All(frame.Parts, p => Assert.Equal(1, p.Condition));
        s.Enter(frame);
        feed.Tick(40, 100);
        Assert.All(frame.Parts, p => Assert.Equal(1 - 0.2 / 6, p.Condition, 6));
        feed.Tick(40, 0);
        feed.Tick(60, 100);
        Assert.All(frame.Parts, p => Assert.Equal(1 - 0.2 / 6, p.Condition, 6));
    }

    [Fact]
    public void The_damage_feed_rebaselines_after_a_restore_and_on_reset()
    {
        var (s, frame) = Charged();
        var feed = new PowerArmorDamageFeed(s);
        feed.Tick(100, 100);
        s.Restore(s.Capture());
        feed.Tick(40, 100);
        Assert.All(s.Occupied!.Parts, p => Assert.Equal(1, p.Condition));
        feed.Tick(30, 100);
        Assert.All(s.Occupied!.Parts, p => Assert.Equal(1 - 0.1 / 6, p.Condition, 6));
        feed.Reset();
        feed.Tick(100, 100);
        Assert.All(s.Occupied!.Parts, p => Assert.Equal(1 - 0.1 / 6, p.Condition, 6));
    }

    [Fact]
    public void A_located_hit_is_left_out_of_the_spread_and_other_loss_in_the_same_tick_is_not()
    {
        var (s, frame) = Charged();
        var feed = new PowerArmorDamageFeed(s);
        feed.Exclude(50);
        feed.Tick(100, 100);
        feed.Exclude(10);
        feed.Tick(90, 100);
        Assert.All(frame.Parts, p => Assert.Equal(1, p.Condition));
        feed.Exclude(10);
        feed.Tick(68, 100);
        Assert.All(frame.Parts, p => Assert.Equal(1 - 0.12 / 6, p.Condition, 6));
        feed.Tick(56, 100);
        Assert.All(frame.Parts, p => Assert.Equal(1 - 0.24 / 6, p.Condition, 6));
    }

    [Fact]
    public void Power_is_lost_without_a_core_or_at_zero_charge_and_the_hud_says_so()
    {
        var items = new PlayerItems();
        var bare = new PowerArmorSession(t => true, _ => false, items);
        Assert.False(bare.PowerLost);
        bare.Enter(bare.Frame("ref1"));
        Assert.True(bare.PowerLost);
        Assert.Equal(PowerArmorHudModel.NoPowerWarning, bare.Current!.WarningText);

        var (s, frame) = Charged(0.5);
        Assert.False(s.PowerLost);
        Assert.Equal("", s.Current!.WarningText);
        frame.CoreCharge = 0;
        Assert.True(s.PowerLost);
        var hud = new PowerArmorHudModel();
        hud.Sync(s);
        Assert.Equal(PowerArmorHudModel.NoPowerWarning, hud.WarningText);
        Assert.True(hud.WarningActive);
        s.Exit();
        Assert.False(s.PowerLost);
    }

    [Fact]
    public void Present_pieces_come_from_the_part_keywords_and_a_bare_frame_has_none()
    {
        var present = PowerArmorParts.Present([["ArmorTypePower", "dn_PowerArmor_Torso"], ["dn_PowerArmor_Torso"], ["dn_PowerArmor_LeftArm"], ["Other"]]);
        Assert.Equal([PowerArmorPartId.Torso, PowerArmorPartId.LeftArm], present);
        Assert.Empty(PowerArmorParts.Present([]));
    }

    [Fact]
    public void A_new_frame_takes_its_pieces_from_the_source_and_a_bare_frame_shows_none()
    {
        var s = new PowerArmorSession(t => true, _ => false, new PlayerItems());
        s.Pieces = key => key == "bare" ? [] : key == "unreadable" ? null : [PowerArmorPartId.Torso, PowerArmorPartId.Head];
        s.ActivateTarget(Frame("a", "armored"));
        Assert.Equal([PowerArmorPartId.Head, PowerArmorPartId.Torso], s.Current!.Parts!.Select(p => p.Id));
        Assert.Null(s.Occupied!.ConditionOf(PowerArmorPartId.LeftLeg));
        s.Exit();
        s.ActivateTarget(Frame("b", "bare"));
        Assert.Empty(s.Current!.Parts!);
        s.Exit();
        s.ActivateTarget(Frame("c", "unreadable"));
        Assert.Equal(6, s.Current!.Parts!.Count);
    }

    [Fact]
    public void A_frame_keeps_its_damaged_pieces_when_entered_again()
    {
        var s = new PowerArmorSession(t => true, _ => false, new PlayerItems());
        var calls = 0;
        s.Pieces = _ => { calls++; return [PowerArmorPartId.Torso]; };
        s.ActivateTarget(Frame());
        s.DamagePart(PowerArmorPartId.Torso, 0.4);
        s.Exit();
        s.ActivateTarget(Frame());
        Assert.Equal(0.6, s.Occupied!.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Restoring_a_save_flags_the_entry_so_the_camera_skips_the_transition_and_keeps_saved_pieces()
    {
        var s = new PowerArmorSession(t => true, _ => false, new PlayerItems());
        s.Pieces = _ => [PowerArmorPartId.Head];
        var seen = new List<bool>();
        s.Entered += _ => seen.Add(s.Restoring);
        s.Exited += _ => seen.Add(s.Restoring);
        s.ActivateTarget(Frame());
        var save = s.Capture();
        s.Exit();
        seen.Clear();
        Assert.False(s.Restoring);
        s.Restore(save);
        Assert.True(s.InArmor);
        Assert.Equal([true], seen);
        Assert.False(s.Restoring);
        Assert.Equal([PowerArmorPartId.Head], s.Current!.Parts!.Select(p => p.Id));
        s.Exit();
        Assert.Equal([true, false], seen);
    }

    [Fact]
    public void A_dead_core_is_replaced_by_a_fresh_one_but_kept_when_none_is_carried()
    {
        var items = new PlayerItems();
        var s = new PowerArmorSession(t => true, k => k == "core", items);
        var frame = s.Frame("ref1");
        items.Add("core", 1);
        Assert.Equal(PowerArmorRefusal.None, s.InsertCore(frame, "core", 0, items));
        Assert.False(s.AutoLoadCore(frame));
        Assert.True(frame.HasCore);
        Assert.Equal(PowerArmorRefusal.NoneInInventory, s.InsertCore(frame, "core", 1, items));
        Assert.True(frame.HasCore);
        items.Add("core", 2);
        Assert.True(s.AutoLoadCore(frame));
        Assert.Equal(1, frame.CoreCharge);
        Assert.Equal(1, items.CountOf("core"));
        Assert.False(s.AutoLoadCore(frame));
        frame.CoreCharge = 0;
        Assert.Equal(PowerArmorRefusal.None, s.InsertCore(frame, "core", 0.5, items));
        Assert.Equal(0.5, frame.CoreCharge);
        Assert.Equal(0, items.CountOf("core"));
        Assert.Equal(PowerArmorRefusal.CoreAlreadyInstalled, s.InsertCore(frame, "core", 1, items));
    }

    [Fact]
    public void Stomp_does_no_damage_to_non_hostile_targets()
    {
        var s = new PowerArmorStompSettings();
        Assert.Equal(17.5, PowerArmorStomp.Damage(s, 10, 0, true), 6);
        Assert.Equal(0, PowerArmorStomp.Damage(s, 10, 0, false));
    }
}

public sealed class FallDamageTests
{
    [Fact]
    public void A_fall_past_the_minimum_hurts_by_the_power_curve_unless_deep_in_water()
    {
        var settings = new FallDamageSettings(600, 0.1, 2, 0.5);

        Assert.Equal(0, settings.Damage(600, 0));
        Assert.Equal(100, settings.Damage(700, 0), 6);
        Assert.Equal(0, settings.Damage(700, 0.5));
    }

    [Fact]
    public void The_fall_is_measured_from_the_highest_point_to_the_landing()
    {
        var fall = new FallTracker();

        Assert.Null(fall.Update(true, 10));
        Assert.Null(fall.Update(false, 10));
        Assert.Null(fall.Update(false, 12));
        Assert.Null(fall.Update(false, 5));
        Assert.Equal(10, fall.Update(true, 2));
        fall.Update(false, 50);
        fall.Reset();
        Assert.Null(fall.Update(true, 0));
    }
}

public sealed class ScopeArtTests
{
    [Fact]
    public void Every_overlay_frame_the_ZOOM_enum_names_gets_a_template_of_the_ScopeMenu_symbol_without_the_hint_bar()
    {
        var templates = ScopeArt.Templates().ToList();

        Assert.Equal(Enumerable.Range(0, 17), templates.Select(t => t.Frame));
        Assert.All(templates, t =>
        {
            Assert.Equal("ScopeMenu", t.Symbol);
            Assert.Equal([ScopeArt.HintBar], t.Omit);
        });
    }

    [Theory]
    [InlineData(-1.0, 0.0)]
    [InlineData(7.0, 1.0)]
    [InlineData(double.NaN, 0.0)]
    public void Build_empties_the_clip_and_stamps_the_chosen_frame_at_the_clamped_alpha(double alpha, double expected)
    {
        var b = ScopeArt.Build(2, alpha);

        Assert.Equal(ScopeArt.Clip, Assert.Single(b.Hollow));
        var sprite = Assert.Single(b.Sprites);
        Assert.Equal((ScopeArt.Template(2), ScopeArt.Clip, expected), (sprite.Template, sprite.Parent, sprite.Alpha));
    }

    [Fact]
    public void The_signature_changes_with_the_overlay_and_with_a_visible_alpha_step()
    {
        var overlay0 = ScopeArt.Build(0, 1).Signature();

        Assert.NotEqual(overlay0, ScopeArt.Build(4, 1).Signature());
        Assert.NotEqual(overlay0, ScopeArt.Build(0, 0.5).Signature());
    }
}

public class PlayerVitalsSettingsTests
{
    static FakeRecordReader AvifReader(params (string EditorId, string Value)[] defaults)
    {
        var reader = new FakeRecordReader();
        var n = 0;
        foreach (var (editorId, value) in defaults)
            reader.Add($"00000{n++:X}:fo4.esm", "AVIF", editorId).Scalars[PlayerVitalsSettings.FloatPath] = value;
        return reader;
    }

    [Fact]
    public void PlayerVitalsSettingsReadTheHealthAndActionPointsAvifDefaults()
    {
        var reader = AvifReader((PlayerVitalsSettings.HealthActorValue, "100"), (PlayerVitalsSettings.ActionPointsActorValue, "70"));
        var read = PlayerVitalsSettings.Read(reader, out var invalid);
        Assert.False(invalid);
        Assert.Equal(new PlayerVitalsCurve(100, 5, 2.5, 0.5, 70, 10), read);
        Assert.Equal(165, read.MaxHealthFor(10, 3));
        Assert.Equal(150, read.MaxActionPointsFor(8));
        Assert.Equal(PlayerVitalsCurve.Default, PlayerVitalsSettings.Read(new FakeRecordReader(), out var missingInvalid));
        Assert.False(missingInvalid);
    }

    [Fact]
    public void PlayerVitalsSettingsTakeTheCoefficientsFromTheGameSettings()
    {
        var reader = AvifReader((PlayerVitalsSettings.HealthActorValue, "100"), (PlayerVitalsSettings.ActionPointsActorValue, "70"));
        var n = 2;
        foreach (var (name, value) in new[]
        {
            (PlayerVitalsSettings.HealthPerEnduranceSetting, "6"),
            (PlayerVitalsSettings.HealthPerLevelSetting, "3"),
            (PlayerVitalsSettings.HealthPerLevelPerEnduranceSetting, "0.25"),
            (PlayerVitalsSettings.ActionPointsBaseSetting, "40"),
            (PlayerVitalsSettings.ActionPointsPerAgilitySetting, "8"),
        })
            reader.Add($"00000{n++:X}:fo4.esm", "GMST", name).Scalars[GmstSettings.FloatPath] = value;

        Assert.Equal(new PlayerVitalsCurve(100, 6, 3, 0.25, 40, 8), PlayerVitalsSettings.Read(reader));
    }

    [Fact]
    public void PlayerVitalsSettingsKeepTheDefaultCurveWhenAnAvifDefaultIsMissingOrNegative()
    {
        var partial = AvifReader((PlayerVitalsSettings.HealthActorValue, "100"));
        var partialRead = PlayerVitalsSettings.Read(partial, out var partialInvalid);
        Assert.False(partialInvalid);
        Assert.Equal(new PlayerVitalsCurve(100, 5, 2.5, 0.5, 60, 10), partialRead);
        var negative = AvifReader((PlayerVitalsSettings.HealthActorValue, "100"), (PlayerVitalsSettings.ActionPointsActorValue, "-1"));
        Assert.Equal(PlayerVitalsCurve.Default, PlayerVitalsSettings.Read(negative, out var negativeInvalid));
        Assert.True(negativeInvalid);
    }
}

public class DamageResistanceCurveTests
{
    [Fact]
    public void ArmorRecordsSumPerTypeResistances()
    {
        var reader = new FakeRecordReader();
        var chest = reader.Add("00000A:Fallout4.esm", "ARMO", "Chest");
        chest.Scalars[DamageResistanceRecords.BallisticPath] = "80";
        chest.Scalars[DamageResistanceRecords.EnergyPath] = "40";
        chest.Scalars[DamageResistanceRecords.RadiationPath] = "10";
        chest.Scalars[DamageResistanceRecords.PoisonPath] = "5";
        var legs = reader.Add("00000B:Fallout4.esm", "ARMO", "Legs");
        legs.Scalars[DamageResistanceRecords.DamageResistPath] = "20";
        legs.Scalars[DamageResistanceRecords.EnergyResistPath] = "10";
        legs.Scalars[DamageResistanceRecords.RadResistPath] = "15";
        legs.Scalars[DamageResistanceRecords.PoisonResistPath] = "5";
        var profile = DamageResistanceRecords.OfArmors(reader, ["00000A:Fallout4.esm", "00000B:Fallout4.esm", "00000C:Fallout4.esm"]);
        Assert.Equal(100, profile.Ballistic);
        Assert.Equal(50, profile.Energy);
        Assert.Equal(25, profile.Radiation);
        Assert.Equal(10, profile.Poison);
        Assert.Equal(DamageResistanceProfile.Zero, DamageResistanceRecords.OfArmors(reader, null));
        Assert.Equal(DamageResistanceProfile.Zero, DamageResistanceRecords.OfArmor(reader, ""));
    }

    [Fact]
    public void PlayerVitalsTargetMitigatesHealthAndRadsFromProfileAndBuffs()
    {
        var vitals = new PlayerVitals(100, 100, 90, 40);
        var settings = TestResistance.Every(TestResistance.Rule(0.25f, max: 0.875f, min: 0.03125f));
        var worn = new DamageResistanceProfile(Ballistic: 100, Radiation: 50);
        var target = new PlayerVitalsTarget(vitals, () => worn, () => settings, () => new DamageResistanceProfile(Ballistic: 100));
        Assert.True(target.Change("Health", -100));
        Assert.Equal(87.5, vitals.Health, 9);
        Assert.True(target.Change("Rads", -100));
        Assert.Equal(50, vitals.Rads, 9);
        Assert.False(target.Change("Health", 0));
    }

    [Fact]
    public void ActorResistanceDamageAppliesGmstCurveAndCachesProfile()
    {
        var state = new ActorState(1, null);
        state.SetHealth(100);
        var previousSettings = ActorResistance.MitigationSettings;
        var previousReader = ActorResistance.ProfileReader;
        try
        {
            ActorResistance.MitigationSettings = TestResistance.Every(TestResistance.Rule(0.25f, max: 0.75f, min: 0.0625f));
            ActorResistance.ProfileReader = _ => new DamageResistanceProfile(Ballistic: 100, Energy: 25);
            Assert.True(ActorResistance.Damage(state, "000B01:Fallout4.esm", _ => 999d, 100f, "player"));
            Assert.Equal(75, state.Health!.Value);
            Assert.True(state.ResistanceProfileProven);
            Assert.True(ActorResistance.Damage(state, "000B01:Fallout4.esm", _ => throw new InvalidOperationException("must use cached profile"), 100f, DamageType.Energy, "player"));
            Assert.Equal(0, state.Health!.Value);
        }
        finally
        {
            ActorResistance.MitigationSettings = previousSettings;
            ActorResistance.ProfileReader = previousReader;
        }
    }
}

public class EffectApplierTests
{
    sealed class FakeTarget(bool accepts = true) : IEffectTarget
    {
        public readonly List<(TrackedActorValue, double)> Calls = [];
        public bool Dead { get; set; }
        public bool IsDead => Dead;
        public bool Tracks(TrackedActorValue actorValue) => actorValue == TrackedActorValue.Health;

        public bool Change(TrackedActorValue actorValue, double amount)
        {
            Calls.Add((actorValue, amount));
            return accepts;
        }
    }

    static PlayerVitals Vitals(double health = 100) => new(100, health, 90, 40);

    static EffectSpec Damage(double amount, double seconds = 0, TrackedActorValue av = TrackedActorValue.Health) => new(av, EffectKind.Damage, amount, seconds);

    static EffectSpec Restore(double amount, double seconds = 0, TrackedActorValue av = TrackedActorValue.Health) => new(av, EffectKind.Restore, amount, seconds);

    [Fact]
    public void InstantDamageLowersPlayerHealthByTheCallersAmount()
    {
        var vitals = Vitals();
        var outcome = new EffectApplier().Apply(new PlayerVitalsTarget(vitals), Damage(10));
        Assert.Equal(new EffectOutcome(true, null), outcome);
        Assert.Equal(90, vitals.Health);
    }

    [Fact]
    public void PlayerDamageIsMitigatedByResistanceAndTheCurveWhileRestoreAndOtherVitalsAreNot()
    {
        var vitals = Vitals();
        var target = new PlayerVitalsTarget(vitals, 100, () => TestResistance.Every(TestResistance.Rule()));
        Assert.True(new EffectApplier().Apply(target, Damage(100)).Accepted);
        Assert.Equal(50, vitals.Health);
        Assert.True(new EffectApplier().Apply(new PlayerVitalsTarget(vitals, 100, () => TestResistance.Every(TestResistance.Rule(0.25f))), Damage(100)).Accepted);
        Assert.Equal(25, vitals.Health);
        Assert.True(new EffectApplier().Apply(target, Restore(25)).Accepted);
        Assert.Equal(50, vitals.Health);
        Assert.True(new EffectApplier().Apply(target, Damage(15, 0, TrackedActorValue.ActionPoints)).Accepted);
        Assert.Equal(25, vitals.ActionPoints);
    }

    [Fact]
    public void ClearingDropsRunningEffectsSoTheyNeverLand()
    {
        var target = new FakeTarget();
        var applier = new EffectApplier();
        Assert.True(applier.Apply(target, Damage(10, 5)).Accepted);
        applier.Clear();
        applier.Tick(5);
        Assert.Equal(0, applier.Active);
        Assert.Empty(target.Calls);
    }

    [Fact]
    public void InstantRestoreRaisesHealthAndClampsAtTheMaximum()
    {
        var vitals = Vitals(50);
        var applier = new EffectApplier();
        Assert.True(applier.Apply(new PlayerVitalsTarget(vitals), Restore(20)).Accepted);
        Assert.Equal(70, vitals.Health);
        Assert.True(applier.Apply(new PlayerVitalsTarget(vitals), Restore(500)).Accepted);
        Assert.Equal(100, vitals.Health);
    }

    [Fact]
    public void RestoringAFullTargetReportsUnchanged()
    {
        var outcome = new EffectApplier().Apply(new PlayerVitalsTarget(Vitals()), Restore(5));
        Assert.Equal(new EffectOutcome(false, "target unchanged"), outcome);
    }

    [Fact]
    public void LethalDamageClampsAtZeroAndThePlayerTargetReadsDead()
    {
        var vitals = Vitals(30);
        var target = new PlayerVitalsTarget(vitals);
        Assert.True(new EffectApplier().Apply(target, Damage(500)).Accepted);
        Assert.Equal(0, vitals.Health);
        Assert.True(target.IsDead);
    }

    [Fact]
    public void ADeadTargetIsRefusedAndNothingIsChanged()
    {
        var target = new FakeTarget { Dead = true };
        var applier = new EffectApplier();
        Assert.Equal(new EffectOutcome(false, "target is dead"), applier.Apply(target, Damage(5)));
        Assert.Equal(new EffectOutcome(false, "target is dead"), applier.Apply(target, Damage(5, 3)));
        Assert.Empty(target.Calls);
        Assert.Equal(0, applier.Active);
    }

    [Theory]
    [InlineData("nan", "amount is not a positive number")]
    [InlineData("zero", "amount is not a positive number")]
    [InlineData("negative", "amount is not a positive number")]
    [InlineData("negativeDuration", "duration is not a non-negative number")]
    [InlineData("nanDuration", "duration is not a non-negative number")]
    [InlineData("untracked", "actor value not tracked")]
    [InlineData("noActorValue", "no actor value")]
    public void AnEffectOutsideTheAcceptedShapeIsRefusedWithAReasonAndChangesNothing(string shape, string reason)
    {
        var spec = shape switch
        {
            "nan" => Damage(double.NaN),
            "zero" => Damage(0),
            "negative" => Damage(-5),
            "negativeDuration" => Damage(5, -1),
            "nanDuration" => Damage(5, double.NaN),
            "untracked" => Damage(5, 0, TrackedActorValue.Rads),
            _ => Damage(5, 0, TrackedActorValue.None),
        };
        var target = new FakeTarget();
        var applier = new EffectApplier();
        Assert.Equal(new EffectOutcome(false, reason), applier.Apply(target, spec));
        Assert.Empty(target.Calls);
        Assert.Equal(0, applier.Active);
    }

    [Fact]
    public void ATargetThatRefusesTheChangeReportsUnchangedForAnInstantEffect()
    {
        var outcome = new EffectApplier().Apply(new FakeTarget(accepts: false), Damage(5));
        Assert.Equal(new EffectOutcome(false, "target unchanged"), outcome);
    }

    [Fact]
    public void ATimedEffectSpreadsItsTotalEvenlyAcrossTheDurationAndThenStops()
    {
        var vitals = Vitals();
        var applier = new EffectApplier();
        Assert.True(applier.Apply(new PlayerVitalsTarget(vitals), Damage(10, 5)).Accepted);
        Assert.Equal(100, vitals.Health);
        Assert.Equal(1, applier.Active);
        applier.Tick(2);
        Assert.Equal(96, vitals.Health, 9);
        applier.Tick(3);
        Assert.Equal(90, vitals.Health, 9);
        Assert.Equal(0, applier.Active);
        applier.Tick(10);
        Assert.Equal(90, vitals.Health, 9);
    }

    [Fact]
    public void UnevenAndOversizedTicksDeliverExactlyTheTotal()
    {
        var target = new FakeTarget();
        var applier = new EffectApplier();
        applier.Apply(target, Damage(7, 3));
        foreach (var seconds in new[] { 0.7, 0.7, 0.7, 0.7, 5.0, 4.0 }) applier.Tick(seconds);
        Assert.Equal(-7, target.Calls.Sum(call => call.Item2), 9);
        Assert.Equal(0, applier.Active);
    }

    [Fact]
    public void ATimedRestoreRaisesHealthOverTime()
    {
        var vitals = Vitals(40);
        var applier = new EffectApplier();
        applier.Apply(new PlayerVitalsTarget(vitals), Restore(30, 10));
        applier.Tick(5);
        Assert.Equal(55, vitals.Health, 9);
        applier.Tick(5);
        Assert.Equal(70, vitals.Health, 9);
    }

    [Fact]
    public void TimedEffectsStackAsIndependentRunningEffects()
    {
        var vitals = Vitals();
        var target = new PlayerVitalsTarget(vitals);
        var applier = new EffectApplier();
        applier.Apply(target, Damage(10, 2));
        applier.Apply(target, Damage(20, 4));
        Assert.Equal(2, applier.Active);
        applier.Tick(2);
        Assert.Equal(80, vitals.Health, 9);
        Assert.Equal(1, applier.Active);
        applier.Tick(2);
        Assert.Equal(70, vitals.Health, 9);
        Assert.Equal(0, applier.Active);
    }

    [Fact]
    public void ATimedEffectIsDroppedOnceItsTargetIsDeadAndTouchesItNoMore()
    {
        var target = new FakeTarget();
        var applier = new EffectApplier();
        applier.Apply(target, Damage(10, 10));
        applier.Tick(1);
        Assert.Single(target.Calls);
        target.Dead = true;
        applier.Tick(1);
        Assert.Single(target.Calls);
        Assert.Equal(0, applier.Active);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ATickWithoutAPositiveFiniteTimeAdvancesNothing(double seconds)
    {
        var target = new FakeTarget();
        var applier = new EffectApplier();
        applier.Apply(target, Damage(10, 5));
        applier.Tick(seconds);
        Assert.Empty(target.Calls);
        Assert.Equal(1, applier.Active);
    }

    [Fact]
    public void PlayerEffectsUpdateActionPointsAndRadiation()
    {
        var vitals = Vitals();
        var applier = new EffectApplier();
        Assert.True(applier.Apply(new PlayerVitalsTarget(vitals), Damage(15, 0, TrackedActorValue.ActionPoints)).Accepted);
        Assert.Equal(25, vitals.ActionPoints);
        Assert.True(applier.Apply(new PlayerVitalsTarget(vitals), Damage(5, 0, TrackedActorValue.Rads)).Accepted);
        Assert.Equal(5, vitals.Rads);
        Assert.True(applier.Apply(new PlayerVitalsTarget(vitals), Restore(3, 0, TrackedActorValue.Rads)).Accepted);
        Assert.Equal(2, vitals.Rads);
        Assert.Equal("actor value not tracked", applier.Apply(new PlayerVitalsTarget(vitals), Damage(5, 0, TrackedActorValue.Luck)).Reason);
    }
}

public class ExplosionDeliveryTests
{
    static ExplosionInfo Explosion(float damage = 300f, float force = 100f, float inner = 100f, float outer = 500f) =>
        new(new ExplosionBlast(damage, force), new ExplosionRadii(inner, outer));

    [Theory]
    [InlineData(0.0, 1.0)]
    [InlineData(50.0, 1.0)]
    [InlineData(100.0, 1.0)]
    [InlineData(300.0, 0.75)]
    [InlineData(400.0, 0.4375)]
    [InlineData(499.0, 0.00499375)]
    public void FalloffRunsQuadraticallyFromTheInnerToTheOuterRadius(double distance, double expected)
    {
        Assert.Equal(expected, ExplosionDelivery.FalloffAt(Explosion(), distance), 9);
    }

    [Theory]
    [InlineData(500.0)]
    [InlineData(900.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void OutsideTheOuterRadiusOrAnUnusableDistanceIsNoFalloff(double distance)
    {
        Assert.Equal(0.0, ExplosionDelivery.FalloffAt(Explosion(), distance));
    }

    [Fact]
    public void AnOuterRadiusInsideTheInnerRadiusReachesOnlyTheInnerRadius()
    {
        Assert.Equal(1.0, ExplosionDelivery.FalloffAt(Explosion(outer: 0f), 100));
        Assert.Equal(0.0, ExplosionDelivery.FalloffAt(Explosion(outer: 0f), 101));
        Assert.Equal(0.0, ExplosionDelivery.FalloffAt(Explosion(inner: 0f, outer: -5f), 1));
        Assert.Equal(0.0, ExplosionDelivery.FalloffAt(Explosion(outer: float.NaN), 0));
    }

    [Fact]
    public void ANegativeInnerRadiusIsTreatedAsTheCenter()
    {
        Assert.Equal(1.0, ExplosionDelivery.FalloffAt(Explosion(inner: -20f, outer: 100f), 0));
        Assert.Equal(0.75, ExplosionDelivery.FalloffAt(Explosion(inner: -20f, outer: 100f), 50), 9);
    }

    [Fact]
    public void TargetsAtOrBeyondTheOuterRadiusAreNotHit()
    {
        var targets = new List<ExplosionTarget> { new ExplosionTarget("edge", 500), new ExplosionTarget("far", 900), new ExplosionTarget("bad", double.NaN) };
        Assert.Empty(ExplosionDelivery.ResolveHits(Explosion(), targets));
    }

    [Fact]
    public void AnExplosionWithoutTargetsHitsNothing()
    {
        Assert.Empty(ExplosionDelivery.ResolveHits(Explosion(), []));
    }

    [Fact]
    public void AnUnarmoredHitCarriesTheScaledDamageForceAndEffect()
    {
        var hit = Assert.Single(ExplosionDelivery.ResolveHits(Explosion(), [new ExplosionTarget("near", 0)]));

        Assert.Equal("near", hit.TargetId);
        Assert.Equal(1.0, hit.Falloff);
        Assert.Equal(300.0, hit.MitigatedDamage, 9);
        Assert.Equal(100.0, hit.Force, 9);
        Assert.Equal(new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 300.0), hit.Effect);
    }

    [Fact]
    public void AHitCarriesTheMitigatedDamageOfItsOwnResistance()
    {
        var hits = ExplosionDelivery.ResolveHits(Explosion(), [new ExplosionTarget("bare", 300, 0), new ExplosionTarget("plated", 300, 400)], TestResistance.Every(TestResistance.Rule()));

        Assert.Equal(2, hits.Count);
        var bare = hits[0];
        var plated = hits[1];
        Assert.Equal(0.75, bare.Falloff, 9);
        Assert.Equal(225.0, bare.MitigatedDamage, 9);
        Assert.Equal(75.0, bare.Force, 9);
        Assert.Equal(new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 225.0), bare.Effect);
        Assert.Equal(0.75, plated.Falloff, 9);
        Assert.Equal(63.28125, plated.MitigatedDamage, 4);
        Assert.True(plated.MitigatedDamage < bare.MitigatedDamage);
        Assert.Equal(plated.MitigatedDamage, plated.Effect!.Amount, 12);
        Assert.Equal(75.0, plated.Force, 9);
    }

    [Fact]
    public void AHitThatTakesNoDamageCarriesNoEffect()
    {
        var hit = Assert.Single(ExplosionDelivery.ResolveHits(Explosion(damage: 0f), [new ExplosionTarget("near", 0)]));

        Assert.Equal(0.0, hit.MitigatedDamage);
        Assert.Null(hit.Effect);
        Assert.Equal(100.0, hit.Force, 9);
    }

    [Fact]
    public void AMineArmsOnlyAfterItsDelay()
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: 0.75, TriggerRadius: 2.0));

        Assert.False(mine.Advance(0.5, 100));
        Assert.False(mine.Armed);
        Assert.Equal(0.5, mine.ElapsedSeconds, 9);
        Assert.False(mine.Advance(0.25, 100));
        Assert.True(mine.Armed);
        Assert.False(mine.Detonated);
    }

    [Fact]
    public void AnArmedMineDetonatesOnceWhenATargetIsInsideItsRadius()
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: 0.75, TriggerRadius: 2.0));

        Assert.False(mine.Advance(1.0, 5.0));
        Assert.True(mine.Armed);
        Assert.False(mine.Detonated);
        Assert.True(mine.Advance(0.1, 2.0));
        Assert.True(mine.Detonated);
        Assert.False(mine.Advance(0.1, 0.0));
    }

    [Fact]
    public void AnUnarmedMineIgnoresATargetOnTopOfItThenDetonatesOnTheArmingTick()
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: 0.75, TriggerRadius: 2.0));

        Assert.False(mine.Advance(0.5, 0));
        Assert.False(mine.Detonated);
        Assert.True(mine.Advance(0.25, 0));
        Assert.True(mine.Armed);
        Assert.True(mine.Detonated);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1.0)]
    [InlineData(2.1)]
    public void AnArmedMineIgnoresAnUnusableOrDistantTarget(double distance)
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: 0.75, TriggerRadius: 2.0));

        Assert.False(mine.Advance(1.0, distance));
        Assert.True(mine.Armed);
        Assert.False(mine.Detonated);
    }

    [Fact]
    public void AnUnusableDeltaNeverArmsTheMine()
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: 0.75, TriggerRadius: 2.0));

        Assert.False(mine.Advance(double.NaN, 0));
        Assert.False(mine.Advance(-1, 0));
        Assert.False(mine.Advance(double.PositiveInfinity, 0));
        Assert.False(mine.Armed);
        Assert.Equal(0.0, mine.ElapsedSeconds);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1.0)]
    public void AnUnusableArmDelayArmsImmediately(double delay)
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: delay, TriggerRadius: 2.0));

        Assert.False(mine.Advance(0, 100));
        Assert.True(mine.Armed);
        Assert.False(mine.Detonated);
    }

    [Fact]
    public void AMineWithNoTriggerRadiusOnlySeesATargetAtItsCenter()
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: 0, TriggerRadius: -1));

        Assert.False(mine.Advance(0, 0.01));
        Assert.True(mine.Advance(0, 0));
        Assert.True(mine.Detonated);
    }

    [Fact]
    public void ADetonatedMineStaysDetonated()
    {
        var mine = new ProximityMineState(new ProximityMineConfig(ArmDelaySeconds: 0, TriggerRadius: 2.0));

        Assert.True(mine.Advance(0, 0));
        Assert.True(mine.Detonated);
        Assert.False(mine.Advance(1, 0));
    }
}

public class ExplosionRecordsTests
{
    const string Mine = "000E20:Test.esm";

    static FakeRecordReader Reader(string signature = "EXPL")
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Mine, signature, "BottleCapMineExplosion");
        record.Scalars["EXPL\\Damage"] = "300";
        record.Scalars["EXPL\\Force"] = "100";
        record.Scalars["EXPL\\InnerRadius"] = "100";
        record.Scalars["EXPL\\OuterRadius"] = "500";
        record.Scalars["EXPL\\Flags"] = "0";
        return reader;
    }

    [Fact]
    public void AReadableExplosionCarriesItsRawFields()
    {
        Assert.Equal(new ExplosionInfo(new ExplosionBlast(300f, 100f), new ExplosionRadii(100f, 500f), new ExplosionImageSpace()) { FlagMasks = ExplosionFlagNames.Masks() }, ExplosionRecords.Read(Reader(), Mine));
    }

    [Theory]
    [InlineData("EXPL\\Damage")]
    [InlineData("EXPL\\Force")]
    [InlineData("EXPL\\InnerRadius")]
    [InlineData("EXPL\\OuterRadius")]
    [InlineData("EXPL\\Flags")]
    public void AnUnreadableFieldMakesTheExplosionNull(string path)
    {
        var reader = Reader();
        reader.Records[Mine].Scalars[path] = null!;
        Assert.Null(ExplosionRecords.Read(reader, Mine));
    }

    [Theory]
    [InlineData("EXPL\\Damage", "lots")]
    [InlineData("EXPL\\OuterRadius", "NaN")]
    [InlineData("EXPL\\Flags", "-4")]
    public void ANonNumericOrNonFiniteFieldMakesTheExplosionNull(string path, string value)
    {
        var reader = Reader();
        reader.Records[Mine].Scalars[path] = value;
        Assert.Null(ExplosionRecords.Read(reader, Mine));
    }

    [Fact]
    public void ARecordOfAnotherSignatureIsNotAnExplosion()
    {
        Assert.Null(ExplosionRecords.Read(Reader(signature: "HAZD"), Mine));
    }

    [Fact]
    public void AnExplosionPlacesTheHazardItsLinkNamesOnlyWhenThatLinkIsAHazardRecord()
    {
        var reader = Reader();
        reader.Add("000E21:Test.esm", "HAZD");
        reader.Add("000E22:Test.esm", "STAT");
        var links = new Dictionary<string, string?> { [Mine] = "000E21:Test.esm", ["000E30:Test.esm"] = "000E22:Test.esm" };
        reader.Add("000E30:Test.esm", "EXPL");
        var asked = new List<string>();
        string? Link(string key) { asked.Add(key); return links.GetValueOrDefault(key); }

        Assert.Equal("000E21:Test.esm", ExplosionRecords.PlacedHazard(reader, Link, Mine));
        Assert.Null(ExplosionRecords.PlacedHazard(reader, Link, "000E30:Test.esm"));
        Assert.Null(ExplosionRecords.PlacedHazard(reader, Link, "000E21:Test.esm"));
        Assert.Null(ExplosionRecords.PlacedHazard(reader, Link, "000E99:Test.esm"));
        Assert.Equal(new[] { Mine, "000E30:Test.esm" }, asked);
    }

    [Fact]
    public void AnExplosionWithNoLinkPlacesNoHazard()
    {
        Assert.Null(ExplosionRecords.PlacedHazard(Reader(), _ => null, Mine));
    }
    [Fact]
    public void AnExplosionWithNoStaggerMagnitudeReadsAsZeroNotUnreadable()
    {
        Assert.Equal(0, ExplosionRecords.Read(Reader(), Mine)!.Blast.StaggerMagnitude);
    }

    [Theory]
    [InlineData("3", 3)]
    [InlineData("9", 4)]
    [InlineData("-2", 0)]
    [InlineData("lots", 0)]
    public void AnExplosionStaggerMagnitudeIsReadFromTheRecordAndClamped(string raw, int expected)
    {
        var reader = Reader();
        reader.Records[Mine].Scalars["EXPL\\StaggerMagnitude"] = raw;
        Assert.Equal(expected, ExplosionRecords.Read(reader, Mine)!.Blast.StaggerMagnitude);
    }

}

public class KnockbackRecordSettingsTests
{
    [Fact]
    public void KnockbackGmstsAreReadThroughTheSingleFloatPath()
    {
        var reader = new FakeRecordReader();
        var time = reader.Add("000010:Test.esm", "GMST", KnockbackSettings.TimeSetting);
        time.Scalars[GmstSettings.FloatPath] = "0.9";
        var force = reader.Add("000011:Test.esm", "GMST", KnockbackSettings.ForceMaxSetting);
        force.Scalars[GmstSettings.FloatPath] = "222";

        var settings = KnockbackRecordSettings.Read(reader);

        Assert.Equal(0.9, settings.TimeSeconds);
        Assert.Equal(222.0, settings.ForceMax);
    }

    [Fact]
    public void MissingKnockbackGmstsKeepTheDefaults()
    {
        var settings = KnockbackRecordSettings.Read(new FakeRecordReader());
        Assert.Equal(KnockbackSettings.Default.TimeSeconds, settings.TimeSeconds);
        Assert.Equal(KnockbackSettings.Default.ForceMax, settings.ForceMax);
    }
}

public class ProjectileAndThrowableTests
{
    const string Proj = "000E40:Test.esm", Expl = "000E41:Test.esm", Weap = "000E42:Test.esm";

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Expl, "EXPL", "GrenadeExplosion");
        var proj = reader.Add(Proj, "PROJ", "FragProjectile");
        proj.Scalars["PROJ\\Speed"] = "20";
        proj.Scalars["PROJ\\Gravity"] = "9.8";
        proj.Scalars["PROJ\\Range"] = "500";
        proj.Scalars["PROJ\\Timer"] = "3";
        proj.Scalars["PROJ\\Flags"] = ProjFlags(ProjectileFlagNames.Gravity, ProjectileFlagNames.Timer, ProjectileFlagNames.Explosive);
        proj.Scalars["PROJ\\Explosion"] = Expl;
        proj.Scalars["PROJ\\Model"] = "meshes\\grenade.nif";
        return reader;
    }

    static ProjectileInfo Info(bool timer = false) => new(null, new ProjectileMotion(20f, 9.8f, 500f, 0f), new ProjectilePayload(0f, 0f, 0f, 3f), new ProjectileMine(0u, 0u, Expl, null))
    {
        HasGravity = true,
        HasTimer = timer,
        HasExplosionFlag = true,
    };

    static string ProjFlags(params string[] names)
    {
        uint flags = 0;
        foreach (var name in names)
            flags |= ProjectileFlagNames.MaskOf(name);
        return flags.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void AReadableProjectileCarriesItsRadicleFields()
    {
        var info = ProjectileRecords.ReadThrowable(Reader(), Proj);
        Assert.NotNull(info);
        Assert.Equal(20 * WorldScale.Fo4ToGodot, info!.Speed, 5);
        Assert.Equal(9.8 * 9.81, info.Gravity, 4);
        Assert.Equal(500 * WorldScale.Fo4ToGodot, info.Range, 4);
        Assert.Equal(3, info.TimerSeconds);
        Assert.Equal(Expl, info.ExplosionKey);
        Assert.True(info.HasGravity);
        Assert.True(info.HasTimer);
        Assert.True(info.HasExplosion);
        Assert.False(info.IsMine);
    }

    [Fact]
    public void AProjectileWithWrongSignatureIsNull()
    {
        var reader = Reader();
        reader.Add(Proj, "WEAP");
        Assert.Null(ProjectileRecords.ReadThrowable(reader, Proj));
    }

    [Fact]
    public void WeaponInfoReadsItsProjectileLink()
    {
        var fields = new Dictionary<string, string> { ["WEAP\\AnimationType"] = "10", ["WEAP\\BaseDamage"] = "150" };
        var info = WeaponInfo.Read(p => fields.GetValueOrDefault(p), p => p == "WEAP\\OverrideProjectile" ? Proj : null);
        Assert.Equal(WeaponKind.Thrown, info.Kind);
        Assert.Equal(Proj, info.ProjectileKey);
    }

    [Fact]
    public void ThrowSolveHitsTheCrosshairTargetAtProjectileSpeed()
    {
        var info = Info();
        var solved = ThrowVelocity.Solve(Vector3.Zero, new Vector3(10, 0, 0), info);
        Assert.NotNull(solved);
        Assert.Equal(info.Speed, solved!.Velocity.Length(), 6);
        Assert.True(solved.Velocity.Y > 0);
        Assert.True(solved.Velocity.X > 0);
        var flight = new BallisticProjectile(Vector3.Zero, solved.Velocity, info);
        var closest = double.MaxValue;
        for (var i = 0; i < 400; i++)
        {
            flight.Advance(0.01);
            closest = Math.Min(closest, Vector3.Distance(flight.Position, new Vector3(10, 0, 0)));
            if (flight.Position.X > 10) break;
        }
        Assert.True(closest < 0.5);
    }

    [Fact]
    public void ThrowSolveWithoutGravityAimsStraightAtTheTarget()
    {
        var info = new ProjectileInfo(null, new ProjectileMotion(20f, 0f, 0f, 0f), new ProjectilePayload(0f, 0f, 0f, 0f), new ProjectileMine(0u, 0u, Expl, null)) { HasExplosionFlag = true };
        var solved = ThrowVelocity.Solve(Vector3.Zero, new Vector3(3, 4, 0), info);
        Assert.NotNull(solved);
        Assert.Equal(20, solved!.Velocity.Length(), 6);
        Assert.Equal(12, solved.Velocity.X, 4);
        Assert.Equal(16, solved.Velocity.Y, 4);
        Assert.Equal(0, solved.Velocity.Z, 4);
    }

    [Fact]
    public void ThrowSolveRefusesAnUnusableSpeedOrTarget()
    {
        Assert.Null(ThrowVelocity.Solve(Vector3.Zero, new Vector3(1, 0, 0), new ProjectileInfo(null, new ProjectileMotion(0f, 9.8f, 0f, 0f), new ProjectilePayload(0f, 0f, 0f, 0f), new ProjectileMine(0u, 0u, null, null))));
        Assert.Null(ThrowVelocity.Solve(Vector3.Zero, Vector3.Zero, Info()));
    }

    [Fact]
    public void BallisticFlightAppliesGravityAndTimer()
    {
        var flight = new BallisticProjectile(Vector3.Zero, new Vector3(10, 0, 0), Info(timer: true));
        var detonated = false;
        for (var i = 0; i < 40 && !detonated; i++) detonated = flight.Advance(0.1);
        Assert.True(detonated);
        Assert.True(flight.Velocity.Y < 0);
        Assert.True(flight.Position.X > 0);
    }

    [Fact]
    public void ImpactOnAnExplosiveProjectileDetonates()
    {
        var flight = new BallisticProjectile(Vector3.Zero, new Vector3(5, 0, 0), Info());
        Assert.True(flight.Impact());
        Assert.True(flight.Detonated);
        Assert.True(flight.Landed);
    }

    [Fact]
    public void TimedProjectileImpactDoesNotDetonateBeforeItsFuse()
    {
        var flight = new BallisticProjectile(Vector3.Zero, new Vector3(5, 0, 0), Info(timer: true));
        Assert.False(flight.Impact());
        Assert.False(flight.Detonated);
        Assert.True(flight.Landed);
        Assert.True(flight.AwaitingTimer);
        var detonated = false;
        for (var i = 0; i < 40 && !detonated; i++) detonated = flight.Advance(0.1);
        Assert.True(detonated);
        Assert.True(flight.Detonated);
    }

    [Fact]
    public void RangeExpiredExplosiveDetonates()
    {
        var info = new ProjectileInfo(null, new ProjectileMotion(10f, 0f, 1f, 0f), new ProjectilePayload(0f, 0f, 0f, 0f), new ProjectileMine(0u, 0u, Expl, null)) { HasExplosionFlag = true };
        var flight = new BallisticProjectile(Vector3.Zero, new Vector3(10, 0, 0), info);
        Assert.True(flight.Advance(0.2));
        Assert.True(flight.Detonated);
        Assert.True(flight.ExpiredByRange);
    }

    [Fact]
    public void APlacedMineArmsLandingAndProximityDetonates()
    {
        var info = new ProjectileInfo(null, new ProjectileMotion(0f, 0f, 0f, 0f), new ProjectilePayload(0f, 0f, 2.0f, 0f), new ProjectileMine(0u, 0u, Expl, null)) { IsMine = true, HasProximity = true, HasExplosionFlag = true, ArmDelaySeconds = 0.75 };
        var mine = new ProximityMineState(info.MineConfig);
        Assert.False(mine.Advance(0.5, 1.0));
        Assert.False(mine.Armed);
        Assert.True(mine.Advance(0.25, 1.0));
        Assert.True(mine.Detonated);
    }

    [Fact]
    public void AUsedMineCannotBeDisarmedTwiceAndNeverDetonatesAfterDisarm()
    {
        var info = new ProjectileInfo(null, new ProjectileMotion(0f, 0f, 0f, 0f), new ProjectilePayload(0f, 0f, 2.0f, 0f), new ProjectileMine(0u, 0u, Expl, null)) { IsMine = true, HasProximity = true, ArmDelaySeconds = 0.75 };
        var mine = new ProximityMineState(info.MineConfig);
        mine.Advance(0.75, 100);
        Assert.True(mine.Armed);
        Assert.True(mine.Disarm());
        Assert.False(mine.Disarm());
        Assert.False(mine.Advance(1, 0));
        Assert.False(mine.Detonated);
    }

    [Fact]
    public void MineFlagsFromTheProjectileRecordMarkPlacement()
    {
        var reader = Reader();
        var record = reader.Records[Proj];
        record.Scalars["PROJ\\Flags"] = ProjFlags(ProjectileFlagNames.Mine, ProjectileFlagNames.Proximity, ProjectileFlagNames.Explosive);
        record.Scalars["PROJ\\ProximityRadius"] = "2.5";
        record.Scalars["PROJ\\ArmDelay"] = "0.75";
        var info = ProjectileRecords.ReadThrowable(reader, Proj);
        Assert.NotNull(info);
        Assert.True(info!.IsMine);
        Assert.True(info.HasProximity);
        Assert.Equal(2.5 * WorldScale.Fo4ToGodot, info.TriggerRadius, 5);
        Assert.Equal(0.75, info.ArmDelaySeconds);
    }
}

public class HazardRecordsTests
{
    const string Hazard = "000E10:Test.esm", Spell = "000E11:Test.esm", Ench = "000E12:Test.esm";

    static FakeRecordReader Reader(string signature = "HAZD", string? spell = Spell)
    {
        var reader = new FakeRecordReader();
        reader.Add(Spell, "SPEL", "TrapOilFireHazard");
        reader.Add(Ench, "ENCH", "MirelurkAcid");
        var record = reader.Add(Hazard, signature, "TrapOilHazard01");
        record.Scalars["HAZD\\Radius"] = "4";
        record.Scalars["HAZD\\Lifetime"] = "9";
        record.Scalars["HAZD\\TargetInterval"] = "0.2";
        record.Scalars["HAZD\\Limit"] = "8";
        record.Scalars["HAZD\\Flags"] = "16";
        record.Scalars["HAZD\\Spell"] = spell!;
        return reader;
    }

    [Fact]
    public void AReadableHazardCarriesItsFieldsAndSpellKey()
    {
        var info = HazardRecords.Read(Reader(), Hazard);
        Assert.Equal(new HazardInfo(4f, 9f, 0.2f, 8, false, Spell), info);
    }

    [Fact]
    public void AHazardWhoseSpellLinkIsAnEnchantmentIsReadTheSameWay()
    {
        Assert.Equal(Ench, HazardRecords.Read(Reader(spell: Ench), Hazard)!.SpellKey);
    }

    [Fact]
    public void AHazardWithAnEmptySpellLinkIsReadableWithANullSpellKey()
    {
        var info = HazardRecords.Read(Reader(spell: string.Empty), Hazard);
        Assert.Equal(new HazardInfo(4f, 9f, 0.2f, 8, false, null), info);
    }

    [Fact]
    public void AHazardWhoseSpellRowIsNullKeepsASpelllessHazard()
    {
        var info = HazardRecords.Read(Reader(spell: null), Hazard);
        Assert.Equal(new HazardInfo(4f, 9f, 0.2f, 8, false, null), info);
    }

    [Theory]
    [InlineData("HAZD\\Radius")]
    [InlineData("HAZD\\Lifetime")]
    [InlineData("HAZD\\TargetInterval")]
    [InlineData("HAZD\\Limit")]
    [InlineData("HAZD\\Flags")]
    public void AnUnreadableFieldMakesTheHazardNull(string path)
    {
        var reader = Reader();
        reader.Records[Hazard].Scalars[path] = null!;
        Assert.Null(HazardRecords.Read(reader, Hazard));
    }

    [Theory]
    [InlineData("HAZD\\Radius", "soon")]
    [InlineData("HAZD\\TargetInterval", "NaN")]
    [InlineData("HAZD\\Lifetime", "Infinity")]
    [InlineData("HAZD\\Limit", "-1")]
    [InlineData("HAZD\\Flags", "1.5")]
    public void ANonNumericOrNonFiniteFieldMakesTheHazardNull(string path, string value)
    {
        var reader = Reader();
        reader.Records[Hazard].Scalars[path] = value;
        Assert.Null(HazardRecords.Read(reader, Hazard));
    }

    [Fact]
    public void ARecordOfAnotherSignatureIsNotAHazard()
    {
        Assert.Null(HazardRecords.Read(Reader(signature: "SPEL"), Hazard));
    }

    [Fact]
    public void AnUnknownKeyIsNotAHazard()
    {
        Assert.Null(HazardRecords.Read(Reader(), "000E99:Test.esm"));
    }
}

[Collection("PlayerHealth")]
public class PlayerHealthTests
{
    [Fact]
    public void NothingIsAttachedByDefaultSoThereIsNoTarget()
    {
        PlayerHealth.Detach();
        Assert.Null(PlayerHealth.Current);
        Assert.Null(PlayerHealth.Target);
    }

    [Fact]
    public void AnAttachedHolderGivesAnEffectTargetOverTheSameVitals()
    {
        try
        {
            var vitals = PlayerHealth.Attach(100, 80, 90, 40);
            Assert.Same(vitals, PlayerHealth.Current);
            Assert.True(new EffectApplier().Apply(PlayerHealth.Target!, new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 25)).Accepted);
            Assert.Equal(55, PlayerHealth.Current!.Health);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnUnprovenMaximumHealthLeavesTheHolderEmptyAndClearsAnEarlierOne(double max)
    {
        try
        {
            PlayerHealth.Attach(100, 100, 90, 40);
            Assert.Null(PlayerHealth.Attach(max, 50, 90, 40));
            Assert.Null(PlayerHealth.Current);
            Assert.Null(PlayerHealth.Target);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnUnprovenCurrentHealthLeavesTheHolderEmptyAndClearsAnEarlierOne(double health)
    {
        try
        {
            PlayerHealth.Attach(100, 100, 90, 40);
            Assert.Null(PlayerHealth.Attach(100, health, 90, 40));
            Assert.Null(PlayerHealth.Current);
            Assert.Null(PlayerHealth.Target);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void DetachClearsTheHolder()
    {
        PlayerHealth.Attach(100, 100, 90, 40);
        PlayerHealth.Detach();
        Assert.Null(PlayerHealth.Target);
    }

    [Fact]
    public void TheHolderTargetMitigatesByItsResistanceAndCurveAndDetachResetsThem()
    {
        var previous = PlayerHealth.MitigationSettingsSource;
        var rule = TestResistance.Rule();
        try
        {
            PlayerHealth.Detach();
            PlayerHealth.MitigationSettingsSource = () => TestResistance.Every(rule);
            PlayerHealth.Attach(200, 200, 90, 40);
            PlayerHealth.DamageResistance = 100;
            Assert.True(new EffectApplier().Apply(PlayerHealth.Target!, new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 100)).Accepted);
            Assert.Equal(150, PlayerHealth.Current!.Health);
            rule = TestResistance.Rule(0.25f);
            Assert.True(new EffectApplier().Apply(PlayerHealth.Target!, new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 100)).Accepted);
            Assert.Equal(125, PlayerHealth.Current!.Health);
        }
        finally
        {
            PlayerHealth.Detach();
            PlayerHealth.MitigationSettingsSource = previous;
        }
        Assert.Equal(0, PlayerHealth.DamageResistance);
        Assert.Equal(PlayerVitalsCurve.Default, PlayerHealth.VitalsCurve);
    }

    [Fact]
    public void AConfiguredVitalsCurveMovesTheDerivedMaximaAndDetachRestoresTheDefault()
    {
        try
        {
            PlayerHealth.Detach();
            PlayerHealth.VitalsCurve = new PlayerVitalsCurve(100, 10, 5, 1, 70, 15);
            Assert.Equal(230, PlayerHealth.MaxHealthFor(10, 3));
            Assert.Equal(190, PlayerHealth.MaxActionPointsFor(8));
            var vitals = PlayerHealth.EnsureFrom(Stored(new() { ["Health"] = 150, ["ActionPoints"] = 100, ["Endurance"] = 10, ["Agility"] = 8 }), 3)!;
            Assert.Equal((230d, 230d, 190d, 190d), (vitals.MaxHealth, vitals.Health, vitals.MaxActionPoints, vitals.ActionPoints));
        }
        finally { PlayerHealth.Detach(); }
        Assert.Equal(PlayerVitalsCurve.Default, PlayerHealth.VitalsCurve);
        Assert.Equal(145, PlayerHealth.MaxHealthFor(10, 3));
    }

    sealed class HealthModifier : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => new(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health);
    }

    static Func<string, double?> Stored(Dictionary<string, double> values, List<string>? asked = null) => name =>
    {
        asked?.Add(name);
        return values.TryGetValue(name, out var value) ? value : null;
    };

    [Fact]
    public void EnsureFromTakesTheMaximaFromTheStoredRecordValuesAndStartsFull()
    {
        PlayerHealth.Detach();
        try
        {
            var asked = new List<string>();
            var vitals = PlayerHealth.EnsureFrom(Stored(new() { ["Health"] = 150, ["ActionPoints"] = 100 }, asked));
            Assert.Equal(new[] { "Health", "ActionPoints", "Endurance", "Agility", "RadResistExposure", "RadResistIngestion", "Rads" }, asked);
            Assert.Equal((150d, 150d, 100d, 100d), (vitals!.MaxHealth, vitals.Health, vitals.MaxActionPoints, vitals.ActionPoints));
            vitals.AddHealth(-100);
            Assert.True(VitalsEffects.Apply(vitals, [new ConsumableEffect("fx", 80, 0, false)], new HealthModifier()));
            Assert.Equal(130, vitals.Health);
            VitalsEffects.Apply(vitals, [new ConsumableEffect("fx", 80, 0, false)], new HealthModifier());
            Assert.Equal(150, vitals.Health);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void EnsureFromKeepsAnAttachedStoreInsteadOfRefillingIt()
    {
        PlayerHealth.Detach();
        try
        {
            var first = PlayerHealth.EnsureFrom(Stored(new() { ["Health"] = 150, ["ActionPoints"] = 100 }))!;
            first.AddHealth(-60);
            var again = PlayerHealth.EnsureFrom(_ => throw new InvalidOperationException("the record must not be read again"));
            Assert.Same(first, again);
            Assert.Equal(90, PlayerHealth.Current!.Health);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void ChangedEnduranceAndAgilityMoveTheMaximaAndKeepTheDamageTaken()
    {
        PlayerHealth.Detach();
        try
        {
            var stats = new Dictionary<string, double> { ["Health"] = 90, ["ActionPoints"] = 70, ["Endurance"] = 1, ["Agility"] = 1 };
            var vitals = PlayerHealth.EnsureFrom(Stored(stats))!;
            vitals.AddHealth(-30);
            stats["Endurance"] = 6;
            stats["Agility"] = 4;
            PlayerHealth.Rederive(Stored(stats));
            Assert.Equal((110d, 80d, 100d, 100d), (vitals.MaxHealth, vitals.Health, vitals.MaxActionPoints, vitals.ActionPoints));
            PlayerHealth.ApplySnapshot(vitals.Capture() with { BaseMaxHealth = 85, Health = 85 });
            PlayerHealth.Rederive(Stored(stats));
            Assert.Equal((110d, 110d), (vitals.MaxHealth, vitals.Health));
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void RederivingForALevelOrALowerEnduranceKeepsTheLivingAboveZeroAndTheDeadAtZero()
    {
        PlayerHealth.Detach();
        try
        {
            var stats = new Dictionary<string, double> { ["Health"] = 110, ["ActionPoints"] = 100, ["Endurance"] = 6, ["Agility"] = 4 };
            var vitals = PlayerHealth.EnsureFrom(Stored(stats))!;
            Assert.Equal((110d, 110d), (vitals.MaxHealth, vitals.Health));

            PlayerHealth.Rederive(Stored(stats), level: 3);
            Assert.Equal((121d, 121d), (vitals.MaxHealth, vitals.Health));

            vitals.AddHealth(-100);
            stats["Endurance"] = 1;
            stats["Agility"] = 1;
            PlayerHealth.Rederive(Stored(stats), level: 3);
            Assert.Equal((91d, 1d, 70d, 70d), (vitals.MaxHealth, vitals.Health, vitals.MaxActionPoints, vitals.ActionPoints));

            vitals.AddHealth(-50);
            Assert.Equal(0d, vitals.Health);
            stats["Endurance"] = 6;
            PlayerHealth.Rederive(Stored(stats), level: 3);
            Assert.Equal((121d, 0d), (vitals.MaxHealth, vitals.Health));
        }
        finally { PlayerHealth.Detach(); }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, -5)]
    public void EnsureFromAttachesNothingWhenHealthIsNotStoredAsAPositiveValue(bool stored, double health)
    {
        PlayerHealth.Detach();
        try
        {
            var values = new Dictionary<string, double> { ["ActionPoints"] = 100 };
            if (stored) values["Health"] = health;
            Assert.Null(PlayerHealth.EnsureFrom(Stored(values)));
            Assert.Null(PlayerHealth.Current);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void EnsureFromReadsAMissingActionPointValueAsZero()
    {
        PlayerHealth.Detach();
        try
        {
            var vitals = PlayerHealth.EnsureFrom(Stored(new() { ["Health"] = 150 }))!;
            Assert.Equal((0d, 0d), (vitals.MaxActionPoints, vitals.ActionPoints));
        }
        finally { PlayerHealth.Detach(); }
    }

    [Theory]
    [InlineData(1, 70)]
    [InlineData(8, 140)]
    [InlineData(10, 160)]
    public void MaximumActionPointsAreSixtyPlusTenPerAgility(double agility, double expected) =>
        Assert.Equal(expected, PlayerHealth.MaxActionPointsFor(agility));

    [Theory]
    [InlineData(1, 1, 85)]
    [InlineData(1, 2, 88)]
    [InlineData(10, 1, 130)]
    [InlineData(10, 2, 137.5)]
    [InlineData(10, 101, 880)]
    [InlineData(5, 0, 105)]
    public void MaximumHealthFollowsTheEnduranceAndLevelFormulaFromLevelOne(double endurance, int level, double expected) =>
        Assert.Equal(expected, PlayerHealth.MaxHealthFor(endurance, level));

    [Fact]
    public void EnsureFromDerivesTheMaximaFromStoredEnduranceAndAgilityAtTheGivenLevel()
    {
        PlayerHealth.Detach();
        try
        {
            var asked = new List<string>();
            var vitals = PlayerHealth.EnsureFrom(Stored(new() { ["Health"] = 150, ["ActionPoints"] = 100, ["Endurance"] = 10, ["Agility"] = 8 }, asked), 3);
            Assert.Equal(new[] { "Health", "ActionPoints", "Endurance", "Agility", "RadResistExposure", "RadResistIngestion", "Rads" }, asked);
            Assert.Equal((145d, 145d, 140d, 140d), (vitals!.MaxHealth, vitals.Health, vitals.MaxActionPoints, vitals.ActionPoints));
        }
        finally { PlayerHealth.Detach(); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(double.NaN)]
    public void EnsureFromFallsBackToTheStoredHealthAndActionPointsWhenTheSpecialValueIsNotAPositiveNumber(double special)
    {
        PlayerHealth.Detach();
        try
        {
            var vitals = PlayerHealth.EnsureFrom(Stored(new() { ["Health"] = 150, ["ActionPoints"] = 100, ["Endurance"] = special, ["Agility"] = special }))!;
            Assert.Equal((150d, 100d), (vitals.MaxHealth, vitals.MaxActionPoints));
        }
        finally { PlayerHealth.Detach(); }
    }
}

[Collection("PlayerHealth")]
public class PlayerVitalsSaveTests
{
    private static IReadOnlyDictionary<string, byte[]> Json(string json) =>
        new Dictionary<string, byte[]> { [PlayerVitalsSave.SectionName] = Encoding.UTF8.GetBytes(json) };

    [Fact]
    public void Vitals_and_limbs_survive_a_save_and_load()
    {
        var vitals = new PlayerVitals(100, 100, 90, 90);
        vitals.AddHealth(-60);
        vitals.AddRads(25);
        vitals.QueueHeal(30, 10);
        vitals.AddBuff(TrackedActorValue.Health, 20, 60);
        var limbs = new PlayerLimbs();
        limbs.Set(LimbKind.LeftLeg, 0, true);
        limbs.Set(LimbKind.Head, 0.5);

        var read = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), limbs));

        var fresh = new PlayerVitals(100, 100, 90, 90);
        var freshLimbs = new PlayerLimbs();
        PlayerVitalsSave.Apply(read, fresh, freshLimbs);
        Assert.Equal(vitals.Health, fresh.Health);
        Assert.Equal(25, fresh.Rads);
        Assert.Equal(30, fresh.PendingHealth, 6);
        Assert.Equal(vitals.MaxHealth, fresh.MaxHealth, 6);
        Assert.True(freshLimbs.Get(LimbKind.LeftLeg)!.Crippled);
        Assert.Equal(0.5, freshLimbs.Get(LimbKind.Head)!.Fraction);
        Assert.Null(freshLimbs.Get(LimbKind.RightArm));
    }

    [Fact]
    public void A_detached_player_keeps_loaded_vitals_through_an_immediate_resave_and_attach()
    {
        PlayerHealth.Detach();
        try
        {
            var original = new PlayerVitals(180, 150, 120, 70);
            original.AddRads(25);
            original.QueueHeal(20, 10);
            var loaded = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(original.Capture(), new PlayerLimbs()));
            PlayerHealth.ApplySnapshot(loaded!.Vitals);
            var carried = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(PlayerHealth.Snapshot, new PlayerLimbs()));
            Assert.Equal(150, carried!.Vitals!.Health);
            var attached = PlayerHealth.Attach(100, 100, 90, 90)!;
            Assert.Equal(180, attached.MaxHealth);
            Assert.Equal(150, attached.Health);
            Assert.Equal(70, attached.ActionPoints);
            Assert.Equal(20, attached.PendingHealth, 6);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Pending_saved_health_can_attach_when_the_current_record_has_no_valid_health(double? recordHealth)
    {
        PlayerHealth.Detach();
        try
        {
            var saved = new PlayerVitals(180, 150, 120, 70);
            PlayerHealth.ApplySnapshot(saved.Capture());
            var attached = PlayerHealth.EnsureFrom(_ => recordHealth);
            Assert.NotNull(attached);
            Assert.Equal(150, attached.Health);
            Assert.Equal(180, attached.MaxHealth);
            Assert.Equal(70, attached.ActionPoints);
            PlayerHealth.Detach();
            saved.AddHealth(-150);
            PlayerHealth.ApplySnapshot(saved.Capture());
            var dead = PlayerHealth.EnsureFrom(_ => recordHealth);
            Assert.NotNull(dead);
            Assert.Equal(0, dead.Health);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void Loading_a_legacy_save_recomputes_the_attached_players_maximum_for_the_loaded_level()
    {
        PlayerHealth.Detach();
        try
        {
            double? Record(string key) => key switch { "Health" => 100, "ActionPoints" => 90, "Endurance" => 4, "Agility" => 3, _ => null };
            var live = PlayerHealth.EnsureFrom(Record, 1)!;
            live.Restore(new VitalsSnapshot(180, 120, 150, 70, 0, [], []));
            PlayerHealth.ApplySnapshot(null, 2);
            Assert.Same(live, PlayerHealth.Current);
            Assert.Equal(PlayerHealth.MaxHealthFor(4, 2), live.MaxHealth);
            Assert.Equal(live.MaxHealth, live.Health);
            Assert.Equal(PlayerHealth.MaxActionPointsFor(3), live.MaxActionPoints);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void Replacing_an_attached_players_save_restores_the_saved_maximum_and_zero_health()
    {
        var saved = new PlayerVitals(180, 1, 120, 70);
        saved.AddHealth(-1);
        var live = new PlayerVitals(100, 60, 90, 90);
        live.Restore(saved.Capture());
        Assert.Equal(180, live.MaxHealth);
        Assert.Equal(0, live.Health);
        Assert.Equal(120, live.MaxActionPoints);
    }

    [Fact]
    public void Loading_over_a_damaged_player_replaces_the_live_values()
    {
        var saved = new PlayerVitals(100, 90, 90, 90);
        var read = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(saved.Capture(), new PlayerLimbs()));
        var live = new PlayerVitals(100, 10, 90, 5);
        live.AddRads(300);
        live.QueueRads(-50, 10);
        var liveLimbs = new PlayerLimbs();
        liveLimbs.Set(LimbKind.RightArm, 0, true);
        PlayerVitalsSave.Apply(read, live, liveLimbs);
        Assert.Equal(90, live.Health);
        Assert.Equal(90, live.ActionPoints);
        Assert.Equal(0, live.Rads);
        Assert.Equal(0, live.PendingRads);
        Assert.Null(liveLimbs.Get(LimbKind.RightArm));
    }

    [Fact]
    public void A_save_with_no_vitals_section_puts_the_live_player_back_to_full()
    {
        Assert.Null(PlayerVitalsSave.Read(new Dictionary<string, byte[]>()));
        var live = new PlayerVitals(100, 10, 90, 5);
        live.AddRads(300);
        var liveLimbs = new PlayerLimbs();
        liveLimbs.Set(LimbKind.Head, 0.1);
        PlayerVitalsSave.Apply(null, live, liveLimbs);
        Assert.Equal(100, live.Health);
        Assert.Equal(90, live.ActionPoints);
        Assert.Equal(0, live.Rads);
        Assert.Null(liveLimbs.Get(LimbKind.Head));
    }

    [Fact]
    public void Limbs_load_even_when_no_player_is_attached()
    {
        var limbs = new PlayerLimbs();
        PlayerVitalsSave.Apply(new VitalsSave(null, new Dictionary<LimbKind, LimbCondition> { [LimbKind.Head] = new(0.25) }), null, limbs);
        Assert.Equal(0.25, limbs.Get(LimbKind.Head)!.Fraction);
    }

    [Fact]
    public void BptdRulesScaleLimbDamageByMultiplierOverHealthShare()
    {
        var limbs = new PlayerLimbs();
        limbs.SetRule(LimbKind.Head, new LimbRule(1.5, 0.5));

        Assert.False(limbs.ApplyDamage(LimbKind.Head, 0.1));

        Assert.Equal(0.7, limbs.Get(LimbKind.Head)!.Fraction, 3);
        Assert.False(limbs.IsCrippled(LimbKind.Head));
    }

    [Fact]
    public void APartFallsToTheCrippleLimitAndStaysThere()
    {
        var limbs = new PlayerLimbs { CrippleFraction = 0.2 };
        limbs.SetRule(LimbKind.LeftLeg, new LimbRule(1, 0.5));

        Assert.True(limbs.ApplyDamage(LimbKind.LeftLeg, 0.5));
        Assert.True(limbs.IsCrippled(LimbKind.LeftLeg));
        Assert.False(limbs.ApplyDamage(LimbKind.LeftLeg, 0.5));
        Assert.Equal(1, limbs.CrippledCount);
    }

    [Fact]
    public void HealingAboveTheLimitUncripplesThePart()
    {
        var limbs = new PlayerLimbs { CrippleFraction = 0.2 };
        limbs.Set(LimbKind.RightArm, 0.1);

        Assert.False(limbs.Heal(LimbKind.RightArm, 0.05));
        Assert.True(limbs.Heal(LimbKind.RightArm, 0.1));
        Assert.False(limbs.IsCrippled(LimbKind.RightArm));
    }

    [Fact]
    public void DamageLimbMirrorsTheHitIntoOverallHealth()
    {
        var vitals = new PlayerVitals(100, 100, 90, 90);
        var limbs = new PlayerLimbs();
        limbs.SetRule(LimbKind.Head, new LimbRule(1, 0.5));

        Assert.False(vitals.DamageLimb(LimbKind.Head, 10, limbs));

        Assert.Equal(90, vitals.Health);
        Assert.Equal(0.8, limbs.Get(LimbKind.Head)!.Fraction, 3);
    }

    [Fact]
    public void UntargetedSpreadDamageIsRefusedUnderGodMode()
    {
        var limbs = new PlayerLimbs();
        var vitals = new PlayerVitals(100, 100, 90, 90);
        var target = new PlayerVitalsTarget(vitals, limbs);
        limbs.Set(LimbKind.Head, 1);
        limbs.Set(LimbKind.LeftLeg, 1);
        var wasGodMode = PlayerHealth.GodMode;
        try
        {
            PlayerHealth.GodMode = true;

            Assert.False(target.Change("Health", -10));
            Assert.Equal(100, vitals.Health);
            Assert.Equal(1, limbs.Get(LimbKind.Head)!.Fraction, 3);
            Assert.Equal(1, limbs.Get(LimbKind.LeftLeg)!.Fraction, 3);
        }
        finally { PlayerHealth.GodMode = wasGodMode; }
    }

    [Fact]
    public void UntargetedSpreadDamageIsRefusedWhenDead()
    {
        var limbs = new PlayerLimbs();
        var vitals = new PlayerVitals(100, 0, 90, 90);
        var target = new PlayerVitalsTarget(vitals, limbs);
        limbs.Set(LimbKind.Head, 1);

        Assert.False(target.Change("Health", -10));
        Assert.Equal(1, limbs.Get(LimbKind.Head)!.Fraction, 3);
    }

    [Fact]
    public void UntargetedEffectDamageSparesLimbs()
    {
        var limbs = new PlayerLimbs();
        var vitals = new PlayerVitals(100, 100, 90, 90);
        var target = new PlayerVitalsTarget(vitals, limbs);
        limbs.Set(LimbKind.LeftLeg, 1);

        Assert.True(target.Change("Health", -10));

        Assert.Equal(90, vitals.Health);
        Assert.Equal(1, limbs.Get(LimbKind.LeftLeg)!.Fraction, 3);
        Assert.Null(limbs.Get(LimbKind.Head));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":2,\"version\":2,\"limbs\":[]}")]
    [InlineData("[]")]
    [InlineData("{\"version\":4,\"limbs\":[]}")]
    [InlineData("{\"version\":1,\"limbs\":[]}")]
    [InlineData("{\"version\":2}")]
    [InlineData("{\"version\":2,\"baseMaxHealth\":100,\"limbs\":[]}")]
    [InlineData("{\"version\":2,\"limbs\":[{\"limb\":\"Tail\",\"fraction\":1}]}")]
    [InlineData("{\"version\":2,\"limbs\":[{\"limb\":\"Head\",\"fraction\":\"x\"}]}")]
    [InlineData("{\"version\":2,\"baseMaxHealth\":100,\"baseMaxActionPoints\":90,\"health\":1,\"actionPoints\":1,\"rads\":0,\"buffs\":[],\"addictions\":[],\"limbs\":[]}")]
    [InlineData("{\"version\":2,\"baseMaxHealth\":100,\"baseMaxActionPoints\":90,\"health\":1,\"actionPoints\":1,\"rads\":0,\"heals\":[{\"rate\":1,\"left\":1,\"target\":\"Nope\"}],\"buffs\":[],\"limbs\":[]}")]
    public void A_malformed_section_is_refused_as_a_format_error(string json) =>
        Assert.Throws<FormatException>(() => PlayerVitalsSave.Read(Json(json)));

    [Fact]
    public void Controller_action_points_and_recovery_delay_round_trip()
    {
        var saved = new ControllerActionSnapshot(35, 0.75f, true);
        var loaded = ControllerActionSave.Read(ControllerActionSave.Sections(saved));
        Assert.Equal(saved, loaded);
    }

    [Theory]
    [InlineData("{\"version\":1,\"actionPoints\":-1,\"recoveryDelay\":0,\"exhausted\":false}")]
    [InlineData("{\"version\":1,\"actionPoints\":2,\"recoveryDelay\":-1,\"exhausted\":false}")]
    [InlineData("{\"version\":1,\"version\":1,\"actionPoints\":1,\"recoveryDelay\":0,\"exhausted\":false}")]
    public void Malformed_controller_action_state_is_refused(string json) =>
        Assert.Throws<FormatException>(() => ControllerActionSave.Read(new Dictionary<string, byte[]>
        {
            [ControllerActionSave.SectionName] = Encoding.UTF8.GetBytes(json),
        }));

    [Fact]
    public void Addiction_and_withdrawal_survive_a_save()
    {
        var vitals = new PlayerVitals(100, 100, 90, 90);
        var chem = new ChemDefinition("000051:Test.esm", "000060:Test.esm", 0.1,
            [new ChemWithdrawal("000060:Test.esm", "Strength", -1)]);
        vitals.AddBuffAsChem("Luck", 2, 300, chem.ChemId, chem.GroupKey, chem.ChemId, chem.GroupKey);
        Assert.True(vitals.Addiction.RollAddiction(chem, 0.05));
        vitals.SetWithdrawalDebuffs(chem.GroupKey, chem.Withdrawal);
        var read = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()));
        var fresh = new PlayerVitals(100, 100, 90, 90);
        PlayerVitalsSave.Apply(read, fresh, new PlayerLimbs());
        Assert.Single(fresh.Addictions);
        Assert.Equal(AddictionPhase.Buffed, fresh.Addictions[0].Phase);
        fresh.Tick(301);
        Assert.True(fresh.IsWithdrawing("000060:Test.esm"));
        Assert.Equal(-1, fresh.Buff("Strength"));
    }

    [Fact]
    public void A_buffed_addiction_whose_buffs_did_not_survive_the_save_withdraws_on_load()
    {
        var vitals = new PlayerVitals(100, 100, 90, 90);
        vitals.Restore(new VitalsSnapshot(100, 90, 100, 90, 0, [], [],
            [new AddictionState("000051:Test.esm", "000060:Test.esm", AddictionPhase.Buffed)],
            [new ChemWithdrawal("000060:Test.esm", "Strength", -1)]));
        Assert.True(vitals.IsWithdrawing("000060:Test.esm"));
        Assert.Equal(-1, vitals.Buff("Strength"));
    }

    [Fact]
    public void Restoring_drops_rows_that_cannot_run_and_clamps_to_the_maxima()
    {
        var snapshot = new VitalsSnapshot(100, 90, 500, 500, -4, [new PendingHeal(1, 0, Vital.Health), new PendingHeal(double.NaN, 5, Vital.Health), new PendingHeal(-1, 5, Vital.Health)], [new ActiveBuff(TrackedActorValue.Health, 10, 0), new ActiveBuff(TrackedActorValue.None, 10, 5)]);
        var live = new PlayerVitals(100, 100, 90, 90);
        live.Restore(snapshot);
        Assert.Equal(100, live.Health);
        Assert.Equal(90, live.ActionPoints);
        Assert.Equal(0, live.Rads);
        Assert.Equal(0, live.PendingHealth);
        Assert.Equal(0, live.Buff(TrackedActorValue.Health));
    }
}

[Collection("PlayerHealth")]
public class PlayerVitalsTests : IDisposable
{
    public void Dispose() => MagicEffectArchetypes.Schema = null;
    const string HealthAv = "000010:Test.esm", ApAv = "000011:Test.esm", RadsAv = "000012:Test.esm", Heal = "000020:Test.esm", Regen = "000021:Test.esm", Poison = "000022:Test.esm", Stim = "000023:Test.esm", Rads = "000024:Test.esm", Burst = "000025:Test.esm", Peak = "000027:Test.esm", Missing = "000026:Test.esm", Tonic = "000030:Test.esm", Mixed = "000031:Test.esm", Slow = "000032:Test.esm", Stimpak = "000033:Test.esm", StimHostile = "000034:Test.esm", VanillaFood = "00002B:Test.esm", VanillaRegen = "00002C:Test.esm", RecoverHeal = "00002D:Test.esm", StimDfob = "000040:Test.esm", RadAwayDfob = "000041:Test.esm", StrengthAv = "000067:Test.esm", EnduranceAv = "000068:Test.esm", LuckAv = "000013:Test.esm", OtherAv = "000028:Test.esm", RadsCompanion = "000029:Test.esm", RadsDetrimental = "00002A:Test.esm", BuffLuck = "00002E:Test.esm", BuffLuckDetrimental = "00002F:Test.esm", BuffHealthDetrimental = "000035:Test.esm", BuffHostile = "000036:Test.esm", BuffRads = "000037:Test.esm", BuffAp = "000038:Test.esm", Conditioned = "000039:Test.esm", RadX = "000070:Test.esm", FortifyIngest = "000071:Test.esm", RadAway = "000050:Test.esm", Buffout = "000051:Test.esm", Cure = "00003A:Test.esm", BuffoutSpell = "000060:Test.esm", ReduceStr = "000061:Test.esm", ReduceEnd = "000062:Test.esm", ScriptFx = "000063:Test.esm", CountFx = "000064:Test.esm", AddictionCountAv = "000065:Test.esm", StimpakAv = "000066:Test.esm", RadResistExposureAv = "000072:Test.esm", RadResistIngestionAv = "000073:Test.esm";

    static FakeRecordReader Reader()
    {
        MagicEffectArchetypes.Schema = RadiationTestArchetypeSchema.Instance;
        var reader = new FakeRecordReader();
        reader.Add(HealthAv, "AVIF", "Health");
        reader.Add(ApAv, "AVIF", "ActionPoints");
        reader.Add(RadsAv, "AVIF", "Rads");
        reader.Add(LuckAv, "AVIF", "Luck");
        Mgef(reader, Heal, MagicEffectKind.ValueModifier, 0, HealthAv);
        Mgef(reader, Regen, MagicEffectKind.ValueModifier, 0, ApAv);
        Mgef(reader, Poison, MagicEffectKind.ValueModifier, 4, HealthAv);
        Mgef(reader, Peak, MagicEffectKind.PeakValueModifier, 0, HealthAv);
        Mgef(reader, Stim, MagicEffectKind.Stimpak, 0, null);
        Mgef(reader, StimHostile, MagicEffectKind.Stimpak, 1, null);
        Mgef(reader, Rads, MagicEffectKind.ValueModifier, 0, RadsAv);
        Mgef(reader, Burst, MagicEffectKind.ValueModifier, 1, HealthAv);
        Mgef(reader, VanillaFood, MagicEffectKind.ValueModifier, 0x380800, HealthAv);
        Mgef(reader, VanillaRegen, MagicEffectKind.ValueModifier, 0x200800, ApAv);
        Mgef(reader, RecoverHeal, MagicEffectKind.ValueModifier, 0x2, HealthAv);
        Mgef(reader, OtherAv, MagicEffectKind.ValueModifier, 0, LuckAv);
        Mgef(reader, RadsCompanion, MagicEffectKind.ValueModifier, 0, RadsAv, 2);
        Mgef(reader, RadsDetrimental, MagicEffectKind.ValueModifier, 0x4000804, RadsAv);
        Mgef(reader, BuffLuck, MagicEffectKind.PeakValueModifier, 0, LuckAv);
        Mgef(reader, BuffLuckDetrimental, MagicEffectKind.PeakValueModifier, 0x4, LuckAv);
        Mgef(reader, BuffHealthDetrimental, MagicEffectKind.PeakValueModifier, 0x4, HealthAv);
        Mgef(reader, BuffHostile, MagicEffectKind.PeakValueModifier, 0x1, LuckAv);
        Mgef(reader, BuffRads, MagicEffectKind.PeakValueModifier, 0, RadsAv);
        Mgef(reader, BuffAp, MagicEffectKind.PeakValueModifier, 0x800, ApAv);
        Mgef(reader, Conditioned, MagicEffectKind.PeakValueModifier, 0, LuckAv, 1);
        Mgef(reader, Cure, MagicEffectKind.CureAddiction, 0x800, null);
        reader.Add(StrengthAv, "AVIF", "Strength");
        reader.Add(EnduranceAv, "AVIF", "Endurance");
        Mgef(reader, ReduceStr, MagicEffectKind.PeakValueModifier, 0xa06, StrengthAv);
        Mgef(reader, ReduceEnd, MagicEffectKind.PeakValueModifier, 0xa06, EnduranceAv);
        Mgef(reader, ScriptFx, MagicEffectKind.Other, 0, null);
        reader.Add(AddictionCountAv, "AVIF", "AddictionCount");
        Mgef(reader, CountFx, MagicEffectKind.ValueModifier, 0x8a02, AddictionCountAv);
        reader.Add(RadResistExposureAv, "AVIF", "RadResistExposure");
        reader.Add(RadResistIngestionAv, "AVIF", "RadResistIngestion");
        Mgef(reader, RadX, MagicEffectKind.Fortify, 0x902, RadResistExposureAv);
        Mgef(reader, FortifyIngest, MagicEffectKind.PeakValueModifier, 0x802, RadResistIngestionAv);
        return reader;
    }

    static void Mgef(FakeRecordReader reader, string id, MagicEffectKind archetype, uint flags, string? actorValue, int conditions = 0)
    {
        var record = reader.Add(id, "MGEF", "mg_" + id);
        record.Conditions = conditions;
        record.Scalars["MGEF\\Archetype"] = CodeOf(archetype);
        record.Scalars["MGEF\\Flags"] = flags.ToString();
        if (actorValue is not null) record.Links["AVIF"] = [actorValue];
    }

    static string CodeOf(MagicEffectKind kind) => kind switch
    {
        MagicEffectKind.ValueModifier => "0",
        MagicEffectKind.CureAddiction => "28",
        MagicEffectKind.Stimpak => "31",
        MagicEffectKind.PeakValueModifier => "34",
        MagicEffectKind.Fortify => "5",
        _ => "1",
    };

    static PlayerVitals Vitals(double health = 50) => new(100, health, 90, 40);

    static ConsumableEffect Effect(string id, double magnitude = 20, int duration = 0, bool conditional = false) =>
        new(id, magnitude, duration, conditional);

    [Fact]
    public void ConstructionClampsToTheMaximaAndCleansBadInput()
    {
        var vitals = new PlayerVitals(100, 150, double.NaN, -5);
        Assert.Equal((100d, 100d), (vitals.Health, vitals.MaxHealth));
        Assert.Equal((0d, 0d), (vitals.ActionPoints, vitals.MaxActionPoints));
    }

    [Fact]
    public void HealthAndActionPointsClampAtZeroAndTheMaximumAndRaiseChangedOnlyWhenTheValueMoves()
    {
        var vitals = Vitals();
        var changes = 0;
        vitals.Changed += () => changes++;
        vitals.AddHealth(70);
        Assert.Equal(100, vitals.Health);
        vitals.AddHealth(10);
        vitals.AddHealth(double.NaN);
        Assert.Equal(1, changes);
        vitals.AddHealth(-500);
        Assert.Equal(0, vitals.Health);
        vitals.AddActionPoints(500);
        Assert.Equal(90, vitals.ActionPoints);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void SpendingActionPointsClampsAtZeroAndIgnoresNonPositiveCosts()
    {
        var vitals = Vitals();
        vitals.SpendActionPoints(15);
        Assert.Equal(25, vitals.ActionPoints);
        vitals.SpendActionPoints(0);
        vitals.SpendActionPoints(-9);
        vitals.SpendActionPoints(double.PositiveInfinity);
        Assert.Equal(25, vitals.ActionPoints);
        vitals.SpendActionPoints(99);
        Assert.Equal(0, vitals.ActionPoints);
    }

    [Fact]
    public void AnMgefIsReadThroughTheRecordReaderWithItsActorValueEditorId()
    {
        var info = new RecordMagicEffects(Reader()).Of(Heal);
        Assert.Equal(new MagicEffectInfo(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health), info);
        Assert.Equal(new MagicEffectInfo(MagicEffectKind.Stimpak, 0, TrackedActorValue.None), new RecordMagicEffects(Reader()).Of(Stim));
        Assert.Equal(new MagicEffectInfo(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Rads, 2), new RecordMagicEffects(Reader()).Of(RadsCompanion));
    }

    [Fact]
    public void ARecordThatIsNotAnMgefOrHasAnUnreadableFieldIsUnreadable()
    {
        var reader = Reader();
        reader.Records[Heal].Scalars["MGEF\\Flags"] = "not a number";
        var records = new RecordMagicEffects(reader);
        Assert.Null(records.Of(Heal));
        Assert.Null(records.Of(HealthAv));
        Assert.Null(records.Of(Missing));
        reader.Records[Regen].Scalars.Remove("MGEF\\Archetype");
        Assert.Null(records.Of(Regen));
        reader.Records[Rads].Conditions = null;
        Assert.Null(records.Of(Rads));
    }

    [Fact]
    public void AnInstantHealthValueModifierAddsItsMagnitudeAndClampsToTheMaximum()
    {
        var vitals = Vitals(50);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Heal, 20)], new RecordMagicEffects(Reader())));
        Assert.Equal(70, vitals.Health);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Heal, 500)], new RecordMagicEffects(Reader())));
        Assert.Equal(100, vitals.Health);
    }

    [Fact]
    public void AnInstantActionPointValueModifierRaisesActionPoints()
    {
        var vitals = Vitals();
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Regen, 25)], new RecordMagicEffects(Reader())));
        Assert.Equal(65, vitals.ActionPoints);
        Assert.Equal(50, vitals.Health);
    }

    [Fact]
    public void ATimedValueModifierRestoresMagnitudeTimesDurationOverTheDurationForHealthAndActionPoints()
    {
        var vitals = Vitals(50);
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Heal, 4, 10), Effect(Regen, 7, 5)], records));
        Assert.Equal((50d, 40d, 40d), (vitals.Health, vitals.ActionPoints, vitals.PendingHealth));
        vitals.Tick(5);
        Assert.Equal((70d, 75d), (vitals.Health, vitals.ActionPoints));
        vitals.Tick(60);
        Assert.Equal((90d, 75d, 0d), (vitals.Health, vitals.ActionPoints, vitals.PendingHealth));
    }

    [Fact]
    public void ATimedActionPointRestoreStopsAtTheMaximumAndAHostileSelfEffectQueuesNothing()
    {
        var vitals = new PlayerVitals(100, 50, 90, 80);
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Regen, 7, 5)], records));
        vitals.Tick(5);
        Assert.Equal(90, vitals.ActionPoints);
        Assert.False(VitalsEffects.Apply(vitals, [Effect(Burst, 4, 10)], records));
        vitals.Tick(10);
        Assert.Equal(50, vitals.Health);
    }

    [Fact]
    public void VanillaShapedFlagsApplyPerSecondAndTheRecoverBitHoldsTheValueForTheDuration()
    {
        var vitals = Vitals(10);
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(VanillaFood, 2, 10), Effect(VanillaRegen, 2, 5), Effect(RecoverHeal, 1, 10)], records));
        Assert.Equal(1, vitals.Buff(TrackedActorValue.Health));
        vitals.Tick(10);
        Assert.Equal((30d, 50d, 0d), (vitals.Health, vitals.ActionPoints, vitals.Buff(TrackedActorValue.Health)));
        Assert.Empty(VitalsEffects.Unapplied([Effect(VanillaFood, 2, 10), Effect(VanillaRegen, 2, 5)], records));
    }

    [Fact]
    public void ARecoverHealthModifierFromAnItemRaisesCurrentAndMaximumThenTakesExactlyThatBack()
    {
        var vitals = Vitals();
        Assert.True(VitalsEffects.Apply(vitals, "item", [Effect(RecoverHeal, 30, 10)], new RecordMagicEffects(Reader())));
        Assert.Equal((80d, 130d), (vitals.Health, vitals.MaxHealth));
        vitals.AddHealth(-20);
        vitals.Tick(10);
        Assert.Equal((30d, 100d), (vitals.Health, vitals.MaxHealth));
    }

    [Fact]
    public void ARemovedHealthModifierNeverKills()
    {
        var vitals = Vitals();
        Assert.True(VitalsEffects.Apply(vitals, "item", [Effect(RecoverHeal, 30, 10)], new RecordMagicEffects(Reader())));
        vitals.AddHealth(-75);
        vitals.Tick(10);
        Assert.Equal(1, vitals.Health);
    }

    [Fact]
    public void AModifierThatZeroesMaximumHealthLeavesALivingPlayerAtOneUntilDamaged()
    {
        var vitals = Vitals();
        vitals.AddBuffFromEffect(nameof(TrackedActorValue.Health), -100, 10, "item", "effect");
        vitals.Tick(1);
        vitals.AddHealth(20);
        vitals.Rebase(100, null);
        Assert.Equal((1d, 0d), (vitals.Health, vitals.EffectiveMaxHealth));

        var abilities = Vitals();
        abilities.SetAbilities([new ActiveBuff(nameof(TrackedActorValue.Health), -100, double.PositiveInfinity)]);
        abilities.Tick(1);
        Assert.Equal(1, abilities.Health);

        vitals.AddHealth(-500);
        Assert.Equal(0, vitals.Health);
    }

    [Fact]
    public void ADetrimentalValueModifierDrainsHealthPerSecondOrAtOnce()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, "item", [Effect(Poison, 4, 10)], records));
        vitals.Tick(5);
        Assert.Equal(30, vitals.Health);
        Assert.True(VitalsEffects.Apply(vitals, "item", [Effect(Poison, 10)], records));
        Assert.Equal(20, vitals.Health);
    }

    [Fact]
    public void ALoweringHealthModifierNeverGrantsHealthWhenItEnds()
    {
        const string Lowered = "000091:Test.esm";
        var reader = Reader();
        Mgef(reader, Lowered, MagicEffectKind.ValueModifier, 0x6, HealthAv);
        var vitals = Vitals(5);
        Assert.True(VitalsEffects.Apply(vitals, "item", [Effect(Lowered, 50, 10)], new RecordMagicEffects(reader)));
        vitals.Tick(10);
        Assert.Equal((5d, 100d), (vitals.Health, vitals.MaxHealth));
    }

    [Theory]
    [InlineData(0x2u, 3d)]
    [InlineData(0x6u, -3d)]
    public void ARecoverModifierOnAnyActorValueIsHeldForItsDurationWithItsSign(uint flags, double held)
    {
        const string Effected = "000090:Test.esm";
        var reader = Reader();
        Mgef(reader, Effected, MagicEffectKind.ValueModifier, flags, LuckAv);
        var vitals = Vitals();
        Assert.True(VitalsEffects.Apply(vitals, "item", [Effect(Effected, 3, 10)], new RecordMagicEffects(reader)));
        Assert.Equal(held, vitals.Buff(TrackedActorValue.Luck));
        vitals.Tick(10);
        Assert.Equal(0, vitals.Buff(TrackedActorValue.Luck));
    }

    [Theory]
    [InlineData("negativeDuration")]
    [InlineData("conditional")]
    [InlineData("hostileFlag")]
    [InlineData("stimpakWithoutDuration")]
    [InlineData("stimpakConditional")]
    [InlineData("stimpakHostile")]
    [InlineData("stimpakZeroMagnitude")]
    [InlineData("peakValueModifierArchetype")]
    [InlineData("otherActorValue")]
    [InlineData("peakWithoutDuration")]
    [InlineData("peakHostile")]
    [InlineData("peakUntrackedValue")]
    [InlineData("negativePeakDuration")]
    [InlineData("effectWithItsOwnConditions")]
    [InlineData("peakWithItsOwnConditions")]
    [InlineData("negativeMagnitude")]
    [InlineData("zeroMagnitude")]
    [InlineData("nanMagnitude")]
    [InlineData("unknownEffect")]
    public void AnEffectOutsideTheEvidencedShapeChangesNothing(string shape)
    {
        var effect = shape switch
        {
            "negativeDuration" => Effect(Heal, 20, -1),
            "conditional" => Effect(Heal, 20, 0, true),
            "hostileFlag" => Effect(Burst),
            "stimpakWithoutDuration" => Effect(Stim, 6, 0),
            "stimpakConditional" => Effect(Stim, 6, 5, true),
            "stimpakHostile" => Effect(StimHostile, 6, 5),
            "stimpakZeroMagnitude" => Effect(Stim, 0, 5),
            "peakValueModifierArchetype" => Effect(Peak, 50),
            "otherActorValue" => Effect(OtherAv, 60),
            "peakWithoutDuration" => Effect(BuffLuck, 2, 0),
            "peakHostile" => Effect(BuffHostile, 2, 300),
            "peakUntrackedValue" => Effect(BuffRads, 10, 300),
            "negativePeakDuration" => Effect(BuffLuck, 2, -5),
            "effectWithItsOwnConditions" => Effect(RadsCompanion, 200, 5),
            "peakWithItsOwnConditions" => Effect(Conditioned, 1, 180),
            "negativeMagnitude" => Effect(Heal, -20),
            "zeroMagnitude" => Effect(Heal, 0),
            "nanMagnitude" => Effect(Heal, double.NaN),
            _ => Effect(Missing),
        };
        var vitals = Vitals();
        Assert.False(VitalsEffects.Apply(vitals, [effect], new RecordMagicEffects(Reader())));
        Assert.Equal((50d, 40d, 0d, 0d, 100d), (vitals.Health, vitals.ActionPoints, vitals.Rads, vitals.PendingRads, vitals.MaxHealth));
        Assert.Empty(vitals.Buffs);
    }

    [Fact]
    public void AListAppliesItsSupportedEffectsAndReportsTheRestAndAnEmptyListIsNotApplied()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        var list = new[] { Effect(Heal, 20), Effect(OtherAv, 5), Effect(Stim, 6, 5) };
        Assert.True(VitalsEffects.Apply(vitals, list, records));
        Assert.Equal((70d, 40d), (vitals.Health, vitals.ActionPoints));
        Assert.Equal([$"mg_{OtherAv}: actor value not tracked"], VitalsEffects.Unapplied(list, records));
        Assert.Equal(30, vitals.PendingHealth);
        Assert.False(VitalsEffects.Apply(vitals, [], records));
        Assert.Equal(["no effects"], VitalsEffects.Unapplied([], records));
        Assert.Equal((70d, 40d), (vitals.Health, vitals.ActionPoints));
    }

    [Theory]
    [InlineData(Stim, 0, "stimpak effect has no duration")]
    [InlineData(StimHostile, 5, "hostile or detrimental")]
    [InlineData(Peak, 0, "peak modifier has no duration")]
    [InlineData(RadsCompanion, 5, "magic effect has its own conditions")]
    [InlineData(BuffRads, 300, "actor value not tracked")]
    [InlineData(OtherAv, 0, "actor value not tracked")]
    [InlineData(Missing, 0, "magic effect unreadable")]
    [InlineData(Heal, -1, "duration is negative")]
    [InlineData(BuffHostile, 300, "hostile or detrimental")]
    public void EachUnappliedEffectNamesItsReason(string effect, int duration, string reason)
    {
        var list = new[] { Effect(effect, 20, duration) };
        var label = effect == Missing ? effect : "mg_" + effect;
        Assert.Equal([$"{label}: {reason}"], VitalsEffects.Unapplied(list, new RecordMagicEffects(Reader())));
    }

    static ChemDefinition BuffoutChem() => new(Buffout, BuffoutSpell, 0.1,
        [new ChemWithdrawal(BuffoutSpell, "Strength", -1), new ChemWithdrawal(BuffoutSpell, "Endurance", -1)]);

    [Fact]
    public void A_successful_roll_addicts_and_buff_expiry_starts_withdrawal()
    {
        var vitals = Vitals();
        Assert.True(VitalsEffects.Apply(vitals, [Effect(BuffLuck, 2, 300)], new RecordMagicEffects(Reader()), BuffoutChem(), 0.05));
        Assert.Single(vitals.Addictions);
        Assert.Equal(AddictionPhase.Buffed, vitals.Addictions[0].Phase);
        Assert.Equal(2, vitals.Buff("Luck"));
        vitals.Tick(301);
        Assert.True(vitals.IsWithdrawing(BuffoutSpell));
        Assert.Equal(-1, vitals.Buff("Strength"));
        Assert.Equal(-1, vitals.Buff("Endurance"));
    }

    [Fact]
    public void A_failed_roll_does_not_addict_and_re_taking_suppresses_withdrawal()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(BuffLuck, 2, 300)], records, BuffoutChem(), 0.5));
        Assert.Empty(vitals.Addictions);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(BuffLuck, 2, 300)], records, BuffoutChem(), 0.05));
        vitals.Tick(301);
        Assert.True(vitals.IsWithdrawing(BuffoutSpell));
        Assert.True(VitalsEffects.Apply(vitals, [Effect(BuffLuck, 2, 300)], records, BuffoutChem(), 0.5));
        Assert.False(vitals.IsWithdrawing(BuffoutSpell));
        Assert.Equal(0, vitals.Buff("Strength"));
    }

    [Fact]
    public void A_cure_effect_clears_every_addiction_and_its_withdrawal()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        VitalsEffects.Apply(vitals, [Effect(BuffLuck, 2, 300)], records, BuffoutChem(), 0.05);
        vitals.Tick(301);
        Assert.True(vitals.IsWithdrawing(BuffoutSpell));
        var cure = new ChemDefinition("000070:Test.esm", "000070:Test.esm", 0, [], CuresAddiction: true);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Cure, 999)], records, cure, 0.0));
        Assert.Empty(vitals.Addictions);
        Assert.Equal(0, vitals.Buff("Strength"));
    }

    [Fact]
    public void Chem_records_read_chance_link_type_and_withdrawal()
    {
        var reader = Reader();
        reader.Add(Buffout, "ALCH", "BuffoutEd", name: "Buffout");
        reader.Add(BuffoutSpell, "SPEL");
        reader.Records[BuffoutSpell].Scalars["SPEL\\Type"] = SpellTypeDecoder.Of("10") == SpellTypeKind.Addiction ? "10" : "0";
        reader.Records[Buffout].Scalars["ALCH\\AddictionChance"] = "0.1";
        reader.Records[Buffout].Scalars["ALCH\\Addiction"] = BuffoutSpell;
        var spellEffects = new Dictionary<string, IReadOnlyList<ConsumableEffect>>
        {
            [BuffoutSpell] = [Effect(ReduceStr, 1), Effect(ReduceEnd, 1), Effect(ScriptFx, 1), Effect(CountFx, 1)],
            [Buffout] = [Effect(BuffLuck, 2, 300)],
        };
        var chems = new RecordChemRecords(reader, new RecordMagicEffects(reader),
            id => id == BuffoutSpell ? spellEffects[BuffoutSpell] : id == Buffout ? spellEffects[Buffout] : null);
        var chem = chems.Of(Buffout);
        Assert.NotNull(chem);
        Assert.Equal(0.1, chem!.Value.AddictionChance, 6);
        Assert.Equal(BuffoutSpell, chem.Value.GroupKey);
        Assert.Equal([new ChemWithdrawal(BuffoutSpell, "Strength", -1), new ChemWithdrawal(BuffoutSpell, "Endurance", -1)], chem.Value.Withdrawal);
        Assert.False(chem.Value.CuresAddiction);
        Assert.Null(chems.Of(Stimpak));
    }

    [Fact]
    public void Perks_and_difficulty_scale_a_consumed_effect()
    {
        var scaling = new EffectScaling(new RecordMagicEffects(Reader()), (entry, value) => entry == 13 ? value * 2 : value,
            setting => setting == "fDiffMultEffectMagnitude_N" ? 0.5 : null, GameDifficultyLevel.Normal);
        var scaled = scaling.Consumed(Effect(VanillaFood, 4, 10));
        Assert.Equal((2, 20), (scaled.Magnitude, scaled.Duration));
        Assert.Equal((4, 20), (scaling.Consumed(Effect(RecoverHeal, 4, 10)).Magnitude, scaling.Consumed(Effect(RecoverHeal, 4, 10)).Duration));
    }

    [Fact]
    public void Taking_the_same_item_again_refreshes_its_timed_effects()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        bool Take() => vitals.Refresh("tonic", _ => true, () => VitalsEffects.Apply(vitals, "tonic", [Effect(BuffLuck, 2, 300)], records));
        Assert.True(Take());
        vitals.Tick(100);
        Assert.True(Take());
        Assert.Equal(300, Assert.Single(vitals.Buffs).Left);
        Assert.Equal(2, vitals.Buff("Luck"));
    }

    [Fact]
    public void Only_the_strongest_of_peak_effects_sharing_a_keyword_applies()
    {
        var reader = Reader();
        reader.Records[BuffLuck].Links["KWDA"] = ["0000AA:Test.esm"];
        reader.Records[BuffLuckDetrimental].Links["KWDA"] = ["0000AA:Test.esm"];
        var vitals = Vitals();
        var records = new RecordMagicEffects(reader);
        Assert.True(VitalsEffects.Apply(vitals, "a", [Effect(BuffLuck, 10, 30)], records));
        Assert.True(VitalsEffects.Apply(vitals, "b", [Effect(BuffLuckDetrimental, 3, 60)], records));
        var loaded = Vitals();
        PlayerVitalsSave.Apply(PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs())), loaded, new PlayerLimbs());
        Assert.Equal(10, loaded.Buff("Luck"));
        loaded.Tick(31);
        Assert.Equal(-3, loaded.Buff("Luck"));
    }

    [Fact]
    public void A_usage_monitor_adds_up_doses_and_addicts_above_the_threshold()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        var chem = BuffoutChem() with { MonitorThreshold = 50 };
        ConsumableEffect[] dose = [Effect(ChemAddictionTracker.UsageMonitorEffect, 60, 100)];
        Assert.True(VitalsEffects.Apply(vitals, dose, records, chem, 0.5));
        Assert.Empty(vitals.Addictions);
        Assert.Equal(60, Assert.Single(vitals.Addiction.Monitors).Magnitude);

        var read = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()));
        var loaded = Vitals();
        PlayerVitalsSave.Apply(read, loaded, new PlayerLimbs());
        Assert.True(VitalsEffects.Apply(loaded, dose, records, chem, 0.5));
        Assert.Single(loaded.Addictions);
        Assert.Empty(loaded.Addiction.Monitors);

        vitals.Tick(101);
        Assert.Empty(vitals.Addiction.Monitors);
    }

    [Fact]
    public void A_chem_whose_effects_are_all_refused_never_rolls_addiction()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        Assert.False(VitalsEffects.Apply(vitals, [Effect(OtherAv, 5)], records, BuffoutChem(), 0.05));
        Assert.Empty(vitals.Addictions);
        Assert.Empty(vitals.Buffs);
        Assert.False(VitalsEffects.Apply(vitals, [Effect(OtherAv, 5)], records, BuffoutChem(), 0.05));
        Assert.Empty(vitals.Addictions);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(BuffLuck, 2, 300)], records, BuffoutChem(), 0.05));
        Assert.Single(vitals.Addictions);
    }

    [Fact]
    public void Chem_records_mark_a_cure_effect_and_skip_a_non_addiction_spell()
    {
        var reader = Reader();
        reader.Add(Tonic, "ALCH");
        reader.Records[Tonic].Scalars["ALCH\\AddictionChance"] = "0";
        reader.Add(BuffoutSpell, "SPEL");
        reader.Records[BuffoutSpell].Scalars["SPEL\\Type"] = "0";
        reader.Records[Tonic].Scalars["ALCH\\Addiction"] = BuffoutSpell;
        var chems = new RecordChemRecords(reader, new RecordMagicEffects(reader),
            id => id == Tonic ? [Effect(Cure, 999)] : null);
        var chem = Assert.NotNull(chems.Of(Tonic));
        Assert.True(chem.CuresAddiction);
        Assert.Equal(Tonic, chem.GroupKey);
        Assert.Empty(chem.Withdrawal);
    }

    sealed class Setup
    {
        public readonly PlayerItems Items = new();
        public readonly PlayerVitals Vitals = new(100, 50, 90, 40);
        public readonly InventoryActions Actions;
        public readonly InventoryEquipBinding Binding;
        public readonly FakeRecordReader Source;
        public readonly Dictionary<string, IReadOnlyList<ConsumableEffect>> Effects;

        public Setup(Action<string>? consumed = null)
        {
            var reader = Reader();
            Source = reader;
            reader.Add(Tonic, "ALCH", name: "Tonic");
            reader.Add(Mixed, "ALCH", name: "Mixed");
            reader.Add(Slow, "ALCH", "SlowEd", name: "Slow");
            reader.Add(Stimpak, "ALCH", name: "Stimpak");
            reader.Add(RadAway, "ALCH", "RadAwayEd", name: "RadAway");
            reader.Add(Buffout, "ALCH", "BuffoutEd", name: "Buffout");
            var effects = Effects = new Dictionary<string, IReadOnlyList<ConsumableEffect>>
            {
                [Tonic] = [Effect(Heal, 30)],
                [Mixed] = [Effect(Heal, 30), Effect(OtherAv, 5)],
                [Slow] = [Effect(Peak, 50)],
                [Stimpak] = [Effect(Stim, 6, 5), Effect(RadsCompanion, 200, 5)],
                [RadAway] = [Effect(Rads, 60, 5), Effect(Heal, 10, 0, true)],
                [Buffout] = [Effect(BuffLuck, 2, 300), Effect(Peak, 50, 300), Effect(BuffAp, 20, 300)],
            };
            var weapons = new WeaponController(Items);
            var host = new WeaponInventoryHost(weapons, Items, _ => null, new WeaponHostOptions(Vitals, new RecordMagicEffects(reader), id => effects.GetValueOrDefault(id)) { Consumed = consumed });
            var equipment = new PlayerEquipment();
            Actions = new InventoryActions(Items, new RecordItems(reader), reader, equipment, host);
            Binding = new InventoryEquipBinding(new InventoryEquipDependencies(Items, equipment, weapons, host, id => effects.GetValueOrDefault(id)), new InventoryEquipRecords(new RecordItems(reader), reader));
            Items.Add(Tonic, 1);
            Items.Add(Mixed, 1);
            Items.Add(Slow, 1);
            Items.Add(Stimpak, 3);
            Items.Add(RadAway, 2);
            Items.Add(Buffout, 1);
            reader.Add(StimDfob, "DFOB", PlayerVitalsBinding.StimpakObject).Scalars["DFOB\\Object"] = Stimpak;
        }
    }

    [Fact]
    public void UsingAnItemThroughTheHostHealsAndConsumesIt()
    {
        var s = new Setup();
        Assert.True(s.Actions.Use(Tonic).Done);
        Assert.Equal(80, s.Vitals.Health);
        Assert.Equal(0, s.Items.CountOf(Tonic));
    }

    [Fact]
    public void OnlyAnItemThatIsActuallyUsedIsAnnounced()
    {
        var used = new List<string>();
        var s = new Setup(used.Add);
        Assert.False(s.Actions.Use(Slow).Done);
        s.Items.Add(Tonic, 1);
        Assert.True(s.Actions.Use(Tonic).Done);
        Assert.Equal([Tonic], used);
    }

    [Fact]
    public void UsingAnItemWithOneSupportedEffectAppliesItConsumesOneAndReportsTheRest()
    {
        var s = new Setup();
        s.Items.Add(Mixed, 1);
        var result = s.Actions.Use(Mixed);
        Assert.True(result.Done);
        Assert.Equal($"used; not applied: mg_{OtherAv}: actor value not tracked", result.Message);
        Assert.Equal([$"mg_{OtherAv}: actor value not tracked"], result.Skipped);
        Assert.Equal(80, s.Vitals.Health);
        Assert.Equal(1, s.Items.CountOf(Mixed));
    }

    [Fact]
    public void UsingAnItemWithNoSupportedEffectRefusesWithReasonsAndKeepsTheItem()
    {
        var s = new Setup();
        var result = s.Actions.Use(Slow);
        Assert.False(result.Done);
        Assert.Equal($"effects not applied: mg_{Peak}: peak modifier has no duration", result.Message);
        Assert.Single(result.Skipped);
        Assert.Equal(1, s.Items.CountOf(Slow));
        Assert.Equal((50d, 40d), (s.Vitals.Health, s.Vitals.ActionPoints));
    }

    [Fact]
    public void UseRoutedThroughTheEquipBindingHealsAndRefreshesTheModel()
    {
        var s = new Setup();
        s.Items.Add(Tonic, 1);
        var model = s.Binding.NewModel();
        Assert.True(model.Items.Single(item => item.Id == Tonic).Usable);
        Assert.Equal(2, model.Items.Single(item => item.Id == Tonic).Count);
        Assert.True(s.Binding.Handle(new InventoryEvent(InventoryEventKind.Use, Tonic))!.Done);
        Assert.Equal(80, s.Vitals.Health);
        Assert.Equal(1, model.Items.Single(item => item.Id == Tonic).Count);
        Assert.StartsWith("effects not applied", s.Binding.Handle(new InventoryEvent(InventoryEventKind.Use, Slow))!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AHostWithoutVitalsRefusesEveryEffect()
    {
        var s = new Setup();
        var bare = new WeaponInventoryHost(new WeaponController(s.Items), s.Items, _ => null);
        Assert.Null(bare.EffectsOf(Tonic));
        Assert.False(bare.ApplyEffects(Tonic, [Effect(Heal)]));
        Assert.Equal(["no vitals store"], bare.Unapplied(Tonic, [Effect(Heal)]));
    }

    static VatsTarget Target(params VatsPart[] parts) => new("A", "A", 10, 100, true, new List<VatsResistance>(), parts);

    static VatsPart Part(string id, int cost, double y) => new(id, id, 70, 100, false, cost, new VatsPoint(960, y));

    [Fact]
    public void AcceptingAVatsQueueSpendsItsTotalCostFromTheStore()
    {
        var fake = new FakeVatsTargets { ActionPoints = 50, InitialTargetId = "A" };
        fake.Targets.Add(Target(Part("head", 20, 300), Part("torso", 15, 500)));
        var model = new VatsMenuModel(fake);
        var vitals = Vitals();
        new PlayerVitalsBinding(vitals, _ => null, _ => throw new InvalidOperationException()).Attach(model);
        model.Begin();
        model.Arm();
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.PartDown);
        model.Handle(VatsCommand.Queue);
        Assert.Equal(35, model.QueuedCost);
        Assert.Equal(40, vitals.ActionPoints);
        model.Handle(VatsCommand.Accept);
        Assert.Equal(VatsPhase.Playback, model.Phase);
        Assert.Equal(5, vitals.ActionPoints);
    }

    [Fact]
    public void ACancelledVatsSessionSpendsNothing()
    {
        var fake = new FakeVatsTargets { ActionPoints = 50, InitialTargetId = "A" };
        fake.Targets.Add(Target(Part("head", 20, 300)));
        var model = new VatsMenuModel(fake);
        var vitals = Vitals();
        new PlayerVitalsBinding(vitals, _ => null, _ => throw new InvalidOperationException()).Attach(model);
        model.Begin();
        model.Arm();
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Return);
        model.Handle(VatsCommand.Return);
        Assert.Equal(VatsPhase.Closed, model.Phase);
        Assert.Equal(40, vitals.ActionPoints);
    }

    [Fact]
    public void AnAidRequestUsesTheMappedItemAndReportsTheResult()
    {
        var s = new Setup();
        var status = new PlayerStatusModel(new SamplePlayerStatus());
        var seen = new List<(AidKind, InventoryActionResult)>();
        var binding = new PlayerVitalsBinding(s.Vitals, kind => kind == AidKind.Stimpak ? Tonic : null, s.Actions.Use);
        binding.AidResolved += (kind, result) => seen.Add((kind, result));
        binding.Attach(status);
        Assert.True(status.RequestAid(AidKind.Stimpak));
        Assert.Equal(80, s.Vitals.Health);
        Assert.True(seen.Single().Item2.Done);
    }

    [Fact]
    public void AnAidRequestForAnUnsupportedItemIsRefusedAndChangesNothing()
    {
        var s = new Setup();
        var status = new PlayerStatusModel(new SamplePlayerStatus());
        var seen = new List<InventoryActionResult>();
        var binding = new PlayerVitalsBinding(s.Vitals, kind => kind == AidKind.Stimpak ? Slow : null, s.Actions.Use);
        binding.AidResolved += (_, result) => seen.Add(result);
        binding.Attach(status);
        status.RequestAid(AidKind.Stimpak);
        Assert.False(seen.Single().Done);
        Assert.Equal(50, s.Vitals.Health);
        Assert.Equal(1, s.Items.CountOf(Slow));
    }

    [Fact]
    public void AnAidRequestWithNoMappedItemIsRefusedWithoutUsingAnything()
    {
        var s = new Setup();
        var status = new PlayerStatusModel(new SamplePlayerStatus());
        var seen = new List<InventoryActionResult>();
        var binding = new PlayerVitalsBinding(s.Vitals, _ => null, _ => throw new InvalidOperationException());
        binding.AidResolved += (_, result) => seen.Add(result);
        binding.Attach(status);
        Assert.True(status.RequestAid(AidKind.Stimpak));
        Assert.Equal(InventoryActionStatus.Refused, seen.Single().Status);
    }

    [Fact]
    public void AQueuedHealDeliversItsTotalAtAConstantRateAndNeverPastTheMaximum()
    {
        var vitals = Vitals(50);
        vitals.QueueHeal(30, 5);
        vitals.Tick(2.5);
        Assert.Equal((65d, 15d), (vitals.Health, vitals.PendingHealth));
        vitals.Tick(10);
        Assert.Equal((80d, 0d), (vitals.Health, vitals.PendingHealth));
        vitals.Tick(1);
        Assert.Equal(80, vitals.Health);
        var nearlyFull = Vitals(90);
        nearlyFull.QueueHeal(30, 5);
        nearlyFull.Tick(5);
        Assert.Equal((100d, 0d), (nearlyFull.Health, nearlyFull.PendingHealth));
    }

    [Fact]
    public void QueuedHealsStackAndNonFiniteOrNonPositiveInputQueuesNothing()
    {
        var vitals = Vitals(10);
        vitals.QueueHeal(10, 2);
        vitals.QueueHeal(20, 4);
        vitals.Tick(1);
        Assert.Equal((20d, 20d), (vitals.Health, vitals.PendingHealth));
        vitals.Tick(1.5);
        Assert.Equal((32.5, 7.5), (vitals.Health, vitals.PendingHealth));
        var idle = Vitals(50);
        idle.QueueHeal(double.NaN, 5);
        idle.QueueHeal(10, 0);
        idle.QueueHeal(-1, 5);
        idle.QueueHeal(10, double.PositiveInfinity);
        idle.Tick(double.NaN);
        idle.Tick(-1);
        idle.Tick(100);
        Assert.Equal((50d, 0d), (idle.Health, idle.PendingHealth));
    }

    [Fact]
    public void AStimpakEffectQueuesPercentOfMaximumHealthPerSecondForItsDurationAndScalesWithTheMaximum()
    {
        var vitals = new PlayerVitals(200, 20, 0, 0);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Stim, 6, 5)], new RecordMagicEffects(Reader())));
        Assert.Equal((20d, 60d), (vitals.Health, vitals.PendingHealth));
        vitals.Tick(5);
        Assert.Equal(80, vitals.Health);
    }

    [Fact]
    public void UsingAStimpakHealsOverTimeConsumesOneAndSkipsItsConditionedRadiationEffectLeavingRadsAlone()
    {
        var s = new Setup();
        s.Vitals.AddRads(100);
        var result = s.Actions.Use(Stimpak);
        Assert.True(result.Done);
        Assert.Equal([$"mg_{RadsCompanion}: magic effect has its own conditions"], result.Skipped);
        Assert.Equal((100d, 0d), (s.Vitals.Rads, s.Vitals.PendingRads));
        Assert.Equal(2, s.Items.CountOf(Stimpak));
        Assert.Equal(50d, s.Vitals.Health);
        Assert.Equal(30, s.Vitals.PendingHealth, 9);
        s.Vitals.Tick(2.5);
        Assert.Equal(65, s.Vitals.Health, 9);
        s.Vitals.Tick(5);
        Assert.Equal(100d, s.Vitals.Rads);
        Assert.Equal(80, s.Vitals.Health, 9);
    }

    [Fact]
    public void TheAidItemIsTheOneTheDefaultObjectNamesAndAMissingOrEmptyLinkYieldsNothing()
    {
        var s = new Setup();
        Assert.Equal(Stimpak, PlayerVitalsBinding.AidItem(s.Source, AidKind.Stimpak));
        Assert.Equal(new AidSupply("Stimpak", 3), PlayerVitalsBinding.Supply(s.Source, s.Items, AidKind.Stimpak));
        Assert.Null(PlayerVitalsBinding.AidItem(s.Source, AidKind.RadAway));
        s.Source.Add(RadAwayDfob, "DFOB", PlayerVitalsBinding.RadAwayObject).Scalars["DFOB\\Object"] = "";
        Assert.Null(PlayerVitalsBinding.Supply(s.Source, s.Items, AidKind.RadAway));
    }

    [Fact]
    public void TheStatusAidButtonUsesAStimpakFromTheInventoryAndTheCountDrops()
    {
        var s = new Setup();
        var live = new LivePlayerStatus(null, kind => kind == AidKind.Stimpak ? PlayerVitalsBinding.Supply(s.Source, s.Items, kind) : null);
        var model = new PlayerStatusModel(live);
        var binding = new PlayerVitalsBinding(s.Vitals, kind => PlayerVitalsBinding.AidItem(s.Source, kind),
            id => s.Binding.Handle(new InventoryEvent(InventoryEventKind.Use, id))!);
        binding.Attach(model);
        var aid = Assert.Single(model.Aid);
        Assert.Equal(("USE STIMPAK (3)", true), (aid.Label, aid.Enabled));
        Assert.True(model.RequestAid(AidKind.Stimpak));
        Assert.Equal(30, s.Vitals.PendingHealth);
        Assert.Equal("USE STIMPAK (2)", Assert.Single(model.Aid).Label);
    }

    [Fact]
    public void AStatusSourceWithoutAnAidSupplyStaysReadOnlyAndOffersNoAid()
    {
        var live = new LivePlayerStatus();
        Assert.True(live.ReadOnly);
        Assert.Empty(new PlayerStatusModel(live).Aid);
        var empty = new LivePlayerStatus(null, kind => kind == AidKind.Stimpak ? new AidSupply("Stimpak", 0) : null);
        Assert.False(Assert.Single(new PlayerStatusModel(empty).Aid).Enabled);
    }

    [Fact]
    public void ThePipBoyTorsoRowReadsTheLivePlayerVitalsAndShowsAQueuedHealAsPending()
    {
        var vitals = new PlayerVitals(100, 50, 90, 40);
        var model = new PlayerStatusModel(new LivePlayerStatus(null, null, vitals));

        var torso = Assert.Single(model.Condition);
        Assert.Equal(("50/100", 0.5), (torso.Text, torso.Fraction));
        Assert.Equal(0.5, torso.PendingFraction);

        vitals.QueueHeal(30, 5);
        Assert.Equal(0.8, Assert.Single(model.Condition).PendingFraction, 3);
        Assert.Empty(new PlayerStatusModel(new LivePlayerStatus()).Condition);
    }

    [Fact]
    public void RadAwayLowersRadsOverItsDurationNeverBelowZeroAndTheCountDrops()
    {
        var s = new Setup();
        s.Vitals.AddRads(500);
        var result = s.Actions.Use(RadAway);
        Assert.True(result.Done);
        Assert.Equal([$"mg_{Heal}: conditional effect"], result.Skipped);
        Assert.Equal(1, s.Items.CountOf(RadAway));
        Assert.Equal((500d, -300d), (s.Vitals.Rads, s.Vitals.PendingRads));
        s.Vitals.Tick(2.5);
        Assert.Equal(350, s.Vitals.Rads);
        s.Vitals.Tick(10);
        Assert.Equal((200d, 0d), (s.Vitals.Rads, s.Vitals.PendingRads));
        var low = Vitals();
        low.AddRads(100);
        Assert.True(VitalsEffects.Apply(low, [Effect(Rads, 60, 5)], new RecordMagicEffects(Reader())));
        low.Tick(5);
        Assert.Equal(0, low.Rads);
    }

    [Fact]
    public void ADetrimentalRadiationEffectRaisesRadsInstantlyOrOverItsDuration()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(RadsDetrimental, 5)], records));
        Assert.Equal(5, vitals.Rads);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(RadsDetrimental, 2, 5)], records));
        Assert.Equal((5d, 10d), (vitals.Rads, vitals.PendingRads));
        vitals.Tick(5);
        Assert.Equal(15, vitals.Rads);
    }

    [Fact]
    public void RadsIgnoreNonFiniteInputAndZeroQueuesAndNeverGoNegative()
    {
        var vitals = Vitals();
        vitals.AddRads(double.NaN);
        vitals.QueueRads(0, 5);
        vitals.QueueRads(double.NaN, 5);
        vitals.QueueRads(5, 0);
        vitals.Tick(10);
        vitals.AddRads(-50);
        Assert.Equal((0d, 0d), (vitals.Rads, vitals.PendingRads));
    }

    [Fact]
    public void APeakBuffHoldsItsFlatAmountForTheDurationThenExpiresAndBuffsOfOneValueSum()
    {
        var vitals = Vitals();
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(BuffLuck, 2, 300), Effect(BuffLuck, 2, 300), Effect(BuffLuckDetrimental, 1, 180)], records));
        Assert.Equal(3, vitals.Buff(TrackedActorValue.Luck));
        vitals.Tick(179);
        Assert.Equal(3, vitals.Buff(TrackedActorValue.Luck));
        vitals.Tick(2);
        Assert.Equal(4, vitals.Buff(TrackedActorValue.Luck));
        vitals.Tick(200);
        Assert.Equal(0, vitals.Buff(TrackedActorValue.Luck));
        Assert.Empty(vitals.Buffs);
    }

    [Fact]
    public void AHealthAndActionPointBuffRaiseTheMaximaUntilTheyExpireThenClampTheCurrentValues()
    {
        var vitals = Vitals(50);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Peak, 50, 300), Effect(BuffAp, 20, 300)], new RecordMagicEffects(Reader())));
        Assert.Equal((150d, 110d, 50d, 40d), (vitals.MaxHealth, vitals.MaxActionPoints, vitals.Health, vitals.ActionPoints));
        vitals.AddHealth(200);
        vitals.AddActionPoints(200);
        Assert.Equal((150d, 110d), (vitals.Health, vitals.ActionPoints));
        vitals.Tick(300);
        Assert.Equal((100d, 90d, 100d, 90d), (vitals.MaxHealth, vitals.MaxActionPoints, vitals.Health, vitals.ActionPoints));
    }

    [Fact]
    public void AStimpakScalesWithPermanentMaximumHealthIgnoringTemporaryBuffs()
    {
        // Stimpak healing scales off permanent max health, excluding temporary health buffs.
        var vitals = Vitals(20);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Peak, 100, 300), Effect(Stim, 6, 5)], new RecordMagicEffects(Reader())));
        Assert.Equal(30, vitals.PendingHealth);

        var permanent = Vitals(20);
        permanent.SetAbilities([new ActiveBuff(nameof(TrackedActorValue.Health), 100, double.PositiveInfinity)]);
        Assert.True(VitalsEffects.Apply(permanent, [Effect(Stim, 6, 5)], new RecordMagicEffects(Reader())));
        Assert.Equal(60, permanent.PendingHealth);
    }

    [Fact]
    public void ABuffWithNoAmountOrDurationIsNotAdded()
    {
        var vitals = Vitals();
        vitals.AddBuff(TrackedActorValue.Luck, 0, 10);
        vitals.AddBuff(TrackedActorValue.Luck, 2, 0);
        vitals.AddBuff(TrackedActorValue.Luck, double.NaN, 10);
        vitals.AddBuff(TrackedActorValue.Luck, 2, double.PositiveInfinity);
        Assert.Empty(vitals.Buffs);
    }

    [Fact]
    public void UsingABuffChemThroughTheHostAddsItsBuffsAndConsumesOne()
    {
        var s = new Setup();
        Assert.True(s.Actions.Use(Buffout).Done);
        Assert.Equal((2d, 150d, 110d, 0), (s.Vitals.Buff(TrackedActorValue.Luck), s.Vitals.MaxHealth, s.Vitals.MaxActionPoints, s.Items.CountOf(Buffout)));
        s.Vitals.Tick(300);
        Assert.Equal((0d, 100d, 90d), (s.Vitals.Buff(TrackedActorValue.Luck), s.Vitals.MaxHealth, s.Vitals.MaxActionPoints));
    }

    [Fact]
    public void TheConsoleUsesAnItemAndPrintsTheVitalsResultAndTheRefusals()
    {
        var s = new Setup();
        var console = new VitalsConsoleHost(s.Vitals, s.Items, s.Actions.Use, s.Source);
        Assert.Equal("Health 50/100 (pending 0); AP 40/90; Rads 0 (pending 0); buffs: none", console.Execute("vitals", null).Lines[0].Text);
        console.Execute("rads 500", null);
        var used = console.Execute("use RadAwayEd", null);
        Assert.StartsWith("RadAway: used; not applied", used.Lines[0].Text, StringComparison.Ordinal);
        Assert.Contains("carrying 1", used.Lines[0].Text, StringComparison.Ordinal);
        Assert.Contains("Rads 500 (pending -300)", used.Lines[^1].Text, StringComparison.Ordinal);
        Assert.Contains("Rads 200", console.Execute("tick 10", null).Lines[0].Text, StringComparison.Ordinal);
        Assert.Contains("Health 20/100", console.Execute("hurt 30", null).Lines[0].Text, StringComparison.Ordinal);
        Assert.Equal(1, s.Items.CountOf(RadAway));
        Assert.StartsWith("Gave 2 Buffout", console.Execute("give BuffoutEd 2", null).Lines[0].Text, StringComparison.Ordinal);
        Assert.Equal(3, s.Items.CountOf(Buffout));
        Assert.Contains("carrying 4", console.Execute("give 00000051:Test.esm 1", null).Lines[0].Text, StringComparison.Ordinal);
        Assert.Single(s.Items.Stacks, stack => stack.Id == Buffout);
        Assert.Equal(ConsoleSeverity.Error, console.Execute("give NoSuchItem", null).Lines[0].Severity);
        Assert.Equal(ConsoleSeverity.Error, console.Execute("hurt x", null).Lines[0].Severity);
        Assert.Equal(ConsoleSeverity.Error, console.Execute("nonsense", null).Lines[0].Severity);
        var refused = console.Execute("use SlowEd", null);
        Assert.Equal(ConsoleSeverity.Warning, refused.Lines[0].Severity);
        Assert.Contains("peak modifier has no duration", refused.Lines[1].Text, StringComparison.Ordinal);
        Assert.Equal(["use"], console.Complete("u"));
    }

    const string PaddedBuffout = "00000051:Test.esm";

    static (Setup, VitalsConsoleHost) ConsoleCarryingPaddedBuffout()
    {
        var s = new Setup();
        s.Source.Add(PaddedBuffout, "ALCH", name: "Buffout");
        s.Effects[PaddedBuffout] = s.Effects[Buffout];
        s.Items.Remove(Buffout, 1);
        s.Items.Add(PaddedBuffout, 1);
        return (s, new VitalsConsoleHost(s.Vitals, s.Items, s.Actions.Use, s.Source));
    }

    [Theory]
    [InlineData("use 00000051:Test.esm")]
    [InlineData("use 000051:Test.esm")]
    [InlineData("use BuffoutEd")]
    public void TheConsoleUsesAnItemCarriedUnderAnotherSpellingOfItsKey(string command)
    {
        var (s, console) = ConsoleCarryingPaddedBuffout();

        var used = console.Execute(command, null);

        Assert.StartsWith("Buffout: used", used.Lines[0].Text, StringComparison.Ordinal);
        Assert.NotEmpty(s.Vitals.Buffs);
        Assert.Equal(0, s.Items.CountOf(PaddedBuffout));
    }

    [Theory]
    [InlineData("give 00000051:Test.esm 1")]
    [InlineData("give 000051:Test.esm 1")]
    [InlineData("give BuffoutEd 1")]
    public void TheConsoleGivesOntoTheCarriedSpellingOfAKey(string command)
    {
        var (s, console) = ConsoleCarryingPaddedBuffout();

        Assert.Contains("carrying 2", console.Execute(command, null).Lines[0].Text, StringComparison.Ordinal);

        Assert.Equal(2, s.Items.CountOf(PaddedBuffout));
        Assert.Equal(0, s.Items.CountOf(Buffout));
    }

    [Fact]
    public void ConsoleRejectsInventoryOverflowAcrossStacksWithoutMutation()
    {
        var s = new Setup();
        var console = new VitalsConsoleHost(s.Vitals, s.Items, s.Actions.Use, s.Source);
        s.Items.Add(Buffout, int.MaxValue - s.Items.CountOf(Buffout));
        var revision = s.Items.Revision;
        Assert.Equal(ConsoleSeverity.Error, console.Execute("give BuffoutEd 1", null).Lines[0].Severity);
        Assert.Equal(int.MaxValue, s.Items.CountOf(Buffout));
        Assert.Equal(revision, s.Items.Revision);

        s.Items.DefaultState = _ => new ItemState(["different"]);
        Assert.Equal(ConsoleSeverity.Error, console.Execute("give BuffoutEd 1", null).Lines[0].Severity);
        Assert.Equal(int.MaxValue, s.Items.CountOf(Buffout));
        Assert.Equal(revision, s.Items.Revision);
    }

    [Fact]
    public void ConsoleAndVitalsRejectRadiationOverflow()
    {
        var s = new Setup();
        var console = new VitalsConsoleHost(s.Vitals, s.Items, s.Actions.Use, s.Source);
        s.Vitals.AddRads(double.MaxValue);
        Assert.Equal(ConsoleSeverity.Error, console.Execute("rads 1.7976931348623157E+308", null).Lines[0].Severity);
        s.Vitals.AddRads(double.MaxValue);
        Assert.Equal(double.MaxValue, s.Vitals.Rads);
        Assert.NotEmpty(PlayerVitalsSave.Sections(s.Vitals.Capture(), new PlayerLimbs()));
    }

    [Fact]
    public void TheComposedConsoleChainRoutesVitalsAndItsCommandsToTheVitalsHostAndTheRestToTheInnerHosts()
    {
        var s = new Setup();
        var chain = new CompanionConsoleHost(new VitalsConsoleHost(s.Vitals, s.Items, s.Actions.Use, s.Source, new InMemoryConsoleHost()), new OpenCommonwealth.Services.Interaction.CompanionRoster());
        Assert.Equal("Health 50/100 (pending 0); AP 40/90; Rads 0 (pending 0); buffs: none", chain.Execute("vitals", null).Lines[0].Text);
        Assert.Contains("Health 20/100", chain.Execute("hurt 30", null).Lines[0].Text, StringComparison.Ordinal);
        Assert.Equal(20, s.Vitals.Health);
        Assert.Equal("hi", chain.Execute("echo hi", null).Lines[0].Text);
        Assert.Equal("No companion.", chain.Execute("companion status", null).Lines[0].Text);
        Assert.Equal(ConsoleSeverity.Error, chain.Execute("nonsense", null).Lines[0].Severity);
        Assert.Equal(["use", "vitals"], chain.Complete("u").Concat(chain.Complete("v")).ToArray());
        Assert.Contains("echo", chain.Complete(string.Empty));
    }
}

public sealed class WeaponTests
{
    private static string SchemaMask(string name)
    {
        var mask = RecordFieldSchemaEx.ValueOf("WEAP", "WEAP\\Flags", name);
        Assert.NotNull(mask);
        return mask!.Value.ToString();
    }

    private static long? SchemaFlag(string signature, string path)
    {
        var cut = path.LastIndexOf('\\');
        return cut <= 0 ? null : RecordFieldSchemaEx.ValueOf(signature, path[..cut], path[(cut + 1)..]);
    }

    private static WeaponInfo Gun(int capacity = 6, double reload = 2, double fire = 0.5, int pellets = 1) =>
        new(new WeaponCore(9, "AMMO1", capacity, 20, 0, 3000, pellets), new WeaponTiming(new WeaponAnimationTiming(fire, reload, 0), new WeaponPerformance(5, 0, 0)), new WeaponLinks(null, null, null));

    private static WeaponInfo Bat() => new(new WeaponCore(4, null, 0, 12, 100, 0, 0), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.6), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));
    private static WeaponInfo Nade() => new(new WeaponCore(10, null, 0, 150, 0, 0, 0), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.3), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));
    private static WeaponInfo OfType(int type) => new(new WeaponCore(type, null, 0, 0, 0, 0, 0), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    private static (WeaponController c, PlayerItems s, List<WeaponAttack> hits) Ready(WeaponInfo info, int ammo = 20, int clip = 0)
    {
        var store = new PlayerItems();
        store.Add("AMMO1", ammo);
        var c = new WeaponController(store);
        var hits = new List<WeaponAttack>();
        c.Attacked += hits.Add;
        Assert.True(c.Equip("W1", info, clip));
        c.Draw();
        return (c, store, hits);
    }

    [Fact]
    public void TryConsumeRoundTakesAClipRoundWithoutAttackingAndRefusesEmptyOrMelee()
    {
        var (c, _, hits) = Ready(Gun(), clip: 2);

        Assert.True(c.TryConsumeRound());
        Assert.True(c.TryConsumeRound());
        Assert.False(c.TryConsumeRound());
        Assert.Equal(0, c.Clip);
        Assert.Empty(hits);
        Assert.Equal(WeaponState.Ready, c.State);
        Assert.False(Ready(Bat()).c.TryConsumeRound());
    }

    [Fact]
    public void TryRefillClipLoadsFromReserveOnlyWhenTheClipIsEmpty()
    {
        var (c, store, _) = Ready(Gun(), ammo: 4, clip: 1);

        Assert.False(c.TryRefillClip());
        Assert.True(c.TryConsumeRound());
        Assert.True(c.TryRefillClip());
        Assert.Equal(4, c.Clip);
        Assert.Equal(0, store.CountOf("AMMO1"));
        Assert.Equal(WeaponState.Ready, c.State);
    }

    [Theory]
    [InlineData(2, 100, 0)]
    [InlineData(3, 100, 10)]
    [InlineData(9, 100, 20)]
    [InlineData(9, 0, 0)]
    public void VatsReloadCostChargesEachReloadTheQueueNeeds(int shots, int reserve, int cost) =>
        Assert.Equal(cost, new VatsMagazine(Clip: 2, Capacity: 6, reserve, ReloadActionPoints: 10).ReloadCost(shots));

    [Fact]
    public void AVatsAttackNeedsAClipRoundForGunsAndNoneForMelee()
    {
        var (gun, _, _) = Ready(Gun(pellets: 3), clip: 1);
        Assert.Equal(3, gun.VatsHits);
        Assert.True(gun.TryConsumeVatsAttack());
        Assert.False(gun.TryConsumeVatsAttack());

        var (bat, _, hits) = Ready(Bat());
        Assert.Equal(1, bat.VatsHits);
        Assert.True(bat.TryConsumeVatsAttack());
        Assert.Empty(hits);
    }

    [Fact]
    public void ReadsRecordFieldsAndClassifiesKind()
    {
        var fields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "9", ["WEAP\\Capacity"] = "12", ["WEAP\\BaseDamage"] = "18",
            ["WEAP\\Flags"] = SchemaMask("Automatic"), ["WEAP\\AnimationFireSeconds"] = "0.25",
            ["WEAP\\AnimationReloadSeconds"] = "1.8", ["WEAP\\ProjectileCount"] = "1", ["WEAP\\MaxRange"] = "2000",
        };
        var info = WeaponInfo.Read(p => fields.GetValueOrDefault(p), p => p == "WEAP\\Ammo" ? "0001F276:Fallout4.esm" : null, k => 4, schemaFlag: SchemaFlag);
        Assert.Equal(WeaponKind.Ranged, info.Kind);
        Assert.Equal(12, info.Capacity);
        Assert.Equal(18, info.BaseDamage);
        Assert.True(info.Automatic);
        Assert.Equal("0001F276:Fallout4.esm", info.AmmoKey);
        Assert.Equal(4, info.AmmoDamage);
        Assert.Equal(1.8, info.ReloadSeconds);
        Assert.Equal(0, WeaponInfo.Read(_ => null, _ => null).Capacity);
        Assert.Equal(WeaponKind.Melee, OfType(1).Kind);
        Assert.Equal(WeaponKind.Thrown, Nade().Kind);
        Assert.Equal(WeaponKind.Mine, OfType(11).Kind);
        Assert.Equal(WeaponKind.Other, OfType(12).Kind);
    }

    [Fact]
    public void ReadsTheActionPointCostAndTreatsAnUnreadableOneAsZero()
    {
        Assert.Equal(20.5, WeaponInfo.Read(p => p == "WEAP\\ActionPointCost" ? "20.5" : null, _ => null).ActionPointCost);
        Assert.Equal(0, WeaponInfo.Read(p => p == "WEAP\\ActionPointCost" ? "-3" : null, _ => null).ActionPointCost);
        Assert.Equal(0, WeaponInfo.Read(_ => null, _ => null).ActionPointCost);
    }

    [Fact]
    public void DrawAndSheatheRunTimers()
    {
        var c = new WeaponController(new PlayerItems(), drawSeconds: 0.5, sheatheSeconds: 0.3);
        Assert.False(c.Equip("W", OfType(12)));
        c.Equip("W", Bat());
        Assert.Equal(WeaponState.Sheathed, c.State);
        Assert.Equal(FireResult.NotReady, c.Fire());
        c.Draw();
        Assert.Equal(WeaponState.Drawing, c.State);
        Assert.Equal(FireResult.NotReady, c.Fire());
        c.Update(0.5);
        Assert.Equal(WeaponState.Ready, c.State);
        c.Sheathe();
        Assert.Equal(WeaponState.Sheathing, c.State);
        c.Draw();
        c.Update(0.3);
        Assert.Equal(WeaponState.Drawing, c.State);
        c.Update(0.5);
        Assert.Equal(WeaponState.Ready, c.State);
        Assert.Equal(FireResult.NoWeapon, new WeaponController(new PlayerItems()).Fire());
    }

    [Fact]
    public void FiringSpendsClipAndRespectsCooldown()
    {
        var (c, store, hits) = Ready(Gun(), clip: 2);
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Equal(1, c.Clip);
        Assert.Equal(FireResult.Busy, c.Fire());
        c.Update(0.5);
        Assert.Equal(FireResult.Fired, c.Fire());
        c.Update(0.5);
        Assert.Equal(FireResult.Empty, c.Fire());
        Assert.Equal(2, hits.Count);
        Assert.Equal(AttackKind.Shot, hits[0].Kind);
        Assert.Equal(25, hits[0].TotalDamage);
        Assert.Equal(20, store.CountOf("AMMO1"));
    }

    [Fact]
    public void ShotgunHandsOffEveryPellet()
    {
        var (c, _, hits) = Ready(Gun(pellets: 7), clip: 1);
        c.Fire();
        Assert.Equal(7, hits[0].Pellets);
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("nan")]
    [InlineData("")]
    public void AWeaponWithoutAUsableCapacityCannotFireOrReload(string capacity)
    {
        var info = WeaponInfo.Read(
            p => p switch { "WEAP\\AnimationType" => "9", "WEAP\\Capacity" => capacity, _ => null },
            p => p == "WEAP\\Ammo" ? "AMMO1" : null);
        Assert.Equal(0, info.Capacity);
        Assert.False(info.CanReload);
        var (c, store, hits) = Ready(info, clip: 6);
        Assert.Equal(0, c.Clip);
        Assert.Equal(FireResult.Empty, c.Fire());
        Assert.False(c.Reload());
        Assert.False(c.TryConsumeRound());
        Assert.Equal(0, c.Reserve);
        Assert.Empty(hits);
        Assert.Equal(20, store.CountOf("AMMO1"));
    }

    [Theory]
    [InlineData("12.2", 13)]
    [InlineData("7", 7)]
    public void AFractionalCapacityRoundsUpAndReloads(string capacity, int expected)
    {
        var info = WeaponInfo.Read(
            p => p switch { "WEAP\\AnimationType" => "9", "WEAP\\Capacity" => capacity, "WEAP\\AnimationReloadSeconds" => "0", _ => null },
            p => p == "WEAP\\Ammo" ? "AMMO1" : null);
        Assert.Equal(expected, info.Capacity);
        Assert.True(info.CanReload);
        var (c, store, _) = Ready(info, ammo: 50, clip: 0);
        Assert.True(c.Reload());
        Assert.Equal(expected, c.Clip);
        Assert.Equal(50 - expected, store.CountOf("AMMO1"));
        Assert.True(c.TryConsumeRound());
        Assert.Equal(expected - 1, c.Clip);
    }

    [Fact]
    public void AMismatchedClipReloadsNothingWhenTheCapacityIsGone()
    {
        var (c, store, _) = Ready(Gun(capacity: 0), ammo: 20, clip: 6);
        Assert.Equal(0, c.Clip);
        Assert.False(c.Reload());
        Assert.Equal(20, store.CountOf("AMMO1"));
    }

    [Fact]
    public void ReloadMovesAmmoOnlyWhenItFinishes()
    {
        var (c, store, _) = Ready(Gun(capacity: 6), ammo: 20, clip: 2);
        Assert.True(c.Reload());
        Assert.Equal(WeaponState.Reloading, c.State);
        Assert.Equal(FireResult.Busy, c.Fire());
        c.Update(1);
        Assert.Equal(2, c.Clip);
        Assert.Equal(20, store.CountOf("AMMO1"));
        c.Update(1);
        Assert.Equal(6, c.Clip);
        Assert.Equal(16, store.CountOf("AMMO1"));
        Assert.Equal(WeaponState.Ready, c.State);
        Assert.False(c.Reload());
    }

    [Fact]
    public void ReloadUsesOnlyWhatTheReserveHoldsAndNeedsSome()
    {
        var (c, store, _) = Ready(Gun(), ammo: 3, clip: 0);
        c.Reload();
        c.Update(2 * WeaponController.EmptyReloadTimeMultiplier);
        Assert.Equal(3, c.Clip);
        Assert.Equal(0, store.CountOf("AMMO1"));
        c.Fire();
        c.Update(1);
        Assert.False(c.Reload());
        Assert.Equal(2, c.Clip);
    }

    [Fact]
    public void SheatheCancelsReloadWithoutSpendingAmmo()
    {
        var (c, store, _) = Ready(Gun(), clip: 0);
        c.Reload();
        c.Sheathe();
        c.Update(5);
        Assert.Equal(0, c.Clip);
        Assert.Equal(20, store.CountOf("AMMO1"));
        Assert.Equal(WeaponState.Sheathed, c.State);
    }

    [Fact]
    public void MeleeSwingNeedsNoAmmoAndHandsOffReach()
    {
        var (c, _, hits) = Ready(Bat());
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Equal(FireResult.Busy, c.Fire());
        c.Update(0.6);
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.All(hits, h =>
        {
            Assert.Equal(AttackKind.Swing, h.Kind);
            Assert.Equal(12, h.TotalDamage);
            Assert.Equal(100, h.Reach);
        });
        Assert.False(c.Reload());
    }

    [Fact]
    public void RecordReachPassesThroughUnconvertedToTheSwing()
    {
        var fields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "1", ["WEAP\\BaseDamage"] = "10", ["WEAP\\Reach"] = "0.8",
        };
        var info = WeaponInfo.Read(p => fields.GetValueOrDefault(p), _ => null);
        Assert.Equal(0.8, info.Reach);
        Assert.Equal(0, WeaponInfo.Read(p => p == "WEAP\\Reach" ? "-1" : null, _ => null).Reach);
        var (c, _, hits) = Ready(info);
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Equal(0.8, Assert.Single(hits).Reach);
    }

    [Fact]
    public void ThrowableConsumesOnFireAndUnequipsWhenDepleted()
    {
        var store = new PlayerItems();
        store.Add("NADE", 2);
        var c = new WeaponController(store);
        var hits = new List<WeaponAttack>();
        c.Attacked += hits.Add;
        c.Equip("NADE", Nade());
        c.Draw();
        Assert.Equal(2, c.Reserve);
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Equal(1, store.CountOf("NADE"));
        c.Update(0.3);
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Equal(WeaponState.None, c.State);
        Assert.Null(c.Weapon);
        Assert.Equal(0, store.CountOf("NADE"));
        Assert.False(c.TryConsumeThrowable());
        Assert.Equal(AttackKind.Throw, hits[1].Kind);
        Assert.Equal(150, hits[1].TotalDamage);
    }

    [Fact]
    public void AThrowableTheHostCannotDeliverIsNotConsumedAndStaysEquipped()
    {
        var store = new PlayerItems();
        store.Add("NADE", 2);
        var c = new WeaponController(store) { Performs = kind => kind != AttackKind.Throw };
        var hits = new List<WeaponAttack>();
        c.Attacked += hits.Add;
        c.Equip("NADE", Nade());
        c.Draw();
        Assert.Equal(FireResult.Unsupported, c.Fire());
        Assert.Equal(2, store.CountOf("NADE"));
        Assert.Equal(WeaponState.Ready, c.State);
        Assert.Empty(hits);
        c.Performs = _ => true;
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Equal(1, store.CountOf("NADE"));
    }

    [Fact]
    public void EquippingWhileDrawnStaysDrawn()
    {
        var (c, _, _) = Ready(Gun(), clip: 3);
        Assert.True(c.IsDrawn);
        c.Equip("W2", Bat());
        Assert.Equal(WeaponState.Ready, c.State);
        Assert.Equal("W2", c.WeaponKey);
        c.Unequip();
        Assert.Equal(WeaponState.None, c.State);
        Assert.False(c.IsDrawn);
    }

    [Fact]
    public void HudShowsClipAndReserveOnlyWhileDrawn()
    {
        var (c, _, _) = Ready(Gun(), ammo: 9, clip: 4);
        var hud = new HudState();
        c.SyncHud(hud);
        Assert.True(hud.Ammo.HasWeapon);
        Assert.Equal(4, hud.Ammo.Clip);
        Assert.Equal(9, hud.Ammo.Reserve);
        c.Sheathe();
        c.SyncHud(hud);
        Assert.False(hud.Ammo.HasWeapon);
        c.Equip("W2", Bat());
        c.Draw();
        c.SyncHud(hud);
        Assert.False(hud.Ammo.HasWeapon);
    }

    [Fact]
    public void StoreRemoveRefusesMoreThanHeld()
    {
        var s = new PlayerItems();
        s.Add("A", 2);
        Assert.False(s.Remove("A", 3));
        Assert.True(s.Remove("A", 2));
        Assert.Equal(0, s.CountOf("A"));
    }

    [Fact]
    public void SheatheAfterQueuedDrawStaysSheathed()
    {
        var c = new WeaponController(new PlayerItems(), drawSeconds: 0.5, sheatheSeconds: 0.3);
        c.Equip("W", Bat());
        c.Draw();
        c.Update(0.5);
        c.Sheathe();
        c.Draw();
        c.Sheathe();
        c.Update(0.3);
        Assert.Equal(WeaponState.Sheathed, c.State);
    }

    [Fact]
    public void ReEquippingTheSameWeaponKeepsItsCooldown()
    {
        var (c, _, _) = Ready(Bat());
        c.Fire();
        c.Equip("W1", Bat());
        Assert.Equal(WeaponState.Attacking, c.State);
        Assert.Equal(FireResult.Busy, c.Fire());
    }

    [Fact]
    public void BadTimeStepsAreIgnoredAndRemoveOfZeroIsRefused()
    {
        var (c, store, _) = Ready(Bat());
        c.Fire();
        c.Update(double.NaN);
        c.Update(-1);
        Assert.Equal(WeaponState.Attacking, c.State);
        Assert.False(store.Remove("absent", 0));
        store.Add("A", 1);
        store.Remove("A", 1);
        Assert.Equal(0, store.CountOf("A"));
    }

    [Fact]
    public void HandlerUnequippingDuringAThrowDoesNotCrash()
    {
        var store = new PlayerItems();
        store.Add("NADE", 1);
        var c = new WeaponController(store);
        c.Attacked += _ => c.Unequip();
        c.Equip("NADE", Nade());
        c.Draw();
        Assert.Equal(FireResult.Fired, c.Fire());
    }

    private static WeaponInfo GunWithAim(Dictionary<string, string> aim, string? aimKey = "00ABCD:Fallout4.esm")
    {
        var fields = new Dictionary<string, string> { ["WEAP\\AnimationType"] = "9", ["WEAP\\Capacity"] = "6" };
        return WeaponInfo.Read(p => fields.GetValueOrDefault(p), p => p == "WEAP\\AimModel" ? aimKey : null, null,
            (key, path) => key == "00ABCD:Fallout4.esm" ? aim.GetValueOrDefault(path) : null);
    }

    [Fact]
    public void RecoilReadsFromTheLinkedAimModelRecord()
    {
        var info = GunWithAim(new()
        {
            ["AMDL\\RecoilMinPerShot"] = "0.5", ["AMDL\\RecoilMaxPerShot"] = "2", ["AMDL\\RecoilHipMult"] = "1.5",
            ["AMDL\\RecoilDiminishSpringForce"] = "30", ["AMDL\\RecoilDiminishSightsMult"] = "0.8",
            ["AMDL\\RecoilArc"] = "45", ["AMDL\\RecoilArcRotate"] = "-90", ["AMDL\\RunawayRecoilShots"] = "4",
        });
        Assert.Equal(new WeaponRecoil(0.5, 2, 1.5, 4, new WeaponRecoilCurve(30, 0.8, 45, -90)), info.Recoil);
    }

    [Fact]
    public void RecoilIsAbsentWithoutAnAimModelOrItsFields()
    {
        Assert.Null(GunWithAim(new() { ["AMDL\\RecoilMinPerShot"] = "1" }, aimKey: null).Recoil);
        Assert.Null(GunWithAim(new()).Recoil);
        Assert.Null(WeaponInfo.Read(_ => null, p => p == "WEAP\\AimModel" ? "00ABCD:Fallout4.esm" : null).Recoil);
        Assert.Equal(0, GunWithAim(new() { ["AMDL\\RecoilMaxPerShot"] = "-3" }).Recoil!.MaxPerShot);
    }

    [Fact]
    public void RecoilMagnitudeInterpolatesBetweenMinAndMaxAndClamps()
    {
        var r = new WeaponRecoil(1, 3, 1, 0, new WeaponRecoilCurve(0, 0, 0, 0));
        Assert.Equal(1, r.Magnitude(0));
        Assert.Equal(2, r.Magnitude(0.5));
        Assert.Equal(3, r.Magnitude(7));
        Assert.Equal(1, r.Magnitude(-1));
        Assert.Equal(1, r.Magnitude(double.NaN));
        Assert.Equal(1, new WeaponRecoil(3, 1, 1, 0, new WeaponRecoilCurve(0, 0, 0, 0)).Magnitude(0));
    }

    [Fact]
    public void RecoilPitchKickIsDegreesInRadiansScaledByHipMultOnlyOffSights()
    {
        var r = new WeaponRecoil(1, 3, 1.5, 0, new WeaponRecoilCurve(0, 0, 0, 0));
        Assert.Equal(2 * Math.PI / 180, r.PitchKickRadians(0.5, aiming: true), 12);
        Assert.Equal(3 * Math.PI / 180, r.PitchKickRadians(0.5, aiming: false), 12);
    }

    [Fact]
    public void RecoilPitchKickTreatsAnUnsetHipMultAsOneAndClampsTheSample()
    {
        var r = new WeaponRecoil(1, 3, 0, 0, new WeaponRecoilCurve(0, 0, 0, 0));
        Assert.Equal(3 * Math.PI / 180, r.PitchKickRadians(9, aiming: false), 12);
        Assert.Equal(1 * Math.PI / 180, r.PitchKickRadians(double.NaN, aiming: false), 12);
    }

    [Fact]
    public void OnlyShotsCarryRecoilToTheHandOff()
    {
        var recoil = new WeaponRecoil(1, 2, 1, 0, new WeaponRecoilCurve(0, 0, 0, 0));
        var (gun, _, shots) = Ready(Gun() with { Links = Gun().Links with { Recoil = recoil } }, clip: 6);
        Assert.Equal(FireResult.Fired, gun.Fire());
        Assert.Equal(recoil, Assert.Single(shots).Recoil);
        var (bat, _, swings) = Ready(Bat() with { Links = Bat().Links with { Recoil = recoil } });
        Assert.Equal(FireResult.Fired, bat.Fire());
        Assert.Null(Assert.Single(swings).Recoil);
    }

    [Fact]
    public void StaffAnimationTypeIsClassedRanged()
    {
        Assert.Equal(WeaponKind.Ranged, OfType(8).Kind);
        Assert.True(new WeaponController(new PlayerItems()).Equip("STAFF", OfType(8)));
        Assert.Equal(WeaponKind.Other, OfType(12).Kind);
    }

    [Fact]
    public void SpeedReadsFromTheRecordAndScalesTheCooldown()
    {
        Assert.Equal(1.5, WeaponInfo.Read(p => p == "WEAP\\Speed" ? "1.5" : null, _ => null).Speed);
        Assert.Equal(0, WeaponInfo.Read(p => p == "WEAP\\Speed" ? "-1" : null, _ => null).Speed);
        var fast = Gun(fire: 0.5) with { Timing = Gun(fire: 0.5).Timing with { Performance = Gun(fire: 0.5).Timing.Performance with { Speed = 2 } } };
        Assert.Equal(0.25, fast.Scaled(0.5));
        Assert.Equal(0.5, Gun().Scaled(0.5));
        Assert.Equal(0.5, (Gun() with { Timing = Gun().Timing with { Performance = Gun().Timing.Performance with { Speed = double.NaN } } }).Scaled(0.5));
        var (c, _, _) = Ready(fast, clip: 2);
        Assert.Equal(FireResult.Fired, c.Fire());
        c.Update(0.25);
        Assert.Equal(FireResult.Fired, c.Fire());
    }

    [Fact]
    public void ReachScalesTheCombatDistanceSettingIntoMeters()
    {
        Assert.Equal(0.8 * 141 / 70, WeaponReach.Meters(0.8, 141, 70));
        Assert.Null(WeaponReach.Meters(0, 141, 70));
        Assert.Null(WeaponReach.Meters(0.8, 0, 70));
        Assert.Null(WeaponReach.Meters(-1, 141, 70));
        Assert.Null(WeaponReach.Meters(0.8, double.NaN, 70));
        Assert.Null(WeaponReach.Meters(0.8, 141, 0));
    }
}

public sealed class WeaponHeldTests
{
    const string Gun = "000F01:Fallout4.esm";
    const string Scope = "000AAA:Fallout4.esm";
    static readonly WeaponInfo Pistol = new(new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    [Fact]
    public void AWeaponMovedToAContainerIsNoLongerEquipped()
    {
        var items = new PlayerItems();
        items.Add(Gun, 1);
        var controller = new WeaponController(items);
        controller.Equip(Gun, Pistol, 3);
        controller.Draw();
        var chest = new PlayerItems();
        items.MoveTo(chest, Gun, 1);

        controller.SyncHeld();

        Assert.Null(controller.WeaponKey);
        Assert.Equal(WeaponState.None, controller.State);
    }

    [Fact]
    public void AModAppliedToTheEquippedWeaponRefreshesItsState()
    {
        var items = new PlayerItems();
        items.Add(Gun, 1);
        var controller = new WeaponController(items);
        controller.Equip(Gun, Pistol, 3);
        var modded = new ItemState([Scope], 1.0, 0);
        items.Transform(Gun, ItemState.Plain, modded);

        controller.SyncHeld();

        Assert.Equal(Gun, controller.WeaponKey);
        Assert.Equal(modded, controller.Item);
    }

    [Fact]
    public void ARestoredWeaponThePlayerNoLongerHoldsIsNotEquipped()
    {
        var controller = new WeaponController(new PlayerItems());
        controller.Restore(new WeaponSave(Gun, 3, true, ItemState.Plain), _ => Pistol);
        Assert.Null(controller.WeaponKey);
    }
}

public sealed class ObjectModTests
{
    private const string Plain = "000A01:Fallout4.esm";
    private const string Damage = "000B01:Fallout4.esm";
    private const string Auto = "000B02:Fallout4.esm";
    private const string Mag = "000B03:Fallout4.esm";

    private static uint F(float v) => BitConverter.SingleToUInt32Bits(v);

    private static OmodPropertyEntry Row(byte type, byte fn, ushort prop, uint v1) => new(type, fn, prop, v1, 0, 0f, null);

    private static WeaponInfo Rifle() => new(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0)), new WeaponLinks(null, null, null));

    private sealed class Mods(Dictionary<string, OmodPropertyEntry[]> rows) : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string key) => rows.GetValueOrDefault(key);
    }

    private static readonly Dictionary<string, OmodPropertyEntry[]> Rows = new(StringComparer.OrdinalIgnoreCase)
    {
        [Damage] = [Row(1, 1, WeaponProperty.AttackDamage, F(0.25f))],
        [Auto] = [Row(2, 0, WeaponProperty.IsAutomatic, 1), Row(1, 1, WeaponProperty.AttackDamage, F(-0.5f)), Row(1, 1, 30, F(0.2f))],
        [Mag] = [Row(0, 2, WeaponProperty.AmmoCapacity, 10), Row(1, 1, WeaponProperty.MaxRange, F(0.5f))],
    };

    [Fact]
    public void MulAddScalesTheBaseByOnePlusValueAndIgnoresOtherProperties()
    {
        var info = ObjectModMath.Apply(Rifle(), Rows[Damage]);
        Assert.Equal(25, info.BaseDamage);
        Assert.Equal(Rifle() with { Core = Rifle().Core with { BaseDamage = 25 } }, info);
        Assert.Equal(10, ObjectModMath.Apply(Rifle(), Rows[Auto]).BaseDamage);
    }

    [Fact]
    public void IntAddSetAndBoolSetApply()
    {
        var info = ObjectModMath.Apply(Rifle(), Rows[Mag]);
        Assert.Equal(40, info.Capacity);
        Assert.Equal(4500, info.MaxRange);
        var auto = ObjectModMath.Apply(Rifle(), Rows[Auto]);
        Assert.True(auto.Automatic);
        Assert.False(Rifle().Automatic);
        Assert.False(ObjectModMath.Apply(auto, [Row(2, 0, WeaponProperty.IsAutomatic, 0)]).Automatic);
        Assert.True(ObjectModMath.Apply(Rifle(), [Row(2, 2, WeaponProperty.IsAutomatic, 1)]).Automatic);
        Assert.False(ObjectModMath.Apply(auto, [Row(2, 1, WeaponProperty.IsAutomatic, 0)]).Automatic);
        Assert.Equal(7, ObjectModMath.Apply(Rifle(), [Row(0, 0, WeaponProperty.AmmoCapacity, 7)]).Capacity);
        Assert.Equal(0, ObjectModMath.Apply(Rifle(), [Row(0, 2, WeaponProperty.AmmoCapacity, unchecked((uint)-40))]).Capacity);
        Assert.Equal(0, ObjectModMath.Apply(Rifle(), [Row(1, 0, WeaponProperty.AmmoCapacity, F(-5f))]).Capacity);
        Assert.Equal(25, ObjectModMath.Apply(Rifle(), [Row(0, 2, WeaponProperty.AmmoCapacity, unchecked((uint)-5))]).Capacity);
        Assert.Equal(int.MaxValue, ObjectModMath.Apply(Rifle(), [Row(1, 0, WeaponProperty.AmmoCapacity, F(3e9f))]).Capacity);
    }

    [Fact]
    public void ResultsClampAtZeroAndUnsupportedRowsAreSkipped()
    {
        Assert.Equal(0, ObjectModMath.Apply(Rifle(), [Row(1, 1, WeaponProperty.AttackDamage, F(-2f))]).BaseDamage);
        Assert.Equal(0, ObjectModMath.Apply(Rifle(), [Row(1, 0, WeaponProperty.AttackDamage, F(float.NaN))]).BaseDamage);
        Assert.Equal(Rifle(), ObjectModMath.Apply(Rifle(), [Row(0, 1, WeaponProperty.AttackDamage, 5)]));
        Assert.Equal(Rifle(), ObjectModMath.Apply(Rifle(), [Row(3, 0, WeaponProperty.AttackDamage, 5)]));
        Assert.Equal(Rifle(), ObjectModMath.Apply(Rifle(), [Row(1, 9, WeaponProperty.AttackDamage, F(5))]));
        Assert.Equal(Rifle(), ObjectModMath.Apply(Rifle(), [Row(1, 0, WeaponProperty.IsAutomatic, 1)]));
    }

    [Fact]
    public void RowsApplyInOrder()
    {
        var info = ObjectModMath.Apply(Rifle(), [Row(1, 2, WeaponProperty.AttackDamage, F(10f)), Row(1, 1, WeaponProperty.AttackDamage, F(0.5f))]);
        Assert.Equal(40, info.BaseDamage);
        var rev = ObjectModMath.Apply(Rifle(), [Row(1, 1, WeaponProperty.AttackDamage, F(0.5f)), Row(1, 2, WeaponProperty.AttackDamage, F(10f))]);
        Assert.Equal(40, rev.BaseDamage);
    }

    [Fact]
    public void ControllerReportsTheModdedStatsAndTheyReachTheAttack()
    {
        var store = new PlayerItems();
        store.Add("AMMO1", 50);
        var c = new WeaponController(store, mods: new Mods(Rows));
        var hits = new List<WeaponAttack>();
        c.Attacked += hits.Add;
        Assert.True(c.Equip("W", Rifle(), clip: 100, item: new ItemState([Mag, Damage])));
        Assert.Equal(40, c.Weapon!.Capacity);
        Assert.Equal(40, c.Clip);
        Assert.Equal(30, Rifle().Capacity);
        c.Draw();
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Equal(25, hits[0].Damage);
        Assert.Equal(30, hits[0].TotalDamage);
        Assert.Equal(4500, hits[0].MaxRange);
        Assert.Equal(39, c.Clip);
    }

    [Fact]
    public void PlainItemsUnknownModsAndNoRecordsLeaveTheStatsAlone()
    {
        var c = new WeaponController(new PlayerItems(), mods: new Mods(Rows));
        c.Equip("W", Rifle());
        Assert.Equal(Rifle(), c.Weapon);
        c.Equip("W", Rifle(), item: new ItemState([Plain]));
        Assert.Equal(Rifle(), c.Weapon);
        var bare = new WeaponController(new PlayerItems());
        bare.Equip("W", Rifle(), item: new ItemState([Damage]));
        Assert.Equal(Rifle(), bare.Weapon);
        c.Equip("W", Rifle(), item: new ItemState([Damage]));
        c.Equip("W", Rifle());
        Assert.Equal(20, c.Weapon!.BaseDamage);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth;
using Xunit;

public class ActorStateTargetTests
{
    static ActorState Spawn(ActorProtection protection = ActorProtection.None, float? health = 100f)
    {
        var state = new ActorState(10, null) { Protection = protection };
        if (health is { } max) state.SetHealth(max);
        return state;
    }

    static EffectSpec Damage(double amount, double seconds = 0) => new(TrackedActorValue.Health, EffectKind.Damage, amount, seconds);

    static EffectSpec Restore(double amount, double seconds = 0) => new(TrackedActorValue.Health, EffectKind.Restore, amount, seconds);

    [Fact]
    public void AcceptedLethalDamageReportsHitBeforeDeathAndRejectsLaterHits()
    {
        var state = Spawn();
        var events = new System.Collections.Generic.List<string>();
        state.Died += _ => events.Add("death");
        Assert.True(state.Damage(100, "attacker", () => events.Add("hit")));
        Assert.False(state.Damage(1, "attacker", () => events.Add("extra hit")));
        Assert.Equal(new[] { "hit", "death" }, events);
    }

    [Fact]
    public void AnEssentialActorReportsGoingDownOnceAndOthersNever()
    {
        var essential = Spawn(ActorProtection.Essential);
        var mortal = Spawn();
        var downs = new System.Collections.Generic.List<ActorState>();
        essential.WentDown += downs.Add;
        mortal.WentDown += downs.Add;
        essential.Damage(500, null);
        essential.Damage(500, null);
        mortal.Damage(500, null);
        Assert.Same(essential, Assert.Single(downs));
    }

    [Fact]
    public void RefusedDamageDoesNotReportAHit()
    {
        var state = Spawn(ActorProtection.Invulnerable);
        var hits = 0;
        Assert.False(state.Damage(10, null, () => hits++));
        Assert.Equal(0, hits);
    }

    [Fact]
    public void HealRaisesHealthUpToTheMaximumAndRefusesDeadFullOrUnsetActors()
    {
        var state = Spawn();
        state.Damage(60f, null);
        Assert.True(state.Heal(20f));
        Assert.Equal(60f, state.Health);
        Assert.True(state.Heal(500f));
        Assert.Equal(100f, state.Health);
        Assert.False(state.Heal(5f));
        Assert.False(Spawn(health: null).Heal(5f));
        var dead = Spawn();
        dead.Kill(null);
        Assert.False(dead.Heal(5f));
        Assert.Equal(0f, dead.Health);
        var live = Spawn();
        live.Damage(10f, null);
        Assert.False(live.Heal(0f));
        Assert.False(live.Heal(float.NaN));
        Assert.Equal(90f, live.Health);
    }

    [Fact]
    public void DamageAndRestoreThroughTheApplierMoveTheActorStateHealth()
    {
        var state = Spawn();
        var target = new ActorStateTarget(state);
        var applier = new EffectApplier();
        Assert.True(applier.Apply(target, Damage(30)).Accepted);
        Assert.Equal(70f, state.Health);
        Assert.True(applier.Apply(target, Restore(10)).Accepted);
        Assert.Equal(80f, state.Health);
    }

    [Fact]
    public void ATimedDrainOnAnActorKillsItAndStopsRunning()
    {
        var state = Spawn(health: 20f);
        var killed = 0;
        state.Died += _ => killed++;
        var applier = new EffectApplier();
        applier.Apply(new ActorStateTarget(state), Damage(40, 4));
        applier.Tick(2);
        Assert.True(state.IsDead);
        Assert.Equal(1, killed);
        applier.Tick(1);
        Assert.Equal(0, applier.Active);
        Assert.Equal(1, killed);
    }

    [Fact]
    public void ProtectionRulesStillApplyThroughTheTarget()
    {
        var invulnerable = Spawn(ActorProtection.Invulnerable);
        Assert.Equal("target unchanged", new EffectApplier().Apply(new ActorStateTarget(invulnerable), Damage(50)).Reason);
        Assert.Equal(100f, invulnerable.Health);
        var essential = Spawn(ActorProtection.Essential);
        Assert.True(new EffectApplier().Apply(new ActorStateTarget(essential), Damage(500)).Accepted);
        Assert.Equal(1f, essential.Health);
        Assert.False(essential.IsDead);
    }

    [Fact]
    public void AnActorWithUnsetHealthCannotBeChanged()
    {
        var state = Spawn(health: null);
        var applier = new EffectApplier();
        Assert.Equal("target unchanged", applier.Apply(new ActorStateTarget(state), Damage(5)).Reason);
        Assert.Equal("target unchanged", applier.Apply(new ActorStateTarget(state), Restore(5)).Reason);
        Assert.Null(state.Health);
    }

    [Fact]
    public void ADeadActorIsRefusedByTheApplier()
    {
        var state = Spawn();
        state.Kill("x");
        var applier = new EffectApplier();
        Assert.Equal("target is dead", applier.Apply(new ActorStateTarget(state), Damage(5)).Reason);
        Assert.Equal("target is dead", applier.Apply(new ActorStateTarget(state), Restore(5)).Reason);
    }

    [Fact]
    public void ADamageRouteIsUsedForDamageAndRestoreBypassesIt()
    {
        var state = Spawn();
        state.Damage(50f, null);
        var routed = 0f;
        var target = new ActorStateTarget(state, amount => { routed += amount; return state.Damage(amount, null); });
        var applier = new EffectApplier();
        Assert.True(applier.Apply(target, Damage(12)).Accepted);
        Assert.Equal(12f, routed);
        Assert.Equal(38f, state.Health);
        Assert.True(applier.Apply(target, Restore(10)).Accepted);
        Assert.Equal(12f, routed);
        Assert.Equal(48f, state.Health);
    }

    [Fact]
    public void AnEssentialActorAtOneHealthReportsDamageUnchanged()
    {
        var state = Spawn(ActorProtection.Essential);
        state.Damage(99f, null);
        Assert.Equal(1f, state.Health);
        var target = new ActorStateTarget(state);
        Assert.False(target.Change(TrackedActorValue.Health, -5));
        Assert.Equal("target unchanged", new EffectApplier().Apply(target, Damage(5)).Reason);
        Assert.Equal(1f, state.Health);
        Assert.False(state.IsDead);
    }

    [Fact]
    public void ARetiredNodeReadsAsDeadSoARunningEffectStopsTouchingIt()
    {
        var state = Spawn();
        var valid = true;
        var routed = 0;
        var target = new ActorStateTarget(state, _ => { routed++; return true; }, () => valid);
        var applier = new EffectApplier();
        applier.Apply(target, Damage(10, 10));
        applier.Tick(1);
        Assert.Equal(1, routed);
        valid = false;
        Assert.True(target.IsDead);
        applier.Tick(1);
        Assert.Equal(1, routed);
        Assert.Equal(0, applier.Active);
    }

    [Fact]
    public void OnlyHealthIsTrackedForAnActor()
    {
        var target = new ActorStateTarget(Spawn());
        Assert.True(target.Tracks(TrackedActorValue.Health));
        Assert.False(target.Tracks(TrackedActorValue.ActionPoints));
        Assert.Equal("actor value not tracked", new EffectApplier().Apply(target, new EffectSpec(TrackedActorValue.ActionPoints, EffectKind.Damage, 5)).Reason);
    }
}


}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;



public class PowerArmorDrainFeedTests
{
    private static (PowerArmorSession Session, PowerArmorFrame Frame) Armored(PowerArmorDrain? model)
    {
        var items = new PlayerItems();
        var s = new PowerArmorSession(t => true, k => k == "core", items) { Model = model };
        items.Add("core", 1);
        var frame = s.Frame("ref1");
        s.InsertCore(frame, "core", 1, items);
        s.Enter(frame);
        return (s, frame);
    }

    [Fact]
    public void Capacity_comes_from_the_installed_core_and_is_never_invented()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:fo4.esm", "GMST", "fPowerArmorPowerDrainPerSecondRunning").Scalars[PickpocketSettings.FloatPath] = "0.05";
        Assert.Equal(0, PowerArmorDrain.Read(reader).Capacity);
        Assert.Equal(0, PowerArmorDrain.Read(reader, null).Capacity);
        Assert.Equal(0, PowerArmorDrain.Read(reader, 0).Capacity);
        Assert.Equal(0, PowerArmorDrain.Read(reader, -5).Capacity);
        var model = PowerArmorDrain.Read(reader, 250);
        Assert.Equal(250, model.Capacity);
        Assert.Equal(0.05, model.Rates.PerSecondRunning, 6);
    }

    [Fact]
    public void Battery_damage_rate_comes_from_the_avif_default_via_its_dfob()
    {
        var reader = new FakeRecordReader();
        Assert.Equal(0, PowerArmorDrain.BatteryDamageRate(reader));
        reader.Add("000010:fo4.esm", "DFOB", PowerArmorDrain.BatteryDamageRateDefaultObject)
            .Scalars["DFOB\\Object"] = "000011:fo4.esm";
        var avif = reader.Add("000011:fo4.esm", "AVIF", "PABatteryDamageRate");
        avif.Scalars[PowerArmorDrain.BatteryDamageRatePath] = "1";
        avif.Scalars[PowerArmorDrain.BatteryDamageRateFlagsPath] = "2048";
        Assert.Equal(1, PowerArmorDrain.BatteryDamageRate(reader));
        avif.Scalars[PowerArmorDrain.BatteryDamageRatePath] = "2.5";
        Assert.Equal(2.5, PowerArmorDrain.BatteryDamageRate(reader));
        avif.Scalars[PowerArmorDrain.BatteryDamageRatePath] = "0";
        Assert.Equal(1, PowerArmorDrain.BatteryDamageRate(reader));
        avif.Scalars[PowerArmorDrain.BatteryDamageRateFlagsPath] = "0";
        Assert.Equal(0, PowerArmorDrain.BatteryDamageRate(reader));
        avif.Scalars.Remove(PowerArmorDrain.BatteryDamageRatePath);
        Assert.Equal(0, PowerArmorDrain.BatteryDamageRate(reader));
    }

    [Fact]
    public void Piece_facts_come_from_the_records_parser()
    {
        var reader = new FakeRecordReader();
        var armo = reader.Add("000020:fo4.esm", "ARMO", "Armor_Power_Torso");
        armo.Scalars["ARMO\\Health"] = "320";
        armo.Scalars["ARMO\\ArmorRating"] = "240";
        var facts = PowerArmorPieceFacts.Read(reader, "000020:fo4.esm");
        Assert.Equal(new PowerArmorPieceFacts(320, 240), facts);
        armo.Scalars["ARMO\\Health"] = "0";
        Assert.Null(PowerArmorPieceFacts.Read(reader, "000020:fo4.esm"));
        armo.Scalars["ARMO\\Health"] = "not a number";
        Assert.Null(PowerArmorPieceFacts.Read(reader, "000020:fo4.esm"));
        armo.Scalars["ARMO\\Health"] = "100";
        armo.Scalars["ARMO\\ArmorRating"] = "-3";
        Assert.Equal(new PowerArmorPieceFacts(100, 0), PowerArmorPieceFacts.Read(reader, "000020:fo4.esm"));
        reader.Add("000021:fo4.esm", "AMMO", "AmmoFusionCore").Scalars["AMMO\\Health"] = "500";
        Assert.Null(PowerArmorPieceFacts.Read(reader, "000021:fo4.esm"));
        Assert.Null(PowerArmorPieceFacts.Read(reader, "000099:fo4.esm"));
        Assert.Null(PowerArmorPieceFacts.Read(reader, ""));
    }

    [Fact]
    public void Absolute_damage_scales_by_armo_health_and_falls_back_without_facts()
    {
        Assert.Equal(0.25, PowerArmorPieceDamage.FractionFor(50, new PowerArmorPieceFacts(200, 10), 0.9), 6);
        Assert.Equal(1, PowerArmorPieceDamage.FractionFor(9999, new PowerArmorPieceFacts(200, 10), 0.9), 6);
        Assert.Equal(0.9, PowerArmorPieceDamage.FractionFor(50, null, 0.9), 6);
        Assert.Equal(0.9, PowerArmorPieceDamage.FractionFor(50, new PowerArmorPieceFacts(0, 10), 0.9), 6);
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(), 500));
        frame.PieceFacts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>
        {
            [PowerArmorPartId.Torso] = new(200, 240),
            [PowerArmorPartId.Head] = new(100, 100),
        };
        s.DamagePartAbsolute(PowerArmorPartId.Torso, 50);
        Assert.Equal(0.75, frame.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
        s.DamagePartAbsolute(PowerArmorPartId.LeftLeg, 50);
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.LeftLeg)!.Value, 6);
        s.DamagePartAbsolute(PowerArmorPartId.LeftLeg, 50, fallbackFraction: 0.4);
        Assert.Equal(0.6, frame.ConditionOf(PowerArmorPartId.LeftLeg)!.Value, 6);
        Assert.Equal(340, s.TotalArmorRating, 6);
        frame.SetCondition(PowerArmorPartId.Head, 0);
        Assert.Equal(240, s.TotalArmorRating, 6);
    }

    [Fact]
    public void Damage_spread_absolute_distributes_by_armo_health()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(), 500));
        Assert.False(s.DamageSpreadAbsolute(120, 100));
        Assert.All(frame.Parts, p => Assert.Equal(1, p.Condition));
        frame.PieceFacts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>
        {
            [PowerArmorPartId.Torso] = new(200, 240),
            [PowerArmorPartId.Head] = new(100, 100),
        };
        Assert.True(s.DamageSpreadAbsolute(120, 100));
        Assert.Equal(0.7, frame.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
        Assert.Equal(0.4, frame.ConditionOf(PowerArmorPartId.Head)!.Value, 6);
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.LeftLeg)!.Value, 6);
    }

    [Fact]
    public void Damage_feed_uses_armo_health_when_facts_are_wired()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(), 500));
        frame.PieceFacts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>
        {
            [PowerArmorPartId.Torso] = new(200, 240),
            [PowerArmorPartId.Head] = new(100, 100),
        };
        var feed = new PowerArmorDamageFeed(s);
        feed.Tick(100, 100);
        feed.Tick(90, 100); // 10 absolute damage → 5 per known piece → Torso -5/200, Head -5/100
        Assert.Equal(0.975, frame.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
        Assert.Equal(0.95, frame.ConditionOf(PowerArmorPartId.Head)!.Value, 6);
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.LeftLeg)!.Value, 6);
    }

    [Fact]
    public void A_hit_wears_only_the_struck_piece_by_the_limb_formula()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(), 500));
        s.Settings = new PowerArmorSettings { Limb = new PowerArmorLimbRule(0.5, 10, 2, 20, 1, 0.1, 0.9, 80) };
        var facts = new PowerArmorPieceFacts(200, 40);

        var first = s.Strike(PowerArmorPartId.Torso, 100, 0, facts);

        Assert.Equal(new PowerArmorPieceStrike(0.7, false, true), first);
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.Head));
        Assert.Equal(new PowerArmorPieceStrike(0.4, false, false), s.Strike(PowerArmorPartId.Torso, 100, 0, facts));
        s.Strike(PowerArmorPartId.Torso, 100, 0, facts);
        Assert.Equal(new PowerArmorPieceStrike(0, true, false), s.Strike(PowerArmorPartId.Torso, 100, 0, facts));
        Assert.Null(s.Strike(PowerArmorPartId.Torso, 100, 0, facts));
    }

    [Fact]
    public void An_unrated_piece_takes_the_whole_hit_and_health_is_truncated()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(), 500));
        s.Settings = new PowerArmorSettings { Limb = new PowerArmorLimbRule(0.5, 10, 2, 20, 1, 0.1, 0.9), PartDamageMultiplier = 2 };

        s.Strike(PowerArmorPartId.LeftLeg, 30, 0, new PowerArmorPieceFacts(200, 0));
        s.Strike(PowerArmorPartId.Head, 1, 40, new PowerArmorPieceFacts(200, 0));

        Assert.Equal(0.7, frame.ConditionOf(PowerArmorPartId.LeftLeg)!.Value, 6);
        Assert.Equal(0.995, frame.ConditionOf(PowerArmorPartId.Head)!.Value, 6);
        Assert.Equal(10, s.Settings.Limb!.PieceDamage(100, 100000), 6);
    }

    [Fact]
    public void Total_armor_rating_counts_only_standing_pieces()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(), 500));
        frame.PieceFacts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>
        {
            [PowerArmorPartId.Torso] = new(200, 240),
            [PowerArmorPartId.Head] = new(100, 100),
        };
        Assert.Equal(340, s.TotalArmorRating, 6);
        frame.SetCondition(PowerArmorPartId.Head, 0);
        Assert.Equal(240, s.TotalArmorRating, 6);
    }

    [Fact]
    public void Hud_minutes_and_core_units_come_from_the_gmst_model()
    {
        var (s, _) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 0.05), 500, DamageRate: 1));
        Assert.Equal(167, s.Current!.CoreMinutesRemaining);
        Assert.Equal(500, s.CoreUnitsRemaining);
        var hud = new PowerArmorHudModel();
        hud.Sync(s);
        Assert.Equal("167 min", hud.CoreMinutesText);
        Assert.Equal(100, hud.CorePercent);
    }

    [Fact]
    public void Per_piece_facts_survive_a_save_round_trip_and_legacy_saves_load_without_them()
    {
        var (s, frame0) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(), 500));
        frame0.PieceFacts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>
        {
            [PowerArmorPartId.Torso] = new(320, 240),
            [PowerArmorPartId.Head] = new(140, 220),
        };
        var sections = ContainerStateSave.Sections(new ContainerLedger { PowerArmor = s.Capture() }, new PlayerItems());
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(sections, loaded, new PlayerItems());
        Assert.NotNull(loaded.PowerArmor);
        var loadedRef = loaded.PowerArmor!.Frames[0].Ref;
        Assert.Equal(new[] { 320.0, 240.0 }, loaded.PowerArmor.FramePieceFacts![loadedRef]["Torso"]);
        Assert.Equal(new[] { 140.0, 220.0 }, loaded.PowerArmor.FramePieceFacts[loadedRef]["Head"]);
        var restored = new PowerArmorSession(t => true, _ => false, new PlayerItems());
        restored.Restore(loaded.PowerArmor);
        var frame = restored.Occupied!;
        Assert.Equal(new PowerArmorPieceFacts(320, 240), restored.PieceFactsOf(frame)![PowerArmorPartId.Torso]);
        restored.DamagePartAbsolute(PowerArmorPartId.Head, 70);
        Assert.Equal(0.5, frame.ConditionOf(PowerArmorPartId.Head)!.Value, 6);
        var recaptured = restored.Capture();
        Assert.Equal(new[] { 320.0, 240.0 }, recaptured!.FramePieceFacts![recaptured.Frames[0].Ref]["Torso"]);
        var legacy = new PowerArmorSave(null, [new PowerArmorFrameSave("ref2", "", null, 0)]);
        restored.Restore(legacy);
        Assert.Null(restored.PieceFactsOf(restored.Frame("ref2")));
        Assert.Equal(6, restored.Frame("ref2").Parts.Count);
    }

    [Fact]
    public void Model_assigned_after_construction_drains_and_none_stays_inert()
    {
        var (s, frame) = Armored(null);
        s.Drain(PowerArmorDrainKind.Running, 10);
        Assert.Equal(1, frame.CoreCharge);
        s.Model = new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 5), 100, DamageRate: 1);
        s.Drain(PowerArmorDrainKind.Running, 10);
        Assert.Equal(0.5, frame.CoreCharge, 6);
    }

    [Fact]
    public void Sprinting_drains_running_rate_per_second_and_walking_does_not()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 10), 100, DamageRate: 1));
        var feed = new PowerArmorDrainFeed(s);
        feed.Tick(0.5, false, 100);
        Assert.Equal(1, frame.CoreCharge);
        feed.Tick(0.5, true, 100);
        Assert.Equal(0.95, frame.CoreCharge, 6);
    }

    [Fact]
    public void Only_action_points_spent_since_the_last_tick_drain()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(PerActionPoint: 1), 100, DamageRate: 1));
        var feed = new PowerArmorDrainFeed(s);
        feed.Tick(0.1, false, 100);
        Assert.Equal(1, frame.CoreCharge);
        feed.Tick(0.1, false, 90);
        Assert.Equal(0.9, frame.CoreCharge, 6);
        feed.Tick(0.1, false, 95);
        Assert.Equal(0.9, frame.CoreCharge, 6);
        feed.Tick(0.1, false, 85);
        Assert.Equal(0.8, frame.CoreCharge, 6);
    }

    [Fact]
    public void Feed_outside_the_armor_does_nothing()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(5, 5), 100));
        s.Exit();
        var feed = new PowerArmorDrainFeed(s);
        feed.Tick(1, true, 100);
        feed.Tick(1, true, 0);
        Assert.Equal(1, frame.CoreCharge);
    }
}




}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using System.Text;
using Xunit;


public class DefaultItemModsTests
{
    const string Rifle = "000A01:Fallout4.esm";
    const string Vest = "000A02:Fallout4.esm";
    const string ModA = "000B01:Fallout4.esm";
    const string ModB = "000B02:Fallout4.esm";
    const string ModC = "000B03:Fallout4.esm";
    const string ModD = "000B04:Fallout4.esm";
    const string NotAMod = "000B05:Fallout4.esm";
    const string BarrelSlot = "000C01:Fallout4.esm";
    const string Steel = "000D01:Fallout4.esm";
    const string BarrelRecipe = "000E01:Fallout4.esm";
    const string DefaultLoose = "000B11:Fallout4.esm";
    const string Weapon = "1346454871";

    static FakeRecordReader Reader(string[] flags, string[] counts, string[] words)
    {
        var reader = new FakeRecordReader();
        var rifle = reader.Add(Rifle, "WEAP", name: "Rifle");
        rifle.Lists["WEAP\\ObjectTemplateDefault"] = flags;
        rifle.Lists["WEAP\\ObjectTemplateIncludeCount"] = counts;
        rifle.Lists["WEAP\\ObjectTemplateIncludeMod"] = words;
        rifle.RawForms[0xB01] = ModA;
        rifle.RawForms[0xB02] = ModB;
        rifle.RawForms[0xB03] = ModC;
        rifle.RawForms[0xB04] = ModD;
        rifle.RawForms[0xB05] = NotAMod;
        foreach (var mod in new[] { ModA, ModB, ModC, ModD }) reader.Add(mod, "OMOD");
        reader.Add(NotAMod, "MISC");
        return reader;
    }

    static string[] Mods(ItemState state) => state.Mods.ToArray();

    [Fact]
    public void The_first_default_combination_supplies_the_includes_after_skipping_earlier_combinations()
    {
        var reader = Reader(["0", "1", "1"], ["1", "2", "1"], ["2819", "2817", "2818", "2819"]);
        Assert.Equal([ModA, ModB], Mods(new DefaultItemMods().For(reader, Rifle)));
    }

    [Fact]
    public void A_default_combination_at_index_zero_takes_its_own_includes()
    {
        var reader = Reader(["1", "0"], ["2", "1"], ["2817", "2818", "2819"]);
        Assert.Equal([ModA, ModB], Mods(new DefaultItemMods().For(reader, Rifle)));
    }

    [Fact]
    public void The_enum_text_true_counts_as_a_default_flag()
    {
        var reader = Reader(["False", "True"], ["1", "1"], ["2817", "2818"]);
        Assert.Equal([ModB], Mods(new DefaultItemMods().For(reader, Rifle)));
    }

    [Fact]
    public void An_include_that_is_not_an_omod_or_does_not_resolve_is_dropped_and_duplicates_collapse()
    {
        var reader = Reader(["1"], ["4"], ["2821", "2817", "2817", "99"]);
        Assert.Equal([ModA], Mods(new DefaultItemMods().For(reader, Rifle)));
    }

    [Fact]
    public void No_default_combination_gives_a_plain_item()
    {
        var reader = Reader(["0", "0"], ["1", "1"], ["2817", "2818"]);
        Assert.True(new DefaultItemMods().For(reader, Rifle).IsPlain);
    }

    [Fact]
    public void A_default_combination_with_no_includes_gives_a_plain_item()
    {
        var reader = Reader(["1", "0"], ["0", "1"], ["2817"]);
        Assert.True(new DefaultItemMods().For(reader, Rifle).IsPlain);
    }

    [Fact]
    public void Unreadable_or_inconsistent_rows_give_a_plain_item()
    {
        Assert.True(new DefaultItemMods().For(Reader(["1"], ["1", "1"], ["2817", "2818"]), Rifle).IsPlain);
        Assert.True(new DefaultItemMods().For(Reader(["1"], ["x"], ["2817"]), Rifle).IsPlain);
        Assert.True(new DefaultItemMods().For(Reader(["1"], ["3"], ["2817"]), Rifle).IsPlain);
        var missing = Reader(["1"], ["1"], ["2817"]);
        missing.Records[Rifle].Lists.Remove("WEAP\\ObjectTemplateIncludeMod");
        Assert.True(new DefaultItemMods().For(missing, Rifle).IsPlain);
        Assert.True(new DefaultItemMods().For(new FakeRecordReader(), Rifle).IsPlain);
    }

    [Fact]
    public void Armor_reads_the_armor_rows_and_other_records_stay_plain()
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        var vest = reader.Add(Vest, "ARMO");
        vest.Lists["ARMO\\ObjectTemplateDefault"] = ["1"];
        vest.Lists["ARMO\\ObjectTemplateIncludeCount"] = ["1"];
        vest.Lists["ARMO\\ObjectTemplateIncludeMod"] = ["2819"];
        vest.RawForms[0xB03] = ModC;
        Assert.Equal([ModC], Mods(new DefaultItemMods().For(reader, Vest)));
        Assert.True(new DefaultItemMods().For(reader, Steel).IsPlain);
        Assert.True(new DefaultItemMods().For(reader, ModA).IsPlain);
    }

    [Fact]
    public void Turning_the_rule_off_gives_a_plain_item()
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        Assert.True(new DefaultItemMods(new ObjectModRules(ApplyDefaultMods: false)).For(reader, Rifle).IsPlain);
    }

    [Fact]
    public void A_result_is_cached_per_id()
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        var defaults = new DefaultItemMods();
        var first = defaults.For(reader, Rifle);
        reader.Records[Rifle].Lists["WEAP\\ObjectTemplateIncludeMod"] = ["2818"];
        Assert.Same(first, defaults.For(reader, Rifle));
    }

    [Fact]
    public void Add_without_a_state_takes_the_hook_and_every_explicit_path_does_not()
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        var defaults = new DefaultItemMods();
        var items = new PlayerItems { DefaultState = id => defaults.For(reader, id) };
        var modded = new ItemState([ModA]);
        items.Add(Rifle, 2);
        items.Add(Steel, 3);
        Assert.Equal(2, items.CountOf(Rifle, modded));
        Assert.Equal(3, items.CountOf(Steel, ItemState.Plain));
        items.Add(Rifle, ItemState.Plain, 1);
        Assert.Equal(1, items.CountOf(Rifle, ItemState.Plain));
        Assert.True(items.Transform(Rifle, modded, ItemState.Plain));
        Assert.Equal(2, items.CountOf(Rifle, ItemState.Plain));
        var target = new PlayerItems { DefaultState = _ => modded };
        Assert.True(items.MoveTo(target, Rifle, 3));
        Assert.Equal(1, target.CountOf(Rifle, modded));
        Assert.Equal(2, target.CountOf(Rifle, ItemState.Plain));
        items.Add(Rifle, 0);
        Assert.Equal(0, items.CountOf(Rifle));
    }

    [Fact]
    public void Only_base_stacks_frozen_into_the_ledger_take_the_hook()
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        var defaults = new DefaultItemMods();
        var ledger = new ContainerLedger { DefaultState = id => defaults.For(reader, id) };
        var chest = ledger.Freeze("000F10:Fallout4.esm", [new InventoryStack(Rifle, 2), new InventoryStack(Steel, 4)]);
        Assert.Equal(2, chest.CountOf(Rifle, new ItemState([ModA])));
        Assert.Equal(4, chest.CountOf(Steel, ItemState.Plain));
        var kept = ledger.Freeze("000F11:Fallout4.esm", [new ItemEntry(Rifle, ItemState.Plain, 1)]);
        Assert.Equal(1, kept.CountOf(Rifle, ItemState.Plain));
    }

    [Theory]
    [InlineData(1u << 4, "Bullets hurt more.")]
    [InlineData(0u, "")]
    public void A_bench_target_shows_the_description_of_the_mod_flagged_legendary(uint flags, string expected)
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        reader.Records[ModA].Flags = flags;
        reader.Records[ModA].Scalars["DESC"] = "Bullets hurt more.";
        var items = new PlayerItems();
        items.Add(Rifle, new ItemState([ModA]), 1);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.Equal(expected, bench.Targets.Single(t => t.Id.StartsWith("item:" + Rifle)).LegendaryDescription);
    }

    [Fact]
    public void A_craft_on_the_attach_point_of_a_default_mod_replaces_it_and_returns_its_loose_item()
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        reader.Records[Rifle].Lists["WEAP\\AttachParentSlots"] = [BarrelSlot];
        reader.Add(BarrelSlot, "KYWD", "ap_Gun_Barrel");
        reader.Add(Steel, "MISC", name: "Steel");
        reader.Add(DefaultLoose, "MISC", name: "Loose A");
        reader.Records[ModA].Scalars["OMOD\\FormType"] = Weapon;
        reader.Records[ModA].Scalars["OMOD\\AttachPoint"] = BarrelSlot;
        reader.Records[ModA].Scalars["OMOD\\LooseMod"] = DefaultLoose;
        reader.Records[ModB].Scalars["OMOD\\FormType"] = Weapon;
        reader.Records[ModB].Scalars["OMOD\\AttachPoint"] = BarrelSlot;
        var cobj = reader.AddRecipe(BarrelRecipe, ModB, "000F01:Fallout4.esm", [], (Steel, 1));
        cobj.Recipe = cobj.Recipe! with { Bench = null };
        var defaults = new DefaultItemMods();
        var items = new PlayerItems { DefaultState = id => defaults.For(reader, id) };
        items.Add(Steel, 2);
        items.Add(Rifle, 1);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        var target = bench.Targets.Single(t => t.Id.StartsWith("item:" + Rifle)).Id;
        Assert.Equal(["detach:" + ModA], bench.OptionsOf(target, RecordBenchRecipes.DetachSlot).Select(o => o.Id));
        Assert.True(bench.Craft(target, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([ModB])));
        Assert.Equal(1, items.CountOf(DefaultLoose));
    }

    [Fact]
    public void A_world_pickup_takes_the_hook_and_a_dropped_ref_never_does()
    {
        var reader = Reader(["1"], ["1"], ["2817"]);
        var defaults = new DefaultItemMods();
        var items = new PlayerItems { DefaultState = id => defaults.For(reader, id) };
        var states = new DroppedItemStates();
        var pickup = new ItemPickup(items, _ => true, _ => { }, dropped: states);
        pickup.ActivateTarget(new ActivationTarget("000F20:Fallout4.esm", Rifle, "Weapon", new HashSet<string>(), 1));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([ModA])));
        var withMod = states.Remember(new ItemState([ModB]));
        var plain = states.Remember(ItemState.Plain);
        pickup.ActivateTarget(new ActivationTarget(withMod, Rifle, "Weapon", new HashSet<string>(), 1));
        pickup.ActivateTarget(new ActivationTarget(plain, Rifle, "Weapon", new HashSet<string>(), 1));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([ModB])));
        Assert.Equal(1, items.CountOf(Rifle, ItemState.Plain));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([ModA])));
    }
}
}

namespace OpenCw.Ui.Tests.Combat
{
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;




public sealed class RadicleObjectModsTests
{
    private const string Damage = "000B01:Fallout4.esm";
    private const string Mag = "000B03:Fallout4.esm";

    private static uint F(float v) => BitConverter.SingleToUInt32Bits(v);

    private static OmodPropertyEntry Entry(byte type, byte fn, ushort prop, uint v1, uint v2 = 0, FormKey? form = null) =>
        new(type, fn, prop, v1, v2, 0f, form);

    private static WeaponInfo Rifle() => new(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0)), new WeaponLinks(null, null, null));

    private static FakeRecordReader Source()
    {
        var reader = new FakeRecordReader();
        reader.Add(Damage, "OMOD", "mod_damage").OmodRows = [Entry(1, 1, WeaponProperty.AttackDamage, F(0.25f)), Entry(1, 2, 30, F(0.15f))];
        reader.Add(Mag, "OMOD", "mod_mag").OmodRows = [Entry(0, 2, WeaponProperty.AmmoCapacity, 10), Entry(4, 0, WeaponProperty.AmmoCapacity, 0x1234, 0, new FormKey("Fallout4.esm", 0x1234))];
        reader.Add("000B04:Fallout4.esm", "OMOD", "mod_broken");
        reader.OmodFailing.Add("000B04:Fallout4.esm");
        return reader;
    }

    [Fact]
    public void RowsKeepTheRawSlotsAndAKeyIsPassedThrough()
    {
        var reader = Source();
        var rows = new RadicleObjectMods(reader.OmodProperties).Properties("000b01:fallout4.esm")!;
        Assert.Equal(["000b01:fallout4.esm"], reader.OmodCalls);
        Assert.Equal(Entry(1, 1, WeaponProperty.AttackDamage, F(0.25f)), rows[0]);
        Assert.Equal(Entry(1, 2, 30, F(0.15f)), rows[1]);
        Assert.Equal((float?)0.25f, rows[0].FloatValue);
    }

    [Fact]
    public void UnreadableKeysNonWinnersAndRadicleErrorsReadAsNull()
    {
        var mods = new RadicleObjectMods(key => Source().OmodProperties(key));
        Assert.Null(mods.Properties("not a key"));
        Assert.Null(mods.Properties("000B99:Fallout4.esm"));
        Assert.Null(mods.Properties("000B04:Fallout4.esm"));
    }

    [Fact]
    public void AZoomDataSwapTakesTheNewZoomsFovAndKeepsTheFovMods()
    {
        var mods = new RadicleObjectMods(_ => [Entry(4, 0, WeaponProperty.ZoomData, 0x99, 0, new FormKey("Fallout4.esm", 0x99)), Entry(1, 2, WeaponProperty.FovMult, F(0.5f))],
            null, null, _ => 3f);
        var rifle = Rifle() with { Links = new WeaponLinks(null, "000011:Fallout4.esm", null) { ZoomFovMultiplier = 2f } };

        Assert.Equal(3.5f, ObjectModMath.Apply(rifle, [Mag], mods).ZoomFovMultiplier);
    }

    [Fact]
    public void FormValueRowsReachTheMathAsUnmappedAndAreIgnored()
    {
        var rows = new RadicleObjectMods(key => Source().OmodProperties(key)).Properties(Mag)!;
        var info = ObjectModMath.Apply(Rifle(), rows);
        Assert.Equal(40, info.Capacity);
    }

    [Fact]
    public void AModdedWeaponUsesTheStatsReadThroughTheRecords()
    {
        var store = new PlayerItems();
        store.Add("AMMO1", 50);
        var c = new WeaponController(store, mods: new RadicleObjectMods(key => Source().OmodProperties(key)));
        Assert.True(c.Equip("W", Rifle(), clip: 100, item: new ItemState([Mag, Damage, "000B99:Fallout4.esm", "000B04:Fallout4.esm"])));
        Assert.Equal(25, c.Weapon!.BaseDamage);
        Assert.Equal(40, c.Weapon.Capacity);
        Assert.Equal(40, c.Clip);
    }

    [Fact]
    public void ADetachedModRestoresTheStatsOnTheNextSync()
    {
        var store = new PlayerItems();
        store.Add("W", new ItemState([Damage]), 1);
        store.Add("AMMO1", 50);
        var c = new WeaponController(store, mods: new RadicleObjectMods(key => Source().OmodProperties(key)));
        c.Equip("W", Rifle(), clip: 5, item: new ItemState([Damage]));
        Assert.Equal(25, c.Weapon!.BaseDamage);
        store.Transform("W", new ItemState([Damage]), ItemState.Plain);
        c.SyncHeld();
        Assert.Equal(ItemState.Plain, c.Item);
        Assert.Equal(20, c.Weapon!.BaseDamage);
        Assert.Equal(5, c.Clip);
    }

    [Fact]
    public void AMagazineModDetachedClampsTheClip()
    {
        var store = new PlayerItems();
        store.Add("W", new ItemState([Mag]), 1);
        var c = new WeaponController(store, mods: new RadicleObjectMods(key => Source().OmodProperties(key)));
        c.Equip("W", Rifle(), clip: 40, item: new ItemState([Mag]));
        Assert.Equal(40, c.Clip);
        store.Transform("W", new ItemState([Mag]), ItemState.Plain);
        c.SyncHeld();
        Assert.Equal(30, c.Weapon!.Capacity);
        Assert.Equal(30, c.Clip);
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using Xunit;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;


public sealed class ScopeWiringTests
{
    private const string Zoom = "0A1B2C:Fallout4.esm";

    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$Hold Breath\tHold Breath\n"));

    private static WeaponInfo Gun(bool hasScope = true, string? zoom = Zoom) =>
        new(new WeaponCore(9, null, 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 0, 0), new WeaponPerformance(0, 0, 0), new WeaponTimingFlags(hasScope: hasScope)), new WeaponLinks(null, zoom, null));

    private static OmodPropertyEntry Row(byte type, byte fn, ushort prop, uint v1, FormKey? form = null) => new(type, fn, prop, v1, 0, 0f, form);

    private static WeaponScopeSource Source(bool aiming, WeaponInfo? weapon, Func<string, int?> overlayOf) => new(() => aiming, () => weapon, overlayOf);

    [Fact]
    public void The_weapon_reads_its_zoom_link_and_the_Has_Scope_flag_from_the_WEAP_record()
    {
        var flags = RecordFieldSchemaEx.ValueOf("WEAP", "WEAP\\Flags", "Has Scope");
        Assert.NotNull(flags);
        var info = WeaponInfo.Read(p => p == "WEAP\\Flags" ? flags!.Value.ToString() : null, p => p == "WEAP\\Zoom" ? Zoom : null, schemaFlag: (signature, path) =>
        {
            var cut = path.LastIndexOf('\\');
            return cut <= 0 ? null : RecordFieldSchemaEx.ValueOf(signature, path[..cut], path[(cut + 1)..]);
        });

        Assert.True(info.HasScope);
        Assert.Equal(Zoom, info.ZoomKey);
        Assert.False(WeaponInfo.Read(_ => null, _ => null).HasScope);
        Assert.Null(WeaponInfo.Read(_ => null, _ => null).ZoomKey);
    }

    [Fact]
    public void A_mod_sets_Has_Scope_and_replaces_the_zoom_record_by_its_property_ids()
    {
        var modded = ObjectModMath.Apply(Gun(false, null), [Row(2, 0, WeaponProperty.HasScope, 1), Row(4, 0, WeaponProperty.ZoomData, 0, new FormKey("Fallout4.esm", 0x0A1B2C))]);

        Assert.True(modded.HasScope);
        Assert.Equal(Zoom, modded.ZoomKey);
        Assert.False(ObjectModMath.Apply(Gun(), [Row(2, 0, WeaponProperty.HasScope, 0)]).HasScope);
        Assert.Equal(Zoom, ObjectModMath.Apply(Gun(), [Row(4, 2, WeaponProperty.ZoomData, 0, new FormKey("Other.esm", 1))]).ZoomKey);
    }

    [Fact]
    public void The_scope_shows_only_while_aiming_a_drawn_weapon_that_has_a_scope_and_a_zoom_record()
    {
        Func<string, int?> two = _ => 2;

        Assert.Null(Source(false, Gun(), two).Current);
        Assert.Null(Source(true, null, two).Current);
        Assert.Null(Source(true, Gun(false), two).Current);
        Assert.Null(Source(true, Gun(zoom: null), two).Current);
        Assert.Null(Source(true, Gun(), _ => null).Current);
        Assert.Equal(2, Source(true, Gun(), two).Current!.Overlay);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(16)]
    public void The_overlay_index_of_every_defined_ZOOM_value_reaches_the_state(int overlay) =>
        Assert.Equal(overlay, Source(true, Gun(), _ => overlay).Current!.Overlay);

    [Theory]
    [InlineData(17)]
    [InlineData(20)]
    [InlineData(-1)]
    public void An_overlay_past_the_17_ZOOM_values_shows_nothing(int overlay) =>
        Assert.Null(Source(true, Gun(), _ => overlay).Current);

    [Fact]
    public void A_read_is_cached_per_key_while_transient_failures_retry()
    {
        var reads = 0;
        var cached = Source(true, Gun(), _ => ++reads);
        _ = cached.Current;
        _ = cached.Current;
        Assert.Equal(1, reads);

        var noneReads = 0;
        var noOverlay = Source(true, Gun(), _ => { noneReads++; return WeaponScopeSource.NoOverlay; });
        Assert.Null(noOverlay.Current);
        Assert.Null(noOverlay.Current);
        Assert.Equal(1, noneReads);

        var calls = 0;
        var transient = Source(true, Gun(), _ => ++calls <= 2 ? null : 4);
        Assert.Null(transient.Current);
        Assert.Null(transient.Current);
        Assert.Equal(4, transient.Current!.Overlay);
        Assert.Equal(4, transient.Current!.Overlay);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void A_new_overlay_replaces_the_model_state_and_fades_cleanly()
    {
        var model = new ScopeOverlayModel();
        Assert.Throws<ArgumentNullException>(() => model.Sync(null!));
        Assert.Null(model.Overlay);
        Assert.Equal(0.0, model.Alpha);

        model.Apply(new ScopeState(1));
        model.Tick(0.15);
        Assert.Equal(1.0, model.Alpha, 6);

        model.Apply(new ScopeState(9));
        Assert.Equal(9, model.Overlay);

        model.Apply(null);
        Assert.False(model.Visible);
        model.Tick(0.05);
        Assert.Equal(0.5, model.Alpha, 6);
        model.Tick(double.NaN);
        model.Tick(double.PositiveInfinity);
        model.Tick(-1);
        Assert.Equal(0.5, model.Alpha, 6);
        model.Tick(0.1);
        Assert.Equal(0.0, model.Alpha, 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(16)]
    public void The_overlay_index_is_the_frame_the_template_stamps(int overlay)
    {
        var sprite = Assert.Single(ScopeArt.Build(overlay, 1, Words).Sprites);

        Assert.Equal(ScopeArt.Template(overlay), sprite.Template);
        Assert.Contains(sprite.Template, ScopeArt.Templates().Select(t => t.Name));
    }

    [Theory]
    [InlineData(17)]
    [InlineData(-1)]
    public void An_overlay_without_a_frame_stamps_no_sprite_but_the_clip_is_still_emptied(int overlay)
    {
        var b = ScopeArt.Build(overlay, 1, Words);

        Assert.Empty(b.Sprites);
        Assert.Equal(ScopeArt.Clip, Assert.Single(b.Hollow));
    }

    [Fact]
    public void The_hold_breath_hint_uses_the_Xenon_L3_glyph_on_a_pad_and_the_Alt_label_on_keyboard()
    {
        var pad = Assert.Single(ScopeArt.Hints(Words, true));
        var key = Assert.Single(ScopeArt.Hints(Words, false));

        Assert.Equal(("L3", 'H', "Hold Breath"), (pad.Key, pad.Glyph, pad.Text));
        Assert.Equal(("Alt", SwfHintBars.NoGlyph, "Hold Breath"), (key.Key, key.Glyph, key.Text));
        Assert.Contains('H', SwfHintBars.PadGlyphs);
    }

    [Fact]
    public void The_hint_bar_under_the_clip_is_shown_with_its_brackets_and_bound_to_the_hint()
    {
        var b = ScopeArt.Build(3, 1, Words, true);
        var bar = ScopeArt.Clip + "/" + ScopeArt.HintBar;

        Assert.Equal(bar, Assert.Single(b.HintBars).Path);
        Assert.Contains(bar, b.Show);
        Assert.Contains(bar + "/" + SwfHintBars.LeftBracket, b.Show);
        Assert.Contains(bar + "/" + SwfHintBars.RightBracket, b.Show);
        Assert.NotEqual(b.Signature(), ScopeArt.Build(3, 1, Words, false).Signature());
        Assert.Equal(0.5, ScopeArt.Build(3, 0.5, Words).Alpha[bar]);
        Assert.Equal(0, ScopeArt.Build(3, double.NaN, Words).Alpha[bar]);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using System.Numerics;
using Xunit;




public class HazardScheduleTests
{
    static HazardInfo Hazard(float interval = 0.25f, float lifetime = 0f, uint limit = 0) =>
        new(4f, lifetime, interval, limit, 16, null);

    [Fact]
    public void TicksAreDueAtEachIntervalFromTheHazardsStart()
    {
        var schedule = new HazardSchedule();
        int id = schedule.Add(Hazard(0.25f))!.Value;
        Assert.Equal(new HazardTick(id, 2), Assert.Single(schedule.Advance(0.6)));
        Assert.Equal(new HazardTick(id, 2), Assert.Single(schedule.Advance(0.4)));
    }

    [Fact]
    public void ALifetimeZeroNeverExpires()
    {
        var schedule = new HazardSchedule();
        int id = schedule.Add(Hazard(0.5f, 0f))!.Value;
        Assert.Equal(new HazardTick(id, 2000), Assert.Single(schedule.Advance(1000)));
        Assert.Equal(1, schedule.Count);
        Assert.True(schedule.Contains(id));
    }

    [Fact]
    public void ALifetimeEndsTheHazardAndTicksOnlyUpToTheEdge()
    {
        var schedule = new HazardSchedule();
        int id = schedule.Add(Hazard(0.4f, 1f))!.Value;
        Assert.Equal(new HazardTick(id, 2), Assert.Single(schedule.Advance(5)));
        Assert.Equal(0, schedule.Count);
        Assert.False(schedule.Contains(id));
        Assert.Empty(schedule.Advance(1));
    }

    [Fact]
    public void ALimitOfEightEvictsTheOldestHazardWithoutTicks()
    {
        var schedule = new HazardSchedule();
        int first = schedule.Add(Hazard(limit: 8))!.Value;
        for (var i = 1; i < 8; i++) schedule.Add(Hazard(limit: 8));
        int last = schedule.Add(Hazard(limit: 8))!.Value;
        Assert.Equal(8, schedule.Count);
        Assert.False(schedule.Contains(first));
        Assert.True(schedule.Contains(last));
    }

    [Fact]
    public void ALimitOfZeroIsUncapped()
    {
        var schedule = new HazardSchedule();
        for (var i = 0; i < 10; i++) schedule.Add(Hazard(limit: 0));
        Assert.Equal(10, schedule.Count);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(-0.1f, 0f)]
    [InlineData(float.NaN, 0f)]
    [InlineData(0.25f, -1f)]
    [InlineData(0.25f, float.PositiveInfinity)]
    public void AHazardWithAnUnusableIntervalOrLifetimeIsRefused(float interval, float lifetime)
    {
        var schedule = new HazardSchedule();
        Assert.Null(schedule.Add(Hazard(interval, lifetime)));
        Assert.Equal(0, schedule.Count);
    }

    [Fact]
    public void ANonPositiveOrNonFiniteFrameDeltaChangesNothing()
    {
        var schedule = new HazardSchedule();
        int id = schedule.Add(Hazard(0.25f))!.Value;
        Assert.Empty(schedule.Advance(0));
        Assert.Empty(schedule.Advance(-1));
        Assert.Empty(schedule.Advance(double.NaN));
        Assert.Equal(new HazardTick(id, 1), Assert.Single(schedule.Advance(0.25)));
    }

    [Fact]
    public void EachHazardKeepsItsOwnIntervalInInsertionOrder()
    {
        var schedule = new HazardSchedule();
        int fast = schedule.Add(Hazard(0.25f))!.Value;
        int slow = schedule.Add(Hazard(0.5f))!.Value;
        Assert.Equal(new[] { new HazardTick(fast, 2), new HazardTick(slow, 1) }, schedule.Advance(0.5));
    }

    [Fact]
    public void AFloatIntervalCountsEachMultipleDespiteFloatWidening()
    {
        var schedule = new HazardSchedule();
        int id = schedule.Add(Hazard(0.1f))!.Value;
        for (var i = 0; i < 3; i++) Assert.Equal(new HazardTick(id, 1), Assert.Single(schedule.Advance(0.1)));
    }

    [Fact]
    public void AFloatIntervalReachesEveryTickOnTheLifetimeEdge()
    {
        var schedule = new HazardSchedule();
        int id = schedule.Add(Hazard(0.1f, 1f))!.Value;
        Assert.Equal(new HazardTick(id, 10), Assert.Single(schedule.Advance(5)));
    }

    sealed class Effects(params (string Key, MagicEffectInfo? Info)[] rows) : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => rows.FirstOrDefault(row => row.Key == effectKey).Info;
    }

    const uint HostileDetrimental = VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag | 0x04000800u;

    static readonly MagicEffectInfo HostileHealth = new(MagicEffectKind.ValueModifier, HostileDetrimental, TrackedActorValue.Health);

    [Theory]
    [InlineData(100.0, 0.1f, 1, 10.0)]
    [InlineData(10.0, 0.2f, 1, 2.0)]
    [InlineData(10.0, 0.2f, 5, 10.0)]
    public void AHazardMagnitudeIsDamagePerSecondSoATickRemovesMagnitudeTimesInterval(double magnitude, float interval, int ticks, double expected)
    {
        var plan = HazardDamage.Plan(Hazard(interval), ticks, [new ConsumableEffect("fire", magnitude, 0)], new Effects(("fire", HostileHealth)));
        var spec = Assert.Single(plan.Specs);
        Assert.Equal(new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, spec.Amount), spec);
        Assert.Equal(expected, spec.Amount, 5);
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void AHazardSkipsEveryEffectItCannotApplyWithAReasonAndKeepsTheRest()
    {
        var records = new Effects(("fire", HostileHealth), ("rads", new(MagicEffectKind.ValueModifier, HostileDetrimental, TrackedActorValue.Rads)), ("heal", new(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health)), ("script", new(MagicEffectKind.Other, HostileDetrimental, TrackedActorValue.Health)));
        var plan = HazardDamage.Plan(Hazard(0.5f), 2,
        [
            new ConsumableEffect("rads", 30, 1), new ConsumableEffect("fire", 4, 0), new ConsumableEffect("fire", 3, 1, true),
            new ConsumableEffect("heal", 3, 0), new ConsumableEffect("script", 3, 0), new ConsumableEffect("gone", 3, 0), new ConsumableEffect("fire", 0, 0),
        ], records);
        Assert.Equal(2, plan.Specs.Count);
        Assert.Contains(plan.Specs, spec => spec.ActorValue == TrackedActorValue.Rads && spec.Amount == 30.0);
        Assert.Contains(plan.Specs, spec => spec.ActorValue == TrackedActorValue.Health && spec.Amount == 4.0);
        Assert.Equal(5, plan.Skipped.Count);
        Assert.Contains(plan.Skipped, reason => reason.EndsWith("conditional effect"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void AMagicEffectWithItsOwnConditionsIsSkippedLikeTheConsumableRule(int conditions)
    {
        var plan = HazardDamage.Plan(Hazard(0.5f), 1, [new ConsumableEffect("fire", 4, 0)], new Effects(("fire", new MagicEffectInfo(MagicEffectKind.ValueModifier, HostileDetrimental, TrackedActorValue.Health, conditions))));
        Assert.Empty(plan.Specs);
        Assert.EndsWith("magic effect has its own conditions", Assert.Single(plan.Skipped));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ANonPositiveTickCountPlansNoDamage(int ticks)
    {
        var plan = HazardDamage.Plan(Hazard(0.25f), ticks, [new ConsumableEffect("fire", 10, 0)], new Effects(("fire", HostileHealth)));
        Assert.Empty(plan.Specs);
        Assert.Equal("no ticks", Assert.Single(plan.Skipped));
    }

    [Fact]
    public void AHazardScheduleTickDrivesDamageToAPlayerTargetAtTheVanillaShapedRate()
    {
        var schedule = new HazardSchedule();
        var hazard = Hazard(0.1f);
        int id = schedule.Add(hazard)!.Value;
        var vitals = new PlayerVitals(100, 100, 90, 40);
        var tick = Assert.Single(schedule.Advance(1));
        var plan = HazardDamage.Plan(hazard, tick.Count, [new ConsumableEffect("fire", 100, 0)], new Effects(("fire", HostileHealth)));
        Assert.Equal(id, tick.Id);
        Assert.Equal(1, HazardDamage.Apply(new EffectApplier(), new PlayerVitalsTarget(vitals), plan));
        Assert.Equal(0, vitals.Health, 3);
    }

    sealed class Body(bool dead = false) : IEffectTarget
    {
        public List<double> Hits { get; } = [];

        public bool IsDead => dead;

        public bool Tracks(TrackedActorValue actorValue) => actorValue == TrackedActorValue.Health;

        public bool Change(TrackedActorValue actorValue, double amount)
        {
            Hits.Add(amount);
            return true;
        }
    }

    const double UnitsPerMeter = 10;

    static HazardField Field() => new(new Effects(("fire", HostileHealth)), UnitsPerMeter);

    static readonly ConsumableEffect[] Fire = [new ConsumableEffect("fire", 10, 0)];

    static HazardInfo Sphere(float radius = 10f, float interval = 0.5f, float lifetime = 0f, uint limit = 0, bool affectsPlayerOnly = false) =>
        new(radius, lifetime, interval, limit, affectsPlayerOnly, null);

    static HazardVictim At(float meters, Body body, bool player = false) => new(new Vector3(meters, 0, 0), player, body);

    [Fact]
    public void AHazardFieldDamagesOnlyAtEachIntervalByMagnitudeTimesIntervalAndBuildsVictimsOnlyWhenATickIsDue()
    {
        var field = Field();
        var body = new Body();
        var asked = 0;
        Assert.NotNull(field.Spawn("A", Sphere(), Vector3.Zero, Fire).Id);

        field.Advance(0.4, () => { asked++; return [At(0, body)]; });
        Assert.Equal(0, asked);
        Assert.Empty(body.Hits);
        field.Advance(0.1, () => { asked++; return [At(0, body)]; });
        Assert.Equal(1, asked);
        Assert.Equal(new[] { -5.0 }, body.Hits.ToArray());
        field.Advance(1.0, () => [At(0, body)]);
        Assert.Equal(new[] { -5.0, -10.0 }, body.Hits.ToArray());
    }

    [Fact]
    public void AHazardFieldHurtsOnlyActorsInsideTheRadiusInFo4Units()
    {
        var field = Field();
        var inside = new Body();
        var edge = new Body();
        var outside = new Body();
        field.Spawn("A", Sphere(radius: 10f), new Vector3(5, 0, 0), Fire);

        var accepted = field.Advance(0.5, () => [At(5.5f, inside), At(6f, edge), At(6.1f, outside)]);

        Assert.Equal(1.0, field.RadiusMeters(Sphere(radius: 10f)), 6);
        Assert.Equal(2, accepted);
        Assert.Single(inside.Hits);
        Assert.Single(edge.Hits);
        Assert.Empty(outside.Hits);
    }

    [Fact]
    public void AnExpiredHazardTicksUpToItsLifetimeThenStopsAndIsDropped()
    {
        var field = Field();
        var body = new Body();
        var id = field.Spawn("A", Sphere(lifetime: 1f), Vector3.Zero, Fire).Id!.Value;
        Assert.True(field.Contains("A", id));
        Assert.False(field.Contains("B", id));

        field.Advance(5, () => [At(0, body)]);
        Assert.False(field.Contains("A", id));
        Assert.Equal(new[] { -10.0 }, body.Hits.ToArray());
        Assert.Equal(0, field.Count);
        field.Advance(5, () => [At(0, body)]);
        Assert.Single(body.Hits);
    }

    [Fact]
    public void AnAffectsPlayerOnlyHazardSkipsActorsAndAHazardTickSkipsTheDead()
    {
        var field = Field();
        var npc = new Body();
        var player = new Body();
        var corpse = new Body(dead: true);
        field.Spawn("A", Sphere(affectsPlayerOnly: true), Vector3.Zero, Fire);
        field.Spawn("B", Sphere(), Vector3.Zero, Fire);

        field.Advance(0.5, () => [At(0, npc), At(0, player, true), At(0, corpse)]);

        Assert.Single(npc.Hits);
        Assert.Equal(2, player.Hits.Count);
        Assert.Empty(corpse.Hits);
    }

    [Fact]
    public void ALimitEvictsOnlyTheSameRecordsOldestHazardAndAHazardWithNoUsableEffectIsNotSpawned()
    {
        var field = Field();
        var other = field.Spawn("B", Sphere(limit: 1), Vector3.Zero, Fire);
        var evicted = field.Spawn("A", Sphere(limit: 2), Vector3.Zero, Fire).Id!.Value;
        field.Spawn("A", Sphere(limit: 2), Vector3.Zero, Fire);
        var retained = field.Spawn("A", Sphere(limit: 2), Vector3.Zero, Fire).Id!.Value;
        Assert.False(field.Contains("A", evicted));
        Assert.True(field.Contains("A", retained));

        Assert.NotNull(other.Id);
        Assert.Equal(3, field.Count);
        var none = field.Spawn("C", Sphere(), Vector3.Zero, [new ConsumableEffect("gone", 10, 0)]);
        Assert.Null(none.Id);
        Assert.Single(none.Skipped);
        Assert.Equal(3, field.Count);
    }

    [Fact]
    public void AHazardFieldDamagesAPlayerThroughTheVitalsPathAtTheVanillaShapedRate()
    {
        var field = Field();
        var vitals = new PlayerVitals(100, 100, 90, 40);
        field.Spawn("A", Sphere(interval: 0.1f), Vector3.Zero, [new ConsumableEffect("fire", 100, 0)]);

        field.Advance(1, () => [new HazardVictim(Vector3.Zero, true, new PlayerVitalsTarget(vitals))]);

        Assert.Equal(0, vitals.Health, 3);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AHazardFieldWithANonPositiveOrNonFiniteScaleIsRefused(double unitsPerMeter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HazardField(new Effects(("fire", HostileHealth)), unitsPerMeter));
    }

    [Fact]
    public void AHazardFieldWithNoRecordSourceIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => new HazardField(null!, UnitsPerMeter));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void AHazardWithANonPositiveOrNonFiniteRadiusIsRefusedWithoutSpendingCapacity(float radius)
    {
        var field = Field();
        var body = new Body();
        var live = field.Spawn("A", Sphere(radius: 10f, limit: 1), Vector3.Zero, Fire);
        Assert.NotNull(live.Id);
        Assert.Equal(0.0, field.RadiusMeters(Sphere(radius: radius)), 6);
        Assert.Null(field.Spawn("A", Sphere(radius: radius, limit: 1), Vector3.Zero, Fire).Id);
        Assert.Equal(1, field.Count);

        Assert.Equal(1, field.Advance(0.5, () => [At(0, body)]));
        Assert.Single(body.Hits);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(-0.5f, 0f)]
    [InlineData(float.NaN, 0f)]
    [InlineData(float.PositiveInfinity, 0f)]
    [InlineData(0.5f, -1f)]
    [InlineData(0.5f, float.PositiveInfinity)]
    public void AFailedSpawnLeavesCountZeroAndDoesNotEvictExistingHazards(float interval, float lifetime)
    {
        var field = Field();
        var body = new Body();
        Assert.Null(field.Spawn("A", Sphere(interval: interval, lifetime: lifetime), Vector3.Zero, Fire).Id);
        Assert.Equal(0, field.Count);
        Assert.Empty(body.Hits);

        Assert.NotNull(field.Spawn("A", Sphere(interval: 0.5f, lifetime: 1f, limit: 1), Vector3.Zero, Fire).Id);
        Assert.Null(field.Spawn("A", Sphere(interval: interval, lifetime: lifetime, limit: 1), Vector3.Zero, Fire).Id);
        Assert.Equal(1, field.Count);
        field.Advance(0.5, () => [At(0, body)]);
        Assert.Single(body.Hits);
        field.Advance(1, () => [At(0, body)]);
        Assert.Equal(0, field.Count);
    }

    static int Groups(HazardField field) =>
        ((System.Collections.ICollection)typeof(HazardField)
            .GetField("_groups", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(field)!).Count;

    [Theory]
    [InlineData(0.5f, -1f)]
    [InlineData(0.5f, float.PositiveInfinity)]
    public void AFailedSpawnLeavesNoGroupBehindForItsBaseRecord(float interval, float lifetime)
    {
        var field = Field();
        Assert.Null(field.Spawn("A", Sphere(interval: interval, lifetime: lifetime), Vector3.Zero, Fire).Id);
        Assert.Equal(0, Groups(field));
        Assert.NotNull(field.Spawn("A", Sphere(interval: 0.5f), Vector3.Zero, Fire).Id);
        Assert.Equal(1, Groups(field));
    }
}
}
