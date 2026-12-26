namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System.Collections.Generic;

public sealed record ControlRow(string ActionId, string Event)
{
    public string Label => "$" + Event;
}

public static class ControlRows
{
    public const char NoGlyph = '\0';

    public static readonly IReadOnlyList<ControlRow> All = new[]
    {
        new ControlRow("move_forward", "Forward"),
        new ControlRow("move_back", "Back"),
        new ControlRow("move_left", "StrafeLeft"),
        new ControlRow("move_right", "StrafeRight"),
        new ControlRow("attack", "PrimaryAttack"),
        new ControlRow("aim", "SecondaryAttack"),
        new ControlRow("interact", "Activate"),
        new ControlRow("reload", "ReadyWeapon"),
        new ControlRow("jump", "Jump"),
        new ControlRow("sprint", "Sprint"),
        new ControlRow("sneak", "Sneak"),
        new ControlRow("quick_save", "Quicksave"),
        new ControlRow("quick_load", "Quickload"),
        new ControlRow("grab", "Grab"),
        new ControlRow("bash", "Melee"),
        new ControlRow("throwable", "Grenade"),
        new ControlRow("vats", "VATS"),
        new ControlRow("toggle_pov", "TogglePOV"),
        new ControlRow("ui_pipboy", "Pipboy"),
    };

    private static readonly Dictionary<string, char> PadGlyphs = new()
    {
        ["Pad A"] = 'A',
        ["Pad B"] = 'B',
        ["Pad X"] = 'C',
        ["Pad Y"] = 'D',
        ["Pad Back"] = 'E',
        ["Pad LeftShoulder"] = 'G',
        ["Pad LeftStick"] = 'H',
        ["Pad Axis TriggerLeft"] = 'I',
        ["Pad RightShoulder"] = 'L',
        ["Pad RightStick"] = 'M',
        ["Pad Axis TriggerRight"] = 'N',
        ["Pad Start"] = 'O',
        ["Pad DpadLeft"] = 't',
        ["Pad DpadRight"] = 'u',
        ["Pad DpadDown"] = 'v',
        ["Pad DpadUp"] = 'w',
    };

    public static char Glyph(string? code) => code is not null && PadGlyphs.TryGetValue(code, out var glyph) ? glyph : NoGlyph;
}
}
