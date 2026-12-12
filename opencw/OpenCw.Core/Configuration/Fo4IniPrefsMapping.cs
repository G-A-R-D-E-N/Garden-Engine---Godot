using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public static class Fo4IniPrefsMapping
{
    public const string DisplaySection = "Display";
    public const string InterfaceSection = "Interface";
    public const string AudioSection = "Audio";

    public const string FovHorizontalKey = "fFOV";
    public const string BBorderlessKey = "bBorderless";
    public const string BFullscreenKey = "bFull Screen";
    public const string IVsyncKey = "iVSync";
    public const string MasterVolumeKey = "fMasterVolume";
    public const string HudColorRKey = "iHUDColorR";
    public const string HudColorGKey = "iHUDColorG";
    public const string HudColorBKey = "iHUDColorB";

    public static Fo4IniDocument ApplyGameSettings(Fo4IniDocument document, IReadOnlyDictionary<string, double> values)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(values);
        foreach (var pair in values)
            ApplyOne(document, pair.Key, pair.Value);
        return document;
    }

    private static readonly Dictionary<string, Action<Fo4IniDocument, double>> Writers = new(StringComparer.Ordinal)
    {
        ["fov_horizontal"] = (doc, val) => doc.Set(DisplaySection, FovHorizontalKey, val),
        ["window_mode"] = (doc, val) => ApplyWindowMode(doc, (int)val),
        ["vsync"] = (doc, val) => doc.Set(DisplaySection, IVsyncKey, MapVsyncForWrite((int)Math.Round(val))),
        ["master_volume"] = (doc, val) => doc.Set(AudioSection, MasterVolumeKey, val),
        ["hud_color_r"] = (doc, val) => doc.Set(InterfaceSection, HudColorRKey, ToByte(val)),
        ["hud_color_g"] = (doc, val) => doc.Set(InterfaceSection, HudColorGKey, ToByte(val)),
        ["hud_color_b"] = (doc, val) => doc.Set(InterfaceSection, HudColorBKey, ToByte(val)),
    };

    public static void ApplyOne(Fo4IniDocument document, string id, double value)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (double.IsFinite(value) && Writers.TryGetValue(id, out var write))
            write(document, value);
    }

    public static Dictionary<string, double> ReadGameSettings(Fo4IniDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var values = new Dictionary<string, double>();
        ReadInto(document, values);
        return values;
    }

    public static void ReadInto(Fo4IniDocument document, IDictionary<string, double> values)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(values);
        if (document.TryGetDouble(DisplaySection, FovHorizontalKey, out var fov)) values["fov_horizontal"] = fov;
        if (document.TryGetBool(DisplaySection, BFullscreenKey, out var fullscreen) && fullscreen) values["window_mode"] = 2;
        else if (document.TryGetBool(DisplaySection, BBorderlessKey, out var borderless) && borderless) values["window_mode"] = 1;
        if (document.TryGetInt(DisplaySection, IVsyncKey, out var vsync)) values["vsync"] = MapVsyncForRead(vsync);
        if (document.TryGetDouble(AudioSection, MasterVolumeKey, out var volume)) values["master_volume"] = volume;
        if (document.TryGetInt(InterfaceSection, HudColorRKey, out var r)) values["hud_color_r"] = r;
        if (document.TryGetInt(InterfaceSection, HudColorGKey, out var g)) values["hud_color_g"] = g;
        if (document.TryGetInt(InterfaceSection, HudColorBKey, out var b)) values["hud_color_b"] = b;
    }

    public static bool TryGetHudColorBytes(Fo4IniDocument document, out int? r, out int? g, out int? b)
    {
        ArgumentNullException.ThrowIfNull(document);
        r = document.TryGetInt(InterfaceSection, HudColorRKey, out var rv) ? rv : null;
        g = document.TryGetInt(InterfaceSection, HudColorGKey, out var gv) ? gv : null;
        b = document.TryGetInt(InterfaceSection, HudColorBKey, out var bv) ? bv : null;
        return r is not null || g is not null || b is not null;
    }

    public static void SetHudColorBytes(Fo4IniDocument document, int r, int g, int b)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Set(InterfaceSection, HudColorRKey, r);
        document.Set(InterfaceSection, HudColorGKey, g);
        document.Set(InterfaceSection, HudColorBKey, b);
    }

    private static void ApplyWindowMode(Fo4IniDocument document, int mode)
    {
        document.Set(DisplaySection, BBorderlessKey, mode == 1);
        document.Set(DisplaySection, BFullscreenKey, mode == 2);
    }

    public static int MapVsyncForRead(int iniVsync) => iniVsync switch
    {
        0 => 0,
        1 => 1,
        2 => 2,
        3 => 3,
        _ => iniVsync > 0 ? 1 : 0,
    };

    public static int MapVsyncForWrite(int menuVsync) => menuVsync switch
    {
        0 => 0,
        1 => 1,
        2 => 2,
        3 => 3,
        _ => menuVsync > 0 ? 1 : 0,
    };

    private static int ToByte(double value) => (int)Math.Round(Math.Clamp(value, 0, 255));
}
