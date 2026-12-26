using System.Text;
using Newtonsoft.Json.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Ba2;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.LoadOrder;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Prompts;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Streaming;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Session;
using OpenCommonwealth.Simulation.Services;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class ActivationBlocksSaveTests
{
    [Fact]
    public void Blocks_round_trip_through_a_save_section_with_their_hidden_text_flag()
    {
        var saved = new ActivationBlocks();
        saved.Set("000800:A.esp", true, true);
        saved.Set("000801:A.esp", true, false);

        var loaded = new ActivationBlocks();
        loaded.Apply(saved.Sections());

        Assert.True(loaded.IsBlocked("000800:A.esp"));
        Assert.True(loaded.HidesText("000800:A.esp"));
        Assert.True(loaded.IsBlocked("000801:A.esp"));
        Assert.False(loaded.HidesText("000801:A.esp"));
    }

    [Fact]
    public void A_prompt_text_override_round_trips_through_a_save_with_or_without_a_block()
    {
        var saved = new ActivationBlocks();
        saved.SetTextOverride("000800:A.esp", "000900:A.esp");

        var loaded = new ActivationBlocks();
        loaded.Apply(saved.Sections());

        Assert.Equal("000900:A.esp", loaded.TextOverride("000800:A.esp"));
        Assert.False(loaded.IsBlocked("000800:A.esp"));

        saved.Set("000800:A.esp", true, true);
        loaded.Apply(saved.Sections());

        Assert.Equal("000900:A.esp", loaded.TextOverride("000800:A.esp"));
        Assert.True(loaded.HidesText("000800:A.esp"));
    }

    [Fact]
    public void Loading_a_save_without_the_section_clears_blocks_set_since()
    {
        var blocks = new ActivationBlocks();
        blocks.Set("000800:A.esp", true, false);

        blocks.Apply(new Dictionary<string, byte[]>());

        Assert.False(blocks.IsBlocked("000800:A.esp"));
    }

    [Fact]
    public void An_empty_set_writes_no_section_and_a_malformed_one_throws_and_keeps_the_current_blocks()
    {
        var blocks = new ActivationBlocks();
        Assert.Empty(blocks.Sections());
        blocks.Set("000800:A.esp", true, false);

        blocks.SetTextOverride("000800:A.esp", "000900:A.esp");

        var bad = new Dictionary<string, byte[]> { [ActivationBlocks.SectionName] = "[{\"ref\":1}]"u8.ToArray() };
        Assert.Throws<FormatException>(() => blocks.Apply(bad));
        Assert.True(blocks.IsBlocked("000800:A.esp"));
        Assert.Equal("000900:A.esp", blocks.TextOverride("000800:A.esp"));
    }
}

public sealed class ActivationDispatcherTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static ActivationTarget Target(string baseType, int count = 0, string? owner = null, bool noCrime = false, string key = "000800:A.esp") =>
        new(key, "000801:A.esp", baseType, None, count, owner, noCrime);

    private static (ItemPickup Pickup, PlayerItems Store, List<string> Removed, List<ItemTaken> Taken) Pickup(string? player = null)
    {
        var store = new PlayerItems();
        var removed = new List<string>();
        var taken = new List<ItemTaken>();
        var pickup = new ItemPickup(store, ItemPickup.SameOwner(player), target => removed.Add(target.RefKey));
        pickup.Taken += taken.Add;
        return (pickup, store, removed, taken);
    }

    [Fact]
    public void A_stacked_loose_item_adds_its_whole_count_and_removes_the_reference()
    {
        var (pickup, store, removed, taken) = Pickup();
        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(pickup);

        var result = dispatcher.Dispatch(Target("Ammunition", count: 30));

        Assert.Equal(ActivationStatus.Handled, result.Status);
        Assert.Equal(30, store.CountOf("000801:A.esp"));
        Assert.Equal(new[] { "000800:A.esp" }, removed);
        Assert.Equal(new ItemTaken("000800:A.esp", "000801:A.esp", 30, false, "Ammunition"), Assert.Single(taken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_missing_or_non_positive_count_is_one_item(int count)
    {
        var (pickup, store, _, _) = Pickup();
        pickup.ActivateTarget(Target("MiscItem", count));
        Assert.Equal(1, store.CountOf("000801:A.esp"));
    }

    [Fact]
    public void Taking_twice_accumulates()
    {
        var (pickup, store, _, _) = Pickup();
        pickup.ActivateTarget(Target("Weapon", 2, key: "r1"));
        pickup.ActivateTarget(Target("Weapon", 3, key: "r2"));
        Assert.Equal(5, store.CountOf("000801:A.esp"));
    }

    [Theory]
    [InlineData("Fallout4.esm:0001", false, "Fallout4.esm:0002", true)]
    [InlineData("Fallout4.esm:0001", true, "Fallout4.esm:0002", false)]
    [InlineData("Fallout4.esm:0002", false, "Fallout4.esm:0002", false)]
    [InlineData(null, false, "Fallout4.esm:0002", false)]
    [InlineData("", false, "Fallout4.esm:0002", false)]
    public void Ownership_marks_a_pickup_stolen_unless_no_crime_or_player_owned(string? owner, bool noCrime, string player, bool stolen)
    {
        var (pickup, store, _, taken) = Pickup(player);
        pickup.ActivateTarget(Target("Armor", owner: owner, noCrime: noCrime));
        Assert.Equal(stolen, Assert.Single(taken).Stolen);
        Assert.Equal(1, store.CountOf("000801:A.esp"));
    }

    [Theory]
    [InlineData("Container")]
    [InlineData("Door")]
    [InlineData("Furniture")]
    [InlineData("Flora")]
    [InlineData("MovableStatic")]
    [InlineData("")]
    public void Pickup_leaves_non_items_to_the_other_lanes(string baseType)
    {
        var (pickup, store, removed, taken) = Pickup();
        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(pickup);

        Assert.Equal(ActivationStatus.Unhandled, dispatcher.Dispatch(Target(baseType)).Status);
        Assert.Empty(store.Entries);
        Assert.Empty(removed);
        Assert.Empty(taken);
    }

    [Fact]
    public void The_script_event_fires_before_the_default_and_the_default_still_runs_when_unblocked()
    {
        var order = new List<string>();
        var dispatcher = new ActivationDispatcher(t => { order.Add("OnActivate " + t.RefKey); return true; });
        dispatcher.Register(new DelegateActivationHandler(_ => true, t => { order.Add("default"); return new(ActivationStatus.Handled); }));

        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(Target("Container")).Status);
        Assert.Equal(new[] { "OnActivate 000800:A.esp", "default" }, order);
        Assert.Equal(1, dispatcher.ScriptEventsDelivered);
    }

    [Fact]
    public void A_blocked_reference_still_gets_the_script_event_but_no_default()
    {
        var delivered = 0;
        var defaults = 0;
        var dispatcher = new ActivationDispatcher(_ => { delivered++; return true; });
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ => { defaults++; return new(ActivationStatus.Handled); }));
        dispatcher.Block("000800:A.esp", true);

        Assert.Equal(ActivationStatus.Blocked, dispatcher.Dispatch(Target("Door")).Status);
        Assert.Equal((1, 0), (delivered, defaults));

        dispatcher.Block("000800:A.esp", false);
        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(Target("Door")).Status);
        Assert.Equal((2, 1), (delivered, defaults));
    }

    [Fact]
    public void A_hidden_activation_ignores_the_player_until_a_script_shows_it_again()
    {
        var blocks = new ActivationBlocks();
        var delivered = 0;
        var dispatcher = new ActivationDispatcher(_ => { delivered++; return true; }, blocks.IsBlocked, isHidden: blocks.HidesText);

        blocks.Set("000800:A.esp", true, true);
        Assert.Equal(ActivationStatus.Blocked, dispatcher.Dispatch(Target("Door")).Status);
        Assert.Equal(0, delivered);

        dispatcher.Dispatch(Target("Door"), fromActivateParent: true);
        Assert.Equal(1, delivered);

        blocks.Set("000800:A.esp", true, false);
        Assert.Equal(ActivationStatus.Blocked, dispatcher.Dispatch(Target("Door")).Status);
        Assert.Equal(2, delivered);
    }

    [Fact]
    public void A_blocked_loose_item_is_not_picked_up()
    {
        var (pickup, store, removed, _) = Pickup();
        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(pickup);
        dispatcher.Block("000800:A.esp", true);

        Assert.Equal(ActivationStatus.Blocked, dispatcher.Dispatch(Target("Key")).Status);
        Assert.Empty(store.Entries);
        Assert.Empty(removed);
    }

    [Fact]
    public void The_first_matching_handler_wins_and_no_match_is_unhandled()
    {
        var dispatcher = new ActivationDispatcher();
        var hits = new List<string>();
        dispatcher.Register(new DelegateActivationHandler(t => t.BaseType == "Door", _ => { hits.Add("door"); return new(ActivationStatus.Handled); }));
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ => { hits.Add("any"); return new(ActivationStatus.Handled); }));

        dispatcher.Dispatch(Target("Door"));
        dispatcher.Dispatch(Target("Furniture"));
        Assert.Equal(new[] { "door", "any" }, hits);
        Assert.Equal(ActivationStatus.Unhandled, new ActivationDispatcher().Dispatch(Target("Door")).Status);
    }

    [Fact]
    public void A_script_event_that_is_not_delivered_is_not_counted()
    {
        var dispatcher = new ActivationDispatcher(_ => false);
        dispatcher.Dispatch(Target("Door"));
        Assert.Equal(0, dispatcher.ScriptEventsDelivered);
    }

    [Fact]
    public void The_default_is_announced_before_it_runs_unless_blocked_or_passed_on_by_a_parent()
    {
        var order = new List<string>();
        var dispatcher = new ActivationDispatcher();
        dispatcher.DefaultStarting = _ => order.Add("starting");
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ => { order.Add("default"); return new(ActivationStatus.Handled); }));

        dispatcher.Dispatch(Target("Door"));
        dispatcher.DispatchDefault(Target("Door"));
        Assert.Equal(new[] { "starting", "default", "starting", "default" }, order);

        order.Clear();
        dispatcher.Dispatch(Target("Door"), fromActivateParent: true);
        Assert.Equal(new[] { "default" }, order);

        order.Clear();
        dispatcher.Block("000800:A.esp", true);
        dispatcher.Dispatch(Target("Door"));
        dispatcher.DispatchDefault(Target("Door"));
        Assert.Empty(order);
    }
}

public sealed class ActivationHandlersTests
{
    private static readonly string[] Documented =
        ["pickup", "powerArmor", "container", "door", "terminal", "furniture", "activator", "actorLoot", "pickpocket", "catchAll"];

    private static ActivationTarget Door() => new("00A1", "00B2", "Door", new HashSet<string>());

    private static ActivationHandlers Recording(List<string> asked, params string[] accepting)
    {
        IActivationHandler Named(string name) => new DelegateActivationHandler(
            _ => { asked.Add(name); return accepting.Contains(name); }, _ => { asked.Add("ran " + name); return new(ActivationStatus.Handled, name); });
        return new(Named("pickup"), Named("powerArmor"), Named("container"), Named("door"), Named("terminal"),
            Named("furniture"), Named("activator"), Named("actorLoot"), Named("pickpocket"), Named("catchAll"));
    }

    [Fact]
    public void Handlers_are_asked_in_the_documented_order()
    {
        var asked = new List<string>();
        var result = ActivationDispatcher.Build(null, null, Recording(asked)).Dispatch(Door());

        Assert.Equal(Documented, asked);
        Assert.Equal(ActivationStatus.Unhandled, result.Status);
    }

    [Fact]
    public void The_first_accepting_handler_in_order_wins_and_later_ones_are_not_asked()
    {
        var asked = new List<string>();
        var result = ActivationDispatcher.Build(null, null, Recording(asked, "door", "catchAll")).Dispatch(Door());

        Assert.Equal(new[] { "pickup", "powerArmor", "container", "door", "ran door" }, asked);
        Assert.Equal("door", result.Detail);
    }

    [Fact]
    public void The_script_event_is_consulted_before_any_handler()
    {
        var asked = new List<string>();
        var dispatcher = ActivationDispatcher.Build(_ => { asked.Add("script"); return true; }, null, Recording(asked, "pickup"));

        dispatcher.Dispatch(Door());

        Assert.Equal(new[] { "script", "pickup", "ran pickup" }, asked);
        Assert.Equal(1, dispatcher.ScriptEventsDelivered);
    }

    [Fact]
    public void A_blocked_reference_skips_every_handler_but_still_gets_the_script_event()
    {
        var asked = new List<string>();
        var dispatcher = ActivationDispatcher.Build(_ => { asked.Add("script"); return true; }, key => key == "00A1", Recording(asked, "catchAll"));

        var result = dispatcher.Dispatch(Door());

        Assert.Equal(ActivationStatus.Blocked, result.Status);
        Assert.Equal(new[] { "script" }, asked);
    }
}

public sealed class DoorVisualTests
{
    [Theory]
    [InlineData(false, true, true, false, true)]
    [InlineData(false, true, false, true, false)]
    [InlineData(false, false, false, true, true)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, false, false, true, false)]
    public void An_in_place_door_hides_when_opened_and_returns_only_when_this_hid_it(bool loadDoor, bool open, bool visible, bool hiddenByDoor, bool toggles) =>
        Assert.Equal(toggles, DoorVisual.ShouldToggle(loadDoor, open, visible, hiddenByDoor));
}

public sealed class ScriptDefaultActivationTests
{
    [Theory]
    [InlineData("doors")]
    [InlineData("teleport_doors")]
    [InlineData("containers")]
    [InlineData("furniture")]
    [InlineData("actors")]
    [InlineData("activators")]
    public void DefaultDispatchSelectsTheMatchingHandler(string group)
    {
        var calls = new List<string>();
        var dispatcher = new OpenCommonwealth.Services.Interaction.ActivationDispatcher();
        foreach (var candidate in new[] { "doors", "teleport_doors", "containers", "furniture", "actors", "activators" })
            dispatcher.Register(new OpenCommonwealth.Services.Interaction.DelegateActivationHandler(
                target => target.Groups.Contains(candidate),
                _ => { calls.Add(candidate); return new(OpenCommonwealth.Services.Interaction.ActivationStatus.Handled); }));
        var target = new OpenCommonwealth.Services.Interaction.ActivationTarget("ref", "base", "type", new HashSet<string> { group });
        Assert.True(OpenCommonwealth.Services.Interaction.ActivationDispatcher.SupportsScriptDefault(target));
        Assert.Equal(OpenCommonwealth.Services.Interaction.ActivationStatus.Handled, dispatcher.DispatchDefault(target).Status);
        Assert.Equal(new[] { group }, calls);
    }

    [Fact]
    public void DefaultDispatchHonorsBlocksAndBypassWithoutSendingEvents()
    {
        var blocks = new OpenCommonwealth.Services.Interaction.ActivationBlocks();
        var events = 0;
        var calls = 0;
        var dispatcher = new OpenCommonwealth.Services.Interaction.ActivationDispatcher(_ => { events++; return true; }, blocks.IsBlocked);
        dispatcher.Register(new OpenCommonwealth.Services.Interaction.DelegateActivationHandler(_ => true, _ =>
        {
            calls++;
            return new(OpenCommonwealth.Services.Interaction.ActivationStatus.Handled);
        }));
        var target = new OpenCommonwealth.Services.Interaction.ActivationTarget("000001:Base.esm", "base", "DOOR", new HashSet<string>());
        blocks.Set(target.RefKey, true, false);
        Assert.Equal(OpenCommonwealth.Services.Interaction.ActivationStatus.Blocked, dispatcher.DispatchDefault(target).Status);
        Assert.Equal(0, calls);
        Assert.Equal(OpenCommonwealth.Services.Interaction.ActivationStatus.Handled, dispatcher.DispatchDefault(target, true).Status);
        Assert.Equal(1, calls);
        Assert.Equal(0, events);
    }
}

public sealed class ActivationBlocksTests
{
    private static ActivationTarget Door() => new("00A1", "00B2", "Door", new HashSet<string>());

    [Fact]
    public void ScriptBlockSkipsDefaultHandlerButStillDeliversTheEvent()
    {
        var blocks = new ActivationBlocks();
        var ran = false;
        var dispatcher = new ActivationDispatcher(_ => true, blocks.IsBlocked);
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ => { ran = true; return new(ActivationStatus.Handled); }));

        blocks.Set("00A1", true, false);
        var blocked = dispatcher.Dispatch(Door());
        blocks.Set("00A1", false, false);
        var open = dispatcher.Dispatch(Door());

        Assert.Equal(ActivationStatus.Blocked, blocked.Status);
        Assert.Equal(ActivationStatus.Handled, open.Status);
        Assert.Equal(2, dispatcher.ScriptEventsDelivered);
        Assert.True(ran);
    }

    [Fact]
    public void HideTextOnlyAppliesWhileBlocked()
    {
        var blocks = new ActivationBlocks();
        blocks.Set("00A1", true, true);
        Assert.True(blocks.HidesText("00A1"));
        Assert.False(blocks.HidesText("00A2"));
        blocks.Set("00A1", false, true);
        Assert.False(blocks.IsBlocked("00A1"));
        Assert.False(blocks.HidesText("00A1"));
    }

    [Fact]
    public void FormKeysMatchAcrossHexPaddingAndPluginCasing()
    {
        var blocks = new ActivationBlocks();
        blocks.Set("0478D5:Fallout4.esm", true, true);
        Assert.True(blocks.IsBlocked("000478D5:fallout4.esm"));
        Assert.True(blocks.HidesText("000478D5:FALLOUT4.ESM"));

        blocks.Set("000478D5:Fallout4.esm", false, false);
        Assert.False(blocks.IsBlocked("0478D5:Fallout4.esm"));
        Assert.False(blocks.HidesText("0478D5:Fallout4.esm"));
    }
}

public sealed class ActivatorActivationTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static ActivationTarget Target(string baseType, string key = "000800:A.esp") => new(key, "000801:A.esp", baseType, None);

    private static ActivatorOpener Opener(string name, bool opens, List<string> calls) => new(name, _ => { calls.Add(name); return opens; });

    [Theory]
    [InlineData("Activator", true)]
    [InlineData("TalkingActivator", false)]
    [InlineData("Container", false)]
    [InlineData("Furniture", false)]
    [InlineData("", false)]
    public void Only_plain_activators_are_handled(string baseType, bool handled) =>
        Assert.Equal(handled, new ActivatorActivation([]).HandlesTarget(Target(baseType)));

    [Fact]
    public void The_first_opener_that_opens_wins_and_later_ones_do_not_run()
    {
        var calls = new List<string>();
        var handler = new ActivatorActivation([Opener("a", false, calls), Opener("b", true, calls), Opener("c", true, calls)]);

        var result = handler.ActivateTarget(Target("Activator"));

        Assert.Equal(new ActivationResult(ActivationStatus.Handled, "b"), result);
        Assert.Equal(new[] { "a", "b" }, calls);
    }

    [Fact]
    public void An_activator_no_opener_takes_is_handled_so_it_never_falls_through_to_dialogue()
    {
        var calls = new List<string>();
        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(new ActivatorActivation([Opener("bench", false, calls)]));
        var fallbackRan = false;
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ => { fallbackRan = true; return new(ActivationStatus.Handled); }));

        var result = dispatcher.Dispatch(Target("Activator"));

        Assert.Equal(new ActivationResult(ActivationStatus.Handled, "no default action"), result);
        Assert.Equal(new[] { "bench" }, calls);
        Assert.False(fallbackRan);
    }

    [Fact]
    public void A_talking_activator_skips_the_activator_handler_and_reaches_the_next_handler()
    {
        var calls = new List<string>();
        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(new ActivatorActivation([Opener("bench", true, calls)]));
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ => new(ActivationStatus.Handled, "dialogue")));

        Assert.Equal("dialogue", dispatcher.Dispatch(Target("TalkingActivator")).Detail);
        Assert.Empty(calls);
    }

    [Fact]
    public void A_script_block_stops_the_openers_but_the_script_event_is_still_delivered()
    {
        var calls = new List<string>();
        var dispatcher = new ActivationDispatcher(_ => true, key => key == "000800:A.esp");
        dispatcher.Register(new ActivatorActivation([Opener("bench", true, calls)]));

        var blocked = dispatcher.Dispatch(Target("Activator"));
        var open = dispatcher.Dispatch(Target("Activator", "000802:A.esp"));

        Assert.Equal(ActivationStatus.Blocked, blocked.Status);
        Assert.Equal("bench", open.Detail);
        Assert.Equal(new[] { "bench" }, calls);
        Assert.Equal(2, dispatcher.ScriptEventsDelivered);
    }
}

public sealed class ActorStateAccessTests
{
    private static ActorState Spawn(ActorProtection protection = ActorProtection.None)
    {
        var state = new ActorState(10, null) { Protection = protection };
        state.SetHealth(20f);
        return state;
    }

    private static ActorStateAccess Access(Dictionary<string, ActorState> actors) =>
        new(key => actors.GetValueOrDefault(key), () => actors.Values.ToList());

    [Fact]
    public void TheWritesLandOnTheActorsState()
    {
        var actor = Spawn();
        var access = Access(new() { ["000A00"] = actor });

        Assert.True(access.TrySet("000A00", ActorStateFlag.CanSpeakWhenDown, true));
        Assert.True(access.TrySet("000A00", ActorStateFlag.NoBleedoutRecovery, true));

        Assert.True(actor.CanSpeakWhenDown);
        Assert.True(actor.NoBleedoutRecovery);
        access.TrySet("000A00", ActorStateFlag.NoBleedoutRecovery, false);
        Assert.False(actor.NoBleedoutRecovery);
        Assert.True(access.TryGet("000A00", ActorStateQuery.NoBleedoutRecovery, out var read));
        Assert.False(read);
    }

    [Fact]
    public void IgnoreFriendlyHitsLandsOnItsOwnFlagOnly()
    {
        var actor = Spawn();
        var access = Access(new() { ["000A00"] = actor });

        Assert.True(access.TrySet("000A00", ActorStateFlag.IgnoreFriendlyHits, true));

        Assert.True(access.TrySet("000A00", ActorStateFlag.NotShowOnStealthMeter, true));

        Assert.True(actor.IgnoreFriendlyHits);
        Assert.True(actor.NotShowOnStealthMeter);
        Assert.False(actor.NoBleedoutRecovery);
    }

    [Fact]
    public void IsBleedingOutIsTrueOnlyWhileEssentialDownAndFalseOnceTheActorRecoversOrDies()
    {
        var actor = Spawn(ActorProtection.Essential);
        var access = Access(new() { ["000A00"] = actor });

        access.TryGet("000A00", ActorStateQuery.BleedingOut, out var before);
        actor.Damage(1000f, "p");
        access.TryGet("000A00", ActorStateQuery.BleedingOut, out var down);
        actor.Kill("p");
        access.TryGet("000A00", ActorStateQuery.BleedingOut, out var dead);

        Assert.False(before);
        Assert.True(down);
        Assert.False(dead);
    }

    [Fact]
    public void NoBleedoutRecoveryWrittenByTheNativeStopsTheRecoveryTick()
    {
        var actor = Spawn(ActorProtection.Essential);
        var access = Access(new() { ["000A00"] = actor });
        actor.Damage(1000f, "p");

        access.TrySet("000A00", ActorStateFlag.NoBleedoutRecovery, true);
        actor.Tick(1000f, 10f, 0.5f);

        Assert.True(actor.IsEssentialDown);
    }

    [Fact]
    public void IsBeingRiddenFollowsTheRider()
    {
        var mount = Spawn();
        var access = Access(new() { ["000B00"] = mount });

        access.TryGet("000B00", ActorStateQuery.BeingRidden, out var free);
        mount.Rider = "000A00";
        access.TryGet("000B00", ActorStateQuery.BeingRidden, out var ridden);

        Assert.False(free);
        Assert.True(ridden);
    }

    [Fact]
    public void IsOnMountIsTrueForTheRiderOfAMountAndFalseForAnyoneElse()
    {
        var mount = Spawn();
        mount.IsMount = true;
        mount.Rider = "000A00";
        var bystander = Spawn();
        var access = Access(new() { ["000B00"] = mount, ["000C00"] = bystander });

        access.TryGet("000A00", ActorStateQuery.OnMount, out var rider);
        access.TryGet("000C00", ActorStateQuery.OnMount, out var other);
        mount.Rider = null;
        access.TryGet("000A00", ActorStateQuery.OnMount, out var dismounted);

        Assert.True(rider);
        Assert.False(other);
        Assert.False(dismounted);
    }

    [Fact]
    public void AnActorWithNoStateIsNotWrittenAndNotRead()
    {
        var access = Access(new());

        Assert.False(access.TrySet("000A00", ActorStateFlag.CanSpeakWhenDown, true));
        Assert.False(access.TryGet("000A00", ActorStateQuery.BleedingOut, out var value));
        Assert.False(value);
    }
}

public sealed class ActorStateTests
{
    private static ActorState Spawn(ActorProtection protection, float? health = 25f)
    {
        var state = new ActorState(12, null) { Protection = protection };
        if (health is { } max) state.SetHealth(max);
        return state;
    }

    [Fact]
    public void AnEssentialActorHoldsAtOneHealthUnderLethalDamageAndAnOrdinaryActorDies()
    {
        var ordinary = Spawn(ActorProtection.None);
        var essential = Spawn(ActorProtection.Essential);
        int deaths = 0;
        ordinary.Died += _ => deaths++;
        essential.Died += _ => deaths++;

        Assert.True(ordinary.Damage(1000f, "p"));
        Assert.True(ordinary.IsDead);
        Assert.True(essential.Damage(1000f, "p"));
        Assert.True(essential.Damage(1000f, "p"));

        Assert.False(essential.IsDead);
        Assert.Equal(1f, essential.Health);
        Assert.Equal(1, deaths);
    }

    [Fact]
    public void AnInvulnerableActorTakesNoDamageAndKeepsItsHealth()
    {
        var state = Spawn(ActorProtection.Invulnerable);

        Assert.False(state.Damage(5f, "p"));

        Assert.Equal(25f, state.Health);
        Assert.False(state.IsDead);
    }

