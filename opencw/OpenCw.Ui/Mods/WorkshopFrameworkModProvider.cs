using System;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Registers Garden Engine's built-in Workshop Framework replacement in the unified MODS menu,
/// exposing settlement gameplay rules, settler assignment caps, door management, and power-grid
/// auto-repair without requiring external WorkshopFramework.esm or F4SE DLLs.
/// </summary>
public sealed class WorkshopFrameworkModProvider : IEngineModProvider
{
    public const string ModId = "garden.workshop.framework";

    public const string AdjustMaxNpcsByCharismaKey = "adjust_max_npcs_by_charisma";
    public const string CapSettlersByBedCountKey = "cap_settlers_by_bed_count";
    public const string AllowSettlementsToLeaveKey = "allow_settlements_to_leave";
    public const string BypassShelterPenaltyKey = "bypass_shelter_penalty";
    public const string RobotsCountTowardsMaxPopKey = "robots_count_towards_max_pop";
    public const string RobotHappinessLevelKey = "robot_happiness_level";
    public const string LinkedSettlementConsumptionKey = "linked_settlement_consumption";
    public const string AutoAssignBedsKey = "auto_assign_beds";
    public const string AutoAssignDefensesKey = "auto_assign_defenses";
    public const string AutoAssignFoodKey = "auto_assign_food";
    public const string MaxFoodWorkKey = "max_food_work";
    public const string MaxDefenseWorkKey = "max_defense_work";
    public const string DoorManagementKey = "door_management";
    public const string AutoOpenDoorsInWorkshopKey = "auto_open_doors_in_workshop";
    public const string AutoCloseDoorsOnWorkshopExitKey = "auto_close_doors_on_workshop_exit";
    public const string PowerGridAutoRepairKey = "power_grid_auto_repair";
    public const string SelfPowerImportedLayoutsKey = "self_power_imported_layouts";
    public const string SuppressWorkshopTutorialsKey = "suppress_workshop_tutorials";

    private readonly EngineModsPrefStore _prefs;

