using System;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed class CharacterCreatorController
{
    public const string InputLayerId = "LooksMenu";

    private readonly CharGenCatalog _catalog;
    private readonly CharGenUndoStack<CharGenEditPoint> _history = new();
    private readonly CharGenAppearanceState _openingState;
    private readonly CharGenAppearanceState? _openingSpouseState;
    private readonly Func<string, bool> _sexAvailable;
    private readonly Action<CharGenAppearanceState>? _onPreview;
    private readonly Action<string>? _onSexSwapped;
    private readonly Action<CharGenAppearanceState>? _onSpouseAppearanceChanged;
    private readonly Func<bool>? _isInterruptBlocked;
    private readonly ICharGenInputLock? _inputLock;
    private readonly Action<string>? _log;

    private CharacterCreatorStateStore _state;
    private CharGenEditPoint _current;
    private bool _customName;
    private bool _inputLayerPushed;

    public CharacterCreatorController(
        CharGenCatalog? catalog = null,
        CharGenAppearanceState? initialState = null,
        bool allowSexSwap = true,
        Func<string, bool>? sexAvailable = null,
        Action<CharGenAppearanceState>? onPreview = null,
        Action<string>? onSexSwapped = null,
        ICharGenInputLock? inputLock = null,
        Action<string>? log = null,
        Func<bool>? isInterruptBlocked = null,
        Action<CharGenAppearanceState>? onSpouseAppearanceChanged = null,
        CharGenAppearanceState? initialSpouseState = null)
    {
        _catalog = catalog ?? CharGenCatalog.Empty;
        AllowSexSwap = allowSexSwap;
        _sexAvailable = sexAvailable ?? (_ => true);
        _onPreview = onPreview;
        _onSexSwapped = onSexSwapped;
        _isInterruptBlocked = isInterruptBlocked;
        _onSpouseAppearanceChanged = onSpouseAppearanceChanged;
        _inputLock = inputLock;
        _log = log;

        var start = initialState ?? CharGenAppearanceState.Default();
        _state = new CharacterCreatorStateStore(_catalog, start);

        var startName = string.IsNullOrWhiteSpace(start.PlayerName) ? _catalog.DefaultNameFor(_state.Sex) : start.PlayerName.Trim();
        _customName = !_catalog.IsDefaultName(startName);
        NameModel = new CharacterNameModel(startName, CharacterNameRules.Special);
        NameModel.Changed += () => Changed?.Invoke();

        _openingState = _state.CaptureState(PlayerName);
        _openingSpouseState = initialSpouseState is not null
            && string.Equals(initialSpouseState.Sex, OtherSexOf(_openingState.Sex), StringComparison.OrdinalIgnoreCase)
            ? initialSpouseState
            : null;
        _current = CharGenEditPoint.Capture(_state, PlayerName, _customName);
        VanillaSafe = _state.WithinVanilla;
    }

    public event Action? Changed;
    public event Action<bool>? Finished;

    public CharGenCatalog Catalog => _catalog;
    public bool AllowSexSwap { get; }
    public bool IsFinished { get; private set; }
    public bool IsInputLayerHeld => _inputLayerPushed;
    public CharGenTab ActiveTab { get; private set; } = CharGenTab.Identity;
    public FaceMorphRegion ActiveFaceRegion { get; private set; } = FaceMorphRegion.Forehead;
    public CharGenExtraCategory ActiveExtraCategory { get; private set; } = CharGenExtraCategory.Makeup;
    public CharGenZoomMode ZoomMode { get; private set; } = CharGenZoomMode.Medium;
    public CharacterNameModel NameModel { get; }
    public string SelectedSex => _state.Sex;
    public bool IsFemale => _state.IsFemale;
    public string PlayerName => NameModel.Name;
    public string SelectedPresetId => _state.PresetId;
    public string? SelectedHairFormKey => _state.HairFormKey;
    public string? SelectedEyebrowFormKey => _state.EyebrowFormKey;
    public string? SelectedFacialHairFormKey => _state.FacialHairFormKey;
    public string? SelectedEyeFormKey => _state.EyeFormKey;
    public string? SelectedHairColorFormKey => _state.HairColorFormKey;
    public string? SelectedFacialHairColorFormKey => _state.FacialHairColorFormKey;
    public string? SelectedEyePresetId => _state.EyePresetId;
    public string? SelectedSkinToneFormKey => _state.SkinToneFormKey;
    public bool IsHairCleared => _state.HairCleared;
    public bool AreEyebrowsCleared => _state.EyebrowsCleared;
    public bool IsFacialHairCleared => _state.FacialHairCleared;
    public bool AreEyesCleared => _state.EyesCleared;
    public bool IsInterruptBlocked => _isInterruptBlocked?.Invoke() == true;
    public CharGenAppearanceState? SpouseAppearanceState => _state.CaptureOtherSexState(_catalog);
    public BodyWeights BodyWeights => _state.BodyWeights;
    public string StatusMessage { get; private set; } = string.Empty;
    public CharGenAppearanceState State => _state.CaptureState(PlayerName);
    public bool CanUndo => !IsFinished && _history.CanUndo;
    public bool CanRedo => !IsFinished && _history.CanRedo;
    public bool IsComparing { get; private set; }
    public bool VanillaSafe { get; private set; }
    public float FaceRangeLimit => VanillaSafe ? FaceMorphLimits.VanillaAxis : FaceMorphLimits.ExtendedAxis;

    public void Open()
    {
        if (!_inputLayerPushed)
        {
            _inputLayerPushed = true;
            _inputLock?.Push(InputLayerId);
        }
        _log?.Invoke("LooksMenu: Opened");
    }

    public void SetTab(CharGenTab tab) { if (ActiveTab != tab) { ActiveTab = tab; Changed?.Invoke(); } }

    public void SetFaceRegion(FaceMorphRegion region) { if (ActiveFaceRegion != region) { ActiveFaceRegion = region; Changed?.Invoke(); } }

    public void SetExtraCategory(CharGenExtraCategory category) { if (ActiveExtraCategory != category) { ActiveExtraCategory = category; Changed?.Invoke(); } }

    public void SetZoom(CharGenZoomMode mode) { if (ZoomMode != mode) { ZoomMode = mode; Changed?.Invoke(); } }

    public bool SetSex(string sex)
    {
        if (IsFinished) return false;
        var normalized = CharGenDefaults.NormalizeSex(sex);
        if (string.Equals(_state.Sex, normalized, StringComparison.OrdinalIgnoreCase)) return true;
        if (!AllowSexSwap)
        {
            StatusMessage = "Sex swap is only available during pre-war character creation.";
            Changed?.Invoke();
            return false;
        }
        if (IsInterruptBlocked)
        {
            StatusMessage = "Wait for the current animation to finish.";
            Changed?.Invoke();
            return false;
        }
        if (!_sexAvailable(normalized))
        {
            StatusMessage = "That character rig is not available.";
            Changed?.Invoke();
            return false;
        }
        var leavingSpouse = _state.ApplySexChange(normalized, _catalog);
        if (!_customName) SetNameDirect(_catalog.DefaultNameFor(_state.Sex));
        StatusMessage = string.Empty;
        _onSpouseAppearanceChanged?.Invoke(leavingSpouse);
        _onSexSwapped?.Invoke(_state.Sex);
        NotifyPreviewAndChanged();
        return true;
    }

    public bool SetPlayerName(string text)
    {
        if (IsFinished) return false;
        if (!NameModel.IsEditing && !NameModel.BeginEdit()) return false;
        NameModel.Editor!.ReplaceAll(text ?? string.Empty, (text ?? string.Empty).Length);
        NameModel.EndEdit();
        _customName = !_catalog.IsDefaultName(NameModel.Name);
        StatusMessage = NameModel.CurrentCheck.Message ?? string.Empty;
        NotifyPreviewAndChanged("name");
        return NameModel.CurrentCheck.IsValid;
    }

    public bool SelectPreset(string presetId)
    {
        if (IsFinished || string.IsNullOrWhiteSpace(presetId)) return false;
        var presets = _catalog.PresetsFor(_state.Sex);
        var match = presets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (presets.Count > 0 && match is null) return false;
        _state.PresetId = match?.Id ?? presetId;
        if (match?.Appearance is { } presetAppearance)
            _state.ApplyPresetAppearance(presetAppearance, _catalog);
        StatusMessage = string.Empty;
        NotifyPreviewAndChanged();
        return true;
    }

    public void SelectHair(string? formKey)
    {
        if (IsFinished) return;
        _state.HairFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        _state.HairCleared = _state.HairFormKey is null;
        NotifyPreviewAndChanged();
    }

    public void SelectEyebrows(string? formKey)
    {
        if (IsFinished) return;
        _state.EyebrowFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        _state.EyebrowsCleared = _state.EyebrowFormKey is null;
        NotifyPreviewAndChanged();
    }

    public bool SelectFacialHair(string? formKey)
    {
        if (IsFinished) return false;
        if (IsFemale)
        {
            _state.FacialHairFormKey = null;
            _state.FacialHairCleared = false;
            NotifyPreviewAndChanged();
            return false;
        }
        _state.FacialHairFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        _state.FacialHairCleared = _state.FacialHairFormKey is null;
        NotifyPreviewAndChanged();
        return true;
    }

    public void SelectEyes(string? formKey)
    {
        if (IsFinished) return;
        _state.EyeFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        _state.EyesCleared = false;
        NotifyPreviewAndChanged();
    }

    public void SelectHairColor(string? formKey)
    {
        if (IsFinished) return;
        _state.HairColorFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        NotifyPreviewAndChanged();
    }

    public void SelectFacialHairColor(string? formKey)
    {
        if (IsFinished || IsFemale) return;
        _state.FacialHairColorFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        NotifyPreviewAndChanged();
    }

    public void SelectSkinTone(string? formKey)
    {
        if (IsFinished) return;
        _state.SkinToneFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        NotifyPreviewAndChanged();
    }

    public void SetBodyWeights(BodyWeights weights)
    {
        if (IsFinished) return;
        _state.BodyWeights = BodyTriangleMath.Normalize(weights.Thin, weights.Muscular, weights.Large);
        NotifyPreviewAndChanged("body");
    }

    public FaceMorphRegionState GetFaceMorph(FaceMorphRegion region) => _state.GetFaceMorph(region);

    public void SetFaceMorph(FaceMorphRegion region, int typeIndex, float position, float scale, float angle) =>
        EditFaceMorph(region, morph => morph with { TypeIndex = typeIndex, Position = position, Scale = scale, Angle = angle });

    public void EditFaceMorph(FaceMorphRegion region, Func<FaceMorphRegionState, FaceMorphRegionState> edit, bool? vanillaSafe = null)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (IsFinished) return;
        if (vanillaSafe is { } safe && safe != VanillaSafe)
        {
            VanillaSafe = safe;
            if (safe) _state.ClampFaceMorphs();
        }
        var before = _state.GetFaceMorph(region);
        _state.SetFaceMorph(_catalog, edit(before) with { Region = region }, FaceRangeLimit);
        NotifyPreviewAndChanged(CharGenEditPoint.SliderGesture(before, _state.GetFaceMorph(region)));
    }

    public void PickFaceShape(FaceMorphEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (IsFinished) return;
        ActiveFaceRegion = entry.Region;
        EditFaceMorph(entry.Region, morph => morph with
        {
            TypeIndex = entry.TypeIndex,
            Shape = entry.Morph,
            Position = morph.HasSculpt ? morph.Position : FaceMorphLimits.VanillaAxis,
        });
    }

    public void SetVanillaSafe(bool enabled)
    {
        if (IsFinished || VanillaSafe == enabled) return;
        VanillaSafe = enabled;
        if (enabled) _state.ClampFaceMorphs();
        NotifyPreviewAndChanged();
    }

    public void ResetFaceRegion(FaceMorphRegion region)
    {
        if (IsFinished) return;
        _state.ResetFaceRegion(region);
        NotifyPreviewAndChanged();
    }

    public CharGenExtraLayer? GetExtra(CharGenExtraCategory category) => _state.GetExtra(category);
    public System.Collections.Generic.IReadOnlyList<CharGenExtraLayer> GetExtras(CharGenExtraCategory category) => _state.GetExtras(category);
    public CharGenExtraLayer? GetExtraLayer(CharGenExtraCategory category, string extraId) => _state.GetExtraLayer(category, extraId);
    public CharGenExtraLayer? GetPresetExtra(CharGenExtraCategory category) => _state.GetPresetExtra(category);

    public void SetExtra(CharGenExtraCategory category, string? extraId, string? colorFormKey, float opacity)
    {
        if (IsFinished) return;
        var before = _state.GetExtra(category);
        _state.SetExtra(_catalog, category, extraId, colorFormKey, opacity);
        var after = _state.GetExtra(category);
        NotifyPreviewAndChanged(before is not null && after == before with { Opacity = after?.Opacity ?? 0f } ? "opacity:" + category : null);
    }

    public void SetExtraLayer(CharGenExtraCategory category, string extraId, string? colorFormKey, float opacity)
    {
        if (IsFinished || string.IsNullOrWhiteSpace(extraId)) return;
        var before = _state.GetExtraLayer(category, extraId);
        _state.SetExtraLayer(_catalog, category, extraId, colorFormKey, opacity);
        var after = _state.GetExtraLayer(category, extraId);
        NotifyPreviewAndChanged(before is not null && after == before with { Opacity = after?.Opacity ?? 0f } ? $"opacity:{category}:{extraId}" : null);
    }

    public void ClearExtraCategory(CharGenExtraCategory category)
    {
        if (IsFinished) return;
        _state.ClearExtraCategory(category);
        NotifyPreviewAndChanged();
    }

    public void ClearAllExtras()
    {
        if (IsFinished) return;
        _state.ClearAllExtras();
        NotifyPreviewAndChanged();
    }

    public void Randomize(Random? rng = null)
    {
        if (IsFinished) return;
        _state.Randomize(_catalog, rng ?? Random.Shared);
        NotifyPreviewAndChanged();
    }

    public void ResetToOpening()
    {
        if (IsFinished) return;
        if (IsInterruptBlocked)
        {
            StatusMessage = "Wait for the current animation to finish.";
            Changed?.Invoke();
            return;
        }
        var previousSpouse = _state.CaptureOtherSexState(_catalog);
        var hadSpouse = previousSpouse is not null;
        var sexChanged = _state.ResetTo(_openingState);
        SetNameDirect(_openingState.PlayerName);
        _customName = !_catalog.IsDefaultName(_openingState.PlayerName);
        StatusMessage = string.Empty;
        var spouseReset = false;
        if (sexChanged || hadSpouse)
        {
            var openingSpouse = _catalog.OpeningLook(OtherSexOf(_state.Sex));
            spouseReset = hadSpouse && previousSpouse!.VisualEquals(openingSpouse) != true;
            _onSpouseAppearanceChanged?.Invoke(openingSpouse);
        }
        if (sexChanged) _onSexSwapped?.Invoke(_state.Sex);
        NotifyPreviewAndChanged(forceHistory: spouseReset);
    }

    public bool Undo()
    {
        if (IsFinished) return false;
        if (IsInterruptBlocked)
        {
            StatusMessage = "Wait for the current animation to finish.";
            Changed?.Invoke();
            return false;
        }
        return _history.TryUndo(_current, out var point) && Restore(point);
    }

    public bool Redo()
    {
        if (IsFinished) return false;
        if (IsInterruptBlocked)
        {
            StatusMessage = "Wait for the current animation to finish.";
            Changed?.Invoke();
            return false;
        }
        return _history.TryRedo(_current, out var point) && Restore(point);
    }

    public void EndGesture() => _history.EndGesture();

    public void SetComparing(bool comparing)
    {
        if (IsFinished || IsComparing == comparing) return;
        IsComparing = comparing;
        _onPreview?.Invoke(comparing ? _openingState : State);
        Changed?.Invoke();
    }

    public bool TryConfirm()
    {
        if (IsFinished) return false;
        if (IsInterruptBlocked)
        {
            StatusMessage = "Wait for the current animation to finish.";
            Changed?.Invoke();
            return false;
        }
        SetComparing(false);
        if (NameModel.IsEditing) NameModel.EndEdit();
        if (NameModel.CurrentCheck is { IsValid: false, Message: { } problem })
        {
            StatusMessage = problem;
            Changed?.Invoke();
            return false;
        }
        IsFinished = true;
        PopInputLayer();
        _log?.Invoke("LooksMenu: Confirmed");
        Finished?.Invoke(true);
        return true;
    }

    public void Cancel()
    {
        if (IsFinished) return;
        IsFinished = true;
        var sexChanged = !string.Equals(_state.Sex, _openingState.Sex, StringComparison.OrdinalIgnoreCase);
        if (_state.CaptureOtherSexState(_catalog) is not null || sexChanged)
            _onSpouseAppearanceChanged?.Invoke(_openingSpouseState ?? _catalog.OpeningLook(OtherSexOf(_openingState.Sex)));
        if (sexChanged)
            _onSexSwapped?.Invoke(_openingState.Sex);
        _onPreview?.Invoke(_openingState);
        PopInputLayer();
        Finished?.Invoke(false);
    }

    public void EnsureInputLayerPopped() => PopInputLayer();

    public void SetEyePreset(string? presetId)
    {
        if (IsFinished) return;
        var normalized = string.IsNullOrWhiteSpace(presetId) ? null : presetId.Trim();
        if (string.Equals(_state.EyePresetId, normalized, StringComparison.OrdinalIgnoreCase)) return;
        _state.EyePresetId = normalized;
        NotifyPreviewAndChanged();
    }

    private void PopInputLayer()
    {
        if (!_inputLayerPushed) return;
        _inputLayerPushed = false;
        _inputLock?.Pop(InputLayerId);
        _log?.Invoke("InputLayerPopped: LooksMenu");
    }

    private void SetNameDirect(string name)
    {
        if (!NameModel.IsEditing && !NameModel.BeginEdit()) return;
        NameModel.Editor!.ReplaceAll(name, name.Length);
        NameModel.EndEdit();
    }

    private bool Restore(CharGenEditPoint point)
    {
        var previousSpouse = _state.CaptureOtherSexState(_catalog);
        var sexChanged = !string.Equals(_state.Sex, point.Store.Sex, StringComparison.OrdinalIgnoreCase);
        _state = point.Store.Clone();
        _current = point;
        _customName = point.CustomName;
        SetNameDirect(point.Look.PlayerName);
        StatusMessage = string.Empty;
        var restoredSpouse = _state.CaptureOtherSexState(_catalog);
        if (sexChanged || previousSpouse is not null || restoredSpouse is not null)
        {
            var targetSpouse = restoredSpouse ?? _catalog.OpeningLook(OtherSexOf(_state.Sex));
            if (sexChanged || previousSpouse?.VisualEquals(targetSpouse) != true)
                _onSpouseAppearanceChanged?.Invoke(targetSpouse);
        }
        if (sexChanged) _onSexSwapped?.Invoke(_state.Sex);
        Preview();
        return true;
    }

    private static string OtherSexOf(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase)
            ? CharGenDefaults.Male
            : CharGenDefaults.Female;

    private void NotifyPreviewAndChanged(string? gesture = null, bool forceHistory = false)
    {
        var next = CharGenEditPoint.Capture(_state, PlayerName, _customName);
        if (forceHistory || !next.SameLook(_current)) _history.Push(_current, gesture);
        _current = next;
        Preview();
    }

    private void Preview()
    {
        IsComparing = false;
        VanillaSafe &= _state.WithinVanilla;
        _onPreview?.Invoke(_current.Look);
        Changed?.Invoke();
    }
}
