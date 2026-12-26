using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Companions;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Registers all Squad &amp; Multi-Companion user settings through <see cref="EngineModRegistry"/>
/// without editing MainMenu.cs, PauseMenuFlow.cs, or EngineModsBuiltins.cs.
/// </summary>
public sealed class SquadModsProvider : IEngineModProvider
{
    public const string EntryId = "garden.squad.companions";

    private static readonly IReadOnlyDictionary<string, SquadHudPosition> HudPositionMap =
        new Dictionary<string, SquadHudPosition>(StringComparer.OrdinalIgnoreCase)
        {
            ["middle_left"] = SquadHudPosition.MiddleLeft,
            ["top_left"] = SquadHudPosition.TopLeft,
            ["bottom_left"] = SquadHudPosition.BottomLeft,
            ["top_right"] = SquadHudPosition.TopRight,
            ["middle_right"] = SquadHudPosition.MiddleRight,
        };

    private static readonly IReadOnlyDictionary<SquadHudPosition, string> HudPositionIds =
        new Dictionary<SquadHudPosition, string>
        {
            [SquadHudPosition.MiddleLeft] = "middle_left",
            [SquadHudPosition.TopLeft] = "top_left",
            [SquadHudPosition.BottomLeft] = "bottom_left",
            [SquadHudPosition.TopRight] = "top_right",
            [SquadHudPosition.MiddleRight] = "middle_right",
        };

    private static readonly IReadOnlyDictionary<string, SquadFormation> FormationMap =
        new Dictionary<string, SquadFormation>(StringComparer.OrdinalIgnoreCase)
        {
            ["wedge"] = SquadFormation.Wedge,
            ["column"] = SquadFormation.Column,
            ["spread"] = SquadFormation.Spread,
            ["flank_arc"] = SquadFormation.FlankArc,
        };

    private static readonly IReadOnlyDictionary<SquadFormation, string> FormationIds =
        new Dictionary<SquadFormation, string>
        {
            [SquadFormation.Wedge] = "wedge",
            [SquadFormation.Column] = "column",
            [SquadFormation.Spread] = "spread",
            [SquadFormation.FlankArc] = "flank_arc",
        };

    private readonly SquadRoster _roster;
    private EngineModsPrefStore? _prefs;

    public SquadModsProvider(SquadRoster? roster = null, EngineModsPrefStore? prefs = null)
    {
        _roster = roster ?? SquadRoster.Current;
        _prefs = prefs;
        if (_prefs is not null)
            LoadFromPrefs(_prefs);
    }

    public static SquadModsProvider Shared { get; } = new(SquadRoster.Current);

    public void BindPrefs(EngineModsPrefStore prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        _prefs = prefs;
        LoadFromPrefs(prefs);
    }

