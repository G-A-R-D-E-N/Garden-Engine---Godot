using System.Numerics;
using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using LockKind = Radicle.Interop.Native.LockKind;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests
{

public sealed class LockpickArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(
        Encoding.UTF8.GetBytes("$Lock\tLock\n$Lockpicks Left\tBobby Pins Remaining\n$Rotate Pick\tRotate Pick\n$Rotate Lock\tRotate Lock\n$Exit\tExit\n$Master\tMaster\n"));

    private static LockpickMenuModel Model(int pins = 5, LockLevel level = LockLevel.Expert)
    {
        var session = new FakeLockpickSession { ViewValue = new LockpickView(level, 0, 0, 100, pins, false, LockpickPhase.Active) };
        return new LockpickMenuModel(session);
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(-3, "0")]
    [InlineData(1, "1")]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    [InlineData(5000, "99+")]
    public void The_pin_count_caps_at_99_plus_from_100(int pins, string expected) =>
        Assert.Equal(expected, LockpickArt.PinCount(pins));

    [Fact]
    public void The_level_is_the_translated_level_then_lock_uppercased_and_the_pins_lead_with_the_count()
    {
        var b = LockpickArt.Build(Model(7, LockLevel.Master), Words);

        Assert.Equal("MASTER LOCK", b.Text[LockpickArt.LevelField]);
        Assert.Equal("7 Bobby Pins Remaining", b.Text[LockpickArt.PinsField]);
    }

    [Fact]
    public void A_level_missing_from_the_table_is_shown_cleaned_and_uppercased()
    {
        var b = LockpickArt.Build(Model(1, LockLevel.Novice), Words);

        Assert.Equal("NOVICE LOCK", b.Text[LockpickArt.LevelField]);
    }

    [Theory]
    [InlineData(99, "99 Bobby Pins Remaining")]
    [InlineData(100, "99+ Bobby Pins Remaining")]
    [InlineData(250, "99+ Bobby Pins Remaining")]
    public void The_pin_field_shows_99_plus_from_a_hundred_pins(int pins, string expected)
    {
        var b = LockpickArt.Build(Model(pins), Words);

        Assert.Equal(expected, b.Text[LockpickArt.PinsField]);
    }

    [Fact]
    public void The_debug_display_is_hidden_and_never_bound_to_text()
    {
        var b = LockpickArt.Build(Model(), Words);

        Assert.Contains(LockpickArt.DebugDisplay, b.Hide);
        Assert.DoesNotContain(b.Text.Keys, path => path.StartsWith(LockpickArt.DebugDisplay));
    }

    [Fact]
    public void The_stage_must_hold_both_fields_and_the_hint_bar()
    {
        Assert.Equal(new[] { LockpickArt.LevelField, LockpickArt.PinsField, LockpickArt.HintBar }, LockpickArt.Required);
        Assert.All(LockpickArt.Required, path => Assert.StartsWith(LockpickArt.Root, path));
    }

    [Fact]
    public void A_pin_change_changes_the_binding_signature_and_an_unchanged_model_does_not()
    {
        var model = Model(5);

        Assert.Equal(LockpickArt.Build(model, Words).Signature(), LockpickArt.Build(model, Words).Signature());
        Assert.NotEqual(LockpickArt.Build(Model(5), Words).Signature(), LockpickArt.Build(Model(4), Words).Signature());
    }

    [Fact]
    public void The_exit_hint_is_a_back_hint_with_the_translated_exit_label_on_both_devices()
    {
        var model = Model();

        var keyboard = LockpickArt.Build(model, Words);
        model.NoteDevice(true);
        var pad = LockpickArt.Build(model, Words);

        var hint = Assert.Single(LockpickArt.Hints(true, Words));
        Assert.Equal(MenuInputAction.Back, hint.Action);
        Assert.Equal("Exit", hint.Label);
        var kbHints = Assert.Single(keyboard.HintBars).Hints;
        Assert.Equal(["Rotate Pick", "Rotate Lock", "Exit"], kbHints.Select(h => h.Text));
        Assert.Equal("Mouse", kbHints[0].Key);
        Assert.Equal(("A", "D"), (kbHints[1].Key, kbHints[1].Key2));
        Assert.All(kbHints, h => Assert.True(h.Enabled));
        var padHints = Assert.Single(pad.HintBars).Hints;
        Assert.Equal(["Rotate Pick", "Rotate Lock", "Exit"], padHints.Select(h => h.Text));
        Assert.Equal("LS", padHints[0].Key);
        Assert.Equal(['H', 'A', 'B'], padHints.Select(h => h.Glyph));
        var noPins = LockpickArt.Build(Model(0), Words);
        var noPinHints = Assert.Single(noPins.HintBars).Hints;
        Assert.False(noPinHints[0].Enabled);
        Assert.False(noPinHints[1].Enabled);
        Assert.True(noPinHints[1].Enabled2);
        Assert.True(noPinHints[2].Enabled);
        Assert.NotEqual(keyboard.Signature(), pad.Signature());
        Assert.Contains(LockpickArt.HintBar, pad.Show);
    }

    [Fact]
    public void The_exit_hint_disappears_and_the_bar_is_hidden_once_the_lock_is_solved()
    {
        var session = new FakeLockpickSession();
        var model = new LockpickMenuModel(session);
        session.SetPhase(LockpickPhase.Solved);
        model.Tick(0.1);

        Assert.Equal(LockpickMenuPhase.Unlocking, model.Phase);
        Assert.Empty(LockpickArt.Hints(model.CanExit, Words));
        var b = LockpickArt.Build(model, Words);
        Assert.Empty(b.HintBars);
        Assert.Contains(LockpickArt.HintBar, b.Hide);
    }
}

public class LockpickGap9Tests
{
    static (LockpickMenuModel Model, FakeLockpickSession Session, List<(LockpickOutcome Outcome, int Broken)> Closed) Open(
        LockpickOptions? options = null, double initialStick = 0)
    {
        var session = new FakeLockpickSession();
        var model = new LockpickMenuModel(session, options, initialStick);
        var closed = new List<(LockpickOutcome, int)>();
        model.Closed += (outcome, broken) => closed.Add((outcome, broken));
        return (model, session, closed);
    }

    [Fact]
    public void Default_options_carry_the_tuned_constants()
    {
        var options = new LockpickOptions();

        Assert.Equal(0.25, options.MouseDegreesPerPixel);
        Assert.Equal(0.15, options.StickDeadZone);
        Assert.Equal(400.0, options.StickDegreesPerSecond);
        Assert.Equal(1.5, options.UnlockDelay);
    }

    [Fact]
    public void Mouse_degrees_per_pixel_scales_the_pick_movement_and_zero_motion_is_not_forwarded()
    {
        var (model, session, _) = Open(new LockpickOptions { MouseDegreesPerPixel = 0.5 });

        model.MovePickMouse(10);
        model.MovePickMouse(-3);
        model.MovePickMouse(0);
        model.MovePickMouse(double.PositiveInfinity);

        Assert.Equal(3.5, session.Moved);
    }

    [Fact]
    public void Stick_exactly_on_the_dead_zone_edge_moves_and_just_below_it_does_not()
    {
        var (model, session, _) = Open();

        model.SetStick(0.1499);
        model.Tick(1);
        Assert.Equal(0.0, session.Moved);

        model.SetStick(0.15);
        model.Tick(1);
        Assert.Equal(0.15 * 0.15 * 0.15 * 400, session.Moved, 9);
    }

    [Fact]
    public void A_custom_dead_zone_is_honoured_in_both_directions()
    {
        var (model, session, _) = Open(new LockpickOptions { StickDeadZone = 0.5 });

        model.SetStick(0.4);
        model.Tick(1);
        model.SetStick(-0.4);
        model.Tick(1);
        Assert.Equal(0.0, session.Moved);

        model.SetStick(-0.5);
        model.Tick(1);
        Assert.Equal(-0.125 * 400, session.Moved, 9);
    }

    [Fact]
    public void Stick_degrees_per_second_and_the_tick_length_scale_the_movement()
    {
        var (model, session, _) = Open(new LockpickOptions { StickDegreesPerSecond = 100 });

        model.SetStick(1);
        model.Tick(0.5);
        model.Tick(0.25);

        Assert.Equal(75.0, session.Moved, 9);
    }

