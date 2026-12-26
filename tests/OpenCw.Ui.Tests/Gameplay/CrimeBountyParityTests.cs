using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class CrimeBountyParityTests
{
    const string Settlers = "000044:Fallout4.esm";
    const string Guards = "000066:Fallout4.esm";
    const string NpcNoFaction = "000999:Fallout4.esm";
    const string Gun = "000100:a.esm";
    const string Ref = "000ABC:Fallout4.esm";
    const string Player = "000014:Fallout4.esm";

    static readonly CrimeSettings Gmst = new(Attack: 7, Murder: 9, Pickpocket: 3, Trespass: 5, StealHorse: 11, MinValue: 13, Escape: 15);
    static readonly CrimeFactionValues Crva = new(Attack: 70, Murder: 90, Pickpocket: 30, Trespass: 50);

    static string Flag(string name) =>
        ((uint)(Radicle.Interop.RecordFieldSchemaEx.ValueOf("FACT", "FACT\\Flags", name) ?? throw new InvalidOperationException(name))).ToString(CultureInfo.InvariantCulture);

    static WitnessCandidate Seeing(string crimeFaction = Guards, string refKey = "npc1") => new(refKey, true, false, 5, 20, true, crimeFaction);

    static StubCrimeFacts Facts(CrimeFactionValues? values = null, bool? tracks = null, int? escape = null, bool onSight = false, CrimeSettings? settings = null) =>
        new([Settlers], value: 50, settings: settings ?? Gmst, factionValues: values, tracksCrime: tracks, escapeGold: escape, attackOnSight: onSight);

    static CrimeLedger Ledger(StubCrimeFacts facts, params WitnessCandidate[] witnesses) =>
        new() { Facts = facts, Witnesses = new StubWitnessSource(witnesses), Formula = CrimeLedger.BountyFor };

    [Fact]
    public void Faction_crva_values_beat_the_gmst_and_zero_means_no_gold()
    {
        Assert.Equal(70, CrimeLedger.FlatAmount(CrimeKind.Attack, Gmst, factionValues: Crva));
        Assert.Equal(90, CrimeLedger.FlatAmount(CrimeKind.Murder, Gmst, factionValues: Crva));
        Assert.Equal(30, CrimeLedger.FlatAmount(CrimeKind.Pickpocket, Gmst, factionValues: Crva));
        Assert.Equal(50, CrimeLedger.FlatAmount(CrimeKind.Trespass, Gmst, factionValues: Crva));
        Assert.Equal(0, CrimeLedger.FlatAmount(CrimeKind.Murder, Gmst, factionValues: Crva with { Murder = 0 }));
        Assert.Equal(7, CrimeLedger.FlatAmount(CrimeKind.Attack, Gmst, factionValues: Crva with { Attack = null }));
        Assert.Null(CrimeLedger.FlatAmount(CrimeKind.Theft, Gmst, factionValues: Crva));
    }

    [Fact]
    public void A_witnessed_murder_charges_the_faction_crva_not_the_gmst()
    {
        var ledger = Ledger(Facts(Crva));
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        Assert.Equal(90, ledger.Bounty(Settlers));
        Assert.Equal(90, ledger.CrimeGold(Settlers, violent: true));
        Assert.Equal(0, ledger.CrimeGold(Settlers, violent: false));
    }

    [Fact]
    public void A_faction_that_does_not_track_crime_accrues_no_gold()
    {
        var ledger = Ledger(Facts(tracks: false), Seeing());
        var theft = ledger.Report(CrimeKind.Theft, Settlers, Gun, 2, Ref, witnessed: true);
        var murder = ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        Assert.True(theft.Witnessed);
        Assert.True(murder.Witnessed);
        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Equal(2, ledger.Events.Count);
    }

    [Fact]
    public void A_tracking_faction_still_accrues_gold()
    {
        var ledger = Ledger(Facts(tracks: true));
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        Assert.Equal(9, ledger.Bounty(Settlers));
    }

    [Fact]
    public void A_theft_below_the_minimum_value_adds_no_gold_but_is_kept()
    {
        var ledger = Ledger(Facts());
        var cheap = new CrimeLedger { Facts = new StubCrimeFacts([Settlers], value: 5, settings: Gmst), Formula = CrimeLedger.BountyFor };
        var crime = cheap.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: true);
        Assert.True(crime.Witnessed);
        Assert.Equal(5, crime.Value);
        Assert.Equal(0, cheap.Bounty(Settlers));
        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: true);
        Assert.Equal(50, ledger.Bounty(Settlers));
    }

    [Fact]
    public void IsStolen_uses_the_minimum_value_gate()
    {
        var ledger = Ledger(Facts());
        Assert.True(ledger.IsStolen(Settlers, Gun, 1));
        Assert.False(ledger.IsStolen(Settlers, Gun, 0));
        var cheap = new CrimeLedger { Facts = new StubCrimeFacts([Settlers], value: 5, settings: Gmst) };
        Assert.False(cheap.IsStolen(Settlers, Gun, 1));
        Assert.True(cheap.IsStolen(Settlers, Gun, 3));
    }

    [Fact]
    public void HasStolen_reports_recorded_items_per_faction()
    {
        var ledger = Ledger(Facts(), Seeing());
        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: false);
        Assert.True(ledger.HasStolen(Settlers, Gun));
        Assert.False(ledger.HasStolen(Guards, Gun));
        Assert.False(ledger.HasStolen(Settlers, "000200:a.esm"));
    }

    [Fact]
    public void Guard_alarm_engages_only_the_charged_factions_seers()
    {
        var ledger = Ledger(Facts(onSight: true), Seeing(Guards, "guard1"), Seeing(Settlers, "settler1"), Seeing(Guards, "guard2") with { Asleep = true });
        var engaged = new List<string>();
        var plan = CrimeAlarm.Alarm(ledger, Guards, Player, CrimeKind.Attack, engaged.Add);
        Assert.Equal(["guard1"], engaged);
        Assert.Contains("guard1", plan.AlarmedRefs);
        Assert.DoesNotContain("settler1", plan.AlarmedRefs);
        Assert.True(plan.AttackOnSight);
        Assert.Equal(0, plan.CrimeGold);
    }

    [Fact]
    public void Guard_alarm_without_a_faction_bounty_still_reports_seers()
    {
        var ledger = Ledger(Facts(), Seeing(Settlers, "settler1"));
        var plan = ledger.GuardAlarm(Settlers);
        Assert.Equal(["settler1"], plan.AlarmedRefs);
        Assert.False(plan.AttackOnSight);
    }

    [Fact]
    public void An_unflagged_attack_or_murder_is_witnessed_by_a_seeing_faction_npc()
    {
        var ledger = Ledger(Facts(), Seeing(Settlers, "settler1"));
        var attack = ledger.Report(CrimeKind.Attack, Settlers, Ref, 1, Ref, witnessed: false);
        var murder = ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: false);
        Assert.True(attack.Witnessed);
        Assert.True(murder.Witnessed);
        Assert.Equal(16, ledger.Bounty(Settlers));
    }

    [Fact]
    public void Repeated_hits_on_one_victim_coalesce_and_never_evict_theft_history()
    {
        var ledger = Ledger(Facts());
        var theft = ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, "000BEE:Fallout4.esm", witnessed: false);
        for (var hit = 0; hit < CrimeLedger.MaxEvents + 50; hit++)
            ledger.Report(CrimeKind.Attack, Settlers, Ref, 1, Ref, witnessed: true);
        Assert.Equal(2, ledger.Events.Count);
        Assert.Contains(theft, ledger.Events);
        Assert.True(ledger.HasStolen(Settlers, Gun));
        var strikes = ledger.Events[^1];
        Assert.Equal(CrimeLedger.MaxEvents + 50, strikes.Count);
        Assert.Equal(7L * (CrimeLedger.MaxEvents + 50), ledger.Bounty(Settlers));
    }

    [Fact]
    public void Violent_events_are_bounded_separately_from_theft_history()
    {
        var ledger = Ledger(Facts());
        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, "000BEE:Fallout4.esm", witnessed: false);
        for (var kill = 0; kill < CrimeLedger.MaxViolentEvents + 10; kill++)
            ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        Assert.True(ledger.HasStolen(Settlers, Gun));
        Assert.Equal(CrimeLedger.MaxViolentEvents, ledger.Events.Count(crime => crime.Kind == CrimeKind.Murder));
        Assert.Equal(CrimeLedger.MaxViolentEvents + 1, ledger.Events.Count);
    }

    [Fact]
    public void Guard_alarm_for_violence_includes_seers_that_ignore_stealing()
    {
        var ignoring = Seeing(Guards, "guard-ignore") with { Factions = [NpcNoFaction] };
        var ledger = Ledger(new StubCrimeFacts([Settlers], value: 50, attackOnSight: true, ignoresStealing: NpcNoFaction), ignoring, Seeing(Guards, "guard1"));
        var engaged = new List<string>();
        var plan = CrimeAlarm.Alarm(ledger, Guards, Player, CrimeKind.Attack, engaged.Add);
        Assert.Contains("guard-ignore", engaged);
        Assert.Contains("guard1", engaged);
        Assert.Contains("guard-ignore", plan.AlarmedRefs);
        Assert.DoesNotContain("guard-ignore", ledger.Seers(CrimeKind.Theft, Settlers).Select(w => w.Ref));
    }

    [Fact]
    public void Paying_the_bounty_clears_it_and_insufficient_caps_leave_it()
    {
        var ledger = Ledger(Facts());
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        Assert.Equal(9, ledger.Bounty(Settlers));

        var short_ = ledger.PayBounty(Settlers, availableCaps: 8);
        Assert.Equal(BountyOutcome.Insufficient, short_.Outcome);
        Assert.Equal(9, ledger.Bounty(Settlers));

        var paid = ledger.PayBounty(Settlers, availableCaps: 9);
        Assert.Equal(BountyOutcome.Paid, paid.Outcome);
        Assert.Equal(9, paid.Paid);
        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Empty(ledger.Factions);
    }

    [Fact]
    public void Escaping_pays_the_lower_escape_gold_and_leaves_the_rest()
    {
        var ledger = Ledger(Facts(escape: 4));
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        var settled = ledger.PayBounty(Settlers, availableCaps: 0, escaped: true);
        Assert.Equal(BountyOutcome.Escaped, settled.Outcome);
        Assert.Equal(4, settled.Paid);
        Assert.Equal(5, settled.Remaining);
        Assert.Equal(5, ledger.Bounty(Settlers));
    }

    [Fact]
    public void No_bounty_settles_as_no_bounty()
    {
        var ledger = Ledger(Facts());
        Assert.Equal(BountyOutcome.NoBounty, ledger.PayBounty(Settlers, 100).Outcome);
        Assert.Equal(BountyOutcome.NoBounty, ledger.PayBounty("000777:a.esm", 100).Outcome);
    }

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Settlers, "FACT", "Settlers");
        reader.Add(Guards, "FACT", "Guards");
        reader.Add(NpcNoFaction, "NPC_", "Vic");
        reader.Add(Gun, "WEAP", "Pipe").Scalars["WEAP\\Value"] = "50";
        reader.Add("000010:a.esm", "GMST", "fCrimeGoldSteal").Scalars[RecordCrimeFacts.IntegerPath.Replace("IntegerValue", "FloatValue")] = "0.5";
        reader.Add("000011:a.esm", "GMST", "iCrimeGoldAttack").Scalars[RecordCrimeFacts.IntegerPath] = "7";
        reader.Add("000012:a.esm", "GMST", "iCrimeGoldMurder").Scalars[RecordCrimeFacts.IntegerPath] = "9";
        reader.Add("000013:a.esm", "GMST", "iCrimeGoldTrespass").Scalars[RecordCrimeFacts.IntegerPath] = "5";
        reader.Add("000014:a.esm", "GMST", "iCrimeGoldMinValue").Scalars[RecordCrimeFacts.IntegerPath] = "13";
        reader.Add("000015:a.esm", "GMST", "iCrimeGoldEscape").Scalars[RecordCrimeFacts.IntegerPath] = "15";
        return reader;
    }

    [Fact]
    public void Record_facts_read_crva_values_when_use_defaults_is_clear()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionFlagsPath] = "0";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionAssaultPath] = "70";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionMurderPath] = "90";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionTrespassPath] = "50";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionPickpocketPath] = "30";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionEscapePath] = "4";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionAttackOnSightPath] = "1";
        var facts = new RecordCrimeFacts(() => new UiDataSources(reader));

        Assert.Equal(new CrimeFactionValues(70, 90, 30, 50), facts.FactionValues(Settlers));
        Assert.Equal((int?)4, facts.EscapeCrimeGold(Settlers));
        Assert.True(facts.AttackOnSight(Settlers));
        Assert.Equal((int?)13, facts.Settings?.MinValue);
        Assert.Equal((int?)15, facts.Settings?.Escape);
    }

    [Fact]
    public void Record_facts_use_defaults_inherits_gmst_and_answers_unknown_when_unreadable()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Crime Gold - Use Defaults");
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionMurderPath] = "90";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionPickpocketPath] = "42";
        var facts = new RecordCrimeFacts(() => new UiDataSources(reader));

        Assert.Null(facts.FactionValues(Settlers));
        Assert.Null(facts.PickpocketCrimeGold(Settlers));
        Assert.Equal((int?)15, facts.EscapeCrimeGold(Settlers));
        Assert.Null(new RecordCrimeFacts(() => null).FactionValues(Settlers));
        Assert.Null(new RecordCrimeFacts(() => null).TracksCrime(Settlers));
        Assert.Null(new RecordCrimeFacts(() => null).EscapeCrimeGold(Settlers));
        Assert.False(new RecordCrimeFacts(() => null).AttackOnSight(Settlers));
    }

    [Fact]
    public void A_unique_friend_forgives_within_the_favor_threshold_but_not_an_attack_on_itself()
    {
        var reader = Reader();
        reader.Add("000020:a.esm", "GMST", "fCrimeFavorMult").Scalars["GMST\\FloatValue"] = "0.1";
        reader.Add("000021:a.esm", "GMST", "iCrimeFavorBaseValue").Scalars[RecordCrimeFacts.IntegerPath] = "1";
        var relation = reader.Add("000022:a.esm", "RELA");
        relation.Scalars["RELA\\Parent"] = "000030:a.esm";
        relation.Scalars["RELA\\Child"] = Player;
        relation.Scalars["RELA\\Rank"] = "3";

        Assert.Equal(1, CrimeForgiveness.RanksWith(reader, Player)["000030:a.esm"]);

        var facts = new RecordCrimeFacts(() => new UiDataSources(reader), relationship: judge => judge == "friend" ? 1 : null);
        Assert.True(facts.Forgives("friend", CrimeKind.Theft, Settlers, 5, Ref));
        Assert.False(facts.Forgives("friend", CrimeKind.Theft, Settlers, 10, Ref));
        Assert.False(facts.Forgives("friend", CrimeKind.Attack, "friend", 5, Ref));
        Assert.False(facts.Forgives("friend", CrimeKind.Pickpocket, Settlers, 5, Ref));
        Assert.False(facts.Forgives("stranger", CrimeKind.Theft, Settlers, 5, Ref));
    }

    [Fact]
    public void Tracks_crime_reads_the_radicle_flag_bit()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Track Crime");
        reader.Records[Guards].Scalars[RecordCrimeFacts.FactionFlagsPath] = "0";
        var facts = new RecordCrimeFacts(() => new UiDataSources(reader));

        Assert.Equal(true, facts.TracksCrime(Settlers));
        Assert.Equal(false, facts.TracksCrime(Guards));
        Assert.Null(facts.TracksCrime(NpcNoFaction));
    }

    [Fact]
    public void A_full_record_ledger_charges_crva_murder_and_pays_it()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Track Crime");
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionMurderPath] = "90";
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionEscapePath] = "40";
        var ledger = new CrimeLedger { Facts = new RecordCrimeFacts(() => new UiDataSources(reader)), Formula = CrimeLedger.BountyFor };

        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        Assert.Equal(90, ledger.Bounty(Settlers));

        var escaped = ledger.PayBounty(Settlers, 0, escaped: true);
        Assert.Equal(BountyOutcome.Escaped, escaped.Outcome);
        Assert.Equal(50, ledger.Bounty(Settlers));
    }

    [Fact]
    public void Crime_events_round_trip_through_the_save_section()
    {
        var ledger = Ledger(Facts(Crva, tracks: true), Seeing());
        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: false);
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);

        var loaded = new CrimeLedger();
        loaded.Apply(ledger.Sections());

        Assert.Equal(ledger.Events, loaded.Events);
        Assert.Equal(ledger.Bounty(Settlers), loaded.Bounty(Settlers));
        Assert.Equal(ledger.StolenValue(Settlers, witnessed: true), loaded.StolenValue(Settlers, witnessed: true));
    }

    [Fact]
    public void Has_stolen_matches_only_theft_and_pickpocket_events()
    {
        var ledger = Ledger(Facts(Crva, tracks: true), Seeing());
        ledger.Report(CrimeKind.Attack, Settlers, Gun, 1, Ref, witnessed: true);
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        ledger.Report(CrimeKind.Trespass, Settlers, Gun, 1, Ref, witnessed: true);

        Assert.False(ledger.HasStolen(Settlers, Gun));
        Assert.False(ledger.HasStolen(Settlers, Ref));

        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: false);
        Assert.True(ledger.HasStolen(Settlers, Gun));
    }

    [Fact]
    public void Paying_takes_exactly_the_bounty_in_caps_and_clears_the_faction()
    {
        var ledger = Ledger(Facts());
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        var purse = new Purse(20);

        Assert.True(CrimePayments.CanPay(ledger, Settlers, purse));
        var settled = CrimePayments.Pay(ledger, Settlers, purse);

        Assert.Equal(BountyOutcome.Paid, settled.Outcome);
        Assert.Equal(11, purse.Caps);
        Assert.Equal(0, ledger.Bounty(Settlers));
    }

    [Fact]
    public void Paying_without_enough_caps_takes_nothing_and_keeps_the_bounty()
    {
        var ledger = Ledger(Facts());
        ledger.Report(CrimeKind.Murder, Settlers, Ref, 1, Ref, witnessed: true);
        var purse = new Purse(8);

        Assert.False(CrimePayments.CanPay(ledger, Settlers, purse));
        Assert.Equal(BountyOutcome.Insufficient, CrimePayments.Pay(ledger, Settlers, purse).Outcome);
        Assert.Equal(8, purse.Caps);
        Assert.Equal(9, ledger.Bounty(Settlers));
        Assert.Equal(BountyOutcome.Insufficient, CrimePayments.Pay(ledger, Settlers, new Purse(100, refuseTake: true)).Outcome);
        Assert.Equal(9, ledger.Bounty(Settlers));
    }

    [Fact]
    public void Paying_a_clean_faction_takes_no_caps()
    {
        var purse = new Purse(5);
        Assert.Equal(BountyOutcome.NoBounty, CrimePayments.Pay(Ledger(Facts()), Settlers, purse).Outcome);
        Assert.Equal(5, purse.Caps);
    }

    [Fact]
    public void The_papyrus_pay_and_stolen_value_natives_reach_the_live_owner()
    {
        var owner = new RecordingOwner();
        var factions = new FactionService(live: owner);
        var faction = new EngineFormKey("Fallout4.esm", 0x44);

        Assert.True(CoreServiceNativeAdapters.CanPayCrimeGold(factions, faction));
        CoreServiceNativeAdapters.PlayerPayCrimeGold(factions, faction, false, false);
        Assert.Equal(7, CoreServiceNativeAdapters.StolenValueWitnessed(factions, faction));
        Assert.Equal(3, CoreServiceNativeAdapters.StolenValueUnwitnessed(factions, faction));
        Assert.Equal([Settlers], owner.Paid);
    }

    [Fact]
    public void Paying_succeeds_with_the_natives_default_arguments()
    {
        var owner = new RecordingOwner();

        CoreServiceNativeAdapters.PlayerPayCrimeGold(new FactionService(live: owner), new EngineFormKey("Fallout4.esm", 0x44));

        Assert.Equal([Settlers], owner.Paid);
    }

    [Fact]
    public void A_faction_assault_alarm_picks_the_nearest_living_member_not_a_crime_faction_witness()
    {
        WitnessCandidate Npc(string key, double distance, bool alive = true) =>
            new(key, alive, false, distance, 100, true, Settlers);
        var ledger = new CrimeLedger { Witnesses = new StubWitnessSource(Npc("outsider", 1), Npc("dead", 2, alive: false), Npc("far", 9), Npc("near", 5)) };

        Assert.Equal("near", CrimeAlarm.NearestMember(ledger, actor => actor != "outsider"));
        Assert.Null(CrimeAlarm.NearestMember(ledger, _ => false));
        Assert.Null(CrimeAlarm.NearestMember(new CrimeLedger { Witnesses = new StubWitnessSource { Throw = true } }, _ => true));
    }

    [Fact]
    public void A_faction_assault_alarm_never_picks_a_member_beyond_its_sight_range()
    {
        var ledger = new CrimeLedger { Witnesses = new StubWitnessSource(new WitnessCandidate("far", true, false, 30, 20, true, Settlers)) };

        Assert.Null(CrimeAlarm.NearestMember(ledger, _ => true));
    }

    [Fact]
    public void The_assault_alarm_natives_tell_the_owner_whether_the_target_is_a_faction_or_an_actor()
    {
        var owner = new RecordingOwner();
        var factions = new FactionService(live: owner);

        CoreServiceNativeAdapters.SendFactionAssaultAlarm(factions, new EngineFormKey("Fallout4.esm", 0x44));
        CoreServiceNativeAdapters.SendActorAssaultAlarm(factions, EngineValue.FromReference(new EngineRefHandle(Ref)));

        Assert.Equal([(Settlers, false), (Ref, true)], owner.Alarms);
        foreach (var native in new[] { "CanPayCrimeGold", "PlayerPayCrimeGold", "GetStolenItemValueCrime", "GetStolenItemValueNoCrime", "SendAssaultAlarm" })
            Assert.Contains(new NativeId("Faction", native), CoreServiceNativeAdapters.Adopted);
        Assert.Contains(new NativeId("Actor", "SendAssaultAlarm"), CoreServiceNativeAdapters.Adopted);
    }

    [Fact]
    public void Without_a_live_owner_the_pay_natives_refuse_instead_of_guessing()
    {
        var factions = new FactionService();
        Assert.Throws<UnimplementedNativeException>(() => factions.CanPayCrimeGold(Settlers));
        Assert.Throws<UnimplementedNativeException>(() => factions.PayCrimeGold(Settlers));
        Assert.Throws<UnimplementedNativeException>(() => factions.SendAssaultAlarm(Ref, true));
    }

    sealed class Purse(int caps, bool refuseTake = false) : ICapsPurse
    {
        public int Caps { get; private set; } = caps;

        public bool Take(int amount)
        {
            if (refuseTake || amount > Caps) return false;
            Caps -= amount;
            return true;
        }
    }

    sealed class RecordingOwner : ILiveFactionOwner
    {
        public List<string> Paid { get; } = [];

        public List<(string Key, bool IsActor)> Alarms { get; } = [];

        public int? Rank(string actor, string faction) => null;

        public bool WriteRank(string actor, string faction, int rank) => false;

        public bool TryCrimeFaction(string actor, out string? faction) { faction = null; return false; }

        public bool SetCrimeFaction(string actor, string? faction) => false;

        public int CrimeGold(string faction, bool violent) => 0;

        public bool ModifyCrimeGold(string faction, int delta, bool violent) => false;

        public bool CanPayCrimeGold(string faction) => true;

        public int PayCrimeGold(string faction) { Paid.Add(faction); return 1; }

        public int StolenItemValue(string faction, bool witnessed) => witnessed ? 7 : 3;

        public bool SendAssaultAlarm(string key, bool isActor) { Alarms.Add((key, isActor)); return true; }
    }
}
