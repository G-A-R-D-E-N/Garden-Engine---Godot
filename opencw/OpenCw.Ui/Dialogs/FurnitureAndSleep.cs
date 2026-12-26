namespace OpenCommonwealth.Services.Ui.Dialogs
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

public enum SleepBedType
{
    Bed,
    Mattress,
    SleepingBag,
}

public sealed record CanPassTimeResult(bool Allowed, string? State, string? Message, string? Sound);

public static class SleepWaitHours
{
    public const string SleepFurnitureKeywordEditorId = "IsSleepFurniture";
    public const int Min = 1;
    public const int Max = 24;
    public const int SurvivalSleepingBagMax = 3;
    public const int SurvivalMattressMax = 5;
    public const int SurvivalBedMax = 24;

    public static int MaxFor(WaitMode mode, bool survival, SleepBedType bedType)
    {
        if (!survival || mode != WaitMode.Sleep) return Max;
        return bedType switch
        {
            SleepBedType.SleepingBag => SurvivalSleepingBagMax,
            SleepBedType.Mattress => SurvivalMattressMax,
            _ => SurvivalBedMax,
        };
    }

    public static WaitOptions Options(IReadOnlyList<ModeBlock> blocks, WaitMode mode, bool survival, SleepBedType bedType) => new()
    {
        MinHours = Min,
        MaxHours = MaxFor(mode, survival, bedType),
        DefaultHours = Min,
        UseRememberedHours = true,
        Blocks = blocks,
    };
}

public sealed class SleepWaitContext
{
    public WaitMode Mode { get; init; } = WaitMode.Wait;
    public int Hours { get; init; } = 1;
    public bool CantWaitHere { get; init; }
    public bool InCharGen { get; init; }
    public bool Trespassing { get; init; }
    public bool WarnToLeave { get; init; }
    public bool AlarmActive { get; init; }
    public bool InCombat { get; init; }
    public bool EnemiesNearby { get; init; }
    public bool Airborne { get; init; }
    public bool AllowWaitWhileJumping { get; init; }
    public bool Swimming { get; init; }
    public bool TakingHealthDamage { get; init; }
    public bool TakingRadDamage { get; init; }
    public double RadiationRate { get; init; }
    public bool KnockedOut { get; init; }
    public bool InSynchronizedScene { get; init; }
    public string? BedKey { get; init; }
    public bool BedIsSleepFurniture { get; init; }
    public bool BedHasCantWaitKeyword { get; init; }
    public bool BedOccupied { get; init; }
    public bool PlayerAlreadyUsingBed { get; init; }
    public bool BedOwned { get; init; }
    public bool BedOwnedByOther { get; init; }
    public bool BedIsCrimeToActivate { get; init; } = true;
    public bool BedLocationCleared { get; init; }
    public bool BedOwnerDead { get; init; }
    public bool BedOwnerAbsent { get; init; }
    public SleepBedType BedType { get; init; } = SleepBedType.Bed;
    public bool Survival { get; init; }
}

public sealed record SleepWaitOutcome(GameClock NewClock, int Hours, string? BlockMessage, bool RestoresCondition, bool GrantsWellRested = false)
{
    public bool Blocked => BlockMessage is not null;
}

public static class SleepWaitGate
{
    public const string FailureSound = "UIMenuCancel";

    public const string CantWaitHereState = "cant_wait_here";
    public const string TrespassState = "trespassing";
    public const string WarnToLeaveState = "warn_to_leave";
    public const string AirborneState = "airborne";
    public const string AlarmState = "alarm";
    public const string EnemiesState = "enemies_nearby";
    public const string HealthDamageState = "health_damage";
    public const string RadiationState = "radiation";
    public const string KnockedOutState = "knocked_out";
    public const string BedOccupiedState = "bed_occupied";
    public const string OwnedBedState = "owned_bed";
    public const string CantWaitFurnitureState = "cant_wait_furniture";
    public const string SwimmingState = CantWaitHereState;

    public const string CantWaitHereMessage = "You can't rest here.";
    public const string TrespassMessage = "You can't rest while trespassing.";
    public const string WarnToLeaveMessage = "You can't rest when asked to leave.";
    public const string AirborneMessage = "You can't rest while airborne.";
    public const string AlarmMessage = "You can't rest while an alarm is sounding.";
    public const string EnemiesMessage = "You can't rest while enemies are nearby.";
    public const string HealthDamageMessage = "You can't rest while taking health damage.";
    public const string RadiationMessage = "You can't rest while taking radiation damage.";
    public const string KnockedOutMessage = "You can't rest right now.";
    public const string BedOccupiedMessage = "Someone else is using this bed.";
    public const string OwnedBedMessage = "You cannot sleep in an owned bed.";
    public const string SwimmingMessage = CantWaitHereMessage;