    [Fact]
    public void A_stick_that_starts_exactly_on_the_dead_zone_edge_is_not_armed_until_it_returns_to_neutral()
    {
        var (model, session, _) = Open(initialStick: 0.15);
        model.SetStick(0.15);
        model.Tick(1);
        Assert.Equal(0.0, session.Moved);

        model.SetStick(0.14);
        model.SetStick(1);
        model.Tick(1);
        Assert.Equal(400.0, session.Moved, 9);

        var (armedModel, armedSession, _) = Open(initialStick: 0.1499);
        armedModel.SetStick(1);
        armedModel.Tick(1);
        Assert.Equal(400.0, armedSession.Moved, 9);
    }

    [Fact]
    public void A_non_finite_stick_value_counts_as_neutral_and_moves_nothing()
    {
        var (model, session, _) = Open(initialStick: 1);

        model.SetStick(double.NaN);
        model.Tick(1);
        Assert.Equal(0.0, session.Moved);

        model.SetStick(1);
        model.Tick(1);
        Assert.Equal(400.0, session.Moved, 9);
    }

    [Fact]
    public void The_stick_does_not_move_the_pick_while_unlocking()
    {
        var (model, session, _) = Open();
        session.OnStep = s => s.SetPhase(LockpickPhase.Solved);
        model.SetStick(1);
        model.Tick(0.1);
        Assert.Equal(40.0, session.Moved, 9);
        Assert.Equal(LockpickMenuPhase.Unlocking, model.Phase);

        model.Tick(0.1);
        model.MovePickMouse(100);

        Assert.Equal(40.0, session.Moved, 9);
    }

    [Fact]
    public void Unlock_delay_counts_across_ticks_and_closes_only_when_strictly_exceeded()
    {
        var (model, session, closed) = Open(new LockpickOptions { UnlockDelay = 3 });
        session.OnStep = s => s.SetPhase(LockpickPhase.Solved);

        model.Tick(0.5);
        model.Tick(1);
        model.Tick(1);
        model.Tick(1);
        Assert.Empty(closed);
        Assert.Equal(LockpickMenuPhase.Unlocking, model.Phase);

        model.Tick(0.001);

        Assert.Equal(new[] { (LockpickOutcome.Unlocked, 0) }, closed);
        Assert.Equal(LockpickMenuPhase.Closed, model.Phase);
        Assert.Equal(LockpickOutcome.Unlocked, model.Outcome);
    }

    [Fact]
    public void A_zero_unlock_delay_closes_on_the_tick_after_the_solve()
    {
        var (model, session, closed) = Open(new LockpickOptions { UnlockDelay = 0 });
        session.OnStep = s => s.SetPhase(LockpickPhase.Solved);

        model.Tick(0.1);
        Assert.Empty(closed);

        model.Tick(0.01);
        Assert.Equal(new[] { (LockpickOutcome.Unlocked, 0) }, closed);
    }

    [Fact]
    public void Unlocking_steps_the_session_with_zero_turn_and_clears_held_keys()
    {
        var (model, session, _) = Open();
        session.OnStep = s => s.SetPhase(LockpickPhase.Solved);
        model.SetTurn(LockpickTurnKey.PadA, true);
        model.Tick(0.1);
        model.Tick(0.2);

        Assert.Equal(new[] { (1.0, 0.1), (0.0, 0.2) }, session.Steps);
    }

    [Fact]
    public void Right_stick_turns_the_lock_until_both_axes_return_to_neutral()
    {
        var (model, session, _) = Open();

        model.SetTurnStick(LockpickTurnKey.PadStickX, 0.1);
        model.Tick(0.1);
        model.SetTurnStick(LockpickTurnKey.PadStickX, -0.8);
        model.SetTurnStick(LockpickTurnKey.PadStickY, 0.8);
        model.Tick(0.1);
        model.SetTurnStick(LockpickTurnKey.PadStickX, 0);
        model.Tick(0.1);
        model.SetTurnStick(LockpickTurnKey.PadStickY, 0);
        model.Tick(0.1);

        Assert.Equal(new[] { 0.0, 1.0, 1.0, 0.0 }, session.Steps.Select(step => step.Item1));
        Assert.True(model.UsingController);
    }

    [Fact]
    public void Centred_stick_releases_the_turn_with_no_dead_zone_and_keeps_the_keyboard_hint()
    {
        var (model, session, _) = Open(new LockpickOptions { StickDeadZone = 0 });

        model.SetTurnStick(LockpickTurnKey.PadStickX, 0);
        model.Tick(0.1);

        Assert.Equal(0.0, Assert.Single(session.Steps).Item1);
        Assert.False(model.UsingController);
    }

    [Theory]
    [InlineData(100, "99+ PINS LEFT")]
    [InlineData(99, "99 PINS LEFT")]
    [InlineData(2, "2 PINS LEFT")]
    [InlineData(1, "1 PIN LEFT")]
    [InlineData(0, "0 PINS LEFT")]
    [InlineData(-3, "0 PINS LEFT")]
    public void Pin_text_pluralises_caps_and_never_goes_negative(int pins, string expected)
    {
        var (model, session, _) = Open();
        session.SetPins(pins);

        Assert.Equal(expected, model.PinsText);
    }