    [Fact]
    public void AnActorWithoutProvenHealthIgnoresDamageAndNeverDiesFromIt()
    {
        var state = Spawn(ActorProtection.None, health: null);

        Assert.False(state.Damage(1000f, "p"));

        Assert.Null(state.Health);
        Assert.False(state.IsDead);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-5f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void HealthThatIsNotAPositiveFiniteNumberIsRefusedInsteadOfStored(float max)
    {
        var state = new ActorState(1, null);

        Assert.Throws<ArgumentOutOfRangeException>(() => state.SetHealth(max));

        Assert.Null(state.Health);
    }

    [Fact]
    public void RestoringADeadActorFromASaveDoesNotRaiseDiedAgain()
    {
        var state = Spawn(ActorProtection.None);
        int deaths = 0;
        state.Died += _ => deaths++;

        state.RestoreDead();

        Assert.True(state.IsDead);
        Assert.Equal(0f, state.Health);
        Assert.Equal(0, deaths);
    }

    [Fact]
    public void RestoringAnAliveActorClearsDeathAndAllowsAnotherDeath()
    {
        var state = Spawn(ActorProtection.None);
        int deaths = 0;
        state.Died += _ => deaths++;
        state.SetKnock(ActorKnock.Down, 10f);
        state.Stagger(10f);
        state.Kill("attacker");

        state.RestoreAlive();

        Assert.False(state.IsDead);
        Assert.Equal(25f, state.Health);
        Assert.Null(state.Killer);
        Assert.Equal(ActorKnock.Normal, state.Knock);
        Assert.False(state.Staggered);
        Assert.Equal(1, deaths);
        Assert.True(state.Kill(null));
        Assert.Equal(2, deaths);
        Assert.Equal(2, state.Deaths);
    }

    [Fact]
    public void RestoringHealthPutsASavedWoundBackWithoutRaisingDied()
    {
        var state = Spawn(ActorProtection.None);
        int deaths = 0;
        state.Died += _ => deaths++;

        Assert.True(state.RestoreHealth(10f, ActorLife.Alive));

        Assert.Equal(10f, state.Health);
        Assert.Equal(25f, state.MaxHealth);
        Assert.Equal(ActorLife.Alive, state.Life);
        Assert.Equal(0, deaths);
    }

    [Fact]
    public void RestoringHealthAboveANewMaximumClampsToTheMaximum()
    {
        var state = Spawn(ActorProtection.None, 25f);

        Assert.True(state.RestoreHealth(40f, ActorLife.Alive));

        Assert.Equal(25f, state.Health);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-3f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void RestoringHealthThatIsNotAPositiveFiniteNumberChangesNothing(float health)
    {
        var state = Spawn(ActorProtection.None);
        state.Damage(5f, null);

        Assert.False(state.RestoreHealth(health, ActorLife.Alive));

        Assert.Equal(20f, state.Health);
    }

    [Fact]
    public void RestoringHealthDoesNothingForAnActorWithoutAProvenMaximum()
    {
        var state = Spawn(ActorProtection.None, null);

        Assert.False(state.RestoreHealth(10f, ActorLife.Alive));

        Assert.Null(state.Health);
        Assert.Null(state.MaxHealth);
    }

    [Fact]
    public void RestoringHealthOnAnActorThatIsAlreadyDeadDoesNotReviveIt()
    {
        var state = Spawn(ActorProtection.None);
        state.Kill(null);

        Assert.False(state.RestoreHealth(10f, ActorLife.Alive));

        Assert.True(state.IsDead);
        Assert.Equal(0f, state.Health);
    }

    [Fact]
    public void RestoringHealthRefusesTheDeadLifeBecauseRestoreDeadOwnsIt()
    {
        var state = Spawn(ActorProtection.None);

        Assert.False(state.RestoreHealth(10f, ActorLife.Dead));

        Assert.False(state.IsDead);
        Assert.Equal(25f, state.Health);
    }

    [Fact]
    public void ADownedEssentialActorComesBackDownAndStillRecovers()
    {
        var state = Spawn(ActorProtection.Essential);

        Assert.True(state.RestoreHealth(1f, ActorLife.EssentialDown));

        Assert.True(state.IsEssentialDown);
        Assert.Equal(1f, state.Health);
        state.Tick(5f, 20f, 0.5f);
        Assert.True(state.IsEssentialDown);
        state.Tick(20f, 20f, 0.5f);
        Assert.False(state.IsEssentialDown);
        Assert.Equal(12.5f, state.Health);
    }

    [Theory]
    [InlineData(0u, ActorProtection.None)]
    [InlineData(1u << 1, ActorProtection.Essential)]
    [InlineData(1u << 11, ActorProtection.Protected)]
    [InlineData(1u << 11 | 1u << 1, ActorProtection.Essential)]
    [InlineData(1u << 31 | 1u << 1, ActorProtection.Invulnerable)]
    public void ConfigurationFlagsMapToTheProtectionThatDamageHonours(uint flags, ActorProtection expected)
    {
        Assert.Equal(expected, ActorSpawnRules.ProtectionOf(flags));
    }

    [Fact]
    public void ASpawnedActorWithProvenHealthStartsFullAndDiesAfterThatMuchDamage()
    {
        var state = ActorSpawnRules.StateFor(12, null, 25f, ActorProtection.None);

        Assert.Equal(12, state.StateLevel);
        Assert.Equal(25f, state.Health);
        Assert.Equal(25f, state.MaxHealth);
        int deaths = 0;
        state.Died += _ => deaths++;
        Assert.True(state.Damage(10f, "a"));
        Assert.False(state.IsDead);
        Assert.True(state.Damage(15f, "b"));
        Assert.True(state.IsDead);
        Assert.Equal("b", state.Killer);
        Assert.Equal(1, deaths);
    }

    [Fact]
    public void ASpawnedEssentialActorKeepsItsProtectionThroughTheSpawnState()
    {
        var state = ActorSpawnRules.StateFor(12, null, 25f, ActorProtection.Essential);

        Assert.Equal(ActorProtection.Essential, state.Protection);
        Assert.True(state.Damage(1000f, "p"));
        Assert.False(state.IsDead);
        Assert.Equal(1f, state.Health);
    }

    [Fact]
    public void AStateWithAnUnprovenLevelHasNoHealthEvenWhenHealthIsGiven()
    {
        var state = ActorSpawnRules.StateFor(1, "template", 25f, ActorProtection.None);

        Assert.Equal("template", state.LevelUnresolved);
        Assert.Null(state.Health);
        Assert.Null(state.MaxHealth);
        Assert.False(state.Damage(1000f, "a"));
    }

    [Fact]
    public void AStateWithoutProvenHealthOrReadableFlagsHasNoHealthAndIgnoresDamage()
    {
        var noHealth = ActorSpawnRules.StateFor(12, null, null, ActorProtection.None);
        var noFlags = ActorSpawnRules.StateFor(12, null, 25f, null);

        Assert.Null(noHealth.Health);
        Assert.False(noHealth.Damage(1000f, "a"));
        Assert.Null(noFlags.Health);
        Assert.False(noFlags.Damage(1000f, "a"));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-5f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void AStateWithAHealthThatIsNotAPositiveFiniteNumberHasNoHealth(float health)
    {
        var state = ActorSpawnRules.StateFor(12, null, health, ActorProtection.None);

        Assert.Null(state.Health);
        Assert.False(state.Damage(1000f, "a"));
    }

    [Fact]
    public void TheHitThatReachesTheFloorPutsAnEssentialActorDownAndRecoveryGetsItUpAtAFractionOfMaxHealth()
    {
        var state = Spawn(ActorProtection.Essential, health: 40f);

        state.Damage(10f, "p");
        Assert.False(state.IsEssentialDown);
        state.Damage(1000f, "p");
        Assert.True(state.IsEssentialDown);
        Assert.False(state.IsDead);

        state.Tick(5f, 20f, 0.5f);
        Assert.True(state.IsEssentialDown);
        state.Tick(15f, 20f, 0.5f);
        Assert.False(state.IsEssentialDown);
        Assert.Equal(ActorLife.Alive, state.Life);
        Assert.Equal(20f, state.Health);
    }

    [Fact]
    public void AProtectedActorEntersBleedoutOnNonPlayerDamageAndDiesToPlayer()
    {
        var state = Spawn(ActorProtection.Protected);

        Assert.True(state.Damage(1000f, "p", fromPlayer: false));

        Assert.Equal(1f, state.Health);
        Assert.True(state.IsEssentialDown);
        Assert.False(state.IsDead);

        Assert.True(state.Damage(10f, "00000014:Fallout4.esm", fromPlayer: true));
        Assert.True(state.IsDead);
    }

    [Fact]
    public void NoBleedoutRecoveryKeepsADownedActorDownAndAKillStillKillsIt()
    {
        var state = Spawn(ActorProtection.Essential);
        state.Damage(1000f, "p");
        state.NoBleedoutRecovery = true;

        state.Tick(1000f, 20f, 0.5f);
        Assert.True(state.IsEssentialDown);
        Assert.True(state.Kill("k"));
        Assert.True(state.IsDead);
        Assert.False(state.IsEssentialDown);
    }

    [Fact]
    public void RecoveryNeverLowersHealthAndIgnoresNonPositiveOrNonFiniteTicks()
    {
        var state = Spawn(ActorProtection.Essential);
        state.Damage(1000f, "p");

        state.Tick(0f, 0f, 0f);
        state.Tick(float.NaN, 0f, 0f);
        Assert.True(state.IsEssentialDown);
        state.Tick(1f, 0f, 0f);
        Assert.False(state.IsEssentialDown);
        Assert.Equal(1f, state.Health);
    }

    [Fact]
    public void ADownedActorTakingMoreDamageStaysAtTheFloorAndDoesNotRestartTheTimer()
    {
        var state = Spawn(ActorProtection.Essential);
        state.Damage(1000f, "p");
        state.Tick(15f, 20f, 0.5f);

        Assert.True(state.Damage(5f, "p"));
        state.Tick(5f, 20f, 0.5f);

        Assert.False(state.IsEssentialDown);
        Assert.Equal(12.5f, state.Health);
    }

    [Fact]
    public void AKnockValueIsTimedAndExpiresToNormalOnTheOneStaggerClock()
    {
        var state = Spawn(ActorProtection.None);

        Assert.Equal(ActorKnock.Normal, state.Knock);
        Assert.True(state.SetKnock(ActorKnock.Down, 3f));
        Assert.False(state.Stagger(1f));
        Assert.Equal(ActorKnock.Down, state.Knock);
        Assert.Equal(7, (int)state.Knock);
        Assert.False(state.Staggered);
        Assert.True(state.Timed);
        Assert.False(state.CanAct);

        state.Tick(2f, 20f, 0.5f);
        Assert.Equal(ActorKnock.GetUp, state.Knock);
        Assert.False(state.CanAct);
        state.Tick(1f, 20f, 0.5f);
        Assert.Equal(ActorKnock.Normal, state.Knock);
        Assert.True(state.CanAct);
        Assert.False(state.Timed);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    public void AKnockOrStaggerWithoutAPositiveFiniteDurationIsRefused(float seconds)
    {
        var state = Spawn(ActorProtection.None);

        Assert.False(state.SetKnock(ActorKnock.Out, seconds));
        Assert.False(state.Stagger(seconds));
        Assert.Equal(ActorKnock.Normal, state.Knock);
    }

    [Fact]
    public void ADeadActorCannotBeKnockedOrStaggered()
    {
        var state = Spawn(ActorProtection.None);
        state.Kill("k");

        Assert.False(state.SetKnock(ActorKnock.Out, 3f));
        Assert.False(state.Stagger(3f));
    }

    [Fact]
    public void MagnitudeIsRecordDecidedAndDeadOrEssentialDownVictimsNeverReact()
    {
        var state = Spawn(ActorProtection.None);
        Assert.Equal(HitReaction.Staggered, state.ApplyMagnitude(2));
        Assert.False(state.CanAct);
        Assert.Equal(HitReaction.None, state.ApplyMagnitude(0));
        state.Tick(1f, 20f, 0.5f);
        Assert.True(state.CanAct);
        Assert.Equal(HitReaction.KnockedDown, state.ApplyMagnitude(9));
        Assert.True(state.KnockedDown);
        state.Kill("k");
        Assert.Equal(HitReaction.None, state.ApplyMagnitude(4));

        var down = Spawn(ActorProtection.Essential);
        down.Damage(1000f, "p");
        Assert.True(down.IsEssentialDown);
        Assert.Equal(HitReaction.None, down.ApplyMagnitude(4));
        Assert.False(down.KnockedDown);
    }

    [Theory]
    [InlineData(ActorProtection.Invulnerable)]
    [InlineData(ActorProtection.Essential)]
    [InlineData(ActorProtection.Protected)]
    public void ApplyMagnitudeRefusesInvulnerableVictimsAndFiresHitReactedOncePerReaction(ActorProtection protection)
    {
        var state = Spawn(protection);
        var reactions = new List<HitReaction>();
        state.HitReacted += (_, reaction) => reactions.Add(reaction);

        var expected = protection == ActorProtection.Invulnerable ? HitReaction.None : HitReaction.KnockedDown;
        Assert.Equal(expected, state.ApplyMagnitude(3));
        Assert.Equal(expected == HitReaction.None ? Array.Empty<HitReaction>() : new[] { HitReaction.KnockedDown }, reactions);
        Assert.Equal(expected != HitReaction.None, state.KnockedDown);
    }

    [Fact]
    public void ALethalHitRaisesNoReactionAndHitReactedFiresExactlyOnceForTheHitThatReacts()
    {
        var state = Spawn(ActorProtection.None);
        var reactions = new List<HitReaction>();
        state.HitReacted += (_, reaction) => reactions.Add(reaction);

        Assert.True(state.Damage(1000f, "p"));
        Assert.True(state.IsDead);
        Assert.Empty(reactions);
        Assert.Equal(HitReaction.None, state.ApplyMagnitude(4));
        Assert.Empty(reactions);

        var alive = Spawn(ActorProtection.None);
        var aliveReactions = new List<HitReaction>();
        alive.HitReacted += (_, reaction) => aliveReactions.Add(reaction);
        Assert.Equal(HitReaction.Staggered, alive.ApplyMagnitude(1));
        Assert.Equal(HitReaction.None, alive.ApplyMagnitude(0));
        Assert.Equal(new[] { HitReaction.Staggered }, aliveReactions);
    }

    [Theory]
    [InlineData(ActorKnock.Out)]
    [InlineData(ActorKnock.Explode)]
    [InlineData(ActorKnock.WaitForTaskQueue)]
    public void EveryNonNormalNonGetUpKnockSpellingCollapsesOntoTheOneClock(ActorKnock knock)
    {
        var state = Spawn(ActorProtection.None);
        Assert.True(state.SetKnock(knock, 3f));
        Assert.Equal(ActorKnock.Down, state.Knock);
        Assert.True(state.KnockedDown);
        state.Tick(3f, 20f, 0.5f);
        Assert.Equal(ActorKnock.Normal, state.Knock);
        Assert.True(state.CanAct);
    }
}

public class AlchEffectsTests
{
    static readonly FormKey Heal = new("Fallout4.esm", 0x100), Rad = new("Fallout4.esm", 0x200);

    static MagicEffectRow Entry(FormKey? effect, float magnitude = 1, uint duration = 0, bool conditional = false) =>
        new(effect is { } key ? RecordKey.Format(key) : "", magnitude, duration, conditional);

    [Fact]
    public void EffectsComeInRecordOrderWithMagnitudeDurationAndConditionalFlag()
    {
        var effects = RecordAlchEffects.Map(new[] { Entry(Heal, 50), Entry(Rad, 2.5f, 60, true) })!;
        Assert.Equal(new[] { new ConsumableEffect(RecordKey.Format(Heal), 50, 0), new ConsumableEffect(RecordKey.Format(Rad), 2.5, 60, true) }, effects);
    }

    [Fact]
    public void ARecordWithNoEffectsIsAReadableEmptyList() => Assert.Empty(RecordAlchEffects.Map(Array.Empty<MagicEffectRow>())!);

    [Theory]
    [InlineData("nullEffect")]
    [InlineData("nanMagnitude")]
    [InlineData("infiniteMagnitude")]
    public void AnEffectTheMappingCannotReadMakesTheWholeListUnreadable(string shape)
    {
        var bad = shape switch
        {
            "nullEffect" => Entry(null),
            "nanMagnitude" => Entry(Rad, float.NaN),
            _ => Entry(Rad, float.PositiveInfinity),
        };
        Assert.Null(RecordAlchEffects.Map(new[] { Entry(Heal), bad }));
    }

    [Fact]
    public void ADurationAboveIntMaxIsClamped() =>
        Assert.Equal(int.MaxValue, RecordAlchEffects.Map(new[] { Entry(Heal, 1, uint.MaxValue) })![0].Duration);

    [Fact]
    public void ItemStatsNameEachEffectAndShowDurationOnlyWhenPositive()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:fallout4.esm", "MGEF", "HealEffect", "Restore Health");
        reader.Add("000200:fallout4.esm", "MGEF", "RadEffect");
        var stats = PlayerInventoryItems.EffectStats(new[]
        {
            new ConsumableEffect("000100:fallout4.esm", 50, 0),
            new ConsumableEffect("000200:fallout4.esm", 10, 30, true),
            new ConsumableEffect("000300:fallout4.esm", 1, 0),
        }, reader)!;
        Assert.Equal(new[] { new ItemStat("Restore Health", 50), new ItemStat("RadEffect (conditional)", 10),
                          new ItemStat("RadEffect (conditional) duration", 30), new ItemStat("000300:fallout4.esm", 1) }, stats);
        Assert.Null(PlayerInventoryItems.EffectStats(null, reader));
        Assert.Null(PlayerInventoryItems.EffectStats(Array.Empty<ConsumableEffect>(), reader));
    }

    [Fact]
    public void OnlyAlchItemsGetEffectStatsAndNothingBecomesUsable()
    {
        const string Stimpak = "000001:fallout4.esm", Junk = "000002:fallout4.esm";
        var reader = new FakeRecordReader();
        reader.Add(Stimpak, "ALCH", name: "Stimpak");
        reader.Add(Junk, "MISC", name: "Junk");
        reader.Add("000100:fallout4.esm", "MGEF", name: "Restore Health");
        var items = new PlayerItems();
        items.Add(Stimpak, 1);
        items.Add(Junk, 1);
        var built = PlayerInventoryItems.Build(items.Stacks, new RecordItems(reader), new PlayerEquipment(), reader,
                                               effects: _ => new[] { new ConsumableEffect("000100:fallout4.esm", 50, 0) });
        Assert.Equal(new[] { new ItemStat("Restore Health", 50) }, built.Single(i => i.Id == Stimpak).StatList);
        Assert.Empty(built.Single(i => i.Id == Junk).StatList);
        Assert.False(built.Single(i => i.Id == Stimpak).Usable);
    }
}

public class BarterArtTests
{
    private const string M = "FilterHolder_mc/Menu_mc/";

    private static SwfBindings Build(BarterController ctrl, BarterControllerTests.FakeRules rules) => BarterArt.Build(ctrl, rules);

    private static SwfNode? Find(SwfNode node, string path) =>
        node.Path == path ? node : node.Children.Select(c => Find(c, path)).FirstOrDefault(n => n is not null);

    private static IEnumerable<SwfNode> Leaves(SwfNode node) =>
        node.Children.Count == 0 ? [node] : node.Children.SelectMany(Leaves);

    [Fact]
    public void An_untouched_menu_binds_the_exact_caps_header_and_transfer_texts()
    {
        var rules = new BarterControllerTests.FakeRules();
        var b = Build(new BarterController(rules), rules);

        Assert.Equal(
            new[]
            {
                (M + "ContainerInventory_mc/ContainerListHeader/textField", "VENDOR VIC"),
                (M + "ContainerInventory_mc/VendorCaps_tf", "100"),
                (M + "PlayerInventory_mc/PlayerCaps_tf", "100"),
                (M + "PlayerInventory_mc/PlayerListHeader/textField", "Your stuff"),
                (M + "PlayerInventory_mc/PlayerWeight_tf", "0"),
            },
            b.Text.OrderBy(pair => pair.Key, System.StringComparer.Ordinal).Select(pair => (pair.Key, pair.Value)).ToArray());
    }

    [Fact]
    public void A_transfer_of_int_min_value_caps_shows_its_magnitude_instead_of_throwing()
    {
        var rules = new BarterControllerTests.FakeRules { NetOverride = int.MinValue };
        var ctrl = new BarterController(rules);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("2147483648", Build(ctrl, rules).Text[M + "CapsTransferInfo_mc/TransferCaps_tf"]);
    }

    [Fact]
    public void The_lists_show_counts_only_above_one_and_mark_the_selected_row()
    {
        var rules = new BarterControllerTests.FakeRules();
        var b = Build(new BarterController(rules), rules);

        Assert.Equal(
            new[] { new SwfListRow("Pipe (2)", true), new SwfListRow("Letter", false) },
            b.Lists[M + "PlayerInventory_mc/PlayerListHeader"]);
        Assert.Equal(new[] { new SwfListRow("Rifle", false) }, b.Lists[M + "ContainerInventory_mc/ContainerListHeader"]);
    }

    [Fact]
    public void Switching_to_the_vendor_moves_the_selection_and_staged_stacks_keep_their_full_count()
    {
        var rules = new BarterControllerTests.FakeRules();
        var ctrl = new BarterController(rules);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Right);

        var b = Build(ctrl, rules);

        Assert.Equal(
            new[] { new SwfListRow("Pipe (2)", false), new SwfListRow("Letter", false) },
            b.Lists[M + "PlayerInventory_mc/PlayerListHeader"]);
        Assert.Equal(new[] { new SwfListRow("Rifle", true) }, b.Lists[M + "ContainerInventory_mc/ContainerListHeader"]);
        Assert.Equal("10", b.Text[M + "CapsTransferInfo_mc/TransferCaps_tf"]);
    }

    [Fact]
    public void The_transfer_caps_text_is_the_absolute_value_of_the_quote()
    {
        var rules = new BarterControllerTests.FakeRules();
        var ctrl = new BarterController(rules);
        ctrl.Handle(MenuInputAction.Right);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(-30, ctrl.Quote!.PlayerNet);
        Assert.Equal("30", Build(ctrl, rules).Text[M + "CapsTransferInfo_mc/TransferCaps_tf"]);
    }

    [Fact]
    public void The_hidden_set_for_short_lists_is_exactly_the_template_furniture_and_both_scroll_chevrons()
    {
        var rules = new BarterControllerTests.FakeRules();
        var b = Build(new BarterController(rules), rules);

        Assert.Equal(
            new[]
            {
                "CapsTransferInfo_mc/Background_mc",
                "CapsTransferInfo_mc/CapsArrowLeft_mc",
                "CapsTransferInfo_mc/CapsArrowRight_mc",
                "CapsTransferInfo_mc/TotalCost_tf",
                "CapsTransferInfo_mc/TransferCapsIcon_mc",
                "CapsTransferInfo_mc/TransferCaps_tf",
                "ContainerInventory_mc/ContainerListHeader/LeftArrow",
                "ContainerInventory_mc/ContainerListHeader/RightArrow",
                "ContainerInventory_mc/ContainerSwitchButton_tf",
                "ContainerInventory_mc/LeftHitBox_tf",
                "ContainerInventory_mc/RightHitBox_tf",
                "ContainerList_mc/ScrollDown",
                "ContainerList_mc/ScrollUp",
                "ContainerList_mc/border",
                "PlayerInventory_mc/LeftHitBox_tf",
                "PlayerInventory_mc/PlayerList_mc/ScrollDown",
                "PlayerInventory_mc/PlayerList_mc/ScrollUp",
                "PlayerInventory_mc/PlayerList_mc/border",
                "PlayerInventory_mc/PlayerSwitchButton_tf",
                "PlayerInventory_mc/RightHitBox_tf",
                "QuantityMenu_mc",
            },
            b.Hide.Select(path => path[M.Length..]).OrderBy(path => path, System.StringComparer.Ordinal).ToArray());
        Assert.Equal(
            new[] { M + "ContainerInventory_mc/ContainerListHeader", M + "PlayerInventory_mc/PlayerListHeader" },
            b.Headers.OrderBy(path => path, System.StringComparer.Ordinal).ToArray());
    }
}

public class BarterControllerTests
{
    internal sealed class FakeRules : IBarterRules
    {
        public string VendorName { get; set; } = "Vendor Vic";

        public string PlayerListHeader { get; set; } = "Your stuff";

        public string VendorListHeader { get; set; } = "Wares of Vic";

        public int Revision { get; set; }

        public int PlayerCaps { get; set; } = 100;

        public int VendorCaps { get; set; } = 100;

        public List<BarterStack> Player { get; } = new() { new BarterStack("pipe", "Pipe", 2), new BarterStack("quest", "Letter", 1) };

        public List<BarterStack> Vendor { get; } = new() { new BarterStack("gun", "Rifle", 1) };

        public bool CanInvest { get; set; }

        public int InvestAmount { get; set; } = 50;

        public ActionResult CommitResult { get; set; } = new(true);

        public List<IReadOnlyList<BarterLine>> Commits { get; } = new();

        public int Invests { get; private set; }

        public IReadOnlyList<BarterStack> PlayerStacks => Player;

        public IReadOnlyList<BarterStack> VendorStacks => Vendor;

        public int UnitPrice(BarterSide side, string itemId) => side == BarterSide.Player ? 10 : 30;

        public string Refusal(BarterSide side, string itemId) => itemId == "quest" ? "The vendor won't take that." : string.Empty;

        public int? NetOverride { get; set; }

        public BarterQuote Quote(IReadOnlyList<BarterLine> basket)
        {
            if (NetOverride is int forced) return new BarterQuote(forced, true);
            var net = basket.Sum(line => (line.Side == BarterSide.Player ? 10 : -30) * line.Count);
            if (net < 0 && PlayerCaps < -net) return new BarterQuote(net, false, "Not enough caps.");
            if (net > 0 && VendorCaps < net) return new BarterQuote(net, false, "The vendor is short of caps.");
            return new BarterQuote(net, true);
        }

        public ActionResult Commit(IReadOnlyList<BarterLine> basket)
        {
            Commits.Add(basket);
            return CommitResult;
        }

        public ActionResult Invest()
        {
            Invests++;
            return new ActionResult(true);
        }
    }

    static (BarterController Ctrl, FakeRules Rules) Make()
    {
        var rules = new FakeRules();
        return (new BarterController(rules), rules);
    }

    static string[] Rows(BarterController ctrl) => WorkshopTestHelpers.RowTexts(ctrl.List);

    [Fact]
    public void The_player_list_shows_stacks_with_the_unit_price_and_the_header_shows_both_caps()
    {
        var (ctrl, _) = Make();

        Assert.Equal(new[] { "Pipe x 2 - 10 caps", "Letter x 1 - 10 caps" }, Rows(ctrl));
        Assert.Equal("Your caps 100 | Vendor caps 100", ctrl.Header);
        Assert.Equal("Vendor Vic", ctrl.Title);
        Assert.Equal("$SELL", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);
    }

    [Fact]
    public void Switching_sides_shows_the_vendor_list_and_the_buy_label()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal(new[] { "Rifle x 1 - 30 caps" }, Rows(ctrl));
        Assert.Equal("$BUY", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);

        ctrl.Handle(MenuInputAction.Left);

        Assert.Equal(new[] { "Pipe x 2 - 10 caps", "Letter x 1 - 10 caps" }, Rows(ctrl));
        Assert.Equal("$SELL", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);
    }

    [Theory]
    [InlineData("Mine-HDR", "Theirs-HDR")]
    [InlineData("", "")]
    public void Each_side_shows_the_rules_heading_as_given_in_the_detail_and_the_summary(string player, string vendor)
    {
        var ctrl = new BarterController(new FakeRules { PlayerListHeader = player, VendorListHeader = vendor });

        Assert.Equal((player, player), (ctrl.DetailLines[0].Text, ctrl.Rows.Summary));

        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal((vendor, vendor), (ctrl.DetailLines[0].Text, ctrl.Rows.Summary));
    }

    [Fact]
    public void Staging_reduces_the_available_count_and_stops_at_what_the_stack_holds()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal("Pipe x 1 (1 staged) - 10 caps", ctrl.List.RowText(0));

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal("Pipe x 0 (2 staged) - 10 caps", ctrl.List.RowText(0));

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(BarterController.NothingLeftText, ctrl.Message);
        Assert.Equal(2, ctrl.Basket.Single().Count);
    }

    [Fact]
    public void Taking_back_restores_the_count_and_an_unstaged_row_says_nothing_is_staged()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.TabPrev);

        Assert.Equal("Pipe x 2 - 10 caps", ctrl.List.RowText(0));
        Assert.Empty(ctrl.Basket);

        ctrl.Handle(MenuInputAction.TabPrev);
        Assert.Equal(BarterController.NothingStagedText, ctrl.Message);
    }

    [Fact]
    public void An_item_the_rules_refuse_is_not_staged_and_the_refusal_is_shown()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("The vendor won't take that.", ctrl.Message);
        Assert.Empty(ctrl.Basket);
    }

    [Fact]
    public void The_quote_comes_from_the_rules_and_the_detail_says_who_pays()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Right);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(-20, ctrl.Quote!.PlayerNet);
        var texts = WorkshopTestHelpers.Texts(ctrl);
        Assert.Contains("Sell Pipe x 1", texts);
        Assert.Contains("Buy Rifle x 1", texts);
        Assert.Contains("You pay 20 caps", texts);
    }

    [Fact]
    public void A_quote_that_cannot_commit_shows_its_refusal_and_commit_does_not_call_the_rules()
    {
        var (ctrl, rules) = Make();
        rules.PlayerCaps = 5;
        ctrl.Handle(MenuInputAction.Right);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal("Not enough caps.", ctrl.Message);
        Assert.Empty(rules.Commits);
        Assert.NotEmpty(ctrl.Basket);
    }

    [Fact]
    public void Commit_sends_the_whole_basket_once_clears_it_and_says_traded()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Right);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Accept);

        var sent = rules.Commits.Single();
        Assert.Equal(new[] { new BarterLine(BarterSide.Player, "pipe", 2), new BarterLine(BarterSide.Vendor, "gun", 1) }, sent);
        Assert.Empty(ctrl.Basket);
        Assert.Equal(BarterController.TradedText, ctrl.Message);
    }

    [Fact]
    public void A_commit_raises_the_trade_cue_and_a_failed_one_does_not()
    {
        var (ctrl, rules) = Make();
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;
        ctrl.Handle(MenuInputAction.Accept);
        rules.CommitResult = new ActionResult(false, "Deal fell through.");
        ctrl.Handle(MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.DoesNotContain("trade.commit", sounds);

        rules.CommitResult = new ActionResult(true);
        ctrl.Handle(MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(1, sounds.Count(s => s == "trade.commit"));
    }

    [Fact]
    public void A_successful_invest_stays_silent_because_only_the_commit_is_evidenced()
    {
        var (ctrl, rules) = Make();
        rules.CanInvest = true;
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;
        ctrl.Handle(MenuInputAction.TabNext);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(1, rules.Invests);
        Assert.DoesNotContain("trade.commit", sounds);
    }

    [Fact]
    public void A_failed_commit_keeps_the_basket_and_shows_the_reason()
    {
        var (ctrl, rules) = Make();
        rules.CommitResult = new ActionResult(false, "Deal fell through.");
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.NotEmpty(ctrl.Basket);
        Assert.Equal("Deal fell through.", ctrl.Message);
    }

    [Fact]
    public void An_empty_basket_cannot_be_committed()
    {
        var (ctrl, rules) = Make();

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Empty(rules.Commits);
        Assert.Equal(BarterController.NothingStagedText, ctrl.Message);
    }

    [Fact]
    public void Reset_clears_the_basket_without_asking()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Compare);

        Assert.Empty(ctrl.Basket);
        Assert.Equal("Pipe x 2 - 10 caps", ctrl.List.RowText(0));
    }

    [Fact]
    public void A_stack_that_vanished_is_dropped_from_the_basket()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        rules.Player.RemoveAt(0);
        rules.Revision++;
        ctrl.Tick(0.1);

        Assert.Empty(ctrl.Basket);
        Assert.Equal(BarterController.ChangedText, ctrl.Message);
    }

    [Fact]
    public void A_revision_change_that_touches_nothing_in_the_basket_is_silent()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        rules.PlayerCaps = 250;
        rules.Revision++;
        ctrl.Tick(0.1);

        Assert.Equal(string.Empty, ctrl.Message);
        Assert.Equal("Your caps 250 | Vendor caps 100", ctrl.Header);
    }

    [Fact]
    public void Back_with_an_empty_basket_closes_at_once()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void Back_with_a_basket_asks_to_discard_and_cancel_keeps_it()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Back);
        Assert.True(ctrl.IsConfirming);
        Assert.False(ctrl.IsFinished);
        ctrl.Handle(MenuInputAction.Back);
        Assert.False(ctrl.IsConfirming);
        Assert.NotEmpty(ctrl.Basket);

        ctrl.Handle(MenuInputAction.Back);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.True(ctrl.IsFinished);
        Assert.Empty(rules.Commits);
    }

    [Fact]
    public void Invest_needs_the_option_and_an_empty_basket_and_asks_before_calling_the_rules()
    {
        var (ctrl, rules) = Make();

        ctrl.Handle(MenuInputAction.TabNext);
        Assert.Equal(BarterController.NotAvailableText, ctrl.Message);

        rules.CanInvest = true;
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.TabNext);
        Assert.Equal(BarterController.NotAvailableText, ctrl.Message);
        Assert.False(ctrl.IsConfirming);
        ctrl.Handle(MenuInputAction.TabPrev);

        ctrl.Handle(MenuInputAction.TabNext);
        Assert.True(ctrl.IsConfirming);
        Assert.Contains("Invest 50 caps in this vendor?", WorkshopTestHelpers.Texts(ctrl));
        Assert.Equal(0, rules.Invests);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(1, rules.Invests);
    }

    [Fact]
    public void A_price_the_rules_cannot_give_reads_as_dashes()
    {
        Assert.Equal("--", BarterController.PriceText(-1));
        Assert.Equal("12 caps", BarterController.PriceText(12));
    }
}

public class BodyPartRaceTests
{
    sealed class FakeNpcs : IBodyPartNpcRecords
    {
        public Dictionary<string, uint> Flags { get; } = new();

        public Dictionary<string, string> Owners { get; } = new();

        public Dictionary<string, string> Races { get; } = new();

        public uint? TemplateFlags(string npcKey) => Flags.TryGetValue(npcKey, out var flags) ? flags : null;

        public string? TraitsOwner(string npcKey) => Owners.GetValueOrDefault(npcKey);

        public string? Race(string npcKey) => Races.GetValueOrDefault(npcKey);
    }

    static FakeNpcs Templated(uint flags)
    {
        var npcs = new FakeNpcs();
        npcs.Flags["N"] = flags;
        npcs.Owners["N"] = "T";
        npcs.Races["N"] = "RaceN";
        npcs.Races["T"] = "RaceT";
        return npcs;
    }

    [Fact]
    public void ClearTraitsFlagUsesTheNpcsOwnRace()
    {
        Assert.Equal("RaceN", BodyPartRace.Resolve("N", Templated(0)));
    }

    [Fact]
    public void SetTraitsFlagUsesTheTemplateOwnersRace()
    {
        Assert.Equal("RaceT", BodyPartRace.Resolve("N", Templated(BodyPartRace.TraitsFlag)));
    }

    [Fact]
    public void OtherTemplateBitsDoNotRedirectTheRace()
    {
        Assert.Equal("RaceN", BodyPartRace.Resolve("N", Templated((1u << 2) | (1u << 12))));
    }

    [Fact]
    public void UndecidedTemplateChainGivesNoRaceEvenWhenTheNpcHasOne()
    {
        var npcs = new FakeNpcs();
        npcs.Flags["N"] = BodyPartRace.TraitsFlag;
        npcs.Races["N"] = "RaceN";

        Assert.Null(BodyPartRace.Resolve("N", npcs));
    }

    [Fact]
    public void UnreadableFlagsAskTheTemplateChain()
    {
        var npcs = new FakeNpcs();
        npcs.Owners["N"] = "N";
        npcs.Races["N"] = "RaceN";
        Assert.Equal("RaceN", BodyPartRace.Resolve("N", npcs));

        npcs.Owners["N"] = "T";
        npcs.Races["T"] = "RaceT";
        Assert.Equal("RaceT", BodyPartRace.Resolve("N", npcs));
    }

    [Fact]
    public void OwnerWithoutARaceGivesNoRace()
    {
        var npcs = new FakeNpcs();
        npcs.Flags["N"] = BodyPartRace.TraitsFlag;
        npcs.Owners["N"] = "T";

        Assert.Null(BodyPartRace.Resolve("N", npcs));
    }
}

public class ConvertStageBatchExitTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 5, 0)]
    [InlineData(3, 0, 1)]
    [InlineData(2, 10, 0)]
    [InlineData(1, 1, 0)]
    [InlineData(10, 0, 1)]
    public void Exit_is_failure_only_when_every_output_failed(long failed, long usable, int expected) =>
        Assert.Equal(expected, ConvertStageBatchExit.ExitCode(failed, usable));

    [Fact]
    public void Existing_outputs_count_as_usable_so_a_permanent_failure_does_not_block_reruns()
    {
        const long failed = 10, existing = 40;
        Assert.Equal(0, ConvertStageBatchExit.ExitCode(failed, existing));
    }
}

public class DoorBaseTests
{
    private static UiText Text(string? text) => new(default, text, 0);

    private static DoorRecord Door(string? open, string? close, params FormKey[] random) =>
        new(new FormKey("Fallout4.esm", 0x100), Text(null), 1, null, null, null, Text(open), Text(close), random);

    [Fact]
    public void Alternate_open_and_close_text_come_from_ONAM_and_CNAM_with_padding_trimmed()
    {
        var door = DoorBase.From(Door("  Pull\0", "Push"));
        Assert.Equal("Pull", door.OpenText);
        Assert.Equal("Push", door.CloseText);
    }

    [Fact]
    public void Missing_or_blank_text_is_null_so_the_default_verb_stays()
    {
        var door = DoorBase.From(Door(null, " \0"));
        Assert.Null(door.OpenText);
        Assert.Null(door.CloseText);
    }

    [Fact]
    public void Random_destinations_keep_the_stored_order_as_record_keys()
    {
        var door = DoorBase.From(Door(null, null, new FormKey("Fallout4.esm", 0x2A), new FormKey("Mod.esp", 0x01000005)));
        Assert.Equal(new[] { "00002A:Fallout4.esm", "1000005:Mod.esp" }, door.RandomDestinations.ToArray());
        Assert.Empty(DoorBase.From(Door(null, null)).RandomDestinations);
    }
}

public sealed class DoorSwingTests
{
    private static readonly DoorSwingPlan Plan = new(2f, 1f, DoorSwingStyle.Hinge, true);

    private static DoorSwingSequence Seq(string name, float start, float stop, float frequency = 1f) => new(name, start, stop, frequency);

    [Fact]
    public void The_plan_takes_open_and_close_durations_from_the_named_sequences_ignoring_case()
    {
        var plan = DoorSwingPlan.From([Seq("idle", 0, 9), Seq("OPEN", 0, 1.5f), Seq("close", 1.5f, 2.25f)], 0);
        Assert.True(plan.FromSequence);
        Assert.Equal(1.5f, plan.OpenSeconds);
        Assert.Equal(0.75f, plan.CloseSeconds);
        Assert.Equal(DoorSwingStyle.Hinge, plan.Style);
    }

    [Fact]
    public void A_sequence_duration_is_its_span_over_its_frequency()
    {
        Assert.Equal(1f, DoorSwingPlan.From([Seq("Open", 0, 2, 2)], 0).OpenSeconds);
    }

    [Fact]
    public void A_missing_close_sequence_reuses_the_open_duration()
    {
        var plan = DoorSwingPlan.From([Seq("Open", 0, 1.25f)], 0);
        Assert.True(plan.FromSequence);
        Assert.Equal(1.25f, plan.CloseSeconds);
    }

