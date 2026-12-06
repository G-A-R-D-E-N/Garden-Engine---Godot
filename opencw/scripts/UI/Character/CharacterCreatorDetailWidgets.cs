using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using static Godot.Control;
using static OpenCommonwealth.UI.Character.CharacterCreatorHudArt;

namespace OpenCommonwealth.UI.Character;

internal sealed class CharacterCreatorDetailWidgets(
    CharacterCreatorController controller,
    ICharacterCreatorPanelHost host,
    Action syncBodyTriangle)
{
    private DiegeticPalette Palette => host.Palette;

    internal Control CreateStripPill(string label, HudIconKind icon, float width, bool active, Action onPressed) =>
        host.CreatePill(label, icon, onPressed, new Vector2(width, 32f), isActive: active);

    internal void AddBodyProfileButton(GridContainer grid, string label, BodyWeights weights)
    {
        var btn = host.CreatePill(
            label,
            HudIconKind.None,
            () => controller.SetBodyWeights(weights),
            new Vector2(0f, 28f),
            expand: true);
        grid.AddChild(btn);
    }

    internal void BuildHeadPartSelector(
        VBoxContainer parent,
        IReadOnlyList<CharGenHeadPartOption> options,
        string? selectedKey,
        Action<string?> onSelect)
    {
        if (options.Count == 0)
        {
            AddNote(parent, "No playable Fallout 4 HDPT entries loaded for this slot.");
            return;
        }

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        parent.AddChild(grid);

        var noneBtn = host.CreatePill(
            "NONE",
            HudIconKind.None,
            () => onSelect(null),
            new Vector2(0f, 28f),
            isActive: string.IsNullOrWhiteSpace(selectedKey),
            expand: true);
        grid.AddChild(noneBtn);

        foreach (var opt in options)
        {
            var isSelected = string.Equals(opt.FormKey, selectedKey, StringComparison.OrdinalIgnoreCase);
            var key = opt.FormKey;
            var btn = host.CreatePill(
                opt.Name,
                HudIconKind.None,
                () => onSelect(key),
                new Vector2(0f, 28f),
                isActive: isSelected,
                expand: true,
                tooltip: opt.FormKey);
            grid.AddChild(btn);
        }
    }

    internal void BuildColorSwatchGrid(
        VBoxContainer parent,
        IReadOnlyList<CharGenColorSwatch> swatches,
        string? selectedKey,
        Action<string> onSelect)
    {
        if (swatches.Count == 0)
        {
            AddNote(parent, "No playable Fallout 4 CLFM colors loaded.");
            return;
        }

        var grid = new GridContainer { Columns = 6 };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        parent.AddChild(grid);

        foreach (var swatch in swatches)
        {
            var isSelected = string.Equals(swatch.FormKey, selectedKey, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                CustomMinimumSize = new Vector2(38f, 24f),
                TooltipText = swatch.Name,
                FocusMode = FocusModeEnum.None,
            };
            var fill = new Color(swatch.R, swatch.G, swatch.B, 1f);
            var border = isSelected ? Palette.Bright : Palette.Hairline;
            var width = isSelected ? 2 : 1;
            btn.AddThemeStyleboxOverride("normal", CreateFlatBorderStyle(fill, border, width, 0));
            btn.AddThemeStyleboxOverride("hover", CreateFlatBorderStyle(fill.Lightened(0.10f), Palette.Bright, 2, 0));
            btn.AddThemeStyleboxOverride("pressed", CreateFlatBorderStyle(fill.Lightened(0.10f), Palette.Bright, 2, 0));
            var key = swatch.FormKey;
            btn.Pressed += () => onSelect(key);
            grid.AddChild(btn);
        }
    }

    internal void AddHudSlider(
        VBoxContainer parent,
        string label,
        float minValue,
        float maxValue,
        float currentValue,
        bool asPercent,
        Action<float> onChanged)
    {
        var slider = host.CreateSlider(label, minValue, maxValue, currentValue, asPercent, value =>
        {
            if (!host.BeginSliderChange()) return;
            try
            {
                onChanged(value);
                syncBodyTriangle();
            }
            finally
            {
                host.EndSliderChange();
            }
        });
        parent.AddChild(slider);
    }

    internal void AddSectionHeader(VBoxContainer parent, string text)
    {
        var label = new Label { Text = "- " + text };
        ApplyShadowedLabel(label, 11, Palette.Mid, Palette.Shadow);
        parent.AddChild(label);
    }

    internal void AddNote(VBoxContainer parent, string text)
    {
        var label = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        ApplyShadowedLabel(label, 11, Palette.Muted, Palette.Shadow);
        parent.AddChild(label);
    }

    internal static void ClearChildren(Node container)
    {
        foreach (Node child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }
}