    [Theory]
    [InlineData(LockLevel.Novice, "NOVICE LOCK")]
    [InlineData(LockLevel.Advanced, "ADVANCED LOCK")]
    [InlineData(LockLevel.Expert, "EXPERT LOCK")]
    [InlineData(LockLevel.Master, "MASTER LOCK")]
    public void Title_names_the_lock_level_in_capitals(LockLevel level, string expected)
    {
        var (model, session, _) = Open();
        session.ViewValue = session.ViewValue with { Level = level };

        Assert.Equal(expected, model.Title);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_tick_with_no_usable_duration_does_nothing(double seconds)
    {
        var (model, session, closed) = Open();
        model.SetStick(1);

        model.Tick(seconds);

        Assert.Empty(session.Steps);
        Assert.Equal(0.0, session.Moved);
        Assert.Empty(closed);
    }

    [Fact]
    public void Changed_fires_once_per_live_tick_and_only_when_the_device_really_changes()
    {
        var (model, _, _) = Open();
        int changed = 0;
        model.Changed += () => changed++;

        model.NoteDevice(false);
        Assert.Equal(0, changed);

        model.NoteDevice(true);
        Assert.Equal(1, changed);
        Assert.True(model.UsingController);

        model.Tick(0.1);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Refusal_without_a_reason_falls_back_to_the_option_text()
    {
        var rules = new FakeLockpickRules { Entry = new LockpickEntry(string.Empty, null) };

        Assert.Null(LockpickMenuModel.TryOpen(rules, "door1", out string reason));
        Assert.Equal("This lock cannot be picked.", reason);

        Assert.Null(LockpickMenuModel.TryOpen(rules, "door1", out reason, new LockpickOptions { RefusedText = "Nope." }));
        Assert.Equal("Nope.", reason);
    }
}

public sealed class LockpickRigTests
{
    private static readonly float Quarter = MathF.Sqrt(0.5f);

    private static Dictionary<string, Matrix4x4> None => new();

    private static void Near(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(Vector3.Distance(expected, actual), 0f, 1e-4f);
    }

    private static List<LockpickRigNode> Chain() =>
    [
        new("frame", null, Matrix4x4.CreateTranslation(0, 14.6f, 0)),
        new("lock", "frame", Matrix4x4.CreateTranslation(5, 0, 0)),
        new("screwdriver", "lock", Matrix4x4.CreateTranslation(0, 0, 2)),
    ];

    [Fact]
    public void The_rest_pose_gives_identity_for_every_node()
    {
        var deltas = LockpickRig.Deltas(Chain(), None, 1f);

        Assert.Equal(3, deltas.Count);
        foreach (var delta in deltas.Values)
            Near(new Vector3(3, -4, 5), Vector3.Transform(new Vector3(3, -4, 5), delta));
    }

    [Fact]
    public void A_moved_parent_carries_every_descendant_with_the_nif_to_godot_axis_change()
    {
        var posed = new Dictionary<string, Matrix4x4> { ["frame"] = Matrix4x4.CreateTranslation(0, 14.6f, 10) };

        var deltas = LockpickRig.Deltas(Chain(), posed, 0.5f);

        foreach (var name in new[] { "frame", "lock", "screwdriver" })
            Near(new Vector3(0, 5, 0), Vector3.Transform(Vector3.Zero, deltas[name]));
    }

    [Fact]
    public void A_parent_that_the_sequence_moved_is_composed_with_the_posed_child_not_the_rest_chain()
    {
        var posed = new Dictionary<string, Matrix4x4>
        {
            ["frame"] = Matrix4x4.CreateTranslation(0, 14.6f, 10),
            ["lock"] = Matrix4x4.CreateTranslation(5, 0, 4),
        };

        var deltas = LockpickRig.Deltas(Chain(), posed, 1f);

        Near(new Vector3(0, 14, 0), Vector3.Transform(Vector3.Zero, deltas["lock"]));
        Near(new Vector3(0, 14, 0), Vector3.Transform(Vector3.Zero, deltas["screwdriver"]));
        Near(new Vector3(0, 10, 0), Vector3.Transform(Vector3.Zero, deltas["frame"]));
    }

    [Fact]
    public void A_local_quarter_turn_about_nif_z_is_a_turn_about_godot_y_around_the_node_origin()
    {
        var nodes = new List<LockpickRigNode>
        {
            new("frame", null, Matrix4x4.Identity),
            new("lock", "frame", Matrix4x4.CreateTranslation(5, 0, 0)),
        };
        var posed = new Dictionary<string, Matrix4x4> { ["lock"] = LockpickRig.Local(new Vector3(5, 0, 0), new Vector4(Quarter, 0, 0, Quarter), 1f) };

        var delta = LockpickRig.Deltas(nodes, posed, 1f)["lock"];

        Near(new Vector3(5, 0, 0), Vector3.Transform(new Vector3(5, 0, 0), delta));
        Near(new Vector3(5, 0, -1), Vector3.Transform(new Vector3(6, 0, 0), delta));
    }

    [Fact]
    public void A_node_with_a_missing_parent_or_a_cycle_still_resolves()
    {
        var nodes = new List<LockpickRigNode>
        {
            new("a", "b", Matrix4x4.Identity),
            new("b", "a", Matrix4x4.Identity),
            new("c", "ghost", Matrix4x4.Identity),
        };

        Assert.Equal(3, LockpickRig.Deltas(nodes, None, 1f).Count);
    }

    [Fact]
    public void The_pivot_is_the_posed_node_origin_in_godot_axes()
    {
        var posed = new Dictionary<string, Matrix4x4> { ["lock"] = Matrix4x4.CreateTranslation(5, 1, 2) };

        var pivot = LockpickRig.Pivot(Chain(), posed, "lock", 2f);

        Near(new Vector3(10, 4, -2 * 15.6f), pivot);
    }

    [Fact]
    public void An_unknown_pivot_node_is_the_origin()
    {
        Assert.Equal(Vector3.Zero, LockpickRig.Pivot(Chain(), None, "nope", 1f));
    }

    [Fact]
    public void The_pick_turn_keeps_its_pivot_fixed_and_is_identity_at_zero_degrees()
    {
        var pivot = new Vector3(1, 2, 3);

        Near(pivot, Vector3.Transform(pivot, LockpickRig.PickTurn(pivot, 37)));
        Near(new Vector3(9, 8, 7), Vector3.Transform(new Vector3(9, 8, 7), LockpickRig.PickTurn(pivot, 0)));
        var turned = Vector3.Transform(pivot + Vector3.UnitX, LockpickRig.PickTurn(pivot, 90)) - pivot;
        Near(Vector3.UnitY * LockpickRig.PickSignUnverified, turned);
    }

    private static LockpickAnimator Animator() => new(1.0, 1.0, 0.5, 1.5, 3.0);

    [Fact]
    public void The_pin_plays_its_intro_then_holds_at_the_intro_end()
    {
        var animator = Animator();

        animator.Tick(0.4, false);
        Assert.Equal(LockpickPinClip.Intro, animator.Clip);
        Assert.Equal(LockpickAnimator.IntroName, animator.PinSequence);
        Assert.Equal(0.4, animator.PinTime, 6);

        animator.Tick(0.7, false);
        Assert.Equal(LockpickPinClip.Hold, animator.Clip);
        Assert.Equal(1.0, animator.PinTime, 6);
        Assert.True(animator.PickFollows);
    }

    [Fact]
    public void Stress_plays_the_damage_clip_and_release_returns_to_hold()
    {
        var animator = Animator();
        animator.Tick(1.5, false);

        animator.Tick(0.1, true);
        Assert.Equal(LockpickPinClip.Damage, animator.Clip);
        Assert.Equal(LockpickAnimator.DamageName, animator.PinSequence);

        animator.Tick(0.1, false);
        Assert.Equal(LockpickPinClip.Hold, animator.Clip);
    }

    [Theory]
    [InlineData(100, 0.0)]
    [InlineData(75, 0.125)]
    [InlineData(50, 0.25)]
    [InlineData(0, 0.5)]
    [InlineData(-20, 0.5)]
    [InlineData(250, 0.0)]
    public void The_damage_clip_is_scrubbed_by_pick_health_not_by_elapsed_time(double condition, double expected)
    {
        var animator = Animator();
        animator.Tick(1.5, false);

        animator.Tick(0.1, true, condition);
        Assert.Equal(expected, animator.PinTime, 6);
        animator.Tick(5.0, true, condition);
        Assert.Equal(expected, animator.PinTime, 6);
    }

    [Fact]
    public void A_non_finite_condition_is_treated_as_a_full_pick()
    {
        var animator = Animator();
        animator.Tick(1.5, false);

        animator.Tick(0.1, true, double.NaN);

        Assert.Equal(0.0, animator.PinTime, 6);
    }

    [Fact]
    public void The_intro_restart_after_a_break_is_reported_once_so_the_enter_cue_can_replay()
    {
        var animator = Animator();
        Assert.False(animator.Tick(1.5, true));

        animator.Break();
        Assert.False(animator.Tick(1.0, true));
        Assert.True(animator.Tick(0.6, true));
        Assert.Equal(LockpickPinClip.Intro, animator.Clip);
        Assert.False(animator.Tick(0.1, true));
    }

    [Fact]
    public void A_break_plays_the_break_clip_without_the_pick_then_a_fresh_intro()
    {
        var animator = Animator();
        animator.Tick(1.5, true);

        animator.Break();
        Assert.Equal(LockpickPinClip.Break, animator.Clip);
        Assert.Equal(LockpickAnimator.BreakName, animator.PinSequence);
        Assert.False(animator.PickFollows);

        animator.Tick(1.0, true);
        Assert.Equal(LockpickPinClip.Break, animator.Clip);
        Assert.Equal(1.0, animator.PinTime, 6);

        animator.Tick(0.6, false);
        Assert.Equal(LockpickPinClip.Intro, animator.Clip);
        Assert.True(animator.PickFollows);
    }

    [Fact]
    public void The_lock_plays_its_intro_then_scrubs_the_rotate_clip_with_the_turn_angle()
    {
        var animator = Animator();
        Assert.Equal(LockpickAnimator.IntroName, animator.LockSequence);
        animator.Tick(0.5, false);
        Assert.Equal(0.5, animator.LockTime(90), 6);

        animator.Tick(1.0, false);
        Assert.Equal(LockpickAnimator.TurnName, animator.LockSequence);
        Assert.Equal(0.0, animator.LockTime(0), 6);
        Assert.Equal(1.5, animator.LockTime(BobbyPinSession.MaxTurn / 2), 6);
        Assert.Equal(3.0, animator.LockTime(BobbyPinSession.MaxTurn), 6);
        Assert.Equal(3.0, animator.LockTime(500), 6);
        Assert.Equal(0.0, animator.LockTime(-20), 6);
    }

    [Fact]
    public void Breaking_a_pin_does_not_restart_the_lock_intro_but_opening_does()
    {
        var animator = Animator();
        animator.Tick(2.0, false);
        animator.Break();
        Assert.Equal(LockpickAnimator.TurnName, animator.LockSequence);

        animator.Open();
        Assert.Equal(LockpickAnimator.IntroName, animator.LockSequence);
        Assert.Equal(LockpickPinClip.Intro, animator.Clip);
    }

    [Fact]
    public void Non_positive_or_non_finite_ticks_change_nothing()
    {
        var animator = Animator();

        animator.Tick(0, false);
        animator.Tick(-1, false);
        animator.Tick(double.NaN, false);

        Assert.Equal(0.0, animator.PinTime, 6);
        Assert.Equal(LockpickPinClip.Intro, animator.Clip);
    }

    [Fact]
    public void Precomputed_rest_worlds_give_the_same_deltas()
    {
        var posed = new Dictionary<string, Matrix4x4> { ["lock"] = Matrix4x4.CreateTranslation(5, 0, 4) };
        var nodes = Chain();

        var cached = LockpickRig.Deltas(nodes, posed, 0.5f, LockpickRig.RestWorlds(nodes));
        var fresh = LockpickRig.Deltas(nodes, posed, 0.5f);

        foreach (var name in fresh.Keys)
            Assert.Equal(fresh[name], cached[name]);
    }

    [Fact]
    public void Nif_positions_map_to_godot_axes_and_the_ini_values_pick_the_wide_depth_by_aspect()
    {
        Near(new Vector3(1, 3, -2) * 0.5f, LockpickRig.ToGodotAxes(new Vector3(1, 2, 3), 0.5f));
        Assert.Equal(new Vector3(0, 70, 1), LockpickIni.LockPosition(16.0 / 9.0));
        Assert.Equal(new Vector3(0, -10, 1), LockpickIni.LockPosition(4.0 / 3.0));
        Assert.Equal(new Vector3(30, -25, 100), LockpickIni.LightPos);
    }
}

public sealed class LockpickTensionLoopTests
{
    private const string Pin = "00000A:Fallout4.esm";

    private static BobbyPinSession Session(int pins, double sweet)
    {
        var items = new PlayerItems();
        items.Add(Pin, pins);
        return new BobbyPinSession(LockLevel.Expert, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(sweet));
    }

    [Fact]
    public void Reaching_the_stop_angle_plays_the_cylinder_stop_once_and_starts_the_tension_loop_once()
    {
        var session = Session(2, 30);

        session.Step(1, 0.1);
        Assert.Equal(new[] { "cylinder_turn", "cylinder_stop", "tension_start" }, session.DrainCues());

        session.Step(1, 0.1);
        Assert.Empty(session.DrainCues());
    }

    [Fact]
    public void Releasing_the_turn_stops_the_tension_loop_once()
    {
        var session = Session(2, 30);
        session.Step(1, 0.1);
        session.DrainCues();

        session.Step(0, 0.1);
        Assert.Equal(new[] { "tension_stop" }, session.DrainCues());

        session.Step(0, 0.1);
        Assert.Empty(session.DrainCues());
    }

    [Fact]
    public void A_breaking_pin_stops_the_tension_loop_before_the_break_sound()
    {
        var session = Session(2, 30);
        for (var i = 0; i < 17; i++) session.Step(1, 0.1);

        Assert.Equal(new[] { "cylinder_turn", "cylinder_stop", "tension_start", "tension_stop", "pin_break" }, session.DrainCues());
    }

    [Fact]
    public void A_clean_solve_never_starts_the_tension_loop()
    {
        var session = Session(1, 0);
        for (var i = 0; i < 10; i++) session.Step(1, 0.1);

        Assert.DoesNotContain("tension_start", session.DrainCues());
    }

    [Fact]
    public void The_cues_map_to_the_real_sound_descriptors_and_the_stop_cue_has_none()
    {
        Assert.Equal("UILockpickingPickTensionLPM", InteractionSoundMap.LockpickEditorId(InteractionSoundMap.TensionStart));
        Assert.Equal("UILockpickingCylinderStop", InteractionSoundMap.LockpickEditorId("cylinder_stop"));
        Assert.Null(InteractionSoundMap.LockpickEditorId(InteractionSoundMap.TensionStop));
    }

    [Fact]
    public void MovePick_is_ignored_while_the_lock_cylinder_is_turning()
    {
        var session = Session(2, 30);
        session.MovePick(10);
        Assert.Equal(10, session.View.PickAngle, 6);

        session.Step(1, 0.05);
        session.MovePick(25);
        Assert.Equal(10, session.View.PickAngle, 6);

        session.Step(0, 1.0);
        session.MovePick(15);
        Assert.Equal(25, session.View.PickAngle, 6);
    }
}

public class LockpickWiringTests
{
    const string Ref = "000ABC:Fallout4.esm";
    const string Base = "000123:Fallout4.esm";
    const string Pin = "00000A:Fallout4.esm";
    const string KeyItem = "000050:Fallout4.esm";

    sealed class Facts : ILockFacts
    {
        public LockKind Kind { get; set; }
        public bool Key { get; set; }
        public int? LevelValue { get; set; }
        public LockKind Lock(string refKey) => Kind;
        public bool HasKey(string refKey) => Key;
        public int? Level(string refKey) => LevelValue;
    }

    [Fact]
    public void The_live_lock_state_follows_the_ledger_and_is_unknown_when_the_record_cannot_be_read()
    {
        var facts = new Facts { Kind = LockKind.Advanced, LevelValue = 50 };
        var ledger = new ContainerLedger();
        var locks = new LedgerRefLocks(() => facts, ledger);

        Assert.True(locks.Locked(Ref));
        Assert.Equal(50, locks.Level(Ref));
        ledger.MarkUnlocked(Ref);
        Assert.False(locks.Locked(Ref));
        facts.Kind = LockKind.None;
        ledger.MarkLocked(Ref);
        Assert.True(locks.Locked(Ref));
        facts.LevelValue = null;
        Assert.Null(locks.Locked(Ref));
    }

    sealed class FakeContainers : IContainerRecords
    {
        public LockKind Kind { get; set; } = LockKind.Advanced;
        public ContainerSetup? Read(string refKey, string baseKey) =>
            new("Safe", false, Kind != LockKind.None, new[] { new InventoryStack("LOOT", 3) });
    }

    sealed class WideSweetSpot : ILockpickSweetSpot
    {
        public string? LockId { get; private set; }
        public double Adjust(string lockId, double value)
        {
            LockId = lockId;
            return BobbyPinSession.MaxTurn * 2;
        }
    }

    [Fact]
    public void Session_uses_the_typed_sweet_spot_provider()
    {
        var provider = new WideSweetSpot();
        var session = new BobbyPinSessions(new PlayerPinStock(Pins(1), Pin), provider).Start(Ref, LockLevel.Master)!;

        session.Step(1, 1);

        Assert.Equal(Ref, provider.LockId);
        Assert.Equal(LockpickPhase.Solved, session.View.Phase);
    }

    static PlayerItems Pins(int count)
    {
        var items = new PlayerItems();
        items.Add(Pin, count);
        return items;
    }

    static LockData Locked(LockKind kind) => new(true, 25, kind, FakeRecordReader.Key(KeyItem), 0, false);

    [Theory]
    [InlineData(LockKind.None, false, false, LockAccess.Open)]
    [InlineData(LockKind.Master, true, false, LockAccess.KeyUnlock)]
    [InlineData(LockKind.RequiresKey, true, false, LockAccess.KeyUnlock)]
    [InlineData(LockKind.Novice, false, false, LockAccess.Pick)]
    [InlineData(LockKind.Master, false, false, LockAccess.Pick)]
    [InlineData(LockKind.RequiresKey, false, false, LockAccess.Refused)]
    [InlineData(LockKind.Barred, false, false, LockAccess.Refused)]
    [InlineData(LockKind.Chained, false, false, LockAccess.Refused)]
    [InlineData(LockKind.RequiresTerminal, false, false, LockAccess.Refused)]
    [InlineData(LockKind.Inaccessible, false, false, LockAccess.Refused)]
    [InlineData(LockKind.RequiresKey, false, true, LockAccess.Open)]
    [InlineData(LockKind.Master, false, true, LockAccess.Open)]
    public void The_gate_opens_unlocks_picks_or_refuses_by_lock_kind_key_and_saved_unlock(LockKind kind, bool key, bool unlocked, LockAccess expected)
    {
        var ledger = new ContainerLedger();
        if (unlocked) ledger.MarkUnlocked(Ref);

        Assert.Equal(expected, LockGate.Decide(new Facts { Kind = kind, Key = key }, Ref, ledger).Access);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_lock_change_is_announced_only_when_it_differs_from_the_current_lock(bool recordLocked)
    {
        var changes = new List<string>();
        var ledger = new ContainerLedger { LockedByDefault = _ => recordLocked };
        ledger.LockStateChanged += changes.Add;
        void Set(bool locked)
        {
            if (locked) ledger.MarkLocked(Ref);
            else ledger.MarkUnlocked(Ref);
        }

        Set(recordLocked);
        Assert.Empty(changes);
        Set(!recordLocked);
        Set(!recordLocked);
        Assert.Equal(new[] { Ref }, changes);
    }

    [Theory]
    [InlineData(LockKind.None, false, LockAccess.Refused)]
    [InlineData(LockKind.Novice, false, LockAccess.Pick)]
    [InlineData(LockKind.RequiresKey, true, LockAccess.KeyUnlock)]
    public void A_scripted_lock_closes_the_gate_and_keeps_any_record_lock_rule(LockKind kind, bool key, LockAccess expected)
    {
        var ledger = new ContainerLedger();
        ledger.MarkUnlocked(Ref);
        ledger.MarkLocked(Ref);

        Assert.Equal(expected, LockGate.Decide(new Facts { Kind = kind, Key = key }, Ref, ledger).Access);
        Assert.False(ledger.IsUnlocked(Ref));
    }

    [Theory]
    [InlineData(LockKind.Novice, LockLevel.Novice)]
    [InlineData(LockKind.Advanced, LockLevel.Advanced)]
    [InlineData(LockKind.Expert, LockLevel.Expert)]
    [InlineData(LockKind.Master, LockLevel.Master)]
    public void A_pick_decision_carries_the_lock_level(LockKind kind, LockLevel level) =>
        Assert.Equal(level, LockGate.Decide(new Facts { Kind = kind }, Ref, new ContainerLedger()).Level);

    [Fact]
    public void Sweet_spot_adjustment_changes_the_unlock_window()
    {
        var pins = new PlayerPinStock(Pins(2), Pin);
        var normal = new BobbyPinSession(LockLevel.Master, pins, new BobbyPinSessionOptions(0));
        var widened = new BobbyPinSession(LockLevel.Master, pins, new BobbyPinSessionOptions(0, 10));
        normal.MovePick(5);
        widened.MovePick(5);
        normal.Step(1, 1);
        widened.Step(1, 1);
        Assert.NotEqual(LockpickPhase.Solved, normal.View.Phase);
        Assert.Equal(LockpickPhase.Solved, widened.View.Phase);
    }

    [Fact]
    public void Harder_locks_have_a_narrower_sweet_window()
    {
        Assert.True(BobbyPinSession.Tolerance(LockLevel.Novice) > BobbyPinSession.Tolerance(LockLevel.Advanced));
        Assert.True(BobbyPinSession.Tolerance(LockLevel.Advanced) > BobbyPinSession.Tolerance(LockLevel.Expert));
        Assert.True(BobbyPinSession.Tolerance(LockLevel.Expert) > BobbyPinSession.Tolerance(LockLevel.Master));
    }

    private static FakeRecordReader GmstReader(params (string EditorId, string Value)[] rows)
    {
        var reader = new FakeRecordReader();
        int i = 1;
        foreach (var (editorId, value) in rows)
            reader.Add($"00000{i++:X}:Fallout4.esm", "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;
        return reader;
    }

    [Fact]
    public void LockpickTuningReadsTheRealFallout4GmstRows()
    {
        var tuning = LockpickTuning.Read(GmstReader(
            ("fLockpickSkillSweetSpotBase", "0.2"),
            ("fLockpickSkillSweetSpotMult", "0.006"),
            ("fLockpickSkillPartialPickBase", "1"),
            ("fLockpickSkillPartialPickMult", "0.015"),
            ("fSweetSpotEasy", "80"), ("fSweetSpotAverage", "60"), ("fSweetSpotHard", "40"), ("fSweetSpotVeryHard", "20"),
            ("fPartialPickEasy", "45"), ("fPartialPickAverage", "35"), ("fPartialPickHard", "25"), ("fPartialPickVeryHard", "15"),
            ("fLockpickBreakApprentice", "2"), ("fLockpickBreakAdept", "2"), ("fLockpickBreakExpert", "2"), ("fLockpickBreakMaster", "2")));

        Assert.Equal(0.2f, tuning.SweetSpotBase);
        Assert.Equal(0.006f, tuning.SweetSpotMult);
        Assert.Equal(1f, tuning.PartialPickBase);
        Assert.Equal(0.015f, tuning.PartialPickMult);
        Assert.Equal(2f, tuning.BreakSecondsFor(LockLevel.Novice));
        Assert.Equal(2f, tuning.BreakSecondsFor(LockLevel.Master));
        Assert.True(tuning.HasAny);
    }

    [Fact]
    public void LockpickTuningStaysNullWhenTheGameSettingsAreAbsent()
    {
        var tuning = LockpickTuning.Read(new FakeRecordReader());
        Assert.False(tuning.HasAny);
        Assert.Null(tuning.SweetSpotBase);
        Assert.Equal(7.5, tuning.SweetWindow(LockLevel.Master, 100, 7.5));
        Assert.Equal(12, tuning.Tolerance(LockLevel.Master, 100, BobbyPinSession.Tolerance(LockLevel.Master)));
    }

    [Fact]
    public void LockpickTuningCurveWidensWithSkillAndNarrowsWithTier()
    {
        var skillOnly = LockpickTuning.Read(GmstReader(
            ("fLockpickSkillSweetSpotBase", "0.2"), ("fLockpickSkillSweetSpotMult", "0.006"),
            ("fLockpickSkillPartialPickBase", "1"), ("fLockpickSkillPartialPickMult", "0.015")));
        Assert.True(skillOnly.SweetWindow(LockLevel.Novice, 100, 0) > skillOnly.SweetWindow(LockLevel.Novice, 0, 0));
        Assert.True(skillOnly.Tolerance(LockLevel.Novice, 100, 0) > skillOnly.Tolerance(LockLevel.Novice, 0, 0));
        var tuning = LockpickTuning.Read(GmstReader(
            ("fSweetSpotEasy", "80"), ("fSweetSpotAverage", "60"), ("fSweetSpotHard", "40"), ("fSweetSpotVeryHard", "20"),
            ("fPartialPickEasy", "45"), ("fPartialPickAverage", "35"), ("fPartialPickHard", "25"), ("fPartialPickVeryHard", "15")));
        Assert.True(tuning.SweetWindow(LockLevel.Novice, 0, 0) > tuning.SweetWindow(LockLevel.Advanced, 0, 0));
        Assert.True(tuning.SweetWindow(LockLevel.Advanced, 0, 0) > tuning.SweetWindow(LockLevel.Expert, 0, 0));
        Assert.True(tuning.SweetWindow(LockLevel.Expert, 0, 0) > tuning.SweetWindow(LockLevel.Master, 0, 0));
        Assert.True(tuning.Tolerance(LockLevel.Novice, 0, 0) > tuning.Tolerance(LockLevel.Advanced, 0, 0));
        Assert.True(tuning.Tolerance(LockLevel.Advanced, 0, 0) > tuning.Tolerance(LockLevel.Expert, 0, 0));
        Assert.True(tuning.Tolerance(LockLevel.Expert, 0, 0) > tuning.Tolerance(LockLevel.Master, 0, 0));
        Assert.Equal(80, tuning.SweetWindow(LockLevel.Novice, 0, 0));
        Assert.Equal(20, tuning.SweetWindow(LockLevel.Master, 0, 0));
        Assert.Equal(45, tuning.Tolerance(LockLevel.Novice, 0, 0));
        Assert.Equal(15, tuning.Tolerance(LockLevel.Master, 0, 0));
    }

    [Fact]
    public void AWideGmStToleranceLetsAnOffCentrePickStillTurn()
    {
        var tuned = new BobbyPinSession(LockLevel.Master, new PlayerPinStock(Pins(1), Pin), new BobbyPinSessionOptions(0, BobbyPinSession.SweetWindow, new BobbyPinSessionTuning(null, new LockpickTuning(sweetSpotBase: 1, sweetSpotMult: 0, partialPickBase: 1, partialPickMult: 0), 0)));
        tuned.MovePick(20);
        for (var i = 0; i < 10; i++) tuned.Step(1, 0.1);
        Assert.Equal(LockpickPhase.Solved, tuned.View.Phase);
    }

    [Fact]
    public void A_negative_break_time_in_the_records_never_breaks_the_pin()
    {
        var tuning = LockpickTuning.Read(GmstReader(("fLockpickBreakApprentice", "-1")));
        var items = Pins(2);
        var session = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(0, BobbyPinSession.SweetWindow, new BobbyPinSessionTuning(null, tuning, 0)));
        session.MovePick(-80);
        session.Step(1, 0.01);
        Assert.Equal(2, items.CountOf(Pin));
    }

    [Fact]
    public void ARealGmStTunedSessionBreaksAPinInPlausibleTimeAndTurnsNearTheSweetSpot()
    {
        var tuning = LockpickTuning.Read(GmstReader(
            ("fLockpickSkillSweetSpotBase", "0.2"), ("fLockpickSkillSweetSpotMult", "0.006"),
            ("fLockpickSkillPartialPickBase", "1"), ("fLockpickSkillPartialPickMult", "0.015"),
            ("fLockpickBreakApprentice", "2"), ("fLockpickBreakAdept", "2"), ("fLockpickBreakExpert", "2"), ("fLockpickBreakMaster", "2")));

        Assert.Equal(50, tuning.StressDrain(LockLevel.Novice, 0));
        Assert.Equal(50, tuning.StressDrain(LockLevel.Master, 0));
        var near = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(Pins(2), Pin), new BobbyPinSessionOptions(0, BobbyPinSession.SweetWindow, new BobbyPinSessionTuning(null, tuning, 0)));
        near.MovePick(10);
        near.Step(1, 0.1);
        Assert.True(near.View.TurnAngle > 0);
        Assert.False(near.View.Stressed);

        var offItems = Pins(2);
        var off = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(offItems, Pin), new BobbyPinSessionOptions(0, BobbyPinSession.SweetWindow, new BobbyPinSessionTuning(null, tuning, 0)));
        off.MovePick(-80);
        var stressedSteps = 0;
        var conditionAfterOneSecond = 0.0;
        for (var i = 0; i < 100 && offItems.CountOf(Pin) == 2; i++)
        {
            off.Step(1, 0.1);
            if (off.View.Stressed) stressedSteps++;
            if (i == 9) conditionAfterOneSecond = off.View.Condition;
        }
        Assert.Equal(1, offItems.CountOf(Pin));
        Assert.True(stressedSteps > 10);
        Assert.InRange(conditionAfterOneSecond, 40, 60);
        Assert.Equal(100, off.View.Condition);
    }

    [Fact]
    public void LockpickGmstSettingsPrefersRealSweetSpotNamesOverLegacyFallbacks()
    {
        var reader = GmstReader(
            ("fLockpickSweetSpotNovice", "4"),
            ("fSweetSpotEasy", "18"),
            ("fSweetSpotAverage", "12"),
            ("fSweetSpotHard", "8"),
            ("fSweetSpotVeryHard", "4"));

        var gmst = LockpickGmstSettings.Read(reader);

        Assert.Equal(18, gmst.SweetSpotWindow(LockLevel.Novice));
        Assert.Equal(12, gmst.SweetSpotWindow(LockLevel.Advanced));
        Assert.Equal(8, gmst.SweetSpotWindow(LockLevel.Expert));
        Assert.Equal(4, gmst.SweetSpotWindow(LockLevel.Master));
    }

    [Fact]
    public void LockpickGmstSettingsReadsBrokenPicksMultFromRecords()
    {
        var missing = LockpickGmstSettings.Read(GmstReader());
        Assert.Equal(0, missing.BrokenPinSweetSpotBonus(GmstReader()));

        var reader = GmstReader((LockpickGmstSettings.BrokenPicksMultSetting, "0.25"));
        var gmst = LockpickGmstSettings.Read(reader);
        Assert.Equal(0.25, gmst.BrokenPinSweetSpotBonus(reader), 6);

        var negative = GmstReader((LockpickGmstSettings.BrokenPicksMultSetting, "-0.5"));
        Assert.Equal(0, gmst.BrokenPinSweetSpotBonus(negative));
    }

    [Fact]
    public void LockpickTuningMultipliesTierGmstsBySkillCurvesForSweetSpotPartialPickAndBreakTime()
    {
        var tuning = LockpickTuning.Read(GmstReader(
            ("fLockpickSkillSweetSpotBase", "0.5"), ("fLockpickSkillSweetSpotMult", "0.01"),
            ("fLockpickSkillPartialPickBase", "0.5"), ("fLockpickSkillPartialPickMult", "0.02"),
            ("fLockpickBreakSkillBase", "1.0"), ("fLockpickBreakSkillMult", "0.01"),
            ("fSweetSpotEasy", "20"), ("fSweetSpotAverage", "16"), ("fSweetSpotHard", "12"), ("fSweetSpotVeryHard", "8"),
            ("fPartialPickEasy", "40"), ("fPartialPickAverage", "30"), ("fPartialPickHard", "20"), ("fPartialPickVeryHard", "10"),
            ("fLockpickBreakApprentice", "2"), ("fLockpickBreakAdept", "2"), ("fLockpickBreakExpert", "2"), ("fLockpickBreakMaster", "2")));

        Assert.Equal(10, tuning.SweetWindow(LockLevel.Novice, 0, 0), 6);
        Assert.Equal(30, tuning.SweetWindow(LockLevel.Novice, 100, 0), 6);
        Assert.Equal(20, tuning.Tolerance(LockLevel.Novice, 0, 0), 4);
        Assert.Equal(100, tuning.Tolerance(LockLevel.Novice, 100, 0), 4);
        Assert.Equal(2.0, tuning.BreakSecondsFor(LockLevel.Novice, 0)!.Value, 6);
        Assert.Equal(4.0, tuning.BreakSecondsFor(LockLevel.Novice, 100)!.Value, 6);
        Assert.Equal(25.0, tuning.StressDrain(LockLevel.Novice, 100, 0), 6);

        var items = Pins(2);
        var session = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(items, Pin),
            new BobbyPinSessionOptions(0, BobbyPinSession.SweetWindow, new BobbyPinSessionTuning(null, tuning, 100)));
        session.MovePick(-80);
        session.Step(1, 2.0);
        Assert.Equal(50.0, session.View.Condition, 4);
    }

