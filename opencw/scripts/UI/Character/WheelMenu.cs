using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.UI.Menus;

namespace OpenCommonwealth.UI.Character;

/// <summary>
/// Polished Fallout-styled radial quick-select Wheel Menu backed by <see cref="WheelMenuModel"/>.
/// Renders anti-aliased segmented wedges, outer compass ticks, smooth hover expansion,
/// and a double-bezeled tactical center readout using <see cref="GardenMenuTheme"/>.
/// </summary>
public sealed partial class WheelMenu : MenuView
{
    private static readonly Key[] QuickSlotKeys =
        [Key.Key1, Key.Key2, Key.Key3, Key.Key4, Key.Key5, Key.Key6, Key.Key7, Key.Key8, Key.Key9, Key.Key0, Key.Minus, Key.Equal];

    private const float InnerRadius = 112f;
    private const float OuterRadius = 246f;
    private const float HoverExpandPx = 11f;
    private const float HubRadius = 100f;
    private const float WedgeGapRadians = 0.045f;
    private const float StickDeadzone = 0.30f;
    private const float OpenAnimDuration = 0.13f;

    private readonly WheelMenuModel _model;
    private readonly float[] _hoverLerp;
    private readonly Font _font;
    private float _openProgress;
    private int _lastHovered = -1;

    public WheelMenu(WheelMenuModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _hoverLerp = new float[model.SectorCount];
        _font = ThemeDB.FallbackFont;
        FocusMode = FocusModeEnum.None;
        ProcessMode = ProcessModeEnum.Always;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public override string Id => "wheel_menu";

    public override bool IsModal => true;

    public WheelMenuModel Model => _model;

    public override void OnOpened()
    {
        base.OnOpened();
        _openProgress = 0f;
        _lastHovered = _model.SelectedSector;
        Array.Clear(_hoverLerp);
        MenuSounds.PlayEditorId(this, "UIPipBoyFavoriteMenuUp");
        QueueRedraw();
    }

    public override void OnClosed()
    {
        MenuSounds.PlayEditorId(this, "UIPipBoyFavoriteMenuDown");
        _model.Close();
        base.OnClosed();
    }

    public override bool HandleAction(MenuInputAction action)
    {
        switch (action)
        {
            case MenuInputAction.Left or MenuInputAction.Up:
                _model.Rotate(-1);
                OnHoverChanged();
                return true;
            case MenuInputAction.Right or MenuInputAction.Down:
                _model.Rotate(1);
                OnHoverChanged();
                return true;
            case MenuInputAction.Accept:
                if (_model.Confirm())
                {
                    MenuSounds.PlayEditorId(this, "UIMenuOK");
                    CloseSelf();
                    return true;
                }
                return false;
            case MenuInputAction.Back:
                CloseSelf();
                return true;
            default:
                return false;
        }
    }

    public override void _Process(double delta)
    {
        var dt = (float)Math.Clamp(delta, 0.0, 0.1);
        var dirty = false;

        if (_openProgress < 1f)
        {
            _openProgress = Math.Min(1f, _openProgress + dt / OpenAnimDuration);
            dirty = true;
        }

        for (int i = 0; i < _hoverLerp.Length; i++)
        {
            var target = i == _model.SelectedSector ? 1f : 0f;
            var next = Mathf.Lerp(_hoverLerp[i], target, Math.Min(1f, dt * 18f));
            if (Math.Abs(next - _hoverLerp[i]) > 0.002f)
            {
                _hoverLerp[i] = next;
                dirty = true;
            }
            else if (_hoverLerp[i] != target)
            {
                _hoverLerp[i] = target;
                dirty = true;
            }
        }

        var pads = Input.GetConnectedJoypads();
        if (pads.Count > 0)
        {
            var dev = pads[0];
            var rx = Input.GetJoyAxis(dev, JoyAxis.RightX);
            var ry = Input.GetJoyAxis(dev, JoyAxis.RightY);
            if (Math.Sqrt(rx * rx + ry * ry) >= StickDeadzone)
            {
                _model.SelectFromVector(rx, ry, StickDeadzone);
                if (_model.SelectedSector != _lastHovered)
                {
                    OnHoverChanged();
                    dirty = true;
                }
            }
        }

        if (dirty) QueueRedraw();
    }

    public override void _Input(InputEvent @event)
    {
        if (!IsVisibleInTree()) return;
        if (@event is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, AltPressed: false, MetaPressed: false } key)
            return;
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code is Key.F or Key.Tab or Key.Escape)
        {
            CloseSelf();
            GetViewport()?.SetInputAsHandled();
            return;
        }
        if (code is Key.E or Key.Enter or Key.KpEnter)
        {
            if (_model.Confirm())
            {
                MenuSounds.PlayEditorId(this, "UIMenuOK");
                CloseSelf();
            }
            GetViewport()?.SetInputAsHandled();
            return;
        }
        var idx = Array.IndexOf(QuickSlotKeys, code);
        if (idx >= 0 && idx < _model.SectorCount)
        {
            var angle = idx * (Math.Tau / _model.SectorCount);
            _model.SelectFromVector(Math.Sin(angle), -Math.Cos(angle), 0.0);
            if (_model.Confirm())
            {
                MenuSounds.PlayEditorId(this, "UIMenuOK");
                CloseSelf();
            }
            GetViewport()?.SetInputAsHandled();
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        var center = Size * 0.5f;
        if (@event is InputEventMouseMotion motion)
        {
            var delta = motion.Position - center;
            if (delta.Length() >= HubRadius * 0.55f)
            {
                _model.SelectFromVector(delta.X, delta.Y, 12.0);
                if (_model.SelectedSector != _lastHovered)
                    OnHoverChanged();
            }
            AcceptEvent();
            return;
        }

        if (@event is InputEventMouseButton { Pressed: true } button)
        {
            if (button.ButtonIndex == MouseButton.WheelUp)
            {
                _model.Rotate(-1);
                OnHoverChanged();
            }
            else if (button.ButtonIndex == MouseButton.WheelDown)
            {
                _model.Rotate(1);
                OnHoverChanged();
            }
            else if (button.ButtonIndex == MouseButton.Left)
            {
                if (_model.Confirm())
                {
                    MenuSounds.PlayEditorId(this, "UIMenuOK");
                    CloseSelf();
                }
            }
            else if (button.ButtonIndex == MouseButton.Right)
            {
                CloseSelf();
            }
            AcceptEvent();
        }
    }

