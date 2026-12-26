#if TOOLS
using System;
using System.Globalization;
using Godot;
using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.Worldbuilding;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Worldbuilding;

/// <summary>
/// Tabbed Worldbuilding dock providing Landscape Sculpt &amp; Paint (33x33 LAND quadrant grid)
/// and Navmesh Authoring (NAVM vertices, triangles, edge flips, portals, and validation).
/// </summary>
[Tool]
public partial class TerrainAndNavmeshDock : VBoxContainer
{
    public const string PanelId = "garden_studio.terrain_navmesh";

    private readonly TerrainBrushModel _terrain;
    private readonly NavmeshStudioModel _navmesh;
    private EditJournal? _journal;

    private readonly OptionButton _brushModeOption;
    private readonly HSlider _radiusSlider;
    private readonly Label _radiusValue;
    private readonly HSlider _strengthSlider;
    private readonly Label _strengthValue;
    private readonly LineEdit _textureKeyField;
    private readonly Label _quadrantPill;
    private readonly Label _strokeStatus;

    private readonly SpinBox _vxSpin;
    private readonly SpinBox _vySpin;
    private readonly SpinBox _vzSpin;
    private readonly SpinBox _v0Spin;
    private readonly SpinBox _v1Spin;
    private readonly SpinBox _v2Spin;
    private readonly SpinBox _flipASpin;
    private readonly SpinBox _flipBSpin;
    private readonly SpinBox _portalTriSpin;
    private readonly SpinBox _portalEdgeSpin;
    private readonly LineEdit _portalTargetNavField;
    private readonly SpinBox _portalTargetTriSpin;
    private readonly Label _navStatusPill;
    private readonly Tree _navReportTree;

    public TerrainBrushModel TerrainModel => _terrain;
    public NavmeshStudioModel NavmeshModel => _navmesh;

    public event Action<TerrainStrokeCommand>? TerrainStrokeApplied;
    public event Action<NavmeshValidationReport>? NavmeshValidated;

    public TerrainAndNavmeshDock() : this(new TerrainBrushModel(), new NavmeshStudioModel(), null)
    {
    }

    public TerrainAndNavmeshDock(
        TerrainBrushModel terrain,
        NavmeshStudioModel navmesh,
        EditJournal? journal = null)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _navmesh = navmesh ?? throw new ArgumentNullException(nameof(navmesh));
        _journal = journal;