    [Fact]
    public void BrokenPinWidensSweetSpotAndStartingAngleMovesInitialPickTowardSweetSpot()
    {
        var items = Pins(2);
        var session = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(items, Pin),
            new BobbyPinSessionOptions(60, 10)
            {
                SweetWindowPrecomputed = true,
                BrokenPinSweetSpotBonus = 0.5,
                StartingAngleFraction = 0.5,
            });

        Assert.Equal(30, session.View.PickAngle, 6);

        session.MovePick(-90);
        session.Step(1, 2.0);
        Assert.Equal(1, items.CountOf(Pin));
        Assert.Equal(0, session.View.PickAngle, 6);

        // Release turn before aiming the replacement pin.
        session.Step(0, 0.1);
        // After a +50% broken-pin widening, a 10° sweet spot becomes 15° (half-width 7.5°).
        session.MovePick(60 - 7.0);
        session.Step(1, 1.0);
        Assert.Equal(LockpickPhase.Solved, session.View.Phase);
    }

    [Fact]
    public void A_pick_on_the_sweet_angle_turns_the_lock_open_without_breaking_a_pin()
    {
        var items = Pins(2);
        var session = new BobbyPinSession(LockLevel.Master, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(30));

        session.MovePick(30);
        for (var i = 0; i < 10; i++) session.Step(1, 0.1);

        Assert.Equal(LockpickPhase.Solved, session.View.Phase);
        Assert.Equal(2, items.CountOf(Pin));
    }

    [Theory]
    [InlineData("000ABC:Fallout4.esm")]
    [InlineData("000ABD:Fallout4.esm")]
    [InlineData("0DEF01:Fallout4.esm")]
    [InlineData("123456:Fallout4.esm")]
    public void A_player_aiming_in_quarter_degree_mouse_steps_can_solve_any_lock(string lockId)
    {
        var items = Pins(1);
        var session = new BobbyPinSession(LockLevel.Master, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(BobbyPinSessions.SweetAngle(lockId)));

        session.MovePick(Math.Round(BobbyPinSessions.SweetAngle(lockId) / 0.25) * 0.25);
        for (var i = 0; i < 10; i++) session.Step(1, 0.1);

        Assert.Equal(LockpickPhase.Solved, session.View.Phase);
        Assert.Equal(1, items.CountOf(Pin));
    }

    [Fact]
    public void Forcing_the_turn_off_the_sweet_angle_wears_the_pin_out_and_takes_it_from_the_stock()
    {
        var items = Pins(2);
        var session = new BobbyPinSession(LockLevel.Expert, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(30));

        for (var i = 0; i < 30; i++) session.Step(1, 0.1);

        Assert.Equal(1, items.CountOf(Pin));
        Assert.Equal(LockpickPhase.Active, session.View.Phase);
        Assert.True(session.View.Condition < 100);
        Assert.Contains("pin_break", session.DrainCues());
        Assert.Empty(session.DrainCues());
    }

    [Fact]
    public void Solving_the_lock_raises_one_turn_cue_and_one_unlock_cue_and_each_cue_has_a_sound()
    {
        var session = new BobbyPinSession(LockLevel.Master, new PlayerPinStock(Pins(1), Pin), new BobbyPinSessionOptions(0));

        for (var i = 0; i < 10; i++) session.Step(1, 0.1);

        var cues = session.DrainCues();
        Assert.Equal(new[] { "cylinder_turn", "unlock" }, cues);
        Assert.All(cues, cue => Assert.NotNull(InteractionSoundMap.LockpickEditorId(cue)));
        Assert.Equal("UILockpickingUnlock", InteractionSoundMap.LockpickEditorId("unlock"));
    }

    [Fact]
    public void A_held_turn_stuck_at_zero_does_not_repeat_the_turn_cue_but_a_new_press_does()
    {
        var session = new BobbyPinSession(LockLevel.Master, new PlayerPinStock(Pins(3), Pin), new BobbyPinSessionOptions(80));

        session.Step(1, 0.05);
        session.Step(1, 0.05);
        Assert.Single(session.DrainCues(), "cylinder_turn");
        session.Step(0, 0.05);
        session.Step(1, 0.05);
        Assert.Single(session.DrainCues(), "cylinder_turn");
    }

    [Fact]
    public void Losing_the_last_pin_ends_the_attempt()
    {
        var items = Pins(1);
        var session = new BobbyPinSession(LockLevel.Expert, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(30));

        for (var i = 0; i < 30; i++) session.Step(1, 0.1);

        Assert.Equal(LockpickPhase.OutOfPins, session.View.Phase);
        Assert.Equal(0, items.CountOf(Pin));
    }

    [Fact]
    public void Starting_needs_a_pin_and_the_sweet_angle_is_stable_per_lock_and_in_range()
    {
        Assert.Null(new BobbyPinSessions(null).Start(Ref, LockLevel.Novice));
        Assert.Null(new BobbyPinSessions(new PlayerPinStock(new PlayerItems(), Pin)).Start(Ref, LockLevel.Novice));
        Assert.NotNull(new BobbyPinSessions(new PlayerPinStock(Pins(1), Pin)).Start(Ref, LockLevel.Novice));

        var angle = BobbyPinSessions.SweetAngle(Ref);
        Assert.Equal(angle, BobbyPinSessions.SweetAngle(Ref.ToLowerInvariant()));
        Assert.InRange(angle, -BobbyPinSessions.SweetRange, BobbyPinSessions.SweetRange);
        Assert.NotEqual(angle, BobbyPinSessions.SweetAngle("000ABD:Fallout4.esm"));
    }

    [Fact]
    public void A_locked_container_stays_shut_until_the_ledger_unlocks_it_and_the_loot_is_unchanged()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();

        Assert.Null(PlacedContainerInventory.Open(Ref, Base, new FakeContainers(), ledger, player, out var refusal));
        Assert.Equal(PlacedContainerInventory.LockedText, refusal);

        ledger.MarkUnlocked(Ref);
        var inventory = PlacedContainerInventory.Open(Ref, Base, new FakeContainers(), ledger, player, out _);

        Assert.Equal(3, inventory!.ContainerStacks.Single().Count);
    }

    [Fact]
    public void Picking_a_container_lock_through_the_menu_unlocks_it_spends_no_pin_and_survives_save_and_load()
    {
        var reader = new FakeRecordReader();
        reader.Add(Ref, "REFR").Lock = Locked(LockKind.Advanced);
        var items = Pins(3);
        var facts = new Facts { Kind = LockKind.Advanced };
        var ledger = new ContainerLedger();
        var sessions = new BobbyPinSessions(new PlayerPinStock(items, Pin));
        var model = LockpickMenuModel.TryOpen(new RecordLockpickRules(reader, sessions), Ref, out var reason)!;
        Assert.Equal(string.Empty, reason);
        Assert.Equal("ADVANCED LOCK", model.Title);
        Assert.Equal(LockAccess.Pick, LockGate.Decide(facts, Ref, ledger).Access);

        LockpickOutcome? outcome = null;
        model.Closed += (result, _) => outcome = result;
        model.MovePickMouse(4 * BobbyPinSessions.SweetAngle(Ref));
        model.SetTurn(LockpickTurnKey.W, true);
        for (var i = 0; i < 60 && outcome is null; i++) model.Tick(0.1);

        Assert.Equal(LockpickOutcome.Unlocked, outcome);
        Assert.Equal(3, items.CountOf(Pin));
        var opened = 0;
        var finished = LockpickResults.ForContainer(ledger, Ref, () => opened++);
        finished(false);
        Assert.Equal((0, LockAccess.Pick), (opened, LockGate.Decide(facts, Ref, ledger).Access));
        finished(outcome == LockpickOutcome.Unlocked);
        Assert.Equal(1, opened);

        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, new PlayerItems()), loaded, new PlayerItems());
        Assert.Equal(LockAccess.Open, LockGate.Decide(facts, Ref, loaded).Access);
        Assert.NotNull(PlacedContainerInventory.Open(Ref, Base, new FakeContainers(), loaded, new PlayerItems(), out _));
    }

    [Theory]
    [InlineData(LockKind.RequiresKey)]
    [InlineData(LockKind.Barred)]
    public void Rules_refuse_a_lock_that_cannot_be_picked_with_no_menu(LockKind kind)
    {
        var reader = new FakeRecordReader();
        reader.Add(Ref, "REFR").Lock = Locked(kind);

        var model = LockpickMenuModel.TryOpen(new RecordLockpickRules(reader, new BobbyPinSessions(new PlayerPinStock(Pins(2), Pin))), Ref, out var reason);

        Assert.Null(model);
        Assert.Equal(new LockpickOptions().RefusedText, reason);
    }

    [Fact]
    public void No_bobby_pins_means_no_menu_and_the_out_of_pins_reason()
    {
        var reader = new FakeRecordReader();
        reader.Add(Ref, "REFR").Lock = Locked(LockKind.Novice);

        var model = LockpickMenuModel.TryOpen(new RecordLockpickRules(reader, new BobbyPinSessions(new PlayerPinStock(new PlayerItems(), Pin))), Ref, out var reason);

        Assert.Null(model);
        Assert.Equal(new LockpickOptions().OutOfPinsText, reason);
    }

    [Fact]
    public void Unlocks_alone_make_a_save_section_and_an_older_section_without_them_still_loads()
    {
        var ledger = new ContainerLedger();
        ledger.MarkUnlocked(Ref);
        ledger.MarkUnlocked("000DEF:Fallout4.esm");

        var sections = ContainerStateSave.Sections(ledger, new PlayerItems());
        var loaded = new ContainerLedger();
        loaded.MarkUnlocked("STALE");
        ContainerStateSave.Apply(sections, loaded, new PlayerItems());

        Assert.Equal(new[] { "000ABC:Fallout4.esm", "000DEF:Fallout4.esm" }, loaded.Unlocked.Order(StringComparer.Ordinal));
        var older = new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[],\"containers\":[]}") };
        ContainerStateSave.Apply(older, loaded, new PlayerItems());
        Assert.Empty(loaded.Unlocked);
    }

    [Theory]
    [InlineData("{\"version\":1,\"player\":[],\"containers\":[],\"unlocked\":[\"\"]}")]
    [InlineData("{\"version\":1,\"player\":[],\"containers\":[],\"unlocked\":[5]}")]
    [InlineData("{\"version\":1,\"player\":[],\"containers\":[],\"unlocked\":\"x\"}")]
    public void A_malformed_unlock_list_fails_the_load_and_changes_nothing(string json)
    {
        var ledger = new ContainerLedger();
        ledger.MarkUnlocked(Ref);
        var bad = new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(json) };

        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(bad, ledger, new PlayerItems()));
        Assert.True(ledger.IsUnlocked(Ref));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Lockpick;