    public void LoadFromPrefs(EngineModsPrefStore prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        var current = _roster.Config;
        var enabled = prefs.GetEnabled(EntryId, current.Enabled);
        var multi = ReadBool(prefs, "multi_companion", current.MultiCompanionEnabled);
        var maxExtra = (int)Math.Round(ReadDouble(prefs, "max_extra_allies", current.MaxExtraAllies));
        var unlimited = ReadBool(prefs, "unlimited_squad", current.UnlimitedSquad);
        var dogFree = ReadBool(prefs, "dogmeat_free_slot", current.DogmeatFreeSlot);
        var autoRevive = ReadBool(prefs, "auto_revive", current.AutoReviveEnabled);
        var sharedAff = ReadBool(prefs, "shared_affinity", current.SharedAffinityEnabled);
        var affMult = ReadDouble(prefs, "ally_affinity_mult", current.AllyAffinityMultiplier);
        var perkShare = ReadBool(prefs, "perk_sharing", current.PerkSharingEnabled);
        var doorway = ReadBool(prefs, "doorway_yield", current.DoorwayYieldEnabled);
        var autoBoard = ReadBool(prefs, "auto_board_vehicles", current.AutoBoardVehicles);
        var autoLoot = ReadBool(prefs, "auto_loot_scavenge", current.AutoLootScavenge);
        var wheel = ReadBool(prefs, "tactical_wheel", current.TacticalWheelEnabled);
        var hudVis = ReadBool(prefs, "hud_visible", current.HudVisible);
        var hudCompact = ReadBool(prefs, "hud_compact", current.HudCompactMode);
        var idleSandbox = ReadBool(prefs, "idle_sandbox", current.IdleSandboxEnabled);
        var sandboxLeash = (float)ReadDouble(prefs, "sandbox_leash_meters", current.SandboxLeashMeters);
        var autoShareMeds = ReadBool(prefs, "auto_share_meds", current.AutoShareMedicalEnabled);
        var banter = ReadBool(prefs, "squad_banter", current.SquadBanterEnabled);
        var catchUp = ReadBool(prefs, "catchup_teleport", current.CatchUpTeleportEnabled);
        var hudPos = prefs.TryGetSetting(EntryId, "hud_position", out var rawPos)
            ? HudPositionMap.GetValueOrDefault(rawPos, current.HudPosition)
            : current.HudPosition;
        var formation = prefs.TryGetSetting(EntryId, "default_formation", out var rawForm)
            ? FormationMap.GetValueOrDefault(rawForm, current.DefaultFormation)
            : current.DefaultFormation;

        _roster.Config = current with
        {
            Enabled = enabled,
            MultiCompanionEnabled = multi,
            MaxExtraAllies = Math.Clamp(maxExtra, SquadConfig.MinMaxExtraAllies, SquadConfig.MaxConfigurableExtraAllies),
            UnlimitedSquad = unlimited,
            DogmeatFreeSlot = dogFree,
            AutoReviveEnabled = autoRevive,
            SharedAffinityEnabled = sharedAff,
            AllyAffinityMultiplier = Math.Clamp(affMult, SquadAffinityAndPerks.MinAffinityMultiplier, SquadAffinityAndPerks.MaxAffinityMultiplier),
            PerkSharingEnabled = perkShare,
            DoorwayYieldEnabled = doorway,
            AutoBoardVehicles = autoBoard,
            AutoLootScavenge = autoLoot,
            TacticalWheelEnabled = wheel,
            HudVisible = hudVis,
            HudCompactMode = hudCompact,
            IdleSandboxEnabled = idleSandbox,
            SandboxLeashMeters = Math.Clamp(sandboxLeash, SquadSandboxDirector.MinLeashMeters, SquadSandboxDirector.MaxLeashMeters),
            AutoShareMedicalEnabled = autoShareMeds,
            SquadBanterEnabled = banter,
            CatchUpTeleportEnabled = catchUp,
            HudPosition = hudPos,
            DefaultFormation = formation,
        };
    }

