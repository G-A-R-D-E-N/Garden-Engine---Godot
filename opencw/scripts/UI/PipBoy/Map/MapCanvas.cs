using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

public partial class MapCanvas : Control
{
    private const double ClickSlop = 4.0;
    private const float GlyphBase = 3.5f;
    private const float LabelMaxWidth = 220f;
    private const float LabelPadding = 6f;
    private const float LocalPlayerRadius = 16f;

    public static readonly Color Background = new(0.03f, 0.1f, 0.16f, 1f);
    private static readonly Color WorldFill = new(0.07f, 0.13f, 0.1f, 1f);
    private static readonly Color Panel = new(0.02f, 0.05f, 0.04f, 0.92f);

    private readonly MapModel _map;
    private readonly ColorRect _backdrop;
    private readonly LocalMapView _local = new();
    private MapTerrainTexture? _terrain;
    private Sprite2D? _terrainSprite;
    private double _dragged;
    private bool _art;

    public MapCanvas(MapModel map)
    {
        _map = map;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        ClipContents = true;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        CustomMinimumSize = new Vector2(200, 160);
        _backdrop = new ColorRect { Name = "Backdrop", Color = Background, ShowBehindParent = true, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_backdrop);
        _backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_local);
        _local.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public MapCanvas()
        : this(new MapModel(new MapBounds(0, 0, 1, 1), 1, 1))
    {
    }

    public MapTerrainTexture? Terrain
    {
        get => _terrain;
        set
        {
            _terrain = value;
            if (_terrainSprite is not null && IsInstanceValid(_terrainSprite))
                _terrainSprite.QueueFree();
            _terrainSprite = null;
            if (value is not null)
            {
                _terrainSprite = MapTerrainArt.NewSprite(value);
                _terrainSprite.ShowBehindParent = true;
                AddChild(_terrainSprite);
                ShowTerrain();
            }
            QueueRedraw();
        }
    }

    public bool Art
    {
        get => _art;
        set
        {
            _art = value;
            _backdrop.Visible = !value;
            ShowTerrain();
            QueueRedraw();
        }
    }

    public MapTravelFlow? Flow { get; set; }

    public LocalMapScene? LocalScene { get; set; }

    public LocalMapView Local => _local;

    private bool LocalShown => View == MapView.Local && LocalScene is not null;

    public void SyncLocal()
    {
        _local.Sync(LocalShown && Flow is { SourceAvailable: true } ? Map : null, LocalScene);
        ShowTerrain();
    }

    private void ShowTerrain()
    {
        if (_terrainSprite is not null && IsInstanceValid(_terrainSprite))
            _terrainSprite.Visible = !_art && !LocalShown;
    }

    public event Action<double, double>? Hovered;

    public event Action<double, double>? PointAccepted;

    private MapModel Map => Flow?.Map ?? _map;

    private MapView View => Flow?.View ?? MapView.World;

    private bool IsFrozen => Flow?.IsModalOpen ?? false;

    public void FitViewport() => Map.SetViewport((double)Size.X, (double)Size.Y);

    public override void _Notification(int what)
    {
        if (what == NotificationResized)
        {
            Map.SetViewport((double)Size.X, (double)Size.Y);
            SyncLocal();
            QueueRedraw();
        }
        else if (what == NotificationPredelete)
        {
            Hovered = null;
            PointAccepted = null;
            Flow = null;
            LocalScene = null;
            _terrain = null;
            _terrainSprite = null;
        }
        base._Notification(what);
    }

    public override void _Input(InputEvent input)
    {
        if (input is not InputEventMouseButton { Pressed: true } wheel || !IsVisibleInTree() || IsFrozen)
            return;
        if (wheel.ButtonIndex is not (MouseButton.WheelUp or MouseButton.WheelDown))
            return;
        if (wheel.ShiftPressed || wheel.CtrlPressed || wheel.AltPressed)
            return;
        if (GetViewport() is not { } viewport || viewport.GuiGetFocusOwner() is LineEdit)
            return;
        if (!GetGlobalRect().HasPoint(wheel.GlobalPosition))
            return;
        Notch(wheel.ButtonIndex == MouseButton.WheelUp, wheel.GlobalPosition - GlobalPosition);
        viewport.SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (IsFrozen)
            return;
        if (@event is InputEventMouseMotion motion)
        {
            if ((motion.ButtonMask & MouseButtonMask.Left) != 0)
            {
                _dragged += (double)motion.Relative.Length();
                if (_dragged > ClickSlop)
                {
                    MapCamera.Drag(Map, View, (double)motion.Relative.X, (double)motion.Relative.Y);
                    SyncLocal();
                }
            }
            else
            {
                Hovered?.Invoke((double)motion.Position.X, (double)motion.Position.Y);
            }
            QueueRedraw();
            return;
        }
        if (@event is not InputEventMouseButton click)
            return;
        if (click.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            if (click.Pressed)
                Notch(click.ButtonIndex == MouseButton.WheelUp, click.Position);
            AcceptEvent();
            return;
        }
        if (click.ButtonIndex != MouseButton.Left)
            return;
        if (click.Pressed)
            _dragged = 0;
        else if (!click.Canceled && _dragged <= ClickSlop)
            PointAccepted?.Invoke((double)click.Position.X, (double)click.Position.Y);
        AcceptEvent();
    }