using Xunit;


sealed class FakeLockpickSession : ILockpickSession
{
    public LockpickView ViewValue { get; set; } = new(LockLevel.Expert, 0, 0, 100, 5, false, LockpickPhase.Active);
    public bool Valid { get; set; } = true;
    public double Moved { get; private set; }
    public List<(double Turn, double Seconds)> Steps { get; } = new();
    public List<string> Cues { get; } = new();
    public Action<FakeLockpickSession>? OnStep { get; set; }

    public LockpickView View => ViewValue;
    public bool StillValid => Valid;

    public void MovePick(double degrees) => Moved += degrees;

    public void Step(double turnInput, double seconds)
    {
        Steps.Add((turnInput, seconds));
        OnStep?.Invoke(this);
    }

    public IReadOnlyList<string> DrainCues()
    {
        var cues = Cues.ToArray();
        Cues.Clear();
        return cues;
    }

    public void SetPins(int pins) => ViewValue = ViewValue with { PinsLeft = pins };

    public void SetPhase(LockpickPhase phase) => ViewValue = ViewValue with { Phase = phase };
}

sealed class FakeLockpickRules : ILockpickRules
{
    public LockpickEntry Entry { get; set; } = new(string.Empty, new FakeLockpickSession());

    public string? LastLock { get; private set; }