    [Theory]
    [InlineData(1f, 1f, 1f)]
    [InlineData(2f, 1f, 0f)]
    [InlineData(0f, 1f, 0f)]
    [InlineData(0f, 1f, float.NaN)]
    [InlineData(0f, float.NaN, 1f)]
    public void A_sequence_with_no_usable_duration_falls_back(float start, float stop, float frequency)
    {
        var plan = DoorSwingPlan.From([Seq("Open", start, stop, frequency)], 0);
        Assert.False(plan.FromSequence);
        Assert.Equal(DoorSwingPlan.FallbackSeconds, plan.OpenSeconds);
        Assert.Equal(DoorSwingPlan.FallbackSeconds, plan.CloseSeconds);
    }

    [Fact]
    public void Without_sequences_the_plan_falls_back()
    {
        var plan = DoorSwingPlan.From([], 0);
        Assert.False(plan.FromSequence);
        Assert.Equal(DoorSwingPlan.FallbackSeconds, plan.OpenSeconds);
    }

    [Theory]
    [InlineData((byte)0, DoorSwingStyle.Hinge)]
    [InlineData((byte)0x02, DoorSwingStyle.Hinge)]
    [InlineData((byte)0x10, DoorSwingStyle.Slide)]
    [InlineData((byte)0x12, DoorSwingStyle.Slide)]
    public void The_sliding_flag_picks_the_slide_style_with_or_without_sequences(byte flags, DoorSwingStyle style)
    {
        Assert.Equal(style, DoorSwingPlan.From([], flags).Style);
        Assert.Equal(style, DoorSwingPlan.From([Seq("Open", 0, 1)], flags).Style);
    }

    [Fact]
    public void The_door_base_carries_the_record_flags_into_the_plan()
    {
        Assert.Equal(DoorSwingStyle.Slide, DoorSwingPlan.From([], new DoorBase(null, null, [], 0x10).Flags).Style);
        Assert.Equal((byte)0, new DoorBase(null, null, []).Flags);
    }

    [Fact]
    public void A_closed_door_is_idle_until_commanded()
    {
        var swing = new DoorSwing(Plan);
        Assert.Equal(DoorSwingPhase.Closed, swing.Phase);
        Assert.False(swing.Advance(1f));
        Assert.Equal(0f, swing.Progress);
    }

    [Fact]
    public void Opening_advances_by_time_over_the_open_duration_and_stops_open()
    {
        var swing = new DoorSwing(Plan);
        swing.Command(true);
        Assert.Equal(DoorSwingPhase.Opening, swing.Phase);
        Assert.True(swing.Advance(1f));
        Assert.Equal(0.5f, swing.Progress);
        Assert.False(swing.Advance(5f));
        Assert.Equal(1f, swing.Progress);
        Assert.Equal(DoorSwingPhase.Open, swing.Phase);
        Assert.False(swing.Moving);
    }

    [Fact]
    public void Closing_uses_the_close_duration_and_stops_closed()
    {
        var swing = new DoorSwing(Plan, true);
        Assert.Equal(DoorSwingPhase.Open, swing.Phase);
        swing.Command(false);
        Assert.Equal(DoorSwingPhase.Closing, swing.Phase);
        Assert.True(swing.Advance(0.25f));
        Assert.Equal(0.75f, swing.Progress);
        Assert.False(swing.Advance(5f));
        Assert.Equal(0f, swing.Progress);
        Assert.Equal(DoorSwingPhase.Closed, swing.Phase);
    }

    [Fact]
    public void A_command_mid_swing_reverses_from_the_current_progress()
    {
        var swing = new DoorSwing(Plan);
        swing.Command(true);
        swing.Advance(1f);
        swing.Command(false);
        Assert.Equal(DoorSwingPhase.Closing, swing.Phase);
        Assert.Equal(0.5f, swing.Progress);
        swing.Advance(0.25f);
        Assert.Equal(0.25f, swing.Progress);
    }

    [Fact]
    public void Repeating_the_same_command_changes_nothing()
    {
        var swing = new DoorSwing(Plan);
        swing.Command(true);
        swing.Advance(1f);
        swing.Command(true);
        Assert.Equal(0.5f, swing.Progress);
        Assert.Equal(DoorSwingPhase.Opening, swing.Phase);
    }

    [Fact]
    public void Snap_jumps_to_the_end_without_moving()
    {
        var swing = new DoorSwing(Plan);
        swing.Snap(true);
        Assert.Equal(1f, swing.Progress);
        Assert.Equal(DoorSwingPhase.Open, swing.Phase);
        Assert.False(swing.Moving);
        swing.Command(true);
        Assert.False(swing.Advance(1f));
        swing.Snap(false);
        Assert.Equal(0f, swing.Progress);
        Assert.Equal(DoorSwingPhase.Closed, swing.Phase);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    public void A_non_positive_or_invalid_step_does_not_move_the_door(float seconds)
    {
        var swing = new DoorSwing(Plan);
        swing.Command(true);
        Assert.True(swing.Advance(seconds));
        Assert.Equal(0f, swing.Progress);
    }

    [Fact]
    public void A_door_that_started_open_and_is_told_to_open_stays_open()
    {
        var swing = new DoorSwing(Plan, true);
        swing.Command(true);
        Assert.False(swing.Advance(1f));
        Assert.Equal(DoorSwingPhase.Open, swing.Phase);
    }

    [Fact]
    public void The_placeholder_hide_never_applies_while_the_swing_replaces_it()
    {
        Assert.False(DoorVisual.ShouldToggle(false, true, true, false, true));
        Assert.False(DoorVisual.ShouldToggle(false, false, false, true, true));
        Assert.True(DoorVisual.ShouldToggle(false, true, true, false, false));
        Assert.True(DoorVisual.ShouldToggle(false, false, false, true, false));
    }

    private static NifAnimSequenceInfo Info(string name, float start, float stop, float frequency = 1f) => new()
    {
        Block = 1, Name = name, Weight = 1f, TextKeysRef = -1, Cycle = 2, Frequency = frequency, StartTime = start, StopTime = stop,
        ManagerRef = -1, AccumRoot = "", Controlled = [],
    };

    [Fact]
    public void Radicle_sequence_infos_map_to_swing_sequences_that_set_the_plan_durations()
    {
        var sequences = DoorSwingSequences.From([Info("Open", 0f, 2f, 2f), Info("Close", 2f, 3.5f), Info("Idle", 0f, 9f)]);
        Assert.Equal(new DoorSwingSequence("Open", 0f, 2f, 2f), sequences[0]);
        Assert.Equal(3, sequences.Count);
        var plan = DoorSwingPlan.From(sequences, 0);
        Assert.True(plan.FromSequence);
        Assert.Equal(1f, plan.OpenSeconds);
        Assert.Equal(1.5f, plan.CloseSeconds);
    }

    [Fact]
    public void A_door_swings_only_when_every_open_and_close_node_is_in_the_model()
    {
        string[] model = ["Door", "DoorLeft", "DoorRight"];
        Assert.True(DoorSwingNodes.Match([("Open", ["doorleft", "DoorRight"]), ("Close", ["DoorLeft"]), ("Idle", ["Gone"])], model));
        Assert.False(DoorSwingNodes.Match([("Open", ["DoorLeft", "Gone"])], model));
        Assert.False(DoorSwingNodes.Match([("Open", ["DoorLeft"]), ("Close", ["Gone"])], model));
        Assert.False(DoorSwingNodes.Match([("Close", ["DoorLeft"])], model));
        Assert.False(DoorSwingNodes.Match([("Open", [])], model));
    }

    [Fact]
    public void A_nif_with_no_sequences_gives_the_fallback_plan()
    {
        Assert.Empty(DoorSwingSequences.From([]));
        Assert.False(DoorSwingPlan.From(DoorSwingSequences.From([]), 0).FromSequence);
    }

    [Fact]
    public void A_restored_open_door_is_snapped_to_the_end_and_a_restored_closed_one_to_the_start()
    {
        var swing = new DoorSwing(Plan);
        swing.Snap(true);
        Assert.Equal(DoorSwingPhase.Open, swing.Phase);
        Assert.Equal(1f, swing.Progress);
        swing.Snap(false);
        Assert.Equal(DoorSwingPhase.Closed, swing.Phase);
        Assert.False(swing.Advance(1f));
    }
}

public class DropPlacementTests
{
    [Fact]
    public void AheadMovesTheDropForwardByTheFixedDistanceWhateverTheLookLength()
    {
        var (x, z) = DropPlacement.Ahead(10, 20, 0, -5);

        Assert.Equal(10, x, 9);
        Assert.Equal(20 - DropPlacement.ForwardMeters, z, 9);
    }

    [Fact]
    public void LookingStraightUpOrDownDropsAtTheFeet()
    {
        Assert.Equal((10.0, 20.0), DropPlacement.Ahead(10, 20, 0.001, 0));
        Assert.Equal((10.0, 20.0), DropPlacement.Ahead(10, 20, 0, 0));
    }

    [Fact]
    public void ARestingItemSitsOnTheGroundWithItsLowestPointLifted()
    {
        Assert.Equal(5 + DropPlacement.LiftMeters, DropPlacement.RestY(5, 0), 9);
        Assert.Equal(5 + DropPlacement.LiftMeters + 0.1, DropPlacement.RestY(5, -0.1), 9);
        Assert.Equal(5 + DropPlacement.LiftMeters - 0.2, DropPlacement.RestY(5, 0.2), 9);
    }

    [Fact]
    public void Dropped_model_paths_deduplicate_mods_and_fall_back_to_first_person()
    {
        var paths = DroppedItemModelRules.CollectModelPaths(
            "Weapons\\Shotgun\\Receiver.nif",
            "Weapons\\Shotgun\\FP.nif",
            ["weapons\\shotgun\\receiver.nif", "Weapons\\Shotgun\\Barrel.nif", " ", "Weapons\\Shotgun\\Stock.nif"]);
        Assert.Equal(
            ["Weapons\\Shotgun\\Receiver.nif", "Weapons\\Shotgun\\Barrel.nif", "Weapons\\Shotgun\\Stock.nif"],
            paths);
        Assert.Equal(
            ["Weapons\\Shotgun\\FP.nif", "Weapons\\Shotgun\\Barrel.nif"],
            DroppedItemModelRules.CollectModelPaths(null, "Weapons\\Shotgun\\FP.nif", ["Weapons\\Shotgun\\Barrel.nif"]));
        Assert.Empty(DroppedItemModelRules.CollectModelPaths(null, "", null));
    }

    [Fact]
    public void Dropped_collider_size_clamps_thin_meshes_and_uses_fallback_when_empty()
    {
        Assert.Equal(DroppedItemModelRules.FallbackBoxMeters, DroppedItemModelRules.ColliderSize(false, 0f, 0f, 0f));
        Assert.Equal(DroppedItemModelRules.FallbackBoxMeters, DroppedItemModelRules.ColliderSize(true, float.NaN, 0.2f, 0.2f));
        var thin = DroppedItemModelRules.ColliderSize(true, 0.5f, 0.01f, 0.02f);
        Assert.Equal((0.5f, DroppedItemModelRules.MinColliderExtentMeters, DroppedItemModelRules.MinColliderExtentMeters), thin);
    }

    [Fact]
    public void ARunawayModelExtentIsClampedAndANonFiniteOneIsIgnored()
    {
        Assert.Equal(5 + DropPlacement.LiftMeters + DropPlacement.MaxRestShiftMeters, DropPlacement.RestY(5, -50), 9);
        Assert.Equal(5 + DropPlacement.LiftMeters - DropPlacement.MaxRestShiftMeters, DropPlacement.RestY(5, 50), 9);
        Assert.Equal(5 + DropPlacement.LiftMeters, DropPlacement.RestY(5, double.PositiveInfinity), 9);
        Assert.Equal(5 + DropPlacement.LiftMeters, DropPlacement.RestY(5, double.NaN), 9);
    }
}

public class ExteriorPlayWiringTests
{
    [Fact]
    public void StartupEnsuresPapyrusBeforeStreaming()
    {
        var calls = new List<string>();
        ExteriorAudioLifecycle<object>.Start(true, () => calls.Add("papyrus"), () => calls.Add("streaming"));
        Assert.Equal(new[] { "papyrus", "streaming" }, calls);
    }

    [Fact]
    public void StartupWithoutRecordsStreamsWithoutStartingPapyrus()
    {
        var calls = new List<string>();
        ExteriorAudioLifecycle<object>.Start(false, () => calls.Add("papyrus"), () => calls.Add("streaming"));
        Assert.Equal(new[] { "streaming" }, calls);
    }

    [Fact]
    public void ExteriorAttachmentRetriesUntilAvailableAndDoesNotDuplicate()
    {
        var audio = new ExteriorAudioLifecycle<object>(_ => { });
        var instance = new object();
        var attempts = 0;
        object? Attach() => ++attempts == 1 ? null : instance;
        audio.Attach(Attach);
        audio.Attach(Attach);
        audio.Attach(Attach);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void FailedInteriorLoadKeepsExteriorAndSuccessfulLoadReleasesIt()
    {
        var calls = new List<string>();
        var exterior = new object();
        var interior = new object();
        var audio = new ExteriorAudioLifecycle<object>(_ => calls.Add("release"));
        audio.Attach(() => exterior);
        Assert.Null(audio.LoadInterior<object>(() => { calls.Add("failed load"); return null; }));
        Assert.Same(interior, audio.LoadInterior(() => { calls.Add("loaded"); return interior; }));
        audio.Attach(() => { calls.Add("return"); return exterior; });
        Assert.Equal(new[] { "failed load", "loaded", "release", "return" }, calls);
    }

    private sealed class MusicHost : IMusicLifecycleHost<Player>
    {
        public readonly List<int> Attempts = new();
        public readonly List<Player> Players = new();
        public int Exhaustions;

        public Player? Play(int index)
        {
            Attempts.Add(index);
            if (Attempts.Count == 1) return null;
            var player = new Player();
            Players.Add(player);
            return player;
        }

        public void Subscribe(Player player, IMusicFinishedListener listener) => player.Finished += listener.Finished;
        public void Unsubscribe(Player player, IMusicFinishedListener listener) => player.Finished -= listener.Finished;
        public void Release(Player player) => player.Released = true;
        public void Exhausted() => Exhaustions++;
    }

    [Fact]
    public void TypedMusicHostReleasesAndUnsubscribesFinishedPlayers()
    {
        var host = new MusicHost();
        var lifecycle = new MusicLifecycle<Player>(2, host);
        lifecycle.Start(0);
        Assert.Equal(new[] { 0, 1 }, host.Attempts);
        host.Players[0].Finish();
        Assert.True(host.Players[0].Released);
        Assert.Equal(2, host.Players.Count);
        host.Players[0].Finish();
        Assert.Equal(2, host.Players.Count);
        lifecycle.Stop();
        Assert.True(host.Players[1].Released);
        Assert.Equal(0, host.Exhaustions);
    }

    [Fact]
    public void FinishedEventReleasesPreviousPlayerAndStartsAnotherPlayableTrack()
    {
        var players = new List<Player>();
        var attempts = new List<int>();
        var lifecycle = new MusicLifecycle<Player>(2, index =>
        {
            attempts.Add(index);
            if (attempts.Count == 1) return null;
            var player = new Player();
            players.Add(player);
            return player;
        }, (player, finished) => player.Finished += finished,
           (player, finished) => player.Finished -= finished,
           player => player.Released = true);
        lifecycle.Start(0);
        Assert.Equal(new[] { 0, 1 }, attempts);
        players[0].Finish();
        Assert.True(players[0].Released);
        Assert.Equal(2, players.Count);
        players[0].Finish();
        Assert.Equal(2, players.Count);
    }

    [Fact]
    public void FailedNextTrackDoesNotEndContinuousPlayback()
    {
        var attempts = new List<int>();
        var players = new List<Player>();
        var lifecycle = new MusicLifecycle<Player>(2, index =>
        {
            attempts.Add(index);
            if (attempts.Count == 2) return null;
            var player = new Player();
            players.Add(player);
            return player;
        }, (player, finished) => player.Finished += finished,
           (player, finished) => player.Finished -= finished,
           player => player.Released = true);
        lifecycle.Start(0);
        players[0].Finish();
        Assert.Equal(new[] { 0, 1, 0 }, attempts);
        Assert.True(players[0].Released);
        Assert.Equal(2, players.Count);
    }

    [Fact]
    public void ExhaustedMusicReportsInitialAndLaterFailures()
    {
        var warnings = 0;
        var player = new Player();
        var canPlay = false;
        var lifecycle = new MusicLifecycle<Player>(2, _ => canPlay ? player : null,
            (current, finished) => current.Finished += finished,
            (current, finished) => current.Finished -= finished,
            current => current.Released = true, () => warnings++);
        lifecycle.Start(0);
        Assert.Equal(1, warnings);
        canPlay = true;
        lifecycle.Start(0);
        Assert.Equal(1, warnings);
        canPlay = false;
        player.Finish();
        Assert.Equal(2, warnings);
        Assert.True(player.Released);
    }

    [Fact]
    public void StopReleasesCurrentPlayerAndIgnoresLaterFinish()
    {
        var players = new List<Player>();
        var lifecycle = new MusicLifecycle<Player>(2, _ =>
        {
            var player = new Player();
            players.Add(player);
            return player;
        }, (player, finished) => player.Finished += finished,
           (player, finished) => player.Finished -= finished,
           player => player.Released = true);
        lifecycle.Start(0);
        lifecycle.Stop();
        lifecycle.Stop();
        Assert.True(players[0].Released);
        players[0].Finish();
        Assert.Single(players);
        lifecycle.Start(0);
        Assert.Equal(2, players.Count);
    }

    [Fact]
    public void SameFrameReattachmentCreatesFreshAudioAfterRelease()
    {
        var children = new List<object>();
        var audio = new ExteriorAudioLifecycle<object>(node => children.Remove(node));
        object Attach() { var node = new object(); children.Add(node); return node; }
        audio.Attach(Attach);
        var old = Assert.Single(children);
        audio.Clear();
        audio.Attach(Attach);
        Assert.NotSame(old, Assert.Single(children));
    }

    [Fact]
    public void ClearBeforeDeferredAttachLeavesHolderEmptyUntilAttachRuns()
    {
        var released = 0;
        var attached = 0;
        var audio = new ExteriorAudioLifecycle<object>(_ => released++);
        audio.Attach(() => { attached++; return new object(); });
        Assert.Equal(1, attached);
        audio.Clear();
        Assert.Equal(1, released);
        Assert.Equal(1, attached);
        audio.Attach(() => { attached++; return new object(); });
        Assert.Equal(2, attached);
    }

    private sealed class Player
    {
        public event Action? Finished;
        public bool Released;
        public void Finish() => Finished?.Invoke();
    }
}

public class FallbackBudgetTests
{
    [Theory]
    [InlineData(false, true, true, 0, FallbackDecision.Discard)]
    [InlineData(true, false, true, 0, FallbackDecision.Discard)]
    [InlineData(true, true, false, 0, FallbackDecision.Discard)]
    [InlineData(true, true, true, 0, FallbackDecision.Retry)]
    [InlineData(true, true, true, 1, FallbackDecision.Defer)]
    [InlineData(false, true, true, 1, FallbackDecision.Discard)]
    public void DecisionsRespectResidencyEpochRangeAndBudget(bool current, bool epoch, bool wanted, int used, FallbackDecision expected)
        => Assert.Equal(expected, FallbackBudget.Decide(current, epoch, wanted, used));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void FailedThreadedSyncHonoursFlag(bool flag, bool attempt) =>
        Assert.Equal(attempt, FallbackBudget.AttemptFailedThreadedSync(flag));
}

public sealed class IndexLoaderTests
{
    sealed class Built;

    [Fact]
    public void AFailedBuildIsRetriedByTheNextStartUntilTheAttemptsRunOut()
    {
        var loader = new IndexLoader<Built>();
        int builds = 0;
        var reports = new System.Collections.Generic.List<(int Attempt, bool Retry)>();
        Built Fail() { builds++; throw new InvalidOperationException("no index"); }
        for (int i = 0; i < IndexLoader<Built>.MaxAttempts + 2; i++)
            loader.Start(Fail, (_, attempt, retry) => reports.Add((attempt, retry))).Wait();
        Assert.Equal(IndexLoader<Built>.MaxAttempts, builds);
        Assert.Equal([(1, true), (2, true), (3, false)], reports);
        Assert.Null(loader.Value);
        Assert.Contains("no index", loader.Failure);
        Assert.NotNull(loader.Current);
    }

    [Fact]
    public void AFailureThatFinishesBeforeStartReturnsStillLeavesTheLoaderRetryable()
    {
        for (int i = 0; i < 300; i++)
        {
            var loader = new IndexLoader<Built>();
            loader.Start(() => throw new InvalidOperationException("fast"));
            SpinWait.SpinUntil(() => loader.Failures == 1, 5000);
            Assert.Null(loader.Current);
        }
    }

    [Fact]
    public void ARetryThatSucceedsClearsTheFailure()
    {
        var loader = new IndexLoader<Built>();
        int builds = 0;
        Built Once() => builds++ == 0 ? throw new InvalidOperationException("first") : new Built();
        loader.Start(Once).Wait();
        Assert.Null(loader.Value);
        loader.Start(Once).Wait();
        Assert.NotNull(loader.Value);
        Assert.Null(loader.Failure);
    }

    [Fact]
    public void ABuildFromAReplacedEnvironmentIsDropped()
    {
        var loader = new IndexLoader<Built>();
        using var gate = new ManualResetEventSlim();
        var stale = loader.Start(() => { gate.Wait(); return new Built(); });
        loader.Reset();
        gate.Set();
        stale.Wait();
        Assert.Null(loader.Value);
        Assert.Null(loader.Current);
        Assert.Equal(0, loader.Failures);
    }

    [Fact]
    public void AStartWhileABuildRunsReturnsTheSameTask()
    {
        var loader = new IndexLoader<Built>();
        using var gate = new ManualResetEventSlim();
        var first = loader.Start(() => { gate.Wait(); return new Built(); });
        Assert.Same(first, loader.Start(() => throw new InvalidOperationException("second build")));
        gate.Set();
        first.Wait();
        Assert.NotNull(loader.Value);
    }