    public void SaveToPrefs(EngineModsPrefStore prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        var c = _roster.Config;
        prefs.SetEnabled(EntryId, c.Enabled);
        prefs.SetSetting(EntryId, "multi_companion", c.MultiCompanionEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "max_extra_allies", c.MaxExtraAllies.ToString(System.Globalization.CultureInfo.InvariantCulture));
        prefs.SetSetting(EntryId, "unlimited_squad", c.UnlimitedSquad ? "true" : "false");
        prefs.SetSetting(EntryId, "dogmeat_free_slot", c.DogmeatFreeSlot ? "true" : "false");
        prefs.SetSetting(EntryId, "auto_revive", c.AutoReviveEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "shared_affinity", c.SharedAffinityEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "ally_affinity_mult", c.AllyAffinityMultiplier.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        prefs.SetSetting(EntryId, "perk_sharing", c.PerkSharingEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "doorway_yield", c.DoorwayYieldEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "auto_board_vehicles", c.AutoBoardVehicles ? "true" : "false");
        prefs.SetSetting(EntryId, "auto_loot_scavenge", c.AutoLootScavenge ? "true" : "false");
        prefs.SetSetting(EntryId, "tactical_wheel", c.TacticalWheelEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "hud_visible", c.HudVisible ? "true" : "false");
        prefs.SetSetting(EntryId, "hud_compact", c.HudCompactMode ? "true" : "false");
        prefs.SetSetting(EntryId, "idle_sandbox", c.IdleSandboxEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "sandbox_leash_meters", c.SandboxLeashMeters.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
        prefs.SetSetting(EntryId, "auto_share_meds", c.AutoShareMedicalEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "squad_banter", c.SquadBanterEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "catchup_teleport", c.CatchUpTeleportEnabled ? "true" : "false");
        prefs.SetSetting(EntryId, "hud_position", HudPositionIds.GetValueOrDefault(c.HudPosition, "middle_left"));
        prefs.SetSetting(EntryId, "default_formation", FormationIds.GetValueOrDefault(c.DefaultFormation, "wedge"));
        prefs.Save();
    }

    private static bool ReadBool(EngineModsPrefStore prefs, string settingId, bool fallback) =>
        prefs.TryGetSetting(EntryId, settingId, out var raw) && bool.TryParse(raw, out var parsed)
            ? parsed
            : fallback;

    private static double ReadDouble(EngineModsPrefStore prefs, string settingId, double fallback) =>
        prefs.TryGetSetting(EntryId, settingId, out var raw)
        && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
        && double.IsFinite(parsed)
            ? parsed
            : fallback;

    [ModuleInitializer]
    internal static void AutoRegister()
    {
        EngineModRegistry.Shared.RegisterProvider(Shared);
    }

    public void RegisterMods(EngineModRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(new EngineModEntry(
            id: EntryId,
            name: "Squad & Multi-Companion",
            category: EngineModCategory.Engine,
            summary: "Quest-safe Leader plus extra squadmates (Dogmeat free), tactical orders, doorway yield, auto-revive, shared affinity/perks, vehicle boarding, and live Squad HUD.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            enabledGetter: () => _roster.Config.Enabled,
            enabledSetter: v => Update(c => c with { Enabled = v }),
            settings:
            [
                EngineModSetting.Toggle(
                    "multi_companion", "Multiple companions",
                    "Allow recruiting extra Lite Ally squadmates beyond your Leader (turn off to use the Squad HUD with one companion).",
                    true,
                    getter: () => _roster.Config.MultiCompanionEnabled,
                    setter: v => Update(c => c with { MultiCompanionEnabled = v })),
                EngineModSetting.Slider(
                    "max_extra_allies", "Max extra squadmates",
                    "Number of extra allies alongside your quest-safe Leader (default 5, up to 12).",
                    SquadConfig.DefaultMaxExtraAllies,
                    SquadConfig.MinMaxExtraAllies,
                    SquadConfig.MaxConfigurableExtraAllies,
                    1,
                    getter: () => _roster.Config.MaxExtraAllies,
                    setter: v => Update(c => c with { MaxExtraAllies = (int)Math.Round(v) })),
                EngineModSetting.Toggle(
                    "unlimited_squad", "Unlimited squad size",
                    "Remove the extra squadmate cap entirely.",
                    false,
                    getter: () => _roster.Config.UnlimitedSquad,
                    setter: v => Update(c => c with { UnlimitedSquad = v })),
                EngineModSetting.Toggle(
                    "dogmeat_free_slot", "Dogmeat free slot",
                    "Allow Dogmeat to travel with the squad without using a slot.",
                    true,
                    getter: () => _roster.Config.DogmeatFreeSlot,
                    setter: v => Update(c => c with { DogmeatFreeSlot = v })),
                EngineModSetting.Toggle(
                    "auto_revive", "Ally auto-revive",
                    "Healthy squadmates rush to revive downed teammates with stimpaks or repair kits.",
                    true,
                    getter: () => _roster.Config.AutoReviveEnabled,
                    setter: v => Update(c => c with { AutoReviveEnabled = v })),
                EngineModSetting.Toggle(
                    "shared_affinity", "Shared team affinity",
                    "Propagate likes and dislikes across all active squadmates.",
                    true,
                    getter: () => _roster.Config.SharedAffinityEnabled,
                    setter: v => Update(c => c with { SharedAffinityEnabled = v })),
                EngineModSetting.Slider(
                    "ally_affinity_mult", "Ally affinity multiplier",
                    "Scale factor applied to affinity gained by non-Leader squadmates.",
                    1.0, 0.0, 1.5, 0.1, "x",
                    getter: () => _roster.Config.AllyAffinityMultiplier,
                    setter: v => Update(c => c with { AllyAffinityMultiplier = v })),
                EngineModSetting.Toggle(
                    "perk_sharing", "Perk sharing",
                    "Share active companion perks with the player while they are in the squad.",
                    true,
                    getter: () => _roster.Config.PerkSharingEnabled,
                    setter: v => Update(c => c with { PerkSharingEnabled = v })),
                EngineModSetting.Toggle(
                    "doorway_yield", "Doorway yield & spacing",
                    "Squadmates automatically sidestep in doorways and hallways so they never trap you.",
                    true,
                    getter: () => _roster.Config.DoorwayYieldEnabled,
                    setter: v => Update(c => c with { DoorwayYieldEnabled = v })),
                EngineModSetting.Toggle(
                    "auto_board_vehicles", "Auto-board vehicles",
                    "Squadmates automatically take gunner and passenger seats when you board vehicles.",
                    true,
                    getter: () => _roster.Config.AutoBoardVehicles,
                    setter: v => Update(c => c with { AutoBoardVehicles = v })),
                EngineModSetting.Toggle(
                    "auto_loot_scavenge", "Auto-loot scavenge",
                    "Idle squadmates automatically gather nearby loose items when outside combat.",
                    false,
                    getter: () => _roster.Config.AutoLootScavenge,
                    setter: v => Update(c => c with { AutoLootScavenge = v })),
                EngineModSetting.Toggle(
                    "idle_sandbox", "Idle camp sandboxing",
                    "Squadmates sit in chairs, tinker at workbenches, lean on rails, patrol, and Dogmeat sniffs around camp when idle.",
                    true,
                    getter: () => _roster.Config.IdleSandboxEnabled,
                    setter: v => Update(c => c with { IdleSandboxEnabled = v })),
                EngineModSetting.Slider(
                    "sandbox_leash_meters", "Sandbox leash radius",
                    "How far from you (or a Hold point) squadmates roam to use chairs, benches, and markers.",
                    12.0, SquadSandboxDirector.MinLeashMeters, SquadSandboxDirector.MaxLeashMeters, 1.0, "m",
                    getter: () => _roster.Config.SandboxLeashMeters,
                    setter: v => Update(c => c with { SandboxLeashMeters = (float)v })),
                EngineModSetting.Toggle(
                    "auto_share_meds", "Auto-share stimpaks & kits",
                    "After combat ends, stocked squadmates (Medics first) share stimpaks or repair kits with empty teammates.",
                    true,
                    getter: () => _roster.Config.AutoShareMedicalEnabled,
                    setter: v => Update(c => c with { AutoShareMedicalEnabled = v })),
                EngineModSetting.Toggle(
                    "squad_banter", "Squad callouts & banter",
                    "Cooldown-gated situational callouts for combat, revives, sandboxing, and catch-up.",
                    true,
                    getter: () => _roster.Config.SquadBanterEnabled,
                    setter: v => Update(c => c with { SquadBanterEnabled = v })),
                EngineModSetting.Toggle(
                    "catchup_teleport", "Behind-camera catch-up",
                    "Automatically teleport stragglers (>55m away) cleanly behind you so nobody gets lost on terrain.",
                    true,
                    getter: () => _roster.Config.CatchUpTeleportEnabled,
                    setter: v => Update(c => c with { CatchUpTeleportEnabled = v })),
                EngineModSetting.Toggle(
                    "tactical_wheel", "Tactical command wheel",
                    "Enable the quick tactical order wheel (Follow, Hold, Flank, Focus, Stealth, Loot).",
                    true,
                    getter: () => _roster.Config.TacticalWheelEnabled,
                    setter: v => Update(c => c with { TacticalWheelEnabled = v })),
                EngineModSetting.Choice(
                    "default_formation", "Default formation",
                    "Spatial formation used while moving around the player.",
                    "wedge",
                    [
                        new EngineModChoice("wedge", "Wedge"),
                        new EngineModChoice("column", "Column"),
                        new EngineModChoice("spread", "Spread"),
                        new EngineModChoice("flank_arc", "Flank Arc"),
                    ],
                    getter: () => FormationIds.GetValueOrDefault(_roster.Config.DefaultFormation, "wedge"),
                    setter: id => Update(c => c with { DefaultFormation = FormationMap.GetValueOrDefault(id, SquadFormation.Wedge) })),
                EngineModSetting.Toggle(
                    "hud_visible", "Show Squad HUD",
                    "Display the compact live squad status cards (HP, Rads, combat/downed, portrait).",
                    true,
                    getter: () => _roster.Config.HudVisible,
                    setter: v => Update(c => c with { HudVisible = v })),
                EngineModSetting.Toggle(
                    "hud_compact", "Compact Squad HUD",
                    "Use tighter rows for large squads (6+ members).",
                    false,
                    getter: () => _roster.Config.HudCompactMode,
                    setter: v => Update(c => c with { HudCompactMode = v })),
                EngineModSetting.Choice(
                    "hud_position", "Squad HUD position",
                    "Screen edge anchor for the live Squad HUD panel.",
                    "middle_left",
                    [
                        new EngineModChoice("middle_left", "Middle Left"),
                        new EngineModChoice("top_left", "Top Left"),
                        new EngineModChoice("bottom_left", "Bottom Left"),
                        new EngineModChoice("top_right", "Top Right"),
                        new EngineModChoice("middle_right", "Middle Right"),
                    ],
                    getter: () => HudPositionIds.GetValueOrDefault(_roster.Config.HudPosition, "middle_left"),
                    setter: id => Update(c => c with { HudPosition = HudPositionMap.GetValueOrDefault(id, SquadHudPosition.MiddleLeft) })),
            ]));
    }

    private void Update(Func<SquadConfig, SquadConfig> mutate)
    {
        _roster.Config = mutate(_roster.Config);
        if (_prefs is { } prefs)
            SaveToPrefs(prefs);
    }
}