    private static readonly string[] CoreStates =
    {
        CantWaitHereState,
        TrespassState,
        WarnToLeaveState,
        AirborneState,
        AlarmState,
        EnemiesState,
        HealthDamageState,
        RadiationState,
        KnockedOutState,
    };

    public static CanPassTimeResult Evaluate(SleepWaitContext context, WaitMode mode)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.BedHasCantWaitKeyword)
            return new CanPassTimeResult(false, CantWaitFurnitureState, MessageFor(CantWaitHereState, mode), FailureSound);
        if (FirstCoreState(context) is { } coreState)
            return new CanPassTimeResult(false, coreState, MessageFor(coreState, mode), FailureSound);
        if (mode == WaitMode.Sleep && BedFailureState(context) is { } bedState)
            return new CanPassTimeResult(false, bedState, MessageFor(bedState, mode), FailureSound);
        return new CanPassTimeResult(true, null, null, null);
    }

    public static string? BlockMessageFor(SleepWaitContext context, WaitMode mode) =>
        Evaluate(context, mode).Message;

    public static bool IsAirborne(bool grounded, bool swimming, bool seated) => !grounded && !swimming && !seated;

    public static string MessageFor(string state, WaitMode mode)
    {
        var sleep = mode == WaitMode.Sleep;
        return state switch
        {
            CantWaitHereState => GameText.Of(sleep ? "sNoSleepInCell" : "sNoWaitInCell", CantWaitHereMessage),
            TrespassState => GameText.Of(sleep ? "sNoSleepTrespass" : "sNoWaitTrespass", TrespassMessage),
            WarnToLeaveState => GameText.Of(sleep ? "sNoSleepWarnToLeave" : "sNoWaitWarnToLeave", WarnToLeaveMessage),
            AirborneState => GameText.Of(sleep ? "sNoSleepInAir" : "sNoWaitInAir", AirborneMessage),
            AlarmState => GameText.Of(sleep ? "sNoSleepWhileAlarm" : "sNoWaitWhileAlarm", AlarmMessage),
            EnemiesState => GameText.Of(sleep ? "sNoSleepHostileActorsNear" : "sNoWaitHostileActorsNear", EnemiesMessage),
            HealthDamageState => GameText.Of(sleep ? "sNoSleepTakingHealthDamage" : "sNoWaitTakingHealthDamage", HealthDamageMessage),
            RadiationState => GameText.Of(sleep ? "sNoSleepTakingRadDamage" : "sNoWaitTakingRadDamage", RadiationMessage),
            KnockedOutState => GameText.Of(sleep ? "sNoSleepDefault" : "sNoWaitDefault", KnockedOutMessage),
            BedOccupiedState => GameText.Of("sObjectInUse", BedOccupiedMessage),
            OwnedBedState => GameText.Of(OwnedBedRule.MessageSetting, OwnedBedMessage),
            _ => GameText.Of(sleep ? "sNoSleepDefault" : "sNoWaitDefault", KnockedOutMessage),
        };
    }

    public static IReadOnlyList<ModeBlock> BlocksFor(SleepWaitContext context, bool includeWait = true, bool includeSleep = true)
    {
        ArgumentNullException.ThrowIfNull(context);
        var blocks = new List<ModeBlock>();
        foreach (var state in CoreStates)
        {
            if (!IsCoreActive(context, state)) continue;
            if (includeWait) blocks.Add(new ModeBlock(WaitMode.Wait, state, MessageFor(state, WaitMode.Wait)));
            if (includeSleep) blocks.Add(new ModeBlock(WaitMode.Sleep, state, MessageFor(state, WaitMode.Sleep)));
        }
        if (includeSleep && BedFailureState(context) is { } bedState)
            blocks.Add(new ModeBlock(WaitMode.Sleep, bedState, MessageFor(bedState, WaitMode.Sleep)));
        return blocks;
    }

    public static IReadOnlyList<string> ActiveStatesFor(SleepWaitContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var states = new List<string>();
        foreach (var state in CoreStates)
        {
            if (IsCoreActive(context, state))
                states.Add(state);
        }
        if (BedFailureState(context) is { } bedState)
            states.Add(bedState);
        return states;
    }

    private static string? FirstCoreState(SleepWaitContext context)
    {
        foreach (var state in CoreStates)
        {
            if (IsCoreActive(context, state))
                return state;
        }
        return null;
    }

    private static bool IsCoreActive(SleepWaitContext context, string state) => state switch
    {
        CantWaitHereState => context.CantWaitHere || context.Swimming || context.InCharGen,
        TrespassState => context.Trespassing,
        WarnToLeaveState => context.WarnToLeave,
        AirborneState => context.Airborne && !context.AllowWaitWhileJumping,
        AlarmState => context.AlarmActive,
        EnemiesState => context.InCombat || context.EnemiesNearby,
        HealthDamageState => context.TakingHealthDamage,
        RadiationState => context.TakingRadDamage || context.RadiationRate > 0,
        KnockedOutState => context.KnockedOut || context.InSynchronizedScene,
        _ => false,
    };

    private static string? BedFailureState(SleepWaitContext context)
    {
        if (context.PlayerAlreadyUsingBed) return null;
        if (context.BedOccupied) return BedOccupiedState;
        if (IsOwnedBedBlocked(context)) return OwnedBedState;
        return null;
    }

    private static bool IsOwnedBedBlocked(SleepWaitContext context)
    {
        if (!context.BedOwnedByOther || context.BedOwned || !context.BedIsCrimeToActivate)
            return false;
        return !context.BedLocationCleared && !context.BedOwnerDead && !context.BedOwnerAbsent;
    }
}

