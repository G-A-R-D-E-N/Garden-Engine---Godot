namespace OpenCommonwealth.Services.Ui.Hud
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Layout;

public static class HudSlots
{
    public const string Menu = "hud";

    private static readonly Dictionary<HudElement, string> Keys = new()
    {
        [HudElement.Health] = "health",
        [HudElement.ActionPoints] = "ap",
        [HudElement.Ammo] = "ammo",
        [HudElement.Compass] = "compass",
        [HudElement.Crosshair] = "crosshair",
        [HudElement.Objective] = "objective",
        [HudElement.Interaction] = "interaction",
        [HudElement.Toasts] = "toasts",
        [HudElement.Subtitles] = "subtitles",
    };

    public static string Key(HudElement element) => Keys.TryGetValue(element, out var key)
        ? key
        : throw new ArgumentOutOfRangeException(nameof(element));
}

public static class HudLayouts
{
    public static MenuLayout Default { get; } = Build();

    private static MenuLayout Build()
    {
        var rows = new List<LayoutRow>
        {
            Slot(HudElement.Compass, 440, 16, 400, 44),
            Slot(HudElement.Objective, 40, 24, 340, 64),
            Slot(HudElement.Toasts, 880, 24, 360, 200),
            Slot(HudElement.Crosshair, 624, 344, 32, 32),
            Slot(HudElement.Interaction, 480, 440, 320, 56),
            Slot(HudElement.Subtitles, 240, 568, 800, 80),
            Slot(HudElement.Health, 40, 664, 280, 20),
            Slot(HudElement.ActionPoints, 960, 664, 280, 20),
            Slot(HudElement.Ammo, 1080, 624, 160, 32),
        };
        return new MenuLayout(HudSlots.Menu, DefaultLayouts.State, DefaultLayouts.StageWidth, DefaultLayouts.StageHeight, [], rows);
    }

    private static LayoutRow Slot(HudElement element, double x, double y, double width, double height) =>
        new(HudSlots.Key(element), LayoutRowKind.Shape, 0, true, new LayoutRect(x, y, width, height), null);
}
}

