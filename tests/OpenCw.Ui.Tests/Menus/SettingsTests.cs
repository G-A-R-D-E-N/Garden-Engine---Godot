using System.Text;
using System.Text.Json;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class GmstSettingsTests
{
    private static FakeRecordReader With(string editorId, string path, string value)
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "GMST", editorId).Scalars[path] = value;
        return reader;
    }

    [Fact]
    public void FloatReadsTheFloatRowAndKeepsTheFallbackWhenItCannot()
    {
        Assert.Equal(2.5f, GmstSettings.Float(With("fThing", GmstSettings.FloatPath, "2.5"), "fThing", 9f));
        Assert.Equal(9f, GmstSettings.Float(new FakeRecordReader(), "fThing", 9f));
        Assert.Equal(9f, GmstSettings.Float(With("fThing", GmstSettings.FloatPath, "not a number"), "fThing", 9f));
        Assert.Equal(9f, GmstSettings.Float(With("fThing", GmstSettings.FloatPath, "NaN"), "fThing", 9f));
        Assert.Equal(9f, GmstSettings.Float(With("fThing", GmstSettings.FloatPath, "Infinity"), "fThing", 9f));
        Assert.Equal(9f, GmstSettings.Float(With("fThing", GmstSettings.IntegerPath, "4"), "fThing", 9f));
    }

    [Fact]
    public void FloatIgnoresARecordOfAnotherSignature()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "GLOB", "fThing").Scalars[GmstSettings.FloatPath] = "2.5";
        Assert.Equal(9f, GmstSettings.Float(reader, "fThing", 9f));
    }

    [Fact]
    public void IntIsNullWithoutARecordOrAParsableValue()
    {
        Assert.Equal(-7, GmstSettings.Int(With("iThing", GmstSettings.IntegerPath, "-7"), "iThing"));
        Assert.Null(GmstSettings.Int(new FakeRecordReader(), "iThing"));
        Assert.Null(GmstSettings.Int(With("iThing", GmstSettings.IntegerPath, "1.5"), "iThing"));
        Assert.Null(GmstSettings.Int(With("iThing", GmstSettings.FloatPath, "3"), "iThing"));
    }

    [Fact]
    public void TextTrimsTrailingNulsAndWhitespaceAndIsNullWhenAbsent()
    {
        Assert.Equal("Stash", GmstSettings.Text(With("sThing", GmstSettings.StringPath, " Stash \0"), "sThing"));
        Assert.Equal(string.Empty, GmstSettings.Text(With("sThing", GmstSettings.StringPath, "  "), "sThing"));
        Assert.Null(GmstSettings.Text(new FakeRecordReader(), "sThing"));
    }
}

public class KeyBindingApplierPlanTests
{
    const InputDevice Pad = InputDevice.Controller;
    const InputDevice Kb = InputDevice.Keyboard;

    static ManagedAxis ManagedAxisFor(string? name) => name switch
    {
        "TriggerLeft" => ManagedAxis.TriggerLeft,
        "TriggerRight" => ManagedAxis.TriggerRight,
        _ => ManagedAxis.Other,
    };

    [Fact]
    public void Every_default_controller_code_plans_as_the_event_the_applier_builds()
    {
        foreach (var action in DefaultBindableActions.All.Where(a => a.ControllerPrimary is not null))
        {
            var planned = KeyBindingEvents.Plan(new InputMapEntry(action.Id, Pad, action.ControllerPrimary!));
            var parsed = KeyBindingEvents.ParseController(action.ControllerPrimary);
            var expected = parsed.Kind == ControllerBindingKind.Axis ? BindingEventKind.JoypadMotion : BindingEventKind.JoypadButton;
            Assert.Equal(expected, planned.Kind);
            Assert.Equal(parsed.Name, planned.Name);
            Assert.Equal(expected == BindingEventKind.JoypadMotion ? 1f : 0f, planned.AxisValue);
            Assert.Equal(-1, planned.Device);
        }
    }

    [Theory]
    [InlineData("attack", "TriggerRight", ManagedAxis.TriggerRight)]
    [InlineData("aim", "TriggerLeft", ManagedAxis.TriggerLeft)]
    public void Trigger_defaults_plan_a_positive_full_deflection_on_a_managed_axis(string id, string axis, ManagedAxis managed)
    {
        var planned = KeyBindingEvents.Plan(new InputMapEntry(id, Pad, "Pad Axis " + axis));

        Assert.Equal(new PlannedBinding(BindingEventKind.JoypadMotion, axis, 1f), planned);
        Assert.Equal(-1, planned.Device);
        Assert.Equal(managed, ManagedAxisFor(planned.Name));
        Assert.True(KeyBindingEvents.IsManagedAxis(managed));
        Assert.True(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, managed));
    }

    [Fact]
    public void Only_the_two_trigger_axes_are_managed()
    {
        Assert.True(KeyBindingEvents.IsManagedAxis(ManagedAxis.TriggerLeft));
        Assert.True(KeyBindingEvents.IsManagedAxis(ManagedAxis.TriggerRight));
        Assert.False(KeyBindingEvents.IsManagedAxis(ManagedAxis.Other));
        Assert.False(KeyBindingEvents.IsManagedAxis(ManagedAxis.None));
    }

    [Theory]
    [InlineData(ObservedEvent.Key, ManagedAxis.None, false)]
    [InlineData(ObservedEvent.MouseButton, ManagedAxis.None, false)]
    [InlineData(ObservedEvent.JoypadButton, ManagedAxis.None, true)]
    [InlineData(ObservedEvent.JoypadMotion, ManagedAxis.None, false)]
    [InlineData(ObservedEvent.JoypadMotion, ManagedAxis.Other, false)]
    [InlineData(ObservedEvent.JoypadMotion, ManagedAxis.TriggerLeft, true)]
    [InlineData(ObservedEvent.JoypadMotion, ManagedAxis.TriggerRight, true)]
    [InlineData(ObservedEvent.Other, ManagedAxis.None, false)]
    public void A_controller_remap_manages_buttons_and_the_two_trigger_axes_only(ObservedEvent observed, ManagedAxis axis, bool managed) =>
        Assert.Equal(managed, KeyBindingEvents.IsManaged(Pad, observed, axis));

    [Theory]
    [InlineData(ObservedEvent.Key, true)]
    [InlineData(ObservedEvent.MouseButton, true)]
    [InlineData(ObservedEvent.JoypadButton, false)]
    [InlineData(ObservedEvent.JoypadMotion, false)]
    [InlineData(ObservedEvent.Other, false)]
    public void A_keyboard_remap_manages_keys_and_mouse_buttons_only(ObservedEvent observed, bool managed) =>
        Assert.Equal(managed, KeyBindingEvents.IsManaged(Kb, observed, ManagedAxis.TriggerRight));

    [Fact]
    public void A_default_controller_axis_plans_the_trigger_axis_the_applier_manages()
    {
        foreach (var action in DefaultBindableActions.All.Where(a => a.ControllerPrimary is not null))
        {
            var planned = KeyBindingEvents.Plan(new InputMapEntry(action.Id, Pad, action.ControllerPrimary!));
            if (planned.Kind != BindingEventKind.JoypadMotion) continue;
            Assert.True(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, ManagedAxisFor(planned.Name)));
        }
    }

    [Fact]
    public void A_pad_button_carries_no_axis_value_and_a_keyboard_device_never_plans_joypad_motion()
    {
        Assert.Equal(0f, KeyBindingEvents.Plan(new InputMapEntry("jump", Pad, "Pad A")).AxisValue);
        Assert.NotEqual(BindingEventKind.JoypadMotion, KeyBindingEvents.Plan(new InputMapEntry("jump", Kb, "Pad Axis TriggerLeft")).Kind);
    }

    [Fact]
    public void A_controller_remap_erases_buttons_and_trigger_axes_and_leaves_stick_motion_alone()
    {
        var live = new[]
        {
            new ObservedBinding(ObservedEvent.Key),
            new ObservedBinding(ObservedEvent.MouseButton),
            new ObservedBinding(ObservedEvent.JoypadButton),
            new ObservedBinding(ObservedEvent.JoypadMotion, ManagedAxis.Other),
            new ObservedBinding(ObservedEvent.JoypadMotion, ManagedAxis.TriggerLeft),
            new ObservedBinding(ObservedEvent.JoypadMotion, ManagedAxis.TriggerRight),
            new ObservedBinding(ObservedEvent.Other),
        };

        var managed = KeyBindingEvents.ManagedIndexes(Pad, live);
        var kept = Enumerable.Range(0, live.Length).Where(i => !managed.Contains(i)).Select(i => live[i]).ToArray();

        Assert.Equal(new[] { 2, 4, 5 }, managed);
        Assert.Equal(new[] { ObservedEvent.Key, ObservedEvent.MouseButton, ObservedEvent.JoypadMotion, ObservedEvent.Other },
            kept.Select(e => e.Observed));
        Assert.Equal(new[] { ManagedAxis.None, ManagedAxis.None, ManagedAxis.Other, ManagedAxis.None },
            kept.Select(e => e.Axis));
    }

    [Fact]
    public void A_keyboard_remap_erases_keys_and_mouse_buttons_only()
    {
        var live = new[]
        {
            new ObservedBinding(ObservedEvent.Key),
            new ObservedBinding(ObservedEvent.MouseButton),
            new ObservedBinding(ObservedEvent.JoypadButton),
            new ObservedBinding(ObservedEvent.JoypadMotion, ManagedAxis.TriggerRight),
            new ObservedBinding(ObservedEvent.Other),
        };

        Assert.Equal(new[] { 0, 1 }, KeyBindingEvents.ManagedIndexes(Kb, live));
        Assert.Empty(KeyBindingEvents.ManagedIndexes(Kb, Array.Empty<ObservedBinding>()));
    }

    [Fact]
    public void A_remap_creates_only_the_entries_for_its_own_action_and_device()
    {
        var entries = new[]
        {
            new InputMapEntry("attack", Pad, "Pad Axis TriggerRight"),
            new InputMapEntry("attack", Pad, "Pad B"),
            new InputMapEntry("iron_sights", Pad, "Pad Y"),
            new InputMapEntry("attack", Kb, "Mouse Left"),
            new InputMapEntry("attack", Kb, "F"),
            new InputMapEntry("attack", Pad, ""),
            new InputMapEntry("attack", Pad, "Ctrl+Y"),
        };

        Assert.Equal(new[]
        {
            new PlannedBinding(BindingEventKind.JoypadMotion, "TriggerRight", 1f),
            new PlannedBinding(BindingEventKind.JoypadButton, "B", 0f),
        }, KeyBindingEvents.Creations("attack", Pad, entries));

        Assert.Equal(new[]
        {
            new PlannedBinding(BindingEventKind.MouseButton, "Left", 0f),
            new PlannedBinding(BindingEventKind.Key, "F", 0f),
        }, KeyBindingEvents.Creations("attack", Kb, entries));

        Assert.Empty(KeyBindingEvents.Creations("unbound", Pad, entries));
    }

    public enum Sample
    {
        Invalid = -1,
        A = 0,
        B = 1,
    }

    [Theory]
    [InlineData("A", true, Sample.A)]
    [InlineData("B", true, Sample.B)]
    [InlineData("Invalid", false, Sample.Invalid)]
    [InlineData("7", false, (Sample)7)]
    [InlineData("a", false, default(Sample))]
    [InlineData("", false, default(Sample))]
    [InlineData(null, false, default(Sample))]
    public void Names_resolve_only_to_defined_values_other_than_the_excluded_one(string? name, bool ok, Sample parsed)
    {
        Assert.Equal(ok, KeyBindingEvents.TryParseDefined(name, Sample.Invalid, out Sample value));
        if (ok)
            Assert.Equal(parsed, value);
    }

    [Fact]
    public void Planned_controller_names_are_never_empty_so_the_applier_gets_a_name_to_resolve()
    {
        foreach (var action in DefaultBindableActions.All.Where(a => a.ControllerPrimary is not null))
            Assert.NotEmpty(KeyBindingEvents.Plan(new InputMapEntry(action.Id, Pad, action.ControllerPrimary!)).Name);
    }

    [Theory]
    [InlineData("InputEventKey", ObservedEvent.Key)]
    [InlineData("InputEventMouseButton", ObservedEvent.MouseButton)]
    [InlineData("InputEventJoypadButton", ObservedEvent.JoypadButton)]
    [InlineData("InputEventJoypadMotion", ObservedEvent.JoypadMotion)]
    [InlineData("InputEventMouseMotion", ObservedEvent.Other)]
    [InlineData("InputEventAction", ObservedEvent.Other)]
    [InlineData("", ObservedEvent.Other)]
    [InlineData(null, ObservedEvent.Other)]
    public void An_engine_class_name_observes_the_event_kind_the_applier_classifies(string? className, ObservedEvent observed) =>
        Assert.Equal(observed, KeyBindingEvents.ObservedFor(className));

    [Theory]
    [InlineData("LeftX", ManagedAxis.Other)]
    [InlineData("LeftY", ManagedAxis.Other)]
    [InlineData("RightX", ManagedAxis.Other)]
    [InlineData("RightY", ManagedAxis.Other)]
    [InlineData("TriggerLeft", ManagedAxis.TriggerLeft)]
    [InlineData("TriggerRight", ManagedAxis.TriggerRight)]
    [InlineData("Max", ManagedAxis.Other)]
    [InlineData("", ManagedAxis.Other)]
    [InlineData(null, ManagedAxis.Other)]
    public void An_engine_axis_name_is_managed_only_for_the_two_triggers(string? axisName, ManagedAxis axis)
    {
        Assert.Equal(axis, KeyBindingEvents.AxisFor(axisName));
        Assert.Equal(KeyBindingEvents.IsManagedAxis(axis), KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, axis));
    }

    [Theory]
    [InlineData("InputEventJoypadMotion", "TriggerRight", true)]
    [InlineData("InputEventJoypadMotion", "TriggerLeft", true)]
    [InlineData("InputEventJoypadMotion", "LeftY", false)]
    [InlineData("InputEventJoypadButton", "TriggerRight", true)]
    [InlineData("InputEventKey", "TriggerRight", false)]
    [InlineData("InputEventMouseButton", "TriggerRight", false)]
    [InlineData("InputEventMouseMotion", "TriggerRight", false)]
    public void A_live_event_is_classified_from_its_engine_names_before_the_remap_owns_it(
        string className, string axisName, bool managed)
    {
        var live = new[]
        {
            new ObservedBinding(KeyBindingEvents.ObservedFor(className), KeyBindingEvents.AxisFor(axisName)),
            new ObservedBinding(ObservedEvent.Key),
        };

        Assert.Equal(managed ? new[] { 0 } : System.Array.Empty<int>(), KeyBindingEvents.ManagedIndexes(Pad, live));
    }

    [Fact]
    public void Every_default_controller_axis_plans_a_name_the_engine_axis_mapping_owns()
    {
        foreach (var action in DefaultBindableActions.All.Where(a => a.ControllerPrimary is not null))
        {
            var planned = KeyBindingEvents.Plan(new InputMapEntry(action.Id, Pad, action.ControllerPrimary!));
            if (planned.Kind != BindingEventKind.JoypadMotion) continue;
            Assert.True(KeyBindingEvents.IsManagedAxis(KeyBindingEvents.AxisFor(planned.Name)),
                action.Id + " plans " + planned.Name + " which the applier would leave unmanaged");
        }
    }

    sealed class FakeActionMap : IBindingEngine<string>
    {
        readonly Dictionary<string, ObservedBinding> _shapes = new();

        public List<LiveBinding<string>> Events { get; } = new();

        public List<string> Erased { get; } = new();

        public List<string> Added { get; } = new();

        public List<PlannedBinding> Requested { get; } = new();

        public bool Refuse { get; set; }

        public FakeActionMap With(string handle, string className, string? axisName = null)
        {
            var shape = new ObservedBinding(KeyBindingEvents.ObservedFor(className),
                axisName is null ? ManagedAxis.None : KeyBindingEvents.AxisFor(axisName));
            _shapes[handle] = shape;
            Events.Add(new LiveBinding<string>(handle, shape));
            return this;
        }

        public IReadOnlyList<LiveBinding<string>> Read(string action) => Events.ToArray();

        public void Erase(string action, string handle)
        {
            Erased.Add(handle);
            Events.RemoveAll(e => e.Handle == handle);
        }

        public void Add(string action, string handle)
        {
            Added.Add(handle);
            Events.Add(new LiveBinding<string>(handle, _shapes[handle]));
        }

        public string? Create(PlannedBinding planned)
        {
            Requested.Add(planned);
            if (Refuse || planned.Kind == BindingEventKind.None)
                return null;
            var handle = "created:" + planned.Kind + ":" + planned.Name;
            _shapes[handle] = new ObservedBinding(Observed(planned.Kind), KeyBindingEvents.AxisFor(planned.Name));
            return handle;
        }

        static ObservedEvent Observed(BindingEventKind kind) => kind switch
        {
            BindingEventKind.Key => KeyBindingEvents.ObservedFor("InputEventKey"),
            BindingEventKind.MouseButton => KeyBindingEvents.ObservedFor("InputEventMouseButton"),
            BindingEventKind.JoypadButton => KeyBindingEvents.ObservedFor("InputEventJoypadButton"),
            BindingEventKind.JoypadMotion => KeyBindingEvents.ObservedFor("InputEventJoypadMotion"),
            _ => ObservedEvent.Other,
        };
    }

    static FakeActionMap LivePadAndKeyboard() => new FakeActionMap()
        .With("key:W", "InputEventKey")
        .With("action:ui_accept", "InputEventAction")
        .With("pad:B", "InputEventJoypadButton")
        .With("motion:LeftY", "InputEventJoypadMotion", "LeftY")
        .With("motion:TriggerRight", "InputEventJoypadMotion", "TriggerRight");

    [Fact]
    public void A_controller_remap_erases_buttons_and_the_trigger_axis_and_keeps_the_stick()
    {
        var engine = LivePadAndKeyboard();

        new KeyBindingApplierCore<string>().Apply(
            new InputTarget("attack", Pad, true),
            new[] { new InputMapEntry("attack", Pad, "Pad Y") },
            engine);

        Assert.Equal(new[] { "pad:B", "motion:TriggerRight" }, engine.Erased);
        Assert.Equal(new[] { new PlannedBinding(BindingEventKind.JoypadButton, "Y", 0f) }, engine.Requested);
        Assert.Equal(new[] { "created:JoypadButton:Y" }, engine.Added);
        Assert.Equal(new[] { "key:W", "action:ui_accept", "motion:LeftY", "created:JoypadButton:Y" },
            engine.Events.Select(e => e.Handle));
    }

    [Fact]
    public void A_controller_axis_binding_creates_one_motion_event_for_its_own_device()
    {
        var engine = new FakeActionMap().With("pad:B", "InputEventJoypadButton");

        new KeyBindingApplierCore<string>().Apply(
            new InputTarget("attack", Pad, true),
            new[]
            {
                new InputMapEntry("attack", Pad, "Pad Axis TriggerRight"),
                new InputMapEntry("attack", Kb, "Mouse Left"),
                new InputMapEntry("iron_sights", Pad, "Pad Y"),
            },
            engine);

        Assert.Equal(new PlannedBinding(BindingEventKind.JoypadMotion, "TriggerRight", 1f), Assert.Single(engine.Requested));
        Assert.Equal("created:JoypadMotion:TriggerRight", Assert.Single(engine.Added));
        Assert.Equal(ManagedAxis.TriggerRight,
            Assert.Single(engine.Events, e => e.Handle == "created:JoypadMotion:TriggerRight").Shape.Axis);
        Assert.True(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, ManagedAxis.TriggerRight));
    }

    [Fact]
    public void A_reset_restores_the_originals_seen_on_the_first_apply()
    {
        var engine = new FakeActionMap()
            .With("pad:B", "InputEventJoypadButton")
            .With("motion:TriggerRight", "InputEventJoypadMotion", "TriggerRight");
        var core = new KeyBindingApplierCore<string>();

        core.Apply(new InputTarget("attack", Pad, true),
            new[] { new InputMapEntry("attack", Pad, "Pad Y") }, engine);
        Assert.Equal(new[] { "created:JoypadButton:Y" }, engine.Events.Select(e => e.Handle));

        engine.Erased.Clear();

        core.Apply(new InputTarget("attack", Pad, false),
            new[] { new InputMapEntry("attack", Pad, "Pad Axis TriggerRight") }, engine);

        Assert.Equal(new[] { "created:JoypadButton:Y" }, engine.Erased);
        Assert.Equal(new[] { "pad:B", "motion:TriggerRight" }, engine.Events.Select(e => e.Handle));
    }

    [Fact]
    public void A_second_remap_keeps_the_originals_so_a_later_reset_still_restores_them()
    {
        var engine = new FakeActionMap().With("motion:TriggerRight", "InputEventJoypadMotion", "TriggerRight");
        var core = new KeyBindingApplierCore<string>();

        core.Apply(new InputTarget("attack", Pad, true), new[] { new InputMapEntry("attack", Pad, "Pad Y") }, engine);
        core.Apply(new InputTarget("attack", Pad, true), new[] { new InputMapEntry("attack", Pad, "Pad X") }, engine);

        Assert.Equal(new[] { "motion:TriggerRight", "created:JoypadButton:Y" }, engine.Erased);

        core.Apply(new InputTarget("attack", Pad, false), Array.Empty<InputMapEntry>(), engine);

        Assert.Equal(new[] { "motion:TriggerRight" }, engine.Events.Select(e => e.Handle));
    }

    [Fact]
    public void An_untouched_action_is_left_alone_on_the_first_apply()
    {
        var engine = new FakeActionMap().With("key:W", "InputEventKey").With("pad:B", "InputEventJoypadButton");

        new KeyBindingApplierCore<string>().Apply(new InputTarget("sneak", Pad, false), Array.Empty<InputMapEntry>(), engine);

        Assert.Empty(engine.Erased);
        Assert.Empty(engine.Added);
        Assert.Equal(2, engine.Events.Count);
    }

    [Fact]
    public void A_keyboard_remap_erases_keys_and_mouse_buttons_and_leaves_pad_events_alone()
    {
        var engine = LivePadAndKeyboard();

        new KeyBindingApplierCore<string>().Apply(new InputTarget("attack", Kb, true),
            new[] { new InputMapEntry("attack", Kb, "F") }, engine);

        Assert.Equal(new[] { "key:W" }, engine.Erased);
        Assert.Equal(new[] { new PlannedBinding(BindingEventKind.Key, "F", 0f) }, engine.Requested);
        Assert.Equal(new[] { "action:ui_accept", "pad:B", "motion:LeftY", "motion:TriggerRight", "created:Key:F" },
            engine.Events.Select(e => e.Handle));
    }

    [Fact]
    public void A_binding_the_engine_cannot_build_still_erases_the_old_events_and_adds_nothing()
    {
        var engine = new FakeActionMap { Refuse = true }.With("pad:B", "InputEventJoypadButton");

        new KeyBindingApplierCore<string>().Apply(new InputTarget("sneak", Pad, true),
            new[] { new InputMapEntry("sneak", Pad, "Pad NotAButton") }, engine);

        Assert.Single(engine.Requested);
        Assert.Empty(engine.Added);
        Assert.Empty(engine.Events);
    }
}

