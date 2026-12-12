using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

internal sealed class LooksExtrasEditor(CharacterCreatorController creator)
{
    private CharGenExtraCategory _category;
    private CharGenExtraLayer? _applied;
    private int _extraSelected = -1;
    private double _intensity;
    private int _colorCount;
    private int _colorIndex;
    private double _held;
    private bool _justPressed = true;
    private double _lastColorChangeAt;

    private CharGenCatalog Catalog => creator.Catalog;

    internal CharGenExtraCategory Category => _category;
    internal CharGenExtraLayer? Applied => _applied;
    internal int SelectedIndex => _extraSelected;

    internal (int ExtraSelected, int ColorIndex, double Intensity, CharGenExtraLayer? Applied) Snapshot =>
        (_extraSelected, _colorIndex, _intensity, _applied);

    internal void SetBumper(double heldSeconds, bool justPressed)
    {
        _held = heldSeconds;
        _justPressed = justPressed;
    }

    internal void ResetForNonExtra()
    {
        _extraSelected = -1;
        _intensity = 0;
        _colorCount = 0;
        _applied = null;
    }

    internal void ClearApplied() => _applied = null;

    internal void ResetSelectionOnly() => _extraSelected = -1;

    internal void SetCategory(CharGenExtraCategory category) => _category = category;

    internal Action EnterExtras()
    {
        _extraSelected = -1;
        _intensity = 0;
        _colorCount = 0;
        var before = creator.GetExtra(_category);
        _applied = before;
        return () => RestoreExtra(before);
    }

    internal bool HasExtras() => LooksModeConstants.ExtraCategories.Any(c => creator.GetExtra(c) is not null);

    internal bool IsApplied(IReadOnlyList<LooksFeatureRow> rows, int index) =>
        index >= 0 && index < rows.Count && _applied is { } layer && layer.Id == rows[index].Id;

    internal void SelectExtra(IReadOnlyList<LooksFeatureRow> rows, int index)
    {
        _extraSelected = index;
        _colorCount = Catalog.TintColors.Count;
        if (IsApplied(rows, index))
        {
            RestoreExtra(_applied);
            _intensity = _applied!.Opacity;
            _colorIndex = Math.Max(0, Catalog.TintColors.ToList().FindIndex(c => c.FormKey == _applied.ColorFormKey));
            return;
        }
        _intensity = 1;
        _colorIndex = Math.Clamp(_colorIndex, 0, Math.Max(0, _colorCount - 1));
        creator.SetExtra(_category, rows[index].Id, ColorKey(), 1f);
    }

    internal void RestoreExtra(CharGenExtraLayer? layer)
    {
        if (layer is null)
            creator.SetExtra(_category, null, null, 0f);
        else
            creator.SetExtra(layer.Category, layer.Id, layer.ColorFormKey, layer.Opacity);
    }

    internal void ClearTemporary(IReadOnlyList<LooksFeatureRow> rows)
    {
        if (!IsApplied(rows, _extraSelected))
            RestoreExtra(_applied);
    }

    internal void ToggleApply(IReadOnlyList<LooksFeatureRow> rows)
    {
        if (_extraSelected < 0)
            return;
        if (IsApplied(rows, _extraSelected))
        {
            _applied = null;
            creator.SetExtra(_category, null, null, 0f);
        }
        else
        {
            _applied = creator.GetExtra(_category);
        }
    }

    internal void ClearAll()
    {
        if (!HasExtras())
            return;
        creator.ClearAllExtras();
        _applied = null;
    }

    internal void Bumper(IReadOnlyList<LooksFeatureRow> rows, bool left)
    {
        if (_extraSelected < 0)
            return;
        if (_colorCount > 1)
        {
            var rate = _held > LooksModeConstants.ColorRateIncreaseAt ? LooksModeConstants.ColorRateFast : LooksModeConstants.ColorRateSlow;
            if (!_justPressed && _held - _lastColorChangeAt <= rate)
                return;
            var next = _colorIndex + (left ? -1 : 1);
            if (next >= 0 && next < _colorCount)
            {
                _colorIndex = next;
                CommitExtraChange(rows, _intensity);
            }
            _lastColorChangeAt = _held;
            _justPressed = false;
        }
        else if (_colorCount == 0 && _intensity > -1)
        {
            var ramp = Math.Min(LooksModeConstants.IntensityRampCeiling, _held) / LooksModeConstants.IntensityRampCeiling;
            var step = LooksModeConstants.IntensityStep + ramp * ramp * ramp * LooksModeConstants.IntensityRampEffect;
            _intensity = Math.Clamp(_intensity + (left ? -step : step), 0.01, 1);
            CommitExtraChange(rows, _intensity);
        }
    }

    internal LooksHint? ModifierHint()
    {
        if (_extraSelected < 0)
            return null;
        if (_colorCount > 1)
            return new LooksHint("$$COLOR " + (_colorIndex + 1).ToString("00", CultureInfo.InvariantCulture), "A", 'G', "D", 'L', _colorIndex > 0, _colorIndex < _colorCount - 1);
        return _colorCount == 0 && _intensity > 0
            ? new LooksHint(((int)Math.Round(_intensity * 100)).ToString(CultureInfo.InvariantCulture) + "%", "A", 'G', "D", 'L', _intensity > 0.01, _intensity < 1)
            : null;
    }

    private string? ColorKey() => _colorCount > 0 ? Catalog.TintColors[_colorIndex].FormKey : null;

    private void CommitExtraChange(IReadOnlyList<LooksFeatureRow> rows, double intensity)
    {
        var wasApplied = IsApplied(rows, _extraSelected);
        creator.SetExtra(_category, rows[_extraSelected].Id, ColorKey(), (float)intensity);
        if (wasApplied)
            _applied = creator.GetExtra(_category);
    }
}