namespace OpenCommonwealth.Services.Ui.Hud
{
using System;

public enum HudPaletteKind
{
    Standard,
    ColourBlindSafe,
}

public sealed record HudPalette(
    uint Text,
    uint Accent,
    uint Good,
    uint Warning,
    uint Critical,
    uint Hostile,
    uint Friendly,
    uint Panel,
    uint PanelEdge,
    uint Track)
{
    public const double LowFraction = 0.5;
    public const double CriticalFraction = 0.25;

    public static HudPalette Standard { get; } = new(
        Text: 0xE8F4EEFF,
        Accent: 0x5FD7A6FF,
        Good: 0x5FD7A6FF,
        Warning: 0xF2C14EFF,
        Critical: 0xE5533DFF,
        Hostile: 0xE5533DFF,
        Friendly: 0x5FD7A6FF,
        Panel: 0x0B1411B8,
        PanelEdge: 0x5FD7A680,
        Track: 0xFFFFFF26);

    public static HudPalette ColourBlindSafe { get; } = new(
        Text: 0xFFFFFFFF,
        Accent: 0x56B4E9FF,
        Good: 0x56B4E9FF,
        Warning: 0xF0E442FF,
        Critical: 0xD55E00FF,
        Hostile: 0xD55E00FF,
        Friendly: 0x56B4E9FF,
        Panel: 0x0B1411D0,
        PanelEdge: 0xFFFFFFA0,
        Track: 0xFFFFFF30);

    public static HudPalette For(HudPaletteKind kind) =>
        kind == HudPaletteKind.ColourBlindSafe ? ColourBlindSafe : Standard;

    public uint ForFraction(double fraction)
    {
        if (!(fraction > CriticalFraction)) return Critical;
        return fraction > LowFraction ? Good : Warning;
    }

    public static double Luminance(uint rgba)
    {
        static double Channel(uint value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel((rgba >> 24) & 0xFF) + 0.7152 * Channel((rgba >> 16) & 0xFF) + 0.0722 * Channel((rgba >> 8) & 0xFF);
    }

    public static double Contrast(uint a, uint b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Hud
{
using System;
using OpenCommonwealth.Services.Ui.Layout;

public readonly record struct HudPlaced(LayoutRect Rect, double Scale);

public static class HudPlacement
{
    public static HudPlaced Place(
        LayoutRect slot,
        double stageWidth,
        double stageHeight,
        LayoutRect area,
        double safeMargin,
        double userScale,
        HudElementPlacement user)
    {
        double fit = Math.Min(area.Width / stageWidth, area.Height / stageHeight);
        double scale = fit * userScale;
        double margin = Math.Min(safeMargin * fit, Math.Min(area.Width, area.Height) / 2);
        var safe = new LayoutRect(area.X + margin, area.Y + margin, area.Width - 2 * margin, area.Height - 2 * margin);
        double width = slot.Width * scale;
        double height = slot.Height * scale;

        HudAlign horizontal = user.Anchor is { } a ? HudAnchors.Horizontal(a) : Classify(slot.X + slot.Width / 2, stageWidth);
        HudAlign vertical = user.Anchor is { } b ? HudAnchors.Vertical(b) : Classify(slot.Y + slot.Height / 2, stageHeight);
        bool anchored = user.Anchor.HasValue;

        double x = Axis(horizontal, safe.X, safe.Width, width, anchored ? 0 : Distance(horizontal, slot.X, slot.Width, stageWidth) * fit)
            + user.OffsetX * fit;
        double y = Axis(vertical, safe.Y, safe.Height, height, anchored ? 0 : Distance(vertical, slot.Y, slot.Height, stageHeight) * fit)
            + user.OffsetY * fit;

        x = Math.Clamp(x, safe.X, Math.Max(safe.X, safe.X + safe.Width - width));
        y = Math.Clamp(y, safe.Y, Math.Max(safe.Y, safe.Y + safe.Height - height));
        return new HudPlaced(new LayoutRect(x, y, width, height), scale);
    }

    private static HudAlign Classify(double centre, double stageSize) =>
        centre < stageSize / 3 ? HudAlign.Start : centre > stageSize * 2 / 3 ? HudAlign.End : HudAlign.Middle;

    private static double Distance(HudAlign align, double start, double size, double stageSize) => align switch
    {
        HudAlign.Start => start,
        HudAlign.End => stageSize - (start + size),
        _ => start + size / 2 - stageSize / 2,
    };

    private static double Axis(HudAlign align, double safeStart, double safeSize, double size, double distance) => align switch
    {
        HudAlign.Start => safeStart + distance,
        HudAlign.End => safeStart + safeSize - distance - size,
        _ => safeStart + safeSize / 2 + distance - size / 2,
    };
}
}

namespace OpenCommonwealth.Services.Ui.Hud
{
using System;
using System.Collections.Generic;

public enum HudElement
{
    Health,
    ActionPoints,
    Ammo,
    Compass,
    Crosshair,
    Objective,
    Interaction,
    Toasts,
    Subtitles,
}

public enum HudAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    Center,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
}

public enum HudAlign
{
    Start,
    Middle,
    End,
}

public static class HudAnchors
{
    public static HudAlign Horizontal(HudAnchor anchor) => ((int)anchor % 3) switch
    {
        0 => HudAlign.Start,
        1 => HudAlign.Middle,
        _ => HudAlign.End,
    };

    public static HudAlign Vertical(HudAnchor anchor) => ((int)anchor / 3) switch
    {
        0 => HudAlign.Start,
        1 => HudAlign.Middle,
        _ => HudAlign.End,
    };
}

public readonly record struct HudElementPlacement(HudAnchor? Anchor, double OffsetX, double OffsetY);

public sealed class HudSettings
{
    public const double MinScale = 0.5;
    public const double MaxScale = 2.0;
    public const double MaxSafeMargin = 120;
    public const double MaxOffset = 1280;

    private readonly HashSet<HudElement> _hidden = new();
    private readonly Dictionary<HudElement, HudElementPlacement> _placement = new();
    private double _scale = 1;
    private double _safeMargin;
    private HudPaletteKind _palette = HudPaletteKind.Standard;
    private HudColor _tint = HudColor.Default;
    private HudColor _baselineTint = HudColor.Default;

    public int Version { get; private set; }

    public bool FullReplies { get; set; }

    public bool TutorialHints { get; set; } = true;

    public bool FloatingMarkers { get; set; } = true;

    public string ActiveEffects { get; set; } = "all";

    public bool ShowsEffect(bool harmful) => ActiveEffects != "off" && (harmful || ActiveEffects != "detrimental");

    public bool GeneralSubtitles { get; set; } = true;

    public bool DialogueSubtitles { get; set; } = true;

    public double Scale
    {
        get => _scale;
        set => Apply(ref _scale, Math.Clamp(value, MinScale, MaxScale), value);
    }

    public double SafeMargin
    {
        get => _safeMargin;
        set => Apply(ref _safeMargin, Math.Clamp(value, 0, MaxSafeMargin), value);
    }

    public HudPaletteKind Palette
    {
        get => _palette;
        set
        {
            if (_palette == value) return;
            _palette = value;
            Version++;
        }
    }

    public HudColor Tint
    {
        get => _tint;
        set
        {
            if (!double.IsFinite(value.R) || !double.IsFinite(value.G) || !double.IsFinite(value.B)) return;
            var clamped = new HudColor(Math.Clamp(value.R, HudColor.Min, HudColor.Max), Math.Clamp(value.G, HudColor.Min, HudColor.Max), Math.Clamp(value.B, HudColor.Min, HudColor.Max));
            if (clamped == _tint) return;
            _tint = clamped;
            Version++;
        }
    }

    public HudColor BaselineTint
    {
        get => _baselineTint;
        set
        {
            if (!double.IsFinite(value.R) || !double.IsFinite(value.G) || !double.IsFinite(value.B)) return;
            _baselineTint = new HudColor(Math.Clamp(value.R, HudColor.Min, HudColor.Max), Math.Clamp(value.G, HudColor.Min, HudColor.Max), Math.Clamp(value.B, HudColor.Min, HudColor.Max));
            Tint = _baselineTint;
        }
    }

    public bool IsEnabled(HudElement element) => !_hidden.Contains(element);

    public void SetEnabled(HudElement element, bool enabled)
    {
        if (enabled ? _hidden.Remove(element) : _hidden.Add(element)) Version++;
    }

    public HudElementPlacement PlacementOf(HudElement element) =>
        _placement.TryGetValue(element, out var placement) ? placement : default;

    public void SetOffset(HudElement element, double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        var current = PlacementOf(element);
        Store(element, current with { OffsetX = Math.Clamp(x, -MaxOffset, MaxOffset), OffsetY = Math.Clamp(y, -MaxOffset, MaxOffset) });
    }

    public void SetAnchor(HudElement element, HudAnchor? anchor) =>
        Store(element, PlacementOf(element) with { Anchor = anchor });

    public void ResetPlacement(HudElement element)
    {
        if (_placement.Remove(element)) Version++;
    }

    public void ResetAll()
    {
        _hidden.Clear();
        _placement.Clear();
        _scale = 1;
        _safeMargin = 0;
        _palette = HudPaletteKind.Standard;
        _tint = _baselineTint;
        Version++;
    }

    private void Store(HudElement element, HudElementPlacement placement)
    {
        if (placement == PlacementOf(element)) return;
        if (placement == default) _placement.Remove(element);
        else _placement[element] = placement;
        Version++;
    }

    private void Apply(ref double field, double clamped, double requested)
    {
        if (!double.IsFinite(requested) || field == clamped) return;
        field = clamped;
        Version++;
    }
}
}
