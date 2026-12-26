using System;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Ui.Settings;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Registers Garden Engine's built-in F4SE QoL replacements (Raw Mouse Input,
/// Rename Anything, etc.) into the unified <see cref="EngineModRegistry"/>.
/// </summary>
public sealed class F4seNativeModsProvider(
    EngineModsPrefStore prefs,
    SettingsModel? settings = null) : IEngineModProvider
{
    public const string RawInputEntryId = "garden.f4se.raw_input";
    public const string RenameAnythingEntryId = "garden.f4se.rename_anything";
    public const string GameplayQolEntryId = "garden.f4se.gameplay_qol";

    public void RegisterMods(EngineModRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        RegisterRawMouseInput(registry);
        RegisterRenameAnything(registry);
        RegisterGameplayQol(registry);
    }

    private void RegisterRawMouseInput(EngineModRegistry registry)
    {
        registry.Register(new EngineModEntry(
            id: RawInputEntryId,
            name: "Raw Mouse Input & Look Ratio",
            category: EngineModCategory.F4se,
            summary: "Eliminates pointer acceleration and lets you tune vertical-to-horizontal mouse sensitivity.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            enabledGetter: () => ReadToggle(RawMouseInputPolicy.RawInputSettingId, defaultValue: true),
            enabledSetter: v =>
            {
                WriteToggle(RawMouseInputPolicy.RawInputSettingId, v);
                RawMouseInputPolicy.Current.Enabled = v;
            },
            settings: new[]
            {
                new EngineModSetting(
                    id: RawMouseInputPolicy.RawInputSettingId,
                    label: "Raw mouse input",
                    description: "Bypass input accumulation and use direct 1:1 mouse deltas.",
                    kind: EngineModSettingKind.Toggle,
                    defaultValue: EngineModValue.FromBool(true),
                    getter: () => EngineModValue.FromBool(ReadToggle(RawMouseInputPolicy.RawInputSettingId, defaultValue: true)),
                    setter: v =>
                    {
                        WriteToggle(RawMouseInputPolicy.RawInputSettingId, v.BoolValue);
                        RawMouseInputPolicy.Current.Enabled = v.BoolValue;
                    }),
                new EngineModSetting(
                    id: RawMouseInputPolicy.XyRatioSettingId,
                    label: "Mouse vertical ratio",
                    description: "Vertical-to-horizontal look sensitivity multiplier (1.0 = equal X/Y).",
                    kind: EngineModSettingKind.Slider,
                    defaultValue: EngineModValue.FromNumber(RawMouseInputPolicy.DefaultXyRatio),
                    getter: () => EngineModValue.FromNumber(ReadSlider(RawMouseInputPolicy.XyRatioSettingId, RawMouseInputPolicy.DefaultXyRatio)),
                    setter: v =>
                    {
                        WriteSlider(RawMouseInputPolicy.XyRatioSettingId, v.NumberValue);
                        RawMouseInputPolicy.Current.VerticalSensitivityScale = (float)v.NumberValue;
                    },
                    min: RawMouseInputPolicy.MinXyRatio,
                    max: RawMouseInputPolicy.MaxXyRatio,
                    step: 0.05),
            }));
    }

    private void RegisterRenameAnything(EngineModRegistry registry)
    {
        registry.Register(new EngineModEntry(
            id: RenameAnythingEntryId,
            name: "Rename Anything",
            category: EngineModCategory.F4se,
            summary: "Rename any item, settler, container, or workshop object via console (rename / setname / clearname).",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            canToggle: false,
            settings: new[]
            {
                new EngineModSetting(
                    id: "clear_custom_names",
                    label: "Clear all custom names",
                    description: "Toggle on to clear all runtime custom display names from CustomNameRegistry.",
                    kind: EngineModSettingKind.Toggle,
                    defaultValue: EngineModValue.FromBool(false),
                    getter: () => EngineModValue.FromBool(false),
                    setter: v =>
                    {
                        if (v.BoolValue) CustomNameRegistry.Current.ClearAll();
                    }),
            }));
    }

    private void RegisterGameplayQol(EngineModRegistry registry)
    {
        registry.Register(new EngineModEntry(
            id: GameplayQolEntryId,
            name: "F4SE Gameplay & UI Replacements",
            category: EngineModCategory.F4se,
            summary: "Built-in toggles for Wheel Menu, Classic Holstered Weapons, FallSouls, Unlimited Survival, Place Everywhere, and Friendly Fire Suppression.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            canToggle: false,
            settings: new[]
            {
                BoundToggle(GameplayQolEntryId, "gameplay.wheel_menu", "Radial Wheel Menu", "Use the radial quick-select wheel instead of the favorites cross.", false),
                BoundToggle(GameplayQolEntryId, "gameplay.classic_holstered_weapons", "Classic Holstered Weapons", "Show holstered primary weapons on the player and NPCs.", true),
                BoundToggle(GameplayQolEntryId, "gameplay.unpaused_menus", "Unpaused Game Menus (FallSouls)", "Keep world simulation running while Pip-Boy or quick menus are open.", false),
                BoundToggle(GameplayQolEntryId, "gameplay.simple_offence_suppression", "Suppress Accidental Friendly Fire", "Ignore accidental stray hits on allies before turning them hostile.", true, v => FriendlyFirePolicy.Current.Enabled = v),
                BoundToggle(GameplayQolEntryId, "gameplay.place_everywhere", "Place Everywhere (Workshop)", "Allow unrestricted workshop placement, rotation, and scaling.", false),
                BoundToggle(GameplayQolEntryId, "gameplay.place_everywhere_outside_area", "Place Everywhere: Outside Build Area", "Allow workshop placement outside settlement build borders.", false),
                BoundToggle(GameplayQolEntryId, "gameplay.survival_allow_saves", "Survival: Allow Manual Saves", "Re-enable manual and quick saves in Survival difficulty.", false),
                BoundToggle(GameplayQolEntryId, "gameplay.survival_allow_fast_travel", "Survival: Allow Fast Travel", "Re-enable map fast travel in Survival difficulty.", false),
                BoundToggle(GameplayQolEntryId, "gameplay.survival_allow_console", "Survival: Allow Developer Console", "Keep the developer console accessible in Survival difficulty.", true),
            }));
    }

    private EngineModSetting BoundToggle(string entryId, string settingId, string label, string description, bool defaultValue, Action<bool>? onChanged = null) =>
        new(
            id: settingId,
            label: label,
            description: description,
            kind: EngineModSettingKind.Toggle,
            defaultValue: EngineModValue.FromBool(defaultValue),
            getter: () => EngineModValue.FromBool(ReadToggleFor(entryId, settingId, defaultValue)),
            setter: v =>
            {
                WriteToggleFor(entryId, settingId, v.BoolValue);
                onChanged?.Invoke(v.BoolValue);
            });

    private bool HasSetting(string settingId) =>
        settings is not null && settings.Definitions.Any(d => string.Equals(d.Id, settingId, StringComparison.Ordinal));

    private bool ReadToggle(string settingId, bool defaultValue) => ReadToggleFor(RawInputEntryId, settingId, defaultValue);

    private bool ReadToggleFor(string entryId, string settingId, bool defaultValue)
    {
        if (HasSetting(settingId))
            return settings!.AppliedValue(settingId).Flag;
        return prefs.TryGetSetting(entryId, settingId, out var raw) && bool.TryParse(raw, out var parsed)
            ? parsed
            : defaultValue;
    }

    private void WriteToggle(string settingId, bool value) => WriteToggleFor(RawInputEntryId, settingId, value);

    private void WriteToggleFor(string entryId, string settingId, bool value)
    {
        prefs.SetSetting(entryId, settingId, value ? "true" : "false");
        if (HasSetting(settingId))
        {
            settings!.Set(settingId, SettingValue.Toggle(value));
            settings.Apply();
        }
    }

    private double ReadSlider(string settingId, double defaultValue)
    {
        if (HasSetting(settingId))
            return settings!.AppliedValue(settingId).Number;
        return prefs.TryGetSetting(RawInputEntryId, settingId, out var raw)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultValue;
    }

    private void WriteSlider(string settingId, double value)
    {
        prefs.SetSetting(RawInputEntryId, settingId, value.ToString("0.###", CultureInfo.InvariantCulture));
        if (HasSetting(settingId))
        {
            settings!.Set(settingId, SettingValue.Slider(value));
            settings.Apply();
        }
    }
}
