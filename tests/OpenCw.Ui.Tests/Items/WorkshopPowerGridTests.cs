using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class WorkshopPowerGridTests
{
    static PowerNodeState Gen(string token, int supply, double x = 0) =>
        new(token, PowerNodeKind.Generator, supply, 0, x, 0, 0, Connectable: true);

    static PowerNodeState Consumer(string token, int demand, double x = 0) =>
        new(token, PowerNodeKind.Consumer, 0, demand, x, 0, 0, Connectable: true);

    static PowerNodeState Pylon(string token, double radius, double x = 0) =>
        new(token, PowerNodeKind.Pylon, 0, 0, x, 0, 0, Connectable: true, RadiationRadius: radius);

    static WorkshopPowerGrid Grid(params PowerNodeState[] nodes)
    {
        var grid = new WorkshopPowerGrid();
        foreach (var node in nodes) grid.Register(node);
        return grid;
    }

    [Fact]
    public void A_respawned_wire_end_raises_Changed_so_the_wire_is_drawn_again()
    {
        var grid = Grid(Gen("g", 10), Consumer("c", 3, 2));
        Assert.True(grid.Connect("g", "c").Connected);
        var changed = 0;
        grid.Changed += () => changed++;

        grid.Register(Consumer("c", 3, 2));

        Assert.Equal(1, changed);
        Assert.Single(grid.Wires);
    }

    [Fact]
    public void Power_totals_past_the_int_range_stop_at_the_maximum()
    {
        var reader = new FakeRecordReader();
        var grid = Grid(Gen("a", int.MaxValue), Gen("b", int.MaxValue, 1));
        var session = new WorkshopSession(new RecordWorkshopCatalog(reader, new FakeStock(), []),
            new ComponentPool(reader, new PlayerItems(), []), _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks { Aimed = () => null, Power = grid });

        Assert.Equal(int.MaxValue, grid.LiveSupply(new HashSet<string> { "a", "b" }));
        Assert.Equal(int.MaxValue, session.Settlement!.Values[SettlementStat.Power]);

        Assert.True(grid.Connect("a", "b").Connected);

        Assert.Equal(int.MaxValue, Assert.Single(grid.Snapshot.Subnets).Supply);
    }

    [Fact]
    public void Wiring_is_counted_as_a_change()
    {
        var grid = Grid(Gen("g", 10), Consumer("c", 3, 2));
        var before = grid.Revision;

        grid.Connect("g", "c");

        Assert.True(grid.Revision > before);
    }

    [Fact]
    public void Activating_a_placed_switch_flips_it_and_leaves_other_activators_alone()
    {
        var grid = Grid(new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 0, 0, 0, Connectable: true), Gen("g", 10));
        var handler = new OpenCommonwealth.Services.Interaction.ActivatorActivation([grid.SwitchOpener()]);
        static OpenCommonwealth.Services.Interaction.ActivationTarget Target(string key) =>
            new(key, "", "Activator", new HashSet<string>(), 0, null, false, 0, null);

        Assert.Equal("power switch", handler.ActivateTarget(Target("s")).Detail);
        Assert.False(grid.NodeOf("s")!.SwitchOn);
        handler.ActivateTarget(Target("s"));
        Assert.True(grid.NodeOf("s")!.SwitchOn);
        Assert.Equal("no default action", handler.ActivateTarget(Target("g")).Detail);
    }

    [Fact]
    public void A_wired_consumer_is_powered_by_a_generator()
    {
        var grid = Grid(Gen("g", 10), Consumer("c", 3, 2));

        Assert.True(grid.Connect("g", "c").Connected);
        Assert.True(grid.IsPowered("c"));
        var subnet = Assert.Single(grid.Snapshot.Subnets);
        Assert.Equal(10, subnet.Supply);
        Assert.Equal(3, subnet.Demand);
        Assert.True(subnet.Live);
        Assert.False(subnet.Overloaded);
    }

    [Fact]
    public void A_disconnected_subnet_without_supply_stays_dark()
    {
        var grid = Grid(Consumer("c1", 2), Consumer("c2", 2, 1), Gen("g", 10, 50));

        Assert.True(grid.Connect("c1", "c2").Connected);
        Assert.False(grid.IsPowered("c1"));
        Assert.False(grid.IsPowered("c2"));
        Assert.Equal(2, grid.Snapshot.Subnets.Count);
        Assert.Contains(grid.Snapshot.Subnets, s => s.NodeTokens.SequenceEqual(["c1", "c2"]));
        Assert.Contains(grid.Snapshot.Subnets, s => s.NodeTokens.SequenceEqual(["g"]));
    }

    [Fact]
    public void An_overloaded_subnet_keeps_the_earlier_receivers_on_until_the_supply_runs_out()
    {
        var grid = Grid(Gen("g", 5), Consumer("c1", 4, 1), Consumer("c2", 4, 2), Consumer("c3", 1, 3));
        grid.Connect("g", "c3");
        grid.Connect("g", "c2");
        grid.Connect("g", "c1");

        var subnet = Assert.Single(grid.Snapshot.Subnets);
        Assert.True(subnet.Overloaded);
        Assert.True(subnet.Live);
        Assert.True(grid.IsPowered("c1"));
        Assert.False(grid.IsPowered("c2"));
        Assert.False(grid.IsPowered("c3"));
        Assert.True(grid.IsPowered("g"));
    }

    [Fact]
    public void Wireless_receivers_take_no_capacity_and_only_hear_a_powered_radiator()
    {
        var grid = Grid(Pylon("p", 6), Consumer("wired", 2, 1), Consumer("near", 9, 2), Gen("g", 2, -3),
            new PowerNodeState("plug", PowerNodeKind.Consumer, 0, 1, 3, 0, 0, Connectable: true, HasConnector: true));
        Assert.False(grid.IsPowered("near"));

        grid.Connect("g", "p");
        grid.Connect("p", "wired");

        Assert.True(grid.IsPowered("wired"));
        Assert.True(grid.IsPowered("near"));
        Assert.False(grid.IsPowered("plug"));
        Assert.Contains(grid.Snapshot.Subnets, subnet => subnet.NodeTokens.SequenceEqual(["near"]));
        var loaded = new WorkshopPowerGrid();
        loaded.Apply(grid.Sections());
        Assert.True(loaded.NodeOf("plug")!.HasConnector);
        Assert.False(loaded.IsPowered("plug"));
    }

    [Fact]
    public void Power_radiation_is_read_in_game_units_through_the_quest_property()
    {
        var reader = new FakeRecordReader();
        PowerFixtures.Workshop(reader);
        reader.Records[PowerFixtures.WorkshopQuest].ScriptObjects[PowerNodeClassifier.PowerRadiationProperty] = PowerFixtures.UnnamedReachAv;
        reader.Add("000001:a.esm", "STAT", "Pylon");
        PowerFixtures.Keywords(reader, "000001:a.esm", PowerNodeClassifier.ConnectionKeyword);
        PowerFixtures.Properties(reader, "000001:a.esm", (PowerFixtures.UnnamedReachAv, "700"));

        var facts = WorkshopPowerFacts.Of(reader, "000001:a.esm");

        Assert.Equal(700 / OpenCommonwealth.Services.WorldScale.UnitsPerMeter, facts.RadiationRadius, 2);
        Assert.True(facts.HasConnector);
    }

    [Fact]
    public void Wiring_switching_pulsing_and_the_overload_toggle_each_move_the_grid_revision()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, Connectable: true),
            new PowerNodeState("counter", PowerNodeKind.LogicCounter, 0, 0, 2, 0, 0, CounterTarget: 2, Connectable: true));
        var revision = grid.Revision;

        Assert.True(grid.Connect("g", "s").Connected);
        Assert.True(grid.Revision > revision);
        revision = grid.Revision;

        Assert.True(grid.ToggleSwitch("s"));
        Assert.True(grid.Revision > revision);
        revision = grid.Revision;

        grid.PulseInput("counter");
        Assert.True(grid.Revision > revision);
        revision = grid.Revision;

        grid.OverloadChecks = !grid.OverloadChecks;
        Assert.True(grid.Revision > revision);
    }

    [Fact]
    public void A_switch_gates_the_consumer_behind_it()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, Connectable: true),
            Consumer("c", 3, 2));
        grid.Connect("g", "s");
        grid.Connect("s", "c");
        Assert.True(grid.IsPowered("c"));
        Assert.True(grid.IsPowered("s"));

        Assert.True(grid.ToggleSwitch("s"));
        Assert.False(grid.IsPowered("c"));
        Assert.False(grid.IsPowered("s"));
        Assert.True(grid.IsPowered("g"));

        grid.SetSwitch("s", true);
        Assert.True(grid.IsPowered("c"));
    }

    [Fact]
    public void Logic_gates_combine_their_inputs()
    {
        var grid = Grid(Gen("g", 20),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, Connectable: true),
            new PowerNodeState("and", PowerNodeKind.LogicAnd, 0, 0, 2, 0, 0, Connectable: true),
            new PowerNodeState("or", PowerNodeKind.LogicOr, 0, 0, 3, 0, 0, Connectable: true),
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 4, 0, 0, Connectable: true),
            Consumer("c-and", 1, 5), Consumer("c-or", 1, 6), Consumer("c-not", 1, 7));
        grid.Connect("g", "s");
        grid.Connect("s", "and");
        grid.Connect("g", "and");
        grid.Connect("s", "or");
        grid.Connect("and", "c-and");
        grid.Connect("or", "c-or");
        grid.Connect("s", "not");
        grid.Connect("not", "c-not");

        Assert.True(grid.IsPowered("and"));
        Assert.True(grid.IsPowered("c-and"));
        Assert.True(grid.IsPowered("or"));
        Assert.True(grid.IsPowered("c-or"));
        Assert.False(grid.IsPowered("not"));
        Assert.False(grid.IsPowered("c-not"));

        grid.SetSwitch("s", false);

        Assert.False(grid.IsPowered("and"));
        Assert.False(grid.IsPowered("c-and"));
        Assert.False(grid.IsPowered("or"));
        Assert.False(grid.IsPowered("c-or"));
        Assert.True(grid.IsPowered("not"));
        Assert.True(grid.IsPowered("c-not"));
    }

    [Fact]
    public void A_consumer_behind_an_off_not_gate_stays_dark()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 1, 0, 0, Connectable: true),
            Consumer("c", 1, 2));
        grid.Connect("g", "not");
        grid.Connect("not", "c");

        for (var i = 0; i < 5; i++) grid.Resolve();

        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void A_not_gate_inverts_its_input_without_oscillating()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 1, 0, 0, Connectable: true),
            Consumer("c", 1, 2));
        grid.Connect("g", "not");
        grid.Connect("not", "c");

        Assert.False(grid.IsPowered("not"));
        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void A_not_gate_fires_when_its_input_is_dark()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, SwitchOn: false, Connectable: true),
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 2, 0, 0, Connectable: true),
            Consumer("c", 1, 3));
        grid.Connect("g", "s");
        grid.Connect("s", "not");
        grid.Connect("not", "c");

        Assert.True(grid.IsPowered("not"));
        Assert.True(grid.IsPowered("c"));
    }

    [Fact]
    public void An_and_gate_needs_both_upstream_inputs_powered()
    {
        var grid = Grid(Gen("g", 20),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, Connectable: true),
            new PowerNodeState("and", PowerNodeKind.LogicAnd, 0, 0, 2, 0, 0, Connectable: true),
            Consumer("c", 1, 3));
        grid.Connect("g", "s");
        grid.Connect("s", "and");
        grid.Connect("g", "and");
        grid.Connect("and", "c");
        Assert.True(grid.IsPowered("and"));
        Assert.True(grid.IsPowered("c"));

        grid.SetSwitch("s", false);
        Assert.False(grid.IsPowered("and"));
        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void A_not_gate_with_a_pylon_behind_it_stays_dark_without_oscillating()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 1, 0, 0, Connectable: true),
            Pylon("p", 0, 2),
            Consumer("c", 1, 3));
        grid.Connect("g", "not");
        grid.Connect("not", "p");
        grid.Connect("p", "c");

        Assert.False(grid.IsPowered("not"));
        Assert.False(grid.IsPowered("p"));
        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void An_and_gate_powers_a_pylon_behind_it()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("and", PowerNodeKind.LogicAnd, 0, 0, 1, 0, 0, Connectable: true),
            Pylon("p", 0, 2),
            Consumer("c", 1, 3));
        grid.Connect("g", "and");
        grid.Connect("and", "p");
        grid.Connect("p", "c");

        Assert.True(grid.IsPowered("and"));
        Assert.True(grid.IsPowered("p"));
        Assert.True(grid.IsPowered("c"));
    }

    [Fact]
    public void A_not_gate_with_no_input_stays_dark_even_with_a_generator_elsewhere()
    {
        var grid = Grid(Gen("g2", 10),
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 1, 0, 0, Connectable: true),
            Consumer("c", 1, 2));
        grid.Connect("not", "c");

        Assert.False(grid.IsPowered("not"));
        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void Settlement_readout_counts_live_subnets_only()
    {
        var reader = new FakeRecordReader();
        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), []);
        var pool = new ComponentPool(reader, new PlayerItems(), []);
        var grid = Grid(Gen("g", 15),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, Connectable: true),
            Consumer("c", 4, 2));
        grid.Connect("g", "s");
        grid.Connect("s", "c");
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks { Aimed = () => null, Power = grid });

        Assert.Equal(11, session.Settlement!.Values[SettlementStat.Power]);

        grid.SetSwitch("s", false);

        Assert.Equal(15, session.Settlement!.Values[SettlementStat.Power]);
        Assert.DoesNotContain(SettlementStat.Power, session.Settlement.Alerts);
        Assert.Null(new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks { Power = grid }).Settlement);
        Assert.Null(new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks { Aimed = () => null, Power = new WorkshopPowerGrid() }).Settlement);
    }

    [Fact]
    public void Re_registering_a_switch_preserves_its_loaded_state_and_raises_changed()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, SwitchOn: false, Connectable: true),
            Consumer("c", 3, 2));
        grid.Connect("g", "s");
        grid.Connect("s", "c");
        var changed = 0;
        grid.Changed += () => changed++;

        grid.Register(new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, Connectable: true));

        Assert.False(grid.NodeOf("s")!.SwitchOn);
        Assert.False(grid.IsPowered("c"));
        Assert.True(changed >= 1);
    }

    [Fact]
    public void Re_registering_a_counter_preserves_its_loaded_latch()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("counter", PowerNodeKind.LogicCounter, 0, 0, 1, 0, 0, CounterTarget: 2, CounterLatch: true, Connectable: true),
            Consumer("c", 2, 2));
        grid.Connect("g", "counter");
        grid.Connect("counter", "c");

        grid.Register(new PowerNodeState("counter", PowerNodeKind.LogicCounter, 0, 0, 1, 0, 0, CounterTarget: 2, Connectable: true));

        Assert.True(grid.NodeOf("counter")!.CounterLatch);
        Assert.True(grid.IsPowered("counter"));
        Assert.True(grid.IsPowered("c"));
    }

    [Fact]
    public void With_overload_checks_turned_off_demand_never_cuts_power()
    {
        var grid = Grid(Gen("g", 5), Consumer("c1", 4, 1), Consumer("c2", 4, 2));
        grid.OverloadChecks = false;
        grid.Connect("g", "c1");
        grid.Connect("g", "c2");

        var subnet = Assert.Single(grid.Snapshot.Subnets);
        Assert.False(grid.OverloadChecks);
        Assert.False(subnet.Overloaded);
        Assert.True(subnet.Live);
        Assert.True(grid.IsPowered("c1"));
        Assert.True(grid.IsPowered("c2"));
    }

    [Fact]
    public void An_unpowered_subnet_is_not_overloaded()
    {
        var grid = Grid(Consumer("c1", 2), Consumer("c2", 2, 1));
        grid.Connect("c1", "c2");

        var subnet = Assert.Single(grid.Snapshot.Subnets);
        Assert.Equal(0, subnet.Supply);
        Assert.Equal(4, subnet.Demand);
        Assert.False(subnet.Overloaded);
        Assert.False(subnet.Live);
    }

    [Fact]
    public void Cancel_clears_a_held_wire()
    {
        var reader = new FakeRecordReader();
        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), []);
        var pool = new ComponentPool(reader, new PlayerItems(), []);
        var grid = Grid(Gen("g", 10), Consumer("c", 2, 2));
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks { Power = grid });

        session.Follow(new WireRequested("g"));
        Assert.Equal(WorkshopAim.WireHeld, session.Aim);
        session.Follow(new CancelRequested());

        Assert.Equal(WorkshopAim.Browsing, session.Aim);
        Assert.Null(session.WireOrigin);
    }

    [Fact]
    public void An_inputless_not_gate_without_a_generator_powers_nothing()
    {
        var grid = Grid(
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 0, 0, 0, Connectable: true),
            Consumer("c", 1, 1));
        grid.Connect("not", "c");

        Assert.False(grid.IsPowered("not"));
        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void Chained_same_kind_gates_receive_their_upstream_input()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("and1", PowerNodeKind.LogicAnd, 0, 0, 1, 0, 0, Connectable: true),
            new PowerNodeState("and2", PowerNodeKind.LogicAnd, 0, 0, 2, 0, 0, Connectable: true),
            Consumer("c", 1, 3));
        grid.Connect("g", "and1");
        grid.Connect("and1", "and2");
        grid.Connect("and2", "c");

        Assert.True(grid.IsPowered("and1"));
        Assert.True(grid.IsPowered("and2"));
        Assert.True(grid.IsPowered("c"));
    }

    [Fact]
    public void A_downstream_gate_is_not_counted_as_an_upstream_input()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, Connectable: true),
            new PowerNodeState("not", PowerNodeKind.LogicNot, 0, 0, 2, 0, 0, Connectable: true),
            new PowerNodeState("and", PowerNodeKind.LogicAnd, 0, 0, 3, 0, 0, Connectable: true),
            Consumer("c", 1, 4));
        grid.Connect("g", "s");
        grid.Connect("s", "not");
        grid.Connect("not", "and");
        grid.Connect("and", "c");

        Assert.False(grid.IsPowered("not"));
        Assert.False(grid.IsPowered("and"));
        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void A_counter_gate_latches_after_enough_pulses()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("counter", PowerNodeKind.LogicCounter, 0, 0, 1, 0, 0, CounterTarget: 2, Connectable: true),
            Consumer("c", 2, 2));
        grid.Connect("g", "counter");
        grid.Connect("counter", "c");

        Assert.False(grid.IsPowered("counter"));
        Assert.False(grid.PulseInput("counter"));
        Assert.False(grid.IsPowered("counter"));
        Assert.True(grid.PulseInput("counter"));
        Assert.True(grid.IsPowered("counter"));
        Assert.True(grid.IsPowered("c"));
    }

    [Fact]
    public void Wireless_radiation_feeds_neighbours_inside_the_radius()
    {
        var grid = Grid(Pylon("p", 6), Consumer("near", 2, 5), Consumer("far", 2, 20), Gen("g", 10, -3));
        grid.Connect("g", "p");

        Assert.True(grid.IsPowered("p"));
        Assert.True(grid.IsPowered("near"));
        Assert.False(grid.IsPowered("far"));
    }

    [Fact]
    public void Removing_a_node_drops_its_wires_and_unpowers_its_subnet()
    {
        var grid = Grid(Gen("g", 10), Consumer("c", 3, 2));
        grid.Connect("g", "c");
        Assert.True(grid.IsPowered("c"));

        Assert.True(grid.ObjectGone("g"));
        Assert.Empty(grid.Wires);
        Assert.False(grid.IsPowered("c"));
    }

    [Fact]
    public void Duplicate_and_overlong_wires_are_rejected()
    {
        var grid = Grid(Gen("g", 10), Consumer("c", 3, 2), Consumer("far", 1, 100));
        grid.WireMaxLength = () => 1750;

        Assert.True(grid.Connect("g", "c").Connected);
        Assert.Equal(PlacementStatus.WireDuplicate, grid.Connect("g", "c").Status);
        Assert.Equal(PlacementStatus.WireDuplicate, grid.Connect("c", "g").Status);
        Assert.Equal(PlacementStatus.WireTooLong, grid.Connect("g", "far").Status);
        Assert.Equal(PlacementStatus.Blocked, grid.Connect("g", "missing").Status);
        Assert.Single(grid.Wires);
    }

    [Fact]
    public void No_wire_is_accepted_while_the_length_setting_cannot_be_read()
    {
        var grid = Grid(Gen("g", 10), Consumer("c", 3, 2));
        grid.WireMaxLength = () => null;

        Assert.Equal(PlacementStatus.Blocked, grid.Connect("g", "c").Status);
        Assert.Empty(grid.Wires);
    }

    [Fact]
    public void The_grid_round_trips_through_its_save_section()
    {
        var grid = Grid(Gen("g", 10),
            new PowerNodeState("s", PowerNodeKind.Switch, 0, 0, 1, 0, 0, SwitchOn: false, Connectable: true),
            new PowerNodeState("counter", PowerNodeKind.LogicCounter, 0, 0, 2, 0, 0, CounterTarget: 2, Connectable: true),
            Consumer("c", 3, 3));
        grid.Connect("g", "s");
        grid.Connect("s", "c");
        grid.Connect("g", "counter");
        grid.PulseInput("counter");

        var sections = grid.Sections();
        var loaded = new WorkshopPowerGrid();
        loaded.Apply(sections);

        Assert.Equal(grid.Wires.OrderBy(w => w.A + w.B).ToArray(), loaded.Wires.OrderBy(w => w.A + w.B).ToArray());
        Assert.False(loaded.NodeOf("s")!.SwitchOn);
        Assert.Equal(10, loaded.Snapshot.Subnets.Sum(s => s.Supply));
        Assert.False(loaded.IsPowered("c"));
        Assert.True(loaded.PulseInput("counter"));
    }

    [Fact]
    public void Malformed_save_sections_are_rejected()
    {
        var grid = new WorkshopPowerGrid();
        var bad = new Dictionary<string, byte[]>
        {
            [WorkshopPowerGrid.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"nodes\":[]}"),
        };
        Assert.Throws<FormatException>(() => grid.Apply(bad));
        Assert.True(grid.IsEmpty);
    }

    [Fact]
    public void Record_facts_classify_real_workshop_keywords_and_the_named_power_generated_row()
    {
        var reader = new FakeRecordReader();
        PowerFixtures.Workshop(reader);
        reader.Add("000001:a.esm", "ACTI", "WorkshopGenerator");
        PowerFixtures.Keywords(reader, "000001:a.esm", PowerNodeClassifier.ConnectionKeyword, PowerNodeClassifier.SwitchKeyword, "WorkshopStartPoweredOn");
        PowerFixtures.Properties(reader, "000001:a.esm", (PowerFixtures.PowerGeneratedAv, "3"), (PowerFixtures.ResourceObjectAv, "1"));
        reader.Add("000002:a.esm", "LIGH", "workshopLightbulbLight");
        PowerFixtures.Keywords(reader, "000002:a.esm", PowerNodeClassifier.CanBePoweredKeyword);
        PowerFixtures.Properties(reader, "000002:a.esm", (PowerFixtures.UnnamedLightAv, "1"));
        reader.Add("000003:a.esm", "ACTI", "WorkshopPowerSwitchbox01");
        PowerFixtures.Keywords(reader, "000003:a.esm", PowerNodeClassifier.ConnectionKeyword, PowerNodeClassifier.CanBePoweredKeyword, PowerNodeClassifier.SwitchKeyword);
        PowerFixtures.Properties(reader, "000003:a.esm", (PowerFixtures.UnnamedReachAv, "256"));
        reader.Add("000004:a.esm", "STAT", "WorkshopPowerConnectorWall01");
        PowerFixtures.Keywords(reader, "000004:a.esm", PowerNodeClassifier.ConnectionKeyword);
        PowerFixtures.Properties(reader, "000004:a.esm", (PowerFixtures.UnnamedReachAv, "500"));
        reader.Add("000005:a.esm", "ACTI", "WorkshopTurretLaser");
        PowerFixtures.Keywords(reader, "000005:a.esm", PowerNodeClassifier.CanBePoweredKeyword);
        PowerFixtures.Properties(reader, "000005:a.esm", (PowerFixtures.UnnamedConsumerAv, "2"), (PowerFixtures.ResourceObjectAv, "1"));
        reader.Add("000006:a.esm", "ACTI", "WorkshopTelevision01");
        PowerFixtures.Keywords(reader, "000006:a.esm", PowerNodeClassifier.CanBePoweredKeyword, PowerNodeClassifier.SwitchKeyword);
        reader.Add("000007:a.esm", "ACTI", "WorkshopSiren01");
        PowerFixtures.Keywords(reader, "000007:a.esm", PowerNodeClassifier.ConnectionKeyword, PowerNodeClassifier.CanBePoweredKeyword, PowerNodeClassifier.SwitchKeyword);
        PowerFixtures.Properties(reader, "000007:a.esm", (PowerFixtures.UnnamedConsumerAv, "1"));
        reader.Add("000008:a.esm", "STAT", "Wall");
        reader.Add("000009:a.esm", "ACTI", "OldNames");
        PowerFixtures.Keywords(reader, "000009:a.esm", "CanBePowered", "PowerPylon", "PowerSwitch", "LogicGateAnd", "LogicGateCounter");

        var generator = WorkshopPowerFacts.Of(reader, "000001:a.esm");
        Assert.Equal((PowerNodeKind.Generator, 3, 0), (generator.Kind, generator.Supply, generator.Demand));
        var light = WorkshopPowerFacts.Of(reader, "000002:a.esm");
        Assert.Equal((PowerNodeKind.Consumer, 0, 0), (light.Kind, light.Supply, light.Demand));
        Assert.Equal(PowerNodeKind.Switch, WorkshopPowerFacts.Of(reader, "000003:a.esm").Kind);
        Assert.Equal(PowerNodeKind.Consumer, WorkshopPowerFacts.Of(reader, "000006:a.esm").Kind);
        Assert.Equal(PowerNodeKind.Consumer, WorkshopPowerFacts.Of(reader, "000007:a.esm").Kind);
        var connector = WorkshopPowerFacts.Of(reader, "000004:a.esm");
        Assert.Equal((PowerNodeKind.Pylon, 0.0), (connector.Kind, connector.RadiationRadius));
        Assert.Equal((PowerNodeKind.Consumer, 2), (WorkshopPowerFacts.Of(reader, "000005:a.esm").Kind, WorkshopPowerFacts.Of(reader, "000005:a.esm").Demand));
        Assert.Equal(PowerNodeKind.None, WorkshopPowerFacts.Of(reader, "000008:a.esm").Kind);
        Assert.Equal(PowerNodeKind.None, WorkshopPowerFacts.Of(reader, "000009:a.esm").Kind);
        Assert.Equal(PowerNodeKind.None, WorkshopPowerFacts.Of(reader, "0000FF:a.esm").Kind);
        Assert.True(WorkshopPowerFacts.Of(reader, "000001:a.esm").Connectable);
    }

    [Fact]
    public void Without_the_workshop_quest_script_no_row_is_read_as_power_generated()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "ACTI", "WorkshopGenerator");
        PowerFixtures.Keywords(reader, "000001:a.esm", PowerNodeClassifier.ConnectionKeyword);
        PowerFixtures.Properties(reader, "000001:a.esm", (PowerFixtures.PowerGeneratedAv, "3"));

        var facts = WorkshopPowerFacts.Of(reader, "000001:a.esm");

        Assert.Null(PowerNodeClassifier.PowerGeneratedValue(reader));
        Assert.Equal((PowerNodeKind.Pylon, 0), (facts.Kind, facts.Supply));

        PowerFixtures.Workshop(reader);
        var withQuest = WorkshopPowerFacts.Of(reader, "000001:a.esm");
        Assert.Equal(PowerFixtures.PowerGeneratedAv, PowerNodeClassifier.PowerGeneratedValue(reader));
        Assert.Equal((PowerNodeKind.Generator, 3), (withQuest.Kind, withQuest.Supply));
    }

    [Fact]
    public void Quests_naming_power_generated_resolve_to_the_engine_value_of_the_earliest_plugin()
    {
        var modFirst = PowerQuests(("0F0003:c.esp", PowerFixtures.UnnamedReachAv), ("0F0004:a.esm", "000001:a.esm"),
            ("0F0001:a.esm", PowerFixtures.PowerGeneratedAv), ("0F0002:b.esm", PowerFixtures.PowerGeneratedAv));
        Assert.Equal(PowerFixtures.PowerGeneratedAv, PowerNodeClassifier.PowerGeneratedValue(modFirst));
        Assert.Equal(3, WorkshopPowerFacts.Of(modFirst, "000001:a.esm").Supply);

        var masterDisagrees = PowerQuests(("0F0002:b.esm", PowerFixtures.PowerGeneratedAv), ("0F0001:a.esm", PowerFixtures.UnnamedReachAv),
            ("0F0003:c.esp", PowerFixtures.PowerGeneratedAv));
        Assert.Equal(PowerFixtures.UnnamedReachAv, PowerNodeClassifier.PowerGeneratedValue(masterDisagrees));
        Assert.Equal(0, WorkshopPowerFacts.Of(masterDisagrees, "000001:a.esm").Supply);
    }

    private static FakeRecordReader PowerQuests(params (string Quest, string Value)[] quests)
    {
        var reader = new FakeRecordReader();
        reader.Plugins.Clear();
        reader.Plugins.AddRange(["a.esm", "b.esm", "c.esp"]);
        foreach (var (quest, value) in quests)
            reader.Add(quest, "QUST", "Quest" + quest[..6]).ScriptObjects[PowerNodeClassifier.PowerGeneratedProperty] = value;
        reader.Add("000001:a.esm", "ACTI", "WorkshopGenerator");
        PowerFixtures.Keywords(reader, "000001:a.esm", PowerNodeClassifier.ConnectionKeyword);
        PowerFixtures.Properties(reader, "000001:a.esm", (PowerFixtures.PowerGeneratedAv, "3"));
        return reader;
    }

    [Fact]
    public void Catalog_items_carry_named_supply_and_demand_and_the_session_exposes_the_settlement_power_readout()
    {
        var reader = new FakeRecordReader();
        const string bench = "000010:a.esm";
        const string steel = "000030:a.esm";
        reader.Add(bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(steel, "CMPO", "c_Steel", "Steel");
        PowerFixtures.Workshop(reader);
        reader.Add("000040:a.esm", "ACTI", "WorkshopGeneratorLarge", "Generator");
        PowerFixtures.Keywords(reader, "000040:a.esm", PowerNodeClassifier.ConnectionKeyword, PowerNodeClassifier.SwitchKeyword);
        PowerFixtures.Properties(reader, "000040:a.esm", (PowerFixtures.PowerGeneratedAv, "10"), (PowerFixtures.ResourceObjectAv, "1"));
        reader.AddRecipe("000050:a.esm", "000040:a.esm", bench, [], (steel, 1));
        reader.Add("000041:a.esm", "ACTI", "WorkshopTurretLaser", "Turret");
        PowerFixtures.Keywords(reader, "000041:a.esm", PowerNodeClassifier.CanBePoweredKeyword);
        PowerFixtures.Properties(reader, "000041:a.esm", (PowerFixtures.UnnamedConsumerAv, "2"));
        reader.AddRecipe("000051:a.esm", "000041:a.esm", bench, [], (steel, 1));

        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), [bench]);
        var items = catalog.Roots.SelectMany(node => Flatten([node])).ToList();
        var generator = items.Single(i => i.Name == "Generator");
        Assert.Equal((10, false), (generator.Produces.Power, generator.PowerDemandUnknown));
        var turret = items.Single(i => i.Name == "Turret");
        Assert.Equal((2, false), (turret.PowerRequired, turret.PowerDemandUnknown));

        var grid = Grid(Gen("g", 15), Consumer("c", 4, 2));
        grid.Connect("g", "c");
        var pool = new ComponentPool(reader, new PlayerItems(), []);
        var outside = false;
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks { Aimed = () => null, Power = grid, OutsideBuildArea = () => outside });

        Assert.Equal(11, session.Settlement!.Values[SettlementStat.Power]);
        Assert.DoesNotContain(SettlementStat.Power, session.Settlement.Alerts);
        outside = true;
        Assert.Null(session.Settlement);
    }

    [Fact]
    public void Wire_intents_connect_two_nodes_through_the_session()
    {
        var reader = new FakeRecordReader();
        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), []);
        var pool = new ComponentPool(reader, new PlayerItems(), []);
        var grid = Grid(Gen("g", 10), Consumer("c", 2, 2));
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks { Power = grid });

        session.Follow(new WireRequested("g"));
        Assert.Equal(WorkshopAim.WireHeld, session.Aim);
        session.Follow(new WireTargetRequested("c"));

        Assert.True(session.LastWire!.Connected);
        Assert.True(grid.IsPowered("c"));
        Assert.Equal(WorkshopAim.Browsing, session.Aim);
    }

    [Fact]
    public void HasSharedPowerGrid_and_GatherPowered_reflect_connectivity_and_overrides()
    {
        var grid = Grid(
            Gen("g1", 10),
            new PowerNodeState("sw", PowerNodeKind.Switch, 0, 0, 0.5, 0, 0, SwitchOn: true, Connectable: true),
            Consumer("c1", 2, 1),
            Gen("g2", 5),
            Consumer("c2", 1, 10));
        grid.Connect("g1", "sw");
        grid.Connect("sw", "c1");
        grid.Connect("g2", "c2");

        Assert.True(grid.HasSharedPowerGrid("g1", "c1"));
        Assert.True(grid.HasSharedPowerGrid("g1", "g1"));
        Assert.False(grid.HasSharedPowerGrid("g1", "c2"));
        Assert.False(grid.HasSharedPowerGrid("g1", "missing"));
        Assert.False(grid.HasSharedPowerGrid("", "g1"));

        var powered = grid.GatherPowered();
        Assert.Contains("g1", powered);
        Assert.Contains("sw", powered);
        Assert.Contains("c1", powered);
        Assert.Contains("g2", powered);
        Assert.Contains("c2", powered);

        // Overriding the switch off cuts downstream power without mutating the live grid.
        var swOff = grid.GatherPowered("sw", false);
        Assert.DoesNotContain("c1", swOff);
        Assert.True(grid.IsPowered("c1"));

        // Overriding generator g1 off cuts g1's branch without affecting g2.
        var genOff = grid.GatherPowered("g1", false);
        Assert.DoesNotContain("c1", genOff);
        Assert.Contains("c2", genOff);
        Assert.True(grid.IsPowered("c1"));

        // An off switch still shares the wired grid with its endpoints, but disconnecting splits it.
        grid.SetSwitch("sw", false);
        Assert.True(grid.HasSharedPowerGrid("g1", "c1"));
        Assert.False(grid.IsPowered("c1"));

        // Save/load preserves grid membership and powered state.
        var sections = grid.Sections();
        var restored = new WorkshopPowerGrid();
        restored.Apply(sections);
        Assert.True(restored.HasSharedPowerGrid("g1", "c1"));
        Assert.False(restored.IsPowered("c1"));
        Assert.Contains("c1", restored.GatherPowered("sw", true));

        grid.Disconnect("sw", "c1");
        Assert.False(grid.HasSharedPowerGrid("g1", "c1"));
    }

    [Fact]
    public void TrackRequested_updates_session_tracked_items_and_invokes_hook()
    {
        var reader = new FakeRecordReader();
        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), []);
        var pool = new ComponentPool(reader, new PlayerItems(), []);
        var hookCalls = new List<(string Id, bool Tracked)>();
        var events = new List<(string Id, bool Tracked)>();
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks { Track = (id, on) => hookCalls.Add((id, on)) });
        session.Tracked += (id, on) => events.Add((id, on));

        session.Follow(new TrackRequested("recipe_turret", true));
        Assert.Contains("recipe_turret", session.TrackedItems);
        Assert.Equal([("recipe_turret", true)], hookCalls);
        Assert.Equal([("recipe_turret", true)], events);

        session.Follow(new TrackRequested("recipe_turret", false));
        Assert.DoesNotContain("recipe_turret", session.TrackedItems);
        Assert.Equal([("recipe_turret", true), ("recipe_turret", false)], hookCalls);
        Assert.Equal([("recipe_turret", true), ("recipe_turret", false)], events);
    }

    static IEnumerable<WorkshopItem> Flatten(IEnumerable<WorkshopNode> nodes) =>
        nodes.SelectMany(node => node.Item is { } item ? new[] { item } : Flatten(node.Children));
}

}