public class KeyBindingEventsTests
{
    const InputDevice Kb = InputDevice.Keyboard;
    const InputDevice Pad = InputDevice.Controller;
    const BindingSlot P = BindingSlot.Primary;

    static KeyBindingModel Make() => new(DefaultBindableActions.All, new InMemoryFileStore());

    static InputMapEntry[] ControllerEntries(KeyBindingPlan plan, string action) =>
        plan.Entries.Where(e => e.ActionName == action && e.Device == Pad).ToArray();

    [Fact]
    public void A_pad_code_is_a_button_unless_it_carries_the_axis_marker()
    {
        Assert.Equal(new ControllerBinding(ControllerBindingKind.Button, "B"), KeyBindingEvents.ParseController("Pad B"));
        Assert.Equal(new ControllerBinding(ControllerBindingKind.Button, "RightShoulder"), KeyBindingEvents.ParseController("Pad RightShoulder"));
        Assert.Equal(new ControllerBinding(ControllerBindingKind.Axis, "TriggerRight"), KeyBindingEvents.ParseController("Pad Axis TriggerRight"));
        Assert.Equal(new ControllerBinding(ControllerBindingKind.Axis, "TriggerLeft"), KeyBindingEvents.ParseController("Pad Axis TriggerLeft"));
        Assert.Equal(ControllerBindingKind.None, KeyBindingEvents.ParseController("Pad ").Kind);
        Assert.Equal(ControllerBindingKind.None, KeyBindingEvents.ParseController("Pad Axis ").Kind);
        Assert.Equal(ControllerBindingKind.None, KeyBindingEvents.ParseController("Mouse Left").Kind);
        Assert.Equal(ControllerBindingKind.None, KeyBindingEvents.ParseController("W").Kind);
        Assert.Equal(ControllerBindingKind.None, KeyBindingEvents.ParseController(null).Kind);
        Assert.Equal(ControllerBindingKind.None, KeyBindingEvents.ParseController("").Kind);
    }

    [Fact]
    public void A_controller_remap_owns_trigger_axes_and_leaves_stick_motion_and_keyboard_alone()
    {
        Assert.True(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadButton));
        Assert.True(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, ManagedAxis.TriggerRight));
        Assert.True(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, ManagedAxis.TriggerLeft));
        Assert.False(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, ManagedAxis.Other));
        Assert.False(KeyBindingEvents.IsManaged(Pad, ObservedEvent.JoypadMotion, ManagedAxis.None));
        Assert.False(KeyBindingEvents.IsManaged(Pad, ObservedEvent.Key));
        Assert.False(KeyBindingEvents.IsManaged(Pad, ObservedEvent.MouseButton));
        Assert.True(KeyBindingEvents.IsManaged(Kb, ObservedEvent.Key));
        Assert.True(KeyBindingEvents.IsManaged(Kb, ObservedEvent.MouseButton));
        Assert.False(KeyBindingEvents.IsManaged(Kb, ObservedEvent.JoypadButton));
        Assert.False(KeyBindingEvents.IsManaged(Kb, ObservedEvent.JoypadMotion, ManagedAxis.TriggerRight));
        Assert.False(KeyBindingEvents.IsManaged(Pad, ObservedEvent.Other));
    }

    [Fact]
    public void Attack_and_aim_default_to_the_trigger_axes_and_remapping_attack_drops_the_axis()
    {
        var model = Make();
        var defaults = KeyBindingInputMap.Build(model);

        Assert.Equal(new[] { new InputMapEntry("attack", Pad, "Pad Axis TriggerRight") }, ControllerEntries(defaults, "attack"));
        Assert.Equal(new[] { new InputMapEntry("iron_sights", Pad, "Pad Axis TriggerLeft") }, ControllerEntries(defaults, "iron_sights"));

        model.BeginCapture("attack", Pad, P);
        Assert.Equal(CaptureOutcome.Bound, model.Capture("Pad Y"));

        var remapped = KeyBindingInputMap.Build(model);

        Assert.Equal(new[] { new InputMapEntry("attack", Pad, "Pad Y") }, ControllerEntries(remapped, "attack"));
        Assert.DoesNotContain(remapped.Entries, e => e.ActionName == "attack" && e.Device == Pad &&
            KeyBindingEvents.ParseController(e.Code).Kind == ControllerBindingKind.Axis);
        Assert.Equal(new[] { new InputMapEntry("iron_sights", Pad, "Pad Axis TriggerLeft") }, ControllerEntries(remapped, "iron_sights"));
    }

    [Fact]
    public void Unbinding_attack_removes_both_trigger_entries_and_keeps_the_other_actions()
    {
        var model = Make();
        model.Unbind("attack", Pad, BindingSlot.Primary);

        var plan = KeyBindingInputMap.Build(model);

        Assert.Empty(ControllerEntries(plan, "attack"));
        Assert.Contains(new InputTarget("attack", Pad, true), plan.Targets);
        Assert.Equal(new[] { new InputMapEntry("iron_sights", Pad, "Pad Axis TriggerLeft") }, ControllerEntries(plan, "iron_sights"));
        Assert.Equal(new[] { new InputMapEntry("sneak", Pad, "Pad B") }, ControllerEntries(plan, "sneak"));
    }

    [Fact]
    public void Resetting_attack_restores_the_trigger_axis_code()
    {
        var model = Make();
        model.BeginCapture("attack", Pad, P);
        model.Capture("Pad Y");

        model.Reset("attack", Pad);

        Assert.Equal("Pad Axis TriggerRight", model.Get("attack", Pad, BindingSlot.Primary));
        Assert.True(model.IsDefault("attack", Pad));
        Assert.Equal(new[] { new InputMapEntry("attack", Pad, "Pad Axis TriggerRight") },
            ControllerEntries(KeyBindingInputMap.Build(model), "attack"));
    }

    [Fact]
    public void A_persisted_axis_code_reloads_as_the_same_default()
    {
        var store = new InMemoryFileStore();
        var first = new KeyBindingModel(DefaultBindableActions.All, store);
        first.BeginCapture("attack", Pad, P);
        first.Capture("Pad Y");

        var reloaded = new KeyBindingModel(DefaultBindableActions.All, store);

        Assert.Equal("Pad Axis TriggerLeft", reloaded.Get("aim", Pad, BindingSlot.Primary));
        Assert.True(reloaded.IsDefault("aim", Pad));
        Assert.Equal("Pad Y", reloaded.Get("attack", Pad, BindingSlot.Primary));
        Assert.False(reloaded.IsDefault("attack", Pad));
        Assert.Equal(new[] { new InputMapEntry("attack", Pad, "Pad Y") },
            ControllerEntries(KeyBindingInputMap.Build(reloaded), "attack"));
    }

    [Fact]
    public void A_pad_entry_plans_a_button_and_an_axis_entry_plans_full_deflection_motion()
    {
        Assert.Equal(new PlannedBinding(BindingEventKind.JoypadButton, "B", 0f),
            KeyBindingEvents.Plan(new InputMapEntry("sneak", Pad, "Pad B")));
        Assert.Equal(new PlannedBinding(BindingEventKind.JoypadMotion, "TriggerRight", 1f),
            KeyBindingEvents.Plan(new InputMapEntry("attack", Pad, "Pad Axis TriggerRight")));
        Assert.Equal(BindingEventKind.None, KeyBindingEvents.Plan(new InputMapEntry("attack", Pad, "Pad ")).Kind);
        Assert.Equal(BindingEventKind.None, KeyBindingEvents.Plan(new InputMapEntry("attack", Pad, "W")).Kind);
        Assert.Equal(BindingEventKind.None, KeyBindingEvents.Plan(new InputMapEntry("attack", Pad, "Axis TriggerRight")).Kind);
    }

    [Fact]
    public void A_keyboard_entry_plans_its_mouse_button_name_or_the_key_string()
    {
        Assert.Equal(new PlannedBinding(BindingEventKind.MouseButton, "Left", 0f),
            KeyBindingEvents.Plan(new InputMapEntry("attack", Kb, "Mouse Left")));
        Assert.Equal(new PlannedBinding(BindingEventKind.MouseButton, "Xbutton2", 0f),
            KeyBindingEvents.Plan(new InputMapEntry("attack", Kb, "Mouse 5")));
        Assert.Equal(new PlannedBinding(BindingEventKind.Key, "F5", 0f),
            KeyBindingEvents.Plan(new InputMapEntry("quick_save", Kb, "F5")));
        Assert.Equal(BindingEventKind.None, KeyBindingEvents.Plan(new InputMapEntry("quick_save", Kb, "Ctrl+S")).Kind);
        Assert.Equal(BindingEventKind.None, KeyBindingEvents.Plan(new InputMapEntry("quick_save", Kb, "")).Kind);
        Assert.Null(KeyBindingEvents.MouseName("Mouse 6"));
        Assert.Equal("Middle", KeyBindingEvents.MouseName("Mouse Middle"));
    }
}

public class KeyBindingGap9Tests
{
    const InputDevice Kb = InputDevice.Keyboard;
    const InputDevice Pad = InputDevice.Controller;
    const BindingSlot P = BindingSlot.Primary;

    static BindableAction[] Actions() => new[]
    {
        new BindableAction("jump", "Jump", "Game", "Space", null, "JoyA"),
        new BindableAction("use", "Use", "Game", "E", "F", "JoyX"),
    };

    static KeyBindingModel Make(InMemoryFileStore? store = null) => new(Actions(), store ?? new InMemoryFileStore());

    [Fact]
    public void The_defaults_are_eight_seconds_and_escape()
    {
        var model = Make();

        Assert.Equal(8.0, model.CaptureTimeoutSeconds);
        Assert.Equal("Escape", model.KeyboardCancelCode);
        Assert.Equal(0.0, model.CaptureSecondsLeft);
    }

    [Fact]
    public void A_listening_capture_counts_down_from_the_timeout_and_expires_exactly_at_zero()
    {
        var model = Make();
        Assert.True(model.BeginCapture("jump", Kb, P));
        Assert.Equal(8.0, model.CaptureSecondsLeft);

        Assert.False(model.Tick(3));
        Assert.Equal(5.0, model.CaptureSecondsLeft);
        Assert.False(model.Tick(4.5));
        Assert.Equal(0.5, model.CaptureSecondsLeft);
        Assert.Equal(CaptureState.Listening, model.State);

        Assert.True(model.Tick(0.5));

        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Null(model.Target);
        Assert.Equal(0.0, model.CaptureSecondsLeft);
        Assert.Equal("Space", model.Get("jump", Kb, P));
    }

    [Fact]
    public void A_custom_timeout_applies_to_the_next_capture_only()
    {
        var model = Make();
        model.CaptureTimeoutSeconds = 2.5;
        model.BeginCapture("jump", Kb, P);
        Assert.Equal(2.5, model.CaptureSecondsLeft);

        model.CaptureTimeoutSeconds = 10;

        Assert.Equal(2.5, model.CaptureSecondsLeft);
        Assert.False(model.Tick(2.4));
        Assert.True(model.Tick(0.2));
        model.BeginCapture("jump", Kb, P);
        Assert.Equal(10.0, model.CaptureSecondsLeft);
    }

    [Fact]
    public void A_zero_timeout_expires_on_the_first_tick()
    {
        var model = Make();
        model.CaptureTimeoutSeconds = 0;
        model.BeginCapture("jump", Kb, P);

        Assert.Equal(0.0, model.CaptureSecondsLeft);
        Assert.Equal(CaptureState.Listening, model.State);
        Assert.True(model.Tick(0.001));
        Assert.Equal(CaptureState.Idle, model.State);
    }

    [Fact]
    public void Expiry_neither_saves_nor_raises_changed_and_bad_ticks_are_ignored()
    {
        var store = new InMemoryFileStore();
        var model = Make(store);
        var raised = 0;
        model.Changed += () => raised++;

        Assert.False(model.Tick(1));
        model.BeginCapture("jump", Kb, P);
        Assert.False(model.Tick(0));
        Assert.False(model.Tick(-1));
        Assert.False(model.Tick(double.NaN));
        Assert.False(model.Tick(double.PositiveInfinity));
        Assert.Equal(8.0, model.CaptureSecondsLeft);
        Assert.True(model.Tick(8));

        Assert.Equal(0, raised);
        Assert.Empty(store.Files);
    }

    [Fact]
    public void A_pending_conflict_does_not_time_out()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);
        Assert.Equal(CaptureOutcome.Conflict, model.Capture("E"));

        Assert.False(model.Tick(100));

        Assert.Equal(CaptureState.Resolving, model.State);
        Assert.Equal("E", model.PendingCode);
        Assert.Equal(0.0, model.CaptureSecondsLeft);
    }

    [Theory]
    [InlineData("Escape")]
    [InlineData("escape")]
    [InlineData("ESCAPE")]
    public void The_cancel_code_cancels_a_keyboard_capture_without_binding_or_saving(string code)
    {
        var store = new InMemoryFileStore();
        var model = Make(store);
        var raised = 0;
        model.Changed += () => raised++;
        model.BeginCapture("jump", Kb, P);

        Assert.Equal(CaptureOutcome.Cancelled, model.Capture(code));

        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Null(model.Target);
        Assert.Equal("Space", model.Get("jump", Kb, P));
        Assert.Equal(0, raised);
        Assert.Empty(store.Files);
    }

    [Fact]
    public void The_cancel_code_is_replaceable_and_the_old_code_then_binds()
    {
        var model = Make();
        model.KeyboardCancelCode = "Backspace";

        model.BeginCapture("jump", Kb, P);
        Assert.Equal(CaptureOutcome.Cancelled, model.Capture("backspace"));
        Assert.Equal("Space", model.Get("jump", Kb, P));

        model.BeginCapture("jump", Kb, P);
        Assert.Equal(CaptureOutcome.Bound, model.Capture("Escape"));
        Assert.Equal("Escape", model.Get("jump", Kb, P));
    }

    [Fact]
    public void The_cancel_code_is_an_ordinary_binding_on_a_controller_capture()
    {
        var model = Make();
        model.BeginCapture("jump", Pad, P);

        Assert.Equal(CaptureOutcome.Bound, model.Capture("Escape"));

        Assert.Equal("Escape", model.Get("jump", Pad, P));
        Assert.Equal(CaptureState.Idle, model.State);
    }
}

public class KeyBindingInputMapSignatureTests
{
    const InputDevice Kb = InputDevice.Keyboard;
    const InputDevice Pad = InputDevice.Controller;

    static KeyBindingModel Make(params BindableAction[] actions) => new(actions, new InMemoryFileStore());

    [Fact]
    public void The_signature_spells_out_action_device_override_flag_and_codes_in_order()
    {
        var model = Make(new BindableAction("interact", "Interact", "Gameplay", "E", "Q", "Pad X"));

        var plan = KeyBindingInputMap.Build(model);

        Assert.Equal("activate:0=E,Q,;activate:1=Pad X,;", plan.Signature);
    }

    [Fact]
    public void Entries_and_targets_follow_action_order_then_keyboard_then_controller_then_primary_then_secondary()
    {
        var model = Make(
            new BindableAction("zoom", "Zoom", "Gameplay", "Z", "X", "Pad LB", "Pad RB"),
            new BindableAction("aim", "Aim", "Gameplay", "Mouse Right"));

        var plan = KeyBindingInputMap.Build(model);

        Assert.Equal(
            new[]
            {
                new InputMapEntry("zoom", Kb, "Z"), new InputMapEntry("zoom", Kb, "X"),
                new InputMapEntry("zoom", Pad, "Pad LB"), new InputMapEntry("zoom", Pad, "Pad RB"),
                new InputMapEntry("iron_sights", Kb, "Mouse Right"),
            },
            plan.Entries.ToArray());
        Assert.Equal(
            new[]
            {
                new InputTarget("zoom", Kb, false), new InputTarget("zoom", Pad, false),
                new InputTarget("iron_sights", Kb, false), new InputTarget("iron_sights", Pad, false),
            },
            plan.Targets.ToArray());
        Assert.Equal("zoom:0=Z,X,;zoom:1=Pad LB,Pad RB,;iron_sights:0=Mouse Right,;iron_sights:1=;", plan.Signature);
    }

    [Fact]
    public void An_action_with_no_bindings_still_gets_a_target_per_device_and_no_entries()
    {
        var plan = KeyBindingInputMap.Build(Make(new BindableAction("jump", "Jump", "Gameplay")));

        Assert.Empty(plan.Entries);
        Assert.Equal(new[] { new InputTarget("jump", Kb, false), new InputTarget("jump", Pad, false) }, plan.Targets.ToArray());
        Assert.Equal("jump:0=;jump:1=;", plan.Signature);
    }

    [Fact]
    public void A_model_with_no_actions_builds_an_empty_plan()
    {
        var plan = KeyBindingInputMap.Build(Make());

        Assert.Empty(plan.Entries);
        Assert.Empty(plan.Targets);
        Assert.Equal("", plan.Signature);
    }

    [Fact]
    public void Unbinding_the_primary_slot_overrides_the_device_and_keeps_the_secondary_entry()
    {
        var model = Make(new BindableAction("interact", "Interact", "Gameplay", "E", "Q", "Pad X"));
        model.Unbind("interact", Kb, BindingSlot.Primary);

        var plan = KeyBindingInputMap.Build(model);

        Assert.Equal("activate:0!Q,;activate:1=Pad X,;", plan.Signature);
        Assert.Equal(new[] { new InputMapEntry("activate", Kb, "Q"), new InputMapEntry("activate", Pad, "Pad X") }, plan.Entries.ToArray());
        Assert.Equal(new[] { new InputTarget("activate", Kb, true), new InputTarget("activate", Pad, false) }, plan.Targets.ToArray());
    }

    [Fact]
    public void Unbinding_a_slot_that_was_already_empty_still_counts_as_default()
    {
        var model = Make(new BindableAction("jump", "Jump", "Gameplay", "Space"));
        model.Unbind("jump", Kb, BindingSlot.Secondary);

        var plan = KeyBindingInputMap.Build(model);

        Assert.Equal("jump:0=Space,;jump:1=;", plan.Signature);
        Assert.All(plan.Targets, t => Assert.False(t.Overridden));
    }

    [Fact]
    public void Aliased_actions_use_the_alias_in_entries_targets_and_signature_but_unlisted_ids_pass_through()
    {
        var model = Make(
            new BindableAction("aim", "Aim", "Gameplay", "Mouse Right"),
            new BindableAction("Interact", "Case differs", "Gameplay", "R"));

        var plan = KeyBindingInputMap.Build(model);

        Assert.Equal("iron_sights", KeyBindingInputMap.ActionNameFor("aim"));
        Assert.Equal("Interact", KeyBindingInputMap.ActionNameFor("Interact"));
        Assert.Equal("", KeyBindingInputMap.ActionNameFor(""));
        Assert.StartsWith("iron_sights:0=Mouse Right,;iron_sights:1=;Interact:0=R,;", plan.Signature);
    }
}

public class KeyBindingLegacyImportTests
{
    const InputDevice Kb = InputDevice.Keyboard;
    const BindingSlot P = BindingSlot.Primary;

    static BindableAction[] Actions() => new[]
    {
        new BindableAction("jump", "Jump", "Game", "Space"),
        new BindableAction("use", "Use", "Game", "E"),
    };

    [Theory]
    [InlineData("SPACE", "Space")]
    [InlineData("LEFT MOUSE", "Mouse Left")]
    [InlineData("MOUSE 8", "Mouse 4")]
    [InlineData("MOUSE 9", "Mouse 5")]
    [InlineData("MOUSE 4", null)]
    [InlineData("F5", "F5")]
    [InlineData("W", "W")]
    [InlineData("NONE", null)]
    public void Title_screen_text_is_normalised(string text, string? code) =>
        Assert.Equal(code, KeyBindingLegacy.NormalizeKeyboard(text));

    [Fact]
    public void A_changed_title_binding_is_imported_once_and_persisted()
    {
        var store = new InMemoryFileStore();
        var model = new KeyBindingModel(Actions(), store);

        Assert.True(model.ImportLegacyKeyboard(new Dictionary<string, string?> { ["jump"] = "Q", ["use"] = "E" }));

        Assert.Equal("Q", model.Get("jump", Kb, P));
        Assert.Equal("Q", new KeyBindingModel(Actions(), store).Get("jump", Kb, P));
        Assert.False(model.ImportLegacyKeyboard(new Dictionary<string, string?> { ["jump"] = "Z" }));
    }

    [Fact]
    public void An_existing_keybindings_file_wins()
    {
        var store = new InMemoryFileStore();
        new KeyBindingModel(Actions(), store).ResetAll();
        var model = new KeyBindingModel(Actions(), store);

        Assert.False(model.ImportLegacyKeyboard(new Dictionary<string, string?> { ["jump"] = "Q" }));
        Assert.Equal("Space", model.Get("jump", Kb, P));
    }

