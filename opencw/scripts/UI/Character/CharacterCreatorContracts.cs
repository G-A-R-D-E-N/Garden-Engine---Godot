using System;
using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using static OpenCommonwealth.UI.Character.CharacterCreatorHudArt;

namespace OpenCommonwealth.UI.Character;

internal enum ActiveSubMenu
{
    None,
    Presets,
    Face,
    Hair,
    Extras,
    Body,
    Camera,
}

internal enum HairSubSection
{
    Hairstyle,
    Eyebrows,
    FacialHair,
    HairColor,
}

internal interface ICharacterCreatorPanelHost
{
    DiegeticPalette Palette { get; }
    void RefreshPanels();
    void NavigateBack();
    void CloseBody();
    void TrackRedraw(Control control);
    bool BeginSliderChange();
    void EndSliderChange();
    void Rotate(float radians);
    void Zoom(CharGenZoomMode mode);
    Control CreateDrawer(string name);
    Control CreatePill(string text, HudIconKind icon, Action onPressed, Vector2 minSize, bool isActive = false, bool expand = false, string? tooltip = null);
    Control CreateSlider(string label, float minValue, float maxValue, float currentValue, bool asPercent, Action<float> onChanged);
    Control CreateBodyTriangle(Action<BodyWeights> onWeightsChanged, out Action<BodyWeights> setWeights);
}