    public override void _Draw()
    {
        var size = Size;
        if (size.X <= 1f || size.Y <= 1f) return;

        var ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        var scale = Mathf.Lerp(0.88f, 1f, ease);
        var alpha = ease;
        var center = size * 0.5f;
        var accent = GardenMenuTheme.Accent;
        var surface = GardenMenuTheme.SurfaceBase;
        var ivory = GardenMenuTheme.Ivory;
        var stone = GardenMenuTheme.Stone;

        // Subtle tactical vignette scrim behind the wheel
        DrawRect(new Rect2(Vector2.Zero, size), new Color(0.015f, 0.022f, 0.020f, 0.52f * alpha), filled: true);

        // Outer tactical compass ring & degree ticks every 15 degrees
        var compassRadius = (OuterRadius + 24f) * scale;
        DrawArc(center, compassRadius, 0f, MathF.Tau, 96, accent with { A = 0.22f * alpha }, 1.25f, antialiased: true);
        for (int deg = 0; deg < 360; deg += 15)
        {
            var rad = (deg - 90f) * (MathF.PI / 180f);
            var dir = new Vector2(MathF.Cos(rad), MathF.Sin(rad));
            var tickLen = deg % 45 == 0 ? 9f : 4.5f;
            var tickAlpha = (deg % 45 == 0 ? 0.52f : 0.24f) * alpha;
            DrawLine(center + dir * compassRadius, center + dir * (compassRadius + tickLen * scale), accent with { A = tickAlpha }, 1.25f, antialiased: true);
        }

        var count = _model.SectorCount;
        var step = MathF.Tau / count;

        for (int i = 0; i < count; i++)
        {
            var entry = _model.Sectors[i];
            var hover = _hoverLerp[i];
            var hasItem = entry is not null;
            var midAngle = -MathF.PI * 0.5f + i * step;
            var startAngle = midAngle - step * 0.5f + WedgeGapRadians * 0.5f;
            var endAngle = midAngle + step * 0.5f - WedgeGapRadians * 0.5f;

            var rIn = (InnerRadius + hover * 3f) * scale;
            var rOut = (OuterRadius + hover * HoverExpandPx) * scale;

            Color fillColor = hasItem
                ? surface.Lerp(accent, 0.10f + hover * 0.24f) with { A = (0.76f + hover * 0.18f) * alpha }
                : surface with { A = (0.34f + hover * 0.16f) * alpha };

            DrawWedge(center, rIn, rOut, startAngle, endAngle, fillColor);

            var borderColor = hasItem
                ? accent with { A = (0.36f + hover * 0.62f) * alpha }
                : accent with { A = (0.14f + hover * 0.26f) * alpha };
            DrawArc(center, rOut, startAngle, endAngle, 20, borderColor, 1.5f + hover * 1.5f, antialiased: true);
            DrawArc(center, rIn, startAngle, endAngle, 16, borderColor with { A = borderColor.A * 0.65f }, 1.2f, antialiased: true);

            // Sector centroid label, hotkey badge, stack count, equipped diamond
            var labelR = (rIn + rOut) * 0.51f;
            var pos = center + new Vector2(MathF.Cos(midAngle), MathF.Sin(midAngle)) * labelR;

            var keyTag = i < FavouritesCrossModel.KeyLabels.Count ? FavouritesCrossModel.KeyLabels[i] : (i + 1).ToString();
            DrawCenteredText(pos + new Vector2(0, -18f * scale), $"[{keyTag}]", 12, (hover > 0.3f ? accent : stone) with { A = 0.85f * alpha });

            if (entry is not null)
            {
                var shortName = Truncate(entry.Name, 14);
                var textColor = entry.Available
                    ? ivory.Lerp(accent, hover * 0.25f) with { A = alpha }
                    : GardenMenuTheme.DisabledStone with { A = alpha };
                DrawCenteredText(pos + new Vector2(0, 2f * scale), shortName, 14, textColor);

                if (entry.Count > 1)
                    DrawCenteredText(pos + new Vector2(0, 18f * scale), $"x{entry.Count}", 11, stone with { A = 0.88f * alpha });

                if (entry.Equipped)
                {
                    var badgePos = center + new Vector2(MathF.Cos(midAngle), MathF.Sin(midAngle)) * (rOut - 14f * scale);
                    DrawDiamond(badgePos, 4.5f * scale, accent with { A = alpha });
                }
            }
            else
            {
                DrawCenteredText(pos + new Vector2(0, 2f * scale), "—", 13, stone with { A = 0.35f * alpha });
            }
        }

        // Center double-bezel tactical readout hub
        var hubR = HubRadius * scale;
        DrawCircle(center, hubR, surface with { A = 0.94f * alpha });
        DrawArc(center, hubR, 0f, MathF.Tau, 64, accent with { A = 0.78f * alpha }, 2.0f, antialiased: true);
        DrawArc(center, hubR - 5f * scale, 0f, MathF.Tau, 64, accent with { A = 0.26f * alpha }, 1.0f, antialiased: true);

        // Directional pointer triangle on the hub pointing to the active sector
        if (_model.SelectedSector >= 0 && _model.SelectedSector < count)
        {
            var selAngle = -MathF.PI * 0.5f + _model.SelectedSector * step;
            var dir = new Vector2(MathF.Cos(selAngle), MathF.Sin(selAngle));
            var perp = new Vector2(-dir.Y, dir.X);
            var tip = center + dir * (hubR + 9f * scale);
            var b1 = center + dir * (hubR - 1f * scale) + perp * (6f * scale);
            var b2 = center + dir * (hubR - 1f * scale) - perp * (6f * scale);
            DrawColoredPolygon([tip, b1, b2], accent with { A = alpha });
        }

        // Center readout text
        var selected = _model.SelectedEntry;
        if (selected is not null)
        {
            DrawCenteredText(center + new Vector2(0, -18f * scale), Truncate(selected.Name.ToUpperInvariant(), 18), 15, ivory with { A = alpha });
            var sub = !string.IsNullOrWhiteSpace(selected.AmmoName)
                ? $"{selected.AmmoName}  [{selected.AmmoCount}]"
                : selected.Count > 1 ? $"QTY  {selected.Count}" : selected.Equipped ? "EQUIPPED" : "READY";
            DrawCenteredText(center + new Vector2(0, 6f * scale), sub, 12, accent with { A = 0.92f * alpha });
        }
        else
        {
            DrawCenteredText(center + new Vector2(0, -6f * scale), "QUICK WHEEL", 14, accent with { A = 0.85f * alpha });
            DrawCenteredText(center + new Vector2(0, 14f * scale), "EMPTY SLOT", 11, stone with { A = 0.65f * alpha });
        }

        // Bottom crisp control legend
        DrawCenteredText(
            center + new Vector2(0, (OuterRadius + 52f) * scale),
            "LMB / E: EQUIP    •    SCROLL / STICK: ROTATE    •    ESC / F: CLOSE",
            12,
            stone with { A = 0.82f * alpha });
    }

