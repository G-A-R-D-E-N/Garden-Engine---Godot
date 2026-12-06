using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using static Godot.Control;
using static OpenCommonwealth.UI.Character.CharacterCreatorHudArt;

namespace OpenCommonwealth.UI.Character;

internal sealed class CharacterCreatorPanels
{
    private readonly record struct DetailPanel(float Height, Func<CharacterCreatorPanels, string> Title, Action<CharacterCreatorPanels, VBoxContainer> Build);

    private static readonly IReadOnlyDictionary<ActiveSubMenu, Action<CharacterCreatorPanels, HBoxContainer>> StripBuilders =
        new Dictionary<ActiveSubMenu, Action<CharacterCreatorPanels, HBoxContainer>>
        {
            [ActiveSubMenu.Presets] = (panels, strip) => panels.BuildPresetsStrip(strip),
            [ActiveSubMenu.Face] = (panels, strip) => panels.BuildFaceStrip(strip),
            [ActiveSubMenu.Hair] = (panels, strip) => panels.BuildHairStrip(strip),
            [ActiveSubMenu.Extras] = (panels, strip) => panels.BuildExtrasStrip(strip),
            [ActiveSubMenu.Camera] = (panels, strip) => panels.BuildCameraStrip(strip),
        };

    private static readonly IReadOnlyDictionary<ActiveSubMenu, DetailPanel> DetailPanels =
        new Dictionary<ActiveSubMenu, DetailPanel>
        {
            [ActiveSubMenu.Presets] = new(310f, _ => "BASE FACE PRESETS", (panels, parent) => panels._sections.BuildPresetsContent(parent)),
            [ActiveSubMenu.Face] = new(246f, panels => panels._controller.ActiveFaceRegion.ToString().ToUpperInvariant(), (panels, parent) => panels._sections.BuildFaceRegionContent(parent)),
            [ActiveSubMenu.Hair] = new(290f, panels => panels._activeHairSection.ToString().ToUpperInvariant(), (panels, parent) => panels._sections.BuildHairSectionContent(parent, panels._activeHairSection)),
            [ActiveSubMenu.Extras] = new(320f, panels => panels._controller.ActiveExtraCategory.ToString().ToUpperInvariant(), (panels, parent) => panels._sections.BuildExtrasContent(parent)),
        };

    private readonly Control _owner;
    private readonly CharacterCreatorController _controller;
    private readonly ICharacterCreatorPanelHost _host;
    private readonly CharacterCreatorDetailWidgets _widgets;
    private readonly CharacterCreatorSectionBuilders _sections;
    private HairSubSection _activeHairSection = HairSubSection.Hairstyle;
    private HBoxContainer? _secondaryStrip;
    private Control? _detailDrawer;
    private Label? _detailTitle;
    private ColorRect? _detailDivider;
    private VBoxContainer? _detailContent;
    private Control? _bodyDrawer;
    private Label? _bodyTitle;
    private ColorRect? _bodyDivider;
    private Action<BodyWeights>? _setBodyTriangleWeights;
    private VBoxContainer? _bodySliders;

    internal CharacterCreatorPanels(Control owner, CharacterCreatorController controller, ICharacterCreatorPanelHost host)
    {
        _owner = owner;
        _controller = controller;
        _host = host;
        _widgets = new CharacterCreatorDetailWidgets(controller, host, SyncBodyTriangle);
        _sections = new CharacterCreatorSectionBuilders(controller, host, _widgets);
    }

    private DiegeticPalette Palette => _host.Palette;

    internal bool FaceRegionDrawerOpen { get; set; }

    internal void ResetHairSection()
    {
        if (_controller.IsFemale && _activeHairSection == HairSubSection.FacialHair)
            _activeHairSection = HairSubSection.Hairstyle;
    }

    internal void Refresh(ActiveSubMenu activeMenu)
    {
        SyncBodyTriangle();
        RebuildSecondaryStrip(activeMenu);
        RebuildDetailPanels(activeMenu);
    }

    internal void ApplyDynamicThemeColors()
    {
        _detailTitle?.AddThemeColorOverride("font_color", Palette.Bright);
        _bodyTitle?.AddThemeColorOverride("font_color", Palette.Bright);
        if (_detailDivider is not null) _detailDivider.Color = Palette.Hairline;
        if (_bodyDivider is not null) _bodyDivider.Color = Palette.Hairline;
    }

    internal void Build()
    {
        BuildDetailDrawer();
        BuildRightBodyDrawer();
        BuildSecondaryStrip();
    }

    private void SyncBodyTriangle() => _setBodyTriangleWeights?.Invoke(_controller.BodyWeights);