    [Fact]
    public void ABuildOnceRunsItsBuildOnceAndRethrowsTheFirstFailureForever()
    {
        var once = new BuildOnce();
        int runs = 0;
        once.Run(() => runs++);
        once.Run(() => runs++);
        Assert.Equal(1, runs);
        Assert.Null(once.Failure);

        var failing = new BuildOnce();
        var first = Assert.Throws<InvalidOperationException>(() => failing.Run(() => { runs++; throw new InvalidOperationException("boom"); }));
        Assert.Equal("boom", first.Message);
        var later = Assert.Throws<InvalidOperationException>(() => failing.Run(() => runs++));
        Assert.Contains("failed earlier", later.Message);
        Assert.Same(first, later.InnerException);
        Assert.Same(first, failing.Failure);
        Assert.Equal(2, runs);
    }
}

public class InteractionSoundMapTests
{
    [Theory]
    [InlineData(InteractionSound.DoorOpen, "", "DOOR\\OpenSound")]
    [InlineData(InteractionSound.DoorClose, "", "DOOR\\CloseSound")]
    [InlineData(InteractionSound.ContainerOpen, "", "CONT\\OpenSound")]
    [InlineData(InteractionSound.ContainerClose, "", "CONT\\CloseSound")]
    [InlineData(InteractionSound.ContainerTakeAll, "", "CONT\\TakeAllSound")]
    [InlineData(InteractionSound.Pickup, "Weapon", "WEAP\\SoundPickUp")]
    [InlineData(InteractionSound.Pickup, "Armor", "ARMO\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "Ammunition", "AMMO\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "Ingestible", "ALCH\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "Ingredient", "INGR\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "MiscItem", "MISC\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "Book", "BOOK\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "Key", "KEYM\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "Holotape", "NOTE\\PickUpSound")]
    [InlineData(InteractionSound.Pickup, "Note", "NOTE\\PickUpSound")]
    [InlineData(InteractionSound.PutDown, "Weapon", "WEAP\\SoundPutDown")]
    [InlineData(InteractionSound.PutDown, "Armor", "ARMO\\PutDownSound")]
    [InlineData(InteractionSound.PutDown, "Ammunition", "AMMO\\PutDownSound")]
    [InlineData(InteractionSound.PutDown, "Ingestible", "ALCH\\PutDownSound")]
    [InlineData(InteractionSound.PutDown, "Ingredient", "INGR\\PutDownSound")]
    [InlineData(InteractionSound.PutDown, "Book", "BOOK\\PutDownSound")]
    [InlineData(InteractionSound.PutDown, "Key", "KEYM\\PutDownSound")]
    [InlineData(InteractionSound.PutDown, "Holotape", "NOTE\\PutDownSound")]
    [InlineData(InteractionSound.PutDown, "Note", "NOTE\\PutDownSound")]
    public void FieldPathPerSound(InteractionSound sound, string baseType, string path) =>
        Assert.Equal(path, InteractionSoundMap.FieldPath(sound, baseType));

    [Theory]
    [InlineData("Flora")]
    [InlineData("")]
    public void PickupWithoutAReadableFieldStaysSilent(string baseType) =>
        Assert.Null(InteractionSoundMap.FieldPath(InteractionSound.Pickup, baseType));

    [Theory]
    [InlineData("MiscItem")]
    [InlineData("Flora")]
    [InlineData("")]
    public void PutDownWithoutAReadableFieldStaysSilent(string baseType) =>
        Assert.Null(InteractionSoundMap.FieldPath(InteractionSound.PutDown, baseType));

    [Fact]
    public void EveryDroppableBaseTypeButMiscHasAPutDownField()
    {
        foreach (var type in ItemPickup.ItemBaseTypes)
            Assert.Equal(type != "MiscItem", InteractionSoundMap.FieldPath(InteractionSound.PutDown, type) is not null);
    }

    [Fact]
    public void UnknownLockpickCueHasNoSound() => Assert.Null(InteractionSoundMap.LockpickEditorId("nope"));

    [Fact]
    public void EveryPickupBaseTypeHasAField()
    {
        foreach (var type in ItemPickup.ItemBaseTypes)
            Assert.NotNull(InteractionSoundMap.FieldPath(InteractionSound.Pickup, type));
    }

    [Fact]
    public void PickupReportsTheBaseTypeToTheSoundPlayer()
    {
        var pickup = new ItemPickup(new OpenCommonwealth.Services.Ui.Trade.PlayerItems(), _ => true, _ => { });
        ItemTaken? taken = null;
        pickup.Taken += t => taken = t;

        pickup.ActivateTarget(new ActivationTarget("Ref:1", "Base:2", "Weapon", new System.Collections.Generic.HashSet<string>()));

        Assert.Equal("Weapon", taken!.BaseType);
    }
}

public class LightRowsTests
{
    private const string Id = "0A1B2C:Fallout4.esm";

    private static FakeRecord Light(FakeRecordReader reader) => reader.Add(Id, "LIGH");

    private static LightRow Read(FakeRecordReader reader) => LightRows.Read(path => reader.Scalar(Id, path), _ => false);

    [Fact]
    public void A_full_DATA_block_reads_every_field_from_its_own_row()
    {
        var reader = new FakeRecordReader();
        var light = Light(reader);
        light.Scalars["LIGH\\Radius"] = "512";
        light.Scalars["LIGH\\ColorRed"] = "255";
        light.Scalars["LIGH\\ColorGreen"] = "128";
        light.Scalars["LIGH\\ColorBlue"] = "1";
        light.Scalars["LIGH\\Flags"] = "1040";
        light.Scalars["LIGH\\FalloffExponent"] = "1.5";
        light.Scalars["LIGH\\FOV"] = "60";
        light.Scalars["LIGH\\NearClip"] = "4.25";
        light.Scalars["LIGH\\FlickerPeriod"] = "0.5";
        light.Scalars["LIGH\\FlickerIntensityAmplitude"] = "0.25";
        light.Scalars["LIGH\\FlickerMovementAmplitude"] = "3";
        light.Scalars["LIGH\\Constant"] = "0.125";
        light.Scalars["LIGH\\Scalar"] = "2";
        light.Scalars["LIGH\\Exponent"] = "3";
        light.Scalars["LIGH\\FadeValue"] = "0.75";
        light.Scalars["LIGH\\Gobo"] = "Textures\\Effects\\Gobos\\A.dds";
        Assert.Equal(new LightRow(512, 255, 128, 1, 1040, 1.5f, 60f, 4.25f, 0.5f, 0.25f, 3f, 0.125f, 2f, 3f, 0.75f, "Textures\\Effects\\Gobos\\A.dds", false), Read(reader));
    }

    [Fact]
    public void A_light_with_no_readable_rows_takes_the_defaults_of_an_absent_DATA_and_keeps_the_exponent_null()
    {
        Assert.Equal(new LightRow(0, 0, 0, 0, 0, 1f, 0f, 0f, 0f, 0f, 0f, 0f, 1f, null, 1f, null, false), Read(new FakeRecordReader()));
    }

    [Fact]
    public void HasData_is_false_for_a_LIGH_with_no_DATA_so_a_census_skips_it_instead_of_counting_a_zero_radius_light()
    {
        Assert.False(LightRows.HasData(path => new FakeRecordReader().Scalar(Id, path)));
        Assert.False(LightRows.HasData(_ => throw new RadicleException(default, "unreadable")));
    }

    [Fact]
    public void HasData_is_true_for_a_short_DATA_that_stops_before_the_exponent_row()
    {
        var reader = new FakeRecordReader();
        Light(reader).Scalars["LIGH\\Radius"] = "0";
        Assert.True(LightRows.HasData(path => reader.Scalar(Id, path)));
    }

    [Fact]
    public void A_short_DATA_has_no_exponent_row_so_the_constant_and_scalar_rows_are_still_read_but_the_exponent_stays_null()
    {
        var reader = new FakeRecordReader();
        var light = Light(reader);
        light.Scalars["LIGH\\Constant"] = "0.5";
        light.Scalars["LIGH\\Scalar"] = "4";
        var row = Read(reader);
        Assert.Null(row.Exponent);
        Assert.Equal(0.5f, row.Constant);
        Assert.Equal(4f, row.Scalar);
    }

    [Fact]
    public void Float_text_in_exponent_notation_parses_with_the_invariant_culture()
    {
        var reader = new FakeRecordReader();
        var light = Light(reader);
        light.Scalars["LIGH\\NearClip"] = "1e-05";
        light.Scalars["LIGH\\Constant"] = "-2.5E+01";
        var row = Read(reader);
        Assert.Equal(1e-05f, row.NearClip);
        Assert.Equal(-25f, row.Constant);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void A_float_row_that_is_empty_unparsable_or_not_finite_reads_as_its_default(string text)
    {
        var reader = new FakeRecordReader();
        var light = Light(reader);
        light.Scalars["LIGH\\FOV"] = text;
        light.Scalars["LIGH\\Scalar"] = text;
        light.Scalars["LIGH\\Exponent"] = text;
        light.Scalars["LIGH\\FadeValue"] = text;
        var row = Read(reader);
        Assert.Equal(0f, row.Fov);
        Assert.Equal(1f, row.Scalar);
        Assert.Null(row.Exponent);
        Assert.Equal(1f, row.Fade);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("256")]
    [InlineData("1.5")]
    [InlineData("")]
    public void A_colour_row_outside_a_byte_reads_as_zero(string text)
    {
        var reader = new FakeRecordReader();
        var light = Light(reader);
        light.Scalars["LIGH\\ColorRed"] = text;
        light.Scalars["LIGH\\ColorGreen"] = "7";
        Assert.Equal((byte)0, Read(reader).Red);
        Assert.Equal((byte)7, Read(reader).Green);
    }

    [Fact]
    public void A_flags_row_keeps_every_bit_of_an_unsigned_32_bit_value()
    {
        var reader = new FakeRecordReader();
        Light(reader).Scalars["LIGH\\Flags"] = "4294967295";
        Assert.Equal(uint.MaxValue, Read(reader).Flags);
    }

    [Fact]
    public void A_row_that_throws_a_Radicle_error_reads_as_its_default_and_the_other_rows_still_read()
    {
        var reader = new FakeRecordReader();
        var light = Light(reader);
        light.Scalars["LIGH\\Radius"] = "300";
        light.Scalars["LIGH\\FOV"] = "60";
        var row = LightRows.Read(path => path == "LIGH\\FOV" ? throw new RadicleException(default, "bad width") : reader.Scalar(Id, path), _ => false);
        Assert.Equal(0f, row.Fov);
        Assert.Equal(300u, row.Radius);
    }

    [Fact]
    public void A_header_flag_true_sets_RandomAnimStart_from_the_LIGH_RandomAnimStart_path()
    {
        var reader = new FakeRecordReader();
        Light(reader);
        Assert.True(LightRows.Read(path => reader.Scalar(Id, path), path => path == "LIGH\\RandomAnimStart").RandomAnimStart);
    }

    [Fact]
    public void A_header_flag_false_leaves_RandomAnimStart_false()
    {
        var reader = new FakeRecordReader();
        Light(reader);
        Assert.False(LightRows.Read(path => reader.Scalar(Id, path), _ => false).RandomAnimStart);
    }

    [Fact]
    public void A_header_flag_getter_that_throws_a_Radicle_error_reads_RandomAnimStart_as_false_and_the_rows_still_read()
    {
        var reader = new FakeRecordReader();
        Light(reader).Scalars["LIGH\\Radius"] = "300";
        var row = LightRows.Read(path => reader.Scalar(Id, path), _ => throw new RadicleException(default, "bad flag"));
        Assert.False(row.RandomAnimStart);
        Assert.Equal(300u, row.Radius);
    }

    [Fact]
    public void Only_a_Radicle_error_is_swallowed()
    {
        Assert.Throws<InvalidOperationException>(() => LightRows.Read(_ => throw new InvalidOperationException("not a row failure"), _ => false));
    }
}

public sealed class LinkedRefActivationTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static ActivationTarget Lever(string key = "000800:A.esp") => new(key, "000801:A.esp", "Activator", None);

    private static ActivatorOpener Opener(bool scripted, string[] links, List<string> activated, Func<string, bool>? accepts = null) =>
        LinkedRefActivation.Opener(_ => scripted, _ => links, (_, link) => { activated.Add(link); return accepts?.Invoke(link) ?? true; });

    [Fact]
    public void An_unscripted_lever_activates_each_linked_reference_and_reports_the_activation_opened()
    {
        var activated = new List<string>();

        Assert.True(Opener(false, ["000A01:A.esp", "000A02:A.esp"], activated).Open(Lever()));
        Assert.Equal(["000A01:A.esp", "000A02:A.esp"], activated);
    }

    [Fact]
    public void A_scripted_lever_is_left_to_its_own_script_so_the_link_is_not_activated_twice()
    {
        var activated = new List<string>();

        Assert.False(Opener(true, ["000A01:A.esp"], activated).Open(Lever()));
        Assert.Empty(activated);
    }

    [Fact]
    public void A_scripted_lever_does_not_read_its_links_at_all()
    {
        var activated = new List<string>();
        var linksRead = 0;
        var opener = LinkedRefActivation.Opener(
            _ => true,
            _ => { linksRead++; return ["000A01:A.esp"]; },
            (_, link) => { activated.Add(link); return true; });

        Assert.False(opener.Open(Lever()));
        Assert.Equal(0, linksRead);
        Assert.Empty(activated);
    }

    [Fact]
    public void A_lever_with_no_links_does_not_open_so_the_activator_keeps_no_default_action()
    {
        var activated = new List<string>();
        var result = new ActivatorActivation([Opener(false, [], activated)]).ActivateTarget(Lever());

        Assert.Equal(new ActivationResult(ActivationStatus.Handled, "no default action"), result);
        Assert.Empty(activated);
    }

    [Fact]
    public void A_self_link_and_a_repeated_link_are_activated_at_most_once()
    {
        var activated = new List<string>();

        Assert.True(Opener(false, ["000800:A.esp", "000A01:A.esp", "000a01:a.esp"], activated).Open(Lever()));
        Assert.Equal(["000A01:A.esp"], activated);
    }

    [Fact]
    public void A_self_link_is_skipped_whatever_its_case()
    {
        var activated = new List<string>();

        Assert.True(Opener(false, ["000800:a.ESP", "000A01:A.esp"], activated).Open(Lever()));
        Assert.Equal(["000A01:A.esp"], activated);
    }

    [Fact]
    public void Only_a_link_target_that_accepts_the_activation_counts_as_opened()
    {
        var activated = new List<string>();
        var opener = Opener(false, ["000A01:A.esp", "000A02:A.esp"], activated, link => link == "000A02:A.esp");

        Assert.True(opener.Open(Lever()));
        Assert.Equal(["000A01:A.esp", "000A02:A.esp"], activated);
        Assert.False(Opener(false, ["000A01:A.esp"], new List<string>(), _ => false).Open(Lever()));
    }

    [Fact]
    public void Every_link_is_still_activated_when_they_all_refuse()
    {
        var activated = new List<string>();
        var opener = Opener(false, ["000A01:A.esp", "000A02:A.esp"], activated, _ => false);

        Assert.False(opener.Open(Lever()));
        Assert.Equal(["000A01:A.esp", "000A02:A.esp"], activated);
    }

    [Fact]
    public void Forwarding_does_not_stop_at_the_first_link_that_accepts()
    {
        var activated = new List<string>();
        var opener = Opener(false, ["000A01:A.esp", "000A02:A.esp"], activated, link => link == "000A01:A.esp");

        Assert.True(opener.Open(Lever()));
        Assert.Equal(["000A01:A.esp", "000A02:A.esp"], activated);
    }

    [Fact]
    public void The_link_read_and_the_forward_both_carry_the_target_being_activated()
    {
        var lever = Lever();
        var activated = new List<string>();
        ActivationTarget? read = null;
        ActivationTarget? forwarded = null;
        var opener = LinkedRefActivation.Opener(
            _ => false,
            target => { read = target; return ["000A01:A.esp"]; },
            (target, link) => { forwarded = target; activated.Add(link); return true; });

        Assert.True(opener.Open(lever));
        Assert.Same(lever, read);
        Assert.Same(lever, forwarded);
    }

    [Fact]
    public void A_lever_with_a_link_is_handled_by_the_activator_handler_under_the_linked_ref_name()
    {
        var activated = new List<string>();
        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(new ActivatorActivation([Opener(false, ["000A01:A.esp"], activated)]));

        var result = dispatcher.Dispatch(Lever());

        Assert.Equal(new ActivationResult(ActivationStatus.Handled, "linked ref"), result);
        Assert.Equal(["000A01:A.esp"], activated);
    }

    [Fact]
    public void An_earlier_opener_that_opens_keeps_the_act_so_the_link_is_not_forwarded()
    {
        var activated = new List<string>();
        var handler = new ActivatorActivation([
            new ActivatorOpener("workbench", _ => true),
            Opener(false, ["000A01:A.esp"], activated)]);

        var result = handler.ActivateTarget(Lever());

        Assert.Equal(new ActivationResult(ActivationStatus.Handled, "workbench"), result);
        Assert.Empty(activated);
    }

    [Fact]
    public void ParentActivateOnly_blocks_direct_player_click_but_allows_delayed_parent_activation_chain()
    {
        const string consoleKey = "000100:Fallout4.esm";
        const string relayKey = "000200:Fallout4.esm";
        const string doorKey = "000300:Fallout4.esm";

        var graph = new ActivateParentGraph();
        graph.Register(relayKey, ActivateParentGraph.ParentActivateOnlyFlag, [(consoleKey, 0.5f)]);
        graph.Register(doorKey, ActivateParentGraph.ParentActivateOnlyFlag, [(relayKey, 1.0f)]);

        var queue = new DelayedActivationQueue();
        var opened = new List<string>();
        var scriptEvents = new List<string>();
        var dispatcher = new ActivationDispatcher(
            deliverScriptEvent: target => { scriptEvents.Add(target.RefKey); return true; },
            isBlocked: null,
            isParentActivateOnly: graph.IsParentActivateOnly,
            onActivated: target => queue.EnqueueFromParent(target.RefKey, graph));
        dispatcher.Register(new DelegateActivationHandler(_ => true, target =>
        {
            opened.Add(target.RefKey);
            return new ActivationResult(ActivationStatus.Handled, target.RefKey);
        }));

        var door = new ActivationTarget(doorKey, "000301:Fallout4.esm", "Door", None);
        var relay = new ActivationTarget(relayKey, "000201:Fallout4.esm", "Activator", None);
        var console = new ActivationTarget(consoleKey, "000101:Fallout4.esm", "Activator", None);

        var directDoor = dispatcher.Dispatch(door);
        Assert.Equal(ActivationStatus.Blocked, directDoor.Status);
        Assert.Empty(opened);
        Assert.Empty(scriptEvents);

        var consoleClick = dispatcher.Dispatch(console);
        Assert.Equal(ActivationStatus.Handled, consoleClick.Status);
        Assert.Equal([consoleKey], opened);
        Assert.Equal(1, queue.Pending);

        Assert.Empty(queue.Advance(0.4));
        var dueRelay = queue.Advance(0.2);
        Assert.Single(dueRelay);
        Assert.Equal(relayKey, dueRelay[0].ChildRefKey);

        var relayResult = dispatcher.Dispatch(relay, fromActivateParent: true);
        Assert.Equal(ActivationStatus.Handled, relayResult.Status);
        Assert.Equal([consoleKey, relayKey], opened);
        Assert.Equal(1, queue.Pending);

        Assert.Empty(queue.Advance(0.5));
        var dueDoor = queue.Advance(0.5);
        Assert.Single(dueDoor);
        Assert.Equal(doorKey, dueDoor[0].ChildRefKey);

        var doorResult = dispatcher.Dispatch(door, fromActivateParent: true);
        Assert.Equal(ActivationStatus.Handled, doorResult.Status);
        Assert.Equal([consoleKey, relayKey, doorKey], opened);

        graph.UnregisterChild(doorKey);
        Assert.False(graph.IsParentActivateOnly(doorKey));
        Assert.Empty(graph.ChildrenOf(relayKey));
    }

    [Fact]
    public void ActivateParent_cycle_and_self_loop_stop_without_requeueing_forever()
    {
        const string aKey = "000100:Fallout4.esm";
        const string bKey = "000200:Fallout4.esm";

        var graph = new ActivateParentGraph();
        graph.Register(bKey, ActivateParentGraph.ParentActivateOnlyFlag, [(aKey, 0.1f)]);
        graph.Register(aKey, null, [(bKey, 0.1f), (aKey, 0.1f)]);

        var queue = new DelayedActivationQueue();
        var fired = new List<string>();
        var dispatcher = new ActivationDispatcher(
            isParentActivateOnly: graph.IsParentActivateOnly,
            onActivatedChain: (target, visited, hop) => queue.EnqueueFromParent(target.RefKey, graph, null, visited, hop));
        dispatcher.Register(new DelegateActivationHandler(_ => true, target =>
        {
            fired.Add(target.RefKey);
            return new ActivationResult(ActivationStatus.Handled, target.RefKey);
        }));

        var targetA = new ActivationTarget(aKey, "000101:Fallout4.esm", "Activator", None);
        var targetB = new ActivationTarget(bKey, "000201:Fallout4.esm", "Activator", None);

        dispatcher.Dispatch(targetA);
        Assert.Equal([aKey], fired);
        Assert.Equal(1, queue.Pending);

        var due1 = queue.Advance(0.2);
        Assert.Single(due1);
        Assert.Equal(bKey, due1[0].ChildRefKey);
        dispatcher.Dispatch(targetB, fromActivateParent: true, visited: due1[0].Visited, hop: due1[0].Hop);

        Assert.Equal([aKey, bKey], fired);
        Assert.Equal(0, queue.Pending);
        Assert.Empty(queue.Advance(1.0));
    }

    [Fact]
    public void DelayedActivationQueue_caps_long_chains_at_MaxChainHops()
    {
        var graph = new ActivateParentGraph();
        for (var i = 0; i < 20; i++)
            graph.Register($"{i + 2:X6}:Fallout4.esm", null, [($"{i + 1:X6}:Fallout4.esm", 0.05f)]);

        var queue = new DelayedActivationQueue();
        var fired = 0;
        var dispatcher = new ActivationDispatcher(
            onActivatedChain: (target, visited, hop) => queue.EnqueueFromParent(target.RefKey, graph, null, visited, hop));
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ =>
        {
            fired++;
            return new ActivationResult(ActivationStatus.Handled);
        }));

        dispatcher.Dispatch(new ActivationTarget("000001:Fallout4.esm", "000099:Fallout4.esm", "Activator", None));
        while (queue.Pending > 0)
        {
            foreach (var due in queue.Advance(0.1))
                dispatcher.Dispatch(new ActivationTarget(due.ChildRefKey, "000099:Fallout4.esm", "Activator", None), fromActivateParent: true, visited: due.Visited, hop: due.Hop);
        }

        Assert.Equal(DelayedActivationQueue.MaxChainHops + 1, fired);
    }
}

public sealed class LiveActorPresentationTests
{
    private const string Actor = "000014:Fallout4.esm";
    private const string Idle = "000200:Fallout4.esm";

    private sealed class Rig
    {
        public List<string> Idles { get; } = new();
        public List<string> Animations { get; } = new();
        public HashSet<string> Clips { get; } = new(StringComparer.OrdinalIgnoreCase) { "Open", "wave" };
        public bool IdleResult { get; set; } = true;
        public ActorPresentationService Service { get; }

        public Rig() => Service = new ActorPresentationService(new LiveActorPresentation(
            (actor, idle) => { Idles.Add($"{actor} {idle}"); return IdleResult; },
            (key, name) => { Animations.Add($"{key} {name}"); return Clips.Contains(name); }));
    }

    [Fact]
    public void PlayIdlePassesThroughToTheIdleDelegateAndRecordsOnlyWhenItPlays()
    {
        var rig = new Rig();
        Assert.True(rig.Service.PlayIdleAnimation(Actor, Idle));
        Assert.Equal(Idle, rig.Service.GetState(Actor).IdleKey);
        rig.IdleResult = false;
        Assert.False(rig.Service.PlayIdleAnimation(Actor, "000300:Fallout4.esm"));
        Assert.Equal([$"{Actor} {Idle}", $"{Actor} 000300:Fallout4.esm"], rig.Idles);
        Assert.Equal(Idle, rig.Service.GetState(Actor).IdleKey);
    }

    [Fact]
    public void GamebryoAnimationPassesThroughToTheClipDelegateForwardsAndRefusesBackwards()
    {
        var rig = new Rig();
        Assert.True(rig.Service.PlayGamebryoAnimation(Actor, "Open"));
        Assert.False(rig.Service.PlayGamebryoAnimation(Actor, "Open", backwards: true));
        Assert.Equal([$"{Actor} Open"], rig.Animations);
        Assert.Equal(("Open", false), rig.Service.GetState(Actor).GamebryoAnimation);
    }

    [Fact]
    public void LookAtReachesTheLiveActorAndAClearPassesNoTarget()
    {
        var looks = new List<(string, string?)>();
        var service = new ActorPresentationService(new LiveActorPresentation(
            (_, _) => false, (_, _) => false,
            new LiveActorPresentationHooks(LookAt: (actor, target) => { looks.Add((actor, target)); return true; })));

        Assert.True(service.SetLookAtTarget(Actor, Idle, false));
        Assert.Equal((Idle, false), service.GetState(Actor).LookAt);
        Assert.True(service.ClearLookAtTarget(Actor));
        Assert.Null(service.GetState(Actor).LookAt);
        Assert.Equal([(Actor, (string?)Idle), (Actor, null)], looks);
    }

    [Fact]
    public void MethodsWithoutALiveSystemRefuseAndRecordNothing()
    {
        var rig = new Rig();
        Assert.False(rig.Service.SendAnimationEvent(Actor, "wave"));
        Assert.False(rig.Service.SetLookAtTarget(Actor, Idle, false));
        Assert.False(rig.Service.ClearLookAtTarget(Actor));
        Assert.False(rig.Service.SetHeadTrackingEnabled(Actor, false));
        Assert.False(rig.Service.SetExpressionOverride(Actor, 1, 0.5));
        Assert.False(rig.Service.ClearExpressionOverride(Actor));
        Assert.False(rig.Service.AttachHeadPart(Actor, Idle));
        Assert.False(rig.Service.UpdateBodyPreset(Actor, "{}"));
        var state = rig.Service.GetState(Actor);
        Assert.Null(state.LastAnimationEvent);
        Assert.Null(state.LookAt);
        Assert.True(state.HeadTrackingEnabled);
        Assert.Null(state.Expression);
        Assert.Empty(state.HeadParts);
        Assert.Null(state.BodyPresetJson);
        Assert.Empty(rig.Idles);
        Assert.Empty(rig.Animations);
    }

    [Fact]
    public void BackwardsAnimationHeadPartsAndBodyPresetDelegateToLiveHooks()
    {
        var calls = new List<string>();
        var service = new ActorPresentationService(new LiveActorPresentation(
            (_, _) => false,
            (_, _) => false,
            new LiveActorPresentationHooks(
                PlayAnimationDirected: (key, anim, back) => { calls.Add($"anim:{key}:{anim}:{back}"); return true; },
                AttachHeadPart: (key, part) => { calls.Add($"attach:{key}:{part}"); return true; },
                RemoveHeadPart: (key, part, extra) => { calls.Add($"remove:{key}:{part}:{extra}"); return true; },
                UpdateBodyPreset: (key, json) => { calls.Add($"preset:{key}:{json}"); return true; })));

        Assert.True(service.PlayGamebryoAnimation(Actor, "Open", backwards: true));
        Assert.Equal(("Open", true), service.GetState(Actor).GamebryoAnimation);
        Assert.True(service.AttachHeadPart(Actor, Idle));
        Assert.Contains(Idle, service.GetState(Actor).HeadParts);
        Assert.True(service.RemoveHeadPart(Actor, Idle));
        Assert.DoesNotContain(Idle, service.GetState(Actor).HeadParts);
        Assert.True(service.UpdateBodyPreset(Actor, "{\"thin\":0.5}"));
        Assert.Equal("{\"thin\":0.5}", service.GetState(Actor).BodyPresetJson);
        Assert.Equal([
            $"anim:{Actor}:Open:True",
            $"attach:{Actor}:{Idle}",
            $"remove:{Actor}:{Idle}:False",
            $"preset:{Actor}:{{\"thin\":0.5}}",
        ], calls);
    }

    [Fact]
    public void HeadPartReplacementSyncsSequenceAndForwardsRemoveExtraParts()
    {
        string? activeHair = null;
        var removed = new List<(string Part, bool Extra)>();
        var service = new ActorPresentationService(new LiveActorPresentation(
            (_, _) => false,
            (_, _) => false,
            new LiveActorPresentationHooks(
                AttachHeadPartReplacing: (_, part) =>
                {
                    if (string.Equals(part, "HairA", StringComparison.OrdinalIgnoreCase) || string.Equals(part, "HairB", StringComparison.OrdinalIgnoreCase))
                    {
                        var replaced = string.Equals(activeHair, part, StringComparison.OrdinalIgnoreCase) ? null : activeHair;
                        activeHair = part;
                        return (true, replaced);
                    }
                    return (true, null);
                },
                RemoveHeadPart: (_, part, extra) =>
                {
                    removed.Add((part, extra));
                    if (extra) activeHair = null;
                    return true;
                })));

        Assert.True(service.AttachHeadPart(Actor, "HairA"));
        Assert.True(service.AttachHeadPart(Actor, "HairB"));
        Assert.Equal(["HairB"], service.GetState(Actor).HeadParts);
        Assert.True(service.AttachHeadPart(Actor, "HairA"));
        Assert.Equal(["HairA"], service.GetState(Actor).HeadParts);
        Assert.Equal("HairA", activeHair);
        Assert.True(service.AttachHeadPart(Actor, "BrowA"));
        Assert.True(service.RemoveHeadPart(Actor, "HairA", removeExtraParts: true));
        Assert.Equal([("HairA", true)], removed);
        Assert.Empty(service.GetState(Actor).HeadParts);
        Assert.Null(activeHair);
    }
}

public sealed class LiveAudioVisualSinkTests
{
    private const string Modifier = "000100:Fallout4.esm";
    private const string Target = "000200:Fallout4.esm";

    private sealed class Rig
    {
        public ImageSpaceModifierBlender Blender { get; } = new();
        public FadeController? Fade { get; set; } = new();
        public HashSet<string> Radios { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Sounds { get; } = new();
        public LiveAudioVisualSink Sink { get; }
        public AudioVisualService Service { get; }

        public Rig()
        {
            Sink = new LiveAudioVisualSink(Blender, () => Fade,
                (sound, _) => { Sounds.Add(sound); return new AudioPlayHandle(7); },
                handle => handle.InstanceId == 7,
                (reference, on) => { if (on) Radios.Add(reference); else Radios.Remove(reference); },
                Radios.Contains);
            Service = new AudioVisualService(Sink);
        }
    }

    [Fact]
    public void TheCryoFreezeFadesToWhiteAndStaysWhiteThroughTheWakeUp()
    {
        var rig = new Rig();
        var fade = rig.Fade!;
        Assert.False(fade.White);

        Assert.True(rig.Service.TriggerScreenFade(true, false, 0, 10, true));
        fade.Tick(5);
        Assert.True(fade.White);
        Assert.Equal(0.5, fade.Alpha, 3);

        Assert.True(rig.Service.TriggerScreenFade(false, false, 2, 10, false));
        fade.Tick(2);
        Assert.True(fade.White);
        Assert.Equal(0.5, fade.Alpha, 3);
        fade.Tick(10);
        Assert.True(fade.IsClear);

        Assert.True(rig.Service.TriggerScreenFade(true, false, 3, 10, true));
        fade.Tick(13);
        Assert.True(fade.White);
        Assert.Equal(1, fade.Alpha, 3);

        Assert.True(rig.Service.TriggerScreenFade(false, true, 0, 1, false));
        Assert.False(fade.White);
    }

    [Fact]
    public void ImageSpaceCallsReachTheLiveBlender()
    {
        var rig = new Rig();
        Assert.True(rig.Service.ApplyImageSpaceModifier(Modifier, 0.5));
        Assert.Equal(0.5, rig.Blender.WeightOf(Modifier));
        Assert.True(rig.Service.RemoveImageSpaceModifier(Modifier));
        Assert.False(rig.Blender.IsActive(Modifier));

        Assert.True(rig.Service.ApplyImageSpaceModifier(Modifier, crossFadeSeconds: 2.0));
        Assert.Equal(Modifier, rig.Blender.CurrentCrossFade);
        Assert.True(rig.Service.RemoveCrossFadeImageSpaceModifiers(0.0));
        Assert.Null(rig.Blender.CurrentCrossFade);

        Assert.True(rig.Service.ApplyImageSpaceModifier(Modifier));
        Assert.True(rig.Service.PopImageSpaceModifier(Modifier, Target));
        Assert.False(rig.Blender.IsActive(Modifier));
        Assert.True(rig.Blender.IsActive(Target));
        Assert.True(rig.Service.PopImageSpaceModifier(Target, Modifier, 1.5));
        Assert.False(rig.Blender.IsActive(Target));
        Assert.Equal(Modifier, rig.Blender.CurrentCrossFade);
    }

    [Fact]
    public void RadioAndSoundCallsReachTheLiveCallbacks()
    {
        var rig = new Rig();
        Assert.True(rig.Service.SetRadioStationActive("000ABC:Fallout4.esm", true));
        Assert.Contains("000ABC:Fallout4.esm", rig.Radios);
        Assert.True(rig.Service.IsRadioStationActive("000ABC:Fallout4.esm"));
        Assert.True(rig.Service.SetRadioStationActive("000ABC:Fallout4.esm", false));
        Assert.Empty(rig.Radios);
        Assert.False(rig.Service.IsRadioStationActive("000ABC:Fallout4.esm"));

        var handle = rig.Service.PlaySound("000300:Fallout4.esm");
        Assert.Equal(7, handle.InstanceId);
        Assert.Equal(["000300:Fallout4.esm"], rig.Sounds);
        Assert.True(rig.Service.StopSound(handle));
    }

    [Fact]
    public void ScreenFadeDrivesTheLiveControllerAndRefusesWithoutOne()
    {
        var rig = new Rig();
        Assert.True(rig.Service.TriggerScreenFade(true, 1.0));
        Assert.True(rig.Fade!.IsBusy);
        rig.Fade.Tick(1.0);
        Assert.True(rig.Fade.IsBlack);
        Assert.Equal((true, 1.0, 0x000000FFu), rig.Service.LastScreenFade);

        rig.Fade = null;
        Assert.False(rig.Service.TriggerScreenFade(true, 1.0, 0xFFFFFFFFu));
        Assert.Equal((true, 1.0, 0x000000FFu), rig.Service.LastScreenFade);
    }

    [Fact]
    public void MusicIsRefusedBecauseNoLiveMusicSystemExists()
    {
        var rig = new Rig();
        Assert.False(rig.Service.SetMusicTypeActive("000400:Fallout4.esm", true));
        Assert.False(rig.Service.IsMusicTypeActive("000400:Fallout4.esm"));
    }
}

public class LoadOrderTests
{
    static readonly string[] Paths =
    {
        "C:/Games/Fallout 4/Data/Fallout4.esm",
        "C:/Games/Fallout 4/Data/DLCRobot.esm",
        "C:/Games/Fallout 4/Data/MyMod.esp",
        "C:/Games/Fallout 4/Data/Tiny.esl",
    };

    [Fact]
    public void Rows_follow_load_order_with_hex_indexes_and_file_names()
    {
        var rows = LoadOrderRows.Build(Paths, new string[0]);

        Assert.Equal(new[] { "00  Fallout4.esm", "01  DLCRobot.esm", "02  MyMod.esp", "03  Tiny.esl" }, rows.Select(r => r.Text));
        Assert.Equal(new[] { LoadOrderKind.Master, LoadOrderKind.Master, LoadOrderKind.Plugin, LoadOrderKind.Light }, rows.Select(r => r.Kind));
    }

    [Fact]
    public void Index_is_two_hex_digits()
    {
        var many = Enumerable.Range(0, 20).Select(i => $"D:/Data/P{i}.esp").ToArray();

        Assert.Equal("0A  P10.esp", LoadOrderRows.Build(many, new string[0])[10].Text);
        Assert.Equal("13  P19.esp", LoadOrderRows.Build(many, new string[0])[19].Text);
    }

    [Fact]
    public void Skipped_plugins_follow_the_loaded_ones_with_their_reason()
    {
        var rows = LoadOrderRows.Build(Paths, new[] { "Broken.esp: master Missing.esm is not loaded" });

        var skipped = rows[^1];
        Assert.Equal("--  Broken.esp (skipped)", skipped.Text);
        Assert.Equal("Broken.esp", skipped.FileName);
        Assert.Null(skipped.Index);
        Assert.Equal("master Missing.esm is not loaded", skipped.SkippedReason);
    }

    [Fact]
    public void A_plugin_radicle_skipped_is_listed_once_and_does_not_shift_indexes()
    {
        var rows = LoadOrderRows.Build(Paths, new[] { "MyMod.esp: bad header" });

        Assert.Equal(new[] { "00  Fallout4.esm", "01  DLCRobot.esm", "02  Tiny.esl", "--  MyMod.esp (skipped)" }, rows.Select(r => r.Text));
        Assert.Equal(new int?[] { 0, 1, 2, null }, rows.Select(r => r.Index));
        Assert.Equal("3 plugins, 1 skipped", new LoadOrderController(rows).Header);
    }

    [Fact]
    public void A_skipped_entry_without_a_colon_keeps_its_whole_text_as_the_name()
    {
        var rows = LoadOrderRows.Build(new string[0], new[] { "Odd.esp" });

        Assert.Equal("Odd.esp", rows[0].FileName);
        Assert.Equal(string.Empty, rows[0].SkippedReason);
    }

    [Fact]
    public void Kind_is_read_from_the_extension_ignoring_case()
    {
        Assert.Equal(LoadOrderKind.Master, LoadOrderRows.KindOf("A.ESM"));
        Assert.Equal(LoadOrderKind.Light, LoadOrderRows.KindOf("a.Esl"));
        Assert.Equal(LoadOrderKind.Plugin, LoadOrderRows.KindOf("a.esp"));
        Assert.Equal(LoadOrderKind.Plugin, LoadOrderRows.KindOf("a"));
    }

    [Fact]
    public void Esl_flag_makes_a_master_or_plugin_a_light_plugin()
    {
        var flags = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["Flagged.esp"] = true,
            ["Plain.esm"] = false,
        };

        var rows = LoadOrderRows.Build(new[] { "D:/Data/Flagged.esp", "D:/Data/Plain.esm" }, new string[0], flags);

        Assert.Equal(new[] { LoadOrderKind.Light, LoadOrderKind.Master }, rows.Select(r => r.Kind));
        Assert.Equal("Light plugin", LoadOrderRows.KindText(rows[0].Kind));
    }

    [Fact]
    public void Controller_header_counts_loaded_and_skipped()
    {
        var controller = new LoadOrderController(LoadOrderRows.Build(Paths, new[] { "Broken.esp: bad" }));

        Assert.Equal("4 plugins, 1 skipped", controller.Header);
        Assert.Equal("Load order", controller.Title);
    }

    [Fact]
    public void Controller_header_for_one_plugin_is_singular_and_for_none_says_so()
    {
        Assert.Equal("1 plugin", new LoadOrderController(LoadOrderRows.Build(Paths[..1], new string[0])).Header);
        Assert.Equal(LoadOrderController.EmptyText, new LoadOrderController(LoadOrderRows.Build(new string[0], new string[0])).Header);
    }

    [Fact]
    public void Detail_shows_the_selected_plugin_and_follows_the_cursor()
    {
        var controller = new LoadOrderController(LoadOrderRows.Build(Paths, new string[0]));

        Assert.Equal(new[] { "Fallout4.esm", "Master file", "Load order 00" }, controller.DetailLines.Select(l => l.Text));
        Assert.True(controller.Handle(MenuInputAction.Down));
        Assert.Equal("DLCRobot.esm", controller.DetailLines[0].Text);
    }

    [Fact]
    public void Detail_for_a_skipped_plugin_shows_why_it_did_not_load()
    {
        var controller = new LoadOrderController(LoadOrderRows.Build(new string[0], new[] { "Broken.esp: bad header" }));

        var last = controller.DetailLines[^1];
        Assert.Equal("bad header", last.Text);
        Assert.Equal(LineTone.Bad, last.Tone);
    }

    [Fact]
    public void Back_finishes_the_menu_unconfirmed_and_it_then_ignores_input()
    {
        var controller = new LoadOrderController(LoadOrderRows.Build(Paths, new string[0]));
        bool? finished = null;
        controller.Finished += confirmed => finished = confirmed;

        Assert.True(controller.Handle(MenuInputAction.Back));

        Assert.False(finished);
        Assert.True(controller.IsFinished);
        Assert.False(controller.Handle(MenuInputAction.Down));
    }

    [Fact]
    public void Pause_menu_lists_load_order_after_settings_only_when_available()
    {
        var model = new PauseFlowModel();
        Assert.DoesNotContain(model.Entries, e => e.Action == PauseAction.LoadOrder);

        model.LoadOrderAvailable = true;
        model.Refresh(true);

        var actions = model.Entries.Select(e => e.Action).ToList();
        Assert.Equal(actions.IndexOf(PauseAction.Settings) + 1, actions.IndexOf(PauseAction.LoadOrder));
    }

    [Fact]
    public void Pause_menu_activating_load_order_enters_its_state_and_back_returns_to_the_pause_list()
    {
        var model = new PauseFlowModel { LoadOrderAvailable = true };
        Assert.True(model.Open(true));
        Assert.True(model.Select(PauseAction.LoadOrder));

        var entry = model.Activate();

        Assert.Equal(PauseAction.LoadOrder, entry?.Action);
        Assert.Equal(PauseFlowState.LoadOrder, model.State);
        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Pause, model.State);
    }
}

public class ManifestCellPolicyTests
{
    private const string Scene = "cells/cell_0_0.tscn";

    [Theory]
    [InlineData(true, false, false, true, ManifestCellPolicy.Metadata.Fresh)]
    [InlineData(true, false, true, true, ManifestCellPolicy.Metadata.Previous)]
    [InlineData(true, true, false, false, ManifestCellPolicy.Metadata.Cleared)]
    [InlineData(true, true, true, true, ManifestCellPolicy.Metadata.Previous)]
    [InlineData(false, false, true, true, ManifestCellPolicy.Metadata.Fresh)]
    public void A_cell_keeps_or_drops_its_scene_and_metadata_by_how_it_was_read(bool preservePrevious, bool sourceReadFailed, bool sameCell, bool keepsScene, ManifestCellPolicy.Metadata metadata)
    {
        var decision = ManifestCellPolicy.Decide(Scene, preservePrevious, sourceReadFailed, sameCell);

        Assert.Equal(keepsScene ? Scene : null, decision.Scene);
        Assert.Equal(metadata, decision.Metadata);
    }

    [Theory]
    [InlineData("000801:Fallout4.esm", Scene, "000801:FALLOUT4.esm", Scene, true)]
    [InlineData("000801:Fallout4.esm", Scene, "000802:Fallout4.esm", Scene, false)]
    [InlineData("000801:Fallout4.esm", "cells/other.tscn", "000801:Fallout4.esm", Scene, false)]
    [InlineData("000801:Fallout4.esm", null, "000801:Fallout4.esm", Scene, false)]
    [InlineData("000801:Fallout4.esm", Scene, "000801:Fallout4.esm", null, false)]
    public void Same_cell_needs_matching_form_key_and_scene(string? oldKey, string? oldScene, string key, string? scene, bool expected) =>
        Assert.Equal(expected, ManifestCellPolicy.IsSameCell(oldKey, oldScene, key, scene));

    [Fact]
    public void Unreadable_cell_matching_prior_entry_keeps_land_and_ref_counts()
    {
        var decision = ManifestCellPolicy.Decide(Scene, preservePrevious: true, sourceReadFailed: true, sameCell: true);
        var counts = ManifestCellPolicy.PublishCounts(decision.Metadata, cellHasLand: false, cellRefCount: 0, previousHasLand: true, previousRefCount: 42);

        Assert.Equal(Scene, decision.Scene);
        Assert.True(counts.HasLand);
        Assert.Equal(42, counts.RefCount);
    }

