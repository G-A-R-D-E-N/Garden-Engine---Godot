#if TOOLS
using System;
using System.Globalization;
using Godot;
using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.World3D;
using OpenCommonwealth.Studio.Forms;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.World;

/// <summary>
/// Creation Kit-style Level Design toolbar and placement dock supporting grid/angle snapping,
/// drop-to-ground, duplicate/delete, viewport overlay toggles, drag-and-drop placement
/// from ObjectWindowDock, and an active placed-reference list.
/// </summary>
[Tool]
public partial class LevelDesignDock : VBoxContainer
{
    public const string PanelId = "garden_studio.level_design";

    private readonly PlacementControllerModel _model;
    private readonly CheckBox _gridSnapCheck;
    private readonly OptionButton _gridStepOption;
    private readonly CheckBox _angleSnapCheck;
    private readonly OptionButton _angleStepOption;
    private readonly Button _markersButton;
    private readonly Button _lightingButton;
    private readonly Button _collisionButton;
    private readonly Button _navmeshButton;
    private readonly Button _dropButton;
    private readonly Button _duplicateButton;
    private readonly Button _deleteButton;
    private readonly Label _statusPill;
    private readonly Tree _refTree;
    private readonly PanelContainer _dropZone;
    private bool _suppressSignals;

    public PlacementControllerModel Model => _model;

    public event Action<PlacedRefDraft>? ReferencePlaced;
    public event Action<PlacedRefDraft>? ReferenceSelected;
    public event Action<LevelDesignSettings>? SettingsChanged;
    public event Action? DropToGroundRequested;

    public LevelDesignDock() : this(new PlacementControllerModel())
    {
    }

