#if TOOLS
using System;
using System.Globalization;
using Godot;
using OpenCommonwealth.Editor.Worldbuilding;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Worldbuilding;

/// <summary>
/// Tabbed Worldbuilding dock providing Lighting &amp; Weather preview, Previs broken-cell
/// auditing, and worldspace LODGen bake plan configuration.
/// </summary>
[Tool]
public partial class WeatherPrevisLodDock : VBoxContainer
{
    public const string PanelId = "garden_studio.weather_previs_lod";

    private readonly WeatherLightingPreviewModel _weather;
    private readonly PrevisLodStudioModel _previsLod;

    private readonly HSlider _timeSlider;
    private readonly Label _timeLabel;
    private readonly Label _sunReadout;
    private readonly LineEdit _weatherKeyField;
    private readonly LineEdit _imgsKeyField;
    private readonly CheckBox _lightRadiiCheck;
    private readonly CheckBox _shadowCastersCheck;
    private readonly CheckBox _perfHeatCheck;

    private readonly Tree _previsTree;
    private readonly Label _previsSummaryPill;

    private readonly LineEdit _worldspaceKeyField;
    private readonly CheckBox _terrainLodCheck;
    private readonly CheckBox _objectLodCheck;
    private readonly CheckBox _treeLodCheck;
    private readonly OptionButton _atlasSizeOption;
    private readonly SpinBox _lodLevelsSpin;
    private readonly Label _lodStatusPill;

    public WeatherLightingPreviewModel WeatherModel => _weather;
    public PrevisLodStudioModel PrevisLodModel => _previsLod;

    public event Action<LightingPreviewState>? LightingPreviewChanged;
    public event Action? PrevisAuditRequested;
    public event Action<LodBakePlan>? LodBakePlanRequested;

    public WeatherPrevisLodDock() : this(new WeatherLightingPreviewModel(), new PrevisLodStudioModel())
    {
    }

