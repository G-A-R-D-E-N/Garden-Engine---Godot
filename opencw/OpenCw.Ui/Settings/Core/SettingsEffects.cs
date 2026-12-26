namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;

public enum WindowModeKind
{
    Windowed,
    Borderless,
    Fullscreen,
}

public enum ShadowLevel
{
    Off,
    Low,
    Medium,
    High,
}

public enum AmbientOcclusionLevel
{
    Auto,
    Off,
    Low,
    Medium,
    High,
}

public enum GlobalIlluminationLevel
{
    Auto,
    Off,
    Ssgi,
    Ddgi,
    High,
}

public abstract record SettingEffect;

public sealed record SetWindowMode(WindowModeKind Mode) : SettingEffect;

public sealed record SetVSync(bool Enabled) : SettingEffect;

public sealed record SetFpsLimit(int Fps) : SettingEffect;

public sealed record SetRenderScale(double Scale) : SettingEffect;

public sealed record SetUiScale(double Scale) : SettingEffect;

public sealed record SetMeshDetail(double LodThreshold) : SettingEffect;

public sealed record SetViewDistance(double Fraction) : SettingEffect;

public sealed record SetWorkshopWireThickness(double Units) : SettingEffect;

public sealed record SetWorkshopWireSlack(double Fraction) : SettingEffect;

public sealed record SetWorkshopPowerOverload(bool On) : SettingEffect;

public sealed record SetShadowQuality(ShadowLevel Level) : SettingEffect;

public sealed record SetAmbientOcclusion(AmbientOcclusionLevel Level) : SettingEffect;

public sealed record SetGlobalIllumination(GlobalIlluminationLevel Level) : SettingEffect;

public sealed record SetMsaa(int Samples) : SettingEffect;

public sealed record SetMasterVolume(double Linear) : SettingEffect;

public sealed record SetBusVolume(string Bus, double Linear) : SettingEffect;

public sealed record SetMuteWhenUnfocused(bool Enabled) : SettingEffect;

public sealed record SetMouseSensitivity(double Scale) : SettingEffect;

public sealed record SetInvertY(bool Enabled) : SettingEffect;

public sealed record SetStickDeadzone(double Scale) : SettingEffect;

public sealed record SetVibration(bool Enabled) : SettingEffect;

public sealed record SetDifficulty(string Level) : SettingEffect;

public sealed record SetAutosave(bool Enabled) : SettingEffect;

public sealed record SetAutosaveInterval(int Minutes) : SettingEffect;

public sealed record SetSaveOnRest(bool Enabled) : SettingEffect;

public sealed record SetSaveOnWait(bool Enabled) : SettingEffect;

public sealed record SetSaveOnTravel(bool Enabled) : SettingEffect;

public sealed record SetSaveOnPipBoy(bool Enabled) : SettingEffect;

public sealed record SetSaveOnCellTransition(bool Enabled) : SettingEffect;

public sealed record SetTutorialHints(bool Enabled) : SettingEffect;

public sealed record SetSubtitles(bool Enabled) : SettingEffect;
public sealed record SetFullReplies(bool Enabled) : SettingEffect;

public sealed record SetSubtitleSize(string Size) : SettingEffect;

public sealed record SetHudScale(double Scale) : SettingEffect;

public sealed record SetColourBlindPalette(bool Enabled) : SettingEffect;

public sealed record SetReduceMotion(bool Enabled) : SettingEffect;


public sealed record SetStoredOption(string Id, SettingValue Value) : SettingEffect;

public static class SettingsEffects
{
    public const string MasterBus = "Master";
    public const string MusicBus = "Music";
    public const string EffectsBus = "Effects";
    public const string VoiceBus = "Voice";
    public const double SilenceDb = -80;
    public const double MouseSensitivityBaseline = 50;
    public const double StickDeadzoneBaseline = 10;
    public const int MsaaOnSamples = 4;
    public const double ReducedMotionFlashFactor = 0.35;

    private static readonly IReadOnlyList<SettingEffect> None = Array.Empty<SettingEffect>();