    [Fact]
    public void Defaults_import_nothing_and_write_no_file()
    {
        var store = new InMemoryFileStore();
        var model = new KeyBindingModel(Actions(), store);

        Assert.False(model.ImportLegacyKeyboard(new Dictionary<string, string?> { ["jump"] = "Space" }));
        Assert.Null(store.ReadAllText(KeyBindingModel.FileName));
    }

    [Fact]
    public void An_imported_code_clears_an_untouched_action_that_held_it()
    {
        var model = new KeyBindingModel(Actions(), new InMemoryFileStore());

        model.ImportLegacyKeyboard(new Dictionary<string, string?> { ["jump"] = "E" });

        Assert.Equal("E", model.Get("jump", Kb, P));
        Assert.Null(model.Get("use", Kb, P));
    }

    [Fact]
    public void Side_buttons_import_as_the_codes_the_applier_understands()
    {
        var raw = new Dictionary<string, string> { ["attack"] = "MOUSE 8", ["aim"] = "MOUSE 9" };
        var model = new KeyBindingModel(DefaultBindableActions.All, new InMemoryFileStore());

        Assert.True(model.ImportLegacyKeyboard(KeyBindingLegacy.Normalize(raw)));

        Assert.Equal("Mouse 4", model.Get("attack", Kb, P));
        Assert.Equal("Mouse 5", model.Get("aim", Kb, P));
        Assert.Contains(KeyBindingInputMap.Build(model).Entries, e => e.ActionName == "attack" && e.Code == "Mouse 4");
    }

    [Fact]
    public void An_unbindable_mouse_text_is_skipped_not_cleared()
    {
        var raw = new Dictionary<string, string> { ["attack"] = "MOUSE 4", ["jump"] = "NONE" };

        var normal = KeyBindingLegacy.Normalize(raw);

        Assert.False(normal.ContainsKey("attack"));
        Assert.True(normal.ContainsKey("jump"));
        Assert.Null(normal["jump"]);
    }

    [Fact]
    public void Production_defaults_import_nothing_and_only_the_changed_action_moves()
    {
        var store = new InMemoryFileStore();
        var model = new KeyBindingModel(DefaultBindableActions.All, store);

        Assert.False(model.ImportLegacyKeyboard(KeyBindingLegacy.Normalize(new Dictionary<string, string>())));
        Assert.Null(store.ReadAllText(KeyBindingModel.FileName));

        var raw = new Dictionary<string, string> { ["interact"] = "F" };
        Assert.True(model.ImportLegacyKeyboard(KeyBindingLegacy.Normalize(raw)));
        Assert.Equal("F", model.Get("interact", Kb, P));
        Assert.Equal("Ctrl", model.Get("sneak", Kb, P));
    }

    [Fact]
    public void A_title_text_equal_to_the_model_default_imports_nothing()
    {
        var model = new KeyBindingModel(DefaultBindableActions.All, new InMemoryFileStore());
        var raw = new Dictionary<string, string> { ["sneak"] = "CTRL", ["attack"] = "LEFT MOUSE", ["jump"] = "SPACE" };

        Assert.False(model.ImportLegacyKeyboard(KeyBindingLegacy.Normalize(raw)));
    }
}

public class KeyBindingMigrationTests
{
    const InputDevice Pad = InputDevice.Controller;
    const BindingSlot P = BindingSlot.Primary;
    const BindingSlot S = BindingSlot.Secondary;

    static InMemoryFileStore Saved(string controllerJson, string? version = "1")
    {
        var store = new InMemoryFileStore();
        var versionField = version is null ? "" : "\"version\":" + version + ",";
        store.Files[KeyBindingModel.FileName] = "{" + versionField + "\"keyboard\":{},\"controller\":{" + controllerJson + "}}";
        return store;
    }

    static KeyBindingModel Load(InMemoryFileStore store) => new(DefaultBindableActions.All, store);

    const string AllLegacy =
        "\"sneak\":[\"Pad RightStick\",null],\"attack\":[\"Pad RightShoulder\",null]," +
        "\"aim\":[\"Pad LeftShoulder\",null],\"reload\":[\"Pad Y\",null]";

    [Theory]
    [InlineData("1")]
    [InlineData(null)]
    public void Unmodified_legacy_controller_defaults_move_to_the_new_defaults(string? version)
    {
        var model = Load(Saved(AllLegacy, version));

        Assert.Equal("Pad B", model.Get("sneak", Pad, P));
        Assert.Equal("Pad Axis TriggerRight", model.Get("attack", Pad, P));
        Assert.Equal("Pad Axis TriggerLeft", model.Get("aim", Pad, P));
        Assert.Equal("Pad DpadDown", model.Get("reload", Pad, P));
        Assert.All(new[] { "sneak", "attack", "aim", "reload" }, id => Assert.True(model.IsDefault(id, Pad)));
    }

    [Fact]
    public void Customised_bindings_survive_while_untouched_legacy_ones_upgrade()
    {
        var model = Load(Saved(
            "\"sneak\":[\"Pad RightStick\",\"Pad DpadUp\"],\"attack\":[\"Pad X\",null],\"aim\":[\"Pad LeftShoulder\",null],\"jump\":[\"Pad Y\",null]"));

        Assert.Equal("Pad RightStick", model.Get("sneak", Pad, P));
        Assert.Equal("Pad DpadUp", model.Get("sneak", Pad, S));
        Assert.Equal("Pad X", model.Get("attack", Pad, P));
        Assert.Equal("Pad Axis TriggerLeft", model.Get("aim", Pad, P));
        Assert.Equal("Pad Y", model.Get("jump", Pad, P));
    }

    [Fact]
    public void A_legacy_binding_is_kept_when_its_new_default_is_held_by_another_action()
    {
        var model = Load(Saved("\"sneak\":[\"Pad RightStick\",null],\"jump\":[\"Pad B\",null]"));

        Assert.Equal("Pad RightStick", model.Get("sneak", Pad, P));
        Assert.Equal("Pad B", model.Get("jump", Pad, P));
    }

    [Fact]
    public void Migration_writes_the_current_version_and_is_idempotent()
    {
        var store = Saved(AllLegacy);
        Load(store);
        var after = store.Files[KeyBindingModel.FileName];

        using (var doc = JsonDocument.Parse(after))
            Assert.Equal(KeyBindingMigration.CurrentVersion, doc.RootElement.GetProperty("version").GetInt32());
        var again = Load(store);

        Assert.Equal(after, store.Files[KeyBindingModel.FileName]);
        Assert.Equal("Pad B", again.Get("sneak", Pad, P));
    }

    [Fact]
    public void A_current_version_file_is_never_rewritten_by_the_migration()
    {
        var store = Saved("\"attack\":[\"Pad RightShoulder\",null]", KeyBindingMigration.CurrentVersion.ToString());
        var before = store.Files[KeyBindingModel.FileName];

        var model = Load(store);

        Assert.Equal("Pad RightShoulder", model.Get("attack", Pad, P));
        Assert.Equal(before, store.Files[KeyBindingModel.FileName]);
    }

    [Theory]
    [InlineData("\"2\"")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("true")]
    public void A_version_that_is_not_a_number_loads_as_an_older_file_instead_of_throwing(string version)
    {
        var model = Load(Saved(AllLegacy, version));

        Assert.Equal(SettingsLoadResult.Loaded, model.LoadResult);
        Assert.Equal("Pad B", model.Get("sneak", Pad, P));
        Assert.Equal("Pad Axis TriggerRight", model.Get("attack", Pad, P));
        Assert.Equal("Pad Axis TriggerLeft", model.Get("aim", Pad, P));
        Assert.Equal("Pad DpadDown", model.Get("reload", Pad, P));
        Assert.True(model.IsDefault("attack", Pad));
    }
}

public class SettingDefTests
{
    static SettingDef Volume() => SettingDef.Slider("s", SettingCategory.Audio, "S", 50, 0, 100, 5);

    static double Normalized(SettingDef def, double number)
    {
        Assert.True(def.TryNormalize(SettingValue.Slider(number), out var normalized));
        Assert.Equal(SettingKind.Slider, normalized.Kind);
        return normalized.Number;
    }

    static SettingsModel Make(SettingDef def) => new(new[] { def }, new InMemoryFileStore());

    [Fact]
    public void Slider_values_snap_to_the_step_and_midpoints_round_away_from_zero()
    {
        var def = Volume();

        Assert.Equal(45, Normalized(def, 47));
        Assert.Equal(50, Normalized(def, 47.5));
        Assert.Equal(50, Normalized(def, 50));
    }

    [Fact]
    public void Slider_values_clamp_to_the_range()
    {
        var def = Volume();

        Assert.Equal(100, Normalized(def, 150));
        Assert.Equal(0, Normalized(def, -3));
    }

    [Fact]
    public void A_step_that_rounds_past_the_maximum_is_clamped_back_to_it()
    {
        var def = SettingDef.Slider("s", SettingCategory.Audio, "S", 0, 0, 10, 4);

        Assert.Equal(10, Normalized(def, 10));
        Assert.Equal(8, Normalized(def, 9));
    }

    [Fact]
    public void Steps_count_from_the_minimum_not_from_zero()
    {
        var def = SettingDef.Slider("s", SettingCategory.Display, "S", 1, 0.75, 1.5, 0.05);

        Assert.Equal(1.1, Normalized(def, 1.12), 9);
        Assert.Equal(0.75, Normalized(def, 0.76), 9);
    }

    [Fact]
    public void A_slider_without_a_step_is_only_rounded_to_six_places()
    {
        var def = SettingDef.Slider("s", SettingCategory.Audio, "S", 0, 0, 1, 0);

        Assert.Equal(0.123457, Normalized(def, 0.1234567891), 9);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_non_finite_slider_value_is_refused(double number)
    {
        Assert.False(Volume().TryNormalize(SettingValue.Slider(number), out _));
    }

    [Fact]
    public void A_value_of_the_wrong_kind_is_refused_and_returned_unchanged()
    {
        var offered = SettingValue.Toggle(true);

        Assert.False(Volume().TryNormalize(offered, out var normalized));
        Assert.Equal(offered, normalized);
    }

    [Fact]
    public void A_choice_must_be_one_of_the_listed_ids()
    {
        var def = SettingDef.Choice("c", SettingCategory.Audio, "C", "a", new SettingChoice("a", "A"), new SettingChoice("b", "B"));

        Assert.True(def.TryNormalize(SettingValue.Choice("b"), out var normalized));
        Assert.Equal(SettingValue.Choice("b"), normalized);
        Assert.False(def.TryNormalize(SettingValue.Choice("zzz"), out _));
        Assert.False(def.TryNormalize(SettingValue.Choice("B"), out _));
        Assert.False(def.TryNormalize(new SettingValue(SettingKind.Choice, false, 0, null!), out _));
    }

    [Fact]
    public void A_toggle_drops_any_stray_number_or_text()
    {
        var def = SettingDef.Toggle("t", SettingCategory.Audio, "T", false);

        Assert.True(def.TryNormalize(new SettingValue(SettingKind.Toggle, true, 99, "x"), out var normalized));
        Assert.Equal(SettingValue.Toggle(true), normalized);
    }

    [Fact]
    public void A_keybinding_value_keeps_its_code_and_turns_null_into_empty()
    {
        var def = new SettingDef("k", SettingCategory.Controls, "K", SettingKind.Keybinding, SettingValue.Binding("E"));

        Assert.True(def.TryNormalize(SettingValue.Binding("Q"), out var normalized));
        Assert.Equal(SettingValue.Binding("Q"), normalized);
        Assert.True(def.TryNormalize(new SettingValue(SettingKind.Keybinding, false, 0, null!), out normalized));
        Assert.Equal(SettingValue.Binding(""), normalized);
    }

    [Fact]
    public void Search_text_joins_label_keywords_description_and_category()
    {
        var plain = SettingDef.Toggle("display.vsync", SettingCategory.Display, "Vertical sync", true);
        var full = plain with { Keywords = "vsync tearing", Description = "Stops tearing" };

        Assert.Equal("Vertical sync   Display", plain.SearchText);
        Assert.Equal("Vertical sync vsync tearing Stops tearing Display", full.SearchText);
    }

    [Fact]
    public void Factories_set_kind_default_and_range()
    {
        var toggle = SettingDef.Toggle("t", SettingCategory.Gameplay, "T", true);
        var choice = SettingDef.Choice("c", SettingCategory.Gameplay, "C", "b", new SettingChoice("a", "A"), new SettingChoice("b", "B"));
        var slider = SettingDef.Slider("s", SettingCategory.Gameplay, "S", 3, 1, 9, 2);

        Assert.Equal(SettingKind.Toggle, toggle.Kind);
        Assert.Equal(SettingValue.Toggle(true), toggle.Default);
        Assert.Equal(SettingKind.Choice, choice.Kind);
        Assert.Equal(SettingValue.Choice("b"), choice.Default);
        Assert.Equal(new[] { "a", "b" }, new[] { choice.Choices[0].Id, choice.Choices[1].Id });
        Assert.Equal(SettingKind.Slider, slider.Kind);
        Assert.Equal(SettingValue.Slider(3), slider.Default);
        Assert.Equal((1d, 9d, 2d), (slider.Min, slider.Max, slider.Step));
        Assert.False(toggle.Risky);
        Assert.Empty(toggle.Choices);
    }

    [Fact]
    public void Value_factories_fill_only_the_field_of_their_kind()
    {
        Assert.Equal(new SettingValue(SettingKind.Toggle, true, 0, ""), SettingValue.Toggle(true));
        Assert.Equal(new SettingValue(SettingKind.Choice, false, 0, "id"), SettingValue.Choice("id"));
        Assert.Equal(new SettingValue(SettingKind.Slider, false, 2.5, ""), SettingValue.Slider(2.5));
        Assert.Equal(new SettingValue(SettingKind.Keybinding, false, 0, "E"), SettingValue.Binding("E"));
    }

    [Fact]
    public void A_model_refuses_a_definition_that_cannot_work()
    {
        var emptyId = SettingDef.Toggle(" ", SettingCategory.Audio, "T", true);
        var flatSlider = SettingDef.Slider("s", SettingCategory.Audio, "S", 5, 5, 5, 1);
        var noChoices = SettingDef.Choice("c", SettingCategory.Audio, "C", "a");
        var offStepDefault = SettingDef.Slider("o", SettingCategory.Audio, "O", 47, 0, 100, 5);

        Assert.Equal("Setting id is empty.", Assert.Throws<ArgumentException>(() => Make(emptyId)).Message);
        Assert.Equal("Slider s needs Max > Min.", Assert.Throws<ArgumentException>(() => Make(flatSlider)).Message);
        Assert.Equal("Choice c has no choices.", Assert.Throws<ArgumentException>(() => Make(noChoices)).Message);
        Assert.Equal("Default of o is not a valid value for it.", Assert.Throws<ArgumentException>(() => Make(offStepDefault)).Message);
    }

    [Fact]
    public void Bindable_action_defaults_are_read_per_device_and_slot()
    {
        var action = new BindableAction("a", "A", "Gameplay", "W", "Up", "Pad A", "Pad B");
        var bare = new BindableAction("b", "B", "Gameplay");

        Assert.Equal("W", action.DefaultFor(InputDevice.Keyboard, BindingSlot.Primary));
        Assert.Equal("Up", action.DefaultFor(InputDevice.Keyboard, BindingSlot.Secondary));
        Assert.Equal("Pad A", action.DefaultFor(InputDevice.Controller, BindingSlot.Primary));
        Assert.Equal("Pad B", action.DefaultFor(InputDevice.Controller, BindingSlot.Secondary));
        foreach (var device in Enum.GetValues<InputDevice>())
            foreach (var slot in Enum.GetValues<BindingSlot>())
                Assert.Null(bare.DefaultFor(device, slot));
    }
}

public class SettingsEffectsTests
{
    static SettingDef Def(string id) => DefaultSettingDefs.All.Single(d => d.Id == id);

    static T Only<T>(string id, SettingValue value) where T : SettingEffect =>
        Assert.IsType<T>(Assert.Single(SettingsEffects.Map(id, value)));

    [Fact]
    public void Every_default_setting_maps_to_at_least_one_effect()
    {
        foreach (var def in DefaultSettingDefs.All)
            Assert.True(SettingsEffects.Map(def.Id, def.Default).Count >= 1, $"{def.Id} has no effect mapping");
    }

    [Fact]
    public void Every_value_a_setting_can_take_maps_to_an_effect()
    {
        foreach (var def in DefaultSettingDefs.All)
        {
            var values = def.Kind switch
            {
                SettingKind.Toggle => new[] { SettingValue.Toggle(false), SettingValue.Toggle(true) },
                SettingKind.Slider => new[] { SettingValue.Slider(def.Min), SettingValue.Slider(def.Max) },
                SettingKind.Choice => def.Choices.Select(c => SettingValue.Choice(c.Id)).ToArray(),
                _ => new SettingValue[0],
            };
            foreach (var value in values)
                Assert.True(SettingsEffects.Map(def.Id, value).Count >= 1, $"{def.Id} has no effect for {value}");
        }
    }

    [Fact]
    public void Unknown_ids_and_mismatched_values_give_no_effect()
    {
        Assert.Empty(SettingsEffects.Map("no.such.setting", SettingValue.Toggle(true)));
        Assert.Empty(SettingsEffects.Map("display.vsync", SettingValue.Slider(1)));
        Assert.Empty(SettingsEffects.Map("audio.master", SettingValue.Slider(double.NaN)));
        Assert.Empty(SettingsEffects.Map("display.mode", SettingValue.Choice("bogus")));
        Assert.Empty(SettingsEffects.Map("graphics.quality", SettingValue.Choice("bogus")));
        Assert.Empty(SettingsEffects.Map("display.fps_limit", SettingValue.Choice("fast")));
    }

    [Fact]
    public void Window_mode_choices_map_one_to_one()
    {
        Assert.Equal(WindowModeKind.Windowed, Only<SetWindowMode>("display.mode", SettingValue.Choice("windowed")).Mode);
        Assert.Equal(WindowModeKind.Borderless, Only<SetWindowMode>("display.mode", SettingValue.Choice("borderless")).Mode);
        Assert.Equal(WindowModeKind.Fullscreen, Only<SetWindowMode>("display.mode", SettingValue.Choice("fullscreen")).Mode);
    }

    [Fact]
    public void Toggles_carry_their_flag()
    {
        Assert.Equal(new SetVSync(true), Only<SetVSync>("display.vsync", SettingValue.Toggle(true)));
        Assert.Equal(new SetVSync(false), Only<SetVSync>("display.vsync", SettingValue.Toggle(false)));
        Assert.Equal(new SetSubtitles(false), Only<SetSubtitles>("access.subtitles", SettingValue.Toggle(false)));
        Assert.Equal(new SetColourBlindPalette(true), Only<SetColourBlindPalette>("access.high_contrast", SettingValue.Toggle(true)));
        Assert.Equal(new SetInvertY(true), Only<SetInvertY>("controls.invert_y", SettingValue.Toggle(true)));
        Assert.Equal(new SetFullReplies(true), Only<SetFullReplies>("access.full_replies", SettingValue.Toggle(true)));
        Assert.Equal(SettingValue.Toggle(false), Def("access.full_replies").Default);
        Assert.Equal(new SetMuteWhenUnfocused(true), Only<SetMuteWhenUnfocused>("audio.mute_unfocused", SettingValue.Toggle(true)));
    }

    [Fact]
    public void Anti_aliasing_toggle_maps_to_msaa_samples()
    {
        Assert.Equal(SettingsEffects.MsaaOnSamples, Only<SetMsaa>("graphics.anti_aliasing", SettingValue.Toggle(true)).Samples);
        Assert.Equal(0, Only<SetMsaa>("graphics.anti_aliasing", SettingValue.Toggle(false)).Samples);
    }

    [Fact]
    public void Frame_rate_limit_parses_the_choice_and_zero_means_unlimited()
    {
        Assert.Equal(120, Only<SetFpsLimit>("display.fps_limit", SettingValue.Choice("120")).Fps);
        Assert.Equal(0, Only<SetFpsLimit>("display.fps_limit", SettingValue.Choice("0")).Fps);
    }

    [Fact]
    public void Volume_sliders_convert_percent_to_zero_to_one()
    {
        Assert.Equal(0.8, Only<SetMasterVolume>("audio.master", SettingValue.Slider(80)).Linear, 6);
        Assert.Equal(0.0, Only<SetMasterVolume>("audio.master", SettingValue.Slider(0)).Linear, 6);
        Assert.Equal(1.0, Only<SetMasterVolume>("audio.master", SettingValue.Slider(100)).Linear, 6);
        Assert.Equal(1.0, Only<SetMasterVolume>("audio.master", SettingValue.Slider(250)).Linear, 6);

        var music = Only<SetBusVolume>("audio.music", SettingValue.Slider(70));
        Assert.Equal(SettingsEffects.MusicBus, music.Bus);
        Assert.Equal(0.7, music.Linear, 6);
        Assert.Equal(SettingsEffects.EffectsBus, Only<SetBusVolume>("audio.effects", SettingValue.Slider(10)).Bus);
        Assert.Equal(SettingsEffects.VoiceBus, Only<SetBusVolume>("audio.voice", SettingValue.Slider(10)).Bus);
    }

    [Fact]
    public void Linear_to_db_is_twenty_log_ten_with_an_audible_floor()
    {
        Assert.Equal(0.0, SettingsEffects.LinearToDb(1), 6);
        Assert.Equal(-6.0206, SettingsEffects.LinearToDb(0.5), 3);
        Assert.Equal(SettingsEffects.SilenceDb, SettingsEffects.LinearToDb(0));
        Assert.Equal(SettingsEffects.SilenceDb, SettingsEffects.LinearToDb(0.00001));
        Assert.Equal(SettingsEffects.SilenceDb, SettingsEffects.LinearToDb(double.NaN));
    }

