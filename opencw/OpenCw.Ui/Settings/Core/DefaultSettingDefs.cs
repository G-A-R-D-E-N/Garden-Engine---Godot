namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System.Collections.Generic;

public static class DefaultSettingDefs
{
    private static SettingChoice C(string id, string label) => new(id, label);

    private static SettingDef Fraction(string id, string label, double value) =>
        SettingDef.Slider(id, SettingCategory.Display, label, value, 0, 1, 0);

    public static IReadOnlyList<SettingDef> All { get; } = new[]
    {
        SettingDef.Choice("display.mode", SettingCategory.Display, "Window mode", "borderless",
            C("windowed", "Windowed"), C("borderless", "Borderless"), C("fullscreen", "Fullscreen")) with
        {
            Risky = true,
            Keywords = "screen fullscreen window",
        },
        SettingDef.Slider("display.render_scale", SettingCategory.Display, "Resolution scale", 100, 50, 100, 5) with
        {
            Risky = true,
            Keywords = "resolution scaling",
        },
        SettingDef.Toggle("display.vsync", SettingCategory.Display, "Vertical sync", true) with { Keywords = "vsync tearing" },
        SettingDef.Choice("display.fps_limit", SettingCategory.Display, "Frame rate limit", "60",
            C("30", "30"), C("60", "60"), C("120", "120"), C("0", "Unlimited")) with { Keywords = "fps framerate" },
        SettingDef.Slider("display.ui_scale", SettingCategory.Display, "Interface scale", 1, 0.75, 1.5, 0.05) with { Keywords = "hud size" },

        SettingDef.Choice("graphics.quality", SettingCategory.Graphics, "Quality preset", "high",
            C("low", "Low"), C("medium", "Medium"), C("high", "High"), C("ultra", "Ultra")) with { Keywords = "detail performance" },
        SettingDef.Slider("graphics.view_distance", SettingCategory.Graphics, "View distance", 70, 10, 100, 5) with { Keywords = "draw distance" },
        SettingDef.Choice("graphics.shadows", SettingCategory.Graphics, "Shadow quality", "medium",
            C("off", "Off"), C("low", "Low"), C("medium", "Medium"), C("high", "High")),
        SettingDef.Choice("graphics.ambient_occlusion", SettingCategory.Graphics, "Ambient occlusion", "auto",
            C("auto", "Auto (GTAO)"), C("off", "Off"), C("low", "GTAO Low"), C("medium", "GTAO Medium"), C("high", "GTAO High")) with
        {
            Keywords = "ao gtao ssao occlusion",
        },
        SettingDef.Choice("graphics.global_illumination", SettingCategory.Graphics, "Global illumination", "auto",
            C("auto", "Auto"), C("off", "Off"), C("ssgi", "SSGI"), C("ddgi", "SSGI + DDGI"), C("high", "SSGI + DDGI + Surfels")) with
        {
            Keywords = "gi ssgi ddgi sdfgi bounce lighting",
        },
        SettingDef.Toggle("graphics.anti_aliasing", SettingCategory.Graphics, "Anti-aliasing", true) with { Keywords = "smoothing edges" },
        SettingDef.Slider("graphics.workshop_wire_thickness", SettingCategory.Graphics, "Workshop wire thickness", 2.264, 0.4, 10, 0.001) with { Keywords = "power cable settlement" },
        SettingDef.Slider("graphics.workshop_wire_slack", SettingCategory.Graphics, "Workshop wire slack", 0.19, 0, 1.2, 0.01) with { Keywords = "power cable sag settlement" },

        SettingDef.Slider("audio.master", SettingCategory.Audio, "Master volume", 80, 0, 100, 1) with { Keywords = "sound loudness" },
        SettingDef.Slider("audio.music", SettingCategory.Audio, "Music volume", 70, 0, 100, 1),
        SettingDef.Slider("audio.effects", SettingCategory.Audio, "Effects volume", 80, 0, 100, 1) with { Keywords = "sfx" },
        SettingDef.Slider("audio.voice", SettingCategory.Audio, "Voice volume", 90, 0, 100, 1) with { Keywords = "dialogue speech" },
        SettingDef.Toggle("audio.mute_unfocused", SettingCategory.Audio, "Mute when unfocused", true) with { Keywords = "background" },

        SettingDef.Slider("controls.mouse_sensitivity", SettingCategory.Controls, "Mouse sensitivity", 50, 1, 100, 1) with { Keywords = "look aim" },
        SettingDef.Toggle("controls.raw_mouse_input", SettingCategory.Controls, "Raw mouse input", true) with { Keywords = "mouse acceleration raw aim" },
        SettingDef.Slider("controls.mouse_xy_ratio", SettingCategory.Controls, "Mouse vertical ratio", 1.0, 0.5, 2.0, 0.05) with { Keywords = "mouse vertical horizontal xy sensitivity" },
        SettingDef.Toggle("controls.invert_y", SettingCategory.Controls, "Invert vertical look", false) with { Keywords = "mouse stick" },
        SettingDef.Slider("controls.stick_deadzone", SettingCategory.Controls, "Stick dead zone", 10, 0, 40, 1) with { Keywords = "controller gamepad drift" },
        SettingDef.Toggle("controls.vibration", SettingCategory.Controls, "Controller vibration", true) with { Keywords = "rumble haptic gamepad", ValueIfUnreadable = SettingValue.Toggle(false) },

        SettingDef.Choice("gameplay.difficulty", SettingCategory.Gameplay, "Difficulty", "normal",
            C("very_easy", "Very Easy"), C("easy", "Easy"), C("normal", "Normal"), C("hard", "Hard"), C("very_hard", "Very Hard"), C("survival", "Survival")),
        SettingDef.Toggle("gameplay.autosave", SettingCategory.Gameplay, "Autosave", true) with { Keywords = "save" },
        SettingDef.Choice("gameplay.autosave_interval", SettingCategory.Gameplay, "Autosave interval", "10",
            C("5", "5 minutes"), C("10", "10 minutes"), C("15", "15 minutes"), C("30", "30 minutes"),
            C("45", "45 minutes"), C("60", "60 minutes"), C("off", "Disabled")) with { Keywords = "save timer" },
        SettingDef.Toggle("gameplay.hints", SettingCategory.Gameplay, "Show tutorial hints", true),
        SettingDef.Toggle("gameplay.workshop_power_overload", SettingCategory.Gameplay, "Workshop power overload", true) with { Keywords = "settlement generator demand" },

        SettingDef.Toggle("access.subtitles", SettingCategory.Accessibility, "Subtitles", true) with { Keywords = "captions dialogue" },
        SettingDef.Toggle("access.full_replies", SettingCategory.Accessibility, "Full dialogue replies", false) with { Keywords = "wheel text line" },
        SettingDef.Choice("access.subtitle_size", SettingCategory.Accessibility, "Subtitle size", "medium",
            C("small", "Small"), C("medium", "Medium"), C("large", "Large")) with { Keywords = "captions text" },
        SettingDef.Slider("access.text_scale", SettingCategory.Accessibility, "Text size", 1, 0.8, 1.6, 0.1) with { Keywords = "font readable" },
        SettingDef.Toggle("access.high_contrast", SettingCategory.Accessibility, "High contrast", false) with { Keywords = "colour color vision" },
        SettingDef.Toggle("access.reduce_motion", SettingCategory.Accessibility, "Reduce motion", false) with { Keywords = "camera shake animation" },

        SettingDef.Toggle("gameplay.controller", SettingCategory.Gameplay, "Controller", true),
        SettingDef.Toggle("gameplay.save_on_rest", SettingCategory.Gameplay, "Save on Rest", true),
        SettingDef.Toggle("gameplay.save_on_wait", SettingCategory.Gameplay, "Save on Wait", true),
        SettingDef.Toggle("gameplay.save_on_travel", SettingCategory.Gameplay, "Save on Travel", true),
        SettingDef.Toggle("gameplay.save_on_pipboy", SettingCategory.Gameplay, "Save on Pip-Boy Travel", true),
        SettingDef.Toggle("gameplay.save_on_cell_transition", SettingCategory.Gameplay, "Save on Cell Transition", true),
        SettingDef.Toggle("gameplay.companion_enabled", SettingCategory.Gameplay, "Companion Enabled", false),
        SettingDef.Toggle("gameplay.place_everywhere", SettingCategory.Gameplay, "Place Everywhere (Workshop)", false) with { Keywords = "workshop placement unrestricted" },
        SettingDef.Toggle("gameplay.place_everywhere_outside_area", SettingCategory.Gameplay, "Place Everywhere: Outside Build Area", false) with { Keywords = "workshop area border" },
        SettingDef.Toggle("gameplay.wheel_menu", SettingCategory.Gameplay, "Radial Wheel Menu", false) with { Keywords = "favorites quick select wheel" },
        SettingDef.Toggle("gameplay.classic_holstered_weapons", SettingCategory.Gameplay, "Classic Holstered Weapons", true) with { Keywords = "holster sheathed weapon visible" },
        SettingDef.Toggle("gameplay.simple_offence_suppression", SettingCategory.Gameplay, "Suppress Accidental Friendly Fire", true) with { Keywords = "friendly fire offence ally" },
        SettingDef.Toggle("gameplay.unpaused_menus", SettingCategory.Gameplay, "Unpaused Game Menus (FallSouls)", false) with { Keywords = "fallsouls pause menu" },
        SettingDef.Toggle("gameplay.survival_allow_saves", SettingCategory.Gameplay, "Survival: Allow Manual Saves", false) with { Keywords = "survival save unlimited" },
        SettingDef.Toggle("gameplay.survival_allow_fast_travel", SettingCategory.Gameplay, "Survival: Allow Fast Travel", false) with { Keywords = "survival fast travel unlimited" },
        SettingDef.Toggle("gameplay.survival_allow_console", SettingCategory.Gameplay, "Survival: Allow Developer Console", true) with { Keywords = "survival console unlimited" },

        Fraction("display.actor_fade", "Actor Fade", 0.3077),
        Fraction("display.item_fade", "Item Fade", 0.2857),
        Fraction("display.object_fade", "Object Fade", 0.3571),
        Fraction("display.grass_fade", "Grass Fade", 0.53),
        SettingDef.Toggle("display.crosshair", SettingCategory.Display, "Crosshair", true),
        SettingDef.Toggle("display.dialogue_camera", SettingCategory.Display, "Dialogue Camera", true),
        SettingDef.Toggle("display.general_subtitles", SettingCategory.Display, "General Subtitles", true),
        SettingDef.Toggle("display.floating_markers", SettingCategory.Display, "Show Floating Markers", true),
        SettingDef.Choice("display.active_effects", SettingCategory.Display, "Show Active Effects On HUD", "all",
            C("off", "Disabled"), C("detrimental", "Detrimental"), C("all", "All")),
        Fraction("display.hud_opacity", "HUD Opacity", 1.0),
        Fraction("display.hud_color_r", "HUD Color R", 0.0706),
        Fraction("display.hud_color_g", "HUD Color G", 1.0),
        Fraction("display.hud_color_b", "HUD Color B", 0.0824),
        Fraction("display.pipboy_color_r", "Pipboy Color R", 0.08),
        Fraction("display.pipboy_color_g", "Pipboy Color G", 1.0),
        Fraction("display.pipboy_color_b", "Pipboy Color B", 0.09),
    };
}
}