    public LockpickEntry Begin(string lockId)
    {
        LastLock = lockId;
        return Entry;
    }
}

public class LockpickMenuTests
{
    static (LockpickMenuModel Model, FakeLockpickSession Session, List<(LockpickOutcome Outcome, int Broken)> Closed) Open(double initialStick = 0)
    {
        var session = new FakeLockpickSession();
        var model = new LockpickMenuModel(session, null, initialStick);
        var closed = new List<(LockpickOutcome, int)>();
        model.Closed += (outcome, broken) => closed.Add((outcome, broken));
        return (model, session, closed);
    }

    [Theory]
    [InlineData("lock_0", "shadow_0", "frame_0", "screwdriver_0", "screwdriver_1")]
    [InlineData("lock0", "shadow0", "frame0", "screwdriver0", "screwdriver1")]
    public void Lock_meshes_find_their_nif_nodes_however_the_engine_rewrites_the_colon(params string[] meshNames)
    {
        var shapes = new (string, string?)[] { ("lock:0", "lock"), ("shadow:0", "frame"), ("frame:0", "frame"), ("screwdriver:0", "screwdriver"), ("screwdriver:1", "screwdriver") };

        Assert.Equal(new[] { "lock", "frame", "frame", "screwdriver", "screwdriver" }, LockpickRig.ShapeParents(shapes, meshNames));
    }

