using System;
using System.Globalization;
using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using static OpenCommonwealth.UI.Character.CharacterCreatorHudArt;

namespace OpenCommonwealth.UI.Character;

internal sealed partial class ChamferPillButton : Control
{
    private readonly HudIconKind _icon;
    private readonly ICharacterCreatorPanelHost _palette;
    private readonly bool _isConfirm;
    private string _labelText;
    private bool _isActive;
    private bool _isDisabled;
    private bool _hovered;

    public event Action? Pressed;

    public ChamferPillButton(string text, HudIconKind icon, ICharacterCreatorPanelHost palette, bool isConfirm = false)
    {
        _labelText = text;
        _icon = icon;
        _palette = palette;
        _isConfirm = isConfirm;
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    public string LabelText
    {
        get => _labelText;
        set
        {
            if (_labelText == value) return;
            _labelText = value;
            QueueRedraw();
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            QueueRedraw();
        }
    }

    public bool IsDisabled
    {
        get => _isDisabled;
        set
        {
            if (_isDisabled == value) return;
            _isDisabled = value;
            MouseDefaultCursorShape = value ? CursorShape.Arrow : CursorShape.PointingHand;
            QueueRedraw();
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseEnter)
        {
            _hovered = true;
            QueueRedraw();
        }
        else if (what == NotificationMouseExit)
        {
            _hovered = false;
            QueueRedraw();
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_isDisabled) return;
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            Pressed?.Invoke();
            AcceptEvent();
        }
    }

    public override void _Draw()
    {
        var p = _palette.Palette;
        var w = (float)Size.X;
        var h = (float)Size.Y;
        if (w <= 4f || h <= 4f) return;

        var fill = _isConfirm
            ? (_hovered ? p.ConfirmFill.Lightened(0.10f) : p.ConfirmFill)
            : (_isActive ? p.PillActiveFill : (_hovered && !_isDisabled ? p.PillHoverFill : p.PillFill));
        var border = _isDisabled ? p.Muted : (_isActive || _hovered || _isConfirm ? p.Bright : p.Mid);
        var borderWidth = (_isActive || _isConfirm) ? 1.6f : 1.1f;

        var poly = BuildChamferedRect(w, h, 6.5f);
        DrawColoredPolygon(poly, fill);
        var loop = new Vector2[poly.Length + 1];
        Array.Copy(poly, loop, poly.Length);
        loop[poly.Length] = poly[0];
        DrawPolyline(loop, border, borderWidth, true);

        var font = ActiveFont();
        var textColor = _isDisabled ? p.Muted : p.Bright;
        var fontSize = 12;
        var baseline = h * 0.5f + 4.5f;

        if (_icon != HudIconKind.None)
        {
            DrawHudIcon(this, _icon, new Vector2(19f, h * 0.5f), textColor);
            DrawString(font, new Vector2(34f, baseline + 1f), _labelText, HorizontalAlignment.Left, w - 40f, fontSize, p.Shadow);
            DrawString(font, new Vector2(33f, baseline), _labelText, HorizontalAlignment.Left, w - 40f, fontSize, textColor);
        }
        else
        {
            DrawString(font, new Vector2(1f, baseline + 1f), _labelText, HorizontalAlignment.Center, w, fontSize, p.Shadow);
            DrawString(font, new Vector2(0f, baseline), _labelText, HorizontalAlignment.Center, w, fontSize, textColor);
        }
    }
}

internal sealed partial class DiegeticDrawerFrame : Control
{
    private readonly ICharacterCreatorPanelHost _palette;

    public DiegeticDrawerFrame(ICharacterCreatorPanelHost palette)
    {
        _palette = palette;
    }

    public override void _Draw()
    {
        var p = _palette.Palette;
        var w = (float)Size.X;
        var h = (float)Size.Y;
        if (w <= 4f || h <= 4f) return;

        var poly = BuildChamferedRect(w, h, 6f);
        DrawColoredPolygon(poly, p.DrawerBackdrop);
        var loop = new Vector2[poly.Length + 1];
        Array.Copy(poly, loop, poly.Length);
        loop[poly.Length] = poly[0];
        DrawPolyline(loop, p.Mid, 1.2f, true);
    }
}

internal sealed partial class DiegeticSliderControl : Control
{
    private readonly string _label;
    private readonly float _min;
    private readonly float _max;
    private readonly bool _asPercent;
    private readonly ICharacterCreatorPanelHost _palette;
    private float _value;
    private bool _dragging;