    [Fact]
    public void Unreadable_cell_without_a_matching_prior_entry_clears_land_refcount_and_scene()
    {
        var decision = ManifestCellPolicy.Decide(Scene, preservePrevious: true, sourceReadFailed: true, sameCell: false);
        var counts = ManifestCellPolicy.PublishCounts(decision.Metadata, cellHasLand: true, cellRefCount: 19, previousHasLand: true, previousRefCount: 99);

        Assert.Null(decision.Scene);
        Assert.False(counts.HasLand);
        Assert.Equal(0, counts.RefCount);
    }

    [Fact]
    public void Uncompiled_cell_without_a_prior_entry_keeps_its_land_and_ref_counts()
    {
        var decision = ManifestCellPolicy.Decide(Scene, preservePrevious: true, sourceReadFailed: false, sameCell: false);
        var counts = ManifestCellPolicy.PublishCounts(decision.Metadata, cellHasLand: true, cellRefCount: 19, previousHasLand: null, previousRefCount: null);

        Assert.Equal(Scene, decision.Scene);
        Assert.True(counts.HasLand);
        Assert.Equal(19, counts.RefCount);
    }

    [Fact]
    public void Resolve_keeps_previous_scene_and_counts_for_an_unchanged_uncompiled_cell()
    {
        var old = new JObject { ["formKey"] = "A:1", ["scene"] = Scene, ["hasLand"] = true, ["refCount"] = 7 };

        var published = ManifestCellPolicy.Resolve(old, "a:1", Scene, preservePrevious: true, sourceReadFailed: false, hasLand: false, refCount: 0);

        Assert.True(published.SameCell);
        Assert.Equal(Scene, published.Scene);
        Assert.True(published.Counts.HasLand);
        Assert.Equal(7, published.Counts.RefCount);
    }

    [Fact]
    public void Uncompiled_cell_with_a_different_form_key_clears_the_old_scene()
    {
        var old = new JObject { ["formKey"] = "A:1", ["scene"] = Scene, ["hasLand"] = true, ["refCount"] = 7 };

        var published = ManifestCellPolicy.Resolve(old, "A:2", Scene, preservePrevious: true, sourceReadFailed: false, hasLand: true, refCount: 0);

        Assert.Null(published.Scene);
        Assert.False(published.Counts.HasLand);
        Assert.Equal(0, published.Counts.RefCount);
    }

    [Fact]
    public void Unreadable_cell_with_a_different_form_key_clears_the_scene()
    {
        var old = new JObject { ["formKey"] = "000802:Fallout4.esm", ["scene"] = "cells/cell_1_0.tscn", ["hasLand"] = true, ["refCount"] = 99 };
        var published = ManifestCellPolicy.Resolve(old, "000803:Fallout4.esm", "cells/cell_1_0.tscn", preservePrevious: true, sourceReadFailed: true, hasLand: true, refCount: 19);
        Assert.Null(published.Scene);
        Assert.False(published.Counts.HasLand);
        Assert.Equal(0, published.Counts.RefCount);
    }

    [Fact]
    public void Resolve_clears_scene_and_counts_when_the_source_read_failed()
    {
        var published = ManifestCellPolicy.Resolve(null, "A:1", Scene, preservePrevious: false, sourceReadFailed: true, hasLand: true, refCount: 5);

        Assert.False(published.SameCell);
        Assert.Null(published.Scene);
        Assert.False(published.Counts.HasLand);
        Assert.Equal(0, published.Counts.RefCount);
    }
}

public class MultiActivateTests
{
    private sealed class Listener : IMultiActivateListener
    {
        public bool Valid = true;
        public bool Aimed = true;
        public int? Choice;
        public bool IsValid() => Valid;
        public bool IsAimed() => Aimed;
        public void Chosen(int index) => Choice = index;
    }

    [Fact]
    public void ListenerReceivesOnlyTheFirstChoice()
    {
        var listener = new Listener();
        var controller = MultiActivateController.TryCreate(Four(), listener)!;
        Assert.True(controller.Handle(MenuInputAction.Right));
        Assert.Equal(1, listener.Choice);
        Assert.False(controller.Handle(MenuInputAction.Left));
        Assert.Equal(1, listener.Choice);
    }

    [Fact]
    public void InvalidListenerCannotCreateOrKeepsControllerOpen()
    {
        var listener = new Listener { Valid = false };
        Assert.Null(MultiActivateController.TryCreate(Four(), listener));
        listener.Valid = true;
        var controller = MultiActivateController.TryCreate(Four(), listener)!;
        listener.Valid = false;
        controller.Tick(0.1);
        Assert.True(controller.IsFinished);
        Assert.Null(listener.Choice);
    }

    static ActivationOption[] Four() => new[]
    {
        new ActivationOption("Talk"),
        new ActivationOption("Trade"),
        new ActivationOption("Order"),
        new ActivationOption("Move"),
    };

    static (MultiActivateController Ctrl, List<int> Chosen, State Flags) Make(IReadOnlyList<ActivationOption>? options = null)
    {
        var chosen = new List<int>();
        var flags = new State();
        var ctrl = MultiActivateController.TryCreate(options ?? Four(), () => flags.Valid, () => flags.Aimed, chosen.Add);
        Assert.NotNull(ctrl);
        return (ctrl!, chosen, flags);
    }

    sealed class State
    {
        public bool Valid { get; set; } = true;

        public bool Aimed { get; set; } = true;
    }

    [Theory]
    [InlineData(MenuInputAction.Down, 0)]
    [InlineData(MenuInputAction.Right, 1)]
    [InlineData(MenuInputAction.Left, 2)]
    [InlineData(MenuInputAction.Up, 3)]
    public void The_four_direction_inputs_choose_slots_zero_to_three_directly(MenuInputAction action, int index)
    {
        var (ctrl, chosen, _) = Make();

        ctrl.Handle(action);

        Assert.Equal(new[] { index }, chosen);
        Assert.True(ctrl.IsFinished);
        Assert.True(ctrl.IsConfirmed);
    }

    [Fact]
    public void Fewer_than_two_options_do_not_open_and_more_than_four_keep_the_first_four()
    {
        Assert.Null(MultiActivateController.TryCreate(new[] { new ActivationOption("Only") }, () => true, () => true, _ => { }));

        var five = Four().Append(new ActivationOption("Fifth")).ToArray();
        var (ctrl, _, _) = Make(five);

        Assert.Equal(4, ctrl.List.RowCount);
    }

    [Fact]
    public void An_invalid_target_or_missing_callback_does_not_open()
    {
        Assert.Null(MultiActivateController.TryCreate(Four(), () => false, () => true, _ => { }));
        Assert.Null(MultiActivateController.TryCreate(Four(), () => true, () => true, null));
        Assert.Null(MultiActivateController.TryCreate(null, () => true, () => true, _ => { }));
    }

    [Fact]
    public void Rows_show_their_slot_input_and_a_second_choice_after_closing_is_ignored()
    {
        var (ctrl, chosen, _) = Make();

        Assert.Equal(new[] { "Down: Talk", "Right: Trade", "Left: Order", "Up: Move" }, WorkshopTestHelpers.RowTexts(ctrl.List));

        ctrl.Handle(MenuInputAction.Down);
        Assert.False(ctrl.Handle(MenuInputAction.Right));

        Assert.Equal(new[] { 0 }, chosen);
    }

    [Fact]
    public void A_disabled_option_says_why_and_the_menu_stays_open_without_choosing()
    {
        var options = new[] { new ActivationOption("Talk"), new ActivationOption("Trade", false, "Not now.") };
        var (ctrl, chosen, _) = Make(options);

        ctrl.Handle(MenuInputAction.Right);

        Assert.Equal("Not now.", ctrl.Message);
        Assert.False(ctrl.IsFinished);
        Assert.Empty(chosen);
    }

    [Fact]
    public void Accept_chooses_the_focused_row_and_focus_starts_on_the_first_enabled_one()
    {
        var options = new[] { new ActivationOption("Talk", false), new ActivationOption("Trade") };
        var (ctrl, chosen, _) = Make(options);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { 1 }, chosen);
    }

    [Fact]
    public void A_mouse_click_on_a_row_chooses_it()
    {
        var (ctrl, chosen, _) = Make();

        ctrl.Rows.Activate(2);

        Assert.Equal(new[] { 2 }, chosen);
    }

    [Fact]
    public void Back_cancels_without_choosing()
    {
        var (ctrl, chosen, _) = Make();

        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
        Assert.False(ctrl.IsConfirmed);
        Assert.Empty(chosen);
    }

    [Fact]
    public void An_explicit_slot_overrides_list_order_when_unique_and_a_duplicate_falls_back_to_list_order()
    {
        var unique = new[] { new ActivationOption("Talk", Slot: 3), new ActivationOption("Trade", Slot: 2) };
        var (ctrl, chosen, _) = Make(unique);
        ctrl.Handle(MenuInputAction.Up);
        Assert.Equal(new[] { 0 }, chosen);

        var duplicate = new[] { new ActivationOption("Talk", Slot: 3), new ActivationOption("Trade", Slot: 3) };
        var (other, otherChosen, _) = Make(duplicate);
        other.Handle(MenuInputAction.Right);
        Assert.Equal(new[] { 1 }, otherChosen);
    }

    [Fact]
    public void Looking_away_for_half_a_second_closes_without_a_choice_and_looking_back_resets_the_timer()
    {
        var (ctrl, chosen, flags) = Make();

        flags.Aimed = false;
        ctrl.Tick(0.4);
        Assert.False(ctrl.IsFinished);
        flags.Aimed = true;
        ctrl.Tick(0.1);
        flags.Aimed = false;
        ctrl.Tick(0.4);
        Assert.False(ctrl.IsFinished);

        ctrl.Tick(0.1);

        Assert.True(ctrl.IsFinished);
        Assert.Empty(chosen);
    }

    [Fact]
    public void A_target_that_stops_being_valid_closes_the_menu()
    {
        var (ctrl, chosen, flags) = Make();

        flags.Valid = false;
        ctrl.Tick(0.01);

        Assert.True(ctrl.IsFinished);
        Assert.Empty(chosen);
    }

    [Fact]
    public void Replacing_options_keeps_focus_and_fewer_than_two_closes_the_menu()
    {
        var (ctrl, chosen, _) = Make();
        ctrl.Rows.Select(2);

        Assert.True(ctrl.SetOptions(new[] { new ActivationOption("A"), new ActivationOption("B"), new ActivationOption("C") }));
        Assert.Equal(2, ctrl.Rows.SelectedIndex);

        Assert.False(ctrl.SetOptions(new[] { new ActivationOption("A") }));

        Assert.True(ctrl.IsFinished);
        Assert.Empty(chosen);
    }

    [Fact]
    public void ConfirmSoundCanTickAndReenterWithoutChoosingTwice()
    {
        var (ctrl, chosen, _) = Make();
        ctrl.SoundRequested += sound =>
        {
            if (sound != "menu.confirm") return;
            ctrl.Tick(0.1);
            ctrl.Handle(MenuInputAction.Right);
        };

        ctrl.Handle(MenuInputAction.Down);

        Assert.Equal(new[] { 0 }, chosen);
        Assert.True(ctrl.IsConfirmed);
    }

    [Fact]
    public void The_callback_cannot_run_a_second_time_even_if_it_calls_back_into_the_menu()
    {
        var chosen = new List<int>();
        MultiActivateController? ctrl = null;
        ctrl = MultiActivateController.TryCreate(Four(), () => true, () => true, index =>
        {
            chosen.Add(index);
            ctrl!.Handle(MenuInputAction.Down);
        });

        ctrl!.Handle(MenuInputAction.Down);

        Assert.Single(chosen);
    }
}

public sealed class PapyrusServiceCompositionTests
{
    private const string Actor = "000014:Fallout4.esm";
    private const string Faction = "000200:Fallout4.esm";

    private sealed class Owner : ILiveFactionOwner
    {
        public int? Rank(string actor, string faction) => 3;
        public bool WriteRank(string actor, string faction, int rank) => true;
        public bool TryCrimeFaction(string actor, out string? faction) { faction = null; return false; }
        public bool SetCrimeFaction(string actor, string? faction) => true;
        public int CrimeGold(string faction, bool violent) => 0;
        public bool ModifyCrimeGold(string faction, int delta, bool violent) => false;
    }

    private sealed class Values : IWorldValueOwner
    {
        public List<(string Target, string? Activator, bool DefaultOnly)> Activated { get; } = new();
        public bool IsDoorLocked(string key) => false;
        public int GetLockLevel(string key) => 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => true;
        public double GetGlobalValue(string key) => 0;
        public bool SetGlobalValue(string key, double value) => true;
        public bool? ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly)
        {
            Activated.Add((targetRefKey, activatorRefKey, defaultProcessingOnly));
            return true;
        }
    }

    private sealed class Rig
    {
        public List<string> Spawned { get; } = new();
        public List<string> Idles { get; } = new();
        public List<string> Animations { get; } = new();
        public int SessionReads { get; private set; }
        public Values WorldValues { get; } = new();
        public ActorStateService SimulationActorState { get; } = new();
        public ActorRuntimeOverlay ActorOverlay { get; } = new();
        public IActorStateService ActorState { get; }
        public InventoryService Inventory { get; } = new();
        public AudioVisualService AudioVisual { get; } = new();
        public UiMenuService UiMenu { get; } = new();
        public PlayerControlLock Controls { get; } = new();
        public EngineServicesContainer Services { get; }

        public Rig()
        {
            ActorState = new LiveActorValueService(
                SimulationActorState,
                new ActorValueOverlay(),
                new ActiveMagicEffects(),
                (string _, string _, out string source) => { source = ""; return null; },
                new LiveActorHosts(Runtime: new LiveActorRuntime(ActorOverlay)));
            Services = PapyrusServiceComposition.Compose(
                _ => null, WorldValues, (anchor, form) => { Spawned.Add($"{anchor} {form}"); return "token"; },
                ActorState, Inventory, AudioVisual, UiMenu,
                (actor, idle) => { Idles.Add($"{actor} {idle}"); return false; },
                (key, name) => { Animations.Add($"{key} {name}"); return false; }, new Owner(),
                Controls, new FastTravelState(_ => null),
                () => { SessionReads++; return null; }, () => null, () => null);
        }
    }

    [Fact]
    public void EverySlotIsTheLiveImplementationNotTheInMemorySimulation()
    {
        var rig = new Rig();
        var services = rig.Services;

        Assert.IsType<WorldQueryService>(services.WorldQuery);
        Assert.Equal("token", services.WorldMutation.PlaceAtReference("000A00", "000B00:Base.esm", 1, false, false));
        Assert.Equal(["000A00 000B00:Base.esm"], rig.Spawned);

        Assert.False(services.ActorPresentation.PlayIdleAnimation(Actor, Faction));
        Assert.Equal([$"{Actor} {Faction}"], rig.Idles);
        Assert.Empty(rig.Animations);
        Assert.False(services.ActorPresentation.PlayGamebryoAnimation(Actor, "Open"));
        Assert.Equal([$"{Actor} Open"], rig.Animations);
        Assert.Equal([$"{Actor} {Faction}"], rig.Idles);

        Assert.Equal(3, services.Factions.GetFactionRank(Actor, Faction));

        Assert.IsType<LiveInputLayerService>(services.InputLayers);
        var layer = services.InputLayers.CreateLayer(InputLayerFlags.Movement, "composition");
        Assert.True(rig.Controls.MovementDisabled);
        Assert.True(services.InputLayers.ReleaseLayer(layer));

        Assert.IsType<LiveQuestSceneService>(services.QuestScenes);
        Assert.False(services.QuestScenes.IsQuestRunning("000300:Fallout4.esm"));
        Assert.Equal(1, rig.SessionReads);

        Assert.Same(rig.ActorState, services.ActorState);
        Assert.Same(rig.Inventory, services.Inventory);
        Assert.Same(rig.AudioVisual, services.AudioVisual);
        Assert.Same(rig.UiMenu, services.UiMenus);
    }

    [Fact]
    public void NoFavorAllowedBlocksFavorModeActivationInComposedServices()
    {
        const string Target = "000250:Fallout4.esm";
        var rig = new Rig();
        var services = rig.Services;

        Assert.True(services.WorldMutation.SetNoFavorAllowed(Target, true));
        rig.ActorState.SetActorDoingFavor(Actor, true, false);
        Assert.False(services.WorldMutation.ActivateReference(Target, Actor, false));
        Assert.False(services.WorldMutation.ActivateReference(Target, Actor, true));
        Assert.Empty(rig.WorldValues.Activated);

        Assert.True(services.WorldMutation.ActivateReference(Target, null, false));
        Assert.Single(rig.WorldValues.Activated);

        rig.ActorState.SetActorDoingFavor(Actor, false, false);
        Assert.True(services.WorldMutation.ActivateReference(Target, Actor, false));
        Assert.Equal(2, rig.WorldValues.Activated.Count);

        rig.ActorState.SetActorDoingFavor(Actor, true, false);
        Assert.True(services.WorldMutation.SetNoFavorAllowed(Target, false));
        Assert.True(services.WorldMutation.ActivateReference(Target, Actor, false));
        Assert.Equal(3, rig.WorldValues.Activated.Count);
    }
}

public class PendingSceneLeaseTests
{
    [Fact]
    public void An_adopted_destination_leaves_nothing_to_release()
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(7);
        lease.Adopted();

        Assert.False(lease.IsArmed);
        Assert.False(lease.ChangeInFlight);
        Assert.Equal(0UL, lease.PendingId);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
    }

    [Fact]
    public void A_superseded_destination_is_freed_once_the_handoff_settles()
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(7);
        lease.Settled();

        Assert.Equal(PendingSceneVerdict.Free, lease.ReleaseOrphan(true, false));
        Assert.False(lease.IsArmed);
        Assert.False(lease.ChangeInFlight);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
    }

    [Fact]
    public void An_unrelated_scene_change_does_not_release_a_destination_still_in_flight()
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(7);

        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, true));
        Assert.True(lease.IsArmed);
        Assert.True(lease.ChangeInFlight);

        lease.Settled();

        Assert.Equal(PendingSceneVerdict.Free, lease.ReleaseOrphan(true, false));
    }

    [Fact]
    public void Settling_after_the_engine_installed_the_destination_releases_nothing()
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(7);
        lease.Adopted();
        lease.Settled();

        Assert.False(lease.IsArmed);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
    }

    [Fact]
    public void Leaving_the_tree_during_the_handoff_does_not_take_the_destination_from_the_engine()
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(7);

        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOnExit(true, false));
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOnExit(true, true));
        Assert.True(lease.IsArmed);
    }

    [Fact]
    public void Leaving_the_tree_after_an_aborted_change_frees_the_orphan()
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(7);
        lease.Settled();

        Assert.Equal(PendingSceneVerdict.Free, lease.ReleaseOnExit(true, false));
        Assert.False(lease.IsArmed);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOnExit(true, false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void A_destination_the_engine_freed_or_already_parented_only_clears_the_lease(bool instanceValid, bool insideTree)
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(7);
        lease.Settled();

        Assert.Equal(PendingSceneVerdict.Forget, lease.ReleaseOrphan(instanceValid, insideTree));
        Assert.False(lease.IsArmed);
    }

    [Fact]
    public void A_retry_after_releasing_an_orphan_tracks_only_the_new_destination()
    {
        var lease = new PendingSceneLease();

        lease.HandToEngine(4);
        lease.Settled();
        Assert.Equal(PendingSceneVerdict.Free, lease.ReleaseOrphan(true, false));

        lease.HandToEngine(9);

        Assert.Equal(9UL, lease.PendingId);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
        Assert.Equal(9UL, lease.PendingId);

        lease.Adopted();

        Assert.False(lease.IsArmed);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
    }

    [Fact]
    public void An_untracked_lease_never_releases_anything()
    {
        var lease = new PendingSceneLease();

        Assert.False(lease.IsArmed);
        Assert.False(lease.ChangeInFlight);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOnExit(true, false));

        lease.HandToEngine(0);

        Assert.False(lease.IsArmed);
        Assert.Equal(PendingSceneVerdict.None, lease.ReleaseOrphan(true, false));
    }
}

public sealed class PlayPathGatesTests
{
    [Theory]
    [InlineData(true, true, false, Placement.Place)]
    [InlineData(false, true, true, Placement.NeverResident)]
    [InlineData(false, true, false, Placement.Wait)]
    [InlineData(true, false, false, Placement.Wait)]
    [InlineData(false, false, false, Placement.Wait)]
    [InlineData(true, false, true, Placement.NoFloor)]
    [InlineData(false, false, true, Placement.NeverResident)]
    public void PlacementRequiresAResidentStartCellAndFloor(bool startCellResident, bool floorHit, bool timedOut, Placement expected) =>
        Assert.Equal(expected, PlacementGate.Decide(startCellResident, floorHit, timedOut));

    [Fact]
    public void TheTwoPlacementTimeoutsNameDifferentCauses()
    {
        Assert.NotEqual(PlacementGate.Reason(Placement.NoFloor), PlacementGate.Reason(Placement.NeverResident));
        Assert.Equal("", PlacementGate.Reason(Placement.Place));
        Assert.Equal("", PlacementGate.Reason(Placement.Wait));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void FallRecoveryNeedsTheStartCellAndAFloorHit(bool resident, bool floor)
    {
        Assert.Equal(resident && floor, PlacementGate.CanRecoverFall(resident, floor));
    }

    [Theory]
    [InlineData(true, true, 0, 30, 0, 5, ArrivalDecision.Place)]
    [InlineData(false, false, 0, 30, 0, 5, ArrivalDecision.Wait)]
    [InlineData(false, false, 30, 30, 0, 5, ArrivalDecision.GiveUp)]
    [InlineData(true, false, 0, 30, 5, 5, ArrivalDecision.GiveUp)]
    [InlineData(true, false, 0, 30, 4, 5, ArrivalDecision.Wait)]
    [InlineData(false, true, 0, 30, 0, 5, ArrivalDecision.Wait)]
    public void AnArrivalGivesUpOnlyAtTheFrameBudgetOrAfterWaitingForTheGround(
        bool cellResident, bool groundFound, int waitedFrames, int maxFrames, int residentFrames, int groundFrames,
        ArrivalDecision expected) =>
        Assert.Equal(expected, ArrivalGate.Decide(cellResident, groundFound, waitedFrames, maxFrames, residentFrames, groundFrames));

    [Theory]
    [InlineData(ArrivalDecision.Place, true, true, false, true)]
    [InlineData(ArrivalDecision.Place, true, false, true, true)]
    [InlineData(ArrivalDecision.Place, true, false, false, false)]
    [InlineData(ArrivalDecision.GiveUp, true, true, false, true)]
    [InlineData(ArrivalDecision.GiveUp, true, false, true, true)]
    [InlineData(ArrivalDecision.GiveUp, true, false, false, false)]
    [InlineData(ArrivalDecision.GiveUp, false, true, true, false)]
    [InlineData(ArrivalDecision.Wait, true, true, true, false)]
    public void APlayerIsReleasedOnlyWithAResidentCellAndStandableFloor(ArrivalDecision decision, bool resident, bool landingGround, bool anchorGround, bool expected) =>
        Assert.Equal(expected, ArrivalGate.ShouldReleasePlayer(decision, resident, landingGround, anchorGround));

    [Theory]
    [InlineData(ArrivalDecision.GiveUp, true, false, false)]
    [InlineData(ArrivalDecision.Place, true, false, false)]
    public void AFailedExteriorLandingWithoutFloorStaysDisabledUntilAnchorRecovery(ArrivalDecision decision, bool resident, bool landingGround, bool anchorGround) =>
        Assert.False(ArrivalGate.ShouldReleasePlayer(decision, resident, landingGround, anchorGround));

    [Theory]
    [InlineData(false, false, StartGate.Proceed, StartupStep.Finish)]
    [InlineData(false, false, StartGate.ProceedLimited, StartupStep.FinishLimited)]
    [InlineData(false, false, StartGate.TimedOut, StartupStep.Fail)]
    [InlineData(false, false, StartGate.Wait, StartupStep.Wait)]
    [InlineData(true, false, StartGate.Proceed, StartupStep.Wait)]
    [InlineData(false, true, StartGate.ProceedLimited, StartupStep.Wait)]
    public void AStartupStepRunsOnceAndOnlyWhenItsGateProceeds(bool finished, bool failed, StartGate gate, StartupStep expected) =>
        Assert.Equal(expected, StartupSequence.Next(finished, failed, gate));

    [Fact]
    public void TimedOutInitializationCanOnlyContinueInLimitedMode()
    {
        var outcome = new StartupOutcome();
        Assert.Equal(StartGate.TimedOut, PapyrusStartGate.Decide(outcome.State, true));
        Assert.True(outcome.Fail(new TimeoutException()));
        Assert.False(outcome.Complete());
        var gate = PapyrusStartGate.Decide(outcome.State, true);
        Assert.Equal(StartupStep.FinishLimited, StartupSequence.Next(false, false, gate));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public void ThePlayerRunsOnlyAfterAFinishedStartupAndAnAppliedSpawn(bool finished, bool hasSpawn, bool expected) =>
        Assert.Equal(expected, StartupSequence.PlayerRuns(finished, hasSpawn));
}

public sealed class ReachVerdictTests
{
    [Fact]
    public void A_leg_that_reached_its_goal_without_stalls_passes() =>
        Assert.Null(ReachVerdict.LegFailure(ReachVerdict.Reached, 0));

    [Fact]
    public void A_leg_that_reached_its_goal_only_by_teleporting_past_stalls_fails() =>
        Assert.Contains("2 stall", ReachVerdict.LegFailure(ReachVerdict.Reached, 2));

    [Theory]
    [InlineData("FELL")]
    [InlineData("GAVE UP")]
    [InlineData("TIMEOUT")]
    [InlineData(ReachVerdict.NoGoal)]
    public void Any_other_leg_result_fails_and_names_the_outcome(string result) =>
        Assert.Equal(result, ReachVerdict.LegFailure(result, 0));

    [Theory]
    [InlineData(true, 0, 0)]
    [InlineData(true, 1, 1)]
    [InlineData(true, 7, 1)]
    [InlineData(false, 0, 2)]
    [InlineData(false, 3, 2)]
    public void The_exit_code_is_0_for_a_clean_run_1_for_failures_and_2_when_nothing_was_measured(bool compiled, int failures, int expected) =>
        Assert.Equal(expected, ReachVerdict.ExitCode(compiled, failures));
}

public class RecordQuestLogTests
{
    static QuestStageLog Log(int stage, bool done, string? text) => new(stage, done, text);

    static QuestSnapshot Snap(string id, string? name, bool completed, int stage, params QuestStageLog[] logs) =>
        new(id, name, completed, stage, logs);

    [Fact]
    public void Empty_input_gives_an_empty_model()
    {
        var model = RecordQuestLog.Build(System.Array.Empty<QuestSnapshot>());
        model.SetStatusFilter(QuestStatusFilter.All);
        Assert.Empty(model.Quests.Visible);
    }

    [Fact]
    public void Unnamed_quests_are_dropped()
    {
        var model = RecordQuestLog.Build(new[]
        {
            Snap("a", null, false, 10, Log(10, true, "text")),
            Snap("b", "  ", false, 10, Log(10, true, "text")),
            Snap("c", "Kept", false, 10, Log(10, true, "text")),
        });
        Assert.Equal(new[] { "c" }, model.Quests.Visible.Select(q => q.Id).ToArray());
    }

    [Fact]
    public void Quests_without_any_log_text_are_dropped()
    {
        var model = RecordQuestLog.Build(new[]
        {
            Snap("a", "No logs", false, 10),
            Snap("b", "Blank log", false, 10, Log(10, true, " ")),
            Snap("c", "Future log", false, 10, Log(20, false, "not yet")),
        });
        model.SetStatusFilter(QuestStatusFilter.All);
        Assert.Empty(model.Quests.Visible);
    }

    [Fact]
    public void Description_is_the_highest_done_or_current_stage_with_text()
    {
        var logs = new[] { Log(10, true, "first"), Log(20, true, "second"), Log(30, false, "future"), Log(25, true, null) };
        Assert.Equal("second", RecordQuestLog.CurrentLog(25, logs));
        Assert.Equal("future", RecordQuestLog.CurrentLog(30, logs));
        Assert.Null(RecordQuestLog.CurrentLog(5, new[] { Log(10, false, "later") }));
    }

    [Fact]
    public void Running_and_completed_quests_split_across_the_status_filter()
    {
        var model = RecordQuestLog.Build(new[]
        {
            Snap("run", "Running", false, 10, Log(10, true, "go")),
            Snap("done", "Finished", true, 200, Log(200, true, "over")),
        });
        Assert.Equal(new[] { "run" }, model.Quests.Visible.Select(q => q.Id).ToArray());
        model.SetStatusFilter(QuestStatusFilter.Completed);
        Assert.Equal(new[] { "done" }, model.Quests.Visible.Select(q => q.Id).ToArray());
        model.SetStatusFilter(QuestStatusFilter.All);
        Assert.Equal(2, model.Quests.Visible.Count);
    }

    [Fact]
    public void Entry_carries_name_group_description_and_no_objectives()
    {
        var model = RecordQuestLog.Build(new[] { Snap("q", "Find Shaun", false, 40, Log(40, true, "Head south")) });
        var quest = Assert.Single(model.Quests.Visible);
        Assert.Equal("Find Shaun", quest.Name);
        Assert.Equal("Quests", quest.Group);
        Assert.Equal("Head south", quest.Description);
        Assert.Empty(quest.Objectives);
        Assert.Equal(40, quest.Recent);
    }

    [Fact]
    public void Running_quests_show_only_displayed_objectives_with_runtime_completion()
    {
        var known = new[] { new QuestObjective("10", "Find the door"), new QuestObjective("20", "Open it", Optional: true), new QuestObjective("30", "Leave") };
        var objectives = RecordQuestLog.RunningObjectives(known, index => index is 10 or 20, index => index == 10);
        Assert.Equal(new[] { "10", "20" }, objectives.Select(o => o.Id).ToArray());
        Assert.True(objectives[0].Completed);
        Assert.False(objectives[1].Completed);
        Assert.True(objectives[1].Optional);
        var snapshot = new QuestSnapshot("q", "Find Shaun", false, 40, new[] { Log(40, true, "Head south") }, objectives, true);
        Assert.Equal(objectives, RecordQuestLog.VisibleObjectives(snapshot));
        var model = RecordQuestLog.Build(new[] { snapshot });
        var quest = Assert.Single(model.Quests.Visible);
        Assert.Equal(objectives, quest.Objectives);
        Assert.Equal("q", model.TrackedId);
        Assert.Equal("quest:q", model.CurrentKey);
    }

    [Fact]
    public void Active_running_quests_show_displayed_objectives_even_without_stage_logs()
    {
        var objectives = new[]
        {
            new QuestObjective("10", "Talk to Codsworth", Completed: false),
            new QuestObjective("20", "Search the neighborhood", Completed: true),
        };
        var snapshot = new QuestSnapshot("q-active", "Out of Time", Completed: false, Stage: 10,
            Logs: System.Array.Empty<QuestStageLog>(), Objectives: objectives, Active: true);

        var model = RecordQuestLog.Build(new[] { snapshot });
        var quest = Assert.Single(model.Quests.Visible);
        Assert.Equal("q-active", quest.Id);
        Assert.False(quest.Completed);
        Assert.Equal(2, quest.Objectives.Count);
        Assert.Equal("Talk to Codsworth", quest.Objectives[0].Text);
        Assert.False(quest.Objectives[0].Completed);
        Assert.Equal("Search the neighborhood", quest.Objectives[1].Text);
        Assert.True(quest.Objectives[1].Completed);
    }

    [Fact]
    public void Leveled_lock_scaling_caps_at_99_and_skips_impossible_locks()
    {
        var reader = System.Reflection.DispatchProxy.Create<OpenCommonwealth.Services.Ui.Records.IRecordReader, LockSettingsProxy>();
        ((LockSettingsProxy)(object)reader).Settings = new Dictionary<string, string>
        {
            ["iLockLevelMaxEasy"] = "25", ["iLockLevelMaxAverage"] = "50", ["iLockLevelMaxHard"] = "75", ["iLockLevelMaxVeryHard"] = "100",
            ["iLockLevelMaxBarred"] = "251", ["iLockLevelMaxChained"] = "252", ["iLockLevelMaxTerminal"] = "253", ["iLockLevelMaxInaccessible"] = "254",
            ["iLockLevelMaxImpossible"] = "255", ["fLeveledLockMult"] = "3.0",
        };
        var rules = OpenCommonwealth.Services.Ui.Lockpick.LockLevelRules.Read(reader);
        Assert.NotNull(rules);
        Assert.Equal(99, rules.Effective(5, leveled: true, () => 50));
        Assert.Equal(255, rules.Effective(255, leveled: true, () => 50));
        Assert.Equal(5, rules.Effective(5, leveled: false, () => 50));
    }

    public class LockSettingsProxy : System.Reflection.DispatchProxy
    {
        internal Dictionary<string, string> Settings = new();

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(OpenCommonwealth.Services.Ui.Records.IRecordReader.FindEditorId) => Settings.ContainsKey((string)args![0]!) ? args[0] : null,
            nameof(OpenCommonwealth.Services.Ui.Records.IRecordReader.Scalar) => Settings.GetValueOrDefault((string)args![0]!),
            "get_FailureCount" => 0L,
            _ => null,
        };
    }

    [Fact]
    public void Completed_snapshots_expose_objectives_marked_done()
    {
        var objectives = new[] { new QuestObjective("10", "Find the door"), new QuestObjective("20", "Open it", Optional: true) };
        var visible = RecordQuestLog.VisibleObjectives(new QuestSnapshot("q", "Find Shaun", true, 200, new[] { Log(200, true, "Done") }, objectives, true));
        Assert.Equal(new[] { "10", "20" }, visible.Select(o => o.Id).ToArray());
        Assert.All(visible, o => Assert.True(o.Completed));
        Assert.True(visible[1].Optional);
    }

    [Fact]
    public void Completed_quests_mark_their_objectives_completed()
    {
        var objectives = new[] { new QuestObjective("10", "Find the door"), new QuestObjective("20", "Open it", Optional: true) };
        var model = RecordQuestLog.Build(new[]
        {
            new QuestSnapshot("q", "Find Shaun", true, 200, new[] { Log(200, true, "Done") }, objectives, true),
        });
        model.SetStatusFilter(QuestStatusFilter.Completed);
        var quest = Assert.Single(model.Quests.Visible);
        Assert.All(quest.Objectives, o => Assert.True(o.Completed));
        Assert.True(quest.Objectives[1].Optional);
        Assert.Null(model.TrackedId);
    }

    [Fact]
    public void TrackedChanged_fires_on_track_and_untrack()
    {
        var model = RecordQuestLog.Build(new[]
        {
            Snap("a", "Alpha", false, 10, Log(10, true, "first")),
            Snap("b", "Beta", false, 20, Log(20, true, "second")),
        });
        var events = new System.Collections.Generic.List<QuestEvent>();
        model.TrackedChanged += events.Add;

        Assert.True(model.Select("quest:a"));
        model.TrackCurrent();
        model.TrackCurrent();

        Assert.Equal(new[] { new QuestEvent(QuestEventKind.Track, "a"), new QuestEvent(QuestEventKind.Untrack, "a") }, events);
    }

    [Fact]
    public void Build_tracks_the_first_active_quest_that_still_has_a_row()
    {
        var objectives = System.Array.Empty<QuestObjective>();
        var model = RecordQuestLog.Build(new[]
        {
            new QuestSnapshot("unnamed", null, false, 10, new[] { Log(10, true, "drop me") }, objectives, true),
            new QuestSnapshot("second", "Second", false, 20, new[] { Log(20, true, "go") }, objectives, true),
            new QuestSnapshot("third", "Third", false, 30, new[] { Log(30, true, "go") }, objectives, true),
        });
        Assert.Equal("second", model.TrackedId);
        Assert.Equal(DataPage.Quests, model.Page);
        Assert.Equal("quest:second", model.CurrentKey);
    }

    [Fact]
    public void Build_leaves_the_tracked_quest_unset_when_none_is_active()
    {
        var model = RecordQuestLog.Build(new[]
        {
            new QuestSnapshot("done", "Completed", true, 200, new[] { Log(200, true, "over") }, null, true),
            new QuestSnapshot("idle", "Inactive", false, 10, new[] { Log(10, true, "go") }, null, false),
        });
        Assert.Null(model.TrackedId);
        Assert.Equal(DataPage.Quests, model.Page);
    }
}

public sealed class AliasDisplaySlotTests
{
    [Fact]
    public void EachAliasPairsItsOwnForcedReferenceAndDisplayName()
    {
        string[] signatures =
        [
            "ALDN",
            "ALST", "ALFR", "ALED",
            "ALST", "ALDN", "ALED",
            "ALLS", "ALFR", "ALDN", "ALED", "ALFR",
            "ALST", "ALFR", "ALDN",
            "ALST", "ALDN", "ALDN", "ALED",
            "ALCS", "ALDN",
            "ALST", "ALFR", "ALDN",
        ];

        Assert.Equal(
            new (int?, int)[] { (null, 0), (1, 1), (2, 2), (null, 3), (3, 5) },
            RadicleRecordReader.AliasDisplaySlots(signatures));
    }
}

public sealed class QuestAliasRowTests
{
    private static Radicle.Interop.QuestStoredAlias Alias(uint? id, string? name, Radicle.Interop.FormKey? forced) =>
        new(Radicle.Interop.Native.QuestAliasKind.Reference, id, name is null ? null : Encoding.ASCII.GetBytes(name + "\0"), null, null, null,
            new Radicle.Interop.QuestStoredFill(true, forced is null ? Radicle.Interop.Native.QuestFillType.None : Radicle.Interop.Native.QuestFillType.SpecificReference, forced, null, null, 0, null, 0, 0, 0),
            [], []);

