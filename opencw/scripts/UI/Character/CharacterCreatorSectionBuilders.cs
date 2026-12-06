using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using static Godot.Control;
using static OpenCommonwealth.UI.Character.CharacterCreatorHudArt;

namespace OpenCommonwealth.UI.Character;

internal sealed class CharacterCreatorSectionBuilders(
    CharacterCreatorController controller,
    ICharacterCreatorPanelHost host,
    CharacterCreatorDetailWidgets widgets)
{
    private static readonly (string Id, string Label)[] EyeColorOptions =
    [
        ("vanilla", "VANILLA"),
        ("warm_brown", "WARM BROWN"),
        ("dark_espresso", "ESPRESSO"),
        ("hazel_central", "HAZEL"),
        ("ocean_blue", "OCEAN BLUE"),
        ("ice_blue", "ICE BLUE"),
        ("emerald_green", "EMERALD"),
        ("steel_grey", "STEEL GREY"),
        ("amber_gold", "AMBER GOLD"),
        ("blue_amber_heterochromia", "BLUE/AMBER"),
        ("green_hazel_heterochromia", "GREEN/HAZEL"),
    ];

    private static readonly IReadOnlyDictionary<HairSubSection, Action<CharacterCreatorSectionBuilders, VBoxContainer>> HairBuilders =
        new Dictionary<HairSubSection, Action<CharacterCreatorSectionBuilders, VBoxContainer>>
        {
            [HairSubSection.Hairstyle] = (builders, parent) => builders.BuildHairstyleContent(parent),
            [HairSubSection.Eyebrows] = (builders, parent) => builders.BuildEyebrowsContent(parent),
            [HairSubSection.FacialHair] = (builders, parent) => builders.BuildFacialHairContent(parent),
            [HairSubSection.HairColor] = (builders, parent) => builders.BuildHairColorContent(parent),
        };

    private DiegeticPalette Palette => host.Palette;

    internal void BuildPresetsContent(VBoxContainer parent)
    {
        var presets = controller.Catalog.PresetsFor(controller.SelectedSex);
        if (presets.Count == 0)
        {
            widgets.AddNote(parent, "No Fallout 4 HumanRace face presets loaded from the active load order.");
            return;
        }

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 8);
        parent.AddChild(grid);

        foreach (var preset in presets)
        {
            var selected = string.Equals(preset.Id, controller.SelectedPresetId, StringComparison.OrdinalIgnoreCase);
            var id = preset.Id;
            var tooltip = string.IsNullOrWhiteSpace(preset.Description) ? preset.Id : preset.Description;
            var btn = host.CreatePill(
                preset.Label,
                HudIconKind.None,
                () => controller.SelectPreset(id),
                new Vector2(0f, 32f),
                isActive: selected,
                expand: true,
                tooltip: tooltip);
            grid.AddChild(btn);
        }
    }

    internal void BuildFaceRegionContent(VBoxContainer parent)
    {
        var region = controller.ActiveFaceRegion;
        var morph = controller.GetFaceMorph(region);
        var types = controller.Catalog.TypesFor(region);

        widgets.AddSectionHeader(parent, "TYPE");
        var typeRow = new HBoxContainer();
        typeRow.AddThemeConstantOverride("separation", 6);
        parent.AddChild(typeRow);

        var prevBtn = host.CreatePill(
            "<",
            HudIconKind.None,
            () =>
            {
                var count = Math.Max(1, types.Count);
                var next = ((morph.TypeIndex - 1) % count + count) % count;
                controller.SetFaceMorph(region, next, morph.Position, morph.Scale, morph.Angle);
            },
            new Vector2(32f, 28f));

        var typeLabel = new Label
        {
            Text = types.Count > 0 ? types[Math.Clamp(morph.TypeIndex, 0, types.Count - 1)] : $"Type {morph.TypeIndex + 1}",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        ApplyShadowedLabel(typeLabel, 12, Palette.Bright, Palette.Shadow);

        var nextBtn = host.CreatePill(
            ">",
            HudIconKind.None,
            () =>
            {
                var count = Math.Max(1, types.Count);
                var next = (morph.TypeIndex + 1) % count;
                controller.SetFaceMorph(region, next, morph.Position, morph.Scale, morph.Angle);
            },
            new Vector2(32f, 28f));

        typeRow.AddChild(prevBtn);
        typeRow.AddChild(typeLabel);
        typeRow.AddChild(nextBtn);

        widgets.AddHudSlider(parent, "Position", -1f, 1f, morph.Position, false, value =>
            controller.SetFaceMorph(region, morph.TypeIndex, value, morph.Scale, morph.Angle));
        widgets.AddHudSlider(parent, "Scale", -1f, 1f, morph.Scale, false, value =>
            controller.SetFaceMorph(region, morph.TypeIndex, morph.Position, value, morph.Angle));
        widgets.AddHudSlider(parent, "Angle", -1f, 1f, morph.Angle, false, value =>
            controller.SetFaceMorph(region, morph.TypeIndex, morph.Position, morph.Scale, value));

        if (region == FaceMorphRegion.Eyes)
            BuildEyeColorPresets(parent);

        var resetBtn = host.CreatePill(
            $"RESET {region.ToString().ToUpperInvariant()}",
            HudIconKind.Reset,
            () => controller.ResetFaceRegion(region),
            new Vector2(0f, 30f));
        parent.AddChild(resetBtn);
    }

    internal void BuildHairSectionContent(VBoxContainer parent, HairSubSection section)
    {
        if (HairBuilders.TryGetValue(section, out var build))
            build(this, parent);
    }

    internal void BuildExtrasContent(VBoxContainer parent)
    {
        var category = controller.ActiveExtraCategory;
        var activeLayer = controller.GetExtra(category);
        var options = controller.Catalog.ExtrasFor(category);

        widgets.AddSectionHeader(parent, $"STYLE ({options.Count})");
        if (options.Count == 0)
        {
            widgets.AddNote(parent, "No Fallout 4 tint templates loaded for this category.");
        }
        else
        {
            var grid = new GridContainer { Columns = 2 };
            grid.AddThemeConstantOverride("h_separation", 6);
            grid.AddThemeConstantOverride("v_separation", 6);
            parent.AddChild(grid);

            var noneBtn = host.CreatePill(
                "NONE",
                HudIconKind.None,
                () => controller.SetExtra(category, null, null, 0f),
                new Vector2(0f, 28f),
                isActive: activeLayer is null,
                expand: true);
            grid.AddChild(noneBtn);

            foreach (var opt in options)
            {
                var selected = activeLayer is not null && string.Equals(activeLayer.Id, opt.Id, StringComparison.OrdinalIgnoreCase);
                var id = opt.Id;
                var btn = host.CreatePill(
                    opt.Name,
                    HudIconKind.None,
                    () => controller.SetExtra(
                        category,
                        id,
                        activeLayer?.ColorFormKey ?? controller.Catalog.TintColors.FirstOrDefault()?.FormKey,
                        activeLayer?.Opacity > 0f ? activeLayer.Opacity : 0.75f),
                    new Vector2(0f, 28f),
                    isActive: selected,
                    expand: true);
                grid.AddChild(btn);
            }
        }

        widgets.AddSectionHeader(parent, "TINT COLOR");
        widgets.BuildColorSwatchGrid(
            parent,
            controller.Catalog.TintColors,
            activeLayer?.ColorFormKey,
            colorKey =>
            {
                if (activeLayer is not null)
                    controller.SetExtra(category, activeLayer.Id, colorKey, activeLayer.Opacity);
            });

        widgets.AddHudSlider(parent, "Opacity", 0f, 1f, activeLayer?.Opacity ?? 0f, true, value =>
        {
            if (activeLayer is not null)
                controller.SetExtra(category, activeLayer.Id, activeLayer.ColorFormKey, value);
        });
    }

    internal void BuildBodySliders(VBoxContainer parent)
    {
        var bw = controller.BodyWeights;
        widgets.AddHudSlider(parent, "Thin", 0f, 1f, bw.Thin, true, value =>
            controller.SetBodyWeights(new BodyWeights(value, bw.Muscular, bw.Large)));
        widgets.AddHudSlider(parent, "Muscular", 0f, 1f, bw.Muscular, true, value =>
            controller.SetBodyWeights(new BodyWeights(bw.Thin, value, bw.Large)));
        widgets.AddHudSlider(parent, "Large", 0f, 1f, bw.Large, true, value =>
            controller.SetBodyWeights(new BodyWeights(bw.Thin, bw.Muscular, value)));

        widgets.AddSectionHeader(parent, "PROFILES");
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        parent.AddChild(grid);

        widgets.AddBodyProfileButton(grid, "BALANCED", BodyWeights.Balanced);
        widgets.AddBodyProfileButton(grid, "LEAN", new BodyWeights(0.75f, 0.20f, 0.05f));
        widgets.AddBodyProfileButton(grid, "ATHLETIC", new BodyWeights(0.15f, 0.75f, 0.10f));
        widgets.AddBodyProfileButton(grid, "HEAVY", new BodyWeights(0.05f, 0.25f, 0.70f));
    }

    private void BuildEyeColorPresets(VBoxContainer parent)
    {
        widgets.AddSectionHeader(parent, "EYE COLOR");
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        parent.AddChild(grid);

        var current = string.IsNullOrWhiteSpace(controller.SelectedEyePresetId) ? "vanilla" : controller.SelectedEyePresetId;
        foreach (var (id, label) in EyeColorOptions)
        {
            var presetId = id;
            var btn = host.CreatePill(
                label,
                HudIconKind.None,
                () => controller.SetEyePreset(presetId),
                new Vector2(0f, 26f),
                isActive: string.Equals(current, id, StringComparison.OrdinalIgnoreCase),
                expand: true);
            grid.AddChild(btn);
        }
    }

    private void BuildFacialHairContent(VBoxContainer parent)
    {
        if (controller.IsFemale)
            widgets.AddNote(parent, "Facial hair is only available for male characters.");
        else
            widgets.BuildHeadPartSelector(parent, controller.Catalog.FacialHairFor(controller.SelectedSex), controller.SelectedFacialHairFormKey, key => controller.SelectFacialHair(key));
    }

    private void BuildHairstyleContent(VBoxContainer parent) =>
        widgets.BuildHeadPartSelector(parent, controller.Catalog.HairstylesFor(controller.SelectedSex), controller.SelectedHairFormKey, key => controller.SelectHair(key));

    private void BuildEyebrowsContent(VBoxContainer parent) =>
        widgets.BuildHeadPartSelector(parent, controller.Catalog.EyebrowsFor(controller.SelectedSex), controller.SelectedEyebrowFormKey, key => controller.SelectEyebrows(key));

    private void BuildHairColorContent(VBoxContainer parent) =>
        widgets.BuildColorSwatchGrid(parent, controller.Catalog.HairColors, controller.SelectedHairColorFormKey, key => controller.SelectHairColor(key));
}
