using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Eye;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.UI.Menus;

namespace OpenCommonwealth.UI.Character;

internal sealed class LooksFacePanel
{
    private const int EyeFeature = 1;
    private const int MaxResults = 60;
    private const float EvenBelow = 0.005f;

    private readonly CharacterCreatorController _creator;
    private readonly LooksMenuWidgets _ui;
    private string _query = string.Empty;

    internal LooksFacePanel(CharacterCreatorController creator, LooksMenuWidgets ui)
    {
        _creator = creator;
        _ui = ui;
    }

    internal void Build(VBoxContainer into)
    {
        var search = new LineEdit { Text = _query, MaxLength = 40, PlaceholderText = "Search face shapes...", ClearButtonEnabled = true };
        _ui.StyleLineEdit(search);
        var results = Column();
        var editor = Column();
        search.TextChanged += text =>
        {
            _query = text;
            ShowResults(results, editor);
        };
        search.TextSubmitted += _ =>
        {
            if (!string.IsNullOrWhiteSpace(_query) && Found().FirstOrDefault() is { } first) Pick(first.Entries[0]);
        };
        into.AddChild(search);
        into.AddChild(results);
        into.AddChild(editor);
        BuildEditor(editor);
        ShowResults(results, editor);
    }

    private static VBoxContainer Column()
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 12);
        return column;
    }

    private IReadOnlyList<FaceMorphCategory> Found() => FaceMorphBrowser.Search(_creator.Catalog, _creator.SelectedSex, _query);

    private void ShowResults(VBoxContainer results, VBoxContainer editor)
    {
        bool searching = !string.IsNullOrWhiteSpace(_query);
        editor.Visible = !searching;
        results.Visible = searching;
        foreach (var child in results.GetChildren())
        {
            results.RemoveChild(child);
            child.QueueFree();
        }
        if (!searching)
            return;
        int left = MaxResults, found = 0;
        foreach (var category in Found())
        {
            found += category.Entries.Count;
            if (left <= 0) continue;
            _ui.AddHeading(results, $"{category.Title.ToUpperInvariant()}  ({category.Entries.Count})");
            var flow = _ui.AddFlow(results, 6);
            var chosen = _creator.GetFaceMorph(category.Region).Shape;
            foreach (var entry in category.Entries.Take(left))
                flow.AddChild(_ui.MakeButton(entry.Title, () => Pick(entry), emphasized: IsShape(entry, chosen), clipText: false));
            left -= category.Entries.Count;
        }
        if (found == 0)
            _ui.AddNote(results, "No face shapes match that search.");
        else if (found > MaxResults)
            _ui.AddNote(results, $"Showing the first {MaxResults} of {found} shapes. Type more to narrow it down.");
    }

    private void Pick(FaceMorphEntry entry)
    {
        _query = string.Empty;
        _creator.PickFaceShape(entry);
        GardenLooksMenu.FeaturePicked?.Invoke(FeatureOf(entry.Region));
    }

    private static bool IsShape(FaceMorphEntry entry, string? shape) =>
        string.Equals(entry.Morph, shape, StringComparison.OrdinalIgnoreCase);

    private void BuildEditor(VBoxContainer into)
    {
        var region = _creator.ActiveFaceRegion;
        _ui.AddHeading(into, "REGION");
        var regions = _ui.AddFlow(into, 6);
        foreach (var candidate in Enum.GetValues<FaceMorphRegion>())
        {
            regions.AddChild(_ui.MakeButton(RegionName(candidate), () =>
            {
                _creator.SetFaceRegion(candidate);
                GardenLooksMenu.FeaturePicked?.Invoke(FeatureOf(candidate));
            }, emphasized: candidate == region, minWidth: 64));
        }

        BuildSculpt(into, region);

        var catalog = _creator.Catalog;
        if (catalog.SkinTones.Count > 0)
            _ui.AddSwatches(into, "SKIN TONE", catalog.SkinTones, _creator.SelectedSkinToneFormKey, _creator.SelectSkinTone);
        BuildEyeColor(into);
        _ui.AddNote(into, "Skin tone, eye color and facial sculpt morphs apply live to the head mesh and save with your character.");
    }

    private void BuildSculpt(VBoxContainer into, FaceMorphRegion region)
    {
        var morph = _creator.GetFaceMorph(region);
        var shapes = FaceMorphBrowser.Shapes(_creator.Catalog, _creator.SelectedSex).Where(shape => shape.Region == region).ToList();
        int selected = shapes.FindIndex(shape => IsShape(shape, morph.Shape)) + 1;
        if (shapes.Count > 0)
        {
            var labels = new List<string> { "Default" };
            labels.AddRange(shapes.Select(shape => shape.Title));
            _ui.AddStepper(into, "SHAPE", labels, selected, index =>
            {
                if (index == 0) _creator.ResetFaceRegion(region);
                else _creator.PickFaceShape(shapes[index - 1]);
            });
        }
        else
        {
            _ui.AddNote(into, $"The game data has no {RegionName(region)} shapes for this character.");
        }

        if (selected > 0 || morph.HasSculpt)
        {
            AddAxis(into, region, "POSITION", morph.Position, (state, value) => state with { Position = value });
            AddAxis(into, region, "SCALE", morph.Scale, (state, value) => state with { Scale = value });
            AddAxis(into, region, "ANGLE", morph.Angle, (state, value) => state with { Angle = value });
            AddAxis(into, region, "ASYMMETRY", morph.Asymmetry, (state, value) => state with { Asymmetry = value }, SideText);
            into.AddChild(_ui.MakeButton("RESET " + RegionName(region), () => _creator.ResetFaceRegion(region)));
        }

        into.AddChild(_ui.MakeButton(
            _creator.VanillaSafe ? "VANILLA SAFE RANGE: ON" : "VANILLA SAFE RANGE: OFF",
            () => _creator.SetVanillaSafe(!_creator.VanillaSafe),
            emphasized: _creator.VanillaSafe));
    }

    private void AddAxis(
        VBoxContainer into,
        FaceMorphRegion region,
        string title,
        float value,
        Func<FaceMorphRegionState, float, FaceMorphRegionState> set,
        Func<float, string>? format = null)
    {
        float limit = _creator.FaceRangeLimit;
        _ui.AddSlider(into, title, value, (-limit, limit), next => _creator.EditFaceMorph(region, state => set(state, next)), format);
    }

    private static string SideText(float value) =>
        MathF.Abs(value) < EvenBelow ? "EVEN" : $"{MathF.Abs(value):0.00} THEIR {(value < 0f ? "LEFT" : "RIGHT")}";

    private void BuildEyeColor(VBoxContainer into)
    {
        var eyes = _creator.Catalog.EyesFor(_creator.SelectedSex);
        if (eyes.Count > 0)
        {
            var labels = new List<string> { "Default" };
            labels.AddRange(eyes.Select(e => e.Name));
            int selectedEye = string.IsNullOrWhiteSpace(_creator.SelectedEyeFormKey)
                ? 0
                : Math.Max(0, eyes.ToList().FindIndex(e => string.Equals(e.FormKey, _creator.SelectedEyeFormKey, StringComparison.OrdinalIgnoreCase)) + 1);
            _ui.AddStepper(into, "EYES", labels, selectedEye, index =>
            {
                _creator.SelectEyes(index == 0 ? null : eyes[index - 1].FormKey);
                GardenLooksMenu.FeaturePicked?.Invoke(EyeFeature);
            });
        }
        var keys = EyeAppearanceConfig.Presets.Keys.ToList();
        if (keys.Count == 0)
            return;
        int current = Math.Max(0, keys.FindIndex(key => string.Equals(key, _creator.SelectedEyePresetId, StringComparison.OrdinalIgnoreCase)));
        _ui.AddStepper(into, eyes.Count > 0 ? "EYE SHADER TINT" : "EYE COLOR", keys.Select(FormatPresetLabel).ToList(), current, index =>
        {
            _creator.SetEyePreset(index == 0 ? null : keys[index]);
            GardenLooksMenu.FeaturePicked?.Invoke(EyeFeature);
        });
    }

    private static int FeatureOf(FaceMorphRegion region) => region switch
    {
        FaceMorphRegion.Eyes => EyeFeature,
        FaceMorphRegion.Nose => 2,
        FaceMorphRegion.Mouth => 3,
        _ => 0,
    };

    private static string FormatPresetLabel(string id) =>
        string.Join(' ', id.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private string RegionName(FaceMorphRegion region) =>
        FaceMorphBrowser.RegionTitle(_creator.Catalog, region).ToUpperInvariant();
}