    [Fact]
    public void QuestAliasRowsParseNameForcedReferenceAndBounds()
    {
        Assert.Equal(
            new[]
            {
                new QuestAliasRef(7, "SpouseFemale", "000800:Test.esm"),
                new QuestAliasRef(9, "Player", null),
                new QuestAliasRef(11, "SpouseMale", null),
            },
            RadicleRecordReader.QuestAliasRows(
            [
                Alias(7, "SpouseFemale", new Radicle.Interop.FormKey("Test.esm", 0x800)),
                Alias(9, "Player", null),
                Alias(null, null, null),
                Alias(11, "SpouseMale", new Radicle.Interop.FormKey("Test.esm", 0)),
            ]));
    }

    [Fact]
    public void QuestAliasRowsRejectsNullAliases()
    {
        Assert.Throws<ArgumentNullException>(() => RadicleRecordReader.QuestAliasRows(null!));
    }
}

public sealed class RecordSourceConstructorTests
{
    private sealed class CountingSource : IRecordSource
    {
        public int Reads { get; private set; }

        public RadicleEnvironment Environment
        {
            get
            {
                Reads++;
                return null!;
            }
        }

        public StringTables Strings
        {
            get
            {
                Reads++;
                return null!;
            }
        }
    }

    private static readonly IRecordSource NoSource = null!;
    private static readonly IRecordReader NoReader = null!;
    private static readonly RadicleEnvironment NoEnvironment = null!;
    private static readonly StringTables NoStrings = null!;

    public static TheoryData<Func<object>> NullSource() => new()
    {
        () => new RadicleRecordReader(NoSource),
        () => new RadicleContainerRecords(NoSource, 1),
        () => new RadicleNpcInventoryRecords(NoSource, 1),
        () => new RadicleVendorRecords(NoSource),
        () => new RadicleVendorLookup(NoSource),
    };

    public static TheoryData<Func<object>> NullReader() => new()
    {
        () => new RadicleTerminalRecords(NoReader),
    };

    public static TheoryData<Func<object>> NullPair() => new()
    {
        () => new RadicleRecordReader(NoEnvironment, NoStrings),
        () => new RadicleContainerRecords(new RadicleRecordReader(NoEnvironment, NoStrings), 1),
        () => new RadicleNpcInventoryRecords(new RadicleRecordReader(NoEnvironment, NoStrings), 1),
        () => new RadicleVendorRecords(new RadicleRecordReader(NoEnvironment, NoStrings)),
        () => new RadicleTerminalRecords(new RadicleRecordReader(NoEnvironment, NoStrings)),
    };

    [Theory]
    [MemberData(nameof(NullSource))]
    public void A_null_record_source_is_rejected(Func<object> build)
    {
        Assert.Throws<ArgumentNullException>(build);
    }

    [Theory]
    [MemberData(nameof(NullReader))]
    public void A_null_record_reader_is_rejected(Func<object> build)
    {
        Assert.Throws<ArgumentNullException>(build);
    }

    [Fact]
    public void Readers_built_from_a_source_do_not_read_it_until_used()
    {
        var source = new CountingSource();
        _ = new RadicleRecordReader(source);
        _ = new RadicleContainerRecords(source, 1);
        _ = new RadicleNpcInventoryRecords(source, 1);
        _ = new RadicleVendorRecords(source);
        _ = new RadicleVendorLookup(source);
        Assert.Equal(0, source.Reads);
    }

    [Fact]
    public void A_reader_built_from_a_source_answers_an_unparsable_key_without_reading_the_environment()
    {
        var source = new CountingSource();
        var reader = new RadicleRecordReader(source);
        Assert.Null(reader.Signature("not a key"));
        Assert.Equal(0, source.Reads);
    }

    [Fact]
    public void ReferenceDisplayName_falls_back_to_inline_record_name_when_string_tables_are_absent()
    {
        using var file = PluginFile.Create("InlineName.esp");
        var baseKey = file.CreateRawRecord("CONT");
        file.SetSubrecordBytes(baseKey, "FULL", System.Text.Encoding.UTF8.GetBytes("Toolbox\0"));
        var cell = file.CreateInteriorCell("TestCell");
        var refrKey = file.CreateRawCellChild(cell, "REFR", persistent: false);
        var link = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(link, baseKey.LocalId);
        file.SetSubrecordBytes(refrKey, "NAME", link);
        var dir = Directory.CreateTempSubdirectory("garden-ref-name-");
        try
        {
            var path = Path.Combine(dir.FullName, "InlineName.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var env = RadicleEnvironment.Load([path]);
            var reader = new RadicleRecordReader(env);
            Assert.Equal("Toolbox", reader.ReferenceDisplayName(RecordKey.Format(refrKey)));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_terminal_with_an_unreadable_lock_is_not_opened_as_unlocked()
    {
        var reader = new FakeRecordReader();
        const string refKey = "000800:A.esp";
        const string baseKey = "000900:A.esp";
        reader.Add(refKey, "REFR").PlacedBase = baseKey;
        reader.Failing.Add(refKey);
        var records = new RadicleTerminalRecords(reader);
        Assert.Null(records.Placement(refKey));
    }
}

public sealed class RecordVocabularyTableTests
{
    private static readonly Dictionary<string, string> ExpectedClassNames = new()
    {
        ["AACT"] = "ActionRecord", ["ACHR"] = "PlacedNpc", ["ACTI"] = "Activator", ["ADDN"] = "AddonNode",
        ["AECH"] = "AudioEffectChain", ["ALCH"] = "Ingestible", ["AMDL"] = "AimModel", ["AMMO"] = "Ammunition",
        ["ANIO"] = "AnimatedObject", ["AORU"] = "AttractionRule", ["ARMA"] = "ArmorAddon", ["ARMO"] = "Armor",
        ["ARTO"] = "ArtObject", ["ASPC"] = "AcousticSpace", ["ASTP"] = "AssociationType", ["AVIF"] = "ActorValueInformation",
        ["BNDS"] = "BendableSpline", ["BOOK"] = "Book", ["BPTD"] = "BodyPartData", ["CAMS"] = "CameraShot",
        ["CELL"] = "Cell", ["CLAS"] = "Class", ["CLFM"] = "ColorRecord", ["CLMT"] = "Climate", ["CMPO"] = "Component",
        ["COBJ"] = "ConstructibleObject", ["COLL"] = "CollisionLayer", ["CONT"] = "Container", ["CPTH"] = "CameraPath",
        ["CSTY"] = "CombatStyle", ["DEBR"] = "Debris", ["DFOB"] = "DefaultObject", ["DIAL"] = "DialogTopic",
        ["DLBR"] = "DialogBranch", ["DLVW"] = "DialogView", ["DOBJ"] = "DefaultObjectManager", ["DOOR"] = "Door",
        ["DUAL"] = "DualCastData", ["ECZN"] = "EncounterZone", ["EFSH"] = "EffectShader", ["ENCH"] = "ObjectEffect",
        ["EQUP"] = "EquipType", ["EXPL"] = "Explosion", ["FACT"] = "Faction", ["FLOR"] = "Flora", ["FLST"] = "FormList",
        ["FSTP"] = "Footstep", ["FSTS"] = "FootstepSet", ["FURN"] = "Furniture", ["GDRY"] = "GodRays", ["GRAS"] = "Grass",
        ["HAZD"] = "Hazard", ["HDPT"] = "HeadPart", ["IDLE"] = "IdleAnimation", ["IDLM"] = "IdleMarker",
        ["IMAD"] = "ImageSpaceAdapter", ["IMGS"] = "ImageSpace", ["INFO"] = "DialogResponses", ["INGR"] = "Ingredient",
        ["INNR"] = "InstanceNamingRules", ["IPCT"] = "Impact", ["IPDS"] = "ImpactDataSet", ["KEYM"] = "Key",
        ["KSSM"] = "SoundKeywordMapping", ["KYWD"] = "Keyword", ["LAND"] = "Landscape", ["LAYR"] = "Layer",
        ["LCRT"] = "LocationReferenceType", ["LCTN"] = "Location", ["LENS"] = "LensFlare", ["LGTM"] = "LightingTemplate",
        ["LIGH"] = "Light", ["LSCR"] = "LoadScreen", ["LTEX"] = "LandscapeTexture", ["LVLI"] = "LeveledItem",
        ["LVLN"] = "LeveledNpc", ["MATO"] = "MaterialObject", ["MATT"] = "MaterialType", ["MESG"] = "Message",
        ["MGEF"] = "MagicEffect", ["MISC"] = "MiscItem", ["MOVT"] = "MovementType", ["MSTT"] = "MovableStatic",
        ["MSWP"] = "MaterialSwap", ["MUSC"] = "MusicType", ["MUST"] = "MusicTrack", ["NAVI"] = "NavigationMeshInfoMap",
        ["NAVM"] = "NavigationMesh", ["NOCM"] = "NavigationMeshObstacleManager", ["NOTE"] = "Holotape", ["NPC_"] = "Npc",
        ["OTFT"] = "Outfit", ["OVIS"] = "ObjectVisibilityManager", ["PACK"] = "Package", ["PARW"] = "PlacedArrow",
        ["PBAR"] = "PlacedBarrier", ["PBEA"] = "PlacedBeam", ["PCON"] = "PlacedCone", ["PERK"] = "Perk",
        ["PFLA"] = "PlacedFlame", ["PGRE"] = "PlacedTrap", ["PHZD"] = "PlacedHazard", ["PKIN"] = "PackIn",
        ["PMIS"] = "PlacedMissile", ["PROJ"] = "Projectile", ["QUST"] = "Quest", ["RACE"] = "Race",
        ["REFR"] = "PlacedObject", ["REGN"] = "Region", ["RELA"] = "Relationship", ["REVB"] = "ReverbParameters",
        ["RFCT"] = "VisualEffect", ["RFGP"] = "ReferenceGroup", ["SCCO"] = "SceneCollection", ["SCEN"] = "Scene",
        ["SCOL"] = "StaticCollection", ["SCSN"] = "AudioCategorySnapshot", ["SMBN"] = "StoryManagerBranchNode",
        ["SMEN"] = "StoryManagerEventNode", ["SMQN"] = "StoryManagerQuestNode", ["SNCT"] = "SoundCategory",
        ["SNDR"] = "SoundDescriptor", ["SOPM"] = "SoundOutputModel", ["SOUN"] = "SoundMarker", ["SPEL"] = "Spell",
        ["SPGD"] = "ShaderParticleGeometry", ["STAG"] = "AnimationSoundTagSet", ["STAT"] = "Static",
        ["TACT"] = "TalkingActivator", ["TERM"] = "Terminal", ["TREE"] = "Tree", ["TRNS"] = "Transform",
        ["TXST"] = "TextureSet", ["VTYP"] = "VoiceType", ["WATR"] = "Water", ["WEAP"] = "Weapon",
        ["WRLD"] = "Worldspace", ["WTHR"] = "Weather", ["ZOOM"] = "Zoom",
    };

    private static readonly HashSet<string> ExpectedNamed = new()
    {
        "AACT", "ACTI", "AVIF", "AMMO", "OMOD", "ARMO", "BOOK", "CELL", "CLAS", "CLFM", "CMPO", "CONT", "DIAL",
        "DOOR", "EXPL", "FACT", "FLST", "FURN", "HAZD", "HDPT", "NOTE", "ALCH", "INGR", "INNR", "KYWD", "LIGH",
        "LCTN", "MGEF", "MATT", "MESG", "MISC", "MSTT", "MOVT", "NPC_", "ENCH", "PERK", "PROJ", "QUST", "RACE",
        "RFGP", "SNCT", "SPEL", "STAT", "SCOL", "TACT", "TERM", "TREE", "WATR", "WEAP", "WRLD",
    };

    private static readonly string[] ExpectedTrapLike = { "PARW", "PBAR", "PBEA", "PCON", "PFLA", "PHZD", "PMIS", "PGRE" };

    private static readonly string[] ExpectedMarkerTypes =
    {
        "Cave", "City", "DiamondCity", "Encampment", "FactoryOrIndustrialSite", "GovtBuildingOrMonument",
        "MetroStation", "MilitaryBase", "NaturalLandmark", "OfficeOrCivicBuilding", "RuinsTown", "RuinsUrban",
        "Sanctuary", "Settlement", "SewerOrUtilityTunnels", "Vault", "Airfield", "BunkerHill", "Camper", "Car",
        "Church", "CountryClub", "CustomHouse", "DriveIn", "ElevatedHighway", "FaneuilHall", "Farm",
        "FillingStation", "Forested", "Goodneighbor", "Graveyard", "Hospital", "IndustrialDome",
        "IndustrialStacks", "Institute", "IrishPride", "Junkyard", "Observatory", "Pier", "PondOrLake", "Quarry",
        "RadioactiveArea", "RadioTower", "Salem", "School", "Shipwreck", "Submarine", "SwanPond", "SynthHead",
        "Town", "BrotherhoodofSteel", "BrownstoneTownhouse", "Bunker", "Castle", "Skyscraper", "Libertalia",
        "LowRiseBuilding", "Minutemen", "PoliceStation", "Prydwen", "RailroadFaction", "Railroad", "Satellite",
        "Sentinel", "USSConstitution", "MechanistLairRaidersettlementVassalsettlementPotentialVassalsettlement",
    };

    private static IEnumerable<string> EverySignature()
    {
        for (var a = 'A'; a <= 'Z'; a++)
            foreach (var b in "ABCDEFGHIJKLMNOPQRSTUVWXYZ")
                foreach (var c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ_")
                    foreach (var d in "ABCDEFGHIJKLMNOPQRSTUVWXYZ_")
                        yield return $"{a}{b}{c}{d}";
    }

    [Fact]
    public void EveryClassNameRowIsExported()
    {
        Assert.Equal(139, ExpectedClassNames.Count);
        foreach (var (signature, name) in ExpectedClassNames)
            Assert.Equal(name, RecordVocabulary.ClassName(signature));
    }

    [Theory]
    [InlineData("ZZZZ")]
    [InlineData("OMOD")]
    [InlineData("")]
    [InlineData("REF")]
    [InlineData("REFÉ")]
    public void ASignatureWithoutARowIsReturnedUnchanged(string signature)
    {
        Assert.Equal(signature, RecordVocabulary.ClassName(signature));
    }

    [Fact]
    public void NoSignatureOutsideTheExpectedTableHasAClassName()
    {
        foreach (var signature in EverySignature())
            if (!ExpectedClassNames.ContainsKey(signature))
                Assert.Equal(signature, RecordVocabulary.ClassName(signature));
    }

    [Fact]
    public void NamedAndTrapLikeTraitsMatchTheTablesTheEngineHeld()
    {
        Assert.Equal(50, ExpectedNamed.Count);
        Assert.Equal(8, ExpectedTrapLike.Length);
        foreach (var signature in EverySignature())
        {
            Assert.Equal(ExpectedNamed.Contains(signature), RecordVocabulary.IsNamed(signature));
            Assert.Equal(ExpectedTrapLike.Contains(signature), RecordVocabulary.IsTrapLike(signature));
        }
    }

    [Fact]
    public void APlacedSignatureIsAReferenceActorOrTrap()
    {
        foreach (var signature in new[] { "REFR", "ACHR" }.Concat(ExpectedTrapLike))
            Assert.True(RecordVocabulary.IsPlaced(signature), signature);
        Assert.False(RecordVocabulary.IsPlaced("STAT"));
        Assert.False(RecordVocabulary.IsPlaced("ZZZZ"));
        Assert.False(RecordVocabulary.IsPlaced(""));
    }

    [Theory]
    [InlineData(0, "Easy")]
    [InlineData(1, "Medium")]
    [InlineData(2, "Hard")]
    [InlineData(3, "VeryHard")]
    [InlineData(4, "4")]
    [InlineData(-1, "-1")]
    [InlineData(int.MinValue, "-2147483648")]
    [InlineData(int.MaxValue, "2147483647")]
    public void LevelNamesTheFourTiersAndEchoesOtherValues(int value, string expected)
    {
        Assert.Equal(expected, RecordVocabulary.Level(value));
    }

    [Theory]
    [InlineData(0u, "None")]
    [InlineData(1u, "Box")]
    [InlineData(2u, "Sphere")]
    [InlineData(3u, "Plane")]
    [InlineData(4u, "Line")]
    [InlineData(5u, "Ellipsoid")]
    [InlineData(6u, "6")]
    public void PrimitiveTypeNamesTheTableAndEchoesOutOfRange(uint value, string expected)
    {
        Assert.Equal(expected, RecordVocabulary.PrimitiveType(value));
    }

    [Fact]
    public void EveryMarkerTypeRowIsExportedAndTheRestEchoTheNumber()
    {
        Assert.Equal(66, ExpectedMarkerTypes.Length);
        for (var value = 0; value <= byte.MaxValue; value++)
            Assert.Equal(value < ExpectedMarkerTypes.Length ? ExpectedMarkerTypes[value] : value.ToString(), RecordVocabulary.MarkerType((byte)value));
    }

    [Fact]
    public void ScriptPropertyTypesNameTheMappedValuesAndEchoTheRest()
    {
        var expected = new Dictionary<byte, string>
        {
            [1] = "Object", [2] = "String", [3] = "Int", [4] = "Float", [5] = "Bool", [6] = "Variable", [7] = "Struct",
            [11] = "ArrayOfObject", [12] = "ArrayOfString", [13] = "ArrayOfInt", [14] = "ArrayOfFloat",
            [15] = "ArrayOfBool", [16] = "ArrayOfVariable", [17] = "ArrayOfStruct",
        };
        for (var value = 0; value <= byte.MaxValue; value++)
            Assert.Equal(expected.TryGetValue((byte)value, out var name) ? name : value.ToString(), RecordVocabulary.ScriptPropertyType((byte)value));
    }

    [Fact]
    public void ActivateParentFlagsNamesOnlyOne()
    {
        Assert.Equal("ParentActivateOnly", RecordVocabulary.ActivateParentFlags(1));
        for (var value = 0; value <= byte.MaxValue; value++)
            if (value != 1)
                Assert.Equal(value.ToString(), RecordVocabulary.ActivateParentFlags((byte)value));
    }
}

public class RetryLedgerTests
{
    private const string Skeleton = "meshes/actors/character/characterassets/skeleton.hkx";
    private const string RobotSkeleton = "meshes/actors/robot/characterassets/skeleton.hkx";
    private const string Idle = "meshes/actors/character/animations/idle.hkx";
    private const string Walk = "meshes/actors/character/animations/walk.hkx";
    private const string Fallout4 = @"C:\Games\Fallout 4";

    private static RetryLedger.RetryBatch Claimed(RetryLedger ledger, params string[] pending) =>
        Assert.IsType<RetryLedger.RetryBatch>(ledger.TryClaim(Skeleton, pending, () => Fallout4));

    [Fact]
    public void TheFirstRetryClaimsEveryPendingEntryWithTheInstallRoot()
    {
        var ledger = new RetryLedger(() => 0);
        var batch = Claimed(ledger, Idle, Walk);
        Assert.Equal(Fallout4, batch.InstallRoot);
        Assert.Equal([Idle, Walk], batch.Entries);
    }

    [Fact]
    public void ASecondRetryIsRefusedInsideTheCooldown()
    {
        double now = 0;
        var ledger = new RetryLedger(() => now);
        Claimed(ledger, Idle);
        now += RetryLedger.CooldownSeconds - 0.5;
        Assert.Null(ledger.TryClaim(Skeleton, [Idle], () => Fallout4));
    }

    [Fact]
    public void TheSameEntryIsClaimedAgainOnceTheCooldownElapses()
    {
        double now = 0;
        var ledger = new RetryLedger(() => now);
        Claimed(ledger, Idle);
        now += RetryLedger.CooldownSeconds;
        Assert.Equal([Idle], Claimed(ledger, Idle).Entries);
    }

    [Fact]
    public void AFailingEntryBacksOffOneCooldownPerAttemptAndStopsAtTheCap()
    {
        double now = 0;
        var ledger = new RetryLedger(() => now);
        for (int attempt = 1; attempt <= RetryLedger.MaxAttempts; attempt++)
        {
            Assert.Equal([Idle], Claimed(ledger, Idle).Entries);
            now += RetryLedger.CooldownSeconds - 1;
            Assert.Null(ledger.TryClaim(Skeleton, [Idle], () => Fallout4));
            now += 1;
        }
        Assert.Null(ledger.TryClaim(Skeleton, [Idle], () => Fallout4));
        now += RetryLedger.CooldownSeconds * RetryLedger.MaxAttempts;
        Assert.Null(ledger.TryClaim(Skeleton, [Idle], () => Fallout4));
    }

    [Fact]
    public void NoKnownInstallSpendsNoAttempt()
    {
        double now = 0;
        var ledger = new RetryLedger(() => now);
        Assert.Null(ledger.TryClaim(Skeleton, [Idle], () => null));
        Assert.True(ledger.HasUnclaimed(Skeleton, [Idle]));
        now += 0.5;
        Assert.Equal([Idle], Claimed(ledger, Idle).Entries);
        Assert.False(ledger.HasUnclaimed(Skeleton, [Idle]));
    }

    [Fact]
    public void AConvertedEntryLeavesTheRetrySetAndTheOthersStillWait()
    {
        double now = 0;
        var ledger = new RetryLedger(() => now);
        Claimed(ledger, Idle, Walk);
        now += RetryLedger.CooldownSeconds;
        Assert.Null(ledger.TryClaim(Skeleton, [], () => Fallout4));
        Assert.Equal([Walk], Claimed(ledger, Walk).Entries);
    }

    [Fact]
    public void ACappedEntryIsRetriedAgainOnlyByAFreshLedger()
    {
        double now = 0;
        var capped = new RetryLedger(() => now);
        for (int attempt = 0; attempt < RetryLedger.MaxAttempts; attempt++)
        {
            Claimed(capped, Idle);
            now += RetryLedger.CooldownSeconds;
        }
        Assert.Null(capped.TryClaim(Skeleton, [Idle], () => Fallout4));
        Assert.Equal([Idle], Claimed(new RetryLedger(() => now), Idle).Entries);
    }

    [Fact]
    public void SkeletonsAreCountedApart()
    {
        var ledger = new RetryLedger(() => 0);
        Assert.Single(ledger.Claim(Skeleton, [Idle]));
        Assert.Single(ledger.Claim(RobotSkeleton, [Idle]));
        Assert.Empty(ledger.Claim(Skeleton.ToUpperInvariant(), [Idle]));
    }
}

public sealed class SceneIntegrationTests
{
    const string Leather = "000C01:Fallout4.esm";
    const string Pistol = "000A02:Fallout4.esm";
    const string Ammo = "000F01:Fallout4.esm";
    const string Stim = "000B01:Fallout4.esm";
    const string LongBarrel = "000B02:Fallout4.esm";
    const string Bench = "000A01:Fallout4.esm";
    const string Recipe = "000E02:Fallout4.esm";
    const string Crate = "000500:A.esp";
    const string CrateBase = "000501:A.esp";

    static readonly IReadOnlySet<string> Containers = new HashSet<string> { "containers" };
    static readonly IReadOnlySet<string> NoGroups = new HashSet<string>();

    sealed class Crates : IContainerRecords
    {
        public ContainerSetup? Read(string refKey, string baseKey) =>
            new("Crate", false, false, [new InventoryStack(Stim, 2), new InventoryStack(Leather, 2)]);
    }

    static ActivationTarget Loose(string key, string baseKey, string type, int count, string? owner = null) =>
        new(key, baseKey, type, NoGroups, count, owner);

    static (int Ammo, int Leather, int Stim) Held(PlayerItems items) => (items.CountOf(Ammo), items.CountOf(Leather), items.CountOf(Stim));

    static (int Ammo, int Leather, int Stim) Shown(PlacedContainerInventory inventory) =>
        (inventory.ContainerStacks.Where(s => s.Id == Ammo).Sum(s => s.Count), inventory.ContainerStacks.Where(s => s.Id == Leather).Sum(s => s.Count),
            inventory.ContainerStacks.Where(s => s.Id == Stim).Sum(s => s.Count));

    [Fact]
    public void Pickup_container_bench_weapon_save_and_load_keep_exact_state_at_every_step()
    {
        var items = new PlayerItems();
        var ledger = new ContainerLedger();
        var removed = new List<string>();
        var taken = new List<ItemTaken>();
        var pickup = new ItemPickup(items, ItemPickup.SameOwner(null), target => removed.Add(target.RefKey));
        pickup.Taken += taken.Add;
        PlacedContainerInventory? open = null;
        var dispatcher = new ActivationDispatcher(_ => true);
        dispatcher.Register(new DelegateActivationHandler(t => t.Groups.Contains("containers"), t =>
        {
            open = PlacedContainerInventory.Open(t.RefKey, t.BaseKey, new Crates(), ledger, items, out var refusal);
            return new(open is null ? ActivationStatus.Blocked : ActivationStatus.Handled, refusal);
        }));
        dispatcher.Register(pickup);

        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(Loose("r1", Leather, "MiscItem", 3)).Status);
        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(Loose("r2", Pistol, "Weapon", 0)).Status);
        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(Loose("r3", Ammo, "Ammunition", 12)).Status);
        Assert.Equal("stole 1", dispatcher.Dispatch(Loose("r4", Leather, "MiscItem", 1, owner: "000900:A.esp")).Detail);
        Assert.Equal(4, dispatcher.ScriptEventsDelivered);
        Assert.Equal(["r1", "r2", "r3", "r4"], removed);
        Assert.Equal([false, false, false, true], taken.Select(t => t.Stolen));
        Assert.Equal((12, 4, 0), Held(items));
        Assert.Equal(1, items.CountOf(Pistol));

        var crate = new ActivationTarget(Crate, CrateBase, "Container", Containers);
        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(crate).Status);
        Assert.Equal((0, 2, 2), Shown(open!));
        Assert.Equal(TransferStatus.Done, open!.Transfer(ContainerSide.Player, Ammo, 2).Status);
        Assert.Equal(TransferStatus.Done, open.Transfer(ContainerSide.Container, Leather, 2).Status);
        Assert.Equal(TransferStatus.Done, open.Transfer(ContainerSide.Container, Stim, 1).Status);
        Assert.Equal(TransferStatus.Refused, open.Transfer(ContainerSide.Container, Stim, 5).Status);
        Assert.Equal((10, 6, 1), Held(items));
        Assert.Equal((2, 0, 1), Held(ledger.Find(Crate)!));
        Assert.Equal(3, open.Revision);

        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(crate).Status);
        Assert.Equal((2, 0, 1), Shown(open!));

        var reader = new FakeRecordReader();
        reader.Add(Pistol, "WEAP", name: "Pistol");
        reader.Add(Leather, "MISC", name: "Leather");
        reader.Add(LongBarrel, "OMOD", name: "Long Barrel").Scalars["OMOD\\FormType"] = "1346454871";
        reader.AddRecipe(Recipe, LongBarrel, Bench, [], (Leather, 1));
        var bench = new RecordBenchRecipes(reader, items, [Bench], "Weapon Workbench");
        var target = bench.Targets.Single(t => t.Id.StartsWith(RecordBenchRecipes.ItemTargetPrefix, System.StringComparison.Ordinal));
        var slot = bench.SlotsOf(target.Id).Single().Id;
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(target.Id, slot, Recipe));
        Assert.True(bench.Craft(target.Id, slot, Recipe).Ok);
        var modded = new ItemState([LongBarrel]);
        Assert.Equal(5, items.CountOf(Leather));
        Assert.Equal((1, 0), (items.CountOf(Pistol, modded), items.CountOf(Pistol, ItemState.Plain)));
        var after = bench.Targets.Single(t => t.Id.StartsWith(RecordBenchRecipes.ItemTargetPrefix, System.StringComparison.Ordinal));
        Assert.Equal([RecordBenchRecipes.DetachSlot], bench.SlotsOf(after.Id).Select(slot => slot.Id));

        var info = new WeaponInfo(new WeaponCore(9, Ammo, 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 0, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));
        var weapons = new WeaponController(items);
        Assert.True(weapons.Equip(Pistol, info, 0, modded));
        weapons.Draw();
        Assert.Equal(WeaponState.Ready, weapons.State);
        Assert.True(weapons.Reload());
        Assert.Equal((6, 4), (weapons.Clip, items.CountOf(Ammo)));
        Assert.Equal(FireResult.Fired, weapons.Fire());
        Assert.Equal((5, 4), (weapons.Clip, weapons.Reserve));

