using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class CrimeStandingTests
{
    const string Faction = "000044:Fallout4.esm";
    const string Victim = "000ABC:Fallout4.esm";
    const int Assault = 7;
    const int CoolDown = 24;

    sealed class Facts : ICrimeFacts
    {
        public string? FactionOf(string owner) => Faction;
        public int ValueOf(string item) => 0;
        public double? StealMultiplier => null;
        public CrimeSettings? Settings => new(Assault, null, null, null, null, null, null);
        public int? EnemyCoolDownHours => CoolDown;
        public double? KillWitnessSeconds => 10;
        public double? YieldSeconds => 30;
        public double? YieldRetrySeconds => 60;
        public int? CommentLimit => 2;
        public int? AngryDays => 2;
        public bool Allied(string witnessFaction, string faction) => witnessFaction == "ally";
    }

    sealed class Eyes(params string[] refs) : IWitnessSource
    {
        public IReadOnlyList<WitnessCandidate> Candidates() => refs.Select(seer => new WitnessCandidate(seer, true, false, 1, 10, true, Faction)).ToList();
    }

    sealed class Neighbours : IWitnessSource
    {
        public IReadOnlyList<WitnessCandidate> Candidates() => [new("seer", true, false, 1, 10, true, Faction)];
        public IReadOnlyList<WitnessCandidate> Helpers(string raiser) =>
        [
            new("seer", true, false, 1, 10, false, Faction),
            new("member", true, false, 1, 10, false, null) { Factions = [Faction] },
            new("sleeper", true, true, 1, 10, false, Faction),
            new("drifter", true, false, 1, 10, false, null),
        ];
    }

    [Fact]
    public void An_alarm_brings_in_nearby_actors_who_care_about_the_faction_once()
    {
        var ledger = Ledger();
        ledger.Witnesses = new Neighbours();
        var engaged = new List<string>();

        CrimeAlarm.Alarm(ledger, Faction, "player", CrimeKind.Attack, engaged.Add);

        Assert.Equal(new[] { "seer", "member" }, engaged);
    }

    [Fact]
    public void Allies_join_the_alarm_and_each_crime_gets_a_limited_number_of_comments()
    {
        var ledger = Ledger();
        ledger.Witnesses = new StubWitnessSource(new WitnessCandidate("friend", true, false, 1, 10, true, "ally"), new WitnessCandidate("other", true, false, 1, 10, true, "rival"));
        var engaged = new List<string>();

        CrimeAlarm.Alarm(ledger, Faction, "player", CrimeKind.Attack, engaged.Add);
        var crime = ledger.Report(CrimeKind.Attack, Victim, Victim, 1, Victim, witnessed: true);

        Assert.Equal(new[] { "friend" }, engaged);
        Assert.True(ledger.TakeComment(crime));
        Assert.True(ledger.TakeComment(crime));
        Assert.False(ledger.TakeComment(crime));
    }

    [Fact]
    public void A_witnessed_crime_lapses_after_the_games_number_of_days()
    {
        var ledger = Ledger();
        ledger.Report(CrimeKind.Attack, Victim, Victim, 1, Victim, witnessed: true);

        _hours += 24;
        Assert.Empty(ledger.Expire());
        _hours += 24;
        Assert.Single(ledger.Expire());

        Assert.Equal(0, ledger.Bounty(Faction));
        Assert.False(ledger.IsEnemy(Faction));
        Assert.Empty(ledger.Events);
    }

    [Fact]
    public void Saved_witnesses_can_still_be_silenced_after_a_load()
    {
        var ledger = Ledger();
        ledger.Witnesses = new Eyes("a");
        ledger.RealSeconds = () => 0;
        ledger.Report(CrimeKind.Attack, Victim, Victim, 1, Victim, witnessed: false);

        var loaded = Ledger();
        loaded.RealSeconds = () => 5;
        loaded.Apply(ledger.Sections());
        Assert.Equal(Assault, loaded.Bounty(Faction));
        loaded.SilenceWitness("a");

        Assert.Equal(0, loaded.Bounty(Faction));
    }

    [Fact]
    public void Killing_every_witness_in_time_clears_the_bounty_and_the_hostility()
    {
        double now = 0;
        var ledger = Ledger();
        ledger.Witnesses = new Eyes("a", "b");
        ledger.RealSeconds = () => now;
        ledger.Report(CrimeKind.Attack, Victim, Victim, 1, Victim, witnessed: false);

        ledger.SilenceWitness("a");
        Assert.Equal(Assault, ledger.Bounty(Faction));
        ledger.SilenceWitness("b");
        Assert.Equal(0, ledger.Bounty(Faction));
        Assert.False(ledger.IsEnemy(Faction));

        ledger.Report(CrimeKind.Attack, Victim, Victim, 1, Victim, witnessed: false);
        now = 11;
        ledger.SilenceWitness("a");
        ledger.SilenceWitness("b");
        Assert.Equal(Assault, ledger.Bounty(Faction));
    }

    double _hours = 100;

    CrimeLedger Ledger() => new() { Facts = new Facts(), GameHours = () => _hours };

    static void Strike(CrimeLedger ledger) => ledger.Report(CrimeKind.Attack, Victim, Victim, 1, Victim, witnessed: true);

    [Fact]
    public void Yielding_takes_back_recent_crimes_against_actors_then_waits_for_the_retry_time()
    {
        double now = 0;
        var ledger = Ledger();
        ledger.RealSeconds = () => now;
        Strike(ledger);

        now = 31;
        Assert.Empty(ledger.Yield(_ => true));
        Strike(ledger);
        Assert.Empty(ledger.Yield(_ => false));
        Assert.Single(ledger.Yield(owner => owner == Victim));
        Assert.False(ledger.IsEnemy(Faction));
        Assert.Empty(ledger.Events);
        Assert.Equal(Assault * 2, ledger.Bounty(Faction));

        Strike(ledger);
        Assert.Empty(ledger.Yield(_ => true));
        now = 92;
        Strike(ledger);
        Assert.Single(ledger.Yield(_ => true));
    }

    [Fact]
    public void A_group_with_a_member_hostile_anyway_keeps_fighting_after_a_yield()
    {
        var groups = new Dictionary<string, string[]> { ["a"] = ["a", "raider"], ["b"] = ["b"] };

        Assert.Equal(new[] { "b" }, CrimeYield.StandingDown(["a", "b"], member => groups[member], member => member == "raider"));
    }

    [Fact]
    public void Trespass_warns_on_a_timer_then_raises_the_alarm_and_a_limit_of_zero_alarms_at_once()
    {
        Assert.Equal(TrespassStep.Alarm, new TrespassWarnings().Tick(1, 0, 5));
        var warnings = new TrespassWarnings();

        Assert.Equal(TrespassStep.Warn, warnings.Tick(1, 1, 5));
        Assert.Equal(TrespassStep.Wait, warnings.Tick(1, 1, 5));
        Assert.Equal(TrespassStep.Warn, warnings.Tick(5, 1, 5));
        Assert.Equal(TrespassStep.Wait, warnings.Tick(1, 1, 5));
        Assert.Equal(TrespassStep.Alarm, warnings.Tick(5, 1, 5));
        Assert.False(TrespassRules.Trespasses(publicArea: true, handChanged: false, allowed: false));
        Assert.True(TrespassRules.Trespasses(publicArea: false, handChanged: false, allowed: false));
    }

    [Fact]
    public void FriendHitsAreForgivenUpToTheAllowanceAndOldOnesStopCounting()
    {
        var hits = new OpenCommonwealth.Services.Combat.FriendHits();

        Assert.True(hits.Tolerates("friend", 1, 10, 0));
        Assert.False(hits.Tolerates("friend", 1, 10, 1));
        Assert.True(hits.Tolerates("friend", 1, 10, 20));
        Assert.False(hits.Tolerates("stranger", 0, 10, 0));
        hits.Clear();
        Assert.True(hits.Tolerates("friend", 1, 10, 20));
    }

    [Fact]
    public void A_priced_crime_makes_the_faction_an_enemy_until_the_cool_down_removes_it_and_its_gold()
    {
        var ledger = Ledger();
        ledger.ModifyCrimeGold(Faction, 100, violent: true);
        Strike(ledger);

        Assert.True(ledger.IsEnemy(Faction));
        _hours += CoolDown - 1;
        Assert.True(ledger.IsEnemy(Faction));
        _hours += 1;
        Assert.False(ledger.IsEnemy(Faction));
        Assert.Empty(ledger.Events);
        Assert.Equal(100, ledger.Bounty(Faction));
    }

    [Fact]
    public void A_script_flag_never_cools_down_and_lifting_it_clears_the_crimes()
    {
        var ledger = Ledger();
        ledger.FlagEnemy(Faction, true);
        Strike(ledger);
        _hours += CoolDown * 10;

        Assert.True(ledger.IsEnemy(Faction));
        ledger.FlagEnemy(Faction, false);
        Assert.False(ledger.IsEnemy(Faction));
        Assert.Empty(ledger.Events);
        Assert.Equal(0, ledger.Bounty(Faction));
    }

    [Fact]
    public void The_flag_and_its_stamp_are_saved()
    {
        var saved = Ledger();
        Strike(saved);
        var loaded = Ledger();
        loaded.Apply(saved.Sections());

        Assert.True(loaded.IsEnemy(Faction));
        Assert.Equal(saved.Events, loaded.Events);
        _hours += CoolDown;
        Assert.False(loaded.IsEnemy(Faction));
    }

    [Fact]
    public void Gold_from_crimes_past_the_event_limit_cools_down_too()
    {
        var ledger = Ledger();
        for (var i = 0; i <= CrimeLedger.MaxViolentEvents; i++)
            ledger.Report(CrimeKind.Attack, Victim, Victim, 1, $"ref{i}", witnessed: true);
        var loaded = Ledger();
        loaded.Apply(ledger.Sections());
        _hours += CoolDown;

        Assert.False(ledger.IsEnemy(Faction));
        Assert.False(loaded.IsEnemy(Faction));
        Assert.Equal(0, ledger.Bounty(Faction));
        Assert.Equal(0, loaded.Bounty(Faction));
    }

    [Fact]
    public void Cool_down_leaves_gold_a_script_added_after_removing_the_crime_gold()
    {
        var ledger = Ledger();
        Strike(ledger);
        ledger.ModifyCrimeGold(Faction, -Assault, violent: true);
        ledger.ModifyCrimeGold(Faction, 100, violent: true);
        var loaded = Ledger();
        loaded.Apply(ledger.Sections());
        _hours += CoolDown;

        Assert.False(ledger.IsEnemy(Faction));
        Assert.False(loaded.IsEnemy(Faction));
        Assert.Equal(100, ledger.Bounty(Faction));
        Assert.Equal(100, loaded.Bounty(Faction));
    }

    [Fact]
    public void Killing_the_victim_who_caught_a_pickpocket_clears_the_hostility()
    {
        var ledger = Ledger();
        ledger.RealSeconds = () => 0;
        ledger.Report(CrimeKind.Pickpocket, Victim, "item", 1, Victim, witnessed: true);
        Assert.True(ledger.IsEnemy(Faction));

        ledger.SilenceWitness(Victim);

        Assert.False(ledger.IsEnemy(Faction));
        Assert.False(Assert.Single(ledger.Events).Witnessed);
    }

    [Fact]
    public void Silencing_the_first_of_two_thefts_from_one_container_leaves_the_second()
    {
        var ledger = Ledger();
        ledger.RealSeconds = () => 0;
        ledger.Formula = (_, _) => 5;
        ledger.Witnesses = new Eyes("a");
        ledger.Report(CrimeKind.Theft, Victim, "first", 1, "box", witnessed: false);
        ledger.Witnesses = new Eyes("b");
        ledger.Report(CrimeKind.Theft, Victim, "second", 1, "box", witnessed: false);

        ledger.SilenceWitness("a");

        Assert.Equal(5, ledger.Bounty(Faction));
        Assert.False(ledger.Events[0].Witnessed);
        Assert.True(ledger.Events[1].Witnessed);
    }

    [Fact]
    public void Paying_the_fine_keeps_a_script_flag()
    {
        var ledger = Ledger();
        ledger.FlagEnemy(Faction, true);
        Strike(ledger);

        Assert.Equal(BountyOutcome.Paid, ledger.PayBounty(Faction, Assault).Outcome);
        Assert.True(ledger.IsEnemy(Faction));
    }

    [Fact]
    public void Paying_the_fine_lifts_the_flag()
    {
        var ledger = Ledger();
        Strike(ledger);

        Assert.Equal(BountyOutcome.Paid, ledger.PayBounty(Faction, Assault).Outcome);
        Assert.False(ledger.IsEnemy(Faction));
    }
}