    public WeatherPrevisLodDock(WeatherLightingPreviewModel weather, PrevisLodStudioModel previsLod)
    {
        _weather = weather ?? throw new ArgumentNullException(nameof(weather));
        _previsLod = previsLod ?? throw new ArgumentNullException(nameof(previsLod));

        Name = "WeatherPrevisLodDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var tabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(tabs);

        // Tab 1: Lighting & Weather
        var lightTab = new VBoxContainer { Name = "Lighting & Weather" };
        lightTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        tabs.AddChild(lightTab);

        lightTab.AddChild(StudioTheme.SectionTitle("Time of Day", StudioCategory.World3D));

        var todRow = new HBoxContainer();
        todRow.AddChild(StudioTheme.FieldLabel("Clock", 60));
        _timeSlider = new HSlider
        {
            MinValue = 0,
            MaxValue = 24,
            Step = 0.25,
            Value = _weather.TimeOfDayHours,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _timeLabel = StudioTheme.StatusPill("12:00", StudioTheme.CatWorld);
        _timeSlider.ValueChanged += v =>
        {
            _weather.TimeOfDayHours = (float)v;
            RefreshLightingPreview();
        };
        todRow.AddChild(_timeSlider);
        todRow.AddChild(_timeLabel);
        lightTab.AddChild(todRow);

        _sunReadout = StudioTheme.FieldLabel("", 0);
        lightTab.AddChild(_sunReadout);

        var weatherRow = new HBoxContainer();
        weatherRow.AddChild(StudioTheme.FieldLabel("Weather FormKey", 104));
        _weatherKeyField = StudioTheme.Field("000000:Fallout4.esm");
        _weatherKeyField.TextChanged += text =>
        {
            _weather.SelectedWeatherFormKey = TryParseFormKey(text, out var key) ? key : null;
            _weather.NotifyChanged();
        };
        weatherRow.AddChild(_weatherKeyField);
        lightTab.AddChild(weatherRow);

        var imgsRow = new HBoxContainer();
        imgsRow.AddChild(StudioTheme.FieldLabel("IMGS FormKey", 104));
        _imgsKeyField = StudioTheme.Field("000000:Fallout4.esm");
        _imgsKeyField.TextChanged += text =>
        {
            _weather.SelectedImageSpaceFormKey = TryParseFormKey(text, out var key) ? key : null;
            _weather.NotifyChanged();
        };
        imgsRow.AddChild(_imgsKeyField);
        lightTab.AddChild(imgsRow);

        lightTab.AddChild(StudioTheme.Divider());
        lightTab.AddChild(StudioTheme.SectionTitle("Overlays", StudioCategory.World3D));

        _lightRadiiCheck = new CheckBox { Text = "Show Light Radii", ButtonPressed = _weather.ShowLightRadii };
        _lightRadiiCheck.Toggled += pressed => { _weather.ShowLightRadii = pressed; _weather.NotifyChanged(); };
        lightTab.AddChild(_lightRadiiCheck);

        _shadowCastersCheck = new CheckBox { Text = "Show Shadow Casters", ButtonPressed = _weather.ShowShadowCasters };
        _shadowCastersCheck.Toggled += pressed => { _weather.ShowShadowCasters = pressed; _weather.NotifyChanged(); };
        lightTab.AddChild(_shadowCastersCheck);

        _perfHeatCheck = new CheckBox { Text = "Show Perf Heat Overlay", ButtonPressed = _weather.ShowPerfHeatOverlay };
        _perfHeatCheck.Toggled += pressed => { _weather.ShowPerfHeatOverlay = pressed; _weather.NotifyChanged(); };
        lightTab.AddChild(_perfHeatCheck);

        // Tab 2: Previs Auditor
        var previsTab = new VBoxContainer { Name = "Previs Auditor" };
        previsTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        tabs.AddChild(previsTab);

        var previsBar = new HBoxContainer();
        previsBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var auditBtn = StudioTheme.PrimaryButton("Audit", StudioTheme.CatWorld, 76);
        auditBtn.Pressed += () =>
        {
            PrevisAuditRequested?.Invoke();
            RefreshPrevisTable();
        };
        previsBar.AddChild(auditBtn);

        var planBakeBtn = StudioTheme.SecondaryButton("Plan Bake", 90);
        planBakeBtn.Pressed += () =>
        {
            LodBakePlanRequested?.Invoke(_previsLod.LodPlan);
            RefreshLodStatus();
        };
        previsBar.AddChild(planBakeBtn);

        _previsSummaryPill = StudioTheme.StatusPill("0 cells", StudioTheme.TextMeta);
        previsBar.AddChild(_previsSummaryPill);
        previsTab.AddChild(previsBar);

        _previsTree = new Tree
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HideRoot = true,
            Columns = 4,
            ColumnTitlesVisible = true,
        };
        _previsTree.SetColumnTitle(0, "Cell");
        _previsTree.SetColumnTitle(1, "Status");
        _previsTree.SetColumnTitle(2, "Breaking Plugin");
        _previsTree.SetColumnTitle(3, "Mismatch");
        StudioTheme.StyleGrid(_previsTree);
        previsTab.AddChild(_previsTree);

        // Tab 3: LODGen
        var lodTab = new VBoxContainer { Name = "LODGen" };
        lodTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        tabs.AddChild(lodTab);

        lodTab.AddChild(StudioTheme.SectionTitle("Worldspace LOD Bake Plan", StudioCategory.World3D));

        var wsRow = new HBoxContainer();
        wsRow.AddChild(StudioTheme.FieldLabel("Worldspace", 96));
        _worldspaceKeyField = StudioTheme.Field("00003C:Fallout4.esm");
        _worldspaceKeyField.TextChanged += text =>
        {
            _previsLod.LodPlan.WorldspaceFormKey = TryParseFormKey(text, out var key) ? key : null;
            RefreshLodStatus();
        };
        wsRow.AddChild(_worldspaceKeyField);
        lodTab.AddChild(wsRow);

        _terrainLodCheck = new CheckBox { Text = "Build Terrain LOD", ButtonPressed = _previsLod.LodPlan.BuildTerrainLod };
        _terrainLodCheck.Toggled += pressed => { _previsLod.LodPlan.BuildTerrainLod = pressed; RefreshLodStatus(); };
        lodTab.AddChild(_terrainLodCheck);

        _objectLodCheck = new CheckBox { Text = "Build Object LOD", ButtonPressed = _previsLod.LodPlan.BuildObjectLod };
        _objectLodCheck.Toggled += pressed => { _previsLod.LodPlan.BuildObjectLod = pressed; RefreshLodStatus(); };
        lodTab.AddChild(_objectLodCheck);

        _treeLodCheck = new CheckBox { Text = "Build Tree LOD", ButtonPressed = _previsLod.LodPlan.BuildTreeLod };
        _treeLodCheck.Toggled += pressed => { _previsLod.LodPlan.BuildTreeLod = pressed; RefreshLodStatus(); };
        lodTab.AddChild(_treeLodCheck);

        var atlasRow = new HBoxContainer();
        atlasRow.AddChild(StudioTheme.FieldLabel("Atlas Size", 96));
        _atlasSizeOption = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        int[] sizes = [1024, 2048, 4096, 8192];
        for (int i = 0; i < sizes.Length; i++)
        {
            _atlasSizeOption.AddItem($"{sizes[i]}", sizes[i]);
            if (sizes[i] == _previsLod.LodPlan.AtlasSize)
                _atlasSizeOption.Select(i);
        }
        _atlasSizeOption.ItemSelected += idx =>
        {
            _previsLod.LodPlan.AtlasSize = _atlasSizeOption.GetItemId((int)idx);
            RefreshLodStatus();
        };
        atlasRow.AddChild(_atlasSizeOption);
        lodTab.AddChild(atlasRow);

        var levelsRow = new HBoxContainer();
        levelsRow.AddChild(StudioTheme.FieldLabel("LOD Levels", 96));
        _lodLevelsSpin = new SpinBox { MinValue = 1, MaxValue = 5, Step = 1, Rounded = true, Value = _previsLod.LodPlan.LodLevels };
        _lodLevelsSpin.ValueChanged += v => { _previsLod.LodPlan.LodLevels = (int)v; RefreshLodStatus(); };
        levelsRow.AddChild(_lodLevelsSpin);
        lodTab.AddChild(levelsRow);

        var lodActionRow = new HBoxContainer();
        lodActionRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var validateLodBtn = StudioTheme.PrimaryButton("Validate Plan", StudioTheme.CatWorld, 110);
        validateLodBtn.Pressed += () =>
        {
            RefreshLodStatus();
            if (_previsLod.LodPlan.IsValid(out _))
                LodBakePlanRequested?.Invoke(_previsLod.LodPlan);
        };
        lodActionRow.AddChild(validateLodBtn);
        _lodStatusPill = StudioTheme.StatusPill("Select worldspace", StudioTheme.StatusWarning);
        lodActionRow.AddChild(_lodStatusPill);
        lodTab.AddChild(lodActionRow);

        _previsLod.Changed += RefreshPrevisTable;
        RefreshLightingPreview();
        RefreshPrevisTable();
        RefreshLodStatus();
    }

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Weather, Previs & LOD",
        IconName = "world",
        FallbackEditorIcon = "WorldEnvironment",
        Category = StudioCategory.World3D,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces = [StudioWorkspaceId.Worldbuilding],
        Factory = () => new WeatherPrevisLodDock(),
        Order = 20,
    };

    private void RefreshLightingPreview()
    {
        var state = _weather.GetPreviewState();
        _timeLabel.Text = state.FormattedTime;
        _sunReadout.Text = string.Format(
            CultureInfo.InvariantCulture,
            "Elev {0:F1} deg | Az {1:F1} deg | Sun {2:F2} | Amb {3:F2} | Fog {4:F2}",
            state.SunElevationDegrees,
            state.SunAzimuthDegrees,
            state.SunIntensity,
            state.AmbientIntensity,
            state.FogFactor);
        LightingPreviewChanged?.Invoke(state);
    }

    private void RefreshPrevisTable()
    {
        _previsTree.Clear();
        var root = _previsTree.CreateItem();
        foreach (var row in _previsLod.AuditRows)
        {
            var item = _previsTree.CreateItem(root);
            item.SetText(0, string.IsNullOrEmpty(row.CellEditorId) ? row.CellFormKey.ToString() : row.CellEditorId);
            item.SetText(1, row.Status.ToString());
            item.SetText(2, row.BreakingPlugin);
            item.SetText(3, row.TimestampMismatch ? "Yes" : "No");
            Color color;
            if (row.Status == PrevisStatus.Intact)
                color = StudioTheme.StatusOk;
            else if (row.Status == PrevisStatus.BrokenPrecombine)
                color = StudioTheme.StatusError;
            else if (row.Status == PrevisStatus.BrokenPrevis)
                color = StudioTheme.StatusWarning;
            else if (row.Status == PrevisStatus.Missing)
                color = StudioTheme.TextMuted;
            else
                color = StudioTheme.TextBody;
            item.SetCustomColor(1, color);
        }

        var summary = _previsLod.GetSummary();
        _previsSummaryPill.Text = $"{summary.Intact} OK / {summary.BrokenPrecombine + summary.BrokenPrevis} Broken / {summary.Missing} Missing";
        _previsSummaryPill.AddThemeColorOverride(
            "font_color",
            summary.BrokenPrecombine + summary.BrokenPrevis > 0 ? StudioTheme.StatusError : StudioTheme.StatusOk);
    }

    private void RefreshLodStatus()
    {
        if (_previsLod.LodPlan.IsValid(out string reason))
        {
            _lodStatusPill.Text = "Plan valid";
            _lodStatusPill.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
        }
        else
        {
            _lodStatusPill.Text = reason;
            _lodStatusPill.AddThemeColorOverride("font_color", StudioTheme.StatusWarning);
        }
    }

    private static bool TryParseFormKey(string? text, out FormKey key)
    {
        key = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        int sep = text.IndexOf(':');
        if (sep <= 0 || sep >= text.Length - 1)
            return false;
        if (!uint.TryParse(text.AsSpan(0, sep).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint localId))
            return false;
        string plugin = text[(sep + 1)..].Trim();
        if (plugin.Length == 0)
            return false;
        key = new FormKey(plugin, localId);
        return true;
    }
}
#endif