    public WorkshopFrameworkModProvider(EngineModsPrefStore prefs)
    {
        _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));
    }

    public void RegisterMods(EngineModRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register(new EngineModEntry(
            id: ModId,
            name: "Workshop Framework (Native)",
            category: EngineModCategory.Workshop,
            summary: "Built-in settlement rules, shelter penalty bypass, settler work caps, door management, and automatic power-grid repair.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            enabledGetter: () => _prefs.GetEnabled(ModId, true),
            enabledSetter: v => _prefs.SetEnabled(ModId, v),
            settings: new EngineModSetting[]
            {
                Toggle(AdjustMaxNpcsByCharismaKey, "Adjust max settlers by Charisma",
                    "Charisma increases the maximum number of settlers recruited to a settlement.", true),
                Toggle(CapSettlersByBedCountKey, "Cap settlers by bed count",
                    "Only recruit new settlers when enough settlement beds are available.", false),
                Toggle(AllowSettlementsToLeaveKey, "Allow settlements to leave",
                    "Turn off to prevent losing settlement control if happiness reaches 0.", true),
                Toggle(BypassShelterPenaltyKey, "Bypass shelter penalty",
                    "Ignore roof-detection failures so sheltered beds never penalize happiness.", false),
                Toggle(RobotsCountTowardsMaxPopKey, "Robots count toward max pop",
                    "Turn off so robot settlers do not consume human population cap slots.", true),
                Slider(RobotHappinessLevelKey, "Default robot happiness",
                    "Base happiness level assigned to robot settlers (set to 80 to match humans).",
                    WorkshopFrameworkOptions.DefaultRobotHappiness, 0, 100, 5),
                Toggle(LinkedSettlementConsumptionKey, "Linked settlement consumption",
                    "Allow settlers to consume surplus food and water across supply lines.", true),
                Toggle(AutoAssignBedsKey, "Auto-assign beds",
                    "Automatically assign unassigned settlers to open beds.", true),
                Toggle(AutoAssignFoodKey, "Auto-assign food",
                    "Automatically assign idle settlers to untended crops.", true),
                Toggle(AutoAssignDefensesKey, "Auto-assign defenses",
                    "Automatically assign idle settlers to unmanned guard posts.", true),
                Slider(MaxFoodWorkKey, "Max food work per settler",
                    "Maximum food units a single settler can tend (vanilla default: 6).",
                    WorkshopFrameworkOptions.DefaultMaxFoodWork, 1, 30, 1),
                Slider(MaxDefenseWorkKey, "Max defense work per settler",
                    "Maximum defense rating a single settler can staff (vanilla default: 6).",
                    WorkshopFrameworkOptions.DefaultMaxDefenseWork, 1, 30, 1),
                Toggle(DoorManagementKey, "Settlement door management",
                    "Enable automatic opening/closing of settlement doors during workshop sessions.", false),
                Toggle(AutoOpenDoorsInWorkshopKey, "Auto-open doors in workshop",
                    "Open settlement doors when entering workshop mode while door management is on.", true),
                Toggle(AutoCloseDoorsOnWorkshopExitKey, "Auto-close doors on workshop exit",
                    "Close settlement doors when exiting workshop mode while door management is on.", true),
                Toggle(PowerGridAutoRepairKey, "Power grid auto-repair",
                    "Automatically prune dangling or duplicate wires when loading a settlement.", true),
                Toggle(SelfPowerImportedLayoutsKey, "Self-power imported layouts",
                    "Power objects imported from settlement blueprints without requiring physical wires.", false),
                Toggle(SuppressWorkshopTutorialsKey, "Suppress workshop tutorials",
                    "Hide vanilla workshop tutorial popups.", false),
            }));
    }

    public static WorkshopFrameworkOptions ReadOptions(EngineModsPrefStore prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        if (!prefs.GetEnabled(ModId, true))
            return new WorkshopFrameworkOptions();

        return new WorkshopFrameworkOptions
        {
            AdjustMaxNpcsByCharisma = ReadBool(prefs, AdjustMaxNpcsByCharismaKey, true),
            CapSettlersByBedCount = ReadBool(prefs, CapSettlersByBedCountKey, false),
            AllowSettlementsToLeave = ReadBool(prefs, AllowSettlementsToLeaveKey, true),
            BypassShelterPenalty = ReadBool(prefs, BypassShelterPenaltyKey, false),
            RobotsCountTowardsMaxPop = ReadBool(prefs, RobotsCountTowardsMaxPopKey, true),
            RobotHappinessLevel = (int)Math.Round(ReadNumber(prefs, RobotHappinessLevelKey, WorkshopFrameworkOptions.DefaultRobotHappiness)),
            LinkedSettlementConsumption = ReadBool(prefs, LinkedSettlementConsumptionKey, true),
            AutoAssignBeds = ReadBool(prefs, AutoAssignBedsKey, true),
            AutoAssignFood = ReadBool(prefs, AutoAssignFoodKey, true),
            AutoAssignDefenses = ReadBool(prefs, AutoAssignDefensesKey, true),
            MaxFoodWorkPerSettler = (int)Math.Round(ReadNumber(prefs, MaxFoodWorkKey, WorkshopFrameworkOptions.DefaultMaxFoodWork)),
            MaxDefenseWorkPerSettler = (int)Math.Round(ReadNumber(prefs, MaxDefenseWorkKey, WorkshopFrameworkOptions.DefaultMaxDefenseWork)),
            DoorManagement = ReadBool(prefs, DoorManagementKey, false),
            AutoOpenDoorsInWorkshop = ReadBool(prefs, AutoOpenDoorsInWorkshopKey, true),
            AutoCloseDoorsOnWorkshopExit = ReadBool(prefs, AutoCloseDoorsOnWorkshopExitKey, true),
            PowerGridAutoRepair = ReadBool(prefs, PowerGridAutoRepairKey, true),
            SelfPowerImportedLayouts = ReadBool(prefs, SelfPowerImportedLayoutsKey, false),
            SuppressWorkshopTutorials = ReadBool(prefs, SuppressWorkshopTutorialsKey, false),
        };
    }

    private EngineModSetting Toggle(string key, string label, string description, bool defaultValue) =>
        new(
            id: key,
            label: label,
            description: description,
            kind: EngineModSettingKind.Toggle,
            defaultValue: EngineModValue.FromBool(defaultValue),
            getter: () => EngineModValue.FromBool(ReadBool(_prefs, key, defaultValue)),
            setter: v => _prefs.SetSetting(ModId, key, v.ToSerializedString()));

    private EngineModSetting Slider(string key, string label, string description, double defaultValue, double min, double max, double step) =>
        new(
            id: key,
            label: label,
            description: description,
            kind: EngineModSettingKind.Slider,
            defaultValue: EngineModValue.FromNumber(defaultValue),
            getter: () => EngineModValue.FromNumber(ReadNumber(_prefs, key, defaultValue)),
            setter: v => _prefs.SetSetting(ModId, key, v.ToSerializedString()),
            min: min,
            max: max,
            step: step);

    private static bool ReadBool(EngineModsPrefStore prefs, string key, bool defaultValue) =>
        prefs.TryGetSetting(ModId, key, out var raw) && bool.TryParse(raw, out var parsed) ? parsed : defaultValue;

    private static double ReadNumber(EngineModsPrefStore prefs, string key, double defaultValue) =>
        prefs.TryGetSetting(ModId, key, out var raw)
        && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
        && double.IsFinite(parsed)
            ? parsed
            : defaultValue;
}