        ledger.Weapon = weapons.Capture();
        var sections = ContainerStateSave.Sections(ledger, items);
        var loadedItems = new PlayerItems();
        var loadedLedger = new ContainerLedger();
        ContainerStateSave.Apply(sections, loadedLedger, loadedItems);
        Assert.Equal(items.Entries.OrderBy(e => e.Id).Select(e => (e.Id, e.Count, e.State)), loadedItems.Entries.OrderBy(e => e.Id).Select(e => (e.Id, e.Count, e.State)));
        Assert.Equal(1, loadedItems.CountOf(Pistol, modded));
        Assert.Equal((2, 0, 1), Held(loadedLedger.Find(Crate)!));

        var restored = new WeaponController(loadedItems);
        restored.Restore(loadedLedger.Weapon, key => key == Pistol ? info : null);
        Assert.Equal((Pistol, modded, 5, 4, true), (restored.WeaponKey, restored.Item, restored.Clip, restored.Reserve, restored.IsDrawn));
    }
}

public class ScenePathFilterTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("res://worldspaces/commonwealth/persistent/pers_0_0.tscn", false)]
    [InlineData("res://worldspaces/commonwealth/cells/0_0.tscn", true)]
    [InlineData("res://worldspaces/commonwealth/cells/persistent_house.tscn", true)]
    public void Exterior_cells_exclude_persistent_bucket_scenes(string? path, bool expected)
    {
        Assert.Equal(expected, ScenePathFilter.IsExteriorCell(path));
    }
}

public sealed class SessionKeyedCacheTests
{
    [Fact]
    public void SameSessionReturnsTheCachedValue()
    {
        var cache = new SessionKeyedCache<int, string?>();
        cache.Set(1, 7, "seven");
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGet(1, 7, out var value));
        Assert.Equal("seven", value);
    }

    [Fact]
    public void SyncSessionReportsAChangeOnlyWhenTheSessionDiffers()
    {
        var cache = new SessionKeyedCache<int, string?>();
        Assert.True(cache.SyncSession(1));
        Assert.False(cache.SyncSession(1));
        Assert.True(cache.SyncSession(2));
        Assert.False(cache.SyncSession(2));
    }

    [Fact]
    public void SessionChangeInvalidatesEveryEntry()
    {
        var cache = new SessionKeyedCache<int, string?>();
        cache.Set(1, 7, "seven");
        cache.Set(1, 8, "eight");
        Assert.Equal(2, cache.Count);
        Assert.True(cache.SyncSession(2));
        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet(2, 7, out _));
        Assert.False(cache.TryGet(2, 8, out _));
    }

    [Fact]
    public void ClearRemovesEntriesAndKeepsTheSession()
    {
        var cache = new SessionKeyedCache<int, string?>();
        cache.Set(1, 7, "seven");
        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet(1, 7, out _));
        Assert.False(cache.SyncSession(1));
        cache.Set(1, 7, "again");
        Assert.True(cache.TryGet(1, 7, out var value));
        Assert.Equal("again", value);
    }

    [Fact]
    public void MissesAreNotCached()
    {
        var cache = new SessionKeyedCache<int, string?>();
        Assert.False(cache.TryGet(1, 5, out var missing));
        Assert.Null(missing);
        Assert.Equal(0, cache.Count);
        cache.Set(1, 5, "five");
        Assert.True(cache.TryGet(1, 5, out var value));
        Assert.Equal("five", value);
        Assert.False(cache.TryGet(2, 5, out _));
        Assert.False(cache.TryGet(1, 5, out _));
    }

    [Fact]
    public void ConstructorComparerIsHonoured()
    {
        var cache = new SessionKeyedCache<string, int>(StringComparer.OrdinalIgnoreCase);
        cache.Set(1, "Voice", 3);
        Assert.True(cache.TryGet(1, "voice", out var value));
        Assert.Equal(3, value);
    }

    [Fact]
    public void GetOrResolveDoesNotCacheWhenResolverMarksResultUncacheable()
    {
        var cache = new SessionKeyedCache<int, string?>();
        int calls = 0;
        var first = cache.GetOrResolve(1, 42, () => 1, () => { calls++; return (false, null); });
        Assert.Null(first);
        Assert.Equal(0, cache.Count);
        var second = cache.GetOrResolve(1, 42, () => 1, () => { calls++; return (true, "MaleEvenToned"); });
        Assert.Equal("MaleEvenToned", second);
        Assert.Equal(2, calls);
        Assert.Equal(1, cache.Count);
        var third = cache.GetOrResolve(1, 42, () => 1, () => { calls++; return (true, "Other"); });
        Assert.Equal("MaleEvenToned", third);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void GetOrResolveSkipsCachingWhenSessionAdvancesDuringResolve()
    {
        var cache = new SessionKeyedCache<int, string?>();
        int liveSession = 1;
        var value = cache.GetOrResolve(1, 7, () => liveSession, () =>
        {
            liveSession = 2;
            return (true, "StaleVoice");
        });
        Assert.Equal("StaleVoice", value);
        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet(2, 7, out _));
    }

    [Fact]
    public void GetOrResolveReResolvesAfterSessionChange()
    {
        var cache = new SessionKeyedCache<int, string?>();
        int liveSession = 1;
        int calls = 0;
        string? Resolve(string name) => cache.GetOrResolve(liveSession, 7, () => liveSession, () => { calls++; return (true, name); });
        Assert.Equal("Old", Resolve("Old"));
        Assert.Equal("Old", Resolve("Ignored"));
        Assert.Equal(1, calls);
        liveSession = 2;
        Assert.Equal("New", Resolve("New"));
        Assert.Equal(2, calls);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void GetOrResolveWhileUninitializedStaysUncachedUntilRecordsLoad()
    {
        var cache = new SessionKeyedCache<int, string?>();
        bool loaded = false;
        string? Resolve() => cache.GetOrResolve(0, 7, () => 0, () => loaded ? (true, "Voice") : (false, null));
        Assert.Null(Resolve());
        Assert.Null(Resolve());
        Assert.Equal(0, cache.Count);
        loaded = true;
        Assert.Equal("Voice", Resolve());
        Assert.Equal(1, cache.Count);
    }
}

public sealed class SessionStampedLookupTests
{
    [Fact]
    public void EnterSessionClearsEntriesWhenTheSessionIdChanges()
    {
        var cache = new SessionStampedLookup<string, int>();
        var session = cache.EnterSession(1);
        cache.Store("a", 7, session, 1, true);
        Assert.True(cache.TryGet("a", out var value) && value == 7);
        cache.EnterSession(2);
        Assert.False(cache.TryGet("a", out _));
    }

    [Fact]
    public void EnterSessionKeepsEntriesWhileTheSessionIdStaysTheSame()
    {
        var cache = new SessionStampedLookup<string, int>();
        var session = cache.EnterSession(3);
        cache.Store("a", 4, session, 3, true);
        cache.EnterSession(3);
        Assert.True(cache.TryGet("a", out var value) && value == 4);
    }

    [Fact]
    public void StorePersistsANullValueWhenTheReadFailedButWasCacheable()
    {
        var cache = new SessionStampedLookup<string, string?>();
        var session = cache.EnterSession(1);
        cache.Store("sndr", null, session, 1, true);
        Assert.True(cache.TryGet("sndr", out var value));
        Assert.Null(value);
    }

    [Fact]
    public void StoreSkipsWhenTheReadWasNotCacheable()
    {
        var cache = new SessionStampedLookup<string, int?>();
        var session = cache.EnterSession(1);
        cache.Store("sndr", null, session, 1, false);
        Assert.False(cache.TryGet("sndr", out _));
    }

    [Fact]
    public void StoreSkipsWhenTheSessionChangedDuringTheRead()
    {
        var cache = new SessionStampedLookup<string, int>();
        cache.EnterSession(2);
        cache.Store("a", 9, 1, 2, true);
        Assert.False(cache.TryGet("a", out _));
    }

    [Fact]
    public void LookupRetriesAfterANonCacheableReadButNotAfterACacheableFailure()
    {
        var cache = new SessionStampedLookup<string, int?>();
        var reads = 0;
        int? Resolve(bool persist)
        {
            var session = cache.EnterSession(10);
            if (persist && cache.TryGet("x", out var known)) return known;
            reads++;
            cache.Store("x", null, session, 10, persist);
            return null;
        }
        Resolve(true);
        Resolve(true);
        Assert.Equal(1, reads);
        Resolve(false);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void TryMarkWarningDedupesWithinSessionAndResetsOnNewSession()
    {
        var cache = new SessionStampedLookup<string, int>(StringComparer.OrdinalIgnoreCase);
        cache.EnterSession(1);
        Assert.True(cache.TryMarkWarning("radio", 1));
        Assert.False(cache.TryMarkWarning("RADIO", 1));
        Assert.True(cache.TryMarkWarning("other", 1));
        Assert.False(cache.TryMarkWarning("stale", 2));
        cache.EnterSession(2);
        Assert.True(cache.TryMarkWarning("radio", 2));
    }
}

public class SimulationAssemblyTests
{
    [Fact]
    public void ActivationAndVatsRulesLiveOutsideUiAssembly()
    {
        var core = typeof(ActivationDispatcher).Assembly;
        Assert.Equal("OpenCw.Core", core.GetName().Name);
        Assert.Same(core, typeof(ActivationBlocks).Assembly);
        Assert.Same(core, typeof(VatsCritMeter).Assembly);
        Assert.Same(core, typeof(VatsActivationRange).Assembly);
        Assert.NotSame(core, typeof(VatsMenuModel).Assembly);
    }

    [Fact]
    public void TradeAndInteractionGameplayLivesInSimulation()
    {
        var simulation = typeof(WeaponController).Assembly;
        Assert.Same(simulation, typeof(ActorInventory).Assembly);
        Assert.Same(simulation, typeof(ContainerLedger).Assembly);
        Assert.Same(simulation, typeof(CrimeLedger).Assembly);
        Assert.Same(simulation, typeof(PickpocketSettings).Assembly);
        Assert.Same(simulation, typeof(CompanionRoster).Assembly);
        Assert.Same(simulation, typeof(DoorSwing).Assembly);
        Assert.Same(simulation, typeof(DroppedItemStates).Assembly);
        Assert.Same(simulation, typeof(PowerArmorSession).Assembly);
        Assert.Same(simulation, typeof(NpcInteraction).Assembly);
    }
}

public sealed class SpawnSettleTests
{
    [Fact]
    public void NearbyFloorWinsOverARaisedOne() =>
        Assert.Equal(0.05f, SpawnSettle.Resolve(1.6f, 0.05f, 2.0f, true));

    [Fact]
    public void RaisedFloorIsUsedUpToTheFullReach() =>
        Assert.Equal(2.05f, SpawnSettle.Resolve(0f, null, 2.05f, true));

    [Fact]
    public void RaisedFloorPastTheReachIsRejected() =>
        Assert.Null(SpawnSettle.Resolve(0f, null, 2.06f, true));

    [Fact]
    public void BuriedPointSettlesOntoAFloorAboveWithinReach() =>
        Assert.Equal(0.05f, SpawnSettle.Resolve(-1.4f, null, 0.05f, true));

    [Fact]
    public void ReachIsTheDocumentedTwoPointZeroFiveMetres()
    {
        Assert.True(SpawnSettle.RiseWithinReach(0f, 2.05f));
        Assert.False(SpawnSettle.RiseWithinReach(0f, 2.06f));
        Assert.True(SpawnSettle.MaxRise > 1.5f);
    }

    [Fact]
    public void PointOverNoCollisionIsKeptAsAuthored() =>
        Assert.Equal(7.5f, SpawnSettle.Resolve(7.5f, null, null, false));

    [Fact]
    public void PointInAirAboveADistantFloorIsKeptAsAuthored() =>
        Assert.Equal(5f, SpawnSettle.Resolve(5f, null, null, false));

    [Fact]
    public void PointOverUnstandableCollisionIsDiscarded() =>
        Assert.Null(SpawnSettle.Resolve(7.5f, null, null, true));

    [Fact]
    public void SolidBetweenIgnoresTheFloorSurfaceOnTheSameCollider()
    {
        Assert.False(SpawnSettle.SolidBetweenBlocksRaised(0f, 0.05f, true, true, 0.04f));
        Assert.True(SpawnSettle.SolidBetweenBlocksRaised(0f, 0.05f, true, true, -0.2f));
    }

    [Fact]
    public void SolidBetweenBlocksAnotherColliderAboveThePoint() =>
        Assert.True(SpawnSettle.SolidBetweenBlocksRaised(0.05f, 2.1f, true, false, 1.5f));

    [Fact]
    public void RaisedFeetAreSkippedWhenNearbyFloorExists() =>
        Assert.Null(SpawnSettle.RaisedFeetIfAccepted(1.6f, 0.05f, 2.0f, false));

    [Fact]
    public void RaisedFeetAreRejectedWhenSomethingSolidIsBetween() =>
        Assert.Null(SpawnSettle.RaisedFeetIfAccepted(-1.4f, null, 0.05f, true));

    [Fact]
    public void RaisedFeetAreAcceptedThroughAClearPathWithinReach() =>
        Assert.Equal(0.05f, SpawnSettle.RaisedFeetIfAccepted(-1.4f, null, 0.05f, false));

    [Fact]
    public void DiscardProbeDepthMatchesNearbySettleSearch() =>
        Assert.Equal(SpawnSettle.MaxBelow, SpawnSettle.AuthoredDiscardProbeDepth);

    private sealed record Slab(long Id, float Top, float? Under);

    private static float? RunWorld(float spawnY, Slab? floor, Slab? ceiling, bool floorIsSheet)
    {
        SettleFloor? Settle(float above, float below)
        {
            float from = spawnY + above;
            float to = spawnY - below;
            if (floor is not null && floor.Top <= from && floor.Top >= to) return new SettleFloor(floor.Top + 0.05f, floor.Id);
            return null;
        }

        SettleRayHit? RayUp(float fromY, float feetY)
        {
            var hits = new List<SettleRayHit>();
            if (floor is not null && floorIsSheet && floor.Top >= fromY && floor.Top <= feetY) hits.Add(new SettleRayHit(floor.Id, floor.Top));
            if (ceiling?.Under is float under && under >= fromY && under <= feetY) hits.Add(new SettleRayHit(ceiling.Id, under));
            return hits.Count == 0 ? null : hits.OrderBy(h => h.HitY).First();
        }

        bool Collision(float above, float depth)
        {
            float from = spawnY + above;
            float to = spawnY - depth;
            bool Within(float y) => y <= from && y >= to;
            return floor is not null && Within(floor.Top) || ceiling?.Under is float under && Within(under);
        }

        return SpawnSettle.ResolveSpawn(spawnY, Settle, RayUp, Collision);
    }

    private static readonly Slab Floor = new(1, 0f, null);
    private static readonly Slab Roof = new(2, 2.5f, 2.3f);

    [Fact]
    public void SpawnBelowCeilingSettlesToTheNearbyFloor() =>
        Assert.Equal(0.05f, RunWorld(1.6f, Floor, Roof, false));

    [Fact]
    public void SpawnDoesNotSettleOntoTheRoofSlabOverAnOutOfReachFloor() =>
        Assert.Null(RunWorld(2.1f, Floor, Roof, false));

    [Fact]
    public void BuriedSpawnSettlesUpOntoTheSheetFloorAbove() =>
        Assert.Equal(0.05f, RunWorld(-1.4f, Floor, Roof, true));

    [Fact]
    public void BuriedSpawnIsRejectedWhenAnotherColliderIsBetween()
    {
        Assert.Null(RunWorld(-1.4f, Floor, new Slab(3, -0.5f, -0.6f), true));
    }

    [Fact]
    public void SpawnWithNoCollisionAtAllIsKeptAsAuthored() =>
        Assert.Equal(4f, RunWorld(4f, null, null, false));

    [Fact]
    public void SpawnAboveAFloorFartherThanTheSettleDepthIsKeptAsAuthored() =>
        Assert.Equal(6f, RunWorld(6f, Floor, null, true));
}

public class StreamingTests
{
    [Fact]
    public void ClaimByTokenSucceedsOnlyForTheOwningDrain()
    {
        var reg = new DrainRegistry();
        var first = reg.Begin(new[] { "a" })["a"];
        var second = reg.Begin(new[] { "a" })["a"];
        Assert.False(reg.Claim("a", first));
        Assert.True(reg.Owns("a", second));
        Assert.True(reg.Claim("a", second));
        Assert.False(reg.Claim("a", second));
    }

    [Fact]
    public void RerequestClaimsTheDrainBackAndStalesItsToken()
    {
        var reg = new DrainRegistry();
        var token = reg.Begin(new[] { "a", "b" })["a"];
        Assert.True(reg.Claim("a"));
        Assert.False(reg.Claim("a"));
        Assert.False(reg.Claim("a", token));
        Assert.False(reg.RunIfOwner("a", token, () => Assert.Fail("ran for a stale token")));
    }

    [Fact]
    public void RunIfOwnerRunsOnlyWhileTheTokenOwnsThePath()
    {
        var reg = new DrainRegistry();
        var token = reg.Begin(new[] { "a" })["a"];
        int runs = 0;
        Assert.True(reg.RunIfOwner("a", token, () => runs++));
        Assert.Equal(1, runs);
        Assert.False(reg.RunIfOwner("a", new object(), () => runs++));
        Assert.Equal(1, runs);
    }

    [Fact]
    public void BackoffHoldsUntilTheRetryFrameThenReleases()
    {
        var b = new RetryBackoff<string>();
        Assert.False(b.BackedOff("p", 10));
        b.Fail("p", 10, 30);
        Assert.True(b.BackedOff("p", 39));
        Assert.False(b.BackedOff("p", 40));
    }

    [Fact]
    public void BackoffClearsOnSuccessAndWhenTheKeyLeavesTheSelection()
    {
        var b = new RetryBackoff<string>();
        b.Fail("a", 0, 100);
        b.Fail("b", 0, 100);
        b.Fail("c", 0, 100);
        b.Clear("a");
        b.Prune(new[] { "b" });
        Assert.False(b.BackedOff("a", 1));
        Assert.True(b.BackedOff("b", 1));
        Assert.False(b.BackedOff("c", 1));
    }

    [Fact]
    public async Task ThenRunsOnlyAfterEveryTaskFinishesEvenWhenOneFails()
    {
        var slow = new TaskCompletionSource();
        var failed = Task.FromException(new System.InvalidOperationException());
        bool closed = false;
        bool slowWasCompleteWhenClosed = false;
        var done = AfterAll.Run(new[] { slow.Task, failed }, () =>
        {
            slowWasCompleteWhenClosed = slow.Task.IsCompleted;
            closed = true;
        });
        Assert.False(done.IsCompleted);
        Assert.False(closed);
        slow.SetResult();
        await done;
        Assert.True(closed);
        Assert.True(slowWasCompleteWhenClosed);
    }
}

public class AssetImportPublicCiTests
{
    [Fact]
    public void StaleScanResultsAreDroppedWhenTheGenerationAdvanced()
    {
        Assert.False(Ba2ScanApplyGate.ShouldApply(1, 2));
        Assert.True(Ba2ScanApplyGate.ShouldApply(3, 3));
    }

    [Fact]
    public void EqualDistanceSkeletonTiesReturnNoSingleMatch()
    {
        string[] skeletons =
        [
            "Meshes/Actors/Dog/B/skeleton.hkx",
            "Meshes/Actors/Dog/C/skeleton.hkx",
        ];
        Assert.Null(SkeletonMatch.Find("Meshes/Actors/Dog/Anims/Bark.hkx", skeletons));
    }

    [Fact]
    public void FlatDestinationsMustStayUnderTheTargetResRoot()
    {
        string abs = FlatOutputNames.UnderAbsolute("res://out", @"C:\game\out", "res://out/animations/a.res");
        Assert.EndsWith($"{Path.DirectorySeparatorChar}animations{Path.DirectorySeparatorChar}a.res", abs);
        Assert.Throws<ArgumentException>(() =>
            FlatOutputNames.UnderAbsolute("res://out", @"C:\game\out", "res://other/a.res"));
    }

    [Fact]
    public void ActorBehaviorEntryFindsBehaviorHkxForTheActorRegardlessOfSlashOrCase()
    {
        var paths = new[] { @"Meshes\Actors\Cat\Behaviors\Behavior.hkx", "Meshes/Actors/Dog/Behaviors/Behavior.hkx" };
        Assert.Equal("Meshes/Actors/Dog/Behaviors/Behavior.hkx", ActorBehaviorEntry.Find(paths, "dog"));
        Assert.Equal(@"Meshes\Actors\Cat\Behaviors\Behavior.hkx", ActorBehaviorEntry.Find(paths, "CAT"));
    }

    [Fact]
    public void ActorBehaviorEntryFindsNothingWhenTheActorHasNoBehaviorFile()
    {
        Assert.Null(ActorBehaviorEntry.Find(["Meshes/Actors/Dog/Anims/Bark.hkx", "Meshes/Actors/Cat/Behavior.hkx"], "dog"));
    }
}

public sealed class RecordItemsEdgeTests
{
    const string Id = "000001:a.esm";

    static ItemRecord Scalars(string? value, string? weight, string signature = "WEAP")
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Id, signature, "Gun");
        if (value is not null) record.Scalars[signature + (signature == "CMPO" ? "\\AutoCalcValue" : "\\Value")] = value;
        if (weight is not null) record.Scalars[signature + "\\Weight"] = weight;
        return new RecordItems(reader).Find(Id)!;
    }

    [Fact]
    public void The_item_signature_set_is_exactly_the_eleven_known_ones_and_is_case_sensitive()
    {
        Assert.Equal(11, RecordItems.ItemSignatures.Count);
        Assert.Equal(
            new[] { "ALCH", "AMMO", "ARMO", "BOOK", "CMPO", "INGR", "KEYM", "LIGH", "MISC", "NOTE", "WEAP" },
            RecordItems.ItemSignatures.OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("weap", RecordItems.ItemSignatures);
        Assert.DoesNotContain("COBJ", RecordItems.ItemSignatures);
    }

    [Theory]
    [InlineData("ARMO")]
    [InlineData("WEAP")]
    [InlineData("AMMO")]
    [InlineData("ALCH")]
    [InlineData("BOOK")]
    [InlineData("INGR")]
    [InlineData("KEYM")]
    [InlineData("LIGH")]
    [InlineData("NOTE")]
    [InlineData("MISC")]
    [InlineData("CMPO")]
    public void Every_item_signature_reads_its_value_and_weight_scalars_when_there_is_no_typed_record(string signature)
    {
        Assert.Equal(new ItemRecord(Id, signature, "Gun", 5, 2.5, SurvivalOnlyWeight: signature == "AMMO"), Scalars("5", "2.5", signature));
    }

    [Theory]
    [InlineData("npc_")]
    [InlineData("weap")]
    [InlineData("COBJ")]
    [InlineData("")]
    public void A_signature_outside_the_set_is_not_an_item_and_is_remembered_as_such(string signature)
    {
        var reader = new FakeRecordReader();
        reader.Add(Id, signature, "Thing");
        var items = new RecordItems(reader);

        Assert.Null(items.Find(Id));
        Assert.Null(items.Find(Id));
        Assert.Equal(1, reader.SignatureCalls);
    }

    [Fact]
    public void A_differently_cased_id_hits_the_cache_and_returns_the_first_spelling()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000A:a.esm", "AMMO", "Round");
        var items = new RecordItems(reader);

        var first = items.Find("00000A:a.esm");
        var second = items.Find("00000a:A.ESM");

        Assert.Same(first, second);
        Assert.Equal("00000A:a.esm", second!.Id);
        Assert.Equal(1, reader.SignatureCalls);
    }

    [Theory]
    [InlineData("48", 48)]
    [InlineData(" 5 ", 5)]
    [InlineData("-5", -5)]
    [InlineData("+7", 7)]
    [InlineData("0", 0)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("-2147483648", int.MinValue)]
    [InlineData("2147483648", null)]
    [InlineData("1.5", null)]
    [InlineData("1,000", null)]
    [InlineData("0x10", null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    public void The_value_scalar_is_a_whole_invariant_number_or_unknown(string text, int? expected)
    {
        Assert.Equal(expected, Scalars(text, null).Value);
    }

    [Theory]
    [InlineData("0.5", 0.5)]
    [InlineData(" 2.25 ", 2.25)]
    [InlineData("-1.5", -1.5)]
    [InlineData("1e2", 100.0)]
    [InlineData("3", 3.0)]
    [InlineData("NaN", null)]
    [InlineData("Infinity", null)]
    [InlineData("-Infinity", null)]
    [InlineData("1e999", null)]
    [InlineData("1,5", null)]
    [InlineData("heavy", null)]
    [InlineData("", null)]
    public void The_weight_scalar_is_a_finite_invariant_number_or_unknown(string text, double? expected)
    {
        Assert.Equal(expected, Scalars(null, text).Weight);
    }

    [Fact]
    public void A_scalar_stored_under_another_signature_is_not_read()
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Id, "WEAP", "Gun");
        record.Scalars["ARMO\\Value"] = "9";
        record.Scalars["Value"] = "9";

        var found = new RecordItems(reader).Find(Id)!;

        Assert.Equal((null, null), (found.Value, found.Weight));
    }

    [Fact]
    public void The_name_prefers_the_display_name_then_the_editor_id_then_the_id_itself()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "AMMO", "EditorName", "Display Name");
        reader.Add("000002:a.esm", "AMMO", "EditorName");
        reader.Add("000003:a.esm", "AMMO");
        var items = new RecordItems(reader);

        Assert.Equal("Display Name", items.Find("000001:a.esm")!.Name);
        Assert.Equal("EditorName", items.Find("000002:a.esm")!.Name);
        Assert.Equal("000003:a.esm", items.Find("000003:a.esm")!.Name);
    }

    [Fact]
    public void A_misc_record_reads_its_value_and_weight_from_the_misc_rows()
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Id, "MISC", "Cup");
        record.Scalars["MISC\\Value"] = "12";
        record.Scalars["MISC\\Weight"] = "0.25";

        var found = new RecordItems(reader).Find(Id)!;

        Assert.Equal((12, 0.25), (found.Value, found.Weight));
    }

    [Fact]
    public void A_note_reads_its_value_and_weight_from_the_note_rows()
    {
        Assert.Equal((7, 1.25), (Scalars("7", "1.25", "NOTE").Value, Scalars("7", "1.25", "NOTE").Weight));
    }

    [Fact]
    public void The_rows_of_other_signatures_are_ignored()
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Id, "AMMO", "Round");
        record.Scalars["MISC\\Value"] = "100";
        record.Scalars["MISC\\Weight"] = "100";
        record.Scalars["NOTE\\Value"] = "100";
        record.Scalars["NOTE\\Weight"] = "100";

        var found = new RecordItems(reader).Find(Id)!;

        Assert.Equal((null, null), (found.Value, found.Weight));
    }

    [Fact]
    public void A_missing_reader_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new RecordItems(null!));
    }
}

public sealed class UiRecordSessionTests
{
    [Fact]
    public void Absent_records_are_not_live()
    {
        var loaded = new object();
        Assert.False(UiRecordSession.IsLiveRecords(null, null, loaded));
    }

    [Fact]
    public void Records_with_a_null_environment_are_not_live()
    {
        var records = new object();
        Assert.False(UiRecordSession.IsLiveRecords(records, null, new object()));
    }

    [Fact]
    public void Records_backed_by_a_stale_environment_are_not_live()
    {
        var records = new object();
        var stale = new object();
        var loaded = new object();
        Assert.False(UiRecordSession.IsLiveRecords(records, stale, loaded));
    }

    [Fact]
    public void Records_backed_by_the_loaded_environment_are_live()
    {
        var loaded = new object();
        var records = new object();
        Assert.True(UiRecordSession.IsLiveRecords(records, loaded, loaded));
    }

    [Fact]
    public void The_map_feed_refuses_when_no_load_order_is_ready()
    {
        var loaded = new object();
        var records = new object();
        Assert.False(UiRecordSession.IsLiveRecords(false, records, loaded, loaded));
    }

    [Fact]
    public void A_null_loaded_environment_is_never_live()
    {
        var records = new object();
        Assert.False(UiRecordSession.IsLiveEnvironment(records, null));
        Assert.False(UiRecordSession.IsLiveRecords(records, records, null));
    }

    [Fact]
    public void Alias_name_lookup_rejects_a_superseded_records_instance()
    {
        var active = new object();
        var held = new object();
        Assert.False(UiRecordSession.IsSameRecords(held, active));
        Assert.True(UiRecordSession.IsSameRecords(active, active));
    }

    [Fact]
    public void A_stale_session_guard_skips_follow_on_work()
    {
        var loaded = new object();
        var stale = new object();
        var records = new object();
        var ran = false;
        if (UiRecordSession.IsLiveRecords(records, stale, loaded))
            ran = true;
        Assert.False(ran);
    }

    [Fact]
    public void An_unbuilt_alias_session_is_never_current()
    {
        Assert.False(UiRecordSession.IsCurrentSession(-1, -1));
    }

    [Fact]
    public void A_superseded_alias_session_is_not_current()
    {
        Assert.False(UiRecordSession.IsCurrentSession(2, 3));
        Assert.True(UiRecordSession.IsCurrentSession(3, 3));
    }

    [Fact]
    public void A_door_without_records_toggles_only_when_no_load_order_exists()
    {
        Assert.True(DoorVisual.TogglesWithoutRecords(false, false));
    }

    [Fact]
    public void A_door_is_not_toggled_while_a_reload_leaves_the_sources_null()
    {
        Assert.False(DoorVisual.TogglesWithoutRecords(true, false));
        Assert.False(DoorVisual.TogglesWithoutRecords(true, true));
        Assert.False(DoorVisual.TogglesWithoutRecords(false, true));
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;


public class GlobalVariablesTests
{
    const string Counter = "000123:Fallout4.esm";

    static IReadOnlyDictionary<string, byte[]> Section(string json) =>
        new Dictionary<string, byte[]> { [GlobalVariables.SectionName] = Encoding.UTF8.GetBytes(json) };

    [Fact]
    public void A_global_that_was_never_set_has_no_value()
    {
        Assert.Null(new GlobalVariables().Get(Counter));
        Assert.True(new GlobalVariables().IsEmpty);
    }

    [Fact]
    public void A_set_value_is_read_back_ignoring_case_and_rejects_non_finite_numbers()
    {
        var globals = new GlobalVariables();

        Assert.True(globals.Set(Counter, 4.5));
        Assert.False(globals.Set(Counter, double.NaN));
        Assert.False(globals.Set("", 1));

        Assert.Equal(4.5, globals.Get(Counter.ToLowerInvariant()));
    }

    [Fact]
    public void The_overlay_round_trips_through_its_save_section()
    {
        var globals = new GlobalVariables();
        globals.Set(Counter, 2);

        var sections = globals.Sections();
        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(sections));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);
        var restored = new GlobalVariables();
        restored.Apply(read.Sections);

        Assert.Equal(2, restored.Get(Counter));
        Assert.Equal(sections[GlobalVariables.SectionName], restored.Sections()[GlobalVariables.SectionName]);
    }

