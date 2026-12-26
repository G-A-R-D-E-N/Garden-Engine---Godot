using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Ui.Mcm;
using OpenCommonwealth.Services.Ui.Settings;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Optional runtime hooks passed into <see cref="EngineModsBuiltins.CreateDefaultRegistry"/>
/// so built-in entries bind directly to live engine preferences and status reporters.
/// </summary>
public sealed class EngineModsRuntimeContext
{
    public EngineModsPrefStore? Prefs { get; init; }
    public SettingsModel? Settings { get; init; }
    public McmUiPrefsStore? McmPrefs { get; init; }
    public bool LegacyMcmDetected { get; init; }
    public int LoadedPluginCount { get; init; }
    public bool IncludeSharedExtensions { get; init; } = true;
}

/// <summary>
/// Populates the default Garden Engine custom feature entries backed by real settings
/// and persisted preferences.
/// </summary>
public static class EngineModsBuiltins
{
    public const string DefaultPrefsRelativePath = "engine_mods.json";

    public static string DefaultPrefsPath(string userDataRoot) =>
        Path.Combine(userDataRoot, DefaultPrefsRelativePath);

    public static EngineModRegistry CreateDefaultRegistry(EngineModsRuntimeContext? context = null)
    {
        var prefs = context?.Prefs ?? new EngineModsPrefStore();
        var settings = context?.Settings;
        var mcmPrefs = context?.McmPrefs;
        var registry = new EngineModRegistry();

        RegisterWorkshop(registry, prefs, settings);
        registry.RegisterProvider(new WorkshopQolModProvider(prefs));
        registry.RegisterProvider(new WorkshopFrameworkModProvider(prefs));
        RegisterVehicles(registry, prefs);
        RegisterF4se(registry, prefs, context?.LegacyMcmDetected ?? false);
        new F4seNativeModsProvider(prefs, settings).RegisterMods(registry);
        RegisterEngine(registry, prefs, settings);
        RegisterInstalledMods(registry, prefs, mcmPrefs, context?.LoadedPluginCount ?? 0);

        if (context?.IncludeSharedExtensions ?? true)
            registry.CopyExternalEntriesFrom(EngineModRegistry.Shared);

        return registry;
    }

    private static void RegisterWorkshop(
        EngineModRegistry registry,
        EngineModsPrefStore prefs,
        SettingsModel? settings)
    {
        const string id = "garden.workshop.enhancements";
        registry.Register(new EngineModEntry(
            id: id,
            name: "Workshop & Settlement Power",
            category: EngineModCategory.Workshop,
            summary: "Controls settlement power wire visuals, generator overload rules, and build ergonomics.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            enabledGetter: () => prefs.GetEnabled(id, true),
            enabledSetter: v => prefs.SetEnabled(id, v),
            settings: new[]
            {
                BindSettingsToggle(
                    prefs, settings, id, "gameplay.workshop_power_overload",
                    "Workshop power overload",
                    "Allow generators to trip when settlement demand exceeds supply.",
                    defaultValue: true),
                BindSettingsSlider(
                    prefs, settings, id, "graphics.workshop_wire_thickness",
                    "Power wire thickness",
                    "Thickness of settlement power cables rendered in the world.",
                    defaultValue: 2.264, min: 0.4, max: 10.0, step: 0.1),
                BindSettingsSlider(
                    prefs, settings, id, "graphics.workshop_wire_slack",
                    "Power wire slack",
                    "Vertical sag applied to settlement power cables between pylons.",
                    defaultValue: 0.19, min: 0.0, max: 1.2, step: 0.01),
                PrefToggle(
                    prefs, id, "snap_grid_assist",
                    "Snap assist",
                    "Highlight valid attachment points when placing workshop pieces.",
                    defaultValue: true),
            }));
    }

