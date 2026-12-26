using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed class LooksModeController
{
    public const float SliderStep = 0.1f;
    public const double RepeatDelay = 0.4;
    public const double RepeatInterval = 0.08;
    public const double IntensityStep = LooksModeConstants.IntensityStep;
    public const double IntensityRampCeiling = LooksModeConstants.IntensityRampCeiling;
    public const double IntensityRampEffect = LooksModeConstants.IntensityRampEffect;
    public const double ColorRateSlow = LooksModeConstants.ColorRateSlow;
    public const double ColorRateFast = LooksModeConstants.ColorRateFast;
    public const double ColorRateIncreaseAt = LooksModeConstants.ColorRateIncreaseAt;
    public const double TriangleSize = LooksModeConstants.TriangleSize;
    public const string FaceLabelKeyHair = LooksModeConstants.FaceLabelKeyHair;
    public const string FaceLabelKeyFacialHair = LooksModeConstants.FaceLabelKeyFacialHair;
    public const string NoneKey = LooksModeConstants.NoneKey;

    private readonly CharacterCreatorController _creator;
    private readonly LooksExtrasEditor _extras;
    private readonly Action?[][] _functions;
    private LooksMode _mode = LooksMode.Start;
    private LooksFeature _feature = LooksFeature.None;
    private int _part = LooksModeConstants.NoPart;
    private Action? _undo;
    private bool _confirmClose;
    private string _panel = string.Empty;
    private List<LooksFeatureRow> _rows = new();
    private int _selected;
    private int _lastCategory;
    private string? _appliedId;
    private double _repeatHeld;
    private double _repeatAt;

    public LooksModeController(CharacterCreatorController creator, LooksEdit edit = LooksEdit.CharGen)
    {
        _creator = creator;
        _extras = new LooksExtrasEditor(creator);
        Edit = edit;
        if (edit == LooksEdit.Haircut) { _mode = LooksMode.Hair; _feature = LooksFeature.Hair; }
        _functions =
        [
            LooksInputBindings.Row(ConfirmCloseMenu, FaceMode, BodyMode, ExtrasMode, ChangeSex, () => ChangePreset(true), () => ChangePreset(false)),
            LooksInputBindings.Row(ConfirmCloseMenu, SculptMode, StartMode, TypeMode, ColorMode),
            LooksInputBindings.Row(null, AcceptChanges, CancelChanges),
            LooksInputBindings.Row(null, AcceptChanges, CancelChanges, null, null, null, null,
                () => Axis(LooksModeConstants.Rotate, true), () => Axis(LooksModeConstants.Rotate, false),
                () => Axis(LooksModeConstants.Scale, false), () => Axis(LooksModeConstants.Scale, true),
                () => Axis(LooksModeConstants.Slide, true), () => Axis(LooksModeConstants.Slide, false)),
            LooksInputBindings.Row(ConfirmCloseMenu, StyleMode, StartMode, TypeMode, ColorMode),
            LooksInputBindings.Row(null, null, CancelChanges, FeaturesApply, null, null, null, () => Bumper(true), () => Bumper(false)),
            LooksInputBindings.Row(null, null, StartMode, null, FeaturesClear),
        ];
    }

    public event Action? Changed;

    public LooksEdit Edit { get; }
    public LooksMode Mode => _mode;
    public LooksFeature Feature => _feature;
    public bool Sculpting => _mode == LooksMode.Sculpt;
    public IReadOnlyList<LooksFeatureRow> Rows => _rows;
    public int SelectedRow => _selected;
    public string PanelLabel => _panel;
    public bool PanelVisible => _mode is LooksMode.Feature or LooksMode.FeatureCategory;
    public bool TriangleVisible => _mode == LooksMode.Body;
    public string? FaceLabel => LooksHintBuilder.FaceLabel(Catalog, Edit, _mode, _feature, _part);

    public (double X, double Y) WeightPoint => BodyTriangleMath.ToPoint(
        _creator.BodyWeights, LooksModeConstants.ThinX, LooksModeConstants.ThinY,
        LooksModeConstants.MuscularX, LooksModeConstants.MuscularY, LooksModeConstants.LargeX, LooksModeConstants.LargeY);

    private CharGenCatalog Catalog => _creator.Catalog;
    private bool ChargenOrBody => Edit != LooksEdit.Haircut;
    private bool OnRegion => _part is >= 0 and < LooksModeConstants.RegionCount;
    private FaceMorphRegion Region => (FaceMorphRegion)_part;

    public void WeightPointChange(double x, double y)
    {
        if (_mode != LooksMode.Body) return;
        _creator.SetBodyWeights(BodyTriangleMath.FromPoint((float)x, (float)y,
            LooksModeConstants.ThinX, LooksModeConstants.ThinY, LooksModeConstants.MuscularX,
            LooksModeConstants.MuscularY, LooksModeConstants.LargeX, LooksModeConstants.LargeY));
        Raise();
    }

    public void SetBumper(double heldSeconds, bool justPressed) => _extras.SetBumper(heldSeconds, justPressed);

    public bool UserEvent(string name, bool keyboard) { var handled = Dispatch(name, keyboard); Raise(); return handled; }

    public const int MaxRepeatFiresPerTick = 10;

    public void BeginHold() { _repeatHeld = 0; _repeatAt = RepeatDelay; }

    public void HoldRepeat(string name, double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0) return;
        _repeatHeld += delta;
        var fired = 0;
        while (_repeatHeld >= _repeatAt && fired < MaxRepeatFiresPerTick)
        {
            RepeatEvent(name);
            _repeatAt += RepeatInterval;
            fired++;
        }
        if (_repeatHeld >= _repeatAt) _repeatAt = _repeatHeld + RepeatInterval;
    }

    public bool RepeatEvent(string name)
    {
        var before = Snapshot();
        var handled = Dispatch(name, true);
        if (!Equals(before, Snapshot())) Raise();
        return handled;
    }

    public void SelectRow(int index) { if (Select(index)) Raise(); }

    public void PressRow() { Press(); Raise(); }

    public IReadOnlyList<LooksHint> Hints() => LooksHintBuilder.Build(_creator, _extras, _rows, Edit, _mode, _feature, _part);

    private bool Dispatch(string name, bool keyboard)
    {
        if (_mode == LooksMode.Sculpt && name is "PageUp" or "PageDown") name = name == "PageUp" ? "Up" : "Down";
        if (_confirmClose || _mode == LooksMode.Start && name == "Cancel" && keyboard) return false;
        var slot = LooksInputBindings.ResolveSlot(_mode, name, keyboard);
        var function = slot < 0 ? null : _functions[(int)_mode][slot];
        if (function is null) return NavigationEvent(name);
        function();
        return name is not ("Up" or "Down" or "Left" or "Right");
    }

    private object Snapshot() => (_mode, _feature, _part, _selected, _extras.Snapshot, OnRegion ? _creator.GetFaceMorph(Region) : null);

    private void Raise()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            var applied = _mode == LooksMode.Feature && (_feature == LooksFeature.Extras ? _extras.IsApplied(_rows, i) : _rows[i].Id == _appliedId);
            if (_rows[i].Applied != applied) _rows[i] = _rows[i] with { Applied = applied };
        }
        Changed?.Invoke();
    }

    private bool Select(int index)
    {
        if (_mode is not (LooksMode.Feature or LooksMode.FeatureCategory) || index < 0 || index >= _rows.Count || index == _selected) return false;
        _selected = index;
        OnSelectionChange();
        return true;
    }

    private void Press()
    {
        if (_mode == LooksMode.FeatureCategory) SelectCategory();
        else if (_mode == LooksMode.Feature) AcceptChanges();
    }

    private bool NavigationEvent(string name)
    {
        var listMode = _mode is LooksMode.Feature or LooksMode.FeatureCategory;
        if (listMode && name == "Accept") { Press(); return true; }
        var step = name switch { "Up" or "Left" or "KeyUp" => -1, "Down" or "Right" or "KeyDown" => 1, _ => 0 };
        if (step == 0) return false;
        if (listMode)
        {
            if (name is "Left" or "Right") return false;
            Select(Math.Clamp(_selected + step, 0, Math.Max(0, _rows.Count - 1)));
            return true;
        }
        if (_mode is LooksMode.Face or LooksMode.Hair && Edit != LooksEdit.Haircut && name is "Up" or "Down" or "Left" or "Right")
        {
            (_part, _mode, _feature) = LooksFeatureRows.StepPart(_creator, Edit, _part, step);
            return true;
        }
        return false;
    }

    private void ConfirmCloseMenu()
    {
        if (_mode != LooksMode.Start && !(_mode == LooksMode.Hair && Edit == LooksEdit.Haircut)) return;
        if (_creator.TryConfirm()) _confirmClose = true;
    }

    private void ChangeSex()
    {
        if (_creator.AllowSexSwap && Edit == LooksEdit.CharGen)
            _creator.SetSex(_creator.IsFemale ? CharGenDefaults.Male : CharGenDefaults.Female);
    }

    private void ChangePreset(bool left)
    {
        var presets = Catalog.PresetsFor(_creator.SelectedSex);
        if (Edit != LooksEdit.CharGen || presets.Count == 0) return;
        var next = (LooksHintBuilder.PresetIndex(_creator) + (left ? -1 : 1) + presets.Count) % presets.Count;
        _creator.SelectPreset(presets[next].Id);
    }

    private void FaceMode() { if (_mode == LooksMode.Start) { _mode = LooksMode.Face; _feature = LooksFeature.None; _part = LooksModeConstants.NoPart; } }

    private void BodyMode()
    {
        if (_mode != LooksMode.Start || !ChargenOrBody) return;
        var weights = _creator.BodyWeights;
        _undo = () => _creator.SetBodyWeights(weights);
        _mode = LooksMode.Body;
    }

    private void ExtrasMode() { if (ChargenOrBody) EnterCategories(); }

    private void StartMode() { if (ChargenOrBody) { _mode = LooksMode.Start; _feature = LooksFeature.None; _part = LooksModeConstants.NoPart; } }

    private void SculptMode()
    {
        if (!OnRegion || !ChargenOrBody) return;
        var region = Region;
        var before = _creator.GetFaceMorph(region);
        _undo = () => _creator.SetFaceMorph(region, before.TypeIndex, before.Position, before.Scale, before.Angle);
        _mode = LooksMode.Sculpt;
    }

    private void ColorMode()
    {
        if (_mode == LooksMode.Hair && Edit != LooksEdit.BodyMod && LooksFeatureRows.HairColorRows(_creator).Count > 0)
            EnterFeature(LooksFeature.HairColor);
        else if (_mode == LooksMode.Face && _part == (int)FaceMorphRegion.Eyes && LooksFeatureRows.EyeRows(_creator).Count > 0)
            EnterFeature(LooksFeature.Eyes);
    }

    private void TypeMode()
    {
        if (_mode == LooksMode.Hair)
        {
            if (Edit == LooksEdit.Haircut && !_creator.IsFemale && Catalog.FacialHairFor(_creator.SelectedSex).Count > 0)
                EnterFeature(LooksFeature.Beard);
            return;
        }
        if (_part == LooksModeConstants.BeardPart && Catalog.FacialHairFor(_creator.SelectedSex).Count > 0)
            EnterFeature(LooksFeature.Beard);
        else if (OnRegion && LooksFeatureRows.MorphRows(_creator, _part).Count > 0)
            EnterFeature(LooksFeature.Morphs);
    }

    private void StyleMode()
    {
        if (_mode == LooksMode.Hair && Edit != LooksEdit.BodyMod && LooksFeatureRows.HairRows(_creator).Count > 1)
            EnterFeature(LooksFeature.Hair);
    }

    private void Axis(int axis, bool increase) { if (OnRegion) LooksFeatureRows.ApplySculptAxis(_creator, Region, axis, increase, SliderStep); }

    private void AcceptChanges() { _undo = null; PreviousMode(); }

    private void CancelChanges()
    {
        if (_mode == LooksMode.Feature && _feature == LooksFeature.Extras) _extras.ClearTemporary(_rows);
        _undo?.Invoke();
        _undo = null;
        _extras.ClearApplied();
        PreviousMode();
    }

    private void PreviousMode()
    {
        if (_mode == LooksMode.Sculpt) { _mode = LooksMode.Face; return; }
        if (_mode == LooksMode.Feature && _feature == LooksFeature.Extras) { _extras.ClearTemporary(_rows); EnterCategories(); return; }
        if (_mode == LooksMode.Feature)
        {
            var toHair = _feature is LooksFeature.Hair or LooksFeature.HairColor || _feature == LooksFeature.Beard && Edit == LooksEdit.Haircut;
            _mode = toHair ? LooksMode.Hair : LooksMode.Face;
            _feature = toHair ? LooksFeature.Hair : LooksFeature.None;
            _rows = new();
            return;
        }
        _mode = LooksMode.Start;
        _feature = LooksFeature.None;
        _part = LooksModeConstants.NoPart;
    }

    private void EnterFeature(LooksFeature feature)
    {
        _mode = LooksMode.Feature;
        _feature = feature;
        _panel = LooksFeatureRows.PanelLabelFor(feature);
        _extras.ResetForNonExtra();
        (_rows, _undo) = LooksFeatureRows.OpenFeature(_creator, feature, _part, _extras.EnterExtras, _extras.Category);
        var current = LooksFeatureRows.CurrentId(_creator, feature, _part, _extras.Applied);
        _appliedId = current;
        _selected = Math.Max(0, _rows.FindIndex(r => r.Id == current));
        if (feature == LooksFeature.Extras && _rows.Count > 0)
            _extras.SelectExtra(_rows, _selected);
    }

    private void OnSelectionChange()
    {
        if (_mode == LooksMode.FeatureCategory) { _lastCategory = _selected; return; }
        if (_mode != LooksMode.Feature || _selected >= _rows.Count) return;
        if (_feature == LooksFeature.Extras) _extras.SelectExtra(_rows, _selected);
        else LooksFeatureRows.ApplyNonExtraSelection(_creator, _feature, _part, _rows[_selected].Id);
    }

    private void EnterCategories()
    {
        _mode = LooksMode.FeatureCategory;
        _feature = LooksFeature.None;
        _panel = "$EXTRAS";
        _rows = LooksFeatureRows.CategoryRows(_creator);
        _selected = Math.Clamp(_lastCategory, 0, Math.Max(0, _rows.Count - 1));
        _extras.ResetSelectionOnly();
        _undo = null;
    }

    private void SelectCategory()
    {
        if (_rows.Count == 0) return;
        _extras.SetCategory((CharGenExtraCategory)int.Parse(_rows[_selected].Id!, CultureInfo.InvariantCulture));
        EnterFeature(LooksFeature.Extras);
    }

    private void FeaturesClear() => _extras.ClearAll();
    private void FeaturesApply() { if (_feature == LooksFeature.Extras) _extras.ToggleApply(_rows); }
    private void Bumper(bool left) { if (_mode == LooksMode.Feature && _feature == LooksFeature.Extras) _extras.Bumper(_rows, left); }
}
