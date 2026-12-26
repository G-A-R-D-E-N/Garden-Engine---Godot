using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public partial class MapTab : PipBoyTabView
{
    private const float ChoiceWidth = 380f;
    private const float HintRoom = 84f;

    private delegate bool MapCommand(MapTab tab);

    private static readonly IReadOnlyDictionary<MenuInputAction, MapCommand> Commands =
        new Dictionary<MenuInputAction, MapCommand>
        {
            [MenuInputAction.Up] = tab => tab.Pan(0, -1),
            [MenuInputAction.Down] = tab => tab.Pan(0, 1),
            [MenuInputAction.Left] = tab => tab.Pan(-1, 0),
            [MenuInputAction.Right] = tab => tab.Pan(1, 0),
            [MenuInputAction.PageUp] = tab => tab.ZoomMap(true),
            [MenuInputAction.PageDown] = tab => tab.ZoomMap(false),
            [MenuInputAction.Accept] = tab => { tab._flow.Accept((tab.Map.CenterX, tab.Map.CenterY)); return true; },
            [MenuInputAction.Back] = tab => tab._flow.Back(),
            [MenuInputAction.SwitchView] = tab => tab._flow.Handle(MenuInputAction.SwitchView),
            [MenuInputAction.Sort] = tab => { tab.Map.Cycle(1); return true; },
            [MenuInputAction.Compare] = tab => { tab.Map.CenterOnPlayer(); return true; },
            [MenuInputAction.Favourite] = tab => { if (tab.WorldShown) tab._world.Isometric = _isometric = !_isometric; else if (tab.StyleShown) tab.ToggleStyle(); else tab.CycleFilter(); return true; },
        };

    private static bool _isometric;

    private readonly MapModel _world;
    private readonly MapSource? _worldSource;
    private Func<(MapModel? Map, LocalMapScene? Scene)>? _localLater;
    private bool _shown;
    private readonly MapFlowSource _source;
    private readonly MapTravelFlow _flow;
    private readonly MapCanvas _canvas;
    private readonly HBoxContainer _types;
    private readonly Button _switch;
    private readonly Button _legend;
    private readonly Button _style;
    private readonly PanelContainer _choicePanel;
    private readonly VBoxContainer _choiceBox;
    private readonly Label _status;
    private readonly VBoxContainer _column;
    private bool _art;
    private MapChoice? _choiceShown;
    private MapTerrainTexture? _terrain;
    private bool _terrainAsked;
    private int _solo = -1;
    private string _typeKey = string.Empty;

    public MapTab(MapModel? world, IMapTravelRules? rules = null, MapModel? local = null, Func<(MapModel? Map, LocalMapScene? Scene)>? localLater = null)
    {
        _localLater = localLater;
        local ??= localLater is null ? null : new MapModel(new MapBounds(0, 0, 1, 1), 1, 1);
        var map = world ?? new MapModel(new MapBounds(0, 0, 1, 1), 1, 1);
        _world = map;
        map.GutterFraction = MapModel.SpecGutter;
        map.Isometric = _isometric && world is not null;
        if (local is not null)
            local.GutterFraction = MapModel.SpecGutter;
        _flow = new MapTravelFlow(rules);
        _worldSource = world is null ? null : new MapSource(map, "world");
        _flow.SetSources(_worldSource, local is null ? null : new MapSource(local, "local"));
        _source = new MapFlowSource(_flow);
        _flow.FastTravelRequested += request =>
        {
            AutosaveCellResetHost.RequestAutosave(OpenCommonwealth.Services.Simulation.AutosaveTrigger.Travel, null, GameSaveService.DefaultDirectory);
            FastTravelRequested?.Invoke(request);
        };
        _flow.SoundRequested += name => MenuSounds.Play(this, name);
        _flow.WaypointChanged += waypoint => WaypointChanged?.Invoke(waypoint);
        _flow.ViewChanged += view =>
        {
            _solo = -1;
            ViewChanged?.Invoke(view);
        };
        _flow.InstructionChanged += line => InstructionChanged?.Invoke(line);
        _flow.Changed += Sync;
        MouseFilter = MouseFilterEnum.Ignore;
        FocusMode = FocusModeEnum.None;
        var column = _column = new VBoxContainer { Name = "Column", MouseFilter = MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 4);
        AddChild(column);
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 8);
        column.OffsetBottom = -HintRoom;
        var header = new HBoxContainer { Name = "Header", MouseFilter = MouseFilterEnum.Ignore };
        _types = new HBoxContainer { Name = "Types", MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _switch = ActionButton("SwitchView", () => _flow.Switch());
        _legend = ActionButton("Legend", () => _flow.ToggleLegend());
        header.AddChild(_types);
        _style = ActionButton("Style", ToggleStyle);
        header.AddChild(_switch);
        header.AddChild(_style);
        header.AddChild(_legend);
        _canvas = new MapCanvas(map) { Name = "Canvas" };
        _status = PipBoyStyle.Line(string.Empty, PipBoyStyle.Muted, 14);
        _status.Name = "Status";
        column.AddChild(header);
        column.AddChild(_canvas);
        column.AddChild(_status);
        _canvas.Flow = _flow;
        _canvas.Hovered += OnHovered;
        _canvas.PointAccepted += OnPointAccepted;
        _choiceBox = new VBoxContainer { Name = "ChoiceBox", CustomMinimumSize = new Vector2(ChoiceWidth, 0) };
        _choicePanel = new PanelContainer { Name = "Choice", Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _choicePanel.AddChild(_choiceBox);
        AddChild(_choicePanel);
        _choicePanel.SetAnchorsAndOffsetsPreset(LayoutPreset.Center, LayoutPresetMode.Minsize);
        _choicePanel.GrowHorizontal = GrowDirection.Both;
        _choicePanel.GrowVertical = GrowDirection.Both;
        Sync();
    }

    public MapTab()
        : this(null)
    {
    }

    public Action<Action<MapTerrainTexture>>? TerrainSource { get; set; }

    public MapTerrainTexture? Terrain => _flow.View == MapView.Local ? null : _terrain;

    public LocalMapScene? LocalScene
    {
        get => _canvas.LocalScene;
        set => _canvas.LocalScene = value;
    }

    public LocalMapView Local => _canvas.Local;

    public Rect2 MapRect => _canvas.GetGlobalRect();

    public float BottomRoom
    {
        get => (float)-_column.OffsetBottom;
        set
        {
            if (!Mathf.IsEqualApprox(_column.OffsetBottom, -value))
                _column.OffsetBottom = -value;
        }
    }

    public void SetArt(bool on)
    {
        _art = on;
        _types.Visible = !on;
        _canvas.Art = on;
        _column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, on ? 0 : 8);
        BottomRoom = on ? 0f : HintRoom;
        Sync();
    }

    public event Action<FastTravelRequest>? FastTravelRequested;

    public event Action<MapWaypoint?>? WaypointChanged;

    public void SetWaypoint(MapWaypoint? waypoint) => _flow.SetWaypointExternal(waypoint);

    public void SetPowerArmorMarker(MapMarker? marker)
    {
        if (marker is null)
            _world.Remove(LocalMap.PowerArmorId);
        else
            _world.Upsert(marker);
        Sync();
    }

    public event Action<MapView>? ViewChanged;

    public event Action<string>? InstructionChanged;

    public override PipBoyTab Tab => PipBoyTab.Map;

    public override IPipBoyTabSource Source => _source;

    public MapTravelFlow Flow => _flow;

    private MapModel Map => _flow.Map ?? _world;

    private bool WorldShown => _flow.SourceAvailable && ReferenceEquals(_flow.Map, _world);

    public override bool CapturesBack => _flow.IsModalOpen;

    public override bool Modal => _flow.IsModalOpen;

    public override IReadOnlyList<MenuHint> Hints
    {
        get
        {
            if (_flow.IsModalOpen)
                return new[] { new MenuHint(MenuInputAction.Accept, "Choose"), new MenuHint(MenuInputAction.Back, "Cancel") };
            var travel = Map.SelectedId is { } id && Map.Marker(id) is { } selected && _flow.VerdictFor(selected).Allowed;
            var hints = new List<MenuHint>
            {
                new(MenuInputAction.Accept, travel ? "Fast travel" : "Place marker"),
                new(MenuInputAction.Sort, "Next marker"),
                new(MenuInputAction.Favourite, WorldShown ? _world.Isometric ? MapModel.IsometricHint : MapModel.SatelliteHint
                    : StyleShown ? StyleText : _solo >= 0 && _solo < Map.Types.Count ? "Filter: " + Map.Types[_solo] : "Filter: all"),
            };
            if (Map.PlayerX is not null)
                hints.Add(new MenuHint(MenuInputAction.Compare, "Find player"));
            if (_flow.SwitchHint is { } other)
                hints.Add(other);
            return hints;
        }
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (_flow.IsModalOpen)
        {
            _flow.Handle(action);
            Sync();
            return true;
        }
        if (!Commands.TryGetValue(action, out var command))
            return false;
        var handled = command(this);
        if (action == MenuInputAction.Back)
            return handled;
        Sync();
        return handled;
    }

    private bool Pan(int x, int y)
    {
        MapCamera.PanArrow(Map, x, y);
        FollowCrosshair();
        return true;
    }

    private bool ZoomMap(bool inward)
    {
        MapCamera.ZoomNotch(Map, inward);
        FollowCrosshair();
        return true;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _flow.Changed -= Sync;
            if (IsInstanceValid(_canvas))
            {
                _canvas.Hovered -= OnHovered;
                _canvas.PointAccepted -= OnPointAccepted;
            }
        }
        base._Notification(what);
    }

    public override void _Process(double delta)
    {
        _flow.Tick(delta);
        if (!IsVisibleInTree() || _flow.IsModalOpen || !_flow.SourceAvailable)
            return;
        if (!MapCamera.ZoomStick(Map, -Input.GetJoyAxis(0, JoyAxis.RightY), delta))
            return;
        FollowCrosshair();
        Sync();
    }

    public override void OnShown()
    {
        _shown = true;
        if (!_terrainAsked)
        {
            _terrainAsked = true;
            TerrainSource?.Invoke(terrain =>
            {
                if (!IsInstanceValid(this) || !IsInstanceValid(_canvas))
                    return;
                _canvas.Terrain = _terrain = terrain;
                _world.Height = terrain.Grid.At;
            });
        }
        _flow.Rebind();
        Sync();
    }

    public override void Refresh() => Sync();

    private static Button ActionButton(string name, Action press)
    {
        var button = new Button { Name = name, Flat = true, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        button.Pressed += () => press();
        return button;
    }

    private bool StyleShown => _flow.View == MapView.Local && _flow.SourceAvailable && LocalScene is not null;

    private static string StyleText => LocalMap.Style == LocalMapStyle.Isometric ? LocalMap.IsometricHint : LocalMap.BlueprintHint;

    private void ToggleStyle()
    {
        LocalMap.Style = LocalMap.Style == LocalMapStyle.Isometric ? LocalMapStyle.Blueprint : LocalMapStyle.Isometric;
        Sync();
    }

    private void FollowCrosshair() => _flow.UpdateSelection(Map.ViewWidth / 2, Map.ViewHeight / 2);

    private void CycleFilter()
    {
        var types = Map.Types;
        _solo = _solo + 1 >= types.Count ? -1 : _solo + 1;
        for (var i = 0; i < types.Count; i++)
            Map.SetTypeVisible(types[i], _solo < 0 || i == _solo);
    }

    private void OnHovered(double x, double y) => _flow.UpdateSelection(x, y);

    private void OnPointAccepted(double x, double y)
    {
        _flow.UpdateSelection(x, y);
        _flow.Accept(Map.ScreenToWorld(x, y));
        Sync();
    }

    private void Sync()
    {
        if (_localLater is { } later && _shown && _flow.View == MapView.Local)
        {
            _localLater = null;
            var (local, scene) = later();
            if (local is not null)
                local.GutterFraction = MapModel.SpecGutter;
            LocalScene = local is null ? null : scene;
            _flow.SetSources(_worldSource, local is null ? null : new MapSource(local, "local"));
            return;
        }
        var types = Map.Types;
        if (_solo >= 0 && !SoloHolds(types))
            _solo = -1;
        var typeKey = string.Join("|", types);
        if (typeKey != _typeKey)
        {
            _typeKey = typeKey;
            PipBoyStyle.Clear(_types);
            foreach (var type in types)
            {
                var name = type;
                var button = new Button { Text = name, Flat = true, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
                button.Pressed += () => ToggleType(name);
                _types.AddChild(button);
            }
        }
        for (var i = 0; i < types.Count; i++)
        {
            if (_types.GetChild(i) is not Button button)
                continue;
            button.AddThemeColorOverride("font_color", Map.IsTypeVisible(types[i]) ? PipBoyStyle.TypeColor(types[i]) : PipBoyStyle.Muted);
        }
        _switch.Visible = _flow.CanSwitch && !_flow.IsModalOpen;
        _switch.Text = _flow.LabelFor(MapAction.SwitchView);
        _legend.Visible = !_art && _flow.SourceAvailable && !_flow.IsModalOpen;
        _legend.Text = _flow.LabelFor(MapAction.Legend);
        _style.Visible = !_art && StyleShown && !_flow.IsModalOpen;
        _style.Text = StyleText.ToUpperInvariant();
        SyncChoice();
        _canvas.FitViewport();
        _canvas.SyncLocal();
        _status.Text = _art ? _flow.Notice : StatusText();
        _status.Visible = _status.Text.Length > 0;
        _canvas.QueueRedraw();
        RaiseHintsChanged();
    }

    private bool SoloHolds(IReadOnlyList<string> types)
    {
        if (_solo >= types.Count)
            return false;
        for (var i = 0; i < types.Count; i++)
        {
            if (Map.IsTypeVisible(types[i]) != (i == _solo))
                return false;
        }
        return true;
    }

    private void SyncChoice()
    {
        var choice = _flow.Choice;
        _choicePanel.Visible = choice is not null;
        if (choice is null)
        {
            _choiceShown = null;
            return;
        }
        if (!ReferenceEquals(choice, _choiceShown))
        {
            _choiceShown = choice;
            PipBoyStyle.Clear(_choiceBox);
            _choiceBox.AddChild(PipBoyStyle.Line(choice.Prompt, PipBoyStyle.TextColor, 18, true));
            for (var i = 0; i < choice.Options.Count; i++)
            {
                var index = i;
                var option = new Button { Text = choice.Options[i].Label, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
                option.Pressed += () => _flow.Choose(index);
                _choiceBox.AddChild(option);
            }
        }
        for (var i = 0; i < choice.Options.Count; i++)
        {
            if (_choiceBox.GetChild(i + 1) is not Button option)
                continue;
            if (i == _flow.ChoiceIndex)
                option.AddThemeColorOverride("font_color", PipBoyStyle.Accent);
            else
                option.RemoveThemeColorOverride("font_color");
        }
    }

    private string StatusText()
    {
        if (_flow.UnavailableText is { } unavailable)
            return unavailable;
        if (_flow.Choice is { } choice)
            return choice.Prompt;
        var text = FormattableString.Invariant($"Zoom {Map.ZoomT * 100:0}%");
        if (Map.SelectedId is { } id && Map.Marker(id) is { } marker)
            text = marker.Name + " (" + marker.Type + (_flow.VerdictFor(marker).Allowed ? ", fast travel available)" : ")") + "   " + text;
        return _flow.Notice.Length > 0 ? _flow.Notice + "   " + text : text;
    }

    private void ToggleType(string type)
    {
        _solo = -1;
        Map.SetTypeVisible(type, !Map.IsTypeVisible(type));
        Sync();
    }
}