    private static void RegisterVehicles(EngineModRegistry registry, EngineModsPrefStore prefs)
    {
        const string id = "garden.vehicles.drivables";

        VehicleModSettings.Enabled = prefs.GetEnabled(id, true);
        VehicleModSettings.DefaultCameraMode =
            prefs.TryGetSetting(id, "camera_mode", out var rawCam) && !string.IsNullOrWhiteSpace(rawCam)
                ? rawCam
                : "chase";
        VehicleModSettings.HudTelemetryEnabled =
            prefs.TryGetSetting(id, "hud_telemetry", out var rawTelemetry) && bool.TryParse(rawTelemetry, out var telemetry)
                ? telemetry
                : true;
        var sensProbe = EngineModValue.FromNumber(1.0);
        VehicleModSettings.SteeringSensitivity =
            prefs.TryGetSetting(id, "steering_sensitivity", out var rawSens) && sensProbe.TryParse(rawSens, out var parsedSens)
                ? parsedSens.NumberValue
                : 1.0;
        VehicleModSettings.InfiniteFuel =
            prefs.TryGetSetting(id, "infinite_fuel", out var rawFuel) && bool.TryParse(rawFuel, out var fuel)
                ? fuel
                : true;
        VehicleModSettings.ReactorDamageEnabled =
            prefs.TryGetSetting(id, "reactor_damage", out var rawDamage) && bool.TryParse(rawDamage, out var damage)
                ? damage
                : true;
        VehicleModSettings.ClassicAmberDashboard =
            prefs.TryGetSetting(id, "classic_amber_hud", out var rawAmber) && bool.TryParse(rawAmber, out var amber)
                ? amber
                : false;

        registry.Register(new EngineModEntry(
            id: id,
            name: "Drivable Vehicles",
            category: EngineModCategory.Vehicles,
            summary: "Pilot cars, buses, tanks, trains, planes, Vertibirds, the Prydwen, and boats with custom cameras and HUD telemetry.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            enabledGetter: () => prefs.GetEnabled(id, true),
            enabledSetter: v =>
            {
                prefs.SetEnabled(id, v);
                VehicleModSettings.Enabled = v;
            },
            settings: new[]
            {
                EngineModSetting.Choice(
                    "camera_mode",
                    "Vehicle camera",
                    "Default camera framing when piloting a drivable vehicle.",
                    "chase",
                    new[]
                    {
                        new EngineModChoice("chase", "Chase"),
                        new EngineModChoice("first_person", "First Person"),
                        new EngineModChoice("orbit", "Orbit"),
                    },
                    getter: () =>
                        prefs.TryGetSetting(id, "camera_mode", out var raw) && !string.IsNullOrWhiteSpace(raw)
                            ? raw
                            : "chase",
                    setter: v =>
                    {
                        prefs.SetSetting(id, "camera_mode", v);
                        VehicleModSettings.DefaultCameraMode = v;
                    }),
                EngineModSetting.Toggle(
                    "hud_telemetry",
                    "HUD telemetry",
                    "Show speed and condition readouts while driving.",
                    defaultValue: true,
                    getter: () =>
                        prefs.TryGetSetting(id, "hud_telemetry", out var raw) && bool.TryParse(raw, out var b)
                            ? b
                            : true,
                    setter: v =>
                    {
                        prefs.SetSetting(id, "hud_telemetry", v ? "true" : "false");
                        VehicleModSettings.HudTelemetryEnabled = v;
                    }),
                EngineModSetting.Slider(
                    "steering_sensitivity",
                    "Steering sensitivity",
                    "Multiplier applied to steering input while driving.",
                    defaultValue: 1.0, min: 0.25, max: 2.0, step: 0.05, unit: "x",
                    getter: () =>
                    {
                        var probe = EngineModValue.FromNumber(1.0);
                        if (prefs.TryGetSetting(id, "steering_sensitivity", out var raw) && probe.TryParse(raw, out var parsed))
                            return parsed.NumberValue;
                        return 1.0;
                    },
                    setter: v =>
                    {
                        prefs.SetSetting(id, "steering_sensitivity", EngineModValue.FromNumber(v).ToSerializedString());
                        VehicleModSettings.SteeringSensitivity = v;
                    }),
                EngineModSetting.Toggle(
                    "infinite_fuel",
                    "Infinite fuel",
                    "Keep vehicle fusion cores and fuel tanks topped up while piloting.",
                    defaultValue: true,
                    getter: () =>
                        prefs.TryGetSetting(id, "infinite_fuel", out var raw) && bool.TryParse(raw, out var b)
                            ? b
                            : true,
                    setter: v =>
                    {
                        prefs.SetSetting(id, "infinite_fuel", v ? "true" : "false");
                        VehicleModSettings.InfiniteFuel = v;
                    }),
                EngineModSetting.Toggle(
                    "reactor_damage",
                    "Reactor impact damage",
                    "Allow high-speed collisions to damage vehicle hulls and reactors.",
                    defaultValue: true,
                    getter: () =>
                        prefs.TryGetSetting(id, "reactor_damage", out var raw) && bool.TryParse(raw, out var b)
                            ? b
                            : true,
                    setter: v =>
                    {
                        prefs.SetSetting(id, "reactor_damage", v ? "true" : "false");
                        VehicleModSettings.ReactorDamageEnabled = v;
                    }),
                EngineModSetting.Toggle(
                    "classic_amber_hud",
                    "Classic amber dashboard",
                    "Tint the vehicle dashboard HUD to warm Power Armor amber instead of the Pip-Boy palette.",
                    defaultValue: false,
                    getter: () =>
                        prefs.TryGetSetting(id, "classic_amber_hud", out var raw) && bool.TryParse(raw, out var b)
                            ? b
                            : false,
                    setter: v =>
                    {
                        prefs.SetSetting(id, "classic_amber_hud", v ? "true" : "false");
                        VehicleModSettings.ClassicAmberDashboard = v;
                    }),
            }));
    }