    public override void _Draw()
    {
        if (_art && !LocalShown)
        {
            DrawSupplyLines();
            return;
        }
        var size = Size;
        Vector2 Corner(double x, double y)
        {
            var at = Map.PlaneToScreen(x, y);
            return new Vector2((float)at.X, (float)at.Y);
        }
        Vector2[] world = [Corner(Map.Bounds.MinX, Map.Bounds.MinY), Corner(Map.Bounds.MaxX, Map.Bounds.MinY), Corner(Map.Bounds.MaxX, Map.Bounds.MaxY), Corner(Map.Bounds.MinX, Map.Bounds.MaxY)];
        if (LocalShown)
            DrawPolyline([.. world, world[0]], PipBoyStyle.PanelBorder, 1.0f);
        else if (_terrainSprite is { } terrain && _terrain is { } heights)
            MapTerrainArt.Place(terrain, heights, Map, Transform2D.Identity);
        else
            DrawColoredPolygon(world, WorldFill);
        if (!LocalShown)
            DrawPolyline([.. world, world[0]], PipBoyStyle.PanelBorder, 2.0f);
        var t = Map.ZoomT;
        if (!LocalShown)
            DrawSupplyLines();
        var markers = Map.VisibleMarkers;
        MapMarker? selected = null;
        foreach (var marker in markers)
        {
            var point = Map.DisplayPosition(marker);
            if (point.X < -20 || point.Y < -20 || point.X > size.X + 20 || point.Y > size.Y + 20)
                continue;
            var isSelected = marker.Id == Map.SelectedId;
            var radius = GlyphBase * (float)MapGlyphs.Scale(View, t, isSelected);
            var position = new Vector2((float)point.X, (float)point.Y);
            DrawGlyph(MapGlyphs.Of(marker), position, radius, PipBoyStyle.Accent);
            if (!isSelected)
                continue;
            selected = marker;
            DrawArc(position, radius + 4f, 0f, Mathf.Tau, 24, PipBoyStyle.Accent, 2f);
        }
        DrawWaypoint(size);
        DrawPlayer();
        if (selected is not null)
            DrawLabel(selected, size);
        if (Flow is { LegendVisible: true })
            DrawLegend(markers, size);
    }

    private void DrawSupplyLines()
    {
        foreach (var span in Map.SupplyLines)
        {
            var a = Map.WorldToScreen(span.FromX, span.FromY);
            var b = Map.WorldToScreen(span.ToX, span.ToY);
            DrawLine(new Vector2((float)a.X, (float)a.Y), new Vector2((float)b.X, (float)b.Y), PipBoyStyle.PanelBorder, 1.5f);
        }
    }