        Name = "TerrainAndNavmeshDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        AddChild(StudioTheme.HelperBanner(
            "Terrain & Navmesh",
            "Sculpt and paint 33x33 landscape cells or author AI navmesh triangles and portals. Every sculpt stroke supports top-bar Undo/Redo.",
            StudioTheme.CatWorld));

        var tabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(tabs);

        // Tab 1: Landscape Sculpt & Paint
        var landTab = new VBoxContainer { Name = "Landscape Sculpt & Paint" };
        landTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        tabs.AddChild(landTab);

        landTab.AddChild(StudioTheme.SectionTitle("Brush Settings", StudioCategory.World3D));

        var modeRow = new HBoxContainer();
        modeRow.AddChild(StudioTheme.FieldLabel("Brush Mode", 96));
        _brushModeOption = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (TerrainBrushMode mode in Enum.GetValues<TerrainBrushMode>())
            _brushModeOption.AddItem(mode.ToString(), (int)mode);
        _brushModeOption.ItemSelected += idx =>
        {
            _terrain.Mode = (TerrainBrushMode)_brushModeOption.GetItemId((int)idx);
            _terrain.NotifyChanged();
        };
        modeRow.AddChild(_brushModeOption);
        landTab.AddChild(modeRow);

        var radiusRow = new HBoxContainer();
        radiusRow.AddChild(StudioTheme.FieldLabel("Radius", 96));
        _radiusSlider = new HSlider { MinValue = 1, MaxValue = 12, Step = 0.5, Value = _terrain.Radius, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _radiusValue = StudioTheme.FieldLabel(_terrain.Radius.ToString("0.0", CultureInfo.InvariantCulture), 40);
        _radiusSlider.ValueChanged += v =>
        {
            _terrain.Radius = (float)v;
            _radiusValue.Text = _terrain.Radius.ToString("0.0", CultureInfo.InvariantCulture);
            _terrain.NotifyChanged();
        };
        radiusRow.AddChild(_radiusSlider);
        radiusRow.AddChild(_radiusValue);
        landTab.AddChild(radiusRow);

        var strengthRow = new HBoxContainer();
        strengthRow.AddChild(StudioTheme.FieldLabel("Strength", 96));
        _strengthSlider = new HSlider { MinValue = 0.05, MaxValue = 1.0, Step = 0.05, Value = _terrain.Strength, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _strengthValue = StudioTheme.FieldLabel(_terrain.Strength.ToString("0.00", CultureInfo.InvariantCulture), 40);
        _strengthSlider.ValueChanged += v =>
        {
            _terrain.Strength = (float)v;
            _strengthValue.Text = _terrain.Strength.ToString("0.00", CultureInfo.InvariantCulture);
            _terrain.NotifyChanged();
        };
        strengthRow.AddChild(_strengthSlider);
        strengthRow.AddChild(_strengthValue);
        landTab.AddChild(strengthRow);

        var texRow = new HBoxContainer();
        texRow.AddChild(StudioTheme.FieldLabel("Texture FormKey", 96));
        _textureKeyField = StudioTheme.Field("000000:Fallout4.esm");
        _textureKeyField.TextChanged += text =>
        {
            if (TryParseFormKey(text, out var parsed))
                _terrain.SelectedTextureFormKey = parsed;
            else
                _terrain.SelectedTextureFormKey = null;
        };
        texRow.AddChild(_textureKeyField);
        landTab.AddChild(texRow);

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var applyBtn = StudioTheme.PrimaryButton("Apply Center Stroke", StudioTheme.CatWorld, 130);
        applyBtn.Pressed += () =>
        {
            var cmd = _terrain.ApplyStroke(16, 16, _journal);
            if (cmd.AffectedVertexCount > 0 || cmd.AffectedLayerCount > 0)
                _hasUnpersistedStrokes = true;
            _strokeStatus.Text = $"Applied: {cmd.Description} ({cmd.AffectedVertexCount} verts)";
            RefreshQuadrantPill();
            TerrainStrokeApplied?.Invoke(cmd);
        };
        actionRow.AddChild(applyBtn);

        _quadrantPill = StudioTheme.StatusPill("4-Quad OK", StudioTheme.StatusOk);
        actionRow.AddChild(_quadrantPill);
        landTab.AddChild(actionRow);

        _strokeStatus = StudioTheme.FieldLabel("Ready — 33x33 LAND cell grid.", 0);
        landTab.AddChild(_strokeStatus);

        // Tab 2: Navmesh Authoring
        var navTab = new VBoxContainer { Name = "Navmesh Authoring" };
        navTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        tabs.AddChild(navTab);

        navTab.AddChild(StudioTheme.SectionTitle("Vertices & Triangles", StudioCategory.World3D));

        var vRow = new HBoxContainer();
        _vxSpin = MakeFloatSpin("X", 0);
        _vySpin = MakeFloatSpin("Y", 0);
        _vzSpin = MakeFloatSpin("Z", 0);
        vRow.AddChild(_vxSpin);
        vRow.AddChild(_vySpin);
        vRow.AddChild(_vzSpin);
        var addVertBtn = StudioTheme.SecondaryButton("Add Vertex", 90);
        addVertBtn.Pressed += () =>
        {
            var v = _navmesh.AddVertex((float)_vxSpin.Value, (float)_vySpin.Value, (float)_vzSpin.Value);
            _navStatusPill.Text = $"Added V{v.Id} ({_navmesh.Vertices.Count} verts)";
        };
        vRow.AddChild(addVertBtn);
        navTab.AddChild(vRow);

        var tRow = new HBoxContainer();
        _v0Spin = MakeIntSpin("V0", 1);
        _v1Spin = MakeIntSpin("V1", 2);
        _v2Spin = MakeIntSpin("V2", 3);
        tRow.AddChild(_v0Spin);
        tRow.AddChild(_v1Spin);
        tRow.AddChild(_v2Spin);
        var addTriBtn = StudioTheme.SecondaryButton("Add Tri", 90);
        addTriBtn.Pressed += () =>
        {
            var tri = _navmesh.AddTriangle((int)_v0Spin.Value, (int)_v1Spin.Value, (int)_v2Spin.Value);
            _navStatusPill.Text = $"Added T{tri.Id} ({_navmesh.Triangles.Count} tris)";
        };
        tRow.AddChild(addTriBtn);
        navTab.AddChild(tRow);

        var edgeRow = new HBoxContainer();
        _flipASpin = MakeIntSpin("TriA", 1);
        _flipBSpin = MakeIntSpin("TriB", 2);
        edgeRow.AddChild(_flipASpin);
        edgeRow.AddChild(_flipBSpin);
        var flipBtn = StudioTheme.SecondaryButton("Flip Edge", 82);
        flipBtn.Pressed += () =>
        {
            bool flipped = _navmesh.FlipEdge((int)_flipASpin.Value, (int)_flipBSpin.Value);
            _navStatusPill.Text = flipped ? "Flipped shared edge." : "Triangles do not share an edge.";
        };
        edgeRow.AddChild(flipBtn);
        var prefBtn = StudioTheme.SecondaryButton("Toggle Pref", 86);
        prefBtn.Pressed += () =>
        {
            bool toggled = _navmesh.TogglePreferredPath((int)_flipASpin.Value);
            _navStatusPill.Text = toggled ? $"Toggled PreferredPath on T{(int)_flipASpin.Value}." : "Triangle not found.";
        };
        edgeRow.AddChild(prefBtn);
        navTab.AddChild(edgeRow);

        var portalRow = new HBoxContainer();
        _portalTriSpin = MakeIntSpin("Tri", 1);
        _portalEdgeSpin = MakeIntSpin("Edge", 0, 2);
        _portalTargetNavField = StudioTheme.Field("Target NAVM FormKey");
        _portalTargetTriSpin = MakeIntSpin("TargetTri", 1);
        portalRow.AddChild(_portalTriSpin);
        portalRow.AddChild(_portalEdgeSpin);
        portalRow.AddChild(_portalTargetNavField);
        portalRow.AddChild(_portalTargetTriSpin);
        var addPortalBtn = StudioTheme.SecondaryButton("Link Portal", 82);
        addPortalBtn.Pressed += () =>
        {
            if (TryParseFormKey(_portalTargetNavField.Text, out var targetKey))
            {
                _navmesh.AddPortalLink((int)_portalTriSpin.Value, (int)_portalEdgeSpin.Value, targetKey, (int)_portalTargetTriSpin.Value);
                _navStatusPill.Text = $"Added portal link ({_navmesh.PortalLinks.Count} total).";
            }
            else
            {
                _navStatusPill.Text = "Enter a valid target NAVM FormKey.";
            }
        };
        portalRow.AddChild(addPortalBtn);
        navTab.AddChild(portalRow);

        var validateRow = new HBoxContainer();
        var validateBtn = StudioTheme.PrimaryButton("Finalize & Validate", StudioTheme.CatWorld, 140);
        validateBtn.Pressed += RunNavmeshValidation;
        validateRow.AddChild(validateBtn);
        _navStatusPill = StudioTheme.StatusPill("Idle", StudioTheme.TextMeta);
        validateRow.AddChild(_navStatusPill);
        navTab.AddChild(validateRow);

        _navReportTree = new Tree
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HideRoot = true,
            Columns = 1,
        };
        StudioTheme.StyleGrid(_navReportTree);
        navTab.AddChild(_navReportTree);

        RefreshQuadrantPill();
    }

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Terrain & Navmesh",
        IconName = "world",
        FallbackEditorIcon = "GridMap",
        Category = StudioCategory.World3D,
        DefaultSlot = EditorDock.DockSlot.LeftUl,
        Workspaces = [StudioWorkspaceId.Worldbuilding],
        Factory = () => new TerrainAndNavmeshDock(),
        Order = 10,
    };

    private bool _hasUnpersistedStrokes;
    public bool HasUnpersistedStrokes => _hasUnpersistedStrokes;

    public void SetEditJournal(EditJournal? journal)
    {
        if (ReferenceEquals(_journal, journal))
            return;
        if (_journal is not null)
            _journal.Changed -= OnJournalChanged;
        _journal = journal;
        if (_journal is not null)
            _journal.Changed += OnJournalChanged;
        RefreshQuadrantPill();
    }

    public override void _ExitTree()
    {
        if (_journal is not null)
            _journal.Changed -= OnJournalChanged;
        base._ExitTree();
    }

    private void OnJournalChanged()
    {
        if (_journal is not null && !_journal.IsDirty)
            _hasUnpersistedStrokes = false;
        RefreshQuadrantPill();
    }

    private void RefreshQuadrantPill()
    {
        var validation = _terrain.Grid.ValidateQuadrantTextures();
        if (validation.IsValid)
        {
            _quadrantPill.Text = $"4-Quad OK ({string.Join("/", validation.LayerCountsByQuadrant)})";
            _quadrantPill.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
        }
        else
        {
            _quadrantPill.Text = validation.Warnings[0];
            _quadrantPill.AddThemeColorOverride("font_color", StudioTheme.StatusWarning);
        }
    }

    private void RunNavmeshValidation()
    {
        var report = _navmesh.Validate();
        _navReportTree.Clear();
        var root = _navReportTree.CreateItem();

        if (report.IsValid)
        {
            _navStatusPill.Text = $"Valid ({_navmesh.Vertices.Count}V / {_navmesh.Triangles.Count}T)";
            _navStatusPill.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
            var okItem = _navReportTree.CreateItem(root);
            okItem.SetText(0, "No navmesh issues found.");
        }
        else
        {
            _navStatusPill.Text = $"{report.Messages.Count} issue(s)";
            _navStatusPill.AddThemeColorOverride("font_color", StudioTheme.StatusError);
            foreach (string msg in report.Messages)
            {
                var item = _navReportTree.CreateItem(root);
                item.SetText(0, msg);
            }
        }
        NavmeshValidated?.Invoke(report);
    }

    private static SpinBox MakeFloatSpin(string prefix, float value) => new()
    {
        Prefix = prefix + " ",
        MinValue = -100000,
        MaxValue = 100000,
        Step = 1,
        Value = value,
        CustomMinimumSize = new Vector2(StudioTheme.Px(74), StudioTheme.Px(26)),
    };

    private static SpinBox MakeIntSpin(string prefix, int value, int max = 100000) => new()
    {
        Prefix = prefix + " ",
        MinValue = 0,
        MaxValue = max,
        Step = 1,
        Value = value,
        Rounded = true,
        CustomMinimumSize = new Vector2(StudioTheme.Px(68), StudioTheme.Px(26)),
    };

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