    [Fact]
    public void Escape_closes_on_release_and_not_on_press()
    {
        var (model, _, closed) = Open();

        model.PressCancel(LockpickCancelKey.Escape);
        Assert.Empty(closed);
        Assert.Equal(LockpickMenuPhase.Active, model.Phase);

        model.ReleaseCancel(LockpickCancelKey.Escape);

        Assert.Equal(new[] { (LockpickOutcome.Cancelled, 0) }, closed);
        Assert.Equal(LockpickMenuPhase.Closed, model.Phase);
    }

    [Fact]
    public void Release_of_a_cancel_key_that_was_never_pressed_here_is_ignored()
    {
        var (model, _, closed) = Open();

        model.ReleaseCancel(LockpickCancelKey.Escape);
        model.PressCancel(LockpickCancelKey.PadB);
        model.ReleaseCancel(LockpickCancelKey.Escape);

        Assert.Empty(closed);
        Assert.Equal(LockpickMenuPhase.Active, model.Phase);

        model.ReleaseCancel(LockpickCancelKey.PadB);
        Assert.Single(closed);
    }

    [Fact]
    public void Turn_keys_do_not_stack_and_the_session_gets_one_turn_input_while_any_is_held()
    {
        var (model, session, _) = Open();

        model.SetTurn(LockpickTurnKey.W, true);
        model.SetTurn(LockpickTurnKey.W, true);
        model.SetTurn(LockpickTurnKey.D, true);
        model.Tick(0.1);
        model.SetTurn(LockpickTurnKey.W, false);
        model.Tick(0.1);
        model.SetTurn(LockpickTurnKey.D, false);
        model.Tick(0.1);

        Assert.Equal(new[] { (1.0, 0.1), (1.0, 0.1), (0.0, 0.1) }, session.Steps);
    }