    private void DrawGlyph(MapGlyph glyph, Vector2 c, float r, Color color)
    {
        switch (glyph)
        {
            case MapGlyph.LocationUndiscovered:
                DrawPolyline([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), c + new Vector2(0, -r)], color, 1.5f);
                break;
            case MapGlyph.SettlementOwned:
                DrawRect(new Rect2(c - new Vector2(r, r), new Vector2(r * 2, r * 2)), color, false, 1.5f);
                DrawCircle(c, r * 0.3f, color);
                break;
            case MapGlyph.SettlementRaider:
                DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r, r * 0.8f), c + new Vector2(-r, r * 0.8f)], color);
                break;
            case MapGlyph.Quest:
                DrawArc(c, r, 0f, Mathf.Tau, 24, color, 2f);
                break;
            case MapGlyph.Door:
                DrawRect(new Rect2(c - new Vector2(r * 0.6f, r * 0.6f), new Vector2(r * 1.2f, r * 1.2f)), color);
                break;
            case MapGlyph.PowerArmor:
                DrawColoredPolygon(Enumerable.Range(0, 6).Select(i => c + Vector2.FromAngle(Mathf.Pi / 3f * i) * r).ToArray(), color);
                break;
            case MapGlyph.Waypoint:
                DrawLine(c + new Vector2(-r, 0), c + new Vector2(r, 0), color, 2f);
                DrawLine(c + new Vector2(0, -r), c + new Vector2(0, r), color, 2f);
                break;
            case MapGlyph.Player:
                DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r * 0.8f, r), c + new Vector2(-r * 0.8f, r)], PipBoyStyle.Good);
                break;
            default:
                DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0)], color);
                break;
        }
    }

    private void DrawLabel(MapMarker marker, Vector2 size)
    {
        var font = GetThemeDefaultFont();
        var fontSize = GetThemeDefaultFontSize();
        var fitted = TextFit.Fit(marker.Name, LabelMaxWidth, text => (double)font.GetStringSize(text, HorizontalAlignment.Left, -1f, fontSize).X);
        var textSize = Math.Max(8, (int)Math.Round(fontSize * fitted.Scale));
        var nameWidth = font.GetStringSize(fitted.Text, HorizontalAlignment.Left, -1f, textSize).X;
        const string clearedTag = "[CLEARED]";
        var clearedSize = Math.Max(8, textSize - 2);
        var clearedWidth = marker.Cleared ? font.GetStringSize(clearedTag, HorizontalAlignment.Left, -1f, clearedSize).X : 0f;
        var width = Math.Max(nameWidth, clearedWidth) + LabelPadding * 2f;
        var height = textSize + (marker.Cleared ? clearedSize + 2f : 0f) + LabelPadding * 2f;
        var point = Map.DisplayPosition(marker);
        var radius = GlyphBase * (float)MapGlyphs.Scale(View, Map.ZoomT, true);
        var box = MapCamera.PlaceLabel(point.X, point.Y + radius, width, height, size.X, size.Y);
        var rect = new Rect2((float)box.X, (float)box.Y, width, height);
        DrawRect(rect, Panel);
        DrawRect(rect, PipBoyStyle.PanelBorder, false, 1f);
        DrawString(font, rect.Position + new Vector2(LabelPadding, LabelPadding + font.GetAscent(textSize)), fitted.Text,
                   HorizontalAlignment.Left, -1f, textSize, PipBoyStyle.TextColor);
        if (marker.Cleared)
            DrawString(font, rect.Position + new Vector2(LabelPadding, LabelPadding + textSize + 2f + font.GetAscent(clearedSize)), clearedTag,
                       HorizontalAlignment.Left, -1f, clearedSize, PipBoyStyle.Accent);
    }

    private void DrawLegend(System.Collections.Generic.IReadOnlyList<MapMarker> markers, Vector2 size)
    {
        var flow = Flow;
        var entries = MapGlyphs.Legend(markers, flow?.Waypoint is { } w && w.ContextId == flow.ContextId, Map.PlayerX is not null);
        if (entries.Count == 0)
            return;
        var font = GetThemeDefaultFont();
        var fontSize = GetThemeDefaultFontSize();
        var row = fontSize + 8f;
        var textWidth = entries.Max(entry => font.GetStringSize(entry.Word, HorizontalAlignment.Left, -1f, fontSize).X);
        var width = textWidth + 40f;
        var rect = new Rect2(size.X - width - 10f, 10f, width, row * entries.Count + 8f);
        DrawRect(rect, Panel);
        DrawRect(rect, PipBoyStyle.PanelBorder, false, 1f);
        for (var i = 0; i < entries.Count; i++)
        {
            var top = rect.Position.Y + 4f + row * i;
            DrawGlyph(entries[i].Glyph, new Vector2(rect.Position.X + 16f, top + row / 2f), 5f, PipBoyStyle.Accent);
            DrawString(font, new Vector2(rect.Position.X + 30f, top + 4f + font.GetAscent(fontSize)), entries[i].Word,
                       HorizontalAlignment.Left, -1f, fontSize, PipBoyStyle.TextColor);
        }
    }

    private void DrawWaypoint(Vector2 size)
    {
        if (Flow is not { } flow || flow.Waypoint is not { } waypoint || waypoint.ContextId != flow.ContextId)
            return;
        var point = Map.WorldToScreen(waypoint.X, waypoint.Y);
        var clamped = MapCamera.ClampToEdge(point.X, point.Y, size.X, size.Y);
        DrawGlyph(MapGlyph.Waypoint, new Vector2((float)clamped.X, (float)clamped.Y), 8f, PipBoyStyle.Accent);
    }

    private void DrawPlayer()
    {
        if (Map.PlayerX is not { } x || Map.PlayerY is not { } y || _local.ShowsBody)
            return;
        var point = Map.WorldToScreen(x, y);
        DrawSetTransform(new Vector2((float)point.X, (float)point.Y), LocalShown ? (float)Map.PlayerHeading : 0f);
        var r = LocalShown ? LocalPlayerRadius : 8f;
        DrawGlyph(MapGlyph.Player, Vector2.Zero, r, PipBoyStyle.Good);
        if (LocalShown)
            DrawPolyline([new Vector2(0, -r), new Vector2(r * 0.8f, r), new Vector2(-r * 0.8f, r), new Vector2(0, -r)], Colors.Black, 4f, true);
        DrawSetTransform(Vector2.Zero);
    }

    private void Notch(bool zoomIn, Vector2 anchor)
    {
        MapCamera.ZoomNotch(Map, zoomIn, (double)anchor.X, (double)anchor.Y);
        SyncLocal();
        QueueRedraw();
    }
}