    [Fact]
    public void Render_and_interface_scale_convert_to_factors()
    {
        Assert.Equal(0.5, Only<SetRenderScale>("display.render_scale", SettingValue.Slider(50)).Scale, 6);
        Assert.Equal(1.0, Only<SetRenderScale>("display.render_scale", SettingValue.Slider(100)).Scale, 6);
        Assert.Equal(1.25, Only<SetUiScale>("display.ui_scale", SettingValue.Slider(1.25)).Scale, 6);
        Assert.Equal(1.4, Only<SetHudScale>("access.text_scale", SettingValue.Slider(1.4)).Scale, 6);
    }

    [Fact]
    public void Mouse_sensitivity_and_dead_zone_are_relative_to_their_defaults()
    {
        Assert.Equal(Def("controls.mouse_sensitivity").Default.Number, SettingsEffects.MouseSensitivityBaseline);
        Assert.Equal(Def("controls.stick_deadzone").Default.Number, SettingsEffects.StickDeadzoneBaseline);

        Assert.Equal(1.0, Only<SetMouseSensitivity>("controls.mouse_sensitivity", Def("controls.mouse_sensitivity").Default).Scale, 6);
        Assert.Equal(2.0, Only<SetMouseSensitivity>("controls.mouse_sensitivity", SettingValue.Slider(100)).Scale, 6);
        Assert.Equal(0.02, Only<SetMouseSensitivity>("controls.mouse_sensitivity", SettingValue.Slider(1)).Scale, 6);
        Assert.Equal(1.0, Only<SetStickDeadzone>("controls.stick_deadzone", Def("controls.stick_deadzone").Default).Scale, 6);
        Assert.Equal(4.0, Only<SetStickDeadzone>("controls.stick_deadzone", SettingValue.Slider(40)).Scale, 6);
        Assert.Equal(0.0, Only<SetStickDeadzone>("controls.stick_deadzone", SettingValue.Slider(0)).Scale, 6);
    }

    [Fact]
    public void Quality_preset_lowers_detail_as_the_threshold_rises()
    {
        var low = Only<SetMeshDetail>("graphics.quality", SettingValue.Choice("low")).LodThreshold;
        var medium = Only<SetMeshDetail>("graphics.quality", SettingValue.Choice("medium")).LodThreshold;
        var high = Only<SetMeshDetail>("graphics.quality", SettingValue.Choice("high")).LodThreshold;
        var ultra = Only<SetMeshDetail>("graphics.quality", SettingValue.Choice("ultra")).LodThreshold;
        Assert.True(low > medium && medium > high && high > ultra);
        Assert.Equal(1.0, high);
    }

    [Fact]
    public void Shadow_choices_map_to_levels_and_view_distance_to_a_fraction()
    {
        Assert.Equal(ShadowLevel.Off, Only<SetShadowQuality>("graphics.shadows", SettingValue.Choice("off")).Level);
        Assert.Equal(ShadowLevel.High, Only<SetShadowQuality>("graphics.shadows", SettingValue.Choice("high")).Level);
        Assert.Equal(0.7, Only<SetViewDistance>("graphics.view_distance", SettingValue.Slider(70)).Fraction, 6);
    }

    [Fact]
    public void Ambient_occlusion_and_global_illumination_choices_map_to_their_levels()
    {
        Assert.Equal(AmbientOcclusionLevel.Auto, Only<SetAmbientOcclusion>("graphics.ambient_occlusion", SettingValue.Choice("auto")).Level);
        Assert.Equal(AmbientOcclusionLevel.Off, Only<SetAmbientOcclusion>("graphics.ambient_occlusion", SettingValue.Choice("off")).Level);
        Assert.Equal(AmbientOcclusionLevel.Low, Only<SetAmbientOcclusion>("graphics.ambient_occlusion", SettingValue.Choice("low")).Level);
        Assert.Equal(AmbientOcclusionLevel.Medium, Only<SetAmbientOcclusion>("graphics.ambient_occlusion", SettingValue.Choice("medium")).Level);
        Assert.Equal(AmbientOcclusionLevel.High, Only<SetAmbientOcclusion>("graphics.ambient_occlusion", SettingValue.Choice("high")).Level);

        Assert.Equal(GlobalIlluminationLevel.Auto, Only<SetGlobalIllumination>("graphics.global_illumination", SettingValue.Choice("auto")).Level);
        Assert.Equal(GlobalIlluminationLevel.Off, Only<SetGlobalIllumination>("graphics.global_illumination", SettingValue.Choice("off")).Level);
        Assert.Equal(GlobalIlluminationLevel.Ssgi, Only<SetGlobalIllumination>("graphics.global_illumination", SettingValue.Choice("ssgi")).Level);
        Assert.Equal(GlobalIlluminationLevel.Ddgi, Only<SetGlobalIllumination>("graphics.global_illumination", SettingValue.Choice("ddgi")).Level);
        Assert.Equal(GlobalIlluminationLevel.High, Only<SetGlobalIllumination>("graphics.global_illumination", SettingValue.Choice("high")).Level);
    }

    [Fact]
    public void Startup_plan_is_empty_when_every_setting_is_at_its_default()
    {
        var model = new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore());
        Assert.Empty(SettingsEffects.StartupIds(model.Definitions, model.AppliedValue));
    }

    [Fact]
    public void Startup_plan_lists_exactly_the_saved_non_default_settings()
    {
        var store = new InMemoryFileStore();
        var first = new SettingsModel(DefaultSettingDefs.All, store);
        Assert.True(first.Set("display.vsync", SettingValue.Toggle(false)));
        first.Apply();

        var second = new SettingsModel(DefaultSettingDefs.All, store);
        Assert.Equal(new[] { "display.vsync" }, SettingsEffects.StartupIds(second.Definitions, second.AppliedValue).ToArray());
    }

    [Fact]
    public void Gameplay_choices_pass_through()
    {
        Assert.Equal("survival", Only<SetDifficulty>("gameplay.difficulty", SettingValue.Choice("survival")).Level);
        Assert.Equal(20, Only<SetAutosaveInterval>("gameplay.autosave_interval", SettingValue.Choice("20")).Minutes);
        Assert.Equal("large", Only<SetSubtitleSize>("access.subtitle_size", SettingValue.Choice("large")).Size);
    }

    [Fact]
    public void Pitch_sign_flips_only_when_vertical_look_is_inverted()
    {
        Assert.Equal(1.0, SettingsEffects.PitchSign(false), 6);
        Assert.Equal(-1.0, SettingsEffects.PitchSign(true), 6);
        Assert.Equal(new SetInvertY(false), Only<SetInvertY>("controls.invert_y", Def("controls.invert_y").Default));
    }

    [Fact]
    public void Reduce_motion_dims_the_damage_flash_and_off_leaves_it_alone()
    {
        Assert.Equal(1.0, SettingsEffects.FlashAlphaScale(false), 6);
        Assert.Equal(SettingsEffects.ReducedMotionFlashFactor, SettingsEffects.FlashAlphaScale(true), 6);
        Assert.InRange(SettingsEffects.ReducedMotionFlashFactor, 0.01, 0.99);
        Assert.Equal(new SetReduceMotion(true), Only<SetReduceMotion>("access.reduce_motion", SettingValue.Toggle(true)));
    }

    [Fact]
    public void Subtitle_size_grows_with_the_choice_and_medium_is_the_unscaled_default()
    {
        var small = SettingsEffects.SubtitleSizeFactor("small");
        var medium = SettingsEffects.SubtitleSizeFactor("medium");
        var large = SettingsEffects.SubtitleSizeFactor("large");
        Assert.Equal(1.0, medium, 6);
        Assert.True(small < medium && medium < large);
        Assert.Equal(1.0, SettingsEffects.SubtitleSizeFactor("bogus"), 6);
        Assert.Equal(1.0, SettingsEffects.SubtitleSizeFactor(null), 6);
        Assert.Equal(Def("access.subtitle_size").Choices.Count,
            Def("access.subtitle_size").Choices.Select(c => SettingsEffects.SubtitleSizeFactor(c.Id)).Distinct().Count());
    }
}

public class SettingsEffectsBoundaryTests
{
    static T Only<T>(string id, SettingValue value) where T : SettingEffect =>
        Assert.IsType<T>(Assert.Single(SettingsEffects.Map(id, value)));

    [Theory]
    [InlineData(-5, 0.25)]
    [InlineData(10, 0.25)]
    [InlineData(25, 0.25)]
    [InlineData(75, 0.75)]
    [InlineData(100, 1.0)]
    [InlineData(250, 1.0)]
    public void Render_scale_is_percent_clamped_to_a_quarter_through_one(double percent, double expected)
    {
        Assert.Equal(expected, Only<SetRenderScale>("display.render_scale", SettingValue.Slider(percent)).Scale, 6);
    }

    [Theory]
    [InlineData(0.1, 0.5)]
    [InlineData(0.5, 0.5)]
    [InlineData(1.0, 1.0)]
    [InlineData(2.0, 2.0)]
    [InlineData(3.0, 2.0)]
    public void Interface_scale_is_clamped_to_half_through_two(double value, double expected)
    {
        Assert.Equal(expected, Only<SetUiScale>("display.ui_scale", SettingValue.Slider(value)).Scale, 6);
    }

    [Theory]
    [InlineData(-20, 0.0)]
    [InlineData(35, 0.35)]
    [InlineData(150, 1.0)]
    public void View_distance_and_every_volume_clamp_percent_to_zero_through_one(double percent, double expected)
    {
        Assert.Equal(expected, Only<SetViewDistance>("graphics.view_distance", SettingValue.Slider(percent)).Fraction, 6);
        Assert.Equal(expected, Only<SetMasterVolume>("audio.master", SettingValue.Slider(percent)).Linear, 6);
        Assert.Equal(expected, Only<SetBusVolume>("audio.music", SettingValue.Slider(percent)).Linear, 6);
        Assert.Equal(expected, Only<SetBusVolume>("audio.effects", SettingValue.Slider(percent)).Linear, 6);
        Assert.Equal(expected, Only<SetBusVolume>("audio.voice", SettingValue.Slider(percent)).Linear, 6);
    }

    [Fact]
    public void Infinite_slider_values_give_no_effect_for_every_slider()
    {
        foreach (var id in new[]
                 {
                     "display.render_scale", "display.ui_scale", "graphics.view_distance", "audio.master", "audio.music",
                     "audio.effects", "audio.voice", "controls.mouse_sensitivity", "controls.stick_deadzone", "access.text_scale",
                 })
        {
            Assert.Empty(SettingsEffects.Map(id, SettingValue.Slider(double.PositiveInfinity)));
            Assert.Empty(SettingsEffects.Map(id, SettingValue.Slider(double.NegativeInfinity)));
            Assert.Empty(SettingsEffects.Map(id, SettingValue.Slider(double.NaN)));
        }
    }

    [Fact]
    public void A_value_of_the_wrong_kind_gives_no_effect()
    {
        Assert.Empty(SettingsEffects.Map("display.mode", SettingValue.Toggle(true)));
        Assert.Empty(SettingsEffects.Map("display.render_scale", SettingValue.Choice("50")));
        Assert.Empty(SettingsEffects.Map("gameplay.autosave", SettingValue.Choice("true")));
        Assert.Empty(SettingsEffects.Map("gameplay.autosave_interval", SettingValue.Slider(10)));
        Assert.Empty(SettingsEffects.Map("access.text_scale", SettingValue.Toggle(true)));
        Assert.Empty(SettingsEffects.Map("controls.vibration", SettingValue.Binding("X")));
    }

    [Fact]
    public void An_empty_choice_gives_no_effect_for_every_choice_setting()
    {
        foreach (var id in new[]
                 {
                     "display.mode", "display.fps_limit", "graphics.quality", "graphics.shadows",
                     "graphics.ambient_occlusion", "graphics.global_illumination", "gameplay.difficulty",
                     "gameplay.autosave_interval", "access.subtitle_size",
                 })
            Assert.Empty(SettingsEffects.Map(id, SettingValue.Choice("")));
    }

    [Theory]
    [InlineData("low", 4.0)]
    [InlineData("medium", 2.0)]
    [InlineData("high", 1.0)]
    [InlineData("ultra", 0.5)]
    public void Mesh_detail_presets_map_to_their_lod_thresholds(string choice, double expected)
    {
        Assert.Equal(expected, Only<SetMeshDetail>("graphics.quality", SettingValue.Choice(choice)).LodThreshold);
    }

    [Theory]
    [InlineData("off", ShadowLevel.Off)]
    [InlineData("low", ShadowLevel.Low)]
    [InlineData("medium", ShadowLevel.Medium)]
    [InlineData("high", ShadowLevel.High)]
    public void Shadow_choices_map_one_to_one(string choice, ShadowLevel expected)
    {
        Assert.Equal(expected, Only<SetShadowQuality>("graphics.shadows", SettingValue.Choice(choice)).Level);
    }

    [Fact]
    public void Choice_ids_are_case_sensitive_and_unlisted_ones_give_no_effect()
    {
        Assert.Empty(SettingsEffects.Map("graphics.shadows", SettingValue.Choice("Off")));
        Assert.Empty(SettingsEffects.Map("graphics.shadows", SettingValue.Choice("ultra")));
        Assert.Empty(SettingsEffects.Map("graphics.quality", SettingValue.Choice("Ultra")));
        Assert.Empty(SettingsEffects.Map("graphics.quality", SettingValue.Choice("off")));
        Assert.Empty(SettingsEffects.Map("graphics.ambient_occlusion", SettingValue.Choice("ssao")));
        Assert.Empty(SettingsEffects.Map("graphics.global_illumination", SettingValue.Choice("sdfgi")));
        Assert.Empty(SettingsEffects.Map("display.mode", SettingValue.Choice("Windowed")));
    }

    [Theory]
    [InlineData("060", 60)]
    [InlineData("144", 144)]
    public void Frame_rate_limit_accepts_plain_digits(string choice, int expected)
    {
        Assert.Equal(expected, Only<SetFpsLimit>("display.fps_limit", SettingValue.Choice(choice)).Fps);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("+60")]
    [InlineData(" 60")]
    [InlineData("60 ")]
    [InlineData("1.5")]
    [InlineData("99999999999")]
    public void Frame_rate_limit_rejects_anything_but_plain_digits(string choice)
    {
        Assert.Empty(SettingsEffects.Map("display.fps_limit", SettingValue.Choice(choice)));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData("abc")]
    [InlineData("5.5")]
    public void Autosave_interval_needs_a_positive_whole_number_of_minutes(string choice)
    {
        Assert.Empty(SettingsEffects.Map("gameplay.autosave_interval", SettingValue.Choice(choice)));
    }

    [Fact]
    public void Autosave_interval_keeps_a_positive_value()
    {
        Assert.Equal(1, Only<SetAutosaveInterval>("gameplay.autosave_interval", SettingValue.Choice("1")).Minutes);
        Assert.Equal(15, Only<SetAutosaveInterval>("gameplay.autosave_interval", SettingValue.Choice("15")).Minutes);
    }

    [Fact]
    public void Remaining_toggles_carry_their_flag()
    {
        Assert.Equal(new SetAutosave(true), Only<SetAutosave>("gameplay.autosave", SettingValue.Toggle(true)));
        Assert.Equal(new SetAutosave(false), Only<SetAutosave>("gameplay.autosave", SettingValue.Toggle(false)));
        Assert.Equal(new SetTutorialHints(true), Only<SetTutorialHints>("gameplay.hints", SettingValue.Toggle(true)));
        Assert.Equal(new SetTutorialHints(false), Only<SetTutorialHints>("gameplay.hints", SettingValue.Toggle(false)));
        Assert.Equal(new SetVibration(true), Only<SetVibration>("controls.vibration", SettingValue.Toggle(true)));
        Assert.Equal(new SetVibration(false), Only<SetVibration>("controls.vibration", SettingValue.Toggle(false)));
        Assert.Equal(new SetReduceMotion(false), Only<SetReduceMotion>("access.reduce_motion", SettingValue.Toggle(false)));
        Assert.Equal(new SetMuteWhenUnfocused(false), Only<SetMuteWhenUnfocused>("audio.mute_unfocused", SettingValue.Toggle(false)));
        Assert.Equal(new SetColourBlindPalette(false), Only<SetColourBlindPalette>("access.high_contrast", SettingValue.Toggle(false)));
        Assert.Equal(new SetInvertY(false), Only<SetInvertY>("controls.invert_y", SettingValue.Toggle(false)));
    }

    [Fact]
    public void Subtitle_size_factors_are_exact_and_case_sensitive()
    {
        Assert.Equal(0.8, SettingsEffects.SubtitleSizeFactor("small"));
        Assert.Equal(1.35, SettingsEffects.SubtitleSizeFactor("large"));
        Assert.Equal(1.0, SettingsEffects.SubtitleSizeFactor("medium"));
        Assert.Equal(1.0, SettingsEffects.SubtitleSizeFactor(""));
        Assert.Equal(1.0, SettingsEffects.SubtitleSizeFactor("Large"));
    }

    [Fact]
    public void Linear_to_db_handles_gain_attenuation_and_the_floor_boundary()
    {
        Assert.Equal(20.0, SettingsEffects.LinearToDb(10), 6);
        Assert.Equal(-20.0, SettingsEffects.LinearToDb(0.1), 6);
        Assert.Equal(-40.0, SettingsEffects.LinearToDb(0.01), 6);
        Assert.Equal(-80.0, SettingsEffects.LinearToDb(0.0001), 6);
        Assert.Equal(SettingsEffects.SilenceDb, SettingsEffects.LinearToDb(-1));
        Assert.Equal(SettingsEffects.SilenceDb, SettingsEffects.LinearToDb(double.NegativeInfinity));
    }

    [Fact]
    public void Startup_ids_list_only_the_definitions_whose_applied_value_differs_in_definition_order()
    {
        var defs = new[]
        {
            SettingDef.Toggle("t", SettingCategory.Display, "T", false),
            SettingDef.Slider("s", SettingCategory.Audio, "S", 5, 0, 10, 1),
            SettingDef.Choice("c", SettingCategory.Gameplay, "C", "a", new SettingChoice("a", "A"), new SettingChoice("b", "B")),
        };

        Assert.Empty(SettingsEffects.StartupIds(defs, id => defs.Single(d => d.Id == id).Default));

        Assert.Equal(new[] { "t", "c" }, SettingsEffects.StartupIds(defs, id => id switch
        {
            "t" => SettingValue.Toggle(true),
            "c" => SettingValue.Choice("b"),
            _ => defs.Single(d => d.Id == id).Default,
        }).ToArray());

        Assert.Equal(new[] { "s" }, SettingsEffects.StartupIds(defs, id => id == "s"
            ? SettingValue.Slider(6)
            : defs.Single(d => d.Id == id).Default).ToArray());
    }

    [Fact]
    public void Startup_ids_treat_a_value_of_another_kind_as_changed_and_an_empty_list_as_nothing()
    {
        var defs = new[] { SettingDef.Toggle("t", SettingCategory.Display, "T", false) };

        Assert.Equal(new[] { "t" }, SettingsEffects.StartupIds(defs, _ => SettingValue.Slider(0)).ToArray());
        Assert.Empty(SettingsEffects.StartupIds(new SettingDef[0], _ => SettingValue.Toggle(true)));
    }
}

public class SettingsInputDefaultsTests
{
    static BindableAction Action(string id) => DefaultBindableActions.All.Single(a => a.Id == id);

    [Fact]
    public void Quick_save_and_quick_load_keep_the_classic_function_keys()
    {
        Assert.Equal("F5", Action("quick_save").KeyboardPrimary);
        Assert.Equal("F9", Action("quick_load").KeyboardPrimary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_bindings_do_not_repeat_within_a_context(bool controller)
    {
        foreach (var group in DefaultBindableActions.All.GroupBy(a => a.Context))
        {
            var codes = group
                .SelectMany(a => controller
                    ? new[] { a.ControllerPrimary, a.ControllerSecondary }
                    : new[] { a.KeyboardPrimary, a.KeyboardSecondary })
                .Where(c => !string.IsNullOrEmpty(c))
                .Select(c => c!.ToUpperInvariant())
                .ToList();
            Assert.Equal(codes.Count, codes.Distinct().Count());
        }
    }
}

public class SettingsKeyBindingTests
{
    const InputDevice Kb = InputDevice.Keyboard;
    const InputDevice Pad = InputDevice.Controller;
    const BindingSlot P = BindingSlot.Primary;
    const BindingSlot S = BindingSlot.Secondary;

    static BindableAction[] Actions() => new[]
    {
        new BindableAction("jump", "Jump", "Game", "Space", null, "JoyA"),
        new BindableAction("use", "Use", "Game", "E", "F", "JoyX"),
        new BindableAction("accept", "Accept", "Menu", "E", null, "JoyA"),
    };

    static KeyBindingModel Make(InMemoryFileStore? store = null) => new(Actions(), store ?? new InMemoryFileStore());

    [Fact]
    public void Capturing_a_free_key_binds_it_and_returns_to_idle()
    {
        var model = Make();
        Assert.True(model.BeginCapture("jump", Kb, P));
        Assert.Equal(CaptureState.Listening, model.State);

        Assert.Equal(CaptureOutcome.Bound, model.Capture("G"));

        Assert.Equal("G", model.Get("jump", Kb, P));
        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Null(model.Target);
        Assert.False(model.IsDefault("jump", Kb));
    }

    [Fact]
    public void Changed_fires_once_per_committed_edit_and_not_for_cancelled_or_pending_ones()
    {
        var model = Make();
        var raised = 0;
        model.Changed += () => raised++;

        model.BeginCapture("jump", Kb, P);
        model.Capture("E");
        model.Resolve(ConflictResolution.Cancel);
        Assert.Equal(0, raised);

        model.BeginCapture("jump", Kb, P);
        model.Capture("G");
        Assert.Equal(1, raised);
        model.Unbind("jump", Kb, P);
        Assert.Equal(2, raised);
        model.Reset("jump", Kb);
        Assert.Equal(3, raised);
        model.ResetDevice(Kb);
        Assert.Equal(4, raised);
        model.ResetAll();
        Assert.Equal(5, raised);
    }

    [Fact]
    public void Conflicts_are_found_case_insensitively_within_the_same_context_and_device_only()
    {
        var model = Make();

        var conflicts = model.FindConflicts("jump", Kb, P, "e");

        var holder = Assert.Single(conflicts);
        Assert.Equal(new BindingRef("use", Kb, P), holder);
        Assert.Empty(model.FindConflicts("jump", Pad, P, "e"));
        Assert.Empty(model.FindConflicts("use", Kb, P, "E"));
    }

    [Fact]
    public void A_conflicting_capture_waits_for_a_resolution_and_changes_nothing_yet()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);

        Assert.Equal(CaptureOutcome.Conflict, model.Capture("E"));

        Assert.Equal(CaptureState.Resolving, model.State);
        Assert.Equal("E", model.PendingCode);
        Assert.Equal(new[] { new BindingRef("use", Kb, P) }, model.Conflicts.ToArray());
        Assert.Equal("Space", model.Get("jump", Kb, P));
        Assert.Equal("E", model.Get("use", Kb, P));
        Assert.Equal(CaptureOutcome.Ignored, model.Capture("X"));
    }