    [Fact]
    public void Mouse_motion_moves_the_pick_by_the_configured_degrees_per_pixel()
    {
        var (model, session, _) = Open();

        model.MovePickMouse(40);
        model.MovePickMouse(-8);
        model.MovePickMouse(double.NaN);

        Assert.Equal(8.0, session.Moved, 6);
    }

    [Fact]
    public void Stick_inside_the_dead_zone_does_nothing_and_outside_uses_a_cubic_response()
    {
        var (model, session, _) = Open();

        model.SetStick(0.1);
        model.Tick(1);
        Assert.Equal(0, session.Moved);

        model.SetStick(0.5);
        model.Tick(1);
        Assert.Equal(0.125 * 400, session.Moved, 6);

        model.SetStick(-1);
        model.Tick(0.5);
        Assert.Equal(0.125 * 400 - 200, session.Moved, 6);
    }

    [Fact]
    public void A_stick_held_when_the_menu_opens_is_ignored_until_it_returns_to_neutral()
    {
        var (model, session, _) = Open(initialStick: 1);

        model.SetStick(1);
        model.Tick(1);
        Assert.Equal(0, session.Moved);

        model.SetStick(0);
        model.SetStick(1);
        model.Tick(1);

        Assert.Equal(400, session.Moved, 6);
    }

    [Fact]
    public void Solved_lock_stops_input_and_closes_unlocked_only_after_the_delay()
    {
        var (model, session, closed) = Open();
        model.SetTurn(LockpickTurnKey.W, true);
        session.OnStep = s => s.SetPhase(LockpickPhase.Solved);

        model.Tick(0.1);

        Assert.Equal(LockpickMenuPhase.Unlocking, model.Phase);
        Assert.False(model.CanExit);

        model.PressCancel(LockpickCancelKey.Escape);
        model.ReleaseCancel(LockpickCancelKey.Escape);
        model.Tick(1.5);
        Assert.Empty(closed);
        Assert.Equal(0.0, session.Steps[^1].Turn);

        model.Tick(0.01);

        Assert.Equal(new[] { (LockpickOutcome.Unlocked, 0) }, closed);
    }

    [Fact]
    public void Breaking_a_pin_reports_the_remaining_count_and_the_closed_outcome_carries_the_total()
    {
        var (model, session, closed) = Open();
        var remaining = new List<int>();
        model.PinBroken += remaining.Add;

        session.SetPins(4);
        model.Tick(0.1);
        session.SetPins(2);
        model.Tick(0.1);
        model.Tick(0.1);
        model.PressCancel(LockpickCancelKey.PadB);
        model.ReleaseCancel(LockpickCancelKey.PadB);

        Assert.Equal(new[] { 4, 2 }, remaining);
        Assert.Equal(3, model.PinsBroken);
        Assert.Equal(new[] { (LockpickOutcome.Cancelled, 3) }, closed);
    }

    [Fact]
    public void Running_out_of_pins_closes_with_a_message()
    {
        var (model, session, closed) = Open();
        session.ViewValue = session.ViewValue with { PinsLeft = 0, Phase = LockpickPhase.OutOfPins };

        model.Tick(0.1);

        Assert.Equal(new[] { (LockpickOutcome.OutOfPins, 5) }, closed);
        Assert.Equal(new LockpickOptions().OutOfPinsText, model.Message);
    }

    [Fact]
    public void Session_that_stops_being_valid_aborts_and_closes_only_once()
    {
        var (model, session, closed) = Open();

        session.Valid = false;
        model.Tick(0.1);
        model.Tick(0.1);
        model.Abort();

        Assert.Equal(new[] { (LockpickOutcome.Aborted, 0) }, closed);
        Assert.Empty(session.Steps);
    }

    [Fact]
    public void Audio_cues_are_forwarded_and_drained()
    {
        var (model, session, _) = Open();
        var cues = new List<string>();
        model.AudioCue += cues.Add;
        session.Cues.Add("pick_creak");
        session.Cues.Add("pin_break");

        model.Tick(0.1);
        model.Tick(0.1);

        Assert.Equal(new[] { "pick_creak", "pin_break" }, cues);
    }

    [Fact]
    public void Input_after_close_is_ignored()
    {
        var (model, session, closed) = Open();
        model.Abort();

        model.SetTurn(LockpickTurnKey.W, true);
        model.MovePickMouse(100);
        model.Tick(0.1);

        Assert.Equal(0, session.Moved);
        Assert.Single(closed);
    }

    [Fact]
    public void Text_follows_the_session_and_the_last_input_device()
    {
        var (model, session, _) = Open();
        var options = new LockpickOptions();

        Assert.Equal("EXPERT LOCK", model.Title);
        Assert.Equal("5 PINS LEFT", model.PinsText);
        Assert.Equal(options.MouseInstruction, model.Instruction);

        session.SetPins(1);
        model.NoteDevice(true);

        Assert.Equal("1 PIN LEFT", model.PinsText);
        Assert.Equal(options.ControllerInstruction, model.Instruction);
    }

    [Fact]
    public void Rules_refusal_gives_a_reason_and_no_menu()
    {
        var rules = new FakeLockpickRules { Entry = new LockpickEntry("Jammed.", null) };

        var model = LockpickMenuModel.TryOpen(rules, "door7", out string reason);

        Assert.Null(model);
        Assert.Equal("Jammed.", reason);
        Assert.Equal("door7", rules.LastLock);
    }

    [Fact]
    public void Rules_acceptance_opens_a_menu_over_the_session()
    {
        var session = new FakeLockpickSession();
        var rules = new FakeLockpickRules { Entry = new LockpickEntry(string.Empty, session) };

        var model = LockpickMenuModel.TryOpen(rules, "door7", out string reason);

        Assert.NotNull(model);
        Assert.Equal(string.Empty, reason);
        model!.MovePickMouse(4);
        Assert.Equal(1.0, session.Moved, 6);
    }
}
}
