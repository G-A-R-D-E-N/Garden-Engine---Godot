using System;

namespace OpenCommonwealth.Services.Ui.Workshop;

/// <summary>
/// Native Garden Engine settlement and workshop framework settings that replace external
/// Workshop Framework MCM options without requiring an external ESM or F4SE DLL.
/// </summary>
public sealed class WorkshopFrameworkOptions
{
    public static WorkshopFrameworkOptions Current { get; set; } = new();

    public const int DefaultRobotHappiness = 50;
    public const int DefaultMaxFoodWork = 6;
    public const int DefaultMaxDefenseWork = 6;

    // Settlement Gameplay
    public bool AdjustMaxNpcsByCharisma { get; set; } = true;
    public bool CapSettlersByBedCount { get; set; }
    public bool AllowSettlementsToLeave { get; set; } = true;
    public bool BypassShelterPenalty { get; set; }
    public bool RobotsCountTowardsMaxPop { get; set; } = true;
    public int RobotHappinessLevel { get; set; } = DefaultRobotHappiness;
    public bool LinkedSettlementConsumption { get; set; } = true;
    public bool RecruitSettlersImmediately { get; set; } = true;
    public bool ConsumeBasicResourcesOnly { get; set; }

    // Settler Assignment
    public bool AutoAssignBeds { get; set; } = true;
    public bool AutoAssignDefenses { get; set; } = true;
    public bool AutoAssignFood { get; set; } = true;
    public int MaxFoodWorkPerSettler { get; set; } = DefaultMaxFoodWork;
    public int MaxDefenseWorkPerSettler { get; set; } = DefaultMaxDefenseWork;

    // Door Management
    public bool DoorManagement { get; set; }
    public bool AutoOpenDoorsInWorkshop { get; set; } = true;
    public bool AutoCloseDoorsOnWorkshopExit { get; set; } = true;
    public bool AutoCloseNpcDoors { get; set; } = true;
    public bool AutoClosePlayerDoors { get; set; } = true;

    // Power Grid & Layout
    public bool PowerGridAutoRepair { get; set; } = true;
    public bool SelfPowerImportedLayouts { get; set; }
    public bool SuppressWorkshopTutorials { get; set; }

    public int ComputeMaxPopulation(int basePop, int charisma, int bedCount, int robotCount = 0)
    {
        var cap = Math.Max(0, basePop) + (AdjustMaxNpcsByCharisma ? Math.Max(0, charisma) : 0);
        if (CapSettlersByBedCount)
            cap = Math.Min(cap, Math.Max(0, bedCount));
        if (!RobotsCountTowardsMaxPop && robotCount > 0)
            cap += robotCount;
        return Math.Max(0, cap);
    }

    public bool ShouldLoseSettlement(double happiness) =>
        AllowSettlementsToLeave && happiness <= 0.0;

    public bool EffectiveShelterCovered(bool roofDetected) =>
        BypassShelterPenalty || roofDetected;

    public int EffectiveRobotHappiness() =>
        Math.Clamp(RobotHappinessLevel, 0, 100);

    public int EffectiveMaxFoodWork() =>
        Math.Clamp(MaxFoodWorkPerSettler, 1, 30);

    public int EffectiveMaxDefenseWork() =>
        Math.Clamp(MaxDefenseWorkPerSettler, 1, 30);
}
