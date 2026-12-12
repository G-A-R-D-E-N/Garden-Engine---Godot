using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests
{

public sealed class PairKillMoveTests
{
    private const string AttackerIdle = "000A01:Fallout4.esm";
    private const string VictimIdle = "000A02:Fallout4.esm";
    private const byte AtLeast = 3 << 5;

    private static PairActorFacts Actor(string refKey, double? health, double? level = 5) =>
        new(refKey, "000B01:Fallout4.esm", level, health, [], _ => null);

    private static PairedIdleFacts Idle(string key, bool paired = true, bool pass = true) =>
        new(key, "meshes/actors/pair.hkx", null, paired, VictimIdle, 1.5, pass);

    private static RecordCondition LevelRow(float value, uint runOn = 0) =>
        new(new RadicleCondition(AtLeast, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id("GetLevel")!.Value, 0, 0, 0, runOn, 0, 0, null, null), null, null, null, null);

    private static FakeRecordReader ReaderWithGmsts(string? percent, string? chance)
    {
        var reader = new FakeRecordReader();
        if (percent is not null)
            reader.Add("000001:Fallout4.esm", "GMST", KillMoveSettings.MaxHealthPercentSetting).Scalars[GmstSettings.IntegerPath] = percent;
        if (chance is not null)
            reader.Add("000002:Fallout4.esm", "GMST", KillMoveSettings.RandomSetting).Scalars[GmstSettings.IntegerPath] = chance;
        return reader;
    }

    private static FakeRecordReader ReaderWithIdles()
    {
        var reader = ReaderWithGmsts("20", "500");
        AddIdle(reader, AttackerIdle, "1", "1.5", [LevelRow(3)]);
        AddIdle(reader, VictimIdle, "1", "2.5", [LevelRow(3, runOn: 1)]);
        return reader;
    }

    private static void AddIdle(FakeRecordReader reader, string id, string paired, string delay, IReadOnlyList<RecordCondition> rows)
    {
        var record = reader.Add(id, "IDLE", "Idle" + id[..6]);
        record.Scalars["IDLE\\AnimationFile"] = "meshes/actors/pair.hkx";
        record.Scalars["IDLE\\Paired"] = paired;
        record.Scalars["IDLE\\ReplayDelay"] = delay;
        record.Rows = rows;
        record.Conditions = rows.Count;
    }

    [Fact]
    public void Gmst_settings_read_percent_and_chance_and_gate_by_roll_and_health()
    {
        var settings = new PairedIdleFactsSource(ReaderWithGmsts("20", "500")).ReadSettings();
        Assert.True(settings.Live);
        Assert.Equal(0.2, settings.HealthFractionCap, 9);
        Assert.Equal(500, settings.ChancePerThousandValue);
        Assert.Equal(KillMoveDecision.Ready, KillMoveGate.Decide(settings, true, 0.2, 499, Idle(AttackerIdle), Idle(VictimIdle)));
        Assert.Equal(KillMoveDecision.RollMissed, KillMoveGate.Decide(settings, true, 0.2, 500, Idle(AttackerIdle), Idle(VictimIdle)));
        Assert.Equal(KillMoveDecision.HealthAboveCap, KillMoveGate.Decide(settings, true, 0.21, 0, Idle(AttackerIdle), Idle(VictimIdle)));
        Assert.Equal(KillMoveDecision.SettingsMissing, KillMoveGate.Decide(new PairedIdleFactsSource(ReaderWithGmsts(null, null)).ReadSettings(), true, 0.1, 0, Idle(AttackerIdle), Idle(VictimIdle)));
    }

    [Fact]
    public void Gmst_float_percent_still_counts_when_integer_is_absent()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", KillMoveSettings.MaxHealthPercentFloatSetting).Scalars[GmstSettings.FloatPath] = "15.5";
        reader.Add("000002:Fallout4.esm", "GMST", KillMoveSettings.RandomSetting).Scalars[GmstSettings.IntegerPath] = "250";
        var settings = new PairedIdleFactsSource(reader).ReadSettings();
        Assert.True(settings.Live);
        Assert.Equal(0.155, settings.HealthFractionCap, 9);
        Assert.Equal(250, settings.ChancePerThousandValue);
    }

    [Fact]
    public void Idle_records_parse_paired_flag_file_delay_and_related_link()
    {
        var reader = ReaderWithIdles();
        var source = new PairedIdleFactsSource(reader);
        var attacker = Actor("attacker", 1);
        var victim = Actor("victim", 0.1);
        var facts = source.Read(AttackerIdle, attacker, victim);
        Assert.NotNull(facts);
        Assert.True(facts!.IsPaired);
        Assert.Equal("meshes/actors/pair.hkx", facts.AnimationFile);
        Assert.True(facts.HasPlayableSignal);
        Assert.Equal(1.5, facts.ReplayDelaySeconds);
        Assert.Equal(new[] { AttackerIdle, VictimIdle }, source.PairedIdleWinners());
        Assert.Null(source.Read("000001:Fallout4.esm", attacker, victim));
    }

    [Fact]
    public void Idle_conditions_gate_on_subject_and_target_levels()
    {
        var source = new PairedIdleFactsSource(ReaderWithIdles());
        var strongAttacker = Actor("attacker", 1, level: 5);
        var weakVictim = Actor("victim", 0.1, level: 2);
        var weakAttacker = Actor("attacker", 1, level: 2);
        var strongVictim = Actor("victim", 0.1, level: 5);
        Assert.True(source.Read(AttackerIdle, strongAttacker, weakVictim)!.ConditionsPass);
        Assert.False(source.Read(AttackerIdle, weakAttacker, strongVictim)!.ConditionsPass);
        Assert.True(source.Read(VictimIdle, strongVictim, strongAttacker)!.ConditionsPass);
        Assert.False(source.Read(VictimIdle, strongVictim, weakAttacker)!.ConditionsPass);
    }

    [Fact]
    public void Planner_returns_ready_only_for_melee_low_health_passing_paired_idles()
    {
        var source = new PairedIdleFactsSource(ReaderWithIdles());
        var attacker = Actor("attacker", 1);
        var victim = Actor("victim", 0.1);
        var decision = PairedKillMovePlanner.Plan(source, new PairedKillMoveRequest(attacker, victim, AttackerIdle, VictimIdle, true, 42, 10), out var plan);
        Assert.Equal(KillMoveDecision.Ready, decision);
        Assert.NotNull(plan);
        Assert.Equal("attacker", plan!.AttackerKey);
        Assert.Equal("victim", plan.VictimKey);
        Assert.Equal(42, plan.Damage);
        Assert.Equal(2.5, plan.DurationSeconds, 9);
        Assert.Equal(KillMoveDecision.WeaponNotMelee, PairedKillMovePlanner.Plan(source, new PairedKillMoveRequest(attacker, victim, AttackerIdle, VictimIdle, false, 42, 10), out var ranged));
        Assert.Null(ranged);
        Assert.Equal(KillMoveDecision.AttackerIdleMissing, PairedKillMovePlanner.Plan(source, new PairedKillMoveRequest(attacker, victim, null, VictimIdle, true, 42, 10), out var missing));
        Assert.Null(missing);
    }

    [Theory]
    [InlineData(1.0, 1.0, 1.0, true)]
    [InlineData(2.5, 0.5, 0.5, true)]
    [InlineData(2.51, 1.0, 1.0, false)]
    [InlineData(1.0, 0.49, 1.0, false)]
    [InlineData(1.0, 1.0, 0.49, false)]
    [InlineData(-0.1, 1.0, 1.0, false)]
    public void Placement_gate_requires_close_mutual_facing(double distance, double attackerCos, double victimCos, bool ready)
    {
        Assert.Equal(ready, KillMovePlacementGate.IsPairedReady(new KillMovePlacement(distance, attackerCos, victimCos)));
    }

    [Fact]
    public void Placement_gate_rejects_non_finite_values()
    {
        Assert.False(KillMovePlacementGate.IsPairedReady(new KillMovePlacement(double.NaN, 1, 1)));
        Assert.False(KillMovePlacementGate.IsPairedReady(new KillMovePlacement(1, double.PositiveInfinity, 1)));
        Assert.False(KillMovePlacementGate.IsPairedReady(new KillMovePlacement(1, 1, double.NaN)));
    }

    [Fact]
    public void Session_locks_pair_delivers_once_on_hit_frame_and_times_out()
    {
        var session = new PairedKillMoveSession();
        var delivered = 0;
        var ended = new List<KillMoveEndKind>();
        session.DamageDue += _ => delivered++;
        session.Ended += (_, kind) => ended.Add(kind);
        var plan = KillMovePlan.Create("attacker", "victim", Idle(AttackerIdle), Idle(VictimIdle), 42);
        Assert.True(session.TryBegin(plan));
        Assert.True(session.Locks("ATTACKER", "Victim"));
        Assert.False(session.TryBegin(plan));
        Assert.Equal(KillMoveAdvance.DamageDue, session.Advance(0.1, true));
        Assert.Equal(1, delivered);
        Assert.Equal(KillMoveAdvance.None, session.Advance(0.1, true));
        Assert.Equal(KillMoveAdvance.Ended, session.Advance(2.0, false));
        Assert.Equal(new[] { KillMoveEndKind.Completed }, ended);
        Assert.False(session.Active);
        Assert.True(session.DamageDelivered);
    }

    [Fact]
    public void Session_interrupt_before_hit_frame_aborts_without_damage()
    {
        var session = new PairedKillMoveSession();
        var delivered = 0;
        session.DamageDue += _ => delivered++;
        Assert.True(session.TryBegin(KillMovePlan.Create("attacker", "victim", Idle(AttackerIdle), Idle(VictimIdle), 42)));
        Assert.True(session.Interrupt("victim escaped"));
        Assert.Equal(0, delivered);
        Assert.Equal(KillMoveEndKind.Interrupted, session.EndKind);
        Assert.Equal("victim escaped", session.EndReason);
        Assert.False(session.Active);
    }

    [Fact]
    public void Session_rejects_self_pair_and_non_positive_damage()
    {
        var session = new PairedKillMoveSession();
        Assert.False(session.TryBegin(KillMovePlan.Create("same", "SAME", Idle(VictimIdle), Idle(VictimIdle), 10)));
        Assert.False(session.TryBegin(KillMovePlan.Create("attacker", "victim", Idle(AttackerIdle), Idle(VictimIdle), 0)));
        Assert.Equal(KillMoveAdvance.None, session.Advance(1, true));
    }

    [Fact]
    public void Session_times_out_with_fallback_duration_when_idles_have_no_replay_delay()
    {
        var noDelayAttacker = new PairedIdleFacts(AttackerIdle, "meshes/actors/pair.hkx", null, true, VictimIdle, null, true);
        var noDelayVictim = new PairedIdleFacts(VictimIdle, "meshes/actors/pair.hkx", null, true, null, 0, true);
        var plan = KillMovePlan.Create("attacker", "victim", noDelayAttacker, noDelayVictim, 25);
        Assert.Equal(KillMovePlan.DefaultFallbackDurationSeconds, plan.DurationSeconds);
        var session = new PairedKillMoveSession();
        Assert.True(session.TryBegin(plan));
        Assert.Equal(KillMoveAdvance.None, session.Advance(1.0, false));
        Assert.Equal(KillMoveAdvance.Ended, session.Advance(KillMovePlan.DefaultFallbackDurationSeconds, false));
        Assert.False(session.Active);
        Assert.True(session.DamageDelivered);
        Assert.Equal(KillMoveEndKind.Completed, session.EndKind);
    }
}
}