    [Fact]
    public void Swap_gives_the_other_action_the_previous_binding_of_the_target_slot()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);
        model.Capture("E");

        Assert.True(model.Resolve(ConflictResolution.Swap));

        Assert.Equal("E", model.Get("jump", Kb, P));
        Assert.Equal("Space", model.Get("use", Kb, P));
        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Equal("E", model.Get("accept", Kb, P));
    }

    [Fact]
    public void Unbind_clears_the_other_action_and_cancel_changes_nothing()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);
        model.Capture("E");
        Assert.True(model.Resolve(ConflictResolution.Unbind));
        Assert.Equal("E", model.Get("jump", Kb, P));
        Assert.Null(model.Get("use", Kb, P));

        model.BeginCapture("jump", Kb, S);
        model.Capture("F");
        Assert.True(model.Resolve(ConflictResolution.Cancel));
        Assert.Null(model.Get("jump", Kb, S));
        Assert.Equal("F", model.Get("use", Kb, S));
        Assert.Equal(CaptureState.Idle, model.State);
        Assert.False(model.Resolve(ConflictResolution.Swap));
    }

    [Fact]
    public void Two_slots_of_the_same_action_conflict_and_swap_with_each_other()
    {
        var model = Make();
        model.BeginCapture("use", Kb, P);

        Assert.Equal(CaptureOutcome.Conflict, model.Capture("F"));
        model.Resolve(ConflictResolution.Swap);

        Assert.Equal("F", model.Get("use", Kb, P));
        Assert.Equal("E", model.Get("use", Kb, S));
    }

    [Fact]
    public void Keyboard_and_controller_bindings_never_conflict_with_each_other()
    {
        var model = Make();

        model.BeginCapture("use", Kb, S);
        Assert.Equal(CaptureOutcome.Bound, model.Capture("JoyA"));
        model.BeginCapture("use", Pad, S);
        Assert.Equal(CaptureOutcome.Bound, model.Capture("Space"));

        Assert.Equal("JoyA", model.Get("use", Kb, S));
        Assert.Equal("Space", model.Get("use", Pad, S));
        Assert.Equal("JoyA", model.Get("jump", Pad, P));
    }

    [Fact]
    public void Rebinding_the_same_key_to_the_same_slot_is_not_a_conflict()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);

        Assert.Equal(CaptureOutcome.Bound, model.Capture("space"));
    }

    [Fact]
    public void Escape_cancels_a_keyboard_capture_and_idle_or_blank_input_is_ignored()
    {
        var model = Make();
        Assert.Equal(CaptureOutcome.Ignored, model.Capture("G"));
        model.BeginCapture("jump", Kb, P);
        Assert.Equal(CaptureOutcome.Ignored, model.Capture("  "));
        Assert.Equal(CaptureState.Listening, model.State);

        Assert.Equal(CaptureOutcome.Cancelled, model.Capture("Escape"));

        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Equal("Space", model.Get("jump", Kb, P));
    }

    [Fact]
    public void A_listening_capture_times_out_but_a_pending_resolution_does_not()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);
        Assert.False(model.Tick(7.5));
        Assert.True(model.Tick(0.5));
        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Equal(CaptureOutcome.Ignored, model.Capture("G"));

        model.BeginCapture("jump", Kb, P);
        model.Capture("E");
        Assert.False(model.Tick(1000));
        Assert.Equal(CaptureState.Resolving, model.State);
    }

    [Fact]
    public void Capture_seconds_left_counts_down_while_listening_and_cancelling_ends_any_capture()
    {
        var model = Make();
        Assert.Equal(0, model.CaptureSecondsLeft);

        model.BeginCapture("jump", Kb, P);
        Assert.Equal(8, model.CaptureSecondsLeft);
        Assert.False(model.Tick(3));
        Assert.Equal(5, model.CaptureSecondsLeft);
        Assert.False(model.Tick(double.NaN));
        Assert.Equal(5, model.CaptureSecondsLeft);
        model.CancelCapture();
        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Null(model.Target);
        Assert.Equal(0, model.CaptureSecondsLeft);

        model.BeginCapture("jump", Kb, P);
        Assert.Equal(CaptureOutcome.Conflict, model.Capture("E"));
        Assert.Equal(0, model.CaptureSecondsLeft);
        model.CancelCapture();
        Assert.Equal(CaptureState.Idle, model.State);
        Assert.Null(model.PendingCode);
        Assert.Empty(model.Conflicts);
        Assert.Equal("Space", model.Get("jump", Kb, P));
        Assert.Equal("E", model.Get("use", Kb, P));
    }

    [Fact]
    public void Beginning_a_new_capture_discards_a_pending_resolution_and_unknown_actions_are_refused()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);
        model.Capture("E");

        Assert.True(model.BeginCapture("jump", Kb, S));

        Assert.Equal(CaptureState.Listening, model.State);
        Assert.Empty(model.Conflicts);
        Assert.Null(model.PendingCode);
        Assert.False(model.BeginCapture("nope", Kb, P));
    }

    [Fact]
    public void Reset_restores_defaults_and_unbinds_other_actions_that_took_the_default_key()
    {
        var model = Make();
        model.BeginCapture("jump", Kb, P);
        model.Capture("E");
        model.Resolve(ConflictResolution.Unbind);
        model.BeginCapture("use", Kb, P);
        model.Capture("Space");
        Assert.Equal("E", model.Get("jump", Kb, P));

        var displaced = model.Reset("jump", Kb);

        Assert.Equal("Space", model.Get("jump", Kb, P));
        Assert.Equal(new[] { new BindingRef("use", Kb, P) }, displaced.ToArray());
        Assert.Null(model.Get("use", Kb, P));
        Assert.True(model.IsDefault("jump", Kb));
    }

    [Fact]
    public void Unbind_clears_a_slot_and_reset_device_and_reset_all_are_scoped()
    {
        var model = Make();
        model.Unbind("use", Kb, S);
        model.BeginCapture("jump", Pad, P);
        model.Capture("JoyB");
        Assert.Null(model.Get("use", Kb, S));

        model.ResetDevice(Kb);
        Assert.Equal("F", model.Get("use", Kb, S));
        Assert.Equal("JoyB", model.Get("jump", Pad, P));

        model.ResetAll();
        Assert.Equal("JoyA", model.Get("jump", Pad, P));
        Assert.True(Actions().All(a => model.IsDefault(a.Id, Kb) && model.IsDefault(a.Id, Pad)));
    }

    [Fact]
    public void Bindings_including_unbound_slots_persist_and_reload()
    {
        var store = new InMemoryFileStore();
        var model = Make(store);
        Assert.Equal(SettingsLoadResult.NoFile, model.LoadResult);
        model.BeginCapture("jump", Kb, S);
        model.Capture("J");
        model.Unbind("use", Kb, P);
        model.BeginCapture("jump", Pad, P);
        model.Capture("JoyB");

        var loaded = Make(store);

        Assert.Equal(SettingsLoadResult.Loaded, loaded.LoadResult);
        Assert.Equal("J", loaded.Get("jump", Kb, S));
        Assert.Null(loaded.Get("use", Kb, P));
        Assert.Equal("F", loaded.Get("use", Kb, S));
        Assert.Equal("JoyB", loaded.Get("jump", Pad, P));
    }

    [Fact]
    public void Corrupt_or_malformed_files_fall_back_to_defaults_and_unknown_actions_are_dropped()
    {
        var corrupt = new InMemoryFileStore();
        corrupt.Files[KeyBindingModel.FileName] = "[[[";
        var model = Make(corrupt);
        Assert.Equal(SettingsLoadResult.Corrupt, model.LoadResult);
        Assert.Equal("Space", model.Get("jump", Kb, P));

        var partial = new InMemoryFileStore();
        partial.Files[KeyBindingModel.FileName] =
            "{\"keyboard\":{\"jump\":[\"G\",null],\"use\":[\"X\"],\"ghost\":[\"Q\",null],\"accept\":[5,null]}}";
        var loaded = Make(partial);
        Assert.Equal(SettingsLoadResult.Loaded, loaded.LoadResult);
        Assert.Equal("G", loaded.Get("jump", Kb, P));
        Assert.Null(loaded.Get("jump", Kb, S));
        Assert.Equal("E", loaded.Get("use", Kb, P));
        Assert.Equal("E", loaded.Get("accept", Kb, P));
    }

    [Fact]
    public void Construction_rejects_duplicate_or_blank_action_ids()
    {
        var duplicate = new[] { new BindableAction("a", "A", "Game"), new BindableAction("a", "B", "Game") };
        var blank = new[] { new BindableAction(" ", "A", "Game") };

        Assert.Throws<ArgumentException>(() => new KeyBindingModel(duplicate, new InMemoryFileStore()));
        Assert.Throws<ArgumentException>(() => new KeyBindingModel(blank, new InMemoryFileStore()));
    }

    [Fact]
    public void Unbinding_an_unknown_action_is_a_no_op_and_leaves_known_actions_working()
    {
        var store = new InMemoryFileStore();
        var model = Make(store);

        Assert.False(model.Unbind("ghost", Kb, P));

        Assert.Throws<System.Collections.Generic.KeyNotFoundException>(() => model.Get("ghost", Kb, P));
        Assert.Throws<System.Collections.Generic.KeyNotFoundException>(() => model.Reset("ghost", Kb));
        Assert.Equal("Space", model.Get("jump", Kb, P));
        Assert.Empty(model.Reset("jump", Kb));
        Assert.True(model.Unbind("jump", Kb, P));
        Assert.Null(model.Get("jump", Kb, P));
    }
}

public class SettingsSnapshotTests
{
    static SettingsModel Make(InMemoryFileStore? store = null) => new(DefaultSettingDefs.All, store ?? new InMemoryFileStore());

    static SettingDef Def(string id) => DefaultSettingDefs.All.Single(d => d.Id == id);

    [Fact]
    public void Defaults_match_the_default_setting_definitions()
    {
        var fromDefs = SettingsSnapshot.From(id => Def(id).Default);
        Assert.Equal(new SettingsSnapshot(), fromDefs);
        Assert.Equal(new SettingsSnapshot(), SettingsSnapshot.From(Make().AppliedValue));
    }

    [Fact]
    public void Applied_values_are_reported_and_unapplied_ones_are_not()
    {
        var model = Make();
        Assert.True(model.Set("controls.vibration", SettingValue.Toggle(false)));
        Assert.True(model.Set("gameplay.difficulty", SettingValue.Choice("survival")));
        Assert.True(model.Set("gameplay.autosave", SettingValue.Toggle(false)));
        Assert.True(model.Set("gameplay.autosave_interval", SettingValue.Choice("30")));
        Assert.True(model.Set("gameplay.hints", SettingValue.Toggle(false)));
        Assert.True(model.Set("graphics.view_distance", SettingValue.Slider(40)));
        Assert.Equal(new SettingsSnapshot(), SettingsSnapshot.From(model.AppliedValue));

        model.Apply();

        var snapshot = SettingsSnapshot.From(model.AppliedValue);
        Assert.False(snapshot.Vibration);
        Assert.Equal("survival", snapshot.Difficulty);
        Assert.False(snapshot.Autosave);
        Assert.Equal(30, snapshot.AutosaveMinutes);
        Assert.False(snapshot.TutorialHints);
        Assert.Equal(0.4, snapshot.ViewDistance, 6);
    }

    [Fact]
    public void Saved_values_are_reported_after_a_restart()
    {
        var store = new InMemoryFileStore();
        var first = Make(store);
        Assert.True(first.Set("gameplay.difficulty", SettingValue.Choice("hard")));
        first.Apply();

        Assert.Equal("hard", SettingsSnapshot.From(Make(store).AppliedValue).Difficulty);
    }

    [Fact]
    public void A_value_that_maps_to_no_effect_keeps_the_default()
    {
        var snapshot = SettingsSnapshot.From(id => id == "gameplay.difficulty" ? SettingValue.Choice("") : Def(id).Default);
        Assert.Equal("normal", snapshot.Difficulty);
    }

    [Fact]
    public void A_null_reader_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => SettingsSnapshot.From(null!));
    }
}

public class SettingsModelTests
{
    sealed class ThrowingStore : IFileStore
    {
        public string? ReadAllText(string name) => null;

        public bool WriteAllText(string name, string text) => false;
    }

    static SettingDef[] Defs() => new[]
    {
        SettingDef.Toggle("audio.mute", SettingCategory.Audio, "Mute when unfocused", true) with { Keywords = "background" },
        SettingDef.Slider("audio.vol", SettingCategory.Audio, "Master volume", 50, 0, 100, 5),
        SettingDef.Choice("display.mode", SettingCategory.Display, "Window mode", "windowed",
            new SettingChoice("windowed", "Windowed"), new SettingChoice("fullscreen", "Fullscreen")) with { Risky = true },
        SettingDef.Toggle("display.vsync", SettingCategory.Display, "Vertical sync", false),
    };

    static SettingsModel Make(IFileStore? store = null, double revertSeconds = 15) =>
        new(Defs(), store ?? new InMemoryFileStore(), revertSeconds);

    [Fact]
    public void Slider_values_are_clamped_and_snapped_to_the_step_and_nan_is_rejected()
    {
        var model = Make();

        Assert.True(model.Set("audio.vol", SettingValue.Slider(53)));
        Assert.Equal(55.0, model.Value("audio.vol").Number);
        Assert.True(model.Set("audio.vol", SettingValue.Slider(500)));
        Assert.Equal(100.0, model.Value("audio.vol").Number);
        Assert.True(model.Set("audio.vol", SettingValue.Slider(-4)));
        Assert.Equal(0.0, model.Value("audio.vol").Number);
        Assert.False(model.Set("audio.vol", SettingValue.Slider(double.NaN)));
        Assert.Equal(0.0, model.Value("audio.vol").Number);
    }

    [Fact]
    public void Stray_fields_on_a_value_are_dropped_so_they_never_look_like_a_change()
    {
        var model = Make();

        Assert.True(model.Set("audio.mute", new SettingValue(SettingKind.Toggle, true, 0, "x")));
        Assert.False(model.IsDirty("audio.mute"));
        Assert.True(model.Set("display.mode", new SettingValue(SettingKind.Choice, true, 9, "windowed")));
        Assert.False(model.IsDirty("display.mode"));
        Assert.False(model.Set("display.mode", default(SettingValue) with { Kind = SettingKind.Choice }));
        Assert.True(model.IsAtDefaults());
    }

    [Fact]
    public void Set_rejects_unknown_ids_wrong_kinds_and_unknown_choices()
    {
        var model = Make();

        Assert.False(model.Set("nope", SettingValue.Toggle(true)));
        Assert.False(model.Set("audio.mute", SettingValue.Slider(1)));
        Assert.False(model.Set("display.mode", SettingValue.Choice("bogus")));
        Assert.True(model.Set("display.mode", SettingValue.Choice("fullscreen")));
        Assert.Equal("fullscreen", model.Value("display.mode").Text);
    }

    [Fact]
    public void Pending_changes_do_not_touch_applied_values_until_apply_and_apply_respects_the_category()
    {
        var model = Make();
        model.Set("audio.vol", SettingValue.Slider(80));
        model.Set("display.vsync", SettingValue.Toggle(true));

        Assert.Equal(50.0, model.AppliedValue("audio.vol").Number);
        Assert.True(model.IsDirty("audio.vol"));
        Assert.True(model.IsDirty(SettingCategory.Audio));
        Assert.True(model.IsDirty(SettingCategory.Display));
        Assert.False(model.IsDirty(SettingCategory.Gameplay));

        var changed = model.Apply(SettingCategory.Audio);

        Assert.Equal(new[] { "audio.vol" }, changed.ToArray());
        Assert.Equal(80.0, model.AppliedValue("audio.vol").Number);
        Assert.False(model.IsDirty(SettingCategory.Audio));
        Assert.True(model.IsDirty("display.vsync"));
        Assert.False(model.AppliedValue("display.vsync").Flag);
        Assert.True(model.IsDirty());
    }

    [Fact]
    public void Applied_event_lists_exactly_the_changed_ids()
    {
        var model = Make();
        var seen = new List<string>();
        model.Applied += ids => seen.AddRange(ids);
        model.Set("audio.mute", SettingValue.Toggle(false));
        model.Set("audio.vol", SettingValue.Slider(50));

        model.Apply();

        Assert.Equal(new[] { "audio.mute" }, seen.ToArray());
    }

    [Fact]
    public void Revert_drops_pending_changes_only_in_the_requested_category()
    {
        var model = Make();
        model.Set("audio.vol", SettingValue.Slider(80));
        model.Set("audio.mute", SettingValue.Toggle(false));
        model.Set("display.vsync", SettingValue.Toggle(true));

        Assert.Equal(2, model.Revert(SettingCategory.Audio));

        Assert.Equal(50.0, model.Value("audio.vol").Number);
        Assert.True(model.Value("audio.mute").Flag);
        Assert.True(model.Value("display.vsync").Flag);
        Assert.Equal(1, model.Revert());
        Assert.False(model.IsDirty());
    }

    [Fact]
    public void Reset_to_defaults_is_pending_until_applied_per_category_and_globally()
    {
        var model = Make();
        model.Set("audio.vol", SettingValue.Slider(80));
        model.Set("display.vsync", SettingValue.Toggle(true));
        model.Apply();
        Assert.False(model.IsAtDefaults());

        Assert.Equal(1, model.ResetToDefaults(SettingCategory.Audio));
        Assert.Equal(50.0, model.Value("audio.vol").Number);
        Assert.Equal(80.0, model.AppliedValue("audio.vol").Number);
        Assert.True(model.IsAtDefaults(SettingCategory.Audio));
        Assert.False(model.IsAtDefaults(SettingCategory.Display));

        Assert.Equal(1, model.ResetToDefaults());
        Assert.True(model.IsAtDefaults());
        model.Apply();
        Assert.False(model.AppliedValue("display.vsync").Flag);
        Assert.Equal(50.0, model.AppliedValue("audio.vol").Number);
    }

    [Fact]
    public void Applied_values_persist_through_the_store_and_reload_into_a_new_model()
    {
        var store = new InMemoryFileStore();
        var first = Make(store);
        Assert.Equal(SettingsLoadResult.NoFile, first.LoadResult);
        first.Set("audio.vol", SettingValue.Slider(20));
        first.Set("audio.mute", SettingValue.Toggle(false));
        first.Set("display.vsync", SettingValue.Toggle(true));
        first.Apply(SettingCategory.Audio);

        var second = Make(store);

        Assert.Equal(SettingsLoadResult.Loaded, second.LoadResult);
        Assert.Equal(20.0, second.AppliedValue("audio.vol").Number);
        Assert.False(second.AppliedValue("audio.mute").Flag);
        Assert.False(second.AppliedValue("display.vsync").Flag);
        Assert.False(second.IsDirty());
    }

    [Fact]
    public void Corrupt_files_fall_back_to_defaults()
    {
        var store = new InMemoryFileStore();
        store.Files[SettingsModel.FileName] = "{ not json";

        var model = Make(store);

        Assert.Equal(SettingsLoadResult.Corrupt, model.LoadResult);
        Assert.Equal(50.0, model.AppliedValue("audio.vol").Number);
        Assert.True(model.IsAtDefaults());
    }

    [Fact]
    public void Invalid_stored_values_are_ignored_or_clamped_and_unknown_ids_are_dropped()
    {
        var store = new InMemoryFileStore();
        store.Files[SettingsModel.FileName] =
            "{\"version\":1,\"values\":{\"audio.vol\":500,\"audio.mute\":\"yes\",\"display.mode\":\"bogus\",\"gone.setting\":1}}";

        var model = Make(store);

        Assert.Equal(SettingsLoadResult.Loaded, model.LoadResult);
        Assert.Equal(100.0, model.AppliedValue("audio.vol").Number);
        Assert.True(model.AppliedValue("audio.mute").Flag);
        Assert.Equal("windowed", model.AppliedValue("display.mode").Text);
    }

    [Fact]
    public void A_failing_store_marks_the_save_failed_but_keeps_the_applied_value()
    {
        var model = Make(new ThrowingStore());
        model.Set("audio.vol", SettingValue.Slider(10));

        model.Apply();

        Assert.True(model.LastSaveFailed);
        Assert.Equal(10.0, model.AppliedValue("audio.vol").Number);
    }

