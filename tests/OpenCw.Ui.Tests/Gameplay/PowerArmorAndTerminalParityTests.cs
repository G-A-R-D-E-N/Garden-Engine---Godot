using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PowerArmorAndTerminalParityTests
{
    private sealed class StubTerminalSource(TerminalNode root) : ITerminalSource
    {
        public TerminalOpening Open(string terminalId) => new(TerminalOpenStatus.Open, root.Id);
        public TerminalNode? Node(string terminalId, string nodeId) => nodeId == root.Id ? root : null;
        public bool IsValid(string terminalId) => true;
        public void EntryRun(string terminalId, string nodeId, string entryId) { }
        public void HackFinished(string terminalId, HackingOutcome outcome) { }
    }

    [Fact]
    public void Dynamic_battery_damage_rate_scales_core_drain_and_remaining_minutes()
    {
        var items = new PlayerItems();
        items.Add("core", 1);
        var session = new PowerArmorSession(_ => true, key => key == "core", items,
            new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 10, PerActionPoint: 0.5), Capacity: 100, DamageRate: 1));
        var frame = session.Frame("frame1");
        session.InsertCore(frame, "core", 1, items);
        session.Enter(frame);

        // Nuclear Physicist rank 2 halves battery drain rate (0.5)
        session.BatteryDamageRate = () => 0.5;
        session.Tick(4, running: true);
        Assert.Equal(0.8, frame.CoreCharge, 6);

        // MinutesLeft uses dynamic rate: 80 units / (10 * 0.5 units/s) = 16s -> 1 min
        Assert.Equal(1, session.Current!.CoreMinutesRemaining);

        // AP drain from jetpack/sprint also uses dynamic rate
        var feed = new PowerArmorDrainFeed(session);
        feed.Tick(0.1, sprinting: false, actionPoints: 100);
        feed.Tick(0.1, sprinting: false, actionPoints: 60); // 40 AP spent * 0.5 * 0.5 = 10 units -> 0.1 charge
        Assert.Equal(0.7, frame.CoreCharge, 6);
    }

    [Fact]
    public void Tick_auto_reloads_a_spare_core_even_when_standing_still()
    {
        var items = new PlayerItems();
        items.Add("core", 1);
        var session = new PowerArmorSession(_ => true, key => key == "core", items,
            new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 10), Capacity: 100, DamageRate: 1));
        var frame = session.Frame("frame1");
        session.InsertCore(frame, "core", 0, items);
        session.Enter(frame);
        Assert.True(session.PowerLost);

        items.Add("core", 1);
        session.Tick(0.1, running: false);
        Assert.Equal(1, frame.CoreCharge);
        Assert.False(session.PowerLost);
        Assert.Equal(0, items.CountOf("core"));
    }

    [Fact]
    public void Jetpack_scales_min_fuel_and_drain_by_max_action_points()
    {
        var jet = new PowerArmorJetpack(new PowerArmorJetpackSettings
        {
            Enabled = true,
            ThrustInitial = 300,
            ThrustSustained = 100,
            TimeToSustained = 1.0,
            DrainInitial = 40,
            DrainSustained = 20,
            MinFuelRequired = 10, // 10% of max AP
            InitialOnlyOnTakeoff = true,
        });

        // With maxAp = 200, 10% = 20 AP required strictly (> 20)
        Assert.Null(jet.Tick(0.5, held: true, pressed: true, onFloor: true, actionPoints: 20, maxActionPoints: 200, out var spent));
        Assert.Equal(0, spent);

        // At 100 AP (> 20), t = 0 -> factor = 1.0 -> thrust = 300, t after = 0.5 < 1.0 -> drainRate = 40, scaled by 200 * 0.01 = 2 -> 80/s * 0.5s = 40 AP
        var thrust = jet.Tick(0.5, held: true, pressed: true, onFloor: true, actionPoints: 100, maxActionPoints: 200, out spent);
        Assert.NotNull(thrust);
        Assert.Equal(300, thrust!.Value, 6);
        Assert.Equal(40, spent, 6);
    }

    [Fact]
    public void Strike_raises_critical_and_broken_events_and_respects_part_damage_multiplier()
    {
        var items = new PlayerItems();
        var session = new PowerArmorSession(_ => true, _ => false, items)
        {
            Settings = new PowerArmorSettings
            {
                PartDamageMultiplier = 0.5,
                Limb = new PowerArmorLimbRule(1, 0, 1, 0, 1, 0, 0, CriticalPercent: 25),
            },
        };
        var frame = session.Frame("frame1");
        var facts = new PowerArmorPieceFacts(Health: 100, ArmorRating: 50);
        frame.PieceFacts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts> { [PowerArmorPartId.LeftArm] = facts };
        session.Enter(frame);

        var criticals = new List<PowerArmorPartId>();
        var broken = new List<PowerArmorPartId>();
        session.PartCritical += (_, part) => criticals.Add(part);
        session.PartBroken += (_, part) => broken.Add(part);

        // Multiplier 0.5 halves 160 damage -> 80 damage -> condition 0.20 (< 0.25 critical)
        var first = session.Strike(PowerArmorPartId.LeftArm, hitDamage: 160, extraResistance: 0, facts);
        Assert.NotNull(first);
        Assert.True(first!.Value.TurnedCritical);
        Assert.False(first.Value.Destroyed);
        Assert.Equal([PowerArmorPartId.LeftArm], criticals);
        Assert.Empty(broken);
        Assert.Equal(50, session.TotalArmorRating);

        // Multiplier 0.5 halves 60 damage -> 30 damage -> breaks remaining 20 and zeroes TotalArmorRating
        var second = session.Strike(PowerArmorPartId.LeftArm, hitDamage: 60, extraResistance: 0, facts);
        Assert.NotNull(second);
        Assert.True(second!.Value.Destroyed);
        Assert.Equal([PowerArmorPartId.LeftArm], broken);
        Assert.Equal(0, session.TotalArmorRating);
    }

    [Fact]
    public void Hold_to_exit_respects_exit_clearance_check()
    {
        var session = new PowerArmorSession(_ => true, _ => false, new PlayerItems());
        session.Enter(session.Frame("frame1"));
        var clear = false;
        session.IsExitClear = () => clear;

        Assert.False(session.HoldToExit(1.0, 0.4));
        Assert.True(session.InArmor);

        clear = true;
        Assert.True(session.HoldToExit(1.0, 0.4));
        Assert.False(session.InArmor);
    }

    [Fact]
    public void Holotape_source_surfaces_pre_inserted_terminal_holotapes_at_top_level()
    {
        const string Terminal = "000100:Fallout4.esm";
        const string PreTape = "000200:Fallout4.esm";
        var reader = new FakeRecordReader();
        var note = reader.Add(PreTape, Holotape.Signature, "VaultTape", "Vault Welcome");
        note.Scalars["NOTE\\Type"] = "0";
        note.Links["SNAM"] = ["000300:Fallout4.esm"];

        var loaded = new List<Holotape>();
        var root = new TerminalNode("root", "HEADER", "WELCOME", "BODY", []);
        var source = new HolotapeTerminalSource(
            new StubTerminalSource(root),
            reader,
            carried: () => [],
            loaded: loaded.Add,
            playable: _ => true,
            inserted: id => id == Terminal ? [PreTape] : []);

        var opening = source.Open(Terminal);
        Assert.Equal(TerminalOpenStatus.Open, opening.Status);

        var node = source.Node(Terminal, "root");
        Assert.NotNull(node);
        var entry = Assert.Single(node!.Entries);
        Assert.Equal(PreTape, entry.Id);
        Assert.Equal("Vault Welcome", entry.Text);

        source.EntryRun(Terminal, "root", PreTape);
        Assert.Single(loaded);
        Assert.Equal(PreTape, loaded[0].Key);
    }
}
