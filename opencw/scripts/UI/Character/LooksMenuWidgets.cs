using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.UI.Menus;

namespace OpenCommonwealth.UI.Character;

internal sealed class LooksMenuWidgets
{
    private const int MaxSwatches = 160;

    private static ImageTexture? _grabber;
    private static int _grabberThemeVersion = -1;

    private readonly Font? _font;
    private readonly Action<Action> _apply;
    private readonly Action _endGesture;

    internal LooksMenuWidgets(Font? font, Action<Action> apply, Action endGesture)
    {
        _font = font;
        _apply = apply;
        _endGesture = endGesture;
    }

    internal void AddHeading(Container into, string text) => into.AddChild(MakeLabel(text, 12, GardenMenuTheme.Brass));

    internal void AddNote(Container into, string text)
    {
        var note = MakeLabel(text, 12, GardenMenuTheme.Stone);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        into.AddChild(note);
    }

    internal void AddStepper(Container into, string title, IReadOnlyList<string> labels, int index, Action<int> pick)
    {
        if (labels.Count == 0) return;
        AddHeading(into, title);
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(MakeButton("<", () => pick(((index - 1) % labels.Count + labels.Count) % labels.Count), minWidth: 36));
        var text = MakeLabel($"{labels[Math.Clamp(index, 0, labels.Count - 1)]}  ({index + 1}/{labels.Count})", 14, GardenMenuTheme.Ivory);
        text.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.ClipText = true;
        row.AddChild(text);
        row.AddChild(MakeButton(">", () => pick((index + 1) % labels.Count), minWidth: 36));
        into.AddChild(row);
    }

    internal void AddSwatches(Container into, string title, IReadOnlyList<CharGenColorSwatch> colors, string? selectedKey, Action<string> pick)
    {
        if (colors.Count == 0) return;
        AddHeading(into, title);
        var flow = AddFlow(into, 5);
        foreach (var swatch in colors.Take(MaxSwatches))
        {
            var captured = swatch;
            var selected = string.Equals(swatch.FormKey, selectedKey, StringComparison.OrdinalIgnoreCase);
            var button = new Button
            {
                CustomMinimumSize = new Vector2(26f, 26f),
                FocusMode = Control.FocusModeEnum.None,
                TooltipText = swatch.Name,
            };
            foreach (var state in new[] { "normal", "hover", "pressed", "focus" })
                button.AddThemeStyleboxOverride(state, SwatchStyle(swatch, selected, state == "hover"));
            button.Pressed += () => pick(captured.FormKey);
            flow.AddChild(button);
        }
    }

    internal HFlowContainer AddFlow(Container into, int gap)
    {
        var flow = new HFlowContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        flow.AddThemeConstantOverride("h_separation", gap);
        flow.AddThemeConstantOverride("v_separation", gap);
        into.AddChild(flow);
        return flow;
    }

