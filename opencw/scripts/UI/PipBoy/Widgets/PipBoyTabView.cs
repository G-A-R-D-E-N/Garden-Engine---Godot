using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public abstract partial class PipBoyTabView : Control
{
    public event Action? HintsChanged;

    public abstract PipBoyTab Tab { get; }

    public virtual IPipBoyTabSource? Source => null;

    public virtual IReadOnlyList<MenuHint> Hints => Array.Empty<MenuHint>();

    public virtual bool CapturesBack => false;

    public virtual bool Modal => false;

    public Func<PipBoyTab, string, bool>? JumpHandler { get; set; }

    public virtual bool HandleAction(MenuInputAction action) => false;

    public virtual void OnShown()
    {
    }

    public virtual void OnHidden()
    {
    }

    public virtual void Refresh()
    {
    }

    protected void RaiseHintsChanged() => HintsChanged?.Invoke();

    protected bool RequestJump(PipBoyTab tab, string key) => JumpHandler?.Invoke(tab, key) ?? false;
}

public static class PipBoyStyle
{
    public static readonly Color PanelFill = new(0.05f, 0.09f, 0.07f, 0.94f);
    public static readonly Color PanelBorder = new(0.25f, 0.6f, 0.4f, 1f);
    public static readonly Color Accent = new(0.55f, 1f, 0.7f, 1f);
    public static readonly Color Good = new(0.5f, 1f, 0.55f, 1f);
    public static readonly Color Bad = new(1f, 0.5f, 0.45f, 1f);
    public static readonly Color Muted = new(0.75f, 0.8f, 0.75f, 1f);
    public static readonly Color Text = new(0.9f, 0.95f, 0.9f, 1f);
    public static readonly Color ScreenFill = new(0.012f, 0.035f, 0.02f, 1f);
    public static readonly Color Bezel = new(0.09f, 0.1f, 0.08f, 1f);

    public static StyleBoxFlat Flat(Color fill, Color border)
    {
        var style = new StyleBoxFlat { BgColor = fill, BorderColor = border };
        style.SetBorderWidthAll(2);
        style.SetCornerRadiusAll(4);
        return style;
    }

    public static StyleBoxFlat Screen()
    {
        var style = new StyleBoxFlat { BgColor = ScreenFill, BorderColor = Bezel };
        style.SetBorderWidthAll(10);
        style.SetCornerRadiusAll(18);
        style.ShadowColor = new Color(0f, 0f, 0f, 0.7f);
        style.ShadowSize = 16;
        return style;
    }

    public static Label Line(string text, Color color, int size = 15, bool wrap = false)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeFontSizeOverride("font_size", size);
        if (wrap)
        {
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }
        else
        {
            label.ClipText = true;
        }
        return label;
    }

    public static void Clear(Node box)
    {
        foreach (var child in box.GetChildren())
        {
            box.RemoveChild(child);
            child.QueueFree();
        }
    }

    public static Color TypeColor(string type)
    {
        var hash = 17;
        foreach (var c in type)
            hash = unchecked(hash * 31 + c);
        var hue = (float)((hash & 0x7fffffff) % 360) / 360f;
        return Color.FromHsv(hue, 0.6f, 1f, 1f);
    }
}