    private static readonly Dictionary<string, Func<SettingValue, SettingEffect?>> EffectById = new(StringComparer.Ordinal)
    {
        ["display.mode"] = static value => Choice(value, WindowMode),
        ["display.render_scale"] = static value => Slider(value, v => new SetRenderScale(Math.Clamp(v / 100, 0.25, 1))),
        ["display.vsync"] = static value => Toggle(value, on => new SetVSync(on)),
        ["display.fps_limit"] = static value => Choice(value, FpsLimit),
        ["display.ui_scale"] = static value => Slider(value, v => new SetUiScale(Math.Clamp(v, 0.5, 2))),
        ["graphics.quality"] = static value => Choice(value, MeshDetail),
        ["graphics.view_distance"] = static value => Slider(value, v => new SetViewDistance(Percent(v))),
        ["graphics.workshop_wire_thickness"] = static value => Slider(value, v => new SetWorkshopWireThickness(v)),
        ["graphics.workshop_wire_slack"] = static value => Slider(value, v => new SetWorkshopWireSlack(v)),
        ["graphics.shadows"] = static value => Choice(value, Shadows),
        ["graphics.ambient_occlusion"] = static value => Choice(value, AmbientOcclusion),
        ["graphics.global_illumination"] = static value => Choice(value, GlobalIllumination),
        ["graphics.anti_aliasing"] = static value => Toggle(value, on => new SetMsaa(on ? MsaaOnSamples : 0)),
        ["audio.master"] = static value => Slider(value, v => new SetMasterVolume(Percent(v))),
        ["audio.music"] = static value => Slider(value, v => new SetBusVolume(MusicBus, Percent(v))),
        ["audio.effects"] = static value => Slider(value, v => new SetBusVolume(EffectsBus, Percent(v))),
        ["audio.voice"] = static value => Slider(value, v => new SetBusVolume(VoiceBus, Percent(v))),
        ["audio.mute_unfocused"] = static value => Toggle(value, on => new SetMuteWhenUnfocused(on)),
        ["controls.mouse_sensitivity"] = static value => Slider(value, v => new SetMouseSensitivity(Math.Clamp(v, 1, 100) / MouseSensitivityBaseline)),
        ["controls.invert_y"] = static value => Toggle(value, on => new SetInvertY(on)),
        ["controls.stick_deadzone"] = static value => Slider(value, v => new SetStickDeadzone(Math.Clamp(v, 0, 40) / StickDeadzoneBaseline)),
        ["controls.vibration"] = static value => Toggle(value, on => new SetVibration(on)),
        ["gameplay.difficulty"] = static value => Choice(value, level => new SetDifficulty(level)),
        ["gameplay.autosave"] = static value => Toggle(value, on => new SetAutosave(on)),
        ["gameplay.autosave_interval"] = static value => Choice(value, Interval),
        ["gameplay.hints"] = static value => Toggle(value, on => new SetTutorialHints(on)),
        ["gameplay.workshop_power_overload"] = static value => Toggle(value, on => new SetWorkshopPowerOverload(on)),
        ["gameplay.save_on_rest"] = static value => Toggle(value, on => new SetSaveOnRest(on)),
        ["gameplay.save_on_wait"] = static value => Toggle(value, on => new SetSaveOnWait(on)),
        ["gameplay.save_on_travel"] = static value => Toggle(value, on => new SetSaveOnTravel(on)),
        ["gameplay.save_on_pipboy"] = static value => Toggle(value, on => new SetSaveOnPipBoy(on)),
        ["gameplay.save_on_cell_transition"] = static value => Toggle(value, on => new SetSaveOnCellTransition(on)),
        ["access.subtitles"] = static value => Toggle(value, on => new SetSubtitles(on)),
        ["access.full_replies"] = static value => Toggle(value, on => new SetFullReplies(on)),
        ["access.subtitle_size"] = static value => Choice(value, size => new SetSubtitleSize(size)),
        ["access.text_scale"] = static value => Slider(value, v => new SetHudScale(Math.Clamp(v, 0.8, 1.6))),
        ["access.high_contrast"] = static value => Toggle(value, on => new SetColourBlindPalette(on)),
        ["access.reduce_motion"] = static value => Toggle(value, on => new SetReduceMotion(on)),
    };

    public static readonly IReadOnlySet<string> StoredIds = new HashSet<string>(StringComparer.Ordinal)
    {
        "controls.raw_mouse_input", "controls.mouse_xy_ratio",
        "gameplay.controller", "gameplay.companion_enabled",
        "gameplay.place_everywhere", "gameplay.place_everywhere_outside_area", "gameplay.wheel_menu", "gameplay.classic_holstered_weapons", "gameplay.simple_offence_suppression",
        "gameplay.unpaused_menus", "gameplay.survival_allow_saves", "gameplay.survival_allow_fast_travel", "gameplay.survival_allow_console",
        "display.actor_fade", "display.item_fade", "display.object_fade", "display.grass_fade", "display.crosshair",
        "display.dialogue_camera", "display.general_subtitles", "display.floating_markers", "display.active_effects",
        "display.hud_opacity", "display.hud_color_r", "display.hud_color_g", "display.hud_color_b",
        "display.pipboy_color_r", "display.pipboy_color_g", "display.pipboy_color_b",
    };

