namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System.Collections.Generic;

public static class DefaultBindableActions
{
    private const string Context = "Gameplay";

    public static IReadOnlyList<BindableAction> All { get; } = new[]
    {
        new BindableAction("move_forward", "Move forward", Context, "W", "Up"),
        new BindableAction("move_back", "Move backward", Context, "S", "Down"),
        new BindableAction("move_left", "Move left", Context, "A", "Left"),
        new BindableAction("move_right", "Move right", Context, "D", "Right"),
        new BindableAction("jump", "Jump", Context, "Space", null, "Pad A"),
        new BindableAction("sprint", "Sprint", Context, "Shift", null, "Pad LeftStick"),
        new BindableAction("sneak", "Sneak", Context, "Ctrl", null, "Pad B"),
        new BindableAction("interact", "Interact", Context, "E", null, "Pad X"),
        new BindableAction("attack", "Attack", Context, "Mouse Left", null, "Pad Axis TriggerRight"),
        new BindableAction("aim", "Aim", Context, "Mouse Right", null, "Pad Axis TriggerLeft"),
        new BindableAction("reload", "Reload", Context, "R", null, "Pad DpadDown"),
        new BindableAction("quick_save", "Quick save", Context, "F5"),
        new BindableAction("quick_load", "Quick load", Context, "F9"),
    };
}
}
