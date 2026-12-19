using System;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed class CharacterCreatorController
{
    public const string InputLayerId = "LooksMenu";

    private readonly CharGenCatalog _catalog;
    private readonly CharacterCreatorStateStore _state;
    private readonly CharGenAppearanceState _openingState;
    private readonly Func<string, bool> _sexAvailable;
    private readonly Action<CharGenAppearanceState>? _onPreview;
    private readonly Action<string>? _onSexSwapped;
    private readonly ICharGenInputLock? _inputLock;
    private readonly Action<string>? _log;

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
        Action<string>? log = null)
    {
        _catalog = catalog ?? CharGenCatalog.Empty;
        AllowSexSwap = allowSexSwap;
        _sexAvailable = sexAvailable ?? (_ => true);
        _onPreview = onPreview;
        _onSexSwapped = onSexSwapped;
        _inputLock = inputLock;
        _log = log;

        var start = initialState ?? CharGenAppearanceState.Default();
        _state = new CharacterCreatorStateStore(_catalog, start);

        var startName = string.IsNullOrWhiteSpace(start.PlayerName) ? _catalog.DefaultNameFor(_state.Sex) : start.PlayerName.Trim();
        _customName = !_catalog.IsDefaultName(startName);
        NameModel = new CharacterNameModel(startName, CharacterNameRules.Special);
        NameModel.Changed += () => Changed?.Invoke();

        _openingState = _state.CaptureState(PlayerName);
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
    public string? SelectedHairColorFormKey => _state.HairColorFormKey;
    public string? SelectedEyePresetId => _state.EyePresetId;
    public string? SelectedSkinToneFormKey => _state.SkinToneFormKey;
    public bool IsHairCleared => _state.HairCleared;
    public bool AreEyebrowsCleared => _state.EyebrowsCleared;
    public bool IsFacialHairCleared => _state.FacialHairCleared;
    public BodyWeights BodyWeights => _state.BodyWeights;
    public string StatusMessage { get; private set; } = string.Empty;
    public CharGenAppearanceState State => _state.CaptureState(PlayerName);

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
        if (!_sexAvailable(normalized))
        {
            StatusMessage = "That character rig is not available.";
            Changed?.Invoke();
            return false;
        }
        _state.ApplySexChange(normalized, _catalog);
        if (!_customName) SetNameDirect(_catalog.DefaultNameFor(_state.Sex));
        StatusMessage = string.Empty;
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
        NotifyPreviewAndChanged();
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

    public void SelectHairColor(string? formKey)
    {
        if (IsFinished) return;
        _state.HairColorFormKey = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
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
        NotifyPreviewAndChanged();
    }

    public FaceMorphRegionState GetFaceMorph(FaceMorphRegion region) => _state.GetFaceMorph(region);

    public void SetFaceMorph(FaceMorphRegion region, int typeIndex, float position, float scale, float angle)
    {
        if (IsFinished) return;
        _state.SetFaceMorph(_catalog, region, typeIndex, position, scale, angle);
        NotifyPreviewAndChanged();
    }

    public void ResetFaceRegion(FaceMorphRegion region)
    {
        if (IsFinished) return;
        _state.ResetFaceRegion(region);
        NotifyPreviewAndChanged();
    }

    public CharGenExtraLayer? GetExtra(CharGenExtraCategory category) => _state.GetExtra(category);
    public CharGenExtraLayer? GetPresetExtra(CharGenExtraCategory category) => _state.GetPresetExtra(category);

    public void SetExtra(CharGenExtraCategory category, string? extraId, string? colorFormKey, float opacity)
    {
        if (IsFinished) return;
        _state.SetExtra(_catalog, category, extraId, colorFormKey, opacity);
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
        var sexChanged = _state.ResetTo(_openingState);
        SetNameDirect(_openingState.PlayerName);
        _customName = !_catalog.IsDefaultName(_openingState.PlayerName);
        StatusMessage = string.Empty;
        if (sexChanged) _onSexSwapped?.Invoke(_state.Sex);
        NotifyPreviewAndChanged();
    }

    public bool TryConfirm()
    {
        if (IsFinished) return false;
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

    private void NotifyPreviewAndChanged()
    {
        _onPreview?.Invoke(_state.CaptureState(PlayerName));
        Changed?.Invoke();
    }
}
