using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using Xunit;

namespace OpenCw.Ui.Tests
{

[Collection("PlayerHealth")]
public sealed class PairKillMoveTests
{
    private const string AttackerIdle = "000A01:Fallout4.esm";
    private const string VictimIdle = "000A02:Fallout4.esm";

    private static PairedIdleFacts Idle(string key, bool paired = true, bool pass = true) =>
        new(key, "meshes/actors/pair.hkx", null, paired, VictimIdle, 1.5, pass);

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