    private static void RegisterF4se(
        EngineModRegistry registry,
        EngineModsPrefStore prefs,
        bool legacyMcmDetected)
    {
        const string id = "garden.f4se.native_compat";
        var badge = legacyMcmDetected ? "LEGACY MCM SUPPRESSED" : "BUILT-IN";
        registry.Register(new EngineModEntry(
            id: id,
            name: "F4SE Native & Compatibility",
            category: EngineModCategory.F4se,
            summary: "Native replacements for F4SE plugins, co-save handling, and legacy MCM suppression.",
            defaultEnabled: true,
            statusBadge: badge,
            enabledGetter: () => prefs.GetEnabled(id, true),
            enabledSetter: v => prefs.SetEnabled(id, v),
            settings: new[]
            {
                PrefToggle(
                    prefs, id, "suppress_legacy_mcm",
                    "Suppress legacy MCM",
                    "Automatically bypass legacy MCM plugins and archives in favor of the built-in MCM.",
                    defaultValue: true),
                PrefToggle(
                    prefs, id, "bridge_enabled",
                    "Emulated F4SE bridge",
                    "Route supported script-extender calls to Garden Engine native adapters.",
                    defaultValue: true),
                PrefToggle(
                    prefs, id, "cosave_enabled",
                    "Co-save read/write",
                    "Persist compatible F4SE co-save records alongside standard save slots.",
                    defaultValue: true),
                PrefToggle(
                    prefs, id, "compat_diagnostics",
                    "Compatibility diagnostics",
                    "Log emulated plugin and native adapter fallback notices.",
                    defaultValue: false),
            }));
    }

    private static void RegisterEngine(
        EngineModRegistry registry,
        EngineModsPrefStore prefs,
        SettingsModel? settings)
    {
        const string id = "garden.engine.visuals_gameplay";
        registry.Register(new EngineModEntry(
            id: id,
            name: "Engine Lighting & Gameplay",
            category: EngineModCategory.Engine,
            summary: "Garden Engine lighting features, full dialogue replies, markers, and companion options.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            canToggle: false,
            settings: new[]
            {
                BindSettingsChoice(
                    prefs, settings, id, "graphics.ambient_occlusion",
                    "Ambient occlusion",
                    "Select screen-space ambient occlusion preset.",
                    defaultChoice: "auto",
                    new EngineModChoice("auto", "Auto (GTAO)"),
                    new EngineModChoice("off", "Off"),
                    new EngineModChoice("low", "GTAO Low"),
                    new EngineModChoice("medium", "GTAO Medium"),
                    new EngineModChoice("high", "GTAO High")),
                BindSettingsChoice(
                    prefs, settings, id, "graphics.global_illumination",
                    "Global illumination",
                    "Select dynamic bounce lighting quality.",
                    defaultChoice: "auto",
                    new EngineModChoice("auto", "Auto"),
                    new EngineModChoice("off", "Off"),
                    new EngineModChoice("ssgi", "SSGI"),
                    new EngineModChoice("ddgi", "SSGI + DDGI"),
                    new EngineModChoice("high", "SSGI + DDGI + Surfels")),
                BindSettingsToggle(
                    prefs, settings, id, "access.full_replies",
                    "Full dialogue replies",
                    "Display full spoken response lines instead of paraphrased wheel labels.",
                    defaultValue: false),
                BindSettingsToggle(
                    prefs, settings, id, "display.floating_markers",
                    "Floating quest markers",
                    "Render objective markers in 3D space.",
                    defaultValue: true),
                BindSettingsToggle(
                    prefs, settings, id, "gameplay.companion_enabled",
                    "Companion AI",
                    "Enable the experimental companion follower subsystem.",
                    defaultValue: false),
            }));
    }