    private static StyleBoxFlat SwatchStyle(CharGenColorSwatch swatch, bool selected, bool hover)
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(swatch.R, swatch.G, swatch.B, 1f),
            BorderColor = selected ? GardenMenuTheme.Ivory : hover ? GardenMenuTheme.Brass : GardenMenuTheme.HairlineStrong,
        };
        style.SetBorderWidthAll(selected ? 3 : hover ? 2 : 1);
        style.SetCornerRadiusAll(3);
        return style;
    }

    internal void AddSlider(Container into, string title, float value, (float Min, float Max) range, Action<float> set, Func<float, string>? format = null)
    {
        Func<float, string> show = format ?? (static number => number.ToString("0.00"));
        var header = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        header.AddChild(MakeLabel(title, 12, GardenMenuTheme.Brass));
        var readout = MakeLabel(show(value), 12, GardenMenuTheme.Stone);
        readout.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        readout.HorizontalAlignment = HorizontalAlignment.Right;
        header.AddChild(readout);
        into.AddChild(header);

        var slider = new HSlider
        {
            MinValue = range.Min,
            MaxValue = range.Max,
            Step = 0.01,
            Value = value,
            FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new Vector2(0f, 24f),
        };
        StyleSlider(slider);
        slider.ValueChanged += next =>
        {
            readout.Text = show((float)next);
            _apply(() => set((float)next));
        };
        slider.DragStarted += _endGesture;
        slider.DragEnded += _ => _endGesture();
        into.AddChild(slider);
    }

    internal Label MakeLabel(string text, int size, Color color, Font? face = null)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        if ((face ?? _font) is { } shown)
            label.AddThemeFontOverride("font", shown);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_shadow_color", GardenMenuTheme.Shadow);
        label.AddThemeConstantOverride("shadow_offset_x", 1);
        label.AddThemeConstantOverride("shadow_offset_y", 1);
        return label;
    }

    internal Button MakeButton(string text, Action onPressed, bool emphasized = false, bool danger = false, int minWidth = 0, bool clipText = true)
    {
        var button = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new Vector2(minWidth, 32f),
            ClipText = clipText && minWidth == 0,
        };
        if (_font is not null)
            button.AddThemeFontOverride("font", _font);
        button.AddThemeFontSizeOverride("font_size", 13);
        GardenMenuTheme.StyleActionButton(button, emphasized, danger);
        if (minWidth is > 0 and < 70)
            foreach (var state in new[] { "normal", "hover", "focus", "pressed", "disabled" })
                if (button.GetThemeStylebox(state) is { } box) box.ContentMarginLeft = box.ContentMarginRight = 5f;
        button.Pressed += onPressed;
        return button;
    }

    internal void StyleLineEdit(LineEdit edit)
    {
        if (_font is not null)
            edit.AddThemeFontOverride("font", _font);
        edit.AddThemeFontSizeOverride("font_size", 14);
        edit.AddThemeStyleboxOverride("normal", GardenMenuTheme.MakeActionButtonStyle(GardenMenuTheme.SurfaceElevated, GardenMenuTheme.HairlineStrong, 1, 10, 6));
        edit.AddThemeStyleboxOverride("focus", GardenMenuTheme.MakeActionButtonStyle(GardenMenuTheme.SurfaceRowSelected, GardenMenuTheme.Brass, 2, 10, 6));
        edit.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        edit.AddThemeColorOverride("font_placeholder_color", GardenMenuTheme.DisabledStone);
        edit.AddThemeColorOverride("caret_color", GardenMenuTheme.Brass);
        edit.AddThemeColorOverride("selection_color", GardenMenuTheme.BrassMuted);
    }

    private static void StyleSlider(HSlider slider)
    {
        var track = new StyleBoxFlat { BgColor = GardenMenuTheme.SurfaceRow, ContentMarginTop = 3f, ContentMarginBottom = 3f };
        track.SetCornerRadiusAll(2);
        var filled = new StyleBoxFlat { BgColor = GardenMenuTheme.BrassMuted, ContentMarginTop = 3f, ContentMarginBottom = 3f };
        filled.SetCornerRadiusAll(2);
        slider.AddThemeStyleboxOverride("slider", track);
        slider.AddThemeStyleboxOverride("grabber_area", filled);
        slider.AddThemeStyleboxOverride("grabber_area_highlight", filled);
        var grabber = BrassGrabber();
        slider.AddThemeIconOverride("grabber", grabber);
        slider.AddThemeIconOverride("grabber_highlight", grabber);
        slider.AddThemeIconOverride("grabber_disabled", grabber);
    }

    private static ImageTexture BrassGrabber()
    {
        var version = MenuThemePalette.Version;
        if (_grabber is not null && _grabberThemeVersion == version) return _grabber;
        _grabberThemeVersion = version;
        const int size = 18;
        using var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        var center = (size - 1) / 2f;
        var accent = GardenMenuTheme.Accent;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var distance = new Vector2(x - center, y - center).Length();
                if (distance <= 8f)
                    image.SetPixel(x, y, distance <= 3.5f ? GardenMenuTheme.Ivory : accent);
            }
        }
        return _grabber = ImageTexture.CreateFromImage(image);
    }
}