    private void DrawWedge(Vector2 center, float rIn, float rOut, float startAngle, float endAngle, Color color)
    {
        const int segments = 16;
        var points = new Vector2[(segments + 1) * 2];
        for (int i = 0; i <= segments; i++)
        {
            var t = i / (float)segments;
            var a = Mathf.Lerp(startAngle, endAngle, t);
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            points[i] = center + dir * rOut;
            points[points.Length - 1 - i] = center + dir * rIn;
        }
        DrawColoredPolygon(points, color);
    }

    private void DrawDiamond(Vector2 center, float radius, Color color)
    {
        DrawColoredPolygon(
        [
            center + new Vector2(0, -radius),
            center + new Vector2(radius, 0),
            center + new Vector2(0, radius),
            center + new Vector2(-radius, 0),
        ], color);
    }

    private void DrawCenteredText(Vector2 pos, string text, int fontSize, Color color)
    {
        var textSize = _font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        DrawString(_font, pos + new Vector2(-textSize.X * 0.5f, textSize.Y * 0.35f), text, HorizontalAlignment.Left, -1, fontSize, color);
    }

    private static string Truncate(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..(maxChars - 1)].TrimEnd() + "…";

    private void OnHoverChanged()
    {
        if (_model.SelectedSector != _lastHovered)
        {
            _lastHovered = _model.SelectedSector;
            MenuSounds.PlayEditorId(this, "UIMenuFocus");
        }
        QueueRedraw();
    }

    private void CloseSelf()
    {
        var host = GetParent() as MenuHost;
        if (host is not null && IsInstanceValid(host) && host.Stack.Contains(this))
            host.Stack.Remove(this);
    }
}