    private static void RegisterInstalledMods(
        EngineModRegistry registry,
        EngineModsPrefStore prefs,
        McmUiPrefsStore? mcmPrefs,
        int loadedPluginCount)
    {
        const string id = "garden.mcm.builtin";
        var summary = loadedPluginCount > 0
            ? $"Built-in Mod Configuration Menu and load-order tools ({loadedPluginCount} plugins detected)."
            : "Built-in Mod Configuration Menu and load-order tools for installed plugins.";

        registry.Register(new EngineModEntry(
            id: id,
            name: "Built-in MCM & Load Order",
            category: EngineModCategory.InstalledMods,
            summary: summary,
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            canToggle: false,
            settings: new[]
            {
                EngineModSetting.Toggle(
                    "group_by_folders",
                    "Group MCM mods by folder",
                    "Organize installed mods into collapsible category folders inside the MCM.",
                    defaultValue: true,
                    getter: () => mcmPrefs is not null
                        ? mcmPrefs.GroupByFolders
                        : prefs.GetEnabled($"{id}::group_by_folders", true),
                    setter: v =>
                    {
                        if (mcmPrefs is not null)
                        {
                            mcmPrefs.SetGroupByFolders(v);
                            mcmPrefs.Save();
                        }
                        prefs.SetEnabled($"{id}::group_by_folders", v);
                    }),
                PrefToggle(
                    prefs, id, "auto_expose_globals",
                    "Auto-expose mod globals",
                    "Automatically surface tunable globals from plugins without a custom MCM manifest.",
                    defaultValue: true),
            }));
    }

    private static EngineModSetting PrefToggle(
        EngineModsPrefStore prefs,
        string entryId,
        string settingId,
        string label,
        string description,
        bool defaultValue) =>
        EngineModSetting.Toggle(
            settingId,
            label,
            description,
            defaultValue,
            getter: () =>
            {
                if (prefs.TryGetSetting(entryId, settingId, out var raw) && bool.TryParse(raw, out var b))
                    return b;
                return defaultValue;
            },
            setter: v => prefs.SetSetting(entryId, settingId, v ? "true" : "false"));

    private static EngineModSetting PrefSlider(
        EngineModsPrefStore prefs,
        string entryId,
        string settingId,
        string label,
        string description,
        double defaultValue,
        double min,
        double max,
        double step,
        string unit = "") =>
        EngineModSetting.Slider(
            settingId,
            label,
            description,
            defaultValue,
            min,
            max,
            step,
            unit,
            getter: () =>
            {
                var probe = EngineModValue.FromNumber(defaultValue);
                if (prefs.TryGetSetting(entryId, settingId, out var raw) && probe.TryParse(raw, out var parsed))
                    return parsed.NumberValue;
                return defaultValue;
            },
            setter: v => prefs.SetSetting(entryId, settingId, EngineModValue.FromNumber(v).ToSerializedString()));

    private static EngineModSetting PrefChoice(
        EngineModsPrefStore prefs,
        string entryId,
        string settingId,
        string label,
        string description,
        string defaultChoice,
        params EngineModChoice[] choices) =>
        EngineModSetting.Choice(
            settingId,
            label,
            description,
            defaultChoice,
            choices,
            getter: () =>
                prefs.TryGetSetting(entryId, settingId, out var raw) && !string.IsNullOrWhiteSpace(raw)
                    ? raw
                    : defaultChoice,
            setter: v => prefs.SetSetting(entryId, settingId, v));

    private static EngineModSetting BindSettingsToggle(
        EngineModsPrefStore prefs,
        SettingsModel? settings,
        string entryId,
        string settingId,
        string label,
        string description,
        bool defaultValue)
    {
        if (settings is null)
            return PrefToggle(prefs, entryId, settingId, label, description, defaultValue);

        return EngineModSetting.Toggle(
            settingId,
            label,
            description,
            defaultValue,
            getter: () => settings.Value(settingId).Flag,
            setter: v =>
            {
                if (settings.Set(settingId, SettingValue.Toggle(v)))
                    settings.Apply();
            });
    }

    private static EngineModSetting BindSettingsSlider(
        EngineModsPrefStore prefs,
        SettingsModel? settings,
        string entryId,
        string settingId,
        string label,
        string description,
        double defaultValue,
        double min,
        double max,
        double step)
    {
        if (settings is null)
            return PrefSlider(prefs, entryId, settingId, label, description, defaultValue, min, max, step);

        return EngineModSetting.Slider(
            settingId,
            label,
            description,
            defaultValue,
            min,
            max,
            step,
            getter: () => settings.Value(settingId).Number,
            setter: v =>
            {
                if (settings.Set(settingId, SettingValue.Slider(v)))
                    settings.Apply();
            });
    }

    private static EngineModSetting BindSettingsChoice(
        EngineModsPrefStore prefs,
        SettingsModel? settings,
        string entryId,
        string settingId,
        string label,
        string description,
        string defaultChoice,
        params EngineModChoice[] choices)
    {
        if (settings is null)
            return PrefChoice(prefs, entryId, settingId, label, description, defaultChoice, choices);

        return EngineModSetting.Choice(
            settingId,
            label,
            description,
            defaultChoice,
            choices,
            getter: () => settings.Value(settingId).Text,
            setter: v =>
            {
                if (settings.Set(settingId, SettingValue.Choice(v)))
                    settings.Apply();
            });
    }
}