    private void BuildDetailDrawer()
    {
        var (drawer, root, title, divider) = CreateDrawerShell("SubMenuDetailDrawer", "PRESETS", _host.NavigateBack, 0f, 28f, -440f, 356f, -114f);
        _detailDrawer = drawer;
        _detailTitle = title;
        _detailDivider = divider;

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        root.AddChild(scroll);

        _detailContent = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _detailContent.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(_detailContent);
    }

    private void BuildRightBodyDrawer()
    {
        var (drawer, root, title, divider) = CreateDrawerShell("RightBodyDrawer", "BODY BUILD", _host.CloseBody, 1f, -312f, -526f, -28f, -74f);
        _bodyDrawer = drawer;
        _bodyTitle = title;
        _bodyDivider = divider;

        var triangle = _host.CreateBodyTriangle(weights => _controller.SetBodyWeights(weights), out _setBodyTriangleWeights);
        root.AddChild(triangle);
        _host.TrackRedraw(triangle);

        _bodySliders = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _bodySliders.AddThemeConstantOverride("separation", 6);
        root.AddChild(_bodySliders);
    }

    private (Control Drawer, VBoxContainer Root, Label Title, ColorRect Divider) CreateDrawerShell(
        string name, string titleText, Action onClose, float xAnchor, float left, float top, float right, float bottom)
    {
        var drawer = _host.CreateDrawer(name);
        drawer.SetAnchor(Side.Left, xAnchor);
        drawer.SetAnchor(Side.Top, 1f);
        drawer.SetAnchor(Side.Right, xAnchor);
        drawer.SetAnchor(Side.Bottom, 1f);
        drawer.OffsetLeft = left;
        drawer.OffsetTop = top;
        drawer.OffsetRight = right;
        drawer.OffsetBottom = bottom;
        _owner.AddChild(drawer);
        _host.TrackRedraw(drawer);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 14);
        margin.AddThemeConstantOverride("margin_top", 10);
        margin.AddThemeConstantOverride("margin_right", 14);
        margin.AddThemeConstantOverride("margin_bottom", 10);
        drawer.AddChild(margin);

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 8);
        margin.AddChild(root);

        var headerRow = new HBoxContainer();
        root.AddChild(headerRow);

        var title = new Label { Text = titleText, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        ApplyShadowedLabel(title, 13, Palette.Bright, Palette.Shadow);
        headerRow.AddChild(title);

        var closeBtn = _host.CreatePill("X", HudIconKind.None, onClose, new Vector2(28f, 24f));
        headerRow.AddChild(closeBtn);
        _host.TrackRedraw(closeBtn);

        var divider = new ColorRect { CustomMinimumSize = new Vector2(0f, 1f), Color = Palette.Hairline };
        root.AddChild(divider);

        return (drawer, root, title, divider);
    }

    private void BuildSecondaryStrip()
    {
        _secondaryStrip = new HBoxContainer
        {
            Name = "SecondarySubMenuStrip",
            Alignment = BoxContainer.AlignmentMode.Center,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _secondaryStrip.SetAnchor(Side.Left, 0f);
        _secondaryStrip.SetAnchor(Side.Top, 1f);
        _secondaryStrip.SetAnchor(Side.Right, 1f);
        _secondaryStrip.SetAnchor(Side.Bottom, 1f);
        _secondaryStrip.OffsetLeft = 20f;
        _secondaryStrip.OffsetTop = -104f;
        _secondaryStrip.OffsetRight = -20f;
        _secondaryStrip.OffsetBottom = -68f;
        _secondaryStrip.AddThemeConstantOverride("separation", 8);
        _owner.AddChild(_secondaryStrip);
    }

    private void RebuildSecondaryStrip(ActiveSubMenu activeMenu)
    {
        if (_secondaryStrip is null) return;
        CharacterCreatorDetailWidgets.ClearChildren(_secondaryStrip);
        _secondaryStrip.Visible = StripBuilders.TryGetValue(activeMenu, out var build);
        build?.Invoke(this, _secondaryStrip);
    }

    private void BuildPresetsStrip(HBoxContainer strip)
    {
        strip.AddChild(_widgets.CreateStripPill("RANDOMIZE", HudIconKind.Randomize, 126f, false, () => _controller.Randomize()));
        strip.AddChild(_widgets.CreateStripPill("RESET", HudIconKind.Reset, 94f, false, () => _controller.ResetToOpening()));
    }

    private void BuildFaceStrip(HBoxContainer strip)
    {
        foreach (var region in Enum.GetValues<FaceMorphRegion>())
        {
            var active = FaceRegionDrawerOpen && _controller.ActiveFaceRegion == region;
            var captured = region;
            strip.AddChild(_widgets.CreateStripPill(region.ToString().ToUpperInvariant(), HudIconKind.None, 86f, active, () =>
            {
                if (FaceRegionDrawerOpen && _controller.ActiveFaceRegion == captured)
                {
                    FaceRegionDrawerOpen = false;
                }
                else
                {
                    _controller.SetFaceRegion(captured);
                    FaceRegionDrawerOpen = true;
                }
                _host.RefreshPanels();
            }));
        }
    }

    private void BuildHairStrip(HBoxContainer strip)
    {
        AddHairSubPill(strip, "HAIRSTYLE", HairSubSection.Hairstyle, 108f);
        AddHairSubPill(strip, "EYEBROWS", HairSubSection.Eyebrows, 104f);
        if (!_controller.IsFemale)
            AddHairSubPill(strip, "FACIAL HAIR", HairSubSection.FacialHair, 114f);
        AddHairSubPill(strip, "HAIR COLOR", HairSubSection.HairColor, 110f);
    }

    private void BuildExtrasStrip(HBoxContainer strip)
    {
        AddExtraSubPill(strip, "MAKEUP", CharGenExtraCategory.Makeup, 96f);
        AddExtraSubPill(strip, "BLEMISHES", CharGenExtraCategory.Blemishes, 108f);
        AddExtraSubPill(strip, "SCARS", CharGenExtraCategory.Scars, 86f);
        AddExtraSubPill(strip, "TATTOOS", CharGenExtraCategory.FacePaint, 98f);
        strip.AddChild(_widgets.CreateStripPill("CLEAR ALL", HudIconKind.Cancel, 110f, false, () => _controller.ClearAllExtras()));
    }

    private void BuildCameraStrip(HBoxContainer strip)
    {
        AddZoomStripPill(strip, "CLOSE-UP", CharGenZoomMode.CloseUp, HudIconKind.CloseUp, 114f);
        AddZoomStripPill(strip, "MEDIUM", CharGenZoomMode.Medium, HudIconKind.Medium, 106f);
        AddZoomStripPill(strip, "BODY", CharGenZoomMode.Body, HudIconKind.Body, 92f);
        strip.AddChild(_widgets.CreateStripPill("ROTATE (DRAG / A-D)", HudIconKind.Rotate, 178f, false, () => _host.Rotate(CharGenCamera.KeyOrbitStepRadians * 2f)));
    }

    private void AddHairSubPill(HBoxContainer strip, string label, HairSubSection section, float width) =>
        strip.AddChild(_widgets.CreateStripPill(label, HudIconKind.None, width, _activeHairSection == section, () =>
        {
            _activeHairSection = section;
            _host.RefreshPanels();
        }));

    private void AddExtraSubPill(HBoxContainer strip, string label, CharGenExtraCategory category, float width) =>
        strip.AddChild(_widgets.CreateStripPill(label, HudIconKind.None, width, _controller.ActiveExtraCategory == category, () => _controller.SetExtraCategory(category)));

    private void AddZoomStripPill(HBoxContainer strip, string label, CharGenZoomMode mode, HudIconKind icon, float width) =>
        strip.AddChild(_widgets.CreateStripPill(label, icon, width, _controller.ZoomMode == mode, () =>
        {
            _controller.SetZoom(mode);
            _host.Zoom(mode);
        }));

    private void RebuildDetailPanels(ActiveSubMenu activeMenu)
    {
        var showBody = activeMenu == ActiveSubMenu.Body;
        if (_bodyDrawer is not null) _bodyDrawer.Visible = showBody;
        if (showBody && _bodySliders is not null)
        {
            CharacterCreatorDetailWidgets.ClearChildren(_bodySliders);
            _sections.BuildBodySliders(_bodySliders);
        }

        var showDetail = DetailPanels.TryGetValue(activeMenu, out var panel)
            && (activeMenu != ActiveSubMenu.Face || FaceRegionDrawerOpen);

        if (_detailDrawer is null || _detailContent is null) return;
        _detailDrawer.Visible = showDetail;
        if (!showDetail) return;

        CharacterCreatorDetailWidgets.ClearChildren(_detailContent);
        if (_detailTitle is not null) _detailTitle.Text = panel.Title(this);
        panel.Build(this, _detailContent);

        var maxHeight = MathF.Max(200f, (float)_owner.GetViewportRect().Size.Y - 230f);
        var clampedHeight = MathF.Min(panel.Height, maxHeight);
        _detailDrawer.OffsetBottom = -114f;
        _detailDrawer.OffsetTop = -114f - clampedHeight;
    }
}
