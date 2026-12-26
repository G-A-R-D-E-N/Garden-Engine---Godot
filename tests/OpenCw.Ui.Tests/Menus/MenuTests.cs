using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Credits;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Layout;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class MenuStackTests
{
    sealed class FakeMenu : IMenu
    {
        readonly List<string> _log;

        public FakeMenu(string id, List<string> log, bool modal = false, bool closeOnBack = true)
        {
            Id = id;
            _log = log;
            IsModal = modal;
            CloseOnBack = closeOnBack;
        }

        public string Id { get; }
        public bool IsModal { get; }
        public bool CloseOnBack { get; }
        public List<MenuInputAction> Received { get; } = new();
        public Func<MenuInputAction, bool>? OnAction { get; set; }
        public Action? Opened { get; set; }

        public bool HandleAction(MenuInputAction action)
        {
            Received.Add(action);
            return OnAction?.Invoke(action) ?? false;
        }

        public void OnOpened()
        {
            _log.Add(Id + ":opened");
            Opened?.Invoke();
        }

        public void OnCovered() => _log.Add(Id + ":covered");

        public void OnUncovered() => _log.Add(Id + ":uncovered");

        public void OnClosed() => _log.Add(Id + ":closed");
    }

    static (MenuStack Stack, List<string> Log, List<string> Changes) Make()
    {
        var stack = new MenuStack();
        var changes = new List<string>();
        stack.TopChanged += (old, now) => changes.Add((old?.Id ?? "-") + ">" + (now?.Id ?? "-"));
        return (stack, new List<string>(), changes);
    }

    [Fact]
    public void Push_covers_the_previous_menu_and_the_newest_menu_is_on_top()
    {
        var (stack, log, changes) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);

        Assert.True(stack.Push(a));
        Assert.True(stack.Push(b));

        Assert.Same(b, stack.Top);
        Assert.Equal(2, stack.Count);
        Assert.Equal(new[] { "A:opened", "A:covered", "B:opened" }, log.ToArray());
        Assert.Equal(new[] { "->A", "A>B" }, changes.ToArray());
    }

    [Fact]
    public void Pop_closes_the_top_and_uncovers_the_one_below()
    {
        var (stack, log, changes) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        stack.Push(a);
        stack.Push(b);
        log.Clear();
        changes.Clear();

        Assert.True(stack.Pop());

        Assert.Same(a, stack.Top);
        Assert.Equal(new[] { "B:closed", "A:uncovered" }, log.ToArray());
        Assert.Equal(new[] { "B>A" }, changes.ToArray());
        Assert.True(stack.Pop());
        Assert.False(stack.Pop());
        Assert.Null(stack.Top);
    }

    [Fact]
    public void Replace_swaps_the_top_without_touching_the_menu_below()
    {
        var (stack, log, changes) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        var c = new FakeMenu("C", log);
        stack.Push(a);
        stack.Push(b);
        log.Clear();
        changes.Clear();

        Assert.True(stack.Replace(c));

        Assert.Equal(new[] { "A", "C" }, stack.Menus.Select(m => m.Id).ToArray());
        Assert.Equal(new[] { "B:closed", "C:opened" }, log.ToArray());
        Assert.Equal(new[] { "B>C" }, changes.ToArray());
    }

    [Fact]
    public void Replace_on_an_empty_stack_pushes()
    {
        var (stack, log, _) = Make();

        Assert.True(stack.Replace(new FakeMenu("A", log)));

        Assert.Equal(1, stack.Count);
    }

    [Fact]
    public void Only_the_top_menu_receives_input()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log) { OnAction = _ => true };
        stack.Push(a);
        stack.Push(b);

        Assert.True(stack.Dispatch(MenuInputAction.Down));

        Assert.Equal(new[] { MenuInputAction.Down }, b.Received.ToArray());
        Assert.Empty(a.Received);
    }

    [Fact]
    public void Dispatch_on_an_empty_stack_is_not_handled()
    {
        Assert.False(new MenuStack().Dispatch(MenuInputAction.Accept));
    }

    [Fact]
    public void Unhandled_back_pops_a_closable_menu()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        stack.Push(a);
        stack.Push(b);

        Assert.True(stack.Dispatch(MenuInputAction.Back));

        Assert.Same(a, stack.Top);
        Assert.Contains("B:closed", log);
    }

    [Fact]
    public void Back_handled_by_the_menu_does_not_pop()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log) { OnAction = action => action == MenuInputAction.Back };
        stack.Push(a);

        Assert.True(stack.Dispatch(MenuInputAction.Back));

        Assert.Same(a, stack.Top);
    }

    [Fact]
    public void Back_does_not_pop_a_menu_that_refuses_to_close_on_back()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log, closeOnBack: false);
        stack.Push(a);

        Assert.False(stack.Dispatch(MenuInputAction.Back));

        Assert.Same(a, stack.Top);
    }

    [Fact]
    public void Other_unhandled_actions_never_pop()
    {
        var (stack, log, _) = Make();
        stack.Push(new FakeMenu("A", log));

        Assert.False(stack.Dispatch(MenuInputAction.Accept));

        Assert.Equal(1, stack.Count);
    }

    [Fact]
    public void A_menu_that_pops_itself_in_back_handling_is_not_popped_twice()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        b.OnAction = action =>
        {
            if (action == MenuInputAction.Back) stack.Pop();
            return false;
        };
        stack.Push(a);
        stack.Push(b);

        stack.Dispatch(MenuInputAction.Back);

        Assert.Same(a, stack.Top);
        Assert.Equal(1, stack.Count);
    }

    [Fact]
    public void A_modal_menu_refuses_non_modal_pushes_but_accepts_modal_ones()
    {
        var (stack, log, _) = Make();
        var modal = new FakeMenu("M", log, modal: true);
        var plain = new FakeMenu("P", log);
        var modal2 = new FakeMenu("M2", log, modal: true);
        stack.Push(new FakeMenu("A", log));
        stack.Push(modal);

        Assert.False(stack.Push(plain));
        Assert.Equal(2, stack.Count);
        Assert.False(stack.Contains(plain));

        Assert.True(stack.Push(modal2));
        Assert.Same(modal2, stack.Top);

        stack.Pop();
        stack.Pop();
        Assert.True(stack.Push(plain));
    }

    [Fact]
    public void A_modal_top_cannot_be_replaced_by_a_non_modal_menu()
    {
        var (stack, log, _) = Make();
        var modal = new FakeMenu("M", log, modal: true);
        stack.Push(modal);

        Assert.False(stack.Replace(new FakeMenu("P", log)));

        Assert.Same(modal, stack.Top);
        Assert.True(stack.Replace(new FakeMenu("M2", log, modal: true)));
    }

    [Fact]
    public void The_same_menu_cannot_be_on_the_stack_twice()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log);
        stack.Push(a);

        Assert.False(stack.Push(a));
        Assert.False(stack.Replace(a));
        Assert.Equal(1, stack.Count);
    }

    [Fact]
    public void Removing_a_buried_menu_closes_it_without_changing_the_top()
    {
        var (stack, log, changes) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        stack.Push(a);
        stack.Push(b);
        log.Clear();
        changes.Clear();

        Assert.True(stack.Remove(a));

        Assert.Same(b, stack.Top);
        Assert.Equal(new[] { "A:closed" }, log.ToArray());
        Assert.Empty(changes);
        Assert.False(stack.Remove(a));
    }

    [Fact]
    public void Removing_the_top_behaves_like_pop()
    {
        var (stack, log, changes) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        stack.Push(a);
        stack.Push(b);
        changes.Clear();

        Assert.True(stack.Remove(b));

        Assert.Same(a, stack.Top);
        Assert.Equal(new[] { "B>A" }, changes.ToArray());
    }

    [Fact]
    public void Clear_closes_every_menu_top_first_and_reports_one_change()
    {
        var (stack, log, changes) = Make();
        stack.Push(new FakeMenu("A", log));
        stack.Push(new FakeMenu("B", log));
        stack.Push(new FakeMenu("C", log));
        log.Clear();
        changes.Clear();

        Assert.True(stack.Clear());

        Assert.Equal(0, stack.Count);
        Assert.Equal(new[] { "C:closed", "B:closed", "A:closed" }, log.ToArray());
        Assert.Equal(new[] { "C>-" }, changes.ToArray());
        Assert.False(stack.Clear());
    }

    [Fact]
    public void A_push_made_inside_on_opened_is_queued_and_applied_after_the_outer_call()
    {
        var (stack, log, _) = Make();
        var b = new FakeMenu("B", log);
        var a = new FakeMenu("A", log);
        var countInside = -1;
        var queuedResult = false;
        a.Opened = () =>
        {
            queuedResult = stack.Push(b);
            countInside = stack.Count;
        };

        stack.Push(a);

        Assert.True(queuedResult);
        Assert.Equal(1, countInside);
        Assert.Equal(new[] { "A:opened", "A:covered", "B:opened" }, log.ToArray());
        Assert.Same(b, stack.Top);
    }

    [Fact]
    public void A_push_made_inside_a_top_changed_handler_is_queued_in_order()
    {
        var (stack, log, _) = Make();
        var b = new FakeMenu("B", log);
        var pushed = false;
        stack.TopChanged += (_, now) =>
        {
            if (now?.Id == "A" && !pushed)
            {
                pushed = true;
                stack.Push(b);
            }
        };

        stack.Push(new FakeMenu("A", log));

        Assert.Equal(new[] { "A", "B" }, stack.Menus.Select(m => m.Id).ToArray());
    }

    [Fact]
    public void A_pop_requested_from_handle_action_is_applied_after_the_handler_returns()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        var countInside = -1;
        b.OnAction = _ =>
        {
            stack.Pop();
            countInside = stack.Count;
            return true;
        };
        stack.Push(a);
        stack.Push(b);

        Assert.True(stack.Dispatch(MenuInputAction.Accept));

        Assert.Equal(2, countInside);
        Assert.Same(a, stack.Top);
    }

    [Fact]
    public void Queued_operations_run_in_the_order_they_were_requested()
    {
        var (stack, log, _) = Make();
        var a = new FakeMenu("A", log);
        var b = new FakeMenu("B", log);
        var c = new FakeMenu("C", log);
        a.Opened = () =>
        {
            stack.Push(b);
            stack.Pop();
            stack.Push(c);
        };

        stack.Push(a);

        Assert.Equal(new[] { "A", "C" }, stack.Menus.Select(m => m.Id).ToArray());
        Assert.Equal(new[] { "A:opened", "A:covered", "B:opened", "B:closed", "A:uncovered", "A:covered", "C:opened" }, log.ToArray());
    }

    [Fact]
    public void A_throwing_callback_does_not_leave_the_stack_stuck_in_a_call()
    {
        var (stack, log, changes) = Make();
        var bad = new FakeMenu("bad", log) { Opened = () => throw new InvalidOperationException("boom") };

        Assert.Throws<InvalidOperationException>(() => stack.Push(bad));

        Assert.Equal(0, stack.Count);
        Assert.Null(stack.Top);
        Assert.False(stack.Contains(bad));
        Assert.Empty(changes);
        Assert.True(stack.Push(new FakeMenu("good", log)));
        Assert.Equal("good", stack.Top?.Id);
        Assert.Equal(new[] { "->good" }, changes.ToArray());
    }

    [Fact]
    public void A_push_whose_on_opened_throws_leaves_the_menu_below_on_top_and_uncovered()
    {
        var (stack, log, changes) = Make();
        var a = new FakeMenu("A", log);
        stack.Push(a);
        changes.Clear();
        log.Clear();
        var bad = new FakeMenu("bad", log) { Opened = () => throw new InvalidOperationException("boom") };

        Assert.Throws<InvalidOperationException>(() => stack.Push(bad));

        Assert.Same(a, stack.Top);
        Assert.Equal(1, stack.Count);
        Assert.Empty(changes);
        Assert.Equal(new[] { "A:covered", "bad:opened", "A:uncovered" }, log.ToArray());
    }

    [Fact]
    public void A_null_menu_is_rejected()
    {
        var stack = new MenuStack();

        Assert.Throws<ArgumentNullException>(() => stack.Push(null!));
        Assert.Throws<ArgumentNullException>(() => stack.Replace(null!));
        Assert.Throws<ArgumentNullException>(() => stack.Remove(null!));
    }
}

public class MenuInputMapperTests
{
    static MenuActionChange Press(MenuInputAction action) => new(action, MenuPhase.Press);

    static MenuActionChange Release(MenuInputAction action) => new(action, MenuPhase.Release);

    static MenuActionChange Pulse(MenuInputAction action) => new(action, MenuPhase.Pulse);

    [Theory]
    [InlineData(MenuDevice.Keyboard)]
    [InlineData(MenuDevice.Controller)]
    [InlineData(MenuDevice.Mouse)]
    public void Every_action_is_reachable_from_every_device(MenuDevice device)
    {
        var covered = device switch
        {
            MenuDevice.Keyboard => MenuInputBindings.Keyboard.Select(b => b.Action),
            MenuDevice.Controller => MenuInputBindings.Pad.Select(b => b.Action).Concat(MenuInputBindings.Axes.Select(b => b.Action)),
            _ => MenuInputBindings.Mouse.Select(b => b.Action),
        };

        foreach (var action in Enum.GetValues<MenuInputAction>())
        {
            Assert.Contains(action, covered);
            Assert.False(string.IsNullOrEmpty(MenuInputBindings.PrimaryLabel(action, device)), $"{action} has no {device} label");
        }
    }

    [Fact]
    public void Every_keyboard_binding_maps_to_its_declared_action()
    {
        foreach (var binding in MenuInputBindings.Keyboard)
        {
            var changes = new MenuInputMapper().Map(MenuInputEvent.FromKey(binding.Key, true, binding.Modifiers));

            Assert.Equal(new[] { Press(binding.Action) }, changes.ToArray());
        }
    }

    [Fact]
    public void Every_controller_button_binding_maps_to_its_declared_action()
    {
        foreach (var binding in MenuInputBindings.Pad)
        {
            var changes = new MenuInputMapper().Map(MenuInputEvent.FromPad(binding.Button, true));

            Assert.Equal(new[] { Press(binding.Action) }, changes.ToArray());
        }
    }

    [Fact]
    public void Every_controller_axis_binding_maps_to_its_declared_action()
    {
        foreach (var binding in MenuInputBindings.Axes)
        {
            var changes = new MenuInputMapper().Map(MenuInputEvent.FromAxis(binding.Axis, binding.Positive ? 1.0 : -1.0));

            Assert.Equal(new[] { Press(binding.Action) }, changes.ToArray());
        }
    }

    [Fact]
    public void Every_mouse_binding_maps_to_its_declared_action()
    {
        foreach (var binding in MenuInputBindings.Mouse)
        {
            var changes = new MenuInputMapper().Map(MenuInputEvent.FromMouse(binding.Button, true, binding.Modifiers));
            var wheel = binding.Button is MenuMouseButton.WheelUp or MenuMouseButton.WheelDown
                or MenuMouseButton.WheelLeft or MenuMouseButton.WheelRight;

            Assert.Equal(new[] { wheel ? Pulse(binding.Action) : Press(binding.Action) }, changes.ToArray());
        }
    }

    [Fact]
    public void No_two_bindings_on_one_device_share_the_same_trigger()
    {
        var keys = MenuInputBindings.Keyboard.Select(b => (b.Key, b.Modifiers));
        var mouse = MenuInputBindings.Mouse.Select(b => (b.Button, b.Modifiers));
        var pad = MenuInputBindings.Pad.Select(b => b.Button);
        var axes = MenuInputBindings.Axes.Select(b => (b.Axis, b.Positive));

        Assert.Equal(keys.Count(), keys.Distinct().Count());
        Assert.Equal(mouse.Count(), mouse.Distinct().Count());
        Assert.Equal(pad.Count(), pad.Distinct().Count());
        Assert.Equal(axes.Count(), axes.Distinct().Count());
    }

    [Fact]
    public void A_key_release_releases_the_action_it_pressed_even_if_modifiers_changed()
    {
        var mapper = new MenuInputMapper();

        var down = mapper.Map(MenuInputEvent.FromKey(MenuKey.F, true, MenuModifiers.Ctrl));
        var up = mapper.Map(MenuInputEvent.FromKey(MenuKey.F, false));

        Assert.Equal(new[] { Press(MenuInputAction.Search) }, down.ToArray());
        Assert.Equal(new[] { Release(MenuInputAction.Search) }, up.ToArray());
    }

    [Fact]
    public void Plain_f_is_favourite_and_ctrl_f_is_search()
    {
        var plain = new MenuInputMapper().Map(MenuInputEvent.FromKey(MenuKey.F, true));
        var ctrl = new MenuInputMapper().Map(MenuInputEvent.FromKey(MenuKey.F, true, MenuModifiers.Ctrl));

        Assert.Equal(new[] { Press(MenuInputAction.Favourite) }, plain.ToArray());
        Assert.Equal(new[] { Press(MenuInputAction.Search) }, ctrl.ToArray());
    }

    [Fact]
    public void Key_echo_events_and_duplicate_presses_are_ignored()
    {
        var mapper = new MenuInputMapper();
        mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, true));

        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, true, echo: true)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, true)));
        Assert.Equal(new[] { Release(MenuInputAction.Down) }, mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, false)).ToArray());
        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, false)));
    }

    [Fact]
    public void Unmapped_keys_and_modifier_combinations_do_nothing()
    {
        var mapper = new MenuInputMapper();

        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.None, true)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.Up, true, MenuModifiers.Ctrl)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.Up, false)));
    }

    [Fact]
    public void Stick_presses_at_the_press_threshold_and_releases_below_the_release_threshold()
    {
        var mapper = new MenuInputMapper();

        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.3)));
        Assert.Equal(new[] { Press(MenuInputAction.Up) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.6)).ToArray());
        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.4)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.9)));
        Assert.Equal(new[] { Release(MenuInputAction.Up) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.2)).ToArray());
        Assert.Equal(new[] { Press(MenuInputAction.Up) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.7)).ToArray());
    }

    [Fact]
    public void Flicking_the_stick_through_centre_releases_one_direction_and_presses_the_other()
    {
        var mapper = new MenuInputMapper();
        mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftX, 0.9));

        var changes = mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftX, -0.9));

        Assert.Equal(new[] { Press(MenuInputAction.Left) }.Concat(new[] { Release(MenuInputAction.Right) }).OrderBy(c => c.Action).ToArray(),
            changes.OrderBy(c => c.Action).ToArray());
    }

    [Fact]
    public void Triggers_page_up_and_down_and_ignore_unbound_axes()
    {
        var mapper = new MenuInputMapper();

        Assert.Equal(new[] { Press(MenuInputAction.PageUp) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerLeft, 0.8)).ToArray());
        Assert.Equal(new[] { Press(MenuInputAction.PageDown) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerRight, 1.0)).ToArray());
        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.None, 1.0)));
    }

    [Fact]
    public void Wheel_events_pulse_once_and_ignore_the_release()
    {
        var mapper = new MenuInputMapper();

        Assert.Equal(new[] { Pulse(MenuInputAction.Down) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelDown, true)).ToArray());
        Assert.Empty(mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelDown, false)));
        Assert.Equal(new[] { Pulse(MenuInputAction.Down) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelDown, true)).ToArray());
    }

    [Fact]
    public void Mouse_modifiers_select_the_action()
    {
        var mapper = new MenuInputMapper();

        Assert.Equal(Press(MenuInputAction.Accept), mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Left, true)).Single());
        mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Left, false));
        Assert.Equal(Press(MenuInputAction.Sort), mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Left, true, MenuModifiers.Shift)).Single());
        Assert.Equal(Release(MenuInputAction.Sort), mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Left, false)).Single());
        Assert.Empty(mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Left, true, MenuModifiers.Shift | MenuModifiers.Ctrl)));
    }

    [Fact]
    public void A_modified_click_released_without_the_modifier_does_not_kill_later_modified_clicks()
    {
        var driver = new MenuInputDriver();

        var first = driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.Left, true, MenuModifiers.Shift));
        var release = driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.Left, false));
        var second = driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.Left, true, MenuModifiers.Shift));

        Assert.Equal(new[] { MenuInputAction.Sort }, first.ToArray());
        Assert.Empty(release);
        Assert.Equal(new[] { MenuInputAction.Sort }, second.ToArray());
    }

    [Fact]
    public void An_unmatched_release_produces_no_actions_in_the_driver_and_the_mapper()
    {
        var driver = new MenuInputDriver();

        Assert.Empty(driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.Left, false)));
        Assert.Empty(new MenuInputMapper().Map(MenuInputEvent.FromMouse(MenuMouseButton.Left, false)));
        Assert.Equal(new[] { MenuInputAction.Compare },
            driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.Left, true, MenuModifiers.Ctrl)).ToArray());
    }

    [Fact]
    public void Reset_forgets_held_inputs()
    {
        var mapper = new MenuInputMapper();
        mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, true));
        mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, 0.9));

        mapper.Reset();

        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, false)));
        Assert.Equal(new[] { Press(MenuInputAction.Down) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, 0.9)).ToArray());
    }

    [Fact]
    public void Pad_button_lookup_for_hints_returns_the_bound_button_or_nothing_for_axis_only_actions()
    {
        Assert.Equal(MenuPadButton.A, MenuInputBindings.PadButtonFor(MenuInputAction.Accept));
        Assert.Null(MenuInputBindings.PadButtonFor(MenuInputAction.PageUp));
    }
}

public class MenuInputMapperThresholdTests
{
    static MenuActionChange Press(MenuInputAction action) => new(action, MenuPhase.Press);

    static MenuActionChange Release(MenuInputAction action) => new(action, MenuPhase.Release);

    static MenuActionChange Pulse(MenuInputAction action) => new(action, MenuPhase.Pulse);

    [Fact]
    public void The_axis_thresholds_are_half_to_press_and_just_over_a_third_to_release()
    {
        Assert.Equal(0.5, MenuInputMapper.AxisPress);
        Assert.Equal(0.35, MenuInputMapper.AxisRelease);
    }

    [Fact]
    public void A_stick_presses_at_exactly_the_press_threshold_and_not_below_it()
    {
        var mapper = new MenuInputMapper();

        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.49)));
        Assert.Equal(new[] { Press(MenuInputAction.Up) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.5)).ToArray());
    }

    [Fact]
    public void A_held_stick_stays_pressed_at_exactly_the_release_threshold_and_releases_just_below_it()
    {
        var mapper = new MenuInputMapper();
        mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -1.0));

        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.35)));
        Assert.Equal(new[] { Release(MenuInputAction.Up) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -0.349)).ToArray());
    }

    [Fact]
    public void A_stick_pushed_down_presses_down_only_and_one_pushed_right_presses_right_only()
    {
        var mapper = new MenuInputMapper();

        Assert.Equal(new[] { Press(MenuInputAction.Down) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, 0.9)).ToArray());
        Assert.Equal(new[] { Press(MenuInputAction.Right) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftX, 0.9)).ToArray());
        Assert.Equal(new[] { Release(MenuInputAction.Right) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftX, 0.0)).ToArray());
    }

    [Fact]
    public void A_trigger_pulled_the_wrong_way_does_nothing()
    {
        var mapper = new MenuInputMapper();

        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerLeft, -1.0)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerRight, -1.0)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerLeft, 0.49)));
    }

    [Fact]
    public void A_held_trigger_releases_when_it_drops_below_the_release_threshold()
    {
        var mapper = new MenuInputMapper();
        mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerRight, 0.5));

        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerRight, 0.35)));
        Assert.Equal(new[] { Release(MenuInputAction.PageDown) }, mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.TriggerRight, 0.3)).ToArray());
    }

    [Fact]
    public void Controller_events_with_neither_a_button_nor_an_axis_and_unknown_devices_map_to_nothing()
    {
        var mapper = new MenuInputMapper();

        Assert.Empty(mapper.Map(new MenuInputEvent { Device = MenuDevice.Controller, Pressed = true }));
        Assert.Empty(mapper.Map(new MenuInputEvent { Device = (MenuDevice)99, Key = MenuKey.Down, Pressed = true }));
    }

    [Fact]
    public void Pad_buttons_ignore_duplicate_presses_and_unmatched_releases_and_reset_forgets_them()
    {
        var mapper = new MenuInputMapper();

        Assert.Empty(mapper.Map(MenuInputEvent.FromPad(MenuPadButton.A, false)));
        Assert.Equal(new[] { Press(MenuInputAction.Accept) }, mapper.Map(MenuInputEvent.FromPad(MenuPadButton.A, true)).ToArray());
        Assert.Empty(mapper.Map(MenuInputEvent.FromPad(MenuPadButton.A, true)));

        mapper.Reset();

        Assert.Empty(mapper.Map(MenuInputEvent.FromPad(MenuPadButton.A, false)));
        Assert.Equal(new[] { Press(MenuInputAction.Accept) }, mapper.Map(MenuInputEvent.FromPad(MenuPadButton.A, true)).ToArray());
    }

    [Fact]
    public void Mouse_buttons_with_no_binding_or_an_unbound_modifier_do_nothing()
    {
        var mapper = new MenuInputMapper();

        Assert.Empty(mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.None, true)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Left, true, MenuModifiers.Alt | MenuModifiers.Ctrl)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelLeft, true, MenuModifiers.Shift)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelUp, true, MenuModifiers.Alt)));
        Assert.Empty(mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelUp, false, MenuModifiers.Ctrl)));
    }

    [Fact]
    public void Horizontal_wheel_and_the_other_buttons_map_to_their_actions()
    {
        var mapper = new MenuInputMapper();

        Assert.Equal(new[] { Pulse(MenuInputAction.Left) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelLeft, true)).ToArray());
        Assert.Equal(new[] { Pulse(MenuInputAction.Right) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelRight, true)).ToArray());
        Assert.Equal(new[] { Pulse(MenuInputAction.Right) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.WheelDown, true, MenuModifiers.Shift)).ToArray());
        Assert.Equal(new[] { Press(MenuInputAction.Back) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Right, true)).ToArray());
        Assert.Equal(new[] { Release(MenuInputAction.Back) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Right, false)).ToArray());
        Assert.Equal(new[] { Press(MenuInputAction.Favourite) }, mapper.Map(MenuInputEvent.FromMouse(MenuMouseButton.Middle, true)).ToArray());
    }

    [Fact]
    public void A_key_echo_is_ignored_even_for_a_release_and_the_real_release_still_arrives()
    {
        var mapper = new MenuInputMapper();
        mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, true));

        Assert.Empty(mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, false, echo: true)));
        Assert.Equal(new[] { Release(MenuInputAction.Down) }, mapper.Map(MenuInputEvent.FromKey(MenuKey.Down, false)).ToArray());
    }

    [Fact]
    public void Two_keys_bound_to_one_action_are_tracked_separately_by_the_mapper()
    {
        var mapper = new MenuInputMapper();

        Assert.Equal(new[] { Press(MenuInputAction.Accept) }, mapper.Map(MenuInputEvent.FromKey(MenuKey.Enter, true)).ToArray());
        Assert.Equal(new[] { Press(MenuInputAction.Accept) }, mapper.Map(MenuInputEvent.FromKey(MenuKey.Space, true)).ToArray());
        Assert.Equal(new[] { Release(MenuInputAction.Accept) }, mapper.Map(MenuInputEvent.FromKey(MenuKey.Enter, false)).ToArray());
        Assert.Equal(new[] { Release(MenuInputAction.Accept) }, mapper.Map(MenuInputEvent.FromKey(MenuKey.Space, false)).ToArray());
    }

    [Theory]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Up, "Up")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Down, "Down")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Left, "Left")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Right, "Right")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Accept, "Enter")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Back, "Esc")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.PageUp, "PgUp")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.PageDown, "PgDn")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Search, "/")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Sort, "S")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Compare, "C")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.Favourite, "F")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.TabPrev, "Shift+Tab")]
    [InlineData(MenuDevice.Keyboard, MenuInputAction.TabNext, "Tab")]
    [InlineData(MenuDevice.Controller, MenuInputAction.Up, "Up")]
    [InlineData(MenuDevice.Controller, MenuInputAction.Accept, "A")]
    [InlineData(MenuDevice.Controller, MenuInputAction.Back, "B")]
    [InlineData(MenuDevice.Controller, MenuInputAction.PageUp, "LT")]
    [InlineData(MenuDevice.Controller, MenuInputAction.PageDown, "RT")]
    [InlineData(MenuDevice.Controller, MenuInputAction.Search, "View")]
    [InlineData(MenuDevice.Controller, MenuInputAction.Sort, "Menu")]
    [InlineData(MenuDevice.Controller, MenuInputAction.Compare, "Y")]
    [InlineData(MenuDevice.Controller, MenuInputAction.Favourite, "X")]
    [InlineData(MenuDevice.Controller, MenuInputAction.TabPrev, "LB")]
    [InlineData(MenuDevice.Controller, MenuInputAction.TabNext, "RB")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Up, "Wheel up")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Down, "Wheel down")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Left, "Shift+Wheel up")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Right, "Shift+Wheel down")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.PageUp, "Ctrl+Wheel up")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.PageDown, "Ctrl+Wheel down")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Accept, "Click")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Back, "Right click")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Search, "Alt+Click")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Sort, "Shift+Click")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Compare, "Ctrl+Click")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.Favourite, "Middle click")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.TabPrev, "Mouse back")]
    [InlineData(MenuDevice.Mouse, MenuInputAction.TabNext, "Mouse forward")]
    public void The_primary_label_is_the_first_binding_listed_for_the_action_on_that_device(
        MenuDevice device, MenuInputAction action, string expected)
    {
        Assert.Equal(expected, MenuInputBindings.PrimaryLabel(action, device));
    }

    [Fact]
    public void An_unknown_device_has_no_label_and_throws()
    {
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(() => MenuInputBindings.PrimaryLabel(MenuInputAction.Up, (MenuDevice)42));

        Assert.Equal("device", thrown.ParamName);
    }

    [Theory]
    [InlineData(MenuInputAction.Up, MenuPadButton.DpadUp)]
    [InlineData(MenuInputAction.Down, MenuPadButton.DpadDown)]
    [InlineData(MenuInputAction.Left, MenuPadButton.DpadLeft)]
    [InlineData(MenuInputAction.Right, MenuPadButton.DpadRight)]
    [InlineData(MenuInputAction.Back, MenuPadButton.B)]
    [InlineData(MenuInputAction.Search, MenuPadButton.Back)]
    [InlineData(MenuInputAction.Sort, MenuPadButton.Start)]
    [InlineData(MenuInputAction.Compare, MenuPadButton.Y)]
    [InlineData(MenuInputAction.Favourite, MenuPadButton.X)]
    [InlineData(MenuInputAction.TabPrev, MenuPadButton.LeftShoulder)]
    [InlineData(MenuInputAction.TabNext, MenuPadButton.RightShoulder)]
    [InlineData(MenuInputAction.SwitchView, MenuPadButton.LeftStick)]
    public void Pad_button_lookup_returns_the_button_bound_to_each_action(MenuInputAction action, MenuPadButton expected)
    {
        Assert.Equal(expected, MenuInputBindings.PadButtonFor(action));
    }

    [Fact]
    public void Only_the_trigger_actions_have_no_pad_button()
    {
        Assert.Null(MenuInputBindings.PadButtonFor(MenuInputAction.PageDown));
        Assert.Equal(new[] { MenuInputAction.PageUp, MenuInputAction.PageDown },
            Enum.GetValues<MenuInputAction>().Where(a => MenuInputBindings.PadButtonFor(a) is null).ToArray());
    }
}