    [Fact]
    public void A_risky_apply_starts_a_countdown_locks_editing_and_reverts_on_expiry()
    {
        var store = new InMemoryFileStore();
        var model = Make(store);
        model.Set("display.mode", SettingValue.Choice("fullscreen"));
        model.Apply();

        Assert.True(model.RevertPending);
        Assert.Equal("fullscreen", model.AppliedValue("display.mode").Text);
        Assert.Equal(15, model.RevertSecondsLeft);
        Assert.False(model.Set("audio.vol", SettingValue.Slider(10)));
        Assert.Empty(model.Apply());
        Assert.Equal("windowed", Make(store).AppliedValue("display.mode").Text);

        Assert.False(model.Tick(10));
        Assert.Equal(5, model.RevertSecondsLeft);
        Assert.True(model.Tick(5));

        Assert.False(model.RevertPending);
        Assert.Equal("windowed", model.AppliedValue("display.mode").Text);
        Assert.Equal("windowed", model.Value("display.mode").Text);
        Assert.False(model.IsDirty());
        Assert.True(model.Set("audio.vol", SettingValue.Slider(10)));
    }

    [Fact]
    public void Keeping_a_risky_change_persists_it_and_stops_the_countdown()
    {
        var store = new InMemoryFileStore();
        var model = Make(store);
        model.Set("display.mode", SettingValue.Choice("fullscreen"));
        model.Apply();

        model.KeepChanges();

        Assert.False(model.RevertPending);
        Assert.False(model.Tick(100));
        Assert.Equal("fullscreen", model.AppliedValue("display.mode").Text);
        Assert.Equal("fullscreen", Make(store).AppliedValue("display.mode").Text);
    }

    [Fact]
    public void Expiry_reverts_only_the_risky_settings_and_reports_them_through_applied()
    {
        var model = Make();
        model.Set("audio.vol", SettingValue.Slider(70));
        model.Set("display.mode", SettingValue.Choice("fullscreen"));
        model.Apply();
        var seen = new List<string>();
        model.Applied += ids => seen.AddRange(ids);

        Assert.True(model.Tick(15));

        Assert.Equal(70.0, model.AppliedValue("audio.vol").Number);
        Assert.Equal("windowed", model.AppliedValue("display.mode").Text);
        Assert.Equal(new[] { "display.mode" }, seen.ToArray());
    }

    [Fact]
    public void Manual_revert_of_a_risky_change_works_without_waiting_for_the_timer()
    {
        var model = Make();
        model.Set("display.mode", SettingValue.Choice("fullscreen"));
        model.Apply();

        model.RevertRisky();

        Assert.False(model.RevertPending);
        Assert.Equal("windowed", model.AppliedValue("display.mode").Text);
        Assert.False(model.Tick(100));
    }

    [Fact]
    public void Non_risky_changes_never_start_a_countdown()
    {
        var model = Make();
        model.Set("audio.vol", SettingValue.Slider(10));

        model.Apply();

        Assert.False(model.RevertPending);
        Assert.False(model.Tick(100));
    }

    [Fact]
    public void The_menu_list_is_scoped_to_the_category_and_searchable()
    {
        var model = Make();

        var list = model.CreateMenuList(SettingCategory.Audio);
        Assert.Equal(2, list.Visible.Count);
        list.SetSearch("master");
        Assert.Equal("audio.vol", list.Current?.Id);
        Assert.Single(list.Visible);
        Assert.Equal(4, model.CreateMenuList().Visible.Count);
    }

    [Fact]
    public void Construction_rejects_duplicate_ids_and_defaults_that_are_not_valid()
    {
        var duplicate = new[]
        {
            SettingDef.Toggle("x", SettingCategory.Audio, "A", true),
            SettingDef.Toggle("x", SettingCategory.Audio, "B", true),
        };
        var badDefault = new[] { SettingDef.Slider("s", SettingCategory.Audio, "S", 500, 0, 100, 1) };
        var badChoice = new[] { SettingDef.Choice("c", SettingCategory.Audio, "C", "zzz", new SettingChoice("a", "A")) };

        Assert.Throws<ArgumentException>(() => new SettingsModel(duplicate, new InMemoryFileStore()));
        Assert.Throws<ArgumentException>(() => new SettingsModel(badDefault, new InMemoryFileStore()));
        Assert.Throws<ArgumentException>(() => new SettingsModel(badChoice, new InMemoryFileStore()));
    }

    [Fact]
    public void The_default_catalog_is_valid_has_unique_ids_and_covers_every_category()
    {
        var all = DefaultSettingDefs.All;
        var model = new SettingsModel(all, new InMemoryFileStore());

        Assert.Equal(all.Count, all.Select(d => d.Id).Distinct().Count());
        Assert.Equal(Enum.GetValues<SettingCategory>().Length, all.Select(d => d.Category).Distinct().Count());
        Assert.True(model.IsAtDefaults());
        Assert.Contains(model.CreateMenuList().Visible, d => d.Id == "display.fps_limit");
        Assert.Contains(all, d => d.Risky);
    }
}

public class SettingsPageModelTests
{
    static SettingDef[] Defs() => new[]
    {
        SettingDef.Toggle("audio.mute", SettingCategory.Audio, "Mute when unfocused", true) with { Keywords = "background" },
        SettingDef.Slider("audio.vol", SettingCategory.Audio, "Master volume", 50, 0, 100, 5),
        SettingDef.Choice("display.mode", SettingCategory.Display, "Window mode", "windowed",
            new SettingChoice("windowed", "Windowed"), new SettingChoice("fullscreen", "Fullscreen")) with { Risky = true },
        SettingDef.Slider("controls.sens", SettingCategory.Controls, "Mouse sensitivity", 0.5, 0, 1, 0.25),
    };

    static BindableAction[] Actions() => new[]
    {
        new BindableAction("jump", "Jump", "Game", "Space", null, "JoyA"),
        new BindableAction("use", "Use", "Game", "E", "F", "JoyX"),
    };

    static SettingsPageModel Make() =>
        new(new SettingsModel(Defs(), new InMemoryFileStore()), new KeyBindingModel(Actions(), new InMemoryFileStore()));

    static SettingsRow Row(SettingsPageModel page, string key) => page.Rows.Single(r => r.Key == key);

    [Fact]
    public void Rows_are_grouped_by_category_in_enum_order_with_binding_rows_after_the_controls_settings()
    {
        var page = Make();

        Assert.Equal(
            new[]
            {
                "display.mode", "audio.mute", "audio.vol", "controls.sens",
                "bind:jump:Keyboard", "bind:jump:Controller", "bind:use:Keyboard", "bind:use:Controller",
            },
            page.Rows.Select(r => r.Key).ToArray());
        Assert.All(page.Rows.Where(r => r.IsBinding), r => Assert.Equal(SettingCategory.Controls, r.Category));
    }

    [Fact]
    public void Values_are_formatted_per_kind()
    {
        var page = Make();

        Assert.Equal("On", page.Value(Row(page, "audio.mute")));
        Assert.Equal("50", page.Value(Row(page, "audio.vol")));
        Assert.Equal("Windowed", page.Value(Row(page, "display.mode")));
        Assert.Equal("0.5", page.Value(Row(page, "controls.sens")));
        Assert.Equal("[Space] None", page.Value(Row(page, "bind:jump:Keyboard")));
        Assert.Equal("[JoyA] None", page.Value(Row(page, "bind:jump:Controller")));
    }

    [Fact]
    public void Adjust_flips_toggles_cycles_choices_and_steps_sliders_stopping_at_the_ends()
    {
        var page = Make();
        var mute = Row(page, "audio.mute");
        var mode = Row(page, "display.mode");
        var vol = Row(page, "audio.vol");
        var sens = Row(page, "controls.sens");

        Assert.True(page.Adjust(mute, 1));
        Assert.Equal("Off", page.Value(mute));
        Assert.True(page.Adjust(mute, -1));
        Assert.Equal("On", page.Value(mute));

        Assert.True(page.Adjust(mode, 1));
        Assert.Equal("Fullscreen", page.Value(mode));
        Assert.True(page.Adjust(mode, 1));
        Assert.Equal("Windowed", page.Value(mode));
        Assert.True(page.Adjust(mode, -1));
        Assert.Equal("Fullscreen", page.Value(mode));

        Assert.True(page.Adjust(vol, 1));
        Assert.Equal("55", page.Value(vol));
        page.SetSlider(vol, 100);
        Assert.False(page.Adjust(vol, 1));
        Assert.Equal("100", page.Value(vol));

        Assert.True(page.Adjust(sens, 1));
        Assert.Equal("0.75", page.Value(sens));
        Assert.False(page.Adjust(mute, 0));
    }

    [Fact]
    public void Changed_rows_are_marked_dirty_until_applied()
    {
        var page = Make();
        var vol = Row(page, "audio.vol");
        Assert.Equal("Master volume", page.DisplayLabel(vol));

        page.Adjust(vol, 1);
        Assert.Equal("* Master volume", page.DisplayLabel(vol));

        page.Apply(null);
        Assert.Equal("Master volume", page.DisplayLabel(vol));
    }

    [Fact]
    public void Direct_slider_setting_follows_the_range()
    {
        var page = Make();
        var vol = Row(page, "audio.vol");

        Assert.Equal("50", page.Value(vol));
        Assert.True(page.SetSlider(vol, 80));
        Assert.Equal("80", page.Value(vol));
        Assert.False(page.SetSlider(vol, 80));
        Assert.False(page.SetSlider(Row(page, "audio.mute"), 1));
    }

    [Fact]
    public void Direct_toggle_setting_flips_only_toggle_rows_and_ignores_repeats()
    {
        var page = Make();
        var mute = Row(page, "audio.mute");

        Assert.Equal("On", page.Value(mute));
        Assert.True(page.SetToggle(mute, false));
        Assert.Equal("Off", page.Value(mute));
        Assert.True(page.IsDirty(mute));
        Assert.False(page.SetToggle(mute, false));
        Assert.False(page.SetToggle(Row(page, "audio.vol"), true));
        Assert.Equal("50", page.Value(Row(page, "audio.vol")));
    }

    [Fact]
    public void Capture_and_conflict_text_name_the_target_and_clear_with_the_capture()
    {
        var page = Make();
        Assert.Equal("", page.CaptureText);
        Assert.Equal("", page.ConflictText);

        page.Activate(Row(page, "bind:jump:Keyboard"));
        Assert.Equal("Press a key or mouse button for Jump (Keyboard, Primary). Esc cancels, Delete clears.", page.CaptureText);
        page.CancelCapture();
        Assert.Equal("", page.CaptureText);

        page.Activate(Row(page, "bind:jump:Controller"));
        Assert.Equal("Press a controller button for Jump (Controller, Primary). Esc cancels, View clears.", page.CaptureText);
        page.CancelCapture();

        page.Activate(Row(page, "bind:jump:Keyboard"));
        Assert.Equal(CaptureOutcome.Conflict, page.Capture("E"));
        Assert.Equal("E is already used by Use (Keyboard, Primary).", page.ConflictText);
        page.Resolve(ConflictResolution.Cancel);
        Assert.Equal("", page.ConflictText);
    }

    [Fact]
    public void Activate_toggles_and_cycles_but_does_nothing_for_sliders()
    {
        var page = Make();

        Assert.True(page.Activate(Row(page, "audio.mute")));
        Assert.Equal("Off", page.Value(Row(page, "audio.mute")));
        Assert.True(page.Activate(Row(page, "display.mode")));
        Assert.Equal("Fullscreen", page.Value(Row(page, "display.mode")));
        Assert.False(page.Activate(Row(page, "audio.vol")));
        Assert.Equal("50", page.Value(Row(page, "audio.vol")));
    }

    [Fact]
    public void Binding_rows_pick_a_slot_with_left_and_right_and_activating_starts_capture_on_it()
    {
        var page = Make();
        var jump = Row(page, "bind:jump:Keyboard");

        Assert.False(page.Adjust(jump, -1));
        Assert.True(page.Adjust(jump, 1));
        Assert.Equal("Space [None]", page.Value(jump));
        Assert.True(page.Activate(jump));

        Assert.True(page.IsListening);
        Assert.Equal(new BindingRef("jump", InputDevice.Keyboard, BindingSlot.Secondary), page.Keys.Target);
        Assert.Equal(InputDevice.Keyboard, page.CaptureDevice);
        Assert.Contains("Jump", page.CaptureText);
        Assert.Contains("Esc", page.CaptureText);
    }

    [Fact]
    public void Capturing_a_free_key_updates_the_row_and_a_taken_key_asks_how_to_resolve()
    {
        var page = Make();
        var jump = Row(page, "bind:jump:Keyboard");
        page.Activate(jump);
        Assert.Equal(CaptureOutcome.Bound, page.Capture("G"));
        Assert.Equal("[G] None", page.Value(jump));
        Assert.False(page.IsListening);

        page.Activate(jump);
        Assert.Equal(CaptureOutcome.Conflict, page.Capture("E"));
        Assert.True(page.IsResolving);
        Assert.Contains("E", page.ConflictText);
        Assert.Contains("Use", page.ConflictText);
        Assert.True(page.Resolve(ConflictResolution.Swap));
        Assert.Equal("[E] None", page.Value(jump));
        Assert.Equal("[G] F", page.Value(Row(page, "bind:use:Keyboard")));
    }

    [Fact]
    public void Clearing_while_listening_unbinds_the_target_and_ends_the_capture()
    {
        var page = Make();
        var jump = Row(page, "bind:jump:Keyboard");
        page.Activate(jump);

        page.ClearCaptured();

        Assert.False(page.IsListening);
        Assert.Equal("[None] None", page.Value(jump));
        page.ClearBinding(Row(page, "bind:use:Keyboard"));
        Assert.Equal("[None] F", page.Value(Row(page, "bind:use:Keyboard")));
    }

    [Fact]
    public void A_pending_risky_revert_blocks_editing_and_rebinding()
    {
        var page = Make();
        Assert.True(page.SetChoice(Row(page, "display.mode"), "fullscreen"));
        page.Apply(null);
        Assert.True(page.Settings.RevertPending);

        Assert.False(page.Adjust(Row(page, "audio.vol"), 1));
        Assert.False(page.Activate(Row(page, "bind:jump:Keyboard")));
        Assert.False(page.IsListening);

        page.Tick(15);
        Assert.False(page.Settings.RevertPending);
        Assert.Equal("Windowed", page.Value(Row(page, "display.mode")));
    }

    [Fact]
    public void Reset_to_defaults_covers_bindings_only_for_the_controls_category_or_everything()
    {
        var page = Make();
        page.Adjust(Row(page, "controls.sens"), 1);
        page.Adjust(Row(page, "audio.vol"), 1);
        page.Activate(Row(page, "bind:jump:Keyboard"));
        page.Capture("G");

        Assert.Equal(1, page.ResetToDefaults(SettingCategory.Audio));
        Assert.Equal("[G] None", page.Value(Row(page, "bind:jump:Keyboard")));

        Assert.Equal(2, page.ResetToDefaults(SettingCategory.Controls));
        Assert.Equal("[Space] None", page.Value(Row(page, "bind:jump:Keyboard")));
        Assert.Equal("0.5", page.Value(Row(page, "controls.sens")));
        Assert.Equal(0, page.ResetToDefaults(null));
    }

    [Fact]
    public void Scope_comes_from_the_tab_name_and_is_null_for_all_and_favourites()
    {
        Assert.Equal(SettingCategory.Audio, SettingsPageModel.ScopeOf("Audio"));
        Assert.Null(SettingsPageModel.ScopeOf("All"));
        Assert.Null(SettingsPageModel.ScopeOf("Favourites"));
        Assert.Null(SettingsPageModel.ScopeOf(null));
        Assert.Null(SettingsPageModel.ScopeOf("99"));
        Assert.Equal("all", SettingsPageModel.ScopeName(null));
        Assert.Equal("Audio", SettingsPageModel.ScopeName(SettingCategory.Audio));
    }

    [Fact]
    public void The_favourites_tab_and_out_of_range_tabs_have_no_scope_for_apply_revert_and_reset()
    {
        var tabs = new[] { "All", "Display", "Audio", "Favourites" };

        Assert.True(SettingsPageModel.IsActionTab(tabs, 0));
        Assert.True(SettingsPageModel.IsActionTab(tabs, 2));
        Assert.False(SettingsPageModel.IsActionTab(tabs, 3));
        Assert.False(SettingsPageModel.IsActionTab(tabs, -1));
        Assert.False(SettingsPageModel.IsActionTab(tabs, 4));
        Assert.Null(SettingsPageModel.ScopeOfTab(tabs, 0));
        Assert.Equal(SettingCategory.Audio, SettingsPageModel.ScopeOfTab(tabs, 2));
        Assert.Null(SettingsPageModel.ScopeOfTab(tabs, 3));
    }

    [Fact]
    public void The_always_present_favourites_tab_of_the_list_model_is_never_an_action_tab()
    {
        var page = Make();
        var model = new ListMenuModel<SettingsRow>(page.Rows, r => r.Key, r => r.SearchText, r => r.Category.ToString(), page.Value);

        model.SelectTab(model.Tabs.Count - 1);

        Assert.False(SettingsPageModel.IsActionTab(model.Tabs, model.TabIndex));
        model.SelectTab(0);
        Assert.True(SettingsPageModel.IsActionTab(model.Tabs, model.TabIndex));
    }

    [Fact]
    public void The_default_catalog_and_actions_build_a_page_with_unique_keys_and_no_default_conflicts()
    {
        var keys = new KeyBindingModel(DefaultBindableActions.All, new InMemoryFileStore());
        var page = new SettingsPageModel(new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore()), keys);

        Assert.Equal(page.Rows.Count, page.Rows.Select(r => r.Key).Distinct().Count());
        foreach (var action in keys.Actions)
        {
            foreach (var device in new[] { InputDevice.Keyboard, InputDevice.Controller })
            {
                foreach (var slot in new[] { BindingSlot.Primary, BindingSlot.Secondary })
                {
                    var code = keys.Get(action.Id, device, slot);
                    if (code is not null) Assert.Empty(keys.FindConflicts(action.Id, device, slot, code));
                }
            }
        }
    }
}

public sealed class SettingsPanelModelTests
{
    static SettingsModel Settings() => new(DefaultSettingDefs.All, new InMemoryFileStore());

    static SettingDef Def(string id) => DefaultSettingDefs.All.Single(d => d.Id == id);

    static SettingsPanelModel Entered(SettingsModel settings, int category, bool pause = false)
    {
        var panel = new SettingsPanelModel(settings, pause);
        for (var i = 0; i < category; i++)
            Assert.True(panel.Down());
        Assert.True(panel.Accept());
        return panel;
    }

    static IEnumerable<PanelRow> AllRows() =>
        new[] { SettingsPanelRows.GameplayCategory, SettingsPanelRows.DisplayCategory, SettingsPanelRows.AudioCategory }
            .SelectMany(c => SettingsPanelRows.Rows(c, false, "normal"));

    [Fact]
    public void The_category_list_is_the_four_real_keys_in_order()
    {
        Assert.Equal(new[] { "$GAMEPLAY", "$CONTROLS", "$DISPLAY", "$AUDIO" }, SettingsPanelRows.Categories);
    }

    [Fact]
    public void Every_row_is_backed_by_a_definition_of_the_matching_kind()
    {
        foreach (var row in AllRows())
        {
            var def = Def(row.DefId);
            var expected = row.Control switch
            {
                PanelControl.Scrollbar => SettingKind.Slider,
                PanelControl.Checkbox => SettingKind.Toggle,
                _ => SettingKind.Choice,
            };
            Assert.Equal(expected, def.Kind);
            foreach (var option in row.Options)
                Assert.Contains(def.Choices, c => c.Id == option.Id);
        }
    }

    [Fact]
    public void Native_ids_follow_the_contract_ranges()
    {
        var gameplay = SettingsPanelRows.Rows(SettingsPanelRows.GameplayCategory, false, "normal").Select(r => r.NativeId);
        var display = SettingsPanelRows.Rows(SettingsPanelRows.DisplayCategory, false, "normal").Select(r => r.NativeId);
        var audio = SettingsPanelRows.Rows(SettingsPanelRows.AudioCategory, false, "normal").Select(r => r.NativeId);
        Assert.Equal(Enumerable.Range(0, 10), gameplay);
        Assert.Equal(Enumerable.Range(10, 17).Append(28), display);
        Assert.Equal(new[] { 27 }, audio);
    }