public static class FurnitureSleepFacts
{
    public const string WorkshopBedKeywordEditorId = "WorkshopBedObject";
    public const string SleepingBagKeywordEditorId = "HC_ObjType_SleepingBag";
    public const string BedRollKeywordEditorId = "FurnitureTypeBedRoll";
    public const string MattressKeywordEditorId = "FurnitureTypeMattress";
    public const string FurnitureSignature = "FURN";

    public static bool IsSleepFurniture(IRecordReader? reader, string? furnitureKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(furnitureKey)) return false;
        if (reader.Signature(furnitureKey) != FurnitureSignature) return false;
        var keyword = reader.FindEditorId(SleepWaitHours.SleepFurnitureKeywordEditorId, "KYWD");
        return keyword is not null && reader.KeywordsOf(furnitureKey).Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }

    public static bool HasWorkshopBedKeyword(IRecordReader? reader, string? furnitureKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(furnitureKey)) return false;
        var keyword = reader.FindEditorId(WorkshopBedKeywordEditorId, "KYWD");
        return keyword is not null && reader.KeywordsOf(furnitureKey).Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsOwnedBed(IRecordReader? reader, string? furnitureKey, Func<string, bool>? playerOwns)
    {
        if (!IsSleepFurniture(reader, furnitureKey)) return false;
        if (HasWorkshopBedKeyword(reader, furnitureKey)) return true;
        return furnitureKey is not null && playerOwns?.Invoke(furnitureKey) == true;
    }

    public static SleepBedType BedTypeOf(IRecordReader? reader, string? furnitureKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(furnitureKey)) return SleepBedType.Bed;
        if (HasKeyword(reader, furnitureKey, SleepingBagKeywordEditorId) || HasKeyword(reader, furnitureKey, BedRollKeywordEditorId))
            return SleepBedType.SleepingBag;
        if (HasKeyword(reader, furnitureKey, MattressKeywordEditorId))
            return SleepBedType.Mattress;
        return SleepBedType.Bed;
    }

    private static bool HasKeyword(IRecordReader reader, string furnitureKey, string keywordEditorId)
    {
        var keyword = reader.FindEditorId(keywordEditorId, "KYWD");
        return keyword is not null && reader.KeywordsOf(furnitureKey).Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }
}

public static class SleepWaitService
{
    public static SleepWaitOutcome Apply(SleepWaitContext context, GameClock now)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (SleepWaitGate.Evaluate(context, context.Mode) is { Allowed: false } blocked)
            return new SleepWaitOutcome(now, 0, blocked.Message, false);
        var hours = Math.Clamp(context.Hours, SleepWaitHours.Min, SleepWaitHours.MaxFor(context.Mode, context.Survival, context.BedType));
        var grantsWellRested = context.Mode == WaitMode.Sleep && context.BedOwned && context.BedType == SleepBedType.Bed && hours >= 1;
        return new SleepWaitOutcome(now.AddHours(hours), hours, null, context.Mode == WaitMode.Sleep, grantsWellRested);
    }
}
}