public class MenuInputRepeaterTimingTests
{
    static readonly MenuRepeatTiming Timing = new(0.5, 0.25);

    static MenuInputAction[] Advance(MenuInputRepeater repeater, double delta) => repeater.Advance(delta).ToArray();

    static MenuInputAction[] Advance(MenuInputDriver driver, double delta) => driver.Advance(delta).ToArray();

    [Fact]
    public void The_default_timing_is_a_400_ms_delay_then_80_ms_intervals()
    {
        Assert.Equal(new MenuRepeatTiming(0.4, 0.08), new MenuRepeatTiming());

        var early = new MenuInputRepeater();
        early.Press(MenuInputAction.Down);
        Assert.Empty(Advance(early, 0.39));

        var repeater = new MenuInputRepeater();
        repeater.Press(MenuInputAction.Down);
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.4));
        Assert.Empty(Advance(repeater, 0.04));
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.04));
    }

    [Fact]
    public void A_huge_frame_fires_exactly_ten_times_and_then_waits_one_full_interval()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);

        Assert.Equal(Enumerable.Repeat(MenuInputAction.Up, 10).ToArray(), Advance(repeater, 1000.0));
        Assert.Empty(Advance(repeater, 0.125));
        Assert.Equal(new[] { MenuInputAction.Up }, Advance(repeater, 0.125));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void A_zero_or_negative_interval_is_floored_at_one_millisecond(double interval)
    {
        var repeater = new MenuInputRepeater(new MenuRepeatTiming(0.5, interval));
        repeater.Press(MenuInputAction.Down);

        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.5));
        Assert.Equal(3, Advance(repeater, 0.0035).Length);
    }

    [Fact]
    public void Releasing_a_direction_that_is_not_the_latest_leaves_the_running_delay_alone()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);
        repeater.Press(MenuInputAction.Down);
        Assert.Empty(Advance(repeater, 0.25));

        repeater.Release(MenuInputAction.Up);

        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.25));
    }

    [Theory]
    [InlineData(false, MenuInputAction.Up)]
    [InlineData(true, MenuInputAction.Down)]
    [InlineData(true, MenuInputAction.Accept)]
    public void An_input_that_is_not_a_new_direction_leaves_the_running_repeat_alone(bool press, MenuInputAction action)
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Down);
        Assert.Empty(Advance(repeater, 0.25));

        if (press) repeater.Press(action);
        else repeater.Release(action);

        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.25));
    }

    [Fact]
    public void Pressing_a_second_direction_restarts_the_initial_delay_for_it()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);
        Assert.Empty(Advance(repeater, 0.25));

        repeater.Press(MenuInputAction.Down);

        Assert.Empty(Advance(repeater, 0.25));
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.25));
    }

    [Fact]
    public void Releasing_the_middle_of_three_held_directions_keeps_the_latest_and_releasing_it_resumes_the_oldest()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);
        repeater.Press(MenuInputAction.Down);
        repeater.Press(MenuInputAction.Left);
        Assert.Empty(Advance(repeater, 0.25));

        repeater.Release(MenuInputAction.Down);
        Assert.Equal(new[] { MenuInputAction.Left }, Advance(repeater, 0.25));

        repeater.Release(MenuInputAction.Left);
        Assert.Empty(Advance(repeater, 0.25));
        Assert.Equal(new[] { MenuInputAction.Up }, Advance(repeater, 0.25));
    }

    [Fact]
    public void Clear_forgets_every_held_direction_and_a_later_press_starts_a_fresh_delay()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);
        repeater.Press(MenuInputAction.Down);

        repeater.Clear();

        Assert.Empty(Advance(repeater, 5.0));
        repeater.Press(MenuInputAction.Left);
        Assert.Empty(Advance(repeater, 0.25));
        Assert.Equal(new[] { MenuInputAction.Left }, Advance(repeater, 0.25));
    }

    [Fact]
    public void An_infinite_delta_is_ignored_without_consuming_the_delay()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Down);

        Assert.Empty(Advance(repeater, double.PositiveInfinity));
        Assert.Empty(Advance(repeater, double.NegativeInfinity));

        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.5));
    }

    [Fact]
    public void The_driver_can_be_told_the_device_without_an_event()
    {
        var driver = new MenuInputDriver(Timing);

        driver.NoteDevice(MenuDevice.Mouse);
        Assert.Equal(MenuDevice.Mouse, driver.LastDevice);
        Assert.False(driver.UsingController);

        driver.NoteDevice(MenuDevice.Controller);
        Assert.True(driver.UsingController);
    }

    [Fact]
    public void Events_that_map_to_nothing_do_not_change_the_last_device()
    {
        var driver = new MenuInputDriver(Timing);
        driver.Handle(MenuInputEvent.FromPad(MenuPadButton.A, true));

        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.Down, true, echo: true)));
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.None, true)));
        Assert.Empty(driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.Left, false)));

        Assert.Equal(MenuDevice.Controller, driver.LastDevice);
    }

    [Fact]
    public void A_release_that_maps_to_a_held_action_updates_the_last_device()
    {
        var driver = new MenuInputDriver(Timing);
        driver.Handle(MenuInputEvent.FromKey(MenuKey.Down, true));
        driver.Handle(MenuInputEvent.FromPad(MenuPadButton.A, true));
        Assert.Equal(MenuDevice.Controller, driver.LastDevice);

        driver.Handle(MenuInputEvent.FromKey(MenuKey.Down, false));

        Assert.Equal(MenuDevice.Keyboard, driver.LastDevice);
    }

    [Fact]
    public void Two_keys_bound_to_one_action_emit_it_once_and_both_must_release_before_it_can_fire_again()
    {
        var driver = new MenuInputDriver(Timing);

        Assert.Equal(new[] { MenuInputAction.Accept }, driver.Handle(MenuInputEvent.FromKey(MenuKey.Enter, true)).ToArray());
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.Space, true)));
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.Enter, false)));
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.Enter, true)));
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.Enter, false)));
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.Space, false)));

        Assert.Equal(new[] { MenuInputAction.Accept }, driver.Handle(MenuInputEvent.FromKey(MenuKey.Space, true)).ToArray());
    }

    [Fact]
    public void Releasing_one_of_two_inputs_holding_a_direction_keeps_the_repeat_running()
    {
        var driver = new MenuInputDriver(Timing);
        driver.Handle(MenuInputEvent.FromKey(MenuKey.Up, true));
        driver.Handle(MenuInputEvent.FromPad(MenuPadButton.DpadUp, true));

        driver.Handle(MenuInputEvent.FromKey(MenuKey.Up, false));
        Assert.Equal(new[] { MenuInputAction.Up }, Advance(driver, 0.5));

        driver.Handle(MenuInputEvent.FromPad(MenuPadButton.DpadUp, false));
        Assert.Empty(Advance(driver, 5.0));
    }
}

public class MenuInputRepeatTests
{
    static readonly MenuRepeatTiming Timing = new(0.5, 0.25);

    static MenuInputAction[] Advance(MenuInputRepeater repeater, double delta) => repeater.Advance(delta).ToArray();

    static MenuInputAction[] Advance(MenuInputDriver driver, double delta) => driver.Advance(delta).ToArray();

    [Fact]
    public void Nothing_repeats_before_the_initial_delay_then_one_action_fires_each_interval()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Down);

        Assert.Empty(Advance(repeater, 0.25));
        Assert.Empty(Advance(repeater, 0.125));
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.125));
        Assert.Empty(Advance(repeater, 0.125));
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.125));
    }

    [Fact]
    public void A_long_frame_fires_every_interval_it_covered()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);

        Assert.Equal(new[] { MenuInputAction.Up, MenuInputAction.Up, MenuInputAction.Up }, Advance(repeater, 1.0));
    }

    [Fact]
    public void A_huge_frame_is_capped_instead_of_flooding()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);

        var fired = Advance(repeater, 1000.0);

        Assert.InRange(fired.Length, 1, 10);
        Assert.Empty(Advance(repeater, 0.125));
    }

    [Fact]
    public void Releasing_stops_the_repeat_and_a_new_press_restarts_the_delay()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Down);
        Advance(repeater, 0.5);

        repeater.Release(MenuInputAction.Down);

        Assert.Empty(Advance(repeater, 5.0));
        repeater.Press(MenuInputAction.Down);
        Assert.Empty(Advance(repeater, 0.25));
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.25));
    }

    [Theory]
    [InlineData(MenuInputAction.Accept)]
    [InlineData(MenuInputAction.Back)]
    [InlineData(MenuInputAction.Search)]
    [InlineData(MenuInputAction.Sort)]
    [InlineData(MenuInputAction.Compare)]
    [InlineData(MenuInputAction.Favourite)]
    [InlineData(MenuInputAction.TabPrev)]
    [InlineData(MenuInputAction.TabNext)]
    public void Only_movement_actions_repeat(MenuInputAction action)
    {
        var repeater = new MenuInputRepeater(Timing);

        repeater.Press(action);

        Assert.False(MenuInputRepeater.IsRepeatable(action));
        Assert.Empty(Advance(repeater, 10.0));
    }

    [Fact]
    public void Movement_actions_repeat()
    {
        foreach (var action in new[] { MenuInputAction.Up, MenuInputAction.Down, MenuInputAction.Left, MenuInputAction.Right, MenuInputAction.PageUp, MenuInputAction.PageDown })
            Assert.True(MenuInputRepeater.IsRepeatable(action));
    }

    [Fact]
    public void The_latest_held_direction_repeats_and_the_earlier_one_resumes_after_a_fresh_delay()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Up);
        repeater.Press(MenuInputAction.Down);

        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.5));

        repeater.Release(MenuInputAction.Down);

        Assert.Empty(Advance(repeater, 0.25));
        Assert.Equal(new[] { MenuInputAction.Up }, Advance(repeater, 0.25));
    }

    [Fact]
    public void Bad_deltas_are_ignored()
    {
        var repeater = new MenuInputRepeater(Timing);
        repeater.Press(MenuInputAction.Down);

        Assert.Empty(Advance(repeater, -1.0));
        Assert.Empty(Advance(repeater, double.NaN));
        Assert.Empty(Advance(repeater, 0.0));
        Assert.Empty(Advance(repeater, 0.25));
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(repeater, 0.25));
    }

    [Fact]
    public void Driver_emits_the_press_immediately_and_repeats_while_held()
    {
        var driver = new MenuInputDriver(Timing);

        var first = driver.Handle(MenuInputEvent.FromKey(MenuKey.Down, true));

        Assert.Equal(new[] { MenuInputAction.Down }, first.ToArray());
        Assert.Empty(Advance(driver, 0.25));
        Assert.Equal(new[] { MenuInputAction.Down }, Advance(driver, 0.25));
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.Down, false)));
        Assert.Empty(Advance(driver, 5.0));
    }

    [Fact]
    public void Driver_does_not_repeat_accept_or_wheel_pulses()
    {
        var driver = new MenuInputDriver(Timing);

        Assert.Equal(new[] { MenuInputAction.Accept }, driver.Handle(MenuInputEvent.FromPad(MenuPadButton.A, true)).ToArray());
        Assert.Equal(new[] { MenuInputAction.Down }, driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.WheelDown, true)).ToArray());
        Assert.Equal(new[] { MenuInputAction.Down }, driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.WheelDown, true)).ToArray());
        Assert.Empty(Advance(driver, 5.0));
    }

    [Fact]
    public void Dpad_and_stick_holding_the_same_direction_emit_once_and_repeat_until_both_release()
    {
        var driver = new MenuInputDriver(Timing);

        var dpad = driver.Handle(MenuInputEvent.FromPad(MenuPadButton.DpadUp, true));
        var stick = driver.Handle(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, -1.0));

        Assert.Equal(new[] { MenuInputAction.Up }, dpad.ToArray());
        Assert.Empty(stick);

        driver.Handle(MenuInputEvent.FromPad(MenuPadButton.DpadUp, false));
        Assert.Equal(new[] { MenuInputAction.Up }, Advance(driver, 0.5));

        driver.Handle(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, 0.0));
        Assert.Empty(Advance(driver, 5.0));
    }

    [Fact]
    public void Driver_tracks_the_last_device_that_produced_an_action()
    {
        var driver = new MenuInputDriver(Timing);
        Assert.False(driver.UsingController);

        driver.Handle(MenuInputEvent.FromPad(MenuPadButton.A, true));
        Assert.Equal(MenuDevice.Controller, driver.LastDevice);
        Assert.True(driver.UsingController);

        driver.Handle(MenuInputEvent.FromAxis(MenuPadAxis.LeftX, 0.1));
        Assert.True(driver.UsingController);

        driver.Handle(MenuInputEvent.FromMouse(MenuMouseButton.WheelUp, true));
        Assert.Equal(MenuDevice.Mouse, driver.LastDevice);

        driver.Handle(MenuInputEvent.FromKey(MenuKey.Enter, true));
        Assert.Equal(MenuDevice.Keyboard, driver.LastDevice);
    }

    [Fact]
    public void Stick_noise_below_the_threshold_does_not_flip_the_device()
    {
        var driver = new MenuInputDriver(Timing);
        driver.Handle(MenuInputEvent.FromKey(MenuKey.Enter, true));

        driver.Handle(MenuInputEvent.FromAxis(MenuPadAxis.LeftX, 0.2));

        Assert.Equal(MenuDevice.Keyboard, driver.LastDevice);
    }

    [Fact]
    public void Reset_drops_held_directions()
    {
        var driver = new MenuInputDriver(Timing);
        driver.Handle(MenuInputEvent.FromKey(MenuKey.Down, true));

        driver.Reset();

        Assert.Empty(Advance(driver, 5.0));
        Assert.Equal(new[] { MenuInputAction.Down }, driver.Handle(MenuInputEvent.FromKey(MenuKey.Down, true)).ToArray());
    }
}

public sealed class MenuKeyOverrideTests
{
    private static readonly IReadOnlyList<KeyBinding> Special = SpecialMenuArt.KeyOverrides;

    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$ACCEPT\tACCEPT\n$RESET\tRESET\n"));

    private static MenuInputAction? Press(IReadOnlyList<KeyBinding>? overrides, MenuKey key, MenuModifiers modifiers = MenuModifiers.None)
    {
        var mapper = new MenuInputMapper { KeyOverrides = overrides };
        var changes = mapper.Map(MenuInputEvent.FromKey(key, true, modifiers));
        return changes.Count == 0 ? null : changes[0].Action;
    }

    [Fact]
    public void Without_overrides_T_does_nothing_R_switches_the_view_and_C_and_F_keep_their_global_actions()
    {
        Assert.Equal(MenuInputAction.SwitchView, Press(null, MenuKey.R));
        Assert.Null(Press(null, MenuKey.T));
        Assert.Equal(MenuInputAction.Compare, Press(null, MenuKey.C));
        Assert.Equal(MenuInputAction.Favourite, Press(null, MenuKey.F));
    }

    [Fact]
    public void The_overrides_bind_R_to_confirm_and_T_to_reset()
    {
        Assert.Equal(MenuInputAction.Favourite, Press(Special, MenuKey.R));
        Assert.Equal(MenuInputAction.Compare, Press(Special, MenuKey.T));
    }

    [Fact]
    public void An_overridden_action_loses_its_global_keys_but_other_keys_stay()
    {
        Assert.Null(Press(Special, MenuKey.C));
        Assert.Null(Press(Special, MenuKey.F));
        Assert.Equal(MenuInputAction.Search, Press(Special, MenuKey.F, MenuModifiers.Ctrl));
        Assert.Equal(MenuInputAction.Accept, Press(Special, MenuKey.Enter));
        Assert.Equal(MenuInputAction.Back, Press(Special, MenuKey.Escape));
    }

    [Fact]
    public void Pad_buttons_keep_their_global_actions_so_X_confirms_and_Y_resets()
    {
        var mapper = new MenuInputMapper { KeyOverrides = Special };
        Assert.Equal(MenuInputAction.Favourite, mapper.Map(MenuInputEvent.FromPad(MenuPadButton.X, true))[0].Action);
        Assert.Equal(MenuInputAction.Compare, mapper.Map(MenuInputEvent.FromPad(MenuPadButton.Y, true))[0].Action);
    }

    [Fact]
    public void The_driver_forwards_the_overrides_to_its_mapper()
    {
        var driver = new MenuInputDriver { KeyOverrides = Special };
        Assert.Equal(new[] { MenuInputAction.Compare }, driver.Handle(MenuInputEvent.FromKey(MenuKey.T, true)));
        driver.KeyOverrides = null;
        driver.Reset();
        Assert.Empty(driver.Handle(MenuInputEvent.FromKey(MenuKey.T, true)));
    }

    [Fact]
    public void Labels_follow_the_overrides_only_for_the_keyboard()
    {
        Assert.Equal("R", MenuInputBindings.PrimaryLabel(MenuInputAction.Favourite, MenuDevice.Keyboard, Special));
        Assert.Equal("T", MenuInputBindings.PrimaryLabel(MenuInputAction.Compare, MenuDevice.Keyboard, Special));
        Assert.Equal("F", MenuInputBindings.PrimaryLabel(MenuInputAction.Favourite, MenuDevice.Keyboard));
        Assert.Equal("X", MenuInputBindings.PrimaryLabel(MenuInputAction.Favourite, MenuDevice.Controller, Special));
        Assert.Equal("S", MenuInputBindings.PrimaryLabel(MenuInputAction.Sort, MenuDevice.Keyboard, Special));
    }

    [Fact]
    public void The_hint_bar_shows_the_real_keys_and_pad_glyphs_in_the_real_order()
    {
        var keys = SwfHintBars.Build(SpecialMenuArt.Hints(Words), false, Special);
        Assert.Equal(new[] { ("T", "RESET"), ("R", "ACCEPT") }, keys.Select(h => (h.Key, h.Text)));
        Assert.All(keys, h => Assert.Equal(SwfHintBars.NoGlyph, h.Glyph));
        var pad = SwfHintBars.Build(SpecialMenuArt.Hints(Words), true, Special);
        Assert.Equal(new[] { ("Y", 'D'), ("X", 'C') }, pad.Select(h => (h.Key, h.Glyph)));
    }

    [Fact]
    public void The_global_hint_bar_is_unchanged_when_no_overrides_are_given()
    {
        var keys = SwfHintBars.Build(SpecialMenuArt.Hints(Words), false);
        Assert.Equal(new[] { "C", "F" }, keys.Select(h => h.Key));
    }
}

public sealed class MenuLayoutTests
{
    private static readonly LayoutRect None = new(0, 0, 0, 0);

    private static MenuLayout Layout(double stageWidth, double stageHeight, params LayoutRow[] rows) =>
        new("message_box", "default", stageWidth, stageHeight, [], rows);

    private static LayoutRow Row(string path, LayoutRect rect) =>
        new(path, LayoutRowKind.Shape, 0, true, rect, null);

    [Fact]
    public void ResolvePrefersTheCachedRowOverTheDefault()
    {
        var cached = Layout(1920, 1080, Row("title", new(1, 2, 3, 4)));
        var fallback = Layout(1280, 720, Row("title", new(9, 9, 9, 9)));
        var resolved = LayoutRows.Resolve(cached, fallback, "title");
        Assert.NotNull(resolved);
        Assert.Same(cached, resolved.Value.Layout);
        Assert.Equal(new LayoutRect(1, 2, 3, 4), resolved.Value.Row.Rect);
    }

    [Fact]
    public void ResolveFallsBackToTheDefaultRowWhenTheCacheLacksIt()
    {
        var cached = Layout(1920, 1080, Row("renamed", new(1, 2, 3, 4)));
        var fallback = Layout(1280, 720, Row("title", new(9, 9, 9, 9)));
        var resolved = LayoutRows.Resolve(cached, fallback, "title");
        Assert.NotNull(resolved);
        Assert.Same(fallback, resolved.Value.Layout);
        Assert.Equal(new LayoutRect(9, 9, 9, 9), resolved.Value.Row.Rect);
    }

    [Fact]
    public void ResolveScalesADefaultRowWithTheDefaultStage()
    {
        var cached = Layout(1920, 1080);
        var fallback = Layout(1280, 720, Row("title", None));
        var resolved = LayoutRows.Resolve(cached, fallback, "title");
        Assert.NotNull(resolved);
        Assert.Equal(1280.0, resolved.Value.Layout.StageWidth);
        Assert.Equal(720.0, resolved.Value.Layout.StageHeight);
    }

    [Fact]
    public void ResolveWithoutAnyCachedLayoutUsesTheDefault()
    {
        var fallback = Layout(1280, 720, Row("title", new(9, 9, 9, 9)));
        var resolved = LayoutRows.Resolve(null, fallback, "title");
        Assert.NotNull(resolved);
        Assert.Same(fallback, resolved.Value.Layout);
    }

    [Fact]
    public void ResolveReturnsNothingForAPathNoLayoutHas()
    {
        var cached = Layout(1920, 1080, Row("title", None));
        var fallback = Layout(1280, 720, Row("title", None));
        Assert.Null(LayoutRows.Resolve(cached, fallback, "missing"));
    }

    [Theory]
    [InlineData(1920, 1200, 1.5, 0.0, 60.0)]
    [InlineData(1280, 1440, 1.0, 0.0, 360.0)]
    [InlineData(2560, 720, 1.0, 640.0, 0.0)]
    public void FitScalesByTheSmallerAxisAndCentresTheStage(int width, int height, double scale, double offsetX, double offsetY)
    {
        var fit = StageFit.Fit(new(0, 0, width, height), new(0, 0, width, height), 1280, 720);
        Assert.Equal(scale, fit.Scale, 6);
        Assert.Equal(offsetX, fit.OffsetX, 6);
        Assert.Equal(offsetY, fit.OffsetY, 6);
    }

    [Fact]
    public void FitKeepsTheStageInsideTheSafeAreaNotTheWholeArea()
    {
        var fit = StageFit.Fit(new(0, 0, 1920, 1080), new(96, 54, 1728, 972), 1280, 720);
        var stage = fit.Apply(new(0, 0, 1280, 720));
        Assert.Equal(96.0, stage.X, 6);
        Assert.Equal(54.0, stage.Y, 6);
        Assert.Equal(1728.0, stage.Width, 6);
        Assert.Equal(972.0, stage.Height, 6);
    }

    [Fact]
    public void FitUsesTheWholeAreaWhenTheSafeAreaIsEmpty()
    {
        var fit = StageFit.Fit(new(0, 0, 1920, 1080), None, 1280, 720);
        Assert.Equal(1.5, fit.Scale, 6);
        Assert.Equal(0.0, fit.OffsetX, 6);
        Assert.Equal(0.0, fit.OffsetY, 6);
    }

    [Fact]
    public void FitOfAZeroAreaGivesZeroSizesNotNaN()
    {
        var fit = StageFit.Fit(None, None, 1280, 720);
        var rect = fit.Apply(new(10, 20, 300, 40));
        Assert.Equal(0.0, rect.Width, 6);
        Assert.Equal(0.0, rect.Height, 6);
        Assert.False(double.IsNaN(rect.X) || double.IsNaN(rect.Y));
    }

    [Fact]
    public void ApplyMapsARowThroughTheTransform()
    {
        var transform = new StageTransform(1.5, 0, 60);
        Assert.Equal(new LayoutRect(150, 135, 300, 60), transform.Apply(new(100, 50, 200, 40)));
    }

    [Fact]
    public void DefaultLayoutsUseTheDefaultStateAndAPositiveStage()
    {
        Assert.Equal(new[] { "message_box", "list_menu", "detail_pane", "settings_list", "settings_detail" }, DefaultLayouts.All.Select(layout => layout.Menu));
        Assert.All(DefaultLayouts.All, layout =>
        {
            Assert.Equal(DefaultLayouts.State, layout.State);
            Assert.True(layout.StageWidth > 0 && layout.StageHeight > 0);
        });
    }

    [Fact]
    public void DefaultRowPathsAreUniqueWithinEachMenu()
    {
        foreach (var layout in DefaultLayouts.All)
        {
            var paths = layout.Rows.Select(row => row.Path).ToList();
            Assert.Equal(paths.Count, paths.Distinct().Count());
        }
    }

    [Fact]
    public void DefaultRowsStayInsideTheirStage()
    {
        foreach (var layout in DefaultLayouts.All)
        {
            foreach (var row in layout.Rows)
            {
                var rect = row.Rect;
                Assert.True(rect.X >= 0 && rect.Y >= 0, $"{layout.Menu}/{row.Path} starts outside the stage");
                Assert.True(rect.X + rect.Width <= layout.StageWidth && rect.Y + rect.Height <= layout.StageHeight,
                    $"{layout.Menu}/{row.Path} ends outside the stage");
            }
        }
    }
}

public class MenuSoundMapTests
{
    [Theory]
    [InlineData("perk.first", "UIPerkMenuChoosePerkFirstRank")]
    [InlineData("perk.rank", "UIPerkMenuChoosePerk")]
    [InlineData("menu.close", "UIMenuCancel")]
    [InlineData("terminal.accept", "UITerminalCharEnter")]
    [InlineData("store_a", "UITerminalHardDriveA")]
    [InlineData("store_b", "UITerminalHardDriveB")]
    [InlineData("trade.commit", "ITMBarter")]
    [InlineData("bench.build_fail", "UIMenuCancel")]
    [InlineData("accept", "UIMenuOK")]
    [InlineData("cancel", "UIMenuCancel")]
    [InlineData("ok", "UIMenuOK")]
    [InlineData("select_move", "UIMenuFocus")]
    [InlineData("focus.move", "UIMenuFocus")]
    [InlineData("menu.back", "UIMenuCancel")]
    [InlineData("menu.confirm", "UIMenuOK")]
    [InlineData("menu.forward", "UIMenuOK")]
    [InlineData("menu.tab", "UIMenuPrevNext")]
    [InlineData("ui.accept", "UIMenuOK")]
    [InlineData("ui.open", "UIMenuOK")]
    [InlineData("Focus", "UIMenuFocus")]
    [InlineData("Confirm", "UIMenuOK")]
    [InlineData("Cancel", "UIMenuCancel")]
    [InlineData("password_bad", "UITerminalPasswordBad")]
    [InlineData("build.place", "UIWorkshopModeItemPutDownGeneric")]
    [InlineData("Transition", "UIPipBoyScreenBurstStatic")]
    public void KnownCuesAreMapped(string name, string id) => Assert.Equal(id, MenuSoundMap.EditorId(name));

    [Theory]
    [InlineData("menu.blocked")]
    [InlineData("type_skip")]
    [InlineData("no.such.cue")]
    [InlineData("ui.error")]
    public void UnmappedOrUnknownCuesFallBackToSilence(string name) => Assert.Null(MenuSoundMap.EditorId(name));

    [Fact]
    public void MappedAndUnmappedDoNotOverlap() =>
        Assert.Empty(MenuSoundMap.Mapped.Keys.Intersect(MenuSoundMap.Unmapped));
}

public sealed class MenuSoundsVoiceCapTests
{
    [Fact]
    public void SeventeenthTakeFailsUntilOneSlotIsReleased()
    {
        var voices = new VoiceLimit(16);
        for (int i = 0; i < 16; i++)
            Assert.True(voices.TryTake());
        Assert.False(voices.TryTake());
        voices.Release();
        Assert.True(voices.TryTake());
    }
}

public sealed class MenuSwfMappingTests
{
    [Fact]
    public void AMenuReadsItsArchiveEntryAndRowAliases()
    {
        var refs = MenuSwfMapping.Parse("""
            { "menus": [ { "menu": "list_menu", "archive": "C:/data/ui.ba2", "entry": "Interface/List.swf",
                           "rows": { "title": "Root/Header", "hint": "Root/Hint" } } ] }
            """);
        var menu = Assert.Single(refs);
        Assert.Equal("list_menu", menu.Menu);
        Assert.Equal("C:/data/ui.ba2", menu.Archive);
        Assert.Equal("Interface/List.swf", menu.Entry);
        Assert.Equal("Root/Header", menu.Rows["title"]);
        Assert.Equal("Root/Hint", menu.Rows["hint"]);
    }

    [Fact]
    public void ANullOrEmptyArchiveMeansALooseSwfFile()
    {
        var refs = MenuSwfMapping.Parse("""
            { "menus": [ { "menu": "a", "entry": "a.swf" },
                         { "menu": "b", "archive": null, "entry": "b.swf" },
                         { "menu": "c", "archive": "", "entry": "c.swf" } ] }
            """);
        Assert.All(refs, menu => Assert.Null(menu.Archive));
        Assert.Equal(new[] { "a", "b", "c" }, refs.Select(menu => menu.Menu));
    }

    [Fact]
    public void CommentsAndTrailingCommasAreAccepted()
    {
        var refs = MenuSwfMapping.Parse("""
            { // the list menu
              "menus": [
                { "menu": "a", "entry": "a.swf", /* loose */ "rows": { "t": "x", }, },
              ],
            }
            """);
        var menu = Assert.Single(refs);
        Assert.Equal("a", menu.Menu);
        Assert.Equal("x", menu.Rows["t"]);
    }