    public event Action<float>? ValueChanged;

    public DiegeticSliderControl(string label, float min, float max, float value, bool asPercent, ICharacterCreatorPanelHost palette)
    {
        _label = label;
        _min = min;
        _max = max > min ? max : min + 1f;
        _value = Math.Clamp(value, _min, _max);
        _asPercent = asPercent;
        _palette = palette;
        MouseFilter = MouseFilterEnum.Stop;
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } down)
        {
            HandlePress((float)down.Position.X);
            AcceptEvent();
        }
        else if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } && _dragging)
        {
            _dragging = false;
            AcceptEvent();
        }
        else if (input is InputEventMouseMotion motion && _dragging)
        {
            SetFromTrackX((float)motion.Position.X);
            AcceptEvent();
        }
    }

    private void HandlePress(float x)
    {
        var (trackLeft, trackRight) = TrackBounds();
        if (x < trackLeft - 2f && x >= trackLeft - 18f)
        {
            Nudge(-0.05f);
            return;
        }
        if (x > trackRight + 2f && x <= trackRight + 18f)
        {
            Nudge(0.05f);
            return;
        }
        _dragging = true;
        SetFromTrackX(x);
    }

    private void Nudge(float fractionStep)
    {
        var next = Math.Clamp(_value + (_max - _min) * fractionStep, _min, _max);
        if (MathF.Abs(next - _value) <= 1e-5f) return;
        _value = next;
        QueueRedraw();
        ValueChanged?.Invoke(_value);
    }

    private void SetFromTrackX(float x)
    {
        var (left, right) = TrackBounds();
        var t = Math.Clamp((x - left) / MathF.Max(1f, right - left), 0f, 1f);
        var next = _min + (_max - _min) * t;
        if (MathF.Abs(next - _value) <= 1e-4f) return;
        _value = next;
        QueueRedraw();
        ValueChanged?.Invoke(_value);
    }

    private (float Left, float Right) TrackBounds()
    {
        var w = (float)Size.X;
        var left = MathF.Min(92f, w * 0.34f);
        var right = MathF.Max(left + 40f, w - 54f);
        return (left, right);
    }

    public override void _Draw()
    {
        var p = _palette.Palette;
        var w = (float)Size.X;
        var h = (float)Size.Y;
        var cy = h * 0.5f;
        var (left, right) = TrackBounds();
        var font = ActiveFont();

        DrawString(font, new Vector2(0f, cy + 4f), _label, HorizontalAlignment.Left, left - 18f, 12, p.Bright);

        DrawColoredPolygon(new[]
        {
            new Vector2(left - 13f, cy),
            new Vector2(left - 7f, cy - 3.5f),
            new Vector2(left - 7f, cy + 3.5f),
        }, p.Mid);
        DrawColoredPolygon(new[]
        {
            new Vector2(right + 13f, cy),
            new Vector2(right + 7f, cy - 3.5f),
            new Vector2(right + 7f, cy + 3.5f),
        }, p.Mid);

        DrawLine(new Vector2(left, cy), new Vector2(right, cy), p.Muted, 1.5f, true);

        var t = (_value - _min) / (_max - _min);
        var thumbX = left + (right - left) * Math.Clamp(t, 0f, 1f);
        var zeroT = _min < 0f && _max > 0f ? (0f - _min) / (_max - _min) : 0f;
        var originX = left + (right - left) * zeroT;
        DrawLine(new Vector2(originX, cy), new Vector2(thumbX, cy), p.Bright, 2.0f, true);
        DrawRect(new Rect2(thumbX - 1.5f, cy - 6f, 3f, 12f), p.Bright, true);

        var readout = _asPercent
            ? string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(_value * 100f):0}%")
            : string.Create(CultureInfo.InvariantCulture, $"{_value:+0.00;-0.00;0.00}");
        DrawString(font, new Vector2(right + 18f, cy + 4f), readout, HorizontalAlignment.Right, MathF.Max(28f, w - right - 18f), 11, p.Mid);
    }
}

internal sealed partial class BodyTriangleControl : Control
{
    private readonly ICharacterCreatorPanelHost _palette;
    private BodyWeights _weights = BodyWeights.Balanced;
    private bool _dragging;

    public event Action<BodyWeights>? WeightsChanged;

    public BodyTriangleControl(ICharacterCreatorPanelHost palette)
    {
        _palette = palette;
    }

