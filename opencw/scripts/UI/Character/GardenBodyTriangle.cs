using System;
using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.UI.Menus;

namespace OpenCommonwealth.UI.Character;

public sealed partial class GardenBodyTriangle : Control
{
    private const float Margin = 18f;

    private BodyWeights _weights = BodyWeights.Balanced;
    private bool _dragging;

    public event Action<BodyWeights>? WeightsChanged;
    public event Action? DragEnded;

    public GardenBodyTriangle()
    {
        CustomMinimumSize = new Vector2(280f, 250f);
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        GardenMenuTheme.ThemeChanged -= OnThemeChanged;
        GardenMenuTheme.ThemeChanged += OnThemeChanged;
    }

    public override void _ExitTree()
    {
        GardenMenuTheme.ThemeChanged -= OnThemeChanged;
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            GardenMenuTheme.ThemeChanged -= OnThemeChanged;
            WeightsChanged = null;
            DragEnded = null;
        }
        base._Notification(what);
    }

    private void OnThemeChanged()
    {
        if (IsInstanceValid(this))
            QueueRedraw();
    }

    public BodyWeights Weights
    {
        get => _weights;
        set
        {
            _weights = value;
            QueueRedraw();
        }
    }

    private Vector2 Thin => new(Size.X * 0.5f, Margin);

    private Vector2 Muscular => new(Margin, Size.Y - Margin);

    private Vector2 Large => new(Size.X - Margin, Size.Y - Margin);

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
        {
            _dragging = click.Pressed;
            if (click.Pressed)
                Pick(click.Position);
            else
                DragEnded?.Invoke();
            AcceptEvent();
        }
        else if (input is InputEventMouseMotion motion && _dragging)
        {
            Pick(motion.Position);
            AcceptEvent();
        }
    }

    private void Pick(Vector2 point)
    {
        var next = BodyTriangleMath.FromPoint(
            (float)point.X, (float)point.Y,
            (float)Thin.X, (float)Thin.Y,
            (float)Muscular.X, (float)Muscular.Y,
            (float)Large.X, (float)Large.Y);
        _weights = next;
        QueueRedraw();
        WeightsChanged?.Invoke(next);
    }

    public override void _Draw()
    {
        var thin = Thin;
        var muscular = Muscular;
        var large = Large;
        var fill = new Color(GardenMenuTheme.SurfaceRowSelected.R, GardenMenuTheme.SurfaceRowSelected.G, GardenMenuTheme.SurfaceRowSelected.B, 0.9f);
        DrawColoredPolygon(new[] { thin, large, muscular }, fill);
        DrawPolyline(new[] { thin, large, muscular, thin }, GardenMenuTheme.Brass, 2f, true);

        var font = ThemeDB.FallbackFont;
        DrawString(font, thin + new Vector2(-24f, -4f), "THIN", HorizontalAlignment.Center, 48f, 12, GardenMenuTheme.Stone);
        DrawString(font, muscular + new Vector2(-4f, 14f), "MUSCULAR", HorizontalAlignment.Left, -1f, 12, GardenMenuTheme.Stone);
        DrawString(font, large + new Vector2(-62f, 14f), "LARGE", HorizontalAlignment.Right, 66f, 12, GardenMenuTheme.Stone);

        var (x, y) = BodyTriangleMath.ToPoint(
            _weights,
            (float)thin.X, (float)thin.Y,
            (float)muscular.X, (float)muscular.Y,
            (float)large.X, (float)large.Y);
        DrawCircle(new Vector2(x, y), 9f, GardenMenuTheme.Shadow);
        DrawCircle(new Vector2(x, y), 7f, GardenMenuTheme.Brass);
        DrawCircle(new Vector2(x, y), 3f, GardenMenuTheme.Ivory);
    }
}