    [Fact]
    public void AnEmptyMenuListIsValid()
    {
        Assert.Empty(MenuSwfMapping.Parse("""{ "menus": [] }"""));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "menus": {} }""")]
    [InlineData("""{ "menus": [ 3 ] }""")]
    [InlineData("""{ "menus": [ { "entry": "a.swf" } ] }""")]
    [InlineData("""{ "menus": [ { "menu": "a" } ] }""")]
    [InlineData("""{ "menus": [ { "menu": " ", "entry": "a.swf" } ] }""")]
    [InlineData("""{ "menus": [ { "menu": "a", "entry": "a.swf", "archive": 3 } ] }""")]
    [InlineData("""{ "menus": [ { "menu": "a", "entry": "a.swf", "rows": [] } ] }""")]
    [InlineData("""{ "menus": [ { "menu": "a", "entry": "a.swf", "rows": { "t": 3 } } ] }""")]
    [InlineData("""{ "menus": [ { "menu": "a", "entry": "a.swf", "rows": { "t": "" } } ] }""")]
    public void AMalformedMappingIsRefused(string json)
    {
        Assert.Throws<FormatException>(() => MenuSwfMapping.Parse(json));
    }

    [Fact]
    public void ListingAMenuTwiceIsRefused()
    {
        var error = Assert.Throws<FormatException>(() => MenuSwfMapping.Parse("""
            { "menus": [ { "menu": "a", "entry": "1.swf" }, { "menu": "a", "entry": "2.swf" } ] }
            """));
        Assert.Contains("\"a\"", error.Message);
    }
}

public class UiInputRouterTests
{
    static UiInputContext Idle() => new(false, true, false, false, false, false, false);

    static UiRoute Route(UiInputAction action, UiInputContext context) => UiInputRouter.Route(action, context);

    [Fact]
    public void Idle_game_opens_what_each_action_names()
    {
        Assert.Equal(UiRoute.OpenPause, Route(UiInputAction.Pause, Idle()));
        Assert.Equal(UiRoute.OpenGallery, Route(UiInputAction.Gallery, Idle()));
        Assert.Equal(UiRoute.OpenPipBoy, Route(UiInputAction.PipBoy, Idle()));
    }

    [Theory]
    [InlineData(UiInputAction.Pause)]
    [InlineData(UiInputAction.Gallery)]
    [InlineData(UiInputAction.PipBoy)]
    public void Headless_routes_nothing_even_when_idle(UiInputAction action)
    {
        Assert.Equal(UiRoute.None, Route(action, Idle() with { Headless = true }));
    }

    [Fact]
    public void Headless_does_not_close_an_open_pipboy()
    {
        Assert.Equal(UiRoute.None, Route(UiInputAction.PipBoy, Idle() with { Headless = true, MenuOpen = true, PipBoyOnTop = true }));
    }

    [Fact]
    public void Pipboy_needs_a_registered_player()
    {
        Assert.Equal(UiRoute.None, Route(UiInputAction.PipBoy, Idle() with { PlayerRegistered = false }));
    }

    [Fact]
    public void Pause_and_gallery_do_not_need_a_registered_player()
    {
        var context = Idle() with { PlayerRegistered = false };

        Assert.Equal(UiRoute.OpenPause, Route(UiInputAction.Pause, context));
        Assert.Equal(UiRoute.OpenGallery, Route(UiInputAction.Gallery, context));
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void Nothing_opens_while_a_menu_overlay_loading_screen_or_block_owns_input(bool menu, bool overlay, bool loading, bool blocked)
    {
        var context = Idle() with { MenuOpen = menu, ModalOverlayOpen = overlay, LoadingVisible = loading, Blocked = blocked };

        Assert.Equal(UiRoute.None, Route(UiInputAction.Pause, context));
        Assert.Equal(UiRoute.None, Route(UiInputAction.Gallery, context));
        Assert.Equal(UiRoute.None, Route(UiInputAction.PipBoy, context));
    }

    [Fact]
    public void Pipboy_key_closes_an_open_pipboy()
    {
        var context = Idle() with { MenuOpen = true, PipBoyOnTop = true };

        Assert.Equal(UiRoute.ClosePipBoy, Route(UiInputAction.PipBoy, context));
    }

    [Fact]
    public void Pipboy_key_closes_even_after_the_player_is_gone_or_loading_shows()
    {
        var context = Idle() with { MenuOpen = true, PipBoyOnTop = true, PlayerRegistered = false, LoadingVisible = true, Blocked = true };

        Assert.Equal(UiRoute.ClosePipBoy, Route(UiInputAction.PipBoy, context));
    }

    [Fact]
    public void Pipboy_key_leaves_an_overlay_above_the_pipboy_alone()
    {
        var context = Idle() with { MenuOpen = true, PipBoyOnTop = true, ModalOverlayOpen = true };

        Assert.Equal(UiRoute.None, Route(UiInputAction.PipBoy, context));
    }

    [Fact]
    public void Pause_and_gallery_never_open_over_the_pipboy_so_escape_stays_with_the_menu_back_action()
    {
        var context = Idle() with { MenuOpen = true, PipBoyOnTop = true };

        Assert.Equal(UiRoute.None, Route(UiInputAction.Pause, context));
        Assert.Equal(UiRoute.None, Route(UiInputAction.Gallery, context));
    }

    [Fact]
    public void Occupied_is_true_for_any_single_reason_and_false_when_idle()
    {
        Assert.False(Idle().Occupied);
        Assert.True((Idle() with { MenuOpen = true }).Occupied);
        Assert.True((Idle() with { ModalOverlayOpen = true }).Occupied);
        Assert.True((Idle() with { LoadingVisible = true }).Occupied);
        Assert.True((Idle() with { Blocked = true }).Occupied);
        Assert.True((Idle() with { PipBoyOnTop = true }).Occupied);
    }
}

public class UiInputRouterExhaustiveTests
{
    static IEnumerable<UiInputContext> AllContexts() =>
        Enumerable.Range(0, 128).Select(bits => new UiInputContext(
            (bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0, (bits & 32) != 0, (bits & 64) != 0));

    [Fact]
    public void The_context_space_has_128_distinct_combinations()
    {
        Assert.Equal(128, AllContexts().Distinct().Count());
    }

    [Fact]
    public void Headless_routes_nothing_for_any_action_in_any_context()
    {
        foreach (var context in AllContexts().Where(c => c.Headless))
            foreach (var action in new[] { UiInputAction.Pause, UiInputAction.Gallery, UiInputAction.PipBoy })
                Assert.Equal(UiRoute.None, UiInputRouter.Route(action, context));
    }

    [Fact]
    public void Pause_and_gallery_open_exactly_when_nothing_else_owns_input_and_never_touch_the_pipboy()
    {
        foreach (var context in AllContexts().Where(c => !c.Headless))
        {
            Assert.Equal(context.Occupied ? UiRoute.None : UiRoute.OpenPause, UiInputRouter.Route(UiInputAction.Pause, context));
            Assert.Equal(context.Occupied ? UiRoute.None : UiRoute.OpenGallery, UiInputRouter.Route(UiInputAction.Gallery, context));
        }
    }

    [Fact]
    public void The_pipboy_action_only_ever_opens_or_closes_the_pipboy()
    {
        foreach (var context in AllContexts())
            Assert.Contains(UiInputRouter.Route(UiInputAction.PipBoy, context), new[] { UiRoute.None, UiRoute.OpenPipBoy, UiRoute.ClosePipBoy });
    }

    [Fact]
    public void The_pipboy_opens_only_for_a_registered_player_with_nothing_else_occupying_input()
    {
        var opens = AllContexts().Where(c => UiInputRouter.Route(UiInputAction.PipBoy, c) == UiRoute.OpenPipBoy).ToArray();

        Assert.Single(opens);
        Assert.Equal(new UiInputContext(false, true, false, false, false, false, false), opens[0]);
    }

    [Fact]
    public void The_pipboy_closes_in_exactly_the_non_headless_contexts_where_it_is_on_top_and_no_overlay_covers_it()
    {
        var closes = AllContexts().Where(c => UiInputRouter.Route(UiInputAction.PipBoy, c) == UiRoute.ClosePipBoy).ToArray();

        Assert.Equal(16, closes.Length);
        Assert.All(closes, c =>
        {
            Assert.False(c.Headless);
            Assert.True(c.PipBoyOnTop);
            Assert.False(c.ModalOverlayOpen);
        });
    }
}

public class UiChromeGateTests
{
    private static FakeRecordReader PipBoyRecords(string item)
    {
        var records = new FakeRecordReader();
        records.Add("000001:Test.esm", "DFOB", PipBoyAccess.ItemDefaultObject).Scalars["DFOB\\Object"] = item;
        return records;
    }

    [Fact]
    public void PipBoyItemComesFromTheDefaultObjectRecord()
    {
        Assert.Equal("000800:Mod.esm", PipBoyAccess.ItemId(PipBoyRecords("000800:Mod.esm")));
        Assert.Null(PipBoyAccess.ItemId(new FakeRecordReader()));
        Assert.Null(PipBoyAccess.ItemId(null));
    }

    [Fact]
    public void PipBoyStaysClosedUntilThePlayerOwnsOne()
    {
        var records = PipBoyRecords("021B3B:Fallout4.esm");
        var items = new PlayerItems();
        Assert.False(PipBoyAccess.CanOpen(records, items.CountOf, false));
        items.Add("000F:Fallout4.esm", 50);
        Assert.False(PipBoyAccess.CanOpen(records, items.CountOf, false));
        items.Add("021B3B:Fallout4.esm", ItemState.Plain, 1);
        Assert.True(PipBoyAccess.CanOpen(records, items.CountOf, false));
        items.Remove("021B3B:Fallout4.esm", 1);
        Assert.False(PipBoyAccess.CanOpen(records, items.CountOf, false));
    }

    [Fact]
    public void PipBoyOverrideNeedsTheExplicitArgument()
    {
        var items = new PlayerItems();
        Assert.True(PipBoyAccess.CanOpen(null, items.CountOf, true));
        Assert.True(PipBoyAccess.Overridden(new[] { "--world", "--PipBoy" }));
        Assert.False(PipBoyAccess.Overridden(new[] { "--world" }));
        Assert.False(PipBoyAccess.Overridden(System.Array.Empty<string>()));
    }

    [Fact]
    public void ConfirmationRoutesThroughTwoMessageBoxChoices()
    {
        var choices = ConfirmationPrompt.Choices("Quit", "Stay");
        Assert.Equal(new[] { ("Quit", ConfirmationPrompt.Confirm), ("Stay", ConfirmationPrompt.Cancel) }, choices);
        Assert.True(ConfirmationPrompt.Confirmed(choices[0].ButtonIndex));
        Assert.False(ConfirmationPrompt.Confirmed(choices[1].ButtonIndex));
        Assert.False(ConfirmationPrompt.Confirmed(-1));
    }

    [Fact]
    public void ConfirmationBodyCarriesTheTitleWithoutRepeatingIt()
    {
        Assert.Equal("Quit\n\nQuit to the desktop?", ConfirmationPrompt.Body("Quit", "Quit to the desktop?"));
        Assert.Equal("Leave?", ConfirmationPrompt.Body("", "Leave?"));
        Assert.Equal("Leave?", ConfirmationPrompt.Body("Leave?", "Leave?"));
    }

    [Fact]
    public void LivePauseMenuAndPipBoyCarryNoSampleEntries()
    {
        var model = new PauseFlowModel(false, false, false);
        model.Open(false);
        Assert.DoesNotContain(model.Entries, e => e.Action is PauseAction.Character or PauseAction.Appearance or PauseAction.Gallery);
        Assert.Empty(PipBoyTabPlan.Tabs(false, false, false));
        Assert.Equal(new[] { PipBoyTab.Inventory, PipBoyTab.Map }, PipBoyTabPlan.Tabs(false, true, false));
    }

    [Fact]
    public void SettingsListAndEditorShareOneFrameWithoutOverlap()
    {
        var frame = DefaultLayouts.SettingsList.Rows.Single(r => r.Path == "panel").Rect;
        var list = DefaultLayouts.SettingsList.Rows.Single(r => r.Path == "list").Rect;
        var detail = DefaultLayouts.SettingsDetail.Rows.Single(r => r.Path == "panel").Rect;
        Assert.True(list.X + list.Width <= detail.X, "list runs under the editor");
        Assert.True(detail.X >= frame.X && detail.Y >= frame.Y
            && detail.X + detail.Width <= frame.X + frame.Width && detail.Y + detail.Height <= frame.Y + frame.Height,
            "editor sits outside the settings frame");
    }

    [Fact]
    public void ListMenuAndDetailPaneDoNotOverlap()
    {
        var list = DefaultLayouts.ListMenu.Rows.Single(r => r.Path == "panel").Rect;
        var detail = DefaultLayouts.DetailPane.Rows.Single(r => r.Path == "panel").Rect;
        Assert.True(list.X + list.Width <= detail.X, "list panel overlaps detail pane");
        Assert.Equal(list.Y, detail.Y);
        Assert.Equal(list.Height, detail.Height);
    }
}

public class ListMenuModelTests
{
    sealed record Row(string Id, string Name, string Category, double Weight, double Damage);

    static readonly Row[] Rows =
    {
        new("a", "Alpha Rifle", "Guns", 4, 10),
        new("b", "Bravo Pistol", "Guns", 2, 6),
        new("c", "Charlie Hat", "Apparel", 1, 0),
        new("d", "Delta Rifle", "Guns", 5, 12),
        new("e", "Echo Vest", "Apparel", 3, 0),
    };

    static ListMenuModel<Row> Make(IFavouriteStore? store = null, IReadOnlyList<Row>? items = null) =>
        new(items ?? Rows, r => r.Id, r => r.Name, r => r.Category, r => r.Weight.ToString("0.##"), store,
            new[] { SortKey<Row>.By("Name", r => r.Name), SortKey<Row>.By("Weight", r => r.Weight) },
            new[]
            {
                new CompareStat<Row>("Weight", r => r.Weight, false),
                new CompareStat<Row>("Damage", r => r.Damage, true),
            });

    sealed class RowHost : IMenuRowHost<Row>
    {
        public string Key(Row row) => row.Id;
        public string Text(Row row) => row.Name;
        public string Category(Row row) => row.Category;
        public string Detail(Row row) => row.Weight.ToString("0.##");
    }

    [Fact]
    public void Row_host_drives_filtering_selection_and_presentation()
    {
        var model = new ListMenuModel<Row>(Rows, new RowHost());
        Assert.Equal("4", model.RowDetail(0));
        model.SetSearch("Pistol");
        Assert.Equal(new[] { "b" }, Ids(model));
        model.SetSearch("");
        model.SelectTab(2);
        Assert.Equal(new[] { "c", "e" }, Ids(model));
    }

    static string[] Ids(ListMenuModel<Row> model) => model.Rows.Select(r => r.Id).ToArray();

    static string[] Labels(ListMenuModel<Row> model, MenuInputAction action) =>
        model.Hints.Where(h => h.Action == action).Select(h => h.Label).ToArray();

    [Fact]
    public void A_new_model_shows_every_row_with_the_first_selected_and_the_tab_strip_built_from_categories()
    {
        var model = Make();

        Assert.Equal(new[] { "a", "b", "c", "d", "e" }, Ids(model));
        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal(new[] { "All", "Guns", "Apparel", "Favourites" }, model.Tabs.ToArray());
        Assert.Equal(0, model.TabIndex);
        Assert.Equal("Alpha Rifle", model.RowText(0));
        Assert.Equal("4", model.RowDetail(0));
        Assert.Equal("", model.RowText(99));
    }

    [Fact]
    public void Search_filters_rows_and_clearing_it_restores_them()
    {
        var model = Make();
        var changes = 0;
        model.Changed += () => changes++;

        model.SetSearch("rifle");

        Assert.Equal(new[] { "a", "d" }, Ids(model));
        Assert.Equal("rifle", model.SearchText);
        Assert.Equal(1, changes);

        model.SetSearch("");

        Assert.Equal(5, model.RowCount);
    }

    [Fact]
    public void Setting_the_same_search_text_does_not_raise_changed()
    {
        var model = Make();
        model.SetSearch("rifle");
        var changes = 0;
        model.Changed += () => changes++;

        model.SetSearch("rifle");

        Assert.Equal(0, changes);
    }

    [Fact]
    public void Back_clears_search_text_first_and_only_then_falls_through()
    {
        var model = Make();
        model.SetSearch("hat");

        Assert.True(model.Handle(MenuInputAction.Back));
        Assert.Equal("", model.SearchText);
        Assert.Equal(5, model.RowCount);
        Assert.False(model.Handle(MenuInputAction.Back));
    }

    [Fact]
    public void Search_action_starts_editing_and_accept_keeps_the_text_while_back_discards_it()
    {
        var model = Make();

        Assert.True(model.Handle(MenuInputAction.Search));
        Assert.True(model.IsSearching);
        model.SetSearch("vest");
        Assert.True(model.Handle(MenuInputAction.Accept));
        Assert.False(model.IsSearching);
        Assert.Equal("vest", model.SearchText);
        Assert.Equal(new[] { "e" }, Ids(model));

        model.Handle(MenuInputAction.Search);
        Assert.True(model.Handle(MenuInputAction.Back));

        Assert.False(model.IsSearching);
        Assert.Equal("", model.SearchText);
        Assert.Equal(5, model.RowCount);
    }

    [Fact]
    public void While_editing_search_only_navigation_and_exit_actions_do_anything()
    {
        var model = Make();
        model.Handle(MenuInputAction.Search);

        Assert.True(model.Handle(MenuInputAction.Sort));
        Assert.True(model.Handle(MenuInputAction.Favourite));
        Assert.True(model.Handle(MenuInputAction.TabNext));
        Assert.Equal(-1, model.SortIndex);
        Assert.Equal(0, model.TabIndex);
        Assert.False(model.RowIsFavourite(0));

        model.Handle(MenuInputAction.Down);
        Assert.Equal(1, model.SelectedIndex);
        Assert.Equal(new[] { MenuInputAction.Accept, MenuInputAction.Back }, model.Hints.Select(h => h.Action).ToArray());
    }

    [Fact]
    public void Sort_action_cycles_each_key_ascending_then_descending_then_back_to_source_order()
    {
        var model = Make();

        model.Handle(MenuInputAction.Sort);
        Assert.Equal((0, false), (model.SortIndex, model.SortDescending));
        Assert.Equal(new[] { "a", "b", "c", "d", "e" }, Ids(model));

        model.Handle(MenuInputAction.Sort);
        Assert.Equal((0, true), (model.SortIndex, model.SortDescending));
        Assert.Equal(new[] { "e", "d", "c", "b", "a" }, Ids(model));

        model.Handle(MenuInputAction.Sort);
        Assert.Equal((1, false), (model.SortIndex, model.SortDescending));
        Assert.Equal(new[] { "c", "b", "e", "a", "d" }, Ids(model));

        model.Handle(MenuInputAction.Sort);
        Assert.Equal((1, true), (model.SortIndex, model.SortDescending));
        Assert.Equal(new[] { "d", "a", "e", "b", "c" }, Ids(model));

        model.Handle(MenuInputAction.Sort);
        Assert.Equal(-1, model.SortIndex);
        Assert.Null(model.SortName);
        Assert.Equal(new[] { "a", "b", "c", "d", "e" }, Ids(model));
    }

    [Fact]
    public void Clicking_a_sort_header_sorts_then_toggles_direction_then_flips_back()
    {
        var model = Make();

        model.SortBy(1);
        Assert.Equal((1, false), (model.SortIndex, model.SortDescending));
        model.SortBy(1);
        Assert.Equal((1, true), (model.SortIndex, model.SortDescending));
        model.SortBy(1);
        Assert.Equal((1, false), (model.SortIndex, model.SortDescending));
        model.SortBy(0);
        Assert.Equal((0, false), (model.SortIndex, model.SortDescending));
        model.SortBy(7);
        Assert.Equal(0, model.SortIndex);
    }

    [Fact]
    public void Resorting_keeps_the_selected_item_selected()
    {
        var model = Make();
        model.Select(3);
        Assert.Equal("d", model.Selected?.Id);

        model.SortBy(1);

        Assert.Equal("d", model.Selected?.Id);
        Assert.Equal(4, model.SelectedIndex);
    }

    [Fact]
    public void Favourite_toggles_the_selected_row_and_persists_through_the_store()
    {
        var store = new InMemoryFavouriteStore();
        var model = Make(store);
        model.Handle(MenuInputAction.Down);
        model.Handle(MenuInputAction.Down);

        Assert.True(model.Handle(MenuInputAction.Favourite));

        Assert.True(model.RowIsFavourite(2));
        Assert.False(model.RowIsFavourite(1));
        Assert.Equal(new[] { "c" }, store.Load().ToArray());
        Assert.Equal(new[] { "Unfavourite" }, Labels(model, MenuInputAction.Favourite));

        model.Handle(MenuInputAction.Favourite);

        Assert.Empty(store.Load());
        Assert.Equal(new[] { "Favourite" }, Labels(model, MenuInputAction.Favourite));
    }

    [Fact]
    public void Favourites_saved_earlier_are_shown_on_a_new_model_and_in_the_favourites_tab()
    {
        var store = new InMemoryFavouriteStore(new[] { "b", "e" });
        var model = Make(store);

        Assert.True(model.RowIsFavourite(1));
        Assert.True(model.RowIsFavourite(4));

        model.SelectTab(model.Tabs.Count - 1);

        Assert.True(model.FavouritesOnly);
        Assert.Equal(new[] { "b", "e" }, Ids(model));
    }

    [Fact]
    public void Unfavouriting_the_last_favourite_in_the_favourites_tab_leaves_an_empty_list_with_no_selection()
    {
        var model = Make(new InMemoryFavouriteStore(new[] { "c" }));
        model.SelectTab(model.Tabs.Count - 1);

        Assert.True(model.Handle(MenuInputAction.Favourite));

        Assert.Equal(0, model.RowCount);
        Assert.Equal(-1, model.SelectedIndex);
        Assert.False(model.HasSelection);
        Assert.False(model.Handle(MenuInputAction.Accept));
        Assert.False(model.Handle(MenuInputAction.Favourite));
        Assert.Empty(Labels(model, MenuInputAction.Accept));
        Assert.Empty(Labels(model, MenuInputAction.Favourite));
    }

    [Fact]
    public void Tab_actions_cycle_all_then_each_category_then_favourites_and_wrap()
    {
        var model = Make();

        model.Handle(MenuInputAction.TabNext);
        Assert.Equal("Guns", model.Category);
        Assert.Equal(new[] { "a", "b", "d" }, Ids(model));

        model.Handle(MenuInputAction.TabNext);
        Assert.Equal("Apparel", model.Category);
        Assert.Equal(new[] { "c", "e" }, Ids(model));

        model.Handle(MenuInputAction.TabNext);
        Assert.True(model.FavouritesOnly);
        Assert.Null(model.Category);

        model.Handle(MenuInputAction.TabNext);
        Assert.Equal(0, model.TabIndex);
        Assert.Equal(5, model.RowCount);

        model.Handle(MenuInputAction.TabPrev);
        Assert.True(model.FavouritesOnly);
    }

    [Fact]
    public void Search_and_category_combine()
    {
        var model = Make();
        model.SelectTab(1);

        model.SetSearch("rifle");

        Assert.Equal(new[] { "a", "d" }, Ids(model));
        model.SetSearch("pistol");
        Assert.Equal(new[] { "b" }, Ids(model));
    }

    [Fact]
    public void Compare_pins_the_selected_item_and_compares_it_with_whatever_is_selected_next()
    {
        var model = Make();

        Assert.True(model.Handle(MenuInputAction.Compare));
        Assert.True(model.HasPin);
        Assert.False(model.IsComparing);
        Assert.Empty(model.CompareRows);

        model.Handle(MenuInputAction.Down);

        Assert.True(model.IsComparing);
        Assert.Equal("Alpha Rifle  vs  Bravo Pistol", model.CompareHeading);
        var rows = model.CompareRows;
        Assert.Equal(2, rows.Count);
        Assert.Equal("Weight", rows[0].Name);
        Assert.Equal((4.0, 2.0), (rows[0].Left, rows[0].Right));
        Assert.True(rows[0].RightIsBetter);
        Assert.Equal("Damage", rows[1].Name);
        Assert.Equal((10.0, 6.0), (rows[1].Left, rows[1].Right));
        Assert.True(rows[1].RightIsWorse);
    }

    [Fact]
    public void Compare_on_the_pinned_item_unpins_and_on_another_item_moves_the_pin()
    {
        var model = Make();
        model.Handle(MenuInputAction.Compare);
        model.Handle(MenuInputAction.Down);
        Assert.Equal(new[] { "Move compare" }, Labels(model, MenuInputAction.Compare));

        model.Handle(MenuInputAction.Compare);

        Assert.Equal("b", model.PinnedItem?.Id);
        Assert.False(model.IsComparing);
        Assert.Equal(new[] { "Clear compare" }, Labels(model, MenuInputAction.Compare));

        model.Handle(MenuInputAction.Compare);

        Assert.False(model.HasPin);
        Assert.Equal(new[] { "Compare" }, Labels(model, MenuInputAction.Compare));
    }

    [Fact]
    public void Back_clears_the_compare_pin_before_it_closes_the_menu()
    {
        var model = Make();
        model.Handle(MenuInputAction.Compare);
        model.Handle(MenuInputAction.Down);

        Assert.True(model.Handle(MenuInputAction.Back));

        Assert.False(model.HasPin);
        Assert.False(model.IsComparing);
        Assert.False(model.Handle(MenuInputAction.Back));
    }

    [Fact]
    public void The_compare_pin_survives_filtering_the_pinned_item_out_of_view()
    {
        var model = Make();
        model.Handle(MenuInputAction.Compare);
        model.SetSearch("vest");

        Assert.Equal(new[] { "e" }, Ids(model));
        Assert.True(model.IsComparing);
        Assert.Equal("Alpha Rifle  vs  Echo Vest", model.CompareHeading);
    }

    [Fact]
    public void Without_compare_stats_the_compare_hint_is_not_offered()
    {
        var model = new ListMenuModel<Row>(Rows, r => r.Id, r => r.Name);

        Assert.Empty(Labels(model, MenuInputAction.Compare));
        Assert.Empty(Labels(model, MenuInputAction.Sort));
    }

    [Fact]
    public void Hints_reflect_search_text_sort_and_neighbouring_tabs()
    {
        var model = Make();
        Assert.Equal(new[] { "Back" }, Labels(model, MenuInputAction.Back));
        Assert.Equal(new[] { "Select" }, Labels(model, MenuInputAction.Accept));
        Assert.Equal(new[] { "Sort" }, Labels(model, MenuInputAction.Sort));
        Assert.Equal(new[] { "Previous: Favourites" }, Labels(model, MenuInputAction.TabPrev));
        Assert.Equal(new[] { "Next: Guns" }, Labels(model, MenuInputAction.TabNext));

        model.SetSearch("x");
        model.Handle(MenuInputAction.Sort);

        Assert.Equal(new[] { "Clear search" }, Labels(model, MenuInputAction.Back));
        Assert.Equal(new[] { "Sort: Name ascending" }, Labels(model, MenuInputAction.Sort));
    }

    [Fact]
    public void Accept_raises_accepted_with_the_selected_item_and_activate_selects_first()
    {
        var model = Make();
        var accepted = new List<string>();
        model.Accepted += item => accepted.Add(item.Id);

        Assert.True(model.Handle(MenuInputAction.Accept));
        Assert.True(model.Activate(3));
        Assert.False(model.Activate(99));

        Assert.Equal(new[] { "a", "d" }, accepted.ToArray());
        Assert.Equal(3, model.SelectedIndex);
    }

    [Fact]
    public void Activating_a_row_while_searching_ends_the_search_edit_and_keeps_the_text()
    {
        var model = Make();
        model.Handle(MenuInputAction.Search);
        model.SetSearch("rifle");

        Assert.True(model.Activate(1));

        Assert.False(model.IsSearching);
        Assert.Equal("rifle", model.SearchText);
    }

    [Fact]
    public void Scrolling_keeps_the_selected_row_inside_the_view_and_paging_moves_by_one_less_than_the_view()
    {
        var model = Make();
        model.SetViewRows(2);
        Assert.Equal(0, model.ScrollTop);

        model.Handle(MenuInputAction.Down);
        Assert.Equal(0, model.ScrollTop);
        model.Handle(MenuInputAction.Down);
        Assert.Equal(1, model.ScrollTop);

        model.Handle(MenuInputAction.PageDown);
        Assert.Equal(3, model.SelectedIndex);
        Assert.Equal(2, model.ScrollTop);

        model.Handle(MenuInputAction.PageDown);
        Assert.Equal(4, model.SelectedIndex);
        Assert.Equal(3, model.ScrollTop);

        model.Handle(MenuInputAction.PageUp);
        model.Handle(MenuInputAction.PageUp);
        model.Handle(MenuInputAction.PageUp);
        model.Handle(MenuInputAction.PageUp);
        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal(0, model.ScrollTop);
    }

    [Fact]
    public void Shrinking_the_result_list_pulls_the_scroll_position_back()
    {
        var model = Make();
        model.SetViewRows(2);
        model.Select(4);
        Assert.Equal(3, model.ScrollTop);

        model.SetSearch("rifle");

        Assert.Equal(0, model.ScrollTop);
        Assert.InRange(model.SelectedIndex, 0, 1);
    }

    [Fact]
    public void Left_and_right_are_left_for_the_embedding_menu()
    {
        var model = Make();

        Assert.False(model.Handle(MenuInputAction.Left));
        Assert.False(model.Handle(MenuInputAction.Right));
    }

    [Fact]
    public void Select_rejects_out_of_range_rows_and_does_not_notify_for_the_current_row()
    {
        var model = Make();
        var changes = 0;
        model.Changed += () => changes++;

        Assert.False(model.Select(-1));
        Assert.False(model.Select(5));
        Assert.True(model.Select(0));

        Assert.Equal(0, changes);
        Assert.True(model.Select(2));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Refresh_picks_up_new_source_rows_and_categories()
    {
        var items = new List<Row>(Rows);
        var model = Make(items: items);
        model.SelectTab(1);

        items.Add(new Row("f", "Foxtrot Helmet", "Armor", 2, 0));
        model.Refresh();

        Assert.Equal(new[] { "All", "Guns", "Apparel", "Armor", "Favourites" }, model.Tabs.ToArray());
        Assert.Equal("Guns", model.Category);
        Assert.Equal(new[] { "a", "b", "d" }, Ids(model));

        items.RemoveAt(items.Count - 1);
        model.Refresh();

        Assert.Equal(new[] { "All", "Guns", "Apparel", "Favourites" }, model.Tabs.ToArray());
    }

    [Fact]
    public void Summary_describes_the_visible_rows_sort_and_search()
    {
        var model = Make();
        Assert.Equal("5 of 5 shown", model.Summary);

        model.SetSearch("rifle");
        model.SortBy(1);

        Assert.Equal("2 of 5 shown, sorted by Weight (ascending), search \"rifle\"", model.Summary);
    }

    [Fact]
    public void Toggle_favourite_at_selects_the_row_first()
    {
        var model = Make();

        Assert.True(model.ToggleFavouriteAt(3));

        Assert.Equal(3, model.SelectedIndex);
        Assert.True(model.RowIsFavourite(3));
        Assert.False(model.ToggleFavouriteAt(42));
    }
}

public class ListDetailControllerTests
{
    sealed class Probe : ListDetailController<string>
    {
        public Probe(PlainListModel<string> rows) : base(rows)
        {
        }

        public override IReadOnlyList<MenuHint> Hints => Array.Empty<MenuHint>();

        public override bool Handle(MenuInputAction action) => false;

        public void SaySomething(string text) => Say(text);

        public void Beep(string name) => Sound(name);

        public void End(bool confirmed) => Finish(confirmed);
    }

    static Probe Make()
    {
        var rows = new PlainListModel<string>(row => row, row => row);
        rows.SetRows(new[] { "a", "b" });
        return new Probe(rows);
    }

    static List<string> Log(Probe probe)
    {
        var log = new List<string>();
        probe.Changed += () => log.Add("changed");
        probe.Finished += confirmed => log.Add("finished:" + confirmed);
        probe.SoundRequested += name => log.Add("sound:" + name);
        return log;
    }

    [Fact]
    public void A_missing_row_model_is_refused()
    {
        var thrown = Assert.Throws<ArgumentNullException>(() => new Probe(null!));

        Assert.Equal("rows", thrown.ParamName);
    }

    [Fact]
    public void A_fresh_controller_has_empty_text_no_detail_and_is_not_finished()
    {
        var probe = Make();

        Assert.Equal("", probe.Title);
        Assert.Equal("", probe.Header);
        Assert.Equal("", probe.Message);
        Assert.Empty(probe.DetailLines);
        Assert.False(probe.IsFinished);
        Assert.False(probe.IsConfirmed);
        Assert.Same(probe.Rows, probe.List);
        Assert.Equal(3.0, ListDetailController<string>.MessageSeconds);
    }

    [Fact]
    public void Changes_to_the_row_model_are_forwarded_as_changed()
    {
        var probe = Make();
        var log = Log(probe);

        probe.Rows.Select(1);

        Assert.Equal(new[] { "changed" }, log);
    }

    [Fact]
    public void A_message_shows_at_once_and_disappears_after_three_seconds_with_one_change_each()
    {
        var probe = Make();
        var log = Log(probe);

        probe.SaySomething("Saved.");
        Assert.Equal("Saved.", probe.Message);
        Assert.Equal(new[] { "changed" }, log);

        probe.Tick(1.5);
        Assert.Equal("Saved.", probe.Message);
        Assert.Equal(new[] { "changed" }, log);

        probe.Tick(1.5);
        Assert.Equal("", probe.Message);
        Assert.Equal(new[] { "changed", "changed" }, log);

        probe.Tick(10.0);
        Assert.Equal(new[] { "changed", "changed" }, log);
    }

    [Fact]
    public void Ticks_with_no_message_or_a_bad_delta_change_nothing()
    {
        var probe = Make();
        var log = Log(probe);

        probe.Tick(5.0);
        Assert.Empty(log);

        probe.SaySomething("Hi");
        probe.Tick(0.0);
        probe.Tick(-3.0);
        probe.Tick(double.NaN);
        probe.Tick(double.PositiveInfinity);
        Assert.Equal("Hi", probe.Message);
        Assert.Equal(new[] { "changed" }, log);

        probe.Tick(3.0);
        Assert.Equal("", probe.Message);
    }

    [Fact]
    public void Saying_a_new_message_restarts_the_three_second_timer()
    {
        var probe = Make();
        probe.SaySomething("first");
        probe.Tick(2.0);

        probe.SaySomething("second");
        probe.Tick(2.0);
        Assert.Equal("second", probe.Message);

        probe.Tick(1.0);
        Assert.Equal("", probe.Message);
    }

    [Fact]
    public void Saying_nothing_clears_the_message_and_arms_no_timer()
    {
        var probe = Make();
        probe.SaySomething("first");
        var log = Log(probe);

        probe.SaySomething("");
        Assert.Equal("", probe.Message);
        Assert.Equal(new[] { "changed" }, log);

        probe.Tick(10.0);
        Assert.Equal(new[] { "changed" }, log);
    }

    [Fact]
    public void A_sound_request_is_passed_on_by_name_and_does_not_raise_changed()
    {
        var probe = Make();
        var log = Log(probe);

        probe.Beep("menu.blocked");

        Assert.Equal(new[] { "sound:menu.blocked" }, log);
    }

    [Fact]
    public void Requests_with_no_listeners_do_not_throw()
    {
        var probe = Make();

        probe.Beep("menu.back");
        probe.SaySomething("x");
        probe.End(true);

        Assert.True(probe.IsFinished);
    }

    [Fact]
    public void Finishing_confirmed_raises_finished_then_changed_once_and_a_second_finish_is_ignored()
    {
        var probe = Make();
        var log = Log(probe);

        probe.End(true);
        probe.End(false);

        Assert.True(probe.IsFinished);
        Assert.True(probe.IsConfirmed);
        Assert.Equal(new[] { "finished:True", "changed" }, log);
    }

    [Fact]
    public void Finishing_unconfirmed_reports_false_and_stays_unconfirmed_after_a_later_confirm()
    {
        var probe = Make();
        var log = Log(probe);

        probe.End(false);
        probe.End(true);

        Assert.True(probe.IsFinished);
        Assert.False(probe.IsConfirmed);
        Assert.Equal(new[] { "finished:False", "changed" }, log);
    }
}

public class PlainListModelTests
{
    sealed class RowHost : IMenuRowHost<string>
    {
        public string Key(string row) => row[..1];
        public string Text(string row) => row.ToUpperInvariant();
        public string Detail(string row) => "detail " + row;
    }

    [Fact]
    public void Row_host_preserves_selection_by_key_and_supplies_text()
    {
        var model = new PlainListModel<string>(new RowHost());
        model.SetRows(new[] { "alpha", "beta" });
        Assert.True(model.SelectKey("b"));
        model.SetRows(new[] { "beta revised", "alpha" });
        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal("BETA REVISED", model.RowText(0));
        Assert.Equal("detail beta revised", model.RowDetail(0));
    }

    static PlainListModel<string> Make(params string[] rows)
    {
        var model = new PlainListModel<string>(row => row, row => row.ToUpperInvariant(), row => "detail " + row);
        model.SetRows(rows);
        return model;
    }

    [Fact]
    public void Rows_start_on_the_first_and_text_and_detail_come_from_the_callbacks()
    {
        var model = Make("a", "b");

        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal("B", model.RowText(1));
        Assert.Equal("detail b", model.RowDetail(1));
        Assert.Equal(string.Empty, model.RowText(5));
    }

    [Fact]
    public void Up_and_down_clamp_and_accept_reports_the_selected_row()
    {
        var model = Make("a", "b");
        var accepted = new List<string>();
        model.Accepted += accepted.Add;

        Assert.True(model.Handle(MenuInputAction.Up));
        Assert.Equal(0, model.SelectedIndex);
        Assert.True(model.Handle(MenuInputAction.Down));
        Assert.True(model.Handle(MenuInputAction.Down));
        Assert.Equal(1, model.SelectedIndex);
        Assert.True(model.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { "b" }, accepted);
    }

    [Fact]
    public void Tabs_sorting_and_search_actions_are_not_handled()
    {
        var model = Make("a");

        Assert.False(model.Handle(MenuInputAction.TabNext));
        Assert.False(model.Handle(MenuInputAction.Sort));
        Assert.False(model.Handle(MenuInputAction.Search));
        Assert.False(model.Handle(MenuInputAction.Compare));
        Assert.False(model.Handle(MenuInputAction.Favourite));
    }

    [Fact]
    public void Setting_rows_keeps_the_selection_by_key_and_an_empty_list_has_none()
    {
        var model = Make("a", "b", "c");
        model.Select(2);

        model.SetRows(new[] { "x", "c", "a" });
        Assert.Equal("c", model.Selected);

        model.SetRows(new string[0]);
        Assert.False(model.HasSelection);
        Assert.False(model.Handle(MenuInputAction.Accept));
    }

    [Fact]
    public void Replacing_rows_selects_the_first_even_when_the_old_cursor_was_further_down()
    {
        var model = Make("a", "b", "c");
        model.Select(2);

        model.ReplaceRows(new[] { "x", "y" });

        Assert.Equal("x", model.Selected);
    }

    [Fact]
    public void Activate_selects_then_accepts_and_refuses_an_index_out_of_range()
    {
        var model = Make("a", "b");
        string? accepted = null;
        model.Accepted += row => accepted = row;

        Assert.True(model.Activate(1));
        Assert.Equal("b", accepted);
        Assert.False(model.Activate(9));
    }

    [Fact]
    public void Changing_the_summary_raises_changed_once_and_the_same_value_does_not()
    {
        var model = Make("a");
        var raised = 0;
        model.Changed += () => raised++;

        model.Summary = "text";
        model.Summary = "text";

        Assert.Equal(1, raised);
    }

    [Fact]
    public void Short_counts_use_a_k_suffix_from_ten_thousand_and_have_need_marks_a_shortfall()
    {
        Assert.Equal("9999", CountText.Short(9999));
        Assert.Equal("12k", CountText.Short(12000));
        Assert.Equal("12.5k", CountText.Short(12500));
        Assert.Equal("Wood 3/5 short", CountText.HaveNeed("Wood", 3, 5));
        Assert.Equal("Wood 5/5", CountText.HaveNeed("Wood", 5, 5));
    }
}

public class PlainListModelViewTests
{
    static PlainListModel<string> Make(int count, int viewRows = 10)
    {
        var model = new PlainListModel<string>(row => row, row => row);
        model.SetRows(Enumerable.Range(0, count).Select(i => "r" + i));
        model.SetViewRows(viewRows);
        return model;
    }

    [Fact]
    public void Missing_callbacks_and_row_sources_are_refused_by_name()
    {
        Assert.Equal("keyOf", Assert.Throws<ArgumentNullException>(() => new PlainListModel<string>(null!, r => r)).ParamName);
        Assert.Equal("textOf", Assert.Throws<ArgumentNullException>(() => new PlainListModel<string>(r => r, null!)).ParamName);
        var model = Make(1);
        Assert.Equal("rows", Assert.Throws<ArgumentNullException>(() => model.SetRows(null!)).ParamName);
        Assert.Equal("rows", Assert.Throws<ArgumentNullException>(() => model.ReplaceRows(null!)).ParamName);
    }

    [Fact]
    public void An_empty_model_has_no_selection_and_the_fixed_view_state_of_a_plain_list()
    {
        var model = new PlainListModel<string>(row => row, row => row);

        Assert.Equal(0, model.RowCount);
        Assert.Equal(-1, model.SelectedIndex);
        Assert.False(model.HasSelection);
        Assert.Null(model.Selected);
        Assert.Equal(10, model.ViewRows);
        Assert.Equal(0, model.ScrollTop);
        Assert.Equal("", model.Summary);
        Assert.Equal("", model.SearchText);
        Assert.False(model.IsSearching);
        Assert.Empty(model.Tabs);
        Assert.Equal(0, model.TabIndex);
        Assert.Empty(model.SortNames);
        Assert.Equal(-1, model.SortIndex);
        Assert.False(model.SortDescending);
        Assert.False(model.IsComparing);
        Assert.Equal("", model.CompareHeading);
        Assert.Empty(model.CompareRows);
        Assert.Empty(model.Hints);
    }

    [Fact]
    public void Movement_on_an_empty_list_is_swallowed_but_accept_and_other_actions_are_not()
    {
        var model = new PlainListModel<string>(row => row, row => row);
        var raised = 0;
        model.Changed += () => raised++;

        Assert.True(model.Handle(MenuInputAction.Up));
        Assert.True(model.Handle(MenuInputAction.Down));
        Assert.True(model.Handle(MenuInputAction.PageUp));
        Assert.True(model.Handle(MenuInputAction.PageDown));
        Assert.False(model.Handle(MenuInputAction.Accept));
        Assert.False(model.Handle(MenuInputAction.Back));
        Assert.False(model.Handle(MenuInputAction.Left));
        Assert.False(model.Handle(MenuInputAction.Right));

        Assert.Equal(-1, model.SelectedIndex);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Page_keys_move_one_row_less_than_the_view_and_clamp_at_both_ends()
    {
        var model = Make(30, viewRows: 5);

        model.Handle(MenuInputAction.PageDown);
        Assert.Equal(4, model.SelectedIndex);
        model.Handle(MenuInputAction.PageDown);
        Assert.Equal(8, model.SelectedIndex);
        model.Handle(MenuInputAction.PageUp);
        Assert.Equal(4, model.SelectedIndex);
        model.Handle(MenuInputAction.PageUp);
        model.Handle(MenuInputAction.PageUp);
        Assert.Equal(0, model.SelectedIndex);

        model.Select(27);
        model.Handle(MenuInputAction.PageDown);
        Assert.Equal(29, model.SelectedIndex);
    }

    [Fact]
    public void A_one_row_view_still_pages_by_one()
    {
        var model = Make(5, viewRows: 1);

        model.Handle(MenuInputAction.PageDown);

        Assert.Equal(1, model.SelectedIndex);
    }

    [Fact]
    public void The_scroll_position_follows_the_cursor_down_and_back_up()
    {
        var model = Make(30, viewRows: 5);

        model.Select(4);
        Assert.Equal(0, model.ScrollTop);
        model.Select(5);
        Assert.Equal(1, model.ScrollTop);
        model.Select(29);
        Assert.Equal(25, model.ScrollTop);
        model.Select(0);
        Assert.Equal(0, model.ScrollTop);

        model.Select(10);
        Assert.Equal(6, model.ScrollTop);
        model.Select(8);
        Assert.Equal(6, model.ScrollTop);
        model.Select(5);
        Assert.Equal(5, model.ScrollTop);
    }

    [Fact]
    public void Resizing_the_view_keeps_the_cursor_visible_and_the_scroll_within_range()
    {
        var model = Make(30);
        model.Select(29);
        Assert.Equal(20, model.ScrollTop);

        model.SetViewRows(5);
        Assert.Equal(25, model.ScrollTop);

        model.SetViewRows(40);
        Assert.Equal(0, model.ScrollTop);
    }

    [Fact]
    public void The_view_size_is_at_least_one_and_an_unchanged_size_raises_nothing()
    {
        var model = Make(3);
        var raised = 0;
        model.Changed += () => raised++;

        model.SetViewRows(10);
        Assert.Equal(0, raised);

        model.SetViewRows(0);
        Assert.Equal(1, model.ViewRows);
        Assert.Equal(1, raised);

        model.SetViewRows(-4);
        Assert.Equal(1, model.ViewRows);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Setting_rows_whose_selected_key_is_gone_keeps_the_old_position_clamped_into_range()
    {
        var model = new PlainListModel<string>(row => row, row => row);
        model.SetRows(new[] { "a", "b", "c" });
        model.Select(2);

        model.SetRows(new[] { "x", "y" });

        Assert.Equal(1, model.SelectedIndex);
        Assert.Equal("y", model.Selected);
    }

    [Fact]
    public void An_explicit_select_key_wins_over_the_current_selection_and_a_missing_one_falls_back_to_the_old_position()
    {
        var model = new PlainListModel<string>(row => row, row => row);
        model.SetRows(new[] { "a", "b", "c" });
        model.Select(2);

        model.SetRows(new[] { "x", "c", "a" }, "x");
        Assert.Equal(0, model.SelectedIndex);

        model.Select(1);
        model.SetRows(new[] { "p", "q", "r" }, "zzz");
        Assert.Equal(1, model.SelectedIndex);
    }

    [Fact]
    public void Setting_fewer_rows_pulls_the_scroll_back_with_the_clamped_cursor()
    {
        var model = Make(30);
        model.Select(29);

        model.SetRows(Enumerable.Range(0, 3).Select(i => "n" + i));

        Assert.Equal(2, model.SelectedIndex);
        Assert.Equal(0, model.ScrollTop);
    }

    [Fact]
    public void Replacing_rows_resets_the_cursor_and_scroll_and_an_empty_replacement_clears_the_selection()
    {
        var model = Make(30);
        model.Select(29);
        var raised = 0;
        model.Changed += () => raised++;

        model.ReplaceRows(Enumerable.Range(0, 12).Select(i => "n" + i));
        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal(0, model.ScrollTop);
        Assert.Equal(1, raised);

        model.ReplaceRows(new string[0]);
        Assert.Equal(-1, model.SelectedIndex);
        Assert.False(model.HasSelection);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void Show_rows_replaces_without_a_key_and_keeps_the_keyed_row_with_one()
    {
        var model = new PlainListModel<string>(row => row, row => row);
        model.SetRows(new[] { "a", "b", "c" });
        model.Select(2);

        model.ShowRows(new[] { "x", "c", "y" }, null);
        Assert.Equal(0, model.SelectedIndex);

        model.ShowRows(new[] { "x", "c", "y" }, "c");
        Assert.Equal(1, model.SelectedIndex);
    }

    [Fact]
    public void Select_key_finds_a_row_and_refuses_an_unknown_one_and_reselecting_raises_nothing()
    {
        var model = Make(5);
        var raised = 0;
        model.Changed += () => raised++;

        Assert.True(model.SelectKey("r3"));
        Assert.Equal(3, model.SelectedIndex);
        Assert.Equal(1, raised);

        Assert.True(model.SelectKey("r3"));
        Assert.Equal(1, raised);

        Assert.False(model.SelectKey("nope"));
        Assert.Equal(3, model.SelectedIndex);
        Assert.False(model.Select(5));
        Assert.False(model.Select(-1));
    }

    [Fact]
    public void Activating_the_selected_row_accepts_it_and_an_unsubscribed_accept_is_harmless()
    {
        var model = Make(3);
        Assert.True(model.Handle(MenuInputAction.Accept));

        var accepted = new List<string>();
        model.Accepted += accepted.Add;

        Assert.True(model.Activate(0));
        Assert.Equal(new[] { "r0" }, accepted);
    }

    [Fact]
    public void A_null_summary_reads_back_empty_and_raises_only_when_the_text_actually_changes()
    {
        var model = Make(1);
        var raised = 0;
        model.Changed += () => raised++;

        model.Summary = null!;
        Assert.Equal(0, raised);

        model.Summary = "x";
        model.Summary = null!;
        Assert.Equal("", model.Summary);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void Detail_is_empty_without_a_detail_callback_or_outside_the_rows_and_the_search_tab_sort_and_favourite_calls_do_nothing()
    {
        var model = Make(3);
        var raised = 0;
        model.Changed += () => raised++;

        Assert.Equal("", model.RowDetail(0));
        Assert.Equal("", model.RowText(-1));
        Assert.Equal("", model.RowText(3));
        Assert.False(model.RowIsFavourite(0));
        Assert.False(model.ToggleFavouriteAt(0));
        model.SetSearch("r1");
        model.BeginSearch();
        model.EndSearch(true);
        model.SelectTab(1);
        model.SortBy(0);

        Assert.Equal("", model.SearchText);
        Assert.False(model.IsSearching);
        Assert.Equal(3, model.RowCount);
        Assert.Equal(0, model.TabIndex);
        Assert.Equal(-1, model.SortIndex);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Detail_comes_from_the_callback_only_for_rows_in_range()
    {
        var model = new PlainListModel<string>(row => row, row => row, row => "d:" + row);
        model.SetRows(new[] { "a", "b" });

        Assert.Equal("d:a", model.RowDetail(0));
        Assert.Equal("d:b", model.RowDetail(1));
        Assert.Equal("", model.RowDetail(2));
        Assert.Equal("", model.RowDetail(-1));
    }
}

public sealed class TextPresentationTests
{
    private static readonly LayoutRect Box = new(0, 0, 100, 20);

    private static TextStyle Style(
        int? fontId = null,
        double size = 20,
        uint rgba = 0xFFFFFFFF,
        LayoutTextAlign align = LayoutTextAlign.Left,
        bool multiline = false,
        bool wordWrap = false,
        string? fontClass = null) =>
        new(fontId, size, rgba, align, multiline, wordWrap, false, "", fontClass);

    private static LayoutRow TextRow(TextStyle? style) =>
        new("title", LayoutRowKind.Text, 0, true, Box, style);

    private static LayoutFont Font(int id, string? fontName = null, bool? bold = null, bool? italic = null, string? fontClass = null) =>
        new(id, $"font{id}", bold, italic, fontName, fontClass, null, null);

    private static MenuLayout Layout(params LayoutFont[] fonts) =>
        new("message_box", "default", 1280, 720, fonts, []);

    private static TextPresentation Resolve(MenuLayout layout, TextStyle style, double scale = 1)
    {
        var resolved = TextPresentations.Resolve(layout, TextRow(style), scale);
        Assert.NotNull(resolved);
        return resolved;
    }

    [Fact]
    public void ARowWithoutATextStyleHasNoPresentation()
    {
        Assert.Null(TextPresentations.Resolve(Layout(), TextRow(null), 1));
    }

    [Fact]
    public void SizeScalesWithTheStageScale()
    {
        Assert.Equal(30.0, Resolve(Layout(), Style(size: 20), 1.5).Size, 6);
        Assert.Equal(10.0, Resolve(Layout(), Style(size: 20), 0.5).Size, 6);
    }

    [Fact]
    public void SizeNeverDropsBelowOne()
    {
        Assert.Equal(1.0, Resolve(Layout(), Style(size: 0), 1.5).Size, 6);
        Assert.Equal(1.0, Resolve(Layout(), Style(size: 20), 0).Size, 6);
        Assert.Equal(1.0, Resolve(Layout(), Style(size: 4), 0.1).Size, 6);
    }

    [Fact]
    public void ANonFiniteScaleFallsBackToSizeOne()
    {
        Assert.Equal(1.0, Resolve(Layout(), Style(size: 20), double.NaN).Size, 6);
        Assert.Equal(1.0, Resolve(Layout(), Style(size: 20), double.PositiveInfinity).Size, 6);
    }

    [Fact]
    public void TheFontIsLookedUpById()
    {
        var layout = Layout(Font(1, "Other", true, true), Font(7, "Futura", true, false));
        var text = Resolve(layout, Style(fontId: 7));
        Assert.Equal("Futura", text.FontName);
        Assert.True(text.Bold);
        Assert.False(text.Italic);
    }

    [Fact]
    public void TheFirstFontWithTheIdWins()
    {
        var layout = Layout(Font(7, "First"), Font(7, "Second"));
        Assert.Equal("First", Resolve(layout, Style(fontId: 7)).FontName);
    }

    [Fact]
    public void ItalicComesFromTheMatchedFont()
    {
        var layout = Layout(Font(7, "Futura", false, true));
        var text = Resolve(layout, Style(fontId: 7));
        Assert.True(text.Italic);
        Assert.False(text.Bold);
    }

    [Fact]
    public void TheFontIdBeatsTheFontClass()
    {
        var layout = Layout(Font(1, "ByClass", fontClass: "$MAIN"), Font(7, "ById"));
        Assert.Equal("ById", Resolve(layout, Style(fontId: 7, fontClass: "$MAIN")).FontName);
    }

    [Fact]
    public void TheFontFallsBackToTheFontClassWhenTheIdIsUnknown()
    {
        var layout = Layout(Font(1, "Other"), Font(2, "Classy", true, null, "$MAIN"));
        var text = Resolve(layout, Style(fontId: 99, fontClass: "$MAIN"));
        Assert.Equal("Classy", text.FontName);
        Assert.True(text.Bold);
    }

    [Fact]
    public void TheFontClassIsUsedWhenTheStyleHasNoFontId()
    {
        var layout = Layout(Font(2, "Classy", fontClass: "$MAIN"));
        Assert.Equal("Classy", Resolve(layout, Style(fontClass: "$MAIN")).FontName);
    }

    [Fact]
    public void AnEmptyFontClassMatchesNothing()
    {
        var layout = Layout(Font(2, "Blank", fontClass: ""));
        Assert.Null(Resolve(layout, Style(fontId: 99, fontClass: "")).FontName);
    }

    [Fact]
    public void AnUnknownFontKeepsTheDefaults()
    {
        var layout = Layout(Font(1, "Other", true, true, "$OTHER"));
        var text = Resolve(layout, Style(fontId: 99, fontClass: "$MAIN"));
        Assert.Null(text.FontName);
        Assert.False(text.Bold);
        Assert.False(text.Italic);
    }

    [Fact]
    public void AFontWithoutBoldOrItalicFlagsIsNeitherBoldNorItalic()
    {
        var text = Resolve(Layout(Font(7, "Futura")), Style(fontId: 7));
        Assert.False(text.Bold);
        Assert.False(text.Italic);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void WrapNeedsBothMultilineAndWordWrap(bool multiline, bool wordWrap, bool expected)
    {
        Assert.Equal(expected, Resolve(Layout(), Style(multiline: multiline, wordWrap: wordWrap)).Wrap);
    }

    [Theory]
    [InlineData(LayoutTextAlign.Left)]
    [InlineData(LayoutTextAlign.Center)]
    [InlineData(LayoutTextAlign.Right)]
    [InlineData(LayoutTextAlign.Justify)]
    public void AlignPassesThrough(LayoutTextAlign align)
    {
        Assert.Equal(align, Resolve(Layout(), Style(align: align)).Align);
    }

    [Fact]
    public void RgbaPassesThroughUnchanged()
    {
        Assert.Equal(0x12345678u, Resolve(Layout(), Style(rgba: 0x12345678)).Rgba);
    }
}

public class TextPromptGap9Tests
{
    [Fact]
    public void Without_a_selection_the_range_is_empty_at_the_caret()
    {
        var model = new TextPromptModel("hello");
        model.SetCaret(3);

        Assert.Equal((3, 3, 0), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
        Assert.False(model.HasSelection);
        Assert.Equal("", model.SelectedText);
    }

    [Fact]
    public void Selecting_all_initially_spans_the_whole_value()
    {
        var model = new TextPromptModel("hello", new TextPromptOptions { SelectAllInitially = true });

        Assert.Equal((0, 5, 5), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
        Assert.Equal(5, model.Caret);
        Assert.Equal("hello", model.SelectedText);
    }

    [Fact]
    public void Extending_the_selection_backwards_keeps_the_end_at_the_anchor()
    {
        var model = new TextPromptModel("hello");

        model.MoveCaret(-1, extend: true);
        model.MoveCaret(-1, extend: true);

        Assert.Equal(3, model.Caret);
        Assert.Equal((3, 5, 2), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
        Assert.Equal("lo", model.SelectedText);
    }

    [Fact]
    public void Extending_the_selection_forwards_ends_at_the_caret()
    {
        var model = new TextPromptModel("hello");
        model.SetCaret(1);

        model.MoveCaret(1, extend: true, byWord: true);

        Assert.Equal(5, model.Caret);
        Assert.Equal((1, 5, 4), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
        Assert.Equal("ello", model.SelectedText);
    }

    [Fact]
    public void The_selection_length_counts_utf16_units_for_a_surrogate_pair()
    {
        var model = new TextPromptModel("a\U0001F600b");

        model.SelectAll();

        Assert.Equal((0, 4, 4), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
        model.SetCaret(1);
        model.MoveCaret(1, extend: true);
        Assert.Equal((1, 3, 2), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
        Assert.Equal("\U0001F600", model.SelectedText);
    }

    [Fact]
    public void Composition_replaces_the_selected_range_in_the_display_text_only()
    {
        var model = new TextPromptModel("hello");
        model.SetCaret(3);
        model.MoveCaret(-1, extend: true);
        model.MoveCaret(-1, extend: true);
        Assert.Equal((1, 3, 2), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));

        model.SetComposition("XY");

        Assert.Equal("hXYlo", model.DisplayText);
        Assert.Equal("hello", model.Value);
    }

    [Fact]
    public void Inserting_over_a_selection_replaces_exactly_its_range_and_collapses_it()
    {
        var model = new TextPromptModel("hello");
        model.SetCaret(4);
        model.MoveCaret(-1, extend: true);
        model.MoveCaret(-1, extend: true);

        Assert.Equal(1, model.Insert("Z"));

        Assert.Equal("heZo", model.Value);
        Assert.Equal((3, 3, 0), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
    }

    [Fact]
    public void Collapsing_a_selection_by_moving_lands_on_its_edges()
    {
        var model = new TextPromptModel("hello");
        model.SetCaret(4);
        model.MoveCaret(-1, extend: true);
        model.MoveCaret(-1, extend: true);

        model.MoveCaret(1);

        Assert.Equal((4, 4, 0), (model.SelectionStart, model.SelectionEnd, model.SelectionLength));
        Assert.Equal(4, model.Caret);
    }
}

public class TextPromptModelTests
{
    [Fact]
    public void Defaults_allow_sixty_four_characters_and_reject_an_empty_value()
    {
        var model = new TextPromptModel();

        Assert.Equal(64, model.MaxLength);
        Assert.Equal("", model.Value);
        Assert.Equal(new PromptValidity(false, "Enter a value."), model.Validity);
        Assert.False(model.HasSelection);
    }

    [Fact]
    public void A_custom_empty_message_is_reported_and_a_valid_value_has_no_message()
    {
        var empty = new TextPromptModel("", new TextPromptOptions { EmptyMessage = "Name needed" });
        var filled = new TextPromptModel("x");

        Assert.Equal(new PromptValidity(false, "Name needed"), empty.Validity);
        Assert.Equal(new PromptValidity(true, null), filled.Validity);
    }

    [Fact]
    public void The_initial_text_is_filtered_and_clamped_and_becomes_the_original()
    {
        var model = new TextPromptModel("ab\ncdef", new TextPromptOptions { MaxLength = 4 });

        Assert.Equal("abcd", model.Value);
        Assert.Equal("abcd", model.Original);
        Assert.Equal(4, model.Caret);

        Assert.Equal(0, model.Insert("x"));
        model.Backspace();

        Assert.Equal("abc", model.Value);
        Assert.Equal("abcd", model.Original);
    }

    [Fact]
    public void Paste_of_nothing_inserts_nothing()
    {
        var model = new TextPromptModel("ab");
        var changes = 0;
        model.Changed += () => changes++;

        Assert.Equal(0, model.Paste(null));
        Assert.Equal(0, model.Paste(""));

        Assert.Equal("ab", model.Value);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Paste_keeps_a_leading_and_a_trailing_break_as_one_space_each()
    {
        var leading = new TextPromptModel();
        var trailing = new TextPromptModel();

        Assert.Equal(2, leading.Paste("\r\nx"));
        Assert.Equal(2, trailing.Paste("a\n\t"));

        Assert.Equal(" x", leading.Value);
        Assert.Equal("a ", trailing.Value);
    }

    [Fact]
    public void Normalize_applies_each_trim_mode_to_the_same_text()
    {
        const string text = "  a \t\n b  ";

        Assert.Equal(text, TextPromptModel.Normalize(text, TrimMode.None));
        Assert.Equal("a \t\n b", TextPromptModel.Normalize(text, TrimMode.Ends));
        Assert.Equal("a b", TextPromptModel.Normalize(text, TrimMode.Collapse));
        Assert.Equal("", TextPromptModel.Normalize(" \t ", TrimMode.Collapse));
    }

    [Fact]
    public void A_zero_direction_caret_move_does_nothing_even_with_a_selection()
    {
        var model = new TextPromptModel("abc", new TextPromptOptions { SelectAllInitially = true });
        var changes = 0;
        model.Changed += () => changes++;

        model.MoveCaret(0);

        Assert.Equal(0, changes);
        Assert.Equal(3, model.Caret);
        Assert.Equal(0, model.SelectionStart);
        Assert.Equal("abc", model.SelectedText);
    }

    [Fact]
    public void Delete_by_word_removes_forward_over_the_word_then_over_the_gap_and_the_next_word()
    {
        var model = new TextPromptModel("ab  cd");
        model.MoveToStart();

        Assert.True(model.Delete(byWord: true));
        Assert.Equal("  cd", model.Value);
        Assert.Equal(0, model.Caret);

        Assert.True(model.Delete(byWord: true));
        Assert.Equal("", model.Value);

        Assert.False(model.Delete(byWord: true));
    }

    [Fact]
    public void Move_by_word_forward_skips_the_gap_before_the_next_word()
    {
        var model = new TextPromptModel("ab  cd");
        model.MoveToStart();

        model.MoveCaret(1, byWord: true);
        Assert.Equal(2, model.Caret);

        model.MoveCaret(1, byWord: true);
        Assert.Equal(6, model.Caret);

        model.MoveCaret(-1, byWord: true);
        Assert.Equal(4, model.Caret);
    }

    [Fact]
    public void An_empty_insert_while_composing_drops_the_composition_and_raises_changed_once()
    {
        var model = new TextPromptModel("ab");
        model.SetComposition("zz");
        var changes = 0;
        model.Changed += () => changes++;

        Assert.Equal(0, model.Insert(""));

        Assert.False(model.IsComposing);
        Assert.Equal("ab", model.Value);
        Assert.Equal(1, changes);

        Assert.Equal(0, model.Insert(""));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Once_confirmed_the_text_cannot_be_replaced_composed_or_cancelled_back()
    {
        var model = new TextPromptModel("abc");
        model.Insert("d");
        Assert.Equal("abcd", model.Confirm());

        Assert.Equal("abcd", model.ReplaceAll("zzz", 1));
        model.SetComposition("q");
        Assert.False(model.IsComposing);
        Assert.Equal(0, model.Insert("e"));
        Assert.False(model.Backspace());

        Assert.Equal("abc", model.Cancel());
        Assert.Equal(DialogOutcome.Confirmed, model.Outcome);
        Assert.Equal("abcd", model.Value);
    }

    [Fact]
    public void Once_cancelled_a_second_cancel_returns_the_original_and_confirm_is_refused()
    {
        var model = new TextPromptModel("abc");
        model.Insert("d");

        Assert.Equal("abc", model.Cancel());
        Assert.Equal("abc", model.Cancel());
        Assert.Equal(DialogOutcome.Cancelled, model.Outcome);
        Assert.Null(model.Confirm());
    }
}

public class TypeWriterTests
{
    [Fact]
    public void Default_rate_is_sixty_characters_per_second()
    {
        var writer = new TypeWriter();

        Assert.Equal(60, writer.CharsPerSecond);
        Assert.Equal(60, writer.Advance(1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_rate_that_is_not_a_positive_finite_number_is_rejected(double rate)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new TypeWriter(rate));

        Assert.Equal("charsPerSecond", error.ParamName);
    }

    [Theory]
    [InlineData(10.0, 0.5, 5, 2.0, 20)]
    [InlineData(10.0, 0.25, 2, 0.25, 3)]
    [InlineData(100.0, 0.29, 29, 0.001, 0)]
    public void Whole_characters_are_released_and_fractions_carry_over(double rate, double first, int released, double second, int then)
    {
        var writer = new TypeWriter(rate);

        Assert.Equal(released, writer.Advance(first));
        Assert.Equal(then, writer.Advance(second));
    }

    [Fact]
    public void Small_steps_add_up_to_a_character_only_once_enough_time_has_passed()
    {
        var writer = new TypeWriter(4);

        Assert.Equal(0, writer.Advance(0.1));
        Assert.Equal(0, writer.Advance(0.1));
        Assert.Equal(1, writer.Advance(0.1));
        Assert.Equal(0, writer.Advance(0.1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Elapsed_time_that_is_not_positive_and_finite_releases_nothing_and_keeps_the_carry(double seconds)
    {
        var writer = new TypeWriter(10);
        Assert.Equal(2, writer.Advance(0.25));

        Assert.Equal(0, writer.Advance(seconds));

        Assert.Equal(1, writer.Advance(0.05));
    }

    [Fact]
    public void Reset_drops_the_fractional_carry()
    {
        var writer = new TypeWriter(10);
        Assert.Equal(2, writer.Advance(0.25));

        writer.Reset();

        Assert.Equal(0, writer.Advance(0.05));
    }
}

public class NumberTextTests
{
    [Fact]
    public void FormatKeepsDotDecimalUnderCommaCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            Assert.Equal("2.5", NumberText.Format(2.5));
            Assert.Equal("1.23", NumberText.Format(1.234));
            Assert.Equal("3", NumberText.Format(3));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}

public class CompareViewTests
{
    sealed record Part(double Damage, double Weight);

    static readonly CompareStat<Part>[] Stats =
    {
        new CompareStat<Part>("Damage", p => p.Damage, true),
        new CompareStat<Part>("Weight", p => p.Weight, false),
    };

    [Fact]
    public void Lower_is_better_stat_marks_the_lighter_side_as_better_and_the_heavier_as_worse()
    {
        var view = new CompareView<Part>(new Part(10, 3), new Part(10, 5), Stats);

        var weight = view.Rows[1];
        Assert.Equal("Weight", weight.Name);
        Assert.Equal(2.0, weight.Delta);
        Assert.False(weight.RightIsBetter);
        Assert.True(weight.RightIsWorse);
    }

    [Fact]
    public void Higher_is_better_stat_marks_the_larger_side_and_a_tie_marks_neither_side()
    {
        var view = new CompareView<Part>(new Part(10, 3), new Part(12, 3), Stats);

        var damage = view.Rows[0];
        Assert.Equal(2.0, damage.Delta);
        Assert.True(damage.RightIsBetter);

        var weight = view.Rows[1];
        Assert.Equal(0.0, weight.Delta);
        Assert.False(weight.RightIsBetter);
        Assert.False(weight.RightIsWorse);
    }
}

public class FavouritesCrossNavigationTests
{
    [Theory]
    [InlineData(MenuInputAction.Up, new int[] { 9, 9, 9, 9, 9, 9, 9, 7, 7, 8, 9, 10, 11 })]
    [InlineData(MenuInputAction.Down, new int[] { 10, 10, 10, 10, 10, 10, 10, 8, 9, 10, 11, 12, 12 })]
    [InlineData(MenuInputAction.Left, new int[] { 3, 1, 1, 2, 3, 4, 5, 3, 3, 3, 3, 3, 3 })]
    [InlineData(MenuInputAction.Right, new int[] { 4, 2, 3, 4, 5, 6, 6, 4, 4, 4, 4, 4, 4 })]
    public void DirectionPreservesEntryAndTransitionsForEverySlot(MenuInputAction direction, int[] expected)
    {
        for (var start = 0; start <= FavouritesCrossModel.SlotCount; start++)
        {
            var slots = new FavoriteEntry?[FavouritesCrossModel.SlotCount];
            var model = FavouritesCrossModel.TryOpen(CrossMode.Assign, slots, anotherModalOpen: false, treePaused: false)!;
            if (start > 0)
                Assert.True(model.Select(start));

            Assert.True(model.Handle(direction));

            Assert.Equal(expected[start], model.Highlighted);
        }
    }

    [Theory]
    [InlineData(CrossMode.Quick, 1, true)]
    [InlineData(CrossMode.Quick, 12, true)]
    [InlineData(CrossMode.Quick, 5, false)]
    [InlineData(CrossMode.Assign, 2, true)]
    [InlineData(CrossMode.Assign, 12, true)]
    [InlineData(CrossMode.Assign, 0, false)]
    [InlineData(CrossMode.Assign, 13, false)]
    public void SelectAndActivateSelectsThenUsesTheSlotOnlyWhenItIsShown(CrossMode mode, int slot, bool expected)
    {
        var slots = new FavoriteEntry?[FavouritesCrossModel.SlotCount];
        slots[0] = new FavoriteEntry("First");
        slots[11] = new FavoriteEntry("Last");
        var model = FavouritesCrossModel.TryOpen(mode, slots, anotherModalOpen: false, treePaused: false)!;
        var activated = new List<int>();
        model.Used += (used, _) => activated.Add(used);
        model.Assigned += assigned => activated.Add(assigned);

        Assert.Equal(expected, model.SelectAndActivate(slot));

        Assert.Equal(expected ? new[] { slot } : Array.Empty<int>(), activated);
        Assert.Equal(expected ? (int?)slot : null, model.Highlighted);
    }

    [Fact]
    public void SelectAndActivateOnAnEmptyShownQuickSlotSelectsItButUsesNothing()
    {
        var slots = new FavoriteEntry?[FavouritesCrossModel.SlotCount];
        slots[0] = new FavoriteEntry("First");
        var model = FavouritesCrossModel.TryOpen(CrossMode.Quick, slots, anotherModalOpen: false, treePaused: false)!;
        var used = 0;
        model.Used += (_, _) => used++;

        Assert.True(model.SelectAndActivate(2));

        Assert.Equal(2, model.Highlighted);
        Assert.Equal(0, used);
        Assert.False(model.IsClosed);
    }
}

public sealed class FavoritesArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$Stim\tStimpak\n"));

    private static FavouritesCrossModel Open(CrossMode mode, params (int Slot, FavoriteEntry Entry)[] filled)
    {
        var slots = new FavoriteEntry?[FavouritesCrossModel.SlotCount];
        foreach (var (slot, entry) in filled)
            slots[slot - 1] = entry;
        return FavouritesCrossModel.TryOpen(mode, slots, false, false)!;
    }

    [Fact]
    public void Slots_map_to_the_entry_clips_in_favorites_manager_order()
    {
        Assert.Equal("Menu_mc/Cross_mc/EntryHolder_mc/Entry_0", FavoritesArt.Entry(1));
        Assert.Equal("Menu_mc/Cross_mc/EntryHolder_mc/Entry_11", FavoritesArt.Entry(12));
        Assert.Equal("Menu_mc/Cross_mc/EntryHolder_mc/Entry_8", FavoritesArt.Entry(9));
    }

    [Fact]
    public void Quick_mode_shows_ring_one_and_any_arm_with_a_filled_outer_slot_and_hides_the_rest()
    {
        var b = FavoritesArt.Build(Open(CrossMode.Quick, (3, new FavoriteEntry("Pistol"))), false, Words);

        foreach (var slot in new[] { 3, 4, 9, 10 })
        {
            Assert.Contains(FavoritesArt.Entry(slot), b.Show);
            Assert.DoesNotContain(FavoritesArt.Entry(slot), b.Hide);
        }
        foreach (var slot in new[] { 1, 2, 5, 6, 7, 8, 11, 12 })
        {
            Assert.Contains(FavoritesArt.Entry(slot), b.Hide);
            Assert.DoesNotContain(FavoritesArt.Entry(slot), b.Show);
        }
    }

    [Fact]
    public void An_outer_filled_slot_keeps_the_inner_slots_of_its_arm_visible()
    {
        var b = FavoritesArt.Build(Open(CrossMode.Quick, (1, new FavoriteEntry("Rifle"))), false, Words);

        Assert.All(new[] { 1, 2, 3 }, slot => Assert.Contains(FavoritesArt.Entry(slot), b.Show));
        Assert.Contains(FavoritesArt.Entry(5), b.Hide);
    }

    [Fact]
    public void Assign_mode_shows_all_twelve_slots()
    {
        var b = FavoritesArt.Build(Open(CrossMode.Assign), false, Words);

        Assert.Equal(12, b.Show.Count(p => p.Contains("/Entry_")));
        Assert.Empty(b.Hide.Where(p => p.Contains("/Entry_")));
    }

    [Fact]
    public void Quickkey_labels_follow_the_entry_clip_and_hide_on_a_controller()
    {
        var model = Open(CrossMode.Assign);
        var keyboard = FavoritesArt.Build(model, false, Words);
        var pad = FavoritesArt.Build(model, true, Words);

        var expected = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" };
        for (var slot = 1; slot <= 12; slot++)
        {
            var field = FavoritesArt.Entry(slot) + FavoritesArt.QuickkeyField;
            Assert.Equal(expected[slot - 1], keyboard.Text[field]);
            Assert.DoesNotContain(field, keyboard.Hide);
            Assert.Contains(field, pad.Hide);
        }
    }

    [Fact]
    public void The_name_shows_its_count_only_when_it_is_not_one_and_ammo_follows_the_ammo_field()
    {
        var model = Open(CrossMode.Assign, (4, new FavoriteEntry("Laser Rifle", 1, "Fusion Cell", 30)), (5, new FavoriteEntry("Stimpak", 5, Equipped: true)));
        model.Select(4);
        var single = FavoritesArt.Build(model, false, Words);
        model.Select(5);
        var stack = FavoritesArt.Build(model, false, Words);

        Assert.Equal("Laser Rifle", single.Text[FavoritesArt.ItemName]);
        Assert.Equal("Fusion Cell (30)", single.Text[FavoritesArt.ItemAmmo]);
        Assert.Equal("Stimpak (5)", stack.Text[FavoritesArt.ItemName]);
        Assert.Equal(FavoritesArt.Blank, stack.Text[FavoritesArt.ItemAmmo]);
    }

    [Fact]
    public void With_nothing_highlighted_both_text_fields_are_a_blank_space_and_the_selection_is_hidden()
    {
        var b = FavoritesArt.Build(Open(CrossMode.Assign, (1, new FavoriteEntry("Pistol"))), false, Words);

        Assert.Equal(FavoritesArt.Blank, b.Text[FavoritesArt.ItemName]);
        Assert.Equal(FavoritesArt.Blank, b.Text[FavoritesArt.ItemAmmo]);
        Assert.Contains(FavoritesArt.Selection, b.Hide);
        Assert.Empty(b.Place);
    }

    [Fact]
    public void Item_names_resolve_dollar_keys_through_the_translations()
    {
        var model = Open(CrossMode.Assign, (1, new FavoriteEntry("$Stim", 2)));
        model.Select(1);

        Assert.Equal("Stimpak (2)", FavoritesArt.Build(model, false, Words).Text[FavoritesArt.ItemName]);
    }

    [Theory]
    [InlineData(1, -134.55742263793945, 134.703369140625)]
    [InlineData(2, -89.6425666809082, 134.703369140625)]
    [InlineData(3, -44.72771072387695, 134.703369140625)]
    [InlineData(4, 45.10200119018555, 134.703369140625)]
    [InlineData(5, 90.0168571472168, 134.703369140625)]
    [InlineData(6, 134.93171310424805, 134.703369140625)]
    [InlineData(7, 0, 0)]
    [InlineData(8, 0, 44.901123046875)]
    [InlineData(9, 0, 89.80224609375)]
    [InlineData(10, 0, 179.6044921875)]
    [InlineData(11, 0, 224.505615234375)]
    [InlineData(12, 0, 269.40673828125)]
    public void The_selection_clip_moves_from_its_authored_spot_to_the_highlighted_entry(int slot, double x, double y)
    {
        var model = Open(CrossMode.Assign);
        model.Select(slot);

        var b = FavoritesArt.Build(model, false, Words);

        Assert.Contains(FavoritesArt.Selection, b.Show);
        Assert.DoesNotContain(FavoritesArt.Selection, b.Hide);
        Assert.Equal(new SwfPlace(1, x, y), b.Place[FavoritesArt.Selection]);
    }

    [Fact]
    public void A_shown_entry_with_an_icon_swaps_its_icon_clip_for_the_template_of_its_fav_icon_type_frame()
    {
        var model = Open(CrossMode.Quick, (3, new FavoriteEntry("Pistol", FavIconType: 5)));

        var b = FavoritesArt.Build(model, false, Words);
        var icon = FavoritesArt.Entry(3) + FavoritesArt.IconClip;
        var empty = FavoritesArt.Entry(4) + FavoritesArt.IconClip;

        Assert.Contains(icon, b.Hollow);
        Assert.Contains(b.Sprites, s => s.Parent == icon && s.Template == FavoritesArt.IconTemplate(4));
        Assert.DoesNotContain(empty, b.Hollow);
        Assert.Single(b.Sprites);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, 4)]
    [InlineData(59, 58)]
    [InlineData(0, 0)]
    [InlineData(-3, 0)]
    [InlineData(999, 58)]
    public void The_fav_icon_type_is_a_one_based_frame_clamped_to_the_clip(int type, int frame) =>
        Assert.Equal(frame, FavoritesArt.IconFrame(new FavoriteEntry("Item", FavIconType: type)));

    [Fact]
    public void An_empty_slot_stays_on_the_blank_first_frame_like_the_original_redraw() =>
        Assert.Equal(0, FavoritesArt.IconFrame(null));

    [Fact]
    public void The_icon_templates_cover_every_frame_after_the_blank_first_one_once()
    {
        var templates = FavoritesArt.Templates().ToList();

        Assert.Equal(FavoritesArt.IconFrames - 1, templates.Count);
        Assert.Equal(templates.Count, templates.Select(t => t.Name).Distinct().Count());
        Assert.All(templates, t => Assert.Equal(FavoritesArt.Entry(1) + FavoritesArt.IconClip, t.Path));
        Assert.Equal(Enumerable.Range(1, FavoritesArt.IconFrames - 1), templates.Select(t => t.Frame));
    }

    [Fact]
    public void Nothing_invented_is_bound_the_equipped_flag_and_the_assign_message_never_reach_the_art()
    {
        var model = Open(CrossMode.Assign, (1, new FavoriteEntry("Pistol", Equipped: true)));
        model.Select(1);
        model.FailAssign();

        var b = FavoritesArt.Build(model, false, Words);

        Assert.DoesNotContain(b.Text.Values, text => text.Contains("Equipped") || text.Contains(FavouritesCrossModel.AssignFailedText));
        Assert.Empty(b.Hints);
        Assert.Empty(b.HintBars);
    }

    [Fact]
    public void The_signature_changes_with_the_highlight_and_is_stable_otherwise()
    {
        var model = Open(CrossMode.Assign, (1, new FavoriteEntry("Pistol")));
        var none = FavoritesArt.Build(model, false, Words).Signature();
        model.Select(1);
        var first = FavoritesArt.Build(model, false, Words).Signature();

        Assert.NotEqual(none, first);
        Assert.Equal(first, FavoritesArt.Build(model, false, Words).Signature());
    }

    [Fact]
    public void Equipped_slots_draw_the_cell_highlight_and_unavailable_slots_dim_with_entry_alpha()
    {
        var model = Open(CrossMode.Assign,
            (1, new FavoriteEntry("Pistol", Equipped: true, Available: true, FavIconType: 5)),
            (2, new FavoriteEntry("Stimpak", Count: 0, Equipped: false, Available: false, FavIconType: 3)),
            (3, new FavoriteEntry("Rifle", AmmoName: ".308", AmmoCount: 0, Equipped: true, Available: false, FavIconType: 7)),
            (4, new FavoriteEntry("RadAway", Equipped: false, Available: true, FavIconType: 4)),
            (5, new FavoriteEntry("Shotgun", AmmoName: "Shell", AmmoCount: 0, Equipped: false, Available: true, FavIconType: 6)),
            (6, new FavoriteEntry("Laser", AmmoName: "Cell", AmmoCount: 12, Equipped: false, Available: true, FavIconType: 7)));
        var b = FavoritesArt.Build(model, false, Words);

        var eq1 = Assert.Single(b.Sprites, s => s.Parent == FavoritesArt.Entry(1) && s.Bar is not null);
        Assert.Equal((FavoritesArt.EquippedHighlightAlpha, FavoritesArt.EquippedBox, FavoritesArt.EquippedBox), (eq1.Alpha, eq1.Bar!.Width, eq1.Bar.Height));
        Assert.DoesNotContain(b.Sprites, s => s.Parent == FavoritesArt.Entry(2) && s.Bar is not null);
        Assert.Single(b.Sprites, s => s.Parent == FavoritesArt.Entry(3) && s.Bar is not null);
        Assert.DoesNotContain(b.Sprites, s => s.Parent == FavoritesArt.Entry(4) && s.Bar is not null);
        Assert.False(b.Alpha.ContainsKey(FavoritesArt.Entry(1)));
        Assert.Equal(FavoritesArt.UnavailableAlpha, b.Alpha[FavoritesArt.Entry(2)]);
        Assert.Equal(FavoritesArt.UnavailableAlpha, b.Alpha[FavoritesArt.Entry(3)]);
        Assert.False(b.Alpha.ContainsKey(FavoritesArt.Entry(4)));
        Assert.Equal(FavoritesArt.UnavailableAlpha, b.Alpha[FavoritesArt.Entry(5)]);
        Assert.False(b.Alpha.ContainsKey(FavoritesArt.Entry(6)));
        Assert.NotEqual(FavoritesArt.Build(Open(CrossMode.Assign, (1, new FavoriteEntry("Pistol", Equipped: false))), false, Words).Signature(),
            FavoritesArt.Build(Open(CrossMode.Assign, (1, new FavoriteEntry("Pistol", Equipped: true))), false, Words).Signature());
        Assert.NotEqual(FavoritesArt.Build(Open(CrossMode.Assign, (1, new FavoriteEntry("Pistol", Available: true))), false, Words).Signature(),
            FavoritesArt.Build(Open(CrossMode.Assign, (1, new FavoriteEntry("Pistol", Available: false))), false, Words).Signature());
    }

    [Fact]
    public void Loaded_weapon_with_zero_reserve_ammo_counts_clip_and_stays_undimmed()
    {
        var items = new OpenCommonwealth.Services.Ui.Trade.PlayerItems();
        items.Add("gun", 1);
        var favs = new PlayerFavourites();
        favs.Assign(1, "gun");
        var records = new FakeRecordReader();
        records.Add("gun", "WEAP", "Gun", "Pistol");
        records.Add("ammo", "AMMO", "Ammo", "10mm");
        var itemRecords = new OpenCommonwealth.Services.Ui.Records.RecordItems(records);
        var weaponInfo = new OpenCommonwealth.Services.Combat.WeaponInfo(
            new OpenCommonwealth.Services.Combat.WeaponCore(1, "ammo", 12, 10, 0, 100, 1),
            default,
            new OpenCommonwealth.Services.Combat.WeaponLinks(null, null, null));
        var loaded = new OpenCommonwealth.Services.Ui.Hud.FavouriteActionService(favs, items, itemRecords, records, () => null, () => null, _ => weaponInfo)
        {
            LoadedClipOf = (_, _) => 6,
        };
        var empty = new OpenCommonwealth.Services.Ui.Hud.FavouriteActionService(favs, items, itemRecords, records, () => null, () => null, _ => weaponInfo)
        {
            LoadedClipOf = (_, _) => 0,
        };
        var loadedBindings = FavoritesArt.Build(loaded.OpenQuick()!, false, Words);
        var emptyBindings = FavoritesArt.Build(empty.OpenQuick()!, false, Words);
        Assert.False(loadedBindings.Alpha.ContainsKey(FavoritesArt.Entry(1)));
        Assert.Equal(FavoritesArt.UnavailableAlpha, emptyBindings.Alpha[FavoritesArt.Entry(1)]);
    }

    [Fact]
    public void Loaded_rounds_on_top_of_a_full_reserve_do_not_overflow_the_count()
    {
        var items = new OpenCommonwealth.Services.Ui.Trade.PlayerItems();
        items.Add("gun", 1);
        items.Add("ammo", int.MaxValue);
        var favs = new PlayerFavourites();
        favs.Assign(1, "gun");
        var records = new FakeRecordReader();
        records.Add("gun", "WEAP", "Gun", "Pistol");
        records.Add("ammo", "AMMO", "Ammo", "10mm");
        var weaponInfo = new OpenCommonwealth.Services.Combat.WeaponInfo(
            new OpenCommonwealth.Services.Combat.WeaponCore(1, "ammo", 12, 10, 0, 100, 1),
            default,
            new OpenCommonwealth.Services.Combat.WeaponLinks(null, null, null));
        var service = new OpenCommonwealth.Services.Ui.Hud.FavouriteActionService(favs, items, new OpenCommonwealth.Services.Ui.Records.RecordItems(records), records, () => null, () => null, _ => weaponInfo)
        {
            LoadedClipOf = (_, _) => 6,
        };
        var bindings = FavoritesArt.Build(service.OpenQuick()!, false, Words);
        Assert.False(bindings.Alpha.ContainsKey(FavoritesArt.Entry(1)));
    }
}

public sealed class ItemCardArtTests
{
    [Fact]
    public void Entries_stack_upward_by_the_card_height_with_the_entry_spacing()
    {
        var b = new SwfBindings();

        ItemCardArt.Add(b, [new CardEntry("VAL", "10"), new CardEntry("WG", "0.5")]);

        Assert.Equal(2, b.Sprites.Count);
        Assert.All(b.Sprites, s => Assert.Equal(ItemCardArt.Clip, s.Parent));
        Assert.All(b.Sprites, s => Assert.Equal(ItemCardArt.Entry, s.Template));
        Assert.All(b.Sprites, s => Assert.Null(s.Label));
        Assert.Equal(-23.38, b.Sprites[0].Y, 6);
        Assert.Equal(-44.31, b.Sprites[1].Y, 6);
        Assert.All(b.Sprites, s => Assert.Equal(0.7, s.Scale));
        Assert.Equal("VAL", b.Sprites[0].Overrides![ItemCardArt.LabelField].Text);
        Assert.Equal("10", b.Sprites[0].Overrides![ItemCardArt.ValueField].Text);
        Assert.Equal("WG", b.Sprites[1].Overrides![ItemCardArt.LabelField].Text);
        Assert.Equal("0.5", b.Sprites[1].Overrides![ItemCardArt.ValueField].Text);
        Assert.Equal(
            [
                new SwfTemplate(ItemCardArt.Entry, ItemCardArt.Symbol, null, 0, WithText: true, Frames: ItemCardArt.Nested),
                new SwfTemplate(ItemCardArt.TimedEntry, ItemCardArt.TimedSymbol, null, 0, WithText: true, Frames: ItemCardArt.Nested),
            ],
            ItemCardArt.Templates());
    }

    [Fact]
    public void Translation_keys_in_entry_labels_resolve_through_the_interface_strings()
    {
        var b = new SwfBindings();
        var words = SwfTranslations.Parse("$wt\tWeight\r\n"u8.ToArray());

        ItemCardArt.Add(b, [new CardEntry(ItemCardArt.WeightKey, "1"), new CardEntry(ItemCardArt.ValueKey, "2")], words: words);

        Assert.Equal("Weight", b.Sprites[0].Overrides![ItemCardArt.LabelField].Text);
        Assert.Equal("val", b.Sprites[1].Overrides![ItemCardArt.LabelField].Text);
    }

    [Fact]
    public void No_entries_add_no_sprites()
    {
        var b = new SwfBindings();

        ItemCardArt.Add(b, []);

        Assert.Empty(b.Sprites);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(-1, 4)]
    [InlineData(-2, 5)]
    [InlineData(-3, 6)]
    [InlineData(0, 0)]
    [InlineData(4, 0)]
    public void The_comparison_rating_picks_the_frame_in_the_symbol_label_order(int rating, int frame) =>
        Assert.Equal(frame, ItemCardArt.ComparisonFrame(rating));

    [Theory]
    [InlineData(5, 10, true, -3, 6)]
    [InlineData(7, 10, true, -2, 5)]
    [InlineData(9, 10, true, -1, 4)]
    [InlineData(10, 10, true, 0, 0)]
    [InlineData(11, 10, true, 1, 1)]
    [InlineData(13, 10, true, 2, 2)]
    [InlineData(15, 10, true, 3, 3)]
    [InlineData(10, 0, true, 3, 3)]
    [InlineData(0, 0, true, 0, 0)]
    [InlineData(5, 10, false, 3, 3)]
    [InlineData(15, 10, false, -3, 6)]
    public void Difference_rating_matches_fallout4_three_tier_comparison_ratios(double candidate, double baseline, bool higherIsBetter, int expectedRating, int expectedFrame)
    {
        var thresholds = new ComparisonThresholds(0.6, 0.8, 1.0, 1.0, 1.2, 1.4);
        var rating = ItemCardArt.DifferenceRating(candidate, baseline, higherIsBetter, thresholds);
        Assert.Equal(expectedRating, rating);
        Assert.Equal(expectedFrame, ItemCardArt.ComparisonFrame(rating));
    }

    [Fact]
    public void Comparison_thresholds_read_from_gmst_records_and_fallback_when_absent()
    {
        var reader = new FakeRecordReader();
        Assert.Null(ComparisonThresholds.Read(reader));
        Assert.Equal(1, ItemCardArt.DifferenceRating(24, 18, true, null));
        Assert.Equal(-1, ItemCardArt.DifferenceRating(18, 24, true, null));
        reader.EngineDefaults[ComparisonThresholds.Worse3Setting] = 0.5;
        reader.EngineDefaults[ComparisonThresholds.Worse2Setting] = 0.75;
        reader.EngineDefaults[ComparisonThresholds.Worse1Setting] = 1.0;
        reader.EngineDefaults[ComparisonThresholds.Better1Setting] = 1.0;
        reader.EngineDefaults[ComparisonThresholds.Better2Setting] = 1.25;
        reader.Add("00010001", OpenCommonwealth.Services.Ui.Records.GmstSettings.Signature, ComparisonThresholds.Better3Setting).Scalars[OpenCommonwealth.Services.Ui.Records.GmstSettings.FloatPath] = "1.5";
        var read = ComparisonThresholds.Read(reader);
        Assert.NotNull(read);
        Assert.Equal(0.5, read.Value.Worse3, 4);
        Assert.Equal(1.5, read.Value.Better3, 4);
        Assert.Equal(3, ItemCardArt.DifferenceRating(16, 10, true, read));
        Assert.Equal(2, ItemCardArt.DifferenceRating(13, 10, true, read));
        Assert.Equal(-3, ItemCardArt.DifferenceRating(4, 10, true, read));
    }

    [Fact]
    public void A_rated_difference_shows_the_comparison_arrow_frame_on_the_entry()
    {
        var b = new SwfBindings();

        ItemCardArt.Add(b, [new CardEntry("A", "1", 2, 1), new CardEntry("B", "1", -2, -1), new CardEntry("C", "1", 2, 0), new CardEntry("D", "1", 0, 1)]);

        Assert.Equal(1, b.Sprites[0].Overrides![ItemCardArt.ComparisonField].Frame);
        Assert.Equal(4, b.Sprites[1].Overrides![ItemCardArt.ComparisonField].Frame);
        Assert.DoesNotContain(ItemCardArt.ComparisonField, b.Sprites[2].Overrides!.Keys);
        Assert.DoesNotContain(ItemCardArt.ComparisonField, b.Sprites[3].Overrides!.Keys);
    }

    [Theory]
    [InlineData(0.5, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(-1, 0, true)]
    [InlineData(0.05, 1, false)]
    [InlineData(-0.1, 1, true)]
    [InlineData(0.01, 2, true)]
    [InlineData(0.5, 2, true)]
    public void A_difference_below_the_precision_step_shows_no_arrow(double difference, int precision, bool shown) =>
        Assert.Equal(shown, ItemCardArt.ShowsDifference(new CardEntry("A", "1", difference, 1, precision)));

    [Fact]
    public void The_frame_selection_is_part_of_the_bindings_signature()
    {
        var plain = new SwfBindings();
        var rated = new SwfBindings();

        ItemCardArt.Add(plain, [new CardEntry("A", "1", 2, 0)]);
        ItemCardArt.Add(rated, [new CardEntry("A", "1", 2, 1)]);

        Assert.NotEqual(plain.Signature(), rated.Signature());
    }

    [Fact]
    public void An_entry_with_a_duration_clones_the_timed_entry_symbol()
    {
        var b = new SwfBindings();

        ItemCardArt.Add(b, [new CardEntry("A", "1", Duration: 30), new CardEntry("B", "1")]);

        Assert.Equal([ItemCardArt.TimedEntry, ItemCardArt.Entry], b.Sprites.Select(s => s.Template).ToList());
    }
}

public sealed class ExamineArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes(
        "$MODIFY\tMODIFY\n$BACK\tBACK\n$BUILD\tBUILD\n$CONFIRM\tCONFIRM\n$CANCEL\tCANCEL\n$INVENTORY\tINVENTORY\n$CURRENT MODS:\tCURRENT MODS:\n$AVAILABLE MODS:\tAVAILABLE MODS:\n$REQUIRES:\tREQUIRES:\n$MOD SLOTS\tMOD SLOTS\n"));

    private static WorkbenchController Bench(int steps)
    {
        var controller = new WorkbenchController(FakeWorkbenchRecipes.ForController());
        for (var i = 0; i < steps; i++)
            controller.Handle(MenuInputAction.Accept);
        return controller;
    }

    private static MenuInputAction? Press(IReadOnlyList<KeyBinding> overrides, MenuKey key)
    {
        var changes = new MenuInputMapper { KeyOverrides = overrides }.Map(MenuInputEvent.FromKey(key, true));
        return changes.Count == 0 ? null : changes[0].Action;
    }

    private static List<SwfSprite> Rows(SwfBindings b, string list) => b.Sprites.Where(s => s.Parent == list).ToList();

    private static IReadOnlyList<string> Spoken(SwfBindings b) =>
        b.Text.Values.Concat(b.Sprites.Select(s => s.Label?.Text ?? "")).ToList();

    [Fact]
    public void The_hints_are_the_real_dollar_keys_with_E_and_TAB_on_the_bench_and_Enter_and_Tab_in_the_confirm_box()
    {
        IReadOnlyList<(string Key, char Glyph, string Text)> Bar(WorkbenchView view, bool pad) =>
            SwfHintBars.Build(TradeMenuArt.Resolve(ExamineArt.Hints(view), Words), pad, view == WorkbenchView.Confirm ? ExamineArt.ConfirmKeys : ExamineArt.KeyOverrides)
                .Select(h => (h.Key, h.Glyph, h.Text)).ToList();

        Assert.Equal(new[] { ("E", '\0', "MODIFY"), ("TAB", '\0', "BACK") }, Bar(WorkbenchView.Targets, false));
        Assert.Equal("R", MenuInputBindings.PrimaryLabel(MenuInputAction.Compare, MenuDevice.Keyboard, ExamineArt.KeyOverrides));
        Assert.Equal("V", MenuInputBindings.PrimaryLabel(MenuInputAction.Favourite, MenuDevice.Keyboard, ExamineArt.KeyOverrides));
        Assert.Contains(ExamineArt.Hints(WorkbenchView.Targets, scrap: false, rename: true), h => h.Action == MenuInputAction.Favourite && h.Label == "$RENAME");
        Assert.Equal("Steel", ExamineArt.YieldText(new BenchNeed("Steel", 0, 1)));
        Assert.Equal(new[] { ("E", '\0', "MODIFY"), ("TAB", '\0', "BACK") }, Bar(WorkbenchView.Slots, false));
        Assert.Equal(new[] { ("E", '\0', "BUILD"), ("TAB", '\0', "BACK") }, Bar(WorkbenchView.Options, false));
        Assert.Equal(new[] { ("Enter", '\0', "CONFIRM"), ("Tab", '\0', "CANCEL") }, Bar(WorkbenchView.Confirm, false));
        Assert.Equal(new[] { 'A', 'B' }, Bar(WorkbenchView.Confirm, true).Select(h => h.Glyph));
    }

    [Fact]
    public void The_keys_for_each_bench_view_let_E_and_Space_build_only_outside_the_confirm_box_where_only_Enter_accepts()
    {
        foreach (var view in new[] { WorkbenchView.Targets, WorkbenchView.Slots, WorkbenchView.Options })
        {
            Assert.Equal(MenuInputAction.Accept, Press(ExamineArt.Keys(view), MenuKey.E));
            Assert.Equal(MenuInputAction.Accept, Press(ExamineArt.Keys(view), MenuKey.Space));
            Assert.Equal(MenuInputAction.Back, Press(ExamineArt.Keys(view), MenuKey.Tab));
        }
        var confirm = ExamineArt.Keys(WorkbenchView.Confirm);
        Assert.Equal(MenuInputAction.Accept, Press(confirm, MenuKey.Enter));
        Assert.NotEqual(MenuInputAction.Accept, Press(confirm, MenuKey.E));
        Assert.Null(Press(confirm, MenuKey.Space));
        Assert.Equal(MenuInputAction.Back, Press(confirm, MenuKey.Tab));
        Assert.Equal(MenuInputAction.Back, Press(confirm, MenuKey.Escape));
    }

    [Fact]
    public void The_confirm_keys_follow_the_controller_into_the_confirm_view_and_back()
    {
        var bench = Bench(3);
        Assert.Same(ExamineArt.ConfirmKeys, ExamineArt.Keys(bench.View));
        bench.Handle(MenuInputAction.Back);
        Assert.Same(ExamineArt.KeyOverrides, ExamineArt.Keys(bench.View));
    }

    [Fact]
    public void Targets_view_lists_the_items_on_the_left_and_the_current_mods_on_the_right_with_only_the_first_row_selected()
    {
        var state = Bench(0).ArtState();
        var b = ExamineArt.Shell(state, Words);

        Assert.Equal("Rifle", b.Text[ExamineArt.ItemName]);
        Assert.Equal("INVENTORY", b.Text[ExamineArt.InventoryBracket + ExamineArt.BracketLabel]);
        Assert.Equal("CURRENT MODS:", b.Text[ExamineArt.RightLabel]);
        Assert.Contains(ExamineArt.SlotBracket, b.Hide);
        Assert.Contains(ExamineArt.ModBracket, b.Hide);
        var left = Rows(b, ExamineArt.LeftList);
        Assert.Equal(2, left.Count);
        Assert.NotNull(left[0].Bar);
        Assert.Equal(ExamineArt.SelectedInk, left[1].Label!.Rgb);
        Assert.Equal("Rifle", left[1].Label!.Text);
        Assert.True(left[1].Label!.Bold);
        Assert.Equal("MOD SLOTS", b.Text[ExamineArt.SlotBracket + ExamineArt.BracketLabel]);
        var right = Rows(b, ExamineArt.RightList);
        Assert.Equal("Standard", Assert.Single(right, r => r.Label is not null).Label!.Text);
        var rightBar = Assert.Single(right, r => r.Bar is not null);
        Assert.Equal(ExamineArt.RightBarAlpha, rightBar.Alpha);
        Assert.Equal(ExamineArt.RightBarWidth, rightBar.Bar!.Width, 6);
        Assert.Equal(ExamineArt.RightBarHeight, rightBar.Bar!.Height, 6);
    }

    [Fact]
    public void Slots_view_moves_the_inventory_bracket_up_and_lists_the_options_dimmed_when_they_cannot_be_built()
    {
        var state = Bench(1).ArtState();
        var b = ExamineArt.Shell(state, Words);

        Assert.Equal(WorkbenchView.Slots, state.View);
        Assert.Equal(-1, state.RightSelected);
        Assert.Equal("AVAILABLE MODS:", b.Text[ExamineArt.RightLabel]);
        Assert.Equal(new SwfPlace(1, ExamineArt.InventoryBracketX, -ExamineArt.SlotsBracketStep), b.Place[ExamineArt.InventoryBracket]);
        Assert.Equal(ExamineArt.SlotsAbove, b.Alpha[ExamineArt.InventoryBracket]);
        Assert.Contains(ExamineArt.ModBracket, b.Hide);
        Assert.DoesNotContain(ExamineArt.SlotBracket, b.Hide);
        var right = Rows(b, ExamineArt.RightList);
        var text = right.Where(r => r.Label is not null).ToList();
        Assert.Equal(new[] { "Long", "Short", "Heavy" }, text.Select(r => r.Label!.Text));
        Assert.Equal(new[] { 1, 1, ExamineArt.DimmedRow }, text.Select(r => r.Alpha));
        Assert.Equal(new[] { 0, ExamineArt.RightPitch, 2 * ExamineArt.RightPitch }, text.Select(r => r.Y));
        Assert.Equal(3, right.Count(r => r.Bar is not null && r.Alpha == ExamineArt.RightBarAlpha));
    }

    [Fact]
    public void Options_view_moves_the_mods_to_the_left_list_with_the_selection_and_the_requirements_to_the_right()
    {
        var state = Bench(2).ArtState();
        var b = ExamineArt.Shell(state, Words);

        Assert.Equal(WorkbenchView.Options, state.View);
        Assert.Equal(0, state.LeftSelected);
        Assert.Equal("REQUIRES:", b.Text[ExamineArt.RightLabel]);
        Assert.Equal(new SwfPlace(1, ExamineArt.InventoryBracketX, -ExamineArt.ModsBracketStep), b.Place[ExamineArt.InventoryBracket]);
        Assert.Equal(new SwfPlace(1, 0, -ExamineArt.SlotsBracketStep), b.Place[ExamineArt.SlotBracket]);
        Assert.DoesNotContain(ExamineArt.ModBracket, b.Hide);
        var left = Rows(b, ExamineArt.LeftList);
        var bar = Assert.Single(left, r => r.Bar is not null);
        Assert.Equal(0, bar.Y);
        var names = left.Where(r => r.Label is not null).ToList();
        Assert.Equal(new[] { "Long", "Short", "Heavy" }, names.Select(r => r.Label!.Text));
        Assert.Equal(new[] { 1, 1, ExamineArt.DimmedLeft }, names.Select(r => r.Alpha));
        Assert.Equal(ExamineArt.SelectedInk, names[0].Label!.Rgb);
        var need = Assert.Single(Rows(b, ExamineArt.RightList), r => r.Label is not null);
        Assert.Equal("Steel 2/4", need.Label!.Text);
        Assert.Equal(ExamineArt.DimmedRow, need.Alpha);
        Assert.Contains(ExamineArt.RightList + "/ScrollUp", b.Hide);
        Assert.Contains(ExamineArt.RightList + "/ScrollDown", b.Hide);
    }

    [Fact]
    public void The_art_never_draws_the_workbench_controllers_own_english_words()
    {
        foreach (var steps in new[] { 0, 1, 2, 3 })
        {
            var state = Bench(steps).ArtState();
            var texts = Spoken(ExamineArt.Shell(state, Words)).Concat(Spoken(ExamineArt.Confirm(state, Words, false))).ToList();
            foreach (var invented in new[] { WorkbenchController.EmptyText, "Needs", "Now:", "Lacking", "Select", "Apply", "?" })
                Assert.DoesNotContain(texts, t => t.Contains(invented));
        }
    }

    [Fact]
    public void Confirm_view_lists_have_over_need_leaves_the_native_question_blank_and_resizes_the_panel_by_the_confirm_panel_formula()
    {
        var state = Bench(3).ArtState();
        var b = ExamineArt.Confirm(state, Words, false);
        var height = ExamineArt.ConfirmQuestionBottom + ExamineArt.ConfirmEntryHeight + ExamineArt.ConfirmBetween + 20 + ExamineArt.ConfirmBarHeight + 19;

        Assert.Equal(WorkbenchView.Confirm, state.View);
        Assert.Equal("", b.Text[ExamineArt.ConfirmQuestion]);
        Assert.Equal(height, ExamineArt.ConfirmHeight(1), 6);
        Assert.Equal(height / ExamineArt.ConfirmDesignHeight, b.ScaleY[ExamineArt.ConfirmBack], 6);
        Assert.Equal(-(height - ExamineArt.ConfirmDesignHeight) / 2, b.Place[ExamineArt.ConfirmPanel].Ty, 6);
        Assert.Equal(height - ExamineArt.ConfirmBarHeight - 19 - ExamineArt.ConfirmBarY, b.Place[ExamineArt.ConfirmBar].Ty, 6);
        Assert.Equal(2, b.Sprites.Count);
        var back = Assert.Single(b.Sprites, s => s.Bar is not null);
        Assert.Equal(ExamineArt.ConfirmEntryBackAlpha, back.Alpha);
        Assert.Equal(ExamineArt.ConfirmEntryX, back.X);
        Assert.Equal(ExamineArt.ConfirmEntryHeight, back.Bar!.Height);
        var line = Assert.Single(b.Sprites, s => s.Label is not null);
        Assert.Equal("Steel (2/4)", line.Label!.Text);
        Assert.Equal(ExamineArt.DimmedComponent, line.Alpha);
        Assert.Equal(ExamineArt.ConfirmEntryWidth, line.Label.Width);
        Assert.Equal(ExamineArt.ConfirmEntryTextY, line.Label.Y);
        var bar = Assert.Single(b.HintBars);
        Assert.Equal(new[] { "CONFIRM", "CANCEL" }, bar.Hints.Select(h => h.Text));
        Assert.Contains(ExamineArt.ConfirmBar + "/" + SwfHintBars.LeftBracket, b.Hide);
        Assert.Contains(ExamineArt.ConfirmBar + "/" + SwfHintBars.RightBracket, b.Hide);
        Assert.Contains(ExamineArt.ConfirmScrollUp, b.Hide);
        Assert.Contains(ExamineArt.ConfirmScrollDown, b.Hide);
    }

    [Fact]
    public void A_component_with_enough_stock_reads_need_over_need_at_full_alpha_and_the_list_stops_at_the_max_height()
    {
        Assert.Equal("Steel (4/4)", ExamineArt.ComponentText(new BenchNeed("Steel", 9, 4)));
        var needs = Enumerable.Range(0, 30).Select(i => new BenchNeed("C" + i, 5, 1)).ToList();
        var state = new BenchArtState(WorkbenchView.Confirm, "Rifle", new BenchArtColumn([]), new BenchArtColumn([]), needs);
        var b = ExamineArt.Confirm(state, Words, false);

        var lines = b.Sprites.Where(s => s.Label is not null).ToList();
        Assert.Equal(ExamineArt.ConfirmFits, lines.Count);
        Assert.Equal(ExamineArt.ConfirmFits, b.Sprites.Count(s => s.Bar is not null));
        Assert.All(lines, s => Assert.Equal(1, s.Alpha));
        Assert.True(ExamineArt.ConfirmHeight(30) <= ExamineArt.ConfirmMaxHeight + 20 + ExamineArt.ConfirmBarHeight + 19);
    }

    [Fact]
    public void A_long_left_list_scrolls_in_six_rows_and_shows_only_the_up_arrow_at_the_end()
    {
        var rows = Enumerable.Range(0, 8).Select(i => new BenchArtRow("T" + i)).ToList();
        var state = new BenchArtState(WorkbenchView.Targets, "T7", new BenchArtColumn(rows, 7, 0), new BenchArtColumn([]), []);
        var b = ExamineArt.Shell(state, Words);

        var text = Rows(b, ExamineArt.LeftList).Where(r => r.Label is not null).Select(r => r.Label!.Text).ToList();
        Assert.Equal(new[] { "T2", "T3", "T4", "T5", "T6", "T7" }, text);
        Assert.DoesNotContain(ExamineArt.LeftList + "/ScrollUp", b.Hide);
        Assert.Contains(ExamineArt.LeftList + "/ScrollDown", b.Hide);
    }

    [Fact]
    public void The_stage_reads_the_alpha_zero_clips_open_and_only_for_the_examine_movie()
    {
        Assert.Same(ExamineArt.Read, SwfMovieReadOptions.For(ExamineArt.Movie));
        Assert.Same(SwfReadOptions.None, SwfMovieReadOptions.For(ExamineArt.ConfirmMovie));
        Assert.Contains(ExamineArt.HintBar, ExamineArt.Read.Open);
        Assert.Contains(ExamineArt.SlotBase, ExamineArt.Read.Open);
        Assert.False(ExamineArt.Read.Settle);
    }

    [Fact]
    public void Perk_panels_bind_up_to_two_perks_with_rank_and_lock_state_and_hide_when_empty()
    {
        var baseState = new BenchArtState(WorkbenchView.Options, "Rifle", new BenchArtColumn([new BenchArtRow("Mod")], 0), new BenchArtColumn([]), []);
        var empty = ExamineArt.Shell(baseState, Words);
        Assert.Contains(ExamineArt.PerkPanel0, empty.Hide);
        Assert.Contains(ExamineArt.PerkPanel1, empty.Hide);

        var one = ExamineArt.Shell(baseState with { Perks = [new OpenCommonwealth.Services.Ui.Workshop.WorkshopPerk("Gun Nut", 2, false)] }, Words);
        Assert.Contains(ExamineArt.PerkPanel0, one.Show);
        Assert.Contains(ExamineArt.PerkPanel1, one.Hide);
        Assert.Equal("Req: 2", one.Text[ExamineArt.PerkPanel0 + ExamineArt.PerkRequires]);
        Assert.Equal("Gun Nut", one.Text[ExamineArt.PerkPanel0 + ExamineArt.PerkName]);
        Assert.Contains(ExamineArt.PerkPanel0 + ExamineArt.PerkLock, one.Show);
        Assert.Contains(ExamineArt.PerkPanel0 + ExamineArt.PerkLoader, one.Hide);

        var two = ExamineArt.Shell(baseState with
        {
            Perks =
            [
                new OpenCommonwealth.Services.Ui.Workshop.WorkshopPerk("Gun Nut", 3, true),
                new OpenCommonwealth.Services.Ui.Workshop.WorkshopPerk("Science!", 1, false),
            ],
        }, Words);
        Assert.Contains(ExamineArt.PerkPanel0, two.Show);
        Assert.Contains(ExamineArt.PerkPanel1, two.Show);
        Assert.Contains(ExamineArt.PerkPanel0 + ExamineArt.PerkLock, two.Hide);
        Assert.Contains(ExamineArt.PerkPanel1 + ExamineArt.PerkLock, two.Show);
        Assert.Equal("Science!", two.Text[ExamineArt.PerkPanel1 + ExamineArt.PerkName]);
        Assert.Equal("Req: 1", two.Text[ExamineArt.PerkPanel1 + ExamineArt.PerkRequires]);
    }

    [Fact]
    public void Legendary_description_shows_only_when_present()
    {
        var baseState = new BenchArtState(WorkbenchView.Targets, "Rifle", new BenchArtColumn([new BenchArtRow("Rifle")], 0), new BenchArtColumn([]), []);
        var plain = ExamineArt.Shell(baseState, Words);
        Assert.Contains(ExamineArt.LegendaryText, plain.Hide);

        var legendary = ExamineArt.Shell(baseState with { Legendary = "Shoots an additional projectile." }, Words);
        Assert.Contains(ExamineArt.LegendaryText, legendary.Show);
        Assert.DoesNotContain(ExamineArt.LegendaryText, legendary.Hide);
        Assert.Equal("Shoots an additional projectile.", legendary.Text[ExamineArt.LegendaryText]);
    }

    [Fact]
    public void Projection_carries_target_legendary_description_and_option_perks_into_art_state()
    {
        var perk = new OpenCommonwealth.Services.Ui.Workshop.WorkshopPerk("Gun Nut", 2, false);
        var recipes = new FakePerkBenchRecipes(
            new WorkbenchTarget("gun", "10mm Pistol") { LegendaryDescription = "Bullets explode on impact." },
            new WorkbenchOption("rec", "Advanced Receiver") { Perks = [perk] });
        var bench = new WorkbenchController(recipes);

        var targetArt = bench.ArtState();
        Assert.Equal("Bullets explode on impact.", targetArt.Legendary);
        Assert.Empty(targetArt.Perks);

        bench.Handle(MenuInputAction.Accept);
        var slotArt = bench.ArtState();
        Assert.Equal("Bullets explode on impact.", slotArt.Legendary);
        Assert.Empty(slotArt.Perks);

        bench.Handle(MenuInputAction.Accept);
        var optionArt = bench.ArtState();
        Assert.Equal("Bullets explode on impact.", optionArt.Legendary);
        Assert.Equal([perk], optionArt.Perks);
    }

    private sealed class FakePerkBenchRecipes(WorkbenchTarget target, WorkbenchOption option) : IWorkbenchRecipes
    {
        public string Title => "Weapons";
        public string ApplyVerb => "Craft";
        public string Stamp => "1";
        public IReadOnlyList<WorkbenchTarget> Targets => [target];
        public IReadOnlyList<WorkbenchSlot> SlotsOf(string targetId) => [new WorkbenchSlot("rec", "Receiver")];
        public IReadOnlyList<WorkbenchOption> OptionsOf(string targetId, string slotId) => [option];
        public WorkbenchOptionState StateOf(string targetId, string slotId, string optionId) => WorkbenchOptionState.PerkRequired;
        public IReadOnlyList<OpenCommonwealth.Services.Ui.Workshop.WorkshopMaterial> Requirements(string targetId, string slotId, string optionId) => [];
        public int AvailableCount(string materialId) => 0;
        public ActionResult Craft(string targetId, string slotId, string optionId) => new(false);
    }
}

public sealed class MessageBoxArtTests
{
    private static MessageBoxEntry One(double width = 100) => new("Yes", 1, width, 21);

    private static List<MessageBoxEntry> Many(int count, double width = 100) =>
        Enumerable.Range(0, count).Select(_ => One(width)).ToList();

    [Fact]
    public void A_single_line_entry_is_thirty_tall_and_a_two_line_entry_grows_with_its_text()
    {
        Assert.Equal(30, MessageBoxArt.Height(One()));
        Assert.Equal(40 + 2 * 4.2 + 5, MessageBoxArt.Height(new MessageBoxEntry("a b", 2, 80, 40)), 6);
    }

    [Fact]
    public void The_list_sits_thirty_below_the_body_and_the_back_rect_wraps_the_rows()
    {
        var layout = MessageBoxArt.Layout(21, Many(1), 0);

        Assert.Equal(18 + 2 + 21 + 30, layout.ListY, 6);
        Assert.Equal(layout.ListY + 37.5 + MessageBoxArt.BackBuffer, layout.BackHeight, 6);
        Assert.Equal((MessageBoxArt.BackDesign - layout.BackHeight) / 2, layout.Shift, 6);
        Assert.Equal(MessageBoxArt.BackDesign, 270, 1);
        Assert.Equal(MessageBoxArt.ListY0, MessageBoxArt.Layout(0, Many(1), 0).ListY, 6);
        Assert.True(MessageBoxArt.FitsOnStage(MessageBoxArt.Layout(40, Many(2), 0)));
        Assert.False(MessageBoxArt.FitsOnStage(MessageBoxArt.Layout(700, Many(2), 0)));
        var tallLater = Many(5).Append(new MessageBoxEntry("tall", 12, 200, 320)).ToArray();
        Assert.True(MessageBoxArt.FitsOnStage(MessageBoxArt.Layout(360, tallLater, 0)));
        Assert.False(MessageBoxArt.FitsOnStage(360, tallLater));
    }

    [Fact]
    public void Five_entries_fit_and_a_sixth_makes_the_list_scroll()
    {
        Assert.Equal(5, MessageBoxArt.Shown(Many(5), 0));
        Assert.Equal(0, MessageBoxArt.MaxFirst(Many(5)));
        var six = Many(6);

        Assert.Equal(5, MessageBoxArt.Shown(six, 0));
        Assert.Equal(1, MessageBoxArt.MaxFirst(six));
        Assert.True(MessageBoxArt.Layout(21, six, 0).MoreBelow);
        Assert.False(MessageBoxArt.Layout(21, six, 0).MoreAbove);
        Assert.True(MessageBoxArt.Layout(21, six, 1).MoreAbove);
        Assert.False(MessageBoxArt.Layout(21, six, 1).MoreBelow);
    }

    [Fact]
    public void Tall_entries_leave_fewer_than_five_rows_inside_the_185_pixel_list()
    {
        var tall = Enumerable.Range(0, 5).Select(_ => new MessageBoxEntry("x", 2, 80, 40)).ToList();

        Assert.Equal(3, MessageBoxArt.Shown(tall, 0));
        Assert.Equal(2, MessageBoxArt.MaxFirst(tall));
    }

    [Fact]
    public void Moving_the_selection_past_the_window_scrolls_it_and_moving_back_scrolls_up()
    {
        var six = Many(6);

        Assert.Equal(0, MessageBoxArt.Follow(six, 0, 4));
        Assert.Equal(1, MessageBoxArt.Follow(six, 0, 5));
        Assert.Equal(0, MessageBoxArt.Follow(six, 1, 0));
        Assert.Equal(1, MessageBoxArt.Follow(six, 1, 3));
    }

    [Fact]
    public void The_wheel_scroll_stays_inside_the_range()
    {
        var six = Many(6);

        Assert.Equal(1, MessageBoxArt.Scroll(six, 0, 1));
        Assert.Equal(1, MessageBoxArt.Scroll(six, 1, 1));
        Assert.Equal(0, MessageBoxArt.Scroll(six, 0, -1));
    }

    [Fact]
    public void Every_border_is_the_widest_shown_first_line_plus_thirty_centred_on_the_entry()
    {
        var entries = new List<MessageBoxEntry> { One(300), One(50), One(120), One(80), One(60), One(40) };

        var top = MessageBoxArt.Layout(21, entries, 0);
        var scrolled = MessageBoxArt.Layout(21, entries, 1);

        Assert.Equal(330, top.BorderWidth);
        Assert.Equal(225.5 - 165, top.BorderX, 6);
        Assert.Equal(150, scrolled.BorderWidth);
        Assert.Equal(225.5 - 75, scrolled.BorderX, 6);
    }

    [Fact]
    public void A_point_is_hit_only_inside_the_entry_column_and_row()
    {
        var layout = MessageBoxArt.Layout(21, Many(2), 0);
        var top = 230.5 + layout.Shift + layout.ListY;
        var left = 370 + 45;

        Assert.Equal(0, MessageBoxArt.Hit(layout, left + 10, top + 5));
        Assert.Equal(1, MessageBoxArt.Hit(layout, left + 10, top + 30 + 7.5 + 5));
        Assert.Equal(-1, MessageBoxArt.Hit(layout, left + 10, top + 30 + 3));
        Assert.Equal(-1, MessageBoxArt.Hit(layout, left - 1, top + 5));
        Assert.Equal(-1, MessageBoxArt.Hit(layout, left + 446, top + 5));
        Assert.Equal(-1, MessageBoxArt.Hit(layout, left + 10, top - 1));
    }

    [Fact]
    public void A_scrolled_layout_hits_the_rows_it_shows_by_their_real_index()
    {
        var layout = MessageBoxArt.Layout(21, Many(6), 1);
        var top = 230.5 + layout.Shift + layout.ListY;
        var left = 370 + 45;

        Assert.Equal(1, layout.First);
        Assert.Equal(1, MessageBoxArt.Hit(layout, left + 10, top + 5));
        Assert.Equal(2, MessageBoxArt.Hit(layout, left + 10, top + 30 + 7.5 + 5));
        Assert.Equal(5, MessageBoxArt.Hit(layout, left + 10, top + 4 * (30 + 7.5) + 5));
        Assert.Equal(-1, MessageBoxArt.Hit(layout, left + 10, top + 5 * (30 + 7.5) + 5));
    }

    [Fact]
    public void The_scroll_arrows_step_the_list_only_while_they_are_shown()
    {
        var six = Many(6);
        var first = MessageBoxArt.Layout(21, six, 0);
        var last = MessageBoxArt.Layout(21, six, 1);
        var left = 370 + 45;

        double Top(MessageBoxLayout l) => 230.5 + l.Shift + l.ListY;

        Assert.Equal(1, MessageBoxArt.ArrowStep(first, left - 20, Top(first) + 179 - 8));
        Assert.Equal(0, MessageBoxArt.ArrowStep(first, left - 20, Top(first) + 6 + 8));
        Assert.Equal(-1, MessageBoxArt.ArrowStep(last, left - 20, Top(last) + 6 + 8));
        Assert.Equal(0, MessageBoxArt.ArrowStep(last, left - 20, Top(last) + 179 - 8));
        Assert.Equal(0, MessageBoxArt.ArrowStep(first, left + 10, Top(first) + 179 - 8));
    }

    [Fact]
    public void Menu_mode_follows_the_native_list_of_blocking_menus()
    {
        Assert.Contains("pause_menu", MessageBoxArt.MenuModeIds);
        Assert.Contains("workbench_menu", MessageBoxArt.MenuModeIds);
        Assert.DoesNotContain("dialogue", MessageBoxArt.MenuModeIds);
        Assert.DoesNotContain("pipboy", MessageBoxArt.MenuModeIds);
        Assert.DoesNotContain("vats_menu", MessageBoxArt.MenuModeIds);
    }

    [Fact]
    public void The_build_binds_the_real_body_field_hides_the_border_and_only_the_unneeded_arrows_and_black_rect()
    {
        var entries = Many(2);
        var layout = MessageBoxArt.Layout(21, entries, 0);

        var b = MessageBoxArt.Build(layout, "Body", entries, 0, false);

        Assert.Equal("Body", b.Text[MessageBoxArt.Body]);
        Assert.DoesNotContain(MessageBoxArt.Body, b.Hide);
        Assert.Contains(MessageBoxArt.ListBorder, b.Hide);
        Assert.Contains(MessageBoxArt.ScrollUp, b.Hide);
        Assert.Contains(MessageBoxArt.ScrollDown, b.Hide);
        Assert.Contains(MessageBoxArt.BackBlack, b.Hide);
        Assert.DoesNotContain(MessageBoxArt.BackRect, b.Hide);
        Assert.Equal(layout.BackHeight / MessageBoxArt.BackDesign, b.ScaleY[MessageBoxArt.BackRect], 9);
        Assert.Equal(layout.Shift, b.Place[MessageBoxArt.Menu].Ty, 9);
        Assert.Equal(layout.ListY - MessageBoxArt.ListY0, b.Place[MessageBoxArt.List].Ty, 9);
    }

    [Fact]
    public void Menu_mode_shows_the_black_rect_stretched_with_the_back_rect()
    {
        var entries = Many(1);
        var layout = MessageBoxArt.Layout(21, entries, 0);

        var b = MessageBoxArt.Build(layout, "Body", entries, 0, true);

        Assert.DoesNotContain(MessageBoxArt.BackBlack, b.Hide);
        Assert.Equal(b.ScaleY[MessageBoxArt.BackRect], b.ScaleY[MessageBoxArt.BackBlack]);
    }

    [Fact]
    public void Only_the_selected_entry_gets_a_fill_and_black_text_while_the_rest_stay_white()
    {
        var entries = new List<MessageBoxEntry> { One(100), One(200) };
        var layout = MessageBoxArt.Layout(21, entries, 0);

        var b = MessageBoxArt.Build(layout, "Body", entries, 1, false);

        Assert.All(b.Sprites, s => Assert.True(s.Bar is null && s.Label is null));
        var rows = b.Sprites.Where(s => s.Template == MessageBoxArt.EntryTemplate && s.Parent == MessageBoxArt.List).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { 0.0, layout.Rows[1].Y }, rows.Select(s => s.Y).ToArray());
        Assert.Equal(MessageBoxArt.Ink, rows[0].Overrides![MessageBoxArt.EntryText].Rgb!.Value);
        Assert.Equal(MessageBoxArt.SelectedInk, rows[1].Overrides![MessageBoxArt.EntryText].Rgb!.Value);
        Assert.Equal(0.0, rows[0].Overrides![MessageBoxArt.EntryBorder].Alpha!.Value);
        Assert.Equal(1.0, rows[1].Overrides![MessageBoxArt.EntryBorder].Alpha!.Value);
    }

    [Fact]
    public void Each_row_binds_its_text_wrapped_and_stretches_the_border_to_the_computed_border_width_and_row_height()
    {
        var entries = new List<MessageBoxEntry> { One(100), new("Two lines of text", 2, 200, 40) };
        var layout = MessageBoxArt.Layout(21, entries, 0);

        var rows = MessageBoxArt.Build(layout, "Body", entries, 0, false).Sprites;

        var second = rows[1].Overrides!;
        Assert.Equal("Two lines of text", second[MessageBoxArt.EntryText].Text);
        Assert.True(second[MessageBoxArt.EntryText].Wrap);
        Assert.Equal(20.0, second[MessageBoxArt.EntryText].LinePitch);
        Assert.Null(rows[0].Overrides![MessageBoxArt.EntryText].LinePitch);
        var border = second[MessageBoxArt.EntryBorder];
        Assert.Equal(layout.BorderWidth, border.Width!.Value, 9);
        Assert.Equal(layout.Rows[1].Height, border.Height!.Value, 9);
        Assert.Equal(layout.BorderX, border.X, 9);
        Assert.Equal(layout.Rows[1].Y, rows[1].Y, 9);
    }

    [Fact]
    public void The_entry_template_is_the_real_exported_symbol_and_the_movie_registers_no_other()
    {
        var template = Assert.Single(MessageBoxArt.Templates());

        Assert.Equal(MessageBoxArt.EntryTemplate, template.Name);
        Assert.Equal(MessageBoxArt.EntrySymbol, template.Symbol);
        Assert.Null(template.Path);
        Assert.True(template.WithText);
        Assert.Equal(0, template.Frame);
    }

    [Fact]
    public void Clone_overrides_change_the_binding_signature_field_by_field()
    {
        SwfBindings With(SwfCloneSet set)
        {
            var b = new SwfBindings();
            b.Sprites.Add(new SwfSprite("t", "p", 0, 0, 1, Overrides: new Dictionary<string, SwfCloneSet> { [MessageBoxArt.EntryBorder] = set }));
            return b;
        }
        var baseline = With(new SwfCloneSet()).Signature();

        Assert.Equal(baseline, With(new SwfCloneSet()).Signature());
        Assert.NotEqual(baseline, With(new SwfCloneSet(Text: "x")).Signature());
        Assert.NotEqual(baseline, With(new SwfCloneSet(Rgb: 0)).Signature());
        Assert.NotEqual(baseline, With(new SwfCloneSet(Wrap: true)).Signature());
        Assert.NotEqual(baseline, With(new SwfCloneSet(Alpha: 0)).Signature());
        Assert.NotEqual(baseline, With(new SwfCloneSet(Width: 2)).Signature());
        Assert.NotEqual(baseline, With(new SwfCloneSet(Height: 2)).Signature());
        Assert.NotEqual(baseline, With(new SwfCloneSet(X: 3)).Signature());
        Assert.NotEqual(new SwfBindings().Signature(), baseline);
    }

    [Fact]
    public void Selecting_another_row_changes_the_menu_signature_so_the_overrides_reapply()
    {
        var entries = Many(2);
        var layout = MessageBoxArt.Layout(21, entries, 0);

        Assert.NotEqual(MessageBoxArt.Build(layout, "Body", entries, 0, false).Signature(), MessageBoxArt.Build(layout, "Body", entries, 1, false).Signature());
    }

    [Fact]
    public void The_vertical_stretch_changes_the_binding_signature()
    {
        var a = new SwfBindings();
        var b = new SwfBindings();
        a.ScaleY[MessageBoxArt.BackRect] = 1.0;
        b.ScaleY[MessageBoxArt.BackRect] = 1.2;

        Assert.NotEqual(a.Signature(), b.Signature());
    }
}

public sealed class SpinnerArtTests
{
    [Fact]
    public void The_frame_loops_over_the_clip_at_the_movie_rate()
    {
        Assert.Equal(0, SpinnerArt.Frame(0, 30));
        Assert.Equal(0, SpinnerArt.Frame(1.0 / 30 * 0.5, 30));
        Assert.Equal(1, SpinnerArt.Frame(1.0 / 30 + 0.001, 30));
        Assert.Equal(56, SpinnerArt.Frame(56.5 / 30, 30));
        Assert.Equal(0, SpinnerArt.Frame(57.2 / 30, 30));
        Assert.Equal(3, SpinnerArt.Frame(60.5 / 30, 30));
        Assert.Equal(0, SpinnerArt.Frame(5, 0));
        Assert.Equal(0, SpinnerArt.Frame(-1, 30));
    }

    [Fact]
    public void There_is_one_template_per_frame_on_the_clip_path()
    {
        var templates = SpinnerArt.Templates("A/B").ToList();
        Assert.Equal(SpinnerArt.Frames, templates.Count);
        Assert.Equal(Enumerable.Range(0, SpinnerArt.Frames), templates.Select(t => t.Frame));
        Assert.All(templates, t => Assert.Equal("A/B", t.Path));
        Assert.Equal(SpinnerArt.Frames, templates.Select(t => t.Name).Distinct().Count());
    }

    [Fact]
    public void Driving_a_clip_empties_it_and_places_the_frame_template_in_it()
    {
        var b = new SwfBindings();
        SpinnerArt.Drive(b, "A/B", 7);
        Assert.Contains("A/B", b.Hollow);
        var sprite = Assert.Single(b.Sprites);
        Assert.Equal(SpinnerArt.Template(7), sprite.Template);
        Assert.Equal("A/B", sprite.Parent);

        var late = new SwfBindings();
        SpinnerArt.Drive(late, "A/B", 999);
        Assert.Equal(SpinnerArt.Template(SpinnerArt.Frames - 1), Assert.Single(late.Sprites).Template);
    }

    [Fact]
    public void A_clip_is_emptied_only_when_its_frame_template_exists()
    {
        var b = new SwfBindings();
        SpinnerArt.Drive(b, "A/B", 7);
        Assert.Contains("A/B", b.HollowWithTemplate(name => name == SpinnerArt.Template(7)));
        Assert.Empty(b.HollowWithTemplate(_ => false));
        Assert.Empty(b.HollowWithTemplate(name => name == SpinnerArt.Template(0)));
        Assert.Empty(new SwfBindings().HollowWithTemplate(_ => true));
    }

    [Fact]
    public void The_clock_restarts_at_frame_zero_each_time_the_spinner_is_shown()
    {
        var clock = new SpinnerClock();
        Assert.Equal(0, clock.Tick(0.5, true, 30));
        Assert.Equal(15, clock.Tick(0.5, true, 30));
        Assert.Equal(0, clock.Tick(0.5, false, 30));
        Assert.Equal(0, clock.Tick(0.5, true, 30));
        Assert.Equal(15, clock.Tick(0.5, true, 30));
        Assert.Equal(0, new SpinnerClock().Tick(-1, true, 30));
    }

    [Fact]
    public void A_new_frame_or_a_hollow_clip_changes_the_signature()
    {
        string Sign(int? frame)
        {
            var b = new SwfBindings();
            if (frame is { } f)
                SpinnerArt.Drive(b, "A/B", f);
            return b.Signature();
        }
        Assert.NotEqual(Sign(null), Sign(0));
        Assert.NotEqual(Sign(0), Sign(1));
        Assert.Equal(Sign(4), Sign(4));
    }

    [Fact]
    public void The_fade_and_loading_art_drive_the_spinner_only_when_given_a_frame()
    {
        Assert.Empty(FadeArt.Build(1, true).Hollow);
        var fade = FadeArt.Build(1, true, 3);
        Assert.Contains(FadeArt.SpinnerClip, fade.Hollow);
        Assert.Equal(SpinnerArt.Template(3), Assert.Single(fade.Sprites).Template);
        Assert.Empty(FadeArt.Build(0.5, false, 3).Sprites);

        Assert.Empty(LoadingArt.Build("tip", 1, 1).Hollow);
        var loading = LoadingArt.Build("tip", 1, 1, 5);
        Assert.Contains(LoadingArt.Spinner, loading.Hollow);
        Assert.Contains(loading.Sprites, s => s.Template == SpinnerArt.Template(5));
        Assert.Contains(LoadingArt.Spinner, LoadingArt.Build("", 0, 1, 5).Hollow);
    }
}

public class CreditsRollTests
{
    const double Area = 1000.0;

    static CreditsRoll Make(params string[] lines) => new(lines, _ => 24.0, Area);

    [Fact]
    public void Content_moves_seventy_pixels_per_second_regardless_of_step_size()
    {
        var one = Make("A", "B");
        one.Advance(1.0);

        var many = Make("A", "B");
        for (var i = 0; i < 60; i++) many.Advance(1.0 / 60.0);

        Assert.Equal(70.0, one.Position, 6);
        Assert.Equal(70.0, many.Position, 6);
    }

    [Fact]
    public void The_first_line_starts_at_the_bottom_of_the_area_and_is_not_visible_until_it_enters()
    {
        var roll = Make("A", "B");

        Assert.Equal(Area, roll.Lines[0].Top);
        Assert.False(roll.Lines[0].Visible);

        roll.Advance(0.1);

        Assert.Equal(Area - 7.0, roll.Lines[0].Top, 6);
        Assert.True(roll.Lines[0].Visible);
    }

    [Fact]
    public void Opacity_is_full_sixty_pixels_above_the_fade_start_zero_at_it_and_linear_between()
    {
        var roll = Make("A");
        var fadeStart = Area - CreditsRoll.FadeInset;

        Assert.Equal(1.0, roll.OpacityOf(fadeStart - 60), 6);
        Assert.Equal(0.0, roll.OpacityOf(fadeStart), 6);
        Assert.Equal(0.5, roll.OpacityOf(fadeStart - 30), 6);
        Assert.Equal(1.0, roll.OpacityOf(fadeStart - 200), 6);
        Assert.Equal(0.0, roll.OpacityOf(fadeStart + 40), 6);
    }

    [Fact]
    public void A_line_wholly_above_the_top_is_not_visible()
    {
        var roll = Make("A", "B");
        roll.Advance(1060.0 / 70.0);

        Assert.False(roll.Lines[0].Visible);
        Assert.True(roll.Lines[1].Visible);
    }

    [Fact]
    public void Wheel_down_advances_thirty_per_notch_and_wheel_up_rewinds_but_never_past_the_start()
    {
        var roll = Make("A");

        roll.Wheel(-1);
        Assert.Equal(0.0, roll.Position);
        roll.Wheel(1);
        Assert.Equal(30.0, roll.Position);
        roll.Wheel(-1);
        Assert.Equal(0.0, roll.Position);
        roll.Wheel(-5);
        Assert.Equal(0.0, roll.Position);
        roll.Wheel(2, 2.0);
        Assert.Equal(120.0, roll.Position);
    }

    [Fact]
    public void The_roll_ends_when_the_last_line_bottom_reaches_minus_twenty_five_and_stops_advancing()
    {
        var roll = Make("A", "", "B");
        var total = 24.0 + CreditsRoll.BlankHeight + 24.0;
        var endAt = Area + total + 25.0;

        roll.Advance((endAt - 1.0) / 70.0);
        Assert.False(roll.IsFinished);

        roll.Advance(1.0);
        Assert.True(roll.IsFinished);

        var position = roll.Position;
        roll.Advance(5.0);
        Assert.Equal(position, roll.Position);
    }

    [Fact]
    public void Restart_resets_the_position_and_the_finished_state()
    {
        var roll = Make("A");
        roll.Advance(100.0);
        Assert.True(roll.IsFinished);

        roll.Restart();

        Assert.False(roll.IsFinished);
        Assert.Equal(0.0, roll.Position);
    }

    [Fact]
    public void A_blank_line_is_fifteen_pixels_and_is_not_measured()
    {
        var measured = 0;
        var roll = new CreditsRoll(new[] { "A", string.Empty, "B" }, text =>
        {
            measured++;
            return 24.0;
        }, Area);

        Assert.Equal(2, measured);
        Assert.Equal(new[] { 24.0, 15.0, 24.0 }, roll.Lines.Select(line => line.Height).ToArray());
        Assert.Equal(Area + 24.0, roll.Lines[1].Top, 6);
    }

    [Fact]
    public void A_measure_that_returns_nonsense_falls_back_to_the_blank_height()
    {
        var roll = new CreditsRoll(new[] { "A" }, _ => double.NaN, Area);

        Assert.Equal(CreditsRoll.BlankHeight, roll.Lines[0].Height);
    }

    [Fact]
    public void Resizing_keeps_the_scroll_position_in_design_units()
    {
        var roll = Make("A");
        roll.Advance(2.0);

        roll.AreaHeight = 500.0;

        Assert.Equal(140.0, roll.Position, 6);
        Assert.Equal(500.0 - 140.0, roll.Lines[0].Top, 6);
    }

    [Fact]
    public void An_empty_roll_is_finished_at_once()
    {
        Assert.True(Make().IsFinished);
    }

    [Fact]
    public void Non_finite_time_or_wheel_input_is_ignored()
    {
        var roll = Make("A");

        roll.Advance(double.NaN);
        roll.Advance(-1.0);
        roll.Wheel(double.PositiveInfinity);

        Assert.Equal(0.0, roll.Position);
    }
}

public sealed class CreditsArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$BACK\tBack\n"));

    private static (string[] Texts, double[] Heights) Lines(params string[] texts) =>
        (texts, texts.Select(t => CreditsArt.LineHeight(t.Length == 0 ? 0 : 20)).ToArray());

    [Theory]
    [InlineData(0, 10)]
    [InlineData(4, 10)]
    [InlineData(19.5, 19.5)]
    public void A_line_is_at_least_ten_pixels_tall(double measured, double expected) =>
        Assert.Equal(expected, CreditsArt.LineHeight(measured));

    [Theory]
    [InlineData(500, 1)]
    [InlineData(600, 1)]
    [InlineData(630, 0.5)]
    [InlineData(660, 0)]
    [InlineData(700, 0)]
    public void A_line_is_opaque_above_the_fade_band_and_clear_below_it(double bottom, double alpha) =>
        Assert.Equal(alpha, CreditsArt.Alpha(bottom), 6);

    [Fact]
    public void The_fade_band_is_sixty_pixels_ending_ten_above_the_start()
    {
        Assert.Equal(660, CreditsArt.FadeStart);
        Assert.Equal(600, CreditsArt.FadeEnd);
    }

    [Fact]
    public void At_the_start_only_the_logo_is_in_view_because_the_first_text_waits_for_the_logo_to_clear_the_start_line()
    {
        var (texts, heights) = Lines("A", "B");

        var shown = CreditsArt.Visible(texts, heights, 0);

        Assert.Single(shown);
        Assert.True(shown[0].IsLogo);
        Assert.Equal(CreditsArt.StartY, shown[0].Top);
    }

    [Fact]
    public void A_line_appears_once_the_line_before_it_has_scrolled_above_the_start_line()
    {
        var (texts, heights) = Lines("A", "B");
        var offset = -CreditsArt.ContainerY - CreditsArt.LogoHeight - 1;

        var shown = CreditsArt.Visible(texts, heights, offset);

        Assert.Equal(2, shown.Count);
        Assert.Equal("A", shown[1].Text);
        Assert.Equal(CreditsArt.StartY + CreditsArt.LogoHeight + offset, shown[1].Top, 6);
    }

    [Fact]
    public void A_line_is_dropped_once_its_bottom_reaches_the_end_edge()
    {
        var (texts, heights) = Lines("A");
        var offset = CreditsArt.EndY - CreditsArt.ContainerY - CreditsArt.StartY - CreditsArt.LogoHeight - 1;

        var shown = CreditsArt.Visible(texts, heights, offset);

        Assert.DoesNotContain(shown, l => l.IsLogo);
    }

    [Fact]
    public void The_roll_finishes_when_the_last_bottom_reaches_minus_twenty_five_in_menu_space()
    {
        var (_, heights) = Lines("A", "B");
        var end = CreditsArt.EndY - CreditsArt.ContainerY - CreditsArt.StartY - CreditsArt.Total(heights);

        Assert.False(CreditsArt.Finished(heights, end + 1));
        Assert.True(CreditsArt.Finished(heights, end - 1));
    }

    [Fact]
    public void The_logo_is_the_Fallout4logo_template_centred_on_the_stage_in_the_container()
    {
        var (texts, heights) = Lines("A");

        var b = CreditsArt.Build(texts, heights, 0, Words, false);

        var logo = Assert.Single(b.Sprites);
        Assert.Equal(CreditsArt.Logo, logo.Template);
        Assert.Equal(CreditsArt.Container, logo.Parent);
        Assert.Equal(640, logo.X);
        Assert.Equal(CreditsArt.Logo, Assert.Single(CreditsArt.Templates()).Symbol);
        var scrolled = CreditsArt.Build(texts, heights, -(CreditsArt.StartY + 126.75), Words, false);
        var firstLine = Assert.Single(scrolled.Sprites, s => s.Label is not null);
        Assert.Equal(0, firstLine.Y, 6);
    }

    [Fact]
    public void Text_lines_are_centred_sixteen_point_white_over_the_full_stage_width_and_blank_lines_draw_nothing()
    {
        var (texts, heights) = Lines("", "Line");
        var offset = -(CreditsArt.StartY + CreditsArt.LogoHeight);

        var b = CreditsArt.Build(texts, heights, offset, Words, false);

        var text = Assert.Single(b.Sprites, s => s.Label is not null);
        Assert.Equal("Line", text.Label!.Text);
        Assert.Equal(1280, text.Label.Width);
        Assert.Equal(16, text.Label.FontSize);
        Assert.Equal(0xFFFFFFu, text.Label.Rgb);
        Assert.Equal(SwfAlign.Center, text.Label.Align);
        Assert.Equal(CreditsArt.Container, text.Parent);
    }

    [Fact]
    public void The_bar_carries_one_Back_hint_translated_from_the_BACK_key()
    {
        var b = CreditsArt.Build([], [], 0, Words, false);

        var bar = Assert.Single(b.HintBars);
        Assert.Equal(CreditsArt.HintBar, bar.Path);
        var hint = Assert.Single(bar.Hints);
        Assert.Equal(("Esc", "Back"), (hint.Key, hint.Text));
    }

    [Fact]
    public void The_credits_text_drops_the_first_file_line_for_the_logo_strips_markup_and_decodes_entities()
    {
        var bytes = Encoding.UTF8.GetBytes("FALLOUT 4\r\n<font size='20'>GAME &amp; DESIGN</font>\r\n\r\nName\r\n");

        var lines = CreditsArt.Parse(bytes);

        Assert.Equal(["GAME & DESIGN", "", "Name", ""], lines);
    }

    [Fact]
    public void The_games_credits_come_first_then_a_blank_then_our_own_attribution_lines()
    {
        Assert.Equal(["A", "B", "", "Godot MIT"], CreditsArt.Compose(["A", "B"], ["Godot MIT"]));
    }

    [Fact]
    public void Our_own_attribution_lines_show_alone_when_the_games_file_is_missing()
    {
        Assert.Equal(["Godot MIT"], CreditsArt.Compose([], ["Godot MIT"]));
    }

    [Fact]
    public void The_real_credits_image_tags_have_no_height_so_the_exported_bitmap_sizes_from_the_verification_record_apply()
    {
        var bytes = Encoding.UTF8.GetBytes("FALLOUT 4\r\nFIRST\r\n<img src='MiddlewareLogos'>\r\n<img src='CreationEngineLogo'>\r\n<unknown>keep</unknown>\r\nLAST\r\n");

        var heights = CreditsArt.Images(bytes);

        Assert.Equal([0, 104, 100, 0, 0, 0], heights);
        Assert.Equal(CreditsArt.Parse(bytes).Count, heights.Count);
    }

    [Fact]
    public void A_height_attribute_in_the_image_tag_wins_over_the_name_table_and_an_unknown_bare_image_has_none()
    {
        var bytes = Encoding.UTF8.GetBytes("FALLOUT 4\r\n<img src='MiddlewareLogos' height='88.5'>\r\n<img src='Other'>\r\n");

        Assert.Equal([88.5, 0, 0], CreditsArt.Images(bytes));
    }

    [Fact]
    public void An_empty_or_missing_file_gives_no_lines()
    {
        Assert.Empty(CreditsArt.Parse(null));
        Assert.Empty(CreditsArt.Parse([]));
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(60, 60)]
    [InlineData(0, 30)]
    public void The_roll_moves_one_pixel_per_frame_of_the_movie(double frameRate, double pixelsPerSecond) =>
        Assert.Equal(pixelsPerSecond, CreditsArt.Speed(frameRate));
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Books;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public sealed class BookTests
{
    private static readonly SwfTextField Field = new(2, 2, 296, 468.95, 22, 0, "$Page");
    private static readonly BookStyle Base = new("$Page", 22, 0, false);
    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$TAKE\tTake\n$PREV\tPrev\n$NEXT\tNext\n$EXIT\tExit\n"));

    private sealed class Mono : IBookFont
    {
        public double BookFontWidth(BookStyle style, string text) => text.Length * 10;

        public double BookFontHeight(BookStyle style) => style.Size;
    }

    private static BookModel Model(string html, uint x = 0, uint y = 0, bool take = true) =>
        BookModel.Create(new BookContent(html, 0, x, y), null, Field, new Mono(), take);

    private static string Rows(int count) => string.Join("\n", Enumerable.Repeat("x", count));

    private static IReadOnlyList<BookLine> Layout(string html, double width = 104) =>
        BookLayout.Lines(BookText.Parse(html, Base), new Mono(), width);

    [Fact]
    public void Prepare_swaps_quotes_inside_tags_turns_returns_into_spaces_and_pads_a_leading_paragraph()
    {
        Assert.Equal("<font face='a'>say \"hi\" \n", BookText.Prepare("<font face=\"a\">say \"hi\"\r\n", null));
        Assert.Equal(" <p align='center'>x", BookText.Prepare("<p align=\"center\">x", null));
        Assert.Equal("a<p align='left'>", BookText.Prepare("a<p align='left'>", null));
    }

    [Fact]
    public void Parse_keeps_font_bold_and_paragraph_alignment_per_line()
    {
        var lines = BookText.Parse("<p align='center'>Hi</p><font face='$Hand' size='30' color='#FF0000'>Big<b>Bold</b></font><br>tail", Base);
        Assert.Equal([SwfAlign.Center, SwfAlign.Left, SwfAlign.Left], lines.Select(l => l.Align).ToArray());
        Assert.Equal("Hi", lines[0].Runs[0].Text);
        Assert.Equal([new BookStyle("$Hand", 30, 0xFF0000, false), new BookStyle("$Hand", 30, 0xFF0000, true)], lines[1].Runs.Select(r => r.Style).ToArray());
        Assert.Equal(Base, lines[2].Runs[0].Style);
    }

    [Fact]
    public void Parse_ignores_unknown_and_image_tags_and_keeps_an_unclosed_bracket_as_text()
    {
        var lines = BookText.Parse("a<img src='x.png'><Alias=Name>b<i>c</i> < d", Base);
        Assert.Equal("abc < d", string.Concat(lines.Single().Runs.Select(r => r.Text)));
    }

    [Theory]
    [InlineData("a &amp; b", "a & b")]
    [InlineData("1 &lt; 2 <b>&lt;i&gt;</b>", "1 < 2 <i>")]
    public void Parse_decodes_html_entities_in_text_chunks_after_tags_are_split(string html, string text) =>
        Assert.Equal(text, string.Concat(BookText.Parse(html, Base).Single().Runs.Select(r => r.Text)));

    [Fact]
    public void Layout_wraps_on_words_lets_trailing_spaces_hang_and_stacks_line_tops()
    {
        var lines = Layout("aaaa bbbb cccc");
        Assert.Equal(["aaaa bbbb ", "cccc"], lines.Select(l => l.Text).ToArray());
        Assert.Equal([2.0, 24.0], lines.Select(l => l.Top).ToArray());
        Assert.Equal(22, lines[0].Height);
    }

    [Theory]
    [InlineData("<p align='center'>ab</p>", 40)]
    [InlineData("<p align='right'>ab</p>", 80)]
    [InlineData("<p>ab</p>", 0)]
    public void Layout_aligns_a_line_inside_the_text_width(string html, double x) =>
        Assert.Equal(x, Layout(html).Single().Pieces[0].X);

    [Fact]
    public void Paginate_opens_a_page_when_a_line_bottom_reaches_the_break_and_restarts_from_that_line()
    {
        var lines = Layout("1\n2\n3\n4\n5");
        Assert.Equal([new BookPageRange(0, 1), new BookPageRange(2, 3), new BookPageRange(4, -1)], BookLayout.Paginate(lines, 50).ToArray());
    }

    [Fact]
    public void Paginate_drops_the_pagebreak_line_and_keeps_the_endline_minus_one_quirk()
    {
        Assert.Equal([new BookPageRange(0, 0), new BookPageRange(2, -1)], BookLayout.Paginate(Layout("A\n[pagebreak]\nB"), 1000).ToArray());
        Assert.Equal([new BookPageRange(0, -1), new BookPageRange(1, -1)], BookLayout.Paginate(Layout("[pagebreak]\nB"), 1000).ToArray());
    }

    [Fact]
    public void The_model_turns_one_page_at_a_time_and_refuses_a_turn_off_either_end()
    {
        var model = Model("first\n[pagebreak]\nsecond");
        Assert.Equal(["first"], model.PageLines().Select(l => l.Text).ToArray());
        Assert.False(model.CanPrev);
        Assert.False(model.Turn(-1));
        Assert.True(model.Turn(1));
        Assert.Equal(["second"], model.PageLines().Select(l => l.Text).ToArray());
        Assert.True(model.CanPrev);
        Assert.False(model.CanNext);
        Assert.False(model.Turn(1));
        Assert.Equal(1, model.Page);
    }

    [Fact]
    public void A_text_offset_narrows_the_wrap_width_by_x_and_the_page_height_by_y()
    {
        var text = "aaaaaaaaaa bbbbbbbbbb";
        Assert.Single(Model(text).Lines);
        Assert.Equal(2, Model(text, 96).Lines.Count);
        Assert.Equal(1, Model(Rows(8)).Pages.Count);
        Assert.Equal(1, Model(Rows(7), 0, 300).Pages.Count);
        Assert.Equal(2, Model(Rows(8), 0, 300).Pages.Count);
        Assert.Equal(new BookPageRange(7, -1), Model(Rows(8), 0, 300).Pages[1]);
    }

    [Fact]
    public void Build_hides_the_field_and_shows_the_hint_bar_and_draws_one_sprite_per_styled_piece_at_the_field_offset()
    {
        var model = Model("<font face='$Hand'>one </font>two", 8, 6);
        var b = BookArt.Build(model, SwfTranslations.Empty, false);
        Assert.Contains(BookArt.Field, b.Hide);
        Assert.Contains(BookArt.HintBar, b.Show);
        var sprites = b.Sprites;
        Assert.Equal(["one ", "two"], sprites.Select(s => s.Label!.Text).ToArray());
        Assert.All(sprites, s => Assert.Equal(BookArt.Reference, s.Parent));
        Assert.Equal(["$Hand", "$Page"], sprites.Select(s => s.Label!.FontClass).ToArray());
        Assert.Equal([12.0, 52.0], sprites.Select(s => s.X).ToArray());
        Assert.Equal(10.0, sprites[0].Y);
        Assert.NotEqual(b.Signature(), BookArt.Build(Model("<font face='$Other'>one </font>two", 8, 6), SwfTranslations.Empty, false).Signature());
    }

    [Fact]
    public void Hints_keep_the_script_order_and_show_prev_and_next_only_where_a_turn_is_possible()
    {
        var model = Model("a\n[pagebreak]\nb");
        MenuInputAction[] Actions() => BookArt.Hints(model, Words).Select(h => h.Action).ToArray();
        Assert.Equal([MenuInputAction.Accept, MenuInputAction.PageDown, MenuInputAction.Back], Actions());
        model.Turn(1);
        Assert.Equal([MenuInputAction.Accept, MenuInputAction.PageUp, MenuInputAction.Back], Actions());
        Assert.Equal(["Take", "Prev", "Exit"], BookArt.Hints(model, Words).Select(h => h.Label).ToArray());
        Assert.Equal(['A', 'I', 'B'], BookArt.Build(model, Words, true).HintBars.Single().Hints.Select(h => h.Glyph).ToArray());
        Assert.Equal(['A', 'N', 'B'], BookArt.Build(Model("a\n[pagebreak]\nb"), Words, true).HintBars.Single().Hints.Select(h => h.Glyph).ToArray());
        Assert.Equal([MenuInputAction.Back], BookArt.Hints(Model("a", take: false), Words).Select(h => h.Action).ToArray());
    }

    [Theory]
    [InlineData(MenuInputAction.Accept, "E")]
    [InlineData(MenuInputAction.PageUp, "Left")]
    [InlineData(MenuInputAction.PageDown, "Right")]
    [InlineData(MenuInputAction.Back, "TAB")]
    public void The_hint_keys_are_the_script_keys(MenuInputAction action, string label) =>
        Assert.Equal(label, MenuInputBindings.PrimaryLabel(action, MenuDevice.Keyboard, BookArt.KeyOverrides));

    [Fact]
    public void Left_right_keys_wheel_and_half_page_clicks_turn_pages_without_stealing_hint_bar_clicks()
    {
        var driver = new MenuInputDriver { KeyOverrides = BookArt.KeyOverrides };
        Assert.Equal([MenuInputAction.PageUp], driver.Handle(MenuInputEvent.FromKey(MenuKey.Left, true)));
        driver.Handle(MenuInputEvent.FromKey(MenuKey.Left, false));
        Assert.Equal([MenuInputAction.PageDown], driver.Handle(MenuInputEvent.FromKey(MenuKey.Right, true)));

        Assert.Equal(-1, BookArt.WheelTurnDelta(true, false));
        Assert.Equal(1, BookArt.WheelTurnDelta(false, true));
        Assert.Equal(0, BookArt.WheelTurnDelta(false, false));

        Assert.Equal(-1, BookArt.ClickTurnDelta(300, 360, 1280, 720, 650));
        Assert.Equal(1, BookArt.ClickTurnDelta(900, 360, 1280, 720, 650));
        Assert.Equal(0, BookArt.ClickTurnDelta(640, 660, 1280, 720, 650));
        Assert.Equal(0, BookArt.ClickTurnDelta(640, 650, 1280, 720));
        Assert.Equal(0, BookArt.ClickTurnDelta(10, 10, 0, 720));
    }

    private static Radicle.Interop.BookRecord Book(Radicle.Interop.Native.NameKind kind, string? text, uint id = 0, byte? flags = null, uint x = 0, uint y = 0, Radicle.Interop.FormKey? art = null) =>
        new(new Radicle.Interop.FormKey("Fallout4.esm", 1), default, new Radicle.Interop.UiText(kind, text, id), default, null, null, flags, 0, null, x, y, null, art, null, null, null, null, null);

    [Fact]
    public void From_reads_plain_and_localized_text_and_the_dnam_fields()
    {
        var plain = BookRecords.From(Book(Radicle.Interop.Native.NameKind.Inline, "it’s", flags: 4, x: 15, y: 75), _ => null);
        Assert.Equal(new BookContent("it’s", 4, 15, 75), plain);
        Assert.False(plain.OpensMenu);
        var localized = BookRecords.From(Book(Radicle.Interop.Native.NameKind.StringId, null, 7), id => id == 7 ? new byte[] { 0x92 } : null);
        Assert.Equal(new BookContent("’", 0, 0, 0), localized);
        Assert.True(localized.OpensMenu);
        var fimd = new Radicle.Interop.FormKey("Fallout4.esm", 0x1234);
        var mag = BookRecords.From(
            new Radicle.Interop.BookRecord(new Radicle.Interop.FormKey("Fallout4.esm", 2), default, default, default, null, null, 0, 0, null, 0, 0, null, null, fimd, null, null, null, null),
            _ => null);
        Assert.Equal("001234:Fallout4.esm", mag.FeaturedItemMessage);
    }

    [Fact]
    public void From_refuses_a_malformed_description()
    {
        Assert.Throws<InvalidDataException>(() => BookRecords.From(Book(Radicle.Interop.Native.NameKind.Malformed, null), _ => null));
    }

    [Fact]
    public void From_reads_the_inventory_model_through_the_art_link()
    {
        Radicle.Interop.FormKey? asked = null;
        var art = new Radicle.Interop.FormKey("Fallout4.esm", 42);
        var content = BookRecords.From(Book(Radicle.Interop.Native.NameKind.Absent, null, art: art), _ => null, key =>
        {
            asked = key;
            return "Interface\\Newspaper\\Note.nif";
        });
        Assert.Equal(art, asked);
        Assert.Equal("Interface\\Newspaper\\Note.nif", content.Model);
        Assert.Equal("Meshes/Interface/Newspaper/Note.nif", BookRecords.ModelPath(content));
        Assert.Equal("Meshes/Props/Page.nif", BookRecords.ModelPath(new BookContent("", 0, 0, 0, "meshes\\Props\\Page.nif")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_book_without_a_resolvable_model_uses_the_vanilla_note_model(bool hasLink, bool emptyModel)
    {
        var content = BookRecords.From(Book(Radicle.Interop.Native.NameKind.Absent, null, art: hasLink ? new Radicle.Interop.FormKey("Fallout4.esm", 42) : null), _ => null, _ => emptyModel ? "" : null);
        Assert.Equal("", content.Model);
        Assert.Equal("Meshes/Note01/Note01.nif", BookRecords.ModelPath(content));
    }

    private sealed class Inner : IActivationHandler
    {
        public int Calls;

        public bool HandlesTarget(ActivationTarget target) => true;

        public ActivationResult ActivateTarget(ActivationTarget target)
        {
            Calls++;
            return new ActivationResult(ActivationStatus.Handled, "took");
        }
    }

    private sealed class Source(BookContent? content) : IBookSource
    {
        public BookContent? Read(string baseKey) => content;
    }

    private sealed class Host(bool shows) : IBookHost
    {
        public BookRequest? Shown;

        public bool Show(BookRequest request)
        {
            Shown = request;
            return shows;
        }
    }

    private static ActivationTarget Target(string type) => new("ref", "base", type, new HashSet<string>());

    [Fact]
    public void A_book_opens_the_menu_and_is_taken_only_when_the_reader_chooses_take()
    {
        var inner = new Inner();
        var host = new Host(true);
        var result = new BookActivation(inner, new Source(new BookContent("x", 0, 0, 0)), host).ActivateTarget(Target("Book") with { Handle = inner });
        Assert.Equal(ActivationStatus.Handled, result.Status);
        Assert.Equal(0, inner.Calls);
        Assert.Same(inner, host.Shown!.Handle);
        Assert.Equal("ref", host.Shown!.RefKey);
        Assert.Equal(ActivationStatus.Handled, host.Shown.Take().Status);
        Assert.Equal(1, inner.Calls);
    }

    [Theory]
    [InlineData("Misc", 0, true)]
    [InlineData("Book", 4, true)]
    [InlineData("Book", 0, false)]
    public void Anything_that_cannot_open_the_menu_is_taken_directly(string type, byte flags, bool hostShows)
    {
        var inner = new Inner();
        var host = new Host(hostShows);
        var result = new BookActivation(inner, new Source(new BookContent("x", flags, 0, 0)), host).ActivateTarget(Target(type));
        Assert.Equal("took", result.Detail);
        Assert.Equal(1, inner.Calls);
        Assert.Equal(type == "Book" && flags == 0, host.Shown is not null);
    }

    [Fact]
    public void An_unreadable_book_record_is_taken_directly()
    {
        var inner = new Inner();
        var activation = new BookActivation(inner, new Source(null), new Host(true));
        Assert.True(activation.HandlesTarget(Target("Book")));
        activation.ActivateTarget(Target("Book"));
        Assert.Equal(1, inner.Calls);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.UI.Own;
using Xunit;


public sealed class GardenMessageTextTests
{
    [Theory]
    [InlineData("Hello", "Hello")]
    [InlineData("one<br>two", "one\ntwo")]
    [InlineData("one<br/>two", "one\ntwo")]
    [InlineData("one<br />two", "one\ntwo")]
    [InlineData("A<p>B</p>C", "A\n\nB\n\nC")]
    [InlineData("<b>bold</b> and <i>italic</i>", "bold and italic")]
    [InlineData("<font color='#ff0000'>red</font>", "red")]
    [InlineData("<font size=24>big</font>", "big")]
    [InlineData("<span class=\"x\">kept</span>", "<span class=\"x\">kept</span>")]
    [InlineData("a &amp; b", "a & b")]
    [InlineData("&lt;b&gt;", "<b>")]
    [InlineData("line1\r\nline2\rline3", "line1\nline2\nline3")]
    [InlineData("5 < 6 and 7 > 3", "5 < 6 and 7 > 3")]
    public void ToPlainTextFlattensTheSupportedMarkup(string input, string expected) =>
        Assert.Equal(expected, GardenMessageText.ToPlainText(input));
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public sealed class ItemIconMapTests
{
    private static ItemIconId Of(string signature, params ItemIconId[] marks) =>
        ItemIconMap.Of(signature, marks.ToHashSet());

    [Fact]
    public void The_enum_has_one_value_per_icon_frame_one_based_from_none_to_unknown()
    {
        var values = Enum.GetValues<ItemIconId>().Select(v => (int)v).Order().ToArray();

        Assert.Equal(FavoritesArt.IconFrames, values.Length);
        Assert.Equal(Enumerable.Range(1, FavoritesArt.IconFrames), values);
        Assert.Equal(0x1, (int)ItemIconId.None);
        Assert.Equal(0x3B, (int)ItemIconId.Unknown);
    }

    [Fact]
    public void A_favourite_entry_with_no_icon_type_stays_on_the_blank_none_frame()
    {
        var entry = new FavoriteEntry("Item");

        Assert.Equal((int)ItemIconId.None, entry.FavIconType);
        Assert.Equal(0, FavoritesArt.IconFrame(entry));
    }

    [Theory]
    [InlineData("AMMO", ItemIconId.Ammo)]
    [InlineData("BOOK", ItemIconId.Book)]
    [InlineData("ARMO", ItemIconId.Armor)]
    [InlineData("ALCH", ItemIconId.Chems)]
    [InlineData("WEAP", ItemIconId.BasicPistol)]
    [InlineData("PGRE", ItemIconId.ThrownWeapon)]
    [InlineData("MISC", ItemIconId.Unknown)]
    [InlineData("NPC_", ItemIconId.Unknown)]
    public void A_form_with_no_marks_maps_by_its_signature_alone_to_the_engine_default(string signature, ItemIconId expected) =>
        Assert.Equal(expected, Of(signature));

    [Theory]
    [InlineData(ItemIconId.Gloves)]
    [InlineData(ItemIconId.Helmet)]
    [InlineData(ItemIconId.Clothes)]
    public void An_armor_keyword_picks_its_icon(ItemIconId role) =>
        Assert.Equal(role, Of("ARMO", role));

    [Fact]
    public void Gloves_win_over_helmet_over_clothes() =>
        Assert.Equal(ItemIconId.Gloves, Of("ARMO", ItemIconId.Clothes, ItemIconId.Helmet, ItemIconId.Gloves));

    [Theory]
    [InlineData(ItemIconId.Stimpak)]
    [InlineData(ItemIconId.StealthBoy)]
    [InlineData(ItemIconId.Chems)]
    [InlineData(ItemIconId.Alcohol)]
    [InlineData(ItemIconId.Food)]
    [InlineData(ItemIconId.SurgeryKit)]
    [InlineData(ItemIconId.Disease)]
    [InlineData(ItemIconId.Hunger)]
    [InlineData(ItemIconId.Sleep)]
    [InlineData(ItemIconId.Thirst)]
    [InlineData(ItemIconId.Adrenaline)]
    public void An_aid_keyword_picks_its_icon(ItemIconId role) =>
        Assert.Equal(role, Of("ALCH", role));

    [Fact]
    public void An_aid_checks_the_form_roles_before_the_keyword_roles() =>
        Assert.Equal(ItemIconId.Stimpak, Of("ALCH", ItemIconId.Chems, ItemIconId.Stimpak));

    [Fact]
    public void A_misc_item_is_a_repair_kit_only_with_the_repair_kit_keyword()
    {
        Assert.Equal(ItemIconId.RepairKit, Of("MISC", ItemIconId.RepairKit));
        Assert.Equal(ItemIconId.Unknown, Of("MISC", ItemIconId.Chems));
    }

    [Fact]
    public void A_weapon_keyword_picks_its_icon()
    {
        foreach (var role in new[]
        {
            ItemIconId.MissileLauncher, ItemIconId.Fatman, ItemIconId.Minigun, ItemIconId.GatlingLaser, ItemIconId.Cryolator,
            ItemIconId.Flamer, ItemIconId.FlareGun, ItemIconId.GammaGun, ItemIconId.JunkJet, ItemIconId.RailwayRifle,
            ItemIconId.Syringer, ItemIconId.Broadsider, ItemIconId.AlienBlaster, ItemIconId.Ripper, ItemIconId.Shishkebab,
            ItemIconId.BottlecapMine, ItemIconId.CryoGrenade, ItemIconId.CryoMine, ItemIconId.PulseGrenade, ItemIconId.PulseMine,
            ItemIconId.PlasmaGrenade, ItemIconId.PlasmaMine, ItemIconId.Molotov, ItemIconId.NukaGrenade, ItemIconId.Shotgun,
            ItemIconId.AssaultRifle, ItemIconId.GaussRifle, ItemIconId.LaserMusket, ItemIconId.OneHandMelee, ItemIconId.TwoHandMelee,
            ItemIconId.HandToHand, ItemIconId.BasicPistol, ItemIconId.BasicRifle, ItemIconId.ExplosiveMine, ItemIconId.ThrownWeapon,
            ItemIconId.LaserPistol, ItemIconId.PlasmaPistol
        })
            Assert.Equal(role, Of("WEAP", role));
    }

    [Fact]
    public void Laser_and_plasma_weapons_become_rifles_with_the_rifle_keyword()
    {
        Assert.Equal(ItemIconId.LaserRifle, Of("WEAP", ItemIconId.LaserPistol, ItemIconId.BasicRifle));
        Assert.Equal(ItemIconId.PlasmaRifle, Of("WEAP", ItemIconId.PlasmaPistol, ItemIconId.BasicRifle));
        Assert.Equal(ItemIconId.LaserPistol, Of("WEAP", ItemIconId.LaserPistol));
        Assert.Equal(ItemIconId.PlasmaPistol, Of("WEAP", ItemIconId.PlasmaPistol));
    }

    [Fact]
    public void A_specific_weapon_kind_wins_over_the_generic_kinds()
    {
        Assert.Equal(ItemIconId.Minigun, Of("WEAP", ItemIconId.BasicRifle, ItemIconId.Minigun));
        Assert.Equal(ItemIconId.PlasmaMine, Of("WEAP", ItemIconId.ExplosiveMine, ItemIconId.PlasmaMine));
        Assert.Equal(ItemIconId.ExplosiveMine, Of("WEAP", ItemIconId.ThrownWeapon, ItemIconId.ExplosiveMine));
        Assert.Equal(ItemIconId.BasicPistol, Of("WEAP", ItemIconId.BasicRifle, ItemIconId.BasicPistol));
    }

    [Fact]
    public void A_weapon_with_only_unrelated_marks_defaults_to_the_basic_pistol() =>
        Assert.Equal(ItemIconId.BasicPistol, Of("WEAP", ItemIconId.Chems));

    [Fact]
    public void Every_icon_except_none_is_reachable()
    {
        var reached = new HashSet<ItemIconId>
        {
            Of("NPC_"),
            Of("PGRE"),
            Of("WEAP", ItemIconId.LaserPistol, ItemIconId.BasicRifle),
            Of("WEAP", ItemIconId.PlasmaPistol, ItemIconId.BasicRifle),
        };
        foreach (var role in Enum.GetValues<ItemIconId>())
            foreach (var signature in new[] { "WEAP", "ARMO", "ALCH", "MISC", "BOOK", "AMMO" })
                reached.Add(Of(signature, role));

        Assert.Equal(Enum.GetValues<ItemIconId>().Where(v => v != ItemIconId.None).Order(), reached.Order());
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Lists;
using Xunit;


public class MenuListTests
{
    sealed record Row(string Id, string Name, string Category, double Weight);

    static readonly Row[] Rows =
    {
        new("a", "Alpha Rifle", "Guns", 4),
        new("b", "Bravo Pistol", "Guns", 2),
        new("c", "Charlie Hat", "Apparel", 1),
        new("d", "Delta Rifle", "Guns", 5),
        new("e", "Echo Vest", "Apparel", 3),
    };

    static readonly SortKey<Row> ByWeight = SortKey<Row>.By("Weight", r => r.Weight);
    static readonly SortKey<Row> ByCategory = SortKey<Row>.By("Category", r => r.Category);

    static MenuList<Row> Make(IFavouriteStore? store = null) =>
        new MenuList<Row>(Rows, r => r.Id, r => r.Name, r => r.Category, store);

    static string[] Ids(MenuList<Row> list) => list.Visible.Select(r => r.Id).ToArray();

    [Fact]
    public void Selection_follows_its_item_when_the_list_is_resorted_not_the_row_index()
    {
        var list = Make();
        list.Move(CursorMove.Down);
        list.Move(CursorMove.Down);
        Assert.Equal("c", list.Current?.Id);

        list.SetSort(ByWeight);

        Assert.Equal(0, list.CursorIndex);
        Assert.Equal("c", list.Current?.Id);
    }

    [Fact]
    public void Selection_falls_back_to_the_nearest_row_when_its_item_is_filtered_out()
    {
        var list = Make();
        list.Move(CursorMove.Down);
        list.Move(CursorMove.Down);
        list.Move(CursorMove.Down);
        Assert.Equal("d", list.Current?.Id);

        list.SetCategory("Apparel");

        Assert.Equal(new[] { "c", "e" }, Ids(list));
        Assert.Equal(1, list.CursorIndex);
        Assert.Equal("e", list.Current?.Id);
    }

    [Fact]
    public void Favourites_added_and_removed_round_trip_through_the_store()
    {
        var store = new InMemoryFavouriteStore();
        var first = Make(store);
        first.Move(CursorMove.Down);
        Assert.True(first.ToggleFavouriteCurrent());

        var reloaded = Make(store);
        Assert.True(reloaded.IsFavourite(Rows[1]));
        Assert.False(reloaded.IsFavourite(Rows[0]));

        reloaded.Move(CursorMove.Down);
        Assert.False(reloaded.ToggleFavouriteCurrent());
        Assert.False(Make(store).IsFavourite(Rows[1]));
    }

    [Fact]
    public void Search_splits_on_whitespace_and_matches_every_token_case_insensitively()
    {
        var list = Make();

        list.SetSearch("  RIFLE   alp ");
        Assert.Equal(new[] { "a" }, Ids(list));

        list.SetSearch("ifl");
        Assert.Equal(new[] { "a", "d" }, Ids(list));

        list.SetSearch("   ");
        Assert.Equal(new[] { "a", "b", "c", "d", "e" }, Ids(list));
    }

    [Fact]
    public void Up_and_down_clamp_at_the_ends_by_default_and_wrap_only_when_asked()
    {
        var clamped = Make();
        clamped.Move(CursorMove.Up);
        Assert.Equal(0, clamped.CursorIndex);
        clamped.Move(CursorMove.End);
        clamped.Move(CursorMove.Down);
        Assert.Equal(4, clamped.CursorIndex);

        var wrapping = Make();
        wrapping.Wrap = true;
        wrapping.Move(CursorMove.Up);
        Assert.Equal(4, wrapping.CursorIndex);
        wrapping.Move(CursorMove.Down);
        Assert.Equal(0, wrapping.CursorIndex);
    }

    [Fact]
    public void Descending_sort_keeps_source_order_for_equal_keys_instead_of_reversing_ties()
    {
        var list = Make();

        list.SetSort(ByCategory);
        Assert.Equal(new[] { "c", "e", "a", "b", "d" }, Ids(list));

        list.SetSort(ByCategory, descending: true);
        Assert.Equal(new[] { "a", "b", "d", "c", "e" }, Ids(list));
    }

    [Fact]
    public void Next_category_jumps_to_the_first_row_of_the_next_group_and_stops_without_wrap()
    {
        var list = Make();
        list.SetSort(ByCategory);
        list.Move(CursorMove.Home);
        Assert.Equal("c", list.Current?.Id);

        list.Move(CursorMove.NextCategory);
        Assert.Equal("a", list.Current?.Id);

        list.Move(CursorMove.NextCategory);
        Assert.Equal("a", list.Current?.Id);

        list.Wrap = true;
        list.Move(CursorMove.NextCategory);
        Assert.Equal("c", list.Current?.Id);
    }

    [Fact]
    public void Favourites_only_filter_is_anded_with_the_search_instead_of_replacing_it()
    {
        var list = Make();
        list.ToggleFavouriteCurrent();
        list.Move(CursorMove.End);
        list.ToggleFavouriteCurrent();

        list.SetFavouritesOnly(true);
        Assert.Equal(new[] { "a", "e" }, Ids(list));

        list.SetSearch("rifle");
        Assert.Equal(new[] { "a" }, Ids(list));
    }

    [Fact]
    public void Mouse_selection_moves_the_same_cursor_the_keyboard_uses()
    {
        var list = Make();

        Assert.True(list.SelectVisible(3));
        Assert.Equal("d", list.Current?.Id);

        list.Move(CursorMove.Up);
        Assert.Equal("c", list.Current?.Id);

        Assert.False(list.SelectVisible(9));
        Assert.Equal("c", list.Current?.Id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_page_size_below_one_is_clamped_so_paging_still_moves(int pageSize)
    {
        var list = Make();
        list.PageSize = pageSize;
        Assert.Equal(1, list.PageSize);

        list.Move(CursorMove.PageDown);
        Assert.Equal(1, list.CursorIndex);
        list.Move(CursorMove.PageDown);
        Assert.Equal(2, list.CursorIndex);
        list.Move(CursorMove.PageUp);
        Assert.Equal(1, list.CursorIndex);
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public sealed class SleepWaitArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(
        Encoding.UTF8.GetBytes("$SleepPrompt\tSleep for\n$WaitPrompt\tWait for\n$hour.\thour\n$hours.\thours\n$OK\tOK\n$CANCEL\tCancel\n"));

    private sealed class Metrics(double function, double hours) : ISwfMetrics
    {
        public bool Origin(string path, out double x, out double y)
        {
            x = y = 0;
            return true;
        }

        public bool TextSpan(string path, string text, out double left, out double right)
        {
            left = 100;
            right = left + (path == SleepWaitArt.FunctionField ? function : hours);
            return true;
        }
    }

    private static WaitDurationModel Model(WaitMode mode = WaitMode.Wait, int hours = 8)
    {
        var model = new WaitDurationModel(new GameClock(3, 19 * 60 + 5), mode);
        model.SetHours(hours);
        return model;
    }

    [Fact]
    public void The_prompt_is_the_sleep_or_wait_key_and_the_value_is_the_bare_hour_count()
    {
        var sleep = SleepWaitArt.Build(Model(WaitMode.Sleep, 8), Words, null, 8, false);
        var wait = SleepWaitArt.Build(Model(WaitMode.Wait, 8), Words, null, 8, false);

        Assert.Equal("Sleep for", sleep.Text[SleepWaitArt.FunctionField]);
        Assert.Equal("Wait for", wait.Text[SleepWaitArt.FunctionField]);
        Assert.Equal("8", wait.Text[SleepWaitArt.ValueField]);
    }

    [Theory]
    [InlineData(1, "hour")]
    [InlineData(2, "hours")]
    [InlineData(24, "hours")]
    public void The_unit_label_is_singular_only_for_one_hour(int hours, string label) =>
        Assert.Equal(label, SleepWaitArt.Build(Model(WaitMode.Wait, hours), Words, null, hours, false).Text[SleepWaitArt.HoursField]);

    [Fact]
    public void The_current_time_field_shows_the_clock_now()
    {
        var b = SleepWaitArt.Build(Model(), Words, null, 8, false);

        Assert.Equal("7:05 PM", b.Text[SleepWaitArt.TimeField]);
        Assert.Equal("12:00 AM", SleepWaitArt.Build(new WaitDurationModel(new GameClock(0, 0), WaitMode.Wait), Words, null, 1, false).Text[SleepWaitArt.TimeField]);
        Assert.Equal("12:00 PM", SleepWaitArt.Build(new WaitDurationModel(new GameClock(0, 12 * 60), WaitMode.Wait), Words, null, 1, false).Text[SleepWaitArt.TimeField]);
        Assert.Equal("9:30 AM", SleepWaitArt.Build(new WaitDurationModel(new GameClock(0, 9 * 60 + 30), WaitMode.Wait), Words, null, 1, false).Text[SleepWaitArt.TimeField]);
    }

    [Fact]
    public void Arrows_dim_at_min_and_max_hour_bounds_and_stay_full_in_range()
    {
        var min = SleepWaitArt.Build(Model(WaitMode.Wait, 1), Words, null, 1, false);
        Assert.Equal(0.25, min.Alpha[SleepWaitArt.DownArrow]);
        Assert.Equal(1.0, min.Alpha[SleepWaitArt.UpArrow]);

        var mid = SleepWaitArt.Build(Model(WaitMode.Wait, 8), Words, null, 8, false);
        Assert.Equal(1.0, mid.Alpha[SleepWaitArt.DownArrow]);
        Assert.Equal(1.0, mid.Alpha[SleepWaitArt.UpArrow]);

        var max = SleepWaitArt.Build(Model(WaitMode.Wait, 24), Words, null, 24, false);
        Assert.Equal(1.0, max.Alpha[SleepWaitArt.DownArrow]);
        Assert.Equal(0.25, max.Alpha[SleepWaitArt.UpArrow]);
    }

    [Fact]
    public void Without_metrics_nothing_is_moved()
    {
        Assert.Empty(SleepWaitArt.Build(Model(), Words, null, 8, false).Place);
    }

    [Fact]
    public void The_group_is_centred_on_the_1280_stage_with_the_value_box_after_the_prompt_text()
    {
        var at = SleepWaitArt.Centre(200, 60);

        Assert.Equal((1280.0 - 200 - 60 - 38) / 2 + 200, at.ValueX);
        Assert.Equal(at.ValueX - SleepWaitArt.FunctionWidth, at.FunctionX);
        Assert.Equal(at.ValueX + SleepWaitArt.ValueWidth, at.HoursX);
        Assert.Equal(at.ValueX + SleepWaitArt.ValueWidth / 2, at.ArrowX);
    }

    [Fact]
    public void Placement_is_the_distance_from_the_authored_position_and_both_arrows_share_one_centre()
    {
        var b = SleepWaitArt.Build(Model(), Words, new Metrics(200, 60), 8, false);
        var at = SleepWaitArt.Centre(200, 60);

        Assert.Equal(at.ValueX - SleepWaitArt.ValueX, b.Place[SleepWaitArt.ValueField].Tx, 6);
        Assert.Equal(at.FunctionX - SleepWaitArt.FunctionX, b.Place[SleepWaitArt.FunctionField].Tx, 6);
        Assert.Equal(at.HoursX - SleepWaitArt.HoursX, b.Place[SleepWaitArt.HoursField].Tx, 6);
        Assert.Equal(at.ArrowX, SleepWaitArt.UpArrowX + b.Place[SleepWaitArt.UpArrow].Tx, 6);
        Assert.Equal(at.ArrowX, SleepWaitArt.DownArrowX + b.Place[SleepWaitArt.DownArrow].Tx, 6);
    }

    private sealed class TextMetrics : ISwfMetrics
    {
        public bool Origin(string path, out double x, out double y)
        {
            x = y = 0;
            return true;
        }

        public bool TextSpan(string path, string text, out double left, out double right)
        {
            left = 0;
            right = text.Length * 10;
            return true;
        }
    }

    [Fact]
    public void The_layout_is_measured_from_the_hours_label_at_open_not_the_current_hours()
    {
        var model = Model(WaitMode.Wait, 2);
        var fromOne = SleepWaitArt.Build(model, Words, new TextMetrics(), 1, false);
        var fromTwo = SleepWaitArt.Build(model, Words, new TextMetrics(), 2, false);
        var width = new TextMetrics();

        Assert.NotEqual(fromOne.Place[SleepWaitArt.ValueField].Tx, fromTwo.Place[SleepWaitArt.ValueField].Tx);
        Assert.True(SleepWaitArt.Centred(width, WaitMode.Wait, 1, Words, out var one));
        Assert.Equal(SleepWaitArt.Centre("Wait for".Length * 10, "hour".Length * 10), one);
    }

    [Fact]
    public void The_hint_bar_is_OK_on_Enter_and_Cancel_on_Tab_for_keyboard_and_A_and_B_for_a_pad()
    {
        var keys = SleepWaitArt.Build(Model(), Words, null, 8, false).HintBars.Single();
        var pad = SleepWaitArt.Build(Model(), Words, null, 8, true).HintBars.Single();

        Assert.Equal(SleepWaitArt.HintBar, keys.Path);
        Assert.Equal([("Enter", "OK"), ("Tab", "Cancel")], keys.Hints.Select(h => (h.Key, h.Text)));
        Assert.All(keys.Hints, h => Assert.Equal(SwfHintBars.NoGlyph, h.Glyph));
        Assert.Equal(['A', 'B'], pad.Hints.Select(h => h.Glyph));
        Assert.Equal(["OK", "Cancel"], pad.Hints.Select(h => h.Text));
    }

    [Fact]
    public void The_bar_is_shown_without_its_brackets_because_the_real_menu_turns_them_off()
    {
        var b = SleepWaitArt.Build(Model(), Words, null, 8, false);

        Assert.Contains(SleepWaitArt.HintBar, b.Show);
        Assert.DoesNotContain(SleepWaitArt.HintBar, b.Hide);
        Assert.DoesNotContain(SleepWaitArt.HintBar + "/" + SwfHintBars.LeftBracket, b.Show);
        Assert.Contains(SleepWaitArt.HintBar + "/" + SwfHintBars.LeftBracket, b.Hide);
        Assert.Contains(SleepWaitArt.HintBar + "/" + SwfHintBars.RightBracket, b.Hide);
    }

    [Fact]
    public void The_stepping_range_matches_the_real_menu_one_to_twenty_four_with_trigger_steps_of_five()
    {
        var model = Model(WaitMode.Wait, 1);

        Assert.Equal(1, model.MinHours);
        Assert.Equal(24, model.MaxHours);
        Assert.Equal(5, SleepWaitArt.TriggerHours);
        Assert.True(model.Adjust(SleepWaitArt.TriggerHours));
        Assert.Equal(6, model.Hours);
        Assert.True(model.Adjust(-SleepWaitArt.TriggerHours));
        Assert.Equal(1, model.Hours);
        Assert.False(model.Adjust(-SleepWaitArt.TriggerHours));
    }

    [Fact]
    public void The_arrow_hit_shape_is_the_HeaderArrow_symbol_bounds_from_the_vault_sleep_wait_art_svg_centred_vertically_on_the_origin_and_the_arrow_x_values_match_the_xfl_symbol_26_tx_630_and_650_55()
    {
        const double upMatrixC = 1.142120361328125;
        var middle = SleepWaitArt.ArrowTop + SleepWaitArt.ArrowHeight / 2;

        Assert.Equal(8.75, SleepWaitArt.ArrowWidth);
        Assert.Equal(17.5, SleepWaitArt.ArrowHeight);
        Assert.Equal(-8.75, SleepWaitArt.ArrowTop);
        Assert.Equal(0, middle);
        Assert.Equal(SleepWaitArt.UpArrowX, 630 + upMatrixC * middle, 6);
        Assert.InRange(SleepWaitArt.DownArrowX, 650.55 - 0.1, 650.55 + 0.1);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Dialogs;
using Xunit;


public class WaitPresetTests
{
    static GameClock At(int day, int hour, int minute = 0) => new(day, hour * 60 + minute);

    [Fact]
    public void A_fixed_preset_keeps_its_label_and_hours_and_has_no_target_hour()
    {
        var preset = WaitPreset.ForHours("Two", 2);

        Assert.Equal("Two", preset.Label);
        Assert.Equal(2, preset.Hours);
        Assert.Null(preset.UntilHour);
    }

    [Fact]
    public void An_until_preset_keeps_its_target_hour_and_has_zero_fixed_hours()
    {
        var preset = WaitPreset.Until("Noon", 12);

        Assert.Equal("Noon", preset.Label);
        Assert.Equal(0, preset.Hours);
        Assert.Equal(12, preset.UntilHour);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_fixed_preset_needs_at_least_one_hour(int hours)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WaitPreset.ForHours("Bad", hours));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(24)]
    public void An_until_preset_needs_an_hour_of_day_from_zero_to_twenty_three(int hour)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WaitPreset.Until("Bad", hour));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(23)]
    public void The_first_and_last_hours_of_the_day_are_valid_until_targets(int hour)
    {
        Assert.Equal(hour, WaitPreset.Until("Edge", hour).UntilHour);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_preset_needs_a_visible_label(string label)
    {
        Assert.Throws<ArgumentException>(() => WaitPreset.ForHours(label, 1));
        Assert.Throws<ArgumentException>(() => WaitPreset.Until(label, 1));
        Assert.Throws<ArgumentNullException>(() => WaitPreset.ForHours(null!, 1));
    }

    [Fact]
    public void The_default_presets_are_four_fixed_waits_then_morning_and_evening()
    {
        var presets = WaitOptions.DefaultPresets;

        Assert.Equal(
            new[] { "1 hour", "3 hours", "6 hours", "12 hours", "Until morning", "Until evening" },
            presets.Select(p => p.Label));
        Assert.Equal(new[] { 1, 3, 6, 12, 0, 0 }, presets.Select(p => p.Hours));
        Assert.Equal(new int?[] { null, null, null, null, 6, 18 }, presets.Select(p => p.UntilHour));
    }

    [Fact]
    public void Default_options_are_one_to_twenty_four_hours_in_steps_of_one_starting_at_one()
    {
        var options = new WaitOptions();

        Assert.Equal(1, options.MinHours);
        Assert.Equal(24, options.MaxHours);
        Assert.Equal(1, options.Step);
        Assert.Equal(1, options.DefaultHours);
        Assert.Empty(options.Blocks);
        Assert.Same(WaitOptions.DefaultPresets, options.Presets);
    }

    [Fact]
    public void Until_presets_count_whole_hours_from_the_current_minute_with_a_full_day_for_the_same_hour()
    {
        var model = new WaitDurationModel(At(0, 17, 30));
        int morning = model.Presets.ToList().FindIndex(p => p.Label == "Until morning");
        int evening = model.Presets.ToList().FindIndex(p => p.Label == "Until evening");

        Assert.Equal(13, model.ResolvePreset(morning));
        Assert.Equal(1, model.ResolvePreset(evening));

        model.UpdateNow(At(0, 18));
        Assert.Equal(24, model.ResolvePreset(evening));

        model.UpdateNow(At(0, 18, 1));
        Assert.Equal(24, model.ResolvePreset(evening));

        model.UpdateNow(At(0, 19));
        Assert.Equal(23, model.ResolvePreset(evening));
    }

    [Fact]
    public void Applying_the_current_value_again_reports_no_change()
    {
        var model = new WaitDurationModel(At(0, 0));
        int three = model.Presets.ToList().FindIndex(p => p.Label == "3 hours");

        Assert.True(model.ApplyPreset(three));
        Assert.False(model.ApplyPreset(three));
        Assert.Equal(3, model.Hours);
    }

    [Fact]
    public void Set_to_minimum_snaps_to_the_lowest_value_and_reports_whether_it_moved()
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait,
            new WaitOptions { MinHours = 2, MaxHours = 24, Step = 5, DefaultHours = 22 });

        Assert.Equal(22, model.Hours);
        Assert.Equal(2, model.MinHours);
        Assert.Equal(5, model.Step);

        Assert.True(model.SetToMinimum());
        Assert.Equal(2, model.Hours);
        Assert.False(model.SetToMinimum());
        Assert.Equal(At(0, 2), model.ResultTime);
    }

    [Fact]
    public void Adjust_by_a_negative_step_count_moves_down_the_grid()
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait,
            new WaitOptions { MinHours = 2, MaxHours = 24, Step = 5, DefaultHours = 22 });

        Assert.True(model.Adjust(-1));
        Assert.Equal(17, model.Hours);
        Assert.True(model.Adjust(-2));
        Assert.Equal(7, model.Hours);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 5)]
    [InlineData(4, 5)]
    [InlineData(22, 21)]
    [InlineData(24, 21)]
    public void A_value_halfway_between_two_grid_points_rounds_up_and_the_top_is_the_last_grid_point(int requested, int expected)
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait,
            new WaitOptions { MinHours = 1, MaxHours = 24, Step = 4, DefaultHours = 13 });

        model.SetHours(requested);

        Assert.Equal(expected, model.Hours);
        Assert.Equal(21, model.MaxHours);
    }

    [Fact]
    public void A_wait_request_compares_by_mode_and_hours()
    {
        Assert.Equal(new WaitRequest(WaitMode.Wait, 4), new WaitRequest(WaitMode.Wait, 4));
        Assert.NotEqual(new WaitRequest(WaitMode.Wait, 4), new WaitRequest(WaitMode.Sleep, 4));
        Assert.NotEqual(new WaitRequest(WaitMode.Wait, 4), new WaitRequest(WaitMode.Wait, 5));
    }
}
}