    public BodyWeights Weights
    {
        get => _weights;
        set
        {
            _weights = BodyTriangleMath.Normalize(value.Thin, value.Muscular, value.Large);
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } down)
        {
            _dragging = true;
            UpdateFromPoint(down.Position);
            AcceptEvent();
        }
        else if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } && _dragging)
        {
            _dragging = false;
            AcceptEvent();
        }
        else if (input is InputEventMouseMotion motion && _dragging)
        {
            UpdateFromPoint(motion.Position);
            AcceptEvent();
        }
    }

    public override void _Draw()
    {
        var p = _palette.Palette;
        var (thin, muscular, large) = Vertices();

        DrawColoredPolygon(new[] { thin, muscular, large }, p.TriangleFill);

        var (hx, hy) = BodyTriangleMath.ToPoint(
            _weights,
            (float)thin.X,
            (float)thin.Y,
            (float)muscular.X,
            (float)muscular.Y,
            (float)large.X,
            (float)large.Y);
        var handle = new Vector2(hx, hy);

        DrawLine(thin, handle, p.Hairline, 1.0f, true);
        DrawLine(muscular, handle, p.Hairline, 1.0f, true);
        DrawLine(large, handle, p.Hairline, 1.0f, true);

        var loop = new[] { thin, muscular, large, thin };
        DrawPolyline(loop, p.Glow, 4.5f, true);
        DrawPolyline(loop, p.Bright, 1.8f, true);

        var leftMid = (thin + muscular) * 0.5f + new Vector2(-18f, 0f);
        var rightMid = (large + muscular) * 0.5f + new Vector2(18f, 0f);
        var bottomMid = (thin + large) * 0.5f + new Vector2(0f, 18f);
        DrawCrosshair(leftMid, 4.5f, p.Bright);
        DrawCrosshair(rightMid, 4.5f, p.Bright);
        DrawCrosshair(bottomMid, 4.5f, p.Bright);

        DrawCircle(handle, 12f, p.Glow);
        DrawArc(handle, 7.5f, 0f, MathF.Tau, 24, p.Bright, 1.8f, true);
        DrawCircle(handle, 3.8f, p.Bright);

        var font = ActiveFont();
        DrawShadowedString(font, muscular + new Vector2(-34f, -12f), "MUSCULAR", 12, p);
        DrawShadowedString(font, thin + new Vector2(-8f, 18f), "THIN", 12, p);
        DrawShadowedString(font, large + new Vector2(-36f, 18f), "LARGE", 12, p);
    }

    private void DrawShadowedString(Font font, Vector2 pos, string text, int size, DiegeticPalette p)
    {
        DrawString(font, pos + new Vector2(1f, 2f), text, HorizontalAlignment.Left, -1, size, p.Shadow);
        DrawString(font, pos, text, HorizontalAlignment.Left, -1, size, p.Bright);
    }

    private void DrawCrosshair(Vector2 pt, float r, Color color)
    {
        DrawLine(pt + new Vector2(-r, 0f), pt + new Vector2(r, 0f), color, 1.3f, true);
        DrawLine(pt + new Vector2(0f, -r), pt + new Vector2(0f, r), color, 1.3f, true);
    }

    private void UpdateFromPoint(Vector2 pos)
    {
        var (thin, muscular, large) = Vertices();
        var next = BodyTriangleMath.FromPoint(
            (float)pos.X,
            (float)pos.Y,
            (float)thin.X,
            (float)thin.Y,
            (float)muscular.X,
            (float)muscular.Y,
            (float)large.X,
            (float)large.Y);
        _weights = next;
        QueueRedraw();
        WeightsChanged?.Invoke(next);
    }

    private (Vector2 Thin, Vector2 Muscular, Vector2 Large) Vertices()
    {
        var w = MathF.Max(140f, (float)Size.X);
        var h = MathF.Max(140f, (float)Size.Y);
        const float padX = 32f;
        const float padTop = 28f;
        const float padBottom = 28f;
        var availW = w - padX * 2f;
        var availH = h - padTop - padBottom;
        var side = MathF.Min(availW, availH / 0.8660254f);
        var triH = side * 0.8660254f;
        var cx = w * 0.5f;
        var topY = padTop + (availH - triH) * 0.5f;
        var baseY = topY + triH;
        var muscular = new Vector2(cx, topY);
        var thin = new Vector2(cx - side * 0.5f, baseY);
        var large = new Vector2(cx + side * 0.5f, baseY);
        return (thin, muscular, large);
    }
}