    [Fact]
    public void Survival_hides_the_four_save_rows_and_nothing_else()
    {
        var rows = SettingsPanelRows.Rows(SettingsPanelRows.GameplayCategory, false, SettingsPanelRows.SurvivalChoice);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 9 }, rows.Select(r => r.NativeId));
    }

    [Fact]
    public void Pause_and_title_label_the_difficulty_row_differently()
    {
        Assert.Equal("$New Game Difficulty", SettingsPanelRows.Rows(SettingsPanelRows.GameplayCategory, false, "normal")[0].Label);
        Assert.Equal("$Difficulty", SettingsPanelRows.Rows(SettingsPanelRows.GameplayCategory, true, "normal")[0].Label);
    }

    [Fact]
    public void The_settings_left_out_of_the_panel_are_exactly_the_dropped_game_only_ones()
    {
        var backed = AllRows().Select(r => r.DefId).ToHashSet();
        var dropped = DefaultSettingDefs.All.Select(d => d.Id).Where(id => !backed.Contains(id)).ToHashSet();
        var expected = new HashSet<string>
        {
            "display.mode", "display.render_scale", "display.vsync", "display.fps_limit", "display.ui_scale",
            "graphics.quality", "graphics.view_distance", "graphics.shadows", "graphics.ambient_occlusion",
            "graphics.global_illumination", "graphics.anti_aliasing",
            "audio.music", "audio.effects", "audio.voice", "audio.mute_unfocused",
            "controls.stick_deadzone", "gameplay.autosave", "gameplay.hints",
            "access.subtitle_size", "access.text_scale", "access.high_contrast", "access.reduce_motion",
        };
        Assert.True(expected.SetEquals(dropped), string.Join(",", dropped));
    }

    [Fact]
    public void Controls_cannot_be_entered_without_a_key_model()
    {
        var panel = new SettingsPanelModel(Settings(), false);
        Assert.True(panel.Down());
        Assert.False(panel.Accept());
        Assert.Equal(PanelLevel.Categories, panel.Level);
    }

    [Fact]
    public void Accept_enters_the_options_and_back_returns_then_reports_exit()
    {
        var panel = Entered(Settings(), SettingsPanelRows.DisplayCategory);
        Assert.Equal(PanelLevel.Options, panel.Level);
        Assert.Equal(18, panel.Rows.Count);
        Assert.True(panel.Back());
        Assert.Equal(PanelLevel.Categories, panel.Level);
        Assert.False(panel.Back());
    }

    [Fact]
    public void Selection_stops_at_the_ends_without_wrapping()
    {
        var panel = new SettingsPanelModel(Settings(), false);
        Assert.False(panel.Up());
        for (var i = 0; i < 3; i++)
            Assert.True(panel.Down());
        Assert.False(panel.Down());
        Assert.Equal(3, panel.Category);
    }

    [Fact]
    public void A_checkbox_toggles_on_accept_and_applies_at_once()
    {
        var settings = Settings();
        var panel = Entered(settings, SettingsPanelRows.GameplayCategory);
        panel.Down();
        Assert.Equal("controls.invert_y", panel.Selected!.DefId);
        Assert.False(panel.Left());
        Assert.True(panel.Accept());
        Assert.True(settings.AppliedValue("controls.invert_y").Flag);
        Assert.False(settings.IsDirty());
        Assert.True(panel.Flag(panel.Selected!));
    }

    [Fact]
    public void A_stepper_clamps_on_the_arrows_and_wraps_on_accept()
    {
        var settings = Settings();
        var panel = Entered(settings, SettingsPanelRows.GameplayCategory);
        var row = panel.Selected!;
        Assert.Equal(2, panel.IndexOf(row));
        Assert.True(panel.Right());
        Assert.True(panel.Right());
        Assert.True(panel.Right());
        Assert.Equal("survival", settings.AppliedValue("gameplay.difficulty").Text);
        Assert.False(panel.Right());
        Assert.True(panel.Accept());
        Assert.Equal("very_easy", settings.AppliedValue("gameplay.difficulty").Text);
        Assert.False(panel.Left());
    }

    [Fact]
    public void A_scrollbar_moves_one_twentieth_of_its_range_and_stops_at_the_ends()
    {
        var settings = Settings();
        var panel = Entered(settings, SettingsPanelRows.GameplayCategory);
        panel.Down();
        panel.Down();
        Assert.Equal("controls.mouse_sensitivity", panel.Selected!.DefId);
        Assert.True(panel.Right());
        Assert.Equal(55, settings.AppliedValue("controls.mouse_sensitivity").Number);
        Assert.True(panel.Left());
        Assert.Equal(50, settings.AppliedValue("controls.mouse_sensitivity").Number);
        Assert.False(panel.Accept());
        settings.Set("controls.mouse_sensitivity", SettingValue.Slider(1));
        Assert.False(panel.Left());
    }

    [Fact]
    public void A_fraction_slider_at_its_maximum_cannot_go_up()
    {
        var settings = Settings();
        var panel = Entered(settings, SettingsPanelRows.DisplayCategory);
        for (var i = 0; i < 10; i++)
            panel.Down();
        Assert.Equal("display.hud_opacity", panel.Selected!.DefId);
        Assert.Equal(1, panel.Fraction(panel.Selected!));
        Assert.False(panel.Right());
        Assert.True(panel.Left());
        Assert.Equal(0.95, settings.AppliedValue("display.hud_opacity").Number, 6);
    }

    [Fact]
    public void The_window_follows_the_selection_down_and_back_up()
    {
        var panel = Entered(Settings(), SettingsPanelRows.DisplayCategory);
        for (var i = 0; i < 9; i++)
            panel.Down();
        Assert.Equal(2, panel.First);
        panel.Up();
        panel.Up();
        Assert.Equal(2, panel.First);
        for (var i = 0; i < 6; i++)
            panel.Up();
        Assert.Equal(1, panel.Row);
        Assert.Equal(1, panel.First);
    }

    [Fact]
    public void Select_by_index_ignores_out_of_range_and_the_current_row()
    {
        var panel = Entered(Settings(), SettingsPanelRows.AudioCategory);
        Assert.False(panel.Select(0));
        Assert.False(panel.Select(1));
        Assert.False(panel.Select(-1));
    }

    [Fact]
    public void Defaults_restore_only_the_rows_of_the_open_category()
    {
        var settings = Settings();
        settings.Set("controls.invert_y", SettingValue.Toggle(true));
        settings.Set("audio.master", SettingValue.Slider(10));
        settings.Apply();
        var panel = Entered(settings, SettingsPanelRows.GameplayCategory);
        Assert.True(panel.Defaults());
        Assert.False(settings.AppliedValue("controls.invert_y").Flag);
        Assert.Equal(10, settings.AppliedValue("audio.master").Number);
        Assert.False(panel.Defaults());
    }

    [Fact]
    public void Defaults_do_nothing_on_the_category_list()
    {
        Assert.False(new SettingsPanelModel(Settings(), false).Defaults());
    }

    [Fact]
    public void Stored_only_settings_map_to_one_stored_effect_each()
    {
        foreach (var id in SettingsEffects.StoredIds)
        {
            var def = Def(id);
            var effect = Assert.IsType<SetStoredOption>(Assert.Single(SettingsEffects.Map(id, def.Default)));
            Assert.Equal(id, effect.Id);
        }
    }

    [Fact]
    public void The_extended_difficulty_and_interval_choices_have_effects()
    {
        Assert.Equal("very_hard", Assert.IsType<SetDifficulty>(Assert.Single(SettingsEffects.Map("gameplay.difficulty", SettingValue.Choice("very_hard")))).Level);
        Assert.Equal(new SetAutosave(false), Assert.Single(SettingsEffects.Map("gameplay.autosave_interval", SettingValue.Choice("off"))));
        Assert.Equal(45, Assert.IsType<SetAutosaveInterval>(Assert.Single(SettingsEffects.Map("gameplay.autosave_interval", SettingValue.Choice("45")))).Minutes);
    }

    static KeyBindingModel Keys() => new(DefaultBindableActions.All, new InMemoryFileStore());

    static SettingsPanelModel InControls(KeyBindingModel keys, InputDevice device = InputDevice.Keyboard)
    {
        var panel = new SettingsPanelModel(Settings(), false, keys) { Device = device };
        Assert.True(panel.Down());
        Assert.True(panel.Accept());
        return panel;
    }

    [Fact]
    public void Controls_lists_one_real_event_row_for_every_bindable_action()
    {
        var panel = InControls(Keys());
        Assert.Equal(PanelLevel.Controls, panel.Level);
        Assert.Equal(DefaultBindableActions.All.Select(a => a.Id).OrderBy(id => id), ControlRows.All.Select(r => r.ActionId).OrderBy(id => id));
        Assert.Equal(ControlRows.All.Count, ControlRows.All.Select(r => r.Event).Distinct().Count());
        Assert.All(ControlRows.All, r => Assert.Equal("$" + r.Event, r.Label));
        Assert.Equal("$Forward", panel.SelectedControl!.Label);
    }

    [Fact]
    public void Accept_listens_and_the_next_key_rebinds_the_primary_slot()
    {
        var keys = Keys();
        var panel = InControls(keys);
        Assert.True(panel.Accept());
        Assert.True(panel.Remapping);
        Assert.Equal(CaptureOutcome.Bound, panel.Capture("K"));
        Assert.False(panel.Remapping);
        Assert.Equal("K", keys.Get("move_forward", InputDevice.Keyboard, BindingSlot.Primary));
        Assert.Equal("K", panel.Code(ControlRows.All[0]));
    }

    [Fact]
    public void A_key_held_by_another_action_is_swapped_into_the_old_slot()
    {
        var keys = Keys();
        var panel = InControls(keys);
        panel.Accept();
        Assert.Equal(CaptureOutcome.Bound, panel.Capture("S"));
        Assert.Equal("S", keys.Get("move_forward", InputDevice.Keyboard, BindingSlot.Primary));
        Assert.Equal("W", keys.Get("move_back", InputDevice.Keyboard, BindingSlot.Primary));
        Assert.False(panel.Remapping);
    }

    [Fact]
    public void The_controller_device_rebinds_the_controller_slot_only()
    {
        var keys = Keys();
        var panel = InControls(keys, InputDevice.Controller);
        for (var i = 0; i < 8; i++)
            panel.Down();
        Assert.Equal("jump", panel.SelectedControl!.ActionId);
        panel.Accept();
        Assert.Equal(CaptureOutcome.Bound, panel.Capture("Pad Start"));
        Assert.Equal("Pad Start", keys.Get("jump", InputDevice.Controller, BindingSlot.Primary));
        Assert.Equal("Space", keys.Get("jump", InputDevice.Keyboard, BindingSlot.Primary));
    }

    [Fact]
    public void While_listening_selection_is_locked_and_back_cancels_without_leaving_the_list()
    {
        var panel = InControls(Keys());
        panel.Accept();
        Assert.False(panel.Down());
        Assert.False(panel.Accept());
        Assert.True(panel.Back());
        Assert.False(panel.Remapping);
        Assert.Equal(PanelLevel.Controls, panel.Level);
        Assert.True(panel.Back());
        Assert.Equal(PanelLevel.Categories, panel.Level);
    }

    [Fact]
    public void An_unanswered_prompt_times_out()
    {
        var panel = InControls(Keys());
        panel.Accept();
        Assert.False(panel.Tick(1));
        Assert.True(panel.Tick(60));
        Assert.False(panel.Remapping);
    }

    [Fact]
    public void Defaults_on_the_controls_list_restores_every_binding()
    {
        var keys = Keys();
        var panel = InControls(keys);
        panel.Accept();
        panel.Capture("K");
        Assert.True(panel.Defaults());
        Assert.Equal("W", keys.Get("move_forward", InputDevice.Keyboard, BindingSlot.Primary));
    }

    [Fact]
    public void Defaults_on_the_controls_list_reset_only_the_current_device_and_report_whether_anything_changed()
    {
        var keys = Keys();
        var panel = InControls(keys);
        Assert.False(panel.Defaults());
        panel.Accept();
        panel.Capture("K");
        panel.Device = InputDevice.Controller;
        Assert.False(panel.Defaults());
        Assert.Equal("K", keys.Get("move_forward", InputDevice.Keyboard, BindingSlot.Primary));
        panel.Device = InputDevice.Keyboard;
        Assert.True(panel.Defaults());
        Assert.Equal("W", keys.Get("move_forward", InputDevice.Keyboard, BindingSlot.Primary));
    }

    [Fact]
    public void A_key_held_only_in_a_hidden_secondary_slot_is_unbound_there_and_nothing_is_swapped_into_it()
    {
        var keys = Keys();
        var panel = InControls(keys);
        Assert.True(panel.Select(7));
        Assert.Equal("reload", panel.SelectedControl!.ActionId);
        panel.Accept();
        Assert.Equal(CaptureOutcome.Bound, panel.Capture("Up"));
        Assert.Equal("Up", keys.Get("reload", InputDevice.Keyboard, BindingSlot.Primary));
        Assert.Null(keys.Get("move_forward", InputDevice.Keyboard, BindingSlot.Secondary));
        Assert.Equal("W", keys.Get("move_forward", InputDevice.Keyboard, BindingSlot.Primary));
        Assert.DoesNotContain("R", DefaultBindableActions.All.SelectMany(a => new[] { BindingSlot.Primary, BindingSlot.Secondary }.Select(s => keys.Get(a.Id, InputDevice.Keyboard, s))));
    }

    [Fact]
    public void Stepping_difficulty_to_survival_drops_the_save_rows_and_stepping_back_restores_them()
    {
        var panel = Entered(Settings(), SettingsPanelRows.GameplayCategory);
        Assert.Equal(10, panel.Rows.Count);
        Assert.True(panel.Right());
        Assert.True(panel.Right());
        Assert.True(panel.Right());
        Assert.Equal(6, panel.Rows.Count);
        Assert.Equal(0, panel.Row);
        Assert.True(panel.Left());
        Assert.Equal(10, panel.Rows.Count);
    }

    [Fact]
    public void Defaults_in_survival_restore_the_save_rows()
    {
        var settings = Settings();
        settings.Set("gameplay.save_on_rest", SettingValue.Toggle(false));
        var panel = Entered(settings, SettingsPanelRows.GameplayCategory);
        panel.Right();
        panel.Right();
        panel.Right();
        Assert.Equal(6, panel.Rows.Count);
        Assert.True(panel.Defaults());
        Assert.Equal(10, panel.Rows.Count);
        Assert.Equal(SettingValue.Toggle(true), settings.Value("gameplay.save_on_rest"));
    }

    [Fact]
    public void The_retired_twenty_minute_autosave_choice_is_no_longer_offered()
    {
        var def = Def("gameplay.autosave_interval");
        Assert.DoesNotContain(def.Choices, c => c.Id == "20");
        Assert.False(Settings().Set(def.Id, SettingValue.Choice("20")));
    }

    [Fact]
    public void Every_default_controller_button_has_a_glyph_and_unknown_codes_have_none()
    {
        Assert.All(DefaultBindableActions.All.Where(a => a.ControllerPrimary is not null), a => Assert.NotEqual(ControlRows.NoGlyph, ControlRows.Glyph(a.ControllerPrimary)));
        Assert.Equal('A', ControlRows.Glyph("Pad A"));
        Assert.Equal('N', ControlRows.Glyph("Pad Axis TriggerRight"));
        Assert.Equal(ControlRows.NoGlyph, ControlRows.Glyph("Pad Guide"));
        Assert.Equal(ControlRows.NoGlyph, ControlRows.Glyph(null));
    }

    [Fact]
    public void A_saved_20_minute_autosave_interval_loads_as_15()
    {
        var store = new InMemoryFileStore();
        store.Files[SettingsModel.FileName] = "{ \"values\": { \"gameplay.autosave_interval\": \"20\" } }";
        Assert.Equal("15", new SettingsModel(DefaultSettingDefs.All, store).Value("gameplay.autosave_interval").Text);
    }
}

public sealed class SettingsPanelsArtTests
{
    static SwfTranslations Words(params (string Key, string Text)[] rows) =>
        SwfTranslations.Parse(Encoding.Unicode.GetPreamble()
            .Concat(Encoding.Unicode.GetBytes(string.Concat(rows.Select(r => r.Key + "\t" + r.Text + "\n")))).ToArray());

    static readonly SwfTranslations Real = Words(
        ("$GAMEPLAY", "GAMEPLAY"), ("$CONTROLS", "CONTROLS"), ("$DISPLAY", "DISPLAY"), ("$AUDIO", "AUDIO"),
        ("$ON", "ON"), ("$OFF", "OFF"), ("$Normal", "Normal"), ("$Invert Y", "Invert Y"), ("$BACK", "BACK"), ("$DEFAULTS", "DEFAULTS"),
        ("$SettingDifficultyGuideText", "Difficulty level affects Damage."));

    static SettingsModel Settings() => new(DefaultSettingDefs.All, new InMemoryFileStore());

    static SettingsPanelModel Entered(int category, SettingsModel? settings = null)
    {
        var panel = new SettingsPanelModel(settings ?? Settings(), false);
        for (var i = 0; i < category; i++)
            panel.Down();
        panel.Accept();
        return panel;
    }

    static IEnumerable<SwfSprite> Labels(SwfBindings b, string parent) =>
        b.Sprites.Where(s => s.Parent == parent && s.Label is not null);

    static IEnumerable<SwfSprite> Bars(SwfBindings b, string parent) =>
        b.Sprites.Where(s => s.Parent == parent && s.Bar is not null);

    static string Root(string name) => SettingsPanelsArt.Root + name;

    [Fact]
    public void The_category_list_hides_every_other_panel_and_shows_the_settings_list()
    {
        var b = SettingsPanelsArt.Build(new SettingsPanelModel(Settings(), false), Real, false);
        Assert.Contains(Root("MainPanel_mc"), b.Hide);
        Assert.Contains(Root("OptionsPanel_mc"), b.Hide);
        Assert.Contains(Root(MainMenuArt.Logo), b.Hide);
        Assert.DoesNotContain(Root("SettingsPanel_mc"), b.Hide);
        Assert.DoesNotContain(SettingsPanelsArt.Backdrop, b.Hide);
        Assert.DoesNotContain(SettingsPanelsArt.HintBar, b.Hide);
        Assert.Contains(SettingsPanelsArt.CategoryList, b.Show);
        Assert.Contains(SettingsPanelsArt.Backdrop + "/DLCPanelBrackets_mc", b.Hide);
    }

    [Fact]
    public void Category_rows_are_the_translated_keys_with_the_selected_one_on_a_white_bar_in_black()
    {
        var panel = new SettingsPanelModel(Settings(), false);
        panel.Down();
        var b = SettingsPanelsArt.Build(panel, Real, false);
        var labels = Labels(b, SettingsPanelsArt.CategoryList).ToList();
        Assert.Equal(new[] { "GAMEPLAY", "CONTROLS", "DISPLAY", "AUDIO" }, labels.Select(l => l.Label!.Text));
        Assert.Equal(new[] { SettingsPanelsArt.Idle, SettingsPanelsArt.Selected, SettingsPanelsArt.Idle, SettingsPanelsArt.Idle }, labels.Select(l => l.Label!.Rgb));
        var bar = Assert.Single(Bars(b, SettingsPanelsArt.CategoryList));
        Assert.Equal(SettingsPanelsArt.CategoryPitch, bar.Y);
        Assert.Equal(SettingsPanelsArt.CategoryWidth, bar.Bar!.Width);
        Assert.All(labels, l => Assert.Equal(SettingsPanelsArt.FontSize, l.Label!.FontSize));
    }

    [Fact]
    public void The_options_level_swaps_the_settings_panel_for_the_options_panel_with_no_category_bar()
    {
        var b = SettingsPanelsArt.Build(Entered(SettingsPanelRows.GameplayCategory), Real, false);
        Assert.Contains(Root("SettingsPanel_mc"), b.Hide);
        Assert.DoesNotContain(Root("OptionsPanel_mc"), b.Hide);
        Assert.Empty(b.Sprites.Where(s => s.Parent == SettingsPanelsArt.CategoryList));
        Assert.Contains(SettingsPanelsArt.OptionList + "/border", b.Hide);
    }

    [Fact]
    public void Eight_option_rows_show_at_the_real_pitch_and_the_scroll_arrows_follow_the_window()
    {
        var panel = Entered(SettingsPanelRows.DisplayCategory);
        var top = SettingsPanelsArt.Build(panel, Real, false);
        var labels = Labels(top, SettingsPanelsArt.OptionList).Where(l => l.Label!.X == SettingsPanelsArt.TextX).ToList();
        Assert.Equal(SettingsPanelModel.VisibleRows, labels.Count);
        Assert.Equal(SettingsPanelsArt.OptionHeight + 0.6, labels[1].Y - labels[0].Y, 9);
        Assert.Contains(SettingsPanelsArt.OptionList + "/ScrollUp", top.Hide);
        Assert.DoesNotContain(SettingsPanelsArt.OptionList + "/ScrollDown", top.Hide);
        for (var i = 0; i < 17; i++)
            panel.Down();
        var end = SettingsPanelsArt.Build(panel, Real, false);
        Assert.DoesNotContain(SettingsPanelsArt.OptionList + "/ScrollUp", end.Hide);
        Assert.Contains(SettingsPanelsArt.OptionList + "/ScrollDown", end.Hide);
    }

    [Fact]
    public void A_checkbox_row_draws_its_label_and_a_translated_on_or_off()
    {
        var settings = Settings();
        var panel = Entered(SettingsPanelRows.GameplayCategory, settings);
        panel.Down();
        var off = Labels(SettingsPanelsArt.Build(panel, Real, false), SettingsPanelsArt.OptionList).Select(l => l.Label!.Text).ToList();
        Assert.Contains("Invert Y", off);
        Assert.Contains("OFF", off);
        panel.Accept();
        var on = SettingsPanelsArt.Build(panel, Real, false);
        var state = Labels(on, SettingsPanelsArt.OptionList).Single(l => l.Label!.Text == "ON" && l.Y == SettingsPanelsArt.OptionPitch && l.Label.X == SettingsPanelsArt.ControlX + SettingsPanelsArt.CheckboxTextX).Label!;
        Assert.Equal(SettingsPanelsArt.ControlX + SettingsPanelsArt.CheckboxTextX, state.X);
        Assert.Equal(SwfAlign.Center, state.Align);
        Assert.Equal(SettingsPanelsArt.Selected, state.Rgb);
    }

    [Fact]
    public void A_stepper_row_draws_the_current_option_text()
    {
        var b = SettingsPanelsArt.Build(Entered(SettingsPanelRows.GameplayCategory), Real, false);
        var value = Labels(b, SettingsPanelsArt.OptionList).Single(l => l.Label!.Text == "Normal").Label!;
        Assert.Equal(SettingsPanelsArt.ControlX + SettingsPanelsArt.StepperTextX, value.X);
        Assert.Equal(SettingsPanelsArt.StepperTextWidth, value.Width);
    }

    [Fact]
    public void A_scrollbar_row_draws_a_track_outline_and_a_thumb_that_follows_the_value()
    {
        var settings = Settings();
        var panel = Entered(SettingsPanelRows.AudioCategory, settings);
        settings.Set("audio.master", SettingValue.Slider(0));
        var low = Bars(SettingsPanelsArt.Build(panel, Real, false), SettingsPanelsArt.OptionList).Where(s => s.Bar!.Width != SettingsPanelsArt.OptionWidth).ToList();
        settings.Set("audio.master", SettingValue.Slider(100));
        var high = Bars(SettingsPanelsArt.Build(panel, Real, false), SettingsPanelsArt.OptionList).Where(s => s.Bar!.Width != SettingsPanelsArt.OptionWidth).ToList();
        Assert.Equal(5, low.Count);
        Assert.Equal(SettingsPanelsArt.ThumbWidth, low[4].Bar!.Width);
        Assert.Equal(SettingsPanelsArt.TrackWidth - SettingsPanelsArt.ThumbWidth, high[4].X - low[4].X, 9);
        Assert.Equal(low.Take(4).Select(s => s.X), high.Take(4).Select(s => s.X));
        Assert.All(low, s => Assert.Equal(SettingsPanelsArt.Selected, s.Bar!.Rgb));
    }