    [Fact]
    public void An_empty_overlay_writes_no_section_and_a_save_without_one_reads_as_no_overlay()
    {
        Assert.Empty(new GlobalVariables().Sections());
        Assert.Empty(GlobalVariables.Parse(new Dictionary<string, byte[]>()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":2,\"rows\":[]}")]
    [InlineData("{\"version\":1,\"rows\":[{\"global\":\"000123:Fallout4.esm\"}]}")]
    [InlineData("{\"version\":1,\"rows\":[{\"global\":\"\",\"value\":1}]}")]
    public void A_malformed_section_throws_and_leaves_the_held_values_alone(string json)
    {
        var globals = new GlobalVariables();
        globals.Set(Counter, 9);

        Assert.Throws<FormatException>(() => globals.Apply(Section(json)));
        Assert.Throws<FormatException>(() => GlobalVariables.Parse(Section(json)));

        Assert.Equal(9, globals.Get(Counter));
    }

    [Fact]
    public void Mod_updates_global_value_and_PlayerRecipeFacts_reads_live_global_with_zero_stale_cache()
    {
        var key = new FormKey("Fallout4.esm", 0x000123);
        var formatted = RecordKey.Format(key);
        GlobalVariables.Current.Clear();
        try
        {
            var facts = new PlayerRecipeFacts(new PlayerItems());
            Assert.Null(facts.Global(key));

            GlobalVariables.Current.Set(formatted, 2.0);
            Assert.Equal(2.0, facts.Global(key));

            Assert.Equal(5.5, GlobalVariables.Current.Mod(formatted, 3.5));
            Assert.Equal(5.5, facts.Global(key));
        }
        finally
        {
            GlobalVariables.Current.Clear();
        }
    }

    [Fact]
    public void PlayerRecipeFactsHasKeywordReadsRealKwdaViaRadicle()
    {
        var records = new FakeRecordReader();
        records.Add("000007:Fallout4.esm", "NPC_", "Player");
        records.Add("000801:Fallout4.esm", "KYWD", "PlayerIsInPowerArmor");
        records.Records["000007:Fallout4.esm"].Links["KWDA"] = ["000801:Fallout4.esm"];

        var facts = new PlayerRecipeFacts(new PlayerItems(), records: () => records);
        Assert.True(facts.HasKeyword(new FormKey("Fallout4.esm", 0x801)));
        Assert.False(facts.HasKeyword(new FormKey("Fallout4.esm", 0x802)));

        Assert.Null(new PlayerRecipeFacts(new PlayerItems()).HasKeyword(new FormKey("Fallout4.esm", 0x801)));
        Assert.Null(new PlayerRecipeFacts(new PlayerItems(), records: () => new FakeRecordReader())
            .HasKeyword(new FormKey("Fallout4.esm", 0x801)));
    }

    [Fact]
    public void PlayerRecipeFactsHasKeywordPrefersAScriptAddedOrRemovedKeyword()
    {
        var records = new FakeRecordReader();
        records.Add("000007:Fallout4.esm", "NPC_", "Player");
        records.Records["000007:Fallout4.esm"].Links["KWDA"] = ["000801:Fallout4.esm"];
        var added = new FormKey("Fallout4.esm", 0x802);
        var removed = new FormKey("Fallout4.esm", 0x801);
        var overlay = new KeywordOverlay();
        overlay.Set(OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, added.ToString(), true);
        overlay.Set(OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, removed.ToString(), false);

        var facts = new PlayerRecipeFacts(new PlayerItems(), records: () => records, keywords: () => overlay);

        Assert.True(facts.HasKeyword(added));
        Assert.False(facts.HasKeyword(removed));
        Assert.False(facts.HasKeyword(new FormKey("Fallout4.esm", 0x803)));
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Globalization;
using OpenCommonwealth.Core;
using Xunit;


public class CliOptionParserTests
{
    private enum SampleMode
    {
        Alpha,
        Beta,
    }

    private sealed class State
    {
        public bool Enabled;
        public string? Name;
        public string World = "Default";
        public int Count = -1;
        public int? X;
        public int? Y;
        public double Ratio = 1.0;
        public float Scale = 1.0f;
        public bool SkirtSeen;
        public int Skirt = 64;
        public string? Tag;
        public int Clamped = 2;
        public int CellSize = 64;
        public double Reach = 1.0;
        public SampleMode Mode = SampleMode.Alpha;
    }

    private static CliOptionSet<State> BuildSet() =>
        new CliOptionSet<State>()
            .Flag("--enable", s => s.Enabled = true)
            .String("--name", (s, v) => s.Name = v)
            .NonEmptyString("--world", (s, v) => s.World = v, "--world needs a value.")
            .Int("--count", (s, v) => s.Count = v, "--count needs a non-negative integer.", min: 0)
            .IntPair("--coords", (s, x, y) => { s.X = x; s.Y = y; }, "--coords expects x,y.")
            .Double("--ratio", (s, v) => s.Ratio = v, "--ratio expects a finite number.")
            .Float("--scale", (s, v) => s.Scale = v, "--scale expects a non-negative finite number.", requireFinite: true, min: 0f)
            .OptionalInt("--skirt", s => s.SkirtSeen = true, (s, v) => s.Skirt = v, "--skirt expects 0 or more.", min: 0)
            .EqualsString("--tag=", (s, v) => s.Tag = v.Trim('"'))
            .EqualsInt("--clamp=", (s, v) => s.Clamped = v, "expected 0 to 5.", min: 0, max: 5, clamp: true)
            .EqualsInt("--cell=", (s, v) => s.CellSize = v, "expected 64 or 128.", validate: v => v is 64 or 128)
            .EqualsDouble("--reach=", (s, v) => s.Reach = v, "expected above 0.", requireFinite: true, min: 0, minExclusive: true)
            .EqualsEnum<SampleMode>("--mode=", (s, v) => s.Mode = v, "expected alpha or beta.");

    [Fact]
    public void ParsesFlagsValuesPairsAndEqualsOptions()
    {
        var state = new State();
        var warnings = new List<string>();
        var error = BuildSet().Parse(
            new[]
            {
                "--enable",
                "--name", "vault",
                "--world", "Commonwealth",
                "--count", "12",
                "--coords", " 3 , -4 ",
                "--ratio", "-2.5",
                "--scale", "0.75",
                "--skirt", "16",
                "--tag=\"quoted\"",
                "--clamp=99",
                "--cell=128",
                "--reach=4.5",
                "--mode=beta",
            },
            state,
            warnings.Add);

        Assert.Null(error);
        Assert.Empty(warnings);
        Assert.True(state.Enabled);
        Assert.Equal("vault", state.Name);
        Assert.Equal("Commonwealth", state.World);
        Assert.Equal(12, state.Count);
        Assert.Equal(3, state.X);
        Assert.Equal(-4, state.Y);
        Assert.Equal(-2.5, state.Ratio);
        Assert.Equal(0.75f, state.Scale);
        Assert.True(state.SkirtSeen);
        Assert.Equal(16, state.Skirt);
        Assert.Equal("quoted", state.Tag);
        Assert.Equal(5, state.Clamped);
        Assert.Equal(128, state.CellSize);
        Assert.Equal(4.5, state.Reach);
        Assert.Equal(SampleMode.Beta, state.Mode);
    }

    [Fact]
    public void MissingValueFollowedByFlagReportsFirstErrorAndStillParsesFollowingFlag()
    {
        var state = new State();
        var error = BuildSet().Parse(new[] { "--name", "--enable", "--count", "-1" }, state);

        Assert.Equal("--name is missing its value.", error);
        Assert.Null(state.Name);
        Assert.True(state.Enabled);
        Assert.Equal(-1, state.Count);
    }

    [Theory]
    [InlineData("--world", "   ")]
    [InlineData("--coords", "10")]
    [InlineData("--coords", "a,b")]
    [InlineData("--ratio", "NaN")]
    [InlineData("--ratio", "Infinity")]
    [InlineData("--scale", "-0.1")]
    [InlineData("--scale", "NaN")]
    [InlineData("--count", "-1")]
    public void InvalidValuesReturnOptionErrorAndKeepDefault(string flag, string value)
    {
        var state = new State();
        var error = BuildSet().Parse(new[] { flag, value }, state);

        Assert.StartsWith(flag, error, StringComparison.Ordinal);
        Assert.Equal("Default", state.World);
        Assert.Equal(-1, state.Count);
        Assert.Null(state.X);
        Assert.Equal(1.0, state.Ratio);
        Assert.Equal(1.0f, state.Scale);
    }

    [Fact]
    public void OptionalIntAllowsOmittedValueAtEndOrBeforeNextFlag()
    {
        var atEnd = new State();
        Assert.Null(BuildSet().Parse(new[] { "--skirt" }, atEnd));
        Assert.True(atEnd.SkirtSeen);
        Assert.Equal(64, atEnd.Skirt);

        var beforeFlag = new State();
        Assert.Null(BuildSet().Parse(new[] { "--skirt", "--enable" }, beforeFlag));
        Assert.True(beforeFlag.SkirtSeen);
        Assert.True(beforeFlag.Enabled);
        Assert.Equal(64, beforeFlag.Skirt);

        var invalid = new State();
        Assert.Equal("--skirt expects 0 or more.", BuildSet().Parse(new[] { "--skirt", "-2" }, invalid));
        Assert.Equal(64, invalid.Skirt);
    }

    [Theory]
    [InlineData("--cell=32", "Ignoring --cell=32: expected 64 or 128.")]
    [InlineData("--reach=0", "Ignoring --reach=0: expected above 0.")]
    [InlineData("--reach=NaN", "Ignoring --reach=NaN: expected above 0.")]
    [InlineData("--mode=gamma", "Ignoring --mode=gamma: expected alpha or beta.")]
    [InlineData("--mode=99", "Ignoring --mode=99: expected alpha or beta.")]
    public void InvalidEqualsOptionWarnsAndKeepsDefault(string token, string expectedWarning)
    {
        var state = new State();
        var warnings = new List<string>();
        var error = BuildSet().Parse(new[] { token }, state, warnings.Add);

        Assert.Null(error);
        Assert.Equal(new[] { expectedWarning }, warnings);
        Assert.Equal(64, state.CellSize);
        Assert.Equal(1.0, state.Reach);
        Assert.Equal(SampleMode.Alpha, state.Mode);
    }

    [Fact]
    public void NumericParsingUsesInvariantCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var state = new State();
            Assert.Null(BuildSet().Parse(new[] { "--scale", "1.5", "--ratio", "2.25" }, state));
            Assert.Equal(1.5f, state.Scale);
            Assert.Equal(2.25, state.Ratio);

            var bad = new State();
            Assert.StartsWith("--scale", BuildSet().Parse(new[] { "--scale", "1,5" }, bad), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void UnknownTokensInvokeCallbackWhenProvided()
    {
        var unknown = new List<string>();
        var state = new State();
        var error = BuildSet().Parse(new[] { "--enable", "positional", "--unknown" }, state, onUnknown: unknown.Add);

        Assert.Null(error);
        Assert.True(state.Enabled);
        Assert.Equal(new[] { "positional", "--unknown" }, unknown);
    }

    [Fact]
    public void EqualsOptionPrefixWithoutEqualsSignThrows()
    {
        Assert.Throws<ArgumentException>(() =>
            new CliOptionSet<State>().EqualsString("--tag", (_, _) => { }));
    }
}
}

namespace OpenCw.Ui.Tests.Services
{
using OpenCommonwealth.Core.Hkx;
using Xunit;


public class RigBuildReportPublicCiTests
{
    [Fact]
    public void ConcurrentWritersAreCountedExactly()
    {
        var report = new RigBuildReport(1000);
        Parallel.For(0, 1000, i =>
        {
            report.ItemBuilt();
            report.Problem($"p{i}");
        });
        Assert.Equal(1000, report.Built);
        Assert.Equal(1000, report.ProblemCount);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Prompts;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services;
using OpenCommonwealth.Tests;
using OpenCommonwealth;
using Radicle.Interop;
using System.Text;
using Xunit;

public sealed class ActionHintBarTests
{
    private static InMemoryActionHintSource Source(params ActionHintSpec[] specs)
    {
        var source = new InMemoryActionHintSource();
        source.Set(specs);
        return source;
    }

    private static ActionHintBarModel Synced(InMemoryActionHintSource source)
    {
        var model = new ActionHintBarModel(source);
        model.Sync();
        return model;
    }

    [Fact]
    public void Keyboard_mode_shows_the_key_and_controller_mode_the_fallback()
    {
        var source = Source(new ActionHintSpec("accept", "Enter", "A", "Choose"));
        var model = Synced(source);
        Assert.Equal("Enter", model.Items[0].Binding);
        Assert.Equal("Enter: Choose", model.Items[0].Caption);

        source.Controller = true;
        model.Sync();
        Assert.Equal("A", model.Items[0].Binding);
        Assert.Equal("A: Choose", model.Items[0].Caption);
    }

    [Fact]
    public void An_empty_binding_is_absent_and_nothing_is_invented()
    {
        var model = Synced(Source(new ActionHintSpec("back", "", "B", "Back")));

        Assert.Equal("", model.Items[0].Binding);
        Assert.Equal("Back", model.Items[0].Caption);
    }

    [Fact]
    public void Held_feedback_follows_the_pad_set_in_controller_mode_only()
    {
        var source = Source(new ActionHintSpec("a", "Enter", "A", "Choose", 3), new ActionHintSpec("b", "Esc", "B", "Back", 4));
        source.Held = new HashSet<int> { 3 };
        var model = Synced(source);
        Assert.All(model.Items, item => Assert.False(item.Held));

        source.Controller = true;
        model.Sync();
        Assert.Equal(new[] { true, false }, model.Items.Select(i => i.Held).ToArray());
    }

    [Fact]
    public void A_later_change_to_the_held_set_waits_for_the_next_sync_and_never_invokes_anything()
    {
        var held = new HashSet<int> { 3 };
        var source = Source(new ActionHintSpec("a", "Enter", "A", "Choose", 3));
        source.Controller = true;
        source.Held = held;
        var model = Synced(source);
        Assert.True(model.Items[0].Held);

        held.Clear();
        Assert.True(model.Items[0].Held);
        model.Sync();
        Assert.False(model.Items[0].Held);
        Assert.Empty(source.Invoked);
    }

    [Fact]
    public void Items_keep_the_source_order_and_text_changes_show_up_after_a_sync()
    {
        var source = Source(new ActionHintSpec("one", "1", "A", "First"), new ActionHintSpec("two", "2", "B", "Second"));
        var model = Synced(source);
        Assert.Equal(new[] { "one", "two" }, model.Items.Select(i => i.Name).ToArray());

        source.Set(new[] { new ActionHintSpec("two", "2", "B", "Second changed"), new ActionHintSpec("one", "1", "A", "First") });
        model.Sync();
        Assert.Equal(new[] { "two", "one" }, model.Items.Select(i => i.Name).ToArray());
        Assert.Equal("Second changed", model.Items[0].Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a.b")]
    [InlineData("a:b")]
    [InlineData("a@b")]
    [InlineData("a/b")]
    [InlineData("a\"b")]
    [InlineData("a%b")]
    [InlineData("a\nb")]
    public void Invalid_names_are_rejected_without_leaving_a_half_added_item(string name)
    {
        var model = Synced(Source(new ActionHintSpec(name, "K", "P", "Bad"), new ActionHintSpec("good", "K", "P", "Good")));

        Assert.Equal(new[] { "good" }, model.Items.Select(i => i.Name).ToArray());
        Assert.Equal(1, model.Rejected);
        Assert.False(model.Activate(name));
    }

    [Fact]
    public void A_duplicate_name_keeps_the_first_and_counts_the_second_as_rejected()
    {
        var model = Synced(Source(new ActionHintSpec("same", "K", "P", "First"), new ActionHintSpec("same", "J", "Q", "Second")));

        Assert.Single(model.Items);
        Assert.Equal("First", model.Items[0].Text);
        Assert.Equal(1, model.Rejected);
    }

    [Fact]
    public void A_missing_text_is_rejected_as_an_absent_action()
    {
        var model = Synced(Source(new ActionHintSpec("none", "K", "P", null!)));

        Assert.Empty(model.Items);
        Assert.Equal(1, model.Rejected);
    }

    [Fact]
    public void Activating_a_visible_enabled_hint_invokes_the_source_once()
    {
        var source = Source(new ActionHintSpec("accept", "Enter", "A", "Choose"), new ActionHintSpec("back", "Esc", "B", "Back"));
        var model = Synced(source);

        Assert.True(model.Activate("accept"));
        Assert.Equal(new[] { "accept" }, source.Invoked.ToArray());
    }

    [Fact]
    public void Hidden_disabled_and_unknown_hints_never_activate()
    {
        var source = Source(
            new ActionHintSpec("hidden", "H", "P", "Hidden", Visible: false),
            new ActionHintSpec("disabled", "D", "P", "Disabled", Enabled: false));
        var model = Synced(source);

        Assert.False(model.Activate("hidden"));
        Assert.False(model.Activate("disabled"));
        Assert.False(model.Activate("nothing"));
        Assert.Empty(source.Invoked);
        Assert.Equal(2, model.Items.Count);
    }

    [Fact]
    public void Syncing_hiding_and_disabling_never_invoke_an_action()
    {
        var source = Source(new ActionHintSpec("a", "A", "P", "Do"));
        var model = Synced(source);
        source.Set(new[] { new ActionHintSpec("a", "A", "P", "Do", Visible: false) });
        model.Sync();
        source.Set(new[] { new ActionHintSpec("a", "A", "P", "Do", Enabled: false) });
        model.Sync();
        source.Set(Array.Empty<ActionHintSpec>());
        model.Sync();

        Assert.Empty(source.Invoked);
    }

    [Fact]
    public void The_version_only_moves_when_what_is_shown_changes()
    {
        var source = Source(new ActionHintSpec("a", "A", "P", "Do"));
        var model = Synced(source);
        int version = model.Version;

        model.Sync();
        Assert.Equal(version, model.Version);

        source.Controller = true;
        model.Sync();
        Assert.NotEqual(version, model.Version);
    }

    [Fact]
    public void An_empty_source_gives_an_empty_bar()
    {
        var model = Synced(Source());

        Assert.Empty(model.Items);
        Assert.Equal(0, model.Rejected);
    }

    [Fact]
    public void The_activation_event_of_the_fake_reports_each_invocation()
    {
        var source = Source(new ActionHintSpec("a", "A", "P", "Do"));
        var seen = new List<string>();
        source.Activated += seen.Add;
        var model = Synced(source);

        model.Activate("a");
        model.Activate("a");

        Assert.Equal(new[] { "a", "a" }, seen);
    }
}








public class ActorFactionsTests
{
    const string Preston = "02A8A7:Fallout4.esm";
    const string Piper = "02A8A8:Fallout4.esm";
    static readonly FormKey Settlers = new("Fallout4.esm", 0x44);
    static readonly FormKey Gunners = new("Fallout4.esm", 0x55);
    static readonly string SettlersKey = RecordKey.Format(Settlers);
    static readonly string GunnersKey = RecordKey.Format(Gunners);

    static IReadOnlyDictionary<FormKey, int> Base(params (FormKey Faction, int Rank)[] rows) =>
        rows.ToDictionary(row => row.Faction, row => row.Rank);

    static IReadOnlyDictionary<string, byte[]> Section(string json) =>
        new Dictionary<string, byte[]> { [ActorFactions.SectionName] = Encoding.UTF8.GetBytes(json) };

    [Fact]
    public void Without_an_overlay_the_rank_is_the_base_rank_or_not_a_member()
    {
        var factions = new ActorFactions();

        Assert.Equal(2, factions.Rank(Preston, SettlersKey, Base((Settlers, 2))));
        Assert.Equal(ActorFactions.NotMember, factions.Rank(Preston, GunnersKey, Base((Settlers, 2))));
    }

    [Fact]
    public void Scripted_faction_relations_save_load_and_clear_with_the_actor_factions()
    {
        var saved = new ActorFactions();
        saved.Stances.Set(SettlersKey, GunnersKey, FactionStance.Enemy);

        Assert.False(saved.IsEmpty);
        var loaded = new ActorFactions();
        loaded.Apply(saved.Sections());
        Assert.Equal(FactionStance.Enemy, loaded.Stances.Strongest([SettlersKey.ToLowerInvariant()], [GunnersKey]));
        Assert.Null(loaded.Stances.Strongest([GunnersKey], [SettlersKey]));
        loaded.Clear();
        Assert.True(loaded.IsEmpty);
        Assert.Throws<FormatException>(() => ActorFactions.Parse(Section(
            "{\"version\":1,\"rows\":[],\"relations\":[{\"from\":\"a\",\"to\":\"b\",\"stance\":\"9\"}]}")));
        Assert.Throws<FormatException>(() => ActorFactions.Parse(Section("{\"version\":1,\"rows\":[],\"relations\":{}}")));
    }

    [Fact]
    public void Merged_memberships_include_what_scripts_changed_for_that_actor_only()
    {
        var factions = new ActorFactions();
        factions.SetRank(Preston, GunnersKey, 1);
        factions.Leave(Preston, SettlersKey);

        Assert.Equal(Base((Gunners, 1)), factions.Merge(Preston, Base((Settlers, 2))));
        Assert.Equal(Base((Settlers, 2)), factions.Merge(Piper, Base((Settlers, 2))));
    }

    [Fact]
    public void An_overlay_is_per_actor()
    {
        var factions = new ActorFactions();
        factions.SetRank(Preston, GunnersKey, 1);

        Assert.Equal(1, factions.Rank(Preston, GunnersKey, Base()));
        Assert.Equal(ActorFactions.NotMember, factions.Rank(Piper, GunnersKey, Base()));
    }

    [Fact]
    public void Leaving_hides_a_base_faction_and_joining_again_restores_it()
    {
        var factions = new ActorFactions();

        Assert.True(factions.Leave(Preston, SettlersKey));
        Assert.Equal(ActorFactions.NotMember, factions.Rank(Preston, SettlersKey, Base((Settlers, 2))));
        Assert.Equal(2, factions.Rank(Piper, SettlersKey, Base((Settlers, 2))));

        factions.SetRank(Preston, SettlersKey, 0);
        Assert.Equal(0, factions.Rank(Preston, SettlersKey, Base((Settlers, 2))));
    }

    [Fact]
    public void Keys_are_compared_ignoring_case_and_a_negative_rank_is_refused()
    {
        var factions = new ActorFactions();

        Assert.False(factions.SetRank(Preston, SettlersKey, -1));
        Assert.False(factions.SetRank("", SettlersKey, 1));
        Assert.True(factions.IsEmpty);
        factions.SetRank(Preston.ToLowerInvariant(), GunnersKey.ToLowerInvariant(), 3);

        Assert.Equal(3, factions.Rank(Preston.ToLowerInvariant(), GunnersKey.ToUpperInvariant(), Base()));
        Assert.Equal(3, factions.Changed(Preston.ToLowerInvariant(), GunnersKey));
    }

    [Fact]
    public void An_actor_key_written_without_leading_zeros_is_the_same_actor()
    {
        var factions = new ActorFactions();

        factions.SetRank("2A8A7:Fallout4.esm", GunnersKey, 3);

        Assert.Equal(3, factions.Changed(Preston, GunnersKey));
        Assert.Equal(3, factions.Rank("2a8a7:fallout4.esm", GunnersKey, Base()));
    }

    [Fact]
    public void An_empty_overlay_writes_no_section()
    {
        Assert.Empty(new ActorFactions().Sections());
    }

    [Fact]
    public void The_overlay_round_trips_through_its_section_including_a_left_faction()
    {
        var saved = new ActorFactions();
        saved.SetRank(Preston, GunnersKey, 4);
        saved.Leave(Preston, SettlersKey);
        saved.SetRank(Piper, SettlersKey, 1);

        var loaded = new ActorFactions();
        loaded.Apply(saved.Sections());

        Assert.Equal(4, loaded.Changed(Preston, GunnersKey));
        Assert.Equal(ActorFactions.NotMember, loaded.Changed(Preston, SettlersKey));
        Assert.Equal(1, loaded.Changed(Piper, SettlersKey));
        Assert.Null(loaded.Changed(Piper, GunnersKey));
    }

    [Fact]
    public void Applying_a_save_without_the_section_clears_the_overlay()
    {
        var factions = new ActorFactions();
        factions.SetRank(Preston, GunnersKey, 4);

        factions.Apply(new Dictionary<string, byte[]>());

        Assert.True(factions.IsEmpty);
        Assert.Empty(ActorFactions.Parse(new Dictionary<string, byte[]>()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":3,\"rows\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"rows\":[{\"actor\":\"\",\"faction\":\"000044:Fallout4.esm\",\"rank\":1}]}")]
    [InlineData("{\"version\":1,\"rows\":[{\"actor\":\"02A8A7:Fallout4.esm\",\"faction\":\"\",\"rank\":1}]}")]
    [InlineData("{\"version\":1,\"rows\":[{\"actor\":\"02A8A7:Fallout4.esm\",\"faction\":\"000044:Fallout4.esm\",\"rank\":-2}]}")]
    [InlineData("{\"version\":1,\"rows\":[{\"actor\":\"02A8A7:Fallout4.esm\",\"faction\":\"000044:Fallout4.esm\"}]}")]
    public void A_malformed_or_unknown_version_section_throws_and_keeps_the_current_overlay(string json)
    {
        var factions = new ActorFactions();
        factions.SetRank(Preston, GunnersKey, 4);

        Assert.Throws<FormatException>(() => factions.Apply(Section(json)));
        Assert.Throws<FormatException>(() => ActorFactions.Parse(Section(json)));

        Assert.Equal(4, factions.Changed(Preston, GunnersKey));
    }
}







public class BoundedLruTests
{
    [Fact]
    public void EvictsTheLeastRecentlyUsedEntryAtCapacity()
    {
        var lru = new BoundedLru<string, int?>(2, StringComparer.OrdinalIgnoreCase);
        lru.Set("a", 1);
        lru.Set("b", 2);
        Assert.True(lru.TryGet("A", out _));
        lru.Set("c", 3);
        Assert.False(lru.TryGet("b", out _));
        Assert.True(lru.TryGet("a", out var a) && a == 1);
        Assert.True(lru.TryGet("c", out _));
        Assert.Equal(2, lru.Count);
    }

    [Fact]
    public void SessionChangeClearsEntriesUnderTheSameLock()
    {
        var lru = new BoundedLru<string, int>(2);
        lru.Set(1, "a", 1);
        Assert.True(lru.TryGet(1, "a", out var value) && value == 1);
        lru.Set(2, "b", 2);
        Assert.False(lru.TryGet(2, "a", out _));
        Assert.True(lru.TryGet(2, "b", out var b) && b == 2);
    }

    [Fact]
    public void KeepsNullValuesAndOverwritesWithoutGrowing()
    {
        var lru = new BoundedLru<string, string?>(2);
        lru.Set("a", null);
        lru.Set("a", "x");
        lru.Set("b", null);
        Assert.Equal(2, lru.Count);
        Assert.True(lru.TryGet("b", out var b) && b is null);
        lru.Clear();
        Assert.Equal(0, lru.Count);
        Assert.False(lru.TryGet("a", out _));
    }

    [Fact]
    public void TryAddEvictsTheLeastRecentlyAddedEntryAtCapacity()
    {
        var lru = new BoundedLru<string, bool>(2);
        for (int i = 0; i < 1000; i++) Assert.True(lru.TryAdd(7, $"k{i}", true));
        Assert.Equal(2, lru.Count);
        Assert.True(lru.TryGet(7, "k999", out _));
        Assert.False(lru.TryGet(7, "k0", out _));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.World;
using Xunit;


public sealed class LiveInputLayerServiceTests
{
    [Fact]
    public void LiveAndServicePathsShareControlsWithoutConfusingRunningAndTravel()
    {
        var locks = new PlayerControlLock();
        var travel = new FastTravelState(_ => null);
        var service = new LiveInputLayerService(locks, travel);
        var first = service.CreateLayer(InputLayerFlags.FastTravel | InputLayerFlags.Movement, "first");
        var id = PlayerControlLock.LayerPrefix + first;
        Assert.True(locks.MovementDisabled);
        Assert.False(locks.RunningDisabled);
        Assert.False(service.IsFastTravelEnabled());
        locks.Disable(id, PlayerControlMask.Running | PlayerControlMask.Looking);
        Assert.False(service.IsControlEnabled(InputLayerFlags.Looking));
        Assert.True(service.SetLayerFlags(first, InputLayerFlags.None));
        Assert.False(locks.RunningDisabled);
        Assert.True(service.IsFastTravelEnabled());
        Assert.True(service.IsControlEnabled(InputLayerFlags.Looking));
        locks.Disable(PlayerControlLock.GameLayerId, PlayerControlMask.Movement);
        Assert.False(service.IsControlEnabled(InputLayerFlags.Movement));
    }

    [Fact]
    public void OverlappingLayersAndGlobalTravelPermissionRemainIndependent()
    {
        var locks = new PlayerControlLock();
        var travel = new FastTravelState(_ => null);
        var service = new LiveInputLayerService(locks, travel);
        var first = service.CreateLayer(InputLayerFlags.Movement | InputLayerFlags.FastTravel, "first");
        var second = service.CreateLayer(InputLayerFlags.Movement | InputLayerFlags.FastTravel, "second");
        Assert.True(service.ReleaseLayer(first));
        Assert.True(locks.MovementDisabled);
        Assert.False(service.IsFastTravelEnabled());
        travel.Enabled = false;
        Assert.True(service.ReleaseLayer(second));
        Assert.False(locks.MovementDisabled);
        Assert.False(service.IsFastTravelEnabled());
        Assert.True(service.SetFastTravelEnabled(true));
        Assert.True(travel.Enabled);
        Assert.True(service.IsFastTravelEnabled());
    }

    [Fact]
    public void GeneratedCreateInteroperatesWithLegacyDeleteAndSharesTravelState()
    {
        var locks = new PlayerControlLock();
        var travel = new FastTravelState(_ => null);
        var service = new LiveInputLayerService(locks, travel);
        var created = service.CreateLayer(InputLayerFlags.None, "Papyrus");
        Assert.True(locks.Delete(PlayerControlLock.LayerPrefix + created));
        Assert.False(locks.Delete(PlayerControlLock.LayerPrefix + created));
        Assert.True(service.IsFastTravelEnabled());
        travel.Enabled = false;
        Assert.False(service.IsFastTravelEnabled());
        travel.Enabled = true;
        Assert.True(service.SetFastTravelEnabled(false));
        Assert.False(travel.Enabled);
        Assert.False(service.IsFastTravelEnabled());
    }

    [Fact]
    public void ResetAndEmptyLayersSurviveSaveButDeletedLayersDoNot()
    {
        var locks = new PlayerControlLock();
        var service = new LiveInputLayerService(locks, new FastTravelState(_ => null));
        var first = service.CreateLayer(InputLayerFlags.Movement | InputLayerFlags.FastTravel, "first");
        var empty = service.CreateLayer(InputLayerFlags.None, "empty");
        var deleted = service.CreateLayer(InputLayerFlags.None, "deleted");
        locks.Reset(PlayerControlLock.LayerPrefix + first);
        Assert.True(service.ReleaseLayer(deleted));
        var restored = new PlayerControlLock();
        restored.Apply(locks.Sections());
        var afterLoad = new LiveInputLayerService(restored, new FastTravelState(_ => null));
        Assert.True(afterLoad.SetLayerFlags(first, InputLayerFlags.FastTravel));
        Assert.True(afterLoad.SetPlayerMovementEnabled(empty, false));
        Assert.False(afterLoad.SetLayerFlags(deleted, InputLayerFlags.Movement));
        Assert.False(afterLoad.IsFastTravelEnabled());
        Assert.True(restored.MovementDisabled);
        var again = new PlayerControlLock();
        again.Apply(restored.Sections());
        Assert.True(again.FastTravelDisabled);
    }
}
}

namespace OpenCw.Ui.Tests
{
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services;
using Xunit;


public class WorldspaceManifestWriteTests
{
    [Fact]
    public void Manifest_keeps_unread_cell_metadata_only_for_the_same_cell_and_scene()
    {
        var root = TempDir();
        Directory.CreateDirectory(Path.Combine(root, "cells"));
        try
        {
            File.WriteAllText(Path.Combine(root, "cells", "cell_0_0.tscn"), "old scene");
            File.WriteAllText(Path.Combine(root, "cells", "cell_1_0.tscn"), "different scene");
            var previous = new JObject { ["cells"] = new JArray(
                new JObject { ["grid"] = new JArray(0, 0), ["formKey"] = "000801:Fallout4.esm", ["scene"] = "cells/cell_0_0.tscn", ["hasLand"] = true, ["refCount"] = 42, ["compileStamp"] = "old stamp" },
                new JObject { ["grid"] = new JArray(1, 0), ["formKey"] = "000802:Fallout4.esm", ["scene"] = "cells/cell_1_0.tscn", ["hasLand"] = true, ["refCount"] = 99 }) };
            var priorCells = previous["cells"]!.Cast<JObject>().ToDictionary(
                e => ((int)e["grid"]![0]!, (int)e["grid"]![1]!),
                e => e);

            var cells = new (ManifestCellWrite.CellInput Cell, bool InvalidateStamp)[]
            {
                (new ManifestCellWrite.CellInput(0, 0, "000801:Fallout4.esm", null, "cells/cell_0_0.tscn", false, 0, null, true, true), true),
                (new ManifestCellWrite.CellInput(1, 0, "000803:Fallout4.esm", null, "cells/cell_1_0.tscn", true, 19, null, true, true), false),
            };
            var saved = new JArray(cells.Select(pair => Publish(priorCells, pair.Cell, pair.InvalidateStamp)));

            Assert.True((bool)saved[0]!["hasLand"]!);
            Assert.Equal(42, (int)saved[0]!["refCount"]!);
            Assert.Equal("cells/cell_0_0.tscn", (string?)saved[0]!["scene"]);
            Assert.Null(saved[0]!["compileStamp"]);
            Assert.False((bool)saved[1]!["hasLand"]!);
            Assert.Equal(0, (int)saved[1]!["refCount"]!);
            Assert.Equal(JTokenType.Null, saved[1]!["scene"]!.Type);

            var keptStamp = Publish(priorCells, cells[0].Cell, invalidateStamp: false);
            Assert.Equal("old stamp", (string?)keptStamp["compileStamp"]);

            var rewritten = new JArray(cells.Select(pair => Publish(priorCells, pair.Cell, pair.InvalidateStamp)));
            Assert.Equal(JTokenType.Null, rewritten[1]!["scene"]!.Type);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    static JObject Publish(IReadOnlyDictionary<(int, int), JObject> priorCells, ManifestCellWrite.CellInput cell, bool invalidateStamp)
    {
        priorCells.TryGetValue((cell.GridX, cell.GridY), out var old);
        return ManifestCellWrite.Publish(old, cell, old, null, invalidateStamp);
    }

    static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "opencw-manifest-write-" + Guid.NewGuid().ToString("N"));
}
}