    public static IReadOnlyList<SettingEffect> Map(string id, SettingValue value)
    {
        var effect = id is null ? null
            : EffectById.TryGetValue(id, out var make) ? make(value)
            : StoredIds.Contains(id) && value.Kind != SettingKind.Keybinding ? new SetStoredOption(id, value)
            : null;
        return effect is null ? None : new[] { effect };
    }

    private static readonly HashSet<string> AlwaysAtStartup = new(StringComparer.Ordinal)
    {
        "audio.music", "audio.effects", "audio.voice", "audio.mute_unfocused",
    };

    public static IReadOnlyList<string> StartupIds(IEnumerable<SettingDef> defs, Func<string, SettingValue> applied)
    {
        var ids = new List<string>();
        foreach (var def in defs)
            if (AlwaysAtStartup.Contains(def.Id) || applied(def.Id) != def.Default) ids.Add(def.Id);
        return ids;
    }

    public static double LinearToDb(double linear) =>
        double.IsFinite(linear) && linear > 0 ? Math.Max(SilenceDb, 20 * Math.Log10(linear)) : SilenceDb;

    public static double PitchSign(bool invertY) => invertY ? -1 : 1;

    public static double FlashAlphaScale(bool reduceMotion) => reduceMotion ? ReducedMotionFlashFactor : 1;

    public static double SubtitleSizeFactor(string? size) => size switch
    {
        "small" => 0.8,
        "large" => 1.35,
        _ => 1,
    };

    private static double Percent(double value) => Math.Clamp(value / 100, 0, 1);

    private static SettingEffect? Toggle(SettingValue value, Func<bool, SettingEffect> make) =>
        value.Kind == SettingKind.Toggle ? make(value.Flag) : null;

    private static SettingEffect? Slider(SettingValue value, Func<double, SettingEffect> make) =>
        value.Kind == SettingKind.Slider && double.IsFinite(value.Number) ? make(value.Number) : null;

    private static SettingEffect? Choice(SettingValue value, Func<string, SettingEffect?> make) =>
        value.Kind == SettingKind.Choice && !string.IsNullOrEmpty(value.Text) ? make(value.Text) : null;

    private static SettingEffect? WindowMode(string choice) => choice switch
    {
        "windowed" => new SetWindowMode(WindowModeKind.Windowed),
        "borderless" => new SetWindowMode(WindowModeKind.Borderless),
        "fullscreen" => new SetWindowMode(WindowModeKind.Fullscreen),
        _ => null,
    };

    private static SettingEffect? FpsLimit(string choice) =>
        int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out var fps) ? new SetFpsLimit(fps) : null;

    private static SettingEffect? Interval(string choice) =>
        choice == "off" ? new SetAutosaveInterval(0) :
        int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes > 0
            ? new SetAutosaveInterval(minutes)
            : null;

    private static SettingEffect? MeshDetail(string choice) => choice switch
    {
        "low" => new SetMeshDetail(4),
        "medium" => new SetMeshDetail(2),
        "high" => new SetMeshDetail(1),
        "ultra" => new SetMeshDetail(0.5),
        _ => null,
    };

    private static SettingEffect? Shadows(string choice) => choice switch
    {
        "off" => new SetShadowQuality(ShadowLevel.Off),
        "low" => new SetShadowQuality(ShadowLevel.Low),
        "medium" => new SetShadowQuality(ShadowLevel.Medium),
        "high" => new SetShadowQuality(ShadowLevel.High),
        _ => null,
    };

    private static SettingEffect? AmbientOcclusion(string choice) => choice switch
    {
        "auto" => new SetAmbientOcclusion(AmbientOcclusionLevel.Auto),
        "off" => new SetAmbientOcclusion(AmbientOcclusionLevel.Off),
        "low" => new SetAmbientOcclusion(AmbientOcclusionLevel.Low),
        "medium" => new SetAmbientOcclusion(AmbientOcclusionLevel.Medium),
        "high" => new SetAmbientOcclusion(AmbientOcclusionLevel.High),
        _ => null,
    };

    private static SettingEffect? GlobalIllumination(string choice) => choice switch
    {
        "auto" => new SetGlobalIllumination(GlobalIlluminationLevel.Auto),
        "off" => new SetGlobalIllumination(GlobalIlluminationLevel.Off),
        "ssgi" => new SetGlobalIllumination(GlobalIlluminationLevel.Ssgi),
        "ddgi" => new SetGlobalIllumination(GlobalIlluminationLevel.Ddgi),
        "high" => new SetGlobalIllumination(GlobalIlluminationLevel.High),
        _ => null,
    };
}
}