    public LevelDesignDock(PlacementControllerModel model)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));

        Name = "LevelDesignDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        // Toolbar row
        var toolbar = new HBoxContainer();
        toolbar.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _gridSnapCheck = new CheckBox { Text = "Grid Snap", ButtonPressed = _model.Settings.GridSnapEnabled };
        _gridSnapCheck.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _gridSnapCheck.Toggled += pressed =>
        {
            _model.Settings.GridSnapEnabled = pressed;
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_gridSnapCheck);

        _gridStepOption = new OptionButton { CustomMinimumSize = new Vector2(StudioTheme.Px(74), StudioTheme.Px(26)) };
        _gridStepOption.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        for (int i = 0; i < PlacementControllerModel.SupportedGridSteps.Length; i++)
        {
            float step = PlacementControllerModel.SupportedGridSteps[i];
            _gridStepOption.AddItem($"{step:0}", i);
            if (MathF.Abs(step - _model.Settings.GridStep) < 0.01f)
                _gridStepOption.Select(i);
        }
        _gridStepOption.ItemSelected += idx =>
        {
            _model.Settings.GridStep = PlacementControllerModel.SupportedGridSteps[(int)idx];
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_gridStepOption);

        toolbar.AddChild(StudioTheme.VDivider());

        _angleSnapCheck = new CheckBox { Text = "Angle Snap", ButtonPressed = _model.Settings.AngleSnapEnabled };
        _angleSnapCheck.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _angleSnapCheck.Toggled += pressed =>
        {
            _model.Settings.AngleSnapEnabled = pressed;
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_angleSnapCheck);

        _angleStepOption = new OptionButton { CustomMinimumSize = new Vector2(StudioTheme.Px(68), StudioTheme.Px(26)) };
        _angleStepOption.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        for (int i = 0; i < PlacementControllerModel.SupportedAngleStepsDeg.Length; i++)
        {
            float step = PlacementControllerModel.SupportedAngleStepsDeg[i];
            _angleStepOption.AddItem($"{step:0}°", i);
            if (MathF.Abs(step - _model.Settings.AngleStepDeg) < 0.01f)
                _angleStepOption.Select(i);
        }
        _angleStepOption.ItemSelected += idx =>
        {
            _model.Settings.AngleStepDeg = PlacementControllerModel.SupportedAngleStepsDeg[(int)idx];
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_angleStepOption);

        toolbar.AddChild(StudioTheme.VDivider());

        _dropButton = StudioTheme.SecondaryButton("Drop [F]");
        _dropButton.Pressed += OnDropPressed;
        toolbar.AddChild(_dropButton);

        _duplicateButton = StudioTheme.SecondaryButton("Duplicate [Ctrl+D]");
        _duplicateButton.Pressed += OnDuplicatePressed;
        toolbar.AddChild(_duplicateButton);

        _deleteButton = StudioTheme.SecondaryButton("Delete [Del]");
        _deleteButton.Pressed += OnDeletePressed;
        toolbar.AddChild(_deleteButton);

        toolbar.AddChild(StudioTheme.VDivider());

        _markersButton = StudioTheme.ToolbarIconButton("Toggle Markers (M)", StudioTheme.EditorIcon("Marker3D"), "Markers [M]", true);
        _markersButton.ButtonPressed = _model.Settings.ShowMarkers;
        _markersButton.Toggled += pressed =>
        {
            _model.Settings.ShowMarkers = pressed;
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_markersButton);

        _lightingButton = StudioTheme.ToolbarIconButton("Toggle Lighting (A)", StudioTheme.EditorIcon("OmniLight3D"), "Lighting [A]", true);
        _lightingButton.ButtonPressed = _model.Settings.ShowLighting;
        _lightingButton.Toggled += pressed =>
        {
            _model.Settings.ShowLighting = pressed;
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_lightingButton);

        _collisionButton = StudioTheme.ToolbarIconButton("Toggle Collision Overlay", StudioTheme.EditorIcon("CollisionShape3D"), "Collision", true);
        _collisionButton.ButtonPressed = _model.Settings.ShowCollision;
        _collisionButton.Toggled += pressed =>
        {
            _model.Settings.ShowCollision = pressed;
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_collisionButton);

        _navmeshButton = StudioTheme.ToolbarIconButton("Toggle Navmesh Overlay", StudioTheme.EditorIcon("NavigationRegion3D"), "Navmesh", true);
        _navmeshButton.ButtonPressed = _model.Settings.ShowNavmesh;
        _navmeshButton.Toggled += pressed =>
        {
            _model.Settings.ShowNavmesh = pressed;
            _model.NotifySettingsChanged();
            SettingsChanged?.Invoke(_model.Settings);
        };
        toolbar.AddChild(_navmeshButton);

        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        toolbar.AddChild(spacer);

        _statusPill = StudioTheme.StatusPill("0 refs", StudioTheme.CategoryAccent(StudioCategory.World3D));
        toolbar.AddChild(_statusPill);

        AddChild(toolbar);

        // Drop target banner for ObjectWindowDock drag payloads
        _dropZone = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(34)),
            MouseFilter = MouseFilterEnum.Pass,
        };
        _dropZone.AddThemeStyleboxOverride(
            "panel",
            StudioTheme.Padded(StudioTheme.Surface, StudioTheme.CategoryAccent(StudioCategory.World3D).Darkened(0.35f), 1, 4, 10, 4));
        var dropLabel = new Label
        {
            Text = "Drag a record from Object Window here to place a reference",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        dropLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        dropLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _dropZone.AddChild(dropLabel);
        AddChild(_dropZone);

        // Placed references list
        _refTree = new Tree
        {
            HideRoot = true,
            Columns = 5,
            ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(110)),
        };
        _refTree.SetColumnTitle(0, "RefKey");
        _refTree.SetColumnTitle(1, "EditorID");
        _refTree.SetColumnTitle(2, "Type");
        _refTree.SetColumnTitle(3, "Position");
        _refTree.SetColumnTitle(4, "Scale");
        _refTree.SetColumnExpand(0, false);
        _refTree.SetColumnExpand(1, true);
        _refTree.SetColumnExpand(2, false);
        _refTree.SetColumnExpand(3, false);
        _refTree.SetColumnExpand(4, false);
        _refTree.SetColumnCustomMinimumWidth(0, StudioTheme.Px(130));
        _refTree.SetColumnCustomMinimumWidth(2, StudioTheme.Px(54));
        _refTree.SetColumnCustomMinimumWidth(3, StudioTheme.Px(165));
        _refTree.SetColumnCustomMinimumWidth(4, StudioTheme.Px(60));
        StudioTheme.StyleGrid(_refTree);
        _refTree.ItemSelected += OnRefSelected;
        AddChild(_refTree);

        _model.Changed += RefreshList;
        RefreshList();
    }

    public override void _ExitTree()
    {
        _model.Changed -= RefreshList;
    }

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Level Design",
        IconName = "world",
        FallbackEditorIcon = "Node3D",
        Category = StudioCategory.World3D,
        DefaultSlot = EditorDock.DockSlot.Bottom,
        Workspaces = [StudioWorkspaceId.LevelDesign, StudioWorkspaceId.Worldbuilding],
        Factory = () => new LevelDesignDock(),
        Order = 20,
    };

    public override bool _CanDropData(Vector2 atPosition, Variant data)
    {
        if (data.VariantType != Variant.Type.Dictionary)
            return false;

        var dict = data.AsGodotDictionary();
        return dict.ContainsKey("type") &&
               string.Equals(dict["type"].AsString(), ObjectWindowDock.DragPayloadType, StringComparison.Ordinal) &&
               dict.ContainsKey("plugin") &&
               dict.ContainsKey("local_id");
    }

    public override void _DropData(Vector2 atPosition, Variant data)
    {
        if (!_CanDropData(atPosition, data))
            return;

        var dict = data.AsGodotDictionary();
        var baseKey = new FormKey(dict["plugin"].AsString(), (uint)dict["local_id"].AsInt64());
        string sig = dict.ContainsKey("signature") ? dict["signature"].AsString() : "STAT";
        string editorId = dict.ContainsKey("editor_id") ? dict["editor_id"].AsString() : baseKey.ToString();

        var placed = _model.Place(baseKey, sig, editorId, Vec3D.Zero);
        ReferencePlaced?.Invoke(placed);
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey key || !key.Pressed || key.Echo)
            return;

        if (key.CtrlPressed && key.Keycode == Key.D)
        {
            OnDuplicatePressed();
            GetViewport()?.SetInputAsHandled();
        }
        else if (key.Keycode == Key.F && !key.CtrlPressed && !key.AltPressed)
        {
            OnDropPressed();
            GetViewport()?.SetInputAsHandled();
        }
        else if (key.Keycode == Key.Delete)
        {
            OnDeletePressed();
            GetViewport()?.SetInputAsHandled();
        }
        else if (key.Keycode == Key.M && !key.CtrlPressed && !key.AltPressed)
        {
            _markersButton.ButtonPressed = !_markersButton.ButtonPressed;
            GetViewport()?.SetInputAsHandled();
        }
        else if (key.Keycode == Key.A && !key.CtrlPressed && !key.AltPressed)
        {
            _lightingButton.ButtonPressed = !_lightingButton.ButtonPressed;
            GetViewport()?.SetInputAsHandled();
        }
    }

    public void RefreshList()
    {
        _suppressSignals = true;
        try
        {
            _refTree.Clear();
            var root = _refTree.CreateItem();
            var active = _model.GetActiveReferences();

            foreach (var r in active)
            {
                var item = _refTree.CreateItem(root);
                item.SetText(0, r.RefKey.ToString());
                item.SetText(1, r.EditorId);
                item.SetText(2, r.BaseSignature);
                item.SetText(3, string.Format(CultureInfo.InvariantCulture, "({0:0.#}, {1:0.#}, {2:0.#})", r.Position.X, r.Position.Y, r.Position.Z));
                item.SetText(4, r.Scale.ToString("0.00", CultureInfo.InvariantCulture));
                item.SetMetadata(0, new Godot.Collections.Dictionary
                {
                    ["plugin"] = r.RefKey.Plugin,
                    ["local_id"] = (long)r.RefKey.LocalId,
                });

                if (_model.SelectedRefKey.HasValue && Equals(_model.SelectedRefKey.Value, r.RefKey))
                    item.Select(0);
            }

            _statusPill.Text = active.Count == 1 ? "1 ref" : $"{active.Count} refs";
            bool hasSelection = _model.SelectedRefKey.HasValue;
            _dropButton.Disabled = !hasSelection;
            _duplicateButton.Disabled = !hasSelection;
            _deleteButton.Disabled = !hasSelection;
        }
        finally
        {
            _suppressSignals = false;
        }
    }

    private void OnRefSelected()
    {
        if (_suppressSignals)
            return;

        var item = _refTree.GetSelected();
        if (item is null)
            return;

        var dict = item.GetMetadata(0).AsGodotDictionary();
        if (!dict.ContainsKey("plugin") || !dict.ContainsKey("local_id"))
            return;

        var key = new FormKey(dict["plugin"].AsString(), (uint)dict["local_id"].AsInt64());
        _model.Select(key);
        if (_model.TryGet(key, out var draft))
            ReferenceSelected?.Invoke(draft);
    }

    private void OnDropPressed()
    {
        if (!_model.SelectedRefKey.HasValue)
            return;

        if (DropToGroundRequested is not null)
            DropToGroundRequested.Invoke();
        else
            _model.DropSelectedToSurface(surfaceY: 0f, boundsMinY: 0f);
    }

    private void OnDuplicatePressed()
    {
        if (!_model.SelectedRefKey.HasValue)
            return;

        var duplicate = _model.Duplicate(_model.SelectedRefKey.Value);
        if (duplicate is not null)
            ReferencePlaced?.Invoke(duplicate);
    }

    private void OnDeletePressed()
    {
        if (!_model.SelectedRefKey.HasValue)
            return;

        _model.Delete(_model.SelectedRefKey.Value);
    }
}
#endif