    [Fact]
    public void An_unselected_scrollbar_is_drawn_white()
    {
        var panel = Entered(SettingsPanelRows.DisplayCategory);
        var bars = Bars(SettingsPanelsArt.Build(panel, Real, false), SettingsPanelsArt.OptionList).Where(s => s.Bar!.Rgb == SettingsPanelsArt.Idle && s.Bar.Width != SettingsPanelsArt.OptionWidth).ToList();
        Assert.Equal(5 * 3, bars.Count);
    }

    [Fact]
    public void The_difficulty_guide_text_shows_only_on_the_difficulty_row()
    {
        var panel = Entered(SettingsPanelRows.GameplayCategory);
        Assert.Equal("Difficulty level affects Damage.", SettingsPanelsArt.Build(panel, Real, false).Text[SettingsPanelsArt.Guide]);
        panel.Down();
        Assert.Equal("", SettingsPanelsArt.Build(panel, Real, false).Text[SettingsPanelsArt.Guide]);
    }

    [Fact]
    public void Selection_value_and_bar_colour_all_change_the_signature_so_the_view_reapplies()
    {
        var settings = Settings();
        var panel = Entered(SettingsPanelRows.AudioCategory, settings);
        var first = SettingsPanelsArt.Build(panel, Real, false).Signature();
        settings.Set("audio.master", SettingValue.Slider(10));
        var moved = SettingsPanelsArt.Build(panel, Real, false).Signature();
        Assert.NotEqual(first, moved);
        var white = new SwfBindings();
        white.Sprites.Add(new SwfSprite("", "p", 0, 0, 1, null, new SwfSpriteBar(0, 0, 10, 2, 1, 0)));
        var black = new SwfBindings();
        black.Sprites.Add(new SwfSprite("", "p", 0, 0, 1, null, new SwfSpriteBar(0, 0, 10, 2, 1, 0, 0)));
        Assert.NotEqual(white.Signature(), black.Signature());
    }

    [Fact]
    public void The_hint_bar_has_back_on_the_category_list_and_back_with_defaults_in_the_options()
    {
        var categories = SettingsPanelsArt.Build(new SettingsPanelModel(Settings(), false), Real, false);
        Assert.Equal(new[] { "BACK" }, Assert.Single(categories.HintBars).Hints.Select(h => h.Text));
        var options = SettingsPanelsArt.Build(Entered(SettingsPanelRows.GameplayCategory), Real, false);
        Assert.Equal(new[] { "BACK", "DEFAULTS" }, Assert.Single(options.HintBars).Hints.Select(h => h.Text));
        Assert.Equal(new[] { MenuInputAction.Back, MenuInputAction.Compare },
            SettingsPanelsArt.Hints(PanelLevel.Options, Real).Select(h => h.Action));
    }

    [Fact]
    public void Hit_rectangles_stack_at_the_row_pitch_from_the_list_origins()
    {
        Assert.Equal((471.35, 325.05 + 26, 327.54, 26.0), SettingsPanelsArt.CategoryRect(1));
        var (x, y, w, h) = SettingsPanelsArt.OptionRect(7);
        Assert.Equal(471.4, x);
        Assert.Equal(347.8 + 7 * 26.554, y, 6);
        Assert.Equal(330, w);
        Assert.Equal(25.954, h);
    }

    static readonly SwfTranslations ControlWords = Words(
        ("$BACK", "BACK"), ("$DEFAULTS", "DEFAULTS"), ("$Forward", "Move Forward"), ("$Back", "Move Back"),
        ("$Press a button to map to this action.", "Press a key."));

    static SettingsPanelModel InControls(InputDevice device = InputDevice.Keyboard, KeyBindingModel? keys = null)
    {
        var panel = new SettingsPanelModel(Settings(), false, keys ?? new KeyBindingModel(DefaultBindableActions.All, new InMemoryFileStore())) { Device = device };
        panel.Down();
        panel.Accept();
        return panel;
    }

    static List<SwfSprite> ControlLabels(SwfBindings b, double textX) =>
        Labels(b, SettingsPanelsArt.ControlList).Where(l => l.Label!.X == textX).ToList();

    [Fact]
    public void The_controls_level_shows_the_controls_panel_and_the_remap_prompt_only_while_listening()
    {
        var panel = InControls();
        var b = SettingsPanelsArt.Build(panel, ControlWords, false);
        Assert.DoesNotContain(Root("ControlsPanel_mc"), b.Hide);
        Assert.Contains(Root("RemapPrompt_mc"), b.Hide);
        panel.Accept();
        var listening = SettingsPanelsArt.Build(panel, ControlWords, false);
        Assert.DoesNotContain(Root("RemapPrompt_mc"), listening.Hide);
        Assert.Contains(Root("RemapPrompt_mc"), listening.Show);
        Assert.Contains(Root("OptionsPanel_mc"), b.Hide);
        Assert.Contains(Root("SettingsPanel_mc"), b.Hide);
        Assert.Contains(SettingsPanelsArt.ControlList + "/border", b.Hide);
        Assert.Equal("", b.Text[SettingsPanelsArt.RemapText]);
        Assert.Contains(Root("RemapPrompt_mc"), SettingsPanelsArt.Build(new SettingsPanelModel(Settings(), false), ControlWords, false).Hide);
    }

    [Fact]
    public void Eight_control_rows_stack_bottom_anchored_at_the_real_pitch()
    {
        var b = SettingsPanelsArt.Build(InControls(), ControlWords, false);
        var names = ControlLabels(b, SettingsPanelsArt.TextX);
        Assert.Equal(SettingsPanelModel.VisibleRows, names.Count);
        Assert.Equal("Move Forward", names[0].Label!.Text);
        Assert.Equal("Move Back", names[1].Label!.Text);
        Assert.Equal(SettingsPanelsArt.ControlRowHeight + SettingsPanelsArt.ControlSpacing, names[1].Y - names[0].Y, 9);
        Assert.InRange(names[0].Y, 10.15, 10.17);
        Assert.Equal(SettingsPanelsArt.ControlBottom - SettingsPanelsArt.ControlRowHeight, names[7].Y, 9);
        Assert.Contains(SettingsPanelsArt.ControlList + "/ScrollUp", b.Hide);
        Assert.DoesNotContain(SettingsPanelsArt.ControlList + "/ScrollDown", b.Hide);
    }

    [Fact]
    public void The_selected_control_row_is_black_on_a_white_bar()
    {
        var b = SettingsPanelsArt.Build(InControls(), ControlWords, false);
        var bar = Assert.Single(Bars(b, SettingsPanelsArt.ControlList));
        Assert.Equal(SettingsPanelsArt.ControlWidth, bar.Bar!.Width);
        Assert.Equal(SettingsPanelsArt.ControlHeight, bar.Bar.Height);
        Assert.Equal(SettingsPanelsArt.ControlRowY(0, 8), bar.Y, 9);
        var names = ControlLabels(b, SettingsPanelsArt.TextX);
        Assert.Equal(SettingsPanelsArt.Selected, names[0].Label!.Rgb);
        Assert.Equal(SettingsPanelsArt.Idle, names[1].Label!.Rgb);
        Assert.Equal(SettingsPanelsArt.Selected, ControlLabels(b, SettingsPanelsArt.PcKeyX)[0].Label!.Rgb);
    }

    [Fact]
    public void Keyboard_rows_draw_the_key_name_with_the_real_suffix_and_unbound_rows_draw_question_marks()
    {
        var keys = new KeyBindingModel(DefaultBindableActions.All, new InMemoryFileStore());
        keys.Unbind("move_back", InputDevice.Keyboard, BindingSlot.Primary);
        var b = SettingsPanelsArt.Build(InControls(InputDevice.Keyboard, keys), ControlWords, false);
        var codes = ControlLabels(b, SettingsPanelsArt.PcKeyX);
        Assert.Equal(SettingsPanelModel.VisibleRows, codes.Count);
        Assert.Equal("W)", codes[0].Label!.Text);
        Assert.Equal("???", codes[1].Label!.Text);
        Assert.Equal(SettingsPanelsArt.PcKeySize, codes[0].Label!.FontSize);
        Assert.Equal(SwfAlign.Center, codes[0].Label!.Align);
        Assert.Empty(ControlLabels(b, SettingsPanelsArt.IconX));
    }

    [Fact]
    public void Controller_rows_draw_the_button_glyph_in_the_controller_font_and_no_key_name()
    {
        var b = SettingsPanelsArt.Build(InControls(InputDevice.Controller), ControlWords, true);
        var icons = ControlLabels(b, SettingsPanelsArt.IconX);
        Assert.Equal(new[] { "N", "I", "C", "v" }, icons.Select(i => i.Label!.Text));
        Assert.All(icons, i => Assert.Equal(SettingsPanelsArt.IconFont, i.Label!.FontClass));
        Assert.Empty(ControlLabels(b, SettingsPanelsArt.PcKeyX));
    }

    [Fact]
    public void Listening_shows_the_press_prompt_and_changes_the_signature()
    {
        var panel = InControls();
        var idle = SettingsPanelsArt.Build(panel, ControlWords, false);
        panel.Accept();
        var listening = SettingsPanelsArt.Build(panel, ControlWords, false);
        Assert.Equal("Press a key.", listening.Text[SettingsPanelsArt.RemapText]);
        Assert.NotEqual(idle.Signature(), listening.Signature());
    }

    [Fact]
    public void The_control_window_scrolls_and_the_arrows_follow_it()
    {
        var panel = InControls();
        for (var i = 0; i < 12; i++)
            panel.Down();
        var b = SettingsPanelsArt.Build(panel, ControlWords, false);
        Assert.Equal(SettingsPanelModel.VisibleRows, ControlLabels(b, SettingsPanelsArt.TextX).Count);
        Assert.DoesNotContain(SettingsPanelsArt.ControlList + "/ScrollUp", b.Hide);
        Assert.Contains(SettingsPanelsArt.ControlList + "/ScrollDown", b.Hide);
        Assert.Equal(new[] { MenuInputAction.Back, MenuInputAction.Compare }, SettingsPanelsArt.Hints(PanelLevel.Controls, ControlWords).Select(h => h.Action));
    }

    [Fact]
    public void Control_hit_rectangles_follow_the_row_positions_from_the_list_origin()
    {
        var (x, y, w, h) = SettingsPanelsArt.ControlRect(7, 8);
        Assert.Equal(470.75, x);
        Assert.Equal(318 + SettingsPanelsArt.ControlBottom - SettingsPanelsArt.ControlRowHeight, y, 9);
        Assert.Equal(SettingsPanelsArt.ControlWidth, w);
        Assert.Equal(SettingsPanelsArt.ControlHeight, h);
    }
}

public class SettingsRevertCountdownTests
{
    [Fact]
    public void It_expires_exactly_once_after_the_duration_and_then_goes_inactive()
    {
        var countdown = new RevertCountdown();
        countdown.Start(3);

        Assert.True(countdown.IsActive);
        Assert.False(countdown.Tick(1));
        Assert.False(countdown.Tick(1.5));
        Assert.Equal(1, countdown.WholeSecondsLeft);
        Assert.True(countdown.Tick(0.5));
        Assert.False(countdown.IsActive);
        Assert.False(countdown.Tick(10));
        Assert.Equal(0, countdown.WholeSecondsLeft);
    }

    [Fact]
    public void Zero_negative_and_non_finite_ticks_do_not_advance_it()
    {
        var countdown = new RevertCountdown();
        countdown.Start(2);

        Assert.False(countdown.Tick(0));
        Assert.False(countdown.Tick(-5));
        Assert.False(countdown.Tick(double.NaN));
        Assert.False(countdown.Tick(double.PositiveInfinity));
        Assert.Equal(2.0, countdown.Remaining);
    }

    [Fact]
    public void A_large_single_tick_expires_it_and_stop_cancels_without_expiry()
    {
        var countdown = new RevertCountdown();
        countdown.Start(2);
        Assert.True(countdown.Tick(60));

        countdown.Start(2);
        countdown.Stop();
        Assert.False(countdown.Tick(60));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Settings;
using System.Text.Json;
using Xunit;





public class KeyBindingInputMapTests
{
    const InputDevice Kb = InputDevice.Keyboard;
    const InputDevice Pad = InputDevice.Controller;
    const BindingSlot P = BindingSlot.Primary;

    static KeyBindingModel Make() => new(DefaultBindableActions.All, new InMemoryFileStore());

    [Fact]
    public void Action_names_follow_the_input_map_and_alias_the_renamed_ones()
    {
        Assert.Equal("activate", KeyBindingInputMap.ActionNameFor("interact"));
        Assert.Equal("iron_sights", KeyBindingInputMap.ActionNameFor("aim"));
        Assert.Equal("jump", KeyBindingInputMap.ActionNameFor("jump"));
        Assert.Equal("reload", KeyBindingInputMap.ActionNameFor("reload"));
    }

    [Fact]
    public void Default_bindings_produce_one_entry_per_bound_slot_and_no_overrides()
    {
        var plan = KeyBindingInputMap.Build(Make());

        var expected = DefaultBindableActions.All.Sum(a =>
            new[] { a.KeyboardPrimary, a.KeyboardSecondary, a.ControllerPrimary, a.ControllerSecondary }.Count(c => c is not null));
        Assert.Equal(expected, plan.Entries.Count);
        Assert.Equal(DefaultBindableActions.All.Count * 2, plan.Targets.Count);
        Assert.All(plan.Targets, t => Assert.False(t.Overridden));
        Assert.Contains(new InputMapEntry("activate", Kb, "E"), plan.Entries);
        Assert.Contains(new InputMapEntry("iron_sights", Kb, "Mouse Right"), plan.Entries);
        Assert.Contains(new InputMapEntry("jump", Pad, "Pad A"), plan.Entries);
        Assert.DoesNotContain(plan.Entries, e => string.IsNullOrEmpty(e.Code));
    }

    [Fact]
    public void Rebinding_marks_only_that_device_of_that_action_as_overridden()
    {
        var model = Make();
        model.BeginCapture("interact", Kb, P);
        Assert.Equal(CaptureOutcome.Bound, model.Capture("F"));

        var plan = KeyBindingInputMap.Build(model);

        Assert.Equal(new[] { new InputTarget("activate", Kb, true) }, plan.Targets.Where(t => t.Overridden).ToArray());
        Assert.Contains(new InputMapEntry("activate", Kb, "F"), plan.Entries);
        Assert.DoesNotContain(new InputMapEntry("activate", Kb, "E"), plan.Entries);
        Assert.Contains(new InputMapEntry("activate", Pad, "Pad X"), plan.Entries);
    }

    [Fact]
    public void Unbinding_leaves_an_override_with_no_entries()
    {
        var model = Make();
        model.Unbind("jump", Kb, P);

        var plan = KeyBindingInputMap.Build(model);

        Assert.Contains(new InputTarget("jump", Kb, true), plan.Targets);
        Assert.DoesNotContain(plan.Entries, e => e.ActionName == "jump" && e.Device == Kb);
    }

    [Fact]
    public void Signature_is_stable_until_a_binding_changes_and_returns_after_a_reset()
    {
        var model = Make();
        var initial = KeyBindingInputMap.Build(model).Signature;
        Assert.Equal(initial, KeyBindingInputMap.Build(model).Signature);

        model.BeginCapture("jump", Kb, P);
        model.Capture("G");
        var changed = KeyBindingInputMap.Build(model).Signature;
        Assert.NotEqual(initial, changed);

        model.Reset("jump", Kb);
        Assert.Equal(initial, KeyBindingInputMap.Build(model).Signature);
    }

    [Fact]
    public void Persisted_overrides_are_picked_up_by_a_new_model()
    {
        var store = new InMemoryFileStore();
        var first = new KeyBindingModel(DefaultBindableActions.All, store);
        first.BeginCapture("sneak", Pad, P);
        first.Capture("Pad Y");

        var plan = KeyBindingInputMap.Build(new KeyBindingModel(DefaultBindableActions.All, store));

        Assert.Contains(new InputMapEntry("sneak", Pad, "Pad Y"), plan.Entries);
        Assert.Contains(new InputTarget("sneak", Pad, true), plan.Targets);
    }
}


}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using Xunit;


public sealed class SettingsMenuCloseTests
{
    [Fact]
    public void NestedPauseAndSettingsHideTokensKeepHudHiddenUntilBothClose()
    {
        var hud = new HudState();
        Assert.False(hud.Hidden);
        Assert.True(hud.IsShown(HudElement.Health));
        Assert.True(hud.IsShown(HudElement.Compass));

        int pauseToken = hud.PushHidden();
        Assert.True(hud.Hidden);
        Assert.False(hud.IsShown(HudElement.Health));
        Assert.False(hud.IsShown(HudElement.Compass));

        int settingsToken = hud.PushHidden();
        Assert.True(hud.Hidden);

        hud.PopHidden(settingsToken);
        Assert.True(hud.Hidden);
        Assert.False(hud.IsShown(HudElement.Health));

        hud.PopHidden(pauseToken);
        Assert.False(hud.Hidden);
        Assert.True(hud.IsShown(HudElement.Health));
        Assert.True(hud.IsShown(HudElement.Compass));
    }

    [Fact]
    public void MenuStackPopsSettingsStyleChildMenuOnBackAndInvokesOnClosed()
    {
        var stack = new MenuStack();
        var pause = new StubMenu("pause_menu");
        var settings = new StubMenu("settings");

        Assert.True(stack.Push(pause));
        Assert.True(stack.Push(settings));
        Assert.Same(settings, stack.Top);

        Assert.True(stack.Dispatch(MenuInputAction.Back));
        Assert.True(settings.Closed);
        Assert.Same(pause, stack.Top);
        Assert.False(pause.Closed);

        Assert.True(stack.Pop());
        Assert.True(pause.Closed);
        Assert.Null(stack.Top);
    }

    [Fact]
    public void BuildAdvancedLightingOverrides_maps_every_advanced_setting_and_leaves_auto_empty()
    {
        Assert.Empty(OpenCommonwealth.Services.Graphics.GraphicsOptions.BuildAdvancedLightingOverrides(_ => 0));

        var offValues = new Dictionary<string, double>
        {
            ["ssr_enabled"] = 1,
            ["ssr_mode"] = 1,
            ["rtgi_enabled"] = 1,
            ["restir_gi_enabled"] = 1,
            ["sun_pcss"] = 1,
            ["contact_shadows"] = 1,
            ["far_shadows"] = 1,
            ["shadowed_local_lights"] = 1,
            ["volumetric_fog_resolution"] = 1,
            ["glow_enabled"] = 1,
            ["strand_hair"] = 1,
            ["direct_ray_shadows"] = 1,
            ["ray_alpha_test"] = 1,
        };
        var offPairs = OpenCommonwealth.Services.Graphics.GraphicsOptions.BuildAdvancedLightingOverrides(id => offValues[id])
            .ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("false", offPairs["ssr"]);
        Assert.Equal("mirror", offPairs["ssr_backend"]);
        Assert.Equal("false", offPairs["rtgi"]);
        Assert.Equal("false", offPairs["restir_gi"]);
        Assert.Equal("false", offPairs["sun_pcss"]);
        Assert.Equal("false", offPairs["contact_shadows"]);
        Assert.Equal("false", offPairs["far_shadows"]);
        Assert.Equal("2", offPairs["shadowed_local_lights"]);
        Assert.Equal("48", offPairs["volumetric_fog_size"]);
        Assert.Equal("48", offPairs["volumetric_fog_depth"]);
        Assert.Equal("false", offPairs["glow"]);
        Assert.Equal("false", offPairs["strand_hair"]);
        Assert.Equal("false", offPairs["direct_shadows"]);
        Assert.Equal("false", offPairs["ray_alpha_test"]);

        var onValues = new Dictionary<string, double>
        {
            ["ssr_enabled"] = 2,
            ["ssr_mode"] = 2,
            ["rtgi_enabled"] = 2,
            ["restir_gi_enabled"] = 2,
            ["sun_pcss"] = 2,
            ["contact_shadows"] = 2,
            ["far_shadows"] = 2,
            ["shadowed_local_lights"] = 4,
            ["volumetric_fog_resolution"] = 4,
            ["glow_enabled"] = 2,
            ["strand_hair"] = 2,
            ["direct_ray_shadows"] = 2,
            ["ray_alpha_test"] = 2,
        };
        var onPairs = OpenCommonwealth.Services.Graphics.GraphicsOptions.BuildAdvancedLightingOverrides(id => onValues[id])
            .ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("true", onPairs["ssr"]);
        Assert.Equal("stochastic", onPairs["ssr_backend"]);
        Assert.Equal("true", onPairs["rtgi"]);
        Assert.Equal("true", onPairs["restir_gi"]);
        Assert.Equal("true", onPairs["sun_pcss"]);
        Assert.Equal("true", onPairs["contact_shadows"]);
        Assert.Equal("true", onPairs["far_shadows"]);
        Assert.Equal("16", onPairs["shadowed_local_lights"]);
        Assert.Equal("128", onPairs["volumetric_fog_size"]);
        Assert.Equal("128", onPairs["volumetric_fog_depth"]);
        Assert.Equal("true", onPairs["glow"]);
        Assert.Equal("true", onPairs["strand_hair"]);
        Assert.Equal("true", onPairs["direct_shadows"]);
        Assert.Equal("true", onPairs["ray_alpha_test"]);
    }

    private sealed class StubMenu(string id) : IMenu
    {
        public string Id { get; } = id;
        public bool Closed { get; private set; }
        public bool HandleAction(MenuInputAction action) => false;
        public void OnClosed() => Closed = true;
    }
}
}
