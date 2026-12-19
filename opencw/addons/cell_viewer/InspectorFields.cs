#if TOOLS
using Godot;
using System;

namespace OpenCommonwealth;

internal static class InspectorFields
{
    public static GridContainer Grid(Control parent)
    {
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", EditorUx.Px(8));
        grid.AddThemeConstantOverride("v_separation", EditorUx.Px(4));
        parent.AddChild(grid);
        return grid;
    }

    public static void AddLabel(GridContainer grid, string text)
    {
        var label = new Label { Text = text, CustomMinimumSize = new Vector2(EditorUx.Px(104), 0) };
        label.AddThemeColorOverride("font_color", EditorUx.TextMuted);
        label.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        grid.AddChild(label);
    }

    public static Label ReadOnlyField(string? text, bool code = false)
    {
        var label = new Label
        {
            Text = string.IsNullOrWhiteSpace(text) ? "-" : text,
            ClipText = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TooltipText = text ?? "",
        };
        label.AddThemeColorOverride("font_color", string.IsNullOrWhiteSpace(text) ? EditorUx.TextDisabled
            : code ? EditorUx.TextCode : EditorUx.TextTitle);
        label.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        return label;
    }

    public static LineEdit TextField(string? value, Action<string?> onChanged, string placeholder = "")
    {
        var field = EditorUx.Field(placeholder);
        field.Text = value ?? "";
        field.CustomMinimumSize = new Vector2(0, EditorUx.Px(24));
        field.TextChanged += text => onChanged(string.IsNullOrWhiteSpace(text) ? null : text);
        return field;
    }

    public static SpinBox MakeSpin(double value, double step, double min, double max)
    {
        var spin = new SpinBox
        {
            MinValue = min,
            MaxValue = max,
            Step = step,
            Value = value,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(EditorUx.Px(56), EditorUx.Px(24)),
        };
        spin.GetLineEdit().AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        spin.GetLineEdit().AddThemeColorOverride("font_color", EditorUx.TextTitle);
        spin.GetLineEdit().AddThemeStyleboxOverride("normal", EditorUx.Padded(EditorUx.Surface, EditorUx.Border, 1, 3, 4));
        spin.GetLineEdit().AddThemeStyleboxOverride("focus", EditorUx.Padded(EditorUx.Surface, EditorUx.Accent, 1, 3, 4));
        return spin;
    }

    public static SpinBox FloatField(double value, Action<double> onChanged, double step, double min, double max)
    {
        var spin = MakeSpin(value, step, min, max);
        spin.ValueChanged += v => onChanged(v);
        return spin;
    }

    public static SpinBox IntField(int value, Action<int> onChanged, int min, int max)
    {
        var spin = MakeSpin(value, 1, min, max);
        spin.ValueChanged += v => onChanged((int)v);
        return spin;
    }

    public static Control CheckRow(string name, bool on, Action<bool> onToggled)
    {
        var check = new CheckBox { Text = name, ButtonPressed = on };
        check.AddThemeColorOverride("font_color", on ? EditorUx.TextTitle : EditorUx.TextMuted);
        check.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        check.Toggled += pressed =>
        {
            check.AddThemeColorOverride("font_color", pressed ? EditorUx.TextTitle : EditorUx.TextMuted);
            onToggled(pressed);
        };
        return check;
    }

    public static Label Hint(string text)
    {
        var label = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(240), 0),
        };
        label.AddThemeColorOverride("font_color", EditorUx.TextDisabled);
        label.AddThemeFontSizeOverride("font_size", EditorUx.Px(10));
        return label;
    }
}
#endif
